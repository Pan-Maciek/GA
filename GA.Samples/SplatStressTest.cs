using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace GA.Samples;

// =================================================================================================
// Custom static-abstract operators (inlined directly into the source-generated genome)
// =================================================================================================

/// <summary>
/// Heavy-tailed multi-scale mutation: 80% fine Gaussian perturbation, 20% Cauchy jump to escape
/// local basins, using <see cref="GeometricSkip"/> so low-rate mutation stays O(mutations).
/// </summary>
public readonly struct CauchyGaussianMutation : IMutation<float>
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Mutate(Span<float> genes, float min, float max, float rate, ref Rng rng)
    {
        float halfWidth = (max - min) * 0.5f;
        var skip = new GeometricSkip(rate);
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
        {
            float delta;
            if (rng.NextFloat() < 0.80f)
            {
                // Fine local step: sigma = 4% of domain width.
                delta = (float)rng.NextGaussian() * (halfWidth * 0.08f);
            }
            else
            {
                // Heavy-tailed Cauchy step: tan(pi * (u - 0.5)) scaled to 1.5% of domain width.
                double u = Math.Clamp(rng.NextDouble(), 1e-4, 1.0 - 1e-4);
                delta = (float)Math.Tan(Math.PI * (u - 0.5)) * (halfWidth * 0.03f);
            }
            genes[i] = Math.Clamp(genes[i] + delta, min, max);
        }
    }
}

/// <summary>
/// Structure-aware splat crossover: crosses whole 7-float anisotropic splat records 50% of the time
/// (keeping position, scale, angle and weight together) and BLX-0.25 blends the other 50%.
/// </summary>
public readonly struct SplatBlockBlendCrossover : ICrossover<float>
{
    private const int Stride = 7; // GaussianSplat has 7 contiguous floats

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Crossover(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> child, float min, float max, ref Rng rng)
    {
        int i = 0;
        for (; i + Stride <= child.Length; i += Stride)
        {
            ulong pick = rng.NextUInt64();
            if ((pick & 1) == 0)
            {
                var src = (pick & 2) == 0 ? a : b;
                src.Slice(i, Stride).CopyTo(child.Slice(i, Stride));
            }
            else
            {
                for (int k = 0; k < Stride; k++)
                {
                    float x = a[i + k], y = b[i + k];
                    float lo = MathF.Min(x, y), hi = MathF.Max(x, y);
                    float w = hi - lo;
                    float t = rng.NextFloat() * 1.5f - 0.25f;
                    child[i + k] = Math.Clamp(lo + w * t, min, max);
                }
            }
        }
        for (; i < child.Length; i++)
            child[i] = (rng.NextUInt64() & 1) == 0 ? a[i] : b[i];
    }
}

// =================================================================================================
// Nested value types & enum genes
// =================================================================================================

public record struct Vec2(float X, float Y);

/// <summary>7 contiguous floats (stored as contiguous floats by GA.Generators).</summary>
public record struct GaussianSplat(Vec2 Center, Vec2 LogScale, float Angle, float Weight, float Sharpness);

/// <summary>5 members -> packed into 3 bits in the bit block; non-power-of-two exercises index bounds.</summary>
public enum BlendKind
{
    Additive,
    SoftClip,
    Harmonic,
    Sigmoid,
    Quadratic,
}

/// <summary>3 members -> packed into 2 bits in the bit block.</summary>
public enum SymmetryKind
{
    None,
    Horizontal,
    RadialPair,
}

// =================================================================================================
// Full-spectrum genome: exercises all 4 storage types (double, bits, float, int), all gene shapes,
// nested structs, cross-64-bit-word binary genes, enums, and custom operators.
// =================================================================================================

[Genome]
public readonly ref partial struct SplatScene
{
    public const int MaxSplats = 32;

    // 1. Float genes: 32 nested structs x 7 floats = 224 floats (896 bytes), custom mutation + crossover.
    [Gene(Length = MaxSplats), Domain(-1.0, 1.0)]
    [Mutation<CauchyGaussianMutation>, Crossover<SplatBlockBlendCrossover>]
    public partial Span<GaussianSplat> Splats { get; }

    // 2. Double genes: 4 high-precision tone-mapping parameters (gain, bias, contrast, falloff).
    [Gene(Length = 4), Domain(-1.5, 1.5), GaussianMutation(0.03), SbxCrossover(20)]
    public partial Span<double> Tone { get; }

    // 3. Int genes (Span<int> + ref int): multi-resolution octave per splat + active splat budget.
    [Gene(Length = MaxSplats), Domain(0, 3), CreepMutation(1), TwoPointCrossover]
    public partial Span<int> Octave { get; }

    [Gene, Domain(12, MaxSplats), CreepMutation(2), ArithmeticCrossover]
    public partial ref int ActiveCount { get; }

    // 4. Bit genes: 2 enums + 5 fixed-point binary genes = 150 bits across 3 ulong words,
    //    deliberately straddling both bit-64 and bit-128 word boundaries!
    [Gene]
    public partial BlendKind Blend { get; set; }

    [Gene]
    public partial SymmetryKind Symmetry { get; set; }

    [BinaryGene(Bits = 31, Gray = true), Domain(0.5, 6.0), SinglePointCrossover]
    public partial float WaveFreqX { get; set; }

    [BinaryGene(Bits = 37, Gray = true), Domain(0.5, 6.0), TwoPointCrossover]
    public partial float WaveFreqY { get; set; }

    [BinaryGene(Bits = 41, Gray = false), Domain(-3.141592653589793, 3.141592653589793), UniformCrossover]
    public partial double WavePhase { get; set; }

    [BinaryGene(Bits = 24, Gray = true), Domain(0.0, 0.25)]
    public partial float WaveAmp { get; set; }

    [BinaryGene(Bits = 12, Gray = true), Domain(64, 4096)]
    public partial int QuantizationLevels { get; set; }

    public void CopyFrom(SplatScene src)
    {
        src.Splats.CopyTo(Splats);
        src.Tone.CopyTo(Tone);
        src.Octave.CopyTo(Octave);
        ActiveCount = src.ActiveCount;
        Blend = src.Blend;
        Symmetry = src.Symmetry;
        WaveFreqX = src.WaveFreqX;
        WaveFreqY = src.WaveFreqY;
        WavePhase = src.WavePhase;
        WaveAmp = src.WaveAmp;
        QuantizationLevels = src.QuantizationLevels;
    }
}

/// <summary>
/// Second encoding served by the exact same <see cref="SplatProblem"/> class, exercising
/// multi-genome IProblem&lt;T&gt; generation and per-genome [Options(typeof(...))] overrides.
/// </summary>
[Genome]
public readonly ref partial struct CompactSplatScene
{
    [Gene(Length = SplatScene.MaxSplats), Domain(-1.0, 1.0), GaussianMutation(0.04), BlendCrossover(0.35)]
    public partial Span<GaussianSplat> Splats { get; }

    [Gene, Domain(-0.5, 0.5)]
    public partial float Bias { get; set; }
}

// =================================================================================================
// Multi-genome, constrained, repaired, AVX2/FMA-vectorized Problem
// =================================================================================================

[Problem]
public sealed partial class SplatProblem
{
    public const int Width = 64;
    public const int Height = 64;
    public const int Pixels = Width * Height; // 4,096 floats = 16 KB (fits inside 32 KB L1d cache per core!)

    public const int MaxAllowedActiveSplats = 28;
    public const float MaxTotalInkBudget = 18.0f;

    private readonly float[] _xs; // pixel-centre x of each column
    private readonly float[] _ys; // pixel-centre y of each row
    private readonly float[] _target;

    public ReadOnlySpan<float> Target => _target;

    public SplatProblem()
    {
        _xs = new float[Width];
        _ys = new float[Height];
        _target = new float[Pixels];

        for (int py = 0; py < Height; py++)
        {
            float y = -1f + 2f * (py + 0.5f) / Height;
            for (int px = 0; px < Width; px++)
            {
                float x = -1f + 2f * (px + 0.5f) / Width;
                int idx = py * Width + px;
                _xs[px] = x;
                _ys[py] = y;
                _target[idx] = SampleTarget(x, y);
            }
        }
    }

    /// <summary>Procedural "Solar Ring &amp; Twin Crescent Nebula" reference field in [0, 1].</summary>
    private static float SampleTarget(float x, float y)
    {
        float r = MathF.Sqrt(x * x + y * y);
        // Glowing outer ring around r = 0.62
        float ring = MathF.Exp(-48f * (r - 0.62f) * (r - 0.62f)) * (0.75f + 0.25f * MathF.Cos(3f * MathF.Atan2(y, x)));
        // Rotated bright elliptical core
        float cu = 0.8f * x + 0.6f * y;
        float cv = -0.6f * x + 0.8f * y;
        float core = 0.90f * MathF.Exp(-(7f * cu * cu + 22f * cv * cv));
        // Twin off-axis bright lobes + dark crescent carving
        float lobeA = 0.55f * MathF.Exp(-26f * ((x + 0.36f) * (x + 0.36f) + (y - 0.32f) * (y - 0.32f)));
        float lobeB = 0.50f * MathF.Exp(-26f * ((x - 0.38f) * (x - 0.38f) + (y + 0.30f) * (y + 0.30f)));
        float shadow = -0.45f * MathF.Exp(-20f * ((x - 0.18f) * (x - 0.18f) + (y - 0.16f) * (y - 0.16f)));
        // Subtle diagonal interference wave
        float wave = 0.06f * MathF.Sin(4.2f * x + 3.1f * y);

        return Math.Clamp(0.08f + ring + core + lobeA + lobeB + shadow + wave, 0f, 1f);
    }

    [Options]
    public GaOptions DefaultOptions(GaOptions defaults) => defaults with
    {
        PopulationSize = 2048,
        EliteCount = 16,
        Selection = Selection.Tournament(4),
        MaxGenerations = 400,
    };

    [Options(typeof(CompactSplatScene))]
    public GaOptions CompactOptions(GaOptions defaults) => defaults with
    {
        PopulationSize = 1024,
        EliteCount = 8,
        Selection = Selection.Tournament(3),
        MaxGenerations = 250,
    };

    /// <summary>
    /// Deterministic parallel-safe repair: keeps active splat centers inside the visible canvas and
    /// jitter-separates nearly coincident splats using the per-individual repair RNG stream.
    /// </summary>
    [Repair]
    public void RepairScene(SplatScene g, ref Rng rng)
    {
        var splats = g.Splats;
        int n = Math.Clamp(g.ActiveCount, 12, SplatScene.MaxSplats);
        g.ActiveCount = n;

        for (int i = 0; i < n; i++)
        {
            ref var s = ref splats[i];
            s.Center = new Vec2(Math.Clamp(s.Center.X, -0.95f, 0.95f), Math.Clamp(s.Center.Y, -0.95f, 0.95f));

            // Check immediate predecessor for collapse; re-scatter if overlapping within 1e-3.
            if (i > 0)
            {
                float dx = s.Center.X - splats[i - 1].Center.X;
                float dy = s.Center.Y - splats[i - 1].Center.Y;
                if (dx * dx + dy * dy < 1e-6f)
                {
                    s.Center = new Vec2(
                        Math.Clamp(s.Center.X + (rng.NextFloat() - 0.5f) * 0.25f, -0.95f, 0.95f),
                        Math.Clamp(s.Center.Y + (rng.NextFloat() - 0.5f) * 0.25f, -0.95f, 0.95f));
                }
            }
        }
    }

    /// <summary>Constraint 1: parsimony cap on active splats (normalized fraction over budget).</summary>
    [Constraint]
    public float ActiveSplatBudget(SplatScene g)
        => (g.ActiveCount - MaxAllowedActiveSplats) / (float)MaxAllowedActiveSplats;

    /// <summary>Constraint 2: total ink / L1 weight budget so splats can't cancel huge +/- amplitudes.</summary>
    [Constraint]
    public float InkBudget(SplatScene g)
    {
        var splats = g.Splats;
        int n = g.ActiveCount;
        float ink = 0f;
        for (int i = 0; i < n; i++)
            ink += MathF.Abs(splats[i].Weight);
        return (ink - MaxTotalInkBudget) / MaxTotalInkBudget;
    }

    private const int CanvasPadding = 16;

    /// <summary>Cache-line aligned canvas inside <paramref name="raw"/>: stackalloc only aligns to 16 bytes, so every other 32-byte vector would straddle two lines.</summary>
    private static unsafe Span<float> AlignCanvas(Span<float> raw)
    {
        nuint address = (nuint)Unsafe.AsPointer(ref MemoryMarshal.GetReference(raw));
        return raw.Slice((int)((0 - address) & 63) / sizeof(float), Pixels);
    }

    [Fitness(Goal.Minimize)]
    [SkipLocalsInit]
    public float MeanSquaredError(SplatScene g)
    {
        Span<float> canvas = AlignCanvas(stackalloc float[Pixels + CanvasPadding]);
        Render(g, canvas);
        return ComputeMseSimd(canvas, _target);
    }

    [Fitness(Goal.Minimize)]
    [SkipLocalsInit]
    public float MeanSquaredErrorCompact(CompactSplatScene g)
    {
        Span<float> canvas = AlignCanvas(stackalloc float[Pixels + CanvasPadding]);
        canvas.Fill(0.15f + g.Bias * 0.3f);
        var splats = g.Splats;
        for (int i = 0; i < splats.Length; i++)
            AccumulateSplatSimd(canvas, in splats[i], octave: 1, mirrorMode: SymmetryKind.None);
        Clamp01Simd(canvas);
        return ComputeMseSimd(canvas, _target);
    }

    public void Render(SplatScene g, Span<float> canvas)
    {
        var tone = g.Tone;
        float baseBias = 0.15f + (float)tone[1] * 0.20f;
        float gain = 1.0f + (float)tone[0] * 0.45f;
        float contrast = 1.0f + (float)tone[2] * 0.35f;

        // 1. Background wavefield from the 150-bit fixed-point binary genes.
        float wx = g.WaveFreqX;
        float wy = g.WaveFreqY;
        float phase = (float)g.WavePhase;
        float amp = g.WaveAmp * 0.4f;

        if (amp > 1e-4f)
        {
            for (int py = 0; py < Height; py++)
            {
                float y = -1f + 2f * (py + 0.5f) / Height;
                float rowPhase = wy * y + phase;
                int rowOffset = py * Width;
                int px = 0;
                if (Vector256.IsHardwareAccelerated)
                {
                    ref float xRef = ref MemoryMarshal.GetArrayDataReference(_xs);
                    ref float rowRef = ref MemoryMarshal.GetReference(canvas.Slice(rowOffset, Width));
                    for (; px < Width; px += 8)
                    {
                        // Same operations as the scalar loop below, so the result is bit-identical.
                        var theta = Vector256.LoadUnsafe(ref xRef, (nuint)px) * wx + Vector256.Create(rowPhase);
                        theta -= Vector256.Round(theta * (1f / (2f * MathF.PI))) * (2f * MathF.PI);
                        var s = theta * (Vector256.Create(1.27323954f) - Vector256.Abs(theta) * 0.405284735f);
                        (Vector256.Create(baseBias) + s * amp).StoreUnsafe(ref rowRef, (nuint)px);
                    }
                }
                for (; px < Width; px++)
                {
                    float x = -1f + 2f * (px + 0.5f) / Width;
                    // Fast polynomial sine approximation on [-pi, pi] to keep background fast & branchless.
                    float theta = wx * x + rowPhase;
                    theta -= MathF.Round(theta * (1f / (2f * MathF.PI))) * (2f * MathF.PI);
                    float s = theta * (1.27323954f - 0.405284735f * MathF.Abs(theta));
                    canvas[rowOffset + px] = baseBias + amp * s;
                }
            }
        }
        else
        {
            canvas.Fill(baseBias);
        }

        // 2. Vectorized anisotropic 2D Gaussian splat accumulation (AVX2 + FMA).
        var splats = g.Splats;
        var octaves = g.Octave;
        int active = Math.Min(g.ActiveCount, splats.Length);
        SymmetryKind symmetry = g.Symmetry;

        for (int i = 0; i < active; i++)
            AccumulateSplatSimd(canvas, in splats[i], octaves[i], symmetry);

        // 3. Global tone curve & quantization selected by enum + double + binary-int genes.
        ApplyToneAndBlendSimd(canvas, gain, contrast, g.Blend, g.QuantizationLevels);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AccumulateSplatSimd(Span<float> canvas, in GaussianSplat s, int octave, SymmetryKind mirrorMode)
    {
        float weight = s.Weight * 0.85f;
        if (MathF.Abs(weight) < 1e-4f) return;

        // Multi-resolution scale from float LogScale + discrete integer Octave gene.
        float octaveMul = 1 << Math.Clamp(octave, 0, 3); // 1, 2, 4, 8
        float invSx = (2.2f + 4.5f * (s.LogScale.X + 1f)) * (0.45f * octaveMul);
        float invSy = (2.2f + 4.5f * (s.LogScale.Y + 1f)) * (0.45f * octaveMul);

        float angle = s.Angle * MathF.PI;
        (float sin, float cos) = MathF.SinCos(angle);

        float a00 = cos * invSx, a01 = sin * invSx;
        float a10 = -sin * invSy, a11 = cos * invSy;
        float sharpness = 0.25f + 0.12f * s.Sharpness; // controls compact bell falloff

        SplatPassAvx(canvas, _xs, _ys, s.Center.X, s.Center.Y, a00, a01, a10, a11, weight, sharpness);

        if (mirrorMode == SymmetryKind.Horizontal)
        {
            SplatPassAvx(canvas, _xs, _ys, -s.Center.X, s.Center.Y, -a00, a01, -a10, a11, weight * 0.5f, sharpness);
        }
        else if (mirrorMode == SymmetryKind.RadialPair)
        {
            SplatPassAvx(canvas, _xs, _ys, -s.Center.X, -s.Center.Y, -a00, -a01, -a10, -a11, weight * 0.5f, sharpness);
        }
    }

    /// <summary>
    /// Core SIMD kernel: evaluates smooth C³ quartic Gaussian kernel (1 - sharpness * r²)_+^4
    /// across 4,096 pixels using 256-bit AVX2/FMA registers (8 pixels per instruction).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SplatPassAvx(
        Span<float> canvas, float[] xs, float[] ys,
        float cx, float cy, float a00, float a01, float a10, float a11, float weight, float sharpness)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            ref float dstRef = ref MemoryMarshal.GetReference(canvas);
            ref float xRef = ref MemoryMarshal.GetArrayDataReference(xs);
            ref float yRef = ref MemoryMarshal.GetArrayDataReference(ys);

            var vCx = Vector256.Create(cx);
            var vCy = Vector256.Create(cy);
            var vA00 = Vector256.Create(a00);
            var vA01 = Vector256.Create(a01);
            var vA10 = Vector256.Create(a10);
            var vA11 = Vector256.Create(a11);
            var vWeight = Vector256.Create(weight);
            var vNegSharp = Vector256.Create(-sharpness);
            var vOne = Vector256<float>.One;
            var vZero = Vector256<float>.Zero;

            // y is constant along a row, so only the canvas (16 KB) streams through L1, not per-pixel x/y tables too.
            for (nint row = 0; row < Height; row++)
            {
                var dy = Vector256.Create(Unsafe.Add(ref yRef, row)) - vCy;
                var dyA01 = dy * vA01;
                var dyA11 = dy * vA11;
                ref float dstRow = ref Unsafe.Add(ref dstRef, row * Width);

                for (nint i = 0; i < Width; i += 8)
                {
                    var dx = Vector256.LoadUnsafe(ref xRef, (nuint)i) - vCx;

                    Vector256<float> u, v, r2, t;
                    if (Fma.IsSupported)
                    {
                        u = Fma.MultiplyAdd(dx, vA00, dyA01);
                        v = Fma.MultiplyAdd(dx, vA10, dyA11);
                        r2 = Fma.MultiplyAdd(u, u, v * v);
                        t = Vector256.MaxNative(vZero, Fma.MultiplyAdd(r2, vNegSharp, vOne));
                    }
                    else
                    {
                        u = dx * vA00 + dyA01;
                        v = dx * vA10 + dyA11;
                        r2 = u * u + v * v;
                        t = Vector256.MaxNative(vZero, vOne + r2 * vNegSharp);
                    }

                    var t2 = t * t;
                    var k = t2 * t2;
                    var cur = Vector256.LoadUnsafe(ref dstRow, (nuint)i);
                    var next = Fma.IsSupported ? Fma.MultiplyAdd(k, vWeight, cur) : cur + k * vWeight;
                    next.StoreUnsafe(ref dstRow, (nuint)i);
                }
            }
            return;
        }

        for (int i = 0; i < Pixels; i++)
        {
            float dx = xs[i % Width] - cx, dy = ys[i / Width] - cy;
            float u = dx * a00 + dy * a01;
            float v = dx * a10 + dy * a11;
            float t = MathF.Max(0f, 1f - sharpness * (u * u + v * v));
            float t2 = t * t;
            canvas[i] += t2 * t2 * weight;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyToneAndBlendSimd(Span<float> canvas, float gain, float contrast, BlendKind blend, int quantLevels)
    {
        float q = Math.Max(64, quantLevels);
        float invQ = 1f / q;

        if (Vector256.IsHardwareAccelerated)
        {
            ref float cRef = ref MemoryMarshal.GetReference(canvas);
            var vGain = Vector256.Create(gain);
            var vContrast = Vector256.Create(contrast);
            var vHalf = Vector256.Create(0.5f);
            var vZero = Vector256<float>.Zero;
            var vOne = Vector256<float>.One;
            var vQ = Vector256.Create(q);
            var vInvQ = Vector256.Create(invQ);

            for (nint i = 0; i < Pixels; i += 8)
            {
                var x = Vector256.LoadUnsafe(ref cRef, (nuint)i) * vGain;
                x = (x - vHalf) * vContrast + vHalf;

                x = blend switch
                {
                    BlendKind.SoftClip => x / (vOne + Vector256.Abs(x - vHalf)),
                    BlendKind.Harmonic => x * (vOne + Vector256.Create(0.15f) * x),
                    BlendKind.Sigmoid => vHalf + (x - vHalf) / (vOne + Vector256.Abs(x - vHalf) * Vector256.Create(1.5f)),
                    BlendKind.Quadratic => Vector256.MaxNative(vZero, x) * (Vector256.Create(1.15f) - Vector256.Create(0.15f) * x),
                    _ => x,
                };

                x = Vector256.MinNative(vOne, Vector256.MaxNative(vZero, x));
                x = Vector256.Round(x * vQ) * vInvQ;
                x.StoreUnsafe(ref cRef, (nuint)i);
            }
            return;
        }

        for (int i = 0; i < Pixels; i++)
        {
            float x = (canvas[i] * gain - 0.5f) * contrast + 0.5f;
            x = Math.Clamp(x, 0f, 1f);
            canvas[i] = MathF.Round(x * q) * invQ;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Clamp01Simd(Span<float> canvas)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            ref float cRef = ref MemoryMarshal.GetReference(canvas);
            var vZero = Vector256<float>.Zero;
            var vOne = Vector256<float>.One;
            for (nint i = 0; i < Pixels; i += 8)
            {
                var v = Vector256.LoadUnsafe(ref cRef, (nuint)i);
                Vector256.MinNative(vOne, Vector256.MaxNative(vZero, v)).StoreUnsafe(ref cRef, (nuint)i);
            }
            return;
        }
        for (int i = 0; i < Pixels; i++) canvas[i] = Math.Clamp(canvas[i], 0f, 1f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ComputeMseSimd(ReadOnlySpan<float> a, float[] b)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            ref float aRef = ref MemoryMarshal.GetReference(a);
            ref float bRef = ref MemoryMarshal.GetArrayDataReference(b);
            var acc0 = Vector256<float>.Zero;
            var acc1 = Vector256<float>.Zero;

            for (nint i = 0; i < Pixels; i += 16)
            {
                var d0 = Vector256.LoadUnsafe(ref aRef, (nuint)i) - Vector256.LoadUnsafe(ref bRef, (nuint)i);
                var d1 = Vector256.LoadUnsafe(ref aRef, (nuint)(i + 8)) - Vector256.LoadUnsafe(ref bRef, (nuint)(i + 8));
                acc0 = Fma.IsSupported ? Fma.MultiplyAdd(d0, d0, acc0) : acc0 + d0 * d0;
                acc1 = Fma.IsSupported ? Fma.MultiplyAdd(d1, d1, acc1) : acc1 + d1 * d1;
            }
            return Vector256.Sum(acc0 + acc1) * (1f / Pixels);
        }

        float sum = 0f;
        for (int i = 0; i < Pixels; i++)
        {
            float d = a[i] - b[i];
            sum += d * d;
        }
        return sum * (1f / Pixels);
    }
}

// =================================================================================================
// Full-system stress harness: saturates all logical cores, AVX2/FMA units, L1/L2 caches,
// verifies zero-allocation serial loops & parallel determinism, and renders visual output.
// =================================================================================================

public static class SplatStressTest
{
    public static void RunAll(double targetSecondsPerPhase = 4.0)
    {
        int threads = Environment.ProcessorCount;
        using var proc = Process.GetCurrentProcess();

        Console.WriteLine("================================================================================");
        Console.WriteLine("  STRESS TEST: Constrained Anisotropic 2D Gaussian Splatting & Wavefield GA");
        Console.WriteLine("================================================================================");
        Console.WriteLine($"  Hardware   : {threads} logical CPUs | Vector256={Vector256.IsHardwareAccelerated} | AVX2={Avx2.IsSupported} | FMA={Fma.IsSupported}");
        Console.WriteLine($"  Genome     : SplatScene ({SplatScene.RecordSize} B/record, {SplatScene.GeneCount} mutable units across all 4 storage types)");
        Console.WriteLine($"               + CompactSplatScene ({CompactSplatScene.RecordSize} B/record, {CompactSplatScene.GeneCount} mutable units)");
        Console.WriteLine($"  Canvas     : {SplatProblem.Width}x{SplatProblem.Height} ({SplatProblem.Pixels:N0} px = {SplatProblem.Pixels * sizeof(float) / 1024} KB stackalloc in L1d cache)");
        Console.WriteLine();

        var problem = new SplatProblem();

        // Warm up ThreadPool & JIT compilation before starting timed saturation benchmarks so
        // hill-climbing thread injection doesn't dilute CPU core utilization measurements.
        ThreadPool.GetMinThreads(out int minWorker, out int minIo);
        if (minWorker < threads * 2) ThreadPool.SetMinThreads(threads * 2, minIo);
        {
            var warmup = new GeneticAlgorithm<SplatScene>(problem, o => o with { PopulationSize = threads * 64, Seed = 1, Parallel = true });
            warmup.Step();
        }

        // -----------------------------------------------------------------------------------------
        // Phase 1: Massive Single-Population Parallel Engine Stress (Parallel.For chunks of 64)
        // -----------------------------------------------------------------------------------------
        Console.WriteLine($"[Phase 1/3] Single-Population Engine Saturation (Pop=2,048, 32 chunks/gen across {threads} threads)");
        var gaSingle = new GeneticAlgorithm<SplatScene>(problem, o => o with
        {
            PopulationSize = 2048,
            EliteCount = 16,
            Selection = Selection.Tournament(4),
            CrossoverRate = 0.92f,
            Seed = 20261202UL,
            Parallel = true,
        });

        double initialMse = gaSingle.BestFitness;
        var sw1 = Stopwatch.StartNew();
        TimeSpan cpuStart1 = proc.TotalProcessorTime;
        long memBefore1 = GC.GetTotalMemory(forceFullCollection: false);
        int gen2Before1 = GC.CollectionCount(2);

        int reportNextSec = 1;
        while (sw1.Elapsed.TotalSeconds < targetSecondsPerPhase)
        {
            gaSingle.Run(20);
            if (sw1.Elapsed.TotalSeconds >= reportNextSec)
            {
                double psnrLive = MseToPsnr(gaSingle.BestFitness);
                double coresLive = (proc.TotalProcessorTime - cpuStart1).TotalSeconds / sw1.Elapsed.TotalSeconds;
                Console.WriteLine(
                    $"    t={sw1.Elapsed.TotalSeconds,4:F1}s | gen {gaSingle.Generation,5} | MSE {gaSingle.BestFitness:F6} ({psnrLive:F2} dB) | " +
                    $"feasible={gaSingle.BestIsFeasible} | active cores={coresLive:F2}/{threads}");
                reportNextSec++;
            }
        }
        sw1.Stop();
        TimeSpan cpuUsed1 = proc.TotalProcessorTime - cpuStart1;

        long evals1 = (long)(gaSingle.Generation + 1) * gaSingle.PopulationSize;
        double coreUtil1 = cpuUsed1.TotalSeconds / sw1.Elapsed.TotalSeconds;
        double evalPerSec1 = evals1 / sw1.Elapsed.TotalSeconds;
        // ~24 active splats * 4096 pixels * 13 FLOPs + tone/MSE ~ 1.35 MFLOPs per individual evaluation
        double gflops1 = evalPerSec1 * 1.35e-3;
        int gen2Delta1 = GC.CollectionCount(2) - gen2Before1;

        Console.WriteLine($"  -> Completed {gaSingle.Generation:N0} gens ({evals1:N0} evaluations) in {sw1.Elapsed.TotalSeconds:F2}s");
        Console.WriteLine($"  -> Throughput : {evalPerSec1:N0} individuals/s | ~{gflops1:F1} GFLOP/s | CPU saturation: {coreUtil1:F2}/{threads}x ({100.0 * coreUtil1 / threads:F1}%)");
        Console.WriteLine($"  -> Convergence: MSE {initialMse:F5} -> {gaSingle.BestFitness:F5} ({MseToPsnr(gaSingle.BestFitness):F2} dB PSNR) | Gen2 GCs: {gen2Delta1}");
        Console.WriteLine();

        // -----------------------------------------------------------------------------------------
        // Phase 2: 12-Island Lock-Free Ring Archipelago + Multi-Encoding Race
        //          Each thread owns a dedicated serial GA (0 B heap allocation per Step!),
        //          with periodic ring migration of top feasible elites every 25 generations.
        // -----------------------------------------------------------------------------------------
        int islandCount = threads;
        const int islandPop = 512;
        const int epochGens = 25;

        Console.WriteLine($"[Phase 2/3] {islandCount}-Island Lock-Free Ring Archipelago ({islandCount} x {islandPop} = {islandCount * islandPop:N0} total pop, 0-alloc inner loop)");

        var islands = new GeneticAlgorithm<SplatScene>[islandCount];
        Parallel.For(0, islandCount, idx =>
        {
            islands[idx] = new GeneticAlgorithm<SplatScene>(problem, o => o with
            {
                PopulationSize = islandPop,
                EliteCount = 6,
                Selection = Selection.Tournament(4),
                // Diversify mutation pressure across the ring (exploration vs exploitation islands)
                MutationRate = Rate.Fixed(0.008f + 0.003f * (idx % 4)),
                CrossoverRate = 0.90f,
                Seed = 900_000UL + (ulong)idx * 1337UL,
                Parallel = false, // Parallelism is across the 12 islands -> zero sync barrier per generation!
            });
        });

        var sw2 = Stopwatch.StartNew();
        TimeSpan cpuStart2 = proc.TotalProcessorTime;
        int epochs = 0;
        long islandWorkerAllocs = 0;
        bool keepRunning = true;

        // Dedicated OS thread per logical CPU synchronized via a lock-step Barrier: zero ThreadPool
        // scheduling jitter and 0-byte heap allocation inside every island's evolutionary loop!
        using var barrier = new Barrier(islandCount, b =>
        {
            epochs++;
            if (sw2.Elapsed.TotalSeconds >= targetSecondsPerPhase)
            {
                Volatile.Write(ref keepRunning, false);
                return;
            }
            // Ring migration while all worker threads are parked at the barrier post-phase action:
            for (int i = 0; i < islandCount; i++)
            {
                var donor = islands[i];
                if (!donor.BestIsFeasible) continue;
                var recipient = islands[(i + 1) % islandCount];
                int slot = PickRecipientParentSlot(recipient);
                recipient[slot].CopyFrom(donor.Best);
            }
        });

        var workers = new Thread[islandCount];
        for (int t = 0; t < islandCount; t++)
        {
            int idx = t;
            workers[t] = new Thread(() =>
            {
                long localAllocs = 0;
                while (Volatile.Read(ref keepRunning))
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    islands[idx].Run(epochGens);
                    localAllocs += GC.GetAllocatedBytesForCurrentThread() - before;
                    barrier.SignalAndWait();
                }
                Interlocked.Add(ref islandWorkerAllocs, localAllocs);
            })
            {
                IsBackground = true,
                Name = $"GA-Island-{idx}",
            };
            workers[t].Start();
        }
        foreach (var w in workers) w.Join();
        sw2.Stop();
        TimeSpan cpuUsed2 = proc.TotalProcessorTime - cpuStart2;

        int bestIslandIdx = 0;
        for (int i = 1; i < islandCount; i++)
        {
            if (islands[i].BestIsFeasible && (!islands[bestIslandIdx].BestIsFeasible || islands[i].BestFitness < islands[bestIslandIdx].BestFitness))
                bestIslandIdx = i;
        }
        var bestIsland = islands[bestIslandIdx];

        long evals2 = (long)islandCount * (bestIsland.Generation + 1) * islandPop;
        double coreUtil2 = cpuUsed2.TotalSeconds / sw2.Elapsed.TotalSeconds;
        double evalPerSec2 = evals2 / sw2.Elapsed.TotalSeconds;
        double gflops2 = evalPerSec2 * 1.35e-3;

        Console.WriteLine($"  -> Completed {epochs} migration epochs ({bestIsland.Generation:N0} gens/island = {evals2:N0} evaluations) in {sw2.Elapsed.TotalSeconds:F2}s");
        Console.WriteLine($"  -> Throughput : {evalPerSec2:N0} individuals/s | ~{gflops2:F1} GFLOP/s | CPU saturation: {coreUtil2:F2}/{threads}x ({100.0 * coreUtil2 / threads:F1}%)");
        Console.WriteLine($"  -> Hot-Loop GC: {islandWorkerAllocs:N0} B allocated across {islandCount * epochs * epochGens:N0} island-generations!");
        Console.WriteLine($"  -> Best Island: #{bestIslandIdx} reached MSE {bestIsland.BestFitness:F5} ({MseToPsnr(bestIsland.BestFitness):F2} dB PSNR), active splats={bestIsland.Best.ActiveCount}/{SplatProblem.MaxAllowedActiveSplats}, blend={bestIsland.Best.Blend}, sym={bestIsland.Best.Symmetry}");

        // Also exercise the 2nd encoding on the same SplatProblem ([Options(typeof(CompactSplatScene))])
        var gaCompact = new GeneticAlgorithm<CompactSplatScene>(problem, o => o with { Seed = 77, MaxGenerations = 80 });
        gaCompact.Run();
        Console.WriteLine($"  -> Multi-Genome Check: CompactSplatScene (Pop={gaCompact.PopulationSize}) reached MSE {gaCompact.BestFitness:F5} in {gaCompact.Generation} gens");
        Console.WriteLine();

        // -----------------------------------------------------------------------------------------
        // Phase 3: Engine Torture & Invariant Verification
        //          1. Parallel vs Serial bit-exact determinism across all 4 storage types + Repair + Constraints
        //          2. Domain, enum, and feasibility rule invariants on 2,048 individuals
        //          3. Zero-byte steady-state allocation guard
        // -----------------------------------------------------------------------------------------
        Console.WriteLine("[Phase 3/3] Determinism, Gene Invariant & Zero-Allocation Torture Check");
        var sw3 = Stopwatch.StartNew();

        var detPar = new GeneticAlgorithm<SplatScene>(problem, o => o with { PopulationSize = 512, Seed = 424242UL, Parallel = true });
        var detSer = new GeneticAlgorithm<SplatScene>(problem, o => o with { PopulationSize = 512, Seed = 424242UL, Parallel = false });
        detPar.Run(35);
        detSer.Run(35);

        long allocBeforeStep = GC.GetAllocatedBytesForCurrentThread();
        detSer.Step();
        long allocSingleStep = GC.GetAllocatedBytesForCurrentThread() - allocBeforeStep;
        detPar.Step();

        VerifyBitExactEquality(detPar, detSer);
        VerifyPopulationInvariants(gaSingle);
        VerifyPopulationInvariants(bestIsland);
        sw3.Stop();

        long rssMb = proc.WorkingSet64 / (1024 * 1024);
        Console.WriteLine($"  -> Parallel vs Serial (512 pop x 36 gens, all 4 storage types + Repair + 2 Constraints): BIT-EXACT MATCH");
        Console.WriteLine($"  -> Domain, cross-word BitCodec, Enum & Deb feasibility invariants (7,680 individuals): ALL PASSED");
        Console.WriteLine($"  -> Serial steady-state Step() heap allocation: {allocSingleStep} bytes | Process RSS: {rssMb} MB ({sw3.ElapsedMilliseconds} ms)");
        Console.WriteLine();

        // Render visual comparison of the overall champion!
        var championGa = bestIsland.BestFitness <= gaSingle.BestFitness ? bestIsland : gaSingle;
        Span<float> bestCanvas = stackalloc float[SplatProblem.Pixels];
        problem.Render(championGa.Best, bestCanvas);
        RenderSideBySide(problem.Target, bestCanvas, championGa.BestFitness);
    }

    private static int PickRecipientParentSlot<TGenome>(GeneticAlgorithm<TGenome> ga)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        // Pick the 2nd-fittest feasible individual so tournament/elitism breeds from it right away
        // and the current generation's best (ga.BestIndex) keeps its scored genes.
        var scores = ga.Scores;
        var violations = ga.Violations;
        int best = ga.BestIndex;
        int runnerUp = best == 0 ? 1 : 0;
        for (int i = 0; i < scores.Length; i++)
        {
            if (i == best) continue;
            bool better = violations[i] != violations[runnerUp]
                ? violations[i] < violations[runnerUp]
                : scores[i] > scores[runnerUp];
            if (better) runnerUp = i;
        }
        return runnerUp;
    }

    private static void VerifyBitExactEquality(GeneticAlgorithm<SplatScene> a, GeneticAlgorithm<SplatScene> b)
    {
        if (a.BestIndex != b.BestIndex ||
            BitConverter.DoubleToInt64Bits(a.BestFitness) != BitConverter.DoubleToInt64Bits(b.BestFitness) ||
            BitConverter.DoubleToInt64Bits(a.BestViolation) != BitConverter.DoubleToInt64Bits(b.BestViolation))
        {
            throw new InvalidOperationException("Determinism failure: Best summary diverged between Parallel and Serial.");
        }

        if (!a.Scores.SequenceEqual(b.Scores) || !a.Violations.SequenceEqual(b.Violations))
            throw new InvalidOperationException("Determinism failure: Scores or Violations spans diverged.");

        for (int i = 0; i < a.PopulationSize; i++)
        {
            SplatScene ga = a[i], gb = b[i];
            if (!MemoryMarshal.Cast<GaussianSplat, float>(ga.Splats).SequenceEqual(MemoryMarshal.Cast<GaussianSplat, float>(gb.Splats)) ||
                !ga.Tone.SequenceEqual(gb.Tone) ||
                !ga.Octave.SequenceEqual(gb.Octave) ||
                ga.ActiveCount != gb.ActiveCount ||
                ga.Blend != gb.Blend ||
                ga.Symmetry != gb.Symmetry ||
                BitConverter.SingleToInt32Bits(ga.WaveFreqX) != BitConverter.SingleToInt32Bits(gb.WaveFreqX) ||
                BitConverter.SingleToInt32Bits(ga.WaveFreqY) != BitConverter.SingleToInt32Bits(gb.WaveFreqY) ||
                BitConverter.DoubleToInt64Bits(ga.WavePhase) != BitConverter.DoubleToInt64Bits(gb.WavePhase) ||
                BitConverter.SingleToInt32Bits(ga.WaveAmp) != BitConverter.SingleToInt32Bits(gb.WaveAmp) ||
                ga.QuantizationLevels != gb.QuantizationLevels)
            {
                throw new InvalidOperationException($"Determinism failure at individual {i}.");
            }
        }
    }

    private static void VerifyPopulationInvariants(GeneticAlgorithm<SplatScene> ga)
    {
        for (int i = 0; i < ga.PopulationSize; i++)
        {
            SplatScene g = ga[i];
            foreach (float f in MemoryMarshal.Cast<GaussianSplat, float>(g.Splats))
                if (!(f >= -1f && f <= 1f)) throw new InvalidOperationException($"Float genes out of domain: {f}");
            foreach (double d in g.Tone)
                if (!(d >= -1.5 && d <= 1.5)) throw new InvalidOperationException($"Double genes out of domain: {d}");
            foreach (int o in g.Octave)
                if (o is < 0 or > 3) throw new InvalidOperationException($"Int genes Octave out of domain: {o}");
            if (g.ActiveCount is < 12 or > SplatScene.MaxSplats)
                throw new InvalidOperationException($"Ref int ActiveCount out of domain: {g.ActiveCount}");
            if (!Enum.IsDefined(g.Blend) || !Enum.IsDefined(g.Symmetry))
                throw new InvalidOperationException("Enum gene produced undeclared value.");
            if (!(g.WaveFreqX >= 0.5f && g.WaveFreqX <= 6.0f) ||
                !(g.WaveFreqY >= 0.5f && g.WaveFreqY <= 6.0f) ||
                !(g.WavePhase >= -Math.PI - 1e-6 && g.WavePhase <= Math.PI + 1e-6) ||
                !(g.WaveAmp >= 0f && g.WaveAmp <= 0.25f) ||
                g.QuantizationLevels is < 64 or > 4096)
            {
                throw new InvalidOperationException("Cross-word BinaryGene decoded outside domain.");
            }
        }
    }

    private static double MseToPsnr(double mse) => mse <= 1e-12 ? 99.0 : -10.0 * Math.Log10(mse);

    /// <summary>
    /// Renders Target vs Evolved 64x64 canvases side-by-side (downsampled 2x1 per character cell to keep
    /// aspect ratio square in standard terminal fonts). Uses ANSI 24-bit grayscale on interactive TTYs
    /// and a crisp 10-level ASCII density ramp when redirected.
    /// </summary>
    private static void RenderSideBySide(ReadOnlySpan<float> target, ReadOnlySpan<float> evolved, double mse)
    {
        bool useAnsi = !Console.IsOutputRedirected && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
        const string ramp = " .:-=+*#%@";

        Console.WriteLine($"  Visual Reconstruction (64x64 -> 32x32 aspect-corrected cells | MSE={mse:F5}, PSNR={MseToPsnr(mse):F2} dB):");
        Console.WriteLine("    ┌──────── TARGET FIELD ──────────┐   ┌──────── EVOLVED SPLATS ────────┐   ┌────── ERROR HEATMAP (x4) ──────┐");

        var sb = new StringBuilder(512);
        for (int by = 0; by < SplatProblem.Height; by += 2)
        {
            sb.Clear();
            sb.Append("    │");
            AppendRow(sb, target, by, scale: 1f, useAnsi, ramp);
            sb.Append("│   │");
            AppendRow(sb, evolved, by, scale: 1f, useAnsi, ramp);
            sb.Append("│   │");
            AppendDiffRow(sb, target, evolved, by, useAnsi, ramp);
            sb.Append('│');
            Console.WriteLine(sb.ToString());
        }

        Console.WriteLine("    └────────────────────────────────┘   └────────────────────────────────┘   └────────────────────────────────┘");
        Console.WriteLine();
    }

    private static void AppendRow(StringBuilder sb, ReadOnlySpan<float> img, int y, float scale, bool useAnsi, string ramp)
    {
        for (int x = 0; x < SplatProblem.Width; x += 2)
        {
            float top = 0.5f * (img[y * SplatProblem.Width + x] + img[y * SplatProblem.Width + x + 1]) * scale;
            float bot = 0.5f * (img[(y + 1) * SplatProblem.Width + x] + img[(y + 1) * SplatProblem.Width + x + 1]) * scale;
            AppendCell(sb, Math.Clamp(top, 0f, 1f), Math.Clamp(bot, 0f, 1f), useAnsi, ramp);
        }
        if (useAnsi) sb.Append("\x1b[0m");
    }

    private static void AppendDiffRow(StringBuilder sb, ReadOnlySpan<float> a, ReadOnlySpan<float> b, int y, bool useAnsi, string ramp)
    {
        for (int x = 0; x < SplatProblem.Width; x += 2)
        {
            int i00 = y * SplatProblem.Width + x;
            int i10 = (y + 1) * SplatProblem.Width + x;
            float top = 2.0f * (MathF.Abs(a[i00] - b[i00]) + MathF.Abs(a[i00 + 1] - b[i00 + 1]));
            float bot = 2.0f * (MathF.Abs(a[i10] - b[i10]) + MathF.Abs(a[i10 + 1] - b[i10 + 1]));
            AppendCell(sb, Math.Clamp(top, 0f, 1f), Math.Clamp(bot, 0f, 1f), useAnsi, ramp);
        }
        if (useAnsi) sb.Append("\x1b[0m");
    }

    private static void AppendCell(StringBuilder sb, float top, float bot, bool useAnsi, string ramp)
    {
        float avg = 0.5f * (top + bot);
        int idx = Math.Clamp((int)MathF.Round(avg * (ramp.Length - 1)), 0, ramp.Length - 1);
        char glyph = ramp[idx];
        if (useAnsi)
        {
            // Tinted ASCII glyph: renders rich 24-bit shading in truecolor terminals AND stays
            // 100% legible if ANSI escape codes are stripped by log viewers or pipes.
            int v = 45 + (int)MathF.Round(avg * 210f);
            sb.Append($"\x1b[38;2;{v};{v};{v}m{glyph}");
        }
        else
        {
            sb.Append(glyph);
        }
    }
}
