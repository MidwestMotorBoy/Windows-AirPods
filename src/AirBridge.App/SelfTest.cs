using AirBridge.App.Platform;

namespace AirBridge.App;

/// <summary>
/// `AirBridge.exe --selftest [report.txt]` exercises every Windows integration once and writes what
/// worked and what failed. Used by CI on a Windows machine, and handy for diagnosing a user's PC.
/// </summary>
internal static class SelfTest
{
    public static int Run(string reportPath)
    {
        var settings = new AppSettings();
        var lines = new List<string> { $"AirBridge self-test, {Environment.OSVersion}, apartment {Thread.CurrentThread.GetApartmentState()}" };
        int failures = 0;

        void Check(string name, Func<object?> f)
        {
            try { lines.Add($"PASS {name}: {f() ?? "(none)"}"); }
            catch (Exception e) { failures++; lines.Add($"FAIL {name}: {e}"); }
        }

        var link = new BluetoothAudioLink(settings);
        Check("Find AirPods endpoint", () => link.Find());
        Check("Default microphone", () => link.DefaultMicrophoneId());
        Check("Audio sessions", () => { using var a = new AudioMonitor(); var (r, c) = a.Sample(); return $"{r.Count} render, {c.Count} capture"; });
        Check("Media sessions", () => { var m = new MediaMonitor(); m.StartAsync().GetAwaiter().GetResult(); return $"{m.Sample().Count} sessions"; });
        Check("User activity", () => { using var u = new UserActivity(); return u.SinceLastInput; });

        // Same lookup from a background (MTA) thread, to tell threading problems from interop problems.
        var t = new Thread(() => Check("Find AirPods endpoint (MTA)", () => link.Find()));
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        t.Join();

        lines.Add(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllLines(reportPath, lines);
        return failures == 0 ? 0 : 1;
    }
}
