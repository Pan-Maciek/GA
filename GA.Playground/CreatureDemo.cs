using System.Numerics;
using Avalonia.Controls;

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
    public const int DriveCount = 8;

    /// <summary>Stride rate within the natural range of the species.</summary>
    [Gene, Domain(0, 1), GaussianMutation(0.15), BlendCrossover] public partial ref float Tempo { get; }
    [Gene, Domain(-0.25, 0.25), GaussianMutation(0.1), BlendCrossover] public partial ref float Lean { get; }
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
    public const int MaxSegments = 18, MaxJoints = 17;

    [Workspace]
    public static Ragdoll CreateBody() => new(MaxSegments, MaxJoints, Creature.DriveCount);

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { SkipUnchangedChildren = true };

    /// <summary>Start generation 0 with gentle reflexes and posture offsets so muscles don't immediately saturate into flailing.</summary>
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
        if (index % 2 == 0) FoldLegs(drives);
    }

    /// <summary>
    /// Gives half of generation 0 the one habit that all running animals share: a leg folds while it swings forward. When it
    /// swings and how far is left to evolution, and so is everything else.
    /// </summary>
    private void FoldLegs(Span<JointDrive> drives)
    {
        ReadOnlySpan<(int Hip, int Joint, float Depth)> folds = species switch
        {
            CreatureSpecies.Cheetah => [(0, 1, 0.5f), (0, 2, -0.5f), (3, 4, -0.5f), (3, 5, 0.5f)],
            CreatureSpecies.Human => [(0, 1, -1f)],
            CreatureSpecies.Ostrich => [(1, 2, 0.5f)], // the thigh hardly moves, so the stride starts at the knee
            _ => [(0, 1, -0.5f)],
        };
        foreach (var (hip, joint, depth) in folds)
        {
            ref var h = ref drives[hip];
            ref var d = ref drives[joint];
            h.Amplitude = 0.3f + 0.5f * h.Amplitude;
            // The hip swings forward the fastest at phase 0, a quarter before its foremost point; the fold peaks just before
            float phase = h.Phase + (depth > 0 ? 0.30f : 0.80f) + (d.Phase - 0.5f) * 0.2f;
            d.Phase = phase - MathF.Floor(phase);
            d.Amplitude = MathF.Abs(depth) * (0.4f + d.Amplitude);
            d.Bias = depth * (0.4f + 2f * MathF.Abs(d.Bias));
        }
    }

    [Evaluate]
    public RunResult Evaluate(Creature g, Ragdoll body)
    {
        Build(g, body);
        body.RunToEnd();

        // Metres count only while the creature carries itself at its natural height and pitch, so crouched shuffling and
        // lunging lose to running tall. A capped survival term helps the first bipeds to stay on their feet.
        double score = body.Progress
            + 0.25 * Math.Min(body.Time, 3.0) * body.MeanUpright
            - effortPenalty * (body.MeanEnergy + RoughnessWeight * body.MeanRoughness) * body.Time;
        if (!body.Fell && body.Time >= seconds - 0.05f) score += Math.Clamp(body.Progress / 10, 0, 1); // not for standing still

        double sliding = body.Sliding / Math.Max(1.0, body.Distance) - maxSliding;
        return new(score, sliding);
    }

    private const double RoughnessWeight = 1.0; // makes jerky muscles as costly as strong ones

    public void Build(Creature g, Ragdoll body)
    {
        body.Clear();
        body.Gravity = gravity;
        body.Duration = seconds;
        body.StallTime = 1.5f;
        body.StallDistance = 0.5f;
        var (slowest, fastest) = StrideRates(species);
        body.Frequency = slowest + (fastest - slowest) * g.Tempo;
        body.LeanAngle = g.Lean;
        body.SpeciesId = (int)species;

        Span<RagdollDrive> drives = stackalloc RagdollDrive[g.Drives.Length];
        for (int i = 0; i < drives.Length; i++) drives[i] = g.Drives[i].ToRagdoll();
        if (species == CreatureSpecies.Human) SwingArms(drives);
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

    /// <summary>
    /// Ties the arms of the runner to the hips: they swing from the shoulder against the leg on the same side, with bent elbows.
    /// Light arms matter so little for the score that evolution alone leaves them waving about. The genes still decide how far
    /// they swing, how much the elbows are bent and, within limits, when.
    /// </summary>
    private static void SwingArms(Span<RagdollDrive> drives)
    {
        const float mostAmplitude = 1.3f; // of the genes
        ref readonly var hip = ref drives[0];
        ref var shoulder = ref drives[3];
        ref var elbow = ref drives[4];

        // The joints of the arms are half a stride behind those of the leg already
        shoulder = new RagdollDrive
        {
            Phase = hip.Phase + 0.1f * (shoulder.Phase - 0.5f),
            Amplitude = 0.6f + 0.5f * shoulder.Amplitude / mostAmplitude,
            Bias = -0.4f + 0.15f * shoulder.Bias, // further back than forward
            PitchGain = 0.15f * shoulder.PitchGain,
        };
        // Bends a little more in front of the body and opens behind it
        elbow = new RagdollDrive
        {
            Phase = shoulder.Phase + 0.1f * (elbow.Phase - 0.5f),
            Amplitude = 0.3f + 0.2f * elbow.Amplitude / mostAmplitude,
            Bias = -0.1f + 0.25f * elbow.Bias,
        };
    }

    /// <summary>Strides per second from a jog to a sprint.</summary>
    private static (float Slowest, float Fastest) StrideRates(CreatureSpecies species) => species switch
    {
        CreatureSpecies.Cheetah => (1.6f, 3.3f),
        CreatureSpecies.Human => (1.2f, 2.2f),
        CreatureSpecies.Ostrich => (1.1f, 2.2f),
        _ => (1.6f, 2.6f),
    };

    // Proportions, masses and ranges of motion follow adult animals. Joint angles are relative to the standing pose;
    // positive turns the child counterclockwise, which swings a hanging limb forward. The renderer relies on the order of the segments.

    /// <summary>45 kg, 0.8 m at the withers. The flexible back adds to the stride.</summary>
    private static void BuildCheetah(Ragdoll body, float frontPairPhase, float hindPairPhase)
    {
        body.MaxTilt = 1.1f;
        body.MinTorsoRatio = 0.45f;

        Vector2 back = new(-0.02f, 0.76f), nape = new(0.36f, 0.76f), skull = new(0.55f, 0.93f);
        Vector2 rump = new(-0.42f, 0.74f), midTail = new(-0.77f, 0.66f), tailTip = new(-1.13f, 0.70f);
        int loin = body.AddSegment(rump, back, 0.10f, 0.09f, 10.5f, SegmentKind.Torso, SegmentLayer.Body, friction: 0.7f, fallOnGround: true);
        int chest = body.AddSegment(back, new(0.36f, 0.71f), 0.11f, 0.12f, 15.5f, SegmentKind.Torso, SegmentLayer.Body, friction: 0.7f, fallOnGround: true);
        int neck = body.AddSegment(nape, skull, 0.07f, 0.055f, 2.4f, SegmentKind.Neck, SegmentLayer.Body, friction: 0.6f, fallOnGround: true);
        int head = body.AddSegment(skull, new(0.69f, 0.91f), 0.06f, 0.04f, 2.0f, SegmentKind.Head, SegmentLayer.Body, friction: 0.6f, fallOnGround: true);
        int tail = body.AddSegment(rump, midTail, 0.035f, 0.028f, 0.8f, SegmentKind.Tail, SegmentLayer.Body, friction: 0.4f);
        int tip = body.AddSegment(midTail, tailTip, 0.028f, 0.022f, 0.45f, SegmentKind.Tail, SegmentLayer.Body, friction: 0.4f);

        // Galloping bends the back far down and extends it a little
        body.AddJoint(loin, chest, back, -0.65f, 0.35f, maxTorque: 300f, driveIndex: 6, ownContactGroup: 0, otherContactGroup: 2);
        body.AddJoint(chest, neck, nape, -0.7f, 0.6f, maxTorque: 60f, stabilize: 0.7f);
        body.AddJoint(neck, head, skull, -0.6f, 0.5f, maxTorque: 25f, stabilize: 0.3f);
        body.AddJoint(loin, tail, rump, -0.7f, 1.0f, maxTorque: 30f, driveIndex: 7, ownContactGroup: 0, otherContactGroup: 2);
        body.AddJoint(tail, tip, midTail, -0.8f, 0.8f, maxTorque: 8f, stiffness: 5f);

        AddCheetahFrontLeg(body, chest, SegmentLayer.Near, 0f, ownGroup: 2, otherGroup: 3);
        AddCheetahFrontLeg(body, chest, SegmentLayer.Far, frontPairPhase, ownGroup: 3, otherGroup: 2);
        AddCheetahHindLeg(body, loin, SegmentLayer.Near, 0f, ownGroup: 0, otherGroup: 1);
        AddCheetahHindLeg(body, loin, SegmentLayer.Far, hindPairPhase, ownGroup: 1, otherGroup: 0);
    }

    private static void AddCheetahFrontLeg(Ragdoll body, int chest, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 shoulder = new(0.32f, 0.68f), elbow = new(0.24f, 0.45f), wrist = new(0.29f, 0.17f), paw = new(0.33f, 0.03f);
        int upper = body.AddSegment(shoulder, elbow, 0.055f, 0.040f, 1.5f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int fore = body.AddSegment(elbow, wrist, 0.038f, 0.026f, 0.8f, SegmentKind.LowerLeg, layer, friction: 0.8f);
        int foot = body.AddSegment(wrist, paw, 0.025f, 0.030f, 0.3f, SegmentKind.Foot, layer, friction: 1.4f, isFoot: true, contactGroup: ownGroup);

        // The shoulder blade slides on the ribs, hence the wide swing. Elbows fold forward, wrists fold back.
        body.AddJoint(chest, upper, shoulder, -0.85f, 1.25f, maxTorque: 200f, driveIndex: 0, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(upper, fore, elbow, -0.50f, 1.70f, maxTorque: 150f, driveIndex: 1, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(fore, foot, wrist, -1.60f, 0.70f, maxTorque: 60f, maxSpeed: 18f, driveIndex: 2, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    private static void AddCheetahHindLeg(Ragdoll body, int loin, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 hip = new(-0.36f, 0.72f), knee = new(-0.23f, 0.47f), hock = new(-0.43f, 0.24f), paw = new(-0.36f, 0.03f);
        int thigh = body.AddSegment(hip, knee, 0.080f, 0.050f, 3.2f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int shank = body.AddSegment(knee, hock, 0.045f, 0.025f, 1.3f, SegmentKind.LowerLeg, layer, friction: 0.8f);
        int foot = body.AddSegment(hock, paw, 0.025f, 0.030f, 0.5f, SegmentKind.Foot, layer, friction: 1.4f, isFoot: true, contactGroup: ownGroup);

        // Knees fold back, hocks fold forward: the leg shortens like a pantograph
        body.AddJoint(loin, thigh, hip, -0.95f, 1.10f, maxTorque: 260f, driveIndex: 3, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(thigh, shank, knee, -0.95f, 0.95f, maxTorque: 210f, driveIndex: 4, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(shank, foot, hock, -0.90f, 0.95f, maxTorque: 140f, maxSpeed: 18f, driveIndex: 5, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    /// <summary>70 kg, 1.75 m, with the segment lengths and masses of the anthropometric tables.</summary>
    private static void BuildHuman(Ragdoll body)
    {
        body.MaxTilt = 1.0f;
        body.MinTorsoRatio = 0.55f;

        Vector2 neck = new(0.045f, 1.47f);
        int torso = body.AddSegment(new(0f, 0.93f), new(0.04f, 1.44f), 0.10f, 0.10f, 34f, SegmentKind.Torso, SegmentLayer.Body, friction: 0.7f, fallOnGround: true);
        int head = body.AddSegment(neck, new(0.075f, 1.64f), 0.055f, 0.10f, 5.5f, SegmentKind.Head, SegmentLayer.Body, friction: 0.6f, fallOnGround: true);
        body.AddJoint(torso, head, neck, -0.7f, 0.7f, maxTorque: 45f, stabilize: 0.8f);

        AddHumanLeg(body, torso, SegmentLayer.Near, 0f, ownGroup: 0, otherGroup: 1);
        AddHumanLeg(body, torso, SegmentLayer.Far, 0.5f, ownGroup: 1, otherGroup: 0);

        // Arms swing against the leg on the same side
        AddHumanArm(body, torso, SegmentLayer.Near, 0.5f, ownGroup: 0, otherGroup: 1);
        AddHumanArm(body, torso, SegmentLayer.Far, 0f, ownGroup: 1, otherGroup: 0);
    }

    private static void AddHumanLeg(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        // Slightly bent, so that the standing pose can already absorb a shock
        Vector2 hip = new(0f, 0.91f), knee = new(0.08f, 0.50f), ankle = new(-0.01f, 0.09f);
        int thigh = body.AddSegment(hip, knee, 0.080f, 0.055f, 7.0f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int shin = body.AddSegment(knee, ankle, 0.052f, 0.036f, 3.2f, SegmentKind.LowerLeg, layer, friction: 0.8f);
        int foot = body.AddSegment(new(-0.045f, 0.035f), new(0.165f, 0.030f), 0.035f, 0.030f, 1.0f,
            SegmentKind.Foot, layer, friction: 1.3f, isFoot: true, contactGroup: ownGroup);

        // Hip: 25 deg back, 100 deg forward. Knee: straight to 135 deg. Ankle: toes 45 deg down, 25 deg up.
        body.AddJoint(torso, thigh, hip, -0.65f, 1.55f, maxTorque: 260f, driveIndex: 0, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(thigh, shin, knee, -1.95f, 0.38f, maxTorque: 250f, maxSpeed: 16f, driveIndex: 1, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(shin, foot, ankle, -0.80f, 0.55f, maxTorque: 190f, driveIndex: 2, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    private static void AddHumanArm(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 shoulder = new(0.03f, 1.40f), elbow = new(-0.01f, 1.11f), hand = new(0.30f, 1.16f);
        int upper = body.AddSegment(shoulder, elbow, 0.048f, 0.036f, 2.0f, SegmentKind.Arm, layer, friction: 0.5f);
        int fore = body.AddSegment(elbow, hand, 0.034f, 0.032f, 1.5f, SegmentKind.Arm, layer, friction: 0.5f);
        body.AddJoint(torso, upper, shoulder, -1.3f, 1.0f, maxTorque: 45f, maxSpeed: 10f, driveIndex: 3, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(upper, fore, elbow, -0.8f, 0.7f, maxTorque: 25f, maxSpeed: 10f, driveIndex: 4, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    /// <summary>100 kg, 2.3 m tall. The short thigh hardly moves; the long shank and foot make the stride.</summary>
    private static void BuildOstrich(Ragdoll body)
    {
        body.MaxTilt = 0.95f;
        body.MinTorsoRatio = 0.55f;

        Vector2 throat = new(0.36f, 1.24f), midNeck = new(0.52f, 1.68f), skull = new(0.50f, 2.18f), rump = new(-0.42f, 1.16f);
        int torso = body.AddSegment(new(-0.40f, 1.15f), new(0.30f, 1.17f), 0.17f, 0.18f, 64f, SegmentKind.Torso, SegmentLayer.Body, friction: 0.7f, fallOnGround: true);
        int neck = body.AddSegment(throat, midNeck, 0.065f, 0.042f, 3.0f, SegmentKind.Neck, SegmentLayer.Body, friction: 0.5f, fallOnGround: true);
        int upperNeck = body.AddSegment(midNeck, skull, 0.040f, 0.032f, 1.6f, SegmentKind.Neck, SegmentLayer.Body, friction: 0.5f, fallOnGround: true);
        int head = body.AddSegment(skull, new(0.66f, 2.16f), 0.045f, 0.018f, 0.8f, SegmentKind.Head, SegmentLayer.Body, friction: 0.5f, fallOnGround: true);
        int tail = body.AddSegment(rump, new(-0.66f, 1.20f), 0.08f, 0.05f, 0.8f, SegmentKind.Tail, SegmentLayer.Body, friction: 0.4f);

        body.AddJoint(torso, neck, throat, -0.6f, 0.6f, maxTorque: 110f, driveIndex: 4, ownContactGroup: 0, otherContactGroup: 1);
        body.AddJoint(neck, upperNeck, midNeck, -0.7f, 0.7f, maxTorque: 45f, stabilize: 0.6f);
        body.AddJoint(upperNeck, head, skull, -0.8f, 0.8f, maxTorque: 12f, stabilize: 1f);
        body.AddJoint(torso, tail, rump, -0.45f, 0.45f, maxTorque: 18f);

        AddOstrichLeg(body, torso, SegmentLayer.Near, 0f, ownGroup: 0, otherGroup: 1);
        AddOstrichLeg(body, torso, SegmentLayer.Far, 0.5f, ownGroup: 1, otherGroup: 0);
    }

    private static void AddOstrichLeg(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 hip = new(-0.06f, 1.14f), knee = new(0.16f, 0.93f), ankle = new(-0.16f, 0.54f), toes = new(-0.02f, 0.09f);
        int femur = body.AddSegment(hip, knee, 0.13f, 0.090f, 6.5f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int shank = body.AddSegment(knee, ankle, 0.085f, 0.036f, 4.4f, SegmentKind.LowerLeg, layer, friction: 0.8f);
        int shaft = body.AddSegment(ankle, toes, 0.034f, 0.030f, 1.5f, SegmentKind.LowerLeg, layer, friction: 0.8f);
        int toe = body.AddSegment(new(-0.03f, 0.045f), new(0.17f, 0.025f), 0.035f, 0.025f, 0.5f,
            SegmentKind.Foot, layer, friction: 1.4f, isFoot: true, contactGroup: ownGroup);

        // What looks like a knee that bends the wrong way is the ankle; the real knee hides under the wing
        body.AddJoint(torso, femur, hip, -0.70f, 0.40f, maxTorque: 480f, driveIndex: 0, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(femur, shank, knee, -1.05f, 1.05f, maxTorque: 460f, driveIndex: 1, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(shank, shaft, ankle, -0.85f, 1.60f, maxTorque: 340f, maxSpeed: 16f, driveIndex: 2, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(shaft, toe, toes, -1.20f, 0.90f, maxTorque: 110f, maxSpeed: 16f, driveIndex: 3, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }

    /// <summary>50 kg red kangaroo: long shanks and feet, and a tail heavy enough to balance the trunk.</summary>
    private static void BuildKangaroo(Ragdoll body)
    {
        body.MaxTilt = 1.0f;
        body.MinTorsoRatio = 0.5f;

        Vector2 throat = new(0.36f, 1.06f), skull = new(0.47f, 1.24f), rump = new(-0.20f, 0.68f), midTail = new(-0.60f, 0.46f), tailTip = new(-1.08f, 0.33f);
        int torso = body.AddSegment(new(-0.13f, 0.72f), new(0.33f, 1.00f), 0.15f, 0.10f, 24f, SegmentKind.Torso, SegmentLayer.Body, friction: 0.7f, fallOnGround: true);
        int neck = body.AddSegment(throat, skull, 0.065f, 0.050f, 1.8f, SegmentKind.Neck, SegmentLayer.Body, friction: 0.6f, fallOnGround: true);
        int head = body.AddSegment(skull, new(0.64f, 1.21f), 0.060f, 0.032f, 1.4f, SegmentKind.Head, SegmentLayer.Body, friction: 0.6f, fallOnGround: true);
        int tail = body.AddSegment(rump, midTail, 0.085f, 0.055f, 3.8f, SegmentKind.Tail, SegmentLayer.Body, friction: 0.45f);
        int tip = body.AddSegment(midTail, tailTip, 0.052f, 0.026f, 1.8f, SegmentKind.Tail, SegmentLayer.Body, friction: 0.45f);

        body.AddJoint(torso, neck, throat, -0.6f, 0.6f, maxTorque: 45f, stabilize: 0.6f);
        body.AddJoint(neck, head, skull, -0.6f, 0.6f, maxTorque: 18f, stabilize: 0.4f);
        body.AddJoint(torso, tail, rump, -0.70f, 0.80f, maxTorque: 170f, driveIndex: 3, ownContactGroup: 0, otherContactGroup: 1);
        body.AddJoint(tail, tip, midTail, -0.50f, 0.70f, maxTorque: 40f, stiffness: 45f);

        // The hind legs hop almost together
        AddKangarooLeg(body, torso, SegmentLayer.Near, 0f, ownGroup: 0, otherGroup: 1);
        AddKangarooLeg(body, torso, SegmentLayer.Far, 0.02f, ownGroup: 1, otherGroup: 0);

        Vector2 shoulder = new(0.30f, 0.94f), paw = new(0.40f, 0.72f);
        foreach (var layer in (ReadOnlySpan<SegmentLayer>)[SegmentLayer.Near, SegmentLayer.Far])
        {
            int arm = body.AddSegment(shoulder, paw, 0.035f, 0.022f, 0.6f, SegmentKind.Arm, layer, friction: 0.5f);
            body.AddJoint(torso, arm, shoulder, -0.8f, 0.8f, maxTorque: 8f, stiffness: 7f);
        }
    }

    private static void AddKangarooLeg(Ragdoll body, int torso, SegmentLayer layer, float phaseOffset, int ownGroup, int otherGroup)
    {
        Vector2 hip = new(-0.09f, 0.68f), knee = new(0.18f, 0.49f), ankle = new(-0.19f, 0.12f);
        int thigh = body.AddSegment(hip, knee, 0.12f, 0.065f, 4.6f, SegmentKind.UpperLeg, layer, friction: 0.8f);
        int shin = body.AddSegment(knee, ankle, 0.055f, 0.032f, 2.0f, SegmentKind.LowerLeg, layer, friction: 0.8f);
        int foot = body.AddSegment(new(-0.20f, 0.075f), new(0.18f, 0.025f), 0.032f, 0.025f, 1.0f,
            SegmentKind.Foot, layer, friction: 1.4f, isFoot: true, contactGroup: ownGroup);

        // Deeply folded at rest, so there is much more room to extend than to flex
        body.AddJoint(torso, thigh, hip, -1.25f, 0.55f, maxTorque: 300f, driveIndex: 0, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(thigh, shin, knee, -0.60f, 1.25f, maxTorque: 280f, driveIndex: 1, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
        body.AddJoint(shin, foot, ankle, -1.35f, 0.45f, maxTorque: 260f, maxSpeed: 16f, driveIndex: 2, phaseOffset: phaseOffset, ownContactGroup: ownGroup, otherContactGroup: otherGroup);
    }
}

public sealed class CreaturePage : DemoPage<Creature, ArenaFrame<Ragdoll>>
{
    protected override bool HasHistory => false; // the pictures are animated

    private static readonly CreatureSpecies[] SpeciesList =
        [CreatureSpecies.Cheetah, CreatureSpecies.Human, CreatureSpecies.Ostrich, CreatureSpecies.Kangaroo];
    private static readonly string[] SpeciesNames =
        ["Cheetah (quadruped)", "Runner (human biped)", "Ostrich (bird biped)", "Kangaroo (hopper)"];

    private readonly Arena<Ragdoll> _arena = new(CreatureRenderer.Draw, 3.7);
    private readonly ComboBox _species;
    private readonly NumericUpDown _gravity, _seconds, _effort, _sliding;
    private CreatureSpecies _lastSpecies;
    private bool _speciesChanged;

    protected override bool HasConstraints => true;

    public CreaturePage() : base(new EngineDefaults(Population: 160, Tournament: 3, MutationRate: 0.04, CrossoverRate: 0.5, GenerationsPerSecond: 10))
    {
        _species = new ComboBox { ItemsSource = SpeciesNames, SelectedIndex = 0 };
        _species.SelectionChanged += (_, _) => RestartIfActive();
        AddParameter("Creature", _species);
        _gravity = AddNumber("Gravity (m/s²)", 1, 25, 9.8, 0.2);
        _seconds = AddNumber("Seconds", 4, 25, 10, 1);
        _effort = AddNumber("Effort penalty (%)", 0, 100, 15, 5);
        _sliding = AddNumber("Max. sliding (%)", 0, 1000, 20, 5);

        Build("Running Creatures", Group("Race arena", Ui.Well(_arena), _arena.CreatePlaybackControl()),
            "Creatures with the proportions, muscles and joints of real animals learn to run with a rhythm and balance reflexes. Metres count only in a natural posture. Try switching species or lowering gravity to the Moon (1.6 m/s²).");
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
