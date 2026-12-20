namespace AirBridge.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest")
            return SelfTest.Run(args.Length > 1 ? args[1] : Path.Combine(AppSettings.Folder, "selftest.txt"));

        using var single = new Mutex(true, "AirBridge.SingleInstance", out bool first);
        if (!first) return 0;

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
        return 0;
    }
}
