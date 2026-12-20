using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexTokenMonitor;

internal sealed record UpdateReleaseInfo(
    Version Version,
    string TagName,
    string ReleaseUrl,
    string Notes,
    DateTimeOffset? PublishedAt,
    string? PackageAssetName,
    string? PackageDownloadUrl,
    long? PackageSizeBytes,
    string? ChecksumAssetName,
    string? ChecksumDownloadUrl)
{
    internal bool SupportsAutoInstall =>
        !string.IsNullOrWhiteSpace(PackageDownloadUrl)
        && !string.IsNullOrWhiteSpace(PackageAssetName)
        && !string.IsNullOrWhiteSpace(ChecksumDownloadUrl);
}

internal sealed record UpdateCheckResult(
    Version CurrentVersion,
    UpdateReleaseInfo? LatestRelease,
    bool UpdateAvailable,
    string? ErrorMessage = null);

internal readonly record struct UpdateDownloadProgress(string Stage, long BytesReceived, long? TotalBytes)
{
    internal int? Percent => TotalBytes is > 0
        ? (int)Math.Clamp(Math.Round(BytesReceived * 100d / TotalBytes.Value), 0, 100)
        : null;
}

internal sealed record StagedUpdate(
    Version TargetVersion,
    string WorkRoot,
    string PayloadDirectory,
    string PayloadExecutablePath,
    string VerifiedSha256);

internal static class AppUpdater
{
    internal const string RepositorySlug = "spring-phy99/agent-token-monitor";
    internal const string LatestReleaseApiUrl = "https://api.github.com/repos/" + RepositorySlug + "/releases/latest";
    internal const string LatestReleaseWebUrl = "https://github.com/" + RepositorySlug + "/releases/latest";
    internal const string ReleasesPageUrl = "https://github.com/" + RepositorySlug + "/releases";
    internal static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(6);
    private const long MaxPackageBytes = 300L * 1024 * 1024;
    private const long MaxChecksumBytes = 256 * 1024;

    private static readonly string[] AllowedDownloadHosts =
    [
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "codeload.github.com"
    ];

    internal static Version CurrentVersion
    {
        get
        {
            var v = typeof(AppUpdater).Assembly.GetName().Version;
            return v is null ? new Version(0, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    internal static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string trimmed = raw.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[1..];
        int suffix = trimmed.IndexOfAny(['-', '+']);
        if (suffix >= 0) trimmed = trimmed[..suffix];
        if (!Version.TryParse(trimmed, out Version? parsed)) return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        return true;
    }

    internal static bool IsTrustedReleasePageUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return false;
        return uri.AbsolutePath.StartsWith("/" + RepositorySlug + "/", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.Equals("/" + RepositorySlug, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsTrustedDownloadUrl(string? url, bool allowLoopbackForTests = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        if (allowLoopbackForTests && uri.IsLoopback && uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        return AllowedDownloadHosts.Any(host => uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
    }

    internal static UpdateReleaseInfo? ParseReleaseJson(string json, bool allowLoopbackForTests = false)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;

        string? tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
        if (!TryParseVersion(tag, out var version)) return null;

        string rawUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? "" : "";
        string releaseUrl = IsTrustedReleasePageUrl(rawUrl) ? rawUrl : ReleasesPageUrl;
        string notes = root.TryGetProperty("body", out var bodyProp) ? (bodyProp.GetString() ?? "").Trim() : "";
        if (notes.Length > 8000) notes = notes[..8000] + "\n…";

        DateTimeOffset? publishedAt = null;
        if (root.TryGetProperty("published_at", out var pubProp) && pubProp.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(pubProp.GetString(), out var parsedDate))
            publishedAt = parsedDate;

        var assets = new List<(string Name, string Url, long? Size)>();
        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsProp.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                string? url = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() : null;
                long? size = asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out long s) && s >= 0 ? s : null;
                if (string.IsNullOrWhiteSpace(name) || !IsTrustedDownloadUrl(url, allowLoopbackForTests)) continue;
                assets.Add((name.Trim(), url!, size));
            }
        }

        // Prefer a Windows x64 zip package.
        var package = assets
            .Where(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.Name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(a => a.Name.Contains("AgentTokenMonitor", StringComparison.OrdinalIgnoreCase)
                || a.Name.Contains("CodexTokenMonitor", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();

        (string Name, string Url, long? Size) checksum = default;
        if (package.Name is not null)
        {
            checksum = assets.FirstOrDefault(a =>
                a.Name.Equals(package.Name + ".sha256", StringComparison.OrdinalIgnoreCase))
                is { Name: not null } exact ? exact
                : assets.FirstOrDefault(a =>
                    a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)
                    || a.Name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase)
                    || a.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase));
        }

        return new UpdateReleaseInfo(
            version,
            tag!,
            releaseUrl,
            notes,
            publishedAt,
            package.Name,
            package.Url,
            package.Size,
            checksum.Name,
            checksum.Url);
    }

    internal static bool TryExtractExpectedSha256(string content, string packageFileName, bool isDedicatedFile, out string sha256Hex)
    {
        sha256Hex = "";
        if (string.IsNullOrWhiteSpace(content)) return false;
        string[] lines = content.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string line in lines)
        {
            if (line.StartsWith('#')) continue;
            string[] parts = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && IsHexSha256(parts[0]))
            {
                string target = parts[1].Trim().TrimStart('*');
                string fileName = Path.GetFileName(target.Replace('/', '\\'));
                if (fileName.Equals(packageFileName, StringComparison.OrdinalIgnoreCase))
                {
                    sha256Hex = parts[0].ToLowerInvariant();
                    return true;
                }
            }
            else if (parts.Length == 1 && isDedicatedFile && lines.Length == 1 && IsHexSha256(parts[0]))
            {
                sha256Hex = parts[0].ToLowerInvariant();
                return true;
            }
        }
        return false;
    }

    private static bool IsHexSha256(string value)
    {
        if (value.Length != 64) return false;
        foreach (char c in value)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    internal static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AgentTokenMonitor", CurrentVersion.ToString(3)));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private static async Task<HttpResponseMessage> SendWithTrustedRedirectsAsync(
        HttpClient client,
        string url,
        HttpCompletionOption completionOption,
        CancellationToken token,
        bool allowLoopbackForTests = false)
    {
        string current = url;
        for (int hops = 0; hops <= 5; hops++)
        {
            if (!IsTrustedDownloadUrl(current, allowLoopbackForTests)
                && !current.Equals(LatestReleaseApiUrl, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("更新下载链接不在受信任的 GitHub 域名范围内。");

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            var response = await client.SendAsync(request, completionOption, token).ConfigureAwait(false);
            int code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                Uri next = location.IsAbsoluteUri ? location : new Uri(new Uri(current), location);
                response.Dispose();
                current = next.AbsoluteUri;
                continue;
            }
            return response;
        }
        throw new InvalidOperationException("更新下载重定向次数过多。");
    }

    internal static UpdateReleaseInfo? ParseReleaseRedirectLocation(
        string? locationHeader,
        string? baseDownloadPrefix = null,
        bool allowLoopbackForTests = false)
    {
        if (string.IsNullOrWhiteSpace(locationHeader)) return null;
        if (!Uri.TryCreate(locationHeader.Trim(), UriKind.Absolute, out Uri? uri)) return null;
        if (!allowLoopbackForTests && !IsTrustedReleasePageUrl(uri.AbsoluteUri)) return null;

        const string marker = "/releases/tag/";
        int idx = uri.AbsolutePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        string tag = Uri.UnescapeDataString(uri.AbsolutePath[(idx + marker.Length)..].Trim('/'));
        if (tag.Contains('/') || !TryParseVersion(tag, out var version)) return null;

        string versionText = version.ToString(3);
        string packageName = $"AgentTokenMonitor-v{versionText}-win-x64.zip";
        const string checksumName = "SHA256SUMS.txt";
        string downloadPrefix = baseDownloadPrefix is { Length: > 0 }
            ? baseDownloadPrefix.TrimEnd('/')
            : $"https://github.com/{RepositorySlug}/releases/download/{Uri.EscapeDataString(tag)}";
        string releaseUrl = IsTrustedReleasePageUrl(uri.AbsoluteUri) ? uri.AbsoluteUri : $"{ReleasesPageUrl}/tag/{Uri.EscapeDataString(tag)}";

        return new UpdateReleaseInfo(
            version,
            tag,
            releaseUrl,
            "已通过免限流通道检测到新版本；完整更新说明可点击「打开发布页」查看。",
            null,
            packageName,
            $"{downloadPrefix}/{Uri.EscapeDataString(packageName)}",
            null,
            checksumName,
            $"{downloadPrefix}/{checksumName}");
    }

    internal static async Task<UpdateCheckResult> CheckForUpdateAsync(
        CancellationToken token,
        Version? currentOverride = null,
        string? apiUrlOverride = null,
        HttpClient? httpClient = null,
        string? webLatestUrlOverride = null)
    {
        Version current = currentOverride ?? CurrentVersion;
        string apiUrl = apiUrlOverride ?? LatestReleaseApiUrl;
        string webLatestUrl = webLatestUrlOverride ?? LatestReleaseWebUrl;
        bool allowLoopback = apiUrlOverride is not null || webLatestUrlOverride is not null;
        bool ownsClient = httpClient is null;
        HttpClient client = httpClient ?? CreateHttpClient(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await SendWithTrustedRedirectsAsync(client, apiUrl, HttpCompletionOption.ResponseContentRead, token, allowLoopback).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new UpdateCheckResult(current, null, false, null);

            if ((int)response.StatusCode is 403 or 429)
            {
                // Shared proxy exit IPs frequently exhaust unauthenticated api.github.com quota (60/hr).
                // Silently fall back to reading the HTTP 302 Location header from github.com/.../releases/latest.
                var fallback = await CheckViaWebRedirectAsync(client, current, webLatestUrl, allowLoopback, token).ConfigureAwait(false);
                if (fallback is not null) return fallback;
                return new UpdateCheckResult(current, null, false, "GitHub API 匿名请求已达当前网络出口的每小时限额，且备用通道暂不可用，请稍后重试或切换网络节点。");
            }

            if (!response.IsSuccessStatusCode)
                return new UpdateCheckResult(current, null, false, $"GitHub 返回状态码 {(int)response.StatusCode}。");

            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var release = ParseReleaseJson(body, allowLoopback);
            if (release is null)
                return new UpdateCheckResult(current, null, false, null);

            return new UpdateCheckResult(current, release, release.Version > current, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return new UpdateCheckResult(current, null, false, "无法连接 GitHub 检查更新，请检查网络或代理设置。");
        }
        finally
        {
            if (ownsClient) client.Dispose();
        }
    }

    private static async Task<UpdateCheckResult?> CheckViaWebRedirectAsync(
        HttpClient client,
        Version current,
        string webLatestUrl,
        bool allowLoopback,
        CancellationToken token)
    {
        if (!IsTrustedDownloadUrl(webLatestUrl, allowLoopback)) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, webLatestUrl);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            int code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } loc)
            {
                Uri resolved = loc.IsAbsoluteUri ? loc : new Uri(new Uri(webLatestUrl), loc);
                string? loopbackDownloadBase = allowLoopback && resolved.IsLoopback
                    ? $"{resolved.Scheme}://{resolved.Authority}/download"
                    : null;
                var release = ParseReleaseRedirectLocation(resolved.AbsoluteUri, loopbackDownloadBase, allowLoopback);
                if (release is not null)
                    return new UpdateCheckResult(current, release, release.Version > current, null);
                // Redirecting to /releases (without /tag/...) means the repository has no published releases yet.
                if (resolved.AbsolutePath.TrimEnd('/').EndsWith("/releases", StringComparison.OrdinalIgnoreCase))
                    return new UpdateCheckResult(current, null, false, null);
            }
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new UpdateCheckResult(current, null, false, null);
            return null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static async Task<StagedUpdate> DownloadAndStageAsync(
        UpdateReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken token,
        string? workRootOverride = null,
        HttpClient? httpClient = null,
        bool allowLoopbackForTests = false)
    {
        if (!release.SupportsAutoInstall)
            throw new InvalidOperationException("此版本未提供可自动校验的安装包，请前往 GitHub 发布页手动下载。");

        string workRoot = workRootOverride
            ?? Path.Combine(Path.GetTempPath(), $"CodexTokenMonitor-Update-{release.Version.ToString(3)}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workRoot);
        bool succeeded = false;
        bool ownsClient = httpClient is null;
        HttpClient client = httpClient ?? CreateHttpClient(TimeSpan.FromMinutes(5));
        try
        {
            progress?.Report(new("正在获取 SHA-256 校验信息…", 0, null));
            string checksumText;
            using (var sumResp = await SendWithTrustedRedirectsAsync(client, release.ChecksumDownloadUrl!, HttpCompletionOption.ResponseHeadersRead, token, allowLoopbackForTests).ConfigureAwait(false))
            {
                sumResp.EnsureSuccessStatusCode();
                if (sumResp.Content.Headers.ContentLength is > MaxChecksumBytes)
                    throw new InvalidOperationException("校验文件体积异常，已中止更新。");
                checksumText = await sumResp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            }
            bool dedicated = release.ChecksumAssetName!.Equals(release.PackageAssetName! + ".sha256", StringComparison.OrdinalIgnoreCase);
            if (!TryExtractExpectedSha256(checksumText, release.PackageAssetName!, dedicated, out string expectedSha))
                throw new InvalidOperationException($"未能从 {release.ChecksumAssetName} 中解析出 {release.PackageAssetName} 的 SHA-256 校验值。");

            string zipPath = Path.Combine(workRoot, "package.zip");
            using (var pkgResp = await SendWithTrustedRedirectsAsync(client, release.PackageDownloadUrl!, HttpCompletionOption.ResponseHeadersRead, token, allowLoopbackForTests).ConfigureAwait(false))
            {
                pkgResp.EnsureSuccessStatusCode();
                long? total = pkgResp.Content.Headers.ContentLength ?? release.PackageSizeBytes;
                if (total is > MaxPackageBytes)
                    throw new InvalidOperationException("更新包体积超出安全上限，已中止下载。");

                await using var netStream = await pkgResp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var fileStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                byte[] buffer = new byte[65536];
                long received = 0;
                progress?.Report(new("正在下载更新包…", 0, total));
                int read;
                while ((read = await netStream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    received += read;
                    if (received > MaxPackageBytes)
                        throw new InvalidOperationException("更新包体积超出安全上限，已中止下载。");
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    progress?.Report(new("正在下载更新包…", received, total));
                }
            }

            progress?.Report(new("正在校验文件完整性…", 0, null));
            string actualSha;
            await using (var verifyStream = File.OpenRead(zipPath))
            {
                byte[] hash = await SHA256.HashDataAsync(verifyStream, token).ConfigureAwait(false);
                actualSha = Convert.ToHexString(hash).ToLowerInvariant();
            }
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actualSha), Encoding.ASCII.GetBytes(expectedSha)))
                throw new InvalidOperationException("更新包 SHA-256 校验失败，已取消安装。");

            progress?.Report(new("正在解压并验证程序版本…", 0, null));
            string staging = Path.Combine(workRoot, "staging");
            ExtractZipSafely(zipPath, staging);
            File.Delete(zipPath);

            string payloadDir = LocatePayloadRoot(staging)
                ?? throw new InvalidOperationException("更新包中未找到 CodexTokenMonitor.exe 及其运行文件。");
            string payloadExe = Path.Combine(payloadDir, "CodexTokenMonitor.exe");
            VerifyPayloadVersion(payloadExe, release.Version);

            succeeded = true;
            return new StagedUpdate(release.Version, workRoot, payloadDir, payloadExe, actualSha);
        }
        finally
        {
            if (ownsClient) client.Dispose();
            if (!succeeded) TryDeleteDirectory(workRoot);
        }
    }

    internal static void ExtractZipSafely(string zipPath, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        string destRoot = Path.GetFullPath(destinationDirectory);
        if (!destRoot.EndsWith(Path.DirectorySeparatorChar)) destRoot += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(relative)) continue;
            string fullPath = Path.GetFullPath(Path.Combine(destRoot, relative));
            if (!fullPath.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"更新包包含不安全的路径条目：{entry.FullName}");

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(fullPath);
                continue;
            }

            string? parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            entry.ExtractToFile(fullPath, overwrite: true);
        }
    }

    private static string? LocatePayloadRoot(string stagingRoot)
    {
        if (HasExecutablePayload(stagingRoot)) return stagingRoot;
        string[] subdirs = Directory.GetDirectories(stagingRoot);
        if (subdirs.Length == 1 && HasExecutablePayload(subdirs[0])) return subdirs[0];
        return null;
    }

    private static bool HasExecutablePayload(string dir) =>
        File.Exists(Path.Combine(dir, "CodexTokenMonitor.exe"))
        && File.Exists(Path.Combine(dir, "CodexTokenMonitor.dll"));

    internal static void VerifyPayloadVersion(string executablePath, Version expectedVersion)
    {
        string? fileVersion = FileVersionInfo.GetVersionInfo(executablePath).FileVersion;
        string expectedPrefix = expectedVersion.ToString(3);
        if (string.IsNullOrWhiteSpace(fileVersion)
            || (!fileVersion.Equals(expectedPrefix + ".0", StringComparison.Ordinal)
                && !fileVersion.Equals(expectedPrefix, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"更新包程序版本（{fileVersion ?? "未知"}）与发布版本（{expectedPrefix}）不一致。");
        }
    }

    internal static string ApplyFormalSideBySideUpdate(
        StagedUpdate staged,
        string rootDirectory,
        string manifestPath)
    {
        string versionText = staged.TargetVersion.ToString(3);
        string artifactsDir = Path.Combine(rootDirectory, "artifacts");
        string targetDir = Path.Combine(artifactsDir, $"preview-{versionText}");
        string tempTarget = Path.Combine(artifactsDir, $"preview-{versionText}.installing-{Guid.NewGuid():N}");
        CopyDirectoryContents(staged.PayloadDirectory, tempTarget);
        try
        {
            if (Directory.Exists(targetDir))
            {
                string displaced = Path.Combine(artifactsDir, $"preview-{versionText}.replaced-{Guid.NewGuid():N}");
                Directory.Move(targetDir, displaced);
                TryDeleteDirectory(displaced);
            }
            Directory.Move(tempTarget, targetDir);
        }
        catch
        {
            TryDeleteDirectory(tempTarget);
            throw;
        }

        string relativeExe = $"artifacts/preview-{versionText}/CodexTokenMonitor.exe";
        string fullExe = Path.Combine(targetDir, "CodexTokenMonitor.exe");
        VerifyPayloadVersion(fullExe, staged.TargetVersion);

        string json = JsonSerializer.Serialize(new
        {
            version = versionText,
            executable = relativeExe,
            updatedAtUtc = DateTimeOffset.UtcNow.ToString("o")
        }, new JsonSerializerOptions { WriteIndented = true });
        string tmpManifest = manifestPath + ".tmp";
        File.WriteAllText(tmpManifest, json, new UTF8Encoding(false));
        File.Move(tmpManifest, manifestPath, overwrite: true);
        TryDeleteDirectory(staged.WorkRoot);
        return fullExe;
    }

    internal static string PreparePortableUpdateScript(
        StagedUpdate staged,
        string installDirectory,
        int currentProcessId,
        IEnumerable<string> relaunchArguments)
    {
        EnsureDirectoryWritable(installDirectory);
        string scriptPath = Path.Combine(staged.WorkRoot, "apply-update.ps1");
        string argsJson = JsonSerializer.Serialize(relaunchArguments.ToArray());
        string argsFile = Path.Combine(staged.WorkRoot, "relaunch-args.json");
        File.WriteAllText(argsFile, argsJson, new UTF8Encoding(false));

        string script = $$"""
            $ErrorActionPreference = 'Stop'
            $waitPid = {{currentProcessId}}
            $installDir = '{{EscapePowerShellSingleQuoted(Path.GetFullPath(installDirectory))}}'
            $payloadDir = '{{EscapePowerShellSingleQuoted(Path.GetFullPath(staged.PayloadDirectory))}}'
            $workRoot = '{{EscapePowerShellSingleQuoted(Path.GetFullPath(staged.WorkRoot))}}'
            $argsFile = '{{EscapePowerShellSingleQuoted(Path.GetFullPath(argsFile))}}'
            $backupDir = Join-Path $workRoot 'backup'
            $logFile = Join-Path $workRoot 'update.log'

            function Write-Log([string]$msg) {
                Add-Content -LiteralPath $logFile -Value ("[{0:O}] {1}" -f [DateTimeOffset]::Now, $msg) -Encoding UTF8
            }

            try {
                Write-Log "Waiting for PID $waitPid to exit..."
                $deadline = [DateTime]::UtcNow.AddSeconds(25)
                while ([DateTime]::UtcNow -lt $deadline) {
                    $proc = Get-Process -Id $waitPid -ErrorAction SilentlyContinue
                    if (-not $proc) { break }
                    Start-Sleep -Milliseconds 150
                }
                if (Get-Process -Id $waitPid -ErrorAction SilentlyContinue) {
                    throw "Previous process $waitPid did not exit in time."
                }
                Start-Sleep -Milliseconds 250

                # Preserve user data strictly: never overwrite or delete data/ or local DB/settings files.
                function Is-Preserved([string]$rel) {
                    $norm = $rel.Replace('/', '\').TrimStart('\')
                    if ($norm -ieq 'data' -or $norm -ilike 'data\*') { return $true }
                    if ($norm -imatch '\.(sqlite|sqlite-wal|sqlite-shm|key)$') { return $true }
                    if ($norm -imatch '^(settings|last-run|ui-preview|ui-style|live-capture-.*)\.json$') { return $true }
                    return $false
                }

                New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
                $copied = New-Object System.Collections.Generic.List[string]
                $payloadFiles = Get-ChildItem -LiteralPath $payloadDir -Recurse -File
                try {
                    foreach ($src in $payloadFiles) {
                        $rel = $src.FullName.Substring($payloadDir.Length).TrimStart('\')
                        if (Is-Preserved $rel) { continue }
                        $dst = Join-Path $installDir $rel
                        $dstParent = Split-Path -Parent $dst
                        if ($dstParent) { New-Item -ItemType Directory -Path $dstParent -Force | Out-Null }
                        if (Test-Path -LiteralPath $dst -PathType Leaf) {
                            $bak = Join-Path $backupDir $rel
                            $bakParent = Split-Path -Parent $bak
                            if ($bakParent) { New-Item -ItemType Directory -Path $bakParent -Force | Out-Null }
                            Copy-Item -LiteralPath $dst -Destination $bak -Force
                        }
                        Copy-Item -LiteralPath $src.FullName -Destination $dst -Force
                        $copied.Add($rel)
                    }
                } catch {
                    Write-Log "Update copy failed: $($_.Exception.Message). Rolling back..."
                    foreach ($rel in $copied) {
                        $dst = Join-Path $installDir $rel
                        $bak = Join-Path $backupDir $rel
                        if (Test-Path -LiteralPath $bak -PathType Leaf) {
                            Copy-Item -LiteralPath $bak -Destination $dst -Force -ErrorAction SilentlyContinue
                        } elseif (Test-Path -LiteralPath $dst -PathType Leaf) {
                            Remove-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue
                        }
                    }
                    throw
                }

                $exe = Join-Path $installDir 'CodexTokenMonitor.exe'
                $argList = @()
                if (Test-Path -LiteralPath $argsFile -PathType Leaf) {
                    $parsed = Get-Content -LiteralPath $argsFile -Raw -Encoding UTF8 | ConvertFrom-Json
                    if ($parsed) { $argList = @($parsed) }
                }
                $psi = New-Object System.Diagnostics.ProcessStartInfo($exe)
                $psi.WorkingDirectory = $installDir
                $psi.UseShellExecute = $false
                foreach ($a in $argList) { [void]$psi.ArgumentList.Add([string]$a) }
                [void][System.Diagnostics.Process]::Start($psi)
                Write-Log "Relaunched updated executable."
                Start-Sleep -Milliseconds 400
                Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
            } catch {
                Write-Log "FATAL: $($_.Exception.Message)"
                exit 1
            }
            """;

        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return scriptPath;
    }

    internal static void LaunchPortableUpdater(string scriptPath)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动更新应用进程。");
    }

    internal static bool CanApplyInPlace(string? executablePath, string dataDirectory, out string? reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            reason = "无法确定当前程序所在路径，请前往发布页手动下载。";
            return false;
        }
        if (ReleaseHandoff.TryLocateFormalReleaseContext(executablePath, dataDirectory, out string rootDir, out _, out _))
        {
            try
            {
                EnsureDirectoryWritable(Path.Combine(rootDir, "artifacts"));
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                reason = "当前程序目录无写入权限，请前往发布页手动更新。";
                return false;
            }
        }
        string? installDir = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(installDir))
        {
            reason = "无法确定安装目录。";
            return false;
        }
        try
        {
            EnsureDirectoryWritable(installDir);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            reason = "当前安装目录无写入权限（例如受保护的系统目录），请前往发布页手动下载更新。";
            return false;
        }
    }

    internal static void OpenReleasePage(string? url)
    {
        string target = IsTrustedReleasePageUrl(url) ? url! : ReleasesPageUrl;
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private static void EnsureDirectoryWritable(string directory)
    {
        string probe = Path.Combine(directory, $".update-write-test-{Guid.NewGuid():N}");
        using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            fs.WriteByte(0);
        File.Delete(probe);
    }

    private static void CopyDirectoryContents(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (string dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, dir);
            Directory.CreateDirectory(Path.Combine(destinationDir, rel));
        }
        foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, file);
            string dst = Path.Combine(destinationDir, rel);
            string? parent = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.Copy(file, dst, overwrite: true);
        }
    }

    internal static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string EscapePowerShellSingleQuoted(string value) => value.Replace("'", "''");
}
