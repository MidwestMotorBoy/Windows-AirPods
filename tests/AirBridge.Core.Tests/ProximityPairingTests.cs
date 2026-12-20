using AirBridge.Core;
using Xunit;

namespace AirBridge.Core.Tests;

public class ProximityPairingTests
{
    private static byte[] Packet(byte status, byte battery, byte caseByte, byte lid, ushort model = AppleModels.AirPodsPro3)
    {
        var d = new byte[27];
        d[0] = 0x07; d[1] = 0x19; d[2] = 0x01;
        d[3] = (byte)(model & 0xFF); d[4] = (byte)(model >> 8);
        d[5] = status; d[6] = battery; d[7] = caseByte; d[8] = lid;
        return d;
    }

    [Fact]
    public void Parses_model_and_battery_from_left_broadcast()
    {
        // Left is broadcasting (0x20), left in ear (0x02), right in ear (0x08). Left 90%, right 70%, case 50%.
        var ok = ProximityPairing.TryParse(Packet(0x2A, 0x79, 0x05, 0x00), out var p);
        Assert.True(ok);
        Assert.Equal(AppleModels.AirPodsPro3, p!.ModelId);
        Assert.True(p.LeftInEar);
        Assert.True(p.RightInEar);
        Assert.Equal(90, p.LeftBatteryPercent);
        Assert.Equal(70, p.RightBatteryPercent);
        Assert.Equal(50, p.CaseBatteryPercent);
        Assert.True(p.LidOpen);
    }

    [Fact]
    public void Right_broadcast_swaps_sides()
    {
        // Right broadcasting (no 0x20), this (right) in ear, other (left) not.
        ProximityPairing.TryParse(Packet(0x02, 0x3F, 0x0F, 0x08), out var p);
        Assert.False(p!.LeftInEar);
        Assert.True(p.RightInEar);
        Assert.Null(p.RightBatteryPercent); // low nibble is the broadcaster (right): 0xF = unknown
        Assert.Equal(30, p.LeftBatteryPercent);
        Assert.Null(p.CaseBatteryPercent);
        Assert.False(p.LidOpen);
    }

    [Fact]
    public void Charging_bud_is_never_in_ear()
    {
        ProximityPairing.TryParse(Packet(0x2A, 0x55, 0x10 | 0x05, 0x00), out var p);
        Assert.False(p!.LeftInEar); // left is the broadcaster and is charging
        Assert.True(p.RightInEar);
    }

    [Fact]
    public void Rejects_other_apple_messages()
    {
        var d = Packet(0, 0, 0, 0);
        d[0] = 0x10; // Nearby Info
        Assert.False(ProximityPairing.TryParse(d, out _));
        Assert.False(ProximityPairing.TryParse(new byte[] { 0x07, 0x19 }, out _));
    }
}
