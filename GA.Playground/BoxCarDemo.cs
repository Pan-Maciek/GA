using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace GA.Playground;

public enum Tyre { Slick, Road, OffRoad }

[Genome]
public readonly ref partial struct CarEngine
{
    [Gene, Domain(20, 200)] public partial ref float Torque { get; } // Nm, shared by all wheels
    [Gene, Domain(5, 20)] public partial ref float TopSpeed { get; } // of the wheels, in radians per second
}

[Genome]
public readonly ref partial struct CarWheel
{
    [Gene] public partial bool Mounted { get; set; }
    [Gene, Domain(0, BoxCar.MaxCorners - 1)] public partial ref int Corner { get; }
    [Gene, Domain(0.2, 0.8)] public partial ref float Radius { get; }
    [Gene] public partial Tyre Tyre { get; set; }
}

/// <summary>A runtime-sized chassis around its centre, an engine and up to four wheels on the corners.</summary>
[Genome]
public readonly ref partial struct BoxCar
{
    public const int MaxCorners = 24, WheelCount = 4;

    [Gene(Length = Gene.Runtime), Domain(0.4, 1.8)] public partial Span<float> Radii { get; }
    [Gene] public partial CarEngine Engine { get; }
    [Gene(Length = WheelCount)] public partial GenomeSpan<CarWheel> Wheels { get; }
}

/// <summary>Drive as far as possible along a track that gets rougher, without exceeding the weight limit.</summary>
[Problem]
public sealed partial class BoxCarProblem(Ground track, float maxMass, int corners, float finishLine, float seconds = 60)
{
    private const float AreaDensity = 8, WheelDensity = 14; // kg per m²
    private int Center => corners;

    [Shape]
    public BoxCar.Shape Shape() => new(radiiLength: corners);

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { SkipUnchangedChildren = true }; // the simulation is slow

    [Workspace]
    public SoftBody CreateBody() => new(corners + 1, 4 * corners);

    /// <summary>Flat at the start, then hills whose height grows, with small bumps on top.</summary>
    public static Ground CreateTrack(int seed, float finishLine, double hills = 1)
    {
        var random = new Random(seed);
        var waves = new (double Length, double Height)[] { (31, 1.6), (17, 0.9), (9, 0.4), (3.7, 0.12) }
            .Select(w => (w.Length, w.Height, Phase: random.NextDouble() * 2 * Math.PI)).ToArray();
        const float spacing = 0.5f;
        var heights = new float[(int)((finishLine + 60) / spacing)];
        for (int i = 0; i < heights.Length; i++)
        {
            double x = i * spacing, roughness = Math.Clamp((x - 12) / 70, 0, 2.6);
            heights[i] = (float)(hills * roughness * waves.Sum(w => w.Height * Math.Sin(2 * Math.PI * x / w.Length + w.Phase)));
        }
        return new Ground(heights, spacing);
    }

    /// <summary>Two wheels don't fit on one corner: the later one moves on to the next free corner.</summary>
    [Repair]
    public void SeparateWheels(BoxCar g)
    {
        int taken = 0;
        foreach (var wheel in g.Wheels)
        {
            if (!wheel.Mounted) continue;
            wheel.Corner %= corners;
            while ((taken >> wheel.Corner & 1) != 0) wheel.Corner = (wheel.Corner + 1) % corners;
            taken |= 1 << wheel.Corner;
        }
    }

    /// <summary>By which fraction the car is too heavy.</summary>
    [Constraint]
    public double Weight(BoxCar g)
    {
        float mass = BodyMass(g);
        foreach (var wheel in g.Wheels)
            if (wheel.Mounted) mass += WheelMass(wheel);
        return (mass - maxMass) / maxMass;
    }

    /// <summary>The distance in metres; cars that reach the finish line also get a metre for every second they have left.</summary>
    [Fitness]
    public double Distance(BoxCar g, SoftBody body)
    {
        Build(g, body);
        body.RunToEnd();
        return body.Distance + (body.Distance >= body.FinishLine ? seconds - body.Time : 0);
    }

    private static float EngineMass(BoxCar g) => 5 + 0.05f * g.Engine.Torque;

    private static float BodyMass(BoxCar g)
    {
        float area = 0;
        var radii = g.Radii;
        for (int i = 0; i < radii.Length; i++)
            area += 0.5f * radii[i] * radii[(i + 1) % radii.Length] * MathF.Sin(2 * MathF.PI / radii.Length);
        return 10 + area * AreaDensity + EngineMass(g);
    }

    private static float WheelMass(CarWheel wheel) =>
        3 + MathF.PI * wheel.Radius * wheel.Radius * WheelDensity * (wheel.Tyre switch { Tyre.Slick => 0.7f, Tyre.Road => 1, _ => 1.6f });

    public void Build(BoxCar g, SoftBody body)
    {
        body.Clear();
        (body.Ground, body.Duration, body.StallTime, body.FinishLine) = (track, seconds, 3, finishLine);
        int n = corners;
        float engine = EngineMass(g), corner = (BodyMass(g) - engine) / n;
        for (int i = 0; i < n; i++)
        {
            var (sin, cos) = MathF.SinCos(2 * MathF.PI * i / n);
            body.Add(new BodyNode { Position = new Vector2(5, 0) + g.Radii[i] * new Vector2(cos, sin), Mass = corner, Friction = 0.3f });
        }
        body.Add(new BodyNode { Position = new Vector2(5, 0), Mass = engine, Friction = 0.3f });

        int mounted = 0;
        foreach (var wheel in g.Wheels)
            if (wheel.Mounted) mounted++;
        foreach (var wheel in g.Wheels)
        {
            if (!wheel.Mounted) continue;
            ref var node = ref body.Nodes[wheel.Corner % n];
            node.Mass += WheelMass(wheel);
            node.Radius = wheel.Radius;
            node.Friction = wheel.Tyre switch { Tyre.Slick => 0.5f, Tyre.Road => 0.9f, _ => 1.4f };
            (node.Torque, node.TopSpeed) = (g.Engine.Torque / mounted, g.Engine.TopSpeed);
        }

        for (int i = 0; i < n; i++)
        {
            body.Connect(i, (i + 1) % n, Stiffness, Damping);
            if (n > 4) body.Connect(i, (i + 2) % n, Stiffness, Damping);
            body.Connect(i, Center, Stiffness, Damping);
            if (i < n / 2) body.Connect(i, i + n / 2, Stiffness, Damping);
        }
        body.Place();
    }

    private const float Stiffness = 5000, Damping = 15;
}

public sealed class BoxCarPage : DemoPage<BoxCar, ArenaFrame<SoftBody>>
{
    protected override string FitnessName => "score";
    protected override string FormatFitness(double value) => FormattableString.Invariant($"{value:0.0}");

    protected override bool HasHistory => false; // the pictures are animated

    private static readonly IBrush BodyBrush = new SolidColorBrush(Color.Parse("#3B82F6"), 0.32);
    private static readonly IPen BodyPen = new Pen(new SolidColorBrush(Color.Parse("#2563EB")), 2.2, lineJoin: PenLineJoin.Round);
    private static readonly IPen RivalPen = new Pen(new SolidColorBrush(Color.Parse("#7C93B8")), 2.2, lineJoin: PenLineJoin.Round);
    private static readonly IPen StrutPen = new Pen(new SolidColorBrush(Color.Parse("#60A5FA"), 0.45), 1.2);
    private static readonly IBrush TyreBrush = new SolidColorBrush(Color.Parse("#334155"));
    private static readonly IBrush RimBrush = new SolidColorBrush(Color.Parse("#CBD5E1"));
    private static readonly IBrush HubBrush = new SolidColorBrush(Color.Parse("#475569"));
    private static readonly IPen SpokePen = new Pen(new SolidColorBrush(Color.Parse("#475569")), 1.8, lineCap: PenLineCap.Round);

    private readonly Arena<SoftBody> _arena = new(Draw, 11, DrawRival);
    private readonly NumericUpDown _corners, _maxMass, _trackLength;
    private int _trackSeed = 1;

    protected override bool HasConstraints => true;

    private readonly Func<(double Hills, float Seconds)> _track;

    public BoxCarPage() : base(new EngineDefaults(Population: 100, Tournament: 3, MutationRate: 0.06, GenerationsPerSecond: 10))
    {
        _corners = AddNumber("Chassis corners", 4, BoxCar.MaxCorners, 8, 1);
        _maxMass = AddNumber("Weight limit (kg)", 40, 400, 100, 10);
        _trackLength = AddNumber("Track length (m)", 50, 500, 200, 50);
        var hills = AddNumber("Hill height (%)", 0, 200, 100, 10);
        var seconds = AddNumber("Drive time (s)", 10, 120, 60, 5);
        _track = () => (Read(hills) / 100, (float)Read(seconds));
        AddButton("New track", () =>
        {
            _trackSeed = Random.Shared.Next();
            RestartIfActive();
        });
        Build("Box Cars", Group("Race track", Ui.Well(_arena)),
            "Nested genomes with a runtime-sized chassis (4–24 corners). The score is the distance in metres, plus a point per second left at the finish line; cars stuck for 3 s drop out.");
    }

    protected override IProblem<BoxCar> CreateProblem()
    {
        _arena.Reset();
        float finish = (float)Read(_trackLength);
        var (hills, seconds) = _track();
        return new BoxCarProblem(BoxCarProblem.CreateTrack(_trackSeed, finish, hills), (float)Read(_maxMass), ReadInt(_corners), finish, seconds);
    }

    protected override void SeedWarm(GeneticAlgorithm<BoxCar> ga, Solution<BoxCar> previous, int count)
    {
        if (previous.Genome.Radii.Length == ga.Best.Radii.Length) ga.Inject(previous.Genome, count);
    }

    protected override ArenaFrame<SoftBody> Capture(GeneticAlgorithm<BoxCar> ga)
    {
        var problem = (BoxCarProblem)ga.Problem;
        return Arena.Capture(ga, g =>
        {
            var body = problem.CreateBody();
            problem.Build(g, body);
            return body;
        });
    }

    protected override void Show(ArenaFrame<SoftBody> frame) => _arena.Show(frame);

    private static StreamGeometry Outline(SoftBody body, Func<Vector2, Point> toScreen)
    {
        var outline = new StreamGeometry();
        using var path = outline.Open();
        path.BeginFigure(toScreen(body.Nodes[0].Position), isFilled: true);
        for (int i = 1; i < body.Nodes.Length - 1; i++) path.LineTo(toScreen(body.Nodes[i].Position));
        path.EndFigure(isClosed: true);
        return outline;
    }

    /// <summary>A plain silhouette with hollow wheels, so that ten overlapping cars stay readable.</summary>
    private static void DrawRival(DrawingContext context, SoftBody body, Func<Vector2, Point> toScreen, double scale)
    {
        context.DrawGeometry(BodyBrush, RivalPen, Outline(body, toScreen));
        foreach (ref readonly var node in body.Nodes)
            if (node.Radius > 0) context.DrawEllipse(null, RivalPen, toScreen(node.Position), node.Radius * scale, node.Radius * scale);
    }

    private static void Draw(DrawingContext context, SoftBody body, Func<Vector2, Point> toScreen, double scale)
    {
        int corners = body.Nodes.Length - 1;
        context.DrawGeometry(BodyBrush, BodyPen, Outline(body, toScreen));

        // Internal structural struts from engine center to chassis corners
        var chassisCenter = toScreen(body.Nodes[corners].Position);
        for (int i = 0; i < corners; i++)
            context.DrawLine(StrutPen, chassisCenter, toScreen(body.Nodes[i].Position));
        context.DrawEllipse(BodyPen.Brush, null, chassisCenter, 3.5, 3.5);

        foreach (ref readonly var node in body.Nodes)
        {
            if (node.Radius == 0) continue;
            var center = toScreen(node.Position);
            double radius = node.Radius * scale;
            // The more grip, the thicker the tyre wall.
            double tyre = Math.Min(radius * 0.55, 2 + 4 * node.Friction);
            double rimR = Math.Max(2, radius - tyre / 2);
            context.DrawEllipse(RimBrush, new Pen(TyreBrush, tyre), center, rimR, rimR);
            double spokeLen = Math.Max(1, (radius - tyre) * 0.9);
            for (int s = 0; s < 3; s++)
            {
                double a = node.Angle + s * (2 * Math.PI / 3);
                context.DrawLine(SpokePen, center, center + new Point(Math.Cos(a) * spokeLen, Math.Sin(a) * spokeLen));
            }
            context.DrawEllipse(HubBrush, null, center, Math.Max(2, radius * 0.16), Math.Max(2, radius * 0.16));
        }
    }
}
