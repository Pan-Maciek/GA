using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace GA.Playground;

public enum CreatureSpecies { Cheetah, Human, Ostrich, Kangaroo }

/// <summary>CPG oscillator + closed-loop balance reflexes for a joint (or mirrored leg pair).</summary>
public struct JointDrive
{
    [Domain(-1.0, 1.0), GaussianMutation(0.15), BlendCrossover] public float Bias;
    [Domain(0, 1.3), GaussianMutation(0.15), BlendCrossover] public float Amplitude;
    [Domain(0, 1), GaussianMutation(0.15), BlendCrossover] public float Phase;
    [Domain(-0.45, 0.45), GaussianMutation(0.12), BlendCrossover] public float Harmonic;
    [Domain(0, 1), GaussianMutation(0.15), BlendCrossover] public float HarmonicPhase;
    [Domain(-2.2, 2.2), GaussianMutation(0.2), BlendCrossover] public float PitchGain;
    [Domain(-0.8, 0.8), GaussianMutation(0.15), BlendCrossover] public float PitchVelGain;
    [Domain(-1.2, 1.2), GaussianMutation(0.15), BlendCrossover] public float OwnContactGain;
    [Domain(-1.2, 1.2), GaussianMutation(0.15), BlendCrossover] public float OtherContactGain;
    [Domain(-0.8, 0.8), GaussianMutation(0.15), BlendCrossover] public float VelGain;

    public readonly RagdollDrive ToRagdoll() => new()
    {
        Bias = Bias,
        Amplitude = Amplitude,
        Phase = Phase,
        Harmonic = Harmonic,
        HarmonicPhase = HarmonicPhase,
        PitchGain = PitchGain,
        PitchVelGain = PitchVelGain,
        OwnContactGain = OwnContactGain,
        OtherContactGain = OtherContactGain,
        VelGain = VelGain,
    };
}

/// <summary>Gait controller for a creature: stride tempo, forward lean, pair phasing and per-joint CPG + reflexes.</summary>
[Genome]
public readonly ref partial struct Creature
{
    public const int DriveCount = 5;

    [Gene, Domain(0.8, 3.2), GaussianMutation(0.15), BlendCrossover] public partial ref float Frequency { get; }
    [Gene, Domain(-0.35, 0.35), GaussianMutation(0.1), BlendCrossover] public partial ref float Lean { get; }
    [Gene, Domain(0, 1), GaussianMutation(0.12), BlendCrossover] public partial ref float FrontPairPhase { get; }
    [Gene, Domain(0, 1), GaussianMutation(0.12), BlendCrossover] public partial ref float HindPairPhase { get; }
    [Gene(Length = DriveCount)] public partial Span<JointDrive> Drives { get; }
}

/// <summary>Score from running forward while keeping feet from skating excessively.</summary>
public readonly record struct RunResult([Fitness] double Score, [Constraint] double Sliding);

/// <summary>Articulated creature skeletons and gait evaluation.</summary>
[Problem]
public sealed partial class RunningProblem(CreatureSpecies species, float gravity, float seconds, float effortPenalty, float maxSliding)
{
    public const int MaxSegments = 12, MaxJoints = 11;

    [Workspace]
    public static Ragdoll CreateBody() => new(MaxSegments, MaxJoints, Creature.DriveCount);

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { SkipUnchangedChildren = true };

    /// <summary>Start generation 0 with gentle reflexes and posture offsets so motors don't immediately saturate into flailing.</summary>
    [Initialize]
    public void Init(Creature g, int index)
    {
        g.Lean *= 0.4f;
        var drives = g.Drives;
        for (int i = 0; i < drives.Length; i++)
        {
            ref var d = ref drives[i];
            d.Bias *= 0.25f;
            d.Amplitude *= 0.7f;
            d.Harmonic *= 0.35f;
            d.PitchGain *= 0.25f;
            d.PitchVelGain *= 0.25f;
            d.OwnContactGain *= 0.25f;
            d.OtherContactGain *= 0.25f;
            d.VelGain *= 0.25f;
        }
    }

    [Evaluate]
    public RunResult Evaluate(Creature g, Ragdoll body)
    {
        Build(g, body);
        body.RunToEnd();

        // Forward distance is the primary reward; a capped early upright-survival term helps initial bipeds
        // stay on their feet instead of lunging face-first, without rewarding slow shuffling over real running.
        double score = body.Distance
            + 0.25 * Math.Min(body.Time, 3.0) * body.MeanUpright
            - effortPenalty * body.MeanEnergy * body.Time;
        if (!body.Fell && body.Time >= seconds - 0.05f) score += 1.0;

        double sliding = body.Sliding / Math.Max(1.0, body.Distance) - maxSliding;
        return new(score, sliding);
    }

    public void Build(Creature g, Ragdoll body)
    {
        body.Clear();
        body.Gravity = gravity;
        body.Duration = seconds;
        body.StallTime = 3.5f;
        body.Frequency = g.Frequency;
        body.LeanAngle = g.Lean;
        body.SpeciesId = (int)species;

        Span<RagdollDrive> drives = stackalloc RagdollDrive[g.Drives.Length];
        for (int i = 0; i < drives.Length; i++) drives[i] = g.Drives[i].ToRagdoll();
        body.SetDrives(drives);

        switch (species)
        {
            case CreatureSpecies.Cheetah:
                BuildCheetah(body, g.FrontPairPhase, g.HindPairPhase);
                break;
            case CreatureSpecies.Human:
                BuildHuman(body);
                break;
            case CreatureSpecies.Ostrich:
                BuildOstrich(body);
                break;
            case CreatureSpecies.Kangaroo:
                BuildKangaroo(body);
                break;
        }
        body.Place();
    }

    private static void BuildCheetah(Ragdoll body, float frontPairPhase, float hindPairPhase)
    {
        body.MaxTilt = 1.25f;
        body.MinTorsoRatio = 0.35f;

        int torso = body.AddSegment(new(-0.46f, 0.85f), new(0.46f, 0.88f), 0.11f, 0.13f, 12f,
            SegmentKind.Torso, SegmentLayer.Body, friction: 0.7f, fallOnGround: true);
        int neck = body.AddSegment(new(0.42f, 0.90f), new(0.62f, 1.06f), 0.08f, 0.065f, 1.4f,
            SegmentKind.Neck, SegmentLayer.Body, friction: 0.6f, fallOnGround: true);
        int head = body.AddSegment(new(0.62f, 1.06f), new(0.79f, 1.04f), 0.075f, 0.055f, 1.6f,
            SegmentKind.Head, SegmentLayer.Body, friction: 0.6f, fallOnGround: true);
        int tail = body.AddSegment(new(-0.46f, 0.86f), new(-1.02f, 0.96f), 0.045f, 0.025f, 1.2f,
            SegmentKind.Tail, SegmentLayer.Body, friction: 0.4f);

        body.AddJoint(torso, neck, new(0.42f, 0.90f), -0.35f, 0.35f, maxTorque: 22f, motorKp: 12f);
        body.AddJoint(neck, head, new(0.62f, 1.06f), -0.3f, 0.3f, maxTorque: 14f, motorKp: 12f);
        body.AddJoint(torso, tail, new(-0.46f, 0.86f), -0.85f, 0.85f, maxTorque: 28f, motorKp: 12f,
            driveIndex: 4, phaseOffset: 0f, ownContactGroup: 0, otherContactGroup: 2);

        AddCheetahFrontLeg(body, torso, SegmentLayer.Near, 0f, ownGroup: 2, otherGroup: 3);
        AddCheetahFrontLeg(body, torso, SegmentLayer.Far, frontPairPhase, ownGroup: 3, otherGroup: 2);
        AddCheetahHindLeg(body, torso, SegmentLayer.Near, 0f, ownGroup: 0, otherGroup: 1);
        AddCheetahHindLeg(body, torso, SegmentLayer.Far, hindPairPhase, ownGroup: 1, otherGroup: 0);
    }

    private static void AddCheetahFrontLeg(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 shoulder = new(0.36f, 0.80f), elbow = new(0.30f, 0.44f), paw = new(0.34f, 0.06f);
        int upper = body.AddSegment(shoulder, elbow, 0.056f, 0.042f, 1.4f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int lower = body.AddSegment(elbow, paw, 0.038f, 0.042f, 0.9f, SegmentKind.LowerLeg, layer, friction: 1.45f, isFoot: true, contactGroup: ownGroup);

        body.AddJoint(torso, upper, shoulder, -1.15f, 1.3f, maxTorque: 140f, motorKp: 15f, maxSpeed: 14f,
            driveIndex: 0, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(upper, lower, elbow, -1.65f, 0.35f, maxTorque: 95f, motorKp: 15f, maxSpeed: 14f,
            driveIndex: 1, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    private static void AddCheetahHindLeg(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 hip = new(-0.36f, 0.80f), knee = new(-0.25f, 0.44f), paw = new(-0.38f, 0.06f);
        int upper = body.AddSegment(hip, knee, 0.068f, 0.048f, 1.8f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int lower = body.AddSegment(knee, paw, 0.044f, 0.044f, 1.0f, SegmentKind.LowerLeg, layer, friction: 1.5f, isFoot: true, contactGroup: ownGroup);

        body.AddJoint(torso, upper, hip, -1.25f, 1.25f, maxTorque: 165f, motorKp: 15f, maxSpeed: 14f,
            driveIndex: 2, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(upper, lower, knee, -1.45f, 0.55f, maxTorque: 115f, motorKp: 15f, maxSpeed: 14f,
            driveIndex: 3, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    private static void BuildHuman(Ragdoll body)
    {
        body.MaxTilt = 1.2f;
        body.MinTorsoRatio = 0.46f;

        // Slight athletic forward lean and flexed knees so neutral pose (theta = 0) is shock-absorbing, not locked straight
        int torso = body.AddSegment(new(0f, 0.89f), new(0.08f, 1.42f), 0.10f, 0.12f, 16f,
            SegmentKind.Torso, SegmentLayer.Body, friction: 0.7f, fallOnGround: true);
        int head = body.AddSegment(new(0.08f, 1.48f), new(0.10f, 1.62f), 0.095f, 0.095f, 2.8f,
            SegmentKind.Head, SegmentLayer.Body, friction: 0.6f, fallOnGround: true);
        body.AddJoint(torso, head, new(0.08f, 1.45f), -0.35f, 0.35f, maxTorque: 24f, motorKp: 14f);

        AddHumanLeg(body, torso, SegmentLayer.Near, 0f, ownGroup: 0, otherGroup: 1);
        AddHumanLeg(body, torso, SegmentLayer.Far, 0.5f, ownGroup: 1, otherGroup: 0);

        // Counter-swinging sprinter arms (phase shifted by 0.5 relative to same-side leg)
        AddHumanArm(body, torso, SegmentLayer.Near, 0.5f, ownGroup: 0, otherGroup: 1);
        AddHumanArm(body, torso, SegmentLayer.Far, 0f, ownGroup: 1, otherGroup: 0);
    }

    private static void AddHumanLeg(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 hip = new(0f, 0.89f), knee = new(0.10f, 0.48f), ankle = new(0.01f, 0.09f);
        int thigh = body.AddSegment(hip, knee, 0.072f, 0.052f, 3.8f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int shin = body.AddSegment(knee, ankle, 0.048f, 0.036f, 2.2f, SegmentKind.LowerLeg, layer, friction: 0.8f);
        int foot = body.AddSegment(new(-0.04f, 0.055f), new(0.18f, 0.055f), 0.038f, 0.035f, 1.0f,
            SegmentKind.Foot, layer, friction: 1.5f, isFoot: true, contactGroup: ownGroup);

        body.AddJoint(torso, thigh, hip, -1.1f, 1.35f, maxTorque: 240f, motorKp: 16f, maxSpeed: 15f,
            driveIndex: 0, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        // Knee starts ~25 deg flexed: can extend straight (+0.44) and flex deeply backward (-1.65)
        body.AddJoint(thigh, shin, knee, -1.65f, 0.44f, maxTorque: 195f, motorKp: 16f, maxSpeed: 15f,
            driveIndex: 1, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(shin, foot, ankle, -0.75f, 0.7f, maxTorque: 115f, motorKp: 15f, maxSpeed: 13f,
            driveIndex: 2, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    private static void AddHumanArm(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 shoulder = new(0.07f, 1.36f), elbow = new(0.05f, 1.09f), hand = new(0.26f, 1.12f);
        int upper = body.AddSegment(shoulder, elbow, 0.042f, 0.034f, 0.8f, SegmentKind.Arm, layer, friction: 0.5f);
        int lower = body.AddSegment(elbow, hand, 0.033f, 0.026f, 0.5f, SegmentKind.Arm, layer, friction: 0.5f);
        body.AddJoint(torso, upper, shoulder, -1.1f, 1.2f, maxTorque: 26f, motorKp: 12f, maxSpeed: 12f,
            driveIndex: 3, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(upper, lower, elbow, -0.7f, 0.8f, maxTorque: 14f, motorKp: 12f, maxSpeed: 12f,
            driveIndex: 4, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    private static void BuildOstrich(Ragdoll body)
    {
        body.MaxTilt = 1.15f;
        body.MinTorsoRatio = 0.45f;

        int torso = body.AddSegment(new(-0.26f, 0.98f), new(0.28f, 1.06f), 0.14f, 0.16f, 17f,
            SegmentKind.Torso, SegmentLayer.Body, friction: 0.7f, fallOnGround: true);
        int neck = body.AddSegment(new(0.22f, 1.12f), new(0.34f, 1.66f), 0.052f, 0.036f, 1.6f,
            SegmentKind.Neck, SegmentLayer.Body, friction: 0.5f, fallOnGround: true);
        int head = body.AddSegment(new(0.34f, 1.66f), new(0.51f, 1.66f), 0.052f, 0.022f, 0.85f,
            SegmentKind.Head, SegmentLayer.Body, friction: 0.5f, fallOnGround: true);
        int tail = body.AddSegment(new(-0.26f, 0.98f), new(-0.50f, 0.94f), 0.09f, 0.06f, 0.9f,
            SegmentKind.Tail, SegmentLayer.Body, friction: 0.4f);

        body.AddJoint(torso, neck, new(0.22f, 1.12f), -0.45f, 0.45f, maxTorque: 35f, motorKp: 14f,
            driveIndex: 3, phaseOffset: 0f, ownContactGroup: 0, otherContactGroup: 1);
        body.AddJoint(neck, head, new(0.34f, 1.66f), -0.3f, 0.3f, maxTorque: 14f, motorKp: 12f);
        body.AddJoint(torso, tail, new(-0.26f, 0.98f), -0.45f, 0.45f, maxTorque: 18f, motorKp: 10f,
            driveIndex: 4, phaseOffset: 0f, ownContactGroup: 0, otherContactGroup: 1);

        AddOstrichLeg(body, torso, SegmentLayer.Near, 0f, ownGroup: 0, otherGroup: 1);
        AddOstrichLeg(body, torso, SegmentLayer.Far, 0.5f, ownGroup: 1, otherGroup: 0);
    }

    private static void AddOstrichLeg(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        // Foot sits directly beneath the combined torso+neck CoM so neutral pose is balanced
        Vector2 hip = new(0.02f, 0.95f), hock = new(-0.09f, 0.54f), ankle = new(0.02f, 0.09f);
        int upper = body.AddSegment(hip, hock, 0.068f, 0.042f, 3.2f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int lower = body.AddSegment(hock, ankle, 0.038f, 0.030f, 1.6f, SegmentKind.LowerLeg, layer, friction: 0.8f);
        int foot = body.AddSegment(new(-0.04f, 0.055f), new(0.17f, 0.055f), 0.034f, 0.028f, 0.9f,
            SegmentKind.Foot, layer, friction: 1.5f, isFoot: true, contactGroup: ownGroup);

        body.AddJoint(torso, upper, hip, -1.15f, 1.35f, maxTorque: 210f, motorKp: 16f, maxSpeed: 15f,
            driveIndex: 0, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        // Bird "backward knee" (intertarsal joint): extends straight (-0.48) and folds forward (+1.55)
        body.AddJoint(upper, lower, hock, -0.48f, 1.55f, maxTorque: 165f, motorKp: 16f, maxSpeed: 15f,
            driveIndex: 1, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(lower, foot, ankle, -0.75f, 0.70f, maxTorque: 100f, motorKp: 15f, maxSpeed: 13f,
            driveIndex: 2, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    private static void BuildKangaroo(Ragdoll body)
    {
        body.MaxTilt = 1.25f;
        body.MinTorsoRatio = 0.42f;

        int torso = body.AddSegment(new(-0.16f, 0.72f), new(0.24f, 1.14f), 0.14f, 0.11f, 15.5f,
            SegmentKind.Torso, SegmentLayer.Body, friction: 0.7f, fallOnGround: true);
        int head = body.AddSegment(new(0.24f, 1.18f), new(0.45f, 1.24f), 0.078f, 0.048f, 1.9f,
            SegmentKind.Head, SegmentLayer.Body, friction: 0.6f, fallOnGround: true);
        int tail = body.AddSegment(new(-0.18f, 0.70f), new(-0.92f, 0.36f), 0.082f, 0.034f, 4.2f,
            SegmentKind.Tail, SegmentLayer.Body, friction: 0.45f);

        body.AddJoint(torso, head, new(0.24f, 1.16f), -0.35f, 0.35f, maxTorque: 22f, motorKp: 14f,
            driveIndex: 4, phaseOffset: 0f, ownContactGroup: 0, otherContactGroup: 1);
        body.AddJoint(torso, tail, new(-0.18f, 0.70f), -0.85f, 0.85f, maxTorque: 95f, motorKp: 14f, maxSpeed: 12f,
            driveIndex: 3, phaseOffset: 0f, ownContactGroup: 0, otherContactGroup: 1);

        // Synchronized hind legs (0 phase offset) for hopping
        AddKangarooLeg(body, torso, SegmentLayer.Near, 0f, ownGroup: 0, otherGroup: 1);
        AddKangarooLeg(body, torso, SegmentLayer.Far, 0f, ownGroup: 1, otherGroup: 0);
    }

    private static void AddKangarooLeg(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 hip = new(-0.12f, 0.70f), knee = new(0.10f, 0.44f), ankle = new(-0.08f, 0.09f);
        int thigh = body.AddSegment(hip, knee, 0.075f, 0.052f, 3.6f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int shin = body.AddSegment(knee, ankle, 0.048f, 0.034f, 1.9f, SegmentKind.LowerLeg, layer, friction: 0.8f);
        int foot = body.AddSegment(new(-0.10f, 0.055f), new(0.22f, 0.055f), 0.038f, 0.032f, 1.1f,
            SegmentKind.Foot, layer, friction: 1.5f, isFoot: true, contactGroup: ownGroup);

        body.AddJoint(torso, thigh, hip, -1.1f, 1.25f, maxTorque: 200f, motorKp: 16f, maxSpeed: 14f,
            driveIndex: 0, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(thigh, shin, knee, -1.6f, 0.45f, maxTorque: 170f, motorKp: 16f, maxSpeed: 14f,
            driveIndex: 1, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(shin, foot, ankle, -0.95f, 0.75f, maxTorque: 130f, motorKp: 16f, maxSpeed: 14f,
            driveIndex: 2, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }
}

public sealed class CreaturePage : DemoPage<Creature, ArenaFrame<Ragdoll>>
{
    private static readonly CreatureSpecies[] SpeciesList =
        [CreatureSpecies.Cheetah, CreatureSpecies.Human, CreatureSpecies.Ostrich, CreatureSpecies.Kangaroo];
    private static readonly string[] SpeciesNames =
        ["Cheetah (quadruped)", "Runner (human biped)", "Ostrich (bird biped)", "Kangaroo (hopper)"];

    private readonly Arena<Ragdoll> _arena = new(CreatureRenderer.Draw, 4.6);
    private readonly ComboBox _species;
    private readonly NumericUpDown _gravity, _seconds, _effort, _sliding;
    private CreatureSpecies _lastSpecies;
    private bool _speciesChanged;

    protected override bool HasConstraints => true;

    public CreaturePage() : base(new EngineDefaults(Population: 160, Tournament: 3, MutationRate: 0.10, GenerationsPerSecond: 10))
    {
        _species = new ComboBox { ItemsSource = SpeciesNames, SelectedIndex = 0 };
        _species.SelectionChanged += (_, _) => RestartIfActive();
        AddParameter("Creature", _species);
        _gravity = AddNumber("Gravity (m/s²)", 1, 25, 9.8, 0.2);
        _seconds = AddNumber("Seconds", 4, 25, 10, 1);
        _effort = AddNumber("Effort penalty (%)", 0, 100, 15, 5);
        _sliding = AddNumber("Max. sliding (%)", 0, 1000, 60, 5);

        Build("Running Creatures", Group("Race arena", Ui.Well(_arena)),
            "Articulated creatures learning to run with a rhythmic CPG and balance reflexes. Try switching species or lowering gravity to the Moon (1.6 m/s²).");
    }

    private CreatureSpecies SelectedSpecies => SpeciesList[Math.Clamp(_species.SelectedIndex, 0, SpeciesList.Length - 1)];

    protected override IProblem<Creature> CreateProblem()
    {
        _arena.Reset();
        var species = SelectedSpecies;
        _speciesChanged = species != _lastSpecies;
        _lastSpecies = species;
        return new RunningProblem(species, (float)Read(_gravity), (float)Read(_seconds),
            (float)Read(_effort) / 100f, (float)Read(_sliding) / 100f);
    }

    protected override void SeedWarm(GeneticAlgorithm<Creature> ga, Solution<Creature> previous, int count)
    {
        if (!_speciesChanged) ga.Inject(previous.Genome, count);
    }

    protected override ArenaFrame<Ragdoll> Capture(GeneticAlgorithm<Creature> ga)
    {
        var problem = (RunningProblem)ga.Problem;
        return Arena.Capture(ga, g =>
        {
            var body = RunningProblem.CreateBody();
            problem.Build(g, body);
            return body;
        });
    }

    protected override void Show(ArenaFrame<Ragdoll> frame) => _arena.Show(frame);
}

/// <summary>Depth-layered 2D silhouette renderer for each articulated creature species.</summary>
internal static class CreatureRenderer
{
    private readonly record struct Palette(
        IBrush Body, IBrush NearLimb, IBrush FarLimb, IBrush Accent, IBrush Detail,
        IPen Outline, IPen FarOutline, IBrush Eye, IBrush FootNear, IBrush FootFar);

    private static readonly IBrush EyeDark = new SolidColorBrush(Color.Parse("#0F172A"));
    private static readonly IBrush EyeLight = new SolidColorBrush(Color.Parse("#F8FAFC"));
    private static readonly IBrush DustBrush = new SolidColorBrush(Color.Parse("#94A3B8"), 0.45);
    private static readonly IBrush ShortsNear = new SolidColorBrush(Color.Parse("#1E293B"));
    private static readonly IBrush ShortsFar = new SolidColorBrush(Color.Parse("#0F172A"));
    private static readonly IBrush HairBrush = new SolidColorBrush(Color.Parse("#3B2314"));
    private static readonly IBrush SoleBrush = new SolidColorBrush(Color.Parse("#F8FAFC"), 0.85);
    private static readonly IBrush SpotBrush = new SolidColorBrush(Color.Parse("#3B2410"), 0.72);
    private static readonly IBrush BeakBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush PlumeBrush = new SolidColorBrush(Color.Parse("#E2E8F0"));
    private static readonly IBrush WingBrush = new SolidColorBrush(Color.Parse("#374151"));
    private static readonly IBrush BellyBrush = new SolidColorBrush(Color.Parse("#F3DFC1"), 0.85);

    private static readonly Palette[] Palettes =
    [
        // Cheetah
        new(
            Body: new SolidColorBrush(Color.Parse("#E4A537")),
            NearLimb: new SolidColorBrush(Color.Parse("#F0B84D")),
            FarLimb: new SolidColorBrush(Color.Parse("#A66F1B")),
            Accent: new SolidColorBrush(Color.Parse("#1E1B18")),
            Detail: new SolidColorBrush(Color.Parse("#F7DFA0")),
            Outline: new Pen(new SolidColorBrush(Color.Parse("#5C3A0E")), 1.6),
            FarOutline: new Pen(new SolidColorBrush(Color.Parse("#452A08")), 1.4),
            Eye: EyeDark,
            FootNear: new SolidColorBrush(Color.Parse("#D99B2E")),
            FootFar: new SolidColorBrush(Color.Parse("#8C5B13"))),
        // Human
        new(
            Body: new SolidColorBrush(Color.Parse("#2563EB")),
            NearLimb: new SolidColorBrush(Color.Parse("#EAB58E")),
            FarLimb: new SolidColorBrush(Color.Parse("#BA8460")),
            Accent: new SolidColorBrush(Color.Parse("#60A5FA")),
            Detail: new SolidColorBrush(Color.Parse("#1D4ED8")),
            Outline: new Pen(new SolidColorBrush(Color.Parse("#1E293B"), 0.75), 1.5),
            FarOutline: new Pen(new SolidColorBrush(Color.Parse("#1E293B"), 0.65), 1.3),
            Eye: EyeDark,
            FootNear: new SolidColorBrush(Color.Parse("#EF4444")),
            FootFar: new SolidColorBrush(Color.Parse("#991B1B"))),
        // Ostrich
        new(
            Body: new SolidColorBrush(Color.Parse("#1F2937")),
            NearLimb: new SolidColorBrush(Color.Parse("#E4AA8F")),
            FarLimb: new SolidColorBrush(Color.Parse("#B37C63")),
            Accent: PlumeBrush,
            Detail: WingBrush,
            Outline: new Pen(new SolidColorBrush(Color.Parse("#0F172A"), 0.8), 1.5),
            FarOutline: new Pen(new SolidColorBrush(Color.Parse("#3B2820"), 0.7), 1.3),
            Eye: EyeDark,
            FootNear: new SolidColorBrush(Color.Parse("#C98E73")),
            FootFar: new SolidColorBrush(Color.Parse("#96644E"))),
        // Kangaroo
        new(
            Body: new SolidColorBrush(Color.Parse("#C86D3B")),
            NearLimb: new SolidColorBrush(Color.Parse("#DC7F4B")),
            FarLimb: new SolidColorBrush(Color.Parse("#8F4A23")),
            Accent: BellyBrush,
            Detail: new SolidColorBrush(Color.Parse("#5C2D12")),
            Outline: new Pen(new SolidColorBrush(Color.Parse("#4A220D")), 1.6),
            FarOutline: new Pen(new SolidColorBrush(Color.Parse("#381808")), 1.4),
            Eye: EyeDark,
            FootNear: new SolidColorBrush(Color.Parse("#9E4F24")),
            FootFar: new SolidColorBrush(Color.Parse("#6E3415"))),
    ];

    public static void Draw(DrawingContext context, Ragdoll body, Func<Vector2, Point> toScreen, double scale)
    {
        var species = (CreatureSpecies)body.SpeciesId;
        var palette = Palettes[Math.Clamp(body.SpeciesId, 0, Palettes.Length - 1)];

        // Depth-layered passes: Far limbs -> Body/Head/Tail -> Near limbs
        DrawLayer(context, body, species, palette, SegmentLayer.Far, toScreen, scale);
        DrawLayer(context, body, species, palette, SegmentLayer.Body, toScreen, scale);
        DrawLayer(context, body, species, palette, SegmentLayer.Near, toScreen, scale);
    }

    private static void DrawLayer(
        DrawingContext context, Ragdoll body, CreatureSpecies species, in Palette p,
        SegmentLayer layer, Func<Vector2, Point> toScreen, double scale)
    {
        foreach (ref readonly var s in body.Segments)
        {
            if (s.Layer != layer) continue;

            if (s.IsFoot && s.Touching)
            {
                var contactPt = toScreen(s.EndPoint - new Vector2(0, s.EndRadius * 0.6f));
                context.DrawEllipse(DustBrush, null, contactPt, 5.5, 2.2);
            }

            switch (s.Kind)
            {
                case SegmentKind.Torso:
                    DrawTorso(context, in s, species, in p, toScreen, scale);
                    break;
                case SegmentKind.Neck:
                    var neckBrush = species == CreatureSpecies.Ostrich ? p.NearLimb : p.Body;
                    DrawCapsule(context, s.StartPoint, s.EndPoint, s.StartRadius, s.EndRadius, neckBrush, p.Outline, toScreen, scale);
                    break;
                case SegmentKind.Head:
                    DrawHead(context, in s, species, in p, toScreen, scale);
                    break;
                case SegmentKind.Tail:
                    DrawTail(context, in s, species, in p, toScreen, scale);
                    break;
                case SegmentKind.Arm:
                    DrawCapsule(context, s.StartPoint, s.EndPoint, s.StartRadius, s.EndRadius,
                        layer == SegmentLayer.Near ? p.NearLimb : p.FarLimb,
                        layer == SegmentLayer.Near ? p.Outline : p.FarOutline, toScreen, scale);
                    break;
                case SegmentKind.Foot:
                    DrawFoot(context, in s, species, layer == SegmentLayer.Near ? p.FootNear : p.FootFar,
                        layer == SegmentLayer.Near ? p.Outline : p.FarOutline, toScreen, scale);
                    break;
                default:
                    DrawLimb(context, in s, species, in p, layer == SegmentLayer.Near, toScreen, scale);
                    break;
            }
        }
    }

    private static void DrawTorso(DrawingContext ctx, in RagdollSegment s, CreatureSpecies species, in Palette p, Func<Vector2, Point> toScreen, double scale)
    {
        DrawCapsule(ctx, s.StartPoint, s.EndPoint, s.StartRadius, s.EndRadius, p.Body, p.Outline, toScreen, scale);

        if (species == CreatureSpecies.Cheetah)
        {
            // Light belly strip + spots
            Vector2 down = s.Rotate(new(0, -1));
            DrawCapsule(ctx, s.StartPoint + down * 0.045f, s.EndPoint + down * 0.045f, 0.045f, 0.055f, p.Detail, null, toScreen, scale);
            ReadOnlySpan<Vector2> spots = [new(-0.28f, 0.03f), new(-0.12f, 0.06f), new(0.05f, 0.03f), new(0.22f, 0.06f), new(-0.02f, -0.02f), new(0.16f, -0.02f)];
            foreach (var sp in spots)
                ctx.DrawEllipse(SpotBrush, null, toScreen(s.ToWorld(sp)), 0.026 * scale, 0.022 * scale);
        }
        else if (species == CreatureSpecies.Human)
        {
            // Athletic racing stripe on jersey
            DrawCapsule(ctx, s.ToWorld(new(-0.08f, 0.03f)), s.ToWorld(new(0.14f, 0.03f)), 0.022f, 0.022f, p.Accent, null, toScreen, scale);
        }
        else if (species == CreatureSpecies.Ostrich)
        {
            // Layered wing feather contour
            DrawCapsule(ctx, s.ToWorld(new(-0.18f, 0.01f)), s.ToWorld(new(0.16f, 0.03f)), 0.085f, 0.095f, p.Detail, null, toScreen, scale);
            DrawCapsule(ctx, s.ToWorld(new(-0.22f, -0.01f)), s.ToWorld(new(-0.04f, -0.02f)), 0.055f, 0.045f, p.Accent, null, toScreen, scale);
        }
        else if (species == CreatureSpecies.Kangaroo)
        {
            // Cream belly + tucked little forepaws on chest
            DrawCapsule(ctx, s.ToWorld(new(-0.15f, -0.05f)), s.ToWorld(new(0.18f, -0.05f)), 0.055f, 0.045f, p.Accent, null, toScreen, scale);
            Vector2 chest = s.ToWorld(new(0.17f, -0.06f));
            Vector2 paw = s.ToWorld(new(0.06f, -0.22f));
            DrawCapsule(ctx, chest, paw, 0.032f, 0.022f, p.NearLimb, p.Outline, toScreen, scale);
        }
    }

    private static void DrawHead(DrawingContext ctx, in RagdollSegment s, CreatureSpecies species, in Palette p, Func<Vector2, Point> toScreen, double scale)
    {
        if (species == CreatureSpecies.Cheetah)
        {
            // Pointed feline ear behind crown
            DrawTriangle(ctx, s.ToWorld(new(-0.05f, 0.04f)), s.ToWorld(new(-0.09f, 0.14f)), s.ToWorld(new(0.02f, 0.07f)), p.Body, p.Outline, toScreen);
            DrawCapsule(ctx, s.StartPoint, s.EndPoint, s.StartRadius, s.EndRadius, p.Body, p.Outline, toScreen, scale);
            // Dark nose + tear mark + eye
            ctx.DrawEllipse(p.Accent, null, toScreen(s.ToWorld(new(s.HalfLength + 0.035f, 0.005f))), 0.024 * scale, 0.02 * scale);
            ctx.DrawEllipse(p.Eye, null, toScreen(s.ToWorld(new(0.02f, 0.025f))), 0.017 * scale, 0.017 * scale);
            ctx.DrawLine(new Pen(p.Accent, 1.5), toScreen(s.ToWorld(new(0.02f, 0.01f))), toScreen(s.ToWorld(new(0.06f, -0.03f))));
        }
        else if (species == CreatureSpecies.Human)
        {
            var center = toScreen(s.Position);
            double r = s.StartRadius * scale;
            ctx.DrawEllipse(p.NearLimb, p.Outline, center, r, r);
            // Hair cap on top-back of head
            DrawCapsule(ctx, s.ToWorld(new(-0.03f, 0.04f)), s.ToWorld(new(0.05f, 0.04f)), 0.068f, 0.062f, HairBrush, null, toScreen, scale);
            ctx.DrawEllipse(p.Eye, null, toScreen(s.ToWorld(new(0.03f, 0.04f))), 0.014 * scale, 0.014 * scale);
        }
        else if (species == CreatureSpecies.Ostrich)
        {
            // Rounded skull + sharp golden beak
            ctx.DrawEllipse(p.NearLimb, p.Outline, toScreen(s.StartPoint), s.StartRadius * scale, s.StartRadius * scale);
            DrawTriangle(ctx, s.ToWorld(new(-0.02f, 0.03f)), s.ToWorld(new(s.HalfLength + 0.05f, -0.005f)), s.ToWorld(new(-0.02f, -0.03f)),
                BeakBrush, p.Outline, toScreen);
            var eyePos = toScreen(s.ToWorld(new(-0.04f, 0.018f)));
            ctx.DrawEllipse(EyeLight, null, eyePos, 0.022 * scale, 0.022 * scale);
            ctx.DrawEllipse(p.Eye, null, eyePos, 0.013 * scale, 0.013 * scale);
        }
        else // Kangaroo
        {
            // Tall kangaroo ears
            DrawCapsule(ctx, s.ToWorld(new(-0.06f, 0.05f)), s.ToWorld(new(-0.11f, 0.21f)), 0.026f, 0.018f, p.Body, p.Outline, toScreen, scale);
            DrawCapsule(ctx, s.ToWorld(new(-0.02f, 0.05f)), s.ToWorld(new(-0.04f, 0.20f)), 0.026f, 0.018f, p.NearLimb, p.Outline, toScreen, scale);
            DrawCapsule(ctx, s.StartPoint, s.EndPoint, s.StartRadius, s.EndRadius, p.Body, p.Outline, toScreen, scale);
            ctx.DrawEllipse(p.Detail, null, toScreen(s.ToWorld(new(s.HalfLength + 0.03f, 0.005f))), 0.022 * scale, 0.018 * scale);
            ctx.DrawEllipse(p.Eye, null, toScreen(s.ToWorld(new(0.01f, 0.025f))), 0.017 * scale, 0.017 * scale);
        }
    }

    private static void DrawTail(DrawingContext ctx, in RagdollSegment s, CreatureSpecies species, in Palette p, Func<Vector2, Point> toScreen, double scale)
    {
        var brush = species == CreatureSpecies.Ostrich ? p.Accent : p.Body;
        DrawCapsule(ctx, s.StartPoint, s.EndPoint, s.StartRadius, s.EndRadius, brush, p.Outline, toScreen, scale);
        if (species == CreatureSpecies.Cheetah)
            DrawCapsule(ctx, s.ToWorld(new(s.HalfLength * 0.55f, 0)), s.EndPoint, s.EndRadius * 1.15f, s.EndRadius, p.Accent, null, toScreen, scale);
    }

    private static void DrawLimb(DrawingContext ctx, in RagdollSegment s, CreatureSpecies species, in Palette p, bool near, Func<Vector2, Point> toScreen, double scale)
    {
        var brush = near ? p.NearLimb : p.FarLimb;
        var pen = near ? p.Outline : p.FarOutline;
        if (species == CreatureSpecies.Human && s.Kind == SegmentKind.UpperLeg)
        {
            // Shorts on upper thigh, skin on lower thigh
            DrawCapsule(ctx, s.StartPoint, s.EndPoint, s.StartRadius, s.EndRadius, brush, pen, toScreen, scale);
            DrawCapsule(ctx, s.StartPoint, s.Position + s.Axis * (s.HalfLength * 0.1f), s.StartRadius * 1.04f, s.StartRadius * 0.92f,
                near ? ShortsNear : ShortsFar, pen, toScreen, scale);
            return;
        }

        DrawCapsule(ctx, s.StartPoint, s.EndPoint, s.StartRadius, s.EndRadius, brush, pen, toScreen, scale);

        if (species == CreatureSpecies.Cheetah)
        {
            if (s.Kind == SegmentKind.UpperLeg)
                ctx.DrawEllipse(SpotBrush, null, toScreen(s.Position), 0.022 * scale, 0.022 * scale);
            else if (s.IsFoot)
                ctx.DrawEllipse(near ? p.FootNear : p.FootFar, pen, toScreen(s.EndPoint + new Vector2(0.015f, 0)), s.EndRadius * 1.15 * scale, s.EndRadius * 0.9 * scale);
        }
    }

    private static void DrawFoot(DrawingContext ctx, in RagdollSegment s, CreatureSpecies species, IBrush brush, IPen pen, Func<Vector2, Point> toScreen, double scale)
    {
        DrawCapsule(ctx, s.StartPoint, s.EndPoint, s.StartRadius, s.EndRadius, brush, pen, toScreen, scale);
        if (species == CreatureSpecies.Human)
        {
            Vector2 down = s.Rotate(new(0, -s.StartRadius * 0.65f));
            ctx.DrawLine(new Pen(SoleBrush, Math.Max(1.5, 0.018 * scale), lineCap: PenLineCap.Round),
                toScreen(s.StartPoint + down), toScreen(s.EndPoint + down));
        }
    }

    private static void DrawCapsule(
        DrawingContext ctx, Vector2 start, Vector2 end, float rStart, float rEnd,
        IBrush fill, IPen? pen, Func<Vector2, Point> toScreen, double scale)
    {
        var diff = end - start;
        float len = diff.Length();
        if (len < 1e-4f)
        {
            double r = rStart * scale;
            ctx.DrawEllipse(fill, pen, toScreen(start), r, r);
            return;
        }
        Vector2 dir = diff / len;
        Vector2 perp = new(-dir.Y, dir.X);

        Point a1 = toScreen(start + perp * rStart);
        Point a2 = toScreen(start - perp * rStart);
        Point b1 = toScreen(end + perp * rEnd);
        Point b2 = toScreen(end - perp * rEnd);

        var geom = new StreamGeometry();
        using (var g = geom.Open())
        {
            g.BeginFigure(a1, isFilled: true);
            g.LineTo(b1);
            g.ArcTo(b2, new Size(rEnd * scale, rEnd * scale), 0, false, SweepDirection.Clockwise);
            g.LineTo(a2);
            g.ArcTo(a1, new Size(rStart * scale, rStart * scale), 0, false, SweepDirection.Clockwise);
            g.EndFigure(isClosed: true);
        }
        ctx.DrawGeometry(fill, pen, geom);
    }

    private static void DrawTriangle(DrawingContext ctx, Vector2 a, Vector2 b, Vector2 c, IBrush fill, IPen? pen, Func<Vector2, Point> toScreen)
    {
        var geom = new StreamGeometry();
        using (var g = geom.Open())
        {
            g.BeginFigure(toScreen(a), isFilled: true);
            g.LineTo(toScreen(b));
            g.LineTo(toScreen(c));
            g.EndFigure(isClosed: true);
        }
        ctx.DrawGeometry(fill, pen, geom);
    }
}
