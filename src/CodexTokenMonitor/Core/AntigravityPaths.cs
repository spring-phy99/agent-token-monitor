using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexTokenMonitor.Core;

public static class AntigravityPaths
{
    private static readonly Regex LabelTierRegex = new(@"\((minimal|low|medium|high|xhigh)\)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SlugTierRegex = new(@"-(?:tiered-)?(minimal|low|medium|high|xhigh)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string DefaultHome => Environment.GetEnvironmentVariable("ANTIGRAVITY_HOME") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity");

    public static string? ResolveHome(string codexHome, string? explicitAntigravityHome = null, bool includeAntigravity = true)
    {
        if (!string.IsNullOrWhiteSpace(explicitAntigravityHome))
            return Path.GetFullPath(explicitAntigravityHome);
        if (!includeAntigravity) return null;
        if (!PathsEqual(codexHome, SessionCatalog.DefaultHome)) return null;
        string defaultHome = DefaultHome;
        return Directory.Exists(defaultHome) ? Path.GetFullPath(defaultHome) : null;
    }

    public static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            string na = Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string nb = Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static string NormalizeEffort(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string value = raw.Trim().ToLowerInvariant();
        return value switch
        {
            "minimal" or "low" or "medium" or "high" or "xhigh" or "none" => value,
            "extra_high" or "extra-high" or "very_high" => "xhigh",
            _ => value.Length <= 24 ? value : ""
        };
    }

    public static (string Model, string Effort) NormalizeModelAndEffort(string? rawSlug, string? displayLabel)
    {
        string slug = (rawSlug ?? "").Trim();
        string label = (displayLabel ?? "").Trim();
        string effort = "";

        if (label.Length > 0)
        {
            var m = LabelTierRegex.Match(label);
            if (m.Success) effort = NormalizeEffort(m.Groups[1].Value);
        }

        if (slug.Length > 0)
        {
            var m = SlugTierRegex.Match(slug);
            if (m.Success)
            {
                string slugEffort = NormalizeEffort(m.Groups[1].Value);
                if (effort.Length == 0) effort = slugEffort;
                // Strip known Antigravity effort/tier suffix from Gemini/Claude model slugs so pricing matches the base model.
                if (slug.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)
                    || slug.StartsWith("claude-", StringComparison.OrdinalIgnoreCase))
                {
                    slug = slug[..m.Index];
                }
            }
            if (slug.Equals("gemini-4-helium", StringComparison.OrdinalIgnoreCase))
                slug = "gemini-helium";
            return (slug, effort);
        }

        if (label.Length > 0)
        {
            string baseLabel = LabelTierRegex.Replace(label, "").Trim();
            string derived = baseLabel.ToLowerInvariant() switch
            {
                "gemini 4 carbon" or "gemini carbon" => "gemini-4-carbon",
                "gemini 4 neon" or "gemini neon" => "gemini-4-neon",
                "gemini helium" or "gemini 4 helium" => "gemini-helium",
                "gemini 4 hydrogen" or "gemini hydrogen" => "gemini-4-hydrogen",
                "claude opus 5.5" => "claude-opus-5-5",
                "claude sonnet 5.5" => "claude-sonnet-5-5",
                _ => baseLabel
            };
            return (derived.Length > 0 ? derived : "未知模型", effort);
        }

        return ("未知模型", effort);
    }

    public static string DecodeWorkspaceUris(string? workspaceUrisJson)
    {
        if (string.IsNullOrWhiteSpace(workspaceUrisJson)) return "";
        try
        {
            using var doc = JsonDocument.Parse(workspaceUrisJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    string decoded = DecodeSingleUri(item.GetString());
                    if (decoded.Length > 0) return decoded;
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.String)
            {
                return DecodeSingleUri(doc.RootElement.GetString());
            }
        }
        catch (JsonException)
        {
            return DecodeSingleUri(workspaceUrisJson.Trim());
        }
        return "";
    }

    public static string DecodeSingleUri(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string value = raw.Trim();
        if (value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            string rest = value[7..];
            // Antigravity encodes Windows drive colons as %3A (e.g. file:///d%3A/codex/...).
            string decoded = Uri.UnescapeDataString(rest);
            if (decoded.StartsWith('/') && decoded.Length >= 3 && decoded[2] == ':')
                decoded = decoded[1..];
            else if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsFile)
                decoded = Uri.UnescapeDataString(uri.LocalPath);
            if (decoded.Length >= 3 && decoded[0] == '\\' && decoded[2] == ':')
                decoded = decoded[1..];
            return decoded.Replace('/', '\\').TrimEnd('\\');
        }
        return value.TrimEnd('\\', '/');
    }
}
