using System.Runtime.InteropServices;

namespace SpotifyAdMuter;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--diagnose", StringComparison.OrdinalIgnoreCase)))
            return Diagnose(args.Any(a => a.Equals("--mute-test", StringComparison.OrdinalIgnoreCase)));

        using var mutex = new Mutex(true, @"Local\SpotifyAdMuter.SingleInstance", out bool isFirst);
        if (!isFirst) return 0; // already running in the tray

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("Unhandled: " + e.Exception);
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
        return 0;
    }

    /// <summary>Prints what the muter sees right now. Usage: SpotifyAdMuter.exe --diagnose [--mute-test] | Out-String</summary>
    private static int Diagnose(bool muteTest)
    {
        AttachConsole(-1);
        var pids = SpotifyWindow.GetPids();
        Console.WriteLine($"Spotify processes: {(pids.Count == 0 ? "none" : string.Join(", ", pids))}");

        Console.WriteLine("Titled Spotify windows:");
        foreach (var w in SpotifyWindow.GetCandidates(pids))
            Console.WriteLine($"  hwnd=0x{w.Hwnd:X} pid={w.Pid} class={w.ClassName} title=\"{w.Title}\"");

        var main = SpotifyWindow.Find(pids);
        Console.WriteLine($"Main window: {(main is null ? "not found" : $"\"{main.Title}\"")}");
        Console.WriteLine($"Classified as: {TitleClassifier.Classify(main?.Title)}");

        var sessions = CoreAudio.Query(pids);
        Console.WriteLine($"Spotify audio sessions: {sessions.Count}");
        foreach (var s in sessions)
            Console.WriteLine($"  pid={s.ProcessId} muted={s.Muted} peak={s.Peak:0.000}");

        if (muteTest && sessions.Count > 0)
        {
            Console.WriteLine($"Mute test: muted {CoreAudio.SetMute(pids, true)} session(s)");
            Console.WriteLine("  now: " + string.Join(", ", CoreAudio.Query(pids).Select(s => $"muted={s.Muted}")));
            Thread.Sleep(1500);
            Console.WriteLine($"Mute test: unmuted {CoreAudio.SetMute(pids, false)} session(s)");
            Console.WriteLine("  now: " + string.Join(", ", CoreAudio.Query(pids).Select(s => $"muted={s.Muted}")));
        }
        return 0;
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
