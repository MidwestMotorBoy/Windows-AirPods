namespace AirBridge.Core;

/// <summary>
/// Apple "Nearby Info" BLE message (Apple manufacturer data, type 0x10). Every iPhone broadcasts it a few
/// times a second, unencrypted, including a 4-bit "action code" that says what the phone is doing.
/// Codes from the furiousMAC continuity research (github.com/furiousMAC/continuity, messages/nearby_info.md):
///   0x03 idle, 0x05 audio playing while screen locked, 0x07 active user (screen on),
///   0x09 screen on with video playing, 0x0B recent interaction, 0x0D driving, 0x0E phone or FaceTime call.
/// The research predates current iOS versions, so AirBridge logs these codes for calibration.
/// </summary>
public static class NearbyInfo
{
    public const byte Type = 0x10;

    public const int AudioLocked = 0x05;
    public const int VideoPlaying = 0x09;
    public const int Call = 0x0E;

    /// <summary>The phone is playing something or on a call: it wants its AirPods.</summary>
    public static bool IsPlaying(int actionCode) => actionCode is AudioLocked or VideoPlaying or Call;

    /// <summary>The non-rotating parts of a Nearby Info message: status/action byte, flags byte, trailing byte.</summary>
    public static string Signature(ReadOnlySpan<byte> data)
    {
        int i = 0;
        while (i + 2 <= data.Length)
        {
            int len = data[i + 1];
            if (i + 2 + len > data.Length) break;
            if (data[i] == Type && len >= 2)
                return $"{data[i + 2]:X2} {data[i + 3]:X2} {data[i + 1 + len]:X2}";
            i += 2 + len;
        }
        return "";
    }

    /// <summary>Finds a Nearby Info message in Apple manufacturer data (a list of type/length/payload records).</summary>
    public static bool TryGetActionCode(ReadOnlySpan<byte> data, out int actionCode)
    {
        actionCode = 0;
        int i = 0;
        while (i + 2 <= data.Length)
        {
            byte type = data[i];
            int len = data[i + 1];
            if (i + 2 + len > data.Length) return false;
            if (type == Type && len >= 1)
            {
                actionCode = data[i + 2] & 0x0F;
                return true;
            }
            i += 2 + len;
        }
        return false;
    }
}

/// <summary>
/// Tracks nearby Apple phones' action codes and answers "since when has a nearby phone been playing?".
/// A state must hold briefly to count (adverts are noisy), and a phone that stops advertising is forgotten.
/// </summary>
public sealed class PhoneActivityTracker
{
    private readonly Dictionary<ulong, State> _devices = new();
    private readonly TimeSpan _settle = TimeSpan.FromSeconds(1.5);
    private readonly TimeSpan _forget = TimeSpan.FromSeconds(10);

    private sealed class State
    {
        public int Action;
        public DateTimeOffset ActionSince;
        public DateTimeOffset LastSeen;
    }

    /// <summary>Returns true when this report changed the device's action code (worth logging).</summary>
    public bool Report(ulong address, int actionCode, DateTimeOffset now)
    {
        if (!_devices.TryGetValue(address, out var s))
        {
            _devices[address] = new State { Action = actionCode, ActionSince = now, LastSeen = now };
            return true;
        }
        s.LastSeen = now;
        if (s.Action == actionCode) return false;
        s.Action = actionCode;
        s.ActionSince = now;
        return true;
    }

    /// <summary>When the most recent nearby phone started playing, or null if none is playing now.</summary>
    public DateTimeOffset? PlayingSince(DateTimeOffset now)
    {
        DateTimeOffset? latest = null;
        foreach (var key in _devices.Keys.ToList())
        {
            var s = _devices[key];
            if (now - s.LastSeen > _forget) { _devices.Remove(key); continue; }
            if (NearbyInfo.IsPlaying(s.Action) && now - s.ActionSince >= _settle && (latest is null || s.ActionSince > latest))
                latest = s.ActionSince;
        }
        return latest;
    }
}
