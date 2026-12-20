using System.Runtime.InteropServices;

namespace AirBridge.App.Platform;

/// <summary>
/// Connects and disconnects the AirPods' audio from user mode, with no driver and Secure Boot left on.
///
/// How: every Bluetooth audio endpoint is backed by a kernel streaming (KS) filter from Microsoft's own
/// Bluetooth audio driver. That filter supports the documented property set KSPROPSETID_BtAudio with
/// KSPROPERTY_ONESHOT_RECONNECT / KSPROPERTY_ONESHOT_DISCONNECT, which is what the "Connect" button in
/// Windows Settings does. We reach the filter through the endpoint's device topology and send the property
/// with IKsControl. (Same technique as the open-source ToothTray utility.)
/// </summary>
public sealed class BluetoothAudioLink
{
    private static readonly Guid KSPROPSETID_BtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
    private const uint KSPROPERTY_ONESHOT_RECONNECT = 0;
    private const uint KSPROPERTY_ONESHOT_DISCONNECT = 1;
    private const uint KSPROPERTY_TYPE_GET = 0x00000001;

    private const uint DEVICE_STATE_ACTIVE = 0x1;
    private const uint DEVICE_STATE_UNPLUGGED = 0x8;

    private readonly AppSettings _settings;

    public BluetoothAudioLink(AppSettings settings) => _settings = settings;

    /// <summary>The AirPods' stereo endpoint, connected or not. Null if no endpoint matches the configured name.</summary>
    public Endpoint? Find()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE | DEVICE_STATE_UNPLUGGED, out var collection));
            collection.GetCount(out uint count);
            Endpoint? best = null;
            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var device);
                device.GetId(out string id);
                device.GetState(out uint state);
                string name = FriendlyName(device);
                if (!name.Contains(_settings.DeviceNameContains, StringComparison.OrdinalIgnoreCase)) continue;

                // AirPods expose "Headphones" (stereo, A2DP) and "Headset" (hands-free, for calls). Prefer stereo.
                var ep = new Endpoint(id, name, state == DEVICE_STATE_ACTIVE);
                if (best is null || name.Contains("Headphones", StringComparison.OrdinalIgnoreCase)) best = ep;
            }
            return best;
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    public bool Connect(Endpoint ep) => Send(ep, KSPROPERTY_ONESHOT_RECONNECT);
    public bool Disconnect(Endpoint ep) => Send(ep, KSPROPERTY_ONESHOT_DISCONNECT);

    /// <summary>Make the AirPods the default output for media and calls once connected.</summary>
    public void MakeDefault(Endpoint ep)
    {
        var policy = (IPolicyConfig)new PolicyConfigComObject();
        try
        {
            foreach (var role in new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications })
                policy.SetDefaultEndpoint(ep.Id, role);
        }
        finally { Marshal.ReleaseComObject(policy); }
    }

    /// <summary>Id of the default microphone right now, or null if there is none.</summary>
    public string? DefaultMicrophoneId()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eCommunications, out var device) != 0) return null;
            device.GetId(out string id);
            return id;
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    /// <summary>
    /// Put the microphone default back. If Windows makes the AirPods' mic the default, any app that opens the
    /// mic (Discord idling in a channel, a browser tab) flips the AirPods into hands-free mode and music drops
    /// to phone-call quality. Keeping the PC's own mic avoids that. Apps can still pick the AirPods mic.
    /// </summary>
    public void SetDefaultMicrophone(string id)
    {
        var policy = (IPolicyConfig)new PolicyConfigComObject();
        try
        {
            foreach (var role in new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications })
                policy.SetDefaultEndpoint(id, role);
        }
        finally { Marshal.ReleaseComObject(policy); }
    }

    private static bool Send(Endpoint ep, uint property)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDevice(ep.Id, out var endpoint));

            // Endpoint -> its topology -> the connector it plugs into -> the KS filter device behind it.
            var iidTopology = typeof(IDeviceTopology).GUID;
            Marshal.ThrowExceptionForHR(endpoint.Activate(ref iidTopology, CLSCTX_ALL, IntPtr.Zero, out var topoObj));
            var topology = (IDeviceTopology)topoObj;
            Marshal.ThrowExceptionForHR(topology.GetConnector(0, out var connector));
            Marshal.ThrowExceptionForHR(connector.GetDeviceIdConnectedTo(out string filterId));

            Marshal.ThrowExceptionForHR(enumerator.GetDevice(filterId, out var filterDevice));
            var iidKs = typeof(IKsControl).GUID;
            Marshal.ThrowExceptionForHR(filterDevice.Activate(ref iidKs, CLSCTX_ALL, IntPtr.Zero, out var ksObj));
            var ks = (IKsControl)ksObj;

            var prop = new KSPROPERTY { Set = KSPROPSETID_BtAudio, Id = property, Flags = KSPROPERTY_TYPE_GET };
            int hr = ks.KsProperty(ref prop, (uint)Marshal.SizeOf<KSPROPERTY>(), IntPtr.Zero, 0, out _);
            return hr >= 0;
        }
        catch (COMException)
        {
            return false;
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private static string FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) != 0) return "";
        var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 }; // PKEY_Device_FriendlyName
        if (store.GetValue(ref key, out var value) != 0) return "";
        try { return value.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.pointerValue) ?? "" : ""; }
        finally { PropVariantClear(ref value); }
    }

    public sealed record Endpoint(string Id, string Name, bool Connected);

    // ------------------------------------------------------------------ COM interop

    private const uint CLSCTX_ALL = 0x17;

    private enum EDataFlow { eRender, eCapture, eAll }
    private enum ERole { eConsole, eMultimedia, eCommunications }

    [StructLayout(LayoutKind.Sequential)]
    private struct KSPROPERTY { public Guid Set; public uint Id; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointerValue;
        [FieldOffset(16)] private IntPtr _pad; // PROPVARIANT is 24 bytes on x64
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
        // Remaining methods (GetSubunitCount, GetSubunit, GetPartById, GetDeviceId, GetSignalPath) are unused.
    }

    [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IConnector other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
        [PreserveSig] int GetConnectedTo(out IConnector other);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KSPROPERTY property, uint propertyLength, IntPtr data, uint dataLength, out uint bytesReturned);
        [PreserveSig] int KsMethod(IntPtr method, uint methodLength, IntPtr data, uint dataLength, out uint bytesReturned);
        [PreserveSig] int KsEvent(IntPtr evt, uint eventLength, IntPtr data, uint dataLength, out uint bytesReturned);
    }

    /// <summary>Undocumented but long-stable interface used by every "switch default audio device" tool.</summary>
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ERole role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int visible);
    }
}
