using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace GA.Playground;

public enum SegmentKind { Torso, Neck, Head, Tail, UpperLeg, LowerLeg, Foot, Arm }

public enum SegmentLayer { Far = -1, Body = 0, Near = 1 }

/// <summary>A rigid capsule segment in a 2D articulated creature.</summary>
public struct RagdollSegment
{
    public Vector2 Position, Velocity;
    public float Angle, Omega; // radians, 0 = +X (right), +pi/2 = +Y (up)
    public float HalfLength, StartRadius, EndRadius;
    public float Mass, InvMass, Inertia, InvInertia, Friction;
    public SegmentKind Kind;
    public SegmentLayer Layer;
    public int ContactGroup; // -1 = none, 0..3 = foot/paw sensor group
    public bool FallOnGround;
    public bool IsFoot;
    public bool Touching;

    public readonly Vector2 Axis => new(MathF.Cos(Angle), MathF.Sin(Angle));
    public readonly Vector2 StartPoint => Position - Axis * HalfLength;
    public readonly Vector2 EndPoint => Position + Axis * HalfLength;

    public readonly Vector2 Rotate(Vector2 local)
    {
        var (s, c) = MathF.SinCos(Angle);
        return new(local.X * c - local.Y * s, local.X * s + local.Y * c);
    }

    public readonly Vector2 ToWorld(Vector2 local) => Position + Rotate(local);
}

/// <summary>A revolute hinge joint with angle limits and a muscle: a damped spring of limited torque that pulls toward a moving target.</summary>
public struct RagdollJoint
{
    public int Parent, Child;
    public Vector2 LocalParent, LocalChild;
    public float RefAngle; // Child.Angle - Parent.Angle in neutral pose
    public float MinAngle, MaxAngle; // relative to RefAngle
    public float MaxTorque, MaxSpeed;
    public float Stiffness, Damping; // N·m/rad and N·m·s/rad
    public bool IsLeg; // its reflexes depend on whether the foot is on the ground
    public float Stabilize, ParentRestAngle; // undriven joints: share of the parent's pitch that the child cancels
    public float InvMassSum, InvKAng; // precomputed once in AddJoint
    public int DriveIndex; // -1 = passive: springs back to 0, or stabilizes
    public float PhaseOffset; // cycles (0..1)
    public int OwnContactGroup, OtherContactGroup;
    public float CosPhase1, SinPhase1, CosPhase2, SinPhase2; // precomputed trig offsets for CPG
    public float TargetAngle, TargetSpeed;
    public float Effort; // normalized motor torque in [-1, 1] for rendering / energy metric
    public float MotorImpulse, LimitImpulse;
    public Vector2 PointImpulse;
}

/// <summary>CPG + closed-loop reflex parameters for one actuated joint (or mirrored leg pair).</summary>
public struct RagdollDrive
{
    public float Bias;
    public float Amplitude;
    public float Phase;
    public float Harmonic;
    public float HarmonicPhase;
    public float PitchGain;
    public float PitchVelGain;
    public float OwnContactGain;
    public float OtherContactGain;
    public float VelGain;
}

/// <summary>
/// 2D articulated rigid-body simulator using sequential-impulse velocity constraints and position projection.
/// Allocation-free per step so it can be reused via <see cref="WorkspaceAttribute"/> during evolution and replayed in <see cref="Arena{TBody}"/>.
/// </summary>
public sealed class Ragdoll(int maxSegments, int maxJoints, int maxDrives) : IArenaBody
{
    // Short steps with few iterations keep heavy trunks on light feet stiffer than long steps with many.
    public const float TimeStep = 1 / 240f;
    private const int VelocityIterations = 4;
    private const int PositionIterations = 1;
    private const float MuscleLag = 0.03f; // seconds a muscle takes to follow its command
    private const float ContactLag = 0.03f; // seconds the contact sensors are smoothed over
    private const float LinearDrag = 0.08f;
    private const float AngularDrag = 0.15f;
    private const float Slop = 0.002f;

    // Compact contact block (64 bytes, 1 cache line)
    private struct GroundContact
    {
        public ushort Segment, Point; // the point is 2 * segment, + 1 at its end
        public float OffsetX, OffsetY;
        public float NormalX, NormalY, TangentX, TangentY;
        public float NormalImpulse, TangentImpulse, InvMassN, InvMassT, Friction;
        public float InvMass, InvInertia;
        public float HalfLenSigned, Radius;
    }

    // Compact 64-byte (1 cache line) revolute velocity solver block
    private struct JointRev
    {
        public int Parent, Child;
        public float RAX, RAY, RBX, RBY;
        public float NegM00, NegM01, NegM11;
        public float InvMA, InvIA, InvMB, InvIB;
        public float PointImpX, PointImpY;
        public float _pad;
    }

    // Compact 32-byte motor velocity solver block (2 joints per cache line!)
    private struct JointMotor
    {
        public ushort Parent, Child;
        public float Decay; // implicit spring: share of the accumulated impulse kept per iteration
        public float InvKAng, TargetOmega, MaxMotorImp, MotorImp;
        public float InvIA, InvIB;
    }

    // Compact 64-byte (1 cache line) position-projection joint block
    private struct JointPos
    {
        public int Parent, Child;
        public float LocalPX, LocalPY, LocalCX, LocalCY;
        public float RefAngle, MinAngle, MaxAngle, InvKAng;
        public float PM00, PM01, PM11; // -0.7 * M for position projection
        public float _pad0, _pad1, _pad2;
    }

    // Active angle-limit record (only populated for the 0..2 joints at a limit)
    private struct ActiveLimit
    {
        public int Parent, Child, JointIndex;
        public float InvKAng, InvIA, InvIB;
        public float LimitMin, LimitMax, LimitImp;
    }

    // 16-byte (power-of-2, single shift indexing!) hot velocity state: 12 segments = 192 bytes (3 cache lines)
    private struct BodyVel
    {
        public float VX, VY, Omega, _pad;
    }

    // 32-byte (power-of-2, single shift indexing!) hot position state: 12 segments = 384 bytes (6 cache lines)
    private struct BodyPos
    {
        public float X, Y, Angle, Cos, Sin, InvMass, InvInertia, _pad;
    }

    // 32-byte (power-of-2) read-only per-segment collision geometry
    private struct BodyGeom
    {
        public float HalfLength, StartRadius, EndRadius, Friction;
        public int ContactGroup;
        public byte Flags; // bit 0 = FallOnGround, bit 1 = IsFoot
        public byte _p0, _p1, _p2;
        public float _pad0, _pad1;
    }

    private readonly RagdollSegment[] _segments = new RagdollSegment[maxSegments];
    private readonly RagdollSegment[] _initial = new RagdollSegment[maxSegments];
    private readonly RagdollSegment[] _previous = new RagdollSegment[maxSegments];
    private readonly RagdollSegment[] _pose = new RagdollSegment[maxSegments];
    private readonly RagdollJoint[] _joints = new RagdollJoint[maxJoints];
    private readonly RagdollDrive[] _drives = new RagdollDrive[maxDrives];
    private readonly GroundContact[] _contacts = new GroundContact[maxSegments * 2];
    private readonly Vector2[] _contactImpulses = new Vector2[maxSegments * 2]; // normal and tangent of the last step per point, a good first guess for the next
    private readonly Vector2[] _contactPoints = new Vector2[maxSegments * 2]; // before the step moved them
    private readonly byte[] _contactIsFoot = new byte[maxSegments * 2];
    private readonly BodyVel[] _vels = new BodyVel[maxSegments];
    private readonly BodyPos[] _pos = new BodyPos[maxSegments];
    private readonly BodyGeom[] _geom = new BodyGeom[maxSegments];
    private readonly JointRev[] _jRev = new JointRev[maxJoints];
    private readonly JointMotor[] _jMotor = new JointMotor[maxJoints];
    private readonly JointPos[] _jPos = new JointPos[maxJoints];
    private readonly ActiveLimit[] _activeLimits = new ActiveLimit[maxJoints];
    private readonly float[] _contactSignal = new float[4];

    private int _segmentCount, _jointCount, _driveCount, _contactCount, _activeLimitCount, _steps;
    private float _startX, _initialTorsoAngle, _initialTorsoHeight, _furthest, _furthestAt;
    private float _initialTorsoCos, _initialTorsoSin;
    private float _uprightSum, _energySum, _roughnessSum;

    public Span<RagdollSegment> Segments => _segments.AsSpan(0, _segmentCount);

    /// <summary>The segments as last placed between two steps by <see cref="Interpolate"/>, for drawing.</summary>
    public ReadOnlySpan<RagdollSegment> Pose => _pose.AsSpan(0, _segmentCount);

    public Span<RagdollJoint> Joints => _joints.AsSpan(0, _jointCount);
    public Span<RagdollDrive> Drives => _drives.AsSpan(0, _driveCount);

    public Ground Ground { get; set; } = Ground.Flat;
    public float StepSize => TimeStep;
    public float Gravity { get; set; } = 9.8f;
    public float Duration { get; set; } = 10f;
    public float StallTime { get; set; } = 3.5f;
    public float StallDistance { get; set; } = 0.1f; // to cover within the stall time
    public float FinishLine { get; set; } = float.PositiveInfinity;
    public float MaxTilt { get; set; } = 1.25f; // radians (~72 deg) from neutral torso pitch
    public float MinTorsoRatio { get; set; } = 0.38f; // fall if torso drops below this fraction of initial height

    // Global controller parameters
    public float Frequency { get; set; } = 1.5f;
    public float LeanAngle { get; set; }
    public int SpeciesId { get; set; }

    // Metrics
    public float Time => _steps * TimeStep;
    public float Distance { get; private set; }

    /// <summary>Distance that counts only as far as the creature kept its natural height and pitch while covering it.</summary>
    public float Progress { get; private set; }

    public float Sliding { get; private set; }
    public float Airborne { get; private set; }
    public float MeanEnergy => _steps > 0 ? _energySum / _steps : 0;

    /// <summary>Mean square rate of change of the muscle torques, as shares of the maximum per 1/10 s: high when it jerks.</summary>
    public float MeanRoughness => _steps > 0 ? _roughnessSum / _steps : 0;

    public float MeanUpright => _steps > 0 ? _uprightSum / _steps : 0;
    public bool Fell { get; private set; }
    public bool Finished { get; private set; }

    public float TorsoPitch => _segmentCount > 0 ? _pos[0].Angle - _initialTorsoAngle : 0;

    public void Clear()
    {
        _segmentCount = _jointCount = _driveCount = 0;
    }

    /// <summary>Adds a rigid capsule segment defined by its two world-space endpoints.</summary>
    public int AddSegment(
        Vector2 start, Vector2 end, float startRadius, float endRadius, float mass,
        SegmentKind kind, SegmentLayer layer = SegmentLayer.Body,
        float friction = 1.0f, bool fallOnGround = false, bool isFoot = false, int contactGroup = -1)
    {
        var diff = end - start;
        float length = diff.Length();
        float halfL = length * 0.5f;
        float angle = length > 1e-5f ? MathF.Atan2(diff.Y, diff.X) : 0;
        float avgR = (startRadius + endRadius) * 0.5f;
        float inertia = MathF.Max(0.004f, mass * (length * length / 12f + avgR * avgR * 0.35f));

        int index = _segmentCount++;
        _segments[index] = new RagdollSegment
        {
            Position = (start + end) * 0.5f,
            Angle = angle,
            HalfLength = halfL,
            StartRadius = startRadius,
            EndRadius = endRadius,
            Mass = mass,
            InvMass = 1f / mass,
            Inertia = inertia,
            InvInertia = 1f / inertia,
            Friction = friction,
            Kind = kind,
            Layer = layer,
            ContactGroup = contactGroup,
            FallOnGround = fallOnGround,
            IsFoot = isFoot,
        };
        return index;
    }

    /// <summary>Connects parent and child segments at a shared world-space pivot.</summary>
    public int AddJoint(
        int parent, int child, Vector2 worldPivot,
        float minAngle, float maxAngle, float maxTorque, float maxSpeed = 14f,
        int driveIndex = -1, float phaseOffset = 0, int ownContactGroup = 0, int otherContactGroup = 1,
        float stiffness = 0, float stabilize = 0)
    {
        ref readonly var p = ref _segments[parent];
        ref readonly var c = ref _segments[child];
        if (stiffness == 0) stiffness = maxTorque * 2.5f; // full torque at an error of 0.4 rad
        int index = _jointCount++;
        _joints[index] = new RagdollJoint
        {
            Parent = parent,
            Child = child,
            LocalParent = ToLocal(in p, worldPivot),
            LocalChild = ToLocal(in c, worldPivot),
            RefAngle = c.Angle - p.Angle,
            MinAngle = minAngle,
            MaxAngle = maxAngle,
            MaxTorque = maxTorque,
            Stiffness = stiffness,
            Damping = stiffness * 0.05f,
            Stabilize = stabilize,
            IsLeg = c.Kind is SegmentKind.UpperLeg or SegmentKind.LowerLeg or SegmentKind.Foot,
            ParentRestAngle = p.Angle,
            MaxSpeed = maxSpeed,
            InvMassSum = p.InvMass + c.InvMass,
            InvKAng = 1f / (p.InvInertia + c.InvInertia),
            DriveIndex = driveIndex,
            PhaseOffset = phaseOffset,
            OwnContactGroup = ownContactGroup,
            OtherContactGroup = otherContactGroup,
        };
        return index;
    }

    public void SetDrives(ReadOnlySpan<RagdollDrive> drives)
    {
        _driveCount = drives.Length;
        drives.CopyTo(_drives);
    }

    /// <summary>Places the assembled creature right onto the ground and snapshots its starting pose.</summary>
    public void Place()
    {
        bool flat = Ground.IsFlat;
        float lift = float.NegativeInfinity;
        for (int i = 0; i < _segmentCount; i++)
        {
            ref readonly var s = ref _segments[i];
            var a = s.StartPoint;
            var b = s.EndPoint;
            float ga = flat ? 0 : Ground.Height(a.X);
            float gb = flat ? 0 : Ground.Height(b.X);
            lift = MathF.Max(lift, ga + s.StartRadius - a.Y);
            lift = MathF.Max(lift, gb + s.EndRadius - b.Y);
        }
        for (int i = 0; i < _segmentCount; i++)
        {
            ref var s = ref _segments[i];
            s.Position.Y += lift + 0.005f;
            _geom[i] = new BodyGeom
            {
                HalfLength = s.HalfLength,
                StartRadius = s.StartRadius,
                EndRadius = s.EndRadius,
                Friction = s.Friction,
                ContactGroup = s.ContactGroup,
                Flags = (byte)((s.FallOnGround ? 1 : 0) | (s.IsFoot ? 2 : 0)),
            };
        }
        _initialTorsoAngle = _segments[0].Angle;
        (_initialTorsoSin, _initialTorsoCos) = MathF.SinCos(_initialTorsoAngle);
        _initialTorsoHeight = _segments[0].Position.Y - (flat ? 0 : Ground.Height(_segments[0].Position.X));

        // Reorder joints so consecutive joints rarely share Parent/Child, letting out-of-order CPUs overlap iterations
        OrderJointsForILP();

        // Precompute constant CPG trig offsets & static solver fields once
        const float twoPi = 2f * MathF.PI;
        for (int i = 0; i < _jointCount; i++)
        {
            ref var j = ref _joints[i];
            ref readonly var sa = ref _segments[j.Parent];
            ref readonly var sb = ref _segments[j.Child];

            _jRev[i] = new JointRev
            {
                Parent = j.Parent,
                Child = j.Child,
                InvMA = sa.InvMass,
                InvIA = sa.InvInertia,
                InvMB = sb.InvMass,
                InvIB = sb.InvInertia,
            };
            // An implicit spring-damper is stable at any stiffness: it only softens the velocity constraint by gamma.
            float gamma = 1f / (TimeStep * (j.Damping + TimeStep * j.Stiffness));
            float softInvK = 1f / (sa.InvInertia + sb.InvInertia + gamma);
            _jMotor[i] = new JointMotor
            {
                Parent = (ushort)j.Parent,
                Child = (ushort)j.Child,
                Decay = 1f - softInvK * gamma,
                InvKAng = softInvK,
                MaxMotorImp = j.MaxTorque * TimeStep,
                InvIA = sa.InvInertia,
                InvIB = sb.InvInertia,
            };
            _jPos[i] = new JointPos
            {
                Parent = j.Parent,
                Child = j.Child,
                LocalPX = j.LocalParent.X,
                LocalPY = j.LocalParent.Y,
                LocalCX = j.LocalChild.X,
                LocalCY = j.LocalChild.Y,
                RefAngle = j.RefAngle,
                MinAngle = j.MinAngle,
                MaxAngle = j.MaxAngle,
                InvKAng = j.InvKAng,
            };

            if (j.DriveIndex < 0 || j.DriveIndex >= _driveCount) continue;
            ref readonly var d = ref _drives[j.DriveIndex];
            var (s1, c1) = MathF.SinCos(twoPi * (j.PhaseOffset + d.Phase));
            var (s2, c2) = MathF.SinCos(twoPi * (2f * j.PhaseOffset + d.HarmonicPhase));
            (j.SinPhase1, j.CosPhase1, j.SinPhase2, j.CosPhase2) = (s1, c1, s2, c2);
        }

        Segments.CopyTo(_initial);
        Restart();
    }

    private void OrderJointsForILP()
    {
        int n = _jointCount;
        int lastA = -1, lastB = -1;
        for (int i = 0; i < n; i++)
        {
            int best = i;
            for (int k = i; k < n; k++)
            {
                int pa = _joints[k].Parent, pb = _joints[k].Child;
                if (pa != lastA && pa != lastB && pb != lastA && pb != lastB)
                {
                    best = k;
                    break;
                }
            }
            if (best != i) (_joints[i], _joints[best]) = (_joints[best], _joints[i]);
            lastA = _joints[i].Parent;
            lastB = _joints[i].Child;
        }
    }

    public void Restart()
    {
        _initial.AsSpan(0, _segmentCount).CopyTo(_segments);
        for (int i = 0; i < _segmentCount; i++)
        {
            ref readonly var s = ref _segments[i];
            var (sin, cos) = MathF.SinCos(s.Angle);
            _pos[i] = new BodyPos
            {
                X = s.Position.X,
                Y = s.Position.Y,
                Angle = s.Angle,
                Cos = cos,
                Sin = sin,
                InvMass = s.InvMass,
                InvInertia = s.InvInertia,
            };
            _vels[i] = new BodyVel
            {
                VX = s.Velocity.X,
                VY = s.Velocity.Y,
                Omega = s.Omega,
            };
        }
        for (int i = 0; i < _jointCount; i++)
        {
            _joints[i].MotorImpulse = 0;
            _joints[i].LimitImpulse = 0;
            _joints[i].PointImpulse = Vector2.Zero;
            _joints[i].TargetAngle = 0;
            _joints[i].TargetSpeed = 0;
            _joints[i].Effort = 0;
        }
        Array.Clear(_contactSignal);
        Array.Clear(_contactImpulses);
        _steps = 0;
        _startX = CenterX();
        (Distance, Progress, Sliding, Airborne, _furthest, _furthestAt, _uprightSum, _energySum, _roughnessSum, Fell, Finished) =
            (0, 0, 0, 0, 0, 0, 0, 0, 0, false, false);
        Segments.CopyTo(_previous);
        Segments.CopyTo(_pose);
    }

    /// <summary>Runs the full episode without per-step sync to <see cref="Segments"/>; syncs once at the end.</summary>
    public void RunToEnd()
    {
        bool flat = Ground.IsFlat;
        while (!Finished) StepCore(flat, syncSegments: false);
        SyncToSegments();
    }

    public float CenterX() => _segmentCount > 0 ? _pos[0].X : 0;

    public void Step()
    {
        Segments.CopyTo(_previous); // also when finished, so that the pose comes to rest
        if (Finished) return;
        StepCore(Ground.IsFlat, syncSegments: true);
    }

    public void Interpolate(float fraction)
    {
        for (int i = 0; i < _segmentCount; i++)
        {
            ref readonly var from = ref _previous[i];
            ref readonly var to = ref _segments[i];
            _pose[i] = to;
            _pose[i].Position = Vector2.Lerp(from.Position, to.Position, fraction);
            _pose[i].Angle = from.Angle + (to.Angle - from.Angle) * fraction;
        }
    }

    private void StepCore(bool flat, bool syncSegments)
    {
        UpdateTargets();
        StepSetupAndContacts(flat, syncSegments, out bool anyTouch, out bool fallTouch);
        PrepareJoints();
        if (flat)
        {
            SolveVelocitiesFlat();
            FinishVelocitiesAndIntegrate(flat: true);
            SolvePositionsFlat();
        }
        else
        {
            SolveVelocitiesGeneral();
            FinishVelocitiesAndIntegrate(flat: false);
            SolvePositionsGeneral();
        }
        MeasureSliding();
        if (syncSegments) SyncToSegments();
        UpdateMetrics(flat, anyTouch, fallTouch);
    }

    private unsafe void SyncToSegments()
    {
        int n = _segmentCount;
        fixed (BodyPos* pos = _pos)
        fixed (BodyVel* vels = _vels)
        fixed (RagdollSegment* segments = _segments)
        {
            for (int i = 0; i < n; i++)
            {
                BodyPos* p = pos + i;
                BodyVel* v = vels + i;
                RagdollSegment* s = segments + i;
                s->Position = new(p->X, p->Y);
                s->Velocity = new(v->VX, v->VY);
                s->Angle = p->Angle;
                s->Omega = v->Omega;
            }
        }
    }

    private unsafe void StepSetupAndContacts(bool flat, bool syncTouching, out bool anyTouch, out bool fallTouch)
    {
        int segCount = _segmentCount;
        const float linDamp = 1f - LinearDrag * TimeStep;
        const float angDamp = 1f - AngularDrag * TimeStep;
        float gravStep = Gravity * TimeStep;

        int contactCount = 0;
        anyTouch = false;
        int groupTouchMask = 0;
        fallTouch = false;

        fixed (BodyGeom* geom = _geom)
        fixed (BodyPos* pos = _pos)
        fixed (BodyVel* vels = _vels)
        fixed (GroundContact* contacts = _contacts)
        fixed (byte* contactIsFoot = _contactIsFoot)
        fixed (RagdollSegment* segments = _segments)
        {
            for (int i = 0; i < segCount; i++)
            {
                BodyGeom* g = geom + i;
                BodyPos* p = pos + i;
                BodyVel* v = vels + i;
                v->VX *= linDamp;
                v->VY = (v->VY - gravStep) * linDamp;
                v->Omega *= angDamp;

                float halfL = g->HalfLength;
                float hx = p->Cos * halfL, hy = p->Sin * halfL;
                bool touching = false;
                byte isFoot = (byte)((g->Flags >> 1) & 1);

                if (flat)
                {
                    float py = p->Y;
                    if (py - hy < g->StartRadius)
                    {
                        float ox = -hx, oy = -hy;
                        GroundContact* c = contacts + contactCount;
                        contactIsFoot[contactCount++] = isFoot;
                        c->Segment = (ushort)i;
                        c->Point = (ushort)(2 * i);
                        c->OffsetX = ox;
                        c->OffsetY = oy;
                        c->InvMass = p->InvMass;
                        c->InvInertia = p->InvInertia;
                        WarmStart(c, v, 0f, 1f);
                        c->InvMassN = 1f / MathF.FusedMultiplyAdd(ox * ox, p->InvInertia, p->InvMass);
                        c->InvMassT = 1f / MathF.FusedMultiplyAdd(oy * oy, p->InvInertia, p->InvMass);
                        c->Friction = g->Friction;
                        c->HalfLenSigned = -halfL;
                        c->Radius = g->StartRadius;
                        touching = true;
                    }
                    if (halfL > 1e-4f && py + hy < g->EndRadius)
                    {
                        GroundContact* c = contacts + contactCount;
                        contactIsFoot[contactCount++] = isFoot;
                        c->Segment = (ushort)i;
                        c->Point = (ushort)(2 * i + 1);
                        c->OffsetX = hx;
                        c->OffsetY = hy;
                        c->InvMass = p->InvMass;
                        c->InvInertia = p->InvInertia;
                        WarmStart(c, v, 0f, 1f);
                        c->InvMassN = 1f / MathF.FusedMultiplyAdd(hx * hx, p->InvInertia, p->InvMass);
                        c->InvMassT = 1f / MathF.FusedMultiplyAdd(hy * hy, p->InvInertia, p->InvMass);
                        c->Friction = g->Friction;
                        c->HalfLenSigned = halfL;
                        c->Radius = g->EndRadius;
                        touching = true;
                    }
                }
                else
                {
                    if (AddEndpointContact(i, p, v, g, ref contactCount, new(-hx, -hy), g->StartRadius, isFoot, isEnd: false))
                        touching = true;
                    if (halfL > 1e-4f && AddEndpointContact(i, p, v, g, ref contactCount, new(hx, hy), g->EndRadius, isFoot, isEnd: true))
                        touching = true;
                }

                if (syncTouching) segments[i].Touching = touching;
                if (touching)
                {
                    anyTouch = true;
                    int cg = g->ContactGroup;
                    if ((uint)cg < 4u) groupTouchMask |= 1 << cg;
                    if ((g->Flags & 1) != 0) fallTouch = true;
                }
            }
        }
        _contactCount = contactCount;

        var contactSignal = _contactSignal;
        for (int g = 0; g < 4; g++)
        {
            float target = (groupTouchMask & (1 << g)) != 0 ? 1f : 0f;
            contactSignal[g] += (target - contactSignal[g]) * (TimeStep / ContactLag);
        }
    }

    private unsafe void PrepareJoints()
    {
        int jointCount = _jointCount;
        int limitCount = 0;

        fixed (RagdollJoint* joints = _joints)
        fixed (BodyPos* pos = _pos)
        fixed (BodyVel* vels = _vels)
        fixed (JointRev* jRev = _jRev)
        fixed (JointMotor* jMotor = _jMotor)
        fixed (JointPos* jPos = _jPos)
        fixed (ActiveLimit* activeLimits = _activeLimits)
        {
            for (int i = 0; i < jointCount; i++)
            {
                RagdollJoint* j = joints + i;
                int pa = j->Parent, pb = j->Child;
                BodyPos* posA = pos + pa;
                BodyPos* posB = pos + pb;

                float lpx = j->LocalParent.X, lpy = j->LocalParent.Y;
                float lcx = j->LocalChild.X, lcy = j->LocalChild.Y;
                float rAX = MathF.FusedMultiplyAdd(lpx, posA->Cos, -lpy * posA->Sin);
                float rAY = MathF.FusedMultiplyAdd(lpx, posA->Sin, lpy * posA->Cos);
                float rBX = MathF.FusedMultiplyAdd(lcx, posB->Cos, -lcy * posB->Sin);
                float rBY = MathF.FusedMultiplyAdd(lcx, posB->Sin, lcy * posB->Cos);

                float invIA = posA->InvInertia, invIB = posB->InvInertia;
                float invM = j->InvMassSum;
                float k00 = MathF.FusedMultiplyAdd(invIB, rBY * rBY, MathF.FusedMultiplyAdd(invIA, rAY * rAY, invM));
                float k01 = -MathF.FusedMultiplyAdd(invIB, rBX * rBY, invIA * rAX * rAY);
                float k11 = MathF.FusedMultiplyAdd(invIB, rBX * rBX, MathF.FusedMultiplyAdd(invIA, rAX * rAX, invM));
                float det = MathF.FusedMultiplyAdd(k00, k11, -k01 * k01);
                float negInvDet = det > 1e-12f ? -1f / det : 0f;

                float negM00 = k11 * negInvDet;
                float negM01 = -k01 * negInvDet;
                float negM11 = k00 * negInvDet;

                float theta = (posB->Angle - posA->Angle) - j->RefAngle;
                // Damping acts on the speed relative to the target, so that following it costs no torque.
                float tOmega = MathF.FusedMultiplyAdd(j->TargetAngle - theta, j->Stiffness / (j->Damping + TimeStep * j->Stiffness), j->TargetSpeed);
                if (theta < j->MinAngle)
                {
                    ActiveLimit* al = activeLimits + limitCount++;
                    al->Parent = pa;
                    al->Child = pb;
                    al->JointIndex = i;
                    al->InvKAng = j->InvKAng;
                    al->InvIA = invIA;
                    al->InvIB = invIB;
                    al->LimitMin = 0f;
                    al->LimitMax = float.PositiveInfinity;
                    al->LimitImp = 0f;
                }
                else if (theta > j->MaxAngle)
                {
                    ActiveLimit* al = activeLimits + limitCount++;
                    al->Parent = pa;
                    al->Child = pb;
                    al->JointIndex = i;
                    al->InvKAng = j->InvKAng;
                    al->InvIA = invIA;
                    al->InvIB = invIB;
                    al->LimitMin = float.NegativeInfinity;
                    al->LimitMax = 0f;
                    al->LimitImp = 0f;
                }

                float px = j->PointImpulse.X;
                float py = j->PointImpulse.Y;
                float motor = j->MotorImpulse;

                BodyVel* va = vels + pa;
                BodyVel* vb = vels + pb;
                va->VX = MathF.FusedMultiplyAdd(-px, posA->InvMass, va->VX);
                va->VY = MathF.FusedMultiplyAdd(-py, posA->InvMass, va->VY);
                va->Omega = MathF.FusedMultiplyAdd(-MathF.FusedMultiplyAdd(rAX, py, -rAY * px) - motor, invIA, va->Omega);
                vb->VX = MathF.FusedMultiplyAdd(px, posB->InvMass, vb->VX);
                vb->VY = MathF.FusedMultiplyAdd(py, posB->InvMass, vb->VY);
                vb->Omega = MathF.FusedMultiplyAdd(MathF.FusedMultiplyAdd(rBX, py, -rBY * px) + motor, invIB, vb->Omega);

                JointRev* jr = jRev + i;
                jr->RAX = rAX;
                jr->RAY = rAY;
                jr->RBX = rBX;
                jr->RBY = rBY;
                jr->NegM00 = negM00;
                jr->NegM01 = negM01;
                jr->NegM11 = negM11;
                jr->PointImpX = px;
                jr->PointImpY = py;

                JointMotor* jm = jMotor + i;
                jm->TargetOmega = tOmega;
                jm->MotorImp = motor;

                JointPos* jp = jPos + i;
                jp->PM00 = 0.8f * negM00;
                jp->PM01 = 0.8f * negM01;
                jp->PM11 = 0.8f * negM11;
            }
        }
        _activeLimitCount = limitCount;
    }

    private unsafe void SolveVelocitiesFlat()
    {
        int jointCount = _jointCount;
        int contactCount = _contactCount;
        int limitCount = _activeLimitCount;

        fixed (JointRev* jRevBase = _jRev)
        fixed (JointMotor* jMotBase = _jMotor)
        fixed (BodyVel* vels = _vels)
        fixed (GroundContact* contactsBase = _contacts)
        fixed (ActiveLimit* limitsBase = _activeLimits)
        {
            JointRev* jrEnd = jRevBase + jointCount;
            JointMotor* jmEnd = jMotBase + jointCount;
            GroundContact* cEnd = contactsBase + contactCount;
            ActiveLimit* alEnd = limitsBase + limitCount;

            for (int iter = 0; iter < VelocityIterations; iter++)
            {
                // 1. Active angle limits (typically 0..2 joints)
                for (ActiveLimit* al = limitsBase; al < alEnd; al++)
                {
                    BodyVel* va = vels + al->Parent;
                    BodyVel* vb = vels + al->Child;
                    float oldL = al->LimitImp;
                    float newL = ClampFast(MathF.FusedMultiplyAdd(-(vb->Omega - va->Omega), al->InvKAng, oldL), al->LimitMin, al->LimitMax);
                    al->LimitImp = newL;
                    float dJl = newL - oldL;
                    va->Omega = MathF.FusedMultiplyAdd(-dJl, al->InvIA, va->Omega);
                    vb->Omega = MathF.FusedMultiplyAdd(dJl, al->InvIB, vb->Omega);
                }

                // 2. Decoupled PD Motor sweep (32B struct, only Omega, branchless SSE clamp)
                for (JointMotor* jm = jMotBase; jm < jmEnd; jm++)
                {
                    BodyVel* va = vels + jm->Parent;
                    BodyVel* vb = vels + jm->Child;
                    float vaW = va->Omega, vbW = vb->Omega;
                    float maxM = jm->MaxMotorImp;
                    float oldM = jm->MotorImp;
                    float newM = ClampFast(MathF.FusedMultiplyAdd(jm->TargetOmega - (vbW - vaW), jm->InvKAng, oldM * jm->Decay), -maxM, maxM);
                    jm->MotorImp = newM;
                    float dJm = newM - oldM;
                    va->Omega = MathF.FusedMultiplyAdd(-dJm, jm->InvIA, vaW);
                    vb->Omega = MathF.FusedMultiplyAdd(dJm, jm->InvIB, vbW);
                }

                // 3. Decoupled Revolute point-to-point sweep (64B struct, 16B BodyVel, zero spills)
                for (JointRev* jr = jRevBase; jr < jrEnd; jr++)
                {
                    BodyVel* va = vels + jr->Parent;
                    BodyVel* vb = vels + jr->Child;

                    float vaX = va->VX, vaY = va->VY, vaW = va->Omega;
                    float vbX = vb->VX, vbY = vb->VY, vbW = vb->Omega;
                    float rAX = jr->RAX, rAY = jr->RAY, rBX = jr->RBX, rBY = jr->RBY;

                    float vRelX = MathF.FusedMultiplyAdd(-vbW, rBY, vbX) - MathF.FusedMultiplyAdd(-vaW, rAY, vaX);
                    float vRelY = MathF.FusedMultiplyAdd(vbW, rBX, vbY) - MathF.FusedMultiplyAdd(vaW, rAX, vaY);
                    float impX = MathF.FusedMultiplyAdd(jr->NegM00, vRelX, jr->NegM01 * vRelY);
                    float impY = MathF.FusedMultiplyAdd(jr->NegM01, vRelX, jr->NegM11 * vRelY);

                    jr->PointImpX += impX;
                    jr->PointImpY += impY;

                    va->VX = MathF.FusedMultiplyAdd(-impX, jr->InvMA, vaX);
                    va->VY = MathF.FusedMultiplyAdd(-impY, jr->InvMA, vaY);
                    va->Omega = MathF.FusedMultiplyAdd(-MathF.FusedMultiplyAdd(rAX, impY, -rAY * impX), jr->InvIA, vaW);
                    vb->VX = MathF.FusedMultiplyAdd(impX, jr->InvMB, vbX);
                    vb->VY = MathF.FusedMultiplyAdd(impY, jr->InvMB, vbY);
                    vb->Omega = MathF.FusedMultiplyAdd(MathF.FusedMultiplyAdd(rBX, impY, -rBY * impX), jr->InvIB, vbW);
                }

                // 4. Flat-ground contacts (normal + Coulomb friction, branchless SSE)
                for (GroundContact* c = contactsBase; c < cEnd; c++)
                {
                    BodyVel* vs = vels + c->Segment;
                    float vx = vs->VX, vy = vs->VY, w = vs->Omega;
                    float invM = c->InvMass, invI = c->InvInertia;
                    float ox = c->OffsetX, oy = c->OffsetY;

                    float vn = MathF.FusedMultiplyAdd(w, ox, vy);
                    float oldN = c->NormalImpulse;
                    float newN = MaxFast(0f, MathF.FusedMultiplyAdd(-vn, c->InvMassN, oldN));
                    c->NormalImpulse = newN;
                    float dJn = newN - oldN;
                    vy = MathF.FusedMultiplyAdd(dJn, invM, vy);
                    w = MathF.FusedMultiplyAdd(ox * dJn, invI, w);

                    float vt = MathF.FusedMultiplyAdd(-w, oy, vx);
                    float maxF = c->Friction * newN;
                    float oldT = c->TangentImpulse;
                    float newT = ClampFast(MathF.FusedMultiplyAdd(-vt, c->InvMassT, oldT), -maxF, maxF);
                    c->TangentImpulse = newT;
                    float dJt = newT - oldT;

                    vs->VX = MathF.FusedMultiplyAdd(dJt, invM, vx);
                    vs->VY = vy;
                    vs->Omega = MathF.FusedMultiplyAdd(-oy * dJt, invI, w);
                }
            }
        }
    }

    private unsafe void SolveVelocitiesGeneral()
    {
        int jointCount = _jointCount;
        int contactCount = _contactCount;
        int limitCount = _activeLimitCount;

        fixed (JointRev* jRevBase = _jRev)
        fixed (JointMotor* jMotBase = _jMotor)
        fixed (BodyVel* vels = _vels)
        fixed (GroundContact* contactsBase = _contacts)
        fixed (ActiveLimit* limitsBase = _activeLimits)
        {
            JointRev* jrEnd = jRevBase + jointCount;
            JointMotor* jmEnd = jMotBase + jointCount;
            GroundContact* cEnd = contactsBase + contactCount;
            ActiveLimit* alEnd = limitsBase + limitCount;

            for (int iter = 0; iter < VelocityIterations; iter++)
            {
                for (ActiveLimit* al = limitsBase; al < alEnd; al++)
                {
                    BodyVel* va = vels + al->Parent;
                    BodyVel* vb = vels + al->Child;
                    float oldL = al->LimitImp;
                    float newL = ClampFast(MathF.FusedMultiplyAdd(-(vb->Omega - va->Omega), al->InvKAng, oldL), al->LimitMin, al->LimitMax);
                    al->LimitImp = newL;
                    float dJl = newL - oldL;
                    va->Omega = MathF.FusedMultiplyAdd(-dJl, al->InvIA, va->Omega);
                    vb->Omega = MathF.FusedMultiplyAdd(dJl, al->InvIB, vb->Omega);
                }

                for (JointMotor* jm = jMotBase; jm < jmEnd; jm++)
                {
                    BodyVel* va = vels + jm->Parent;
                    BodyVel* vb = vels + jm->Child;
                    float vaW = va->Omega, vbW = vb->Omega;
                    float maxM = jm->MaxMotorImp;
                    float oldM = jm->MotorImp;
                    float newM = ClampFast(MathF.FusedMultiplyAdd(jm->TargetOmega - (vbW - vaW), jm->InvKAng, oldM * jm->Decay), -maxM, maxM);
                    jm->MotorImp = newM;
                    float dJm = newM - oldM;
                    va->Omega = MathF.FusedMultiplyAdd(-dJm, jm->InvIA, vaW);
                    vb->Omega = MathF.FusedMultiplyAdd(dJm, jm->InvIB, vbW);
                }

                for (JointRev* jr = jRevBase; jr < jrEnd; jr++)
                {
                    BodyVel* va = vels + jr->Parent;
                    BodyVel* vb = vels + jr->Child;
                    float vaX = va->VX, vaY = va->VY, vaW = va->Omega;
                    float vbX = vb->VX, vbY = vb->VY, vbW = vb->Omega;
                    float rAX = jr->RAX, rAY = jr->RAY, rBX = jr->RBX, rBY = jr->RBY;
                    float vRelX = MathF.FusedMultiplyAdd(-vbW, rBY, vbX) - MathF.FusedMultiplyAdd(-vaW, rAY, vaX);
                    float vRelY = MathF.FusedMultiplyAdd(vbW, rBX, vbY) - MathF.FusedMultiplyAdd(vaW, rAX, vaY);
                    float impX = MathF.FusedMultiplyAdd(jr->NegM00, vRelX, jr->NegM01 * vRelY);
                    float impY = MathF.FusedMultiplyAdd(jr->NegM01, vRelX, jr->NegM11 * vRelY);
                    jr->PointImpX += impX;
                    jr->PointImpY += impY;
                    va->VX = MathF.FusedMultiplyAdd(-impX, jr->InvMA, vaX);
                    va->VY = MathF.FusedMultiplyAdd(-impY, jr->InvMA, vaY);
                    va->Omega = MathF.FusedMultiplyAdd(-MathF.FusedMultiplyAdd(rAX, impY, -rAY * impX), jr->InvIA, vaW);
                    vb->VX = MathF.FusedMultiplyAdd(impX, jr->InvMB, vbX);
                    vb->VY = MathF.FusedMultiplyAdd(impY, jr->InvMB, vbY);
                    vb->Omega = MathF.FusedMultiplyAdd(MathF.FusedMultiplyAdd(rBX, impY, -rBY * impX), jr->InvIB, vbW);
                }

                for (GroundContact* c = contactsBase; c < cEnd; c++)
                {
                    BodyVel* vs = vels + c->Segment;
                    float ox = c->OffsetX, oy = c->OffsetY;
                    float vpx = vs->VX - vs->Omega * oy;
                    float vpy = vs->VY + vs->Omega * ox;
                    float vn = vpx * c->NormalX + vpy * c->NormalY;
                    float oldN = c->NormalImpulse;
                    float newN = MaxFast(0f, oldN - vn * c->InvMassN);
                    c->NormalImpulse = newN;
                    float dJn = newN - oldN;
                    float jnx = c->NormalX * dJn, jny = c->NormalY * dJn;
                    vs->VX += jnx * c->InvMass;
                    vs->VY += jny * c->InvMass;
                    vs->Omega += (ox * jny - oy * jnx) * c->InvInertia;

                    vpx = vs->VX - vs->Omega * oy;
                    vpy = vs->VY + vs->Omega * ox;
                    float vt = vpx * c->TangentX + vpy * c->TangentY;
                    float maxF = c->Friction * newN;
                    float oldT = c->TangentImpulse;
                    float newT = ClampFast(oldT - vt * c->InvMassT, -maxF, maxF);
                    c->TangentImpulse = newT;
                    float dJt = newT - oldT;
                    float jtx = c->TangentX * dJt, jty = c->TangentY * dJt;
                    vs->VX += jtx * c->InvMass;
                    vs->VY += jty * c->InvMass;
                    vs->Omega += (ox * jty - oy * jtx) * c->InvInertia;
                }
            }
        }
    }

    private unsafe void FinishVelocitiesAndIntegrate(bool flat)
    {
        int jointCount = _jointCount;
        int contactCount = _contactCount;
        int segCount = _segmentCount;
        bool exactSinCos = (_steps & 63) == 63;

        float stepEnergy = 0, stepRoughness = 0;
        int actuated = 0;

        fixed (RagdollJoint* joints = _joints)
        fixed (JointRev* jRev = _jRev)
        fixed (JointMotor* jMot = _jMotor)
        fixed (GroundContact* contacts = _contacts)
        fixed (BodyVel* vels = _vels)
        fixed (BodyPos* pos = _pos)
        {
            for (int i = 0; i < jointCount; i++)
            {
                RagdollJoint* j = joints + i;
                JointRev* jr = jRev + i;
                JointMotor* jm = jMot + i;
                j->PointImpulse = new(jr->PointImpX, jr->PointImpY);
                j->MotorImpulse = jm->MotorImp;
                if (j->DriveIndex >= 0 && jm->MaxMotorImp > 0)
                {
                    float e = jm->MotorImp / jm->MaxMotorImp;
                    float de = e - j->Effort;
                    j->Effort = e;
                    stepEnergy = MathF.FusedMultiplyAdd(e, e, stepEnergy);
                    stepRoughness = MathF.FusedMultiplyAdd(de, de, stepRoughness);
                    actuated++;
                }
            }
            if (actuated > 0)
            {
                const float perTenth = 0.1f / TimeStep;
                _energySum += stepEnergy / actuated;
                _roughnessSum += stepRoughness * (perTenth * perTenth) / actuated;
            }

            _contactImpulses.AsSpan(0, 2 * segCount).Clear();
            for (int i = 0; i < contactCount; i++)
            {
                GroundContact* c = contacts + i;
                _contactImpulses[c->Point] = new(c->NormalImpulse, c->TangentImpulse);
                BodyPos* p = pos + c->Segment;
                _contactPoints[i] = new(p->X + c->OffsetX, p->Y + c->OffsetY);
            }

            for (int i = 0; i < segCount; i++)
            {
                BodyVel* v = vels + i;
                BodyPos* p = pos + i;
                float dA = v->Omega * TimeStep;
                p->X = MathF.FusedMultiplyAdd(v->VX, TimeStep, p->X);
                p->Y = MathF.FusedMultiplyAdd(v->VY, TimeStep, p->Y);
                p->Angle += dA;
                if (exactSinCos)
                {
                    (p->Sin, p->Cos) = MathF.SinCos(p->Angle);
                }
                else
                {
                    // 4th-order Taylor rotation (exact to ~2e-7 for |dA| <= 0.12 rad; re-anchored every 64 steps)
                    float d2 = dA * dA;
                    float cd = MathF.FusedMultiplyAdd(d2, MathF.FusedMultiplyAdd(d2, 1f / 24f, -0.5f), 1f);
                    float sd = MathF.FusedMultiplyAdd(dA * d2, -1f / 6f, dA);
                    float oc = p->Cos, os = p->Sin;
                    p->Cos = MathF.FusedMultiplyAdd(oc, cd, -os * sd);
                    p->Sin = MathF.FusedMultiplyAdd(os, cd, oc * sd);
                }
            }
        }
    }

    private unsafe void SolvePositionsFlat()
    {
        int jointCount = _jointCount;
        int contactCount = _contactCount;

        fixed (JointPos* jPosBase = _jPos)
        fixed (BodyPos* pos = _pos)
        fixed (GroundContact* contactsBase = _contacts)
        {
            JointPos* jEnd = jPosBase + jointCount;
            GroundContact* cEnd = contactsBase + contactCount;

            for (int iter = 0; iter < PositionIterations; iter++)
            {
                for (JointPos* jp = jPosBase; jp < jEnd; jp++)
                {
                    BodyPos* a = pos + jp->Parent;
                    BodyPos* b = pos + jp->Child;

                    float aCos = a->Cos, aSin = a->Sin;
                    float bCos = b->Cos, bSin = b->Sin;
                    float rAX = MathF.FusedMultiplyAdd(jp->LocalPX, aCos, -jp->LocalPY * aSin);
                    float rAY = MathF.FusedMultiplyAdd(jp->LocalPX, aSin, jp->LocalPY * aCos);
                    float rBX = MathF.FusedMultiplyAdd(jp->LocalCX, bCos, -jp->LocalCY * bSin);
                    float rBY = MathF.FusedMultiplyAdd(jp->LocalCX, bSin, jp->LocalCY * bCos);

                    float errX = (b->X + rBX) - (a->X + rAX);
                    float errY = (b->Y + rBY) - (a->Y + rAY);
                    float corrX = MathF.FusedMultiplyAdd(jp->PM00, errX, jp->PM01 * errY);
                    float corrY = MathF.FusedMultiplyAdd(jp->PM01, errX, jp->PM11 * errY);

                    float invMA = a->InvMass, invIA = a->InvInertia;
                    float invMB = b->InvMass, invIB = b->InvInertia;
                    a->X = MathF.FusedMultiplyAdd(-corrX, invMA, a->X);
                    a->Y = MathF.FusedMultiplyAdd(-corrY, invMA, a->Y);
                    float dA = -MathF.FusedMultiplyAdd(rAX, corrY, -rAY * corrX) * invIA;

                    b->X = MathF.FusedMultiplyAdd(corrX, invMB, b->X);
                    b->Y = MathF.FusedMultiplyAdd(corrY, invMB, b->Y);
                    float dB = MathF.FusedMultiplyAdd(rBX, corrY, -rBY * corrX) * invIB;

                    // Combine position + angle-limit rotation into a single SpinSmall per body!
                    float angA = a->Angle + dA;
                    float angB = b->Angle + dB;
                    float theta = (angB - angA) - jp->RefAngle;
                    float angErr = ClampFast(theta, jp->MinAngle, jp->MaxAngle) - theta;
                    if (angErr != 0)
                    {
                        float p = angErr * 0.5f * jp->InvKAng;
                        float lA = -p * invIA;
                        float lB = p * invIB;
                        angA += lA;
                        angB += lB;
                        dA += lA;
                        dB += lB;
                    }
                    a->Angle = angA;
                    b->Angle = angB;
                    SpinSmall(a, aCos, aSin, dA);
                    SpinSmall(b, bCos, bSin, dB);
                }

                for (GroundContact* c = contactsBase; c < cEnd; c++)
                {
                    BodyPos* p = pos + c->Segment;
                    float pCos = p->Cos, pSin = p->Sin;
                    float ox = pCos * c->HalfLenSigned;
                    float oy = pSin * c->HalfLenSigned;
                    float depth = c->Radius - (p->Y + oy);
                    if (depth <= Slop) continue;
                    float pImp = (depth - Slop) * 0.65f * c->InvMassN;
                    p->Y = MathF.FusedMultiplyAdd(pImp, p->InvMass, p->Y);
                    float dAngle = ox * pImp * p->InvInertia;
                    p->Angle += dAngle;
                    SpinSmall(p, pCos, pSin, dAngle);
                }
            }
        }
    }

    private unsafe void SolvePositionsGeneral()
    {
        int jointCount = _jointCount;
        int contactCount = _contactCount;

        fixed (JointPos* jPosBase = _jPos)
        fixed (BodyPos* pos = _pos)
        fixed (GroundContact* contactsBase = _contacts)
        {
            JointPos* jEnd = jPosBase + jointCount;
            GroundContact* cEnd = contactsBase + contactCount;

            for (int iter = 0; iter < PositionIterations; iter++)
            {
                for (JointPos* jp = jPosBase; jp < jEnd; jp++)
                {
                    BodyPos* a = pos + jp->Parent;
                    BodyPos* b = pos + jp->Child;

                    float aCos = a->Cos, aSin = a->Sin;
                    float bCos = b->Cos, bSin = b->Sin;
                    float rAX = MathF.FusedMultiplyAdd(jp->LocalPX, aCos, -jp->LocalPY * aSin);
                    float rAY = MathF.FusedMultiplyAdd(jp->LocalPX, aSin, jp->LocalPY * aCos);
                    float rBX = MathF.FusedMultiplyAdd(jp->LocalCX, bCos, -jp->LocalCY * bSin);
                    float rBY = MathF.FusedMultiplyAdd(jp->LocalCX, bSin, jp->LocalCY * bCos);

                    float errX = (b->X + rBX) - (a->X + rAX);
                    float errY = (b->Y + rBY) - (a->Y + rAY);
                    float corrX = MathF.FusedMultiplyAdd(jp->PM00, errX, jp->PM01 * errY);
                    float corrY = MathF.FusedMultiplyAdd(jp->PM01, errX, jp->PM11 * errY);

                    a->X = MathF.FusedMultiplyAdd(-corrX, a->InvMass, a->X);
                    a->Y = MathF.FusedMultiplyAdd(-corrY, a->InvMass, a->Y);
                    float dA = -MathF.FusedMultiplyAdd(rAX, corrY, -rAY * corrX) * a->InvInertia;
                    b->X = MathF.FusedMultiplyAdd(corrX, b->InvMass, b->X);
                    b->Y = MathF.FusedMultiplyAdd(corrY, b->InvMass, b->Y);
                    float dB = MathF.FusedMultiplyAdd(rBX, corrY, -rBY * corrX) * b->InvInertia;

                    float angA = a->Angle + dA;
                    float angB = b->Angle + dB;
                    float theta = (angB - angA) - jp->RefAngle;
                    float angErr = ClampFast(theta, jp->MinAngle, jp->MaxAngle) - theta;
                    if (angErr != 0)
                    {
                        float p = angErr * 0.5f * jp->InvKAng;
                        float lA = -p * a->InvInertia;
                        float lB = p * b->InvInertia;
                        angA += lA;
                        angB += lB;
                        dA += lA;
                        dB += lB;
                    }
                    a->Angle = angA;
                    b->Angle = angB;
                    SpinSmall(a, aCos, aSin, dA);
                    SpinSmall(b, bCos, bSin, dB);
                }

                for (GroundContact* c = contactsBase; c < cEnd; c++)
                {
                    BodyPos* p = pos + c->Segment;
                    Vector2 offset = new(p->Cos * c->HalfLenSigned, p->Sin * c->HalfLenSigned);
                    float dAngle = ProjectEndpoint(p, offset, c->Radius);
                    if (dAngle != 0) SpinSmall(p, p->Cos, p->Sin, dAngle);
                }
            }
        }
    }

    /// <summary>How far the feet on the ground really moved, including what the position solver did; velocities alone would hide that.</summary>
    private void MeasureSliding()
    {
        for (int i = 0; i < _contactCount; i++)
        {
            if (_contactIsFoot[i] == 0) continue;
            ref readonly var c = ref _contacts[i];
            ref readonly var p = ref _pos[c.Segment];
            if (c.NormalImpulse > 0) Sliding += MathF.Abs(p.X + p.Cos * c.HalfLenSigned - _contactPoints[i].X);
        }
    }

    private void UpdateMetrics(bool flat, bool anyTouch, bool fallTouch)
    {
        ref readonly var p0 = ref _pos[0];
        _steps++;
        if (!anyTouch) Airborne += TimeStep;

        float pitch = p0.Angle - _initialTorsoAngle;
        float upright = MaxFast(0f, MathF.FusedMultiplyAdd(p0.Cos, _initialTorsoCos, p0.Sin * _initialTorsoSin));
        _uprightSum += upright;

        float x = p0.X;
        float dist = x - _startX;
        if (!float.IsFinite(dist) || MathF.Abs(dist) > 1e4f)
        {
            (Distance, Fell, Finished) = (0, true, true);
            return;
        }
        float torsoHeight = p0.Y - (flat ? 0 : Ground.Height(x));
        float tilt = pitch * (1f / 0.7f);
        float height = ClampFast((torsoHeight / _initialTorsoHeight - 0.6f) * (1f / 0.3f), 0f, 1f);
        Progress += (dist - Distance) * MaxFast(0f, 1f - tilt * tilt) * height;
        Distance = dist;
        if (dist > _furthest + StallDistance) (_furthest, _furthestAt) = (dist, Time);

        if (fallTouch || MathF.Abs(pitch) > MaxTilt || torsoHeight < _initialTorsoHeight * MinTorsoRatio)
        {
            Fell = true;
            Finished = true;
            return;
        }
        if (Time >= Duration || Time - _furthestAt > StallTime || dist >= FinishLine)
            Finished = true;
    }

    private unsafe void UpdateTargets()
    {
        float phi = 2f * MathF.PI * Frequency * Time;
        var (sin1, cos1) = MathF.SinCos(phi);
        float sin2 = 2f * sin1 * cos1;
        float cos2 = MathF.FusedMultiplyAdd(cos1, cos1, -sin1 * sin1);

        float pitchErr = _pos[0].Angle - _initialTorsoAngle - LeanAngle;
        float pitchVel = ClampFast(_vels[0].Omega, -6f, 6f);
        float vel = ClampFast(_vels[0].VX * 0.2f, -2f, 2f);

        int jointCount = _jointCount;
        int driveCount = _driveCount;

        fixed (RagdollJoint* joints = _joints)
        fixed (RagdollDrive* drives = _drives)
        fixed (float* contacts = _contactSignal)
        {
            for (int i = 0; i < jointCount; i++)
            {
                RagdollJoint* j = joints + i;
                int di = j->DriveIndex;
                if ((uint)di >= (uint)driveCount)
                {
                    FollowCommand(j, -j->Stabilize * (_pos[j->Parent].Angle - j->ParentRestAngle));
                    continue;
                }
                RagdollDrive* d = drives + di;
                float s1 = MathF.FusedMultiplyAdd(sin1, j->CosPhase1, cos1 * j->SinPhase1);
                float s2 = MathF.FusedMultiplyAdd(sin2, j->CosPhase2, cos2 * j->SinPhase2);
                float cpg = MathF.FusedMultiplyAdd(d->Harmonic, s2, MathF.FusedMultiplyAdd(d->Amplitude, s1, d->Bias));

                float ownC = (uint)j->OwnContactGroup < 4u ? contacts[j->OwnContactGroup] : 0;
                float otherC = (uint)j->OtherContactGroup < 4u ? contacts[j->OtherContactGroup] : 0;
                // As in walking animals, a leg on the ground rights the trunk and a leg in the air reaches for the next foothold
                float stance = j->IsLeg ? ownC : 1f, swing = j->IsLeg ? 1f - ownC : 1f;
                float reflex = MathF.FusedMultiplyAdd(d->VelGain * swing, vel,
                    MathF.FusedMultiplyAdd(d->OtherContactGain, otherC,
                        MathF.FusedMultiplyAdd(d->OwnContactGain, ownC,
                            stance * MathF.FusedMultiplyAdd(d->PitchVelGain, pitchVel, d->PitchGain * pitchErr))));

                FollowCommand(j, cpg + reflex);
            }
        }
    }

    /// <summary>
    /// Moves the target of a muscle toward its command. The command bends off softly toward the ends of the range of motion
    /// instead of being cut there, and the target lags behind it, so neither ranges nor sensors that switch cause a jerk.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void FollowCommand(RagdollJoint* j, float command)
    {
        float end = command < 0 ? j->MinAngle : j->MaxAngle;
        float ratio = command / end; // the neutral pose, 0, is inside the range
        float soft = command / MathF.Sqrt(MathF.FusedMultiplyAdd(ratio, ratio, 1f));
        float speed = ClampFast((soft - j->TargetAngle) * (1f / MuscleLag), -j->MaxSpeed, j->MaxSpeed);
        j->TargetSpeed = speed;
        j->TargetAngle = MathF.FusedMultiplyAdd(speed, TimeStep, j->TargetAngle);
    }

    private unsafe bool AddEndpointContact(int segmentIndex, BodyPos* p, BodyVel* v, BodyGeom* g, ref int contactCount, Vector2 offset, float radius, byte isFoot, bool isEnd)
    {
        float depth = Ground.Penetration(new Vector2(p->X, p->Y) + offset, radius, out var normal);
        if (depth <= 0) return false;
        var tangent = new Vector2(normal.Y, -normal.X);
        float rn = Cross(offset, normal);
        float rt = Cross(offset, tangent);
        _contactIsFoot[contactCount] = isFoot;
        _contacts[contactCount++] = new GroundContact
        {
            Segment = (ushort)segmentIndex,
            Point = (ushort)(2 * segmentIndex + (isEnd ? 1 : 0)),
            OffsetX = offset.X,
            OffsetY = offset.Y,
            NormalX = normal.X,
            NormalY = normal.Y,
            TangentX = tangent.X,
            TangentY = tangent.Y,
            InvMassN = 1f / (p->InvMass + rn * rn * p->InvInertia),
            InvMassT = 1f / (p->InvMass + rt * rt * p->InvInertia),
            Friction = g->Friction,
            InvMass = p->InvMass,
            InvInertia = p->InvInertia,
            HalfLenSigned = isEnd ? g->HalfLength : -g->HalfLength,
            Radius = radius,
        };
        fixed (GroundContact* c = &_contacts[contactCount - 1]) WarmStart(c, v, normal.X, normal.Y);
        return true;
    }

    /// <summary>Starts from the impulses of the last step, so that few iterations are enough to carry a heavy body without creeping.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private unsafe void WarmStart(GroundContact* c, BodyVel* v, float nx, float ny)
    {
        var last = _contactImpulses[c->Point];
        c->NormalImpulse = last.X;
        c->TangentImpulse = last.Y;
        float jx = nx * last.X + ny * last.Y, jy = ny * last.X - nx * last.Y;
        v->VX += jx * c->InvMass;
        v->VY += jy * c->InvMass;
        v->Omega += (c->OffsetX * jy - c->OffsetY * jx) * c->InvInertia;
    }

    private unsafe float ProjectEndpoint(BodyPos* p, Vector2 offset, float radius)
    {
        float depth = Ground.Penetration(new Vector2(p->X, p->Y) + offset, radius, out var normal);
        if (depth <= Slop) return 0;
        float rn = Cross(offset, normal);
        float pImp = (depth - Slop) * 0.65f / (p->InvMass + rn * rn * p->InvInertia);
        p->X += normal.X * (pImp * p->InvMass);
        p->Y += normal.Y * (pImp * p->InvMass);
        float dAngle = rn * (pImp * p->InvInertia);
        p->Angle += dAngle;
        return dAngle;
    }

    private static Vector2 ToLocal(in RagdollSegment s, Vector2 world)
    {
        var d = world - s.Position;
        var (sin, cos) = MathF.SinCos(-s.Angle);
        return new(d.X * cos - d.Y * sin, d.X * sin + d.Y * cos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float MinFast(float a, float b) =>
        Sse.IsSupported ? Sse.MinScalar(Vector128.CreateScalarUnsafe(a), Vector128.CreateScalarUnsafe(b)).ToScalar() : (a < b ? a : b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float MaxFast(float a, float b) =>
        Sse.IsSupported ? Sse.MaxScalar(Vector128.CreateScalarUnsafe(a), Vector128.CreateScalarUnsafe(b)).ToScalar() : (a > b ? a : b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ClampFast(float v, float min, float max) => MinFast(max, MaxFast(min, v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void SpinSmall(BodyPos* p, float c, float s, float dAngle)
    {
        float nc = MathF.FusedMultiplyAdd(-s, dAngle, c);
        float ns = MathF.FusedMultiplyAdd(c, dAngle, s);
        float invLen = 0.5f * (3f - MathF.FusedMultiplyAdd(nc, nc, ns * ns));
        p->Cos = nc * invLen;
        p->Sin = ns * invLen;
    }
}
