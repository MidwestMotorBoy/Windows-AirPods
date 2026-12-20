using AirBridge.App.Platform;
using AirBridge.Core;

namespace AirBridge.App;

/// <summary>The tray icon and the loop that feeds the engine twice a second and carries out its decisions.</summary>
public sealed class TrayApp : ApplicationContext
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _status = new("Starting...") { Enabled = false };
    private readonly ToolStripMenuItem _battery = new("Battery: -") { Enabled = false };
    private readonly ToolStripMenuItem _snooze = new("Pause auto-switching for 1 hour");
    private readonly ToolStripMenuItem _unmute = new("Unmute speakers") { Visible = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };

    private readonly BudScanner _buds;
    private readonly AudioMonitor _audio = new();
    private readonly MediaMonitor _media = new();
    private readonly UserActivity _user = new();
    private readonly BluetoothAudioLink _link;
    private readonly AudioDemandClassifier _classifier;
    private readonly SwitchEngine _engine;
    private readonly SpeakerGuard _guard;

    private string? _pcMicId;
    private Action? _balloonClick;
    private bool _lidWasOpen;
    private bool _lowBatteryWarned;

    private BluetoothAudioLink.Endpoint? _endpoint;
    private DateTimeOffset _endpointCheckedAt = DateTimeOffset.MinValue;
    private bool _busy;

    public TrayApp()
    {
        _buds = new BudScanner(_settings);
        _link = new BluetoothAudioLink(_settings);
        _classifier = new AudioDemandClassifier(_settings.Switching);
        _engine = new SwitchEngine(_settings.Switching);
        _guard = new SpeakerGuard(SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext());
        // React to a disconnect the instant Windows reports it, not on the next half-second tick.
        _guard.DevicesChanged += () => { _endpointCheckedAt = DateTimeOffset.MinValue; Tick(); };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_status);
        menu.Items.Add(_battery);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Connect to this PC now", null, (_, _) => _engine.RequestClaim());
        menu.Items.Add("Give back to phone", null, (_, _) => _engine.RequestRelease());
        menu.Items.Add(_unmute);
        _unmute.Click += (_, _) => _guard.Restore();
        menu.Items.Add(_snooze);
        _snooze.Click += (_, _) => ToggleSnooze();
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Settings...", null, (_, _) => ShowSettings());
        menu.Items.Add("Pair AirPods with Windows...", null, (_, _) => OpenBluetoothSettings());
        menu.Items.Add("Run diagnostics", null, (_, _) => RunDiagnostics());
        menu.Items.Add("Open log", null, (_, _) => Open(AppSettings.LogPath));
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _icon = new NotifyIcon { Icon = SystemIcons.Application, Text = "AirBridge", ContextMenuStrip = menu, Visible = true };
        _icon.BalloonTipClicked += (_, _) => { _balloonClick?.Invoke(); _balloonClick = null; };
        _icon.DoubleClick += (_, _) => ShowSettings();

        _buds.Raw += Log;
        _buds.PhoneActivity += Log;
        try { _buds.Start(); }
        catch (Exception e) { LogError("Bluetooth scanning", e); }
        _media.StartAsync().ContinueWith(t => LogError("Media sessions", t.Exception!), TaskContinuationOptions.OnlyOnFaulted);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Log("Started");
    }

    /// <summary>One failing Windows API must never take the app down: log it, show it in the menu, keep going.</summary>
    private void Tick()
    {
        try { TickCore(); }
        catch (Exception e)
        {
            LogError("Tick", e);
            _status.Text = "Problem: " + e.Message + " (see log)";
        }
    }

    private void TickCore()
    {
        var now = DateTimeOffset.Now;

        if (now - _endpointCheckedAt > TimeSpan.FromSeconds(2))
        {
            _endpoint = _link.Find();
            _endpointCheckedAt = now;
            if (_endpoint?.Connected != true)
                _pcMicId = _link.DefaultMicrophoneId() ?? _pcMicId; // remember the PC's own mic while the AirPods are away
        }

        // While connected, PC audio playing on the AirPods is the same demand that keeps them here.
        var (render, capture) = _audio.Sample();
        var media = _media.Sample();
        var demand = _classifier.Update(new AudioObservation(render, media, capture), now);
        var (buds, seenAt, _) = _buds.Latest;

        var input = new EngineInput(now, buds, seenAt, _endpoint?.Connected == true, demand,
            media.Any(m => m.Playing), _media.LastActivity, _user.SinceLastInput, _user.Locked, _buds.PhonePlayingSince);

        foreach (var action in _engine.Evaluate(input))
            _ = Perform(action);

        BatteryNotices(buds, seenAt, now);
        UpdateMenu(buds, seenAt, now);
    }

    private async Task Perform(EngineAction action)
    {
        try { await PerformCore(action); }
        catch (Exception e)
        {
            _busy = false;
            LogError(action.Kind.ToString(), e);
        }
    }

    private async Task PerformCore(EngineAction action)
    {
        Log($"{action.Kind}: {action.Reason}");
        switch (action.Kind)
        {
            case ActionKind.PauseMedia:
                await _media.PauseAllAsync();
                return;
            case ActionKind.ResumeMedia:
                // Wait until the AirPods are the default output, so the first second doesn't go elsewhere.
                while (_busy) await Task.Delay(200);
                await _media.ResumePausedAsync();
                return;
            case ActionKind.MuteOtherOutputs:
                var ep0 = _endpoint ?? _link.Find();
                if (ep0 is not null) _guard.MuteAllExcept(ep0.Id);
                if (_settings.Switching.KeepPcMicrophone && _pcMicId is not null && _link.DefaultMicrophoneId() != _pcMicId)
                {
                    try { _link.SetDefaultMicrophone(_pcMicId); } catch (Exception e) { Log("Keep mic failed: " + e.Message); }
                }
                return;
            case ActionKind.NotifyDisconnected:
                if (_guard.HasMutedOutputs)
                    Balloon("AirPods left the PC", "Paused and kept the speakers muted. Click here or press a volume key to unmute.", _guard.Restore);
                return;
        }

        if (_busy) return;
        var ep = _endpoint ?? _link.Find();
        if (ep is null)
        {
            var outputs = string.Join("; ", BluetoothAudioLink.AllOutputs().Select(o => $"{o.Name} [{o.State}]"));
            Log($"No audio device named like \"{_settings.DeviceNameContains}\". Windows has: {outputs}");
            if (!_pairHintShown)
            {
                _pairHintShown = true;
                Balloon("Pair your AirPods with Windows first",
                    "AirBridge switches AirPods that Windows already knows. Click to open Bluetooth settings, then Add device. With the AirPods in the open case, double-tap the front of the case (older cases: hold the back button) until the light flashes white.",
                    OpenBluetoothSettings);
            }
            return;
        }

        _busy = true;
        try
        {
            if (action.Kind == ActionKind.Claim)
            {
                bool ok = await Task.Run(() => _link.Connect(ep));
                Log(ok ? "Connect sent" : "Connect failed");
                if (ok)
                {
                    // Give Windows a moment to bring the endpoint up, then route audio to it.
                    await Task.Delay(TimeSpan.FromSeconds(3));
                    try { _link.MakeDefault(ep); } catch (Exception e) { Log("Set default failed: " + e.Message); }
                    Balloon("AirPods moved to this PC", action.Reason + ". Click to give them back.", _engine.RequestRelease);
                }
            }
            else if (action.Kind == ActionKind.Release)
            {
                bool ok = await Task.Run(() => _link.Disconnect(ep));
                Log(ok ? "Disconnect sent" : "Disconnect failed");
            }
        }
        finally
        {
            _busy = false;
            _endpointCheckedAt = DateTimeOffset.MinValue; // re-read connection state on the next tick
        }
    }

    private void UpdateMenu(ProximityPairing? buds, DateTimeOffset? seenAt, DateTimeOffset now)
    {
        _status.Text = _engine.LastDecision;
        if (buds is not null && seenAt is { } s && now - s < TimeSpan.FromMinutes(1))
        {
            static string P(int? v) => v is { } x ? $"{x}%" : "-";
            _battery.Text = $"L {P(buds.LeftBatteryPercent)}  R {P(buds.RightBatteryPercent)}  Case {P(buds.CaseBatteryPercent)}  ({_engine.Wear})";
        }
        else _battery.Text = "AirPods not seen nearby";

        var tip = $"AirBridge: {_engine.LastDecision}";
        _icon.Text = tip.Length > 63 ? tip[..63] : tip;
        _unmute.Visible = _guard.HasMutedOutputs;
        _snooze.Text = _engine.IsSnoozed(now) ? "Resume auto-switching" : "Pause auto-switching for 1 hour";
    }

    private void Balloon(string title, string text, Action? onClick)
    {
        _balloonClick = onClick;
        _icon.ShowBalloonTip(4000, title, text, ToolTipIcon.None);
    }

    /// <summary>Like the iPhone: show battery when you open the case nearby, warn once when a bud runs low.</summary>
    private void BatteryNotices(ProximityPairing? buds, DateTimeOffset? seenAt, DateTimeOffset now)
    {
        if (buds is null || seenAt is not { } s || now - s > TimeSpan.FromSeconds(5)) return;
        static string P(int? v) => v is { } x ? $"{x}%" : "-";

        if (buds.LidOpen && !_lidWasOpen && buds.BothInCase)
            Balloon(AppleModels.Name(buds.ModelId), $"Left {P(buds.LeftBatteryPercent)} · Right {P(buds.RightBatteryPercent)} · Case {P(buds.CaseBatteryPercent)}", null);
        _lidWasOpen = buds.LidOpen;

        int? low = new[] { buds.LeftInEar ? buds.LeftBatteryPercent : null, buds.RightInEar ? buds.RightBatteryPercent : null }.Min();
        if (low is <= 10 && !_lowBatteryWarned)
        {
            _lowBatteryWarned = true;
            Balloon("AirPods battery low", $"{low}% left.", null);
        }
        else if (low is >= 20) _lowBatteryWarned = false;
    }

    private void ToggleSnooze()
    {
        var now = DateTimeOffset.Now;
        if (_engine.IsSnoozed(now)) _engine.Unsnooze();
        else _engine.Snooze(now.AddHours(1));
    }

    private static void Open(string path)
    {
        if (!File.Exists(path)) File.WriteAllText(path, "");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    private SettingsForm? _settingsForm;
    private bool _pairHintShown;

    private static void OpenBluetoothSettings() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });

    private void ShowSettings()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.Activate();
            return;
        }
        _settingsForm = new SettingsForm(_settings);
        _settingsForm.Saved += () => Log("Settings saved");
        _settingsForm.Show();
    }

    private void RunDiagnostics()
    {
        // Run on its own thread: the self-test blocks on async Windows calls, which would deadlock the
        // tray's UI thread (that froze the app in an earlier build).
        var path = Path.Combine(AppSettings.Folder, "diagnostics.txt");
        var ui = SynchronizationContext.Current;
        _status.Text = "Running diagnostics...";
        var t = new Thread(() =>
        {
            try { SelfTest.Run(path, _settings.Clone(), includeWindow: false); }
            catch (Exception e) { LogError("Diagnostics", e); }
            ui?.Post(_ => Open(path), null);
        }) { IsBackground = true, Name = "Diagnostics" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private readonly Dictionary<string, DateTime> _lastErrorLogged = new();

    private void LogError(string where, Exception e)
    {
        var key = where + e.GetType().Name + e.Message;
        if (_lastErrorLogged.TryGetValue(key, out var last) && DateTime.Now - last < TimeSpan.FromMinutes(5)) return;
        _lastErrorLogged[key] = DateTime.Now;
        Log($"ERROR in {where}: {e}");
    }

    private static readonly object LogLock = new();
    public static void LogStatic(string line) => Log(line);

    private static void Log(string line)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(AppSettings.Folder);
                File.AppendAllText(AppSettings.LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch { /* logging must never crash the app */ }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _guard.Restore(); // never leave the speakers muted after AirBridge exits
            _guard.Dispose();
            _buds.Dispose();
            _audio.Dispose();
            _user.Dispose();
            _icon.Visible = false;
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
