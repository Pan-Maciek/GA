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
/// A rounded obstacle in unit-square coordinates: a circular pillar when <see cref="A"/> == <see cref="B"/>,
/// or a rounded wall capsule from <see cref="A"/> to <see cref="B"/> with half-thickness <see cref="Radius"/>.
/// </summary>
public readonly record struct ArmObstacle(Vector2 A, Vector2 B, float Radius)
{
    public bool IsPillar => Vector2.DistanceSquared(A, B) < 1e-6f;

    public Vector2 Center => (A + B) * 0.5f;

    public ArmObstacle Translate(Vector2 delta)
    {
        var a = A + delta;
        var b = B + delta;
        // Keep obstacle inside the visible workshop square
        float minX = Math.Min(a.X, b.X), maxX = Math.Max(a.X, b.X);
        float minY = Math.Min(a.Y, b.Y), maxY = Math.Max(a.Y, b.Y);
        float dx = 0, dy = 0;
        if (minX < 0.03f) dx = 0.03f - minX;
        else if (maxX > 0.97f) dx = 0.97f - maxX;
        if (minY < 0.03f) dy = 0.03f - minY;
        else if (maxY > 0.97f) dy = 0.97f - maxY;
        var clamped = new Vector2(dx, dy);
        return new(a + clamped, b + clamped, Radius);
    }

    public float DistanceToPoint(Vector2 p) => MathF.Sqrt(ArmGeometry.PointSegmentDistSq(p, A, B)) - Radius;
}

internal static class ArmGeometry
{
    public static float PointSegmentDistSq(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq < 1e-10f) return Vector2.DistanceSquared(p, a);
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f);
        var proj = a + ab * t;
        return Vector2.DistanceSquared(p, proj);
    }

    /// <summary>Exact squared Euclidean distance between segments (p1, q1) and (p2, q2).</summary>
    public static float SegmentSegmentDistSq(Vector2 p1, Vector2 q1, Vector2 p2, Vector2 q2)
    {
        var d1 = q1 - p1;
        var d2 = q2 - p2;
        var r = p1 - p2;
        float a = d1.LengthSquared();
        float e = d2.LengthSquared();
        float f = Vector2.Dot(d2, r);

        if (a <= 1e-10f && e <= 1e-10f) return r.LengthSquared();
        if (a <= 1e-10f) return PointSegmentDistSq(p1, p2, q2);
        if (e <= 1e-10f) return PointSegmentDistSq(p2, p1, q1);

        float c = Vector2.Dot(d1, r);
        float b = Vector2.Dot(d1, d2);
        float denom = a * e - b * b;

        float s = denom != 0f ? Math.Clamp((b * f - c * e) / denom, 0f, 1f) : 0f;
        float t = (b * s + f) / e;
        if (t < 0f)
        {
            t = 0f;
            s = Math.Clamp(-c / a, 0f, 1f);
        }
        else if (t > 1f)
        {
            t = 1f;
            s = Math.Clamp((b - c) / a, 0f, 1f);
        }

        var c1 = p1 + d1 * s;
        var c2 = p2 + d2 * t;
        return Vector2.DistanceSquared(c1, c2);
    }
}

/// <summary>
/// Articulated planar robot arm: a 360° shoulder base angle plus a runtime-sized list of relative elbow/wrist bend angles.
/// Uses <c>[SbxCrossover]</c> and <c>[PolynomialMutation]</c> for smooth bounded kinematic search.
/// </summary>
[Genome]
public readonly ref partial struct PlanarArm
{
    // Slight overlap beyond ±π avoids an artificial boundary seam along the -X axis.
    [Gene, Domain(-3.6, 3.6), SbxCrossover(10), PolynomialMutation(15)]
    public partial ref float BaseAngle { get; }

    [Gene(Length = Gene.Runtime), Domain(-1.95, 1.95), SbxCrossover(10), PolynomialMutation(15)]
    public partial Span<float> JointAngles { get; }
}

/// <summary>
/// Quality-Diversity evaluation result: minimizes posture bending strain across a 2D end-effector
/// <see cref="TipX"/> × <see cref="TipY"/> behavioral archive while enforcing obstacle-free reach via Deb's rules.
/// </summary>
public readonly record struct ArmResult(
    [Fitness(Goal.Minimize)] double Strain,
    [Descriptor(ArmProblem.WorkspaceMin, ArmProblem.WorkspaceMax, Bins = 24)] double TipX,
    [Descriptor(ArmProblem.WorkspaceMin, ArmProblem.WorkspaceMax, Bins = 24)] double TipY,
    [Constraint] double Collision);

/// <summary>Per-thread forward-kinematics scratch buffer.</summary>
public sealed class ArmWorkspace(int maxJoints)
{
    public readonly Vector2[] Points = new Vector2[maxJoints + 1];
}

/// <summary>Named obstacle courses that highlight MAP-Elites stepping-stone illumination.</summary>
public sealed record ArmCourse(string Name, ArmObstacle[] Obstacles)
{
    public static readonly ArmCourse[] All =
    [
        new("Keyhole Vault",
        [
            // Tall vault wall with a narrow doorway in the middle
            new(new(0.62f, 0.08f), new(0.62f, 0.425f), 0.015f),
            new(new(0.62f, 0.575f), new(0.62f, 0.92f), 0.015f),
            // Inner vault centerpiece pillar forcing the arm to split above or below
            new(new(0.77f, 0.50f), new(0.77f, 0.50f), 0.044f),
            // Two flanking pillars on the west side
            new(new(0.30f, 0.32f), new(0.30f, 0.32f), 0.044f),
            new(new(0.30f, 0.68f), new(0.30f, 0.68f), 0.044f),
        ]),

        new("Spiral Labyrinth", BuildSpiral()),

        new("Slalom Pillars",
        [
            // Inner triangle of pillars
            new(new(0.50f, 0.33f), new(0.50f, 0.33f), 0.042f),
            new(new(0.35f, 0.59f), new(0.35f, 0.59f), 0.042f),
            new(new(0.65f, 0.59f), new(0.65f, 0.59f), 0.042f),
            // Outer staggered ring
            new(new(0.25f, 0.34f), new(0.25f, 0.34f), 0.046f),
            new(new(0.75f, 0.34f), new(0.75f, 0.34f), 0.046f),
            new(new(0.50f, 0.79f), new(0.50f, 0.79f), 0.046f),
            new(new(0.23f, 0.72f), new(0.23f, 0.72f), 0.036f),
            new(new(0.77f, 0.72f), new(0.77f, 0.72f), 0.036f),
        ]),

        new("Twin C-Traps",
        [
            // Left C-cavity facing away from the pedestal (reachable by wrapping around top or bottom lip)
            new(new(0.39f, 0.40f), new(0.39f, 0.60f), 0.014f),
            new(new(0.29f, 0.40f), new(0.39f, 0.40f), 0.014f),
            new(new(0.29f, 0.60f), new(0.39f, 0.60f), 0.014f),
            // Right C-cavity facing away from the pedestal
            new(new(0.61f, 0.40f), new(0.61f, 0.60f), 0.014f),
            new(new(0.61f, 0.40f), new(0.71f, 0.40f), 0.014f),
            new(new(0.61f, 0.60f), new(0.71f, 0.60f), 0.014f),
            // Top & bottom guard pillars
            new(new(0.50f, 0.24f), new(0.50f, 0.24f), 0.036f),
            new(new(0.50f, 0.76f), new(0.50f, 0.76f), 0.036f),
        ]),

        new("Open Arena", []),
    ];

    private static ArmObstacle[] BuildSpiral()
    {
        var list = new List<ArmObstacle>();
        // Compact inner C-baffle with opening to the east so the arm can emerge and curl 220°+ around the spiral
        const int innerSegs = 6;
        const float rInner = 0.115f;
        float startA = 0.72f, endA = MathF.Tau - 0.72f;
        for (int i = 0; i < innerSegs; i++)
        {
            float a0 = startA + (endA - startA) * i / innerSegs;
            float a1 = startA + (endA - startA) * (i + 1) / innerSegs;
            var p0 = new Vector2(0.5f + rInner * MathF.Cos(a0), 0.5f + rInner * MathF.Sin(a0));
            var p1 = new Vector2(0.5f + rInner * MathF.Cos(a1), 0.5f + rInner * MathF.Sin(a1));
            list.Add(new(p0, p1, 0.012f));
        }
        // Mid-outer curved wall guiding the arm counter-clockwise and clockwise around the outer corridor
        const int outerSegs = 5;
        const float rOuter = 0.255f;
        float oStart = -0.80f, oEnd = 1.65f;
        for (int i = 0; i < outerSegs; i++)
        {
            float a0 = oStart + (oEnd - oStart) * i / outerSegs;
            float a1 = oStart + (oEnd - oStart) * (i + 1) / outerSegs;
            var p0 = new Vector2(0.5f + rOuter * MathF.Cos(a0), 0.5f + rOuter * MathF.Sin(a0));
            var p1 = new Vector2(0.5f + rOuter * MathF.Cos(a1), 0.5f + rOuter * MathF.Sin(a1));
            list.Add(new(p0, p1, 0.013f));
        }
        return [.. list];
    }

    public override string ToString() => Name;
}

/// <summary>
/// Forward kinematics and obstacle-clearance evaluation for a planar articulated robot arm.
/// Illuminates the entire reachable workspace in one <see cref="MapElites{TGenome}"/> run.
/// </summary>
[Problem]
public sealed partial class ArmProblem
{
    public const double WorkspaceMin = 0.04;
    public const double WorkspaceMax = 0.96;
    public const float TotalReach = 0.455f;
    public const float LinkHalfWidth = 0.0085f;
    public const float SelfClearance = 0.014f;
    public const double QdScoreOffset = 2.5;
    public static readonly Vector2 Base = new(0.5f, 0.5f);

    private readonly ArmObstacle[] _obstacles;
    private readonly float[] _linkLengths;
    private readonly bool _avoidSelfCross;

    public ArmProblem(ArmObstacle[] obstacles, int joints, bool avoidSelfCross)
    {
        _obstacles = obstacles;
        Joints = Math.Clamp(joints, 4, 24);
        _avoidSelfCross = avoidSelfCross;
        _linkLengths = BuildLinkLengths(Joints);
    }

    public int Joints { get; }
    public ArmObstacle[] Obstacles => _obstacles;
    public float[] LinkLengths => _linkLengths;
    public bool AvoidSelfCross => _avoidSelfCross;

    public static float[] BuildLinkLengths(int joints)
    {
        var lengths = new float[joints];
        float sum = 0;
        for (int i = 0; i < joints; i++)
        {
            // Gently tapered arm: stronger shoulder links, nimble wrist links
            float t = joints > 1 ? (float)i / (joints - 1) : 0f;
            lengths[i] = 1.28f - 0.56f * t;
            sum += lengths[i];
        }
        float scale = TotalReach / sum;
        for (int i = 0; i < joints; i++) lengths[i] *= scale;
        return lengths;
    }

    [Shape]
    public PlanarArm.Shape Shape() => new(jointAnglesLength: Joints - 1);

    [Workspace]
    public ArmWorkspace CreateWorkspace() => new(Joints);

    /// <summary>
    /// Mixes relaxed extended arms and coiled postures in the initial seed batch so MAP-Elites immediately
    /// populates both outer arcs and close-in niches.
    /// </summary>
    [Initialize]
    public void Init(PlanarArm g, int index)
    {
        var joints = g.JointAngles;
        float scale = (index % 3) switch
        {
            0 => 0.28f, // gently curved long reach
            1 => 0.62f, // medium reach
            _ => 1.00f, // full articulated curl
        };
        for (int i = 0; i < joints.Length; i++) joints[i] *= scale;
    }

    [Evaluate]
    public ArmResult Evaluate(PlanarArm g, ArmWorkspace ws)
    {
        var pts = ws.Points;
        var angles = g.JointAngles;
        ComputeJoints(g.BaseAngle, angles, _linkLengths, pts);

        // Smoothness / bending energy: rewards graceful low-curvature arcs over jagged kinks
        int n = angles.Length;
        double sumSq = 0;
        double diffSq = 0;
        double limitPenalty = 0;
        float prev = 0;
        for (int i = 0; i < n; i++)
        {
            float a = angles[i];
            sumSq += a * a;
            if (i > 0)
            {
                float d = a - prev;
                diffSq += d * d;
            }
            float excess = MathF.Abs(a) - 1.55f;
            if (excess > 0f) limitPenalty += excess * excess;
            prev = a;
        }
        double rmsBend = Math.Sqrt(sumSq / n);
        double rmsDiff = n > 1 ? Math.Sqrt(diffSq / (n - 1)) : 0;
        double strain = 0.62 * rmsBend + 0.38 * rmsDiff + 0.25 * (limitPenalty / n);

        // Continuous penetration depth against obstacles + optional self-intersection clearance
        double collision = 0;
        var obstacles = _obstacles;
        for (int s = 0; s < Joints; s++)
        {
            var p0 = pts[s];
            var p1 = pts[s + 1];
            for (int o = 0; o < obstacles.Length; o++)
            {
                var obs = obstacles[o];
                float clearance = obs.Radius + LinkHalfWidth;
                float distSq = ArmGeometry.SegmentSegmentDistSq(p0, p1, obs.A, obs.B);
                if (distSq < clearance * clearance)
                    collision += clearance - MathF.Sqrt(distSq);
            }
        }

        if (_avoidSelfCross && Joints >= 4)
        {
            float selfSq = SelfClearance * SelfClearance;
            for (int i = 0; i < Joints - 2; i++)
            {
                var a0 = pts[i];
                var a1 = pts[i + 1];
                for (int j = i + 2; j < Joints; j++)
                {
                    float distSq = ArmGeometry.SegmentSegmentDistSq(a0, a1, pts[j], pts[j + 1]);
                    if (distSq < selfSq)
                        collision += (SelfClearance - MathF.Sqrt(distSq)) * 0.6;
                }
            }
        }

        var tip = pts[Joints];
        return new(strain, tip.X, tip.Y, collision);
    }

    public static void ComputeJoints(float baseAngle, ReadOnlySpan<float> jointAngles, ReadOnlySpan<float> linkLengths, Span<Vector2> destination)
    {
        var cur = Base;
        destination[0] = cur;
        float heading = baseAngle;
        int count = linkLengths.Length;
        for (int i = 0; i < count; i++)
        {
            if (i > 0) heading += jointAngles[i - 1];
            var (sin, cos) = MathF.SinCos(heading);
            cur += new Vector2(cos * linkLengths[i], sin * linkLengths[i]);
            destination[i + 1] = cur;
        }
    }

    public static bool HasCollision(ReadOnlySpan<Vector2> pts, ArmObstacle[] obstacles)
    {
        int links = pts.Length - 1;
        for (int s = 0; s < links; s++)
        {
            for (int o = 0; o < obstacles.Length; o++)
            {
                var obs = obstacles[o];
                float clearance = obs.Radius + LinkHalfWidth;
                if (ArmGeometry.SegmentSegmentDistSq(pts[s], pts[s + 1], obs.A, obs.B) < clearance * clearance)
                    return true;
            }
        }
        return false;
    }
}

/// <summary>Perceptual Plasma-inspired color ramp mapping normalized quality [0=contorted, 1=smooth] to luminous colors.</summary>
internal static class ArmColorMap
{
    private static readonly Color[] Stops =
    [
        Color.Parse("#2B115A"), // deep indigo
        Color.Parse("#6D28D9"), // electric violet
        Color.Parse("#C026D3"), // vivid magenta
        Color.Parse("#F97316"), // warm orange
        Color.Parse("#FACC15"), // bright gold
        Color.Parse("#FEF08A"), // luminous cream-gold
    ];

    public static Color Sample(double quality, byte alpha = 255)
    {
        double t = Math.Clamp(quality, 0.0, 1.0) * (Stops.Length - 1);
        int i = Math.Min((int)t, Stops.Length - 2);
        double f = t - i;
        var a = Stops[i];
        var b = Stops[i + 1];
        return Color.FromArgb(
            alpha,
            (byte)(a.R + (b.R - a.R) * f),
            (byte)(a.G + (b.G - a.G) * f),
            (byte)(a.B + (b.B - a.B) * f));
    }

    /// <summary>Maps strain (lower is better, typically 0.03..0.85) to normalized quality [0, 1] with full gradient contrast.</summary>
    public static double StrainToQuality(double strain) => Math.Clamp(1.0 - Math.Pow(Math.Max(0.0, strain) / 0.85, 0.72), 0.0, 1.0);

    public static Color JointColor(float absAngle)
    {
        // Relaxed emerald -> moderate amber -> sharp coral
        double t = Math.Clamp(absAngle / 1.75, 0.0, 1.0);
        if (t < 0.5)
        {
            double f = t * 2.0;
            return Lerp(Color.Parse("#10B981"), Color.Parse("#F59E0B"), f);
        }
        return Lerp(Color.Parse("#F59E0B"), Color.Parse("#F43F5E"), (t - 0.5) * 2.0);
    }

    private static Color Lerp(Color a, Color b, double f) => Color.FromArgb(
        255,
        (byte)(a.R + (b.R - a.R) * f),
        (byte)(a.G + (b.G - a.G) * f),
        (byte)(a.B + (b.B - a.B) * f));
}

public readonly record struct QdSample(int Generation, double FeasibleCoverage, double TotalCoverage, double QdScore);

/// <summary>Thread-safe snapshot of the MAP-Elites archive delivered from the engine thread to the UI.</summary>
public sealed record ArmArchiveFrame(
    int Generation,
    long Evaluations,
    int Bins,
    int Joints,
    float[] LinkLengths,
    int FilledCells,
    int FeasibleCells,
    int CellCount,
    double QdScore,
    double BestStrain,
    bool BestIsFeasible,
    int BestCellIndex,
    int Stagnant,
    double BatchMs,
    TimeSpan Elapsed,
    byte[] CellState,          // 0 = empty, 1 = infeasible, 2 = feasible
    float[] CellStrain,
    float[] CellTipX,
    float[] CellTipY,
    float[]?[] CellAngles,     // [BaseAngle, Joint0, Joint1, ...]
    int[] ChangedCells);       // cells newly discovered or improved since previous published frame

/// <summary>
/// Interactive robotics workshop: renders the illuminated reachability heatmap overlay, draggable obstacles,
/// smooth 60 FPS articulated robot arm, kinematic ghost trails, and live hover-to-reach inverse kinematics.
/// </summary>
public sealed class ArmWorkshopCanvas : UnitCanvas
{
    private const float PickPadding = 0.022f;

    private readonly DispatcherTimer _timer;
    private readonly List<Vector2[]> _ghosts = [];
    private ArmArchiveFrame? _frame;
    private float[] _cellFlash = [];
    private float[]? _displayAngles;
    private float[]? _targetAngles;
    private int _activeCell = -1;
    private int _hoveredCell = -1;
    private int _pinnedCell = -1;
    private bool _autoTour;
    private double _tourPhase;
    private long _lastTick = Stopwatch.GetTimestamp();

    // Interactive obstacle editing state
    private int _hoverObstacle = -1;
    private int _dragObstacle = -1;
    private Vector2 _dragPrev;
    private Vector2? _wallStart;
    private Vector2? _wallEnd;
    private bool _obstacleMoved;

    public ArmWorkshopCanvas()
    {
        LoadCourse(ArmCourse.All[0]);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => OnAnimateTick();
    }

    public List<ArmObstacle> Obstacles { get; } = [];
    public bool ShowHeatmap { get; set; } = true;
    public bool ShowGhosts { get; set; } = true;
    public int PreviewJoints { get; set; } = 10;

    public bool AutoTour
    {
        get => _autoTour;
        set
        {
            if (_autoTour == value) return;
            _autoTour = value;
            if (value) _pinnedCell = -1;
            AutoTourChanged?.Invoke(value);
            InvalidateVisual();
        }
    }

    public int ActiveCell => _activeCell;
    public int PinnedCell => _pinnedCell;
    public ArmArchiveFrame? Frame => _frame;

    public event Action? ObstaclesChanged;
    public event Action<int, int>? SelectionChanged; // (activeCell, pinnedCell)
    public event Action<bool>? AutoTourChanged;

    public void LoadCourse(ArmCourse course)
    {
        Obstacles.Clear();
        Obstacles.AddRange(course.Obstacles);
        _hoverObstacle = _dragObstacle = -1;
        _wallStart = _wallEnd = null;
        InvalidateVisual();
    }

    public void AddRandomPillar()
    {
        var rng = Random.Shared;
        for (int tries = 0; tries < 40; tries++)
        {
            double angle = rng.NextDouble() * Math.Tau;
            double r = 0.16 + rng.NextDouble() * 0.24;
            var pos = new Vector2((float)(0.5 + r * Math.Cos(angle)), (float)(0.5 + r * Math.Sin(angle)));
            bool clear = true;
            foreach (var o in Obstacles)
                if (o.DistanceToPoint(pos) < 0.055f) { clear = false; break; }
            if (clear)
            {
                Obstacles.Add(new(pos, pos, 0.040f));
                InvalidateVisual();
                ObstaclesChanged?.Invoke();
                return;
            }
        }
        Obstacles.Add(new(new(0.32f, 0.50f), new(0.32f, 0.50f), 0.040f));
        InvalidateVisual();
        ObstaclesChanged?.Invoke();
    }

    public void AddSampleWall()
    {
        var rng = Random.Shared;
        double angle = rng.NextDouble() * Math.Tau;
        double r = 0.22 + rng.NextDouble() * 0.14;
        var mid = new Vector2((float)(0.5 + r * Math.Cos(angle)), (float)(0.5 + r * Math.Sin(angle)));
        var tan = new Vector2((float)-Math.Sin(angle), (float)Math.Cos(angle)) * 0.095f;
        Obstacles.Add(new(mid - tan, mid + tan, 0.015f));
        InvalidateVisual();
        ObstaclesChanged?.Invoke();
    }

    public void ClearFrame()
    {
        _frame = null;
        _cellFlash = [];
        _displayAngles = null;
        _targetAngles = null;
        _ghosts.Clear();
        _activeCell = _hoveredCell = _pinnedCell = -1;
        SelectionChanged?.Invoke(-1, -1);
        InvalidateVisual();
    }

    public void UpdateFrame(ArmArchiveFrame frame)
    {
        if (_cellFlash.Length != frame.CellCount)
            _cellFlash = new float[frame.CellCount];
        foreach (int cell in frame.ChangedCells)
            if ((uint)cell < (uint)_cellFlash.Length) _cellFlash[cell] = 1.0f;

        if (_pinnedCell >= frame.CellCount) _pinnedCell = -1;
        if (_hoveredCell >= frame.CellCount) _hoveredCell = -1;
        _frame = frame;
        RefreshTargetPose();
        InvalidateVisual();
    }

    public void SetExternalHover(int cell)
    {
        if (_hoveredCell == cell) return;
        _hoveredCell = cell;
        if (cell >= 0 && _autoTour) AutoTour = false;
        RefreshTargetPose();
        InvalidateVisual();
    }

    public void TogglePin(int cell)
    {
        if (_frame == null || cell < 0 || cell >= _frame.CellCount || _frame.CellState[cell] == 0)
        {
            _pinnedCell = -1;
        }
        else
        {
            _pinnedCell = _pinnedCell == cell ? -1 : cell;
            if (_pinnedCell >= 0) AutoTour = false;
        }
        RefreshTargetPose();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastTick = Stopwatch.GetTimestamp();
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnAnimateTick()
    {
        double dt = Math.Clamp(Stopwatch.GetElapsedTime(_lastTick).TotalSeconds, 0.001, 0.05);
        _lastTick = Stopwatch.GetTimestamp();
        bool dirty = false;

        // Decay discovery flashes for shimmering wavefront effect
        for (int i = 0; i < _cellFlash.Length; i++)
        {
            if (_cellFlash[i] > 0f)
            {
                _cellFlash[i] = Math.Max(0f, _cellFlash[i] - (float)(dt * 2.4));
                dirty = true;
            }
        }

        // Auto-tour glides along a smooth Lissajous curve through discovered feasible cells
        if (_autoTour && _frame is { FeasibleCells: > 0 } frame)
        {
            _tourPhase += dt * 0.55;
            double r = 0.24 + 0.16 * Math.Sin(_tourPhase * 1.7);
            double tx = 0.5 + r * Math.Cos(_tourPhase);
            double ty = 0.5 + r * Math.Sin(_tourPhase * 1.31);
            int cell = FindNearestOccupiedCell(frame, (float)tx, (float)ty, preferFeasible: true);
            if (cell >= 0 && cell != _activeCell)
            {
                _activeCell = cell;
                _targetAngles = frame.CellAngles[cell];
                SelectionChanged?.Invoke(_activeCell, _pinnedCell);
                dirty = true;
            }
        }

        // Smooth angular interpolation toward target cell posture
        if (_targetAngles != null && _frame != null)
        {
            if (_displayAngles == null || _displayAngles.Length != _targetAngles.Length)
            {
                _displayAngles = (float[])_targetAngles.Clone();
                _ghosts.Clear();
                dirty = true;
            }
            else
            {
                float maxDelta = 0f;
                for (int i = 0; i < _targetAngles.Length; i++)
                {
                    float diff = i == 0
                        ? WrapAngle(_targetAngles[0] - _displayAngles[0])
                        : _targetAngles[i] - _displayAngles[i];
                    maxDelta = Math.Max(maxDelta, MathF.Abs(diff));
                }

                if (maxDelta > 0.002f)
                {
                    // Record ghost trail before stepping
                    if (ShowGhosts && maxDelta > 0.04f)
                    {
                        var pts = new Vector2[_frame.Joints + 1];
                        ArmProblem.ComputeJoints(_displayAngles[0], _displayAngles.AsSpan(1), _frame.LinkLengths, pts);
                        _ghosts.Add(pts);
                        while (_ghosts.Count > 7) _ghosts.RemoveAt(0);
                    }

                    // Faster morph when crossing a large angle flip so the arm stays snappy
                    float alpha = 1f - MathF.Exp((float)(-dt * (maxDelta > 1.2f ? 18.0 : 12.0)));
                    for (int i = 0; i < _targetAngles.Length; i++)
                    {
                        float diff = i == 0
                            ? WrapAngle(_targetAngles[0] - _displayAngles[0])
                            : _targetAngles[i] - _displayAngles[i];
                        _displayAngles[i] += diff * alpha;
                    }
                    dirty = true;
                }
                else if (_ghosts.Count > 0)
                {
                    _ghosts.RemoveAt(0);
                    dirty = true;
                }
            }
        }

        if (dirty) InvalidateVisual();
    }

    private static float WrapAngle(float a)
    {
        while (a > MathF.PI) a -= MathF.Tau;
        while (a < -MathF.PI) a += MathF.Tau;
        return a;
    }

    private void RefreshTargetPose()
    {
        if (_frame == null)
        {
            _activeCell = -1;
            _targetAngles = null;
            SelectionChanged?.Invoke(-1, -1);
            return;
        }

        int chosen = -1;
        if (_pinnedCell >= 0 && _pinnedCell < _frame.CellCount && _frame.CellState[_pinnedCell] != 0)
            chosen = _pinnedCell;
        else if (_hoveredCell >= 0 && _hoveredCell < _frame.CellCount && _frame.CellState[_hoveredCell] != 0)
            chosen = _hoveredCell;
        else if (!_autoTour && _frame.BestCellIndex >= 0 && _frame.CellState[_frame.BestCellIndex] != 0)
            chosen = _frame.BestCellIndex;
        else if (_activeCell >= 0 && _activeCell < _frame.CellCount && _frame.CellState[_activeCell] != 0)
            chosen = _activeCell;

        _activeCell = chosen;
        _targetAngles = chosen >= 0 ? _frame.CellAngles[chosen] : null;
        SelectionChanged?.Invoke(_activeCell, _pinnedCell);
    }

    private static int FindNearestOccupiedCell(ArmArchiveFrame frame, float x, float y, bool preferFeasible)
    {
        int bins = frame.Bins;
        int bx = Math.Clamp((int)((x - ArmProblem.WorkspaceMin) / (ArmProblem.WorkspaceMax - ArmProblem.WorkspaceMin) * bins), 0, bins - 1);
        int by = Math.Clamp((int)((y - ArmProblem.WorkspaceMin) / (ArmProblem.WorkspaceMax - ArmProblem.WorkspaceMin) * bins), 0, bins - 1);
        int direct = bx * bins + by;
        if (frame.CellState[direct] == 2 || (!preferFeasible && frame.CellState[direct] != 0)) return direct;

        int bestCell = -1;
        float bestDistSq = float.MaxValue;
        for (int i = 0; i < frame.CellCount; i++)
        {
            byte st = frame.CellState[i];
            if (preferFeasible ? st != 2 : st == 0) continue;
            float dx = frame.CellTipX[i] - x;
            float dy = frame.CellTipY[i] - y;
            float d2 = dx * dx + dy * dy;
            if (d2 < bestDistSq) { bestDistSq = d2; bestCell = i; }
        }
        return bestCell;
    }

    private int UnitToCell(Vector2 u)
    {
        if (_frame == null) return -1;
        if (u.X < ArmProblem.WorkspaceMin || u.X > ArmProblem.WorkspaceMax ||
            u.Y < ArmProblem.WorkspaceMin || u.Y > ArmProblem.WorkspaceMax)
            return -1;
        int bins = _frame.Bins;
        int bx = Math.Clamp((int)((u.X - ArmProblem.WorkspaceMin) / (ArmProblem.WorkspaceMax - ArmProblem.WorkspaceMin) * bins), 0, bins - 1);
        int by = Math.Clamp((int)((u.Y - ArmProblem.WorkspaceMin) / (ArmProblem.WorkspaceMax - ArmProblem.WorkspaceMin) * bins), 0, bins - 1);
        return bx * bins + by;
    }

    private int PickObstacle(Vector2 u)
    {
        int best = -1;
        float bestDist = PickPadding;
        for (int i = Obstacles.Count - 1; i >= 0; i--)
        {
            float d = Obstacles[i].DistanceToPoint(u);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        var p = ToUnit(e.GetPosition(this));
        var u = new Vector2((float)p.X, (float)p.Y);
        int hit = PickObstacle(u);

        if (props.IsRightButtonPressed)
        {
            if (hit >= 0)
            {
                Obstacles.RemoveAt(hit);
                _hoverObstacle = -1;
                InvalidateVisual();
                ObstaclesChanged?.Invoke();
            }
            return;
        }

        if (!props.IsLeftButtonPressed) return;

        // Shift + Left-drag draws a new wall segment
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _wallStart = _wallEnd = u;
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }

        if (hit >= 0)
        {
            _dragObstacle = hit;
            _dragPrev = u;
            _obstacleMoved = false;
            e.Pointer.Capture(this);
            return;
        }

        // Clicking an occupied cell pins/unpins it for close inspection
        int cell = UnitToCell(u);
        TogglePin(cell);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = ToUnit(e.GetPosition(this));
        var u = new Vector2((float)p.X, (float)p.Y);

        if (_wallStart != null)
        {
            _wallEnd = u;
            InvalidateVisual();
            return;
        }

        if (_dragObstacle >= 0 && _dragObstacle < Obstacles.Count)
        {
            var delta = u - _dragPrev;
            _dragPrev = u;
            var moved = Obstacles[_dragObstacle].Translate(delta);
            // Don't allow dragging an obstacle directly onto the central pedestal
            if (moved.DistanceToPoint(ArmProblem.Base) > 0.055f)
            {
                Obstacles[_dragObstacle] = moved;
                _obstacleMoved = true;
                InvalidateVisual();
            }
            return;
        }

        int prevHoverObs = _hoverObstacle;
        _hoverObstacle = PickObstacle(u);
        Cursor = _hoverObstacle >= 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;

        int cell = UnitToCell(u);
        if (cell != _hoveredCell)
        {
            _hoveredCell = cell;
            if (cell >= 0 && _frame != null && _frame.CellState[cell] != 0 && _autoTour)
                AutoTour = false;
            RefreshTargetPose();
            InvalidateVisual();
        }
        else if (prevHoverObs != _hoverObstacle)
        {
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_wallStart is { } s && _wallEnd is { } end)
        {
            _wallStart = _wallEnd = null;
            e.Pointer.Capture(null);
            var seg = new ArmObstacle(s, end, 0.015f);
            if (Vector2.Distance(s, end) > 0.035f && seg.DistanceToPoint(ArmProblem.Base) > 0.06f)
            {
                Obstacles.Add(seg);
                ObstaclesChanged?.Invoke();
            }
            InvalidateVisual();
            return;
        }

        if (_dragObstacle >= 0)
        {
            _dragObstacle = -1;
            e.Pointer.Capture(null);
            if (_obstacleMoved) ObstaclesChanged?.Invoke();
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hoverObstacle = -1;
        if (_hoveredCell != -1)
        {
            _hoveredCell = -1;
            RefreshTargetPose();
        }
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var sq = Square;
        bool dark = Ui.IsDark(this);
        var bgColor = Color.Parse(dark ? "#0D111A" : "#F8FAFC");
        context.FillRectangle(new SolidColorBrush(bgColor), sq, 6);

        using (context.PushClip(sq))
        {
            // Blueprint coordinate grid & concentric reach rings
            var gridPen = new Pen(new SolidColorBrush(Color.Parse(dark ? "#1E293B" : "#E2E8F0")), 1);
            for (int i = 1; i < 8; i++)
            {
                double t = i / 8.0;
                context.DrawLine(gridPen, ToScreen(t, 0), ToScreen(t, 1));
                context.DrawLine(gridPen, ToScreen(0, t), ToScreen(1, t));
            }

            var center = ToScreen(ArmProblem.Base.X, ArmProblem.Base.Y);
            double reachPx = ArmProblem.TotalReach * sq.Width;
            var ringPen = new Pen(new SolidColorBrush(Color.Parse(dark ? "#334155" : "#CBD5E1"), 0.7), 1, new DashStyle([4, 4], 0));
            context.DrawEllipse(null, ringPen, center, reachPx * 0.33, reachPx * 0.33);
            context.DrawEllipse(null, ringPen, center, reachPx * 0.66, reachPx * 0.66);
            context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.Parse(dark ? "#475569" : "#94A3B8"), 0.8), 1.3), center, reachPx, reachPx);

            // Live MAP-Elites illumination heatmap overlay
            if (ShowHeatmap && _frame != null)
                DrawHeatmapOverlay(context, sq, _frame, dark);

            // Obstacles (pillars & walls) with soft shadows and crisp bevels
            DrawObstacles(context, sq, dark);

            // Wall sketch preview
            if (_wallStart is { } ws && _wallEnd is { } we)
            {
                var previewPen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8")), 0.03f * sq.Width,
                    new DashStyle([4, 3], 0), PenLineCap.Round);
                context.DrawLine(previewPen, ToScreen(ws.X, ws.Y), ToScreen(we.X, we.Y));
            }

            // Kinematic ghost trails
            if (ShowGhosts && _ghosts.Count > 0)
            {
                for (int g = 0; g < _ghosts.Count; g++)
                {
                    double opacity = (g + 1.0) / (_ghosts.Count + 1.0) * (dark ? 0.24 : 0.18);
                    var ghostPen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8"), opacity), Math.Max(2, sq.Width * 0.008),
                        lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                    var pts = _ghosts[g];
                    for (int s = 0; s < pts.Length - 1; s++)
                        context.DrawLine(ghostPen, ToScreen(pts[s].X, pts[s].Y), ToScreen(pts[s + 1].X, pts[s + 1].Y));
                }
            }

            // Articulated robot arm (active elite or idle preview pose)
            DrawRobotArm(context, sq, dark);

            // Floating HUD pill
            DrawHud(context, sq, dark);
        }

        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }

    private void DrawHeatmapOverlay(DrawingContext context, Rect sq, ArmArchiveFrame frame, bool dark)
    {
        int bins = frame.Bins;
        double span = ArmProblem.WorkspaceMax - ArmProblem.WorkspaceMin;
        double cellWorld = span / bins;
        double cellPx = cellWorld * sq.Width;
        double originX = sq.X + ArmProblem.WorkspaceMin * sq.Width;
        double originY = sq.Y + ArmProblem.WorkspaceMin * sq.Height;

        byte feasibleAlpha = (byte)(dark ? 132 : 112);
        var infeasBrush = new SolidColorBrush(Color.Parse("#EF4444"), dark ? 0.20 : 0.16);

        for (int bx = 0; bx < bins; bx++)
        {
            for (int by = 0; by < bins; by++)
            {
                int cell = bx * bins + by;
                byte state = frame.CellState[cell];
                if (state == 0) continue;

                var rect = new Rect(originX + bx * cellPx + 0.5, originY + by * cellPx + 0.5,
                    Math.Max(1, cellPx - 1), Math.Max(1, cellPx - 1));

                if (state == 2)
                {
                    double q = ArmColorMap.StrainToQuality(frame.CellStrain[cell]);
                    context.FillRectangle(new SolidColorBrush(ArmColorMap.Sample(q, feasibleAlpha)), rect, 2);
                }
                else
                {
                    context.FillRectangle(infeasBrush, rect, 2);
                }

                // Shimmering pulse on newly discovered or improved niches
                if ((uint)cell < (uint)_cellFlash.Length && _cellFlash[cell] > 0.02f)
                {
                    float flash = _cellFlash[cell];
                    context.FillRectangle(new SolidColorBrush(Colors.White, flash * (dark ? 0.55 : 0.45)), rect, 2);
                }
            }
        }

        // Highlight active/hovered/pinned cell reticle
        if (_activeCell >= 0 && _activeCell < frame.CellCount)
        {
            int bx = _activeCell / bins;
            int by = _activeCell % bins;
            var rect = new Rect(originX + bx * cellPx, originY + by * cellPx, cellPx, cellPx);
            var pen = new Pen(new SolidColorBrush(_pinnedCell == _activeCell ? Color.Parse("#FACC15") : Color.Parse("#38BDF8")), 2);
            context.DrawRectangle(null, pen, rect, 2, 2);
        }
    }

    private void DrawObstacles(DrawingContext context, Rect sq, bool dark)
    {
        var shadowBrush = new SolidColorBrush(Colors.Black, dark ? 0.48 : 0.18);
        var fillColor = Color.Parse(dark ? "#334155" : "#475569");
        var edgeColor = Color.Parse(dark ? "#64748B" : "#1E293B");
        var hoverColor = Color.Parse("#38BDF8");

        for (int i = 0; i < Obstacles.Count; i++)
        {
            var obs = Obstacles[i];
            bool hot = i == _hoverObstacle || i == _dragObstacle;
            double rPx = obs.Radius * sq.Width;
            var a = ToScreen(obs.A.X, obs.A.Y);
            var b = ToScreen(obs.B.X, obs.B.Y);

            if (obs.IsPillar)
            {
                context.DrawEllipse(shadowBrush, null, a + new Point(2, 3), rPx + 1, rPx + 1);
                var grad = new RadialGradientBrush
                {
                    Center = new RelativePoint(0.35, 0.35, RelativeUnit.Relative),
                    GradientOrigin = new RelativePoint(0.35, 0.35, RelativeUnit.Relative),
                    GradientStops =
                    [
                        new GradientStop(Color.Parse(dark ? "#64748B" : "#64748B"), 0),
                        new GradientStop(fillColor, 0.65),
                        new GradientStop(Color.Parse(dark ? "#1E293B" : "#334155"), 1),
                    ],
                };
                context.DrawEllipse(grad, new Pen(new SolidColorBrush(hot ? hoverColor : edgeColor), hot ? 2.2 : 1.5), a, rPx, rPx);
                // Center cap bolt
                context.DrawEllipse(new SolidColorBrush(Color.Parse(dark ? "#94A3B8" : "#CBD5E1"), 0.55), null, a, Math.Max(2, rPx * 0.22), Math.Max(2, rPx * 0.22));
            }
            else
            {
                double thick = rPx * 2;
                context.DrawLine(new Pen(shadowBrush, thick + 2, lineCap: PenLineCap.Round), a + new Point(2, 3), b + new Point(2, 3));
                context.DrawLine(new Pen(new SolidColorBrush(hot ? hoverColor : edgeColor), thick + (hot ? 3 : 2), lineCap: PenLineCap.Round), a, b);
                context.DrawLine(new Pen(new SolidColorBrush(fillColor), Math.Max(2, thick - 2), lineCap: PenLineCap.Round), a, b);
                context.DrawLine(new Pen(new SolidColorBrush(Colors.White, dark ? 0.16 : 0.22), Math.Max(1, thick * 0.22), lineCap: PenLineCap.Round), a, b);
            }
        }
    }

    private void DrawRobotArm(DrawingContext context, Rect sq, bool dark)
    {
        int joints = _frame?.Joints ?? Math.Clamp(PreviewJoints, 4, 24);
        var lengths = _frame?.LinkLengths ?? ArmProblem.BuildLinkLengths(joints);

        Span<Vector2> pts = stackalloc Vector2[joints + 1];
        float[]? angles = _displayAngles is { Length: > 0 } da && da.Length == joints ? da : null;

        if (angles != null)
        {
            ArmProblem.ComputeJoints(angles[0], angles.AsSpan(1), lengths, pts);
        }
        else
        {
            // Idle resting pose when no run has started yet
            Span<float> idle = stackalloc float[joints - 1];
            for (int i = 0; i < idle.Length; i++) idle[i] = 0.14f * MathF.Sin(i * 0.55f);
            ArmProblem.ComputeJoints(-0.4f, idle, lengths, pts);
        }

        // Optional exact target ghost when interpolating across a wide move
        if (_targetAngles != null && _frame != null && _targetAngles.Length == joints && angles != null)
        {
            float maxDiff = 0;
            for (int i = 0; i < joints; i++)
                maxDiff = Math.Max(maxDiff, MathF.Abs(i == 0 ? WrapAngle(_targetAngles[0] - angles[0]) : _targetAngles[i] - angles[i]));
            if (maxDiff > 0.12f)
            {
                Span<Vector2> targetPts = stackalloc Vector2[joints + 1];
                ArmProblem.ComputeJoints(_targetAngles[0], _targetAngles.AsSpan(1), lengths, targetPts);
                var targetPen = new Pen(new SolidColorBrush(Color.Parse("#FACC15"), 0.35), 2, new DashStyle([3, 3], 0), PenLineCap.Round);
                for (int s = 0; s < joints; s++)
                    context.DrawLine(targetPen, ToScreen(targetPts[s].X, targetPts[s].Y), ToScreen(targetPts[s + 1].X, targetPts[s + 1].Y));
            }
        }

        bool infeasible = _frame != null && _activeCell >= 0 && _frame.CellState[_activeCell] == 1;
        var linkOuterColor = infeasible ? Color.Parse("#DC2626") : Color.Parse(dark ? "#0F172A" : "#1E293B");
        var linkBodyColor = infeasible ? Color.Parse("#FCA5A5") : Color.Parse(dark ? "#E2E8F0" : "#334155");
        var linkSpecColor = Color.Parse(dark ? "#FFFFFF" : "#94A3B8");
        var shadowBrush = new SolidColorBrush(Colors.Black, dark ? 0.45 : 0.18);

        // Draw tapered metallic links from shoulder to wrist
        for (int s = 0; s < joints; s++)
        {
            var p0 = ToScreen(pts[s].X, pts[s].Y);
            var p1 = ToScreen(pts[s + 1].X, pts[s + 1].Y);
            double taper = 1.0 - 0.48 * s / Math.Max(1, joints - 1);
            double w = Math.Max(4.0, sq.Width * 0.017 * taper);

            context.DrawLine(new Pen(shadowBrush, w + 2.5, lineCap: PenLineCap.Round), p0 + new Point(1.5, 2.5), p1 + new Point(1.5, 2.5));
            context.DrawLine(new Pen(new SolidColorBrush(linkOuterColor), w + 2.4, lineCap: PenLineCap.Round), p0, p1);
            context.DrawLine(new Pen(new SolidColorBrush(linkBodyColor), w, lineCap: PenLineCap.Round), p0, p1);
            context.DrawLine(new Pen(new SolidColorBrush(linkSpecColor, dark ? 0.55 : 0.45), Math.Max(1.0, w * 0.25), lineCap: PenLineCap.Round), p0, p1);
        }

        // Draw strain-colored articulated servo joints
        for (int j = 1; j < joints; j++)
        {
            var jp = ToScreen(pts[j].X, pts[j].Y);
            double r = Math.Max(3.2, sq.Width * 0.0095 * (1.0 - 0.35 * j / joints));
            Color jc = angles != null ? ArmColorMap.JointColor(MathF.Abs(angles[j])) : Color.Parse("#38BDF8");
            context.DrawEllipse(new SolidColorBrush(linkOuterColor), null, jp, r + 1.4, r + 1.4);
            context.DrawEllipse(new SolidColorBrush(jc), null, jp, r, r);
            context.DrawEllipse(Brushes.White, null, jp, Math.Max(1.2, r * 0.35), Math.Max(1.2, r * 0.35));
        }

        // Heavy central pedestal base
        var bp = ToScreen(ArmProblem.Base.X, ArmProblem.Base.Y);
        double baseR = Math.Max(9, sq.Width * 0.028);
        context.DrawEllipse(shadowBrush, null, bp + new Point(2, 3), baseR + 1, baseR + 1);
        context.DrawEllipse(new SolidColorBrush(Color.Parse(dark ? "#1E293B" : "#334155")),
            new Pen(new SolidColorBrush(Color.Parse(dark ? "#64748B" : "#0F172A")), 2), bp, baseR, baseR);
        context.DrawEllipse(new SolidColorBrush(Color.Parse("#38BDF8")), null, bp, baseR * 0.42, baseR * 0.42);
        context.DrawEllipse(Brushes.White, null, bp, baseR * 0.18, baseR * 0.18);

        // Glowing end-effector precision tip
        var tip = ToScreen(pts[joints].X, pts[joints].Y);
        Color tipColor = infeasible ? Color.Parse("#EF4444") : Color.Parse("#38BDF8");
        context.DrawEllipse(new SolidColorBrush(tipColor, 0.28), null, tip, 12, 12);
        context.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(tipColor), 2.2), tip, 5.2, 5.2);
    }

    private void DrawHud(DrawingContext context, Rect sq, bool dark)
    {
        if (_frame == null)
        {
            Ui.DrawEmptyState(context, this, sq, "Robot arm ready",
                "Press Start to illuminate the workspace · Drag obstacles · Shift-drag to draw walls");
            return;
        }

        string hud;
        IBrush dot;
        if (_activeCell >= 0 && _activeCell < _frame.CellCount && _frame.CellState[_activeCell] != 0)
        {
            int bx = _activeCell / _frame.Bins;
            int by = _activeCell % _frame.Bins;
            bool feas = _frame.CellState[_activeCell] == 2;
            string pinTag = _pinnedCell == _activeCell ? " [pinned]" : _autoTour ? " [tour]" : "";
            hud = feas
                ? FormattableString.Invariant($"Cell ({bx},{by}) · strain {_frame.CellStrain[_activeCell]:0.000}{pinTag}")
                : FormattableString.Invariant($"Cell ({bx},{by}) · colliding (viol {_frame.CellStrain[_activeCell]:0.000}){pinTag}");
            dot = new SolidColorBrush(feas ? Color.Parse("#10B981") : Color.Parse("#F59E0B"));
        }
        else
        {
            hud = FormattableString.Invariant($"Batch {_frame.Generation:N0} · {_frame.FeasibleCells}/{_frame.CellCount} feasible niches");
            dot = new SolidColorBrush(Color.Parse("#3B82F6"));
        }
        Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), hud, dot: dot);

        if (sq.Width >= 340)
        {
            var hint = new FormattedText("Hover to reach · Click to pin · Drag obstacles · Shift-drag wall · Right-click delete",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10.5, Ui.Resolve(this, Ui.TextMuted));
            if (hint.Width < sq.Width - 20)
                context.DrawText(hint, new Point(sq.X + (sq.Width - hint.Width) / 2, sq.Bottom - hint.Height - 8));
        }
    }
}

/// <summary>
/// Dedicated 2D MAP-Elites behavioral descriptor matrix (Tip X × Tip Y) synchronized with <see cref="ArmWorkshopCanvas"/>.
/// </summary>
public sealed class ArmArchiveCanvas : Control
{
    private const double PadLeft = 24, PadRight = 10, PadTop = 8, PadBottom = 38;
    private ArmArchiveFrame? _frame;
    private int _activeCell = -1;
    private int _pinnedCell = -1;

    public event Action<int>? CellHovered;
    public event Action<int>? CellClicked;

    public void UpdateFrame(ArmArchiveFrame? frame)
    {
        _frame = frame;
        InvalidateVisual();
    }

    public void UpdateSelection(int activeCell, int pinnedCell)
    {
        if (_activeCell == activeCell && _pinnedCell == pinnedCell) return;
        _activeCell = activeCell;
        _pinnedCell = pinnedCell;
        InvalidateVisual();
    }

    private Rect GridRect()
    {
        double availW = Math.Max(1, Bounds.Width - PadLeft - PadRight);
        double availH = Math.Max(1, Bounds.Height - PadTop - PadBottom);
        double side = Math.Min(availW, availH);
        return new Rect(PadLeft + (availW - side) / 2, PadTop + (availH - side) / 2, side, side);
    }

    private int HitCell(Point p)
    {
        if (_frame == null) return -1;
        var g = GridRect();
        if (!g.Contains(p)) return -1;
        int bins = _frame.Bins;
        int bx = Math.Clamp((int)((p.X - g.X) / g.Width * bins), 0, bins - 1);
        int by = Math.Clamp((int)((p.Y - g.Y) / g.Height * bins), 0, bins - 1);
        return bx * bins + by;
    }

    protected override void OnPointerMoved(PointerEventArgs e) => CellHovered?.Invoke(HitCell(e.GetPosition(this)));
    protected override void OnPointerExited(PointerEventArgs e) => CellHovered?.Invoke(-1);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        CellClicked?.Invoke(HitCell(e.GetPosition(this)));
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var g = GridRect();
        bool dark = Ui.IsDark(this);
        var wellBg = new SolidColorBrush(Color.Parse(dark ? "#0D111A" : "#F1F5F9"));
        context.FillRectangle(wellBg, g, 4);

        if (_frame == null)
        {
            Ui.DrawEmptyState(context, this, g, "Archive empty", "Niches illuminate as MAP-Elites explores");
            context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), g, 4, 4);
            return;
        }

        int bins = _frame.Bins;
        double cw = g.Width / bins;
        double ch = g.Height / bins;
        var infeasBrush = new SolidColorBrush(Color.Parse("#EF4444"), dark ? 0.34 : 0.28);

        for (int bx = 0; bx < bins; bx++)
        {
            for (int by = 0; by < bins; by++)
            {
                int cell = bx * bins + by;
                byte state = _frame.CellState[cell];
                if (state == 0) continue;
                var rect = new Rect(g.X + bx * cw + 0.4, g.Y + by * ch + 0.4, Math.Max(1, cw - 0.8), Math.Max(1, ch - 0.8));
                if (state == 2)
                {
                    double q = ArmColorMap.StrainToQuality(_frame.CellStrain[cell]);
                    context.FillRectangle(new SolidColorBrush(ArmColorMap.Sample(q)), rect, 1);
                }
                else
                {
                    context.FillRectangle(infeasBrush, rect, 1);
                }
            }
        }

        // Global best niche marker (gold ring)
        if (_frame.BestCellIndex >= 0 && _frame.BestIsFeasible)
        {
            int bx = _frame.BestCellIndex / bins;
            int by = _frame.BestCellIndex % bins;
            var c = new Point(g.X + (bx + 0.5) * cw, g.Y + (by + 0.5) * ch);
            context.DrawEllipse(null, new Pen(Brushes.White, 2), c, Math.Max(3, cw * 0.42), Math.Max(3, ch * 0.42));
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#FACC15")), null, c, Math.Max(2, cw * 0.24), Math.Max(2, ch * 0.24));
        }

        // Active / pinned cell highlight
        if (_activeCell >= 0 && _activeCell < _frame.CellCount)
        {
            int bx = _activeCell / bins;
            int by = _activeCell % bins;
            var rect = new Rect(g.X + bx * cw, g.Y + by * ch, cw, ch);
            var pen = new Pen(new SolidColorBrush(_pinnedCell == _activeCell ? Color.Parse("#FACC15") : Color.Parse("#38BDF8")), 2.2);
            context.DrawRectangle(null, pen, rect, 1.5, 1.5);
        }

        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), g, 4, 4);

        // Axis labels & colorbar legend
        var muted = Ui.Resolve(this, Ui.TextMuted);
        var xLabel = ChartAxis.Mono("Tip X", muted);
        context.DrawText(xLabel, new Point(g.X + (g.Width - xLabel.Width) / 2, g.Bottom + 3));

        var yLabel = ChartAxis.Mono("Y", muted);
        context.DrawText(yLabel, new Point(Math.Max(2, g.X - yLabel.Width - 6), g.Y + (g.Height - yLabel.Height) / 2));

        // Colorbar legend at the bottom
        double barY = g.Bottom + 20;
        double barW = Math.Min(160, g.Width);
        double barX = g.X + (g.Width - barW) / 2;
        var grad = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(ArmColorMap.Sample(0.0), 0.0),
                new GradientStop(ArmColorMap.Sample(0.25), 0.25),
                new GradientStop(ArmColorMap.Sample(0.5), 0.5),
                new GradientStop(ArmColorMap.Sample(0.75), 0.75),
                new GradientStop(ArmColorMap.Sample(1.0), 1.0),
            ],
        };
        context.FillRectangle(grad, new Rect(barX, barY, barW, 8), 3);

        var lowLbl = ChartAxis.Mono("Bent", muted);
        var hiLbl = ChartAxis.Mono("Smooth", muted);
        if (barX - lowLbl.Width - 5 >= 2)
            context.DrawText(lowLbl, new Point(barX - lowLbl.Width - 5, barY - 2));
        if (barX + barW + 5 + hiLbl.Width <= Bounds.Width - 2)
            context.DrawText(hiLbl, new Point(barX + barW + 5, barY - 2));
    }
}

/// <summary>Live telemetry chart for MAP-Elites: plots either archive coverage (%) or QD-Score over batches.</summary>
public sealed class QdMetricChart : Control
{
    private const double LeftMargin = 48, RightMargin = 10, TopMargin = 6, BottomMargin = 19;
    private readonly List<QdSample> _samples = [];
    private readonly bool _coverageMode;
    private double? _pointerX;
    private bool _logX;

    public QdMetricChart(bool coverageMode) => _coverageMode = coverageMode;

    public bool LogX
    {
        get => _logX;
        set { _logX = value; InvalidateVisual(); }
    }

    public void Clear()
    {
        _samples.Clear();
        _pointerX = null;
        InvalidateVisual();
    }

    public void Add(QdSample sample)
    {
        if (_samples.Count > 0 && _samples[^1].Generation == sample.Generation)
            _samples[^1] = sample;
        else
            _samples.Add(sample);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        _pointerX = e.GetPosition(this).X;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _pointerX = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_samples.Count == 0)
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size),
                _coverageMode ? "No coverage data yet" : "No QD-Score yet",
                "Press Start to illuminate the archive");
            return;
        }

        int maxGen = Math.Max(1, _samples[^1].Generation);
        double width = Math.Max(1, Bounds.Width - LeftMargin - RightMargin);
        double height = Math.Max(1, Bounds.Height - TopMargin - BottomMargin);
        double baseY = TopMargin + height;

        double low = 0;
        double high = _coverageMode
            ? 100.0
            : Math.Max(1.0, _samples.Max(s => s.QdScore) * 1.05);

        double X(double gen) => ChartAxis.MapX(gen, maxGen, LeftMargin, width, _logX);
        double Y(double v) => ChartAxis.MapY(v, low, high, TopMargin, height, logY: false);

        var gridPen = new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1, new DashStyle([3, 3], 0));
        var textBrush = Ui.Resolve(this, Ui.TextMuted);

        ChartAxis.DrawYAxis(context, low, high, LeftMargin, width, TopMargin, height, logY: false, showMiddleLabel: false, gridPen, textBrush);
        ChartAxis.DrawXAxis(context, maxGen, LeftMargin, width, TopMargin, baseY, Bounds.Height - BottomMargin + 4, _logX, gridPen, textBrush);

        var mainBrush = Ui.Resolve(this, _coverageMode ? Ui.Success : Ui.Accent);
        var mainColor = mainBrush is ISolidColorBrush sb ? sb.Color : Color.Parse("#10B981");

        // Optional dashed total-discovered curve behind feasible coverage
        if (_coverageMode)
        {
            var totalGeo = new StreamGeometry();
            using (var s = totalGeo.Open())
            {
                s.BeginFigure(new Point(X(_samples[0].Generation), Y(_samples[0].TotalCoverage * 100)), isFilled: false);
                for (int i = 1; i < _samples.Count; i++)
                    s.LineTo(new Point(X(_samples[i].Generation), Y(_samples[i].TotalCoverage * 100)));
                s.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#F59E0B"), 0.7), 1.4, new DashStyle([4, 3], 0)), totalGeo);
        }

        // Main filled curve
        var stroke = new StreamGeometry();
        var fill = new StreamGeometry();
        double Val(QdSample s) => _coverageMode ? s.FeasibleCoverage * 100.0 : s.QdScore;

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
            double xLast = X(_samples[^1].Generation), yLast = Y(Val(_samples[^1]));
            fg.LineTo(new Point(xLast, baseY));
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

        // Hover tooltip
        if (_pointerX is { } px && px >= LeftMargin && px <= LeftMargin + width)
        {
            int gen = ChartAxis.UnmapX(px, maxGen, LeftMargin, width, _logX);
            var sample = FindClosest(gen);
            double atX = X(sample.Generation), atY = Y(Val(sample));
            context.DrawLine(new Pen(textBrush, 1), new Point(atX, TopMargin), new Point(atX, baseY));
            context.DrawEllipse(mainBrush, new Pen(Ui.Resolve(this, Ui.BgCard), 1.5), new Point(atX, atY), 3.8, 3.8);
            string readout = _coverageMode
                ? FormattableString.Invariant($"batch {sample.Generation} · {sample.FeasibleCoverage * 100:0.0}% feas")
                : FormattableString.Invariant($"batch {sample.Generation} · QD {sample.QdScore:0.0}");
            var fmt = ChartAxis.Mono(readout, Ui.Resolve(this, Ui.TextPrimary));
            double boxW = fmt.Width + 20;
            double boxX = atX + 10 + boxW > Bounds.Width ? atX - 10 - boxW : atX + 10;
            Ui.DrawHudPill(context, this, new Point(Math.Max(LeftMargin, boxX), TopMargin), readout);
        }
    }

    private QdSample FindClosest(int gen)
    {
        int lo = 0, hi = _samples.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_samples[mid].Generation <= gen) lo = mid;
            else hi = mid - 1;
        }
        return _samples[lo];
    }
}

/// <summary>
/// Interactive Quality-Diversity showcase powered by <see cref="MapElites{TGenome}"/>:
/// illuminates a 2D archive of obstacle-avoiding robot arm postures in real time.
/// </summary>
public sealed class ArmPage : RunPage
{
    private readonly ArmWorkshopCanvas _workshop = new();
    private readonly ArmArchiveCanvas _archive = new();
    private readonly QdMetricChart _coverageChart = new(coverageMode: true) { Height = 74 };
    private readonly QdMetricChart _qdChart = new(coverageMode: false) { Height = 74 };

    private readonly TextBlock _batches = Value(), _evals = Value(), _coverage = Value(highlight: true), _feasible = Value();
    private readonly TextBlock _qdScore = Value(), _bestStrain = Value(), _batchTime = Value(), _elapsed = Value();

    private readonly ComboBox _course, _selectionMode;
    private readonly NumericUpDown _joints, _bins, _batchSize, _initialPop, _mutationRate, _crossoverRate;
    private readonly CheckBox _showHeatmap, _showGhosts, _avoidSelfCross, _useLineDd;
    private readonly Button _tourButton;

    private EliteSolution<PlanarArm>[]? _warmSeed;
    private int _warmSeedJoints;

    public ArmPage() : base(generationsPerSecond: 60)
    {
        _tourButton = AddButton("Tour archive", ToggleTour);
        AddButton("Add pillar", () => _workshop.AddRandomPillar());
        AddButton("Add wall", () => _workshop.AddSampleWall());
        AddButton("Reset", ResetCourse);

        _course = new ComboBox { ItemsSource = ArmCourse.All, SelectedIndex = 0 };
        AddParameter("Obstacle course", _course);
        _joints = AddNumber("Joints", 4, 20, 10, 1);
        _bins = AddNumber("Archive grid", 12, 36, 24, 4);

        _showHeatmap = new CheckBox { Content = "Heatmap overlay", IsChecked = true };
        _showGhosts = new CheckBox { Content = "Kinematic ghost trails", IsChecked = true };
        _avoidSelfCross = new CheckBox { Content = "Avoid self-crossing", IsChecked = true };
        AddParameter("Display", new StackPanel { Spacing = 4, Children = { _showHeatmap, _showGhosts, _avoidSelfCross } });

        _batchSize = AddEngineNumber("Batch size", 16, 512, 128, 16);
        _initialPop = AddEngineNumber("Initial samples", 32, 2048, 512, 64);
        _mutationRate = AddEngineNumber("Mutation rate", 0, 1, 0.16, 0.02);
        _crossoverRate = AddEngineNumber("Crossover rate", 0, 1, 0.50, 0.05);
        _selectionMode = new ComboBox { ItemsSource = Enum.GetValues<MapElitesSelection>(), SelectedItem = MapElitesSelection.FeasiblePriority };
        AddParameter("Archive selection", _selectionMode);
        _useLineDd = new CheckBox { Content = "Iso+LineDD variation (σ₂=0.2)", IsChecked = true };
        AddParameter("Emitter", _useLineDd);

        _course.SelectionChanged += (_, _) =>
        {
            if (_course.SelectedItem is ArmCourse c)
            {
                _workshop.LoadCourse(c);
                RestartIfActive();
            }
        };
        _joints.ValueChanged += (_, _) =>
        {
            _workshop.PreviewJoints = ReadInt(_joints);
            _workshop.InvalidateVisual();
        };
        _showHeatmap.IsCheckedChanged += (_, _) => { _workshop.ShowHeatmap = _showHeatmap.IsChecked == true; _workshop.InvalidateVisual(); };
        _showGhosts.IsCheckedChanged += (_, _) => { _workshop.ShowGhosts = _showGhosts.IsChecked == true; _workshop.InvalidateVisual(); };

        _workshop.ObstaclesChanged += RestartIfActive;
        _workshop.SelectionChanged += (active, pinned) => _archive.UpdateSelection(active, pinned);
        _workshop.AutoTourChanged += on => _tourButton.Content = on ? "Stop tour" : "Tour archive";
        _archive.CellHovered += cell => _workshop.SetExternalHover(cell);
        _archive.CellClicked += cell => _workshop.TogglePin(cell);

        // Main stage: Interactive Workshop (left) + MAP-Elites Archive Matrix (right)
        var stageGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("1.45*,12,1*") };
        var workshopCard = Group("Interactive robotics workshop", _workshop);
        var archiveCard = Group("MAP-Elites behavioral archive", _archive);
        Grid.SetColumn(workshopCard, 0);
        Grid.SetColumn(archiveCard, 2);
        stageGrid.Children.Add(workshopCard);
        stageGrid.Children.Add(archiveCard);

        // KPI strip
        var kpis = BuildKpiStrip(
            ("Batches", _batches),
            ("Coverage", _coverage),
            ("Feasible niches", _feasible),
            ("QD-Score", _qdScore),
            ("Evaluations", _evals),
            ("Best strain", _bestStrain),
            ("Time / batch", _batchTime),
            ("Elapsed", _elapsed));

        // Dual charts (Coverage % + QD-Score) with shared Log X toggle
        var logToggle = BuildLogXToggle(logX => { _coverageChart.LogX = logX; _qdChart.LogX = logX; });
        var chartGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*") };
        var covCard = Group("Archive coverage (%)", _coverageChart, headerRight: BuildCoverageLegend());
        var qdCard = Group("Quality-Diversity score", _qdChart, headerRight: logToggle);
        Grid.SetColumn(qdCard, 2);
        chartGrid.Children.Add(covCard);
        chartGrid.Children.Add(qdCard);

        Build("Robot Arm Illumination", stageGrid,
            "Quality-Diversity (MAP-Elites) illuminates a full 2D archive of obstacle-avoiding arm postures in one run. Sweep your cursor across the room or archive to pose the arm live, or drag obstacles to watch the repertoire adapt.",
            kpis, chartGrid);
    }

    private void ToggleTour()
    {
        _workshop.AutoTour = !_workshop.AutoTour;
        _tourButton.Content = _workshop.AutoTour ? "Stop tour" : "Tour archive";
    }

    private void ResetCourse()
    {
        if (_course.SelectedItem is ArmCourse c)
        {
            _workshop.LoadCourse(c);
            RestartIfActive();
        }
    }

    protected override Action<RunContext> Prepare(bool warm)
    {
        int joints = ReadInt(_joints);
        int bins = ReadInt(_bins);
        var problem = new ArmProblem([.. _workshop.Obstacles], joints, _avoidSelfCross.IsChecked == true);
        var options = new MapElitesOptions
        {
            BatchSize = ReadInt(_batchSize),
            InitialPopulationSize = ReadInt(_initialPop),
            Bins = [bins, bins],
            ClampDescriptors = true,
            Selection = _selectionMode.SelectedItem is MapElitesSelection sel ? sel : MapElitesSelection.FeasiblePriority,
            LineVariation = _useLineDd.IsChecked == true ? 0.2f : null,
            MutationRate = Rate.Fixed((float)Read(_mutationRate)),
            CrossoverRate = (float)Read(_crossoverRate),
            MaxDegreeOfParallelism = EngineThreads,
        };

        _coverageChart.Clear();
        _qdChart.Clear();
        if (!warm)
        {
            _warmSeed = null;
            _workshop.ClearFrame();
            _archive.UpdateFrame(null);
        }

        var seed = warm && _warmSeedJoints == joints ? _warmSeed : null;
        return run => Work(run, problem, options, bins, seed);
    }

    private void Work(RunContext run, ArmProblem problem, MapElitesOptions options, int bins, EliteSolution<PlanarArm>[]? warmSeed)
    {
        var qd = new MapElites<PlanarArm>(problem, options);
        if (warmSeed != null)
        {
            foreach (var elite in warmSeed)
                qd.Inject(elite.Genome);
        }

        var changedSincePublish = new HashSet<int>();
        qd.ArchiveChanged += engine =>
        {
            foreach (int cell in engine.LastUpdatedCells)
                changedSincePublish.Add(cell);
        };
        var elapsed = qd.Elapsed;
        double batchMs = 0;

        void Publish()
        {
            int count = qd.CellCount;
            var state = new byte[count];
            var strain = new float[count];
            var tipX = new float[count];
            var tipY = new float[count];
            var angles = new float[count][];
            int feasibleCells = qd.FeasibleCells;

            var filled = qd.FilledCellIndices;
            for (int k = 0; k < filled.Length; k++)
            {
                int cell = filled[k];
                double viol = qd.GetViolation(cell);
                double fit = qd.GetFitness(cell);
                bool feas = viol == 0.0;
                state[cell] = (byte)(feas ? 2 : 1);
                strain[cell] = (float)(feas ? fit : viol);

                var desc = qd.GetDescriptors(cell);
                tipX[cell] = (float)desc[0];
                tipY[cell] = (float)desc[1];

                var g = qd.GetElite(cell);
                var packed = new float[problem.Joints];
                packed[0] = g.BaseAngle;
                g.JointAngles.CopyTo(packed.AsSpan(1));
                angles[cell] = packed;
            }

            int[] changed = [.. changedSincePublish];
            changedSincePublish.Clear();

            double qdScore = qd.ComputeQdScore(ArmProblem.QdScoreOffset);
            var frame = new ArmArchiveFrame(
                qd.Generation,
                qd.Evaluations,
                bins,
                problem.Joints,
                problem.LinkLengths,
                qd.FilledCells,
                feasibleCells,
                count,
                qdScore,
                qd.HasBest ? qd.BestFitness : double.NaN,
                qd.BestIsFeasible,
                qd.BestCellIndex,
                qd.StagnantGenerations,
                batchMs,
                qd.Elapsed,
                state,
                strain,
                tipX,
                tipY,
                angles,
                changed);

            var snapshot = qd.SnapshotArchive();
            var sample = new QdSample(qd.Generation, (double)feasibleCells / count, qd.Coverage, qdScore);

            run.Post(() =>
            {
                _warmSeed = snapshot;
                _warmSeedJoints = problem.Joints;
                _workshop.UpdateFrame(frame);
                _archive.UpdateFrame(frame);
                _coverageChart.Add(sample);
                _qdChart.Add(sample);
                ShowStats(frame);
            });
        }

        qd.GenerationCompleted += engine =>
        {
            batchMs = (engine.Elapsed - elapsed).TotalMilliseconds;
            elapsed = engine.Elapsed;
            run.AfterGeneration(Publish);
        };

        Publish();
        run.WaitWhilePaused();
        qd.Run(int.MaxValue, run.Token);
    }

    private void ShowStats(ArmArchiveFrame f)
    {
        _batches.Text = f.Generation.ToString("N0", CultureInfo.InvariantCulture);
        _evals.Text = f.Evaluations.ToString("N0", CultureInfo.InvariantCulture);
        double feasPct = 100.0 * f.FeasibleCells / f.CellCount;
        _coverage.Text = FormattableString.Invariant($"{feasPct:0.0}%");
        _feasible.Text = FormattableString.Invariant($"{f.FeasibleCells} / {f.CellCount}");
        _feasible[!TextBlock.ForegroundProperty] = Ui.Dynamic(f.FeasibleCells > 0 ? Ui.Success : Ui.Warning);
        _qdScore.Text = f.QdScore.ToString("0.0", CultureInfo.InvariantCulture);
        _bestStrain.Text = f.BestIsFeasible && double.IsFinite(f.BestStrain)
            ? f.BestStrain.ToString("0.0000", CultureInfo.InvariantCulture)
            : "–";
        if (f.BatchMs > 0) _batchTime.Text = f.BatchMs.ToString("0.00", CultureInfo.InvariantCulture) + " ms";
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

    private static StackPanel BuildCoverageLegend()
    {
        static StackPanel Item(string label, string colorKey)
        {
            var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
            dot[!Shape.FillProperty] = Ui.Dynamic(colorKey);
            var tb = new TextBlock { Text = label, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
            tb[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { dot, tb } };
        }
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Item("Feasible", Ui.Success), Item("All cells", Ui.Warning) },
        };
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
