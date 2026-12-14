namespace CodexTokenMonitor.Core;

public sealed record Sample(double? At, string? ResponseId, string? TurnId, string? Model, Usage Usage,
    double? DurationMs, string Basis, string Source, string? ProjectPath = null)
{
    public UsageContext Context { get; init; } = UsageContext.Unknown;
    public string? Effort { get; init; }
    // Accounting associations are bounded by a real turn. Empty marks conflicting observations.
    public string? AccountingTurnId { get; init; }
    public double? TtftMs { get; init; }
    public double? Rate => DurationMs >= 50 && Usage.Output is > 0 ? Usage.Output * 1000d / DurationMs : null;
}
public sealed record UserMessage(string Id, double At, string Hash, string Preview, bool Canonical)
{
    public override string ToString() => $"{DateTimeOffset.FromUnixTimeMilliseconds((long)At).ToLocalTime():MM-dd HH:mm:ss}  {Preview}  [{Id[..Math.Min(Id.Length, 22)]}]";
}

public sealed record Selection(string Mode = "session", double? Start = null, double? End = null,
    string? FirstId = null, string? LastId = null, int? ResponseIndex = null);

public sealed record Statistics(int SampleCount, int TimedSamples, int CacheSamples, int LocatedSamples,
    decimal OutputTokens, decimal ReasoningTokens, decimal AllInputTokens, decimal InputTokens,
    decimal CachedInputTokens, decimal TimedOutputTokens, double DurationSeconds, double? Rate,
    double? CachePercent, string[] Models, double? Start, double? End, int RequestTimed, int StreamTimed)
{
    public static Sample[] SelectSamples(IReadOnlyList<Sample> samples, IReadOnlyList<UserMessage> messages, Selection selection) =>
        SelectSamples(samples, messages, selection, out _, out _);
    private static Sample[] SelectSamples(IReadOnlyList<Sample> samples, IReadOnlyList<UserMessage> messages, Selection selection, out double? start, out double? end)
    {
        start = selection.Start; end = selection.End;
        bool exclusive = false;
        if (selection.Mode == "messages")
        {
            int a = messages.ToList().FindIndex(m => m.Id == selection.FirstId);
            int b = messages.ToList().FindIndex(m => m.Id == selection.LastId);
            if (a < 0 || b < a) throw new ArgumentException("请选择有效且顺序正确的首尾消息。");
            start = messages[a].At;
            end = b + 1 < messages.Count ? messages[b + 1].At : null;
            exclusive = true;
        }
        else if (selection.Mode == "time" && (start is null || end is null || start > end))
            throw new ArgumentException("时间区间无效，结束时间必须晚于或等于开始时间。");
        else if (selection.Mode is not ("session" or "latest" or "response" or "time"))
            throw new ArgumentException("未知统计模式。");
        IEnumerable<Sample> chosen = samples;
        if (selection.Mode == "latest") chosen = samples.TakeLast(1);
        else if (selection.Mode == "response") chosen = selection.ResponseIndex is int index && index >= 0 && index < samples.Count
            ? [samples[index]] : throw new ArgumentException("请选择有效响应。");
        else if (selection.Mode is "time" or "messages")
        {
            double? from = start, until = end;
            chosen = samples.Where(s => s.At is double at && (!from.HasValue || at >= from) && (!until.HasValue || (exclusive ? at < until : at <= until)));
        }
        return chosen.ToArray();
    }
    public static Statistics Calculate(IReadOnlyList<Sample> samples, IReadOnlyList<UserMessage> messages, Selection selection)
    {
        var selected = SelectSamples(samples, messages, selection, out double? start, out double? end);
        var timed = selected.Where(s => s.Rate.HasValue).ToArray();
        var cached = selected.Where(s => s.Usage.CacheValid).ToArray();
        decimal output = timed.Sum(s => (decimal)(s.Usage.Output ?? 0));
        decimal inputs = cached.Sum(s => (decimal)s.Usage.Input!.Value);
        decimal cache = cached.Sum(s => (decimal)s.Usage.Cached!.Value);
        double seconds = timed.Sum(s => s.DurationMs!.Value) / 1000;
        return new(selected.Length, timed.Length, cached.Length, selected.Count(s => s.At.HasValue),
            selected.Sum(s => (decimal)(s.Usage.Output ?? 0)), selected.Sum(s => (decimal)(s.Usage.Reasoning ?? 0)),
            selected.Sum(s => (decimal)(s.Usage.Input ?? 0)), inputs, cache, output, seconds,
            seconds > 0 ? (double)output / seconds : null, inputs > 0 ? (double)(cache * 100 / inputs) : null,
            selected.Select(s => s.Model).OfType<string>().Distinct().Order().ToArray(), start, end,
            timed.Count(s => s.Basis == "request"), timed.Count(s => s.Basis == "stream"));
    }
}
