using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>One mid-course thruster burn: <see cref="Time"/> in [-1, 1] maps to a flight step, (<see cref="DvX"/>, <see cref="DvY"/>) is the impulse.</summary>
public record struct Burn(float Time, float DvX, float DvY);

/// <summary>
/// Launch vector plus a runtime-sized list of mid-course burns.
/// Uses <c>[SbxCrossover]</c> and <c>[PolynomialMutation]</c> for smooth, bounded orbital parameter search.
/// </summary>
[Genome]
public readonly ref partial struct MissionPlan
{
    [Gene, Domain(0, 1), SbxCrossover, PolynomialMutation]
    public partial ref float LaunchAngle { get; }

    [Gene, Domain(0.16, 0.90), SbxCrossover, PolynomialMutation]
    public partial ref float LaunchSpeed { get; }

    [Gene(Length = Gene.Runtime), Domain(-1, 1), SbxCrossover, PolynomialMutation]
    public partial Span<Burn> Burns { get; }
}

public readonly record struct GravityBody(Vector2 Position, float Mass, float Radius, Color Color);

public readonly record struct MissionResult(
    [Fitness(Goal.Minimize)] double DeltaV,
    [Constraint] double Miss,
    [Constraint] double Crash);

/// <summary>Pre-configured astrodynamics missions inside the unit square.</summary>
public sealed record OrbitPreset(string Name, Vector2 Launch, Vector2 Target, GravityBody[] Bodies, Vector2[] Beacons)
{
    public static readonly OrbitPreset[] All =
    [
        new("Gravity Slingshot",
            Launch: new(0.12f, 0.80f),
            Target: new(0.87f, 0.20f),
            Bodies:
            [
                new(new(0.50f, 0.50f), Mass: 0.038f, Radius: 0.068f, Color.Parse("#F59E0B")),
                new(new(0.28f, 0.30f), Mass: 0.016f, Radius: 0.042f, Color.Parse("#8B5CF6")),
            ],
            Beacons: []),

        new("Binary Star Saddle",
            Launch: new(0.11f, 0.54f),
            Target: new(0.89f, 0.46f),
            Bodies:
            [
                new(new(0.44f, 0.34f), Mass: 0.030f, Radius: 0.056f, Color.Parse("#FB7185")),
                new(new(0.56f, 0.66f), Mass: 0.030f, Radius: 0.056f, Color.Parse("#38BDF8")),
            ],
            Beacons: []),

        new("Moon Gauntlet",
            Launch: new(0.11f, 0.84f),
            Target: new(0.88f, 0.16f),
            Bodies:
            [
                new(new(0.34f, 0.65f), Mass: 0.022f, Radius: 0.048f, Color.Parse("#A78BFA")),
                new(new(0.52f, 0.46f), Mass: 0.028f, Radius: 0.056f, Color.Parse("#F59E0B")),
                new(new(0.68f, 0.63f), Mass: 0.018f, Radius: 0.044f, Color.Parse("#34D399")),
            ],
            Beacons: []),

        new("Grand Tour (2 Flybys)",
            Launch: new(0.14f, 0.82f),
            Target: new(0.86f, 0.80f),
            Bodies:
            [
                new(new(0.50f, 0.56f), Mass: 0.042f, Radius: 0.064f, Color.Parse("#F59E0B")),
            ],
            Beacons: [new(0.25f, 0.24f), new(0.75f, 0.26f)]),
    ];

    public override string ToString() => Name;
}

/// <summary>Per-thread simulation buffers for burn scheduling and trajectory integration.</summary>
public sealed class OrbitWorkspace(int maxBurns)
{
    public readonly int[] BurnSteps = new int[maxBurns];
    public readonly Vector2[] BurnDv = new Vector2[maxBurns];
    public readonly float[] BeaconClosest = new float[8];
}

/// <summary>
/// Velocity-Verlet N-body orbital planner. Constraints drive the spacecraft to hit all flyby beacons and dock at the
/// target without crashing; once feasible, Deb's rules minimize total fuel (Δv) to discover natural gravity assists.
/// </summary>
[Problem]
public sealed partial class OrbitProblem(Vector2 launch, Vector2 target, GravityBody[] bodies, Vector2[] beacons, int burnCount, float burnStrength = 1)
{
    public const int MaxSteps = 420;
    public const float Dt = 0.008f;
    public const float TargetRadius = 0.032f;
    public const float BeaconRadius = 0.070f;
    public const float MaxBurnDv = 0.28f;
    private const float SofteningSq = 0.00025f;

    public Vector2 Launch => launch;
    public Vector2 Target => target;
    public GravityBody[] Bodies => bodies;
    public Vector2[] Beacons => beacons;
    public int BurnCount => burnCount;

    [Shape]
    public MissionPlan.Shape Shape() => new(burnsLength: Math.Max(1, burnCount));

    [Workspace]
    public OrbitWorkspace CreateWorkspace() => new(Math.Max(1, burnCount));

    [Evaluate]
    public MissionResult Evaluate(MissionPlan g, OrbitWorkspace ws)
    {
        var sim = Simulate(g, ws, [], []);
        double miss = sim.HitTarget ? 0 : Math.Max(0, sim.ClosestTarget - TargetRadius);
        for (int i = 0; i < beacons.Length; i++)
            miss += Math.Max(0, ws.BeaconClosest[i] - BeaconRadius);
        double crash = sim.Crashed ? 0.25 + (1.0 - (double)sim.Steps / MaxSteps) : 0;
        // Total delta-V plus a tiny flight-time tiebreaker so shorter fuel-equal transfers win
        double fuel = sim.TotalDv + 0.02 * ((double)sim.Steps / MaxSteps);
        return new(fuel, miss, crash);
    }

    public readonly record struct SimStats(int Steps, bool HitTarget, bool Crashed, float ClosestTarget, float TotalDv, int ActiveBurns);

    public SimStats Simulate(MissionPlan g, OrbitWorkspace ws, Span<Vector2> path, Span<BurnMarker> markers)
    {
        var burns = g.Burns;
        int nBurns = Math.Min(burnCount, burns.Length);
        float totalDv = g.LaunchSpeed;
        int activeBurns = 0;
        for (int i = 0; i < nBurns; i++)
        {
            var b = burns[i];
            int step = 16 + (int)Math.Clamp((b.Time + 1f) * 0.5f * (MaxSteps - 48), 0, MaxSteps - 48);
            var dv = new Vector2(b.DvX, b.DvY) * (MaxBurnDv * burnStrength);
            float mag = dv.Length();
            if (mag < 0.012f)
            {
                ws.BurnSteps[i] = -1; // deadzone so unneeded burns vanish cleanly
                ws.BurnDv[i] = Vector2.Zero;
            }
            else
            {
                ws.BurnSteps[i] = step;
                ws.BurnDv[i] = dv;
                totalDv += mag;
                activeBurns++;
            }
        }

        for (int i = 0; i < beacons.Length; i++)
            ws.BeaconClosest[i] = Vector2.Distance(launch, beacons[i]);

        float angle = g.LaunchAngle * MathF.Tau;
        var (sinA, cosA) = MathF.SinCos(angle);
        Vector2 pos = launch;
        Vector2 vel = new Vector2(cosA, sinA) * g.LaunchSpeed;
        Vector2 acc = Acceleration(pos);

        float closestTarget = Vector2.Distance(pos, target);
        int markerIndex = 0;
        if (!path.IsEmpty) path[0] = pos;

        for (int step = 1; step < MaxSteps; step++)
        {
            // Velocity Verlet integration
            pos += vel * Dt + acc * (0.5f * Dt * Dt);
            Vector2 nextAcc = Acceleration(pos);
            vel += (acc + nextAcc) * (0.5f * Dt);
            acc = nextAcc;

            // Apply scheduled mid-course burns
            for (int b = 0; b < nBurns; b++)
            {
                if (ws.BurnSteps[b] == step)
                {
                    vel += ws.BurnDv[b];
                    if (markerIndex < markers.Length)
                        markers[markerIndex++] = new BurnMarker(step, pos, ws.BurnDv[b]);
                }
            }

            if (!path.IsEmpty) path[step] = pos;

            // Update beacon flyby distances
            for (int i = 0; i < beacons.Length; i++)
            {
                float bd = Vector2.Distance(pos, beacons[i]);
                if (bd < ws.BeaconClosest[i]) ws.BeaconClosest[i] = bd;
            }

            float td = Vector2.Distance(pos, target);
            if (td < closestTarget) closestTarget = td;
            if (td <= TargetRadius)
                return new(step + 1, HitTarget: true, Crashed: false, ClosestTarget: 0, TotalDv: totalDv, ActiveBurns: activeBurns);

            // Check collisions with planets or deep-space boundary
            if (pos.X < -0.18f || pos.X > 1.18f || pos.Y < -0.18f || pos.Y > 1.18f)
                return new(step + 1, HitTarget: false, Crashed: true, ClosestTarget: closestTarget, TotalDv: totalDv, ActiveBurns: activeBurns);

            foreach (var body in bodies)
            {
                if (Vector2.DistanceSquared(pos, body.Position) <= body.Radius * body.Radius)
                    return new(step + 1, HitTarget: false, Crashed: true, ClosestTarget: closestTarget, TotalDv: totalDv, ActiveBurns: activeBurns);
            }
        }

        return new(MaxSteps, HitTarget: false, Crashed: false, ClosestTarget: closestTarget, TotalDv: totalDv, ActiveBurns: activeBurns);
    }

    private Vector2 Acceleration(Vector2 p)
    {
        Vector2 acc = Vector2.Zero;
        foreach (var body in bodies)
        {
            Vector2 d = body.Position - p;
            float r2 = d.LengthSquared() + SofteningSq;
            float invR = 1f / MathF.Sqrt(r2);
            acc += d * (body.Mass * invR * invR * invR);
        }
        return acc;
    }
}

public readonly record struct BurnMarker(int Step, Vector2 Position, Vector2 DeltaV);

public sealed record OrbitFrame(
    int Generation, double DeltaV, double Violation, bool Feasible, int ActiveBurns,
    Vector2[] BestPath, BurnMarker[] Burns, Vector2[][] SamplePaths);

/// <summary>
/// Interactive deep-space astrodynamics canvas: drag planets, launch, target, or beacons live; right-click to add/remove
/// gravity bodies; watches the animated spacecraft ride the evolved gravity-assist trajectory.
/// </summary>
public sealed class OrbitView : UnitCanvas
{
    private static readonly Color BestTrailDark = Color.Parse("#38BDF8");
    private static readonly Color BestTrailLight = Color.Parse("#2563EB");
    private static readonly Color BurnColor = Color.Parse("#F97316");
    private static readonly Color TargetColor = Color.Parse("#10B981");
    private static readonly Color BeaconColor = Color.Parse("#FBBF24");

    private static readonly (float X, float Y, float R, float Alpha)[] Stars = CreateStars();

    private readonly DispatcherTimer _timer;
    private OrbitFrame? _frame;
    private double _probeStep;
    private long _lastTick = Stopwatch.GetTimestamp();

    // Drag state: -1 none, -2 launch, -3 target, >= 100 beacon index (100+i), >= 0 body index
    private int _dragged = -1;

    public Vector2 Launch { get; set; }
    public Vector2 Target { get; set; }
    public List<GravityBody> Bodies { get; } = [];
    public List<Vector2> Beacons { get; } = [];

    public event Action? Edited;

    public OrbitView()
    {
        Load(OrbitPreset.All[0]);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) => Advance());
        _timer.Stop();
    }

    public void Load(OrbitPreset preset)
    {
        Launch = preset.Launch;
        Target = preset.Target;
        Bodies.Clear();
        Bodies.AddRange(preset.Bodies);
        Beacons.Clear();
        Beacons.AddRange(preset.Beacons);
        _frame = null;
        _probeStep = 0;
        InvalidateVisual();
    }

    public OrbitFrame? Frame
    {
        get => _frame;
        set
        {
            _frame = value;
            if (value == null) _probeStep = 0;
            InvalidateVisual();
        }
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

    private void Advance()
    {
        double dt = Math.Min(0.1, Stopwatch.GetElapsedTime(_lastTick).TotalSeconds);
        _lastTick = Stopwatch.GetTimestamp();
        if (_frame == null || _frame.BestPath.Length < 2) return;
        _probeStep += dt * 78.0; // ~3-4 second graceful transit
        if (_probeStep >= _frame.BestPath.Length + 24) _probeStep = 0;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var p = ToUnit(e.GetPosition(this));
        var v = new Vector2((float)p.X, (float)p.Y);
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            // Right-click a body to remove it, or empty space to drop a new planet
            for (int i = 0; i < Bodies.Count; i++)
            {
                if (Vector2.Distance(v, Bodies[i].Position) <= Bodies[i].Radius + 0.025f)
                {
                    Bodies.RemoveAt(i);
                    Edited?.Invoke();
                    InvalidateVisual();
                    return;
                }
            }
            if (Bodies.Count < 8 && v.X is > 0.08f and < 0.92f && v.Y is > 0.08f and < 0.92f)
            {
                Color[] palette = [Color.Parse("#F59E0B"), Color.Parse("#8B5CF6"), Color.Parse("#FB7185"), Color.Parse("#34D399")];
                Bodies.Add(new GravityBody(v, Mass: 0.026f, Radius: 0.050f, palette[Bodies.Count % palette.Length]));
                Edited?.Invoke();
                InvalidateVisual();
            }
            return;
        }

        if (Vector2.Distance(v, Launch) <= 0.045f) { _dragged = -2; return; }
        if (Vector2.Distance(v, Target) <= 0.045f) { _dragged = -3; return; }
        for (int i = 0; i < Beacons.Count; i++)
            if (Vector2.Distance(v, Beacons[i]) <= 0.06f) { _dragged = 100 + i; return; }
        for (int i = 0; i < Bodies.Count; i++)
            if (Vector2.Distance(v, Bodies[i].Position) <= Bodies[i].Radius + 0.025f) { _dragged = i; return; }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_dragged == -1) return;
        var p = ToUnit(e.GetPosition(this));
        var v = new Vector2((float)Math.Clamp(p.X, 0.05, 0.95), (float)Math.Clamp(p.Y, 0.05, 0.95));
        if (_dragged == -2) Launch = v;
        else if (_dragged == -3) Target = v;
        else if (_dragged >= 100) Beacons[_dragged - 100] = v;
        else if (_dragged < Bodies.Count) Bodies[_dragged] = Bodies[_dragged] with { Position = v };
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_dragged == -1) return;
        _dragged = -1;
        Edited?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var sq = Square;
        bool dark = Ui.IsDark(this);

        using (context.PushClip(new RoundedRect(sq, 6)))
        {
            // Deep-space or light astronomical chart backdrop
            var bg = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = dark
                    ? [new GradientStop(Color.Parse("#080D1A"), 0), new GradientStop(Color.Parse("#10182B"), 1)]
                    : [new GradientStop(Color.Parse("#EEF3FB"), 0), new GradientStop(Color.Parse("#E4ECF8"), 1)],
            };
            context.FillRectangle(bg, sq);

            // Starfield (dark) or subtle celestial coordinate grid (light)
            if (dark)
            {
                foreach (var s in Stars)
                    context.DrawEllipse(new SolidColorBrush(Colors.White, s.Alpha), null, ToScreen(s.X, s.Y), s.R, s.R);
            }
            else
            {
                var gridPen = new Pen(new SolidColorBrush(Color.Parse("#94A3B8"), 0.18), 1);
                for (int i = 1; i < 6; i++)
                {
                    double f = i / 6.0;
                    context.DrawLine(gridPen, ToScreen(f, 0), ToScreen(f, 1));
                    context.DrawLine(gridPen, ToScreen(0, f), ToScreen(1, f));
                }
            }

            // Gravity bodies + concentric gravity-well field contours
            foreach (var body in Bodies)
            {
                var center = ToScreen(body.Position.X, body.Position.Y);
                double rPx = body.Radius * sq.Width;

                // Gravity well rings (scaled with mass)
                double wellScale = Math.Sqrt(body.Mass / 0.025);
                foreach (double mult in new[] { 1.7, 2.7, 3.8 })
                {
                    double gr = rPx * mult * wellScale;
                    var ringPen = new Pen(new SolidColorBrush(body.Color, dark ? 0.17 / (mult * 0.5) : 0.24 / (mult * 0.5)), 1, new DashStyle([4, 4], 0));
                    context.DrawEllipse(null, ringPen, center, gr, gr);
                }

                // Soft atmospheric halo + planet sphere
                context.DrawEllipse(new SolidColorBrush(body.Color, dark ? 0.22 : 0.16), null, center, rPx * 1.28, rPx * 1.28);
                var sphere = new RadialGradientBrush
                {
                    GradientOrigin = new RelativePoint(0.35, 0.35, RelativeUnit.Relative),
                    Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                    RadiusX = new RelativeScalar(0.55, RelativeUnit.Relative),
                    RadiusY = new RelativeScalar(0.55, RelativeUnit.Relative),
                    GradientStops =
                    [
                        new GradientStop(Color.FromArgb(255, (byte)Math.Min(255, body.Color.R + 55), (byte)Math.Min(255, body.Color.G + 55), (byte)Math.Min(255, body.Color.B + 55)), 0),
                        new GradientStop(body.Color, 0.65),
                        new GradientStop(Color.FromArgb(255, (byte)(body.Color.R * 0.45), (byte)(body.Color.G * 0.45), (byte)(body.Color.B * 0.45)), 1),
                    ],
                };
                context.DrawEllipse(sphere, new Pen(new SolidColorBrush(body.Color, 0.8), 1.2), center, rPx, rPx);
            }

            // Flyby beacons (for Grand Tour)
            for (int i = 0; i < Beacons.Count; i++)
            {
                var pt = ToScreen(Beacons[i].X, Beacons[i].Y);
                double br = OrbitProblem.BeaconRadius * sq.Width;
                context.DrawEllipse(new SolidColorBrush(BeaconColor, dark ? 0.10 : 0.12),
                    new Pen(new SolidColorBrush(BeaconColor, 0.8), 1.6, new DashStyle([5, 3], 0)), pt, br, br);
                context.DrawEllipse(new SolidColorBrush(BeaconColor), null, pt, 3.5, 3.5);
                var tag = new FormattedText($"B{i + 1}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.SemiBold), 10.5,
                    new SolidColorBrush(dark ? BeaconColor : Color.Parse("#B45309")));
                context.DrawText(tag, new Point(pt.X - tag.Width / 2, pt.Y - br - tag.Height - 2));
            }

            // Population sample trajectories (translucent Monte Carlo swarm)
            if (_frame != null)
            {
                var samplePen = new Pen(new SolidColorBrush(dark ? Color.Parse("#94A3B8") : Color.Parse("#475569"), dark ? 0.16 : 0.15), 1.1);
                foreach (var path in _frame.SamplePaths)
                    DrawPolyline(context, path, samplePen);

                // Best trajectory with soft glow
                var bestColor = _frame.Feasible ? (dark ? BestTrailDark : BestTrailLight) : Color.Parse("#F59E0B");
                DrawPolyline(context, _frame.BestPath, new Pen(new SolidColorBrush(bestColor, dark ? 0.24 : 0.18), 6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round));
                DrawPolyline(context, _frame.BestPath, new Pen(new SolidColorBrush(bestColor), 2.3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round));

                // Burn impulse markers + thrust direction ticks
                foreach (var burn in _frame.Burns)
                {
                    var bp = ToScreen(burn.Position.X, burn.Position.Y);
                    var tip = ToScreen(burn.Position.X + burn.DeltaV.X * 0.22, burn.Position.Y + burn.DeltaV.Y * 0.22);
                    context.DrawLine(new Pen(new SolidColorBrush(BurnColor), 2, lineCap: PenLineCap.Round), bp, tip);
                    context.DrawEllipse(new SolidColorBrush(BurnColor, 0.28), null, bp, 7, 7);
                    context.DrawEllipse(new SolidColorBrush(BurnColor), new Pen(Brushes.White, 1.2), bp, 3.5, 3.5);
                }

                // Animated spacecraft riding along the best trajectory
                if (_frame.BestPath.Length >= 2)
                {
                    int idx = Math.Clamp((int)_probeStep, 0, _frame.BestPath.Length - 1);
                    var craft = ToScreen(_frame.BestPath[idx].X, _frame.BestPath[idx].Y);
                    // Highlight thruster flare near a burn step
                    bool firing = _frame.Burns.Any(b => Math.Abs(b.Step - idx) <= 4);
                    if (firing)
                        context.DrawEllipse(new SolidColorBrush(BurnColor, 0.45), null, craft, 11, 11);
                    context.DrawEllipse(new SolidColorBrush(bestColor, 0.32), null, craft, 8, 8);
                    context.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(bestColor), 1.8), craft, 4, 4);
                }
            }

            // Launch pad and Target station
            var launchPt = ToScreen(Launch.X, Launch.Y);
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#38BDF8"), 0.22), null, launchPt, 11, 11);
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#0EA5E9")), new Pen(Brushes.White, 1.8), launchPt, 5.5, 5.5);

            var targetPt = ToScreen(Target.X, Target.Y);
            double tr = OrbitProblem.TargetRadius * sq.Width;
            context.DrawEllipse(new SolidColorBrush(TargetColor, dark ? 0.16 : 0.14), new Pen(new SolidColorBrush(TargetColor), 2), targetPt, tr, tr);
            context.DrawEllipse(new SolidColorBrush(TargetColor), new Pen(Brushes.White, 1.4), targetPt, 4.5, 4.5);

            if (_frame != null)
            {
                string status = _frame.Feasible
                    ? FormattableString.Invariant($"Gen {_frame.Generation}  ·  Δv {_frame.DeltaV:0.000}  ·  {_frame.ActiveBurns} burns  ·  Docked")
                    : FormattableString.Invariant($"Gen {_frame.Generation}  ·  Miss {_frame.Violation:0.000}  ·  Seeking transfer...");
                var dot = new SolidColorBrush(_frame.Feasible ? TargetColor : Color.Parse("#F59E0B"));
                Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), status, dot: dot);
            }
            else
            {
                Ui.DrawEmptyState(context, this, sq, "Orbital workbench ready", "Press Start, drag planets/target, or right-click to add/remove worlds", forceDark: dark);
            }
        }
        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }

    private void DrawPolyline(DrawingContext context, Vector2[] pts, IPen pen)
    {
        if (pts.Length < 2) return;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(ToScreen(pts[0].X, pts[0].Y), false);
            for (int i = 1; i < pts.Length; i++) g.LineTo(ToScreen(pts[i].X, pts[i].Y));
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geo);
    }

    private static (float X, float Y, float R, float Alpha)[] CreateStars()
    {
        var rng = new Random(42);
        var stars = new (float, float, float, float)[95];
        for (int i = 0; i < stars.Length; i++)
            stars[i] = ((float)rng.NextDouble(), (float)rng.NextDouble(), 0.6f + (float)rng.NextDouble() * 1.1f, 0.18f + (float)rng.NextDouble() * 0.48f);
        return stars;
    }
}

public sealed class OrbitPage : DemoPage<MissionPlan, OrbitFrame>
{
    protected override string FitnessName => "fuel (Δv)";

    private readonly OrbitView _view = new();
    private readonly ComboBox _preset;
    private readonly NumericUpDown _burns;

    private readonly NumericUpDown _burnStrength, _gravity;

    public OrbitPage() : base(new EngineDefaults(Population: 220, Tournament: 4, MutationRate: 0.14, GenerationsPerSecond: 60))
    {
        _preset = new ComboBox { ItemsSource = OrbitPreset.All, SelectedIndex = 0 };
        AddParameter("Mission preset", _preset);
        _burns = AddNumber("Max burns", 1, 6, 3, 1);
        _burnStrength = AddNumber("Burn strength (%)", 0, 300, 100, 25);
        _gravity = AddNumber("Gravity (%)", 0, 300, 100, 25);

        _preset.SelectionChanged += (_, _) =>
        {
            if (_preset.SelectedItem is OrbitPreset preset)
            {
                _view.Load(preset);
                RestartIfActive();
            }
        };
        _view.Edited += RestartIfActive;

        Build("Orbital Slingshot", Group("Gravity-assist trajectory", _view, headerRight: Ui.HintBadge("Drag worlds · Right-click add/remove")),
            "SBX crossover, polynomial mutation, and stagnation-boosted mutation rate. Deb constraints first lock onto the target and beacons, then minimize fuel (Δv) to discover gravity slingshots.");
    }

    protected override bool HasConstraints => true;

    protected override GaOptions Configure(GaOptions options)
    {
        float normal = (options.MutationRate ?? Rate.Fixed(0.14f)).Get(default);
        return options with { MutationRate = Rate.Stagnation(normal, Math.Min(0.55f, normal * 3f), after: 35) };
    }

    protected override IProblem<MissionPlan> CreateProblem() =>
        new OrbitProblem(_view.Launch, _view.Target, [.. _view.Bodies.Select(b => b with { Mass = b.Mass * (float)Read(_gravity) / 100 })], [.. _view.Beacons], ReadInt(_burns),
            (float)Read(_burnStrength) / 100);

    protected override void SeedWarm(GeneticAlgorithm<MissionPlan> ga, Solution<MissionPlan> previous, int count)
    {
        if (previous.Genome.Burns.Length == ga.Best.Burns.Length) ga.Inject(previous.Genome, count);
    }

    protected override OrbitFrame Capture(GeneticAlgorithm<MissionPlan> ga)
    {
        var problem = (OrbitProblem)ga.Problem;
        var ws = problem.CreateWorkspace();
        var pathBuf = new Vector2[OrbitProblem.MaxSteps];
        var markerBuf = new BurnMarker[problem.BurnCount];

        var bestStats = problem.Simulate(ga.Best, ws, pathBuf, markerBuf);
        var bestPath = pathBuf[..bestStats.Steps].ToArray();
        var burns = markerBuf.Where(m => m.Step > 0).ToArray();

        // Capture a small spread of population trajectories for the Monte Carlo cloud
        int sampleCount = Math.Min(26, ga.PopulationSize);
        var samples = new Vector2[sampleCount][];
        int stride = Math.Max(1, ga.PopulationSize / sampleCount);
        for (int i = 0; i < sampleCount; i++)
        {
            int idx = (i * stride) % ga.PopulationSize;
            var stats = problem.Simulate(ga[idx], ws, pathBuf, []);
            samples[i] = pathBuf[..stats.Steps].ToArray();
        }

        return new OrbitFrame(ga.Generation, ga.BestFitness, ga.BestViolation, ga.BestIsFeasible,
            bestStats.ActiveBurns, bestPath, burns, samples);
    }

    protected override void Show(OrbitFrame frame) => _view.Frame = frame;
}
