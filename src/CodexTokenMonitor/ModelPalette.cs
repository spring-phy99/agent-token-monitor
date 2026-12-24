using System.Numerics;

namespace CodexTokenMonitor;

internal static class ModelPalette
{
    // Flagship models receive distinct, familiar primary/secondary hues;
    // less-used models use softer tones; future models draw from ReservedFuture first.
    private static readonly Dictionary<string, Swatch> Colors = new(StringComparer.OrdinalIgnoreCase)
    {
        // Primary / flagship models (clear classic colors)
        ["gpt-6.3-astra"] = Swatch.FromRgb(0xC026D3),   // Classic Fuchsia
        ["gpt-6.1-sol"] = Swatch.FromRgb(0x0067C0),     // Classic Blue
        ["gpt-6.2-sol"] = Swatch.FromRgb(0xB8183A),     // Classic Crimson Red
        ["gpt-6.2-astra"] = Swatch.FromRgb(0x7C3AED),   // Classic Violet
        ["gemini-4-carbon"] = Swatch.FromRgb(0x0F766E), // Deep Pine
        ["gemini-4-neon"] = Swatch.FromRgb(0x15803D),   // Classic Emerald Green
        ["gemini-helium"] = Swatch.FromRgb(0x0891B2),   // Classic Cyan
        ["gpt-6-astra"] = Swatch.FromRgb(0xC86614),     // Classic Orange
        ["gpt-6-sol"] = Swatch.FromRgb(0x0D8A82),       // Classic Teal
        ["gpt-5.6-sol"] = Swatch.FromRgb(0x4338CA),     // Classic Indigo

        // Secondary / lighter-use models
        ["gemini-4-hydrogen"] = Swatch.FromRgb(0x2E9B78),
        ["claude-opus-5-5"] = Swatch.FromRgb(0x9A5520),
        ["claude-sonnet-5-5"] = Swatch.FromRgb(0xD48824),
        ["gpt-6.1-terra"] = Swatch.FromRgb(0x3D7A38),
        ["gpt-6-luna"] = Swatch.FromRgb(0xB04478),
        ["gpt-5.6-terra"] = Swatch.FromRgb(0x8B6448),
        ["gpt-5.6-luna"] = Swatch.FromRgb(0x467FA3),
        ["gpt-5.5"] = Swatch.FromRgb(0x747D2C),
        ["gpt-5.4"] = Swatch.FromRgb(0x475A80),
        ["gpt-5.3-codex"] = Swatch.FromRgb(0x966418),
        ["gpt-5"] = Swatch.FromRgb(0x6D3B64),

        // WorkBuddy models
        ["deepseek-v4.1-flash"] = Swatch.FromRgb(0x2563EB),
        ["hy4-preview"] = Swatch.FromRgb(0x059669),
        ["hy4-flash-free"] = Swatch.FromRgb(0x14B8A6),
        ["hy4.1-flash-free"] = Swatch.FromRgb(0x0EA5E9),
        ["hy4-free"] = Swatch.FromRgb(0x10B981),
        ["hy4"] = Swatch.FromRgb(0x047857),
        ["glm-5.3-flash"] = Swatch.FromRgb(0xD97706),
        ["glm-5.3"] = Swatch.FromRgb(0xB45309),
        ["step-5-preview"] = Swatch.FromRgb(0x7E22CE),
        ["minimax-m4"] = Swatch.FromRgb(0xE11D48),
        ["minimax-m3.1-flash"] = Swatch.FromRgb(0xF43F5E),
        ["kimi-k3.2-flash"] = Swatch.FromRgb(0x4F46E5),
        ["kimi-k3-1"] = Swatch.FromRgb(0x6366F1),
        ["kimi-k3"] = Swatch.FromRgb(0x3730A3),
        ["space-bunny"] = Swatch.FromRgb(0xEC4899),

        // System / neutral buckets
        ["codex-auto-review"] = Swatch.FromRgb(0x868F9E),
        ["其他模型"] = Swatch.FromRgb(0x9BA3B0),
        ["未知模型"] = Swatch.FromRgb(0x596373)
    };

    // Curated high-contrast reserve colors kept for future unseen base models.
    private static readonly Swatch[] ReservedFuture =
    [
        Swatch.FromRgb(0x0284C7), // Sky Blue
        Swatch.FromRgb(0xE11D48), // Rose
        Swatch.FromRgb(0x65A30D), // Lime Green
        Swatch.FromRgb(0xCA8A04), // Gold
        Swatch.FromRgb(0x9333EA), // Purple
        Swatch.FromRgb(0x1D4ED8)  // Cobalt Blue
    ];

    private static readonly object Gate = new();
    private static readonly Lazy<Swatch[]> Candidates = new(BuildCandidates);
    private static readonly HashSet<int> UsedReserved = [];
    private static readonly Swatch[] ProjectSwatches =
    [
        Swatch.FromRgb(0x0067C0), // Classic Blue
        Swatch.FromRgb(0x15803D), // Emerald Green
        Swatch.FromRgb(0xB8183A), // Crimson Red
        Swatch.FromRgb(0x7C3AED), // Violet
        Swatch.FromRgb(0xC86414), // Orange
        Swatch.FromRgb(0x0D8A82), // Teal
        Swatch.FromRgb(0x4338CA), // Indigo
        Swatch.FromRgb(0xE11D48), // Rose
        Swatch.FromRgb(0xCA8A04), // Gold
        Swatch.FromRgb(0x0891B2), // Cyan
        Swatch.FromRgb(0x65A30D), // Lime Green
        Swatch.FromRgb(0xC026D3), // Fuchsia
        Swatch.FromRgb(0x1D4ED8), // Cobalt Blue
        Swatch.FromRgb(0x9A5520)  // Warm Brown
    ];
    private static readonly Dictionary<string, Swatch> ProjectColors = new(StringComparer.OrdinalIgnoreCase)
    {
        [History.HistorySettings.UncategorizedProjectName] = Swatch.FromRgb(0x868F9E),
        ["其他项目"] = Swatch.FromRgb(0x9BA3B0),
        ["未标记项目"] = Swatch.FromRgb(0x868F9E)
    };
    private static int nextProjectSwatch;

    public static void RegisterProjects(IEnumerable<string> names)
    {
        lock (Gate)
        {
            foreach (string name in names)
                if (!string.IsNullOrWhiteSpace(name))
                    GetOrAssignProject(name);
        }
    }

    public static Color ForProject(string name)
    {
        string key = string.IsNullOrWhiteSpace(name) ? History.HistorySettings.UncategorizedProjectName : name;
        Swatch swatch;
        lock (Gate) swatch = GetOrAssignProject(key);
        return DashboardStyle.IsDark ? swatch.Dark : swatch.Light;
    }

    public static Color ForSeries(string name, bool isProject) => isProject ? ForProject(name) : For(name);

    private static Swatch GetOrAssignProject(string name)
    {
        if (ProjectColors.TryGetValue(name, out var swatch)) return swatch;
        if (nextProjectSwatch < ProjectSwatches.Length)
        {
            swatch = ProjectSwatches[nextProjectSwatch++];
            ProjectColors.Add(name, swatch);
            return swatch;
        }
        swatch = Candidates.Value.MaxBy(candidate => ProjectColors.Values.Min(other =>
            Math.Min(Vector3.DistanceSquared(candidate.LightLab, other.LightLab),
                     Vector3.DistanceSquared(candidate.DarkLab, other.DarkLab))));
        ProjectColors.Add(name, swatch);
        return swatch;
    }

    public static void Register(IEnumerable<string> names)
    {
        lock (Gate)
        {
            foreach (string baseName in names
                .Select(n => ModelOrder.SplitEffort(n).BaseModel)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase))
            {
                GetOrAssignBase(baseName);
            }
        }
    }

    public static Color For(string name)
    {
        var (baseModel, effort) = ModelOrder.SplitEffort(name);
        Swatch swatch;
        lock (Gate)
            swatch = GetOrAssignBase(baseModel);
        bool dark = DashboardStyle.IsDark;
        Color baseColor = dark ? swatch.Dark : swatch.Light;
        return ShadeForEffort(baseColor, effort, dark);
    }

    private static Color ShadeForEffort(Color baseColor, string effort, bool dark)
    {
        Color background = dark ? DashboardStyle.SurfaceTone.Dark : DashboardStyle.CanvasTone.Light;
        float backgroundLight = Luminance(background) + .05f;
        float Contrast(Color c) => dark ? (Luminance(c) + .05f) / backgroundLight : backgroundLight / (Luminance(c) + .05f);

        // Space tiers by measured luminance on the least favorable chart surface.
        float original = Contrast(baseColor);
        float anchor = dark ? Math.Clamp(original, 3.7f, 10f) : Math.Clamp(original, 4.1f, 11f);
        float required = effort switch
        {
            "ultra" => dark ? 3.03f : anchor + 3f,
            "max" => dark ? 3.03f + (anchor - 3.03f) * .25f : anchor + 2f,
            "xhigh" => dark ? (3.03f + anchor) / 2 : anchor + 1f,
            "medium" => dark ? anchor + .7f : anchor - (anchor - 3.03f) * .25f,
            "low" => dark ? anchor + 1.4f : anchor - (anchor - 3.03f) * .5f,
            "minimal" => dark ? anchor + 2.1f : anchor - (anchor - 3.03f) * .75f,
            "none" => dark ? anchor + 2.8f : 3.03f,
            _ => anchor
        };
        return AdjustContrast(baseColor, dark, backgroundLight, original, required);
    }

    private static Color AdjustContrast(Color baseColor, bool dark, float backgroundLight, float original, float required)
    {
        if (original == required) return baseColor;
        bool increaseContrast = original < required;
        Color endpoint = (increaseContrast == dark) ? Color.White : Color.Black;
        float lo = 0, hi = 1;
        for (int i = 0; i < 9; i++)
        {
            float mid = (lo + hi) / 2;
            float luminance = Luminance(Mix(baseColor, endpoint, mid)) + .05f;
            if (((dark ? luminance / backgroundLight : backgroundLight / luminance) < required) == increaseContrast) lo = mid;
            else hi = mid;
        }
        return Mix(baseColor, endpoint, increaseContrast ? hi : lo);
    }

    private static Color Mix(Color from, Color to, float t) => Color.FromArgb(
        Math.Clamp((int)MathF.Round(from.R + (to.R - from.R) * t), 0, 255),
        Math.Clamp((int)MathF.Round(from.G + (to.G - from.G) * t), 0, 255),
        Math.Clamp((int)MathF.Round(from.B + (to.B - from.B) * t), 0, 255));

    private static Swatch GetOrAssignBase(string name)
    {
        if (Colors.TryGetValue(name, out var swatch)) return swatch;

        // First draw from the curated future-model reserve pool, maximizing OKLab separation.
        int bestReserved = -1;
        float bestDist = -1f;
        for (int i = 0; i < ReservedFuture.Length; i++)
        {
            if (UsedReserved.Contains(i)) continue;
            var candidate = ReservedFuture[i];
            float dist = Colors.Values.Min(other =>
                Math.Min(Vector3.DistanceSquared(candidate.LightLab, other.LightLab),
                         Vector3.DistanceSquared(candidate.DarkLab, other.DarkLab)));
            if (dist > bestDist) { bestDist = dist; bestReserved = i; }
        }
        if (bestReserved >= 0)
        {
            UsedReserved.Add(bestReserved);
            swatch = ReservedFuture[bestReserved];
            Colors.Add(name, swatch);
            return swatch;
        }

        // Fallback: maximize the distance to the nearest assigned color in either theme.
        swatch = Candidates.Value.MaxBy(candidate => Colors.Values.Min(other =>
            Math.Min(Vector3.DistanceSquared(candidate.LightLab, other.LightLab),
                     Vector3.DistanceSquared(candidate.DarkLab, other.DarkLab))));
        Colors.Add(name, swatch);
        return swatch;
    }

    private static Swatch[] BuildCandidates()
    {
        var candidates = new List<Swatch>();
        float darkBackground = Luminance(DashboardStyle.SurfaceTone.Dark) + .05f;
        float lightBackground = Luminance(DashboardStyle.CanvasTone.Light) + .05f;
        for (int r = 0; r <= 240; r += 16)
        for (int g = 0; g <= 240; g += 16)
        for (int b = 0; b <= 240; b += 16)
        {
            var light = Color.FromArgb(r, g, b);
            var dark = DarkTone(light);
            if (lightBackground / (Luminance(light) + .05f) >= 3 &&
                (Luminance(dark) + .05f) / darkBackground >= 3)
                candidates.Add(new(light, dark, Oklab(light), Oklab(dark)));
        }
        return candidates.ToArray();
    }

    private static Color DarkTone(Color c) => Color.FromArgb((c.R * 3 + 220) / 4, (c.G * 3 + 224) / 4, (c.B * 3 + 232) / 4);
    private static float Linear(byte value)
    {
        float v = value / 255f;
        return v <= .04045f ? v / 12.92f : MathF.Pow((v + .055f) / 1.055f, 2.4f);
    }

    private static float Luminance(Color c) => .2126f * Linear(c.R) + .7152f * Linear(c.G) + .0722f * Linear(c.B);

    private static Vector3 Oklab(Color c)
    {
        float r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
        float l = MathF.Cbrt(.41222147f * r + .53633254f * g + .05144599f * b);
        float m = MathF.Cbrt(.21190350f * r + .68069955f * g + .10739696f * b);
        float s = MathF.Cbrt(.08830246f * r + .28171884f * g + .62997870f * b);
        return new(.21045426f * l + .79361779f * m - .00407205f * s,
            1.97799850f * l - 2.42859221f * m + .45059371f * s,
            .02590404f * l + .78277177f * m - .80867577f * s);
    }

    private readonly record struct Swatch(Color Light, Color Dark, Vector3 LightLab, Vector3 DarkLab)
    {
        public static Swatch FromRgb(int rgb)
        {
            Color light = Color.FromArgb(unchecked((int)0xff000000) | rgb);
            Color dark = DarkTone(light);
            float lightBackground = Luminance(DashboardStyle.CanvasTone.Light) + .05f;
            float darkBackground = Luminance(DashboardStyle.SurfaceTone.Dark) + .05f;
            float lightContrast = lightBackground / (Luminance(light) + .05f);
            float darkContrast = (Luminance(dark) + .05f) / darkBackground;
            if (lightContrast < 3) light = AdjustContrast(light, false, lightBackground, lightContrast, 3.03f);
            if (darkContrast < 3) dark = AdjustContrast(dark, true, darkBackground, darkContrast, 3.03f);
            return new(light, dark, Oklab(light), Oklab(dark));
        }
    }
}
