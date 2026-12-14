namespace CodexTokenMonitor;

internal static class AppBranding
{
    public static Icon WindowIcon { get; } = Load(SystemInformation.IconSize);
    public static Icon TrayIcon { get; } = Load(SystemInformation.SmallIconSize);

    private static Icon Load(Size size)
    {
        using var stream = typeof(AppBranding).Assembly.GetManifestResourceStream("CodexTokenMonitor.app.ico")
            ?? throw new InvalidOperationException("The application icon resource is missing.");
        using var icon = new Icon(stream, size);
        return (Icon)icon.Clone();
    }
}
