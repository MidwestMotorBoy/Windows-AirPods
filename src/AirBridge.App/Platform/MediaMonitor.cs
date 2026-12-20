using AirBridge.Core;
using Windows.Media.Control;

namespace AirBridge.App.Platform;

/// <summary>
/// Reads the Windows "now playing" media sessions (the same ones the volume flyout shows: Spotify, browsers,
/// the Media Player app, and so on) and can pause or resume them for ear detection.
/// </summary>
public sealed class MediaMonitor
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private readonly List<string> _pausedByUs = new();

    public DateTimeOffset? LastActivity { get; private set; }

    public async Task StartAsync() => _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);

    public List<MediaSessionSample> Sample()
    {
        var result = new List<MediaSessionSample>();
        if (_manager is null) return result;
        foreach (var s in _manager.GetSessions())
        {
            var status = s.GetPlaybackInfo().PlaybackStatus;
            bool playing = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if (playing || status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                LastActivity = DateTimeOffset.Now;
            result.Add(new MediaSessionSample(s.SourceAppUserModelId, playing));
        }
        return result;
    }

    public async Task PauseAllAsync()
    {
        if (_manager is null) return;
        _pausedByUs.Clear();
        foreach (var s in _manager.GetSessions())
        {
            if (s.GetPlaybackInfo().PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) continue;
            if (await s.TryPauseAsync()) _pausedByUs.Add(s.SourceAppUserModelId);
        }
    }

    /// <summary>Resumes only what we paused, so we never start something you paused yourself.</summary>
    public async Task ResumePausedAsync()
    {
        if (_manager is null) return;
        foreach (var s in _manager.GetSessions())
            if (_pausedByUs.Contains(s.SourceAppUserModelId))
                await s.TryPlayAsync();
        _pausedByUs.Clear();
    }
}
