using System.Text;
using System.Text.Json;
using CodexTokenMonitor;
using CodexTokenMonitor.Core;
using CodexTokenMonitor.History;
using Microsoft.Data.Sqlite;
using Microsoft.VisualBasic.FileIO;
using ZstdSharp;

internal static class AccountingTests
{
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool value, string why) { checks++; if (!value) throw new InvalidOperationException("Accounting: " + why); }
        long at = DateTimeOffset.Parse("2026-10-20T00:00:00Z").ToUnixTimeMilliseconds();
        var review = new UsageEntry("review", "guardian", null, "自动审查", at, "codex-auto-review", "demo", 1_000_000, 800_000, 100_000, 40_000, "逐请求记录")
            { Context = new("chatgpt_http", true, "guardian") };
        var settings = new HistorySettings { UseReviewReference = true };
        var free = ApiPricing.Estimate([review], settings);
        Check(free.Usd == 0 && free.FreeReviews == 1 && free.Priced == 1 && free.Unpriced == 0 && free.Display.Contains("免费"), "ChatGPT-created review is zero charge, rather than unpriced");
        Check(free.ApiEquivalentUsd == .176m && free.ReferenceUsd == .176m && free.FreeReviewTokens == 1_100_000, "Independent API equivalent is preserved without adding it to fees");
        Check(UsageTotals.Of([review]).Total == 1_100_000, "Free review still contributes all raw processed tokens");
        Check(BillingPolicy.Classify(review with { At = BillingPolicy.FreeReviewFrom - 1 }) == ChargeKind.ReviewUnknown
            && BillingPolicy.Classify(review with { At = BillingPolicy.FreeReviewFrom }) == ChargeKind.FreeReview, "Conservative free-policy boundary includes start and never backdates the previous day");
        Check(BillingPolicy.Classify(review with { At = null }) == ChargeKind.ReviewUnknown, "Unknown completion date cannot establish historical free eligibility");
        Check(BillingPolicy.Classify(review with { Context = UsageContext.Unknown }) == ChargeKind.ReviewUnknown, "Alias alone is not authentication evidence");
        Check(BillingPolicy.Classify(review with { Context = new("chatgpt_http") }) == ChargeKind.ReviewUnknown, "Provider label alone is not account evidence");
        Check(BillingPolicy.Classify(review with { Context = new("custom", true, "guardian") }) == ChargeKind.ReviewUnknown, "Do not apply OpenAI subscription policy to a custom provider");
        Check(ApiPricing.Estimate([review with { Input = null, Cached = null }], settings).FreeReviews == 1, "Known free eligibility is independent of missing token fields");
        settings.UseReviewReference = false;
        var noReference = ApiPricing.Estimate([review], settings);
        Check(noReference.Usd == 0 && noReference.FreeReviews == 1 && noReference.ApiEquivalentUnpriced == 1, "Disabling the optional API reference cannot disable free eligibility");
        settings.Prices.Add(new("codex-auto-review", 999m, 999m, 999m));
        Check(ApiPricing.Estimate([review], settings).Usd == 0, "Custom price cannot turn an officially free check into a charge");
        settings = new() { UseReviewReference = true };
        var api = review with { Id = "api", ThreadId = "api", Context = new("openai", false, "guardian") };
        Check(ApiPricing.Estimate([api], settings).Usd == 0 && ApiPricing.Estimate([api], settings).ReferenceUsd == .176m
            && ApiPricing.Estimate([api], settings).BackendUnknown == 1, "API authentication does not establish the backend behind a review alias");
        var unknown = review with { Id = "unknown", ThreadId = "unknown", Context = UsageContext.Unknown };
        Check(ApiPricing.Estimate([unknown], settings).Display == "计费未知" && ApiPricing.Estimate([unknown], settings).ApiEquivalentUsd == .176m, "Unknown billing retains an optional technical reference without inventing a charge");
        var task = review with { Id = "task", ThreadId = "task", Agent = "子智能体", Model = "gpt-6.1-sol", Context = new("chatgpt_http", true, "thread_spawn") };
        Check(ApiPricing.Estimate([task], settings).Usd == 1.48m && !BillingPolicy.IsReview(task), "Ordinary subagents are estimated by their actual model and are not free safety checks");
        var actualReviewer = review with { Model = "gpt-5.6-luna" };
        Check(ApiPricing.Estimate([actualReviewer], settings).FreeReviews == 1 && ApiPricing.ReferenceModel(actualReviewer, settings) == "gpt-5.6-luna", "Guardian type also identifies a review whose model is explicitly logged");
        var july = api with { At = DateTimeOffset.Parse("2026-07-29T23:59:59Z").ToUnixTimeMilliseconds() };
        Check(ApiPricing.Estimate([july], settings).ApiEquivalentUsd == .176m && ApiPricing.ReferenceModel(july, settings).Contains("假设"), "Optional scenario has no unsupported historical backend switch");
        Check(ApiPricing.Estimate([july with { At = july.At + 1000 }], settings).ApiEquivalentUsd == .176m, "An arbitrary July boundary cannot change a scenario price");
        Check(ApiPricing.Estimate([api with { At = null }], settings).Unpriced == 1, "Undated alias has no invented historical model mapping");
        var mixed = ApiPricing.Estimate([task, review, unknown], settings);
        Check(mixed.Usd == 1.48m && mixed.ApiEquivalentUsd == 1.832m && mixed.Priced == 2 && mixed.FreeReviews == 1 && mixed.ReviewUnknown == 1, "Mixed totals separate fees, free checks and billing uncertainty");
        Check(mixed == ApiPricing.Estimate([task], settings).Plus(free).Plus(ApiPricing.Estimate([unknown], settings)), "All cost and provenance counters survive subtree and cumulative aggregation");
        var daily = HistoryQuery.Daily([task, review, unknown], settings: settings);
        Check(daily.Single().Cost == mixed && daily.Single().Totals.Total == 3_300_000, "Daily totals preserve processing volume while fees exclude free reviews");
        using (var chart = new UsageTrend { Size = new Size(1100, 280), CumulativeCost = true })
        {
            chart.SetDays(daily, [task, review, unknown], settings);
            Check(chart.CumulativeCosts()[^1] == mixed, "Cumulative fee curve obeys the same policy as tables");
        }
        string area = Path.Combine(root, "artifacts/tests/accounting-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(area);
        string log = Path.Combine(area, "review.jsonl");
        string Meta(string id, object? creator, string? provider = "chatgpt_http") => JsonSerializer.Serialize(new { timestamp = "2026-10-19T00:00:00Z", type = "session_meta", payload = new { id, creator_account_id = creator, model_provider = provider, source = new { subagent = new { other = "guardian" } } } }) + "\n";
        string usage = JsonSerializer.Serialize(new { timestamp = "2026-10-20T00:00:00Z", type = "token_usage_record", payload = new { thread_id = "guardian", response_id = "r", usage = new { input_tokens = 1000000, cached_input_tokens = 800000, output_tokens = 100000, reasoning_output_tokens = 40000 } } }) + "\n";
        string text = Meta("guardian", "sensitive-account-id") + "{\"type\":\"turn_context\",\"payload\":{\"model\":\"codex-auto-review\"}}\n"
            + Meta("embedded-parent", null, "openai") + usage;
        File.WriteAllText(log, text);
        var parsed = HistoryLogReader.Read(log);
        Check(parsed.Entries.Single().Context == review.Context && parsed.Entries.Single().Model == "codex-auto-review", "Own header supplies provenance; replayed parent metadata cannot change it");
        Check(!JsonSerializer.Serialize(parsed).Contains("sensitive-account-id"), "Only account-marker presence is retained, never its identifier");
        using (var compressor = new Compressor()) File.WriteAllBytes(log + ".zst", compressor.Wrap(Encoding.UTF8.GetBytes(text)).ToArray());
        Check(HistoryLogReader.Read(log + ".zst").Entries.SequenceEqual(parsed.Entries), "Compressed and plain sources preserve identical accounting metadata");
        using (var session = new SessionReader())
        {
            File.WriteAllText(log, text);
            session.Update([log]); Check(session.Measurements.Samples.Single().Context == review.Context, "Single-session live samples carry the same accounting context");
        }
        using (var json = JsonDocument.Parse("{\"model_provider\":\"openai\"}"))
            Check(UsageContext.FromSessionMeta(json.RootElement).ChatGptAccount is null, "Missing legacy creator field stays unknown, not API-key or free");
        using (var store = new UsageStore(area))
        {
            store.ReplaceFile(log, "fixture", parsed);
            Check(store.ReadAll().Single() == parsed.Entries.Single(), "SQLite round-trip preserves provenance and raw model/token fields");
            store.ReplaceFile(log + ".resumed", "fixture", new([parsed.Entries.Single() with { Context = UsageContext.Unknown }], new()));
            Check(store.ReadAll().Single().Context == review.Context, "A poorer resumed fragment cannot erase retained account evidence");
        }
        string legacy = Path.Combine(area, "legacy"); Directory.CreateDirectory(legacy);
        using (var db = new SqliteConnection("Data Source=" + Path.Combine(legacy, "usage.sqlite")))
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "CREATE TABLE events(id TEXT PRIMARY KEY,thread_id TEXT NOT NULL,parent_id TEXT,agent TEXT NOT NULL,at_ms INTEGER,model TEXT NOT NULL,project TEXT NOT NULL,input INTEGER,cached INTEGER,output INTEGER,reasoning INTEGER,evidence TEXT NOT NULL); INSERT INTO events VALUES('old','old',NULL,'自动审查',1792454400000,'codex-auto-review','demo',1000000,800000,100000,40000,'native');";
            command.ExecuteNonQuery();
        }
        using (var store = new UsageStore(legacy))
        {
            var old = store.ReadAll().Single();
            Check(old.Context == UsageContext.Unknown && old.Total == 1_100_000 && ApiPricing.Estimate([old], settings).ReviewUnknown == 1, "Old database upgrades additively without deleting history or manufacturing eligibility");
        }
        using var csv = new StringWriter(); UsageCsv.Details(csv, [review, unknown, task], settings);
        using (var parser = new TextFieldParser(new StringReader(csv.ToString())))
        {
            parser.SetDelimiters(","); parser.HasFieldsEnclosedInQuotes = true;
            var headers = parser.ReadFields()!;
            Dictionary<string, string> Read() => headers.Zip(parser.ReadFields()!).ToDictionary(p => p.First, p => p.Second);
            var a = Read(); var b = Read(); var c = Read();
            Check(a["日志模型"] == "codex-auto-review" && a["费用估算USD"] == "0" && a["API等价参考USD"] == "0.176" && a["免费审批Token"] == "1100000", "CSV preserves alias and separates zero fee from nonzero API equivalent");
            Check(b["费用估算USD"] == "" && b["审批计费未知请求"] == "1" && c["费用估算USD"] == "1.48", "CSV leaves unknown billing blank and retains task estimates");
            Check(a["计费规则来源"] == BillingPolicy.Source && a["ChatGPT身份标记"] == "有", "Export includes policy source and nonidentifying historical eligibility evidence");
        }
        Check(Presentation.CostTip(free).Contains("免费审批") && Presentation.CostTip(free).Split('\n').Length <= 3, "Free-review display stays explicit and concise");
        Console.WriteLine($"PASS: {checks} accounting assertions (eligibility, dates, references, no double charge, metadata privacy, migration, live/compressed logs and CSV).");
    }
    public static void Audit(string databaseDirectory, string output)
    {
        using var store = new UsageStore(databaseDirectory); var rows = store.ReadAll(); var settings = HistorySettings.Load(databaseDirectory);
        var cost = ApiPricing.Estimate(rows, settings);
        File.WriteAllText(output, JsonSerializer.Serialize(new { checkedAt = DateTimeOffset.Now, totals = UsageTotals.Of(rows), cost,
            provenance = rows.GroupBy(e => new { e.Context.Provider, e.Context.ChatGptAccount, e.Context.AgentKind }).Select(g => new { g.Key, requests = g.Count() }),
            reviews = rows.Where(BillingPolicy.IsReview).GroupBy(e => BillingPolicy.Status(e)).Select(g => new { status = g.Key, totals = UsageTotals.Of(g), cost = ApiPricing.Estimate(g, settings) }) }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Accounting audit: {rows.Length} records, {cost.FreeReviews} free approvals, {cost.ReviewUnknown} approval billing unknown, fee estimate ${cost.Usd:F2}, API equivalent ${cost.ApiEquivalentUsd:F2}.");
    }
    private static IEnumerable<Control> Controls(Control parent)
    { foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Controls(child)) yield return nested; } }
    public static void Gui(string root)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var context = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(context);
        int checks = 0;
        void Check(bool value, string why) { checks++; if (!value) throw new InvalidOperationException("Accounting GUI: " + why); }
        string area = Path.Combine(root, "artifacts/tests/accounting-ui-" + Guid.NewGuid().ToString("N"));
        string home = Path.Combine(area, "home"), data = Path.Combine(area, "data"), captures = Path.Combine(root, "artifacts/verification/v0.6.7");
        Directory.CreateDirectory(home); Directory.CreateDirectory(captures);
        long at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var review = new UsageEntry("review", "guardian", null, "自动审查", at, "codex-auto-review", @"D:\演示项目", 1_000_000, 800_000, 100_000, 40_000, "逐请求记录")
            { Context = new("chatgpt_http", true, "guardian") };
        var task = review with { Id = "task", ThreadId = "task", Model = "gpt-6.1-sol", Agent = "主会话", Context = new("chatgpt_http", true) };
        using (var store = new UsageStore(data)) store.ReplaceFile("synthetic", "1", new([review, task], new()));
        using var window = new UsageDashboard(home, data); window.Show(); var until = DateTime.UtcNow.AddSeconds(15);
        while (!window.LoadedHistory && DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(15); }
        Check(window.LoadedHistory, "Dashboard loads migrated provenance");
        var controls = Controls(window).ToArray(); var tabs = controls.OfType<TabControl>().Single(); tabs.SelectedIndex = 2; Application.DoEvents();
        var grid = tabs.SelectedTab!.Controls.OfType<DataGridView>().Single();
        var reviewRow = grid.Rows.Cast<DataGridViewRow>().Single(r => Convert.ToString(r.Cells[0].Value) == "codex-auto-review");
        Check(reviewRow.Cells[2].FormattedValue?.ToString() == "$0.00 · 免费", "Actual model grid labels the free reviewer without deleting its row");
        var metrics = controls.OfType<MetricsStrip>().Single();
        Check(metrics.Totals.Total == 2_200_000 && metrics.AccessibleDescription!.Contains("USD 1.48"), "Summary keeps task plus review tokens with task-only fee estimate");
        Check(!controls.OfType<Label>().Any(l => l.Text.Contains("免费审批 110 万 Token"))
            && controls.OfType<MetricsStrip>().Single().AccessibleDescription!.Contains("免费审批"),
            "Free processing remains in the accessible summary without a duplicate header banner");
        void Capture(Form form, string name)
        { Application.DoEvents(); form.Refresh(); using var image = new Bitmap(form.Width, form.Height); form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size)); image.Save(Path.Combine(captures, name + ".png")); }
        foreach (int width in new[] { 1280, 1920 }) { window.ClientSize = new Size(width, 860); Capture(window, "accounting-model-" + width); }
        using var requests = new RequestDetailsDialog("自动审批演示", [review], new()); requests.Show(); Application.DoEvents();
        var details = Controls(requests).OfType<DataGridView>().Single();
        Check(Convert.ToString(details.Rows[0].Cells[9].Value) == "免费审批（不占套餐额度）", "Request details expose the policy outcome");
        requests.Close();
        using var prices = new PricesDialog(["codex-auto-review"], new()); prices.Show();
        foreach (int width in new[] { 850, 1050 })
        {
            prices.ClientSize = new Size(width, 620); Application.DoEvents();
            var save = Controls(prices).OfType<Button>().Single(b => b.Text == "保存单价");
            Check(save.Parent!.ClientRectangle.Contains(save.Bounds) && prices.RectangleToClient(save.RectangleToScreen(save.ClientRectangle)).Bottom <= prices.ClientSize.Height, "Pricing actions remain visible at " + width);
            Capture(prices, "accounting-prices-" + width);
        }
        prices.Close(); window.Close(); Application.DoEvents();
        Console.WriteLine($"PASS: {checks} accounting GUI assertions (native free cells, retained token volume, policy detail and compact/wide pricing layouts).");
    }
}
