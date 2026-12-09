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

/// <summary>
/// Walking means that feet stay where they are put down, and that one of them is on the ground most of the time. Both
/// limits are fractions, so their violations can be added.
/// </summary>
public readonly record struct WalkResult([Fitness] double Distance, [Constraint] double Sliding, [Constraint] double Airborne);

/// <summary>Get as far to the right as possible in the given time, or until the head (joint 0) touches the ground.</summary>
[Problem]
public sealed partial class WalkingProblem(float gravity, float seconds, float maxSliding, float maxAirborne)
{
    [Workspace]
    public static SoftBody CreateBody() => new(Creature.JointCount, Creature.LinkCount);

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

    [Evaluate]
    public WalkResult Evaluate(Creature g, SoftBody body)
    {
        Build(g, body);
        body.RunToEnd();
        return new(
            Distance: body.Distance,
            Sliding: body.Sliding / Math.Max(1, body.Distance) - maxSliding,
            Airborne: body.Airborne / Math.Max(1, body.Time) - maxAirborne);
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
    private static readonly IBrush JointBrush = new SolidColorBrush(Color.Parse("#3B82F6"));
    private static readonly IPen JointRimPen = new Pen(new SolidColorBrush(Colors.White, 0.85), 1.8);
    private static readonly IBrush HeadBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush HeadGlow = new SolidColorBrush(Color.Parse("#F59E0B"), 0.25);
    private static readonly IBrush EyeBrush = new SolidColorBrush(Color.Parse("#1E293B"));
    private static readonly IPen BoneOutlinePen = new Pen(new SolidColorBrush(Color.Parse("#334155")), 6.5, lineCap: PenLineCap.Round);
    private static readonly IPen BoneCorePen = new Pen(new SolidColorBrush(Color.Parse("#94A3B8")), 3.5, lineCap: PenLineCap.Round);

    private readonly Arena _arena = new(Draw, 6);
    private readonly NumericUpDown _gravity, _seconds, _sliding, _airborne;

    protected override bool HasConstraints => true;

    public CreaturePage() : base(new EngineDefaults(Population: 200, Tournament: 3, MutationRate: 0.03, GenerationsPerSecond: 10))
    {
        _gravity = AddNumber("Gravity (m/s²)", 1, 25, 9.8, 0.1);
        _seconds = AddNumber("Seconds", 4, 30, 12, 1);
        _sliding = AddNumber("Max. sliding (%)", 0, 1000, 10, 5);
        _airborne = AddNumber("Max. airborne (%)", 0, 100, 20, 5);
        Build("Walking Creatures", Group("Race arena", Ui.Well(_arena)),
            "Creatures of joints, bones and muscles swinging to a common beat. The amber head must not touch the ground. Try moon gravity (1.6 m/s²).");
    }

    protected override IProblem<Creature> CreateProblem()
    {
        _arena.Reset();
        return new WalkingProblem((float)Read(_gravity), (float)Read(_seconds), (float)Read(_sliding) / 100, (float)Read(_airborne) / 100);
    }

    protected override ArenaFrame Capture(GeneticAlgorithm<Creature> ga)
    {
        var problem = (WalkingProblem)ga.Problem;
        return Arena.Capture(ga, g =>
        {
            var body = WalkingProblem.CreateBody();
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
            Point pa = toScreen(a), pb = toScreen(b);
            if (spring.Amplitude > 0)
            {
                double ratio = spring.Length / Math.Max(0.1f, Vector2.Distance(a, b));
                double width = Math.Clamp(7 * ratio, 3.5, 13);
                double flex = Math.Clamp((ratio - 0.8) / 0.4, 0, 1);
                var muscleColor = Color.FromRgb((byte)(239 + flex * 8), (byte)(95 - flex * 35), (byte)(95 - flex * 30));
                context.DrawLine(new Pen(new SolidColorBrush(muscleColor), width, lineCap: PenLineCap.Round), pa, pb);
                context.DrawLine(new Pen(new SolidColorBrush(Colors.White, 0.25), Math.Max(1.2, width * 0.28), lineCap: PenLineCap.Round), pa, pb);
            }
            else
            {
                context.DrawLine(BoneOutlinePen, pa, pb);
                context.DrawLine(BoneCorePen, pa, pb);
            }
        }
        for (int i = body.Nodes.Length - 1; i >= 0; i--) // the head on top
        {
            var center = toScreen(body.Nodes[i].Position);
            double radius = body.Nodes[i].Mass > 1 ? 8.5 : 6;
            if (i == 0)
            {
                radius += 3;
                context.DrawEllipse(HeadGlow, null, center, radius + 4.5, radius + 4.5);
                context.DrawEllipse(HeadBrush, JointRimPen, center, radius, radius);
                context.DrawEllipse(EyeBrush, null, center + new Point(radius * 0.35, -radius * 0.15), 2, 2);
            }
            else
            {
                context.DrawEllipse(JointBrush, JointRimPen, center, radius, radius);
            }
        }
    }
}
