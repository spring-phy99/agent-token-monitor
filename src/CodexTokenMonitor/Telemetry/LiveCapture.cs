using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor.Telemetry;

public static class LiveCapture
{
    public const string Header = "X-Codex-Token-Monitor";
    public static string Key(string data)
    {
        Directory.CreateDirectory(data); string path = Path.Combine(data, "live-collector.key");
        if (!File.Exists(path))
        {
            try { using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); var bytes = System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))); file.Write(bytes); }
            catch (IOException) when (File.Exists(path)) { }
        }
        string key = File.ReadAllText(path).Trim();
        if (key.Length != 64 || !key.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid local collector key.");
        return key;
    }
    public static async Task<bool> OnlineAsync(string data, int port, CancellationToken token = default)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(700) };
            using var response = await client.GetAsync($"http://127.0.0.1:{port}/health", token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            return json.RootElement.GetProperty("collector").GetString() == "CodexTokenMonitor"
                && json.RootElement.GetProperty("dataId").GetString() == DataId(data);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { return false; }
    }
    public static string DataId(string data) => UsageEntry.Hash(Path.GetFullPath(data).ToUpperInvariant())[..24];
    public static async Task<bool> EnsureStartedAsync(string data, int port, string? executable = null)
    {
        if (await OnlineAsync(data, port).ConfigureAwait(false)) return true;
        executable ??= Path.Combine(Path.GetDirectoryName(typeof(LiveCapture).Assembly.Location)!, "CodexTokenMonitor.exe");
        if (!File.Exists(executable)) return false;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--live-collector"); start.ArgumentList.Add("--data-dir"); start.ArgumentList.Add(Path.GetFullPath(data));
        start.ArgumentList.Add("--port"); start.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var process = Process.Start(start);
        for (int i = 0; i < 10; i++) { await Task.Delay(150).ConfigureAwait(false); if (await OnlineAsync(data, port).ConfigureAwait(false)) return true; if (process?.HasExited == true) break; }
        return false;
    }
    public static async Task StopAsync(string data, int port)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/control/stop"); request.Headers.Add(Header, Key(data));
        using var response = await client.SendAsync(request).ConfigureAwait(false); response.EnsureSuccessStatusCode();
    }
    public static LiveCaptureStatus? Status(string data)
    {
        try { string path = Path.Combine(data, "live-capture-status.json"); return File.Exists(path) ? JsonSerializer.Deserialize<LiveCaptureStatus>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }
}
