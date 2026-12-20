namespace AirBridge.Core;

/// <summary>
/// Apple "Nearby Info" BLE message (Apple manufacturer data, type 0x10). Every iPhone broadcasts it a few
/// times a second, unencrypted, including a 4-bit "action code" that says what the phone is doing.
/// Codes from the furiousMAC continuity research (github.com/furiousMAC/continuity, messages/nearby_info.md):
///   0x03 idle, 0x05 audio playing while screen locked, 0x07 active user (screen on),
///   0x09 screen on with video playing, 0x0B recent interaction, 0x0D driving, 0x0E phone or FaceTime call.
/// Current iOS (calibrated on an iPhone, Dec 2026) no longer uses 0x05/0x09 for playback. Instead the last byte
/// of the message carries a flag, 0x10, that is set while media plays (screen on or locked) and clears on pause.
/// Both signals are accepted.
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

    public const byte TrailerPlayingFlag = 0x10;

    /// <summary>Is the phone playing media or on a call, per this message?</summary>
    public static bool TryGetPlaying(ReadOnlySpan<byte> data, out bool playing)
    {
        playing = false;
        int i = 0;
        while (i + 2 <= data.Length)
        {
            byte type = data[i];
            int len = data[i + 1];
            if (i + 2 + len > data.Length) return false;
            if (type == Type && len >= 1)
            {
                int action = data[i + 2] & 0x0F;
                bool trailerFlag = len >= 3 && (data[i + 1 + len] & TrailerPlayingFlag) != 0;
                playing = IsPlaying(action) || trailerFlag;
                return true;
            }
            i += 2 + len;
        }
        return false;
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
        public bool Action;
        public DateTimeOffset ActionSince;
        public DateTimeOffset LastSeen;
    }

    /// <summary>Returns true when this report changed the device's action code (worth logging).</summary>
    public bool Report(ulong address, bool playing, DateTimeOffset now)
    {
        if (!_devices.TryGetValue(address, out var s))
        {
            // iPhones rotate their Bluetooth address every few minutes. A "new" phone that is already playing is
            // almost always the same phone under a new address, so it hasn't just *started* playing: date it in the past.
            _devices[address] = new State { Action = playing, ActionSince = playing ? DateTimeOffset.MinValue : now, LastSeen = now };
            return true;
        }
        s.LastSeen = now;
        if (s.Action == playing) return false;
        s.Action = playing;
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
            if (s.Action && now - s.ActionSince >= _settle && (latest is null || s.ActionSince > latest))
                latest = s.ActionSince;
        }
        return latest;
    }
}
