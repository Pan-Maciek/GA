using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>
/// Freeform optical lens system (single aspheric element or Crown + Flint achromatic doublet).
/// Control points are sized at run time via <see cref="Gene.Runtime"/>; thicknesses are strictly positive by domain.
/// </summary>
[Genome]
public readonly ref partial struct LensDesign
{
    // Element 0 (Crown glass): front-surface X offsets and strictly positive thicknesses
    [Gene(Length = Gene.Runtime), Domain(-0.120, 0.120), SbxCrossover(12), PolynomialMutation(18)]
    public partial Span<float> Front0 { get; }

    [Gene(Length = Gene.Runtime), Domain(0.010, 0.150), SbxCrossover(12), PolynomialMutation(18)]
    public partial Span<float> Thick0 { get; }

    // Air gap between Crown and Flint elements (used by doublet presets)
    [Gene, Domain(0.008, 0.080), SbxCrossover(12), PolynomialMutation(18)]
    public partial ref float AirGap { get; }

    // Element 1 (Flint glass): front offset relative to Back0 + AirGap, and strictly positive thicknesses
    [Gene(Length = Gene.Runtime), Domain(-0.075, 0.075), SbxCrossover(12), PolynomialMutation(18)]
    public partial Span<float> Front1Offset { get; }

    [Gene(Length = Gene.Runtime), Domain(0.010, 0.135), SbxCrossover(12), PolynomialMutation(18)]
    public partial Span<float> Thick1 { get; }
}

/// <summary>
/// Bi-objective NSGA-II evaluation: simultaneously minimize focal spot &amp; chromatic blur and minimize glass mass,
/// while enforcing zero ray loss (no total internal reflection) and positive air gap between elements.
/// </summary>
public readonly record struct LensResult(
    [Objective(Goal.Minimize)] double Blur,
    [Objective(Goal.Minimize)] double GlassMass,
    [Constraint] double Violation);

public enum OpticsMode { SingleFocus, DualSplit, Collimator }

public sealed record OpticsPreset(
    string Name,
    OpticsMode Mode,
    bool IsDoublet,
    bool Symmetric,
    Vector2 TargetA,
    Vector2 TargetB)
{
    public static readonly OpticsPreset[] All =
    [
        new("Achromatic Doublet", OpticsMode.SingleFocus, IsDoublet: true, Symmetric: true, new(0.86f, 0.50f), new(0.86f, 0.50f)),
        new("Single Aspheric Lens", OpticsMode.SingleFocus, IsDoublet: false, Symmetric: true, new(0.86f, 0.50f), new(0.86f, 0.50f)),
        new("Bifocal Beam Splitter", OpticsMode.DualSplit, IsDoublet: true, Symmetric: true, new(0.86f, 0.33f), new(0.86f, 0.67f)),
        new("Off-Axis Prism Lens", OpticsMode.SingleFocus, IsDoublet: true, Symmetric: false, new(0.86f, 0.34f), new(0.86f, 0.34f)),
        new("Point Collimator", OpticsMode.Collimator, IsDoublet: true, Symmetric: true, new(0.88f, 0.50f), new(0.88f, 0.50f)),
    ];

    public override string ToString() => Name;
}

/// <summary>Per-thread scratch buffers for smooth Catmull-Rom lens surfaces (zero allocations during evaluation).</summary>
public sealed class OpticsWorkspace(int samples)
{
    public readonly Vector2[] Front0 = new Vector2[samples];
    public readonly Vector2[] Back0 = new Vector2[samples];
    public readonly Vector2[] Front1 = new Vector2[samples];
    public readonly Vector2[] Back1 = new Vector2[samples];
    public readonly float[] ControlBufA = new float[24];
    public readonly float[] ControlBufB = new float[24];
}

/// <summary>One traced spectral ray polyline for rendering.</summary>
public readonly record struct TracedRay(int BandIndex, Vector2[] Points, bool Lost);

/// <summary>
/// 2D physical Snell's-law chromatic raytracer for NSGA-II multi-objective lens design.
/// Crown glass (low dispersion, n ≈ 1.52) paired with Flint glass (high dispersion, n ≈ 1.78) allows evolution
/// to rediscover convex+concave achromatic doublets that cancel rainbow dispersion into a sharp white focus.
/// </summary>
[Problem]
public sealed partial class OpticsProblem
{
    public const float ApertureTop = 0.18f;
    public const float ApertureBottom = 0.82f;
    public const float BaseX0 = 0.28f;
    public const float SourceX = 0.05f;
    public const float PointSourceX = 0.08f;
    public const int SurfaceSamples = 40;
    public const double RefBlur = 0.25;
    public const double RefMass = 16.0;

    // 5 evaluation wavelengths (lambda in [0, 1] from Red to Violet)
    private static readonly float[] EvalLambdas = [0.0f, 0.25f, 0.50f, 0.75f, 1.0f];
    private const int EvalBeamCount = 15;

    // 7 display wavelengths for rich full-spectrum rainbow rendering
    public static readonly float[] RenderLambdas = [0.0f, 1f / 6f, 2f / 6f, 0.5f, 4f / 6f, 5f / 6f, 1.0f];
    public static readonly Color[] SpectrumColors =
    [
        Color.Parse("#FF3B5C"), // Red
        Color.Parse("#FF8A2B"), // Orange
        Color.Parse("#FDE047"), // Yellow
        Color.Parse("#34D399"), // Green
        Color.Parse("#22D3EE"), // Cyan
        Color.Parse("#3B82F6"), // Blue
        Color.Parse("#A855F7"), // Violet
    ];

    public OpticsProblem(OpticsMode mode, bool isDoublet, bool symmetric, Vector2 targetA, Vector2 targetB, int controlPoints)
    {
        Mode = mode;
        IsDoublet = isDoublet;
        Symmetric = symmetric;
        TargetA = targetA;
        TargetB = targetB;
        ControlPoints = Math.Clamp(controlPoints, 4, 11);
    }

    public OpticsMode Mode { get; }
    public bool IsDoublet { get; }
    public bool Symmetric { get; }
    public Vector2 TargetA { get; }
    public Vector2 TargetB { get; }
    public int ControlPoints { get; }

    /// <summary>Crown glass (BK7-inspired, low chromatic dispersion).</summary>
    public static float CrownIndex(float lambda) => 1.52f + 0.045f * (lambda - 0.5f);

    /// <summary>Flint glass (SF11-inspired, high refractive index and ~3.2x stronger dispersion).</summary>
    public static float FlintIndex(float lambda) => 1.78f + 0.145f * (lambda - 0.5f);

    [Shape]
    public LensDesign.Shape Shape() => new(
        front0Length: ControlPoints,
        thick0Length: ControlPoints,
        front1OffsetLength: IsDoublet ? ControlPoints : 1,
        thick1Length: IsDoublet ? ControlPoints : 1);

    [Workspace]
    public static OpticsWorkspace CreateWorkspace() => new(SurfaceSamples);

    /// <summary>
    /// Seeds generation 0 with smooth curved optical glass shapes ranging from thin slivers to thick lenses,
    /// avoiding jagged initial profiles that trap rays via total internal reflection.
    /// </summary>
    [Initialize]
    public void Init(LensDesign g, int index, ref Rng rng)
    {
        float thicknessScale = 0.15f + 0.85f * ((index % 12) / 11f);
        float c0 = (rng.NextFloat() - 0.35f) * 0.085f;
        float t0Center = 0.014f + thicknessScale * (0.055f + 0.045f * rng.NextFloat());
        float t0Edge = 0.012f + thicknessScale * (0.012f + 0.035f * rng.NextFloat());
        float tilt0 = Symmetric ? 0f : (rng.NextFloat() - 0.5f) * 0.095f;

        var f0 = g.Front0;
        var th0 = g.Thick0;
        int k = f0.Length;
        for (int i = 0; i < k; i++)
        {
            float u = Symmetric ? (float)i / Math.Max(1, k - 1) : (2f * i / Math.Max(1, k - 1) - 1f);
            float u2 = u * u;
            f0[i] = Math.Clamp(c0 * u2 + tilt0 * u + (rng.NextFloat() - 0.5f) * 0.008f, -0.120f, 0.120f);
            th0[i] = Math.Clamp(t0Center + (t0Edge - t0Center) * u2 + (rng.NextFloat() - 0.5f) * 0.006f, 0.010f, 0.150f);
        }

        g.AirGap = 0.014f + 0.040f * rng.NextFloat();

        if (IsDoublet)
        {
            float c1 = (rng.NextFloat() - 0.65f) * 0.045f; // slight bias toward concave/meniscus flint
            float t1Center = 0.012f + thicknessScale * (0.014f + 0.032f * rng.NextFloat());
            float t1Edge = 0.014f + thicknessScale * (0.028f + 0.055f * rng.NextFloat());
            var f1 = g.Front1Offset;
            var th1 = g.Thick1;
            for (int i = 0; i < k; i++)
            {
                float u = Symmetric ? (float)i / Math.Max(1, k - 1) : (2f * i / Math.Max(1, k - 1) - 1f);
                float u2 = u * u;
                f1[i] = Math.Clamp(c1 * u2 + (rng.NextFloat() - 0.5f) * 0.008f, -0.075f, 0.075f);
                th1[i] = Math.Clamp(t1Center + (t1Edge - t1Center) * u2 + (rng.NextFloat() - 0.5f) * 0.008f, 0.010f, 0.135f);
            }
        }
    }

    [Evaluate]
    public LensResult Evaluate(LensDesign g, OpticsWorkspace ws)
    {
        BuildSurfaces(g.Front0, g.Thick0, g.AirGap, g.Front1Offset, g.Thick1, ws,
            out double glassArea, out double overlapViol, out double smoothnessPenalty);

        double sumErrSq = 0;
        int validRays = 0;
        int lostRays = 0;

        for (int b = 0; b < EvalBeamCount; b++)
        {
            float frac = (float)b / (EvalBeamCount - 1);
            GetSourceRay(frac, out var origin, out var dir, out var target);

            for (int w = 0; w < EvalLambdas.Length; w++)
            {
                float lam = EvalLambdas[w];
                if (TraceRayEval(origin, dir, lam, ws, out float hitY, out Vector2 exitDir))
                {
                    validRays++;
                    if (Mode == OpticsMode.Collimator)
                    {
                        // Collimator goal: minimize angular deviation from horizontal parallel beam
                        double slope = exitDir.Y / Math.Max(0.15f, exitDir.X);
                        sumErrSq += slope * slope;
                    }
                    else
                    {
                        double dy = hitY - target.Y;
                        sumErrSq += dy * dy;
                    }
                }
                else
                {
                    lostRays++;
                }
            }
        }

        int totalRays = EvalBeamCount * EvalLambdas.Length;
        double rms = validRays > 0 ? Math.Sqrt(sumErrSq / validRays) : 1.0;
        double blur = rms + 0.012 * smoothnessPenalty;
        double mass = glassArea * 100.0; // comfortable ~0.5..10.0 scale
        double rayLoss = (double)lostRays / totalRays;
        double violation = overlapViol + (rayLoss > 0 ? 0.5 + rayLoss * 5.0 : 0.0);

        return new(blur, mass, violation);
    }

    public void GetSourceRay(float frac, out Vector2 origin, out Vector2 dir, out Vector2 target)
    {
        float y = 0.23f + frac * (0.77f - 0.23f);
        if (Mode == OpticsMode.Collimator)
        {
            origin = new(PointSourceX, 0.50f);
            // Fan of rays aimed across the lens aperture
            var aim = new Vector2(BaseX0, y);
            dir = Vector2.Normalize(aim - origin);
            target = new(TargetA.X, y);
        }
        else
        {
            origin = new(SourceX, y);
            dir = Vector2.UnitX;
            target = Mode == OpticsMode.DualSplit ? (y < 0.50f ? TargetA : TargetB) : TargetA;
        }
    }

    public void BuildSurfaces(
        ReadOnlySpan<float> front0, ReadOnlySpan<float> thick0, float airGap,
        ReadOnlySpan<float> front1Offset, ReadOnlySpan<float> thick1,
        OpticsWorkspace ws,
        out double glassArea, out double overlapViolation, out double smoothnessPenalty)
    {
        int fullK = Symmetric ? ControlPoints * 2 - 1 : ControlPoints;
        Span<float> f0Ctrl = ws.ControlBufA.AsSpan(0, fullK);
        Span<float> b0Ctrl = ws.ControlBufB.AsSpan(0, fullK);

        FillControlArray(front0, f0Ctrl, BaseX0, Symmetric);
        for (int i = 0; i < fullK; i++)
        {
            int src = Symmetric ? Math.Abs(i - (ControlPoints - 1)) : i;
            b0Ctrl[i] = f0Ctrl[i] + thick0[src];
        }

        SampleCatmullRom(f0Ctrl, ws.Front0);
        SampleCatmullRom(b0Ctrl, ws.Back0);

        smoothnessPenalty = ControlRoughness(f0Ctrl) + ControlRoughness(b0Ctrl);
        overlapViolation = 0;
        double dy = (ApertureBottom - ApertureTop) / (SurfaceSamples - 1);
        double area = 0;
        for (int i = 0; i < SurfaceSamples; i++)
        {
            double t = ws.Back0[i].X - ws.Front0[i].X;
            if (t < 0.005) overlapViolation += (0.005 - t) * 20.0;
            double w = (i == 0 || i == SurfaceSamples - 1) ? 0.5 : 1.0;
            area += Math.Max(0.0, t) * dy * w;
        }

        if (IsDoublet)
        {
            Span<float> f1Ctrl = ws.ControlBufA.AsSpan(0, fullK);
            Span<float> b1Ctrl = ws.ControlBufB.AsSpan(0, fullK);
            // Element 1 sits directly behind Element 0 + airGap + local offset
            for (int i = 0; i < fullK; i++)
            {
                int src = Symmetric ? Math.Abs(i - (ControlPoints - 1)) : i;
                f1Ctrl[i] = b0Ctrl[i] + airGap + front1Offset[src];
                b1Ctrl[i] = f1Ctrl[i] + thick1[src];
            }

            SampleCatmullRom(f1Ctrl, ws.Front1);
            SampleCatmullRom(b1Ctrl, ws.Back1);
            smoothnessPenalty += ControlRoughness(f1Ctrl) + ControlRoughness(b1Ctrl);

            for (int i = 0; i < SurfaceSamples; i++)
            {
                double gap = ws.Front1[i].X - ws.Back0[i].X;
                if (gap < 0.004) overlapViolation += (0.004 - gap) * 30.0;
                double t1 = ws.Back1[i].X - ws.Front1[i].X;
                if (t1 < 0.005) overlapViolation += (0.005 - t1) * 20.0;
                if (ws.Back1[i].X > TargetA.X - 0.06f)
                    overlapViolation += (ws.Back1[i].X - (TargetA.X - 0.06f)) * 20.0;
                double w = (i == 0 || i == SurfaceSamples - 1) ? 0.5 : 1.0;
                area += Math.Max(0.0, t1) * dy * w;
            }
        }
        else
        {
            for (int i = 0; i < SurfaceSamples; i++)
            {
                if (ws.Back0[i].X > TargetA.X - 0.06f)
                    overlapViolation += (ws.Back0[i].X - (TargetA.X - 0.06f)) * 20.0;
            }
        }

        glassArea = area;
    }

    private static void FillControlArray(ReadOnlySpan<float> src, Span<float> dst, float baseX, bool symmetric)
    {
        if (symmetric)
        {
            int k = src.Length;
            for (int i = 0; i < k; i++)
            {
                float v = baseX + src[i];
                dst[k - 1 + i] = v;
                dst[k - 1 - i] = v;
            }
        }
        else
        {
            for (int i = 0; i < src.Length; i++) dst[i] = baseX + src[i];
        }
    }

    private static double ControlRoughness(ReadOnlySpan<float> c)
    {
        if (c.Length < 3) return 0;
        double sum = 0;
        for (int i = 1; i < c.Length - 1; i++)
        {
            double d2 = c[i - 1] - 2.0 * c[i] + c[i + 1];
            sum += d2 * d2;
        }
        return Math.Sqrt(sum / (c.Length - 2));
    }

    private static void SampleCatmullRom(ReadOnlySpan<float> ctrl, Span<Vector2> dst)
    {
        int n = ctrl.Length;
        int m = dst.Length;
        for (int i = 0; i < m; i++)
        {
            float frac = (float)i / (m - 1);
            float y = ApertureTop + frac * (ApertureBottom - ApertureTop);
            float s = frac * (n - 1);
            int idx = Math.Min((int)s, n - 2);
            float t = s - idx;

            float p0 = ctrl[Math.Max(0, idx - 1)];
            float p1 = ctrl[idx];
            float p2 = ctrl[idx + 1];
            float p3 = ctrl[Math.Min(n - 1, idx + 2)];

            float t2 = t * t;
            float t3 = t2 * t;
            float x = 0.5f * ((2f * p1)
                + (-p0 + p2) * t
                + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
                + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
            dst[i] = new(x, y);
        }
    }

    private bool TraceRayEval(Vector2 origin, Vector2 dir, float lambda, OpticsWorkspace ws, out float hitY, out Vector2 exitDir)
    {
        hitY = 0.5f;
        exitDir = dir;
        float nCrown = CrownIndex(lambda);
        if (!RefractAtSurface(ref origin, ref dir, ws.Front0, 1.0f, nCrown)) return false;
        if (!RefractAtSurface(ref origin, ref dir, ws.Back0, nCrown, 1.0f)) return false;

        if (IsDoublet)
        {
            float nFlint = FlintIndex(lambda);
            if (!RefractAtSurface(ref origin, ref dir, ws.Front1, 1.0f, nFlint)) return false;
            if (!RefractAtSurface(ref origin, ref dir, ws.Back1, nFlint, 1.0f)) return false;
        }

        if (dir.X <= 0.08f) return false;
        float dist = (TargetA.X - origin.X) / dir.X;
        if (dist < 0f) return false;
        hitY = origin.Y + dir.Y * dist;
        exitDir = dir;
        return hitY >= -0.25f && hitY <= 1.25f;
    }

    public TracedRay[] TraceDisplayRays(OpticsWorkspace ws, int beamCount, out float[] histR, out float[] histG, out float[] histB)
    {
        const int histBins = 64;
        histR = new float[histBins];
        histG = new float[histBins];
        histB = new float[histBins];

        var rays = new TracedRay[beamCount * RenderLambdas.Length];
        int idx = 0;

        for (int b = 0; b < beamCount; b++)
        {
            float frac = beamCount > 1 ? (float)b / (beamCount - 1) : 0.5f;
            GetSourceRay(frac, out var startOrigin, out var startDir, out _);

            for (int w = 0; w < RenderLambdas.Length; w++)
            {
                float lam = RenderLambdas[w];
                var pts = new List<Vector2>(6) { startOrigin };
                var o = startOrigin;
                var d = startDir;
                bool ok = true;

                float nCrown = CrownIndex(lam);
                if (ok && RefractAtSurface(ref o, ref d, ws.Front0, 1.0f, nCrown)) pts.Add(o); else ok = false;
                if (ok && RefractAtSurface(ref o, ref d, ws.Back0, nCrown, 1.0f)) pts.Add(o); else ok = false;

                if (IsDoublet)
                {
                    float nFlint = FlintIndex(lam);
                    if (ok && RefractAtSurface(ref o, ref d, ws.Front1, 1.0f, nFlint)) pts.Add(o); else ok = false;
                    if (ok && RefractAtSurface(ref o, ref d, ws.Back1, nFlint, 1.0f)) pts.Add(o); else ok = false;
                }

                if (ok && d.X > 0.05f)
                {
                    // Extend slightly past sensor plane (to x = 0.96) so the caustic waist is clearly visible!
                    float sensorT = (TargetA.X - o.X) / d.X;
                    if (sensorT > 0f)
                    {
                        float sensorY = o.Y + d.Y * sensorT;
                        int bin = (int)MathF.Floor(sensorY * histBins);
                        if ((uint)bin < (uint)histBins)
                        {
                            // Accumulate into smooth RGB sensor channels based on wavelength band
                            float rW = Math.Max(0f, 1f - MathF.Abs(lam - 0.08f) * 2.4f);
                            float gW = Math.Max(0f, 1f - MathF.Abs(lam - 0.48f) * 2.5f);
                            float bW = Math.Max(0f, 1f - MathF.Abs(lam - 0.88f) * 2.4f);
                            histR[bin] += rW;
                            histG[bin] += gW;
                            histB[bin] += bW;
                        }
                    }

                    float endT = (0.96f - o.X) / d.X;
                    if (endT > 0f) pts.Add(o + d * endT);
                }
                else
                {
                    ok = false;
                    pts.Add(o + d * 0.14f);
                }

                rays[idx++] = new(w, [.. pts], !ok);
            }
        }

        return rays;
    }

    private static bool RefractAtSurface(ref Vector2 origin, ref Vector2 dir, Vector2[] surface, float nFrom, float nTo)
    {
        float bestT = float.MaxValue;
        Vector2 bestHit = default;
        Vector2 bestNormal = default;
        bool hit = false;

        for (int i = 0; i < surface.Length - 1; i++)
        {
            var a = surface[i];
            var b = surface[i + 1];
            var seg = b - a;
            float denom = dir.X * seg.Y - dir.Y * seg.X;
            if (MathF.Abs(denom) < 1e-8f) continue;

            var ao = a - origin;
            float inv = 1f / denom;
            float t = (ao.X * seg.Y - ao.Y * seg.X) * inv;
            float u = (ao.X * dir.Y - ao.Y * dir.X) * inv;

            if (t > 1e-4f && t < bestT && u >= -1e-4f && u <= 1f + 1e-4f)
            {
                bestT = t;
                bestHit = origin + dir * t;
                // Smooth interpolated vertex normal across adjacent segments to avoid facet jumps
                var tang = seg;
                if (i > 0 && u < 0.5f) tang = Vector2.Lerp(surface[i + 1] - surface[i - 1], seg, u + 0.5f);
                else if (i < surface.Length - 2 && u > 0.5f) tang = Vector2.Lerp(seg, surface[i + 2] - surface[i], u - 0.5f);
                var n = new Vector2(-tang.Y, tang.X);
                float len = n.Length();
                if (len > 1e-7f)
                {
                    n /= len;
                    if (Vector2.Dot(dir, n) > 0f) n = -n;
                    bestNormal = n;
                    hit = true;
                }
            }
        }

        if (!hit) return false;

        float eta = nFrom / nTo;
        float cosI = -Vector2.Dot(dir, bestNormal);
        float sinT2 = eta * eta * (1f - cosI * cosI);
        if (sinT2 >= 0.999f) return false; // Total internal reflection

        float cosT = MathF.Sqrt(1f - sinT2);
        var refracted = eta * dir + (eta * cosI - cosT) * bestNormal;
        float rLen = refracted.Length();
        if (rLen < 1e-6f) return false;

        origin = bestHit;
        dir = refracted / rLen;
        return true;
    }
}

/// <summary>One individual in the NSGA-II population captured for the UI.</summary>
public sealed record OpticsCandidate(
    double Blur,
    double GlassMass,
    double Violation,
    int Rank,
    float[]? Front0,
    float[]? Thick0,
    float AirGap,
    float[]? Front1Offset,
    float[]? Thick1);

public readonly record struct HvSample(int Generation, double Hypervolume, double BestBlur);

public sealed record OpticsFrame(
    int Generation,
    int PopulationSize,
    int ParetoCount,
    int FeasibleCount,
    double Hypervolume,
    double BestBlur,
    double LightestMass,
    double GenMs,
    TimeSpan Elapsed,
    OpticsProblem Problem,
    OpticsCandidate[] Candidates);

/// <summary>
/// Darkroom optical bench canvas: renders refractive Crown/Flint glass lenses, 7-band chromatic Snell's-law rays
/// fusing into glowing caustics, an interactive draggable focal target, and a live RGB focal-plane intensity sensor.
/// </summary>
public sealed class OpticsBenchCanvas : UnitCanvas
{
    private OpticsFrame? _frame;
    private int _selectedIndex;
    private OpticsMode _previewMode = OpticsMode.SingleFocus;
    private Vector2 _targetA = new(0.86f, 0.50f);
    private Vector2 _targetB = new(0.86f, 0.50f);
    private int _dragTarget = -1; // 0 = TargetA, 1 = TargetB
    private int _beamDensity = 17;

    // Cached render geometry for the active Pareto lens
    private OpticsWorkspace? _renderWs;
    private TracedRay[] _rays = [];
    private float[] _histR = [], _histG = [], _histB = [];
    private int _cachedGen = -1;
    private int _cachedIdx = -1;

    public Vector2 TargetA => _targetA;
    public Vector2 TargetB => _targetB;
    public int BeamDensity
    {
        get => _beamDensity;
        set { _beamDensity = Math.Clamp(value, 7, 27); _cachedGen = -1; InvalidateVisual(); }
    }

    public event Action? TargetsEdited;

    public void LoadPreset(OpticsPreset preset)
    {
        _previewMode = preset.Mode;
        _targetA = preset.TargetA;
        _targetB = preset.TargetB;
        _cachedGen = -1;
        InvalidateVisual();
    }

    public void ClearFrame()
    {
        _frame = null;
        _rays = [];
        _cachedGen = -1;
        InvalidateVisual();
    }

    public void UpdateFrame(OpticsFrame frame, int selectedIndex)
    {
        _frame = frame;
        _previewMode = frame.Problem.Mode;
        _selectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, frame.ParetoCount - 1));
        RebuildRaysIfNeeded();
        InvalidateVisual();
    }

    public void SetSelectedIndex(int index)
    {
        if (_frame == null) return;
        int clamped = Math.Clamp(index, 0, Math.Max(0, _frame.ParetoCount - 1));
        if (clamped == _selectedIndex && _cachedGen == _frame.Generation) return;
        _selectedIndex = clamped;
        RebuildRaysIfNeeded();
        InvalidateVisual();
    }

    private void RebuildRaysIfNeeded()
    {
        if (_frame == null || _frame.Candidates.Length == 0) return;
        if (_cachedGen == _frame.Generation && _cachedIdx == _selectedIndex) return;
        var cand = _frame.Candidates[_selectedIndex];
        if (cand.Front0 == null || cand.Thick0 == null) return;

        _renderWs ??= new OpticsWorkspace(OpticsProblem.SurfaceSamples);
        _frame.Problem.BuildSurfaces(
            cand.Front0, cand.Thick0, cand.AirGap,
            cand.Front1Offset ?? [], cand.Thick1 ?? [],
            _renderWs, out _, out _, out _);
        _rays = _frame.Problem.TraceDisplayRays(_renderWs, _beamDensity, out _histR, out _histG, out _histB);
        _cachedGen = _frame.Generation;
        _cachedIdx = _selectedIndex;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (_previewMode == OpticsMode.Collimator) return;

        var u = ToUnit(e.GetPosition(this));
        var p = new Vector2((float)u.X, (float)u.Y);
        if (Vector2.Distance(p, _targetA) < 0.055f)
        {
            _dragTarget = 0;
            e.Pointer.Capture(this);
        }
        else if (_previewMode == OpticsMode.DualSplit && Vector2.Distance(p, _targetB) < 0.055f)
        {
            _dragTarget = 1;
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var u = ToUnit(e.GetPosition(this));
        var p = new Vector2((float)u.X, (float)u.Y);

        if (_dragTarget >= 0)
        {
            float clampedX = Math.Clamp(p.X, 0.62f, 0.92f);
            float clampedY = Math.Clamp(p.Y, 0.14f, 0.86f);
            if (_previewMode == OpticsMode.DualSplit)
            {
                float offset = Math.Clamp(MathF.Abs(clampedY - 0.50f), 0.07f, 0.34f);
                _targetA = new(clampedX, 0.50f - offset);
                _targetB = new(clampedX, 0.50f + offset);
            }
            else
            {
                _targetA = new(clampedX, clampedY);
                _targetB = _targetA;
            }
            InvalidateVisual();
            return;
        }

        bool near = _previewMode != OpticsMode.Collimator &&
            (Vector2.Distance(p, _targetA) < 0.055f ||
             (_previewMode == OpticsMode.DualSplit && Vector2.Distance(p, _targetB) < 0.055f));
        Cursor = near ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_dragTarget >= 0)
        {
            _dragTarget = -1;
            e.Pointer.Capture(null);
            TargetsEdited?.Invoke();
        }
    }

    public override void Render(DrawingContext context)
    {
        var sq = Square;
        // Always render the optical chamber as a deep darkroom bench so spectral caustics shine vividly
        var benchBg = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse("#060913"), 0),
                new GradientStop(Color.Parse("#0B1120"), 0.5),
                new GradientStop(Color.Parse("#070B16"), 1),
            ],
        };
        context.FillRectangle(benchBg, sq, 6);

        using (context.PushClip(sq))
        {
            // Optical bench measurement grid & optical axis
            var gridPen = new Pen(new SolidColorBrush(Color.Parse("#1E293B"), 0.55), 1);
            for (int i = 1; i < 10; i++)
            {
                double t = i / 10.0;
                context.DrawLine(gridPen, ToScreen(t, 0), ToScreen(t, 1));
                context.DrawLine(gridPen, ToScreen(0, t), ToScreen(1, t));
            }
            var axisPen = new Pen(new SolidColorBrush(Color.Parse("#334155"), 0.85), 1, new DashStyle([6, 4], 0));
            context.DrawLine(axisPen, ToScreen(0, 0.5), ToScreen(1, 0.5));

            // Detector plane vertical guide
            double detX = ToScreen(_targetA.X, 0).X;
            context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#38BDF8"), 0.28), 1.2, new DashStyle([3, 3], 0)),
                new Point(detX, sq.Top + 16), new Point(detX, sq.Bottom - 16));

            // Light emitter housing on the left
            DrawEmitter(context, sq);

            if (_frame != null && _renderWs != null && _rays.Length > 0)
            {
                // 1. Chromatic spectral rays (soft glow + bright core)
                DrawSpectralRays(context);

                // 2. Sculpted Crown & Flint refractive glass elements
                DrawGlassElement(context, _renderWs.Front0, _renderWs.Back0,
                    Color.Parse("#38BDF8"), Color.Parse("#BAE6FD"), "Crown", labelOffsetX: _frame.Problem.IsDoublet ? -10 : 0);
                if (_frame.Problem.IsDoublet)
                {
                    DrawGlassElement(context, _renderWs.Front1, _renderWs.Back1,
                        Color.Parse("#A78BFA"), Color.Parse("#DDD6FE"), "Flint", labelOffsetX: 12);
                }

                // 3. Focal-plane RGB spectral intensity profile on the right margin
                DrawSpectralHistogram(context, sq);
            }

            // 4. Focal target reticle(s)
            if (_previewMode != OpticsMode.Collimator)
            {
                DrawTargetReticle(context, _targetA);
                if (_previewMode == OpticsMode.DualSplit) DrawTargetReticle(context, _targetB);
            }

            // 5. Floating HUD
            DrawHud(context, sq);
        }

        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }

    private void DrawEmitter(DrawingContext context, Rect sq)
    {
        if (_previewMode == OpticsMode.Collimator)
        {
            var pt = ToScreen(OpticsProblem.PointSourceX, 0.50);
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#FEF08A"), 0.25), null, pt, 16, 16);
            context.DrawEllipse(new SolidColorBrush(Colors.White, 0.85), new Pen(new SolidColorBrush(Color.Parse("#38BDF8")), 1.8), pt, 5.5, 5.5);
        }
        else
        {
            var top = ToScreen(OpticsProblem.SourceX, 0.21);
            var bot = ToScreen(OpticsProblem.SourceX, 0.79);
            var rect = new Rect(top.X - 7, top.Y, 9, bot.Y - top.Y);
            context.FillRectangle(new SolidColorBrush(Color.Parse("#1E293B")), rect, 3);
            context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#475569")), 1), rect, 3, 3);
            context.DrawLine(new Pen(new SolidColorBrush(Colors.White, 0.7), 2), new Point(rect.Right, top.Y + 4), new Point(rect.Right, bot.Y - 4));
        }
    }

    private void DrawSpectralRays(DrawingContext context)
    {
        var glowPens = new Pen[OpticsProblem.SpectrumColors.Length];
        var corePens = new Pen[OpticsProblem.SpectrumColors.Length];
        for (int w = 0; w < OpticsProblem.SpectrumColors.Length; w++)
        {
            var c = OpticsProblem.SpectrumColors[w];
            glowPens[w] = new Pen(new SolidColorBrush(c, 0.14), 3.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            corePens[w] = new Pen(new SolidColorBrush(c, 0.56), 1.15, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        }
        var lostPen = new Pen(new SolidColorBrush(Color.Parse("#EF4444"), 0.25), 1, new DashStyle([3, 3], 0));

        // Incoming white light shafts (before entering the first lens)
        var whiteGlow = new Pen(new SolidColorBrush(Colors.White, 0.10), 3.2);
        var whiteCore = new Pen(new SolidColorBrush(Color.Parse("#E2E8F0"), 0.36), 1.1);
        for (int i = 0; i < _rays.Length; i += OpticsProblem.RenderLambdas.Length)
        {
            var pts = _rays[i].Points;
            if (pts.Length >= 2)
            {
                var p0 = ToScreen(pts[0].X, pts[0].Y);
                var p1 = ToScreen(pts[1].X, pts[1].Y);
                context.DrawLine(whiteGlow, p0, p1);
                context.DrawLine(whiteCore, p0, p1);
            }
        }

        // Refracted spectral rays from first glass surface onward
        foreach (var ray in _rays)
        {
            var pts = ray.Points;
            if (pts.Length < 2) continue;
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(ToScreen(pts[1].X, pts[1].Y), isFilled: false);
                for (int k = 2; k < pts.Length; k++)
                    g.LineTo(ToScreen(pts[k].X, pts[k].Y));
                g.EndFigure(isClosed: false);
            }
            if (ray.Lost)
            {
                context.DrawGeometry(null, lostPen, geo);
            }
            else
            {
                context.DrawGeometry(null, glowPens[ray.BandIndex], geo);
                context.DrawGeometry(null, corePens[ray.BandIndex], geo);
            }
        }
    }

    private void DrawGlassElement(DrawingContext context, Vector2[] front, Vector2[] back, Color tint, Color edge, string label, double labelOffsetX = 0)
    {
        var poly = new StreamGeometry();
        using (var g = poly.Open())
        {
            g.BeginFigure(ToScreen(front[0].X, front[0].Y), isFilled: true);
            for (int i = 1; i < front.Length; i++) g.LineTo(ToScreen(front[i].X, front[i].Y));
            for (int i = back.Length - 1; i >= 0; i--) g.LineTo(ToScreen(back[i].X, back[i].Y));
            g.EndFigure(isClosed: true);
        }

        var glassFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.8, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(72, tint.R, tint.G, tint.B), 0.0),
                new GradientStop(Color.FromArgb(38, tint.R, tint.G, tint.B), 0.5),
                new GradientStop(Color.FromArgb(68, tint.R, tint.G, tint.B), 1.0),
            ],
        };
        context.DrawGeometry(glassFill, new Pen(new SolidColorBrush(edge, 0.82), 1.7, lineJoin: PenLineJoin.Round), poly);

        // Specular front-edge glint
        var frontGeo = new StreamGeometry();
        using (var g = frontGeo.Open())
        {
            g.BeginFigure(ToScreen(front[0].X, front[0].Y), isFilled: false);
            for (int i = 1; i < front.Length; i++) g.LineTo(ToScreen(front[i].X, front[i].Y));
            g.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, new Pen(new SolidColorBrush(Colors.White, 0.55), 1.1), frontGeo);

        // Tiny glass material caption above element
        var topMid = ToScreen((front[0].X + back[0].X) * 0.5, OpticsProblem.ApertureTop - 0.032);
        var txt = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Ui.MonoFont, FontStyle.Normal, FontWeight.Medium), 10, new SolidColorBrush(edge, 0.85));
        context.DrawText(txt, new Point(topMid.X - txt.Width / 2 + labelOffsetX, topMid.Y - txt.Height / 2));
    }

    private void DrawSpectralHistogram(DrawingContext context, Rect sq)
    {
        if (_histR.Length == 0) return;
        float peak = 0.001f;
        for (int i = 0; i < _histR.Length; i++)
            peak = Math.Max(peak, Math.Max(_histR[i], Math.Max(_histG[i], _histB[i])));

        double baseX = ToScreen(_targetA.X, 0).X + 4;
        double maxBar = Math.Max(14, sq.Right - baseX - 8);

        void DrawChannel(float[] hist, Color color)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(baseX, ToScreen(0, 0).Y), isFilled: false);
                for (int i = 0; i < hist.Length; i++)
                {
                    double y = ToScreen(0, (i + 0.5) / hist.Length).Y;
                    double x = baseX + (hist[i] / peak) * maxBar;
                    g.LineTo(new Point(x, y));
                }
                g.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, new Pen(new SolidColorBrush(color, 0.85), 1.5, lineJoin: PenLineJoin.Round), geo);
        }

        DrawChannel(_histR, Color.Parse("#FF3B5C"));
        DrawChannel(_histG, Color.Parse("#34D399"));
        DrawChannel(_histB, Color.Parse("#3B82F6"));
    }

    private void DrawTargetReticle(DrawingContext context, Vector2 target)
    {
        var p = ToScreen(target.X, target.Y);
        context.DrawEllipse(new SolidColorBrush(Colors.White, 0.16), null, p, 14, 14);
        context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.Parse("#38BDF8"), 0.9), 1.6), p, 7.5, 7.5);
        var crossPen = new Pen(new SolidColorBrush(Colors.White, 0.85), 1.2);
        context.DrawLine(crossPen, p - new Point(11, 0), p - new Point(4, 0));
        context.DrawLine(crossPen, p + new Point(4, 0), p + new Point(11, 0));
        context.DrawLine(crossPen, p - new Point(0, 11), p - new Point(0, 4));
        context.DrawLine(crossPen, p + new Point(0, 4), p + new Point(0, 11));
    }

    private void DrawHud(DrawingContext context, Rect sq)
    {
        if (_frame == null || _frame.Candidates.Length == 0)
        {
            var title = new FormattedText("Optical bench ready", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.SemiBold), 14, new SolidColorBrush(Color.Parse("#CBD5E1")));
            var sub = new FormattedText("Press Start to evolve achromatic optics · Drag the focal crosshair to aim",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, new SolidColorBrush(Color.Parse("#64748B")));
            context.DrawText(title, new Point(sq.X + (sq.Width - title.Width) / 2, sq.Y + sq.Height / 2 - 18));
            context.DrawText(sub, new Point(sq.X + (sq.Width - sub.Width) / 2, sq.Y + sq.Height / 2 + 4));
            return;
        }

        var cand = _frame.Candidates[_selectedIndex];
        bool feas = cand.Violation == 0;
        string blurUnit = _frame.Problem.Mode == OpticsMode.Collimator ? "rad" : "mm";
        double blurDisplay = _frame.Problem.Mode == OpticsMode.Collimator ? cand.Blur : cand.Blur * 100.0;
        string hud = feas
            ? FormattableString.Invariant($"Pareto #{_selectedIndex + 1}/{_frame.ParetoCount} · blur {blurDisplay:0.00} {blurUnit} · mass {cand.GlassMass:0.00}")
            : FormattableString.Invariant($"Infeasible (viol {cand.Violation:0.00}) · mass {cand.GlassMass:0.00}");
        var dot = new SolidColorBrush(feas ? Color.Parse("#10B981") : Color.Parse("#F59E0B"));
        Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), hud, dot: dot);

        if (sq.Width >= 340 && _previewMode != OpticsMode.Collimator)
        {
            var hint = new FormattedText("Drag focal crosshair · Scrub Pareto curve on right to morph lens",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10.5, new SolidColorBrush(Color.Parse("#64748B")));
            if (hint.Width < sq.Width - 20)
                context.DrawText(hint, new Point(sq.X + (sq.Width - hint.Width) / 2, sq.Bottom - hint.Height - 8));
        }
    }
}

/// <summary>
/// Interactive 2D Pareto Frontier plot (Glass Mass vs. Focal Blur).
/// Hover or click any non-dominated Rank-0 solution to morph the lens on the optical bench in real time.
/// </summary>
public sealed class ParetoFrontCanvas : Control
{
    private const double PadLeft = 48, PadRight = 14, PadTop = 14, PadBottom = 30;
    private OpticsFrame? _frame;
    private int _selectedIndex;
    private bool _pinned;

    public event Action<int, bool>? SelectionChanged; // (index, pinned)

    public void UpdateFrame(OpticsFrame? frame, int selectedIndex, bool pinned)
    {
        _frame = frame;
        _selectedIndex = selectedIndex;
        _pinned = pinned;
        InvalidateVisual();
    }

    private (double MinMass, double MaxMass, double MinBlur, double MaxBlur) ComputeBounds(OpticsFrame frame)
    {
        double minM = double.MaxValue, maxM = double.MinValue;
        double minB = double.MaxValue, maxB = double.MinValue;
        int n = Math.Min(frame.Candidates.Length, Math.Max(frame.ParetoCount, 1));
        for (int i = 0; i < frame.Candidates.Length; i++)
        {
            var c = frame.Candidates[i];
            if (c.Violation > 0 && frame.FeasibleCount > 0) continue;
            if (c.Rank > 2 && i >= n) continue;
            minM = Math.Min(minM, c.GlassMass);
            maxM = Math.Max(maxM, c.GlassMass);
            minB = Math.Min(minB, c.Blur);
            maxB = Math.Max(maxB, c.Blur);
        }
        if (minM > maxM) { minM = 0; maxM = 6; minB = 0; maxB = 0.2; }
        double spanM = Math.Max(0.4, maxM - minM);
        double spanB = Math.Max(0.01, maxB - minB);
        return (Math.Max(0, minM - spanM * 0.08), maxM + spanM * 0.08, Math.Max(0, minB - spanB * 0.08), maxB + spanB * 0.12);
    }

    private int FindNearestPareto(Point pt)
    {
        if (_frame == null || _frame.ParetoCount == 0) return -1;
        var b = ComputeBounds(_frame);
        double w = Math.Max(1, Bounds.Width - PadLeft - PadRight);
        double h = Math.Max(1, Bounds.Height - PadTop - PadBottom);

        int best = -1;
        double bestDistSq = double.MaxValue;
        for (int i = 0; i < _frame.ParetoCount; i++)
        {
            var c = _frame.Candidates[i];
            double x = PadLeft + (c.GlassMass - b.MinMass) / (b.MaxMass - b.MinMass) * w;
            double y = PadTop + (1.0 - (c.Blur - b.MinBlur) / (b.MaxBlur - b.MinBlur)) * h;
            double d2 = (x - pt.X) * (x - pt.X) + (y - pt.Y) * (y - pt.Y);
            if (d2 < bestDistSq) { bestDistSq = d2; best = i; }
        }
        return best;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_pinned) return;
        int hit = FindNearestPareto(e.GetPosition(this));
        if (hit >= 0 && hit != _selectedIndex)
            SelectionChanged?.Invoke(hit, false);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        int hit = FindNearestPareto(e.GetPosition(this));
        if (hit >= 0)
        {
            bool nextPin = !(_pinned && hit == _selectedIndex);
            SelectionChanged?.Invoke(hit, nextPin);
        }
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_frame == null || _frame.Candidates.Length == 0)
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "No Pareto front yet",
                "Press Start to trace the Glass Mass vs. Focal Blur trade-off");
            return;
        }

        double w = Math.Max(1, Bounds.Width - PadLeft - PadRight);
        double h = Math.Max(1, Bounds.Height - PadTop - PadBottom);
        double baseY = PadTop + h;
        var b = ComputeBounds(_frame);

        double X(double mass) => PadLeft + Math.Clamp((mass - b.MinMass) / (b.MaxMass - b.MinMass), 0, 1) * w;
        double Y(double blur) => PadTop + (1.0 - Math.Clamp((blur - b.MinBlur) / (b.MaxBlur - b.MinBlur), 0, 1)) * h;

        var gridPen = new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1, new DashStyle([3, 3], 0));
        var muted = Ui.Resolve(this, Ui.TextMuted);

        // Grid & axis labels
        for (int i = 0; i <= 3; i++)
        {
            double frac = i / 3.0;
            double gy = PadTop + h * (1 - frac);
            double gx = PadLeft + w * frac;
            context.DrawLine(gridPen, new Point(PadLeft, gy), new Point(PadLeft + w, gy));
            context.DrawLine(gridPen, new Point(gx, PadTop), new Point(gx, baseY));

            double blurVal = b.MinBlur + frac * (b.MaxBlur - b.MinBlur);
            double dispBlur = _frame.Problem.Mode == OpticsMode.Collimator ? blurVal : blurVal * 100.0;
            var yLbl = ChartAxis.Mono(dispBlur.ToString("0.0", CultureInfo.InvariantCulture), muted);
            context.DrawText(yLbl, new Point(PadLeft - yLbl.Width - 6, gy - yLbl.Height / 2));

            double massVal = b.MinMass + frac * (b.MaxMass - b.MinMass);
            var xLbl = ChartAxis.Mono(massVal.ToString("0.0", CultureInfo.InvariantCulture), muted);
            context.DrawText(xLbl, new Point(gx - xLbl.Width / 2, baseY + 4));
        }

        var xTitle = ChartAxis.Mono("Glass Mass → (lighter left)", muted);
        context.DrawText(xTitle, new Point(PadLeft + (w - xTitle.Width) / 2, Bounds.Height - xTitle.Height - 2));

        // 1. Dominated individuals (Rank >= 1)
        var domBrush = new SolidColorBrush(Color.Parse("#64748B"), 0.28);
        for (int i = _frame.ParetoCount; i < _frame.Candidates.Length; i++)
        {
            var c = _frame.Candidates[i];
            if (c.Violation > 0 && _frame.FeasibleCount > 0) continue;
            if (c.Rank > 2) continue;
            context.DrawEllipse(domBrush, null, new Point(X(c.GlassMass), Y(c.Blur)), 2.4, 2.4);
        }

        // 2. Rank-0 Pareto front curve (connected in objective order)
        int pc = _frame.ParetoCount;
        var accent = Ui.Resolve(this, Ui.Accent);
        var accentColor = accent is ISolidColorBrush sb ? sb.Color : Color.Parse("#3B82F6");

        if (pc >= 2)
        {
            var curve = new StreamGeometry();
            using (var g = curve.Open())
            {
                g.BeginFigure(new Point(X(_frame.Candidates[0].GlassMass), Y(_frame.Candidates[0].Blur)), isFilled: false);
                for (int i = 1; i < pc; i++)
                    g.LineTo(new Point(X(_frame.Candidates[i].GlassMass), Y(_frame.Candidates[i].Blur)));
                g.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, new Pen(new SolidColorBrush(accentColor, 0.30), 5, lineJoin: PenLineJoin.Round), curve);
            context.DrawGeometry(null, new Pen(accent, 2.0, lineJoin: PenLineJoin.Round), curve);
        }

        // 3. Rank-0 nodes colored from Sharpest (cyan) -> Balanced (violet) -> Lightest (gold)
        for (int i = 0; i < pc; i++)
        {
            var c = _frame.Candidates[i];
            var pt = new Point(X(c.GlassMass), Y(c.Blur));
            double t = pc > 1 ? (double)i / (pc - 1) : 0;
            var nodeColor = c.Violation > 0 ? Color.Parse("#F59E0B") : BlendTradeoff(t);
            bool active = i == _selectedIndex;
            if (active)
            {
                var ringColor = _pinned ? Color.Parse("#FACC15") : Color.Parse("#38BDF8");
                context.DrawEllipse(new SolidColorBrush(ringColor, 0.25), null, pt, 10, 10);
                context.DrawEllipse(new SolidColorBrush(nodeColor), new Pen(Brushes.White, 2), pt, 5.2, 5.2);
            }
            else
            {
                context.DrawEllipse(new SolidColorBrush(nodeColor), new Pen(Ui.Resolve(this, Ui.BgCard), 1), pt, 3.6, 3.6);
            }
        }

        // Endpoint annotations
        if (pc >= 2)
        {
            var sharpLbl = ChartAxis.Mono("Sharpest", new SolidColorBrush(Color.Parse("#22D3EE")));
            var lightLbl = ChartAxis.Mono("Lightest", new SolidColorBrush(Color.Parse("#FACC15")));
            var pSharp = new Point(X(_frame.Candidates[0].GlassMass), Y(_frame.Candidates[0].Blur));
            var pLight = new Point(X(_frame.Candidates[pc - 1].GlassMass), Y(_frame.Candidates[pc - 1].Blur));
            context.DrawText(sharpLbl, new Point(Math.Clamp(pSharp.X - sharpLbl.Width / 2, PadLeft, PadLeft + w - sharpLbl.Width), Math.Max(2, pSharp.Y - 18)));
            context.DrawText(lightLbl, new Point(Math.Clamp(pLight.X - lightLbl.Width / 2, PadLeft, PadLeft + w - lightLbl.Width), Math.Min(baseY - lightLbl.Height - 2, pLight.Y + 8)));
        }
    }

    private static Color BlendTradeoff(double t)
    {
        // Cyan (#22D3EE) -> Blue (#6366F1) -> Gold (#FACC15)
        if (t < 0.5)
        {
            double f = t * 2;
            return Color.FromRgb((byte)(34 + 65 * f), (byte)(211 - 109 * f), (byte)(238 + 3 * f));
        }
        double f2 = (t - 0.5) * 2;
        return Color.FromRgb((byte)(99 + 151 * f2), (byte)(102 + 102 * f2), (byte)(241 - 220 * f2));
    }
}

/// <summary>Live telemetry chart for NSGA-II: plots either 2D Hypervolume or sharpest Focal Blur over generations.</summary>
public sealed class OpticsMetricChart : Control
{
    private const double LeftMargin = 48, RightMargin = 10, TopMargin = 6, BottomMargin = 19;
    private readonly List<HvSample> _samples = [];
    private readonly bool _hypervolumeMode;
    private bool _logX;

    public OpticsMetricChart(bool hypervolumeMode) => _hypervolumeMode = hypervolumeMode;

    public bool LogX
    {
        get => _logX;
        set { _logX = value; InvalidateVisual(); }
    }

    public void Clear()
    {
        _samples.Clear();
        InvalidateVisual();
    }

    public void Add(HvSample sample)
    {
        if (_samples.Count > 0 && _samples[^1].Generation == sample.Generation) _samples[^1] = sample;
        else _samples.Add(sample);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_samples.Count == 0)
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size),
                _hypervolumeMode ? "No hypervolume data yet" : "No focal blur history yet",
                "Press Start to evolve the Pareto front");
            return;
        }

        int maxGen = Math.Max(1, _samples[^1].Generation);
        double width = Math.Max(1, Bounds.Width - LeftMargin - RightMargin);
        double height = Math.Max(1, Bounds.Height - TopMargin - BottomMargin);
        double baseY = TopMargin + height;

        double Val(HvSample s) => _hypervolumeMode ? s.Hypervolume : s.BestBlur * 100.0;
        double low = _hypervolumeMode ? 0 : Math.Max(0, _samples.Min(Val) * 0.9);
        double high = Math.Max(low + 0.01, _samples.Max(Val) * 1.05);

        double X(double g) => ChartAxis.MapX(g, maxGen, LeftMargin, width, _logX);
        double Y(double v) => ChartAxis.MapY(v, low, high, TopMargin, height, logY: false);

        var gridPen = new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1, new DashStyle([3, 3], 0));
        var textBrush = Ui.Resolve(this, Ui.TextMuted);
        ChartAxis.DrawYAxis(context, low, high, LeftMargin, width, TopMargin, height, logY: false, showMiddleLabel: false, gridPen, textBrush);
        ChartAxis.DrawXAxis(context, maxGen, LeftMargin, width, TopMargin, baseY, Bounds.Height - BottomMargin + 4, _logX, gridPen, textBrush);

        var mainBrush = Ui.Resolve(this, _hypervolumeMode ? Ui.Accent : Ui.Success);
        var mainColor = mainBrush is ISolidColorBrush sb ? sb.Color : Color.Parse("#3B82F6");

        var stroke = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var sg = stroke.Open())
        using (var fg = fill.Open())
        {
            double x0 = X(_samples[0].Generation), y0 = Y(Val(_samples[0]));
            sg.BeginFigure(new Point(x0, y0), isFilled: false);
            fg.BeginFigure(new Point(x0, baseY), isFilled: true);
            fg.LineTo(new Point(x0, y0));
            for (int i = 1; i < _samples.Count; i++)
            {
                double x = X(_samples[i].Generation), y = Y(Val(_samples[i]));
                sg.LineTo(new Point(x, y));
                fg.LineTo(new Point(x, y));
            }
            fg.LineTo(new Point(X(_samples[^1].Generation), baseY));
            sg.EndFigure(isClosed: false);
            fg.EndFigure(isClosed: true);
        }

        var areaBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(64, mainColor.R, mainColor.G, mainColor.B), 0),
                new GradientStop(Color.FromArgb(4, mainColor.R, mainColor.G, mainColor.B), 1),
            ],
        };
        context.DrawGeometry(areaBrush, null, fill);
        context.DrawGeometry(null, new Pen(mainBrush, 2, lineJoin: PenLineJoin.Round), stroke);
    }
}

/// <summary>
/// Interactive Multi-Objective Optical Lens Designer powered by <see cref="Nsga2{TGenome}"/>:
/// evolves freeform Crown &amp; Flint glass lenses trading off chromatic focal sharpness against glass mass.
/// </summary>
public sealed class OpticsPage : RunPage
{
    private readonly OpticsBenchCanvas _bench = new();
    private readonly ParetoFrontCanvas _pareto = new();
    private readonly OpticsMetricChart _hvChart = new(hypervolumeMode: true) { Height = 74 };
    private readonly OpticsMetricChart _blurChart = new(hypervolumeMode: false) { Height = 74 };

    private readonly TextBlock _gen = Value(), _paretoCount = Value(), _hv = Value(highlight: true), _bestBlur = Value();
    private readonly TextBlock _lightest = Value(), _feasible = Value(), _genTime = Value(), _elapsed = Value();

    private readonly ComboBox _preset;
    private readonly NumericUpDown _controlPoints, _beamDensity, _population, _mutationRate, _crossoverRate;
    private readonly Button _sweepButton;

    private readonly DispatcherTimer _sweepTimer;
    private bool _sweeping;
    private double _sweepPhase;
    private int _selectedIndex;
    private bool _pinned;
    private OpticsFrame? _lastFrame;
    private ParetoSolution<LensDesign>[]? _warmSeed;
    private int _warmCtrlPoints;
    private bool _warmDoublet;

    public OpticsPage() : base(generationsPerSecond: 60)
    {
        _sweepButton = AddButton("Sweep Pareto", ToggleSweep);
        AddButton("Sharpest", () => SelectPresetIndex(0));
        AddButton("Balanced", () => SelectPresetIndex(_lastFrame != null ? _lastFrame.ParetoCount / 2 : 0));
        AddButton("Reset target", ResetPreset);

        _preset = new ComboBox { ItemsSource = OpticsPreset.All, SelectedIndex = 0 };
        AddParameter("Optical system", _preset);
        _controlPoints = AddNumber("Surface knots", 4, 10, 6, 1);
        _beamDensity = AddNumber("Display rays", 7, 25, 17, 2);

        _population = AddEngineNumber("Population size", 24, 300, 96, 12);
        _mutationRate = AddEngineNumber("Mutation rate", 0, 1, 0.14, 0.02);
        _crossoverRate = AddEngineNumber("Crossover rate", 0, 1, 0.90, 0.05);

        _preset.SelectionChanged += (_, _) =>
        {
            if (_preset.SelectedItem is OpticsPreset p)
            {
                _bench.LoadPreset(p);
                RestartIfActive();
            }
        };
        _beamDensity.ValueChanged += (_, _) => _bench.BeamDensity = ReadInt(_beamDensity);
        _bench.TargetsEdited += RestartIfActive;

        _pareto.SelectionChanged += (idx, pinned) =>
        {
            if (_sweeping) SetSweeping(false);
            _selectedIndex = idx;
            _pinned = pinned;
            _bench.SetSelectedIndex(idx);
            _pareto.UpdateFrame(_lastFrame, _selectedIndex, _pinned);
        };

        _sweepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        _sweepTimer.Tick += (_, _) => OnSweepTick();

        var stageGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("1.45*,12,1*") };
        var benchCard = Group("Chromatic optical bench (Snell's law)", _bench);
        var paretoCard = Group("NSGA-II Pareto frontier", _pareto);
        Grid.SetColumn(benchCard, 0);
        Grid.SetColumn(paretoCard, 2);
        stageGrid.Children.Add(benchCard);
        stageGrid.Children.Add(paretoCard);

        var kpis = BuildKpiStrip(
            ("Generation", _gen),
            ("Hypervolume 2D", _hv),
            ("Best blur", _bestBlur),
            ("Lightest mass", _lightest),
            ("Pareto front", _paretoCount),
            ("Feasible", _feasible),
            ("Time / gen", _genTime),
            ("Elapsed", _elapsed));

        var logToggle = BuildLogXToggle(logX => { _hvChart.LogX = logX; _blurChart.LogX = logX; });
        var chartGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*") };
        var hvCard = Group("2D Hypervolume", _hvChart, headerRight: logToggle);
        var blurCard = Group("Sharpest focal blur", _blurChart);
        Grid.SetColumn(blurCard, 2);
        chartGrid.Children.Add(hvCard);
        chartGrid.Children.Add(blurCard);

        Build("Optical Lens Designer", stageGrid,
            "Multi-objective NSGA-II evolves refractive Crown & Flint glass surfaces using Snell's law and chromatic dispersion. Scrub the Pareto frontier to morph between ultra-thin lenses and razor-sharp achromatic doublets.",
            kpis, chartGrid);
    }

    private void ToggleSweep() => SetSweeping(!_sweeping);

    private void SetSweeping(bool on)
    {
        _sweeping = on;
        _sweepButton.Content = on ? "Stop sweep" : "Sweep Pareto";
        if (on)
        {
            _pinned = false;
            _sweepTimer.Start();
        }
        else
        {
            _sweepTimer.Stop();
        }
    }

    private void OnSweepTick()
    {
        if (_lastFrame == null || _lastFrame.ParetoCount <= 1) return;
        _sweepPhase += 0.045;
        double frac = 0.5 - 0.5 * Math.Cos(_sweepPhase);
        int idx = Math.Clamp((int)Math.Round(frac * (_lastFrame.ParetoCount - 1)), 0, _lastFrame.ParetoCount - 1);
        if (idx != _selectedIndex)
        {
            _selectedIndex = idx;
            _bench.SetSelectedIndex(idx);
            _pareto.UpdateFrame(_lastFrame, _selectedIndex, false);
        }
    }

    private void SelectPresetIndex(int idx)
    {
        if (_lastFrame == null || _lastFrame.ParetoCount == 0) return;
        SetSweeping(false);
        _selectedIndex = Math.Clamp(idx, 0, _lastFrame.ParetoCount - 1);
        _pinned = true;
        _bench.SetSelectedIndex(_selectedIndex);
        _pareto.UpdateFrame(_lastFrame, _selectedIndex, _pinned);
    }

    private void ResetPreset()
    {
        if (_preset.SelectedItem is OpticsPreset p)
        {
            _bench.LoadPreset(p);
            RestartIfActive();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SetSweeping(false);
        base.OnDetachedFromVisualTree(e);
    }

    protected override Action<RunContext> Prepare(bool warm)
    {
        var preset = _preset.SelectedItem as OpticsPreset ?? OpticsPreset.All[0];
        // If user dragged a single-focus target off-axis, switch to asymmetric knots so the lens can tilt cleanly
        bool offAxis = preset.Mode == OpticsMode.SingleFocus && MathF.Abs(_bench.TargetA.Y - 0.50f) > 0.025f;
        bool symmetric = preset.Symmetric && !offAxis;
        int knots = ReadInt(_controlPoints);
        int effectiveKnots = symmetric ? knots : Math.Clamp(knots + 2, 5, 11);

        var problem = new OpticsProblem(preset.Mode, preset.IsDoublet, symmetric, _bench.TargetA, _bench.TargetB, effectiveKnots);
        var options = new Nsga2Options
        {
            PopulationSize = ReadInt(_population),
            MutationRate = Rate.Fixed((float)Read(_mutationRate)),
            CrossoverRate = (float)Read(_crossoverRate),
            MaxDegreeOfParallelism = EngineThreads,
        };

        _hvChart.Clear();
        _blurChart.Clear();
        if (!warm)
        {
            _warmSeed = null;
            _lastFrame = null;
            _selectedIndex = 0;
            _pinned = false;
            _bench.ClearFrame();
            _pareto.UpdateFrame(null, 0, false);
        }

        var seed = warm && _warmCtrlPoints == effectiveKnots && _warmDoublet == preset.IsDoublet ? _warmSeed : null;
        return run => Work(run, problem, options, seed);
    }

    private void Work(RunContext run, OpticsProblem problem, Nsga2Options options, ParetoSolution<LensDesign>[]? warmSeed)
    {
        var nsga = new Nsga2<LensDesign>(problem, options);
        if (warmSeed != null)
        {
            int count = Math.Min(warmSeed.Length, nsga.PopulationSize / 2);
            for (int i = 0; i < count; i++)
                nsga.Inject(warmSeed[i].Genome);
        }

        var elapsed = nsga.Elapsed;
        double genMs = 0;

        void Publish()
        {
            int pop = nsga.PopulationSize;
            int paretoCount = nsga.ParetoFrontCount;
            var cands = new OpticsCandidate[pop];
            int feasCount = 0;
            double bestBlur = double.PositiveInfinity;
            double lightestMass = double.PositiveInfinity;

            for (int i = 0; i < pop; i++)
            {
                double blur = nsga.GetObjective(i, 0);
                double mass = nsga.GetObjective(i, 1);
                double viol = nsga.GetViolation(i);
                int rank = nsga.GetRank(i);
                if (viol == 0)
                {
                    feasCount++;
                    if (blur < bestBlur) bestBlur = blur;
                    if (mass < lightestMass) lightestMass = mass;
                }

                // Only copy gene spans for Rank-0 Pareto front individuals (instant interactive scrubbing)
                if (i < paretoCount)
                {
                    var g = nsga[i];
                    cands[i] = new OpticsCandidate(blur, mass, viol, rank,
                        g.Front0.ToArray(), g.Thick0.ToArray(), g.AirGap,
                        problem.IsDoublet ? g.Front1Offset.ToArray() : null,
                        problem.IsDoublet ? g.Thick1.ToArray() : null);
                }
                else
                {
                    cands[i] = new OpticsCandidate(blur, mass, viol, rank, null, null, 0, null, null);
                }
            }

            double hv = nsga.Hypervolume2D(OpticsProblem.RefBlur, OpticsProblem.RefMass);
            var frame = new OpticsFrame(
                nsga.Generation, pop, paretoCount, feasCount, hv,
                bestBlur, lightestMass, genMs, nsga.Elapsed, problem, cands);

            var frontSnap = nsga.SnapshotParetoFront();
            var sample = new HvSample(nsga.Generation, hv, double.IsFinite(bestBlur) ? bestBlur : OpticsProblem.RefBlur);

            run.Post(() =>
            {
                _warmSeed = frontSnap;
                _warmCtrlPoints = problem.ControlPoints;
                _warmDoublet = problem.IsDoublet;
                _lastFrame = frame;
                if (_selectedIndex >= frame.ParetoCount) _selectedIndex = Math.Max(0, frame.ParetoCount - 1);
                _bench.UpdateFrame(frame, _selectedIndex);
                _pareto.UpdateFrame(frame, _selectedIndex, _pinned);
                _hvChart.Add(sample);
                _blurChart.Add(sample);
                ShowStats(frame);
            });
        }

        nsga.GenerationCompleted += engine =>
        {
            genMs = (engine.Elapsed - elapsed).TotalMilliseconds;
            elapsed = engine.Elapsed;
            run.AfterGeneration(Publish);
        };

        Publish();
        run.WaitWhilePaused();
        nsga.Run(int.MaxValue, run.Token);
    }

    private void ShowStats(OpticsFrame f)
    {
        _gen.Text = f.Generation.ToString("N0", CultureInfo.InvariantCulture);
        _paretoCount.Text = FormattableString.Invariant($"{f.ParetoCount} / {f.PopulationSize}");
        _hv.Text = f.Hypervolume.ToString("0.000", CultureInfo.InvariantCulture);

        bool hasFeas = double.IsFinite(f.BestBlur);
        string unit = f.Problem.Mode == OpticsMode.Collimator ? " rad" : " mm";
        double blurDisp = f.Problem.Mode == OpticsMode.Collimator ? f.BestBlur : f.BestBlur * 100.0;
        _bestBlur.Text = hasFeas ? FormattableString.Invariant($"{blurDisp:0.00}{unit}") : "–";
        _bestBlur[!TextBlock.ForegroundProperty] = Ui.Dynamic(hasFeas ? Ui.Success : Ui.Warning);
        _lightest.Text = double.IsFinite(f.LightestMass) ? f.LightestMass.ToString("0.00", CultureInfo.InvariantCulture) : "–";
        _feasible.Text = FormattableString.Invariant($"{100.0 * f.FeasibleCount / f.PopulationSize:0.0}%");
        if (f.GenMs > 0) _genTime.Text = f.GenMs.ToString("0.00", CultureInfo.InvariantCulture) + " ms";
        _elapsed.Text = f.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
    }

    private static TextBlock Value(bool highlight = false)
    {
        var tb = new TextBlock
        {
            Text = "–",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            FontFamily = Ui.MonoFont,
        };
        if (highlight) tb[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.Accent);
        return tb;
    }

    private static Border BuildKpiStrip(params (string Label, TextBlock Value)[] items)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*,12,*,12,*"),
            RowDefinitions = new RowDefinitions("Auto,8,Auto"),
        };
        for (int i = 0; i < items.Length; i++)
        {
            var label = new TextBlock
            {
                Text = items[i].Label.ToUpperInvariant(),
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                LetterSpacing = 0.5,
            };
            label[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
            var cell = new StackPanel { Spacing = 2, Children = { label, items[i].Value } };
            Grid.SetRow(cell, i / 4 * 2);
            Grid.SetColumn(cell, i % 4 * 2);
            grid.Children.Add(cell);
        }
        return Ui.Card(grid, padding: new Thickness(14, 10));
    }

    private static Border BuildLogXToggle(Action<bool> onLogX)
    {
        bool logX = false;
        var btn = new Button { Classes = { "seg" }, Content = "Log X" };
        btn.Click += (_, _) => { logX = !logX; btn.Classes.Set("active", logX); onLogX(logX); };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2),
            Child = btn,
        };
        pill[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgWell);
        pill[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);
        return pill;
    }
}
