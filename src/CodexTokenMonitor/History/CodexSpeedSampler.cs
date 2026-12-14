namespace CodexTokenMonitor.History;

internal sealed class CodexSpeedSampler(string home, string dataDirectory)
{
    private readonly Lock gate = new();
    private CodexSpeedLogCursor? cursor;

    // The full scan and the tray sampler can overlap. Advance only after durable storage.
    internal void Poll(CancellationToken token, UsageStore? openStore = null)
    {
        lock (gate)
        {
            var batch = CodexSpeedTierReader.Read(home, cursor, token);
            if (batch is null) return;
            if (batch.Evidence.Count > 0)
            {
                using var ownedStore = openStore is null ? new UsageStore(dataDirectory) : null;
                (openStore ?? ownedStore!).ApplySpeedEvidence(batch.Evidence, token);
            }
            cursor = batch.Cursor;
        }
    }
}
