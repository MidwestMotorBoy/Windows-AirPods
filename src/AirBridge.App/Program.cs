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
        // Never show the .NET crash dialog: log and keep running.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => TrayApp.LogStatic("ERROR (unhandled): " + e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { TrayApp.LogStatic("ERROR (task): " + e.Exception); e.SetObserved(); };
        Application.Run(new TrayApp());
        return 0;
    }
}
