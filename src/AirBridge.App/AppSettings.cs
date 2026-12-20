using System.Text.Json;
using AirBridge.Core;

namespace AirBridge.App;

/// <summary>Settings file: %APPDATA%\AirBridge\settings.json. Created with defaults on first run.</summary>
public sealed class AppSettings
{
    /// <summary>Matches the Windows audio endpoint name, e.g. "Headphones (Logan's AirPods Pro)".</summary>
    public string DeviceNameContains { get; set; } = "AirPods";

    /// <summary>Only trust advertisements from this model (AirPods Pro 3 = 0x2027 = 8231). Null accepts any.</summary>
    public ushort? ModelId { get; set; } = AppleModels.AirPodsPro3;

    /// <summary>Ignore advertisements weaker than this (dBm), so AirPods across the room or next door don't count.</summary>
    public short MinRssi { get; set; } = -70;

    /// <summary>Only phones at least this strong (dBm) count, so a roommate's iPhone across the room doesn't.</summary>
    public short PhoneMinRssi { get; set; } = -60;

    /// <summary>Write every decoded advertisement to the log. Turn on to calibrate on new hardware.</summary>
    public bool LogRawAdvertisements { get; set; } = false;

    public SwitchSettings Switching { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AirBridge");
    public static string FilePath => Path.Combine(Folder, "settings.json");
    public static string LogPath => Path.Combine(Folder, "log.txt");

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json), Json)!;

    /// <summary>Copy values into this live instance, so running components see the change immediately.</summary>
    public void CopyFrom(AppSettings other)
    {
        DeviceNameContains = other.DeviceNameContains;
        ModelId = other.ModelId;
        MinRssi = other.MinRssi;
        PhoneMinRssi = other.PhoneMinRssi;
        LogRawAdvertisements = other.LogRawAdvertisements;
        foreach (var p in typeof(SwitchSettings).GetProperties())
            if (p.CanWrite) p.SetValue(Switching, p.GetValue(other.Switching));
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Start AirBridge when you sign in (per-user Run key, no admin needed).</summary>
    public static bool StartWithWindows
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("AirBridge") is not null;
        }
        set
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("AirBridge", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("AirBridge", false);
        }
    }

    public static AppSettings Load()
    {
        Directory.CreateDirectory(Folder);
        if (File.Exists(FilePath))
        {
            try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new(); }
            catch (JsonException) { /* fall through to defaults; keep the broken file for the user to fix */ return new(); }
        }
        var s = new AppSettings();
        File.WriteAllText(FilePath, JsonSerializer.Serialize(s, Json));
        return s;
    }
}
