using System;
using System.Buffers.Binary;

namespace PadBridge.Protocol;

public static class Const
{
    public const uint Magic = 0x31305042; // "PB10"
    public const byte Version = 2;

    public const int DualSenseInputPayloadSize = 63;
    public const int MaxPayload = 256;

    // magic(4) version(1) deviceIndex(1) payloadLen(2) seq(4)
    public const int InputHeaderSize = 12;

    public const int DefaultUdpPort = 47800;
    public const int DefaultTcpPort = 47801;
    public const int DefaultDiscoveryPort = 47802;

    public const uint DiscoveryMagic = 0x43494450; // "PDIC" little-endian (P D I C? -> 'P','D','I','C')
}

public enum DeviceKind : byte
{
    DualSense = 1,
}

public sealed class DeviceDescriptor
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public ushort VendorId { get; set; }
    public ushort ProductId { get; set; }
    public string Connection { get; set; } = "usb";
    public DeviceKind Kind { get; set; } = DeviceKind.DualSense;
    public int InputPayloadSize { get; set; } = Const.DualSenseInputPayloadSize;

    public bool IsBluetooth => string.Equals(Connection, "bluetooth", StringComparison.OrdinalIgnoreCase);
}

public enum ControlMessageType : byte
{
    Hello = 1,
    HelloAck = 2,
    OutputReport = 3,
    StreamStart = 4,
    StreamStop = 5,

    DeviceList = 6,   // Sender -> Receiver: JSON DeviceInfo[]
    Claim = 7,        // Receiver -> Sender: JSON ClaimRequest { chiede il possesso di un device }
    Release = 8,      // Receiver -> Sender: JSON ClaimRequest { rilascia il device }
    ClaimResult = 9,  // Sender -> Receiver: JSON ClaimResult
    InputActivity = 10, // Sender -> Receiver: non usato (il log input e' lato Receiver)
}

/// <summary>A device offered by the Sender and shown to the Receiver for taking control.</summary>
public sealed class DeviceInfo
{
    public string Id { get; set; } = "";          // identita' stabile: MAC del pad (o path se il MAC non e' leggibile)
    public string Mac { get; set; } = "";         // AA:BB:CC:DD:EE:FF, uguale su USB e Bluetooth
    public string Name { get; set; } = "";
    public ushort VendorId { get; set; }
    public ushort ProductId { get; set; }
    public string Connection { get; set; } = "usb";
    public DeviceKind Kind { get; set; } = DeviceKind.DualSense;
    public bool Claimed { get; set; }

    public bool IsBluetooth => string.Equals(Connection, "bluetooth", StringComparison.OrdinalIgnoreCase);
}

public sealed class ClaimRequest
{
    public string Id { get; set; } = "";
}

public sealed class ClaimResult
{
    public string Id { get; set; } = "";
    public bool Ok { get; set; }
    public int Index { get; set; } = -1;
    public string Error { get; set; } = "";
}

public static class Wire
{
    public static int EncodeInputPacket(byte[] dest, byte deviceIndex, uint seq, ReadOnlySpan<byte> payload)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dest.AsSpan(0), Const.Magic);
        dest[4] = Const.Version;
        dest[5] = deviceIndex;
        BinaryPrimitives.WriteUInt16LittleEndian(dest.AsSpan(6), (ushort)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.AsSpan(8), seq);
        payload.CopyTo(dest.AsSpan(Const.InputHeaderSize));
        return Const.InputHeaderSize + payload.Length;
    }

    public static bool TryDecodeInputPacket(
        ReadOnlySpan<byte> src,
        out byte deviceIndex,
        out uint seq,
        out ReadOnlySpan<byte> payload)
    {
        deviceIndex = 0;
        seq = 0;
        payload = default;

        if (src.Length < Const.InputHeaderSize)
            return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(src) != Const.Magic)
            return false;
        if (src[4] != Const.Version)
            return false;

        deviceIndex = src[5];
        int len = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(6));
        if (len <= 0 || len > Const.MaxPayload || src.Length < Const.InputHeaderSize + len)
            return false;

        seq = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(8));
        payload = src.Slice(Const.InputHeaderSize, len);
        return true;
    }
}
