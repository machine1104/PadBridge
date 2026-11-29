using System;
using System.Buffers.Binary;

namespace PadBridge.Protocol;

/// <summary>
/// Piccolo pacchetto broadcast che il Receiver invia sulla LAN per farsi scoprire dal Sender.
/// </summary>
public static class Discovery
{
    public const int PacketSize = 9;

    public static byte[] Encode(int tcpPort, int udpPort)
    {
        var buf = new byte[PacketSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), Const.DiscoveryMagic);
        buf[4] = Const.Version;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(5), (ushort)tcpPort);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(7), (ushort)udpPort);
        return buf;
    }

    public static bool TryDecode(ReadOnlySpan<byte> src, out ushort tcpPort, out ushort udpPort)
    {
        tcpPort = 0;
        udpPort = 0;
        if (src.Length < PacketSize)
            return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(src) != Const.DiscoveryMagic)
            return false;
        if (src[4] != Const.Version)
            return false;
        tcpPort = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(5));
        udpPort = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(7));
        return true;
    }
}
