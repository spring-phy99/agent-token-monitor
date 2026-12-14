using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor.Telemetry;

public sealed class LocalUsageCollector : IAsyncDisposable
{
    public const int MaximumBody = 16 * 1024 * 1024;
    private readonly string data, key;
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stopping = new();
    private readonly SemaphoreSlim clients = new(4);
    private readonly SemaphoreSlim writing = new(1);
    private Task? work;
    private LiveCaptureStatus status = new(false);
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public LocalUsageCollector(string data, int port)
    {
        this.data = Path.GetFullPath(data); key = LiveCapture.Key(data);
        using (var store = new UsageStore(data)) { }
        listener = new(IPAddress.Loopback, port); listener.Start(16);
        status = (LiveCapture.Status(data) ?? status) with { Running = true, Error = null }; SaveStatus();
        work = RunAsync();
    }
    public Task Completion => work ?? Task.CompletedTask;
    private async Task RunAsync()
    {
        var running = new List<Task>();
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await clients.WaitAsync(stopping.Token).ConfigureAwait(false);
                TcpClient connection;
                try { connection = await listener.AcceptTcpClientAsync(stopping.Token).ConfigureAwait(false); }
                catch { clients.Release(); throw; }
                running.RemoveAll(t => t.IsCompleted);
                running.Add(HandleAndReleaseAsync(connection));
            }
        }
        catch (Exception ex) when (stopping.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        finally
        {
            listener.Stop(); await Task.WhenAll(running).ConfigureAwait(false);
            status = status with { Running = false }; SaveStatus();
        }
    }
    private async Task HandleAndReleaseAsync(TcpClient connection)
    {
        using (connection)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try { await HandleAsync(connection.GetStream(), timeout.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
            finally { clients.Release(); }
        }
    }
    private async Task HandleAsync(NetworkStream stream, CancellationToken token)
    {
        using var header = new MemoryStream(); var one = new byte[1]; int tail = 0;
        while (header.Length < 16_384)
        {
            if (await stream.ReadAsync(one, token).ConfigureAwait(false) != 1) return;
            header.WriteByte(one[0]); tail = ((tail << 8) | one[0]); if (tail == 0x0d0a0d0a) break;
        }
        if (tail != 0x0d0a0d0a) { await Reply(stream, 431, "{}", token); return; }
        string[] lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n"); string[] request = lines[0].Split(' ');
        if (request.Length != 3) { await Reply(stream, 400, "{}", token); return; }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1)) { int colon = line.IndexOf(':'); if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim(); }
        int length = 0;
        if (headers.ContainsKey("Transfer-Encoding") || headers.TryGetValue("Content-Length", out var lengthText)
            && (!int.TryParse(lengthText, out length) || length < 0 || length > MaximumBody))
        { await Reply(stream, 413, "{}", token); return; }
        // Consume a bounded request before returning an error; closing with unread bytes
        // makes Windows reset the TCP connection before the peer receives the response.
        byte[] bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (request[0] == "GET" && request[1] == "/health")
        { await Reply(stream, 200, JsonSerializer.Serialize(new { collector = "CodexTokenMonitor", dataId = LiveCapture.DataId(data) }), token); return; }
        string provided = headers.GetValueOrDefault(LiveCapture.Header, "");
        if (provided.Length != key.Length || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(provided), Encoding.ASCII.GetBytes(key)))
        { await Reply(stream, 401, "{}", token); return; }
        if (request[0] == "POST" && request[1] == "/control/stop")
        { await Reply(stream, 200, "{}", token); stopping.Cancel(); listener.Stop(); return; }
        if (request[0] != "POST" || request[1] != "/v1/logs") { await Reply(stream, 404, "{}", token); return; }
        if (!headers.ContainsKey("Content-Length"))
        { await Reply(stream, 413, "{}", token); return; }
        if (!headers.GetValueOrDefault("Content-Type", "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
        { await Reply(stream, 415, "{}", token); return; }
        try
        {
            string encoding = headers.GetValueOrDefault("Content-Encoding", "");
            if (encoding == "gzip")
            {
                using var packed = new MemoryStream(bytes); using var gzip = new GZipStream(packed, CompressionMode.Decompress);
                using var unpacked = new MemoryStream(); byte[] buffer = new byte[65536]; int read;
                while ((read = await gzip.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                { if (unpacked.Length + read > MaximumBody) throw new InvalidDataException("Decoded batch too large."); unpacked.Write(buffer, 0, read); }
                bytes = unpacked.ToArray();
            }
            else if (encoding.Length > 0) { await Reply(stream, 415, "{}", token); return; }
            var entries = OtelUsageParser.Parse(bytes);
            await writing.WaitAsync(token).ConfigureAwait(false);
            try
            {
                int inserted = 0;
                if (entries.Length > 0) { using var store = new UsageStore(data); inserted = store.AppendRealtime(entries); }
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                status = status with { Running = true, LastBatchAt = now, LastUsageAt = entries.Length > 0 ? now : status.LastUsageAt,
                    Received = status.Received + entries.Length, Inserted = status.Inserted + inserted, Ignored = status.Ignored + entries.Length - inserted, Error = null };
                SaveStatus();
            }
            finally { writing.Release(); }
            await Reply(stream, 200, "{}", token);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { await Reply(stream, 400, "{}", token); }
        catch (Microsoft.Data.Sqlite.SqliteException) { await Reply(stream, 503, "{}", token); }
    }
    private void SaveStatus()
    {
        string path = Path.Combine(data, "live-capture-status.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(status)); File.Move(path + ".tmp", path, true);
    }
    private static async Task Reply(NetworkStream stream, int status, string json, CancellationToken token)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        string name = status == 200 ? "OK" : "Rejected";
        byte[] header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {name}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, token).ConfigureAwait(false); await stream.WriteAsync(body, token).ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    {
        stopping.Cancel(); listener.Stop(); if (work is not null) await work.ConfigureAwait(false);
        clients.Dispose(); writing.Dispose(); stopping.Dispose();
    }
}
