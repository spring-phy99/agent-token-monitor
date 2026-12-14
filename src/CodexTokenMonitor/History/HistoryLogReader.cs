namespace CodexTokenMonitor.History;

// A single canonical parser serves both full history and append scans.
public static class HistoryLogReader
{
    public static ParsedHistory Read(string path, CancellationToken token = default) =>
        HistoryProjectionReader.Read(path, null, token).Parsed;
}
