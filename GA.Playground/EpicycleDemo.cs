using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>
/// One spinning epicycle wheel: all floats in [-1, 1] so the gene can be both variable-length and sized at run time.
/// <see cref="Frequency"/> maps to an integer harmonic in [-HarmonicLimit, +HarmonicLimit] \ {0}, one bucket per harmonic, so a
/// small mutation steps to a neighbouring harmonic. <see cref="X"/> and <see cref="Y"/> are the wheel's complex coefficient
/// (radius and phase) in Cartesian form: the error is a smooth bowl in them, with no phase wrap-around at the domain edges.
/// Both are squared with their sign kept, so small wheels get finer steps.
/// </summary>
public record struct Arm(float Frequency, float X, float Y)
{
    public const int HarmonicLimit = 20;
    public const float MaxRadius = 0.48f;

    public static float Scale(float u) => u * MathF.Abs(u) * MaxRadius;

    public Vector2 Coefficient => new(Scale(X), Scale(Y));

    public int EffectiveFrequency(int maxHarmonic)
    {
        int bucket = Math.Clamp((int)MathF.Floor((Frequency + 1) * HarmonicLimit), 0, 2 * HarmonicLimit - 1);
        int f = bucket < HarmonicLimit ? bucket - HarmonicLimit : bucket - HarmonicLimit + 1;
        if (Math.Abs(f) <= maxHarmonic) return f;
        int folded = (Math.Abs(f) - 1) % maxHarmonic + 1; // folds rather than clamps, so a uniform draw stays uniform
        return f < 0 ? -folded : folded;
    }

    public static float EncodeFrequency(int f) => ((f < 0 ? f + HarmonicLimit : f + HarmonicLimit - 1) + 0.5f) / HarmonicLimit - 1;

    /// <summary>
    /// Makes the initial wheels and the ones <c>[LengthMutation]</c> inserts: small, so an insert barely disturbs a good curve,
    /// with half of them on a low harmonic and half on any harmonic, so sharp corners can still find their fine harmonics.
    /// </summary>
    [Random]
    public static Arm Create(ref Rng rng)
    {
        int f = rng.NextFloat() < 0.5f
            ? Math.Min(HarmonicLimit, 1 + (int)(rng.NextExponential() * 2.5))
            : 1 + rng.NextInt(HarmonicLimit);
        if (rng.NextFloat() < 0.5f) f = -f;
        float r = 0.30f * rng.NextFloat();
        var (sin, cos) = MathF.SinCos(MathF.Tau * rng.NextFloat());
        return new(EncodeFrequency(f), r * cos, r * sin);
    }
}

/// <summary>
/// A variable-length chain of orbiting epicycle wheels, with its upper bound chosen at run time via <see cref="Gene.Runtime"/>.
/// Cut-and-splice crossover combines sub-chains from two parents, while <c>[LengthMutation]</c> grows or prunes wheels.
/// </summary>
[Genome]
public readonly ref partial struct EpicycleChain
{
    [Gene, Domain(-0.15, 0.15), GaussianMutation(0.02)]
    public partial ref Vector2 Offset { get; }

    [Gene(MinLength = 1, MaxLength = Gene.Runtime), Domain(-1, 1), GaussianMutation(0.01), LengthMutation(Insert = 0.10, Delete = 0.06)]
    public partial Span<Arm> Arms { get; }
}

/// <summary>Named preset closed curves and arc-length resampling for custom sketches.</summary>
public sealed record TargetShape(string Name, Vector2[] Points)
{
    public const int Samples = 96;

    public static readonly TargetShape[] Presets =
    [
        new("Heart", SampleParametric(t =>
        {
            float s = MathF.Sin(t);
            float x = 16 * s * s * s;
            float y = -(13 * MathF.Cos(t) - 5 * MathF.Cos(2 * t) - 2 * MathF.Cos(3 * t) - MathF.Cos(4 * t));
            return new Vector2(x, y);
        })),
        new("5-Point Star", SampleStar(5, 0.42f)),
        new("Butterfly", SampleParametric(t =>
        {
            float r = MathF.Exp(MathF.Cos(t)) - 2 * MathF.Cos(4 * t);
            return new Vector2(MathF.Sin(t) * r, -MathF.Cos(t) * r);
        })),
        new("Clover", SampleParametric(t =>
        {
            float r = 0.55f + 0.45f * MathF.Cos(4 * t);
            return new Vector2(r * MathF.Cos(t), r * MathF.Sin(t));
        })),
        new("Gear", SampleParametric(t =>
        {
            float r = 0.80f + 0.16f * MathF.Tanh(5 * MathF.Cos(8 * t));
            return new Vector2(r * MathF.Cos(t), r * MathF.Sin(t));
        })),
        new("Infinity", SampleParametric(t => new Vector2(MathF.Sin(t), 0.72f * MathF.Sin(t) * MathF.Cos(t)))),
    ];

    public override string ToString() => Name;

    private static Vector2[] SampleParametric(Func<float, Vector2> curve)
    {
        const int dense = 512;
        var raw = new Vector2[dense];
        for (int i = 0; i < dense; i++) raw[i] = curve(MathF.Tau * i / dense);
        return ResampleClosed(raw, Samples);
    }

    private static Vector2[] SampleStar(int points, float innerRatio)
    {
        var raw = new Vector2[points * 2];
        for (int i = 0; i < raw.Length; i++)
        {
            float a = -MathF.PI / 2 + MathF.Tau * i / raw.Length;
            float r = i % 2 == 0 ? 1f : innerRatio;
            raw[i] = new Vector2(r * MathF.Cos(a), r * MathF.Sin(a));
        }
        return ResampleClosed(raw, Samples);
    }

    /// <summary>Resamples any closed polygon into evenly spaced arc-length points centered at the origin with radius ~0.38.</summary>
    public static Vector2[] ResampleClosed(ReadOnlySpan<Vector2> raw, int count)
    {
        int n = raw.Length;
        var cum = new float[n + 1];
        for (int i = 0; i < n; i++)
            cum[i + 1] = cum[i] + Vector2.Distance(raw[i], raw[(i + 1) % n]);
        float total = Math.Max(1e-5f, cum[n]);

        var resampled = new Vector2[count];
        int seg = 0;
        Vector2 centroid = Vector2.Zero;
        for (int i = 0; i < count; i++)
        {
            float dist = total * i / count;
            while (seg + 1 < n && cum[seg + 1] < dist) seg++;
            float segLen = Math.Max(1e-6f, cum[seg + 1] - cum[seg]);
            float f = Math.Clamp((dist - cum[seg]) / segLen, 0, 1);
            var pt = Vector2.Lerp(raw[seg], raw[(seg + 1) % n], f);
            resampled[i] = pt;
            centroid += pt;
        }
        centroid /= count;

        float maxR = 1e-5f;
        for (int i = 0; i < count; i++)
        {
            resampled[i] -= centroid;
            maxR = Math.Max(maxR, resampled[i].Length());
        }
        float scale = 0.37f / maxR;
        for (int i = 0; i < count; i++) resampled[i] *= scale;
        return resampled;
    }
}

/// <summary>Reusable per-thread curve buffer for evaluating epicycles without allocations.</summary>
public sealed class CurveBuffer(int samples)
{
    public readonly float[] X = new float[samples];
    public readonly float[] Y = new float[samples];
}

/// <summary>
/// Minimizes the RMS distance between the epicycle curve and the target silhouette, scaled up by a small relative cost per arm
/// so redundant wheels are pruned by <c>[LengthMutation]</c>. The cost is relative, so a wheel that removes a given share of the
/// remaining error is worth keeping at any precision; an absolute cost would stop adding detail once the error got small.
/// </summary>
[Problem]
public sealed partial class EpicycleProblem
{
    private readonly Vector2[] _target;
    private readonly int _maxArms, _maxHarmonic;
    private readonly float _armPenalty;
    private readonly float[] _cosTable, _sinTable; // [freqIndex * Samples + sample]

    public EpicycleProblem(Vector2[] target, int maxArms, int maxHarmonic, float armPenalty)
    {
        (_target, _maxArms, _maxHarmonic, _armPenalty) = (target, maxArms, maxHarmonic, armPenalty);
        int samples = target.Length;
        int freqs = 2 * maxHarmonic + 1;
        _cosTable = new float[freqs * samples];
        _sinTable = new float[freqs * samples];
        for (int f = -maxHarmonic; f <= maxHarmonic; f++)
        {
            int row = (f + maxHarmonic) * samples;
            for (int m = 0; m < samples; m++)
            {
                var (sin, cos) = MathF.SinCos(f * MathF.Tau * m / samples);
                _cosTable[row + m] = cos;
                _sinTable[row + m] = sin;
            }
        }
    }

    public int MaxArms => _maxArms;
    public int MaxHarmonic => _maxHarmonic;
    public int Samples => _target.Length;

    [Shape]
    public EpicycleChain.Shape Shape() => new(armsMaxLength: _maxArms);

    /// <summary>
    /// Keeps one wheel per harmonic, in the order 1, -1, 2, -2, ... Wheels of the same harmonic add up to a single one, so more
    /// of them cost arms without drawing anything new. The order makes a splice take the low harmonics from one parent and the
    /// high ones from the other.
    /// </summary>
    [Repair]
    public void OneWheelPerHarmonic(EpicycleChain g)
    {
        var arms = g.Arms;
        ulong taken = 0;
        int count = 0;
        for (int i = 0; i < arms.Length; i++)
        {
            var arm = arms[i];
            int rank = Rank(arm);
            if ((taken >> rank & 1) != 0) continue;
            taken |= 1UL << rank;
            int at = count++;
            for (; at > 0 && Rank(arms[at - 1]) > rank; at--) arms[at] = arms[at - 1];
            arms[at] = arm;
        }
        g.SetArmsLength(count);
    }

    private int Rank(Arm arm)
    {
        int f = arm.EffectiveFrequency(_maxHarmonic);
        return 2 * Math.Abs(f) - (f > 0 ? 1 : 0);
    }

    [Workspace]
    public CurveBuffer CreateBuffer() => new(_target.Length);

    [Fitness(Goal.Minimize)]
    public double Error(EpicycleChain g, CurveBuffer buffer)
    {
        return EvaluateRmse(g, buffer) * (1 + _armPenalty * g.Arms.Length);
    }

    public double EvaluateRmse(EpicycleChain g, CurveBuffer buffer)
    {
        int n = _target.Length;
        var xs = buffer.X.AsSpan();
        var ys = buffer.Y.AsSpan();
        xs.Fill(g.Offset.X);
        ys.Fill(g.Offset.Y);

        foreach (var arm in g.Arms)
        {
            float a = Arm.Scale(arm.X), b = Arm.Scale(arm.Y);
            int row = (arm.EffectiveFrequency(_maxHarmonic) + _maxHarmonic) * n;
            var cosRow = _cosTable.AsSpan(row, n);
            var sinRow = _sinTable.AsSpan(row, n);
            for (int m = 0; m < n; m++)
            {
                float c = cosRow[m], s = sinRow[m];
                xs[m] += a * c - b * s;
                ys[m] += b * c + a * s;
            }
        }

        double sumSq = 0;
        for (int m = 0; m < n; m++)
        {
            float dx = xs[m] - _target[m].X, dy = ys[m] - _target[m].Y;
            sumSq += dx * dx + dy * dy;
        }
        return Math.Sqrt(sumSq / n);
    }
}

public readonly record struct DrawnArm(float Radius, int Frequency, float Phase);

public sealed record EpicycleFrame(int Generation, int MaxArms, double Rmse, Vector2 Offset, DrawnArm[] Arms, Vector2[] Curve);

/// <summary>Animates the evolved orbiting epicycle mechanism and lets the user sketch custom closed shapes.</summary>
public sealed class EpicycleView : UnitCanvas
{
    private static readonly Color TrailColor = Color.Parse("#38BDF8");
    private static readonly Color TrailColorLight = Color.Parse("#2563EB");
    private static readonly Color ArmColor = Color.Parse("#F59E0B");
    private static readonly Color ArmColorLight = Color.Parse("#D97706");

    private readonly DispatcherTimer _timer;
    private readonly List<Vector2> _sketch = [];
    private EpicycleFrame? _frame;
    private Vector2[] _target = TargetShape.Presets[0].Points;
    private bool _sketching;
    private double _angle;
    private long _lastTick = Stopwatch.GetTimestamp();

    public EpicycleView()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) => Advance());
        _timer.Stop();
    }

    public Vector2[] Target
    {
        get => _target;
        set { _target = value; InvalidateVisual(); }
    }

    public EpicycleFrame? Frame
    {
        get => _frame;
        set { _frame = value; InvalidateVisual(); }
    }

    /// <summary>Raised when the user finishes sketching a custom closed curve on the canvas.</summary>
    public event Action<Vector2[]>? Sketched;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastTick = Stopwatch.GetTimestamp();
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void Advance()
    {
        double dt = Math.Min(0.1, Stopwatch.GetElapsedTime(_lastTick).TotalSeconds);
        _lastTick = Stopwatch.GetTimestamp();
        if (_frame == null) return;
        _angle = (_angle + dt * (Math.Tau / 5.5)) % Math.Tau;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        _sketch.Clear();
        _sketching = true;
        AddSketchPoint(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (!_sketching) return;
        AddSketchPoint(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (!_sketching) return;
        _sketching = false;
        if (_sketch.Count >= 12)
        {
            var points = TargetShape.ResampleClosed([.. _sketch], TargetShape.Samples);
            _target = points;
            Sketched?.Invoke(points);
        }
        _sketch.Clear();
        InvalidateVisual();
    }

    private void AddSketchPoint(Point p)
    {
        var u = ToUnit(p);
        var v = new Vector2((float)(u.X - 0.5), (float)(u.Y - 0.5));
        if (_sketch.Count == 0 || Vector2.Distance(_sketch[^1], v) > 0.008f)
            _sketch.Add(v);
    }

    private Point ToCanvas(Vector2 centered) => ToScreen(0.5 + centered.X, 0.5 + centered.Y);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var sq = Square;
        bool dark = Ui.IsDark(this);

        using (context.PushClip(new RoundedRect(sq, 6)))
        {
            // Drafting background + subtle polar reticle
            context.DrawRectangle(Ui.Resolve(this, Ui.BgWell), null, sq);
            var reticlePen = new Pen(new SolidColorBrush(dark ? Colors.White : Colors.Black, dark ? 0.055 : 0.06), 1);
            var center = ToScreen(0.5, 0.5);
            context.DrawLine(reticlePen, ToScreen(0.5, 0), ToScreen(0.5, 1));
            context.DrawLine(reticlePen, ToScreen(0, 0.5), ToScreen(1, 0.5));
            foreach (double r in new[] { 0.14, 0.27, 0.40 })
                context.DrawEllipse(null, reticlePen, center, r * sq.Width, r * sq.Height);

            // Target silhouette (soft dashed guide)
            if (_target.Length > 2)
            {
                var targetGeo = BuildClosed(_target);
                var targetPen = new Pen(new SolidColorBrush(dark ? Colors.White : Colors.Black, dark ? 0.20 : 0.22), 1.6, new DashStyle([5, 4], 0));
                context.DrawGeometry(null, targetPen, targetGeo);
            }

            // Live freehand sketch stroke
            if (_sketching && _sketch.Count > 1)
            {
                var sketchGeo = new StreamGeometry();
                using (var g = sketchGeo.Open())
                {
                    g.BeginFigure(ToCanvas(_sketch[0]), false);
                    for (int i = 1; i < _sketch.Count; i++) g.LineTo(ToCanvas(_sketch[i]));
                    g.EndFigure(false);
                }
                context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#F97316")), 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), sketchGeo);
            }

            if (_frame != null)
            {
                var trailBase = dark ? TrailColor : TrailColorLight;
                var armBase = dark ? ArmColor : ArmColorLight;

                // Full evolved curve (soft translucent glow + crisp core)
                var curveGeo = BuildClosed(_frame.Curve);
                context.DrawGeometry(null, new Pen(new SolidColorBrush(trailBase, dark ? 0.16 : 0.14), 6, lineJoin: PenLineJoin.Round), curveGeo);
                context.DrawGeometry(null, new Pen(new SolidColorBrush(trailBase, dark ? 0.42 : 0.45), 1.8, lineJoin: PenLineJoin.Round), curveGeo);

                // Bright comet arc trailing behind the current moving stylus
                int total = _frame.Curve.Length;
                int head = (int)Math.Floor(_angle / Math.Tau * total) % total;
                int tailLen = (int)(total * 0.55);
                var comet = new StreamGeometry();
                using (var g = comet.Open())
                {
                    int first = (head - tailLen + total) % total;
                    g.BeginFigure(ToCanvas(_frame.Curve[first]), false);
                    for (int k = 1; k <= tailLen; k++)
                        g.LineTo(ToCanvas(_frame.Curve[(first + k) % total]));
                    g.EndFigure(false);
                }
                context.DrawGeometry(null, new Pen(new SolidColorBrush(trailBase), 2.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), comet);

                // Orbiting epicycle clockwork mechanism (sorted largest-radius first)
                var orbitPen = new Pen(new SolidColorBrush(armBase, dark ? 0.24 : 0.30), 1.1);
                var spokePen = new Pen(new SolidColorBrush(armBase, dark ? 0.85 : 0.90), 1.7, lineCap: PenLineCap.Round);
                var pinBrush = Ui.Resolve(this, Ui.BgCard);
                var pinPen = new Pen(new SolidColorBrush(armBase), 1.4);

                Vector2 pos = _frame.Offset;
                var originScreen = ToCanvas(pos);
                context.DrawEllipse(pinBrush, pinPen, originScreen, 3, 3);
                foreach (var arm in _frame.Arms)
                {
                    var from = ToCanvas(pos);
                    double radPx = arm.Radius * sq.Width;
                    if (radPx >= 2) context.DrawEllipse(null, orbitPen, from, radPx, radPx);
                    double a = arm.Frequency * _angle + arm.Phase;
                    pos += new Vector2((float)(arm.Radius * Math.Cos(a)), (float)(arm.Radius * Math.Sin(a)));
                    var to = ToCanvas(pos);
                    context.DrawLine(spokePen, from, to);
                    context.DrawEllipse(pinBrush, pinPen, to, 2.5, 2.5);
                }

                // Luminous stylus tip
                var tip = ToCanvas(pos);
                context.DrawEllipse(new SolidColorBrush(trailBase, 0.28), null, tip, 9, 9);
                context.DrawEllipse(new SolidColorBrush(trailBase), new Pen(Brushes.White, 1.5), tip, 4, 4);

                // Top-left live HUD pill
                Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10),
                    FormattableString.Invariant($"Gen {_frame.Generation}  ·  {_frame.Arms.Length} / {_frame.MaxArms} arms  ·  RMSE {_frame.Rmse:0.0000}"),
                    dot: new SolidColorBrush(trailBase));
            }
            else if (!_sketching)
            {
                Ui.DrawEmptyState(context, this, sq, "Epicycle clockwork ready", "Press Start, or drag here to sketch your own closed shape");
            }
        }
        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }

    private StreamGeometry BuildClosed(Vector2[] pts)
    {
        var geo = new StreamGeometry();
        using var g = geo.Open();
        g.BeginFigure(ToCanvas(pts[0]), false);
        for (int i = 1; i < pts.Length; i++) g.LineTo(ToCanvas(pts[i]));
        g.EndFigure(true);
        return geo;
    }
}

public sealed class EpicyclePage : DemoPage<EpicycleChain, EpicycleFrame>
{
    protected override string FitnessName => "error";
    protected override string FormatFitness(double value) => FormattableString.Invariant($"{value:0.00000}");

    private const string CustomLabel = "Custom sketch";

    private readonly EpicycleView _view = new();
    private readonly ComboBox _shape;
    private readonly NumericUpDown _maxArms, _maxHarmonic, _armPenalty;
    private bool _suppressShapeChange;

    public EpicyclePage() : base(new EngineDefaults(Population: 200, Tournament: 4, MutationRate: 0.015, GenerationsPerSecond: 60))
    {
        _shape = new ComboBox
        {
            ItemsSource = TargetShape.Presets.Cast<object>().Append(CustomLabel).ToArray(),
            SelectedIndex = 0,
        };
        AddParameter("Target shape", _shape);
        _maxArms = AddNumber("Max arms", 2, 40, 32, 2);
        _maxHarmonic = AddNumber("Max harmonic", 2, Arm.HarmonicLimit, Arm.HarmonicLimit, 1);
        _armPenalty = AddNumber("Arm cost (%)", 0, 10, 1, 0.25);

        _shape.SelectionChanged += (_, _) =>
        {
            if (_suppressShapeChange || _shape.SelectedItem is not TargetShape preset) return;
            _view.Target = preset.Points;
            _view.Frame = null;
            RestartIfActive();
        };

        _view.Sketched += _ =>
        {
            _suppressShapeChange = true;
            _shape.SelectedItem = CustomLabel;
            _suppressShapeChange = false;
            _view.Frame = null;
            RestartIfActive();
        };

        Build("Fourier Epicycles", Group("Harmonic clockwork", _view, headerRight: Ui.HintBadge("Drag to sketch custom shape")),
            "Variable-length runtime-sized genome (cut-and-splice + [LengthMutation]). Evolves how many spinning wheels are needed to trace any shape — drag to draw your own.");
    }

    protected override IProblem<EpicycleChain> CreateProblem() =>
        new EpicycleProblem([.. _view.Target], ReadInt(_maxArms), ReadInt(_maxHarmonic), (float)(Read(_armPenalty) / 100));

    protected override void SeedWarm(GeneticAlgorithm<EpicycleChain> ga, Solution<EpicycleChain> previous, int count)
    {
        if (previous.Genome.ArmsMaxLength == ga.Best.ArmsMaxLength) ga.Inject(previous.Genome, count);
    }

    protected override EpicycleFrame Capture(GeneticAlgorithm<EpicycleChain> ga)
    {
        var problem = (EpicycleProblem)ga.Problem;
        var best = ga.Best;
        var buffer = problem.CreateBuffer();
        double rmse = problem.EvaluateRmse(best, buffer);

        var arms = new List<DrawnArm>(best.Arms.Length);
        foreach (var arm in best.Arms)
        {
            var c = arm.Coefficient;
            float r = c.Length();
            if (r >= 1e-4f) arms.Add(new DrawnArm(r, arm.EffectiveFrequency(problem.MaxHarmonic), MathF.Atan2(c.Y, c.X)));
        }
        arms.Sort((a, b) => b.Radius.CompareTo(a.Radius)); // largest wheel at the center

        var curve = new Vector2[problem.Samples];
        for (int i = 0; i < curve.Length; i++) curve[i] = new Vector2(buffer.X[i], buffer.Y[i]);
        return new EpicycleFrame(ga.Generation, problem.MaxArms, rmse, best.Offset, [.. arms], curve);
    }

    protected override void Show(EpicycleFrame frame) => _view.Frame = frame;
}
