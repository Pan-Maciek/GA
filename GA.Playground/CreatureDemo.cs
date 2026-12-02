using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace GA.Playground;

public enum LinkKind { None, Bone, Muscle }

/// <summary>A joint: fields of different types, each with its own domain, bred on their own.</summary>
public record struct Joint([Domain(-1, 1)] float X, [Domain(0, 2)] float Y, [Domain(0.1, 1.5)] float Friction, bool Heavy);

/// <summary>What connects one pair of joints.</summary>
[Genome]
public readonly ref partial struct Link
{
    [Gene] public partial LinkKind Kind { get; set; }
    [Gene, Domain(0.05, 0.2)] public partial ref float Amplitude { get; }
    [Gene, Domain(0, 1)] public partial ref float Phase { get; }
    [Gene, Domain(0.3, 1)] public partial ref float Strength { get; }
}

/// <summary>A creature: joints, a heartbeat and a nested genome for every pair of joints.</summary>
[Genome]
public readonly ref partial struct Creature
{
    public const int JointCount = 6, LinkCount = JointCount * (JointCount - 1) / 2;

    [Gene(Length = JointCount)] public partial Span<Joint> Joints { get; }
    [Gene, Domain(0.5, 1.2)] public partial ref float Frequency { get; }
    [Gene(Length = LinkCount)] public partial GenomeSpan<Link> Links { get; }
}

/// <summary>Get as far to the right as possible in the given time, or until the head (joint 0) touches the ground.</summary>
[Problem]
public sealed partial class WalkingProblem(float gravity, float seconds, float maxSliding, float maxAirborne)
{
    [ThreadStatic] private static SoftBody? _body;

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { SkipUnchangedChildren = true }; // the simulation is slow

    /// <summary>Loose joints get a bone to the first one, so that a creature is always in one piece.</summary>
    [Repair]
    public void Connect(Creature g)
    {
        int connected = 1; // bit i: joint i hangs together with joint 0
        for (int i = 1; i < Creature.JointCount; i++)
        {
            connected = Spread(g, connected);
            if ((connected >> i & 1) != 0) continue;
            var link = g.Links[i - 1]; // the first links are those of joint 0
            link.Kind = LinkKind.Bone;
            connected |= 1 << i;
        }
    }

    private static int Spread(Creature g, int connected)
    {
        for (int before = 0; before != connected;)
        {
            before = connected;
            int link = 0;
            for (int a = 0; a < Creature.JointCount; a++)
                for (int b = a + 1; b < Creature.JointCount; b++)
                    if (g.Links[link++].Kind != LinkKind.None && (connected & (1 << a | 1 << b)) != 0) connected |= 1 << a | 1 << b;
        }
        return connected;
    }

    [Fitness]
    public double Distance(Creature g) => Simulate(g).Distance;

    /// <summary>
    /// Walking means that feet stay where they are put down, and that one of them is on the ground most of the time. Both
    /// limits are fractions, so their violations can be added. They share one simulation, the fitness needs another one.
    /// </summary>
    [Constraint]
    public double Gait(Creature g)
    {
        var body = Simulate(g);
        double sliding = body.Sliding / Math.Max(1, body.Distance) - maxSliding;
        double airborne = body.Airborne / Math.Max(1, body.Time) - maxAirborne;
        return Math.Max(0, sliding) + Math.Max(0, airborne);
    }

    private SoftBody Simulate(Creature g)
    {
        var body = _body ??= new SoftBody(Creature.JointCount, Creature.LinkCount);
        Build(g, body);
        body.RunToEnd();
        return body;
    }

    public void Build(Creature g, SoftBody body)
    {
        body.Clear();
        (body.Gravity, body.Duration, body.Frequency, body.Head) = (gravity, seconds, g.Frequency, 0); // or they would cartwheel
        foreach (var joint in g.Joints)
            body.Add(new BodyNode { Position = new Vector2(joint.X, joint.Y), Mass = joint.Heavy ? 3 : 1, Friction = joint.Friction });
        int next = 0;
        for (int a = 0; a < Creature.JointCount; a++)
            for (int b = a + 1; b < Creature.JointCount; b++)
            {
                var link = g.Links[next++];
                if (link.Kind == LinkKind.Bone) body.Connect(a, b, 2500, 12);
                else if (link.Kind == LinkKind.Muscle) body.Connect(a, b, 700 * link.Strength, 8, link.Amplitude, link.Phase);
            }
        body.Place();
    }
}

public sealed class CreaturePage : DemoPage<Creature, ArenaFrame>
{
    private static readonly IBrush JointBrush = new SolidColorBrush(Color.Parse("#257DE0"));
    private static readonly IBrush HeadBrush = new SolidColorBrush(Color.Parse("#F2A600"));
    private static readonly IPen BonePen = new Pen(new SolidColorBrush(Color.Parse("#7A8288")), 5, lineCap: PenLineCap.Round);
    private static readonly IBrush MuscleBrush = new SolidColorBrush(Color.Parse("#EC4647"));

    private readonly Arena _arena = new(Draw, 6);
    private readonly NumericUpDown _gravity, _seconds, _sliding, _airborne;

    public CreaturePage() : base(new EngineDefaults(Population: 200, Tournament: 3, MutationRate: 0.03, GenerationsPerSecond: 10))
    {
        _gravity = AddNumber("Gravity (m/s²)", 1, 25, 9.8, 0.1);
        _seconds = AddNumber("Seconds", 4, 30, 12, 1);
        _sliding = AddNumber("Max. sliding (%)", 0, 1000, 10, 5);
        _airborne = AddNumber("Max. airborne (%)", 0, 100, 20, 5);
        Build(Group("Race", _arena), "Creatures of joints, grey bones and red muscles that swing to a common beat. The yellow head must not touch the ground. Fitness is the distance in metres; a run is only feasible within the limits for sliding and airborne time. Try the gravity of the moon (1.6).");
    }

    protected override IProblem<Creature> CreateProblem(bool warm)
    {
        _arena.Reset();
        return new WalkingProblem((float)Read(_gravity), (float)Read(_seconds), (float)Read(_sliding) / 100, (float)Read(_airborne) / 100);
    }

    protected override ArenaFrame Capture(GeneticAlgorithm<Creature> ga)
    {
        var problem = (WalkingProblem)ga.Problem;
        return Arena.Capture(ga, g =>
        {
            var body = new SoftBody(Creature.JointCount, Creature.LinkCount);
            problem.Build(g, body);
            return body;
        });
    }

    protected override void Show(ArenaFrame frame) => _arena.Show(frame);

    private static void Draw(DrawingContext context, SoftBody body, Func<Vector2, Point> toScreen, double scale)
    {
        foreach (var spring in body.Springs)
        {
            Vector2 a = body.Nodes[spring.A].Position, b = body.Nodes[spring.B].Position;
            // A contracted muscle is thick, a stretched one thin.
            var pen = spring.Amplitude > 0
                ? new Pen(MuscleBrush, Math.Clamp(7 * spring.Length / Math.Max(0.1f, Vector2.Distance(a, b)), 3, 14), lineCap: PenLineCap.Round)
                : BonePen;
            context.DrawLine(pen, toScreen(a), toScreen(b));
        }
        for (int i = body.Nodes.Length - 1; i >= 0; i--) // the head on top
        {
            double radius = body.Nodes[i].Mass > 1 ? 9 : 6;
            if (i == 0) radius += 3;
            context.DrawEllipse(i == 0 ? HeadBrush : JointBrush, null, toScreen(body.Nodes[i].Position), radius, radius);
        }
    }
}
