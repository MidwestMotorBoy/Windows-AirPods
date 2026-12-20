namespace AirBridge.Core;

/// <summary>Every threshold the switching rules use. Defaults are starting points to tune on real hardware.</summary>
public sealed class SwitchSettings
{
    // ----- Audio demand -----

    /// <summary>Peak meter level (0..1) above which a session counts as audible.</summary>
    public float AudiblePeakThreshold { get; set; } = 0.01f;

    /// <summary>How long a non-media app must stay audible before it counts as real playback.</summary>
    public TimeSpan SustainedAudioDuration { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>Quiet gaps shorter than this don't reset "audible since" (song gaps, video dialog pauses).</summary>
    public TimeSpan SilenceGap { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>A media app must report Playing this long before it counts (filters play/pause flicker).</summary>
    public TimeSpan MediaPlayDebounce { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Apps whose playback never claims the AirPods (substring match on process or app id).</summary>
    public List<string> IgnoredRenderApps { get; set; } = new();

    /// <summary>Apps whose microphone use is not a call (substring match).</summary>
    public List<string> IgnoredCaptureApps { get; set; } = new();

    // ----- Claiming -----

    /// <summary>If true, never claim unless the AirPods' own in-ear sensors say they're being worn.</summary>
    public bool RequireInEar { get; set; } = true;

    /// <summary>In-ear readings older than this are treated as unknown.</summary>
    public TimeSpan BudStateMaxAge { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>The user must have touched the keyboard or mouse this recently for media to claim.</summary>
    public TimeSpan UserActiveWindow { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>Same as <see cref="UserActiveWindow"/>, for calls (you may be listening, not typing).</summary>
    public TimeSpan CallUserActiveWindow { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>After another device takes the AirPods, only audio that started after that moment can claim them back.</summary>
    public TimeSpan YieldWindow { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Minimum time between connection attempts.</summary>
    public TimeSpan ClaimRetryInterval { get; set; } = TimeSpan.FromSeconds(15);

    // ----- Put-on (ear detection) handoff -----

    /// <summary>Putting the AirPods in moves PC audio over to them.</summary>
    public bool ClaimOnPutOn { get; set; } = true;

    /// <summary>Buds must have been out at least this long, so re-seating a bud is not a "put on".</summary>
    public TimeSpan PutOnMinOutTime { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>For a put-on to claim, the user must have used the PC this recently.</summary>
    public TimeSpan PutOnUserActiveWindow { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>A put-on also claims when PC media was playing or paused this recently, even if quiet right now.</summary>
    public TimeSpan PutOnRecentMediaWindow { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>If true, a put-on claims even when the PC has no audio. Off by default: it would take the AirPods from a phone movie.</summary>
    public bool ClaimOnPutOnWithoutAudio { get; set; } = false;

    // ----- Releasing -----

    /// <summary>Disconnect from the PC when both buds have been out of ear this long, so the phone can have them.</summary>
    public TimeSpan ReleaseWhenOutOfEarAfter { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Disconnect when both buds are back in the case this long.</summary>
    public TimeSpan ReleaseWhenInCaseAfter { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Disconnect when nothing on the PC has played for this long, even if you're still using it.
    /// The iPhone can't take AirPods from a non-Apple device on its own, so the PC has to let go
    /// for the phone to get them back without you tapping anything.
    /// </summary>
    public TimeSpan ReleaseWhenQuietAfter { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The AirPods (or Windows) sometimes reconnect to the PC by themselves, e.g. when they come out of the case,
    /// because the PC was the last device they used. If nothing on the PC needs them within this time, let go.
    /// </summary>
    public TimeSpan UnrequestedConnectGrace { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Disconnect when the PC has been locked this long (unless on a call).</summary>
    public TimeSpan ReleaseWhenLockedAfter { get; set; } = TimeSpan.FromMinutes(2);

    // ----- iPhone -----

    /// <summary>
    /// Hand the AirPods back when a nearby iPhone starts playing (read from its Bluetooth broadcast),
    /// and don't take them for older PC audio while the phone plays. Whoever started last wins.
    /// </summary>
    public bool YieldToPhone { get; set; } = true;

    // ----- No loud surprises -----

    /// <summary>
    /// Mute the speakers while the AirPods are the PC's output, and pause media whenever the AirPods leave
    /// (released by us, taken by the phone, battery died). Nothing ever jumps to the speakers.
    /// </summary>
    public bool GuardSpeakers { get; set; } = true;

    /// <summary>Keep the PC's own microphone as default, so music doesn't drop to call quality whenever an app opens the mic.</summary>
    public bool KeepPcMicrophone { get; set; } = true;

    // ----- Ear detection playback -----

    /// <summary>Pause PC media when a bud is taken out; resume when it goes back in.</summary>
    public bool AutoPauseOnRemove { get; set; } = true;

    /// <summary>Only resume if the bud went back in within this time.</summary>
    public TimeSpan AutoResumeWindow { get; set; } = TimeSpan.FromMinutes(3);
}
