using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CodexTokenMonitor.Core;
using ZstdSharp;

namespace CodexTokenMonitor.History;

// Raw conversation bodies are never cached. Append scans restore bounded reducer state.
public static class HistoryProjectionReader
{
    private const string ProjectionVersion = "accounting-state-6-quotas";

    public static HistoryReadResult Read(string path, HistoryCheckpoint? checkpoint, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        var info = new FileInfo(path); long size = file.Length, creation = info.CreationTimeUtc.Ticks, write = info.LastWriteTimeUtc.Ticks;
        bool compressed = path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase);
        bool append = !compressed && checkpoint is { State: { Ownership: not null, Recent: not null, Paired: not null, Pending: not null }, HeadHash: not null, AnchorHash: not null }
            && checkpoint.Version == ProjectionVersion && checkpoint.Offset >= 0 && checkpoint.Offset <= checkpoint.Length
            && checkpoint.HeadLength is >= 0 and <= 512 && checkpoint.AnchorLength is >= 0 and <= 512
            && checkpoint.HeadLength <= checkpoint.Offset && checkpoint.AnchorLength <= checkpoint.Offset
            && checkpoint.State.Recent.Length <= 128 && checkpoint.State.Recent.All(s => s is not null && s.Usage is not null)
            && size >= checkpoint.Length && creation == checkpoint.CreationTicks
            && (size > checkpoint.Length || write == checkpoint.WriteTicks)
            && Hash(file, 0, checkpoint.HeadLength) == checkpoint.HeadHash
            && Hash(file, checkpoint.Offset - checkpoint.AnchorLength, checkpoint.AnchorLength) == checkpoint.AnchorHash;
        long offset = append ? checkpoint!.Offset : 0;
        var measurements = append ? Measurements.Restore(checkpoint!.State!) : new Measurements();
        string? creditScope = append ? checkpoint!.CreditScope : null;
        var credits = new List<CreditSnapshot>();
        var quotas = new List<QuotaObservation>();
        int malformed = append ? checkpoint!.Malformed : 0, oversized = append ? checkpoint!.Oversized : 0;
        int pending = 0; long committed = offset; AccountingEvent? tailEvent = null;
        int committedMalformed = malformed, committedOversized = oversized;
        file.Position = offset;
        using var bounded = new SnapshotStream(file, size - offset);
        using Stream stream = compressed ? new DecompressionStream(bounded) : bounded;

        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        using var lineBuffer = new MemoryStream();
        try
        {
            bool skip = false;
            long consumed = 0;
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                int begin = 0;
                while (begin < count)
                {
                    int end = Array.IndexOf(buffer, (byte)'\n', begin, count - begin);
                    if (end < 0)
                    {
                        if (!skip)
                        {
                            int segLen = count - begin;
                            if (lineBuffer.Length + segLen > JsonlTail.MaximumLineBytes) { skip = true; lineBuffer.SetLength(0); }
                            else lineBuffer.Write(buffer, begin, segLen);
                        }
                        break;
                    }

                    int chunkLen = end - begin;
                    long lineEnd = consumed + end + 1;
                    if (!skip && lineBuffer.Length == 0)
                    {
                        // Fast path: entire line lies inside the current read buffer (zero copy).
                        ProcessLine(buffer.AsMemory(begin, chunkLen), tail: false, oversizedLine: false, lineEnd);
                    }
                    else
                    {
                        if (!skip)
                        {
                            if (lineBuffer.Length + chunkLen > JsonlTail.MaximumLineBytes) { skip = true; lineBuffer.SetLength(0); }
                            else lineBuffer.Write(buffer, begin, chunkLen);
                        }
                        ProcessLine(skip ? ReadOnlyMemory<byte>.Empty : lineBuffer.GetBuffer().AsMemory(0, (int)lineBuffer.Length),
                            tail: false, oversizedLine: skip, lineEnd);
                        lineBuffer.SetLength(0);
                        skip = false;
                    }
                    begin = end + 1;
                }
                consumed += count;
            }
            if (skip || lineBuffer.Length > 0)
                ProcessLine(skip ? ReadOnlyMemory<byte>.Empty : lineBuffer.GetBuffer().AsMemory(0, (int)lineBuffer.Length),
                    tail: true, oversizedLine: skip, consumed);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        void ProcessLine(ReadOnlyMemory<byte> bytes, bool tail, bool oversizedLine, long lineEnd)
        {
            token.ThrowIfCancellationRequested();
            AccountingEvent? item = null;
            if (oversizedLine) oversized++;
            else if (bytes.Length > 0)
            {
                try { item = Project(bytes); }
                catch (JsonException) { if (tail) pending++; else malformed++; }
                catch (InvalidDataException) { malformed++; }
            }
            if (tail) tailEvent = item;
            else
            {
                if (item is not null) ApplyEvent(item);
                committed = offset + lineEnd;
                committedMalformed = malformed;
                committedOversized = oversized;
            }
        }

        void ApplyEvent(AccountingEvent item)
        {
            var entry = WithOwner(item.Event, path);
            measurements.Feed(entry);
            if (entry.Kind == "session_meta")
                creditScope = entry.Id == measurements.Ownership.Owner ? item.CreditScope : null;
            else if (entry.Type == "token_count" && entry.At is double at && measurements.Ownership.Owner is not null
                && !measurements.Ownership.IsInheritedUsage(entry))
            {
                if (item.CreditBalance is string balance) credits.Add(new(creditScope ?? "", (long)at, balance));
                foreach (var observation in item.QuotaObservations)
                    quotas.Add(creditScope is null ? observation : observation with { AccountKey = creditScope });
            }
        }

        long bytesRead = bounded.BytesRead;
        // Persist only completed lines. A valid EOF is emitted now and re-read on append;
        // its stable identity makes persistence idempotent.
        var state = measurements.Capture();
        string? committedScope = creditScope;
        if (tailEvent is not null) ApplyEvent(tailEvent);
        if (append && measurements.NeedsReplay) return Read(path, null, token);
        if (measurements.Ownership.Owner is null) throw new InvalidDataException("没有可识别的会话文件头。");
        var entries = (append ? measurements.ChangedSamples.Order().Select(i => measurements.Samples[i]) : measurements.Samples)
            .Select(s => Entry(s, measurements.Ownership)).ToArray();
        var diagnostics = new ParseDiagnostics(malformed, oversized, measurements.Ownership.Inherited, measurements.InvalidUsage,
            measurements.MissingTimestamps, pending, measurements.LegacySamples)
        {
            RevisedResponses = measurements.RevisedResponses, UnallocatedBaselines = measurements.UnallocatedBaselines,
            UnallocatedInput = measurements.UnallocatedInput, UnallocatedOutput = measurements.UnallocatedOutput,
            UnallocatedCached = measurements.UnallocatedCached, UnallocatedReasoning = measurements.UnallocatedReasoning
        };
        HistoryCheckpoint? next = compressed ? null : new(ProjectionVersion, size, committed, creation, write,
            (int)Math.Min(512, committed), Hash(file, 0, (int)Math.Min(512, committed)),
            (int)Math.Min(512, committed), Hash(file, Math.Max(0, committed - 512), (int)Math.Min(512, committed)),
            [], committedMalformed, committedOversized) { State = state, CreditScope = committedScope };
        return new(new(entries.DistinctBy(e => e.Id).ToArray(), diagnostics)
            { CreditSnapshots = credits.ToArray(), QuotaObservations = quotas.ToArray() }, next, bytesRead, append)
        {
            IsDelta = append,
            RemovedIds = measurements.SupersededSamples.Select(s => Entry(s, measurements.Ownership).Id).Distinct().ToArray()
        };
    }

    private static LogEvent WithOwner(LogEvent e, string path) => e.Kind == "session_meta" && e.Id is null
        ? e with { Id = "file:" + Path.GetFileName(path) } : e;

    private static UsageEntry Entry(Sample s, UsageOwnership ownership)
    {
        string owner = ownership.Owner!;
        string identity = s.ResponseId is string rid ? "response:" + owner + ":" + rid
            : "legacy:" + owner + ":" + s.TurnId + ":" + s.At?.ToString("R", CultureInfo.InvariantCulture)
                + ":" + s.Usage.Input + ":" + s.Usage.Cached + ":" + s.Usage.Output + ":" + s.Usage.Reasoning;
        return new(UsageEntry.Hash(identity), owner, ownership.Parent, ownership.Agent,
            s.At.HasValue ? (long)s.At.Value : null, s.Model ?? "未知模型", Normalize(s.ProjectPath ?? ""),
            s.Usage.Input, s.Usage.Cached, s.Usage.Output, s.Usage.Reasoning,
            s.Source == "legacy" ? "兼容记录" : s.Source == "response-revised" ? UsageEntry.RevisedEvidence : "逐请求记录")
            { Context = s.Context, ResponseId = s.ResponseId, TurnId = s.AccountingTurnId, CacheWriteInput = s.Usage.CacheWriteInput, Effort = s.Effort ?? "" };
    }

    // Zero-DOM pre-filter: validates complete JSON syntax via Utf8JsonReader so malformed
    // counts stay exact, while skipping JsonDocument DOM allocation on huge tool payloads.
    private static AccountingEvent? Project(ReadOnlyMemory<byte> line)
    {
        if (!ShouldParseAsDocument(line.Span)) return null;
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Non-object log record.");
        string kind = LogEvent.Text(root, "type") ?? "";
        if (kind is not ("session_meta" or "turn_context" or "token_usage_record" or "event_msg")) return null;
        var p = LogEvent.Field(root, "payload");
        if (p.ValueKind != JsonValueKind.Object) return null;
        var e = LogEvent.ParseElement(root, includeMessages: false);
        if (e is null) return null;
        bool tokenCount = kind == "event_msg" && e.Type == "token_count";
        return new(e)
        {
            CreditScope = kind == "session_meta" ? CreditSnapshot.ScopeFrom(p) : null,
            CreditBalance = tokenCount ? CreditSnapshot.BalanceFrom(p) : null,
            QuotaObservations = tokenCount && e.At is double at ? CodexQuotaReader.Read(p, (long)at) : []
        };
    }

    private static bool ShouldParseAsDocument(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8, isFinalBlock: true, state: default);
        if (!reader.Read()) throw new JsonException("Empty JSON line.");
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            if (reader.Read()) throw new JsonException("Trailing JSON tokens.");
            throw new InvalidDataException("Non-object log record.");
        }

        int kindMatch = 0; // 0 = unknown, 1 = relevant non-event_msg, 2 = event_msg, -1 = irrelevant
        int payloadState = 0; // 0 = unseen, 1 = object, -1 = non-object
        int eventSubtypeMatch = 0; // 0 = unseen, 1 = relevant, -1 = irrelevant

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException("Expected property name.");
            if (reader.ValueTextEquals("type"u8))
            {
                if (!reader.Read()) throw new JsonException("Unexpected EOF.");
                if (reader.TokenType == JsonTokenType.String)
                {
                    if (reader.ValueTextEquals("token_usage_record"u8)
                        || reader.ValueTextEquals("session_meta"u8)
                        || reader.ValueTextEquals("turn_context"u8))
                        kindMatch = 1;
                    else if (reader.ValueTextEquals("event_msg"u8))
                        kindMatch = 2;
                    else
                        kindMatch = -1;
                }
                else
                {
                    reader.Skip();
                    kindMatch = -1;
                }
            }
            else if (reader.ValueTextEquals("payload"u8))
            {
                if (!reader.Read()) throw new JsonException("Unexpected EOF.");
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    reader.Skip();
                    payloadState = -1;
                }
                else
                {
                    payloadState = 1;
                    if (kindMatch is 0 or 2)
                    {
                        // Scan payload top-level to check payload.type for event_msg.
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                        {
                            if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException("Expected property name.");
                            bool isType = reader.ValueTextEquals("type"u8);
                            if (!reader.Read()) throw new JsonException("Unexpected EOF.");
                            if (isType && reader.TokenType == JsonTokenType.String)
                            {
                                eventSubtypeMatch = reader.ValueTextEquals("token_count"u8)
                                    || reader.ValueTextEquals("task_started"u8)
                                    || reader.ValueTextEquals("turn_started"u8)
                                    || reader.ValueTextEquals("task_complete"u8)
                                    || reader.ValueTextEquals("task_completed"u8)
                                    || reader.ValueTextEquals("turn_complete"u8)
                                    || reader.ValueTextEquals("turn_aborted"u8)
                                    || reader.ValueTextEquals("item_completed"u8)
                                    || reader.ValueTextEquals("user_message"u8)
                                    ? 1 : -1;
                            }
                            else reader.Skip();
                        }
                    }
                    else reader.Skip();
                }
            }
            else
            {
                if (!reader.Read()) throw new JsonException("Unexpected EOF.");
                reader.Skip();
            }
        }
        if (reader.Read()) throw new JsonException("Trailing JSON tokens.");
        if (payloadState != 1) return false;
        if (kindMatch == 1) return true;
        if (kindMatch == 2) return eventSubtypeMatch == 1;
        return false;
    }

    private static string Hash(FileStream file, long at, int count)
    {
        if (at < 0) return "";
        file.Position = at;
        Span<byte> bytes = count <= 512 ? stackalloc byte[count] : new byte[count];
        file.ReadExactly(bytes);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(bytes, digest);
        return Convert.ToHexString(digest);
    }

    private static string Normalize(string path) => path.StartsWith("\\\\?\\", StringComparison.Ordinal) ? path[4..] : path;

    // Freeze this scan's length while Codex continues appending in another process.
    private sealed class SnapshotStream(Stream inner, long remaining) : Stream
    {
        public long BytesRead { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer[..(int)Math.Min(buffer.Length, remaining)]);
            if (read == 0 && remaining > 0) throw new EndOfStreamException("Source was truncated during the scan.");
            remaining -= read; BytesRead += read; return read;
        }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
