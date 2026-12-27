using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>
/// Continuous single-thread string art genome: a runtime-sized sequence of nail indices around a 144-pin circular loom.
/// Stored as a non-permutation <c>Span&lt;byte&gt;</c> (1 byte per pin) combining sequence mutations
/// (<c>[InversionMutation]</c>, <c>[OrOptMutation]</c>, <c>[DisplacementMutation]</c>) that rewire thread sub-walks
/// with a custom <c>[Crossover&lt;LoomSpliceCrossover&gt;]</c> that splices segments along nearby rim pins and blends
/// circular nail positions to introduce fresh pin values.
/// </summary>
[Genome]
public readonly ref partial struct ThreadLoom
{
    public const int PinCount = 144;

    [Gene(Length = Gene.Runtime), Domain(0, PinCount - 1),
     Crossover<LoomSpliceCrossover>,
     InversionMutation(Weight = 2), OrOptMutation(Weight = 2), DisplacementMutation]
    public partial Span<byte> Pins { get; }
}

/// <summary>
/// Custom <see cref="ICrossover{T}"/> for circular-loom nail sequences: splices a contiguous thread passage from
/// parent B onto parent A at a seam pin close on the circular rim (minimizing jarring jump chords), and blends
/// circular rim midpoints along a short window so fresh pin angles keep entering alongside sequence mutations.
/// </summary>
public readonly struct LoomSpliceCrossover : ICrossover<byte>
{
    public static void Crossover(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, Span<byte> child, byte min, byte max, ref Rng rng)
    {
        int n = child.Length;
        if (n == 0) return;

        int ring = max - min + 1;
        a.CopyTo(child);
        if (n < 4) return;

        // Pick a contiguous passage [start, start + segLen) to inherit from parent B
        int segLen = 1 + rng.NextInt(Math.Max(1, n / 2));
        int start = rng.NextInt(n - segLen + 1);

        // Seam matching: scan a small window in B near `start` for the pin closest on the circular rim to A[start - 1]
        int bStart = start;
        if (start > 0)
        {
            int anchor = a[start - 1] - min;
            int winLo = Math.Max(0, start - 10);
            int winHi = Math.Min(n - segLen, start + 10);
            int bestDist = int.MaxValue;
            for (int cand = winLo; cand <= winHi; cand++)
            {
                int diff = Math.Abs((b[cand] - min) - anchor);
                int rimDist = Math.Min(diff, ring - diff);
                if (rimDist < bestDist)
                {
                    bestDist = rimDist;
                    bStart = cand;
                    if (rimDist <= 2) break;
                }
            }
        }

        // Copy spliced passage; occasionally blend circular-rim midpoints to synthesize intermediate pin positions
        bool blendSeam = rng.NextFloat() < 0.35f;
        for (int k = 0; k < segLen; k++)
        {
            int idx = start + k;
            byte pb = b[bStart + k];
            if (blendSeam && (k < 4 || k >= segLen - 4))
                child[idx] = CircularMidpoint(a[idx], pb, min, ring, ref rng);
            else
                child[idx] = pb;
        }

        // Gentle circular rim nudge on 1-2 pins so new nail values keep flowing even after population convergence
        int nudges = 1 + rng.NextInt(2);
        for (int j = 0; j < nudges; j++)
        {
            int pos = rng.NextInt(n);
            int step = rng.NextInt(17) - 8; // [-8, +8] along the circular rim
            int val = (child[pos] - min + step) % ring;
            if (val < 0) val += ring;
            child[pos] = (byte)(min + val);
        }
    }

    private static byte CircularMidpoint(byte a, byte b, byte min, int ring, ref Rng rng)
    {
        int va = a - min;
        int vb = b - min;
        int delta = vb - va;
        if (delta > ring / 2) delta -= ring;
        else if (delta < -ring / 2) delta += ring;
        // Random point along the shorter circular arc between a and b
        int shifted = (va + (int)MathF.Round(delta * rng.NextFloat())) % ring;
        if (shifted < 0) shifted += ring;
        return (byte)(min + shifted);
    }
}

/// <summary>Per-thread L1-cached darkness accumulator buffer for fast chord rasterization.</summary>
public sealed class StringArtWorkspace(int pixelCount)
{
    public readonly float[] Canvas = new float[pixelCount];
}

/// <summary>Precomputed Bresenham pixel runs for all 144 × 143 / 2 nail chords on a 64×64 circular grid.</summary>
internal static class LoomChordTable
{
    public const int GridSize = 64;
    public const int PixelCount = GridSize * GridSize;
    public const int Pins = ThreadLoom.PinCount;

    public static readonly Vector2[] PinPositions;
    public static readonly bool[] InsideMask;
    public static readonly int InsideCount;

    private static readonly ushort[] AllPixels;
    private static readonly int[] Offsets;
    private static readonly byte[] Lengths;

    static LoomChordTable()
    {
        PinPositions = new Vector2[Pins];
        for (int i = 0; i < Pins; i++)
        {
            float a = MathF.Tau * i / Pins - MathF.PI * 0.5f;
            PinPositions[i] = new(0.5f + 0.47f * MathF.Cos(a), 0.5f + 0.47f * MathF.Sin(a));
        }

        InsideMask = new bool[PixelCount];
        int inside = 0;
        for (int y = 0; y < GridSize; y++)
        {
            float fy = (y + 0.5f) / GridSize - 0.5f;
            for (int x = 0; x < GridSize; x++)
            {
                float fx = (x + 0.5f) / GridSize - 0.5f;
                if (fx * fx + fy * fy <= 0.475f * 0.475f)
                {
                    InsideMask[y * GridSize + x] = true;
                    inside++;
                }
            }
        }
        InsideCount = inside;

        int pairs = Pins * (Pins - 1) / 2;
        Offsets = new int[pairs];
        Lengths = new byte[pairs];
        var pixels = new List<ushort>(pairs * 44);

        for (int a = 0; a < Pins; a++)
        {
            int x0 = Math.Clamp((int)(PinPositions[a].X * GridSize), 0, GridSize - 1);
            int y0 = Math.Clamp((int)(PinPositions[a].Y * GridSize), 0, GridSize - 1);
            for (int b = a + 1; b < Pins; b++)
            {
                int pairIdx = PairIndex(a, b);
                Offsets[pairIdx] = pixels.Count;
                int x1 = Math.Clamp((int)(PinPositions[b].X * GridSize), 0, GridSize - 1);
                int y1 = Math.Clamp((int)(PinPositions[b].Y * GridSize), 0, GridSize - 1);
                RasterizeLine(x0, y0, x1, y1, pixels);
                Lengths[pairIdx] = (byte)Math.Min(255, pixels.Count - Offsets[pairIdx]);
            }
        }
        AllPixels = [.. pixels];
    }

    public static int PairIndex(int a, int b)
    {
        if (a > b) (a, b) = (b, a);
        return a * (2 * Pins - a - 1) / 2 + (b - a - 1);
    }

    public static ReadOnlySpan<ushort> ChordPixels(int a, int b)
    {
        if (a == b) return [];
        int idx = PairIndex(a, b);
        return AllPixels.AsSpan(Offsets[idx], Lengths[idx]);
    }

    private static void RasterizeLine(int x0, int y0, int x1, int y1, List<ushort> dst)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            int idx = y0 * GridSize + x0;
            if ((uint)idx < PixelCount && InsideMask[idx]) dst.Add((ushort)idx);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }
}

/// <summary>Named circular string-art targets (darkness in [0, 1] on a 64×64 grid).</summary>
public sealed record StringArtSubject(string Name, float[] TargetDarkness)
{
    public static StringArtSubject[] CreatePresets() =>
    [
        TryLoadMonaLisa() ?? CreateEye(),
        CreateEye(),
        CreateYinYang(),
        CreateCat(),
        CreateCrescentStar(),
    ];

    public static StringArtSubject? TryLoadMonaLisa()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://GA.Playground/Assets/mona-lisa.jpg"));
            using var bmp = new Bitmap(stream);
            return FromBitmap("Mona Lisa", bmp, new Rect(0.09, 0.02, 0.78, 0.78)); // head and shoulders: threads can't show more
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads the darkness of a picture.</summary>
    /// <param name="crop">The part to use, as fractions of the picture; by default the largest square in the middle.</param>
    public static StringArtSubject FromBitmap(string name, Bitmap bitmap, Rect? crop = null)
    {
        const int n = LoomChordTable.GridSize;
        double width = bitmap.PixelSize.Width, height = bitmap.PixelSize.Height, side = Math.Min(width, height);
        var part = crop ?? new Rect((1 - side / width) / 2, (1 - side / height) / 2, side / width, side / height);
        // Scale the whole picture so that the part is n x n pixels.
        int w = Math.Max(n, (int)Math.Round(n / part.Width)), h = Math.Max(n, (int)Math.Round(n / part.Height));
        int left = Math.Clamp((int)Math.Round(part.X * w), 0, w - n), top = Math.Clamp((int)Math.Round(part.Y * h), 0, h - n);
        using var small = bitmap.CreateScaledBitmap(new PixelSize(w, h), BitmapInterpolationMode.HighQuality);
        var raw = new byte[n * n * 4];
        var handle = GCHandle.Alloc(raw, GCHandleType.Pinned);
        try { small.CopyPixels(new PixelRect(left, top, n, n), handle.AddrOfPinnedObject(), raw.Length, n * 4); }
        finally { handle.Free(); }

        var dark = new float[n * n];
        var inside = new List<float>(n * n);
        for (int i = 0; i < n * n; i++)
        {
            dark[i] = 1 - (0.299f * raw[i * 4 + 2] + 0.587f * raw[i * 4 + 1] + 0.114f * raw[i * 4]) / 255f;
            if (LoomChordTable.InsideMask[i]) inside.Add(dark[i]);
        }
        // Threads can only add darkness, so use the full range from bare board to black.
        inside.Sort();
        float low = inside[inside.Count * 3 / 100], high = Math.Max(low + 0.05f, inside[inside.Count * 97 / 100]);
        for (int i = 0; i < dark.Length; i++)
            dark[i] = LoomChordTable.InsideMask[i] ? Math.Clamp((dark[i] - low) / (high - low), 0f, 1f) : 0f;
        return new(name, dark);
    }

    public static StringArtSubject CreateEye() => Sample("Optical Eye", (x, y) =>
    {
        float dx = x - 0.5f, dy = y - 0.5f;
        float r = MathF.Sqrt(dx * dx + dy * dy);
        // Almond eyelids
        float upper = MathF.Abs(dy + 0.24f * MathF.Cos(dx * 3.8f) - 0.02f);
        float lower = MathF.Abs(dy - 0.24f * MathF.Cos(dx * 3.8f) + 0.02f);
        float lid = (MathF.Abs(dx) < 0.39f && (upper < 0.032f || lower < 0.030f)) ? 0.92f : 0f;
        // Iris ring & dark pupil
        float iris = r < 0.18f && r > 0.075f ? 0.52f + 0.22f * MathF.Cos(MathF.Atan2(dy, dx) * 18f) : 0f;
        float pupil = r <= 0.085f ? 1.0f : 0f;
        // Specular catchlight
        float glint = Vector2.Distance(new(dx, dy), new(-0.045f, -0.045f)) < 0.032f ? -0.95f : 0f;
        return Math.Clamp(Math.Max(lid, Math.Max(iris, pupil)) + glint, 0f, 1f);
    });

    public static StringArtSubject CreateYinYang() => Sample("Yin-Yang", (x, y) =>
    {
        float dx = x - 0.5f, dy = y - 0.5f;
        float r = MathF.Sqrt(dx * dx + dy * dy);
        if (r > 0.42f) return r < 0.445f ? 0.75f : 0f;
        float dTop = Vector2.Distance(new(dx, dy), new(0f, -0.21f));
        float dBot = Vector2.Distance(new(dx, dy), new(0f, 0.21f));
        bool dark = dx < 0f;
        if (dTop < 0.21f) dark = true;
        if (dBot < 0.21f) dark = false;
        if (dTop < 0.065f) dark = false;
        if (dBot < 0.065f) dark = true;
        return dark ? 0.92f : 0.04f;
    });

    public static StringArtSubject CreateCat() => Sample("Cat Silhouette", (x, y) =>
    {
        float dx = x - 0.5f, dy = y - 0.5f;
        // Head + body ovals
        bool head = (dx * dx) / (0.14f * 0.14f) + ((dy + 0.14f) * (dy + 0.14f)) / (0.12f * 0.12f) < 1f;
        bool body = ((dx - 0.02f) * (dx - 0.02f)) / (0.15f * 0.15f) + ((dy - 0.13f) * (dy - 0.13f)) / (0.20f * 0.20f) < 1f;
        // Pointed ears
        bool leftEar = dy < -0.20f && dy > -0.34f && dx < -0.02f && dx > -0.14f && (dy + 0.34f) > MathF.Abs(dx + 0.085f) * 2.0f;
        bool rightEar = dy < -0.20f && dy > -0.34f && dx > 0.02f && dx < 0.14f && (dy + 0.34f) > MathF.Abs(dx - 0.085f) * 2.0f;
        // Curled tail
        float tailDist = MathF.Abs(Vector2.Distance(new(dx, dy), new(0.16f, 0.14f)) - 0.14f);
        bool tail = dx > 0.10f && dy > 0.02f && dy < 0.30f && tailDist < 0.028f;
        // Glowing eyes cut out
        bool eyeL = Vector2.Distance(new(dx, dy), new(-0.055f, -0.15f)) < 0.026f;
        bool eyeR = Vector2.Distance(new(dx, dy), new(0.055f, -0.15f)) < 0.026f;
        return ((head || body || leftEar || rightEar || tail) && !eyeL && !eyeR) ? 0.94f : 0.03f;
    });

    public static StringArtSubject CreateCrescentStar() => Sample("Crescent & Star", (x, y) =>
    {
        float dx = x - 0.5f, dy = y - 0.5f;
        float dOuter = Vector2.Distance(new(dx, dy), new(-0.04f, 0f));
        float dInner = Vector2.Distance(new(dx, dy), new(0.08f, -0.04f));
        bool moon = dOuter < 0.34f && dInner > 0.27f;

        // 5-point star in the crescent cradle
        float sx = dx - 0.14f, sy = dy + 0.04f;
        float sr = MathF.Sqrt(sx * sx + sy * sy);
        float sa = MathF.Atan2(sy, sx);
        float starR = 0.085f + 0.045f * MathF.Cos(sa * 5f);
        bool star = sr < starR;
        return (moon || star) ? 0.95f : 0.02f;
    });

    private static StringArtSubject Sample(string name, Func<float, float, float> fn)
    {
        const int n = LoomChordTable.GridSize;
        var dark = new float[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int i = y * n + x;
                dark[i] = LoomChordTable.InsideMask[i] ? Math.Clamp(fn((x + 0.5f) / n, (y + 0.5f) / n), 0f, 1f) : 0f;
            }
        return new(name, dark);
    }

    public override string ToString() => Name;
}

/// <summary>
/// Evaluates a continuous circular-loom thread against a 64×64 grayscale target image.
/// Uses precomputed chord pixel lists for L1-cache-resident evaluation (~15 us per 450-chord portrait).
/// </summary>
[Problem]
public sealed partial class StringArtProblem(float[] targetDarkness, int chordCount, float inkWeight, bool guidedPolish = true)
{
    public float[] TargetDarkness => targetDarkness;
    public int ChordCount { get; } = Math.Clamp(chordCount, 60, 2400);
    public float InkWeight { get; } = Math.Clamp(inkWeight, 0.01f, 0.35f);
    public bool GuidedPolish => guidedPolish;

    [Shape]
    public ThreadLoom.Shape Shape() => new(pinsLength: ChordCount + 1);

    [Workspace]
    public static StringArtWorkspace CreateWorkspace() => new(LoomChordTable.PixelCount);

    /// <summary>
    /// Seeds each island with a mix of random walks and lightweight dark-guided walks so evolution starts
    /// with diverse structural basins that islands refine and exchange via migration.
    /// </summary>
    [Initialize]
    public void Init(ThreadLoom g, int index, ref Rng rng)
    {
        if (index % 2 == 0) return; // keep half pure random for diversity

        var pins = g.Pins;
        int cur = rng.NextInt(ThreadLoom.PinCount);
        pins[0] = (byte)cur;
        for (int i = 1; i < pins.Length; i++)
        {
            // Sample 5 candidate destination pins and pick the one crossing the darkest average pixels
            int bestPin = (cur + 24 + rng.NextInt(ThreadLoom.PinCount - 48)) % ThreadLoom.PinCount;
            float bestScore = -1f;
            for (int c = 0; c < 5; c++)
            {
                int cand = (cur + 10 + rng.NextInt(ThreadLoom.PinCount - 20)) % ThreadLoom.PinCount;
                var px = LoomChordTable.ChordPixels(cur, cand);
                if (px.Length == 0) continue;
                float sum = 0f;
                for (int k = 0; k < px.Length; k += 2) sum += targetDarkness[px[k]];
                float mean = sum / ((px.Length + 1) / 2);
                if (mean > bestScore) { bestScore = mean; bestPin = cand; }
            }
            pins[i] = (byte)bestPin;
            cur = bestPin;
        }
    }

    /// <summary>
    /// Problem-aware memetic mutation: uses the target darkness map and per-thread workspace to test alternative rim pins
    /// for a few random vertices and keep whichever placement best matches the uncovered portrait residual.
    /// </summary>
    [Mutation]
    public void PolishPins(ThreadLoom g, ref Rng rng, StringArtWorkspace ws)
    {
        if (!guidedPolish) return;
        var pins = g.Pins;
        int n = pins.Length;
        if (n < 4) return;

        var canvas = ws.Canvas;
        Array.Clear(canvas);
        float ink = InkWeight;
        for (int i = 0; i < n - 1; i++)
        {
            int a = pins[i], b = pins[i + 1];
            int diff = Math.Abs(a - b);
            if (Math.Min(diff, ThreadLoom.PinCount - diff) < 5) continue;
            var px = LoomChordTable.ChordPixels(a, b);
            for (int k = 0; k < px.Length; k++) canvas[px[k]] += ink;
        }

        // Drawing the whole thread above is the expensive part, so refine enough interior vertices to make it worthwhile,
        // checking 6 candidate pins for each
        int steps = Math.Max(3, n / 16);
        for (int step = 0; step < steps; step++)
        {
            int pos = 1 + rng.NextInt(n - 2);
            int prev = pins[pos - 1], cur = pins[pos], next = pins[pos + 1];

            // Subtract current two incident chords
            AddChord(canvas, prev, cur, -ink);
            AddChord(canvas, cur, next, -ink);

            int bestPin = cur;
            float bestGain = ScorePairGain(canvas, targetDarkness, prev, cur, next, ink);

            for (int c = 0; c < 6; c++)
            {
                int cand = c < 3
                    ? (cur + rng.NextInt(19) - 9 + ThreadLoom.PinCount) % ThreadLoom.PinCount
                    : rng.NextInt(ThreadLoom.PinCount);
                if (cand == cur) continue;
                int d1 = Math.Abs(cand - prev);
                int d2 = Math.Abs(cand - next);
                if (Math.Min(d1, ThreadLoom.PinCount - d1) < 5 || Math.Min(d2, ThreadLoom.PinCount - d2) < 5) continue;

                float gain = ScorePairGain(canvas, targetDarkness, prev, cand, next, ink);
                if (gain > bestGain)
                {
                    bestGain = gain;
                    bestPin = cand;
                }
            }

            pins[pos] = (byte)bestPin;
            AddChord(canvas, prev, bestPin, ink);
            AddChord(canvas, bestPin, next, ink);
        }
    }

    private static void AddChord(float[] canvas, int a, int b, float delta)
    {
        int diff = Math.Abs(a - b);
        if (Math.Min(diff, ThreadLoom.PinCount - diff) < 5) return;
        var px = LoomChordTable.ChordPixels(a, b);
        for (int k = 0; k < px.Length; k++) canvas[px[k]] += delta;
    }

    /// <summary>Squared-error reduction achieved by laying down chords (prev -> mid) and (mid -> next).</summary>
    private static float ScorePairGain(float[] canvas, float[] target, int prev, int mid, int next, float ink)
    {
        float gain = 0f;
        var p1 = LoomChordTable.ChordPixels(prev, mid);
        for (int k = 0; k < p1.Length; k++)
        {
            int idx = p1[k];
            float c0 = canvas[idx] > 1f ? 1f : canvas[idx];
            float c1 = canvas[idx] + ink;
            if (c1 > 1f) c1 = 1f;
            float d0 = c0 - target[idx];
            float d1 = c1 - target[idx];
            gain += d0 * d0 - d1 * d1;
        }
        var p2 = LoomChordTable.ChordPixels(mid, next);
        for (int k = 0; k < p2.Length; k++)
        {
            int idx = p2[k];
            float c0 = canvas[idx] > 1f ? 1f : canvas[idx];
            float c1 = canvas[idx] + ink;
            if (c1 > 1f) c1 = 1f;
            float d0 = c0 - target[idx];
            float d1 = c1 - target[idx];
            gain += d0 * d0 - d1 * d1;
        }
        return gain;
    }

    [Fitness(Goal.Minimize)]
    public double Error(ThreadLoom g, StringArtWorkspace ws)
    {
        var canvas = ws.Canvas;
        Array.Clear(canvas);

        var pins = g.Pins;
        float ink = InkWeight;
        int shortChords = 0;
        for (int i = 0; i < pins.Length - 1; i++)
        {
            int a = pins[i];
            int b = pins[i + 1];
            int diff = Math.Abs(a - b);
            int rimDist = Math.Min(diff, ThreadLoom.PinCount - diff);
            if (rimDist < 5)
            {
                shortChords++;
                continue;
            }
            var px = LoomChordTable.ChordPixels(a, b);
            for (int k = 0; k < px.Length; k++)
                canvas[px[k]] += ink;
        }

        double mse = 0;
        var mask = LoomChordTable.InsideMask;
        for (int i = 0; i < canvas.Length; i++)
        {
            if (!mask[i]) continue;
            float rendered = canvas[i] > 1f ? 1f : canvas[i];
            double d = rendered - targetDarkness[i];
            mse += d * d;
        }

        return Math.Sqrt(mse / LoomChordTable.InsideCount) + 0.0004 * shortChords;
    }
}

public sealed record IslandSummary(int Index, double BestFitness, float MutationScale, int Tournament, byte[] BestPins);

public sealed record StringArtFrame(
    int Generation,
    int Migrations,
    int BestIslandIndex,
    double BestError,
    double GenMs,
    TimeSpan Elapsed,
    MigrationTopology Topology,
    byte[] BestPins,
    float[] TargetDarkness,
    float Ink,
    IslandSummary[] Islands);

/// <summary>
/// Dark thread on a pale board in both themes: a crossing thread makes the picture darker, as the fitness assumes. Light
/// thread on a dark board would show the negative of the portrait.
/// </summary>
internal static class StringArtLook
{
    public static readonly Color Board = Color.Parse("#FAF7EF"), Thread = Color.Parse("#111827");

    /// <summary>A pen that covers as much of a grid cell as the thread darkens it in the fitness.</summary>
    public static Pen Pen(float ink, double loomSize, double width) =>
        new(new SolidColorBrush(Thread, Math.Clamp(ink * loomSize / LoomChordTable.GridSize / width, 0.02, 1)), width);
}

/// <summary>Museum-lit circular string art loom canvas with 144 brass pins and translucent thread chords.</summary>
public sealed class StringArtLoomCanvas : UnitCanvas
{
    private readonly DispatcherTimer _weaveTimer;
    private StringArtFrame? _frame;
    private float[]? _previewTarget;
    private int _weaveLimit = int.MaxValue;

    public StringArtLoomCanvas()
    {
        _weaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _weaveTimer.Tick += (_, _) =>
        {
            if (_frame == null || _weaveLimit >= _frame.BestPins.Length) { _weaveTimer.Stop(); return; }
            _weaveLimit += Math.Max(4, _frame.BestPins.Length / 90);
            InvalidateVisual();
        };
    }

    public bool ShowReference { get; set; }

    public void SetPreviewTarget(float[] target)
    {
        _previewTarget = target;
        InvalidateVisual();
    }

    public void ClearFrame()
    {
        _frame = null;
        _weaveLimit = int.MaxValue;
        _weaveTimer.Stop();
        InvalidateVisual();
    }

    public void UpdateFrame(StringArtFrame frame)
    {
        _frame = frame;
        _previewTarget = frame.TargetDarkness;
        InvalidateVisual();
    }

    public void ReplayWeave()
    {
        if (_frame == null) return;
        _weaveLimit = 1;
        _weaveTimer.Start();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var sq = Square;
        bool dark = Ui.IsDark(this);
        var center = ToScreen(0.5, 0.5);
        double rimR = sq.Width * 0.47;

        context.FillRectangle(new SolidColorBrush(Color.Parse(dark ? "#0B0F19" : "#F1F5F9")), sq, 6);

        // Circular museum board
        var boardFill = new SolidColorBrush(StringArtLook.Board);
        var framePen = new Pen(new SolidColorBrush(Color.Parse(dark ? "#334155" : "#CBD5E1")), 3);
        context.DrawEllipse(boardFill, framePen, center, rimR + 4, rimR + 4);

        // Optional subtle reference target under the threads (or preview when not running)
        var target = _frame?.TargetDarkness ?? _previewTarget;
        if (target != null && (_frame == null || ShowReference))
        {
            int n = LoomChordTable.GridSize;
            double cell = sq.Width / n;
            double alphaScale = _frame == null ? 0.6 : 0.3;
            var tint = StringArtLook.Thread;
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float v = target[y * n + x];
                    if (v < 0.08f) continue;
                    context.FillRectangle(new SolidColorBrush(tint, v * alphaScale),
                        new Rect(sq.X + x * cell, sq.Y + y * cell, cell + 0.5, cell + 0.5));
                }
            }
        }

        // Translucent thread chords
        if (_frame != null && _frame.BestPins.Length >= 2)
        {
            var pins = _frame.BestPins;
            int count = Math.Min(pins.Length - 1, _weaveLimit);
            var pen = StringArtLook.Pen(_frame.Ink, sq.Width, 1.3);

            for (int i = 0; i < count; i++)
            {
                int a = pins[i], b = pins[i + 1];
                int diff = Math.Abs(a - b);
                if (Math.Min(diff, ThreadLoom.PinCount - diff) < 5) continue;
                var pa = LoomChordTable.PinPositions[a];
                var pb = LoomChordTable.PinPositions[b];
                context.DrawLine(pen, ToScreen(pa.X, pa.Y), ToScreen(pb.X, pb.Y));
            }
        }

        // 144 brass loom pins around the rim
        var pinBrush = new SolidColorBrush(Color.Parse("#92400E"), 0.85);
        for (int i = 0; i < ThreadLoom.PinCount; i++)
        {
            var p = LoomChordTable.PinPositions[i];
            context.DrawEllipse(pinBrush, null, ToScreen(p.X, p.Y), 1.35, 1.35);
        }

        if (_frame != null)
        {
            string hud = FormattableString.Invariant(
                $"Gen {_frame.Generation:N0} · RMSE {_frame.BestError:0.000} · Island #{_frame.BestIslandIndex + 1} · {_frame.Migrations} migrations");
            Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), hud, dot: new SolidColorBrush(Color.Parse("#10B981")));
        }
        else
        {
            Ui.DrawEmptyState(context, this, sq, "Circular loom ready",
                "Press Run to evolve 4 heterogeneous islands exchanging string-art portraits");
        }

        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }
}

/// <summary>
/// Live <see cref="IslandModel{TGenome}"/> archipelago visualizer: renders each island's mini-loom portrait,
/// heterogeneous rate badge, and animated glowing migrant pulses travelling along migration topology edges.
/// </summary>
public sealed class ArchipelagoCanvas : Control
{
    private readonly DispatcherTimer _pulseTimer;
    private StringArtFrame? _frame;
    private int _lastMigrations;
    private double _pulseProgress = 1.0;

    public ArchipelagoCanvas()
    {
        _pulseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        _pulseTimer.Tick += (_, _) =>
        {
            _pulseProgress += 0.055;
            if (_pulseProgress >= 1.0) { _pulseProgress = 1.0; _pulseTimer.Stop(); }
            InvalidateVisual();
        };
    }

    public void UpdateFrame(StringArtFrame? frame)
    {
        if (frame != null && frame.Migrations > _lastMigrations)
        {
            _lastMigrations = frame.Migrations;
            _pulseProgress = 0.0;
            _pulseTimer.Start();
        }
        else if (frame == null)
        {
            _lastMigrations = 0;
            _pulseProgress = 1.0;
        }
        _frame = frame;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_frame == null || _frame.Islands.Length == 0)
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "Island archipelago idle",
                "Islands & migration pulses appear here");
            return;
        }

        bool dark = Ui.IsDark(this);
        int count = _frame.Islands.Length;
        double cx = Bounds.Width * 0.5, cy = Bounds.Height * 0.5;
        double layoutR = Math.Min(Bounds.Width, Bounds.Height) * 0.30;
        double nodeR = Math.Clamp(Math.Min(Bounds.Width, Bounds.Height) * (count <= 4 ? 0.165 : 0.135), 24, 52);

        var centers = new Point[count];
        for (int i = 0; i < count; i++)
        {
            double a = -Math.PI * 0.5 + Math.Tau * i / count;
            centers[i] = count == 1 ? new(cx, cy) : new(cx + layoutR * Math.Cos(a), cy + layoutR * Math.Sin(a));
        }

        // Migration edges by topology
        var edges = BuildTopologyEdges(count, _frame.Topology);
        var edgePen = new Pen(new SolidColorBrush(Color.Parse(dark ? "#334155" : "#CBD5E1")), 1.8, new DashStyle([4, 4], 0));
        var pulseBrush = new SolidColorBrush(Color.Parse("#38BDF8"));
        var pulseGlow = new SolidColorBrush(Color.Parse("#38BDF8"), 0.35);

        foreach (var (from, to) in edges)
        {
            var a = centers[from];
            var b = centers[to];
            context.DrawLine(edgePen, a, b);

            if (_pulseProgress < 1.0)
            {
                double t = _pulseProgress;
                var mp = new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
                context.DrawEllipse(pulseGlow, null, mp, 8, 8);
                context.DrawEllipse(pulseBrush, null, mp, 3.6, 3.6);
            }
        }

        // Island nodes with live mini-loom previews
        var miniThreadPen = StringArtLook.Pen(_frame.Ink, nodeR * 1.9, 0.5);

        for (int i = 0; i < count; i++)
        {
            var isl = _frame.Islands[i];
            var c = centers[i];
            bool isBest = i == _frame.BestIslandIndex;

            if (isBest)
                context.DrawEllipse(new SolidColorBrush(Color.Parse("#FACC15"), 0.20), null, c, nodeR + 6, nodeR + 6);

            context.DrawEllipse(
                new SolidColorBrush(StringArtLook.Board),
                new Pen(new SolidColorBrush(isBest ? Color.Parse("#FACC15") : Color.Parse(dark ? "#475569" : "#94A3B8")), isBest ? 2.4 : 1.5),
                c, nodeR, nodeR);

            // Mini string-art threads inside each island node
            var pins = isl.BestPins;
            for (int k = 0; k < pins.Length - 1; k++)
            {
                int a = pins[k], b = pins[k + 1];
                int diff = Math.Abs(a - b);
                if (Math.Min(diff, ThreadLoom.PinCount - diff) < 5) continue;
                var pa = LoomChordTable.PinPositions[a];
                var pb = LoomChordTable.PinPositions[b];
                context.DrawLine(miniThreadPen,
                    new Point(c.X + (pa.X - 0.5) * nodeR * 1.9, c.Y + (pa.Y - 0.5) * nodeR * 1.9),
                    new Point(c.X + (pb.X - 0.5) * nodeR * 1.9, c.Y + (pb.Y - 0.5) * nodeR * 1.9));
            }

            // Island label & RMSE pill badge cleanly clamped inside bounds
            string caption = FormattableString.Invariant($"#{i + 1} · {isl.BestFitness:0.000} ({isl.MutationScale:0.0}×)");
            var txt = ChartAxis.Mono(caption, Ui.Resolve(this, isBest ? Ui.AccentBright : Ui.TextSecondary));
            double pillW = txt.Width + 12, pillH = txt.Height + 4;
            double px = Math.Clamp(c.X - pillW / 2, 4, Math.Max(4, Bounds.Width - pillW - 4));
            double py = Math.Clamp(c.Y + nodeR + 5, 4, Math.Max(4, Bounds.Height - pillH - 4));
            var pillBorder = isBest ? new SolidColorBrush(Color.Parse("#FACC15"), 0.55) : Ui.Resolve(this, Ui.BorderSubtle);
            context.DrawRectangle(Ui.Resolve(this, Ui.BgHud), new Pen(pillBorder, 1), new Rect(px, py, pillW, pillH), 5, 5);
            context.DrawText(txt, new Point(px + 6, py + 2));
        }
    }

    private static List<(int From, int To)> BuildTopologyEdges(int count, MigrationTopology topo)
    {
        var list = new List<(int, int)>();
        if (count < 2) return list;
        switch (topo)
        {
            case MigrationTopology.Ring:
                for (int i = 0; i < count; i++) list.Add((i, (i + 1) % count));
                break;
            case MigrationTopology.BidirectionalRing:
                for (int i = 0; i < count; i++)
                {
                    list.Add((i, (i + 1) % count));
                    list.Add(((i + 1) % count, i));
                }
                break;
            case MigrationTopology.AllToAll:
                for (int i = 0; i < count; i++)
                    for (int j = 0; j < count; j++)
                        if (i != j) list.Add((i, j));
                break;
            default: // Random: show full ring guide + cross chords
                for (int i = 0; i < count; i++) list.Add((i, (i + 1) % count));
                if (count >= 4) { list.Add((0, count / 2)); list.Add((1, (1 + count / 2) % count)); }
                break;
        }
        return list;
    }
}

/// <summary>
/// Circular Loom String Art powered by <see cref="IslandModel{TGenome}"/>:
/// evolves compact <c>Span&lt;byte&gt;</c> pin sequences across heterogeneous islands with animated migration pulses.
/// </summary>
public sealed class StringArtPage : RunPage
{
    private static readonly float[] IslandRateScales = [0.5f, 1.0f, 1.8f, 3.0f, 0.8f, 2.2f];
    private static readonly int[] IslandTournaments = [6, 4, 3, 2, 5, 3];

    private readonly StringArtLoomCanvas _loom = new();
    private readonly ArchipelagoCanvas _archipelago = new();
    private readonly ProgressChart _progress = new() { Height = 80 };

    private readonly TextBlock _gen = Ui.KpiValue(), _bestErr = Ui.KpiValue(highlight: true), _migrations = Ui.KpiValue(), _bestIsland = Ui.KpiValue();
    private readonly TextBlock _totalPop = Ui.KpiValue(), _chordsVal = Ui.KpiValue(), _genTime = Ui.KpiValue(), _elapsed = Ui.KpiValue();

    private readonly ComboBox _subjectBox, _topologyBox;
    private readonly NumericUpDown _chords, _islandCount, _islandPop, _migrationInterval, _mutationRate;
    private readonly CheckBox _showRef, _guidedPolish;
    private readonly List<StringArtSubject> _subjects = [];
    private StringArtSubject _currentSubject;

    protected override string EngineBadge => "IslandModel";

    private readonly NumericUpDown _ink, _migrants;
    private readonly Func<ulong?> _seed;

    public StringArtPage() : base(generationsPerSecond: 0)
    {
        AddButton("Replay weave", () => _loom.ReplayWeave());
        AddButton("Open image…", OpenCustomImage);

        _subjects.AddRange(StringArtSubject.CreatePresets());
        _currentSubject = _subjects[0];
        _loom.SetPreviewTarget(_currentSubject.TargetDarkness);

        _subjectBox = new ComboBox { ItemsSource = _subjects, SelectedIndex = 0 };
        AddParameter("Portrait target", _subjectBox);
        _chords = AddNumber("Thread chords", 100, 2400, 1000, 100);
        _ink = AddNumber("Thread darkness (%)", 25, 300, 100, 25);
        _migrants = AddEngineNumber("Migrants", 1, 8, 2, 1);
        _seed = AddSeed();
        _showRef = new CheckBox { Content = "Overlay reference target", IsChecked = false };
        _guidedPolish = new CheckBox { Content = "Problem-aware pin polish", IsChecked = true };
        AddParameter("Display & search", new StackPanel { Spacing = 4, Children = { _showRef, _guidedPolish } });

        _topologyBox = new ComboBox { ItemsSource = Enum.GetValues<MigrationTopology>(), SelectedItem = MigrationTopology.Ring };
        AddParameter("Migration topology", _topologyBox);
        _islandCount = AddEngineNumber("Islands", 2, 6, 4, 1);
        _islandPop = AddEngineNumber("Pop / island", 16, 160, 48, 8);
        _migrationInterval = AddEngineNumber("Migrate every", 5, 100, 20, 5);
        _mutationRate = AddEngineNumber("Base mut rate", 0, 1, 0.30, 0.05);

        _subjectBox.SelectionChanged += (_, _) =>
        {
            if (_subjectBox.SelectedItem is StringArtSubject s)
            {
                _currentSubject = s;
                _loom.SetPreviewTarget(s.TargetDarkness);
                RestartIfActive();
            }
        };
        _showRef.IsCheckedChanged += (_, _) => { _loom.ShowReference = _showRef.IsChecked == true; _loom.InvalidateVisual(); };

        var stage = new Grid { ColumnDefinitions = new ColumnDefinitions("1.3*,12,1*") };
        var loomCard = Group("Circular 144-pin string art loom", _loom);
        var archCard = Group("Heterogeneous IslandModel archipelago", _archipelago);
        Grid.SetColumn(loomCard, 0);
        Grid.SetColumn(archCard, 2);
        stage.Children.Add(loomCard);
        stage.Children.Add(archCard);

        var kpis = Ui.KpiStrip(
            ("Generation", _gen),
            ("Best RMSE", _bestErr),
            ("Leading island", _bestIsland),
            ("Migrations", _migrations),
            ("Total population", _totalPop),
            ("Thread chords", _chordsVal),
            ("Time / gen", _genTime),
            ("Elapsed", _elapsed));

        var logToggle = Ui.AxisToggles(logX => _progress.LogX = logX, logY => _progress.LogY = logY);
        var chart = Group("Global best portrait error (RMSE)", _progress, headerRight: logToggle);

        Build("Circular Loom String Art", stage,
            "IslandModel evolves non-permutation Span<byte> nail sequences using custom [Crossover<LoomSpliceCrossover>] (rim-matched thread splicing) and combined sequence mutations ([InversionMutation], [OrOptMutation], [DisplacementMutation]).",
            kpis, chart);
    }

    private async void OpenCustomImage()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a portrait image",
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });
        if (files.Count == 0) return;
        await using var stream = await files[0].OpenReadAsync();
        using var bmp = new Bitmap(stream);
        var custom = StringArtSubject.FromBitmap(files[0].Name, bmp);
        _subjects.Add(custom);
        _subjectBox.ItemsSource = null;
        _subjectBox.ItemsSource = _subjects;
        _subjectBox.SelectedItem = custom;
    }

    protected override Action<RunContext> Prepare(bool warm)
    {
        int chords = ReadInt(_chords);
        float ink = Math.Clamp(60f / chords, 0.025f, 0.24f) * (float)Read(_ink) / 100;
        var problem = new StringArtProblem(_currentSubject.TargetDarkness, chords, ink, _guidedPolish.IsChecked == true);

        int count = ReadInt(_islandCount);
        int perIslandPop = ReadInt(_islandPop);
        float baseMut = (float)Read(_mutationRate);
        var topo = _topologyBox.SelectedItem is MigrationTopology t ? t : MigrationTopology.Ring;

        var islandOptions = new IslandOptions
        {
            Count = count,
            MigrationInterval = ReadInt(_migrationInterval),
            MigrantCount = ReadInt(_migrants),
            Seed = _seed(),
            Topology = topo,
            MaxDegreeOfParallelism = EngineThreads,
        };

        _progress.Clear();
        if (!warm)
        {
            _loom.ClearFrame();
            _archipelago.UpdateFrame(null);
        }

        return run => Work(run, problem, islandOptions, perIslandPop, baseMut);
    }

    private void Work(RunContext run, StringArtProblem problem, IslandOptions islandOptions, int perIslandPop, float baseMut)
    {
        var islands = new IslandModel<ThreadLoom>(problem, islandOptions, (i, defaults) =>
        {
            float scale = IslandRateScales[i % IslandRateScales.Length];
            int tourn = IslandTournaments[i % IslandTournaments.Length];
            return defaults with
            {
                PopulationSize = perIslandPop,
                EliteCount = Math.Max(2, perIslandPop / 20),
                Selection = Selection.Tournament(tourn, replacement: false),
                MutationRate = Rate.Fixed(Math.Min(1f, baseMut * scale)),
                CrossoverRate = 0.90f,
            };
        });

        var improvements = new List<Improvement>();
        var elapsed = islands.Elapsed;
        double genMs = 0;

        void Note(IslandModel<ThreadLoom> m) => improvements.Add(new(m.Generation, m.BestFitness));

        void Publish()
        {
            int count = islands.Islands.Count;
            var summaries = new IslandSummary[count];
            for (int i = 0; i < count; i++)
            {
                var isl = islands.Islands[i];
                summaries[i] = new IslandSummary(
                    i, isl.BestFitness,
                    IslandRateScales[i % IslandRateScales.Length],
                    IslandTournaments[i % IslandTournaments.Length],
                    isl.Best.Pins.ToArray());
            }

            var frame = new StringArtFrame(
                islands.Generation, islands.Migrations, islands.BestIslandIndex,
                islands.BestFitness, genMs, islands.Elapsed, islandOptions.Topology,
                islands.Best.Pins.ToArray(), problem.TargetDarkness, problem.InkWeight, summaries);

            Improvement[] newImps = [.. improvements];
            improvements.Clear();
            int totalPop = islands.TotalPopulationSize;
            int chordCount = problem.ChordCount;

            run.Post(() =>
            {
                _loom.UpdateFrame(frame);
                _archipelago.UpdateFrame(frame);
                _progress.Add(newImps, frame.Generation);
                ShowStats(frame, totalPop, chordCount);
            });
        }

        Note(islands);
        islands.BestImproved += Note;
        islands.GenerationCompleted += m =>
        {
            genMs = (m.Elapsed - elapsed).TotalMilliseconds;
            elapsed = m.Elapsed;
            run.AfterGeneration(Publish);
        };

        Publish();
        run.WaitWhilePaused();
        islands.Run(int.MaxValue, run.Token);
    }

    private void ShowStats(StringArtFrame f, int totalPop, int chords)
    {
        _gen.Text = f.Generation.ToString("N0", CultureInfo.InvariantCulture);
        _bestErr.Text = f.BestError.ToString("0.0000", CultureInfo.InvariantCulture);
        _bestIsland.Text = FormattableString.Invariant($"Island #{f.BestIslandIndex + 1}");
        _migrations.Text = f.Migrations.ToString("N0", CultureInfo.InvariantCulture);
        _totalPop.Text = totalPop.ToString("N0", CultureInfo.InvariantCulture);
        _chordsVal.Text = chords.ToString("N0", CultureInfo.InvariantCulture);
        if (f.GenMs > 0) _genTime.Text = f.GenMs.ToString("0.00", CultureInfo.InvariantCulture) + " ms";
        _elapsed.Text = f.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
    }
}
