using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CodexTokenMonitor;

internal static class UiMotion
{
    [ThreadStatic] private static bool tracking;
    [ThreadStatic] private static bool keyboard;
    [ThreadStatic] private static List<UiSpring>? active;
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
    internal static void Register(UiSpring spring) => (active ??= []).Add(spring);
    internal static void Unregister(UiSpring spring) => active?.Remove(spring);
    // Finish removes itself before applying the final state. Its callback can also hide siblings.
    private static void SettleActive()
    {
        while (active is { Count: > 0 }) active[^1].Finish();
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

// FeelCurve & UI Moments cubic-bezier easing solver (Newton-Raphson, 6 steps, eps=1e-6).
internal static class FeelCurves
{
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

// One active native timer per transitioning control; no queued animations or idle polling.
internal sealed class UiSpring : IDisposable
{
    private readonly Control owner;
    private readonly Func<double, bool, bool> update;
    private readonly Func<bool>? hasPendingPresentation;
    // 16ms crosses the native ~15.6ms WM_TIMER quantum on this host and was delivered
    // at roughly 31ms. A 15ms request avoids that rounding boundary; wall-clock springs
    // still determine the motion, so a delayed tick cannot slow or accelerate the model.
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 15 };
    private readonly Stopwatch elapsed = new();
    private bool active;
    private bool disposed;
    private Form? parentForm;
    internal bool Running => active;
    private bool Shown => owner.Visible && parentForm is not { WindowState: FormWindowState.Minimized };
    internal bool CanAnimate => !disposed && !owner.IsDisposed && owner.IsHandleCreated && Shown && UiMotion.Allowed;
    public UiSpring(Control owner, Func<double, bool, bool> update, Func<bool>? hasPendingPresentation = null)
    {
        this.owner = owner; this.update = update; this.hasPendingPresentation = hasPendingPresentation; UiMotion.TrackInput();
        timer.Tick += Tick; owner.Disposed += OwnerDisposed; owner.VisibleChanged += VisibilityChanged;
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
        elapsed.Restart();
        if (!active && !disposed) { active = true; UiMotion.Register(this); timer.Start(); }
    }
    private void Tick(object? sender, EventArgs e)
    {
        if (disposed || owner.IsDisposed) { Dispose(); return; }
        double seconds = elapsed.Elapsed.TotalSeconds; elapsed.Restart();
        if (!CanAnimate) { Finish(); return; }
        if (!update(seconds, false)) StopTimer();
    }
    internal void Finish()
    { if (disposed) return; StopTimer(); if (!owner.IsDisposed) update(0, true); }
    private void StopTimer()
    { if (active) { active = false; UiMotion.Unregister(this); timer.Stop(); } elapsed.Stop(); }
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
        timer.Dispose();
    }
}
