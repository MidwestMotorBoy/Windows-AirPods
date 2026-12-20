using AirBridge.App.Platform;
using AirBridge.Core;

namespace AirBridge.App;

/// <summary>
/// The settings window, opened from the tray menu (or by double-clicking the tray icon).
/// Edits a copy; Save applies it to the running app immediately and writes settings.json.
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly AppSettings _live;
    private AppSettings _edit;
    private readonly List<Action> _apply = new();
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private bool _startWithWindows = AppSettings.StartWithWindows;

    public event Action? Saved;

    public SettingsForm(AppSettings live)
    {
        _live = live;
        _edit = live.Clone();

        Text = "AirBridge settings";
        Icon = SystemIcons.Application;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 520);
        Font = new Font("Segoe UI", 9.5f);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 48, Padding = new Padding(8) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "Save", AutoSize = true };
        var defaults = new Button { Text = "Restore defaults", AutoSize = true };
        cancel.Click += (_, _) => Close();
        save.Click += (_, _) => Save();
        defaults.Click += (_, _) => RestoreDefaults();
        buttons.Controls.AddRange(new Control[] { cancel, save, defaults });
        AcceptButton = save;
        CancelButton = cancel;

        Controls.Add(_tabs);
        Controls.Add(buttons);
        Build();
    }

    private void Build()
    {
        _apply.Clear();
        _tabs.TabPages.Clear();
        var sw = _edit.Switching;

        var general = Page("General");
        DeviceRow(general);
        ModelRow(general);
        Check(general, "Start AirBridge when I sign in to Windows", () => _startWithWindows, v => _startWithWindows = v);

        var claim = Page("Switching to PC");
        Note(claim, "The PC only takes your AirPods when they're in your ears, you're using the PC, and something real is playing. Windows alert sounds never count.");
        Check(claim, "Only switch when the AirPods are in my ears", () => sw.RequireInEar, v => sw.RequireInEar = v);
        Seconds(claim, "Sound must play this long before it counts (apps without play controls, e.g. games)", () => sw.SustainedAudioDuration, v => sw.SustainedAudioDuration = v, 1, 60);
        Seconds(claim, "I count as \"at the PC\" if I used keyboard or mouse within", () => sw.UserActiveWindow, v => sw.UserActiveWindow = v, 10, 3600);
        Minutes(claim, "After my phone takes them, don't grab them back for already-playing audio for", () => sw.YieldWindow, v => sw.YieldWindow = v, 1, 240);
        Check(claim, "Move PC audio over when I put the AirPods in", () => sw.ClaimOnPutOn, v => sw.ClaimOnPutOn = v);
        Check(claim, "...even when nothing is playing on the PC (can take them from your phone)", () => sw.ClaimOnPutOnWithoutAudio, v => sw.ClaimOnPutOnWithoutAudio = v);
        TextRow(claim, "Never switch for these apps (comma separated, e.g. Teams, chrome)", () => string.Join(", ", sw.IgnoredRenderApps), v => sw.IgnoredRenderApps = Split(v));

        Check(claim, "Give the AirPods to my iPhone when it starts playing (whoever starts last wins)", () => sw.YieldToPhone, v => sw.YieldToPhone = v);

        var release = Page("Giving back");
        Note(release, "Letting go quickly is what lets your phone pick the AirPods up again without a fight.");
        Seconds(release, "Back in the case for", () => sw.ReleaseWhenInCaseAfter, v => sw.ReleaseWhenInCaseAfter = v, 1, 600);
        Seconds(release, "Out of my ears for", () => sw.ReleaseWhenOutOfEarAfter, v => sw.ReleaseWhenOutOfEarAfter = v, 5, 3600);
        Minutes(release, "PC locked for", () => sw.ReleaseWhenLockedAfter, v => sw.ReleaseWhenLockedAfter = v, 1, 240);
        Seconds(release, "Nothing has played on the PC for", () => sw.ReleaseWhenQuietAfter, v => sw.ReleaseWhenQuietAfter = v, 10, 3600);
        Seconds(release, "They connected to the PC on their own and nothing needs them for", () => sw.UnrequestedConnectGrace, v => sw.UnrequestedConnectGrace = v, 1, 600);

        var playback = Page("Playback");
        Check(playback, "Pause when I take an AirPod out, resume when I put it back", () => sw.AutoPauseOnRemove, v => sw.AutoPauseOnRemove = v);
        Check(playback, "Never blast the speakers: keep them muted while the AirPods are in use, and pause when the AirPods leave", () => sw.GuardSpeakers, v => sw.GuardSpeakers = v);
        Check(playback, "Keep my PC's microphone as the default (keeps music in high quality)", () => sw.KeepPcMicrophone, v => sw.KeepPcMicrophone = v);

        var advanced = Page("Advanced");
        Number(advanced, "Ignore AirPods with a signal weaker than (dBm)", () => _edit.MinRssi, v => _edit.MinRssi = (short)v, -100, -30);
        Number(advanced, "Ignore iPhones with a signal weaker than (dBm)", () => _edit.PhoneMinRssi, v => _edit.PhoneMinRssi = (short)v, -100, -30);
        Check(advanced, "Log every AirPods status broadcast (for troubleshooting)", () => _edit.LogRawAdvertisements, v => _edit.LogRawAdvertisements = v);
        var openFolder = new LinkLabel { Text = "Open settings and log folder", AutoSize = true, Margin = new Padding(3, 12, 3, 3) };
        openFolder.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppSettings.Folder) { UseShellExecute = true });
        advanced.Controls.Add(openFolder);
    }

    // ------------------------------------------------------------------ rows

    private void DeviceRow(FlowLayoutPanel page)
    {
        page.Controls.Add(Label("Your AirPods (as Windows names them)"));
        var combo = new ComboBox { Width = 500, DropDownStyle = ComboBoxStyle.DropDown };
        try
        {
            foreach (var n in BluetoothAudioLink.AllOutputNames().Select(InnerName).Distinct())
                combo.Items.Add(n);
        }
        catch { /* list is a convenience; typing still works */ }
        combo.Text = _edit.DeviceNameContains;
        page.Controls.Add(combo);
        page.Controls.Add(Hint("Pick from the list, or type part of the name. Pair the AirPods in Windows Bluetooth settings first."));
        _apply.Add(() => _edit.DeviceNameContains = string.IsNullOrWhiteSpace(combo.Text) ? "AirPods" : combo.Text.Trim());
    }

    private void ModelRow(FlowLayoutPanel page)
    {
        page.Controls.Add(Label("Model"));
        var models = new (string Name, ushort? Id)[]
        {
            ("AirPods Pro 3", AppleModels.AirPodsPro3),
            ("AirPods Pro 2 (USB-C)", AppleModels.AirPodsPro2UsbC),
            ("AirPods Pro 2", AppleModels.AirPodsPro2),
            ("AirPods Pro", AppleModels.AirPodsPro),
            ("Any AirPods", null),
        };
        var combo = new ComboBox { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var m in models) combo.Items.Add(m.Name);
        int idx = Array.FindIndex(models, m => m.Id == _edit.ModelId);
        combo.SelectedIndex = idx >= 0 ? idx : models.Length - 1;
        page.Controls.Add(combo);
        _apply.Add(() => _edit.ModelId = models[combo.SelectedIndex].Id);
    }

    private void Check(FlowLayoutPanel page, string text, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Text = text, Checked = get(), AutoSize = true, MaximumSize = new Size(500, 0), Margin = new Padding(3, 8, 3, 3) };
        page.Controls.Add(box);
        _apply.Add(() => set(box.Checked));
    }

    private void Seconds(FlowLayoutPanel page, string text, Func<TimeSpan> get, Action<TimeSpan> set, int min, int max) =>
        Number(page, text + " (seconds)", () => (int)get().TotalSeconds, v => set(TimeSpan.FromSeconds(v)), min, max);

    private void Minutes(FlowLayoutPanel page, string text, Func<TimeSpan> get, Action<TimeSpan> set, int min, int max) =>
        Number(page, text + " (minutes)", () => (int)get().TotalMinutes, v => set(TimeSpan.FromMinutes(v)), min, max);

    private void Number(FlowLayoutPanel page, string text, Func<int> get, Action<int> set, int min, int max)
    {
        page.Controls.Add(Label(text));
        var num = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Clamp(get(), min, max), Width = 90 };
        page.Controls.Add(num);
        _apply.Add(() => set((int)num.Value));
    }

    private void TextRow(FlowLayoutPanel page, string text, Func<string> get, Action<string> set)
    {
        page.Controls.Add(Label(text));
        var box = new TextBox { Text = get(), Width = 500 };
        page.Controls.Add(box);
        _apply.Add(() => set(box.Text));
    }

    private static void Note(FlowLayoutPanel page, string text) => page.Controls.Add(Hint(text));

    private FlowLayoutPanel Page(string title)
    {
        var tab = new TabPage(title);
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(12),
        };
        tab.Controls.Add(panel);
        _tabs.TabPages.Add(tab);
        return panel;
    }

    private static Label Label(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(500, 0), Margin = new Padding(3, 12, 3, 2) };

    private static Label Hint(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(500, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 4, 3, 4) };

    // ------------------------------------------------------------------ actions

    private void Save()
    {
        foreach (var a in _apply) a();
        _live.CopyFrom(_edit);
        try
        {
            _live.Save();
            if (_startWithWindows != AppSettings.StartWithWindows) AppSettings.StartWithWindows = _startWithWindows;
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "Couldn't save settings: " + e.Message, "AirBridge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Saved?.Invoke();
        Close();
    }

    private void RestoreDefaults()
    {
        var keepDevice = _edit.DeviceNameContains;
        _edit = new AppSettings { DeviceNameContains = keepDevice };
        Build();
    }

    /// <summary>"Headphones (Logan's AirPods Pro)" -> "Logan's AirPods Pro".</summary>
    private static string InnerName(string name)
    {
        int open = name.IndexOf('('), close = name.LastIndexOf(')');
        return open >= 0 && close > open ? name[(open + 1)..close] : name;
    }

    private static List<string> Split(string v) =>
        v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
