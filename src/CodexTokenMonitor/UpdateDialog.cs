using System.Globalization;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed class UpdateDialog : ThemedForm
{
    private readonly HistorySettings settings;
    private readonly string dataDirectory;
    private readonly Func<CancellationToken, Task<UpdateCheckResult>> checkUpdates;
    private readonly Func<UpdateReleaseInfo, IProgress<UpdateDownloadProgress>, CancellationToken, Task<StagedUpdate>> downloadAndStage;
    private readonly Action<StagedUpdate> applyStaged;
    private readonly string? currentExecutablePath;
    private readonly CancellationTokenSource lifetime = new();

    private readonly Label headline = new() { AutoSize = true, Font = Presentation.BoldTextFont(11.5f), Margin = new Padding(0, 0, 0, 4) };
    private readonly Label meta = new() { AutoSize = true, Font = Presentation.TextFont(8.5f), ForeColor = DashboardStyle.Muted, Margin = new Padding(0, 0, 0, 10) };
    private readonly TextBox notes = new()
    {
        Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None, Dock = DockStyle.Fill,
        BackColor = DashboardStyle.Surface, ForeColor = DashboardStyle.Ink,
        Font = Presentation.TextFont(9f), AccessibleName = "版本更新说明"
    };
    private readonly ProgressBar progressBar = new() { Dock = DockStyle.Top, Height = 10, Visible = false, Style = ProgressBarStyle.Marquee };
    private readonly Label progressLabel = new() { AutoSize = true, Font = Presentation.TextFont(8.5f), ForeColor = DashboardStyle.Muted, Visible = false, Margin = new Padding(0, 6, 0, 0) };
    private readonly ModernCheckBox autoCheckBox = new() { Text = "启动时自动检查更新", AutoSize = true, AccessibleName = "启动时自动检查更新", Margin = new Padding(0, 5, 0, 0) };
    private readonly Button updateButton = DashboardStyle.Button("立即更新", primary: true);
    private readonly Button openReleaseButton = DashboardStyle.Button("打开发布页");
    private readonly Button skipButton = DashboardStyle.Button("跳过此版本");
    private readonly Button recheckButton = DashboardStyle.Button("重新检查");
    private readonly Button closeButton = DashboardStyle.Button("关闭");

    private UpdateReleaseInfo? latestRelease;
    private CancellationTokenSource? downloadCts;
    private bool downloading;
    internal bool UpdateApplied { get; private set; }
    internal bool SkippedCurrentRelease { get; private set; }

    internal UpdateDialog(
        HistorySettings settings,
        string dataDirectory,
        UpdateCheckResult? initialResult = null,
        Func<CancellationToken, Task<UpdateCheckResult>>? checkUpdates = null,
        Func<UpdateReleaseInfo, IProgress<UpdateDownloadProgress>, CancellationToken, Task<StagedUpdate>>? downloadAndStage = null,
        Action<StagedUpdate>? applyStaged = null,
        string? currentExecutablePath = null)
    {
        this.settings = settings;
        this.dataDirectory = dataDirectory;
        this.checkUpdates = checkUpdates ?? (ct => AppUpdater.CheckForUpdateAsync(ct));
        this.downloadAndStage = downloadAndStage ?? ((rel, prog, ct) => AppUpdater.DownloadAndStageAsync(rel, prog, ct));
        this.applyStaged = applyStaged ?? DefaultApplyStaged;
        this.currentExecutablePath = currentExecutablePath ?? Environment.ProcessPath;

        Text = "软件更新";
        Font = Presentation.TextFont();
        BackColor = DashboardStyle.Ground;
        ForeColor = DashboardStyle.Ink;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, 420);
        MinimumSize = new Size(480, 340);
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = new Padding(20);

        var header = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Margin = Padding.Empty
        };
        header.Controls.AddRange([headline, meta]);

        var notesIsland = new WarmIsland { Dock = DockStyle.Fill, Padding = new Padding(14, 12, 14, 12) };
        notesIsland.Controls.Add(notes);

        var progressPanel = new Panel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 10, 0, 0) };
        progressPanel.Controls.Add(progressLabel);
        progressPanel.Controls.Add(progressBar);

        autoCheckBox.Checked = settings.AutoCheckUpdates;
        autoCheckBox.CheckedChanged += (_, _) =>
        {
            this.settings.AutoCheckUpdates = autoCheckBox.Checked;
            try { this.settings.Save(this.dataDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };

        updateButton.AccessibleName = "立即更新";
        openReleaseButton.AccessibleName = "打开发布页";
        skipButton.AccessibleName = "跳过此版本";
        recheckButton.AccessibleName = "重新检查";
        closeButton.AccessibleName = "关闭更新窗口";

        updateButton.Click += async (_, _) => await StartDownloadAndInstallAsync();
        openReleaseButton.Click += (_, _) =>
        {
            try { AppUpdater.OpenReleasePage(latestRelease?.ReleaseUrl); }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
        };
        skipButton.Click += (_, _) =>
        {
            if (latestRelease is null) return;
            this.settings.SkippedUpdateVersion = latestRelease.Version.ToString(3);
            try { this.settings.Save(this.dataDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            SkippedCurrentRelease = true;
            DialogResult = DialogResult.Cancel;
            Close();
        };
        recheckButton.Click += async (_, _) => await RunCheckAsync();
        closeButton.Click += (_, _) =>
        {
            if (downloading) { downloadCts?.Cancel(); return; }
            DialogResult = DialogResult.Cancel;
            Close();
        };

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(0, 12, 0, 0),
            ColumnCount = 2, RowCount = 1, Margin = Padding.Empty
        };
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new(SizeType.AutoSize));
        var actions = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Margin = Padding.Empty
        };
        actions.Controls.AddRange([updateButton, openReleaseButton, skipButton, recheckButton, closeButton]);
        footer.Controls.Add(autoCheckBox, 0, 0);
        footer.Controls.Add(actions, 1, 0);

        Controls.Add(notesIsland);
        Controls.Add(progressPanel);
        Controls.Add(header);
        Controls.Add(footer);
        CancelButton = closeButton;

        FormClosing += (_, _) =>
        {
            downloadCts?.Cancel();
            lifetime.Cancel();
        };

        if (initialResult is not null)
        {
            ApplyCheckResult(initialResult);
        }
        else
        {
            SetCheckingState();
            Shown += async (_, _) => await RunCheckAsync();
        }
    }

    private void SetCheckingState()
    {
        latestRelease = null;
        headline.Text = "正在检查更新…";
        meta.Text = $"当前版本 v{AppUpdater.CurrentVersion.ToString(3)} · 来源 GitHub Releases";
        notes.Text = "正在连接 GitHub 获取公开发布信息（仅读取版本号与更新说明，不上传任何本地数据）…";
        progressBar.Visible = true;
        progressBar.Style = ProgressBarStyle.Marquee;
        progressLabel.Visible = false;
        updateButton.Visible = false;
        skipButton.Visible = false;
        recheckButton.Visible = false;
        openReleaseButton.Visible = true;
        closeButton.Text = "关闭";
    }

    private async Task RunCheckAsync()
    {
        SetCheckingState();
        UpdateCheckResult result;
        try
        {
            result = await checkUpdates(lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (IsDisposed || lifetime.IsCancellationRequested) return;
        if (result.ErrorMessage is null)
        {
            settings.LastUpdateCheckUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            try { settings.Save(dataDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        ApplyCheckResult(result);
    }

    private void ApplyCheckResult(UpdateCheckResult result)
    {
        progressBar.Visible = false;
        progressLabel.Visible = false;
        latestRelease = result.LatestRelease;

        if (result.ErrorMessage is not null)
        {
            headline.Text = "检查更新未完成";
            meta.Text = $"当前版本 v{result.CurrentVersion.ToString(3)}";
            notes.Text = result.ErrorMessage + "\r\n\r\n你可以稍后重试，或点击「打开发布页」手动查看 GitHub Releases。";
            updateButton.Visible = false;
            skipButton.Visible = false;
            recheckButton.Visible = true;
            openReleaseButton.Visible = true;
            closeButton.Text = "关闭";
            return;
        }

        if (!result.UpdateAvailable || result.LatestRelease is not { } release)
        {
            headline.Text = "当前已是最新版本";
            meta.Text = $"当前版本 v{result.CurrentVersion.ToString(3)}"
                + (result.LatestRelease is { } latest ? $" · 最新发布 v{latest.Version.ToString(3)}" : " · 尚未发现公开新版本");
            notes.Text = result.LatestRelease is { Notes.Length: > 0 } rel
                ? rel.Notes.ReplaceLineEndings(Environment.NewLine)
                : "无需更新。开启「启动时自动检查更新」后，后续发布新版本时会自动提醒你。";
            updateButton.Visible = false;
            skipButton.Visible = false;
            recheckButton.Visible = true;
            openReleaseButton.Visible = true;
            closeButton.Text = "关闭";
            return;
        }

        headline.Text = $"发现新版本 v{release.Version.ToString(3)}";
        string pub = release.PublishedAt.HasValue
            ? " · 发布于 " + release.PublishedAt.Value.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "";
        meta.Text = $"当前 v{result.CurrentVersion.ToString(3)} → 最新 v{release.Version.ToString(3)}{pub}";

        bool canAuto = release.SupportsAutoInstall && AppUpdater.CanApplyInPlace(currentExecutablePath, dataDirectory, out string? cantReason);
        string? blocker = !release.SupportsAutoInstall
            ? "此版本未附带可自动校验的 ZIP 与 SHA-256 文件，请点击「打开发布页」手动下载。"
            : !canAuto ? (AppUpdater.CanApplyInPlace(currentExecutablePath, dataDirectory, out string? reason) ? null : reason) : null;

        string body = string.IsNullOrWhiteSpace(release.Notes) ? "此版本未附带详细更新说明。" : release.Notes;
        if (blocker is not null) body = $"[提示] {blocker}\n\n{body}";
        notes.Text = body.ReplaceLineEndings(Environment.NewLine);
        notes.Select(0, 0);

        updateButton.Visible = true;
        updateButton.Enabled = canAuto;
        skipButton.Visible = true;
        recheckButton.Visible = false;
        openReleaseButton.Visible = true;
        closeButton.Text = "稍后提醒";
        AcceptButton = canAuto ? updateButton : openReleaseButton;
    }

    private async Task StartDownloadAndInstallAsync()
    {
        if (downloading || latestRelease is not { } release) return;
        downloading = true;
        downloadCts?.Dispose();
        downloadCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        updateButton.Enabled = false;
        skipButton.Enabled = false;
        recheckButton.Visible = false;
        closeButton.Text = "取消下载";
        progressBar.Visible = true;
        progressBar.Style = ProgressBarStyle.Marquee;
        progressLabel.Visible = true;
        progressLabel.Text = "正在准备下载…";

        var reporter = new Progress<UpdateDownloadProgress>(p =>
        {
            if (IsDisposed) return;
            if (p.Percent is int pct)
            {
                if (progressBar.Style != ProgressBarStyle.Continuous) progressBar.Style = ProgressBarStyle.Continuous;
                progressBar.Value = Math.Clamp(pct, 0, 100);
                double mb = p.BytesReceived / 1048576d;
                double totalMb = p.TotalBytes!.Value / 1048576d;
                progressLabel.Text = $"{p.Stage} {pct}%（{mb:F1} / {totalMb:F1} MiB）";
            }
            else
            {
                if (progressBar.Style != ProgressBarStyle.Marquee) progressBar.Style = ProgressBarStyle.Marquee;
                progressLabel.Text = p.Stage;
            }
        });

        try
        {
            var staged = await Task.Run(() => downloadAndStage(release, reporter, downloadCts.Token), downloadCts.Token);
            if (IsDisposed || lifetime.IsCancellationRequested)
            {
                AppUpdater.TryDeleteDirectory(staged.WorkRoot);
                return;
            }
            progressBar.Style = ProgressBarStyle.Marquee;
            progressLabel.Text = "校验通过，正在应用更新并重启…";
            applyStaged(staged);
            UpdateApplied = true;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
            {
                downloading = false;
                progressBar.Visible = false;
                progressLabel.Visible = true;
                progressLabel.Text = "已取消下载。";
                updateButton.Enabled = true;
                skipButton.Enabled = true;
                closeButton.Text = "稍后提醒";
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                downloading = false;
                progressBar.Visible = false;
                progressLabel.Visible = true;
                progressLabel.Text = "自动更新失败：" + ex.Message;
                updateButton.Enabled = true;
                skipButton.Enabled = true;
                closeButton.Text = "关闭";
            }
        }
    }

    private void DefaultApplyStaged(StagedUpdate staged)
    {
        throw new InvalidOperationException("未配置更新应用回调。");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            downloadCts?.Dispose();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
