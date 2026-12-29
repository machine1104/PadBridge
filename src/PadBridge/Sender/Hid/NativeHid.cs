using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PadBridge.Sender.Hid;

public sealed class HidDeviceInfo
{
    public string Path { get; set; } = "";
    public ushort VendorId { get; set; }
    public ushort ProductId { get; set; }
    public ushort Version { get; set; }
    public string Name { get; set; } = "";
    /// <summary>MAC Bluetooth del pad (AA:BB:CC:DD:EE:FF), uguale su USB e Bluetooth. Vuoto se non leggibile.</summary>
    public string Mac { get; set; } = "";
    public bool IsBluetooth { get; set; }
    public int InputReportLength { get; set; }
    public int OutputReportLength { get; set; }
    public int FeatureReportLength { get; set; }
}

/// <summary>
/// Minimal native HID layer (SetupAPI + hid.dll). Unlike HidSharp it parses the
/// Bluetooth HID instance path (VID&amp;0002xxxx) so BT DualSense controllers are found.
/// </summary>
internal static class NativeHid
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
    private const int DIGCF_PRESENT = 0x02;
    private const int DIGCF_DEVICEINTERFACE = 0x10;
    private const int ERROR_IO_PENDING = 997;
    private const int ERROR_NO_SUCH_DEVICE = 433;
    private const int ERROR_DEVICE_NOT_CONNECTED = 1167;

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OVERLAPPED { public IntPtr Internal; public IntPtr InternalHigh; public long Offset; public IntPtr hEvent; }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] private static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pp);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr pp);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr pp, ref HIDP_CAPS caps);
    [DllImport("hid.dll")] private static extern bool HidD_GetProductString(IntPtr h, byte[] buf, int len);
    [DllImport("hid.dll")] internal static extern bool HidD_GetFeature(IntPtr h, byte[] buf, int len);
    [DllImport("hid.dll")] internal static extern bool HidD_SetFeature(IntPtr h, byte[] buf, int len);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr e, IntPtr w, int f);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr h, IntPtr info, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA d);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr h, ref SP_DEVICE_INTERFACE_DATA d, IntPtr det, int sz, out int req, IntPtr info);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr CreateFileW(string n, uint a, uint s, IntPtr sec, uint d, uint f, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool ReadFile(IntPtr h, IntPtr b, uint n, IntPtr r, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool WriteFile(IntPtr h, IntPtr b, uint n, IntPtr r, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr CreateEventW(IntPtr sec, bool man, bool init, IntPtr name);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetOverlappedResult(IntPtr h, IntPtr ov, out uint n, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CancelIoEx(IntPtr h, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CloseHandle(IntPtr h);

    private static readonly Regex UsbVid = new(@"vid_([0-9a-f]{4})&pid_([0-9a-f]{4})", RegexOptions.Compiled);
    private static readonly Regex BtVid = new(@"vid&([0-9a-f]{8})_pid&([0-9a-f]{4})", RegexOptions.Compiled);

    public static List<HidDeviceInfo> Enumerate()
    {
        var result = new List<HidDeviceInfo>();
        HidD_GetHidGuid(out Guid hidGuid);
        IntPtr set = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1))
            return result;

        try
        {
            var did = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (int idx = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, idx, ref did); idx++)
            {
                SetupDiGetDeviceInterfaceDetailW(set, ref did, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                if (req <= 0)
                    continue;

                IntPtr det = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(det, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref did, det, req, out _, IntPtr.Zero))
                        continue;
                    string path = Marshal.PtrToStringUni(IntPtr.Add(det, 4)) ?? "";
                    var info = ParseInfo(path);
                    if (info is not null)
                        result.Add(info);
                }
                finally
                {
                    Marshal.FreeHGlobal(det);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        return result;
    }

    public static void FillCaps(HidDeviceInfo info, IntPtr handle)
    {
        if (HidD_GetPreparsedData(handle, out IntPtr pp))
        {
            try
            {
                var caps = new HIDP_CAPS();
                if (HidP_GetCaps(pp, ref caps) >= 0)
                {
                    info.InputReportLength = caps.InputReportByteLength;
                    info.OutputReportLength = caps.OutputReportByteLength;
                    info.FeatureReportLength = caps.FeatureReportByteLength;
                }
            }
            finally
            {
                HidD_FreePreparsedData(pp);
            }
        }

        var nameBuf = new byte[256];
        if (HidD_GetProductString(handle, nameBuf, nameBuf.Length))
            info.Name = System.Text.Encoding.Unicode.GetString(nameBuf).TrimEnd('\0');
    }

    private static HidDeviceInfo? ParseInfo(string path)
    {
        string s = path.ToLowerInvariant();
        var m = UsbVid.Match(s);
        ushort vid, pid;
        bool bt = false;
        if (m.Success)
        {
            vid = Convert.ToUInt16(m.Groups[1].Value, 16);
            pid = Convert.ToUInt16(m.Groups[2].Value, 16);
        }
        else
        {
            m = BtVid.Match(s);
            if (!m.Success)
                return null;
            string v8 = m.Groups[1].Value;
            vid = Convert.ToUInt16(v8.Substring(v8.Length - 4), 16);
            pid = Convert.ToUInt16(m.Groups[2].Value, 16);
            bt = true;
        }

        return new HidDeviceInfo
        {
            Path = path,
            VendorId = vid,
            ProductId = pid,
            IsBluetooth = bt,
            Name = DefaultName(vid, pid),
        };
    }

    // La product string si legge solo aprendo il device; per la lista/enumerazione usiamo
    // un nome noto dai VID/PID Sony.
    private static string DefaultName(ushort vid, ushort pid)
    {
        if (vid != 0x054C)
            return "";
        return pid switch
        {
            0x0CE6 => "DualSense Wireless Controller",
            0x0DF2 => "DualSense Edge Wireless Controller",
            _ => "DualSense",
        };
    }

    public static IntPtr OpenReadWrite(string path)
    {
        // HID input reports need FILE_FLAG_OVERLAPPED for cancellable timed reads.
        return CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
    }

    public static bool IsValid(IntPtr h) => h != new IntPtr(-1) && h != IntPtr.Zero;
    public static void Close(IntPtr h) => CloseHandle(h);
    public static uint LastError() => (uint)Marshal.GetLastWin32Error();

    public static IntPtr CreateEvent() => CreateEventW(IntPtr.Zero, true, false, IntPtr.Zero);

    private static bool IsGoneError(uint err) => err is ERROR_DEVICE_NOT_CONNECTED or ERROR_NO_SUCH_DEVICE;

    /// <param name="gone">True when the device was removed: this handle will never work again.</param>
    public static bool Read(IntPtr h, IntPtr hEvent, byte[] buffer, int timeoutMs, out int bytesRead, out bool gone)
    {
        bytesRead = 0;
        gone = false;
        var gch = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        IntPtr ovp = Marshal.AllocHGlobal(Marshal.SizeOf<OVERLAPPED>());
        try
        {
            var ov = new OVERLAPPED { hEvent = hEvent };
            Marshal.StructureToPtr(ov, ovp, false);

            bool ok = ReadFile(h, gch.AddrOfPinnedObject(), (uint)buffer.Length, IntPtr.Zero, ovp);
            uint err = LastError();
            if (!ok && err != ERROR_IO_PENDING)
            {
                gone = IsGoneError(err);
                return false;
            }

            if (!ok)
            {
                if (WaitForSingleObject(hEvent, (uint)timeoutMs) != 0)
                {
                    CancelIoEx(h, ovp);
                    return false;
                }
            }

            if (!GetOverlappedResult(h, ovp, out uint n, !ok))
            {
                gone = IsGoneError(LastError());
                return false;
            }
            bytesRead = (int)n;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(ovp);
            gch.Free();
        }
    }

    public static bool Write(IntPtr h, IntPtr hEvent, byte[] buffer, int timeoutMs)
    {
        var gch = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        IntPtr ovp = Marshal.AllocHGlobal(Marshal.SizeOf<OVERLAPPED>());
        try
        {
            var ov = new OVERLAPPED { hEvent = hEvent };
            Marshal.StructureToPtr(ov, ovp, false);

            bool ok = WriteFile(h, gch.AddrOfPinnedObject(), (uint)buffer.Length, IntPtr.Zero, ovp);
            uint err = LastError();
            if (!ok && err != ERROR_IO_PENDING)
                return false;

            if (!ok && WaitForSingleObject(hEvent, (uint)timeoutMs) != 0)
            {
                CancelIoEx(h, ovp);
                return false;
            }

            return GetOverlappedResult(h, ovp, out _, !ok);
        }
        finally
        {
            Marshal.FreeHGlobal(ovp);
            gch.Free();
        }
    }
}
