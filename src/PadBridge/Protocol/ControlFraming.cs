using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace PadBridge.Protocol;

public static class ControlFraming
{
    // Frame: [int32 LE totalLength][byte type][payload...]
    public static async Task WriteAsync(Stream s, ControlMessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        var header = new byte[5];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length + 1);
        header[4] = (byte)type;
        await s.WriteAsync(header, ct).ConfigureAwait(false);
        if (payload.Length > 0)
            await s.WriteAsync(payload, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<(ControlMessageType Type, byte[] Payload)?> ReadAsync(Stream s, CancellationToken ct = default)
    {
        var lenBuf = new byte[4];
        if (!await ReadExactAsync(s, lenBuf, ct).ConfigureAwait(false))
            return null;

        int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (len < 1 || len > 8 * 1024 * 1024)
            return null;

        var buf = new byte[len];
        if (!await ReadExactAsync(s, buf, ct).ConfigureAwait(false))
            return null;

        return ((ControlMessageType)buf[0], buf.Length > 1 ? buf[1..] : Array.Empty<byte>());
    }

    public static async Task<bool> ReadExactAsync(Stream s, Memory<byte> buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await s.ReadAsync(buffer.Slice(read), ct).ConfigureAwait(false);
            if (n <= 0)
                return false;
            read += n;
        }
        return true;
    }
}

public static class PadJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
}
