using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AirBridge.App.Platform;

/// <summary>Is someone actually at this PC? Last keyboard/mouse input and the lock state.</summary>
public sealed class UserActivity : IDisposable
{
    public bool Locked { get; private set; }

    public UserActivity() => SystemEvents.SessionSwitch += OnSessionSwitch;

    public TimeSpan SinceLastInput
    {
        get
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
            uint idleMs = unchecked((uint)Environment.TickCount - info.dwTime);
            return TimeSpan.FromMilliseconds(idleMs);
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Locked = true;
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            Locked = false;
    }

    public void Dispose() => SystemEvents.SessionSwitch -= OnSessionSwitch;

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
}
