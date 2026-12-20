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
        menu.Items.Add("Open settings", null, (_, _) => Open(AppSettings.FilePath));
        menu.Items.Add("Open log", null, (_, _) => Open(AppSettings.LogPath));
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _icon = new NotifyIcon { Icon = SystemIcons.Application, Text = "AirBridge", ContextMenuStrip = menu, Visible = true };
        _icon.BalloonTipClicked += (_, _) => { _balloonClick?.Invoke(); _balloonClick = null; };

        _buds.Raw += Log;
        _buds.Start();
        _ = _media.StartAsync();
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Log("Started");
    }

    private void Tick()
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
            media.Any(m => m.Playing), _media.LastActivity, _user.SinceLastInput, _user.Locked);

        foreach (var action in _engine.Evaluate(input))
            _ = Perform(action);

        BatteryNotices(buds, seenAt, now);
        UpdateMenu(buds, seenAt, now);
    }

    private async Task Perform(EngineAction action)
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
            Log($"No audio device named like \"{_settings.DeviceNameContains}\". Pair the AirPods in Windows Settings first.");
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

    private static readonly object LogLock = new();
    private static void Log(string line)
    {
        lock (LogLock)
            File.AppendAllText(AppSettings.LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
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
