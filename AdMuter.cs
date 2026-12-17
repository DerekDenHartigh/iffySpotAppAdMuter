using System.Runtime.InteropServices;

namespace SpotifyAdMuter;

internal enum TrackKind { NotRunning, Song, Ad, Idle }

internal static class TitleClassifier
{
    // Titles Spotify shows while paused / stopped. Some ad breaks also show plain "Spotify",
    // so for these we additionally check whether Spotify is actually producing sound.
    private static readonly HashSet<string> IdleTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Spotify", "Spotify Free", "Spotify Premium",
    };

    private static readonly HashSet<string> AdTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Advertisement", "Spotify - Advertisement", "Spotify Advertisement",
    };

    private static readonly string[] TrackSeparators = { " - ", " – ", " — " };

    public static TrackKind Classify(string? title)
    {
        if (title is null) return TrackKind.NotRunning;
        title = title.Trim();
        if (AdTitles.Contains(title)) return TrackKind.Ad;
        if (IdleTitles.Contains(title)) return TrackKind.Idle;
        // Songs and podcast episodes are shown as "Artist - Title".
        if (TrackSeparators.Any(title.Contains)) return TrackKind.Song;
        // Anything else (an advertiser's name, etc.) is an ad.
        return TrackKind.Ad;
    }
}

/// <summary>
/// Watches Spotify's window title and mutes Spotify's audio session(s) during ads.
/// Reacts instantly to title changes via a WinEvent hook, with a polling timer as backup.
/// Only unmutes what it muted itself, so a manual mute in the Volume Mixer is respected.
/// </summary>
internal sealed class AdMuter : IDisposable
{
    public sealed record Status(TrackKind Kind, string? Title, bool Muted, bool Enabled);
    public event Action<Status>? StatusChanged;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PidRescanInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan NotRunningRescanInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IdleAudibleGrace = TimeSpan.FromMilliseconds(600);
    private const float AudibleThreshold = 0.001f;

    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly WinEventDelegate _hookProc; // kept as a field so the GC can't collect it
    private IntPtr _hook;
    private int _hookedPid;

    private SpotifyWindowInfo? _window;
    private HashSet<int> _pids = new();
    private DateTime _lastPidScan = DateTime.MinValue;
    private DateTime? _idleAudibleSince;
    private string? _lastLoggedTitle;
    private bool _weMuted;
    private bool _enabled = true;
    private bool _evaluating;
    private Status? _lastStatus;

    public AdMuter()
    {
        _hookProc = OnWinEvent;
        _timer.Interval = (int)PollInterval.TotalMilliseconds;
        _timer.Tick += (_, _) => Evaluate();
    }

    public bool Enabled
    {
        get => _enabled;
        set { _enabled = value; Log.Write(value ? "Enabled" : "Disabled"); Evaluate(); }
    }

    public void Start()
    {
        Log.Write("Started");
        _timer.Start();
        Evaluate();
    }

    public void Evaluate()
    {
        if (_evaluating) return;
        _evaluating = true;
        try { EvaluateCore(); }
        catch (Exception ex) { Log.Write("Error: " + ex); }
        finally { _evaluating = false; }
    }

    private void EvaluateCore()
    {
        var now = DateTime.UtcNow;

        // 1. Find Spotify's window (cheap re-read if we already know it).
        var win = _window is null ? null : SpotifyWindow.Refresh(_window);
        bool needScan = win is null || now - _lastPidScan > PidRescanInterval;
        if (needScan && !(win is null && _window is null && now - _lastPidScan < NotRunningRescanInterval))
        {
            _pids = SpotifyWindow.GetPids();
            _lastPidScan = now;
            win ??= SpotifyWindow.Find(_pids);
        }
        _window = win;

        if (win is null)
        {
            if (_weMuted) Log.Write("Spotify closed");
            _weMuted = false;
            _idleAudibleSince = null;
            _lastLoggedTitle = null;
            Publish(TrackKind.NotRunning, null);
            return;
        }

        EnsureHook(win.Pid);

        // 2. Classify.
        var kind = TitleClassifier.Classify(win.Title);
        if (win.Title != _lastLoggedTitle)
        {
            Log.Write($"Title \"{win.Title}\" -> {kind}");
            _lastLoggedTitle = win.Title;
        }

        // 3. Act.
        if (!_enabled)
        {
            Unmute("muter disabled");
        }
        else switch (kind)
        {
            case TrackKind.Song:
                _idleAudibleSince = null;
                Unmute("song playing");
                break;

            case TrackKind.Ad:
                _idleAudibleSince = null;
                Mute("ad detected");
                break;

            case TrackKind.Idle:
                if (_weMuted)
                {
                    Mute(null); // still in/after an ad break: stay muted until a song title appears
                }
                else
                {
                    bool audible = CoreAudio.Query(_pids).Any(s => !s.Muted && s.Peak > AudibleThreshold);
                    if (!audible) _idleAudibleSince = null;
                    else
                    {
                        _idleAudibleSince ??= now;
                        if (now - _idleAudibleSince >= IdleAudibleGrace)
                            Mute("audio playing with no track title");
                    }
                }
                break;
        }

        Publish(kind, win.Title);
    }

    private void Mute(string? reason)
    {
        if (!_weMuted)
        {
            var sessions = CoreAudio.Query(_pids);
            if (sessions.Count > 0 && sessions.All(s => s.Muted))
                return; // already muted by the user; leave it alone and don't unmute later
            _weMuted = true;
            int n = CoreAudio.SetMute(_pids, true);
            Log.Write($"MUTED ({reason}); {n} session(s)");
        }
        else
        {
            // Re-apply in case Spotify opened a new audio session mid-ad.
            int n = CoreAudio.SetMute(_pids, true);
            if (n > 0) Log.Write($"Muted {n} additional session(s)");
        }
    }

    private void Unmute(string reason)
    {
        if (!_weMuted) return;
        int n = CoreAudio.SetMute(_pids, false);
        _weMuted = false;
        Log.Write($"UNMUTED ({reason}); {n} session(s)");
    }

    private void Publish(TrackKind kind, string? title)
    {
        var status = new Status(kind, title, _weMuted, _enabled);
        if (status == _lastStatus) return;
        _lastStatus = status;
        StatusChanged?.Invoke(status);
    }

    // ---- WinEvent hook: fires the moment Spotify changes its window title ----

    private void EnsureHook(int pid)
    {
        if (_hookedPid == pid && _hook != IntPtr.Zero) return;
        Unhook();
        _hook = SetWinEventHook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE, IntPtr.Zero,
            _hookProc, (uint)pid, 0, WINEVENT_OUTOFCONTEXT);
        _hookedPid = pid;
    }

    private void Unhook()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
        _hookedPid = 0;
    }

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject == OBJID_WINDOW && _window is not null && hwnd == _window.Hwnd)
            Evaluate();
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
        Unhook();
        try { Unmute("exiting"); } catch (Exception ex) { Log.Write("Error on exit: " + ex.Message); }
        Log.Write("Stopped");
    }

    private const uint EVENT_OBJECT_NAMECHANGE = 0x800C;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const int OBJID_WINDOW = 0;

    private delegate void WinEventDelegate(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmod,
        WinEventDelegate proc, uint idProcess, uint idThread, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);
}
