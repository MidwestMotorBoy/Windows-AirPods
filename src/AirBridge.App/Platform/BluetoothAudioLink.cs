using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace AirBridge.App.Platform;

/// <summary>
/// Connects and disconnects the AirPods' audio from user mode, with no driver and Secure Boot left on.
///
/// How: every Bluetooth audio endpoint is backed by a kernel streaming (KS) filter from Microsoft's own
/// Bluetooth audio driver. That filter supports the documented property set KSPROPSETID_BtAudio with
/// KSPROPERTY_ONESHOT_RECONNECT / KSPROPERTY_ONESHOT_DISCONNECT, which is what the "Connect" button in
/// Windows Settings does. We reach the filter through the endpoint's device topology and send the property
/// with IKsControl. (Same technique as the open-source ToothTray utility.)
///
/// Device lookup uses NAudio. The few calls NAudio doesn't wrap (Activate IKsControl, KsProperty,
/// IPolicyConfig) are made as raw COM vtable calls, which avoids .NET's COM cast machinery entirely.
/// </summary>
public sealed class BluetoothAudioLink
{
    private static readonly Guid KSPROPSETID_BtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
    private const uint KSPROPERTY_ONESHOT_RECONNECT = 0;
    private const uint KSPROPERTY_ONESHOT_DISCONNECT = 1;
    private const uint KSPROPERTY_TYPE_GET = 0x00000001;

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IKsControl = new("28F54685-06FD-11D2-B27A-00A0C9223196");
    private static readonly Guid CLSID_PolicyConfig = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly Guid IID_IPolicyConfig = new("F8679F50-850A-41CF-9C72-430F290290C8");
    private const uint CLSCTX_ALL = 0x17;

    private readonly AppSettings _settings;

    public BluetoothAudioLink(AppSettings settings) => _settings = settings;

    /// <summary>The AirPods' stereo endpoint, connected or not. Null if no endpoint matches the configured name.</summary>
    public Endpoint? Find()
    {
        using var enumerator = new MMDeviceEnumerator();
        Endpoint? best = null;
        int bestScore = -1;
        // A paired but disconnected Bluetooth headset can show up as Unplugged or as NotPresent depending on
        // the Windows build and Bluetooth driver, so look at every state.
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.All))
        {
            string name;
            DeviceState state;
            try { name = device.FriendlyName; state = device.State; }
            catch { continue; } // some virtual devices have no readable name; skip them

            if (!name.Contains(_settings.DeviceNameContains, StringComparison.OrdinalIgnoreCase)) continue;

            // Prefer connected over disconnected, and "Headphones" (stereo) over "Headset" (hands-free).
            int score = (state == DeviceState.Active ? 4 : state == DeviceState.Unplugged ? 2 : 0) +
                        (name.Contains("Headset", StringComparison.OrdinalIgnoreCase) ? 0 : 1);
            if (score > bestScore)
            {
                bestScore = score;
                best = new Endpoint(device.ID, name, state == DeviceState.Active);
            }
        }
        return best;
    }

    /// <summary>Names of all playback devices, for the settings window.</summary>
    public static List<string> AllOutputNames() => AllOutputs().Select(o => o.Name).ToList();

    /// <summary>Every playback device in every state, for diagnostics and the "not found" log line.</summary>
    public static List<(string Name, string State)> AllOutputs()
    {
        using var enumerator = new MMDeviceEnumerator();
        var list = new List<(string, string)>();
        foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.All))
        {
            try { list.Add((d.FriendlyName, d.State.ToString())); } catch { }
        }
        return list;
    }

    public bool Connect(Endpoint ep) => Send(ep, KSPROPERTY_ONESHOT_RECONNECT);
    public bool Disconnect(Endpoint ep) => Send(ep, KSPROPERTY_ONESHOT_DISCONNECT);

    /// <summary>Make the AirPods the default output for media and calls once connected.</summary>
    public void MakeDefault(Endpoint ep) => SetDefaultEndpoint(ep.Id);

    /// <summary>Id of the default microphone right now, or null if there is none.</summary>
    public string? DefaultMicrophoneId()
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)) return null;
        return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications).ID;
    }

    /// <summary>
    /// Put the microphone default back. If Windows makes the AirPods' mic the default, any app that opens the
    /// mic (Discord idling in a channel, a browser tab) flips the AirPods into hands-free mode and music drops
    /// to phone-call quality. Keeping the PC's own mic avoids that. Apps can still pick the AirPods mic.
    /// </summary>
    public void SetDefaultMicrophone(string id) => SetDefaultEndpoint(id);

    private static bool Send(Endpoint ep, uint property)
    {
        // Endpoint -> its topology -> the connector it plugs into -> the KS filter device behind it.
        string filterId;
        using (var enumerator = new MMDeviceEnumerator())
        {
            var device = enumerator.GetDevice(ep.Id);
            filterId = device.DeviceTopology.GetConnector(0).ConnectedToDeviceId;
        }

        IntPtr enumPtr = IntPtr.Zero, filterDevice = IntPtr.Zero, ks = IntPtr.Zero;
        try
        {
            Check(CoCreateInstance(CLSID_MMDeviceEnumerator, IntPtr.Zero, CLSCTX_ALL, IID_IMMDeviceEnumerator, out enumPtr), "Create device enumerator");
            Check(RawCom.GetDevice(enumPtr, filterId, out filterDevice), "Open Bluetooth audio filter");
            Check(RawCom.Activate(filterDevice, IID_IKsControl, CLSCTX_ALL, out ks), "Get IKsControl");

            var prop = new KSPROPERTY { Set = KSPROPSETID_BtAudio, Id = property, Flags = KSPROPERTY_TYPE_GET };
            int hr = RawCom.KsProperty(ks, ref prop);
            return hr >= 0;
        }
        finally
        {
            RawCom.Release(ks);
            RawCom.Release(filterDevice);
            RawCom.Release(enumPtr);
        }
    }

    private static void SetDefaultEndpoint(string id)
    {
        Check(CoCreateInstance(CLSID_PolicyConfig, IntPtr.Zero, CLSCTX_ALL, IID_IPolicyConfig, out var policy), "Create PolicyConfig");
        try
        {
            for (int role = 0; role < 3; role++) // console, multimedia, communications
                Check(RawCom.SetDefaultEndpoint(policy, id, role), "Set default device");
        }
        finally { RawCom.Release(policy); }
    }

    private static void Check(int hr, string step)
    {
        if (hr < 0) throw new COMException($"{step} failed (0x{hr:X8})", hr);
    }

    public sealed record Endpoint(string Id, string Name, bool Connected);

    [StructLayout(LayoutKind.Sequential)]
    internal struct KSPROPERTY { public Guid Set; public uint Id; public uint Flags; }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr obj);

    /// <summary>Direct vtable calls. Slot numbers count IUnknown's three methods first.</summary>
    private static unsafe class RawCom
    {
        private static IntPtr Slot(IntPtr obj, int i) => (*(IntPtr**)obj)[i];

        public static void Release(IntPtr obj)
        {
            if (obj != IntPtr.Zero)
                ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, 2))(obj);
        }

        // IMMDeviceEnumerator: 3 EnumAudioEndpoints, 4 GetDefaultAudioEndpoint, 5 GetDevice
        public static int GetDevice(IntPtr enumerator, string id, out IntPtr device)
        {
            IntPtr result;
            int hr;
            fixed (char* p = id)
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr*, int>)Slot(enumerator, 5))(enumerator, p, &result);
            device = result;
            return hr;
        }

        // IMMDevice: 3 Activate
        public static int Activate(IntPtr device, Guid iid, uint context, out IntPtr iface)
        {
            IntPtr result;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Slot(device, 3))(device, &iid, context, IntPtr.Zero, &result);
            iface = result;
            return hr;
        }

        // IKsControl: 3 KsProperty
        public static int KsProperty(IntPtr ks, ref KSPROPERTY prop)
        {
            uint returned;
            fixed (KSPROPERTY* p = &prop)
                return ((delegate* unmanaged[Stdcall]<IntPtr, KSPROPERTY*, uint, void*, uint, uint*, int>)Slot(ks, 3))(
                    ks, p, (uint)sizeof(KSPROPERTY), null, 0, &returned);
        }

        // IPolicyConfig: 3..12 format/period/share/property methods, 13 SetDefaultEndpoint
        public static int SetDefaultEndpoint(IntPtr policy, string id, int role)
        {
            fixed (char* p = id)
                return ((delegate* unmanaged[Stdcall]<IntPtr, char*, int, int>)Slot(policy, 13))(policy, p, role);
        }
    }
}
