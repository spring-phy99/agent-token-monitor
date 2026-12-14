using System.Drawing.Imaging;
using CodexTokenMonitor.History;

namespace CodexTokenMonitor;

internal sealed partial class UsageTrend
{
    private string[] modelNames = [];
    private bool modelsAvailable;
    internal int TotalBuckets => buckets.Length;
    private const string ViewCaption = "北京时间";
    // A single bounded raster transition works for both sparse and dense scenes.
    // It never creates an overlay HWND or changes the native dropdown lifetime.
    private UiSpring sceneTransition = null!;
    private readonly SpringValue sceneProgress = new(1, .20, .003);
    private readonly ImageAttributes sceneAttributes = new();
    private readonly ColorMatrix sceneMatrix = new();
    private Bitmap? previousScene;
    private bool scenePending;
    private bool sceneReady;
    private bool awaitingSceneTick;
    internal int SceneFrames { get; private set; }
    internal int IntermediateScenePaints { get; private set; }
    internal bool SceneRunning => sceneTransition.Running || sceneReady;
    internal double SceneValue => sceneProgress.Value;
    private void InitializeInteraction()
    {
        sceneTransition = new(this, (seconds, immediate) =>
        {
            // The chart can paint before its sibling grids finish their navigation layout.
            // Start the blend clock on the first WM_TIMER after that initial paint batch.
            if (awaitingSceneTick && !immediate && seconds > 0)
            {
                awaitingSceneTick = false;
                return true;
            }
            bool moving = sceneProgress.Advance(seconds, immediate);
            if (!immediate && seconds > 0) SceneFrames++;
            if (!moving) { awaitingSceneTick = scenePending = sceneReady = false; previousScene?.Dispose(); previousScene = null; }
            Invalidate(); return moving;
        }, hasPendingPresentation: () => previousScene is not null);
    }
    private void RebuildSeries(bool animate = false)
    {
        peakInput = peakOutput = peakTotal = 0;
        foreach (var b in buckets)
        { peakInput = Math.Max(peakInput, b.Totals.Input); peakOutput = Math.Max(peakOutput, b.Totals.Output); peakTotal = Math.Max(peakTotal, b.Totals.Total); }
        modelSeries = modelStyle == ModelChartStyle.Single ? [] : modelNames.Select(name => new ModelChartSeries(name, ModelPalette.ForSeries(name, ProjectSeries),
            buckets.Select(b => b.Models.GetValueOrDefault(name) ?? UsageTotals.Empty).ToArray())).ToArray();
        modelPeakInput = modelPeakOutput = modelPeakTotal = 0;
        legendTotals = new (string Name, decimal Tokens)[modelSeries.Length];
        for (int i = 0; i < modelSeries.Length; i++)
        {
            var model = modelSeries[i];
            decimal total = 0;
            foreach (var t in model.Buckets)
            {
                total += t.Total;
                modelPeakInput = Math.Max(modelPeakInput, t.Input);
                modelPeakOutput = Math.Max(modelPeakOutput, t.Output);
                modelPeakTotal = Math.Max(modelPeakTotal, t.Total);
            }
            legendTotals[i] = (model.Name, total);
        }
        RefreshPresentation(animate);
    }
    internal void BeginSceneChange()
    {
        if (!sceneTransition.CanAnimate) { CancelScene(); return; }
        if (snapshot is null || snapshotDirty && (sceneReady || scenePending))
        {
            // Consecutive filters may commit before WM_PAINT. The captured origin
            // is still exactly what the user last saw; only replace the destination.
            if (previousScene is not null) { sceneReady = false; scenePending = true; }
            return;
        }
        var frame = new Bitmap(snapshot.Width, snapshot.Height);
        frame.SetResolution(snapshot.HorizontalResolution, snapshot.VerticalResolution);
        using (var g = Graphics.FromImage(frame)) DrawCachedScene(g, snapshot, presented: false);
        sceneReady = false; sceneTransition.Finish(); previousScene?.Dispose(); previousScene = frame;
        transition.Finish(); sceneProgress.Snap(0); scenePending = true;
    }
    internal void CommitSceneChange()
    {
        if (!scenePending) return;
        transition.Finish(); scenePending = false; sceneProgress.Retarget(1); sceneReady = true; Invalidate();
    }
    private void PaintPreviousScene(Graphics g, Size size, bool presented)
    {
        if (previousScene is null) return;
        if (!sceneTransition.CanAnimate) { CancelScene(); return; }
        if (presented && sceneProgress.Value is > .01 and < .99) IntermediateScenePaints++;
        sceneMatrix.Matrix33 = (float)(1 - sceneProgress.Value); sceneAttributes.SetColorMatrix(sceneMatrix);
        g.DrawImage(previousScene, new Rectangle(Point.Empty, size), 0, 0, previousScene.Width, previousScene.Height, GraphicsUnit.Pixel, sceneAttributes);
        // The target's first rasterization must finish before starting the clock.
        if (presented && sceneReady) { sceneReady = false; awaitingSceneTick = true; sceneTransition.Start(); }
    }
    private void CancelScene()
    { scenePending = sceneReady = false; sceneTransition.Finish(); previousScene?.Dispose(); previousScene = null; }
}
