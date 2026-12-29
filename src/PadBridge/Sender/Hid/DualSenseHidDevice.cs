using System;
using System.Collections.Generic;
using System.Linq;
using PadBridge.Protocol;

namespace PadBridge.Sender.Hid;

public enum DsConnection
{
    Usb,
    Bluetooth,
}

/// <summary>
/// Wraps a physical Sony DualSense (or DualSense Edge) HID device using the native
/// HID layer. Handles both USB (input report 0x01 / output 0x02) and Bluetooth
/// (input report 0x31 / output 0x31 + CRC32) transports.
/// </summary>
public sealed class DualSenseHidDevice : IDisposable
{
    public const int SonyVendorId = 0x054C;
    public const int DualSenseProductId = 0x0CE6;
    public const int DualSenseEdgeProductId = 0x0DF2;

    public const byte InputReportUsb = 0x01;
    public const byte InputReportBt = 0x31;
    public const byte OutputReportUsb = 0x02;
    public const byte OutputReportBt = 0x31;
    public const byte OutputTagMagic = 0x10;

    public const int CommonPayloadSize = 63;   // dualsense_input_report (excl. report id)
    public const int OutputCommonSize = 47;    // dualsense_output_report_common

    private static readonly uint[] CrcTable = BuildCrcTable();

    private readonly IntPtr _handle;
    private readonly IntPtr _readEvent;
    private readonly IntPtr _writeEvent;
    private readonly byte[] _readBuf;
    private readonly object _writeLock = new();
    private byte _outSeq;
    private bool _lightbarOwned;
    private bool _disposed;
    private volatile bool _gone;

    public string Name { get; }
    public DsConnection Connection { get; }
    public ushort VendorId { get; }
    public ushort ProductId { get; }
    public string DevicePath { get; }
    public bool IsClosed => _disposed;
    /// <summary>The pad was switched off or unplugged: the handle is dead even if the pad comes back.</summary>
    public bool IsGone => _gone;

    private DualSenseHidDevice(IntPtr handle, HidDeviceInfo info)
    {
        _handle = handle;
        Name = string.IsNullOrWhiteSpace(info.Name) ? "DualSense" : info.Name;
        Connection = info.InputReportLength >= 78 || info.IsBluetooth ? DsConnection.Bluetooth : DsConnection.Usb;
        VendorId = info.VendorId;
        ProductId = info.ProductId;
        DevicePath = info.Path;

        _readEvent = NativeHid.CreateEvent();
        _writeEvent = NativeHid.CreateEvent();
        int inLen = Math.Max(info.InputReportLength, CommonPayloadSize + 2);
        _readBuf = new byte[inLen];

        if (Connection == DsConnection.Bluetooth)
            TryEnableFullReports();
    }

    private static readonly Dictionary<string, string> MacCache = new();
    private static readonly System.Text.RegularExpressions.Regex PathMac =
        new(@"[_&]([0-9a-f]{12})[&#_]", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static IReadOnlyList<HidDeviceInfo> EnumerateCandidates()
    {
        var list = NativeHid.Enumerate()
            .Where(d => d.VendorId == SonyVendorId)
            .Where(d => d.ProductId == DualSenseProductId || d.ProductId == DualSenseEdgeProductId)
            .ToList();

        foreach (var d in list)
            d.Mac = ResolveMac(d);
        return list;
    }

    /// <summary>
    /// Il MAC e' l'identita' del pad: e' lo stesso via USB e Bluetooth, cosi' lo stesso
    /// controller compare una volta sola. Si legge dal feature report 0x09 (pairing info);
    /// per il Bluetooth, in alternativa, dal path HID.
    /// </summary>
    private static string ResolveMac(HidDeviceInfo info)
    {
        lock (MacCache)
            if (MacCache.TryGetValue(info.Path, out var cached))
                return cached;

        string mac = ReadMacFromFeature(info);
        if (mac.Length == 0 && info.IsBluetooth)
        {
            var m = PathMac.Match(info.Path);
            if (m.Success)
                mac = FormatMac(Enumerable.Range(0, 6).Select(i => Convert.ToByte(m.Groups[1].Value.Substring(i * 2, 2), 16)).ToArray());
        }

        // Se il pad e' in uso/non apribile non memorizziamo il vuoto: riproviamo al giro dopo.
        if (mac.Length > 0)
            lock (MacCache) MacCache[info.Path] = mac;
        return mac;
    }

    private static string ReadMacFromFeature(HidDeviceInfo info)
    {
        IntPtr h = NativeHid.OpenReadWrite(info.Path);
        if (!NativeHid.IsValid(h))
            return "";
        try
        {
            NativeHid.FillCaps(info, h);
            var buf = new byte[Math.Max(info.FeatureReportLength, 64)];
            buf[0] = 0x09;
            if (!NativeHid.HidD_GetFeature(h, buf, buf.Length))
                return "";
            // report 0x09: id, mac[6] (ordine inverso), ...
            var mac = new byte[6];
            for (int i = 0; i < 6; i++)
                mac[i] = buf[6 - i];
            return mac.All(b => b == 0) ? "" : FormatMac(mac);
        }
        catch { return ""; }
        finally { NativeHid.Close(h); }
    }

    private static string FormatMac(byte[] mac) => string.Join(":", mac.Select(b => b.ToString("X2")));

    public static DualSenseHidDevice? TryOpen(HidDeviceInfo info)
    {
        IntPtr h = NativeHid.OpenReadWrite(info.Path);
        if (!NativeHid.IsValid(h))
            return null;

        try
        {
            NativeHid.FillCaps(info, h);
            return new DualSenseHidDevice(h, info);
        }
        catch
        {
            NativeHid.Close(h);
            return null;
        }
    }

    /// <summary>
    /// Bluetooth DualSense only emits the short 10-byte report 0x01 until feature report
    /// 0x05 is read; reading it switches the pad to full 0x31 reports (motion, touchpad, ..).
    /// </summary>
    private void TryEnableFullReports()
    {
        try
        {
            var buf = new byte[64];
            buf[0] = 0x05;
            NativeHid.HidD_GetFeature(_handle, buf, buf.Length);
        }
        catch
        {
            // Ignore: pad may already be streaming full reports.
        }
    }

    /// <summary>Blocking read of one normalized 63-byte payload. Returns false on timeout/close.</summary>
    public bool TryReadPayload(byte[] payload, int timeoutMs, out int length)
    {
        length = 0;
        try
        {
            if (!NativeHid.Read(_handle, _readEvent, _readBuf, timeoutMs, out int n, out bool gone) || n <= 0)
            {
                if (gone)
                    _gone = true;
                return false;
            }

            byte reportId = _readBuf[0];
            if (reportId == InputReportUsb && n >= CommonPayloadSize + 1)
            {
                Array.Copy(_readBuf, 1, payload, 0, CommonPayloadSize);
                length = CommonPayloadSize;
                return true;
            }

            if (reportId == InputReportBt && n >= CommonPayloadSize + 2)
            {
                Array.Copy(_readBuf, 2, payload, 0, CommonPayloadSize);
                length = CommonPayloadSize;
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    // Offsets and flags inside dualsense_output_report_common.
    private const int ValidFlag1 = 1;
    private const int ValidFlag2 = 38;
    private const int LightbarSetup = 41;
    private const int LightbarRed = 44;
    private const byte Flag1Lightbar = 0x04;
    private const byte Flag1ReleaseLeds = 0x08;
    private const byte Flag2LightbarSetup = 0x02;
    private const byte LightbarSetupLightOut = 0x02;

    /// <summary>
    /// Sets the light bar color only: no other valid flag is raised, so rumble and
    /// adaptive triggers keep whatever state the game gave them.
    /// </summary>
    public void SetLightbar(byte r, byte g, byte b)
    {
        lock (_writeLock)
        {
            if (_disposed)
                return;
            Span<byte> common = stackalloc byte[OutputCommonSize];
            if (!_lightbarOwned)
            {
                // Ends the pad's own blue animation, which otherwise hides our color over Bluetooth.
                common[ValidFlag2] = Flag2LightbarSetup;
                common[LightbarSetup] = LightbarSetupLightOut;
                WriteReport(common);
                common.Clear();
                _lightbarOwned = true;
            }
            common[ValidFlag1] = Flag1Lightbar;
            common[LightbarRed] = r;
            common[LightbarRed + 1] = g;
            common[LightbarRed + 2] = b;
            WriteReport(common);
        }
    }

    /// <summary>
    /// Write an output/feedback report (report id + data) to the physical pad.
    /// Light bar commands are dropped: PadBridge owns the light bar.
    /// </summary>
    public void WriteOutput(byte reportId, ReadOnlySpan<byte> data)
    {
        Span<byte> common = stackalloc byte[OutputCommonSize];
        int copy = Math.Min(data.Length, OutputCommonSize);
        data.Slice(0, copy).CopyTo(common);
        common[ValidFlag1] &= unchecked((byte)~(Flag1Lightbar | Flag1ReleaseLeds));
        common[ValidFlag2] &= unchecked((byte)~Flag2LightbarSetup);

        lock (_writeLock)
        {
            if (!_disposed)
                WriteReport(common);
        }
    }

    private void WriteReport(ReadOnlySpan<byte> common)
    {
        if (Connection == DsConnection.Usb)
        {
            var buf = new byte[1 + OutputCommonSize];
            buf[0] = OutputReportUsb;
            common.CopyTo(buf.AsSpan(1));
            NativeHid.Write(_handle, _writeEvent, buf, 1000);
        }
        else
        {
            // Bluetooth: 0x31 | seq_tag | tag(0x10) | common(47) | reserved(24) | crc32
            var buf = new byte[78];
            buf[0] = OutputReportBt;
            buf[1] = (byte)((_outSeq++ & 0x0F) << 4);
            buf[2] = OutputTagMagic;
            common.CopyTo(buf.AsSpan(3));
            uint crc = ComputeOutputCrc(buf.AsSpan(0, buf.Length - 4));
            buf[^4] = (byte)(crc & 0xFF);
            buf[^3] = (byte)((crc >> 8) & 0xFF);
            buf[^2] = (byte)((crc >> 16) & 0xFF);
            buf[^1] = (byte)((crc >> 24) & 0xFF);
            NativeHid.Write(_handle, _writeEvent, buf, 1000);
        }
    }

    private static uint ComputeOutputCrc(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        crc = UpdateCrc(crc, 0xA2); // PS_OUTPUT_CRC32_SEED
        foreach (byte b in data)
            crc = UpdateCrc(crc, b);
        return ~crc;
    }

    private static uint UpdateCrc(uint crc, byte b)
        => (crc >> 8) ^ CrcTable[(crc ^ b) & 0xFF];

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    public DeviceDescriptor ToDescriptor(int index) => new()
    {
        Index = index,
        Name = Name,
        VendorId = VendorId,
        ProductId = ProductId,
        Connection = Connection == DsConnection.Bluetooth ? "bluetooth" : "usb",
        Kind = DeviceKind.DualSense,
        InputPayloadSize = CommonPayloadSize,
    };

    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed)
                return;
            // Back to a plain blue, so a released pad doesn't stay stuck on a rainbow color.
            if (_lightbarOwned)
                try { SetLightbar(0, 0, 64); } catch { }
            _disposed = true;
        }
        try { NativeHid.Close(_handle); } catch { }
        try { NativeHid.Close(_readEvent); } catch { }
        try { NativeHid.Close(_writeEvent); } catch { }
    }
}
