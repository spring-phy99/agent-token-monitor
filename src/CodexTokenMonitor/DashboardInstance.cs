using System.Security.Cryptography;
using System.Text;

namespace CodexTokenMonitor;

// One interactive dashboard per log home/data directory in the current Windows session.
// Named objects contain only a scope hash; collection-only and speed/session launches bypass this.
internal sealed class DashboardInstance : IDisposable
{
    private readonly Mutex mutex;
    internal EventWaitHandle Activation { get; }
    public bool IsPrimary { get; }

    public DashboardInstance(string home, string dataDirectory, string? variant = null, int waitMs = 0)
    {
        static string Normalize(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        string scope = Normalize(home) + "\n" + Normalize(dataDirectory);
        if (variant is not null) scope += "\n" + variant;
        string name = @"Local\CodexTokenMonitor.Dashboard." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        Activation = new(false, EventResetMode.AutoReset, name + ".Activate");
        mutex = new(true, name, out bool created);
        try { IsPrimary = created || mutex.WaitOne(Math.Max(0, waitMs)); }
        catch (AbandonedMutexException) { IsPrimary = true; }
    }

    public void SignalActivation() => Activation.Set();
    public void Dispose()
    {
        if (IsPrimary) mutex.ReleaseMutex();
        mutex.Dispose(); Activation.Dispose();
    }
}
