using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SpotifyAdMuter;

internal sealed record SpotifyWindowInfo(IntPtr Hwnd, int Pid, string Title, string ClassName);

/// <summary>
/// Locates the Spotify desktop client's main window and reads its title.
/// Spotify sets the title to "Artist - Song" while music plays, and to things like
/// "Advertisement", "Spotify", "Spotify Free" during ads or while paused.
/// Works even when Spotify is minimized or hidden to the tray (hidden windows keep their title).
/// </summary>
internal static class SpotifyWindow
{
    public const string ProcessName = "Spotify";

    public static HashSet<int> GetPids()
    {
        var pids = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName(ProcessName))
        {
            pids.Add(p.Id);
            p.Dispose();
        }
        return pids;
    }

    /// <summary>All titled top-level windows owned by Spotify processes (for diagnostics).</summary>
    public static List<SpotifyWindowInfo> GetCandidates(IReadOnlySet<int> pids)
    {
        var list = new List<SpotifyWindowInfo>();
        if (pids.Count == 0) return list;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (!pids.Contains((int)pid)) return true;
            string title = GetTitle(hwnd);
            if (title.Length == 0) return true;
            list.Add(new SpotifyWindowInfo(hwnd, (int)pid, title, GetClass(hwnd)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Finds Spotify's main (Chromium/CEF) window, or null if Spotify isn't running.</summary>
    public static SpotifyWindowInfo? Find(IReadOnlySet<int> pids)
    {
        // Prefer an unowned Chrome_WidgetWin_* window: that's the player window.
        return GetCandidates(pids)
            .Where(w => w.ClassName.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal))
            .OrderBy(w => GetWindow(w.Hwnd, GW_OWNER) == IntPtr.Zero ? 0 : 1)
            .FirstOrDefault();
    }

    /// <summary>Cheap re-read of a window we already found. Null if the window is gone.</summary>
    public static SpotifyWindowInfo? Refresh(SpotifyWindowInfo known)
    {
        if (!IsWindow(known.Hwnd)) return null;
        GetWindowThreadProcessId(known.Hwnd, out uint pid);
        if ((int)pid != known.Pid) return null;
        string title = GetTitle(known.Hwnd);
        return title.Length == 0 ? null : known with { Title = title };
    }

    private static string GetTitle(IntPtr hwnd)
    {
        int len = GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetClass(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private const uint GW_OWNER = 4;
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
}
