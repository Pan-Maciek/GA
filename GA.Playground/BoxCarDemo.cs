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
    [Gene, Domain(0, BoxCar.Corners - 1)] public partial ref int Corner { get; }
    [Gene, Domain(0.2, 0.8)] public partial ref float Radius { get; }
    [Gene] public partial Tyre Tyre { get; set; }
}

/// <summary>A body with eight corners around its centre, an engine and up to four wheels on the corners.</summary>
[Genome]
public readonly ref partial struct BoxCar
{
    public const int Corners = 8, WheelCount = 4;

    [Gene(Length = Corners), Domain(0.4, 1.8)] public partial Span<float> Radii { get; }
    [Gene] public partial CarEngine Engine { get; }
    [Gene(Length = WheelCount)] public partial GenomeSpan<CarWheel> Wheels { get; }
}

/// <summary>Drive as far as possible along a track that gets rougher, without exceeding the weight limit.</summary>
[Problem]
public sealed partial class BoxCarProblem(Ground track, float maxMass, Solution<BoxCar>? start)
{
    public const float FinishLine = 200;

    private const float Seconds = 60, AreaDensity = 8, WheelDensity = 14; // kg per m²
    private const int Center = BoxCar.Corners;

    [ThreadStatic] private static SoftBody? _body;

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { SkipUnchangedChildren = true }; // the simulation is slow

    public static SoftBody CreateBody() => new(BoxCar.Corners + 1, 4 * BoxCar.Corners);

    /// <summary>Flat at the start, then hills whose height grows, with small bumps on top.</summary>
    public static Ground CreateTrack(int seed)
    {
        var random = new Random(seed);
        var waves = new (double Length, double Height)[] { (31, 1.6), (17, 0.9), (9, 0.4), (3.7, 0.12) }
            .Select(w => (w.Length, w.Height, Phase: random.NextDouble() * 2 * Math.PI)).ToArray();
        const float spacing = 0.5f;
        var heights = new float[(int)((FinishLine + 60) / spacing)];
        for (int i = 0; i < heights.Length; i++)
        {
            double x = i * spacing, roughness = Math.Clamp((x - 12) / 70, 0, 2.6);
            heights[i] = (float)(roughness * waves.Sum(w => w.Height * Math.Sin(2 * Math.PI * x / w.Length + w.Phase)));
        }
        return new Ground(heights, spacing);
    }

    /// <summary>On a new track, some copies of the old best car take part.</summary>
    [Initialize]
    public void PreviousBest(BoxCar g, int index)
    {
        if (start is not null && index < 5) start.Genome.CopyTo(g);
    }

    /// <summary>Two wheels don't fit on one corner: the later one moves on to the next free corner.</summary>
    [Repair]
    public void SeparateWheels(BoxCar g)
    {
        int taken = 0;
        foreach (var wheel in g.Wheels)
        {
            if (!wheel.Mounted) continue;
            while ((taken >> wheel.Corner & 1) != 0) wheel.Corner = (wheel.Corner + 1) % BoxCar.Corners;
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
    public double Distance(BoxCar g)
    {
        var body = _body ??= CreateBody();
        Build(g, body);
        body.RunToEnd();
        return body.Distance + (body.Distance >= body.FinishLine ? Seconds - body.Time : 0);
    }

    private static float EngineMass(BoxCar g) => 5 + 0.05f * g.Engine.Torque;

    private static float BodyMass(BoxCar g)
    {
        float area = 0;
        var radii = g.Radii;
        for (int i = 0; i < radii.Length; i++)
            area += 0.5f * radii[i] * radii[(i + 1) % radii.Length] * MathF.Sin(2 * MathF.PI / BoxCar.Corners);
        return 10 + area * AreaDensity + EngineMass(g);
    }

    private static float WheelMass(CarWheel wheel) =>
        3 + MathF.PI * wheel.Radius * wheel.Radius * WheelDensity * (wheel.Tyre switch { Tyre.Slick => 0.7f, Tyre.Road => 1, _ => 1.6f });

    public void Build(BoxCar g, SoftBody body)
    {
        body.Clear();
        (body.Ground, body.Duration, body.StallTime, body.FinishLine) = (track, Seconds, 3, FinishLine);
        float engine = EngineMass(g), corner = (BodyMass(g) - engine) / BoxCar.Corners;
        for (int i = 0; i < BoxCar.Corners; i++)
        {
            var (sin, cos) = MathF.SinCos(2 * MathF.PI * i / BoxCar.Corners);
            body.Add(new BodyNode { Position = new Vector2(5, 0) + g.Radii[i] * new Vector2(cos, sin), Mass = corner, Friction = 0.3f });
        }
        body.Add(new BodyNode { Position = new Vector2(5, 0), Mass = engine, Friction = 0.3f });

        int mounted = 0;
        foreach (var wheel in g.Wheels)
            if (wheel.Mounted) mounted++;
        foreach (var wheel in g.Wheels)
        {
            if (!wheel.Mounted) continue;
            ref var node = ref body.Nodes[wheel.Corner];
            node.Mass += WheelMass(wheel);
            node.Radius = wheel.Radius;
            node.Friction = wheel.Tyre switch { Tyre.Slick => 0.5f, Tyre.Road => 0.9f, _ => 1.4f };
            (node.Torque, node.TopSpeed) = (g.Engine.Torque / mounted, g.Engine.TopSpeed);
        }

        const int n = BoxCar.Corners;
        for (int i = 0; i < n; i++)
        {
            body.Connect(i, (i + 1) % n, Stiffness, Damping);
            body.Connect(i, (i + 2) % n, Stiffness, Damping);
            body.Connect(i, Center, Stiffness, Damping);
            if (i < n / 2) body.Connect(i, i + n / 2, Stiffness, Damping);
        }
        body.Place();
    }

    private const float Stiffness = 5000, Damping = 15;
}

public sealed record CarFrame(ArenaFrame Arena, Solution<BoxCar> Best);

public sealed class BoxCarPage : DemoPage<BoxCar, CarFrame>
{
    private static readonly IBrush BodyBrush = new SolidColorBrush(Color.Parse("#257DE0"), 0.5);
    private static readonly IPen BodyPen = new Pen(new SolidColorBrush(Color.Parse("#2370CD")), 2, lineJoin: PenLineJoin.Round);
    private static readonly IBrush WheelBrush = new SolidColorBrush(Color.Parse("#4A5056"));
    private static readonly IPen SpokePen = new Pen(Brushes.White, 2);

    private readonly Arena _arena = new(Draw, 11);
    private readonly NumericUpDown _maxMass;
    private Ground _track = BoxCarProblem.CreateTrack(1);
    private Solution<BoxCar>? _best;

    public BoxCarPage() : base(new EngineDefaults(Population: 100, Tournament: 3, MutationRate: 0.06, GenerationsPerSecond: 10))
    {
        _maxMass = AddNumber("Weight limit (kg)", 40, 400, 100, 10);
        AddButton("New track", () =>
        {
            _track = BoxCarProblem.CreateTrack(Random.Shared.Next());
            RestartIfActive();
        });
        Build(Group("Race", _arena), "Fitness is the distance in metres, up to the green finish line at 200 m, plus a bonus for speed. A car that gets stuck for 3 s is out. A new track during a run starts with the best car so far.");
    }

    protected override IProblem<BoxCar> CreateProblem(bool warm)
    {
        _arena.Reset();
        return new BoxCarProblem(_track, (float)Read(_maxMass), warm ? _best : null);
    }

    protected override CarFrame Capture(GeneticAlgorithm<BoxCar> ga)
    {
        var problem = (BoxCarProblem)ga.Problem;
        return new CarFrame(Arena.Capture(ga, g =>
        {
            var body = BoxCarProblem.CreateBody();
            problem.Build(g, body);
            return body;
        }), ga.SnapshotBest());
    }

    protected override void Show(CarFrame frame)
    {
        _best = frame.Best;
        _arena.Show(frame.Arena);
    }

    private static void Draw(DrawingContext context, SoftBody body, Func<Vector2, Point> toScreen, double scale)
    {
        var outline = new StreamGeometry();
        using (var path = outline.Open())
        {
            path.BeginFigure(toScreen(body.Nodes[0].Position), isFilled: true);
            for (int i = 1; i < BoxCar.Corners; i++) path.LineTo(toScreen(body.Nodes[i].Position));
            path.EndFigure(isClosed: true);
        }
        context.DrawGeometry(BodyBrush, BodyPen, outline);
        foreach (ref readonly var node in body.Nodes)
        {
            if (node.Radius == 0) continue;
            var center = toScreen(node.Position);
            double radius = node.Radius * scale;
            // The more grip, the thicker the tyre.
            context.DrawEllipse(Brushes.Gray, new Pen(WheelBrush, 2 + 4 * node.Friction), center, radius - 1 - 2 * node.Friction, radius - 1 - 2 * node.Friction);
            context.DrawLine(SpokePen, center, center + new Point(Math.Cos(node.Angle) * radius * 0.7, Math.Sin(node.Angle) * radius * 0.7));
        }
    }
}
