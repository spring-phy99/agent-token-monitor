using System.Text.Json;

namespace CodexTokenMonitor.Core;

// All filesystem access here is read-only, and compatible with a running Codex writer.
public sealed class JsonlTail(string path) : IDisposable
{
    public const int MaximumLineBytes = 32 * 1024 * 1024;
    private readonly MemoryStream partial = new();
    private byte[] anchor = [];
    private long offset;
    private long length = -1;
    private DateTime writeTime;
    private DateTime creationTime;
    private bool skipping;
    public string Path { get; } = SafePath(path);
    public long BytesRead { get; private set; }
    public int MalformedLines { get; private set; }
    public int OversizedLines { get; private set; }
    public bool ResetDetected { get; private set; }
    public bool Changed { get; private set; }
    public bool HasRead { get; private set; }

    public static string SafePath(string value)
    {
        string full = System.IO.Path.GetFullPath(value);
        string name = System.IO.Path.GetFileNameWithoutExtension(full);
        if (!full.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
            || name.Contains("auth", StringComparison.OrdinalIgnoreCase)
            || name.Contains("credential", StringComparison.OrdinalIgnoreCase)
            || name.Contains("secret", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("仅支持非凭据 JSONL 日志。");
        return full;
    }

    public static string SafeSourcePath(string value)
    {
        string full = System.IO.Path.GetFullPath(value);
        if (full.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return SafePath(full);
        string name = System.IO.Path.GetFileNameWithoutExtension(full);
        if (!full.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
            || name.Contains("auth", StringComparison.OrdinalIgnoreCase)
            || name.Contains("credential", StringComparison.OrdinalIgnoreCase)
            || name.Contains("secret", StringComparison.OrdinalIgnoreCase)
            || name.Contains("state", StringComparison.OrdinalIgnoreCase)
            || name.Contains("cookie", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("仅支持非凭据 JSONL 日志或 Antigravity 会话数据库。");
        return full;
    }

    public IEnumerable<LogEvent> Read(CancellationToken token = default)
    {
        using var file = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        var info = new FileInfo(Path);
        long size = file.Length;
        bool rewritten = HasRead && (size < offset || info.CreationTimeUtc != creationTime
            || (size == length && info.LastWriteTimeUtc != writeTime));
        if (HasRead && !rewritten && anchor.Length > 0 && size >= offset)
        {
            file.Position = offset - anchor.Length;
            var probe = new byte[anchor.Length];
            rewritten = file.Read(probe) != probe.Length || !probe.AsSpan().SequenceEqual(anchor);
        }
        ResetDetected = rewritten;
        Changed = !HasRead || rewritten || size != length || info.LastWriteTimeUtc != writeTime;
        if (rewritten) { offset = 0; partial.SetLength(0); skipping = false; }
        if (!Changed) yield break;
        file.Position = offset;
        byte[] buffer = new byte[65536];
        while (file.Position < size)
        {
            token.ThrowIfCancellationRequested();
            int count = file.Read(buffer, 0, (int)Math.Min(buffer.Length, size - file.Position));
            if (count == 0) break;
            BytesRead += count;
            offset += count;
            int begin = 0;
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] != (byte)'\n') continue;
                Append(buffer, begin, i - begin);
                var record = Finish();
                if (record is not null) yield return record;
                begin = i + 1;
            }
            Append(buffer, begin, count - begin);
        }
        // Accept a complete offline EOF record; retain invalid partial bytes until a newline arrives.
        if (partial.Length > 0 && !skipping)
        {
            LogEvent? complete = null;
            bool valid = false;
            try { complete = LogEvent.Parse(partial.GetBuffer().AsMemory(0, (int)partial.Length)); valid = true; }
            catch (JsonException) { }
            if (valid) { partial.SetLength(0); if (complete is not null) yield return complete; }
        }
        int anchorLength = (int)Math.Min(256, offset);
        anchor = new byte[anchorLength];
        file.Position = offset - anchorLength;
        file.ReadExactly(anchor);
        length = size;
        writeTime = info.LastWriteTimeUtc;
        creationTime = info.CreationTimeUtc;
        HasRead = true;
    }

    private void Append(byte[] buffer, int start, int count)
    {
        if (skipping) return;
        if (partial.Length + count > MaximumLineBytes)
        { partial.SetLength(0); skipping = true; OversizedLines++; return; }
        partial.Write(buffer, start, count);
    }
    private LogEvent? Finish()
    {
        try
        {
            if (skipping || partial.Length == 0) return null;
            var data = partial.GetBuffer().AsMemory(0, (int)partial.Length);
            if (data.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) data = data[3..];
            if (data.Span.Trim((byte)'\r').Length == 0) return null;
            return LogEvent.Parse(data);
        }
        catch (JsonException) { MalformedLines++; return null; }
        finally { partial.SetLength(0); skipping = false; }
    }
    public void Dispose() => partial.Dispose();
}
