namespace CodexTokenMonitor.Core;

public static class WorkBuddyPaths
{
    public static string DefaultHome => Environment.GetEnvironmentVariable("WORKBUDDY_HOME") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy");

    public static string? ResolveHome(string codexHome, string? explicitWorkBuddyHome = null, bool includeWorkBuddy = true)
    {
        if (!string.IsNullOrWhiteSpace(explicitWorkBuddyHome))
            return Path.GetFullPath(explicitWorkBuddyHome);
        if (!includeWorkBuddy) return null;
        if (!AntigravityPaths.PathsEqual(codexHome, SessionCatalog.DefaultHome)) return null;
        string defaultHome = DefaultHome;
        return Directory.Exists(Path.Combine(defaultHome, "projects")) ? Path.GetFullPath(defaultHome) : null;
    }

    public static string NormalizeModel(string? model, string? requestModelId, string? requestModelName)
    {
        string raw = FirstNonEmpty(model, requestModelId, requestModelName);
        if (raw.Length == 0) return "未知模型";
        if (raw.StartsWith("custom-local:", StringComparison.OrdinalIgnoreCase))
            raw = raw["custom-local:".Length..].Trim();
        int slash = raw.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < raw.Length)
            raw = raw[(slash + 1)..].Trim();
        return raw.Length > 0 ? raw.ToLowerInvariant() : "未知模型";
    }

    public static bool TryParseSubagentParent(string jsonlPath, out string parentSessionId)
    {
        parentSessionId = "";
        try
        {
            string? dir = Path.GetDirectoryName(jsonlPath);
            if (string.IsNullOrEmpty(dir)) return false;
            string leaf = Path.GetFileName(dir);
            if (!leaf.Equals("subagents", StringComparison.OrdinalIgnoreCase)) return false;
            string? parentDir = Path.GetDirectoryName(dir);
            if (string.IsNullOrEmpty(parentDir)) return false;
            string parentName = Path.GetFileName(parentDir).Trim();
            if (parentName.Length == 0) return false;
            parentSessionId = parentName;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static bool IsWorkBuddyLogPath(string path)
    {
        if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            string full = Path.GetFullPath(path);
            if (full.Contains($"{Path.DirectorySeparatorChar}.workbuddy{Path.DirectorySeparatorChar}projects{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!full.Contains($"{Path.DirectorySeparatorChar}projects{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!File.Exists(full)) return false;
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buf = new byte[(int)Math.Min(4096, stream.Length)];
            int read = stream.Read(buf, 0, buf.Length);
            if (read <= 0) return false;
            string head = System.Text.Encoding.UTF8.GetString(buf, 0, read);
            return head.Contains("codebuddy", StringComparison.OrdinalIgnoreCase)
                || head.Contains("workbuddy", StringComparison.OrdinalIgnoreCase)
                || head.Contains("\"rawUsage\"", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string FirstNonEmpty(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        return "";
    }
}
