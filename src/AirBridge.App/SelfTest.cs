using AirBridge.App.Platform;

namespace AirBridge.App;

/// <summary>
/// `AirBridge.exe --selftest [report.txt]` exercises every Windows integration once and writes what
/// worked and what failed. Used by CI on a Windows machine, and handy for diagnosing a user's PC.
/// </summary>
internal static class SelfTest
{
    public static int Run(string reportPath, AppSettings? settings = null, bool includeWindow = true)
    {
        settings ??= new AppSettings();
        var lines = new List<string> { $"AirBridge self-test, {Environment.OSVersion}, apartment {Thread.CurrentThread.GetApartmentState()}" };
        int failures = 0;

        void Check(string name, Func<object?> f)
        {
            try { lines.Add($"PASS {name}: {f() ?? "(none)"}"); }
            catch (Exception e) { failures++; lines.Add($"FAIL {name}: {e}"); }
        }

        Check("Playback devices", () => string.Join(" | ", BluetoothAudioLink.AllOutputs().Select(o => $"{o.Name} [{o.State}]")));
        Check("Paired Bluetooth devices", () =>
        {
            var selector = Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var devices = Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(selector).AsTask().GetAwaiter().GetResult();
            return string.Join(" | ", devices.Select(d => d.Name));
        });
        var link = new BluetoothAudioLink(settings);
        Check("Find AirPods endpoint", () => link.Find());
        Check("Default microphone", () => link.DefaultMicrophoneId());
        Check("Audio sessions", () => { using var a = new AudioMonitor(); var (r, c) = a.Sample(); return $"{r.Count} render, {c.Count} capture"; });
        Check("Media sessions", () => { var m = new MediaMonitor(); m.StartAsync().GetAwaiter().GetResult(); return $"{m.Sample().Count} sessions"; });
        Check("User activity", () => { using var u = new UserActivity(); return u.SinceLastInput; });

        if (includeWindow) Check("Settings window", () =>
        {
            using var form = new SettingsForm(settings);
            form.CreateControl();
            var shots = Environment.GetEnvironmentVariable("AIRBRIDGE_SCREENSHOTS");
            var tabs = form.Controls.OfType<TabControl>().First();
            if (shots is not null)
            {
                Directory.CreateDirectory(shots);
                form.Show();
                for (int i = 0; i < tabs.TabPages.Count; i++)
                {
                    tabs.SelectedIndex = i;
                    Application.DoEvents();
                    using var bmp = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                    bmp.Save(Path.Combine(shots, $"settings-{i}.png"));
                }
                form.Close();
            }
            return $"{tabs.TabPages.Count} tabs";
        });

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
