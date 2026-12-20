using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.History;

internal static class UpdateTests
{
    internal static void Run(string root)
    {
        int checks = 0;
        void Check(bool ok, string why) { checks++; if (!ok) throw new InvalidOperationException("Update: " + why); }

        // 1. Version parsing & URL trust boundaries.
        Check(AppUpdater.TryParseVersion("v0.17.0", out var v17) && v17 == new Version(0, 17, 0), "Parse v-prefixed 3-part tag");
        Check(AppUpdater.TryParseVersion("0.17.2.0", out var v172) && v172 == new Version(0, 17, 2), "Normalize 4-part version");
        Check(!AppUpdater.TryParseVersion("not-a-version", out _), "Reject invalid version");
        Check(AppUpdater.IsTrustedReleasePageUrl("https://github.com/spring-phy99/agent-token-monitor/releases/tag/v0.17.0")
            && !AppUpdater.IsTrustedReleasePageUrl("https://github.com/evil/agent-token-monitor/releases/tag/v0.17.0")
            && !AppUpdater.IsTrustedReleasePageUrl("http://github.com/spring-phy99/agent-token-monitor/releases"),
            "Release page URL enforces HTTPS and exact repository");
        Check(AppUpdater.IsTrustedDownloadUrl("https://github.com/spring-phy99/agent-token-monitor/releases/download/v0.17.0/pkg.zip")
            && AppUpdater.IsTrustedDownloadUrl("https://objects.githubusercontent.com/github-production-release-asset/foo")
            && AppUpdater.IsTrustedDownloadUrl("https://release-assets.githubusercontent.com/foo")
            && !AppUpdater.IsTrustedDownloadUrl("http://github.com/spring-phy99/agent-token-monitor/releases/download/v0.17.0/pkg.zip")
            && !AppUpdater.IsTrustedDownloadUrl("https://evil.example/pkg.zip"),
            "Download URL restricts to trusted HTTPS GitHub hosts");

        // 2. Release JSON parsing: skip draft/prerelease, reject untrusted asset host, pick win-x64 zip + SHA256SUMS.txt.
        Check(AppUpdater.ParseReleaseJson("""{"tag_name":"v9.0.0","draft":true}""") is null, "Ignore draft release");
        Check(AppUpdater.ParseReleaseJson("""{"tag_name":"v9.0.0","prerelease":true}""") is null, "Ignore prerelease");
        string parsedJson = """
            {
              "tag_name": "v0.17.0",
              "html_url": "https://github.com/spring-phy99/agent-token-monitor/releases/tag/v0.17.0",
              "body": "### Highlights\n- Auto update",
              "published_at": "2026-12-20T12:00:00Z",
              "assets": [
                { "name": "evil.zip", "browser_download_url": "https://evil.example/evil.zip", "size": 100 },
                { "name": "AgentTokenMonitor-v0.17.0-win-x64.zip", "browser_download_url": "https://github.com/spring-phy99/agent-token-monitor/releases/download/v0.17.0/AgentTokenMonitor-v0.17.0-win-x64.zip", "size": 12345 },
                { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/spring-phy99/agent-token-monitor/releases/download/v0.17.0/SHA256SUMS.txt", "size": 120 }
              ]
            }
            """;
        var parsed = AppUpdater.ParseReleaseJson(parsedJson);
        Check(parsed is not null && parsed.Version == new Version(0, 17, 0) && parsed.SupportsAutoInstall
            && parsed.PackageAssetName == "AgentTokenMonitor-v0.17.0-win-x64.zip"
            && parsed.ChecksumAssetName == "SHA256SUMS.txt",
            "Parse release metadata and ignore untrusted assets");

        // 3b. Redirect location fallback parsing (used when api.github.com returns 403/429 rate limit).
        var fromRedirect = AppUpdater.ParseReleaseRedirectLocation("https://github.com/spring-phy99/agent-token-monitor/releases/tag/v0.18.0");
        Check(fromRedirect is not null && fromRedirect.Version == new Version(0, 18, 0) && fromRedirect.SupportsAutoInstall
            && fromRedirect.PackageDownloadUrl == "https://github.com/spring-phy99/agent-token-monitor/releases/download/v0.18.0/AgentTokenMonitor-v0.18.0-win-x64.zip"
            && fromRedirect.ChecksumDownloadUrl == "https://github.com/spring-phy99/agent-token-monitor/releases/download/v0.18.0/SHA256SUMS.txt",
            "Parse trusted release redirect Location into deterministic package + checksum URLs");
        Check(AppUpdater.ParseReleaseRedirectLocation("https://github.com/spring-phy99/agent-token-monitor/releases") is null
            && AppUpdater.ParseReleaseRedirectLocation("https://evil.example/spring-phy99/agent-token-monitor/releases/tag/v0.18.0") is null,
            "Reject untrusted redirect hosts and no-release redirects");

        // 3. SHA-256 parsing.
        string sampleHash = new string('a', 64);
        Check(AppUpdater.TryExtractExpectedSha256($"{sampleHash}  AgentTokenMonitor-v0.17.0-win-x64.zip\n", "AgentTokenMonitor-v0.17.0-win-x64.zip", false, out var extracted)
            && extracted == sampleHash, "Extract SHA-256 from SHA256SUMS.txt");
        Check(AppUpdater.TryExtractExpectedSha256(sampleHash, "AgentTokenMonitor-v0.17.0-win-x64.zip", true, out var singleExtracted)
            && singleExtracted == sampleHash, "Extract SHA-256 from single-line dedicated .sha256 file");
        Check(!AppUpdater.TryExtractExpectedSha256(sampleHash, "AgentTokenMonitor-v0.17.0-win-x64.zip", false, out _),
            "Reject unlabeled single-line hash in multi-file SHA256SUMS.txt");

        string area = Path.Combine(root, "artifacts", "tests", "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(area);
        try
        {
            // 4. Zip Slip protection.
            string badZip = Path.Combine(area, "slip.zip");
            using (var z = ZipFile.Open(badZip, ZipArchiveMode.Create))
            {
                var e = z.CreateEntry("../escape.txt");
                using var w = new StreamWriter(e.Open());
                w.Write("escape");
            }
            bool slipBlocked = false;
            try { AppUpdater.ExtractZipSafely(badZip, Path.Combine(area, "out")); }
            catch (InvalidDataException) { slipBlocked = true; }
            Check(slipBlocked && !File.Exists(Path.Combine(area, "escape.txt")), "Zip Slip traversal entry is rejected");

            // 5. Settings persistence for AutoCheckUpdates, SkippedUpdateVersion, LastUpdateCheckUtcMs.
            string settingsDir = Path.Combine(area, "settings-data");
            var savedSettings = new HistorySettings
            {
                AutoCheckUpdates = false,
                SkippedUpdateVersion = "0.17.0",
                LastUpdateCheckUtcMs = 1_797_000_000_000
            };
            savedSettings.Save(settingsDir);
            var loaded = HistorySettings.Load(settingsDir);
            Check(!loaded.AutoCheckUpdates && loaded.SkippedUpdateVersion == "0.17.0" && loaded.LastUpdateCheckUtcMs == 1_797_000_000_000,
                "Update preferences persist through settings.json");
            var cloned = loaded.Clone();
            Check(!cloned.AutoCheckUpdates && cloned.SkippedUpdateVersion == "0.17.0" && cloned.LastUpdateCheckUtcMs == 1_797_000_000_000,
                "Clone preserves update preferences");

            // 6. End-to-end offline HTTP check + download + SHA-256 verification + mismatch rejection + formal side-by-side install + portable script verification.
            string realAppExe = Path.Combine(root, "src", "CodexTokenMonitor", "bin", "Release", "net10.0-windows", "win-x64", "CodexTokenMonitor.exe");
            string realAppDll = Path.ChangeExtension(realAppExe, ".dll");
            Check(File.Exists(realAppExe) && File.Exists(realAppDll), "Built Release executable exists for staging test");
            Version realVersion = AppUpdater.CurrentVersion;
            Version olderVersion = new(Math.Max(0, realVersion.Major), Math.Max(0, realVersion.Minor), Math.Max(0, realVersion.Build - 1));
            if (olderVersion == realVersion) olderVersion = new Version(0, 0, 1);

            string goodZipPath = Path.Combine(area, $"AgentTokenMonitor-v{realVersion.ToString(3)}-win-x64.zip");
            using (var z = ZipFile.Open(goodZipPath, ZipArchiveMode.Create))
            {
                z.CreateEntryFromFile(realAppExe, "CodexTokenMonitor.exe");
                z.CreateEntryFromFile(realAppDll, "CodexTokenMonitor.dll");
                var marker = z.CreateEntry("version-marker.txt");
                using var w = new StreamWriter(marker.Open());
                w.Write("updated-" + realVersion.ToString(3));
            }
            byte[] zipBytes = File.ReadAllBytes(goodZipPath);
            string goodSha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
            string goodChecksumText = $"{goodSha}  {Path.GetFileName(goodZipPath)}\n";
            string badChecksumText = $"{new string('0', 64)}  {Path.GetFileName(goodZipPath)}\n";

            int port = FreePort();
            string baseUrl = $"http://127.0.0.1:{port}/";
            using var listener = new HttpListener();
            listener.Prefixes.Add(baseUrl);
            listener.Start();
            bool serveBadHash = false;
            bool serveApiRateLimit = false;
            bool webHasRelease = true;
            using var serverCts = new CancellationTokenSource();
            var serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync().WaitAsync(serverCts.Token); }
                    catch { break; }
                    string path = ctx.Request.Url?.AbsolutePath ?? "/";
                    if (path == "/latest")
                    {
                        if (serveApiRateLimit)
                        {
                            ctx.Response.StatusCode = 403;
                            byte[] err = Encoding.UTF8.GetBytes("""{"message":"API rate limit exceeded"}""");
                            ctx.Response.ContentType = "application/json";
                            ctx.Response.ContentLength64 = err.Length;
                            await ctx.Response.OutputStream.WriteAsync(err);
                        }
                        else
                        {
                            string payload = JsonSerializer.Serialize(new
                            {
                                tag_name = "v" + realVersion.ToString(3),
                                html_url = $"https://github.com/spring-phy99/agent-token-monitor/releases/tag/v{realVersion.ToString(3)}",
                                body = "Offline loopback release notes",
                                published_at = "2026-12-20T12:00:00Z",
                                assets = new object[]
                                {
                                    new { name = Path.GetFileName(goodZipPath), browser_download_url = baseUrl + "pkg.zip", size = zipBytes.LongLength },
                                    new { name = "SHA256SUMS.txt", browser_download_url = baseUrl + "SHA256SUMS.txt", size = goodChecksumText.Length }
                                }
                            });
                            byte[] data = Encoding.UTF8.GetBytes(payload);
                            ctx.Response.ContentType = "application/json";
                            ctx.Response.ContentLength64 = data.Length;
                            await ctx.Response.OutputStream.WriteAsync(data);
                        }
                    }
                    else if (path == "/web-latest")
                    {
                        ctx.Response.StatusCode = 302;
                        ctx.Response.Headers["Location"] = webHasRelease
                            ? baseUrl + $"spring-phy99/agent-token-monitor/releases/tag/v{realVersion.ToString(3)}"
                            : baseUrl + "spring-phy99/agent-token-monitor/releases";
                    }
                    else if (path == "/pkg.zip" || path == $"/download/{Path.GetFileName(goodZipPath)}")
                    {
                        ctx.Response.ContentType = "application/zip";
                        ctx.Response.ContentLength64 = zipBytes.Length;
                        await ctx.Response.OutputStream.WriteAsync(zipBytes);
                    }
                    else if (path == "/SHA256SUMS.txt" || path == "/download/SHA256SUMS.txt")
                    {
                        byte[] data = Encoding.UTF8.GetBytes(serveBadHash ? badChecksumText : goodChecksumText);
                        ctx.Response.ContentType = "text/plain";
                        ctx.Response.ContentLength64 = data.Length;
                        await ctx.Response.OutputStream.WriteAsync(data);
                    }
                    else
                    {
                        ctx.Response.StatusCode = 404;
                    }
                    ctx.Response.Close();
                }
            });

            try
            {
                using var http = AppUpdater.CreateHttpClient(TimeSpan.FromSeconds(10));
                var checkResult = AppUpdater.CheckForUpdateAsync(CancellationToken.None, olderVersion, baseUrl + "latest", http, baseUrl + "web-latest").GetAwaiter().GetResult();
                Check(checkResult.UpdateAvailable && checkResult.LatestRelease is not null && checkResult.ErrorMessage is null,
                    "Offline loopback check detects newer release");

                // 403 rate limit seamlessly falls back to HTTP 302 web redirect (both with and without published releases).
                serveApiRateLimit = true;
                webHasRelease = false;
                var fallbackEmpty = AppUpdater.CheckForUpdateAsync(CancellationToken.None, olderVersion, baseUrl + "latest", http, baseUrl + "web-latest").GetAwaiter().GetResult();
                Check(!fallbackEmpty.UpdateAvailable && fallbackEmpty.ErrorMessage is null,
                    "403 rate limit falls back cleanly when repository has no releases yet");

                webHasRelease = true;
                var fallbackFound = AppUpdater.CheckForUpdateAsync(CancellationToken.None, olderVersion, baseUrl + "latest", http, baseUrl + "web-latest").GetAwaiter().GetResult();
                Check(fallbackFound.UpdateAvailable && fallbackFound.ErrorMessage is null && fallbackFound.LatestRelease is { SupportsAutoInstall: true },
                    "403 rate limit falls back silently to web redirect and resolves package + checksum URLs");
                string fallbackWork = Path.Combine(area, "fallback-work");
                var fallbackStaged = AppUpdater.DownloadAndStageAsync(fallbackFound.LatestRelease!, null, CancellationToken.None, fallbackWork, http, allowLoopbackForTests: true).GetAwaiter().GetResult();
                Check(fallbackStaged.VerifiedSha256 == goodSha, "Fallback release URLs download and pass SHA-256 verification");
                AppUpdater.TryDeleteDirectory(fallbackWork);
                serveApiRateLimit = false;

                var upToDate = AppUpdater.CheckForUpdateAsync(CancellationToken.None, realVersion, baseUrl + "latest", http, baseUrl + "web-latest").GetAwaiter().GetResult();
                Check(!upToDate.UpdateAvailable && upToDate.ErrorMessage is null, "Current version is reported as up to date");

                // Bad SHA-256 must fail and clean up work dir.
                serveBadHash = true;
                string badWork = Path.Combine(area, "bad-hash-work");
                bool hashFailed = false;
                try
                {
                    AppUpdater.DownloadAndStageAsync(checkResult.LatestRelease!, null, CancellationToken.None, badWork, http, allowLoopbackForTests: true).GetAwaiter().GetResult();
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("SHA-256"))
                {
                    hashFailed = true;
                }
                Check(hashFailed && !Directory.Exists(badWork), "Tampered or mismatched SHA-256 aborts install and cleans staging");

                // Valid SHA-256 downloads, verifies, stages, and applies side-by-side formal layout.
                serveBadHash = false;
                string formalWork = Path.Combine(area, "formal-work");
                var staged = AppUpdater.DownloadAndStageAsync(checkResult.LatestRelease!, null, CancellationToken.None, formalWork, http, allowLoopbackForTests: true).GetAwaiter().GetResult();
                Check(staged.VerifiedSha256 == goodSha && File.Exists(staged.PayloadExecutablePath), "Verified download produces valid staged executable");

                string formalRoot = Path.Combine(area, "formal-root");
                Directory.CreateDirectory(Path.Combine(formalRoot, "artifacts"));
                string manifestPath = Path.Combine(formalRoot, "artifacts", "current-release.json");
                string installedExe = AppUpdater.ApplyFormalSideBySideUpdate(staged, formalRoot, manifestPath);
                Check(File.Exists(installedExe) && File.Exists(manifestPath) && !Directory.Exists(formalWork)
                    && File.ReadAllText(manifestPath).Contains($"preview-{realVersion.ToString(3)}"),
                    "Formal side-by-side update extracts version folder, updates manifest, and cleans temp dir");

                // Portable script generation preserves data/ directory.
                string portableWork = Path.Combine(area, "portable-work");
                var stagedPortable = AppUpdater.DownloadAndStageAsync(checkResult.LatestRelease!, null, CancellationToken.None, portableWork, http, allowLoopbackForTests: true).GetAwaiter().GetResult();
                string portableDir = Path.Combine(area, "portable-app");
                Directory.CreateDirectory(Path.Combine(portableDir, "data"));
                File.WriteAllText(Path.Combine(portableDir, "data", "usage.sqlite"), "keep-me");
                string scriptPath = AppUpdater.PreparePortableUpdateScript(stagedPortable, portableDir, 999_999, ["--data-dir", Path.Combine(portableDir, "data")]);
                string scriptText = File.ReadAllText(scriptPath);
                Check(File.Exists(scriptPath) && scriptText.Contains("Is-Preserved") && scriptText.Contains("data\\*") && scriptText.Contains("Rolling back"),
                    "Portable updater script preserves user data and includes rollback logic");
            }
            finally
            {
                serverCts.Cancel();
                listener.Stop();
                try { serverTask.Wait(2000); } catch { }
            }

            // 7. UpdateDialog GUI interaction test (skip version & toggle auto-check).
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string uiDataDir = Path.Combine(area, "ui-data");
            var uiSettings = new HistorySettings { AutoCheckUpdates = true };
            var mockRelease = new UpdateReleaseInfo(
                new Version(0, 99, 0), "v0.99.0",
                "https://github.com/spring-phy99/agent-token-monitor/releases/tag/v0.99.0",
                "Test release notes", DateTimeOffset.UtcNow,
                "AgentTokenMonitor-v0.99.0-win-x64.zip",
                "https://github.com/spring-phy99/agent-token-monitor/releases/download/v0.99.0/AgentTokenMonitor-v0.99.0-win-x64.zip",
                1024, "SHA256SUMS.txt",
                "https://github.com/spring-phy99/agent-token-monitor/releases/download/v0.99.0/SHA256SUMS.txt");
            var uiInitial = new UpdateCheckResult(new Version(0, 16, 10), mockRelease, true, null);
            using var dialog = new UpdateDialog(uiSettings, uiDataDir, uiInitial, currentExecutablePath: Path.Combine(area, "portable-app", "CodexTokenMonitor.exe"));
            dialog.Shown += (_, _) =>
            {
                var autoBox = Descendants(dialog).OfType<CheckBox>().Single(c => c.AccessibleName == "启动时自动检查更新");
                var updateBtn = Descendants(dialog).OfType<Button>().Single(c => c.AccessibleName == "立即更新");
                var skipBtn = Descendants(dialog).OfType<Button>().Single(c => c.AccessibleName == "跳过此版本");
                Check(autoBox.Checked && updateBtn.Visible && updateBtn.Enabled && skipBtn.Visible,
                    "Update dialog shows auto-check enabled and both update and skip buttons");
                autoBox.Checked = false;
                skipBtn.PerformClick();
            };
            dialog.ShowDialog();
            var reloadedUi = HistorySettings.Load(uiDataDir);
            Check(dialog.SkippedCurrentRelease && !reloadedUi.AutoCheckUpdates && reloadedUi.SkippedUpdateVersion == "0.99.0",
                "Skipping a release and toggling auto-check persist cleanly");
        }
        finally
        {
            if (Directory.Exists(area)) Directory.Delete(area, recursive: true);
        }

        Console.WriteLine($"PASS: {checks} auto-update assertions (versioning, URL trust, SHA-256, Zip Slip, formal & portable staging, dialog).");
    }

    private static int FreePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            yield return c;
            foreach (var n in Descendants(c)) yield return n;
        }
    }
}
