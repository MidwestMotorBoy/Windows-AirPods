namespace AirBridge.Core;

/// <summary>How much the PC currently "wants" the AirPods.</summary>
public enum DemandLevel
{
    /// <summary>Nothing audible.</summary>
    None = 0,
    /// <summary>Something is making noise, but not for long enough to count (alerts, notification dings).</summary>
    Transient = 1,
    /// <summary>Real playback: a media session is playing, or an app has been audible for a sustained time.</summary>
    Media = 2,
    /// <summary>A call or voice chat: something is capturing the microphone.</summary>
    Call = 3,
}

/// <param name="StartedAt">When the current Media/Call demand began. Used to tell a fresh "play" from old audio.</param>
public sealed record Demand(DemandLevel Level, DateTimeOffset? StartedAt, string? Source)
{
    public static readonly Demand None = new(DemandLevel.None, null, null);
}

/// <summary>One render (playback) audio session as seen by WASAPI.</summary>
public sealed record RenderSessionSample(string SessionKey, string ProcessName, bool IsSystemSounds, float Peak);

/// <summary>One media session as seen by the Windows media controls (the "now playing" flyout).</summary>
public sealed record MediaSessionSample(string AppId, bool Playing);

/// <summary>One capture (microphone) session.</summary>
public sealed record CaptureSessionSample(string ProcessName, bool Active);

public sealed record AudioObservation(
    IReadOnlyList<RenderSessionSample> Render,
    IReadOnlyList<MediaSessionSample> Media,
    IReadOnlyList<CaptureSessionSample> Capture);

/// <summary>
/// Turns raw audio observations into a <see cref="Demand"/>. The point of this class is the user's
/// rule: a single Windows ding must never steal the AirPods. Only sustained playback, an explicit
/// "play" in a media app, or a call count.
/// </summary>
public sealed class AudioDemandClassifier
{
    private readonly SwitchSettings _settings;
    private readonly Dictionary<string, (DateTimeOffset AudibleSince, DateTimeOffset LastAudible)> _render = new();
    private readonly Dictionary<string, DateTimeOffset> _mediaPlayingSince = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _callSince;

    public AudioDemandClassifier(SwitchSettings settings) => _settings = settings;

    public Demand Update(AudioObservation obs, DateTimeOffset now)
    {
        // Calls first: an app holding the microphone *and* playing (or ready to play) sound is a call or
        // voice chat. Mic-only use (dictation, voice assistants listening) doesn't count.
        var call = obs.Capture.FirstOrDefault(c => c.Active && !IsIgnored(c.ProcessName, _settings.IgnoredCaptureApps) &&
            obs.Render.Any(r => !r.IsSystemSounds && string.Equals(r.ProcessName, c.ProcessName, StringComparison.OrdinalIgnoreCase)));
        if (call is not null)
        {
            _callSince ??= now;
            UpdateMedia(obs, now);
            UpdateRender(obs, now);
            return new Demand(DemandLevel.Call, _callSince, call.ProcessName);
        }
        _callSince = null;

        // An app that reports "Playing" to the Windows media controls is an explicit user play.
        var playing = UpdateMedia(obs, now);
        var sustained = UpdateRender(obs, now);

        var mediaSource = playing.OrderBy(p => p.Since).FirstOrDefault();
        if (mediaSource.AppId is not null && now - mediaSource.Since >= _settings.MediaPlayDebounce)
            return new Demand(DemandLevel.Media, mediaSource.Since, mediaSource.AppId);

        if (sustained.Process is not null)
            return new Demand(DemandLevel.Media, sustained.Since, sustained.Process);

        bool anyAudible = obs.Render.Any(r => r.Peak >= _settings.AudiblePeakThreshold);
        return anyAudible || mediaSource.AppId is not null
            ? new Demand(DemandLevel.Transient, null, null)
            : Demand.None;
    }

    private List<(string AppId, DateTimeOffset Since)> UpdateMedia(AudioObservation obs, DateTimeOffset now)
    {
        var result = new List<(string, DateTimeOffset)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in obs.Media)
        {
            if (!m.Playing || IsIgnored(m.AppId, _settings.IgnoredRenderApps)) continue;
            seen.Add(m.AppId);
            if (!_mediaPlayingSince.TryGetValue(m.AppId, out var since))
                _mediaPlayingSince[m.AppId] = since = now;
            result.Add((m.AppId, since));
        }
        foreach (var key in _mediaPlayingSince.Keys.Where(k => !seen.Contains(k)).ToList())
            _mediaPlayingSince.Remove(key);
        return result;
    }

    private (string? Process, DateTimeOffset Since) UpdateRender(AudioObservation obs, DateTimeOffset now)
    {
        (string? Process, DateTimeOffset Since) best = (null, default);
        var seen = new HashSet<string>();
        foreach (var r in obs.Render)
        {
            // System sounds (dings, alerts, the volume blip) never count.
            if (r.IsSystemSounds || IsIgnored(r.ProcessName, _settings.IgnoredRenderApps)) continue;
            seen.Add(r.SessionKey);

            bool audible = r.Peak >= _settings.AudiblePeakThreshold;
            if (_render.TryGetValue(r.SessionKey, out var state))
            {
                if (audible)
                    state = (state.AudibleSince, now);
                else if (now - state.LastAudible > _settings.SilenceGap)
                {
                    _render.Remove(r.SessionKey);
                    continue;
                }
                _render[r.SessionKey] = state;
            }
            else if (audible)
            {
                _render[r.SessionKey] = state = (now, now);
            }
            else continue;

            if (now - state.AudibleSince >= _settings.SustainedAudioDuration &&
                (best.Process is null || state.AudibleSince < best.Since))
                best = (r.ProcessName, state.AudibleSince);
        }
        foreach (var key in _render.Keys.Where(k => !seen.Contains(k)).ToList())
            _render.Remove(key);
        return best;
    }

    private static bool IsIgnored(string name, IReadOnlyCollection<string> list) =>
        list.Any(i => name.Contains(i, StringComparison.OrdinalIgnoreCase));
}
