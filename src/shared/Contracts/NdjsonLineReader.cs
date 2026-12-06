using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Bimwright.Ipt.Shared.Contracts;

public readonly struct BoundedLineReadResult
{
    public BoundedLineReadResult(string? line, bool overflow)
    {
        Line = line;
        Overflow = overflow;
    }

    public string? Line { get; }
    public bool Overflow { get; }
}

public static class NdjsonLineReader
{
    public static string? ReadLineBounded(StreamReader reader, int maxBytes, out bool overflow)
    {
        overflow = false;
        var sb = new StringBuilder();
        int byteCount = 0;
        bool previousWasHighSurrogate = false;
        while (true)
        {
            int ch = reader.Read();
            if (ch == -1) return sb.Length == 0 ? null : sb.ToString();
            if (ch == '\n') return sb.ToString();
            if (ch == '\r')
            {
                previousWasHighSurrogate = false;
                byteCount += 1;
                if (byteCount > maxBytes) { overflow = true; return null; }
                continue;
            }
            char c = (char)ch;
            byteCount += Utf8CharBytes(c, ref previousWasHighSurrogate);
            if (byteCount > maxBytes) { overflow = true; return null; }
            sb.Append(c);
        }
    }

    public static async Task<BoundedLineReadResult> ReadLineBoundedAsync(StreamReader reader, int maxBytes)
    {
        var sb = new StringBuilder();
        var buffer = new char[1];
        int byteCount = 0;
        bool previousWasHighSurrogate = false;
        while (true)
        {
            var read = await reader.ReadAsync(buffer, 0, 1);
            if (read == 0) return new BoundedLineReadResult(sb.Length == 0 ? null : sb.ToString(), false);
            var c = buffer[0];
            if (c == '\n') return new BoundedLineReadResult(sb.ToString(), false);
            if (c == '\r')
            {
                previousWasHighSurrogate = false;
                byteCount += 1;
                if (byteCount > maxBytes) return new BoundedLineReadResult(null, true);
                continue;
            }
            byteCount += Utf8CharBytes(c, ref previousWasHighSurrogate);
            if (byteCount > maxBytes) return new BoundedLineReadResult(null, true);
            sb.Append(c);
        }
    }

    private static int Utf8CharBytes(char c, ref bool previousWasHighSurrogate)
    {
        if (c <= 0x7F) { previousWasHighSurrogate = false; return 1; }
        if (c <= 0x7FF) { previousWasHighSurrogate = false; return 2; }
        if (char.IsHighSurrogate(c)) { previousWasHighSurrogate = true; return 4; }
        if (char.IsLowSurrogate(c) && previousWasHighSurrogate) { previousWasHighSurrogate = false; return 0; }
        previousWasHighSurrogate = false;
        return 3;
    }
}
