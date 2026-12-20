using AirBridge.Core;
using Xunit;

namespace AirBridge.Core.Tests;

/// <summary>
/// A tiny simulator: holds the "world" (buds, audio, user) and steps time through the classifier and engine,
/// so each test reads like the real-life situation it protects.
/// </summary>
internal sealed class World
{
    public readonly SwitchSettings Settings = new();
    public readonly AudioDemandClassifier Classifier;
    public readonly SwitchEngine Engine;
    public DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    public bool Left, Right, InCase;
    public bool BudsVisible = true;
    public bool Connected;
    public bool Locked;
    public DateTimeOffset LastInput;
    public readonly List<RenderSessionSample> Render = new();
    public readonly List<MediaSessionSample> Media = new();
    public readonly List<CaptureSessionSample> Capture = new();
    public DateTimeOffset? LastMediaActivity;
    public DateTimeOffset? PhonePlayingSince;
    public readonly List<EngineAction> Log = new();

    public World()
    {
        Classifier = new AudioDemandClassifier(Settings);
        Engine = new SwitchEngine(Settings);
        LastInput = Now;
    }

    public World WearBoth() { Left = Right = true; InCase = false; return this; }
    public World TakeOut() { Left = Right = false; InCase = false; return this; }

    public void UserTouchesPc() => LastInput = Now;

    /// <summary>Advance time in half-second ticks. Connect/disconnect actions take effect immediately.</summary>
    public List<EngineAction> Run(TimeSpan duration)
    {
        var actions = new List<EngineAction>();
        var end = Now + duration;
        while (Now < end)
        {
            Now += TimeSpan.FromMilliseconds(500);
            if (Media.Any(m => m.Playing)) LastMediaActivity = Now;
            var demand = Classifier.Update(new AudioObservation(Render, Media, Capture), Now);
            var input = new EngineInput(Now, BudsVisible ? Buds() : null, BudsVisible ? Now : null, Connected, demand,
                Media.Any(m => m.Playing), LastMediaActivity, Now - LastInput, Locked, PhonePlayingSince);
            foreach (var a in Engine.Evaluate(input))
            {
                actions.Add(a);
                Log.Add(a);
                if (a.Kind == ActionKind.Claim) Connected = true;
                if (a.Kind == ActionKind.Release) Connected = false;
                if (a.Kind == ActionKind.PauseMedia) SetMediaPlaying(false);
                if (a.Kind == ActionKind.ResumeMedia) SetMediaPlaying(true);
            }
        }
        return actions;
    }

    public List<EngineAction> Run(double seconds) => Run(TimeSpan.FromSeconds(seconds));

    public void PlayVideo(string app = "Chrome")
    {
        Media.RemoveAll(m => m.AppId == app);
        Media.Add(new MediaSessionSample(app, true));
        Render.RemoveAll(r => r.ProcessName == app);
        Render.Add(new RenderSessionSample(app, app, false, 0.3f));
    }

    public void SetMediaPlaying(bool playing)
    {
        for (int k = 0; k < Media.Count; k++) Media[k] = Media[k] with { Playing = playing };
        for (int k = 0; k < Render.Count; k++) if (!Render[k].IsSystemSounds) Render[k] = Render[k] with { Peak = playing ? 0.3f : 0f };
    }

    public void Ding(bool on)
    {
        Render.RemoveAll(r => r.IsSystemSounds);
        if (on) Render.Add(new RenderSessionSample("sys", "System Sounds", true, 0.5f));
    }

    private ProximityPairing Buds() => new(AppleModels.AirPodsPro3, Left, Right, InCase, InCase, 80, 80, 50, false, false, false);
}

public class Scenarios
{
    private static bool Claimed(IEnumerable<EngineAction> a) => a.Any(x => x.Kind == ActionKind.Claim);
    private static bool Released(IEnumerable<EngineAction> a) => a.Any(x => x.Kind == ActionKind.Release);

    [Fact]
    public void Windows_ding_does_not_steal_the_airpods_from_a_phone_movie()
    {
        var w = new World().WearBoth(); // watching a movie on the phone, AirPods in
        w.Run(30);
        w.UserTouchesPc();
        w.Ding(true);
        Assert.False(Claimed(w.Run(1.5)));
        w.Ding(false);
        Assert.False(Claimed(w.Run(30)));
    }

    [Fact]
    public void A_long_system_sound_still_never_claims()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.Ding(true); // e.g. a looping alarm from the system sounds session
        Assert.False(Claimed(w.Run(20)));
    }

    [Fact]
    public void A_short_app_sound_without_media_controls_does_not_claim()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.Render.Add(new RenderSessionSample("discord", "Discord", false, 0.4f)); // a message ping
        Assert.False(Claimed(w.Run(1.5)));
        w.Render.Clear();
        Assert.False(Claimed(w.Run(10)));
    }

    [Fact]
    public void Pressing_play_on_the_pc_claims_the_airpods()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        var actions = w.Run(3);
        Assert.True(Claimed(actions));
        Assert.True(w.Connected);
    }

    [Fact]
    public void Game_audio_without_media_controls_claims_after_it_is_sustained()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.Render.Add(new RenderSessionSample("game", "game.exe", false, 0.4f));
        Assert.False(Claimed(w.Run(2)));
        Assert.True(Claimed(w.Run(4)));
    }

    [Fact]
    public void Pc_media_does_not_claim_when_airpods_are_not_in_ears()
    {
        var w = new World().TakeOut();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        Assert.False(Claimed(w.Run(10)));
    }

    [Fact]
    public void Pc_media_does_not_claim_when_nobody_is_at_the_pc()
    {
        var w = new World().WearBoth();
        w.Run(120); // no input for two minutes: you're on the couch with the phone
        w.PlayVideo(); // an autoplaying tab
        Assert.False(Claimed(w.Run(10)));
    }

    [Fact]
    public void Locked_pc_never_claims()
    {
        var w = new World().WearBoth();
        w.Locked = true;
        w.UserTouchesPc();
        w.PlayVideo();
        Assert.False(Claimed(w.Run(10)));
    }

    [Fact]
    public void Putting_airpods_in_moves_pc_audio_over()
    {
        var w = new World().TakeOut();
        w.PlayVideo(); // PC is playing through speakers
        w.Run(60);
        w.WearBoth();
        w.UserTouchesPc();
        Assert.True(Claimed(w.Run(2)));
    }

    [Fact]
    public void Putting_airpods_in_with_a_paused_pc_video_also_moves_over()
    {
        var w = new World().TakeOut();
        w.PlayVideo();
        w.Run(5);
        w.SetMediaPlaying(false);
        w.Run(60);
        w.WearBoth();
        w.UserTouchesPc();
        Assert.True(Claimed(w.Run(2)));
    }

    [Fact]
    public void Putting_airpods_in_with_no_pc_audio_leaves_them_for_the_phone()
    {
        var w = new World().TakeOut();
        w.Run(60);
        w.WearBoth();
        w.UserTouchesPc();
        Assert.False(Claimed(w.Run(10)));
    }

    [Fact]
    public void Reseating_a_bud_is_not_a_put_on()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.SetMediaPlaying(false);
        w.Media.Add(new MediaSessionSample("Spotify", false));
        w.LastMediaActivity = w.Now; // PC media was paused recently
        w.Left = false;
        w.Right = false;
        w.Run(3); // fiddling with them
        w.WearBoth();
        w.UserTouchesPc();
        Assert.False(Claimed(w.Run(5)));
    }

    [Fact]
    public void After_the_phone_takes_them_back_old_pc_audio_does_not_ping_pong()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        Assert.True(Claimed(w.Run(3)));

        // You tap the AirPods on the iPhone: they leave the PC.
        w.Connected = false;
        for (int k = 0; k < 6; k++) { w.UserTouchesPc(); Assert.False(Claimed(w.Run(10))); }
    }

    [Fact]
    public void After_the_phone_takes_them_a_new_play_on_the_pc_takes_them_back()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        w.Connected = false;
        w.Run(20);

        w.SetMediaPlaying(false);
        w.Run(3);
        w.UserTouchesPc();
        w.SetMediaPlaying(true); // you hit play again on the PC
        Assert.True(Claimed(w.Run(3)));
    }

    [Fact]
    public void A_call_claims_quickly_and_is_never_released_for_idleness()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.Capture.Add(new CaptureSessionSample("Teams", true));
        w.Render.Add(new RenderSessionSample("teams", "Teams", false, 0f)); // call audio, silent at the moment
        Assert.True(Claimed(w.Run(1)));
        Assert.False(Released(w.Run(TimeSpan.FromMinutes(30))));
    }

    [Fact]
    public void Taking_airpods_out_pauses_and_putting_back_resumes()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);

        w.Left = false;
        var a = w.Run(1);
        Assert.Contains(a, x => x.Kind == ActionKind.PauseMedia);

        w.Left = true;
        a = w.Run(1);
        Assert.Contains(a, x => x.Kind == ActionKind.ResumeMedia);
    }

    [Fact]
    public void Airpods_back_in_case_releases_them_so_the_phone_can_connect()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        w.TakeOut();
        w.InCase = true;
        Assert.True(Released(w.Run(10)));
    }

    [Fact]
    public void Airpods_out_of_ears_for_a_minute_releases_them()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        w.TakeOut();
        Assert.False(Released(w.Run(30)));
        Assert.True(Released(w.Run(40)));
    }

    [Fact]
    public void Pc_lets_go_a_minute_after_its_audio_stops_even_while_you_use_it()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        w.SetMediaPlaying(false);
        for (int k = 0; k < 5; k++) { w.UserTouchesPc(); Assert.False(Released(w.Run(10))); }
        w.UserTouchesPc();
        Assert.True(Released(w.Run(15)));
    }

    [Fact]
    public void Airpods_reconnecting_to_the_pc_on_their_own_are_let_go_quickly()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.Connected = true; // Windows / the AirPods reconnected by themselves; nothing on the PC asked
        Assert.False(Released(w.Run(3)));
        Assert.True(Released(w.Run(5)));
    }

    [Fact]
    public void Self_reconnect_is_kept_if_the_pc_starts_playing()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.Connected = true;
        w.UserTouchesPc();
        w.PlayVideo();
        Assert.False(Released(w.Run(30)));
    }

    [Fact]
    public void Manual_connect_is_not_released_for_quiet()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.Engine.RequestClaim();
        w.Run(1);
        Assert.False(Released(w.Run(TimeSpan.FromMinutes(5))));
    }

    [Fact]
    public void Unknown_bud_state_does_not_claim_by_default()
    {
        var w = new World().WearBoth();
        w.BudsVisible = false;
        w.UserTouchesPc();
        w.PlayVideo();
        Assert.False(Claimed(w.Run(10)));
    }

    [Fact]
    public void Manual_connect_works_even_when_rules_say_no()
    {
        var w = new World().TakeOut();
        w.Engine.RequestClaim();
        Assert.True(Claimed(w.Run(1)));
    }

    [Fact]
    public void Manual_give_back_is_respected_until_new_audio()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        w.Engine.RequestRelease();
        Assert.True(Released(w.Run(1)));
        w.UserTouchesPc();
        Assert.False(Claimed(w.Run(30)));
    }

    [Fact]
    public void Snooze_stops_auto_claims()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.Engine.Snooze(w.Now.AddHours(1));
        w.UserTouchesPc();
        w.PlayVideo();
        Assert.False(Claimed(w.Run(10)));
    }

    [Fact]
    public void Phone_taking_them_mid_video_pauses_instead_of_blasting_the_speakers()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        w.Connected = false; // the iPhone took them
        var a = w.Run(0.5);
        Assert.Contains(a, x => x.Kind == ActionKind.PauseMedia);
        Assert.Contains(a, x => x.Kind == ActionKind.NotifyDisconnected);
    }

    [Fact]
    public void Connecting_mutes_the_other_outputs_up_front()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        Assert.Contains(w.Log, x => x.Kind == ActionKind.MuteOtherOutputs);
    }

    [Fact]
    public void Giving_back_while_playing_pauses_before_disconnecting()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        w.Engine.RequestRelease();
        var a = w.Run(0.5);
        int pause = a.FindIndex(x => x.Kind == ActionKind.PauseMedia);
        int release = a.FindIndex(x => x.Kind == ActionKind.Release);
        Assert.True(pause >= 0 && release > pause);
    }

    [Fact]
    public void Take_them_off_for_a_while_then_put_back_on_picks_up_where_you_left_off()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);

        w.TakeOut();
        Assert.Contains(w.Run(1), x => x.Kind == ActionKind.PauseMedia);
        Assert.Contains(w.Run(70), x => x.Kind == ActionKind.Release);

        w.WearBoth();
        w.UserTouchesPc();
        var a = w.Run(2);
        Assert.Contains(a, x => x.Kind == ActionKind.Claim);
        Assert.Contains(a, x => x.Kind == ActionKind.ResumeMedia);
    }

    [Fact]
    public void Turning_the_guard_off_disables_pause_and_mute()
    {
        var w = new World().WearBoth();
        w.Settings.GuardSpeakers = false;
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        w.Connected = false;
        w.Run(1);
        Assert.DoesNotContain(w.Log, x => x.Kind is ActionKind.MuteOtherOutputs or ActionKind.NotifyDisconnected or ActionKind.PauseMedia);
    }

    [Fact]
    public void An_app_only_listening_to_the_mic_is_not_a_call()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.Capture.Add(new CaptureSessionSample("claude", true)); // dictation / voice assistant
        Assert.False(Claimed(w.Run(10)));
    }

    [Fact]
    public void Iphone_starting_to_play_takes_the_airpods_from_a_playing_pc()
    {
        var w = new World().WearBoth();
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        Assert.True(w.Connected);

        w.PhonePlayingSince = w.Now; // you hit play on the iPhone
        var a = w.Run(0.5);
        Assert.Contains(a, x => x.Kind == ActionKind.PauseMedia);
        Assert.Contains(a, x => x.Kind == ActionKind.Release);

        // PC video (if it kept playing) must not grab them back while the phone plays.
        w.SetMediaPlaying(true);
        for (int k = 0; k < 6; k++) { w.UserTouchesPc(); Assert.False(Claimed(w.Run(10))); }
    }

    [Fact]
    public void Pressing_play_on_the_pc_after_the_phone_takes_them_back()
    {
        var w = new World().WearBoth();
        w.PhonePlayingSince = w.Now; // phone movie
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo(); // started after the phone: last one wins
        Assert.True(Claimed(w.Run(3)));
    }

    [Fact]
    public void Old_pc_audio_does_not_take_them_from_a_playing_phone()
    {
        var w = new World().WearBoth();
        w.PlayVideo(); // autoplay on the PC
        w.Run(2);
        w.PhonePlayingSince = w.Now;
        w.Run(30);
        w.UserTouchesPc();
        Assert.False(Claimed(w.Run(10)));
    }

    [Fact]
    public void Putting_airpods_in_while_the_phone_plays_leaves_them_on_the_phone()
    {
        var w = new World().TakeOut();
        w.PlayVideo();
        w.Run(5);
        w.SetMediaPlaying(false);
        w.Run(60);
        w.PhonePlayingSince = w.Now;
        w.Run(2);
        w.WearBoth();
        w.UserTouchesPc();
        Assert.False(Claimed(w.Run(5)));
    }

    [Fact]
    public void A_phone_that_was_already_playing_before_the_pc_took_them_does_not_cause_a_release()
    {
        var w = new World().WearBoth();
        w.PhonePlayingSince = w.Now;
        w.Run(30);
        w.UserTouchesPc();
        w.PlayVideo();
        w.Run(3);
        Assert.True(w.Connected);
        Assert.False(Released(w.Run(20)));
    }
}
