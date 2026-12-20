namespace AirBridge.Core;

/// <summary>Known Apple audio model ids as they appear in the proximity pairing advertisement.</summary>
public static class AppleModels
{
    public const ushort AirPodsPro = 0x200E;
    public const ushort AirPodsPro2 = 0x2014;
    public const ushort AirPodsPro2UsbC = 0x2024;
    public const ushort AirPodsPro3 = 0x2027;

    public static string Name(ushort id) => id switch
    {
        0x2002 => "AirPods (1st gen)",
        0x200F => "AirPods (2nd gen)",
        0x2013 => "AirPods (3rd gen)",
        0x2019 => "AirPods 4",
        0x201B => "AirPods 4 (ANC)",
        AirPodsPro => "AirPods Pro",
        AirPodsPro2 => "AirPods Pro 2",
        AirPodsPro2UsbC => "AirPods Pro 2 (USB-C)",
        AirPodsPro3 => "AirPods Pro 3",
        0x200A => "AirPods Max",
        0x201F or 0x202D => "AirPods Max (USB-C)",
        _ => $"Unknown (0x{id:X4})",
    };
}

/// <summary>
/// Decoded Apple "proximity pairing" BLE advertisement (Apple manufacturer data, company id 0x004C,
/// message type 0x07). This is the unencrypted status every AirPods broadcasts. It carries battery,
/// charging, lid and in-ear state, and can be read on Windows with no driver and no pairing.
///
/// Layout (data after the 0x004C company id, 27 bytes):
///   [0] 0x07 type   [1] 0x19 remaining length   [2] unknown
///   [3..4] model id, little endian
///   [5] status: bit1 this bud in ear, bit2 both in case, bit3 other bud in ear, bit5 broadcaster is left
///   [6] battery: low nibble this bud, high nibble other bud (0..10 = 0..100%, else unknown)
///   [7] low nibble case battery, bit4 this bud charging, bit5 other bud charging, bit6 case charging
///   [8] lid: bits0-2 open/close counter, bit3 lid closed
///   [9] color   [10] unknown   [11..26] encrypted payload
/// Field meanings follow the reverse engineering in AirPodsDesktop (SpriteOvO/AirPodsDesktop).
/// </summary>
public sealed record ProximityPairing(
    ushort ModelId,
    bool LeftInEar,
    bool RightInEar,
    bool BothInCase,
    bool LidOpen,
    int? LeftBatteryPercent,
    int? RightBatteryPercent,
    int? CaseBatteryPercent,
    bool LeftCharging,
    bool RightCharging,
    bool CaseCharging)
{
    public const ushort AppleCompanyId = 0x004C;
    public const int Length = 27;

    public bool AnyInEar => LeftInEar || RightInEar;
    public bool BothInEar => LeftInEar && RightInEar;

    public static bool TryParse(ReadOnlySpan<byte> data, out ProximityPairing? result)
    {
        result = null;
        if (data.Length != Length || data[0] != 0x07 || data[1] != Length - 2)
            return false;

        ushort model = (ushort)(data[3] | (data[4] << 8));
        byte status = data[5];
        bool thisInEar = (status & 0x02) != 0;
        bool bothInCase = (status & 0x04) != 0;
        bool otherInEar = (status & 0x08) != 0;
        bool broadcasterIsLeft = (status & 0x20) != 0;

        int? thisBattery = Battery(data[6] & 0x0F);
        int? otherBattery = Battery(data[6] >> 4);
        int? caseBattery = Battery(data[7] & 0x0F);
        bool thisCharging = (data[7] & 0x10) != 0;
        bool otherCharging = (data[7] & 0x20) != 0;
        bool caseCharging = (data[7] & 0x40) != 0;
        bool lidClosed = (data[8] & 0x08) != 0;

        // A charging bud can report a stale in-ear bit, so a charging bud is never in an ear.
        bool leftInEar = broadcasterIsLeft ? thisInEar && !thisCharging : otherInEar && !otherCharging;
        bool rightInEar = broadcasterIsLeft ? otherInEar && !otherCharging : thisInEar && !thisCharging;

        result = new ProximityPairing(
            model,
            leftInEar,
            rightInEar,
            bothInCase,
            !lidClosed,
            broadcasterIsLeft ? thisBattery : otherBattery,
            broadcasterIsLeft ? otherBattery : thisBattery,
            caseBattery,
            broadcasterIsLeft ? thisCharging : otherCharging,
            broadcasterIsLeft ? otherCharging : thisCharging,
            caseCharging);
        return true;
    }

    private static int? Battery(int nibble) => nibble <= 10 ? nibble * 10 : null;
}
