using System.Text;

namespace CodexTokenMonitor.Core;

// Minimal, zero-dependency, bounds-checked Protobuf wire-format reader for Antigravity local SQLite blobs.
internal static class ProtobufWire
{
    internal readonly record struct Field(int Number, int WireType, ulong Varint, ReadOnlyMemory<byte> Bytes);

    internal static List<Field> Parse(ReadOnlyMemory<byte> buffer)
    {
        var fields = new List<Field>();
        var span = buffer.Span;
        int pos = 0;
        while (pos < span.Length)
        {
            if (!TryReadVarint(span, ref pos, out ulong tag)) break;
            ulong rawFieldNumber = tag >> 3;
            if (rawFieldNumber is 0 or > 0x1fffffff) break;
            int fieldNumber = (int)rawFieldNumber;
            int wireType = (int)(tag & 7);
            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(span, ref pos, out ulong varint)) return fields;
                    fields.Add(new(fieldNumber, wireType, varint, ReadOnlyMemory<byte>.Empty));
                    break;
                case 1:
                    if (span.Length - pos < 8) return fields;
                    fields.Add(new(fieldNumber, wireType, 0, buffer.Slice(pos, 8)));
                    pos += 8;
                    break;
                case 2:
                    if (!TryReadVarint(span, ref pos, out ulong length) || length > (ulong)(span.Length - pos)) return fields;
                    int len = (int)length;
                    fields.Add(new(fieldNumber, wireType, 0, buffer.Slice(pos, len)));
                    pos += len;
                    break;
                case 5:
                    if (span.Length - pos < 4) return fields;
                    fields.Add(new(fieldNumber, wireType, 0, buffer.Slice(pos, 4)));
                    pos += 4;
                    break;
                default:
                    return fields;
            }
        }
        return fields;
    }

    internal static bool TryReadVarint(ReadOnlySpan<byte> span, ref int pos, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (pos < span.Length && shift <= 63)
        {
            byte b = span[pos++];
            if (shift == 63 && b > 1) return false;
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    internal static List<int> ReadPackedVarints(ReadOnlySpan<byte> span)
    {
        var values = new List<int>();
        int pos = 0;
        while (pos < span.Length && TryReadVarint(span, ref pos, out ulong v))
            if (v <= int.MaxValue) values.Add((int)v);
        return values;
    }

    internal static ulong? GetVarint(List<Field> fields, int number)
    {
        for (int i = 0; i < fields.Count; i++)
            if (fields[i].Number == number && fields[i].WireType == 0)
                return fields[i].Varint;
        return null;
    }

    internal static ReadOnlyMemory<byte>? GetBytes(List<Field> fields, int number)
    {
        for (int i = 0; i < fields.Count; i++)
            if (fields[i].Number == number && fields[i].WireType == 2)
                return fields[i].Bytes;
        return null;
    }

    internal static string? GetString(List<Field> fields, int number)
    {
        var bytes = GetBytes(fields, number);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes.Value.Span);
    }

    // google.protobuf.Timestamp: field 1 = seconds (int64), field 2 = nanos (int32)
    internal static double? ReadTimestampMs(ReadOnlyMemory<byte>? bytes)
    {
        if (bytes is null || bytes.Value.IsEmpty) return null;
        var fields = Parse(bytes.Value);
        ulong? seconds = GetVarint(fields, 1);
        ulong? nanos = GetVarint(fields, 2);
        if (seconds is null && nanos is null) return null;
        long s = unchecked((long)(seconds ?? 0));
        long ns = unchecked((long)(nanos ?? 0));
        if (s <= 0 || s > 253402300799 || ns is < 0 or >= 1_000_000_000) return null;
        return Math.Min(s * 1000d + ns / 1_000_000d, 253402300799999d);
    }

    // google.protobuf.Duration: field 1 = seconds (int64), field 2 = nanos (int32)
    internal static double? ReadDurationMs(ReadOnlyMemory<byte>? bytes)
    {
        if (bytes is null || bytes.Value.IsEmpty) return null;
        var fields = Parse(bytes.Value);
        ulong? seconds = GetVarint(fields, 1);
        ulong? nanos = GetVarint(fields, 2);
        if (seconds is null && nanos is null) return null;
        long s = unchecked((long)(seconds ?? 0));
        long ns = unchecked((long)(nanos ?? 0));
        if (s is < 0 or > 86400 || ns is < 0 or >= 1_000_000_000) return null;
        double ms = s * 1000d + ns / 1_000_000d;
        return ms > 0 ? ms : null;
    }
}
