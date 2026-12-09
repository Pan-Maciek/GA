using System.Numerics;

namespace GA.Playground;

/// <summary>Ground as a line through equally spaced heights, level beyond both ends.</summary>
public sealed class Ground(float[] heights, float spacing)
{
    public static readonly Ground Flat = new([0, 0], 1);

    public bool IsFlat => ReferenceEquals(this, Flat);
    public float Spacing => spacing;

    public Vector2 Point(int index) => new(index * spacing, heights[Math.Clamp(index, 0, heights.Length - 1)]);

    public float Height(float x)
    {
        int i = (int)MathF.Floor(x / spacing);
        float f = x / spacing - i;
        return Point(i).Y * (1 - f) + Point(i + 1).Y * f;
    }

    /// <summary>How deep a circle (or point, with radius 0) is in the ground, and the direction out of it.</summary>
    public float Penetration(Vector2 center, float radius, out Vector2 normal)
    {
        int at = (int)MathF.Floor(center.X / spacing);
        Vector2 along = Vector2.Normalize(Point(at + 1) - Point(at));
        normal = new Vector2(-along.Y, along.X);
        float deepest = radius - Vector2.Dot(center - Point(at), normal);
        if (radius == 0 || center.Y < Height(center.X)) return deepest;

        deepest = 0;
        int last = (int)MathF.Floor((center.X + radius) / spacing);
        for (int i = (int)MathF.Floor((center.X - radius) / spacing); i <= last; i++)
        {
            Vector2 a = Point(i), ab = Point(i + 1) - a;
            var away = center - (a + ab * Math.Clamp(Vector2.Dot(center - a, ab) / ab.LengthSquared(), 0, 1));
            float distance = away.Length();
            if (radius - distance <= deepest || distance < 1e-6f) continue;
            deepest = radius - distance;
            normal = away / distance;
        }
        return deepest;
    }
}

/// <summary>A joint. With a radius it is a wheel, which can have a motor.</summary>
public struct BodyNode
{
    public Vector2 Position, Velocity;
    public float Mass, Radius, Friction, Spin, Angle, Torque, TopSpeed; // positive spin drives to the right
}

/// <summary>A spring with damping. With an amplitude it is a muscle: its length swings around <see cref="Length"/>.</summary>
public struct BodySpring
{
    public int A, B;
    public float Length, Stiffness, Damping, Amplitude, Phase;
}

/// <summary>
/// Joints connected by springs, in metres, kilograms and seconds. The same simulation scores a genome and replays it on
/// screen, so what you see is what was scored.
/// </summary>
public sealed class SoftBody(int maxNodes, int maxSprings) : IArenaBody
{
    public const float TimeStep = 1 / 240f;
    float IArenaBody.StepSize => TimeStep;

    private const float Drag = 0.3f; // of the air, per second
    private const int StepsPerCheck = 16;

    private readonly BodyNode[] _nodes = new BodyNode[maxNodes], _initial = new BodyNode[maxNodes];
    private readonly BodySpring[] _springs = new BodySpring[maxSprings];
    private int _nodeCount, _springCount, _steps;
    private float _startX, _furthest, _furthestAt;

    public Span<BodyNode> Nodes => _nodes.AsSpan(0, _nodeCount);
    public Span<BodySpring> Springs => _springs.AsSpan(0, _springCount);

    public Ground Ground { get; set; } = Ground.Flat;
    public float Gravity { get; set; } = 9.8f;
    public float Frequency { get; set; } // of the muscles, per second
    public float Duration { get; set; } = 12;
    public float StallTime { get; set; } = float.PositiveInfinity; // give up after this long without getting further
    public float FinishLine { get; set; } = float.PositiveInfinity;

    public int? Head { get; set; } // the run ends when this joint touches the ground

    public float Time => _steps * TimeStep;
    public float Distance { get; private set; }

    /// <summary>Metres that joints slid over the ground, added up over all joints without a radius.</summary>
    public float Sliding { get; private set; }

    /// <summary>Seconds without any contact with the ground.</summary>
    public float Airborne { get; private set; }

    public bool Finished { get; private set; }

    public void Clear() => _nodeCount = _springCount = 0;

    public void Add(in BodyNode node) => _nodes[_nodeCount++] = node;

    /// <summary>Connects two joints at their current distance. Stiffness and damping are per kilogram, which keeps light joints stable.</summary>
    public void Connect(int a, int b, float stiffness, float damping, float amplitude = 0, float phase = 0)
    {
        float mass = Math.Min(_nodes[a].Mass, _nodes[b].Mass);
        _springs[_springCount++] = new BodySpring
        {
            A = a, B = b, Length = Math.Max(0.1f, Vector2.Distance(_nodes[a].Position, _nodes[b].Position)),
            Stiffness = stiffness * mass, Damping = damping * mass, Amplitude = amplitude, Phase = phase,
        };
    }

    /// <summary>Call once everything is added: puts the body on the ground.</summary>
    public void Place()
    {
        float lift = float.NegativeInfinity;
        foreach (ref var node in Nodes) lift = Math.Max(lift, Ground.Height(node.Position.X) + node.Radius - node.Position.Y);
        foreach (ref var node in Nodes) node.Position.Y += lift + 0.02f;
        Nodes.CopyTo(_initial);
        Restart();
    }

    public void Restart()
    {
        _initial.AsSpan(0, _nodeCount).CopyTo(_nodes);
        _steps = 0;
        _startX = CenterX();
        (Distance, Sliding, Airborne, _furthest, _furthestAt, Finished) = (0, 0, 0, 0, 0, false);
    }

    public void RunToEnd()
    {
        while (!Finished) Step();
    }

    public float CenterX()
    {
        float sum = 0;
        foreach (ref var node in Nodes) sum += node.Position.X;
        return sum / _nodeCount;
    }

    public void Step()
    {
        if (Finished) return;
        foreach (ref readonly var spring in Springs)
        {
            ref var a = ref _nodes[spring.A];
            ref var b = ref _nodes[spring.B];
            var direction = b.Position - a.Position;
            float length = direction.Length();
            if (length < 1e-5f) continue;
            direction /= length;
            float target = spring.Length;
            if (spring.Amplitude > 0) target *= 1 + spring.Amplitude * MathF.Sin(2 * MathF.PI * (Frequency * Time + spring.Phase));
            float force = spring.Stiffness * (length - target) + spring.Damping * Vector2.Dot(b.Velocity - a.Velocity, direction);
            var impulse = direction * (force * TimeStep);
            a.Velocity += impulse / a.Mass;
            b.Velocity -= impulse / b.Mass;
        }

        bool touches = false;
        foreach (ref var node in Nodes)
        {
            node.Velocity.Y -= Gravity * TimeStep;
            node.Velocity *= 1 - Drag * TimeStep;
            if (node.Torque > 0)
            {
                float change = node.Torque / Inertia(node) * TimeStep;
                node.Spin += Math.Clamp(node.TopSpeed - node.Spin, -change, change);
            }
            node.Angle += node.Spin * TimeStep; // only for the drawing
            node.Position += node.Velocity * TimeStep;
            float depth = Ground.Penetration(node.Position, node.Radius, out var normal);
            if (depth <= 0) continue;
            touches = true;
            Touch(ref node, depth, normal);
            if (node.Radius == 0) Sliding += MathF.Abs(Vector2.Dot(node.Velocity, new Vector2(normal.Y, -normal.X))) * TimeStep;
        }
        if (!touches) Airborne += TimeStep;
        if (++_steps % StepsPerCheck == 0) Check();
        if (Head is { } head && !Finished && Ground.Penetration(_nodes[head].Position, 0.05f, out _) > 0)
        {
            Check();
            Finished = true;
        }
    }

    private static float Inertia(in BodyNode wheel) => 0.5f * wheel.Mass * wheel.Radius * wheel.Radius;

    /// <summary>Inelastic contact with Coulomb friction, which also trades spin for speed.</summary>
    private static void Touch(ref BodyNode node, float depth, Vector2 normal)
    {
        node.Position += normal * depth;
        float into = -Vector2.Dot(node.Velocity, normal);
        if (into <= 0) return;
        node.Velocity += normal * into;

        var forward = new Vector2(normal.Y, -normal.X);
        float slip = Vector2.Dot(node.Velocity, forward) - node.Spin * node.Radius;
        float stop = node.Radius > 0 ? slip * node.Mass / 3 : slip * node.Mass; // a wheel gives way by turning, too
        float grip = node.Friction * node.Mass * into;
        float impulse = -Math.Clamp(stop, -grip, grip);
        node.Velocity += forward * (impulse / node.Mass);
        if (node.Radius > 0) node.Spin -= impulse * node.Radius / Inertia(node);
    }

    private void Check()
    {
        float distance = CenterX() - _startX;
        if (!float.IsFinite(distance) || MathF.Abs(distance) > 1e4f) // blew up: worth nothing
        {
            (Distance, Finished) = (0, true);
            return;
        }
        Distance = distance;
        if (distance > _furthest + 0.1f) (_furthest, _furthestAt) = (distance, Time);
        Finished = Time >= Duration || Time - _furthestAt > StallTime || distance >= FinishLine;
    }
}
