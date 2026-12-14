namespace CodexTokenMonitor;

// Shape-preserving cubic Hermite interpolation. Only display geometry changes:
// every sample remains on the curve and each interval stays between its endpoints.
internal static class SmoothCurve
{
    internal static int Write(ReadOnlySpan<PointF> samples, Span<PointF> beziers, Span<float> slopes, Span<float> tangents)
    {
        int n = samples.Length;
        if (n == 0) return 0;
        if (beziers.Length < 3 * n - 2 || slopes.Length < n - 1 || tangents.Length < n) throw new ArgumentException("Curve buffers are too small.");
        beziers[0] = samples[0];
        if (n == 1) return 1;
        for (int i = 0; i < n - 1; i++)
        {
            float width = samples[i + 1].X - samples[i].X;
            if (!(width > 0)) throw new ArgumentException("Curve times must increase.");
            slopes[i] = (samples[i + 1].Y - samples[i].Y) / width;
        }
        tangents[0] = slopes[0]; tangents[n - 1] = slopes[n - 2];
        for (int i = 1; i < n - 1; i++)
        {
            float a = slopes[i - 1], b = slopes[i];
            if (a == 0 || b == 0 || Math.Sign(a) != Math.Sign(b)) { tangents[i] = 0; continue; }
            float previous = samples[i].X - samples[i - 1].X, next = samples[i + 1].X - samples[i].X;
            float w1 = 2 * next + previous, w2 = next + 2 * previous;
            tangents[i] = (w1 + w2) / (w1 / a + w2 / b);
        }
        for (int i = 0; i < n - 1; i++)
        {
            float slope = slopes[i];
            if (slope == 0) { tangents[i] = tangents[i + 1] = 0; continue; }
            // Ordered control ordinates make every segment monotone and prevent overshoot.
            float sum = tangents[i] / slope + tangents[i + 1] / slope;
            if (sum > 3) { float scale = 3 / sum; tangents[i] *= scale; tangents[i + 1] *= scale; }
        }
        for (int i = 0; i < n - 1; i++)
        {
            PointF a = samples[i], b = samples[i + 1]; float third = (b.X - a.X) / 3;
            beziers[3 * i + 1] = new(a.X + third, a.Y + third * tangents[i]);
            beziers[3 * i + 2] = new(b.X - third, b.Y - third * tangents[i + 1]);
            beziers[3 * i + 3] = b;
        }
        return 3 * n - 2;
    }
}
