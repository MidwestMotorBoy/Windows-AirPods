using AirBridge.Core;
using Xunit;

namespace AirBridge.Core.Tests;

public class NearbyInfoTests
{
    [Fact]
    public void Finds_action_code_among_other_apple_messages()
    {
        // Handoff (0x0C, 2 bytes payload) followed by Nearby Info (0x10) with status 0x3 / action 0x5.
        var data = new byte[] { 0x0C, 0x02, 0xAA, 0xBB, 0x10, 0x05, 0x35, 0x1C, 0x01, 0x02, 0x03 };
        Assert.True(NearbyInfo.TryGetActionCode(data, out int code));
        Assert.Equal(NearbyInfo.AudioLocked, code);
        Assert.True(NearbyInfo.IsPlaying(code));
    }

    [Theory]
    // Captured from a real iPhone (auth tag bytes kept as seen).
    [InlineData("1007771F8A295AFA28", false)] // screen on, nothing playing
    [InlineData("10077B1F8A295AFA58", true)]  // screen on, music playing
    [InlineData("1007331F8A295AFA18", true)]  // locked, music playing
    [InlineData("1007331F8A295AFA28", false)] // locked, paused
    public void Reads_playing_flag_from_current_ios(string hex, bool playing)
    {
        Assert.True(NearbyInfo.TryGetPlaying(Convert.FromHexString(hex), out bool p));
        Assert.Equal(playing, p);
    }

    [Fact]
    public void Ignores_data_without_nearby_info()
    {
        Assert.False(NearbyInfo.TryGetActionCode(new byte[] { 0x07, 0x02, 0x00, 0x00 }, out _));
        Assert.False(NearbyInfo.TryGetActionCode(new byte[] { 0x10, 0x09 }, out _)); // truncated
    }

    [Fact]
    public void Tracker_needs_the_state_to_settle_and_forgets_silent_phones()
    {
        var t = new PhoneActivityTracker();
        var now = DateTimeOffset.Now;
        t.Report(1, false, now);
        t.Report(1, true, now.AddSeconds(1));
        Assert.Null(t.PlayingSince(now.AddSeconds(1.5)));
        Assert.Equal(now.AddSeconds(1), t.PlayingSince(now.AddSeconds(3)));
        Assert.Null(t.PlayingSince(now.AddSeconds(20)));
    }

    [Fact]
    public void Address_rotation_mid_song_is_not_a_new_play()
    {
        var t = new PhoneActivityTracker();
        var now = DateTimeOffset.Now;
        t.Report(2, true, now); // first seen already playing
        Assert.Equal(DateTimeOffset.MinValue, t.PlayingSince(now.AddSeconds(3)));
    }
}
