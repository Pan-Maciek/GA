using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>
/// Neural flight controller for a lunar lander: runtime-sized flat MLP weights
/// (7 sensor inputs -> H hidden tanh neurons -> 2 continuous thruster outputs).
/// Evolved by <see cref="DifferentialEvolution{TGenome}"/> (SHADE) where difference-vector perturbation
/// navigates coupled neural weight manifolds.
/// </summary>
[Genome]
public readonly ref partial struct LanderBrain
{
    [Gene(Length = Gene.Runtime), Domain(-2.5, 2.5), GaussianMutation(0.12), BlendCrossover]
    public partial Span<float> Weights { get; }
}

/// <summary>
/// Constrained landing score: Deb's rules first drive <see cref="LandingError"/> to zero (upright, soft touchdown
/// inside the pad), then minimize <see cref="Cost"/> (fuel burned + residual touchdown velocity and pad offset).
/// </summary>
public readonly record struct LanderResult(
    [Fitness(Goal.Minimize)] double Cost,
    [Constraint] double LandingError);

public readonly record struct LanderStep(float X, float Y, float Angle, float Thrust, float Rcs, float Fuel, byte State); // 0=fly, 1=landed, 2=crashed

public sealed record LanderCourse(string Name, Vector2 StartPos, Vector2 StartVel, float StartAngle, float PadX, float PadHalfWidth, float Wind, float[] Profile)
{
    public static readonly LanderCourse[] All =
    [
        BuildTranquility(),
        BuildTwinCanyon(),
        BuildWindyRidge(),
        BuildSlalomGorge(),
    ];

    private static LanderCourse BuildTranquility()
    {
        float[] h = SampleTerrain(64, x =>
        {
            double d = Math.Abs(x - 0.56);
            if (d < 0.085) return 0.87;
            double rim = Math.Exp(-Math.Pow((d - 0.24) / 0.14, 2)) * 0.22;
            double ridge = 0.04 * Math.Sin(x * 23.0) + 0.025 * Math.Cos(x * 47.0);
            return Math.Clamp(0.84 - rim + ridge, 0.42, 0.90);
        });
        FlattenPad(h, 0.56f, 0.068f, 0.87f);
        return new("Tranquility Crater", new(0.24f, 0.15f), new(0.11f, 0.02f), 0.32f, 0.56f, 0.062f, 0.0f, h);
    }

    private static LanderCourse BuildTwinCanyon()
    {
        float[] h = SampleTerrain(64, x =>
        {
            double d = Math.Abs(x - 0.50);
            if (d < 0.075) return 0.89;
            double walls = Math.Min(0.42, Math.Pow(Math.Max(0, d - 0.06) / 0.34, 1.35) * 0.44);
            double crag = 0.03 * Math.Sin(x * 31.0 + 0.7) + 0.018 * Math.Cos(x * 61.0);
            return Math.Clamp(0.89 - walls + crag, 0.34, 0.91);
        });
        FlattenPad(h, 0.50f, 0.058f, 0.89f);
        return new("Twin Canyon Drop", new(0.76f, 0.14f), new(-0.14f, 0.03f), -0.38f, 0.50f, 0.054f, 0.0f, h);
    }

    private static LanderCourse BuildWindyRidge()
    {
        float[] h = SampleTerrain(64, x =>
        {
            double plateau = Math.Exp(-Math.Pow((x - 0.62) / 0.14, 2)) * 0.20;
            double crag = 0.04 * Math.Sin(x * 19.0) + 0.025 * Math.Sin(x * 53.0);
            return Math.Clamp(0.88 - plateau + crag, 0.52, 0.92);
        });
        FlattenPad(h, 0.62f, 0.062f, 0.69f);
        return new("Windy Ridge", new(0.22f, 0.14f), new(0.08f, 0.01f), 0.25f, 0.62f, 0.058f, 0.055f, h);
    }

    private static LanderCourse BuildSlalomGorge()
    {
        float[] h = SampleTerrain(64, x =>
        {
            double spire = Math.Exp(-Math.Pow((x - 0.46) / 0.09, 2)) * 0.36;
            double leftPeak = Math.Exp(-Math.Pow((x - 0.12) / 0.12, 2)) * 0.28;
            double rightPeak = Math.Exp(-Math.Pow((x - 0.92) / 0.10, 2)) * 0.30;
            double crag = 0.022 * Math.Sin(x * 37.0);
            return Math.Clamp(0.87 - spire - leftPeak - rightPeak + crag, 0.36, 0.90);
        });
        FlattenPad(h, 0.72f, 0.060f, 0.87f);
        return new("Slalom Spire", new(0.20f, 0.15f), new(0.14f, 0.0f), 0.20f, 0.72f, 0.056f, 0.0f, h);
    }

    private static float[] SampleTerrain(int samples, Func<double, double> fn)
    {
        var arr = new float[samples];
        for (int i = 0; i < samples; i++) arr[i] = (float)fn((double)i / (samples - 1));
        return arr;
    }

    public static void FlattenPad(float[] profile, float padX, float padHalfWidth, float padY)
    {
        int n = profile.Length;
        for (int i = 0; i < n; i++)
        {
            float x = (float)i / (n - 1);
            float d = MathF.Abs(x - padX);
            if (d <= padHalfWidth) profile[i] = padY;
            else if (d <= padHalfWidth + 0.045f)
            {
                float t = (d - padHalfWidth) / 0.045f;
                profile[i] = padY + (profile[i] - padY) * t * t;
            }
        }
    }

    public LanderCourse WithPadX(float newPadX)
    {
        float clamped = Math.Clamp(newPadX, 0.16f, 0.84f);
        float[] copy = (float[])Profile.Clone();
        int idx = Math.Clamp((int)MathF.Round(clamped * (copy.Length - 1)), 0, copy.Length - 1);
        float padY = Math.Clamp(copy[idx], 0.56f, 0.89f);
        FlattenPad(copy, clamped, PadHalfWidth + 0.008f, padY);
        return this with { PadX = clamped, Profile = copy };
    }

    public override string ToString() => Name;
}

/// <summary>Per-thread hidden-layer activation scratch buffer for neural controller evaluation.</summary>
public sealed class LanderWorkspace(int hidden)
{
    public readonly float[] Hidden = new float[hidden];
}

/// <summary>
/// 2D lunar descent physics + neural controller evaluation.
/// Evaluates cleanly in microseconds per lander so SHADE Differential Evolution rapidly learns
/// attitude stabilization, obstacle clearance, and fuel-efficient hover-slam landings.
/// </summary>
[Problem]
public sealed partial class LanderProblem
{
    public const int Inputs = 7;
    public const int Outputs = 2;
    public const int MaxSteps = 260;
    public const float Dt = 0.024f;
    public const float Gravity = 0.24f;
    public const float MaxThrust = 0.58f;
    public const float MaxRcsAccel = 4.5f;
    public const float SafeSpeed = 0.135f;
    public const float SafeTilt = 0.24f;
    public const float LanderRadius = 0.014f;

    public LanderProblem(LanderCourse course, int hiddenNeurons)
    {
        Course = course;
        Hidden = Math.Clamp(hiddenNeurons, 4, 16);
        PadY = TerrainAt(course.Profile, course.PadX);
    }

    public LanderCourse Course { get; }
    public int Hidden { get; }
    public float PadY { get; }
    public int WeightCount => Inputs * Hidden + Hidden + Hidden * Outputs + Outputs;

    [Shape]
    public LanderBrain.Shape Shape() => new(weightsLength: WeightCount);

    [Workspace]
    public LanderWorkspace CreateWorkspace() => new(Hidden);

    [Initialize]
    public void Init(LanderBrain g, int index)
    {
        // Xavier-scaled initial weights so tanh neurons start in their smooth linear regime
        var w = g.Weights;
        for (int i = 0; i < w.Length; i++) w[i] *= 0.35f;
    }

    [Evaluate]
    public LanderResult Evaluate(LanderBrain g, LanderWorkspace ws)
    {
        var sim = Simulate(g.Weights, ws.Hidden, []);
        if (sim.LandedSafely)
        {
            double cost = sim.FuelUsed
                + 0.45 * sim.TouchdownSpeed
                + 0.35 * Math.Abs(sim.EndX - Course.PadX) / Course.PadHalfWidth
                + 0.08 * ((double)sim.Steps / MaxSteps);
            return new(cost, 0.0);
        }

        // Smooth continuous constraint violation guides DE directly onto the pad and into safe touchdown envelope
        double dx = Math.Abs(sim.EndX - Course.PadX);
        double dy = Math.Abs(sim.EndY - PadY);
        double distPad = Math.Sqrt(dx * dx + dy * dy);
        double padMiss = Math.Max(0.0, dx - Course.PadHalfWidth * 0.92);
        double speedViol = Math.Max(0.0, sim.TouchdownSpeed - SafeSpeed);
        double tiltViol = Math.Max(0.0, Math.Abs(sim.EndAngle) - SafeTilt);
        double outPenalty = sim.OutOfBounds ? 1.2 : 0.0;
        double violation = distPad * 2.5 + padMiss * 5.0 + speedViol * 3.8 + tiltViol * 1.4 + outPenalty + (sim.ReachedGround ? 0.0 : 0.6);
        return new(1.5 + sim.FuelUsed, violation);
    }

    public readonly record struct SimOutcome(
        int Steps, bool LandedSafely, bool ReachedGround, bool OutOfBounds,
        float EndX, float EndY, float EndAngle, float TouchdownSpeed, float FuelUsed);

    public SimOutcome Simulate(ReadOnlySpan<float> weights, Span<float> hiddenBuf, Span<LanderStep> trace)
    {
        float x = Course.StartPos.X;
        float y = Course.StartPos.Y;
        float vx = Course.StartVel.X;
        float vy = Course.StartVel.Y;
        float angle = Course.StartAngle;
        float angVel = 0f;
        float fuel = 1.0f;
        float padX = Course.PadX;
        float padY = PadY;
        float wind = Course.Wind;
        var profile = Course.Profile;

        for (int step = 0; step < MaxSteps; step++)
        {
            float groundY = TerrainAt(profile, x);
            float clearance = groundY - (y + LanderRadius);

            EvalNetwork(weights, hiddenBuf,
                (padX - x) * 2.0f,
                (padY - y) * 2.0f,
                vx * 3.0f,
                vy * 3.0f,
                angle * 0.7f,
                angVel * 0.5f,
                clearance * 2.5f,
                out float thrust, out float rcs);

            if (fuel <= 0f) { thrust = 0f; rcs = 0f; }
            else
            {
                fuel = Math.Max(0f, fuel - (0.0024f * thrust + 0.0004f * MathF.Abs(rcs)));
            }

            // Angle = 0 means pointing straight up (thrust accelerates along (+sin(a), -cos(a)))
            var (sin, cos) = MathF.SinCos(angle);
            float ax = sin * thrust * MaxThrust + wind;
            float ay = Gravity - cos * thrust * MaxThrust;

            vx += ax * Dt;
            vy += ay * Dt;
            angVel = (angVel + rcs * MaxRcsAccel * Dt) * 0.985f;
            x += vx * Dt;
            y += vy * Dt;
            angle += angVel * Dt;
            if (angle > MathF.PI) angle -= MathF.Tau;
            else if (angle < -MathF.PI) angle += MathF.Tau;

            bool oob = x < 0.02f || x > 0.98f || y < 0.02f;
            float newGroundY = TerrainAt(profile, Math.Clamp(x, 0f, 1f));
            bool hitGround = y + LanderRadius >= newGroundY;

            if (hitGround || oob)
            {
                float speed = MathF.Sqrt(vx * vx + vy * vy);
                bool onPad = !oob && MathF.Abs(x - padX) <= Course.PadHalfWidth;
                bool safe = onPad && speed <= SafeSpeed && MathF.Abs(angle) <= SafeTilt;
                float endY = oob ? y : newGroundY - LanderRadius;
                if (!trace.IsEmpty && step < trace.Length)
                    trace[step] = new(x, endY, angle, 0f, 0f, fuel, (byte)(safe ? 1 : 2));
                return new(step + 1, safe, hitGround, oob, x, endY, angle, speed, 1f - fuel);
            }

            if (!trace.IsEmpty && step < trace.Length)
                trace[step] = new(x, y, angle, thrust, rcs, fuel, 0);
        }

        float finalSpeed = MathF.Sqrt(vx * vx + vy * vy);
        return new(MaxSteps, false, false, false, x, y, angle, finalSpeed, 1f - fuel);
    }

    private void EvalNetwork(
        ReadOnlySpan<float> w, Span<float> h,
        float i0, float i1, float i2, float i3, float i4, float i5, float i6,
        out float thrust, out float rcs)
    {
        int hidden = Hidden;
        int idx = 0;
        for (int j = 0; j < hidden; j++)
        {
            float sum = w[idx++] * i0 + w[idx++] * i1 + w[idx++] * i2 + w[idx++] * i3
                      + w[idx++] * i4 + w[idx++] * i5 + w[idx++] * i6 + w[idx++];
            h[j] = MathF.Tanh(sum);
        }

        float o0 = w[idx + hidden];
        for (int j = 0; j < hidden; j++) o0 += w[idx + j] * h[j];
        idx += hidden + 1;

        float o1 = w[idx + hidden];
        for (int j = 0; j < hidden; j++) o1 += w[idx + j] * h[j];

        thrust = 0.5f * (1f + MathF.Tanh(o0));
        rcs = MathF.Tanh(o1);
    }

    public static float TerrainAt(float[] profile, float x)
    {
        float pos = Math.Clamp(x, 0f, 1f) * (profile.Length - 1);
        int i = Math.Min((int)pos, profile.Length - 2);
        float t = pos - i;
        return profile[i] + (profile[i + 1] - profile[i]) * t;
    }
}

public sealed record LanderTrack(LanderStep[] Steps, bool LandedSafely, bool IsBest, float FuelUsed);

public readonly record struct DeTelemetrySample(int Generation, double Metric, bool IsFeasible, double MeanF, double MeanCr);

public sealed record LanderFrame(
    int Generation,
    int PopulationSize,
    int LandedCount,
    double BestCost,
    double BestViolation,
    bool BestIsFeasible,
    double MeanF,
    double MeanCr,
    int ArchiveCount,
    double GenMs,
    TimeSpan Elapsed,
    LanderCourse Course,
    LanderTrack[] Swarm);

/// <summary>
/// Animated 60 FPS lunar canyon canvas showing up to 24 neural spacecraft descending simultaneously
/// with dynamic fiery thruster plumes, RCS attitude jets, crash sparks, and touchdown flares.
/// </summary>
public sealed class LanderCanvas : UnitCanvas
{
    private static readonly (float X, float Y, float R, float Alpha)[] Stars = BuildStars();
    private readonly DispatcherTimer _timer;
    private LanderFrame? _frame;
    private LanderCourse _course = LanderCourse.All[0];
    private int _playStep;
    private int _holdTicks;
    private bool _draggingPad;

    public LanderCanvas()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(22) };
        _timer.Tick += (_, _) => OnTick();
    }

    public LanderCourse Course => _course;
    public bool ShowSwarm { get; set; } = true;
    public bool ShowTrails { get; set; } = true;

    public event Action? CourseEdited;

    public void LoadCourse(LanderCourse course)
    {
        _course = course;
        _playStep = 0;
        InvalidateVisual();
    }

    public void ClearFrame()
    {
        _frame = null;
        _playStep = 0;
        InvalidateVisual();
    }

    public void UpdateFrame(LanderFrame frame)
    {
        bool first = _frame == null;
        _frame = frame;
        _course = frame.Course;
        if (first) _playStep = 0;
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTick()
    {
        if (_frame == null || _frame.Swarm.Length == 0) return;
        int maxSteps = 0;
        foreach (var t in _frame.Swarm) maxSteps = Math.Max(maxSteps, t.Steps.Length);
        if (maxSteps == 0) return;

        if (_playStep < maxSteps - 1)
        {
            _playStep += 2;
            if (_playStep >= maxSteps) _playStep = maxSteps - 1;
        }
        else if (++_holdTicks > 26)
        {
            _playStep = 0;
            _holdTicks = 0;
        }
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var u = ToUnit(e.GetPosition(this));
        float padY = LanderProblem.TerrainAt(_course.Profile, _course.PadX);
        if (Math.Abs(u.X - _course.PadX) <= _course.PadHalfWidth + 0.04 && Math.Abs(u.Y - padY) < 0.08)
        {
            _draggingPad = true;
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var u = ToUnit(e.GetPosition(this));
        if (_draggingPad)
        {
            _course = _course.WithPadX((float)u.X);
            InvalidateVisual();
            return;
        }
        float padY = LanderProblem.TerrainAt(_course.Profile, _course.PadX);
        bool near = Math.Abs(u.X - _course.PadX) <= _course.PadHalfWidth + 0.04 && Math.Abs(u.Y - padY) < 0.08;
        Cursor = near ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_draggingPad)
        {
            _draggingPad = false;
            e.Pointer.Capture(null);
            CourseEdited?.Invoke();
        }
    }

    public override void Render(DrawingContext context)
    {
        var sq = Square;
        var sky = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse("#050814"), 0.0),
                new GradientStop(Color.Parse("#0B1126"), 0.58),
                new GradientStop(Color.Parse("#141B34"), 1.0),
            ],
        };
        context.FillRectangle(sky, sq, 6);

        using (context.PushClip(sq))
        {
            // Twinkling starfield + distant lunar planet glow
            foreach (var s in Stars)
                context.DrawEllipse(new SolidColorBrush(Colors.White, s.Alpha), null, ToScreen(s.X, s.Y), s.R, s.R);

            var earthPos = ToScreen(0.84, 0.16);
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#38BDF8"), 0.10), null, earthPos, sq.Width * 0.055, sq.Width * 0.055);
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#0EA5E9"), 0.25), null, earthPos, sq.Width * 0.032, sq.Width * 0.032);

            // Crosswind streak indicators when wind != 0
            if (MathF.Abs(_course.Wind) > 0.001f)
            {
                var windPen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8"), 0.22), 1.2, new DashStyle([8, 6], _playStep * 0.8));
                for (int r = 1; r <= 4; r++)
                    context.DrawLine(windPen, ToScreen(0.06, 0.12 * r), ToScreen(0.94, 0.12 * r));
            }

            // Jagged rocky lunar canyon terrain
            DrawTerrain(context, sq);

            // Glowing landing pad & approach beacons
            DrawLandingPad(context, sq);

            // Swarm & Champion trajectories and animated spacecraft
            if (_frame != null && _frame.Swarm.Length > 0)
            {
                // Draw non-best swarm members first
                if (ShowSwarm)
                {
                    for (int i = 0; i < _frame.Swarm.Length; i++)
                    {
                        var track = _frame.Swarm[i];
                        if (track.IsBest || track.Steps.Length == 0) continue;
                        DrawTrack(context, sq, track, isBest: false);
                    }
                }

                // Champion lander on top
                var best = _frame.Swarm[0];
                if (best.Steps.Length > 0) DrawTrack(context, sq, best, isBest: true);

                DrawHud(context, sq, best);
            }
            else
            {
                // Start marker & idle hint
                var sp = ToScreen(_course.StartPos.X, _course.StartPos.Y);
                context.DrawEllipse(new SolidColorBrush(Color.Parse("#38BDF8"), 0.25), null, sp, 10, 10);
                context.DrawEllipse(Brushes.White, null, sp, 3.5, 3.5);
                var title = new FormattedText("Lunar canyon ready", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.SemiBold), 14, new SolidColorBrush(Color.Parse("#CBD5E1")));
                var sub = new FormattedText("Press Start to launch the SHADE neural lander swarm · Drag the pad to relocate",
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, new SolidColorBrush(Color.Parse("#64748B")));
                context.DrawText(title, new Point(sq.X + (sq.Width - title.Width) / 2, sq.Y + sq.Height * 0.42));
                context.DrawText(sub, new Point(sq.X + (sq.Width - sub.Width) / 2, sq.Y + sq.Height * 0.42 + 22));
            }
        }

        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }

    private void DrawTerrain(DrawingContext context, Rect sq)
    {
        var profile = _course.Profile;
        var poly = new StreamGeometry();
        var ridge = new StreamGeometry();
        using (var g = poly.Open())
        using (var r = ridge.Open())
        {
            var first = ToScreen(0, profile[0]);
            g.BeginFigure(ToScreen(0, 1), isFilled: true);
            g.LineTo(first);
            r.BeginFigure(first, isFilled: false);
            for (int i = 1; i < profile.Length; i++)
            {
                var pt = ToScreen((double)i / (profile.Length - 1), profile[i]);
                g.LineTo(pt);
                r.LineTo(pt);
            }
            g.LineTo(ToScreen(1, 1));
            g.EndFigure(isClosed: true);
            r.EndFigure(isClosed: false);
        }

        var terrainGrad = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.35, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse("#334155"), 0.0),
                new GradientStop(Color.Parse("#1E293B"), 0.55),
                new GradientStop(Color.Parse("#0F172A"), 1.0),
            ],
        };
        context.DrawGeometry(terrainGrad, null, poly);
        context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#64748B"), 0.85), 1.8), ridge);
    }

    private void DrawLandingPad(DrawingContext context, Rect sq)
    {
        float padY = LanderProblem.TerrainAt(_course.Profile, _course.PadX);
        var left = ToScreen(_course.PadX - _course.PadHalfWidth, padY);
        var right = ToScreen(_course.PadX + _course.PadHalfWidth, padY);
        var center = ToScreen(_course.PadX, padY);

        // Soft emerald landing beacon glow
        context.DrawEllipse(new SolidColorBrush(Color.Parse("#10B981"), 0.14), null, center, (right.X - left.X) * 0.72, 18);
        context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#10B981")), 4.5, lineCap: PenLineCap.Round), left, right);
        context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#A7F3D0")), 1.6, lineCap: PenLineCap.Round), left, right);

        // Pad edge beacons
        context.DrawEllipse(new SolidColorBrush(Color.Parse("#34D399")), null, left - new Point(0, 3), 3, 3);
        context.DrawEllipse(new SolidColorBrush(Color.Parse("#34D399")), null, right - new Point(0, 3), 3, 3);
    }

    private void DrawTrack(DrawingContext context, Rect sq, LanderTrack track, bool isBest)
    {
        int idx = Math.Min(_playStep, track.Steps.Length - 1);
        var cur = track.Steps[idx];

        // Trajectory trail
        if (ShowTrails && idx >= 2)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(ToScreen(track.Steps[0].X, track.Steps[0].Y), isFilled: false);
                for (int i = 2; i <= idx; i += 2)
                    g.LineTo(ToScreen(track.Steps[i].X, track.Steps[i].Y));
                g.LineTo(ToScreen(cur.X, cur.Y));
                g.EndFigure(isClosed: false);
            }
            var trailColor = isBest
                ? (track.LandedSafely ? Color.Parse("#34D399") : Color.Parse("#FACC15"))
                : (track.LandedSafely ? Color.Parse("#10B981") : Color.Parse("#38BDF8"));
            context.DrawGeometry(null, new Pen(new SolidColorBrush(trailColor, isBest ? 0.72 : 0.18), isBest ? 2.1 : 1.0), geo);
        }

        var pos = ToScreen(cur.X, cur.Y);
        double scale = sq.Width * (isBest ? 0.017 : 0.0115);

        // Crash burst or safe touchdown ring
        if (cur.State == 2)
        {
            int since = Math.Max(0, _playStep - (track.Steps.Length - 1));
            double fade = Math.Max(0, 1.0 - since / 22.0);
            if (fade > 0.02)
            {
                double r = (6 + since * 0.9) * (isBest ? 1.2 : 0.75);
                context.DrawEllipse(new SolidColorBrush(Color.Parse("#F97316"), fade * 0.35), null, pos, r, r);
                context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.Parse("#EF4444"), fade * 0.8), 1.6), pos, r * 0.7, r * 0.7);
            }
            if (!isBest) return;
        }
        else if (cur.State == 1)
        {
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#10B981"), isBest ? 0.28 : 0.14), null, pos, scale * 2.2, scale * 1.1);
        }

        // Transform into spacecraft local frame
        using (context.PushTransform(Matrix.CreateRotation(cur.Angle) * Matrix.CreateTranslation(pos.X, pos.Y)))
        {
            // Main plasma thruster flame
            if (cur.Thrust > 0.04f && cur.State == 0)
            {
                double flicker = 0.86 + 0.28 * Math.Sin((_playStep + cur.X * 50) * 1.9);
                double flameLen = scale * (1.2 + cur.Thrust * 2.5) * flicker;
                var outer = new StreamGeometry();
                using (var g = outer.Open())
                {
                    g.BeginFigure(new Point(-scale * 0.36, scale * 0.52), isFilled: true);
                    g.LineTo(new Point(0, scale * 0.52 + flameLen), true);
                    g.LineTo(new Point(scale * 0.36, scale * 0.52), true);
                    g.EndFigure(isClosed: true);
                }
                context.DrawGeometry(new SolidColorBrush(Color.Parse("#F97316"), isBest ? 0.88 : 0.45), null, outer);

                var inner = new StreamGeometry();
                using (var g = inner.Open())
                {
                    g.BeginFigure(new Point(-scale * 0.18, scale * 0.52), isFilled: true);
                    g.LineTo(new Point(0, scale * 0.52 + flameLen * 0.58), true);
                    g.LineTo(new Point(scale * 0.18, scale * 0.52), true);
                    g.EndFigure(isClosed: true);
                }
                context.DrawGeometry(new SolidColorBrush(Color.Parse("#FEF08A"), isBest ? 0.95 : 0.55), null, inner);
            }

            // RCS side attitude jets
            if (isBest && MathF.Abs(cur.Rcs) > 0.18f && cur.State == 0)
            {
                double jet = scale * (0.6 + MathF.Abs(cur.Rcs) * 0.9);
                var rcsPen = new Pen(new SolidColorBrush(Color.Parse("#BAE6FD"), 0.78), 1.6, lineCap: PenLineCap.Round);
                if (cur.Rcs > 0) context.DrawLine(rcsPen, new Point(-scale * 0.6, -scale * 0.35), new Point(-scale * 0.6 - jet, -scale * 0.35));
                else context.DrawLine(rcsPen, new Point(scale * 0.6, -scale * 0.35), new Point(scale * 0.6 + jet, -scale * 0.35));
            }

            // Landing legs
            var legPen = new Pen(new SolidColorBrush(isBest ? Color.Parse("#CBD5E1") : Color.Parse("#64748B"), isBest ? 0.95 : 0.65), isBest ? 1.6 : 1.0);
            context.DrawLine(legPen, new Point(-scale * 0.45, scale * 0.35), new Point(-scale * 0.95, scale * 0.92));
            context.DrawLine(legPen, new Point(scale * 0.45, scale * 0.35), new Point(scale * 0.95, scale * 0.92));

            // Hull capsule
            var hull = new StreamGeometry();
            using (var g = hull.Open())
            {
                g.BeginFigure(new Point(0, -scale * 0.95), isFilled: true);
                g.LineTo(new Point(scale * 0.62, -scale * 0.15));
                g.LineTo(new Point(scale * 0.50, scale * 0.52));
                g.LineTo(new Point(-scale * 0.50, scale * 0.52));
                g.LineTo(new Point(-scale * 0.62, -scale * 0.15));
                g.EndFigure(isClosed: true);
            }
            var hullFill = isBest
                ? new SolidColorBrush(cur.State == 1 ? Color.Parse("#ECFDF5") : Color.Parse("#F8FAFC"))
                : new SolidColorBrush(track.LandedSafely ? Color.Parse("#34D399") : Color.Parse("#94A3B8"), 0.58);
            var hullStroke = new Pen(new SolidColorBrush(isBest ? Color.Parse("#38BDF8") : Color.Parse("#475569"), isBest ? 0.95 : 0.5), isBest ? 1.5 : 0.9);
            context.DrawGeometry(hullFill, hullStroke, hull);

            // Cockpit visor
            if (isBest)
                context.DrawEllipse(new SolidColorBrush(Color.Parse("#38BDF8")), null, new Point(0, -scale * 0.18), scale * 0.25, scale * 0.20);
        }
    }

    private void DrawHud(DrawingContext context, Rect sq, LanderTrack best)
    {
        if (_frame == null) return;
        int idx = Math.Min(_playStep, best.Steps.Length - 1);
        var s = best.Steps[idx];
        string status = s.State == 1 ? "TOUCHDOWN" : s.State == 2 ? "IMPACT" : "DESCENT";
        string hud = FormattableString.Invariant(
            $"Gen {_frame.Generation:N0} · {status} · fuel {s.Fuel * 100:0}% · {_frame.LandedCount}/{_frame.PopulationSize} landed · F̄={_frame.MeanF:0.00} CR̄={_frame.MeanCr:0.00}");
        var dot = new SolidColorBrush(_frame.BestIsFeasible ? Color.Parse("#10B981") : Color.Parse("#F59E0B"));
        Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), hud, dot: dot);
    }

    private static (float, float, float, float)[] BuildStars()
    {
        var rng = new Random(1337);
        var arr = new (float, float, float, float)[90];
        for (int i = 0; i < arr.Length; i++)
            arr[i] = ((float)rng.NextDouble(), (float)(rng.NextDouble() * 0.72), (float)(0.7 + rng.NextDouble() * 1.4), (float)(0.22 + rng.NextDouble() * 0.65));
        return arr;
    }
}

/// <summary>Live SHADE Differential Evolution chart: plots adaptive F̄ and CR̄ alongside landing progress.</summary>
public sealed class ShadeParamChart : Control
{
    private const double LeftMargin = 42, RightMargin = 10, TopMargin = 6, BottomMargin = 19;
    private readonly List<DeTelemetrySample> _samples = [];
    private bool _logX;

    public bool LogX { get => _logX; set { _logX = value; InvalidateVisual(); } }
    public void Clear() { _samples.Clear(); InvalidateVisual(); }
    public void Add(DeTelemetrySample s)
    {
        if (_samples.Count > 0 && _samples[^1].Generation == s.Generation) _samples[^1] = s;
        else _samples.Add(s);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_samples.Count == 0)
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "No SHADE history yet", "Tracks adaptive scale factor F̄ and crossover rate CR̄");
            return;
        }

        int maxGen = Math.Max(1, _samples[^1].Generation);
        double w = Math.Max(1, Bounds.Width - LeftMargin - RightMargin);
        double h = Math.Max(1, Bounds.Height - TopMargin - BottomMargin);
        double baseY = TopMargin + h;
        double X(double g) => ChartAxis.MapX(g, maxGen, LeftMargin, w, _logX);
        double Y(double v) => ChartAxis.MapY(v, 0, 1, TopMargin, h, logY: false);

        var gridPen = new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1, new DashStyle([3, 3], 0));
        var muted = Ui.Resolve(this, Ui.TextMuted);
        ChartAxis.DrawYAxis(context, 0, 1, LeftMargin, w, TopMargin, h, false, false, gridPen, muted);
        ChartAxis.DrawXAxis(context, maxGen, LeftMargin, w, TopMargin, baseY, Bounds.Height - BottomMargin + 4, _logX, gridPen, muted);

        void DrawCurve(Func<DeTelemetrySample, double> sel, IBrush brush)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(X(_samples[0].Generation), Y(sel(_samples[0]))), isFilled: false);
                for (int i = 1; i < _samples.Count; i++)
                    g.LineTo(new Point(X(_samples[i].Generation), Y(sel(_samples[i]))));
                g.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, new Pen(brush, 1.9, lineJoin: PenLineJoin.Round), geo);
        }

        DrawCurve(s => s.MeanF, Ui.Resolve(this, Ui.Accent));
        DrawCurve(s => s.MeanCr, Ui.Resolve(this, Ui.Warning));
    }
}

/// <summary>
/// Lunar Lander Swarm demo powered by <see cref="DifferentialEvolution{TGenome}"/> (SHADE):
/// evolves neural flight controllers to land an entire fleet softly inside lunar canyons.
/// </summary>
public sealed class LanderPage : RunPage
{
    private readonly LanderCanvas _canvas = new();
    private readonly ProgressChart _progress = new() { Height = 74 };
    private readonly ShadeParamChart _shadeChart = new() { Height = 74 };

    private readonly TextBlock _gen = Value(), _bestCost = Value(highlight: true), _landed = Value(), _meanF = Value();
    private readonly TextBlock _meanCr = Value(), _archive = Value(), _genTime = Value(), _elapsed = Value();

    private readonly ComboBox _course, _strategy;
    private readonly NumericUpDown _hidden, _population;
    private readonly CheckBox _showSwarm, _showTrails, _adaptiveShade;
    private Solution<LanderBrain>? _warmBest;
    private int _warmHidden;

    public LanderPage() : base(generationsPerSecond: 60)
    {
        _course = new ComboBox { ItemsSource = LanderCourse.All, SelectedIndex = 0 };
        AddButton("Reset canyon", () =>
        {
            if (_course.SelectedItem is LanderCourse c) { _canvas.LoadCourse(c); RestartIfActive(); }
        });
        AddParameter("Lunar canyon", _course);
        _hidden = AddNumber("Hidden neurons", 4, 14, 8, 2);

        _showSwarm = new CheckBox { Content = "Show full lander swarm", IsChecked = true };
        _showTrails = new CheckBox { Content = "Show trajectory trails", IsChecked = true };
        AddParameter("Display", new StackPanel { Spacing = 4, Children = { _showSwarm, _showTrails } });

        _strategy = new ComboBox { ItemsSource = Enum.GetValues<DeStrategy>(), SelectedItem = DeStrategy.CurrentToPBest1 };
        AddParameter("DE strategy", _strategy);
        _adaptiveShade = new CheckBox { Content = "SHADE adaptive F / CR", IsChecked = true };
        AddParameter("Adaptation", _adaptiveShade);
        _population = AddEngineNumber("Population size", 16, 200, 48, 8);

        _course.SelectionChanged += (_, _) =>
        {
            if (_course.SelectedItem is LanderCourse c) { _canvas.LoadCourse(c); RestartIfActive(); }
        };
        _showSwarm.IsCheckedChanged += (_, _) => { _canvas.ShowSwarm = _showSwarm.IsChecked == true; _canvas.InvalidateVisual(); };
        _showTrails.IsCheckedChanged += (_, _) => { _canvas.ShowTrails = _showTrails.IsChecked == true; _canvas.InvalidateVisual(); };
        _canvas.CourseEdited += RestartIfActive;

        var kpis = BuildKpiStrip(
            ("Generation", _gen),
            ("Best fuel cost", _bestCost),
            ("Safe landings", _landed),
            ("SHADE F̄", _meanF),
            ("SHADE CR̄", _meanCr),
            ("DE Archive", _archive),
            ("Time / gen", _genTime),
            ("Elapsed", _elapsed));

        var logToggle = BuildLogXToggle(logX => { _progress.LogX = logX; _shadeChart.LogX = logX; });
        var chartGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*") };
        var fitCard = Group("Best landing cost (feasible)", _progress, headerRight: logToggle);
        var shadeCard = Group("SHADE adaptive F̄ / CR̄", _shadeChart, headerRight: BuildShadeLegend());
        Grid.SetColumn(shadeCard, 2);
        chartGrid.Children.Add(fitCard);
        chartGrid.Children.Add(shadeCard);

        Build("Lunar Lander Swarm", Group("Live neural descent simulation (SHADE DE)", _canvas),
            "Differential Evolution (SHADE) evolves neural flight controllers whose coupled weights stabilize attitude, dodge canyon walls, and stick fuel-efficient touchdowns. Drag the emerald pad to relocate the landing zone.",
            kpis, chartGrid);
    }

    protected override Action<RunContext> Prepare(bool warm)
    {
        int hidden = ReadInt(_hidden);
        var problem = new LanderProblem(_canvas.Course, hidden);
        bool adaptive = _adaptiveShade.IsChecked == true;
        var options = new DeOptions
        {
            PopulationSize = ReadInt(_population),
            Strategy = _strategy.SelectedItem is DeStrategy s ? s : DeStrategy.CurrentToPBest1,
            ScaleFactor = adaptive ? null : 0.55f,
            CrossoverRate = adaptive ? null : 0.85f,
            MaxDegreeOfParallelism = EngineThreads,
        };

        _progress.Clear();
        _shadeChart.Clear();
        if (!warm)
        {
            _warmBest = null;
            _canvas.ClearFrame();
        }

        var seed = warm && _warmHidden == hidden ? _warmBest : null;
        return run => Work(run, problem, options, seed);
    }

    private void Work(RunContext run, LanderProblem problem, DeOptions options, Solution<LanderBrain>? warmSeed)
    {
        var de = new DifferentialEvolution<LanderBrain>(problem, options);
        if (warmSeed != null) de.Inject(warmSeed.Genome, Math.Clamp(de.PopulationSize / 10, 1, 6));

        var improvements = new List<Improvement>();
        var elapsed = de.Elapsed;
        double genMs = 0;

        void Note(DifferentialEvolution<LanderBrain> eng)
        {
            if (eng.BestIsFeasible) improvements.Add(new(eng.Generation, eng.BestFitness));
        }

        void Publish()
        {
            var ws = problem.CreateWorkspace();
            var stepBuf = new LanderStep[LanderProblem.MaxSteps];
            int pop = de.PopulationSize;
            int landed = 0;
            for (int i = 0; i < pop; i++)
                if (de.GetViolation(i) == 0.0) landed++;

            int showCount = Math.Min(pop, 22);
            var swarm = new List<LanderTrack>(showCount + 1);

            // Always put Best first
            var bestSim = problem.Simulate(de.Best.Weights, ws.Hidden, stepBuf);
            swarm.Add(new(stepBuf[..bestSim.Steps].ToArray(), bestSim.LandedSafely, IsBest: true, bestSim.FuelUsed));

            int stride = Math.Max(1, pop / showCount);
            for (int i = 0; i < pop && swarm.Count <= showCount; i += stride)
            {
                if (i == de.BestIndex) continue;
                var sim = problem.Simulate(de[i].Weights, ws.Hidden, stepBuf);
                swarm.Add(new(stepBuf[..sim.Steps].ToArray(), sim.LandedSafely, IsBest: false, sim.FuelUsed));
            }

            var frame = new LanderFrame(
                de.Generation, pop, landed, de.BestFitness, de.BestViolation, de.BestIsFeasible,
                de.MeanScaleFactor, de.MeanCrossoverRate, de.ArchiveCount, genMs, de.Elapsed,
                problem.Course, [.. swarm]);

            var bestSnap = de.SnapshotBest();
            Improvement[] newImps = [.. improvements];
            improvements.Clear();
            var sample = new DeTelemetrySample(de.Generation, de.BestFitness, de.BestIsFeasible, de.MeanScaleFactor, de.MeanCrossoverRate);

            run.Post(() =>
            {
                _warmBest = bestSnap;
                _warmHidden = problem.Hidden;
                _canvas.UpdateFrame(frame);
                _progress.Add(newImps, frame.Generation);
                _shadeChart.Add(sample);
                ShowStats(frame);
            });
        }

        Note(de);
        de.BestImproved += Note;
        de.GenerationCompleted += eng =>
        {
            genMs = (eng.Elapsed - elapsed).TotalMilliseconds;
            elapsed = eng.Elapsed;
            run.AfterGeneration(Publish);
        };

        Publish();
        run.WaitWhilePaused();
        de.Run(int.MaxValue, run.Token);
    }

    private void ShowStats(LanderFrame f)
    {
        _gen.Text = f.Generation.ToString("N0", CultureInfo.InvariantCulture);
        _bestCost.Text = f.BestIsFeasible
            ? f.BestCost.ToString("0.000", CultureInfo.InvariantCulture)
            : FormattableString.Invariant($"viol {f.BestViolation:0.00}");
        _bestCost[!TextBlock.ForegroundProperty] = Ui.Dynamic(f.BestIsFeasible ? Ui.Accent : Ui.Warning);
        _landed.Text = FormattableString.Invariant($"{f.LandedCount} / {f.PopulationSize}");
        _landed[!TextBlock.ForegroundProperty] = Ui.Dynamic(f.LandedCount > 0 ? Ui.Success : Ui.TextMuted);
        _meanF.Text = f.MeanF.ToString("0.000", CultureInfo.InvariantCulture);
        _meanCr.Text = f.MeanCr.ToString("0.000", CultureInfo.InvariantCulture);
        _archive.Text = f.ArchiveCount.ToString("N0", CultureInfo.InvariantCulture);
        if (f.GenMs > 0) _genTime.Text = f.GenMs.ToString("0.00", CultureInfo.InvariantCulture) + " ms";
        _elapsed.Text = f.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
    }

    private static TextBlock Value(bool highlight = false)
    {
        var tb = new TextBlock { Text = "–", FontSize = 14, FontWeight = FontWeight.SemiBold, FontFamily = Ui.MonoFont };
        if (highlight) tb[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.Accent);
        return tb;
    }

    private static Border BuildKpiStrip(params (string Label, TextBlock Value)[] items)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*,12,*,12,*"), RowDefinitions = new RowDefinitions("Auto,8,Auto") };
        for (int i = 0; i < items.Length; i++)
        {
            var label = new TextBlock { Text = items[i].Label.ToUpperInvariant(), FontSize = 10, FontWeight = FontWeight.SemiBold, LetterSpacing = 0.5 };
            label[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
            var cell = new StackPanel { Spacing = 2, Children = { label, items[i].Value } };
            Grid.SetRow(cell, i / 4 * 2);
            Grid.SetColumn(cell, i % 4 * 2);
            grid.Children.Add(cell);
        }
        return Ui.Card(grid, padding: new Thickness(14, 10));
    }

    private static StackPanel BuildShadeLegend()
    {
        static StackPanel Item(string label, string colorKey)
        {
            var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
            dot[!Shape.FillProperty] = Ui.Dynamic(colorKey);
            var tb = new TextBlock { Text = label, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
            tb[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { dot, tb } };
        }
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { Item("Mean F", Ui.Accent), Item("Mean CR", Ui.Warning) } };
    }

    private static Border BuildLogXToggle(Action<bool> onLogX)
    {
        bool logX = false;
        var btn = new Button { Classes = { "seg" }, Content = "Log X" };
        btn.Click += (_, _) => { logX = !logX; btn.Classes.Set("active", logX); onLogX(logX); };
        var pill = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(2), Child = btn };
        pill[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgWell);
        pill[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);
        return pill;
    }
}
