using System.Buffers.Binary;
using System.Text;

namespace Bench.Core.Network;

/// <summary>
/// Minimal DNS A query, used to ask a public resolver directly. Comparing that answer with the
/// configured resolver tells "your DNS server is broken" apart from "you are offline".
/// </summary>
public static class DnsQuery
{
    public static byte[] Build(string host, ushort id)
    {
        var buffer = new List<byte>(host.Length + 18);
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, id);
        header[2] = 0x01; // recursion desired
        header[5] = 1;    // one question
        buffer.AddRange(header);
        foreach (var label in host.Split('.'))
        {
            if (label.Length is 0 or > 63) throw new ArgumentException("Invalid host name.", nameof(host));
            buffer.Add((byte)label.Length);
            buffer.AddRange(Encoding.ASCII.GetBytes(label));
        }

        buffer.AddRange([0, 0, 1, 0, 1]); // root label, type A, class IN
        return [.. buffer];
    }

    public static bool IsSuccessfulAnswer(ReadOnlySpan<byte> response, ushort id) =>
        response.Length >= 12
        && BinaryPrimitives.ReadUInt16BigEndian(response) == id
        && (response[2] & 0x80) != 0
        && (response[3] & 0x0F) == 0
        && BinaryPrimitives.ReadUInt16BigEndian(response[6..]) > 0;
}
