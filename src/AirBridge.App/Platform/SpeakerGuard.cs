using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AirBridge.App.Platform;

/// <summary>
/// Makes sure taking the AirPods away from the PC never blasts audio from the speakers.
///
/// While the AirPods are the PC's output, every other output is muted (they're unused, so you can't tell).
/// When the AirPods disconnect, Windows falls back to an output that's already muted. Pressing a volume key
/// unmutes it the normal Windows way, or use the tray / notification.
/// </summary>
public sealed class SpeakerGuard : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly HashSet<string> _mutedByUs = new();
    private readonly SynchronizationContext _ui;

    /// <summary>Raised on the UI thread the moment any output appears, disappears, or the default changes.</summary>
    public event Action? DevicesChanged;

    public SpeakerGuard(SynchronizationContext ui)
    {
        _ui = ui;
        _enumerator.RegisterEndpointNotificationCallback(this);
    }

    public bool HasMutedOutputs => _mutedByUs.Count > 0;

    public void MuteAllExcept(string airPodsEndpointId)
    {
        foreach (var d in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            if (d.ID == airPodsEndpointId) continue;
            try
            {
                var vol = d.AudioEndpointVolume;
                if (vol.Mute) continue; // you muted it yourself; leave it to you
                vol.Mute = true;
                _mutedByUs.Add(d.ID);
            }
            catch { /* device went away */ }
        }
    }

    /// <summary>Unmute only what we muted.</summary>
    public void Restore()
    {
        foreach (var id in _mutedByUs)
        {
            try { _enumerator.GetDevice(id).AudioEndpointVolume.Mute = false; }
            catch { /* unplugged since */ }
        }
        _mutedByUs.Clear();
    }

    private void Changed() => _ui.Post(_ => DevicesChanged?.Invoke(), null);

    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState) => Changed();
    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) => Changed();
    void IMMNotificationClient.OnDeviceRemoved(string deviceId) => Changed();
    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => Changed();
    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        _enumerator.UnregisterEndpointNotificationCallback(this);
        _enumerator.Dispose();
    }
}
