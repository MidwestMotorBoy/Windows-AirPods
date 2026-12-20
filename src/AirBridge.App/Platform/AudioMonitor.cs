using System.Diagnostics;
using AirBridge.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AirBridge.App.Platform;

/// <summary>
/// Reads every playback and microphone session through WASAPI: which process, whether it's the
/// Windows "System Sounds" session, and how loud it is right now.
/// </summary>
public sealed class AudioMonitor : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly Dictionary<uint, string> _processNames = new();

    public (List<RenderSessionSample> Render, List<CaptureSessionSample> Capture) Sample()
    {
        var render = new List<RenderSessionSample>();
        var capture = new List<CaptureSessionSample>();

        foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            foreach (var s in Sessions(device))
            {
                if (s.State == AudioSessionState.AudioSessionStateExpired) continue;
                float peak = s.State == AudioSessionState.AudioSessionStateActive ? s.AudioMeterInformation.MasterPeakValue : 0f;
                render.Add(new RenderSessionSample(
                    device.ID + "|" + s.GetSessionInstanceIdentifier,
                    ProcessName(s.GetProcessID),
                    s.IsSystemSoundsSession,
                    peak));
            }
        }

        foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            foreach (var s in Sessions(device))
            {
                if (s.State != AudioSessionState.AudioSessionStateActive) continue;
                capture.Add(new CaptureSessionSample(ProcessName(s.GetProcessID), true));
            }
        }
        return (render, capture);
    }

    private static IEnumerable<AudioSessionControl> Sessions(MMDevice device)
    {
        SessionCollection sessions;
        try
        {
            var mgr = device.AudioSessionManager;
            mgr.RefreshSessions();
            sessions = mgr.Sessions;
        }
        catch { yield break; } // device vanished mid-enumeration (e.g. AirPods just disconnected)

        for (int i = 0; i < sessions.Count; i++)
            yield return sessions[i];
    }

    private string ProcessName(uint pid)
    {
        if (pid == 0) return "System";
        if (_processNames.TryGetValue(pid, out var name)) return name;
        try { name = Process.GetProcessById((int)pid).ProcessName; }
        catch { name = $"pid{pid}"; }
        return _processNames[pid] = name;
    }

    public void Dispose() => _enumerator.Dispose();
}
