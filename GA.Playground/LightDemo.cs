using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace GA.Playground;

public readonly record struct Wall(Vector2 A, Vector2 B)
{
    public float MinX => Math.Min(A.X, B.X);
    public float MaxX => Math.Max(A.X, B.X);
    public float MinY => Math.Min(A.Y, B.Y);
    public float MaxY => Math.Max(A.Y, B.Y);

    public float DistanceTo(Vector2 p)
    {
        var ab = B - A;
        float lenSq = ab.LengthSquared();
        if (lenSq < 1e-8f) return Vector2.Distance(p, A);
        float t = Math.Clamp(Vector2.Dot(p - A, ab) / lenSq, 0, 1);
        return Vector2.Distance(p, A + ab * t);
    }

    public bool BlocksSegment(Vector2 p0, Vector2 p1)
    {
        if (Math.Max(p0.X, p1.X) < MinX || Math.Min(p0.X, p1.X) > MaxX ||
            Math.Max(p0.Y, p1.Y) < MinY || Math.Min(p0.Y, p1.Y) > MaxY)
            return false;

        Vector2 d = p1 - p0;
        Vector2 e = B - A;
        float denom = d.X * e.Y - d.Y * e.X;
        if (MathF.Abs(denom) < 1e-8f) return false;
        Vector2 ao = A - p0;
        float inv = 1f / denom;
        float t = (ao.X * e.Y - ao.Y * e.X) * inv;
        float u = (ao.X * d.Y - ao.Y * d.X) * inv;
        return t > 1e-4f && t < 1f - 1e-4f && u >= -1e-4f && u <= 1f + 1e-4f;
    }

    public bool IntersectRay(Vector2 origin, Vector2 dir, out float t)
    {
        Vector2 e = B - A;
        float denom = dir.X * e.Y - dir.Y * e.X;
        if (MathF.Abs(denom) < 1e-8f) { t = float.PositiveInfinity; return false; }
        Vector2 ao = A - origin;
        float inv = 1f / denom;
        t = (ao.X * e.Y - ao.Y * e.X) * inv;
        float u = (ao.X * dir.Y - ao.Y * dir.X) * inv;
        return t >= 0 && u >= -1e-4f && u <= 1f + 1e-4f;
    }
}

public record struct Lamp(float X, float Y)
{
    public Vector2 Position => new(X, Y);

    [Random]
    public static Lamp Create(ref Rng rng) => new(0.06f + 0.88f * rng.NextFloat(), 0.06f + 0.88f * rng.NextFloat());
}

/// <summary>
/// A variable-length, runtime-sized list of lamps. Cut-and-splice crossover combines lighting layouts from two parents,
/// while <c>[LengthMutation]</c> inserts lamps to close dark spots and prunes redundant ones once coverage is met.
/// </summary>
[Genome]
public readonly ref partial struct LightPlan
{
    [Gene(MinLength = 1, MaxLength = Gene.Runtime), Domain(0.03, 0.97), GaussianMutation(0.07), LengthMutation(Insert = 0.08, Delete = 0.11)]
    public partial Span<Lamp> Lamps { get; }
}

public readonly record struct LightResult(
    [Fitness(Goal.Minimize)] double Cost,
    [Constraint] double UnlitDeficit);

/// <summary>Named architectural floorplans inside the unit square.</summary>
public sealed record FloorplanPreset(string Name, Wall[] Walls)
{
    public static readonly FloorplanPreset[] All =
    [
        new("Art Gallery",
        [
            new(new(0.32f, 0.00f), new(0.32f, 0.36f)),
            new(new(0.32f, 0.56f), new(0.32f, 1.00f)),
            new(new(0.68f, 0.00f), new(0.68f, 0.44f)),
            new(new(0.68f, 0.64f), new(0.68f, 1.00f)),
            new(new(0.32f, 0.36f), new(0.52f, 0.36f)),
            new(new(0.48f, 0.64f), new(0.68f, 0.64f)),
        ]),
        new("Four Chambers",
        [
            new(new(0.50f, 0.00f), new(0.50f, 0.34f)),
            new(new(0.50f, 0.66f), new(0.50f, 1.00f)),
            new(new(0.00f, 0.50f), new(0.28f, 0.50f)),
            new(new(0.72f, 0.50f), new(1.00f, 0.50f)),
            new(new(0.36f, 0.34f), new(0.64f, 0.34f)),
            new(new(0.36f, 0.66f), new(0.64f, 0.66f)),
        ]),
        new("Spiral Maze",
        [
            new(new(0.22f, 0.00f), new(0.22f, 0.76f)),
            new(new(0.22f, 0.76f), new(0.78f, 0.76f)),
            new(new(0.78f, 0.24f), new(0.78f, 0.76f)),
            new(new(0.44f, 0.24f), new(0.78f, 0.24f)),
            new(new(0.44f, 0.24f), new(0.44f, 0.54f)),
            new(new(0.44f, 0.54f), new(0.60f, 0.54f)),
        ]),
        new("Temple Pillars",
        [
            // Six sturdy staggered column partitions
            new(new(0.24f, 0.20f), new(0.34f, 0.30f)),
            new(new(0.76f, 0.20f), new(0.66f, 0.30f)),
            new(new(0.44f, 0.44f), new(0.56f, 0.56f)),
            new(new(0.56f, 0.44f), new(0.44f, 0.56f)),
            new(new(0.24f, 0.80f), new(0.34f, 0.70f)),
            new(new(0.76f, 0.80f), new(0.66f, 0.70f)),
        ]),
    ];

    public override string ToString() => Name;
}

/// <summary>Per-thread distance buffer for fast zero-allocation shadow evaluation.</summary>
public sealed class LightWorkspace(int sampleCount)
{
    public readonly float[] BestDistSq = new float[sampleCount];
}

/// <summary>
/// Minimizes the number of lamps required to illuminate at least <see cref="TargetCoverage"/> of the floorplan.
/// </summary>
[Problem]
public sealed partial class LightProblem
{
    public const int Grid = 22;
    private const float WallClearance = 0.015f;

    private readonly Wall[] _walls;
    private readonly Vector2[] _samples;
    private readonly int _maxLamps;
    private readonly float _range, _rangeSq, _targetCoverage;

    public LightProblem(Wall[] walls, int maxLamps, float range, float targetCoverage)
    {
        _walls = walls;
        _maxLamps = maxLamps;
        _range = range;
        _rangeSq = range * range;
        _targetCoverage = targetCoverage;
        _samples = BuildSamples(walls);
    }

    public Wall[] Walls => _walls;
    public Vector2[] Samples => _samples;
    public int MaxLamps => _maxLamps;
    public float Range => _range;
    public float TargetCoverage => _targetCoverage;

    [Shape]
    public LightPlan.Shape Shape() => new(lampsMaxLength: _maxLamps);

    [Workspace]
    public LightWorkspace CreateWorkspace() => new(_samples.Length);

    [Evaluate]
    public LightResult Evaluate(LightPlan g, LightWorkspace ws)
    {
        var (coverage, avgDist) = Measure(g.Lamps, ws.BestDistSq);
        double deficit = Math.Max(0, _targetCoverage - coverage);
        // Primary goal: fewest lamps; gentle tiebreaker favors lamps centered in rooms rather than hugging edges
        double cost = g.Lamps.Length + 0.12 * avgDist;
        return new(cost, deficit);
    }

    public (float Coverage, float AvgDist) Measure(ReadOnlySpan<Lamp> lamps, float[] bestDistSq)
    {
        int n = _samples.Length;
        if (n == 0) return (1f, 0f);
        Array.Fill(bestDistSq, float.PositiveInfinity);

        foreach (var lamp in lamps)
        {
            var lp = lamp.Position;
            if (IsInsideWall(lp)) continue;

            for (int i = 0; i < n; i++)
            {
                var sp = _samples[i];
                float d2 = Vector2.DistanceSquared(lp, sp);
                if (d2 > _rangeSq || d2 >= bestDistSq[i]) continue;
                if (!IsBlocked(lp, sp)) bestDistSq[i] = d2;
            }
        }

        int lit = 0;
        double sumDist = 0;
        for (int i = 0; i < n; i++)
        {
            float d2 = bestDistSq[i];
            if (!float.IsPositiveInfinity(d2))
            {
                lit++;
                sumDist += MathF.Sqrt(d2);
            }
        }
        float coverage = (float)lit / n;
        float avgDist = lit > 0 ? (float)(sumDist / lit) : _range;
        return (coverage, avgDist);
    }

    public bool IsInsideWall(Vector2 p)
    {
        foreach (var w in _walls)
            if (w.DistanceTo(p) < WallClearance) return true;
        return false;
    }

    private bool IsBlocked(Vector2 a, Vector2 b)
    {
        foreach (var w in _walls)
            if (w.BlocksSegment(a, b)) return true;
        return false;
    }

    private static Vector2[] BuildSamples(Wall[] walls)
    {
        var list = new List<Vector2>(Grid * Grid);
        for (int y = 0; y < Grid; y++)
        {
            float fy = (y + 0.5f) / Grid;
            for (int x = 0; x < Grid; x++)
            {
                float fx = (x + 0.5f) / Grid;
                var p = new Vector2(fx, fy);
                bool nearWall = false;
                foreach (var w in walls)
                {
                    if (w.DistanceTo(p) < WallClearance) { nearWall = true; break; }
                }
                if (!nearWall) list.Add(p);
            }
        }
        return [.. list];
    }

    /// <summary>Computes the exact 2D visibility polygon of a single lamp clipped to the walls, room bounds, and light range.</summary>
    public static Vector2[] BuildVisibilityPolygon(Vector2 origin, Wall[] walls, float range)
    {
        Span<Wall> bounds =
        [
            new(new(0, 0), new(1, 0)),
            new(new(1, 0), new(1, 1)),
            new(new(1, 1), new(0, 1)),
            new(new(0, 1), new(0, 0)),
        ];

        // Cast rays toward every wall corner (±epsilon for crisp shadow edges) plus uniform rays for smooth circular range arcs
        const int uniformRays = 56;
        var angles = new List<float>(uniformRays + walls.Length * 6 + 12);
        for (int i = 0; i < uniformRays; i++)
            angles.Add(-MathF.PI + MathF.Tau * i / uniformRays);

        void AimAt(Vector2 corner)
        {
            float a = MathF.Atan2(corner.Y - origin.Y, corner.X - origin.X);
            angles.Add(a - 0.0005f);
            angles.Add(a);
            angles.Add(a + 0.0005f);
        }

        foreach (var w in walls) { AimAt(w.A); AimAt(w.B); }
        AimAt(new(0, 0)); AimAt(new(1, 0)); AimAt(new(1, 1)); AimAt(new(0, 1));
        angles.Sort();

        var polygon = new Vector2[angles.Count];
        for (int i = 0; i < angles.Count; i++)
        {
            var (s, c) = MathF.SinCos(angles[i]);
            var dir = new Vector2(c, s);
            float bestT = range;
            foreach (var b in bounds)
                if (b.IntersectRay(origin, dir, out float t) && t < bestT) bestT = t;
            foreach (var w in walls)
                if (w.IntersectRay(origin, dir, out float t) && t < bestT) bestT = t;
            polygon[i] = origin + dir * bestT;
        }
        return polygon;
    }
}

public sealed record LampVisual(Vector2 Position, Vector2[] VisibilityPolygon);

public sealed record LightFrame(
    int Generation, int MaxLamps, float Range, float Coverage, float TargetCoverage, bool Feasible,
    LampVisual[] Lamps, Vector2[] UnlitSamples);

/// <summary>
/// Architectural floorplan canvas with exact raycasted visibility polygons, warm radial illumination, dark-spot
/// indicators, and live wall drawing / erasing.
/// </summary>
public sealed class LightView : UnitCanvas
{
    private static readonly Color LampGold = Color.Parse("#FBBF24");
    private static readonly Color LampWarm = Color.Parse("#F59E0B");
    private static readonly Color ShadowDot = Color.Parse("#F43F5E");

    private LightFrame? _frame;
    private Vector2? _dragStart, _dragEnd;

    public List<Wall> Walls { get; } = [];

    public event Action? Edited;

    public LightView() => Load(FloorplanPreset.All[0]);

    public void Load(FloorplanPreset preset)
    {
        Walls.Clear();
        Walls.AddRange(preset.Walls);
        _frame = null;
        InvalidateVisual();
    }

    public LightFrame? Frame
    {
        get => _frame;
        set { _frame = value; InvalidateVisual(); }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var u = ToUnit(e.GetPosition(this));
        var p = new Vector2((float)Math.Clamp(u.X, 0, 1), (float)Math.Clamp(u.Y, 0, 1));

        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            int best = -1;
            float bestDist = 0.045f;
            for (int i = 0; i < Walls.Count; i++)
            {
                float d = Walls[i].DistanceTo(p);
                if (d < bestDist) { bestDist = d; best = i; }
            }
            if (best >= 0)
            {
                Walls.RemoveAt(best);
                Edited?.Invoke();
                InvalidateVisual();
            }
            return;
        }

        _dragStart = _dragEnd = p;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_dragStart == null) return;
        var u = ToUnit(e.GetPosition(this));
        _dragEnd = new Vector2((float)Math.Clamp(u.X, 0, 1), (float)Math.Clamp(u.Y, 0, 1));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_dragStart is { } a && _dragEnd is { } b && Vector2.Distance(a, b) > 0.04f)
        {
            Walls.Add(new Wall(a, b));
            Edited?.Invoke();
        }
        _dragStart = _dragEnd = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var sq = Square;
        bool dark = Ui.IsDark(this);

        using (context.PushClip(new RoundedRect(sq, 6)))
        {
            // Shadowed floor background + architectural blueprint grid
            context.DrawRectangle(new SolidColorBrush(Color.Parse(dark ? "#0D111A" : "#CFD8E6")), null, sq);
            var gridPen = new Pen(new SolidColorBrush(dark ? Colors.White : Color.Parse("#334155"), dark ? 0.045 : 0.10), 1);
            for (int i = 1; i < 10; i++)
            {
                double f = i / 10.0;
                context.DrawLine(gridPen, ToScreen(f, 0), ToScreen(f, 1));
                context.DrawLine(gridPen, ToScreen(0, f), ToScreen(1, f));
            }

            if (_frame != null)
            {
                // Draw each lamp's exact raycasted visibility polygon with soft warm radial glow
                foreach (var lamp in _frame.Lamps)
                {
                    if (lamp.VisibilityPolygon.Length < 3) continue;
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        g.BeginFigure(ToScreen(lamp.VisibilityPolygon[0].X, lamp.VisibilityPolygon[0].Y), isFilled: true);
                        for (int i = 1; i < lamp.VisibilityPolygon.Length; i++)
                            g.LineTo(ToScreen(lamp.VisibilityPolygon[i].X, lamp.VisibilityPolygon[i].Y));
                        g.EndFigure(true);
                    }

                    var lampScreen = ToScreen(lamp.Position.X, lamp.Position.Y);
                    var centerAbs = new RelativePoint(lampScreen, RelativeUnit.Absolute);
                    double radiusPx = _frame.Range * sq.Width;
                    var lightBrush = new RadialGradientBrush
                    {
                        Center = centerAbs,
                        GradientOrigin = centerAbs,
                        RadiusX = new RelativeScalar(radiusPx, RelativeUnit.Absolute),
                        RadiusY = new RelativeScalar(radiusPx, RelativeUnit.Absolute),
                        GradientStops = dark
                            ?
                            [
                                new GradientStop(Color.FromArgb(145, 254, 240, 138), 0.0),
                                new GradientStop(Color.FromArgb(95, 251, 191, 36), 0.45),
                                new GradientStop(Color.FromArgb(38, 245, 158, 11), 0.85),
                                new GradientStop(Color.FromArgb(14, 217, 119, 6), 1.0),
                            ]
                            :
                            [
                                new GradientStop(Color.FromArgb(200, 255, 251, 224), 0.0),
                                new GradientStop(Color.FromArgb(150, 254, 240, 138), 0.50),
                                new GradientStop(Color.FromArgb(75, 251, 191, 36), 0.90),
                                new GradientStop(Color.FromArgb(25, 245, 158, 11), 1.0),
                            ],
                    };
                    context.DrawGeometry(lightBrush, null, geo);
                }

                // Highlight remaining unlit shadow pockets with subtle rose markers
                var darkDot = new SolidColorBrush(ShadowDot, dark ? 0.52 : 0.48);
                foreach (var pt in _frame.UnlitSamples)
                    context.DrawEllipse(darkDot, null, ToScreen(pt.X, pt.Y), 2.1, 2.1);
            }

            // Crisp architectural walls
            var wallShadow = new Pen(new SolidColorBrush(Colors.Black, dark ? 0.55 : 0.25), 7, lineCap: PenLineCap.Round);
            var wallBody = new Pen(new SolidColorBrush(Color.Parse(dark ? "#475569" : "#334155")), 4.6, lineCap: PenLineCap.Round);
            var wallEdge = new Pen(new SolidColorBrush(Color.Parse(dark ? "#94A3B8" : "#64748B")), 1.2, lineCap: PenLineCap.Round);
            foreach (var wall in Walls)
            {
                var a = ToScreen(wall.A.X, wall.A.Y);
                var b = ToScreen(wall.B.X, wall.B.Y);
                context.DrawLine(wallShadow, a, b);
                context.DrawLine(wallBody, a, b);
                context.DrawLine(wallEdge, a, b);
            }

            // Live wall sketch preview
            if (_dragStart is { } s && _dragEnd is { } d)
            {
                var previewPen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8")), 3, new DashStyle([5, 3], 0), lineCap: PenLineCap.Round);
                context.DrawLine(previewPen, ToScreen(s.X, s.Y), ToScreen(d.X, d.Y));
            }

            // Lamp fixtures drawn on top so they always shine clearly
            if (_frame != null)
            {
                foreach (var lamp in _frame.Lamps)
                {
                    var lp = ToScreen(lamp.Position.X, lamp.Position.Y);
                    context.DrawEllipse(new SolidColorBrush(LampGold, 0.34), null, lp, 10, 10);
                    context.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(LampWarm), 2), lp, 4.5, 4.5);
                }

                string hud = FormattableString.Invariant(
                    $"Gen {_frame.Generation}  ·  {_frame.Lamps.Length} / {_frame.MaxLamps} lamps  ·  {_frame.Coverage * 100:0.0}% lit");
                var dot = new SolidColorBrush(_frame.Feasible ? Color.Parse("#10B981") : LampWarm);
                Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), hud, dot: dot);
            }
            else
            {
                Ui.DrawEmptyState(context, this, sq, "Art gallery ready", "Press Start, drag to draw walls, or right-click a wall to remove it");
            }

            if (_frame != null && sq.Width >= 340)
            {
                var hint = new FormattedText("Drag to draw wall · Right-click to erase", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    Typeface.Default, 11, Ui.Resolve(this, Ui.TextMuted));
                context.DrawText(hint, new Point(sq.Right - hint.Width - 12, sq.Top + 14));
            }
        }
        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }
}

public sealed class LightPage : DemoPage<LightPlan, LightFrame>
{
    private readonly LightView _view = new();
    private readonly ComboBox _preset;
    private readonly NumericUpDown _maxLamps, _range, _targetCoverage;

    public LightPage() : base(new EngineDefaults(Population: 160, Tournament: 4, MutationRate: 0.08, GenerationsPerSecond: 60))
    {
        AddButton("Clear walls", () =>
        {
            _view.Walls.Clear();
            _view.InvalidateVisual();
            RestartIfActive();
        });

        _preset = new ComboBox { ItemsSource = FloorplanPreset.All, SelectedIndex = 0 };
        AddParameter("Floorplan", _preset);
        _maxLamps = AddNumber("Max lamps", 2, 20, 12, 1);
        _range = AddNumber("Lamp range", 0.25, 1.4, 0.72, 0.05);
        _targetCoverage = AddNumber("Target lit (%)", 50, 100, 98, 1);

        _preset.SelectionChanged += (_, _) =>
        {
            if (_preset.SelectedItem is FloorplanPreset preset)
            {
                _view.Load(preset);
                RestartIfActive();
            }
        };
        _view.Edited += RestartIfActive;

        Build("Art Gallery Lights", Group("Raycast visibility & shadows", _view),
            "Variable-length runtime-sized genome under a coverage constraint. First adds lamps to eliminate shadows, then prunes redundant fixtures to light the whole gallery with as few lamps as possible.");
    }

    protected override bool HasConstraints => true;

    protected override IProblem<LightPlan> CreateProblem() =>
        new LightProblem([.. _view.Walls], ReadInt(_maxLamps), (float)Read(_range), (float)(Read(_targetCoverage) / 100.0));

    protected override void SeedWarm(GeneticAlgorithm<LightPlan> ga, Solution<LightPlan> previous, int count)
    {
        if (previous.Genome.LampsMaxLength == ga.Best.LampsMaxLength) ga.Inject(previous.Genome, count);
    }

    protected override LightFrame Capture(GeneticAlgorithm<LightPlan> ga)
    {
        var problem = (LightProblem)ga.Problem;
        var ws = problem.CreateWorkspace();
        var best = ga.Best;
        var (coverage, _) = problem.Measure(best.Lamps, ws.BestDistSq);

        var visuals = new LampVisual[best.Lamps.Length];
        for (int i = 0; i < visuals.Length; i++)
        {
            var pos = best.Lamps[i].Position;
            visuals[i] = new LampVisual(pos, problem.IsInsideWall(pos) ? [] : LightProblem.BuildVisibilityPolygon(pos, problem.Walls, problem.Range));
        }

        var unlit = new List<Vector2>();
        for (int i = 0; i < problem.Samples.Length; i++)
            if (float.IsPositiveInfinity(ws.BestDistSq[i])) unlit.Add(problem.Samples[i]);

        return new LightFrame(ga.Generation, problem.MaxLamps, problem.Range, coverage, problem.TargetCoverage,
            ga.BestIsFeasible, visuals, [.. unlit]);
    }

    protected override void Show(LightFrame frame) => _view.Frame = frame;
}
