using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CodexTokenMonitor;

internal static class UiMotion
{
    [ThreadStatic] private static bool tracking;
    [ThreadStatic] private static bool keyboard;
    [ThreadStatic] private static List<UiSpring>? active;
    [ThreadStatic] private static System.Windows.Forms.Timer? sharedTimer;
    [ThreadStatic] private static Stopwatch? sharedClock;
    [ThreadStatic] private static bool timerPeriodActive;
    private static int processTimerPeriodRefs;
    private static bool exitHookRegistered;

    internal static bool? TestEnabled
    {
        get;
        set
        {
            field = value;
            if (ActiveTransitions != 0 && !Allowed) SettleActive();
        }
    }
    internal static bool InputIsKeyboard
    {
        get => keyboard;
        set
        {
            keyboard = value;
            if (value) SettleActive();
        }
    }
    internal static int ActiveTransitions => active?.Count ?? 0;

    internal static void Register(UiSpring spring)
    {
        var list = active ??= [];
        if (list.Contains(spring)) return;
        list.Add(spring);
        EnsureClockRunning();
    }

    internal static void Unregister(UiSpring spring)
    {
        if (active is null) return;
        active.Remove(spring);
        if (active.Count == 0) StopClock();
    }

    // Finish removes itself before applying the final state. Its callback can also hide siblings.
    private static void SettleActive()
    {
        while (active is { Count: > 0 }) active[^1].Finish();
    }

    private static void EnsureClockRunning()
    {
        if (sharedTimer is null)
        {
            sharedTimer = new System.Windows.Forms.Timer();
            sharedTimer.Tick += OnSharedTick;
            sharedClock = new Stopwatch();
        }
        if (sharedTimer.Enabled) return;
        AcquireHighResTimer();
        sharedTimer.Interval = QueryFrameIntervalMs();
        sharedClock!.Restart();
        sharedTimer.Start();
    }

    private static void StopClock()
    {
        sharedTimer?.Stop();
        sharedClock?.Stop();
        ReleaseHighResTimer();
    }

    private static void OnSharedTick(object? sender, EventArgs e)
    {
        if (active is null || active.Count == 0)
        {
            StopClock();
            return;
        }
        double seconds = sharedClock?.Elapsed.TotalSeconds ?? (1d / 60);
        sharedClock?.Restart();
        // Clamp frame delta (Octans-style) so brief OS stalls never teleport animations.
        double dt = Math.Clamp(seconds, 0.001, 0.05);
        var snapshot = active.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i].StepFromClock(dt);
        if (active is null || active.Count == 0) StopClock();
    }

    private static void AcquireHighResTimer()
    {
        if (timerPeriodActive) return;
        timerPeriodActive = true;
        if (!exitHookRegistered)
        {
            exitHookRegistered = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                while (Interlocked.Decrement(ref processTimerPeriodRefs) >= 0)
                    try { TimeEndPeriod(1); } catch { break; }
            };
        }
        if (Interlocked.Increment(ref processTimerPeriodRefs) == 1)
            try { TimeBeginPeriod(1); } catch { }
    }

    private static void ReleaseHighResTimer()
    {
        if (!timerPeriodActive) return;
        timerPeriodActive = false;
        int remaining = Interlocked.Decrement(ref processTimerPeriodRefs);
        if (remaining == 0)
            try { TimeEndPeriod(1); } catch { }
        else if (remaining < 0)
            Interlocked.Exchange(ref processTimerPeriodRefs, 0);
    }

    internal static int QueryFrameIntervalMs()
    {
        try
        {
            var info = new DwmTimingInfo { CbSize = (uint)Marshal.SizeOf<DwmTimingInfo>() };
            if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) == 0
                && info.RateRefreshNumerator > 0 && info.RateRefreshDenominator > 0)
            {
                double hz = (double)info.RateRefreshNumerator / info.RateRefreshDenominator;
                if (hz >= 110.0) return 7;  // ~120-144Hz
                if (hz >= 85.0) return 10;  // ~90-100Hz
            }
        }
        catch { }
        return 14; // Keeps WM_TIMER jitter safely inside 16.67ms 60Hz VSync when paired with timeBeginPeriod(1)
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint uPeriod);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DwmTimingInfo timingInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmTimingInfo
    {
        public uint CbSize;
        public uint RateRefreshNumerator;
        public uint RateRefreshDenominator;
        public ulong QpcRefreshPeriod;
        public uint RateComposeNumerator;
        public uint RateComposeDenominator;
        public ulong QpcVBlank;
        public ulong CRefresh;
        public uint DwmRefresh;
        public ulong QpcCompose;
        public ulong CFrame;
        public uint DwmFrame;
        public ulong CRefreshFrame;
        public ulong CRefreshConfirmed;
        public uint CRefreshConfirmedByFrame;
        public ulong CFrameConfirmed;
        public ulong CFramesAvailable;
        public ulong CFrameComplete;
        public ulong CFramePending;
        public ulong CFramesDisplayed;
        public ulong CFramesComplete;
        public ulong CFramesPending;
        public ulong CFramesAvailable2;
        public ulong CFramesDropped;
        public ulong CFramesMissed;
        public ulong CRefreshNextDisplayed;
        public ulong CRefreshNextPresented;
        public ulong CRefreshesDisplayed;
        public ulong CRefreshesStarted;
        public ulong CPixelsReceived;
        public ulong CPixelsDrawn;
        public ulong CBuffersEmpty;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);

    internal static bool PolicyAllows => TestEnabled ?? (!SystemInformation.HighContrast && !SystemInformation.TerminalServerSession
        && SystemParametersInfo(0x1042, 0, out int enabled, 0) && enabled != 0);
    internal static bool Allowed => PolicyAllows && !InputIsKeyboard;
    internal static void TrackInput()
    {
        if (tracking) return;
        tracking = true; Application.AddMessageFilter(new InputTracker());
    }
    private sealed class InputTracker : IMessageFilter
    {
        public bool PreFilterMessage(ref Message message)
        {
            if (message.Msg is 0x0100 or 0x0104) InputIsKeyboard = true;
            else if (message.Msg is 0x0200 or 0x0201 or 0x0204 or 0x020A) InputIsKeyboard = false;
            else if (message.Msg == 0x001A && ActiveTransitions != 0 && !Allowed) SettleActive(); // WM_SETTINGCHANGE
            return false;
        }
    }
}

// FeelCurve & UI Moments cubic-bezier easing solver (Newton-Raphson, 6 steps, eps=1e-6) + bounded ease-out utilities.
internal static class FeelCurves
{
    // Bounded ease-out cubic: 1 - (1 - t)^3 (zero asymptotic tail stall)
    internal static double EaseOutCubic(double t)
    {
        double u = 1.0 - Math.Clamp(t, 0.0, 1.0);
        return 1.0 - u * u * u;
    }
    // Frame-rate independent exponential smoothing factor: 1 - exp(-dt * rate)
    internal static double ExpLerp(double dt, double rate) =>
        dt <= 0 ? 0 : 1.0 - Math.Exp(-dt * rate);
    // Standard deceleration: cubic-bezier(0.2, 0.8, 0.2, 1)
    internal static double Decelerate(double t) => CubicBezier(t, 0.2, 0.8, 0.2, 1.0);
    // UI Moments --ease / asymmetric enter: cubic-bezier(0.16, 1, 0.3, 1)
    internal static double ToastEnter(double t) => CubicBezier(t, 0.16, 1.0, 0.3, 1.0);
    // Asymmetric exit (snappier than enter): cubic-bezier(0.4, 0, 1, 1)
    internal static double ToastExit(double t) => CubicBezier(t, 0.4, 0.0, 1.0, 1.0);
    // UI Moments --return-ease (crisp tactile settle): cubic-bezier(0.2, 0.9, 0.34, 1.16)
    internal static double ReturnEase(double t) => CubicBezier(t, 0.2, 0.9, 0.34, 1.16);
    // UI Moments Odometer reel settle: cubic-bezier(0.25, 1.35, 0.45, 1)
    internal static double OdometerRoll(double t) => CubicBezier(t, 0.25, 1.35, 0.45, 1.0);
    // UI Moments --spring micro-pop: cubic-bezier(0.3, 1.45, 0.5, 1)
    internal static double SpringPop(double t) => CubicBezier(t, 0.3, 1.45, 0.5, 1.0);

    internal static double CubicBezier(double x, double x1, double y1, double x2, double y2)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double u = x;
        for (int i = 0; i < 6; i++)
        {
            double cx = Sample(u, x1, x2) - x;
            if (Math.Abs(cx) < 1e-6) break;
            double dx = Slope(u, x1, x2);
            if (Math.Abs(dx) < 1e-6) break;
            u = Math.Clamp(u - cx / dx, 0, 1);
        }
        return Sample(u, y1, y2);

        static double Sample(double t, double a, double b) => ((1 - 3 * b + 3 * a) * t + (3 * b - 6 * a)) * t * t + 3 * a * t;
        static double Slope(double t, double a, double b) => (3 * (1 - 3 * b + 3 * a) * t + 2 * (3 * b - 6 * a)) * t + 3 * a;
    }
}

// Closed-form analytical spring (critically damped by default; damping < 1 gives UI Moments tactile settle).
// Retargeting preserves both presentation value and signed velocity at any frame rate.
internal sealed class SpringValue(double value, double response = .28, double tolerance = .1, double damping = 1.0)
{
    private readonly double dampingRatio = Math.Clamp(damping, 0.45, 1.0);
    internal double Value { get; private set; } = value;
    internal double Velocity { get; private set; }
    internal double Target { get; private set; } = value;
    internal void Retarget(double target) => Target = target;
    internal void Impulse(double deltaVelocity) => Velocity += deltaVelocity;
    internal void Snap(double target) { Value = Target = target; Velocity = 0; }
    internal bool Advance(double seconds, bool immediate = false)
    {
        double omega = 2 * Math.PI / response;
        if (immediate || Math.Abs(Value - Target) <= tolerance && Math.Abs(Velocity) <= tolerance * omega)
        { Snap(Target); return false; }
        double dt = Math.Max(0, seconds);
        double offset = Value - Target;
        if (dampingRatio >= 0.999)
        {
            double coefficient = Velocity + omega * offset;
            double decay = Math.Exp(-omega * dt);
            Value = Target + (offset + coefficient * dt) * decay;
            Velocity = (Velocity - omega * coefficient * dt) * decay;
        }
        else
        {
            // Exact closed-form underdamped harmonic oscillator (matches UI Moments interaction.mjs springValue).
            double zetaOmega = dampingRatio * omega;
            double omegaD = omega * Math.Sqrt(1.0 - dampingRatio * dampingRatio);
            double decay = Math.Exp(-zetaOmega * dt);
            double cos = Math.Cos(omegaD * dt), sin = Math.Sin(omegaD * dt);
            double b = (Velocity + zetaOmega * offset) / omegaD;
            Value = Target + decay * (offset * cos + b * sin);
            Velocity = decay * ((-zetaOmega * offset + omegaD * b) * cos - (zetaOmega * b + omegaD * offset) * sin);
        }
        if (Math.Abs(Value - Target) <= tolerance && Math.Abs(Velocity) <= tolerance * omega)
        { Snap(Target); return false; }
        return true;
    }
}

internal sealed class SpringColor(Color value, double response = .22)
{
    private readonly SpringValue a = new(value.A, response), r = new(value.R, response), g = new(value.G, response), b = new(value.B, response);
    internal Color Target { get; private set; } = value;
    internal Color Value => Color.FromArgb(Channel(a), Channel(r), Channel(g), Channel(b));
    private static int Channel(SpringValue value) => Math.Clamp((int)Math.Round(value.Value), 0, 255);
    internal void Retarget(Color color) { Target = color; a.Retarget(color.A); r.Retarget(color.R); g.Retarget(color.G); b.Retarget(color.B); }
    internal void Snap(Color color) { Target = color; a.Snap(color.A); r.Snap(color.R); g.Snap(color.G); b.Snap(color.B); }
    internal bool Advance(double seconds, bool immediate) => a.Advance(seconds, immediate) | r.Advance(seconds, immediate) | g.Advance(seconds, immediate) | b.Advance(seconds, immediate);
}

internal sealed class SpringBounds(RectangleF value, double response = .28)
{
    private readonly SpringValue x = new(value.X, response), y = new(value.Y, response),
        width = new(value.Width, response), height = new(value.Height, response);
    internal RectangleF Value => new((float)x.Value, (float)y.Value, Math.Max(0, (float)width.Value), Math.Max(0, (float)height.Value));
    internal float TargetX => (float)x.Target;
    internal void Retarget(RectangleF target) { x.Retarget(target.X); y.Retarget(target.Y); width.Retarget(target.Width); height.Retarget(target.Height); }
    internal void Snap(RectangleF target) { x.Snap(target.X); y.Snap(target.Y); width.Snap(target.Width); height.Snap(target.Height); }
    internal bool Advance(double seconds, bool immediate) => x.Advance(seconds, immediate) | y.Advance(seconds, immediate) | width.Advance(seconds, immediate) | height.Advance(seconds, immediate);
}

// Shares one high-precision UI-thread animation clock across all active controls; zero idle polling.
internal sealed class UiSpring : IDisposable
{
    private readonly Control owner;
    private readonly Func<double, bool, bool> update;
    private readonly Func<bool>? hasPendingPresentation;
    private bool active;
    private bool disposed;
    private Form? parentForm;
    internal bool Running => active;
    private bool Shown => owner.Visible && parentForm is not { WindowState: FormWindowState.Minimized };
    internal bool CanAnimate => !disposed && !owner.IsDisposed && owner.IsHandleCreated && Shown && UiMotion.Allowed;
    public UiSpring(Control owner, Func<double, bool, bool> update, Func<bool>? hasPendingPresentation = null)
    {
        this.owner = owner; this.update = update; this.hasPendingPresentation = hasPendingPresentation; UiMotion.TrackInput();
        owner.Disposed += OwnerDisposed; owner.VisibleChanged += VisibilityChanged;
        owner.HandleCreated += BindForm; owner.HandleDestroyed += HandleDestroyed;
        owner.ParentChanged += BindForm; BindForm(null, EventArgs.Empty);
    }
    internal void Start(bool enabled = true)
    {
        if (disposed) return;
        if (!enabled || !CanAnimate)
        { Finish(); return; }
        if (active) return;
        if (!update(0, false) || !CanAnimate) return;
        if (!active && !disposed) { active = true; UiMotion.Register(this); }
    }
    internal void StepFromClock(double dt)
    {
        if (!active) return;
        if (disposed || owner.IsDisposed) { Dispose(); return; }
        if (!CanAnimate) { Finish(); return; }
        if (!update(dt, false)) StopTimer();
    }
    internal void Finish()
    { if (disposed) return; StopTimer(); if (!owner.IsDisposed) update(0, true); }
    private void StopTimer()
    { if (active) { active = false; UiMotion.Unregister(this); } }
    private bool HasWork => active || hasPendingPresentation?.Invoke() == true;
    private void VisibilityChanged(object? sender, EventArgs e) { if (!Shown && HasWork) Finish(); }
    private void HandleDestroyed(object? sender, EventArgs e) { if (HasWork) Finish(); }
    private void BindForm(object? sender, EventArgs e)
    {
        var form = owner.FindForm(); if (ReferenceEquals(form, parentForm)) return;
        if (parentForm is not null) { parentForm.VisibleChanged -= FormVisibilityChanged; parentForm.Resize -= FormVisibilityChanged; }
        parentForm = form; if (parentForm is not null) { parentForm.VisibleChanged += FormVisibilityChanged; parentForm.Resize += FormVisibilityChanged; }
        if (!Shown && HasWork) Finish();
    }
    private void FormVisibilityChanged(object? sender, EventArgs e) { if (!Shown && HasWork) Finish(); }
    private void OwnerDisposed(object? sender, EventArgs e) => Dispose();
    public void Dispose()
    {
        if (disposed) return;
        StopTimer(); disposed = true; owner.Disposed -= OwnerDisposed; owner.VisibleChanged -= VisibilityChanged;
        owner.HandleCreated -= BindForm; owner.HandleDestroyed -= HandleDestroyed; owner.ParentChanged -= BindForm;
        if (parentForm is not null) { parentForm.VisibleChanged -= FormVisibilityChanged; parentForm.Resize -= FormVisibilityChanged; }
    }
}

// Double-buffered raster crossfade + subtle vertical glide for page and panel switches.
// Covers the host synchronously during reparent/layout so WinForms never flashes half-built frames,
// runs on UiMotion's shared high-precision clock, and releases all bitmaps immediately on settle.
internal sealed class PageTransitionVeil : Control
{
    private readonly UiSpring motion;
    private readonly ImageAttributes oldAttrs = new();
    private readonly ImageAttributes newAttrs = new();
    private readonly ColorMatrix oldMatrix = new();
    private readonly ColorMatrix newMatrix = new();
    private Bitmap? oldFrame, newFrame;
    private Control? watchedHost;
    private Rectangle capturedBounds;
    private Color backdropColor = DashboardStyle.Canvas;
    private double elapsed, duration = 0.22;
    private int slidePx;

    internal bool Running => motion.Running;

    public PageTransitionVeil()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        TabStop = false;
        Visible = false;
        Dock = DockStyle.None;
        motion = new(this, (seconds, immediate) =>
        {
            if (immediate || oldFrame is null || newFrame is null)
            {
                ClearAndHide();
                return false;
            }
            elapsed += seconds;
            if (elapsed >= duration)
            {
                ClearAndHide();
                return false;
            }
            Invalidate();
            return true;
        }, hasPendingPresentation: () => Visible || oldFrame is not null || newFrame is not null);
    }

    internal void RunTransition(Control host, Func<Control?> resolveCurrent, Action applySwitch, Func<Control?> resolveTarget,
        double durationSeconds = 0.22, float slideDip = 8f, Color? backdrop = null)
    {
        var area = host.DisplayRectangle;
        if (IsDisposed || !UiMotion.Allowed || !host.IsHandleCreated || !host.Visible || area.Width <= 4 || area.Height <= 4)
        {
            Finish();
            applySwitch();
            return;
        }
        Bitmap? capturedOld = null;
        try
        {
            if (Visible && oldFrame is not null && Size == area.Size)
            {
                capturedOld = new Bitmap(area.Width, area.Height);
                DrawToBitmap(capturedOld, new Rectangle(Point.Empty, area.Size));
            }
            else if (resolveCurrent() is { Visible: true } current && current.ClientSize.Width > 0 && current.ClientSize.Height > 0)
            {
                capturedOld = CaptureInto(current, area, backdrop ?? DashboardStyle.Canvas);
            }
        }
        catch
        {
            capturedOld?.Dispose();
            capturedOld = null;
        }

        if (capturedOld is null)
        {
            Finish();
            applySwitch();
            return;
        }

        // Stop any prior timer before swapping frames; do not hide so coverage stays seamless.
        motion.Finish();
        ClearFrames();
        BindHost(host);
        oldFrame = capturedOld;
        capturedBounds = area;
        backdropColor = backdrop ?? DashboardStyle.Canvas;
        elapsed = 0;
        duration = Math.Max(0.06, durationSeconds);
        slidePx = LogicalToDeviceUnits((int)Math.Round(slideDip));
        Bounds = area;
        Visible = true;
        BringToFront();
        Update();

        host.SuspendLayout();
        try { applySwitch(); }
        finally { host.ResumeLayout(true); }

        if (IsDisposed || host.IsDisposed || !Visible || !UiMotion.Allowed || host.DisplayRectangle != capturedBounds)
        {
            Finish();
            return;
        }

        Bitmap? capturedNew = null;
        try
        {
            if (resolveTarget() is { Visible: true } target && target.ClientSize.Width > 0 && target.ClientSize.Height > 0)
                capturedNew = CaptureInto(target, area, backdropColor);
        }
        catch
        {
            capturedNew?.Dispose();
            capturedNew = null;
        }

        if (capturedNew is null)
        {
            Finish();
            return;
        }

        newFrame = capturedNew;
        Bounds = area;
        BringToFront();
        motion.Start(true);
    }

    internal void Finish()
    {
        if (IsDisposed) return;
        motion.Finish();
        ClearAndHide();
    }

    private void BindHost(Control host)
    {
        if (ReferenceEquals(watchedHost, host)) return;
        if (watchedHost is not null) watchedHost.SizeChanged -= OnHostResized;
        watchedHost = host;
        if (Parent != host) host.Controls.Add(this);
        host.SizeChanged += OnHostResized;
    }

    private void OnHostResized(object? sender, EventArgs e)
    {
        if (Visible && watchedHost is not null && watchedHost.DisplayRectangle != capturedBounds)
            Finish();
    }

    private static Bitmap CaptureInto(Control source, Rectangle area, Color fill)
    {
        var result = new Bitmap(area.Width, area.Height);
        if (source.Bounds == area && source.ClientSize == area.Size)
        {
            source.DrawToBitmap(result, new Rectangle(Point.Empty, area.Size));
            return result;
        }
        using var g = Graphics.FromImage(result);
        g.Clear(fill);
        using var raw = new Bitmap(source.Width, source.Height);
        source.DrawToBitmap(raw, new Rectangle(Point.Empty, source.Size));
        g.DrawImageUnscaled(raw, source.Left - area.Left, source.Top - area.Top);
        return result;
    }

    private void ClearFrames()
    {
        oldFrame?.Dispose(); oldFrame = null;
        newFrame?.Dispose(); newFrame = null;
    }

    private void ClearAndHide()
    {
        ClearFrames();
        if (!IsDisposed && Visible) Visible = false;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Finish();
        base.OnMouseDown(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        Finish();
        base.OnMouseWheel(e);
    }

    protected override void OnPaintBackground(PaintEventArgs pevent) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(backdropColor);
        if (oldFrame is null) return;
        double t = newFrame is null ? 0.0 : Math.Clamp(elapsed / duration, 0.0, 1.0);
        double ease = FeelCurves.EaseOutCubic(t);
        float oldAlpha = newFrame is null ? 1f : (float)Math.Clamp(1.0 - FeelCurves.EaseOutCubic(Math.Min(1.0, t / 0.72)), 0.0, 1.0);
        float newAlpha = newFrame is null ? 0f : (float)Math.Clamp(ease, 0.0, 1.0);

        if (oldAlpha > 0.01f)
        {
            int dy = -(int)Math.Round(slidePx * 0.4 * ease);
            if (oldAlpha >= 0.995f)
            {
                g.DrawImageUnscaled(oldFrame, 0, dy);
            }
            else
            {
                oldMatrix.Matrix33 = oldAlpha;
                oldAttrs.SetColorMatrix(oldMatrix);
                g.DrawImage(oldFrame, new Rectangle(0, dy, oldFrame.Width, oldFrame.Height),
                    0, 0, oldFrame.Width, oldFrame.Height, GraphicsUnit.Pixel, oldAttrs);
            }
        }
        if (newFrame is not null && newAlpha > 0.01f)
        {
            int dy = (int)Math.Round(slidePx * (1.0 - ease));
            newMatrix.Matrix33 = newAlpha;
            newAttrs.SetColorMatrix(newMatrix);
            g.DrawImage(newFrame, new Rectangle(0, dy, newFrame.Width, newFrame.Height),
                0, 0, newFrame.Width, newFrame.Height, GraphicsUnit.Pixel, newAttrs);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (watchedHost is not null) { watchedHost.SizeChanged -= OnHostResized; watchedHost = null; }
            motion.Dispose();
            ClearFrames();
            oldAttrs.Dispose();
            newAttrs.Dispose();
        }
        base.Dispose(disposing);
    }
}
