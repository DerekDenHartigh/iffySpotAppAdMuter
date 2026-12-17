using System.Diagnostics;
using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace SpotifyAdMuter;

/// <summary>System-tray host: icon shows state, right-click menu to toggle/exit.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "SpotifyAdMuter";

    private readonly AdMuter _muter = new();
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _statusItem = new("Starting...") { Enabled = false };
    private readonly ToolStripMenuItem _enabledItem = new("Mute ads") { Checked = true, CheckOnClick = true };
    private readonly ToolStripMenuItem _startupItem = new("Start with Windows") { CheckOnClick = true };

    private readonly Icon _iconSong = MakeIcon(Color.FromArgb(30, 215, 96), muted: false);
    private readonly Icon _iconMuted = MakeIcon(Color.FromArgb(220, 53, 69), muted: true);
    private readonly Icon _iconIdle = MakeIcon(Color.FromArgb(130, 130, 130), muted: false);

    public TrayApp()
    {
        _startupItem.Checked = IsStartupEnabled();
        _enabledItem.CheckedChanged += (_, _) => _muter.Enabled = _enabledItem.Checked;
        _startupItem.CheckedChanged += (_, _) => SetStartup(_startupItem.Checked);

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_enabledItem);
        menu.Items.Add(_startupItem);
        menu.Items.Add("Open log", null, (_, _) => OpenLog());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = _iconIdle,
            Text = "Spotify Ad Muter",
            ContextMenuStrip = menu,
            Visible = true,
        };

        _muter.StatusChanged += OnStatus;
        _muter.Start();
    }

    private void OnStatus(AdMuter.Status s)
    {
        string text = !s.Enabled ? "Paused (not muting ads)" : s.Kind switch
        {
            TrackKind.NotRunning => "Spotify not running",
            TrackKind.Song => $"Playing: {s.Title}",
            TrackKind.Ad => "Ad - muted",
            TrackKind.Idle => s.Muted ? "Ad break - muted" : "Spotify paused",
            _ => s.Kind.ToString(),
        };
        if (s.Kind == TrackKind.Ad && !s.Muted) text = "Ad (Spotify already muted by you)";

        _statusItem.Text = text.Length > 60 ? text[..57] + "..." : text;
        _tray.Text = Truncate("Spotify Ad Muter\n" + text, 127);
        _tray.Icon = s.Muted ? _iconMuted : (s.Enabled && s.Kind == TrackKind.Song ? _iconSong : _iconIdle);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 3)] + "...";

    private static void OpenLog()
    {
        Log.Write("(log opened)");
        Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true });
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunValueName) is string;
    }

    private static void SetStartup(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (enable) key.SetValue(RunValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(RunValueName, throwOnMissingValue: false);
        Log.Write(enable ? "Start with Windows: on" : "Start with Windows: off");
    }

    /// <summary>Draws a simple round "speaker" icon so the exe needs no resource files.</summary>
    private static Icon MakeIcon(Color color, bool muted)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(color);
            g.FillEllipse(fill, 1, 1, 30, 30);

            // Speaker body + cone
            using var white = new SolidBrush(Color.White);
            g.FillRectangle(white, 7, 12, 5, 8);
            g.FillPolygon(white, new[] { new Point(12, 12), new Point(18, 7), new Point(18, 25), new Point(12, 20) });

            using var pen = new Pen(Color.White, 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            if (muted)
            {
                g.DrawLine(pen, 21, 12, 27, 20);
                g.DrawLine(pen, 27, 12, 21, 20);
            }
            else
            {
                g.DrawArc(pen, 15, 10, 9, 12, -50, 100);
            }
        }
        IntPtr h = bmp.GetHicon();
        using var temp = Icon.FromHandle(h);
        var icon = (Icon)temp.Clone();
        DestroyIcon(h);
        return icon;
    }

    protected override void ExitThreadCore()
    {
        _muter.Dispose(); // unmutes Spotify if we muted it
        _tray.Visible = false;
        _tray.Dispose();
        base.ExitThreadCore();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
