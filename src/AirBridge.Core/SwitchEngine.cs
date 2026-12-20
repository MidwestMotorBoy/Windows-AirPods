namespace AirBridge.Core;

/// <summary>Everything the engine needs to know, sampled about twice a second.</summary>
/// <param name="Buds">Latest decoded advertisement from the user's AirPods, or null if none seen yet.</param>
/// <param name="BudsSeenAt">When <paramref name="Buds"/> was received.</param>
/// <param name="ConnectedToPc">True when the AirPods' audio link to this PC is up.</param>
/// <param name="PcMediaPlaying">Some media app on the PC reports Playing.</param>
/// <param name="LastPcMediaActivity">Last time any media app was playing or paused (a paused video counts as "recent media").</param>
/// <param name="SinceUserInput">Time since the last keyboard or mouse input on this PC.</param>
/// <param name="PhonePlayingSince">When a nearby iPhone started playing audio/video or a call, null if none is.</param>
public sealed record EngineInput(
    DateTimeOffset Now,
    ProximityPairing? Buds,
    DateTimeOffset? BudsSeenAt,
    bool ConnectedToPc,
    Demand Demand,
    bool PcMediaPlaying,
    DateTimeOffset? LastPcMediaActivity,
    TimeSpan SinceUserInput,
    bool SessionLocked,
    DateTimeOffset? PhonePlayingSince = null);

public enum ActionKind
{
    Claim,
    Release,
    PauseMedia,
    ResumeMedia,
    /// <summary>
    /// The AirPods just became the PC's output: mute every other output (speakers, monitor) now, while
    /// they're unused. When the AirPods leave, Windows falls back to an output that is already muted,
    /// so nothing can blast out of the speakers in the gap before we react.
    /// </summary>
    MuteOtherOutputs,
    /// <summary>The AirPods left the PC: tell the user the speakers are muted and how to unmute.</summary>
    NotifyDisconnected,
}

public sealed record EngineAction(ActionKind Kind, string Reason);

public enum WearState { Unknown, InEar, OutOfEar, InCase }

/// <summary>
/// The switching rules. Pure logic: no Windows calls, so every rule is unit tested.
/// Call <see cref="Evaluate"/> on every tick and perform the actions it returns.
/// </summary>
public sealed class SwitchEngine
{
    private readonly SwitchSettings _s;

    private WearState _wear = WearState.Unknown;
    private int _budsInEar;
    private DateTimeOffset? _notInEarSince;
    private DateTimeOffset? _inCaseSince;
    private DateTimeOffset? _putOnAt;

    private bool _wasConnected;
    private DateTimeOffset? _releaseRequestedAt;
    private DateTimeOffset? _yieldedAt;
    private DateTimeOffset? _lastClaimAttempt;
    private DateTimeOffset? _lockedSince;
    private DateTimeOffset _lastAudioAt = DateTimeOffset.MinValue;
    private DateTimeOffset? _unrequestedSince;
    private DateTimeOffset? _manualHoldUntil;
    private DateTimeOffset _connectedAt;
    private DateTimeOffset? _phoneStartHandled;
    private DateTimeOffset? _pausedByUsAt;
    private DateTimeOffset? _snoozeUntil;
    private bool _manualClaim;
    private bool _manualRelease;
    private bool _lastClaimWasPutOn;

    public SwitchEngine(SwitchSettings settings) => _s = settings;

    public WearState Wear => _wear;
    public string LastDecision { get; private set; } = "Starting";
    public bool IsSnoozed(DateTimeOffset now) => _snoozeUntil is { } u && now < u;

    /// <summary>User picked "Connect now": skip the automatic gates once.</summary>
    public void RequestClaim() => _manualClaim = true;

    /// <summary>User picked "Give back": disconnect, and don't auto-claim again until new audio starts.</summary>
    public void RequestRelease() => _manualRelease = true;

    /// <summary>Pause automatic claiming (manual connect still works). Releasing on removal keeps working.</summary>
    public void Snooze(DateTimeOffset until) => _snoozeUntil = until;
    public void Unsnooze() => _snoozeUntil = null;

    public IReadOnlyList<EngineAction> Evaluate(EngineInput i)
    {
        var actions = new List<EngineAction>();
        var now = i.Now;

        int previousInEar = _budsInEar;
        TrackWear(i);
        TrackConnection(i, actions);
        _lockedSince = i.SessionLocked ? _lockedSince ?? now : null;
        if (i.Demand.Level >= DemandLevel.Media)
        {
            _lastAudioAt = now;
            _unrequestedSince = null; // the PC does need them after all
        }

        // ----- Manual commands win over everything -----
        if (_manualRelease)
        {
            _manualRelease = false;
            _manualClaim = false;
            if (i.ConnectedToPc)
            {
                _yieldedAt = now;
                return Release(actions, now, "You chose to give the AirPods back", i.PcMediaPlaying);
            }
        }
        if (_manualClaim)
        {
            _manualClaim = false;
            if (!i.ConnectedToPc)
            {
                _yieldedAt = null;
                _manualHoldUntil = now + TimeSpan.FromMinutes(10); // you asked for them: don't let go just because it's quiet
                return Claim(actions, now, "You chose Connect now");
            }
        }

        if (i.ConnectedToPc)
        {
            EarDetectionPlayback(i, previousInEar, actions);
            if (PhoneTookOver(i))
            {
                _yieldedAt = now; // don't grab them back for PC audio that was already playing
                return Release(actions, now, "Your iPhone started playing", i.PcMediaPlaying);
            }
            var release = ReleaseReason(i);
            if (release is not null)
                Release(actions, now, release, i.PcMediaPlaying);
            else
                LastDecision = "Connected to this PC";
        }
        else
        {
            var claim = ClaimReason(i, out var blocked);
            if (claim is not null)
                Claim(actions, now, claim);
            else
                LastDecision = blocked;
        }
        return actions;
    }

    // ---------------------------------------------------------------- wear tracking

    private void TrackWear(EngineInput i)
    {
        var now = i.Now;
        bool fresh = i.Buds is not null && i.BudsSeenAt is { } seen && now - seen <= _s.BudStateMaxAge;
        if (!fresh)
        {
            _wear = WearState.Unknown;
            return;
        }

        var b = i.Buds!;
        int inEar = (b.LeftInEar ? 1 : 0) + (b.RightInEar ? 1 : 0);
        var wear = inEar > 0 ? WearState.InEar : b.BothInCase ? WearState.InCase : WearState.OutOfEar;

        if (inEar > 0 && _budsInEar == 0)
        {
            // Out -> in. Only a "put on" if they were out long enough; re-seating a bud doesn't count.
            // Coming from Unknown (app just started) is not a put-on either.
            if (_wear != WearState.Unknown && _notInEarSince is { } outSince && now - outSince >= _s.PutOnMinOutTime)
                _putOnAt = now;
            _notInEarSince = null;
        }
        else if (inEar == 0 && (_budsInEar > 0 || _notInEarSince is null))
        {
            _notInEarSince = now;
        }

        _inCaseSince = wear == WearState.InCase ? _inCaseSince ?? now : null;
        _budsInEar = inEar;
        _wear = wear;
    }

    private void TrackConnection(EngineInput i, List<EngineAction> actions)
    {
        var now = i.Now;
        if (_wasConnected && !i.ConnectedToPc)
        {
            // We didn't ask for this disconnect, so another device (the phone) took the AirPods,
            // or the user disconnected them. Either way: back off.
            if (_releaseRequestedAt is null)
                _yieldedAt = now;
            _releaseRequestedAt = null;

            // Whatever was playing would now come out of the speakers. Stop it.
            if (_s.GuardSpeakers)
            {
                if (i.PcMediaPlaying)
                {
                    _pausedByUsAt ??= now;
                    actions.Add(new EngineAction(ActionKind.PauseMedia, "AirPods left the PC"));
                }
                actions.Add(new EngineAction(ActionKind.NotifyDisconnected, "AirPods left the PC"));
            }
        }
        if (!_wasConnected && i.ConnectedToPc)
        {
            // Did we ask for this? If not, the AirPods or Windows reconnected on their own.
            bool requested = _lastClaimAttempt is { } c && now - c < TimeSpan.FromSeconds(30);
            _unrequestedSince = requested || i.Demand.Level >= DemandLevel.Media ? null : now;
            _lastAudioAt = now; // the quiet timer starts at connect
            _connectedAt = now;
            _lastClaimAttempt = null;
            _putOnAt = null;
            if (_s.GuardSpeakers)
                actions.Add(new EngineAction(ActionKind.MuteOtherOutputs, "AirPods are now the PC's output"));

            // Put them back on to pick up where you left off, like on an iPhone. Only for a put-on:
            // a claim for new audio means you've already started something else.
            if (_pausedByUsAt is { } paused && _lastClaimWasPutOn && now - paused <= _s.AutoResumeWindow && !i.PcMediaPlaying)
                actions.Add(new EngineAction(ActionKind.ResumeMedia, "AirPods are back on"));
            _pausedByUsAt = null;
        }
        _wasConnected = i.ConnectedToPc;
    }

    // ---------------------------------------------------------------- claiming

    private string? ClaimReason(EngineInput i, out string blocked)
    {
        var now = i.Now;
        blocked = "";

        if (_putOnAt is { } p && now - p > TimeSpan.FromSeconds(15))
            _putOnAt = null; // a put-on is a moment, not a standing permission

        if (i.SessionLocked) { blocked = "Waiting: PC is locked"; return null; }
        if (_lastClaimAttempt is { } last && now - last < _s.ClaimRetryInterval) { blocked = "Waiting: just tried to connect"; return null; }

        if (_wear is WearState.OutOfEar or WearState.InCase) { blocked = "Waiting: AirPods aren't in your ears"; return null; }
        if (_wear == WearState.Unknown && _s.RequireInEar) { blocked = "Waiting: can't see the AirPods' sensors"; return null; }

        // Whoever started playing last gets the AirPods, like between Apple devices.
        var phone = _s.YieldToPhone ? i.PhonePlayingSince : null;

        // 1. Put-on: you just put the AirPods in while using the PC. If the phone is playing, it wins.
        if (_putOnAt is not null && _s.ClaimOnPutOn && i.SinceUserInput <= _s.PutOnUserActiveWindow && phone is null)
        {
            bool pcHasAudio = i.Demand.Level >= DemandLevel.Media ||
                              (i.LastPcMediaActivity is { } m && now - m <= _s.PutOnRecentMediaWindow);
            if (pcHasAudio || _s.ClaimOnPutOnWithoutAudio)
            {
                _putOnAt = null;
                _yieldedAt = null; // putting them on at the PC is a fresh decision
                _lastClaimWasPutOn = true;
                return "You put the AirPods in while using the PC";
            }
        }

        if (IsSnoozed(now)) { blocked = "Auto-switching is paused"; return null; }

        if (phone is { } phoneSince && i.Demand.Level >= DemandLevel.Media && !(i.Demand.StartedAt > phoneSince))
        {
            blocked = "Waiting: your iPhone is playing; start something new on the PC to take them";
            return null;
        }

        // 2. Calls and real media. Transient sounds (dings) never get here.
        switch (i.Demand.Level)
        {
            case DemandLevel.Call when i.SinceUserInput <= _s.CallUserActiveWindow:
                if (!Yielded(i.Demand, now, out blocked)) return $"Call or voice chat in {i.Demand.Source}";
                return null;
            case DemandLevel.Media when i.SinceUserInput <= _s.UserActiveWindow:
                if (!Yielded(i.Demand, now, out blocked)) return $"Playback started in {i.Demand.Source}";
                return null;
            case DemandLevel.Media or DemandLevel.Call:
                blocked = "Waiting: PC audio is playing but you aren't at the PC";
                return null;
            case DemandLevel.Transient:
                blocked = "Ignoring a short sound";
                return null;
            default:
                blocked = "Idle: nothing on the PC needs audio";
                return null;
        }
    }

    /// <summary>
    /// After another device takes the AirPods, audio that was already going on the PC must not grab them
    /// back (that's the ping-pong between phone and PC). Only audio that started after the handoff can.
    /// </summary>
    private bool Yielded(Demand d, DateTimeOffset now, out string blocked)
    {
        blocked = "";
        if (_yieldedAt is not { } y) return false;
        if (now - y > _s.YieldWindow) { _yieldedAt = null; return false; }
        if (d.StartedAt is { } started && started > y) return false;
        blocked = "Waiting: another device took the AirPods; start something new on the PC to take them back";
        return true;
    }

    private IReadOnlyList<EngineAction> Claim(List<EngineAction> actions, DateTimeOffset now, string reason)
    {
        if (!reason.StartsWith("You put", StringComparison.Ordinal)) _lastClaimWasPutOn = false;
        _lastClaimAttempt = now;
        LastDecision = "Connecting: " + reason;
        actions.Add(new EngineAction(ActionKind.Claim, reason));
        return actions;
    }

    // ---------------------------------------------------------------- releasing

    /// <summary>A nearby iPhone started playing after the PC got the AirPods and after the PC's own audio started.</summary>
    private bool PhoneTookOver(EngineInput i)
    {
        if (!_s.YieldToPhone || i.PhonePlayingSince is not { } p) return false;
        if (_phoneStartHandled == p) return false;
        if (p <= _connectedAt) return false;
        if (i.Demand.StartedAt is { } pc && pc >= p) return false;
        _phoneStartHandled = p;
        return true;
    }

    private string? ReleaseReason(EngineInput i)
    {
        var now = i.Now;
        if (_releaseRequestedAt is { } r && now - r < TimeSpan.FromSeconds(30)) return null;
        if (i.Demand.Level == DemandLevel.Call) return null; // never drop a call

        if (_inCaseSince is { } c && now - c >= _s.ReleaseWhenInCaseAfter)
            return "AirPods are back in the case";
        if (_wear == WearState.OutOfEar && _notInEarSince is { } o && now - o >= _s.ReleaseWhenOutOfEarAfter)
            return "AirPods have been out of your ears";
        if (_lockedSince is { } l && now - l >= _s.ReleaseWhenLockedAfter && i.Demand.Level < DemandLevel.Media)
            return "PC is locked";
        if (_unrequestedSince is { } u && now - u >= _s.UnrequestedConnectGrace)
        {
            _unrequestedSince = null;
            return "AirPods connected to the PC on their own, and nothing here needs them";
        }
        if (now - _lastAudioAt >= _s.ReleaseWhenQuietAfter && !(_manualHoldUntil is { } h && now < h))
            return "Nothing has played on the PC for a while";
        return null;
    }

    private IReadOnlyList<EngineAction> Release(List<EngineAction> actions, DateTimeOffset now, string reason, bool mediaPlaying)
    {
        // Pause before disconnecting, so the music stops in your ears rather than moving to the speakers.
        if (mediaPlaying && _s.GuardSpeakers)
        {
            _pausedByUsAt ??= now;
            actions.Add(new EngineAction(ActionKind.PauseMedia, "Releasing the AirPods"));
        }
        _releaseRequestedAt = now;
        LastDecision = "Releasing: " + reason;
        actions.Add(new EngineAction(ActionKind.Release, reason));
        return actions;
    }

    // ---------------------------------------------------------------- ear detection

    private void EarDetectionPlayback(EngineInput i, int previousInEar, List<EngineAction> actions)
    {
        if (!_s.AutoPauseOnRemove || _wear == WearState.Unknown) return;
        var now = i.Now;

        if (_budsInEar < previousInEar && i.PcMediaPlaying && _pausedByUsAt is null)
        {
            _pausedByUsAt = now;
            actions.Add(new EngineAction(ActionKind.PauseMedia, "An AirPod was taken out"));
        }
        else if (_pausedByUsAt is { } paused && _budsInEar > previousInEar)
        {
            _pausedByUsAt = null;
            if (now - paused <= _s.AutoResumeWindow && !i.PcMediaPlaying)
                actions.Add(new EngineAction(ActionKind.ResumeMedia, "AirPod is back in"));
        }
    }
}
