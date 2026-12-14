namespace CodexTokenMonitor;

internal sealed class RefreshSchedule(TimeProvider? provider = null)
{
    private readonly TimeProvider clock = provider ?? TimeProvider.System;
    private long? lastCompletion;
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    public TimeSpan Remaining => lastCompletion is long at
        ? TimeSpan.FromTicks(Math.Max(0, (Interval - clock.GetElapsedTime(at)).Ticks)) : TimeSpan.Zero;
    public bool Due => Remaining == TimeSpan.Zero;
    public void Reset() => lastCompletion = clock.GetTimestamp();
}
