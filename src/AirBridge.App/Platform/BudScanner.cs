using AirBridge.Core;
using Windows.Devices.Bluetooth.Advertisement;

namespace AirBridge.App.Platform;

/// <summary>
/// Listens passively for the AirPods' status advertisements over Bluetooth LE. Needs no driver, no pairing
/// and no admin rights. Works whether the AirPods are connected to the PC, the phone, or nothing.
///
/// Limitation: AirPods use a rotating random BLE address, so we can't prove an advert came from *your* pair.
/// We filter by model and signal strength (nearby only). A roommate's identical AirPods next to you could fool it.
/// </summary>
public sealed class BudScanner : IDisposable
{
    private readonly BluetoothLEAdvertisementWatcher _watcher = new() { ScanningMode = BluetoothLEScanningMode.Passive };
    private readonly AppSettings _settings;
    private readonly object _lock = new();
    private ProximityPairing? _latest;
    private DateTimeOffset? _latestAt;
    private short _latestRssi;
    private readonly PhoneActivityTracker _phones = new();
    private readonly Dictionary<ulong, string> _lastPhoneSignature = new();

    public event Action<string>? Raw;

    /// <summary>A nearby iPhone's activity changed (raised from the Bluetooth thread). Used for logging/calibration.</summary>
    public event Action<string>? PhoneActivity;

    /// <summary>When a nearby iPhone started playing or a call, null if none is.</summary>
    public DateTimeOffset? PhonePlayingSince
    {
        get { lock (_lock) return _phones.PlayingSince(DateTimeOffset.Now); }
    }

    public BudScanner(AppSettings settings)
    {
        _settings = settings;
        _watcher.Received += OnReceived;
    }

    public void Start() => _watcher.Start();

    public (ProximityPairing? Buds, DateTimeOffset? SeenAt, short Rssi) Latest
    {
        get { lock (_lock) return (_latest, _latestAt, _latestRssi); }
    }

    private void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        foreach (var m in args.Advertisement.ManufacturerData)
        {
            if (m.CompanyId != ProximityPairing.AppleCompanyId) continue;
            var bytes = new byte[m.Data.Length];
            using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(m.Data))
                reader.ReadBytes(bytes);

            if (NearbyInfo.TryGetActionCode(bytes, out int action))
            {
                if (args.RawSignalStrengthInDBm >= _settings.PhoneMinRssi)
                {
                    // Log whenever the status/action byte, flags byte or trailing byte changes (not the rotating
                    // auth tag), so a calibration session shows every state the phone goes through.
                    string signature = NearbyInfo.Signature(bytes);
                    bool changed;
                    lock (_lock)
                    {
                        NearbyInfo.TryGetPlaying(bytes, out bool playing);
                        _phones.Report(args.BluetoothAddress, playing, DateTimeOffset.Now);
                        changed = !_lastPhoneSignature.TryGetValue(args.BluetoothAddress, out var prev) || prev != signature;
                        _lastPhoneSignature[args.BluetoothAddress] = signature;
                    }
                    if (changed)
                        PhoneActivity?.Invoke($"Apple device {args.BluetoothAddress:X12} rssi={args.RawSignalStrengthInDBm} action=0x{action:X} {(NearbyInfo.TryGetPlaying(bytes, out var pl) && pl ? "(playing)" : "")} data={Convert.ToHexString(bytes)}");
                }
                continue;
            }

            if (!ProximityPairing.TryParse(bytes, out var p) || p is null) continue;
            if (_settings.ModelId is { } model && p.ModelId != model) continue;
            if (args.RawSignalStrengthInDBm < _settings.MinRssi) continue;

            if (_settings.LogRawAdvertisements)
                Raw?.Invoke($"rssi={args.RawSignalStrengthInDBm} {Convert.ToHexString(bytes)} -> {p}");

            lock (_lock)
            {
                _latest = p;
                _latestAt = DateTimeOffset.Now;
                _latestRssi = args.RawSignalStrengthInDBm;
            }
        }
    }

    public void Dispose()
    {
        _watcher.Received -= OnReceived;
        if (_watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) _watcher.Stop();
    }
}
