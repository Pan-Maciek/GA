using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

public enum FoliageStyle : byte { Emerald, Jade, Golden, Autumn }

/// <summary>
/// Mixed-type per-depth branching rule: combines bounded floats, a boolean center-shoot switch,
/// and a foliage-style enum so every field is bred with its own domain and operator.
/// </summary>
public struct BranchTier
{
    [Domain(0.14, 1.15), SbxCrossover(10), PolynomialMutation(15)] public float LeftAngle;
    [Domain(0.14, 1.15), SbxCrossover(10), PolynomialMutation(15)] public float RightAngle;
    [Domain(0.45, 0.84), SbxCrossover(10), PolynomialMutation(15)] public float LengthDecay;
    [Domain(-0.55, 0.65), SbxCrossover(10), PolynomialMutation(15)] public float Phototropism;
    public bool CenterShoot;
}

/// <summary>
/// Botanical tree genome combining Gray-coded <c>[Binary]</c> trunk genes, <c>MutationRateFactor</c> scaling,
/// a foliage enum, and a mixed-type <c>Span&lt;BranchTier&gt;</c> describing each recursion level.
/// </summary>
[Genome]
public readonly ref partial struct TreeGenome
{
    public const int Depth = 5;

    [Binary(Bits = 12), Gene(MutationRateFactor = 0.6), Domain(0.10, 0.34)]
    public partial float TrunkLength { get; set; }

    [Binary(Bits = 12), Gene(MutationRateFactor = 0.6), Domain(-0.35, 0.35)]
    public partial float TrunkLean { get; set; }

    [Gene(MutationRateFactor = 1.2), Domain(0.016, 0.056), SbxCrossover(10), PolynomialMutation(15)]
    public partial ref float LeafRadius { get; }

    [Gene(MutationRateFactor = 0.5)]
    public partial FoliageStyle Foliage { get; set; }

    [Gene(Length = Depth, MutationRateFactor = 1.1)]
    public partial Span<BranchTier> Tiers { get; }
}

/// <summary>
/// Quality-Diversity botanical evaluation: maximizes net photosynthetic return (sunlight captured minus wood cost)
/// across a 2D <see cref="CanopyWidth"/> × <see cref="TreeHeight"/> behavioral field guide, with a mechanical torque constraint.
/// </summary>
public readonly record struct TreeResult(
    [Fitness(Goal.Maximize)] double Vitality,
    [Descriptor(0.10, 0.90, Bins = 10)] double CanopyWidth,
    [Descriptor(0.16, 0.92, Bins = 10)] double TreeHeight,
    [Constraint] double StabilityViolation);

public readonly record struct TreeBranch(Vector2 A, Vector2 B, float Thickness, byte Depth);
public readonly record struct LeafCluster(Vector2 Pos, float Radius, float Sunlit);

/// <summary>Per-thread scratch buffers for branch generation and 1D vertical sun-ray occlusion.</summary>
public sealed class TreeWorkspace
{
    public const int MaxBranches = 360;
    public const int MaxLeaves = 280;
    public const int SunColumns = 96;

    public readonly TreeBranch[] Branches = new TreeBranch[MaxBranches];
    public readonly LeafCluster[] Leaves = new LeafCluster[MaxLeaves];
    public readonly float[] LightLeft = new float[SunColumns];
    public int BranchCount;
    public int LeafCount;
}

public sealed record ForestBiome(string Name, float SunAngleDeg, float WindLoad, float WoodCost)
{
    public static readonly ForestBiome[] All =
    [
        new("Golden Noon Meadow", SunAngleDeg: 8f, WindLoad: 0.45f, WoodCost: 0.42f),
        new("Sunset Cliffside", SunAngleDeg: 34f, WindLoad: 0.85f, WoodCost: 0.46f),
        new("Bonsai Mountain Wind", SunAngleDeg: -26f, WindLoad: 1.25f, WoodCost: 0.52f),
        new("Tropical Canopy", SunAngleDeg: 0f, WindLoad: 0.30f, WoodCost: 0.32f),
    ];

    public override string ToString() => Name;
}

/// <summary>
/// Evaluates recursive botanical trees under directional sunlight with self-shadowing leaf occlusion
/// and center-of-mass stability constraints.
/// </summary>
[Problem]
public sealed partial class TreeProblem(float sunAngleDeg, float windLoad, float woodCost)
{
    public const float GroundY = 0.91f;
    public const float RootX = 0.50f;
    public const double QdScoreOffset = 1.0;

    public float SunAngleRad => sunAngleDeg * MathF.PI / 180f;
    public float SunAngleDeg => sunAngleDeg;
    public float WindLoad => windLoad;
    public float WoodCost => woodCost;

    [Workspace]
    public static TreeWorkspace CreateWorkspace() => new();

    [Evaluate]
    public TreeResult Evaluate(TreeGenome g, TreeWorkspace ws)
    {
        BuildGeometry(g, ws, out float minX, out float maxX, out float minY, out float woodMass, out float torqueMoment, out float outOfBounds);

        // Directional sun-ray occlusion: project leaves perpendicular to incoming sun rays and sort top-to-bottom along ray
        float sunRad = SunAngleRad;
        var (sinS, cosS) = MathF.SinCos(sunRad);
        // Sun rays come from direction (-sinS, +cosS) downward; perpendicular coordinate u = (x - 0.5)*cosS + (y - 0.5)*sinS
        // Depth along sun ray (smaller = higher / closer to the sun): depth = -(x - 0.5)*sinS + (y - 0.5)*cosS
        var light = ws.LightLeft;
        Array.Fill(light, 1.0f);

        // Simple two-pass occlusion: sort leaves by depth (insertion sort is fast for <= 260 leaves and zero-alloc)
        int leafCount = ws.LeafCount;
        var leaves = ws.Leaves;
        for (int i = 1; i < leafCount; i++)
        {
            var cur = leaves[i];
            float curD = -(cur.Pos.X - 0.5f) * sinS + (cur.Pos.Y - 0.5f) * cosS;
            int j = i - 1;
            while (j >= 0)
            {
                var p = leaves[j].Pos;
                float d = -(p.X - 0.5f) * sinS + (p.Y - 0.5f) * cosS;
                if (d <= curD) break;
                leaves[j + 1] = leaves[j];
                j--;
            }
            leaves[j + 1] = cur;
        }

        double totalLight = 0;
        const int cols = TreeWorkspace.SunColumns;
        for (int i = 0; i < leafCount; i++)
        {
            var lf = leaves[i];
            float u = (lf.Pos.X - 0.5f) * cosS + (lf.Pos.Y - 0.5f) * sinS + 0.5f;
            int c0 = Math.Clamp((int)MathF.Floor((u - lf.Radius) * cols), 0, cols - 1);
            int c1 = Math.Clamp((int)MathF.Ceiling((u + lf.Radius) * cols), 0, cols - 1);
            double captured = 0;
            int hitCols = 0;
            for (int c = c0; c <= c1; c++)
            {
                float avail = light[c];
                float absorb = avail * 0.62f; // translucent canopy lets dappled light filter to lower tiers
                light[c] = avail - absorb;
                captured += absorb;
                hitCols++;
            }
            float litFrac = hitCols > 0 ? (float)(captured / (hitCols * 0.62)) : 0f;
            leaves[i] = lf with { Sunlit = litFrac };
            totalLight += captured;
        }

        double sunReward = totalLight / cols * 4.8;
        double vitality = sunReward - woodCost * woodMass - 0.08 * windLoad * Math.Abs(torqueMoment);

        double width = Math.Clamp(maxX - minX, 0.05, 0.96);
        double height = Math.Clamp(GroundY - minY, 0.05, 0.94);

        // Mechanical stability & boundary constraint: prevent extreme tipping or roots/branches poking below ground
        double maxMoment = 0.24 / Math.Max(0.35, windLoad);
        double stabilityViol = Math.Max(0.0, Math.Abs(torqueMoment) - maxMoment) * 4.0 + outOfBounds;
        return new(vitality, width, height, stabilityViol);
    }

    public static void BuildGeometry(
        TreeGenome g, TreeWorkspace ws,
        out float minX, out float maxX, out float minY,
        out float woodMass, out float torqueMoment, out float outOfBounds)
    {
        ws.BranchCount = 0;
        ws.LeafCount = 0;
        minX = maxX = RootX;
        minY = GroundY;
        woodMass = 0f;
        torqueMoment = 0f;
        outOfBounds = 0f;

        var tiers = g.Tiers;
        float leafR = g.LeafRadius;

        var root = new Vector2(RootX, GroundY);
        float trunkAngle = -MathF.PI * 0.5f + g.TrunkLean;
        float trunkLen = g.TrunkLength;
        float trunkThick = 0.022f;

        var (sin0, cos0) = MathF.SinCos(trunkAngle);
        var top = root + new Vector2(cos0 * trunkLen, sin0 * trunkLen);
        ws.Branches[ws.BranchCount++] = new(root, top, trunkThick, 0);
        woodMass += trunkLen * trunkThick * 18f;
        torqueMoment += (top.X - RootX) * trunkLen * 0.5f;
        UpdateBounds(top, ref minX, ref maxX, ref minY, ref outOfBounds);

        Grow(top, trunkAngle, trunkLen, trunkThick * 0.72f, 0, tiers, leafR, ws,
            ref minX, ref maxX, ref minY, ref woodMass, ref torqueMoment, ref outOfBounds);
    }

    private static void Grow(
        Vector2 origin, float heading, float parentLen, float thick, int depth,
        ReadOnlySpan<BranchTier> tiers, float leafR, TreeWorkspace ws,
        ref float minX, ref float maxX, ref float minY,
        ref float woodMass, ref float torqueMoment, ref float outOfBounds)
    {
        if (depth >= tiers.Length || ws.BranchCount >= TreeWorkspace.MaxBranches - 3)
        {
            if (ws.LeafCount < TreeWorkspace.MaxLeaves)
            {
                ws.Leaves[ws.LeafCount++] = new(origin, leafR, 1f);
                minX = Math.Min(minX, origin.X - leafR);
                maxX = Math.Max(maxX, origin.X + leafR);
                minY = Math.Min(minY, origin.Y - leafR);
            }
            return;
        }

        ref readonly var tier = ref tiers[depth];
        float len = parentLen * tier.LengthDecay;
        float nextThick = thick * 0.68f;
        float photo = tier.Phototropism;

        // Upward phototropism pulls angle gently toward -pi/2
        float UpBias(float a)
        {
            float diff = -MathF.PI * 0.5f - a;
            while (diff > MathF.PI) diff -= MathF.Tau;
            while (diff < -MathF.PI) diff += MathF.Tau;
            return a + diff * photo * 0.45f;
        }

        // Left child
        SpawnChild(origin, UpBias(heading - tier.LeftAngle), len, thick, nextThick, depth, tiers, leafR, ws,
            ref minX, ref maxX, ref minY, ref woodMass, ref torqueMoment, ref outOfBounds);

        // Right child
        SpawnChild(origin, UpBias(heading + tier.RightAngle), len, thick, nextThick, depth, tiers, leafR, ws,
            ref minX, ref maxX, ref minY, ref woodMass, ref torqueMoment, ref outOfBounds);

        // Optional central leader shoot (boolean gene!)
        if (tier.CenterShoot && depth < 3 && ws.BranchCount < TreeWorkspace.MaxBranches - 4)
        {
            SpawnChild(origin, UpBias(heading + (tier.RightAngle - tier.LeftAngle) * 0.2f), len * 0.86f, thick * 0.85f, nextThick, depth + 1, tiers, leafR, ws,
                ref minX, ref maxX, ref minY, ref woodMass, ref torqueMoment, ref outOfBounds);
        }
    }

    private static void SpawnChild(
        Vector2 origin, float angle, float len, float thick, float nextThick, int depth,
        ReadOnlySpan<BranchTier> tiers, float leafR, TreeWorkspace ws,
        ref float minX, ref float maxX, ref float minY,
        ref float woodMass, ref float torqueMoment, ref float outOfBounds)
    {
        if (ws.BranchCount >= TreeWorkspace.MaxBranches) return;
        var (sin, cos) = MathF.SinCos(angle);
        var tip = origin + new Vector2(cos * len, sin * len);
        ws.Branches[ws.BranchCount++] = new(origin, tip, thick, (byte)(depth + 1));

        woodMass += len * thick * 18f;
        torqueMoment += (tip.X - RootX) * len * (1f + 0.15f * depth);
        UpdateBounds(tip, ref minX, ref maxX, ref minY, ref outOfBounds);

        // Add subtle mid-canopy foliage on outer tiers
        if (depth >= tiers.Length - 2 && ws.LeafCount < TreeWorkspace.MaxLeaves)
            ws.Leaves[ws.LeafCount++] = new(tip, leafR * (depth == tiers.Length - 1 ? 1.0f : 0.72f), 1f);

        Grow(tip, angle, len, nextThick, depth + 1, tiers, leafR, ws,
            ref minX, ref maxX, ref minY, ref woodMass, ref torqueMoment, ref outOfBounds);
    }

    private static void UpdateBounds(Vector2 p, ref float minX, ref float maxX, ref float minY, ref float outOfBounds)
    {
        minX = Math.Min(minX, p.X);
        maxX = Math.Max(maxX, p.X);
        minY = Math.Min(minY, p.Y);
        if (p.Y > GroundY - 0.015f) outOfBounds += (p.Y - (GroundY - 0.015f)) * 8f;
        if (p.X < 0.03f) outOfBounds += (0.03f - p.X) * 6f;
        if (p.X > 0.97f) outOfBounds += (p.X - 0.97f) * 6f;
        if (p.Y < 0.03f) outOfBounds += (0.03f - p.Y) * 6f;
    }
}

/// <summary>Compact pre-rendered geometry for one evolved species in the MAP-Elites botanical atlas.</summary>
public sealed record TreeSpeciesSnapshot(
    int CellIndex,
    bool Feasible,
    double Vitality,
    double Width,
    double Height,
    FoliageStyle Style,
    TreeBranch[] Branches,
    LeafCluster[] Leaves,
    float[] GroundLight);

public sealed record TreeArchiveFrame(
    int Generation,
    long Evaluations,
    int Bins,
    int FilledCells,
    int FeasibleCells,
    int CellCount,
    double QdScore,
    double BestVitality,
    int BestCellIndex,
    double BatchMs,
    TimeSpan Elapsed,
    float SunAngleDeg,
    TreeSpeciesSnapshot?[] Species);

/// <summary>
/// Golden-hour botanical studio canvas: renders volumetric sunbeams, cast shadow strip on the meadow floor,
/// gently swaying bark branches, and sunlit translucent foliage clusters.
/// </summary>
public sealed class TreeSpecimenCanvas : UnitCanvas
{
    private readonly DispatcherTimer _timer;
    private TreeArchiveFrame? _frame;
    private int _selectedCell = -1;
    private double _windPhase;

    public TreeSpecimenCanvas()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        _timer.Tick += (_, _) => { _windPhase += 0.045; if (_frame != null) InvalidateVisual(); };
    }

    public float PreviewSunDeg { get; set; } = 8f;

    public void UpdateFrame(TreeArchiveFrame? frame, int selectedCell)
    {
        _frame = frame;
        _selectedCell = selectedCell;
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        var sq = Square;
        bool dark = Ui.IsDark(this);

        // Warm sunlit atmospheric sky gradient
        var sky = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.2, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.8, 1, RelativeUnit.Relative),
            GradientStops = dark
                ?
                [
                    new GradientStop(Color.Parse("#0B1324"), 0.0),
                    new GradientStop(Color.Parse("#132035"), 0.55),
                    new GradientStop(Color.Parse("#1A2937"), 0.88),
                    new GradientStop(Color.Parse("#14221E"), 1.0),
                ]
                :
                [
                    new GradientStop(Color.Parse("#DBEAFE"), 0.0),
                    new GradientStop(Color.Parse("#EFF6FF"), 0.55),
                    new GradientStop(Color.Parse("#FEF9C3"), 0.88),
                    new GradientStop(Color.Parse("#DCFCE7"), 1.0),
                ],
        };
        context.FillRectangle(sky, sq, 6);

        using (context.PushClip(sq))
        {
            float sunDeg = _frame?.SunAngleDeg ?? PreviewSunDeg;
            float sunRad = sunDeg * MathF.PI / 180f;

            // Volumetric diagonal sunbeams
            var beamPen = new Pen(new SolidColorBrush(Color.Parse(dark ? "#FDE68A" : "#F59E0B"), dark ? 0.055 : 0.08), sq.Width * 0.06);
            double dx = Math.Sin(sunRad) * sq.Height;
            for (int i = -1; i <= 5; i++)
            {
                double topX = sq.X + sq.Width * (i * 0.22 + 0.05);
                context.DrawLine(beamPen, new Point(topX, sq.Top - 20), new Point(topX - dx, sq.Bottom + 20));
            }

            // Meadow ground
            double gy = ToScreen(0, TreeProblem.GroundY).Y;
            var groundRect = new Rect(sq.X, gy, sq.Width, sq.Bottom - gy);
            context.FillRectangle(new SolidColorBrush(Color.Parse(dark ? "#13221A" : "#BBF7D0")), groundRect);
            context.DrawLine(new Pen(new SolidColorBrush(Color.Parse(dark ? "#22543D" : "#4ADE80")), 1.6), new Point(sq.X, gy), new Point(sq.Right, gy));

            TreeSpeciesSnapshot? spec = _frame != null && _selectedCell >= 0 && _selectedCell < _frame.Species.Length
                ? _frame.Species[_selectedCell]
                : null;

            if (spec != null)
            {
                // Cast shadow bar along the forest floor showing actual absorbed sunlight
                int cols = spec.GroundLight.Length;
                double colW = sq.Width / cols;
                for (int c = 0; c < cols; c++)
                {
                    float shade = 1f - spec.GroundLight[c];
                    if (shade > 0.04f)
                        context.FillRectangle(new SolidColorBrush(Colors.Black, shade * (dark ? 0.55 : 0.24)),
                            new Rect(sq.X + c * colW, gy, colW + 0.5, 9));
                }

                double sway = Math.Sin(_windPhase) * 0.010;
                Point Sway(Vector2 p)
                {
                    double heightAbove = Math.Max(0, TreeProblem.GroundY - p.Y);
                    double sx = p.X + sway * heightAbove * heightAbove * 2.4;
                    return ToScreen(sx, p.Y);
                }

                // Branches (woody bark with subtle highlight)
                var barkDark = Color.Parse(dark ? "#5C4033" : "#4E342E");
                var barkLight = Color.Parse(dark ? "#92684B" : "#795548");
                foreach (var br in spec.Branches)
                {
                    double w = Math.Max(1.4, br.Thickness * sq.Width);
                    var a = Sway(br.A);
                    var b = Sway(br.B);
                    context.DrawLine(new Pen(new SolidColorBrush(barkDark), w + 1.2, lineCap: PenLineCap.Round), a, b);
                    context.DrawLine(new Pen(new SolidColorBrush(barkLight), Math.Max(1, w * 0.55), lineCap: PenLineCap.Round), a, b);
                }

                // Sunlit translucent foliage clusters
                var (shadeCol, litCol) = Palette(spec.Style);
                foreach (var lf in spec.Leaves)
                {
                    var pt = Sway(lf.Pos);
                    double r = lf.Radius * sq.Width;
                    var col = LerpColor(shadeCol, litCol, Math.Clamp(lf.Sunlit, 0f, 1f));
                    context.DrawEllipse(new SolidColorBrush(col, dark ? 0.56 : 0.62), null, pt, r, r * 0.88);
                    if (lf.Sunlit > 0.45f)
                        context.DrawEllipse(new SolidColorBrush(Color.Parse("#FEF08A"), lf.Sunlit * 0.22), null, pt - new Point(r * 0.2, r * 0.2), r * 0.55, r * 0.5);
                }

                string hud = FormattableString.Invariant(
                    $"{spec.Style} · vitality {spec.Vitality:0.00} · W={spec.Width * 100:0}% H={spec.Height * 100:0}%");
                var dot = new SolidColorBrush(spec.Feasible ? Color.Parse("#10B981") : Color.Parse("#F59E0B"));
                Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), hud, dot: dot);
            }
            else
            {
                Ui.DrawEmptyState(context, this, sq, "Botanical meadow ready",
                    "Press Start to illuminate a 2D field guide of sunlit tree species");
            }
        }

        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }

    public static (Color Shade, Color Lit) Palette(FoliageStyle style) => style switch
    {
        FoliageStyle.Emerald => (Color.Parse("#065F46"), Color.Parse("#34D399")),
        FoliageStyle.Jade => (Color.Parse("#115E59"), Color.Parse("#2DD4BF")),
        FoliageStyle.Golden => (Color.Parse("#4D7C0F"), Color.Parse("#BEF264")),
        _ => (Color.Parse("#B45309"), Color.Parse("#FB923C")),
    };

    private static Color LerpColor(Color a, Color b, float t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t));
}

/// <summary>
/// Illustrated MAP-Elites botanical atlas: every occupied cell in the Canopy Width × Tree Height grid
/// renders an actual miniature silhouette of its evolved tree species.
/// </summary>
public sealed class TreeAtlasCanvas : Control
{
    private const double PadLeft = 24, PadRight = 8, PadTop = 8, PadBottom = 26;
    private TreeArchiveFrame? _frame;
    private int _selectedCell = -1;
    private bool _pinned;

    public event Action<int, bool>? SpeciesSelected;

    public void UpdateFrame(TreeArchiveFrame? frame, int selectedCell, bool pinned)
    {
        _frame = frame;
        _selectedCell = selectedCell;
        _pinned = pinned;
        InvalidateVisual();
    }

    private Rect GridRect()
    {
        double aw = Math.Max(1, Bounds.Width - PadLeft - PadRight);
        double ah = Math.Max(1, Bounds.Height - PadTop - PadBottom);
        double side = Math.Min(aw, ah);
        return new Rect(PadLeft + (aw - side) / 2, PadTop + (ah - side) / 2, side, side);
    }

    private int HitCell(Point p)
    {
        if (_frame == null) return -1;
        var g = GridRect();
        if (!g.Contains(p)) return -1;
        int bins = _frame.Bins;
        int bx = Math.Clamp((int)((p.X - g.X) / g.Width * bins), 0, bins - 1);
        // Invert Y so taller trees sit at the top of the field guide!
        int by = Math.Clamp(bins - 1 - (int)((p.Y - g.Y) / g.Height * bins), 0, bins - 1);
        return bx * bins + by;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_pinned || _frame == null) return;
        int cell = HitCell(e.GetPosition(this));
        if (cell >= 0 && cell < _frame.Species.Length && _frame.Species[cell] != null && cell != _selectedCell)
            SpeciesSelected?.Invoke(cell, false);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _frame == null) return;
        int cell = HitCell(e.GetPosition(this));
        if (cell >= 0 && cell < _frame.Species.Length && _frame.Species[cell] != null)
            SpeciesSelected?.Invoke(cell, !(_pinned && cell == _selectedCell));
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var g = GridRect();
        bool dark = Ui.IsDark(this);
        context.FillRectangle(new SolidColorBrush(Color.Parse(dark ? "#0D131D" : "#F1F5F9")), g, 4);

        if (_frame == null)
        {
            Ui.DrawEmptyState(context, this, g, "Field guide empty", "Mini tree silhouettes appear here");
            context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), g, 4, 4);
            return;
        }

        int bins = _frame.Bins;
        double cw = g.Width / bins;
        double ch = g.Height / bins;

        for (int bx = 0; bx < bins; bx++)
        {
            for (int by = 0; by < bins; by++)
            {
                int cell = bx * bins + by;
                var spec = _frame.Species[cell];
                if (spec == null) continue;

                // Tall trees at top row
                int row = bins - 1 - by;
                var rect = new Rect(g.X + bx * cw + 0.6, g.Y + row * ch + 0.6, Math.Max(2, cw - 1.2), Math.Max(2, ch - 1.2));

                double q = Math.Clamp((spec.Vitality + 0.2) / 3.2, 0.0, 1.0);
                var bgCol = spec.Feasible
                    ? Color.FromArgb((byte)(dark ? 58 : 48), (byte)(16 + 40 * q), (byte)(120 + 110 * q), (byte)(90 + 30 * q))
                    : Color.FromArgb(42, 239, 68, 68);
                context.FillRectangle(new SolidColorBrush(bgCol), rect, 2);

                // Draw miniature silhouette of this exact evolved tree inside the tile!
                var (_, litCol) = TreeSpecimenCanvas.Palette(spec.Style);
                var leafBrush = new SolidColorBrush(litCol, dark ? 0.80 : 0.72);
                var trunkPen = new Pen(new SolidColorBrush(Color.Parse(dark ? "#A17F64" : "#5D4037")), Math.Max(0.8, cw * 0.035));

                for (int i = 0; i < spec.Branches.Length; i += (spec.Branches.Length > 90 ? 2 : 1))
                {
                    var br = spec.Branches[i];
                    if (br.Depth > 3) continue;
                    var a = new Point(rect.X + br.A.X * rect.Width, rect.Y + br.A.Y * rect.Height);
                    var b = new Point(rect.X + br.B.X * rect.Width, rect.Y + br.B.Y * rect.Height);
                    context.DrawLine(trunkPen, a, b);
                }
                int step = Math.Max(1, spec.Leaves.Length / 18);
                for (int i = 0; i < spec.Leaves.Length; i += step)
                {
                    var lf = spec.Leaves[i];
                    double r = Math.Max(1.2, lf.Radius * rect.Width * 1.15);
                    context.DrawEllipse(leafBrush, null, new Point(rect.X + lf.Pos.X * rect.Width, rect.Y + lf.Pos.Y * rect.Height), r, r);
                }

                if (cell == _selectedCell)
                {
                    var pen = new Pen(new SolidColorBrush(_pinned ? Color.Parse("#FACC15") : Color.Parse("#38BDF8")), 2);
                    context.DrawRectangle(null, pen, rect, 2, 2);
                }
            }
        }

        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), g, 4, 4);

        var muted = Ui.Resolve(this, Ui.TextMuted);
        var xLbl = ChartAxis.Mono("Canopy Width →", muted);
        context.DrawText(xLbl, new Point(g.X + (g.Width - xLbl.Width) / 2, g.Bottom + 5));
        var yLbl = ChartAxis.Mono("H", muted);
        context.DrawText(yLbl, new Point(Math.Max(2, g.X - yLbl.Width - 6), g.Y + (g.Height - yLbl.Height) / 2));
    }
}

/// <summary>
/// Botanical Forest Field Guide powered by <see cref="MapElites{TGenome}"/>:
/// showcases Gray-coded <c>[Binary]</c> genes, mixed-type structs, and <c>MutationRateFactor</c> scaling.
/// </summary>
public sealed class TreePage : RunPage
{
    private readonly TreeSpecimenCanvas _specimen = new();
    private readonly TreeAtlasCanvas _atlas = new();
    private readonly QdMetricChart _covChart = new(coverageMode: true) { Height = 74 };
    private readonly QdMetricChart _qdChart = new(coverageMode: false) { Height = 74 };

    private readonly TextBlock _batches = Value(), _coverage = Value(highlight: true), _feasible = Value(), _qdScore = Value();
    private readonly TextBlock _bestVit = Value(), _evals = Value(), _batchTime = Value(), _elapsed = Value();

    private readonly ComboBox _biome;
    private readonly NumericUpDown _sunAngle, _windLoad, _bins, _batchSize, _mutationRate;
    private readonly Button _tourButton;
    private readonly DispatcherTimer _tourTimer;
    private bool _touring;
    private int _selectedCell = -1;
    private bool _pinned;
    private TreeArchiveFrame? _lastFrame;

    public TreePage() : base(generationsPerSecond: 60)
    {
        _tourButton = AddButton("Tour forest", ToggleTour);
        AddButton("Best species", () =>
        {
            if (_lastFrame is { BestCellIndex: >= 0 } f) SelectCell(f.BestCellIndex, pinned: true);
        });

        _biome = new ComboBox { ItemsSource = ForestBiome.All, SelectedIndex = 0 };
        AddParameter("Biome", _biome);
        _sunAngle = AddNumber("Sun angle (°)", -45, 45, 8, 5);
        _windLoad = AddNumber("Wind load", 0.2, 1.5, 0.45, 0.1);
        _bins = AddNumber("Atlas grid", 6, 14, 10, 2);

        _batchSize = AddEngineNumber("Batch size", 16, 256, 64, 16);
        _mutationRate = AddEngineNumber("Mutation rate", 0, 1, 0.14, 0.02);

        _biome.SelectionChanged += (_, _) =>
        {
            if (_biome.SelectedItem is ForestBiome b)
            {
                _sunAngle.Value = (decimal)b.SunAngleDeg;
                _windLoad.Value = (decimal)b.WindLoad;
                _specimen.PreviewSunDeg = b.SunAngleDeg;
                _specimen.InvalidateVisual();
                RestartIfActive();
            }
        };
        _sunAngle.ValueChanged += (_, _) => { _specimen.PreviewSunDeg = (float)Read(_sunAngle); _specimen.InvalidateVisual(); };

        _atlas.SpeciesSelected += (cell, pinned) =>
        {
            if (_touring) SetTouring(false);
            SelectCell(cell, pinned);
        };

        _tourTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _tourTimer.Tick += (_, _) => OnTourTick();

        var stage = new Grid { ColumnDefinitions = new ColumnDefinitions("1.2*,12,1.15*") };
        var specCard = Group("Sunlit specimen (live wind sway)", _specimen);
        var atlasCard = Group("MAP-Elites illustrated botanical field guide", _atlas);
        Grid.SetColumn(specCard, 0);
        Grid.SetColumn(atlasCard, 2);
        stage.Children.Add(specCard);
        stage.Children.Add(atlasCard);

        var kpis = BuildKpiStrip(
            ("Batches", _batches),
            ("Atlas coverage", _coverage),
            ("Feasible species", _feasible),
            ("QD-Score", _qdScore),
            ("Best vitality", _bestVit),
            ("Evaluations", _evals),
            ("Time / batch", _batchTime),
            ("Elapsed", _elapsed));

        var logToggle = BuildLogXToggle(logX => { _covChart.LogX = logX; _qdChart.LogX = logX; });
        var charts = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*") };
        var c1 = Group("Species coverage (%)", _covChart);
        var c2 = Group("Quality-Diversity score", _qdChart, headerRight: logToggle);
        Grid.SetColumn(c2, 2);
        charts.Children.Add(c1);
        charts.Children.Add(c2);

        Build("Botanical Forest Atlas", stage,
            "MAP-Elites illuminates an illustrated field guide of sunlight-seeking tree species (Width × Height) using Gray-coded [Binary] trunk genes, mixed-type branching structs, and per-gene MutationRateFactor.",
            kpis, charts);
    }

    private void ToggleTour() => SetTouring(!_touring);
    private void SetTouring(bool on)
    {
        _touring = on;
        _tourButton.Content = on ? "Stop tour" : "Tour forest";
        if (on) { _pinned = false; _tourTimer.Start(); }
        else _tourTimer.Stop();
    }

    private void OnTourTick()
    {
        if (_lastFrame == null) return;
        int n = _lastFrame.Species.Length;
        for (int step = 1; step <= n; step++)
        {
            int next = (_selectedCell + step) % n;
            if (_lastFrame.Species[next] is { Feasible: true })
            {
                SelectCell(next, pinned: false);
                return;
            }
        }
    }

    private void SelectCell(int cell, bool pinned)
    {
        _selectedCell = cell;
        _pinned = pinned;
        _specimen.UpdateFrame(_lastFrame, _selectedCell);
        _atlas.UpdateFrame(_lastFrame, _selectedCell, _pinned);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SetTouring(false);
        base.OnDetachedFromVisualTree(e);
    }

    protected override Action<RunContext> Prepare(bool warm)
    {
        var biome = _biome.SelectedItem as ForestBiome ?? ForestBiome.All[0];
        float sun = (float)Read(_sunAngle);
        float wind = (float)Read(_windLoad);
        int bins = ReadInt(_bins);
        var problem = new TreeProblem(sun, wind, biome.WoodCost);
        var options = new MapElitesOptions
        {
            BatchSize = ReadInt(_batchSize),
            InitialPopulationSize = ReadInt(_batchSize) * 3,
            Bins = [bins, bins],
            ClampDescriptors = true,
            MutationRate = Rate.Fixed((float)Read(_mutationRate)),
            CrossoverRate = 0.55f,
            MaxDegreeOfParallelism = EngineThreads,
        };

        _covChart.Clear();
        _qdChart.Clear();
        _lastFrame = null;
        _selectedCell = -1;
        _pinned = false;
        _specimen.UpdateFrame(null, -1);
        _atlas.UpdateFrame(null, -1, false);

        return run => Work(run, problem, options, bins);
    }

    private void Work(RunContext run, TreeProblem problem, MapElitesOptions options, int bins)
    {
        var qd = new MapElites<TreeGenome>(problem, options);
        var ws = new TreeWorkspace();
        var elapsed = qd.Elapsed;
        double batchMs = 0;

        void Publish()
        {
            int count = qd.CellCount;
            var species = new TreeSpeciesSnapshot?[count];
            int feasible = 0;
            var filled = qd.FilledCellIndices;
            for (int k = 0; k < filled.Length; k++)
            {
                int cell = filled[k];
                bool feas = qd.GetViolation(cell) == 0.0;
                if (feas) feasible++;
                var g = qd.GetElite(cell);
                var res = problem.Evaluate(g, ws);
                species[cell] = new TreeSpeciesSnapshot(
                    cell, feas, res.Vitality, res.CanopyWidth, res.TreeHeight, g.Foliage,
                    ws.Branches[..ws.BranchCount].ToArray(),
                    ws.Leaves[..ws.LeafCount].ToArray(),
                    ws.LightLeft.ToArray());
            }

            double qdScore = qd.ComputeQdScore(TreeProblem.QdScoreOffset);
            var frame = new TreeArchiveFrame(
                qd.Generation, qd.Evaluations, bins, qd.FilledCells, feasible, count,
                qdScore, qd.HasBest ? qd.BestFitness : double.NaN, qd.BestCellIndex,
                batchMs, qd.Elapsed, problem.SunAngleDeg, species);
            var sample = new QdSample(qd.Generation, (double)feasible / count, qd.Coverage, qdScore);

            run.Post(() =>
            {
                _lastFrame = frame;
                if (_selectedCell < 0 || _selectedCell >= frame.Species.Length || frame.Species[_selectedCell] == null)
                    _selectedCell = frame.BestCellIndex;
                _specimen.UpdateFrame(frame, _selectedCell);
                _atlas.UpdateFrame(frame, _selectedCell, _pinned);
                _covChart.Add(sample);
                _qdChart.Add(sample);
                ShowStats(frame);
            });
        }

        qd.GenerationCompleted += eng =>
        {
            batchMs = (eng.Elapsed - elapsed).TotalMilliseconds;
            elapsed = eng.Elapsed;
            run.AfterGeneration(Publish);
        };

        Publish();
        run.WaitWhilePaused();
        qd.Run(int.MaxValue, run.Token);
    }

    private void ShowStats(TreeArchiveFrame f)
    {
        _batches.Text = f.Generation.ToString("N0", CultureInfo.InvariantCulture);
        _evals.Text = f.Evaluations.ToString("N0", CultureInfo.InvariantCulture);
        _coverage.Text = FormattableString.Invariant($"{100.0 * f.FeasibleCells / f.CellCount:0.0}%");
        _feasible.Text = FormattableString.Invariant($"{f.FeasibleCells} / {f.CellCount}");
        _feasible[!TextBlock.ForegroundProperty] = Ui.Dynamic(f.FeasibleCells > 0 ? Ui.Success : Ui.Warning);
        _qdScore.Text = f.QdScore.ToString("0.0", CultureInfo.InvariantCulture);
        _bestVit.Text = double.IsFinite(f.BestVitality) ? f.BestVitality.ToString("0.000", CultureInfo.InvariantCulture) : "–";
        if (f.BatchMs > 0) _batchTime.Text = f.BatchMs.ToString("0.00", CultureInfo.InvariantCulture) + " ms";
        _elapsed.Text = f.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
    }

    private static TextBlock Value(bool highlight = false)
    {
        var tb = new TextBlock { Text = "–", FontSize = 14, FontWeight = FontWeight.SemiBold, FontFamily = Ui.MonoFont };
        if (highlight) tb[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.Accent);
        return tb;
    }

    private static Border BuildKpiStrip(params (string Label, TextBlock Value)[] items)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*,12,*,12,*"), RowDefinitions = new RowDefinitions("Auto,8,Auto") };
        for (int i = 0; i < items.Length; i++)
        {
            var label = new TextBlock { Text = items[i].Label.ToUpperInvariant(), FontSize = 10, FontWeight = FontWeight.SemiBold, LetterSpacing = 0.5 };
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
        var pill = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(2), Child = btn };
        pill[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgWell);
        pill[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);
        return pill;
    }
}
