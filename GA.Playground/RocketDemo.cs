using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>The flight plan of a rocket: a list of thrusts, each held for a few time steps.</summary>
[Genome]
public readonly ref partial struct FlightPlan
{
    public const int Thrusts = 40;

    // Two-point crossover keeps stretches of a plan together and never splits a thrust vector.
    [Gene(Length = Thrusts), Domain(-1, 1), GaussianMutation(0.15), TwoPointCrossover]
    public partial Span<Vector2> Plan { get; }
}

/// <summary>Steer from the start to the target without hitting a wall. Everything lies in a square of 1 x 1.</summary>
[Problem]
public sealed partial class RocketProblem
{
    public const int StepsPerThrust = 5, Steps = FlightPlan.Thrusts * StepsPerThrust;
    public const float TargetRadius = 0.03f;
    public static readonly Vector2 Launch = new(0.5f, 0.95f);

    private const int Cells = 64;
    private const float Acceleration = 0.0006f;

    private readonly Rect[] _walls;
    private readonly Vector2 _target;
    private readonly Vector2[]? _start;
    private readonly float[] _distances = new float[Cells * Cells]; // way around the walls to the target

    public RocketProblem(Rect[] walls, Vector2 target, Vector2[]? start)
    {
        (_walls, _target, _start) = (walls, target, start);
        MeasureDistances();
    }

    [Initialize]
    public void PreviousBest(FlightPlan g, int index)
    {
        if (index < 10) _start?.CopyTo(g.Plan);
    }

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
            velocity += plan[step / StepsPerThrust] * Acceleration;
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
public sealed record FlightFrame(int Generation, Vector2[][] Paths, bool[] Hits, Vector2[] BestPlan);

/// <summary>Replays the flights of a generation in a loop, then goes on with the newest one.</summary>
public sealed class RocketView : UnitCanvas
{
    private static readonly IBrush WallBrush = new SolidColorBrush(Color.Parse("#7A8288"));
    private static readonly IBrush TargetBrush = new SolidColorBrush(Color.Parse("#3BB273"));
    private static readonly IBrush RocketBrush = new SolidColorBrush(Color.Parse("#2E86AB"), 0.6);
    private static readonly IBrush BestBrush = new SolidColorBrush(Color.Parse("#E4572E"));
    private static readonly IPen TrailPen = new Pen(new SolidColorBrush(Color.Parse("#2E86AB"), 0.15));
    private static readonly IPen BestPen = new Pen(BestBrush, 2);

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
        if (_step >= RocketProblem.Steps + 20) (_shown, _step) = (_newest, 0); // + a short rest at the end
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
        using var clip = context.PushClip(Square);
        context.DrawRectangle(new SolidColorBrush(Colors.Gray, 0.08), null, Square);
        foreach (var wall in Walls) context.FillRectangle(WallBrush, ToScreen(wall));
        if (_dragStart != null) context.FillRectangle(new SolidColorBrush(Colors.Gray, 0.4), ToScreen(_dragged));
        double radius = RocketProblem.TargetRadius * Square.Width;
        context.DrawEllipse(TargetBrush, null, ToScreen(Target.X, Target.Y), radius, radius);
        context.DrawEllipse(null, new Pen(WallBrush, 2), ToScreen(RocketProblem.Launch.X, RocketProblem.Launch.Y), 6, 6);
        if (_shown == null) return;

        for (int i = _shown.Paths.Length - 1; i >= 0; i--) // the best one last, on top
        {
            var path = _shown.Paths[i];
            int end = Math.Min(_step, path.Length - 1);
            var trail = new StreamGeometry();
            using (var line = trail.Open())
            {
                line.BeginFigure(ToScreen(RocketProblem.Launch.X, RocketProblem.Launch.Y), isFilled: false);
                for (int k = 0; k <= end; k += 2) line.LineTo(ToScreen(path[k].X, path[k].Y));
                line.LineTo(ToScreen(path[end].X, path[end].Y));
                line.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, i == 0 ? BestPen : TrailPen, trail);
            double size = i == 0 ? 5 : 3;
            context.DrawEllipse(i == 0 ? BestBrush : RocketBrush, null, ToScreen(path[end].X, path[end].Y), size, size);
        }
        var text = new FormattedText($"generation {_shown.Generation}, {_shown.Hits.Count(h => h)} of {_shown.Paths.Length} shown hit the target",
            System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 13, WallBrush);
        context.DrawText(text, ToScreen(0.01, 0.01));
    }

    private Rect ToScreen(Rect r) => new(ToScreen(r.X, r.Y), ToScreen(r.Right, r.Bottom));
}

public sealed class RocketPage : DemoPage<FlightPlan, FlightFrame>
{
    private const int MaxShown = 100;

    private readonly RocketView _view = new();
    private Vector2[]? _lastPlan;

    public RocketPage() : base(new EngineDefaults(Population: 200, Tournament: 3, MutationRate: 0.05, GenerationsPerSecond: 10))
    {
        _view.Walls.Add(new Rect(0.0, 0.62, 0.62, 0.04));
        _view.Walls.Add(new Rect(0.38, 0.32, 0.62, 0.04));
        AddButton("Clear walls", () => { _view.Walls.Clear(); _view.InvalidateVisual(); RestartIfActive(); });
        _view.Edited += RestartIfActive;
        Build(Group("Flights", _view), "Click to move the target, drag to build a wall, right-click a wall to remove it. Fitness below 1 means the target was hit; the smaller, the sooner.");
    }

    protected override IProblem<FlightPlan> CreateProblem(bool warm)
    {
        _view.Reset();
        return new RocketProblem([.. _view.Walls], _view.Target, warm ? _lastPlan : null);
    }

    protected override FlightFrame Capture(GeneticAlgorithm<FlightPlan> ga)
    {
        var problem = (RocketProblem)ga.Problem;
        int shown = Math.Min(MaxShown, ga.PopulationSize);
        var paths = new Vector2[shown][];
        var hits = new bool[shown];
        var buffer = new Vector2[RocketProblem.Steps];
        for (int i = 0; i < shown; i++)
        {
            // The last individuals, not the first: those are the elite.
            var plan = i == 0 ? ga.Best.Plan : ga[ga.PopulationSize - i].Plan;
            var (steps, hit, _) = problem.Fly(plan, buffer);
            paths[i] = buffer[..steps];
            hits[i] = hit;
        }
        return new FlightFrame(ga.Generation, paths, hits, ga.Best.Plan.ToArray());
    }

    protected override void Show(FlightFrame frame)
    {
        _lastPlan = frame.BestPlan;
        _view.Show(frame);
    }
}
