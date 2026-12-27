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
    [Gene, Domain(0.25, 0.8)] public partial ref float Leg { get; } // from the corner to the hub
    [Gene, Domain(0.2, 0.8)] public partial ref float Radius { get; }
    [Gene] public partial Tyre Tyre { get; set; }
    [Gene, Domain(800, 8000)] public partial ref float Stiffness { get; } // of the spring in the leg, in N/m per kg
    [Gene, Domain(5, 60)] public partial ref float Damping { get; }
}

/// <summary>A chassis with a runtime-sized outline, an engine and up to four wheels on sprung legs at the corners.</summary>
[Genome]
public readonly ref partial struct BoxCar
{
    public const int MaxCorners = 24, WheelCount = 4;

    [Gene(Length = Gene.Runtime), Domain(0.3, 1.8)] public partial Span<float> Radii { get; } // corners from the centre
    [Gene(Length = Gene.Runtime), Domain(-0.45, 0.45)] public partial Span<float> Shifts { get; } // corners along the outline, as a part of the step between them
    [Gene] public partial CarEngine Engine { get; }
    [Gene(Length = WheelCount)] public partial GenomeSpan<CarWheel> Wheels { get; }
}

public enum TrackStyle { Obstacles, Hills }

/// <summary>Drive as far as possible along a track that gets rougher, with a small tank that is filled up at every station, with enough cargo space and without exceeding the weight limit.</summary>
[Problem]
public sealed partial class BoxCarProblem(Ground track, float maxMass, float cargo, int corners, float finishLine, float seconds = 60, float fuel = float.PositiveInfinity)
{
    private const float AreaDensity = 8, WheelDensity = 14; // kg per m²
    private int Center => corners; // the joint after those of the corners

    [Shape]
    public BoxCar.Shape Shape() => new(radiiLength: corners, shiftsLength: corners);

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { SkipUnchangedChildren = true }; // the simulation is slow

    [Workspace]
    public SoftBody CreateBody() => new(corners + 1 + BoxCar.WheelCount, 4 * corners, BoxCar.WheelCount);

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
        var stations = Enumerable.Range(0, (int)(finishLine / StationDistance)).Select(i => FirstStation + i * StationDistance).ToArray();
        return new Ground(heights, spacing) { Stations = stations };
    }

    private const float FirstStation = 15, StationDistance = 24; // metres; the obstacles are in between

    private static readonly string[] Obstacles = ["Hills", "Mud bog", "Ice", "Stairs", "Jump", "Rocks", "Washboard", "Ravine"];

    /// <summary>Obstacles in a random order, each once before any comes again, on ground that is only slightly hilly. They get bigger along the way.</summary>
    public static Ground CreateObstacles(int seed, float finishLine, double difficulty = 1)
    {
        const float spacing = 0.5f, first = FirstStation, length = StationDistance;
        var ground = CreateTrack(seed, finishLine, difficulty * 0.25);
        var random = new Random(seed);
        var heights = new float[(int)((finishLine + 60) / spacing)];
        for (int i = 0; i < heights.Length; i++) heights[i] = ground.Point(i).Y;
        var surfaces = new Surface[heights.Length];
        var sections = new List<TrackSection>();
        string[] deck = [.. Obstacles];
        for (int s = 0; first + (s + 1) * length <= finishLine; s++)
        {
            if (s % deck.Length == 0) random.Shuffle(deck);
            string name = deck[s % deck.Length];
            float start = first + s * length;
            double size = difficulty * Math.Min(0.9 + start / 130, 2.7);
            sections.Add(new TrackSection(start, name));
            int from = (int)(start / spacing), pieces = (int)(length / spacing);
            for (int i = 0; i < pieces; i++)
            {
                heights[from + i] += (float)(size * Shape(name, i * spacing, length, random));
                surfaces[from + i] = name switch { "Mud bog" => Surface.Mud, "Ice" => Surface.Ice, _ => Surface.Road };
            }
        }
        return new Ground(heights, spacing) { Surfaces = surfaces, Sections = [.. sections], Stations = [.. sections.Select(s => s.Start)] };
    }

    /// <summary>Height of an obstacle <paramref name="x"/> metres after its start; about 0 at both ends.</summary>
    private static double Shape(string name, double x, double length, Random random)
    {
        double Humps(int count) => Math.Pow(Math.Sin(Math.PI * count * x / length), 2);
        return name switch
        {
            "Hills" => 1.6 * Humps(2),
            "Mud bog" => -0.6 * Humps(1),
            "Ice" => 0.8 * Humps(2),
            "Stairs" => 0.25 * Math.Floor(Math.Min(x, length - x) / 1.5),
            "Jump" => x < 8 ? 1.2 * x / 8 : x < 11 ? -0.5 : 0.8 * (length - x) / (length - 11),
            "Rocks" => x > 1 && x < length - 1 && random.Next(2) == 0 ? 0.4 * random.NextDouble() : 0,
            "Washboard" => 0.2 * Math.Sin(2 * Math.PI * x / 3),
            _ => -2.4 * Math.Clamp(Math.Min(x - 3, length - 3 - x) / 6, 0, 1), // ravine
        };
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
    public double Weight(BoxCar g) => (Mass(g) - maxMass) / maxMass;

    /// <summary>Which fraction of the cargo space is missing. Without it the best car is a plank between two wheels.</summary>
    [Constraint]
    public double Cargo(BoxCar g) => cargo > 0 ? (cargo - Area(g)) / cargo : 0;

    /// <summary>The distance in metres; cars that reach the finish line also get a metre for every second they have left.</summary>
    [Fitness]
    public double Distance(BoxCar g, SoftBody body)
    {
        Build(g, body);
        body.RunToEnd();
        return body.Distance + (body.Distance >= body.FinishLine ? seconds - body.Time : 0);
    }

    private static float EngineMass(BoxCar g) => 5 + 0.05f * g.Engine.Torque;

    /// <summary>Where a corner is, from the centre.</summary>
    private Vector2 Corner(BoxCar g, int i)
    {
        var (sin, cos) = MathF.SinCos(2 * MathF.PI * (i + g.Shifts[i]) / corners);
        return g.Radii[i] * new Vector2(cos, sin);
    }

    private float Area(BoxCar g)
    {
        float twice = 0;
        var from = Corner(g, corners - 1);
        for (int i = 0; i < corners; i++)
        {
            var to = Corner(g, i);
            twice += from.X * to.Y - from.Y * to.X;
            from = to;
        }
        return twice / 2;
    }

    /// <summary>Without the engine and the wheels.</summary>
    private float ChassisMass(BoxCar g) => 10 + Area(g) * AreaDensity;

    private float Mass(BoxCar g)
    {
        float mass = EngineMass(g) + ChassisMass(g);
        foreach (var wheel in g.Wheels)
            if (wheel.Mounted) mass += WheelMass(wheel);
        return mass;
    }

    private static float WheelMass(CarWheel wheel) =>
        3 + MathF.PI * wheel.Radius * wheel.Radius * WheelDensity * (wheel.Tyre switch { Tyre.Slick => 0.7f, Tyre.Road => 1, _ => 1.6f });

    public void Build(BoxCar g, SoftBody body)
    {
        body.Clear();
        (body.Ground, body.Duration, body.StallTime, body.FinishLine) = (track, seconds, 3, finishLine);
        body.Tank = fuel;
        AddChassis(g, body);

        int mounted = 0;
        foreach (var wheel in g.Wheels)
            if (wheel.Mounted) mounted++;
        foreach (var wheel in g.Wheels)
        {
            if (!wheel.Mounted) continue;
            var (road, mud, ice) = Grip(wheel.Tyre);
            int hub = body.Nodes.Length;
            var corner = body.Nodes[wheel.Corner].Position;
            body.Add(new BodyNode
            {
                Position = corner + wheel.Leg * Vector2.Normalize(corner), Mass = WheelMass(wheel), Radius = wheel.Radius,
                Friction = road, MudFriction = mud, IceFriction = ice, Torque = g.Engine.Torque / mounted, TopSpeed = g.Engine.TopSpeed,
            });
            body.Suspend(Center, wheel.Corner, hub, wheel.Stiffness, wheel.Damping, Stiffness, Damping);
        }

        var middle = new Vector2(body.CenterX(), 0); // starts at 0 m
        foreach (ref var node in body.Nodes) node.Position -= middle;
        body.Place();
    }

    private void AddChassis(BoxCar g, SoftBody body)
    {
        int n = corners;
        const float inCenter = 1 / 3f; // of the mass
        float mass = ChassisMass(g);
        var joint = new BodyNode { Mass = mass * (1 - inCenter) / n, Friction = 0.3f, MudFriction = 0.3f, IceFriction = 0.1f };
        for (int i = 0; i < n; i++) body.Add(joint with { Position = Corner(g, i) });
        body.Add(joint with { Mass = mass * inCenter + EngineMass(g) });

        for (int i = 0; i < n; i++)
        {
            body.Connect(i, (i + 1) % n, Stiffness, Damping);
            if (n > 4) body.Connect(i, (i + 2) % n, Stiffness, Damping);
            body.Connect(i, Center, Stiffness, Damping);
            if (i < n / 2) body.Connect(i, i + n / 2, Stiffness, Damping);
        }
    }

    private const float Stiffness = 5000, Damping = 15;

    /// <summary>No tyre is the best on every surface. Off-road tyres have studs, but they are heavy.</summary>
    private static (float Road, float Mud, float Ice) Grip(Tyre tyre) => tyre switch
    {
        Tyre.Slick => (1.4f, 0.3f, 0.12f),
        Tyre.Road => (1.1f, 0.6f, 0.2f),
        _ => (0.8f, 1.1f, 0.4f),
    };

    /// <summary>The specification of a car in one line.</summary>
    public string Describe(BoxCar g)
    {
        var wheels = new List<string>();
        foreach (var wheel in g.Wheels)
        {
            if (!wheel.Mounted) continue;
            wheels.Add(wheel.Tyre switch { Tyre.Slick => "slick", Tyre.Road => "road", _ => "off-road" });
        }
        return FormattableString.Invariant($"{Area(g):0.0} m²  ·  {Mass(g):0} kg  ·  {g.Engine.Torque:0} Nm  ·  {(wheels.Count == 0 ? "no wheels" : string.Join(" + ", wheels))}");
    }

    /// <summary>Follows from the shape of the chassis, so that relatives have similar colours. For a run without islands.</summary>
    public float Hue(BoxCar g)
    {
        var sum = Vector2.Zero;
        for (int i = 0; i < corners; i++) sum += Corner(g, i);
        float turns = 3 * (MathF.Atan2(sum.Y, sum.X) / (2 * MathF.PI) + 0.5f); // three times around, to tell families apart
        return turns - MathF.Floor(turns);
    }
}

/// <summary>Dirt, water and smoke that spinning wheels throw up.</summary>
public sealed class WheelSpray : IArenaEffects<SoftBody>
{
    private record struct Puff(Vector2 Position, Vector2 Velocity, float Age, float Size, Surface Surface);

    private const float Lifetime = 0.7f, MinSlip = 1.5f; // seconds, metres per second
    private const int MaxPuffs = 400;
    private static readonly Color[] Colors = [Color.Parse("#94A3B8"), Color.Parse("#8B5E34"), Color.Parse("#BAE6FD")]; // by surface

    private readonly List<Puff> _puffs = [];

    public void Clear() => _puffs.Clear();

    public void Advance(ReadOnlySpan<SoftBody> bodies, float seconds)
    {
        for (int i = _puffs.Count - 1; i >= 0; i--)
        {
            var puff = _puffs[i];
            bool landed = puff.Velocity.Y < 0 && bodies.Length > 0 && puff.Position.Y < bodies[0].Ground.Height(puff.Position.X);
            if ((puff.Age += seconds) > Lifetime || landed)
            {
                _puffs.RemoveAt(i);
                continue;
            }
            if (puff.Surface != Surface.Road) puff.Velocity -= new Vector2(0, 9.8f * seconds); // smoke floats, the rest falls
            puff.Position += puff.Velocity * seconds;
            _puffs[i] = puff;
        }

        foreach (var body in bodies)
        {
            if (body.Finished) continue;
            foreach (ref readonly var node in body.Nodes)
            {
                float slip = MathF.Abs(node.Slip);
                if (slip < MinSlip || _puffs.Count >= MaxPuffs || Random.Shared.NextSingle() > slip * 6 * seconds) continue;
                var surface = body.Ground.SurfaceAt(node.Position.X);
                float speed = Math.Min(slip, 6) * (surface == Surface.Road ? 0.15f : 0.45f);
                var velocity = new Vector2(MathF.Sign(node.Slip) * speed, speed * (0.4f + 0.8f * Random.Shared.NextSingle()));
                _puffs.Add(new Puff(node.Position - new Vector2(0, node.Radius), velocity, 0, 0.05f + 0.06f * Random.Shared.NextSingle(), surface));
            }
        }
    }

    public void Draw(DrawingContext context, Func<Vector2, Point> toScreen, double scale)
    {
        foreach (var puff in _puffs)
        {
            float age = puff.Age / Lifetime;
            double radius = puff.Size * (puff.Surface == Surface.Road ? 1 + 3 * age : 1) * scale;
            context.DrawEllipse(new SolidColorBrush(Colors[(int)puff.Surface], 0.6 * (1 - age)), null, toScreen(puff.Position), radius, radius);
        }
    }
}

public sealed class BoxCarPage : DemoPage<BoxCar, ArenaFrame<SoftBody>>
{
    protected override string FitnessName => "score";
    protected override string FormatFitness(double value) => FormattableString.Invariant($"{value:0.0}");

    protected override bool HasHistory => false; // the pictures are animated

    private static readonly IBrush TyreBrush = new SolidColorBrush(Color.Parse("#334155"));
    private static readonly IBrush RimBrush = new SolidColorBrush(Color.Parse("#CBD5E1"));
    private static readonly IBrush HubBrush = new SolidColorBrush(Color.Parse("#475569"));
    private static readonly IBrush WindowBrush = new SolidColorBrush(Color.Parse("#E0F2FE"), 0.9);
    private static readonly IBrush LampBrush = new SolidColorBrush(Color.Parse("#FDE047"));
    private static readonly IPen RodPen = new Pen(new SolidColorBrush(Color.Parse("#64748B")), 4, lineCap: PenLineCap.Round);
    private static readonly IPen SpringPen = new Pen(new SolidColorBrush(Color.Parse("#F59E0B")), 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly IPen SpokePen = new Pen(new SolidColorBrush(Color.Parse("#475569")), 1.8, lineCap: PenLineCap.Round);

    private readonly Arena<SoftBody> _arena = new(Draw, 11, DrawRival) { Effects = new WheelSpray() };
    private readonly NumericUpDown _corners, _maxMass, _cargo, _fuel, _trackLength, _islands, _migration;
    private int _trackSeed = 1;

    protected override bool HasConstraints => true;

    private readonly Func<(TrackStyle Style, double Difficulty, float Seconds)> _track;

    public BoxCarPage() : base(new EngineDefaults(Population: 100, Tournament: 3, MutationRate: 0.06, GenerationsPerSecond: 10))
    {
        var style = new ComboBox { ItemsSource = new[] { "Obstacle course", "Rolling hills" }, SelectedIndex = 0 }; // as TrackStyle
        AddParameter("Track", style);
        _corners = AddNumber("Chassis corners", 4, BoxCar.MaxCorners, 8, 1);
        _maxMass = AddNumber("Weight limit (kg)", 40, 400, 100, 10);
        _cargo = AddNumber("Cargo space (m²)", 0, 6, 2.5, 0.5);
        _fuel = AddNumber("Tank (kJ, 0=no limit)", 0, 100, 12, 1);
        _trackLength = AddNumber("Track length (m)", 50, 500, 200, 50);
        _islands = AddEngineNumber("Islands", 1, 10, 5, 1);
        _migration = AddEngineNumber("Migrate every (0=no)", 0, 1000, 0, 10);
        var difficulty = AddNumber("Track difficulty (%)", 0, HardestTrack, 100, 10);
        var seconds = AddNumber("Drive time (s)", 10, 120, 60, 5);
        _difficulty = difficulty;
        AddParameter("When progress stops", _moveOn);
        _track = () => ((TrackStyle)style.SelectedIndex, Read(difficulty) / 100, (float)Read(seconds));
        AddButton("New track", ChangeTrack);
        Build("Box Cars", Group("Race track", Ui.Well(_arena), _arena.CreatePlaybackControl()),
            "Nested genomes: a car is a chassis of any outline with 4–24 corners, an engine, and up to four wheels on sprung legs. It must have the cargo space and stay below the weight limit. A small tank is filled up at every pump: spinning wheels waste fuel, big engines burn more all the time, and an empty car only rolls. Slicks grip on the road, off-road tyres in mud and on ice, and big wheels sink less. The score is the distance in metres, plus a point per second left at the finish; cars stuck for 3 s drop out. The population is split into islands that breed on their own, so each finds its own design; every island has a colour, and its best car is drawn more clearly. The bars on the map show how far the population got.");
    }

    private const double HardestTrack = 300; // percent
    private readonly NumericUpDown _difficulty;
    private readonly CheckBox _moveOn = new() { Content = "Go on to a new track", IsChecked = true };
    private double _reached; // the score at the last clear improvement
    private int _reachedAt; // its generation

    private void ChangeTrack()
    {
        _trackSeed = Random.Shared.Next();
        RestartIfActive();
    }

    /// <summary>
    /// On one track the cars sooner or later can't get any better. Then the best of every island go on to the next one, which is
    /// harder if they finished this one, but not before the race of the best car was shown to its end.
    /// </summary>
    protected override void OnProgress(int generation, double bestFitness)
    {
        const int patience = 40; // generations
        const double clear = 1; // point
        if (generation < _reachedAt || bestFitness >= _reached + clear) (_reached, _reachedAt) = (bestFitness, generation);
        if (_moveOn.IsChecked != true || generation - _reachedAt < patience || _arena.WatchedGeneration < _reachedAt) return;
        if (bestFitness >= Read(_trackLength)) _difficulty.Value = (decimal)Math.Min(HardestTrack, Read(_difficulty) + 10);
        ChangeTrack();
    }

    protected override IProblem<BoxCar> CreateProblem()
    {
        (_reached, _reachedAt) = (double.NegativeInfinity, 0);
        _arena.Reset();
        float finish = (float)Read(_trackLength);
        var (style, difficulty, seconds) = _track();
        var track = style == TrackStyle.Obstacles
            ? BoxCarProblem.CreateObstacles(_trackSeed, finish, difficulty)
            : BoxCarProblem.CreateTrack(_trackSeed, finish, difficulty);
        return new BoxCarProblem(track, (float)Read(_maxMass), (float)Read(_cargo), ReadInt(_corners), finish, seconds,
            Read(_fuel) is var fuel and > 0 ? (float)fuel * 1000 : float.PositiveInfinity);
    }

    protected override void SeedWarm(GeneticAlgorithm<BoxCar> ga, Solution<BoxCar> previous, int count)
    {
        if (previous.Genome.Radii.Length == ga.Best.Radii.Length) ga.Inject(previous.Genome, count);
    }

    protected override string EngineBadge => "IslandModel";

    protected override IslandOptions? CreateIslands() =>
        ReadInt(_islands) is var count and > 1 ? new IslandOptions { Count = count, MigrationInterval = ReadInt(_migration) } : null;

    protected override ArenaFrame<SoftBody> Capture(GeneticAlgorithm<BoxCar> ga) => Capture([ga], 0);

    /// <summary>The best car of every island, and some others until there are ten.</summary>
    protected override ArenaFrame<SoftBody> Capture(IReadOnlyList<GeneticAlgorithm<BoxCar>> islands, int leader)
    {
        const int shown = 10;
        var problem = (BoxCarProblem)islands[leader].Problem;
        SoftBody Create(BoxCar g, int island, double opacity)
        {
            var body = problem.CreateBody();
            problem.Build(g, body);
            body.Label = problem.Describe(g);
            body.Hue = islands.Count == 1 ? problem.Hue(g) : (0.58f + (float)island / islands.Count) % 1; // the first is blue
            body.Opacity = opacity;
            return body;
        }

        var bodies = new List<SoftBody> { Create(islands[leader].Best, leader, 1) };
        for (int i = 0; i < islands.Count; i++)
            if (i != leader) bodies.Add(Create(islands[i].Best, i, 0.6));
        for (int k = 0; bodies.Count < shown; k++)
        {
            var island = islands[k % islands.Count];
            int back = k / islands.Count + 1; // from the end, because the first individuals are the elite
            if (back >= island.PopulationSize) break;
            bodies.Add(Create(island[island.PopulationSize - back], k % islands.Count, 0.18));
        }

        var reached = new List<float>();
        foreach (var island in islands)
            for (int i = 0; i < island.PopulationSize; i++) reached.Add((float)island.GetFitness(i)); // the points for time only add to a full distance
        return new ArenaFrame<SoftBody>(islands[leader].Generation, [.. bodies], [.. reached]);
    }

    protected override void Show(ArenaFrame<SoftBody> frame) => _arena.Show(frame);

    private static Color Paint(SoftBody body, double lightness) => new HslColor(1, body.Hue * 360, 0.75, lightness).ToRgb();

    /// <summary>The wheels come after the corners and the centre.</summary>
    private static int CornerCount(SoftBody body)
    {
        int joints = 0;
        foreach (ref readonly var node in body.Nodes)
            if (node.Radius == 0) joints++;
        return joints - 1;
    }

    private static StreamGeometry Polygon(ReadOnlySpan<Point> points)
    {
        var polygon = new StreamGeometry();
        using var path = polygon.Open();
        path.BeginFigure(points[0], isFilled: true);
        foreach (var point in points[1..]) path.LineTo(point);
        path.EndFigure(isClosed: true);
        return polygon;
    }

    private static Point[] Corners(SoftBody body, Func<Vector2, Point> toScreen)
    {
        var points = new Point[CornerCount(body)];
        for (int i = 0; i < points.Length; i++) points[i] = toScreen(body.Nodes[i].Position);
        return points;
    }

    /// <summary>A plain silhouette with hollow wheels, so that ten overlapping cars stay readable.</summary>
    private static void DrawRival(DrawingContext context, SoftBody body, Func<Vector2, Point> toScreen, double scale)
    {
        var pen = new Pen(new SolidColorBrush(Paint(body, 0.5)), 2.2, lineJoin: PenLineJoin.Round);
        context.DrawGeometry(new SolidColorBrush(Paint(body, 0.55), 0.4), pen, Polygon(Corners(body, toScreen)));
        foreach (ref readonly var node in body.Nodes)
            if (node.Radius > 0) context.DrawEllipse(null, pen, toScreen(node.Position), node.Radius * scale, node.Radius * scale);
    }

    private static void Draw(DrawingContext context, SoftBody body, Func<Vector2, Point> toScreen, double scale)
    {
        DrawChassis(context, body, toScreen);
        foreach (ref readonly var node in body.Nodes)
            if (node.Radius > 0) DrawWheel(context, node, toScreen(node.Position), node.Radius * scale);
        foreach (ref readonly var strut in body.Struts)
            DrawStrut(context, toScreen(body.Nodes[strut.Corner].Position), toScreen(body.Nodes[strut.Hub].Position));
    }

    /// <summary>With a window and a headlight, which show where the front is.</summary>
    private static void DrawChassis(DrawingContext context, SoftBody body, Func<Vector2, Point> toScreen)
    {
        var line = new SolidColorBrush(Paint(body, 0.4));
        var corners = Corners(body, toScreen);
        var center = toScreen(body.Nodes[corners.Length].Position);
        context.DrawGeometry(new SolidColorBrush(Paint(body, 0.55), 0.9), new Pen(line, 2.4, lineJoin: PenLineJoin.Round), Polygon(corners));

        // Between the front and the top, bent along with the body.
        int last = Math.Max(1, corners.Length / 4);
        var window = new Point[2 * (last + 1)];
        for (int i = 0; i <= last; i++)
        {
            window[i] = center + (corners[i] - center) * 0.8;
            window[^(i + 1)] = center + (corners[i] - center) * 0.25;
        }
        context.DrawGeometry(WindowBrush, new Pen(line, 1.5, lineJoin: PenLineJoin.Round), Polygon(window));
        context.DrawEllipse(LampBrush, new Pen(line, 1.2), center + (corners[0] - center) * 0.92, 3.5, 3.5);
    }

    /// <summary>A coil around a rod, which is visibly squeezed and stretched. In front of the wheel, like a fork.</summary>
    private static void DrawStrut(DrawingContext context, Point from, Point to)
    {
        context.DrawLine(RodPen, from, to);
        context.DrawEllipse(HubBrush, null, from, 3.5, 3.5);
        context.DrawEllipse(HubBrush, null, to, 3.5, 3.5);
        var along = to - from;
        double length = Math.Sqrt(along.X * along.X + along.Y * along.Y);
        if (length < 4) return;
        const int turns = 5;
        var across = new Point(-along.Y / length * 5, along.X / length * 5);
        for (int i = 0; i < turns; i++)
        {
            var left = from + along * (0.12 + 0.76 * i / turns) - across;
            context.DrawLine(SpringPen, left, left + along * (0.76 / turns) + across * 2);
        }
    }

    private static void DrawWheel(DrawingContext context, in BodyNode node, Point center, double radius)
    {
        // The more grip in mud, the thicker the tyre wall and the longer its lugs.
        double tyre = Math.Min(radius * 0.55, 3 + 5 * node.MudFriction);
        double rim = Math.Max(2, radius - tyre / 2);
        context.DrawEllipse(RimBrush, new Pen(TyreBrush, tyre), center, rim, rim);
        if (node.MudFriction > 0.5f)
        {
            double lug = node.MudFriction > 1 ? 3.5 : 1.5;
            var pen = new Pen(TyreBrush, 3);
            int lugs = Math.Max(8, (int)(radius * 0.7));
            for (int i = 0; i < lugs; i++)
            {
                var (sin, cos) = Math.SinCos(node.Angle + i * 2 * Math.PI / lugs);
                context.DrawLine(pen, center + new Point(cos, sin) * (radius - 1), center + new Point(cos, sin) * (radius + lug));
            }
        }
        double spoke = Math.Max(1, (radius - tyre) * 0.9);
        for (int s = 0; s < 3; s++)
        {
            var (sin, cos) = Math.SinCos(node.Angle + s * (2 * Math.PI / 3));
            context.DrawLine(SpokePen, center, center + new Point(cos, sin) * spoke);
        }
        context.DrawEllipse(HubBrush, null, center, Math.Max(2, radius * 0.16), Math.Max(2, radius * 0.16));
    }
}
