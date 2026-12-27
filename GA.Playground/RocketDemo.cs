using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>The flight plan of a rocket: a runtime-sized list of thrusts, each held for a few time steps.</summary>
[Genome]
public readonly ref partial struct FlightPlan
{
    // Two-point crossover keeps stretches of a plan together and never splits a thrust vector.
    [Gene(Length = Gene.Runtime), Domain(-1, 1), GaussianMutation(0.15), TwoPointCrossover]
    public partial Span<Vector2> Plan { get; }
}

/// <summary>Steer from the start to the target without hitting a wall. Everything lies in a square of 1 x 1.</summary>
[Problem]
public sealed partial class RocketProblem
{
    public const int StepsPerThrust = 5;
    public const float TargetRadius = 0.03f;
    public static readonly Vector2 Launch = new(0.5f, 0.95f);

    private const int Cells = 64;

    private readonly Rect[] _walls;
    private readonly Vector2 _target;
    private readonly int _thrusts;
    private readonly float[] _distances = new float[Cells * Cells]; // way around the walls to the target

    private readonly float _acceleration, _wind;

    public RocketProblem(Rect[] walls, Vector2 target, int thrusts, float power = 1, float wind = 0)
    {
        (_acceleration, _wind) = (0.0006f * power, 0.0006f * wind);
        (_walls, _target, _thrusts) = (walls, target, thrusts);
        MeasureDistances();
    }

    public int Steps => _thrusts * StepsPerThrust;

    [Shape]
    public FlightPlan.Shape Shape() => new(planLength: _thrusts);

    /// <summary>Below 1: hit the target, the sooner the better. Above 1: how far away the closest point of the flight was.</summary>
    [Fitness(Goal.Minimize)]
    public double Score(FlightPlan g)
    {
        var (steps, hit, closest) = Fly(g.Plan, []);
        if (hit) return (double)steps / Steps;
        return 1 + closest + (steps < Steps ? 0.05 : 0); // crashed
    }

    /// <summary>Simulates the flight; writes the position after each step to <paramref name="path"/> unless it is empty.</summary>
    public (int Steps, bool Hit, float Closest) Fly(ReadOnlySpan<Vector2> plan, Span<Vector2> path)
    {
        Vector2 position = Launch, velocity = Vector2.Zero;
        float closest = DistanceToTarget(position);
        for (int step = 0; step < Steps; step++)
        {
            velocity += plan[step / StepsPerThrust] * _acceleration + new Vector2(_wind, 0);
            position += velocity;
            if (!path.IsEmpty) path[step] = position;
            if (Vector2.Distance(position, _target) < TargetRadius) return (step + 1, true, 0);
            // Halfway too: a fast rocket moves about 0.04 per step and could jump over a thin wall.
            if (IsBlocked(position) || IsBlocked(position - velocity / 2)) return (step + 1, false, closest);
            closest = Math.Min(closest, DistanceToTarget(position));
        }
        return (Steps, false, closest);
    }

    private bool IsBlocked(Vector2 p)
    {
        if (p.X < 0 || p.Y < 0 || p.X > 1 || p.Y > 1) return true;
        foreach (var wall in _walls)
            if (wall.Contains(new Point(p.X, p.Y))) return true;
        return false;
    }

    private static int Cell(Vector2 p) =>
        Math.Clamp((int)(p.Y * Cells), 0, Cells - 1) * Cells + Math.Clamp((int)(p.X * Cells), 0, Cells - 1);

    // Near the target the cells are too coarse, so the straight line decides there.
    private float DistanceToTarget(Vector2 p)
    {
        float straight = Vector2.Distance(p, _target);
        return Math.Max(straight, _distances[Cell(p)]);
    }

    /// <summary>
    /// Dijkstra from the target over a grid. The straight-line distance would reward flying into the wall in front of
    /// the target; the way around it doesn't.
    /// </summary>
    private void MeasureDistances()
    {
        Array.Fill(_distances, 3f); // cells without a way to the target
        var queue = new PriorityQueue<int, float>();
        _distances[Cell(_target)] = 0;
        queue.Enqueue(Cell(_target), 0);
        while (queue.TryDequeue(out int cell, out float distance))
        {
            if (distance > _distances[cell]) continue;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int x = cell % Cells + dx, y = cell / Cells + dy;
                    if (x is < 0 or >= Cells || y is < 0 or >= Cells || IsBlocked(new Vector2(x + 0.5f, y + 0.5f) / Cells)) continue;
                    float next = distance + MathF.Sqrt(dx * dx + dy * dy) / Cells;
                    if (next >= _distances[y * Cells + x]) continue;
                    _distances[y * Cells + x] = next;
                    queue.Enqueue(y * Cells + x, next);
                }
        }
    }
}

/// <summary>The flights of one generation. Path 0 is the best ever.</summary>
public sealed record FlightFrame(int Generation, int Steps, Vector2[][] Paths, bool[] Hits);

/// <summary>Replays the flights of a generation in a loop, then goes on with the newest one.</summary>
public sealed class RocketView : UnitCanvas
{
    private static readonly Color TargetColor = Color.Parse("#10B981");
    private static readonly IBrush TargetHalo = new SolidColorBrush(TargetColor, 0.16);
    private static readonly IPen TargetRing = new Pen(new SolidColorBrush(TargetColor, 0.55), 1.5);
    private static readonly IBrush TargetCore = new SolidColorBrush(TargetColor);
    private static readonly IBrush RocketBrush = new SolidColorBrush(Color.Parse("#3B82F6"), 0.7);
    private static readonly IBrush BestBrush = new SolidColorBrush(Color.Parse("#F97316"));
    private static readonly IBrush BestHalo = new SolidColorBrush(Color.Parse("#F97316"), 0.25);
    private static readonly IPen TrailPen = new Pen(new SolidColorBrush(Color.Parse("#3B82F6"), 0.16), 1.1);
    private static readonly IPen BestPen = new Pen(BestBrush, 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly IPen DragPen = new Pen(new SolidColorBrush(Color.Parse("#3B82F6")), 1.5, new DashStyle([4, 3], 0));
    private static readonly IBrush DragFill = new SolidColorBrush(Color.Parse("#3B82F6"), 0.16);

    private readonly DispatcherTimer _timer;
    private FlightFrame? _shown, _newest;
    private int _step;
    private Point? _dragStart;
    private Rect _dragged;

    public RocketView()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) => Advance());
        _timer.Stop();
    }

    public List<Rect> Walls { get; } = [];
    public Vector2 Target { get; set; } = new(0.5f, 0.08f);

    /// <summary>The user moved the target or changed the walls.</summary>
    public event Action? Edited;

    public void Reset() => _shown = _newest = null;

    public void Show(FlightFrame frame)
    {
        _newest = frame;
        if (_shown == null) (_shown, _step) = (frame, 0);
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

    private void Advance()
    {
        if (_shown == null) return;
        _step += 2;
        if (_step >= _shown.Steps + 20) (_shown, _step) = (_newest, 0); // + a short rest at the end
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(this);
        var at = ToUnit(pointer.Position);
        if (!pointer.Properties.IsRightButtonPressed) (_dragStart, _dragged) = (at, default);
        else if (Walls.RemoveAll(w => w.Contains(at)) > 0) NotifyEdited();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_dragStart is not { } start) return;
        _dragged = new Rect(start, ToUnit(e.GetPosition(this))).Normalize();
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_dragStart is not { } start) return;
        _dragStart = null;
        var launch = new Point(RocketProblem.Launch.X, RocketProblem.Launch.Y);
        if (Math.Max(_dragged.Width, _dragged.Height) < 0.02) Target = new Vector2((float)start.X, (float)start.Y); // a click
        else if (_dragged.Inflate(0.02).Contains(launch)) { InvalidateVisual(); return; } // would bury the rockets
        else
        {
            // Thinner walls could still be jumped over.
            Walls.Add(new Rect(_dragged.X, _dragged.Y, Math.Max(_dragged.Width, 0.03), Math.Max(_dragged.Height, 0.03)));
        }
        NotifyEdited();
    }

    private void NotifyEdited()
    {
        InvalidateVisual();
        Edited?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // makes the whole area clickable
        bool dark = Ui.IsDark(this);
        var sq = Square;
        using var clip = context.PushClip(sq);

        // Flight arena background + subtle coordinate grid
        context.DrawRectangle(Ui.Resolve(this, Ui.BgWell), new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
        var gridPen = new Pen(new SolidColorBrush(dark ? Colors.White : Colors.Black, dark ? 0.04 : 0.05), 1);
        for (int g = 1; g < 10; g++)
        {
            double t = g / 10.0;
            context.DrawLine(gridPen, ToScreen(t, 0), ToScreen(t, 1));
            context.DrawLine(gridPen, ToScreen(0, t), ToScreen(1, t));
        }

        // Solid beveled obstacle walls
        var wallFill = new SolidColorBrush(Color.Parse(dark ? "#334155" : "#64748B"));
        var wallBorder = new Pen(new SolidColorBrush(Color.Parse(dark ? "#475569" : "#475569")), 1.2);
        foreach (var wall in Walls)
            context.DrawRectangle(wallFill, wallBorder, ToScreen(wall), 4, 4);
        if (_dragStart != null)
            context.DrawRectangle(DragFill, DragPen, ToScreen(_dragged), 4, 4);

        // Concentric target bullseye
        double radius = RocketProblem.TargetRadius * sq.Width;
        var targetPt = ToScreen(Target.X, Target.Y);
        context.DrawEllipse(TargetHalo, null, targetPt, radius * 1.55, radius * 1.55);
        context.DrawEllipse(null, TargetRing, targetPt, radius, radius);
        context.DrawEllipse(TargetCore, null, targetPt, radius * 0.45, radius * 0.45);

        // Launch pad marker
        var launchPt = ToScreen(RocketProblem.Launch.X, RocketProblem.Launch.Y);
        var padPen = new Pen(Ui.Resolve(this, Ui.TextMuted), 1.8);
        context.DrawEllipse(null, padPen, launchPt, 7, 7);
        context.DrawLine(padPen, launchPt - new Point(10, 0), launchPt + new Point(10, 0));

        if (_shown == null)
        {
            Ui.DrawEmptyState(context, this, sq, "Flight arena ready", "Click to move target · drag to add wall · right-click wall to remove");
            return;
        }

        // Trails and directional rocket chevrons
        for (int i = _shown.Paths.Length - 1; i >= 0; i--)
        {
            var path = _shown.Paths[i];
            int end = Math.Min(_step, path.Length - 1);
            var trail = new StreamGeometry();
            using (var line = trail.Open())
            {
                line.BeginFigure(launchPt, isFilled: false);
                for (int k = 0; k <= end; k += 2) line.LineTo(ToScreen(path[k].X, path[k].Y));
                line.LineTo(ToScreen(path[end].X, path[end].Y));
                line.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, i == 0 ? BestPen : TrailPen, trail);

            var pos = ToScreen(path[end].X, path[end].Y);
            var prev = end > 0 ? ToScreen(path[end - 1].X, path[end - 1].Y) : launchPt;
            double dx = pos.X - prev.X, dy = pos.Y - prev.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            double ux = len > 0.01 ? dx / len : 0, uy = len > 0.01 ? dy / len : -1;
            if (i == 0) context.DrawEllipse(BestHalo, null, pos, 9, 9);
            DrawChevron(context, pos, ux, uy, i == 0 ? 7.5 : 4.5, i == 0 ? BestBrush : RocketBrush);
        }

        int hits = _shown.Hits.Count(h => h);
        Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10),
            $"Gen {_shown.Generation}  ·  {hits} / {_shown.Paths.Length} hit target",
            dot: hits > 0 ? TargetCore : BestBrush);
    }

    private static void DrawChevron(DrawingContext context, Point tip, double ux, double uy, double size, IBrush fill)
    {
        double px = -uy, py = ux;
        var nose = tip + new Point(ux * size, uy * size);
        var left = tip + new Point(-ux * size * 0.7 + px * size * 0.55, -uy * size * 0.7 + py * size * 0.55);
        var right = tip + new Point(-ux * size * 0.7 - px * size * 0.55, -uy * size * 0.7 - py * size * 0.55);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(nose, true);
            g.LineTo(left);
            g.LineTo(tip - new Point(ux * size * 0.25, uy * size * 0.25));
            g.LineTo(right);
            g.EndFigure(true);
        }
        context.DrawGeometry(fill, null, geo);
    }

    private Rect ToScreen(Rect r) => new(ToScreen(r.X, r.Y), ToScreen(r.Right, r.Bottom));
}

public sealed class RocketPage : DemoPage<FlightPlan, FlightFrame>
{
    protected override string FitnessName => "score";
    protected override string FormatFitness(double value) => FormattableString.Invariant($"{value:0.000}");

    protected override bool HasHistory => false; // the pictures are animated

    private const int MaxShown = 100;

    private readonly RocketView _view = new();
    private readonly NumericUpDown _thrusts;

    private readonly Func<(float Power, float Wind)> _flight;

    public RocketPage() : base(new EngineDefaults(Population: 200, Tournament: 3, MutationRate: 0.05, GenerationsPerSecond: 10))
    {
        _thrusts = AddNumber("Thrust count", 10, 200, 40, 5);
        _view.Walls.Add(new Rect(0.0, 0.62, 0.62, 0.04));
        _view.Walls.Add(new Rect(0.38, 0.32, 0.62, 0.04));
        var power = AddNumber("Thrust power (%)", 25, 300, 100, 25);
        var wind = AddNumber("Side wind (%)", -100, 100, 0, 10);
        _flight = () => ((float)Read(power) / 100, (float)Read(wind) / 100);
        AddButton("Clear walls", () => { _view.Walls.Clear(); _view.InvalidateVisual(); RestartIfActive(); });
        _view.Edited += RestartIfActive;
        Build("Smart Rockets", Group("Flight arena", _view, headerRight: Ui.HintBadge("Click target · Drag wall · Right-click remove")),
            "Flight plan length sized at run time via Gene.Runtime. The score is below 1 for a hit, the sooner the lower, and above 1 for a miss. Click to move the target, drag to add a wall, right-click a wall to remove it.");
    }

    protected override IProblem<FlightPlan> CreateProblem()
    {
        _view.Reset();
        var (power, wind) = _flight();
        return new RocketProblem([.. _view.Walls], _view.Target, ReadInt(_thrusts), power, wind);
    }

    protected override void SeedWarm(GeneticAlgorithm<FlightPlan> ga, Solution<FlightPlan> previous, int count)
    {
        if (previous.Genome.Plan.Length == ga.Best.Plan.Length) ga.Inject(previous.Genome, count);
    }

    protected override FlightFrame Capture(GeneticAlgorithm<FlightPlan> ga)
    {
        var problem = (RocketProblem)ga.Problem;
        int shown = Math.Min(MaxShown, ga.PopulationSize);
        var paths = new Vector2[shown][];
        var hits = new bool[shown];
        var buffer = new Vector2[problem.Steps];
        for (int i = 0; i < shown; i++)
        {
            // The last individuals, not the first: those are the elite.
            var plan = i == 0 ? ga.Best.Plan : ga[ga.PopulationSize - i].Plan;
            var (steps, hit, _) = problem.Fly(plan, buffer);
            paths[i] = buffer[..steps];
            hits[i] = hit;
        }
        return new FlightFrame(ga.Generation, problem.Steps, paths, hits);
    }

    protected override void Show(FlightFrame frame) => _view.Show(frame);
}
