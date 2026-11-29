using System.Runtime.InteropServices;

namespace PadBridge.Receiver;

public sealed record AudioDevice(string Id, string Name);

/// <summary>
/// Elenco delle uscite audio e cambio dell'uscita predefinita di Windows.
/// Windows non ha un'API pubblica per il cambio: si usa IPolicyConfig (la stessa usata dal pannello Suono).
/// </summary>
public static class AudioDevices
{
    private const int EDataFlowRender = 0;
    private const int DeviceStateActive = 1;

    public static List<AudioDevice> ListOutputs()
    {
        var list = new List<AudioDevice>();
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            en.EnumAudioEndpoints(EDataFlowRender, DeviceStateActive, out var col);
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                col.Item(i, out var dev);
                dev.GetId(out string id);
                list.Add(new AudioDevice(id, FriendlyName(dev)));
            }
        }
        catch { }
        return list.OrderBy(d => d.Name).ToList();
    }

    public static string? GetDefaultId()
    {
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            en.GetDefaultAudioEndpoint(EDataFlowRender, 0, out var dev);
            dev.GetId(out string id);
            return id;
        }
        catch { return null; }
    }

    /// <summary>Imposta l'uscita predefinita (giochi, multimediale, comunicazioni). False se non riesce.</summary>
    public static bool SetDefault(string deviceId)
    {
        try
        {
            var cfg = (IPolicyConfig)new PolicyConfigCom();
            int hr = 0;
            for (int role = 0; role < 3; role++)   // eConsole, eMultimedia, eCommunications
                hr |= cfg.SetDefaultEndpoint(deviceId, role);
            return hr == 0;
        }
        catch { return false; }
    }

    private static string FriendlyName(IMMDevice dev)
    {
        try
        {
            dev.OpenPropertyStore(0 /*STGM_READ*/, out var ps);
            var key = new PropertyKey { Fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
            ps.GetValue(ref key, out var pv);
            try
            {
                if (pv.vt == 31 /*VT_LPWSTR*/)
                    return Marshal.PtrToStringUni(pv.ptr) ?? "Uscita audio";
            }
            finally { PropVariantClear(ref pv); }
        }
        catch { }
        return "Uscita audio";
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pv);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Fmtid; public int Pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr ptr;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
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
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    // Solo SetDefaultEndpoint ci serve; gli altri metodi sono segnaposto per mantenere l'ordine della vtable.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility();
    }
}
