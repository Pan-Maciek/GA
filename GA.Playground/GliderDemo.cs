using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>
/// Freeform 2D airfoil genome sized at run time via <see cref="Gene.Runtime"/>:
/// camber line heights, half-thickness distribution (CST-like Bernstein weights), and cruise angle of attack.
/// </summary>
[Genome]
public readonly ref partial struct AirfoilGenome
{
    [Gene, Domain(-2.0, 14.0), SbxCrossover(12), PolynomialMutation(18)]
    public partial ref float AngleOfAttackDeg { get; }

    // Smooth camber-line control heights along chord x in (0, 1)
    [Gene(Length = Gene.Runtime), Domain(-0.04, 0.14), SbxCrossover(12), PolynomialMutation(18)]
    public partial Span<float> Camber { get; }

    // Positive half-thickness Bernstein/CST shape weights along chord
    [Gene(Length = Gene.Runtime), Domain(0.03, 0.36), SbxCrossover(12), PolynomialMutation(18)]
    public partial Span<float> Thickness { get; }
}

/// <summary>
/// 3-objective aerodynamic evaluation — exercises <see cref="Nsga2{TGenome}"/>'s 3+ objective bitset front-peeling sorter.
/// Simultaneously trades off glide efficiency (<see cref="GlideRatio"/>), peak lift (<see cref="Lift"/>),
/// and internal structural/fuel volume (<see cref="PayloadArea"/>) under stall and geometric constraints.
/// </summary>
public readonly record struct AirfoilResult(
    [Objective(Goal.Maximize)] double GlideRatio,
    [Objective(Goal.Maximize)] double Lift,
    [Objective(Goal.Maximize)] double PayloadArea,
    [Constraint] double Violation);

public sealed record FlightRegime(string Name, float AspectRatio, float BaseSkinDrag, float StallMarginDeg)
{
    public static readonly FlightRegime[] All =
    [
        new("Solar Sailplane", AspectRatio: 13.0f, BaseSkinDrag: 0.0085f, StallMarginDeg: 13.5f),
        new("Cargo UAV Wing", AspectRatio: 7.5f, BaseSkinDrag: 0.0110f, StallMarginDeg: 14.5f),
        new("STOL Bush Plane", AspectRatio: 6.0f, BaseSkinDrag: 0.0125f, StallMarginDeg: 16.0f),
        new("Mars Thin-Air Glider", AspectRatio: 10.5f, BaseSkinDrag: 0.0170f, StallMarginDeg: 12.0f),
    ];

    public override string ToString() => Name;
}

/// <summary>Per-thread airfoil geometry &amp; Glauert quadrature buffers (zero allocations during evaluation).</summary>
public sealed class AirfoilWorkspace(int stations)
{
    public readonly float[] X = new float[stations];
    public readonly float[] CamberY = new float[stations];
    public readonly float[] HalfThick = new float[stations];
    public readonly float[] UpperY = new float[stations];
    public readonly float[] LowerY = new float[stations];
    public readonly float[] CpUpper = new float[stations];
    public readonly float[] CpLower = new float[stations];
}

/// <summary>
/// 3-objective thin-airfoil + Hoerner profile drag aerodynamic problem for <see cref="Nsga2{TGenome}"/>.
/// Computes Glauert camber-line integrals for lift and zero-lift angle, Hoerner thickness/camber profile drag,
/// induced drag, and internal cross-sectional payload area.
/// </summary>
[Problem]
public sealed partial class AirfoilProblem
{
    public const int Stations = 36;
    private static readonly float[] CosineX = BuildCosineStations(Stations);
    private static readonly float[] Theta = BuildThetas(Stations);

    public AirfoilProblem(FlightRegime regime, int controlPoints)
    {
        Regime = regime;
        ControlPoints = Math.Clamp(controlPoints, 3, 8);
    }

    public FlightRegime Regime { get; }
    public int ControlPoints { get; }

    [Shape]
    public AirfoilGenome.Shape Shape() => new(camberLength: ControlPoints, thicknessLength: ControlPoints);

    [Workspace]
    public static AirfoilWorkspace CreateWorkspace() => new(Stations);

    [Initialize]
    public void Init(AirfoilGenome g, int index, ref Rng rng)
    {
        // Spread initial designs across thin high-L/D, high-camber STOL, and thick cargo regimes
        float style = (index % 9) / 8f;
        g.AngleOfAttackDeg = 1.0f + 9.5f * rng.NextFloat();
        var camb = g.Camber;
        var thick = g.Thickness;
        float baseC = 0.01f + 0.09f * rng.NextFloat();
        float baseT = 0.06f + 0.24f * style;
        for (int i = 0; i < camb.Length; i++)
        {
            float u = (float)(i + 1) / (camb.Length + 1);
            camb[i] = Math.Clamp(baseC * MathF.Sin(MathF.PI * u) + (rng.NextFloat() - 0.5f) * 0.025f, -0.04f, 0.14f);
            thick[i] = Math.Clamp(baseT * (0.75f + 0.5f * rng.NextFloat()), 0.03f, 0.36f);
        }
    }

    [Evaluate]
    public AirfoilResult Evaluate(AirfoilGenome g, AirfoilWorkspace ws)
    {
        BuildProfile(g.Camber, g.Thickness, ws, out double area, out double maxThick, out double maxCamber, out double roughness, out double geomViol);

        // Glauert thin-airfoil integration along theta in [0, pi] where x = 0.5 * (1 - cos(theta))
        double alphaRad = g.AngleOfAttackDeg * Math.PI / 180.0;
        double sumSlope = 0, sumCosSlope = 0;
        for (int i = 1; i < Stations - 1; i++)
        {
            double dx = Math.Max(1e-5, ws.X[i + 1] - ws.X[i - 1]);
            double dzdx = (ws.CamberY[i + 1] - ws.CamberY[i - 1]) / dx;
            double dTheta = 0.5 * (Theta[i + 1] - Theta[i - 1]);
            sumSlope += dzdx * dTheta;
            sumCosSlope += dzdx * Math.Cos(Theta[i]) * dTheta;
        }

        // Zero-lift angle alpha_L0 = (1/pi) * integral(dz/dx * (cos(theta) - 1) dTheta)
        double alphaL0 = (sumCosSlope - sumSlope) / Math.PI;
        double effectiveAlpha = alphaRad - alphaL0;

        // Effective stall angle increases slightly with leading-edge thickness and moderates with extreme camber
        double stallRad = (Regime.StallMarginDeg + 14.0 * Math.Min(maxThick, 0.20) - 22.0 * Math.Max(0, maxCamber - 0.07)) * Math.PI / 180.0;
        double effAlphaDeg = effectiveAlpha * 180.0 / Math.PI;
        double stallRatio = Math.Abs(effectiveAlpha) / Math.Max(0.10, stallRad);

        // Lift coefficient with smooth post-stall roll-off and thickness correction
        double clLinear = 2.0 * Math.PI * (1.0 + 0.77 * maxThick) * Math.Sin(effectiveAlpha);
        double stallDrop = stallRatio > 0.85 ? Math.Exp(-Math.Pow((stallRatio - 0.85) * 2.8, 2)) : 1.0;
        double cl = clLinear * stallDrop;

        // Hoerner profile drag: skin friction * form factor + camber separation drag + stall drag + induced drag
        double t = maxThick;
        double formFactor = 1.0 + 2.0 * t + 60.0 * t * t * t * t;
        double cdProfile = Regime.BaseSkinDrag * formFactor
            + 0.42 * maxCamber * maxCamber
            + 0.025 * Math.Pow(Math.Max(0, stallRatio - 0.72), 2.2)
            + 0.015 * roughness;
        double cdInduced = (cl * cl) / (Math.PI * 0.84 * Regime.AspectRatio);
        double cd = Math.Max(0.004, cdProfile + cdInduced);

        double glideRatio = cl > 0 ? cl / cd : 0.0;
        double payload = area * 100.0; // % of chord^2 (typically ~3..20)

        // Compute surface Cp approximation for visualization when needed
        for (int i = 0; i < Stations; i++)
        {
            double x = ws.X[i];
            double s = Math.Sqrt(Math.Max(0.01, (1.0 - x) / Math.Max(0.04, x)));
            double load = Math.Clamp(cl * 0.32 * Math.Min(s, 3.2), -2.5, 2.5);
            double thickBoost = 1.8 * ws.HalfThick[i];
            ws.CpUpper[i] = (float)(-load - thickBoost);
            ws.CpLower[i] = (float)(load * 0.65 - thickBoost * 0.5);
        }

        // Feasibility constraints: positive lift, no deep stall, valid non-overlapping smooth airfoil
        double stallViol = Math.Max(0.0, stallRatio - 0.98) * 4.0;
        double negLiftViol = cl < 0.15 ? (0.15 - cl) * 3.0 : 0.0;
        double minThickViol = maxThick < 0.045 ? (0.045 - maxThick) * 15.0 : 0.0;
        double angleViol = effAlphaDeg < 0.5 ? (0.5 - effAlphaDeg) * 0.5 : 0.0;
        double violation = geomViol + stallViol + negLiftViol + minThickViol + angleViol;

        return new(glideRatio, cl, payload, violation);
    }

    public static void BuildProfile(
        ReadOnlySpan<float> camberCtrl, ReadOnlySpan<float> thickCtrl,
        AirfoilWorkspace ws,
        out double area, out double maxThick, out double maxCamber, out double roughness, out double geomViol)
    {
        int k = camberCtrl.Length;
        maxThick = 0;
        maxCamber = 0;
        area = 0;
        geomViol = 0;

        for (int i = 0; i < Stations; i++)
        {
            float x = CosineX[i];
            ws.X[i] = x;

            // CST class function C(x) = sqrt(x) * (1 - x): rounded leading edge, crisp trailing edge!
            float classFn = MathF.Sqrt(x) * (1f - x);
            // Camber envelope x * (1 - x) keeps leading & trailing edges pinned at y = 0
            float cambEnv = 4f * x * (1f - x);

            float sThick = EvalBernstein(thickCtrl, x);
            float sCamb = EvalBernstein(camberCtrl, x);

            float halfT = classFn * sThick * 0.82f + 0.0015f * (1f - x);
            float cy = cambEnv * sCamb;

            ws.CamberY[i] = cy;
            ws.HalfThick[i] = halfT;
            ws.UpperY[i] = cy + halfT;
            ws.LowerY[i] = cy - halfT;

            double fullT = 2.0 * halfT;
            if (fullT > maxThick) maxThick = fullT;
            if (Math.Abs(cy) > maxCamber) maxCamber = Math.Abs(cy);

            if (i > 0)
            {
                double dx = ws.X[i] - ws.X[i - 1];
                area += (ws.HalfThick[i] + ws.HalfThick[i - 1]) * dx;
            }
        }

        // Smoothness metric on control weights
        double r = 0;
        for (int i = 1; i < k - 1; i++)
        {
            double dc = camberCtrl[i - 1] - 2 * camberCtrl[i] + camberCtrl[i + 1];
            double dt = thickCtrl[i - 1] - 2 * thickCtrl[i] + thickCtrl[i + 1];
            r += dc * dc + dt * dt;
        }
        roughness = k > 2 ? Math.Sqrt(r / (k - 2)) : 0;
        if (maxThick > 0.32) geomViol += (maxThick - 0.32) * 8.0;
    }

    private static float EvalBernstein(ReadOnlySpan<float> weights, float x)
    {
        int n = weights.Length - 1;
        if (n <= 0) return weights.Length == 1 ? weights[0] : 0f;
        float oneMinus = 1f - x;
        float sum = 0f;
        float binom = 1f;
        for (int i = 0; i <= n; i++)
        {
            if (i > 0) binom = binom * (n - i + 1) / i;
            sum += weights[i] * binom * MathF.Pow(x, i) * MathF.Pow(oneMinus, n - i);
        }
        return sum;
    }

    private static float[] BuildCosineStations(int n)
    {
        var arr = new float[n];
        for (int i = 0; i < n; i++) arr[i] = 0.5f * (1f - MathF.Cos(MathF.PI * i / (n - 1)));
        return arr;
    }

    private static float[] BuildThetas(int n)
    {
        var arr = new float[n];
        for (int i = 0; i < n; i++) arr[i] = MathF.PI * i / (n - 1);
        return arr;
    }
}

public sealed record AirfoilCandidate(
    double GlideRatio,
    double Lift,
    double PayloadArea,
    double Violation,
    int Rank,
    float AoADeg,
    float[]? Camber,
    float[]? Thickness);

public sealed record GliderFrame(
    int Generation,
    int PopulationSize,
    int ParetoCount,
    int FeasibleCount,
    double BestGlide,
    double BestLift,
    double BestPayload,
    double GenMs,
    TimeSpan Elapsed,
    AirfoilProblem Problem,
    AirfoilCandidate[] Candidates);

/// <summary>
/// Animated 60 FPS aerodynamic wind tunnel canvas: draws smooth velocity-colored streamlines,
/// surface Cp pressure arrows, internal payload/spar volume glow, and lift/drag vectors around the active airfoil.
/// </summary>
public sealed class AirfoilTunnelCanvas : UnitCanvas
{
    private readonly DispatcherTimer _timer;
    private GliderFrame? _frame;
    private int _selectedIndex;
    private double _flowPhase;
    private AirfoilWorkspace? _ws;
    private int _cachedGen = -1, _cachedIdx = -1;

    public AirfoilTunnelCanvas()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(22) };
        _timer.Tick += (_, _) => { _flowPhase += 0.04; if (_frame != null) InvalidateVisual(); };
    }

    public void ClearFrame()
    {
        _frame = null;
        _cachedGen = -1;
        InvalidateVisual();
    }

    public void UpdateFrame(GliderFrame frame, int selectedIndex)
    {
        _frame = frame;
        _selectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, frame.ParetoCount - 1));
        RebuildIfNeeded();
        InvalidateVisual();
    }

    public void SetSelectedIndex(int idx)
    {
        if (_frame == null) return;
        int clamped = Math.Clamp(idx, 0, Math.Max(0, _frame.ParetoCount - 1));
        if (clamped == _selectedIndex && _cachedGen == _frame.Generation) return;
        _selectedIndex = clamped;
        RebuildIfNeeded();
        InvalidateVisual();
    }

    private void RebuildIfNeeded()
    {
        if (_frame == null || _frame.Candidates.Length == 0) return;
        if (_cachedGen == _frame.Generation && _cachedIdx == _selectedIndex) return;
        var c = _frame.Candidates[_selectedIndex];
        if (c.Camber == null || c.Thickness == null) return;
        _ws ??= new AirfoilWorkspace(AirfoilProblem.Stations);
        AirfoilProblem.BuildProfile(c.Camber, c.Thickness, _ws, out _, out _, out _, out _, out _);
        _cachedGen = _frame.Generation;
        _cachedIdx = _selectedIndex;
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

    public override void Render(DrawingContext context)
    {
        var sq = Square;
        var tunnelBg = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse("#060B16"), 0.0),
                new GradientStop(Color.Parse("#0B1426"), 0.55),
                new GradientStop(Color.Parse("#070D19"), 1.0),
            ],
        };
        context.FillRectangle(tunnelBg, sq, 6);

        using (context.PushClip(sq))
        {
            // Subtle tunnel reference grid
            var gridPen = new Pen(new SolidColorBrush(Color.Parse("#1E293B"), 0.55), 1);
            for (int i = 1; i < 8; i++)
            {
                double t = i / 8.0;
                context.DrawLine(gridPen, ToScreen(t, 0), ToScreen(t, 1));
                context.DrawLine(gridPen, ToScreen(0, t), ToScreen(1, t));
            }

            if (_frame == null || _ws == null || _frame.Candidates.Length == 0)
            {
                var title = new FormattedText("Aerodynamic wind tunnel ready", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.SemiBold), 14, new SolidColorBrush(Color.Parse("#CBD5E1")));
                var sub = new FormattedText("Press Start to evolve a 3D Pareto surface of wings (Glide × Lift × Payload)",
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, new SolidColorBrush(Color.Parse("#64748B")));
                context.DrawText(title, new Point(sq.X + (sq.Width - title.Width) / 2, sq.Y + sq.Height / 2 - 18));
                context.DrawText(sub, new Point(sq.X + (sq.Width - sub.Width) / 2, sq.Y + sq.Height / 2 + 4));
                context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
                return;
            }

            var cand = _frame.Candidates[_selectedIndex];
            double chord = 0.56;
            double originX = 0.22;
            double originY = 0.52;
            double aoaRad = cand.AoADeg * Math.PI / 180.0;
            double cosA = Math.Cos(aoaRad), sinA = Math.Sin(aoaRad);

            // Maps airfoil chord coords (cx in [0,1], cy up) to unit canvas coords (y down) rotated by AoA around quarter-chord
            Point FoilToScreen(double cx, double cy)
            {
                double rx = (cx - 0.25) * chord;
                double ry = -cy * chord;
                double wx = originX + 0.25 * chord + rx * cosA - ry * sinA;
                double wy = originY + rx * sinA + ry * cosA;
                return ToScreen(wx, wy);
            }

            // 1. Animated velocity-colored streamlines deflecting smoothly around the airfoil
            DrawStreamlines(context, sq, cand, originX, originY, chord, aoaRad);

            // 2. Wing cross-section polygon with metallic carbon-fiber fill & payload bay glow
            var wingGeo = new StreamGeometry();
            using (var g = wingGeo.Open())
            {
                g.BeginFigure(FoilToScreen(_ws.X[0], _ws.UpperY[0]), isFilled: true);
                for (int i = 1; i < AirfoilProblem.Stations; i++) g.LineTo(FoilToScreen(_ws.X[i], _ws.UpperY[i]));
                for (int i = AirfoilProblem.Stations - 1; i >= 0; i--) g.LineTo(FoilToScreen(_ws.X[i], _ws.LowerY[i]));
                g.EndFigure(isClosed: true);
            }
            var wingFill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.Parse("#475569"), 0.0),
                    new GradientStop(Color.Parse("#1E293B"), 0.5),
                    new GradientStop(Color.Parse("#0F172A"), 1.0),
                ],
            };
            context.DrawGeometry(wingFill, new Pen(new SolidColorBrush(Color.Parse("#E2E8F0"), 0.9), 1.8, lineJoin: PenLineJoin.Round), wingGeo);

            // Internal structural/fuel payload bay highlight (inner 62% thickness core)
            var bayGeo = new StreamGeometry();
            using (var g = bayGeo.Open())
            {
                int i0 = 4, i1 = AirfoilProblem.Stations - 7;
                g.BeginFigure(FoilToScreen(_ws.X[i0], _ws.CamberY[i0] + _ws.HalfThick[i0] * 0.58), isFilled: true);
                for (int i = i0 + 1; i <= i1; i++) g.LineTo(FoilToScreen(_ws.X[i], _ws.CamberY[i] + _ws.HalfThick[i] * 0.58));
                for (int i = i1; i >= i0; i--) g.LineTo(FoilToScreen(_ws.X[i], _ws.CamberY[i] - _ws.HalfThick[i] * 0.58));
                g.EndFigure(isClosed: true);
            }
            context.DrawGeometry(new SolidColorBrush(Color.Parse("#FACC15"), 0.24),
                new Pen(new SolidColorBrush(Color.Parse("#FACC15"), 0.55), 1, new DashStyle([3, 2], 0)), bayGeo);

            // Camber centerline
            var cambGeo = new StreamGeometry();
            using (var g = cambGeo.Open())
            {
                g.BeginFigure(FoilToScreen(_ws.X[0], _ws.CamberY[0]), isFilled: false);
                for (int i = 1; i < AirfoilProblem.Stations; i++) g.LineTo(FoilToScreen(_ws.X[i], _ws.CamberY[i]));
                g.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#38BDF8"), 0.55), 1.0, new DashStyle([4, 3], 0)), cambGeo);

            // 3. Force vectors at quarter-chord (Lift emerald arrow up, Drag coral arrow right)
            var qc = FoilToScreen(0.25, _ws.CamberY[AirfoilProblem.Stations / 4]);
            double liftLen = Math.Clamp(cand.Lift * sq.Height * 0.14, 14, sq.Height * 0.28);
            double dragLen = Math.Clamp((cand.Lift / Math.Max(2.0, cand.GlideRatio)) * sq.Width * 0.45, 8, sq.Width * 0.18);
            DrawArrow(context, qc, qc - new Point(0, liftLen), Color.Parse("#10B981"), "L");
            DrawArrow(context, qc, qc + new Point(dragLen, 0), Color.Parse("#F43F5E"), "D");

            // 4. Floating HUD
            string hud = FormattableString.Invariant(
                $"Rank-0 #{_selectedIndex + 1}/{_frame.ParetoCount} · L/D {cand.GlideRatio:0.0} · CL {cand.Lift:0.00} · Area {cand.PayloadArea:0.0}% · α={cand.AoADeg:0.0}°");
            var dot = new SolidColorBrush(cand.Violation == 0 ? Color.Parse("#10B981") : Color.Parse("#F59E0B"));
            Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), hud, dot: dot);
        }

        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }

    private void DrawStreamlines(DrawingContext context, Rect sq, AirfoilCandidate cand, double ox, double oy, double chord, double aoaRad)
    {
        if (_ws == null) return;
        double cl = Math.Clamp(cand.Lift, 0, 2.5);
        double thick = 0;
        for (int i = 0; i < AirfoilProblem.Stations; i++) thick = Math.Max(thick, _ws.HalfThick[i]);
        double cxMid = ox + chord * 0.42;

        const int lines = 15;
        const int segs = 44;
        for (int l = 0; l < lines; l++)
        {
            double yBase = 0.12 + 0.76 * l / (lines - 1);
            double relY = yBase - oy;
            bool upper = relY < 0;

            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                for (int s = 0; s <= segs; s++)
                {
                    double x = 0.02 + 0.96 * s / segs;
                    double dx = x - cxMid;
                    double r2 = dx * dx + relY * relY + 0.012;
                    // Potential-flow doublet (thickness displacement) + vortex circulation (upwash ahead, downwash behind)
                    double thickPush = (relY / r2) * thick * 0.042;
                    double upwash = (dx / (dx * dx + 0.035)) * cl * 0.022 * Math.Exp(-Math.Abs(relY) * 4.5);
                    double wakeDownwash = x > ox + chord * 0.35
                        ? Math.Min(1.0, (x - (ox + chord * 0.35)) / 0.35) * cl * 0.045 * Math.Exp(-Math.Abs(relY) * 3.2)
                        : 0.0;
                    double y = yBase + thickPush + upwash + wakeDownwash;
                    var pt = ToScreen(x, y);
                    if (s == 0) g.BeginFigure(pt, isFilled: false);
                    else g.LineTo(pt);
                }
                g.EndFigure(isClosed: false);
            }

            // Fast low-pressure suction flow on top = electric cyan; high-pressure lower flow = warm amber
            double proximity = Math.Exp(-Math.Abs(relY) * 5.0);
            var col = upper
                ? Color.FromArgb((byte)(48 + 110 * proximity), 56, 189, 248)
                : Color.FromArgb((byte)(44 + 95 * proximity), 251, 146, 60);
            var dash = new DashStyle([10, 6], -_flowPhase * (upper ? 16.0 * (1 + 0.35 * proximity) : 13.0));
            context.DrawGeometry(null, new Pen(new SolidColorBrush(col), 1.35 + 0.7 * proximity, dash), geo);
        }
    }

    private static void DrawArrow(DrawingContext context, Point a, Point b, Color color, string label)
    {
        var pen = new Pen(new SolidColorBrush(color), 2.2, lineCap: PenLineCap.Round);
        context.DrawLine(pen, a, b);
        var dir = b - a;
        double len = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
        if (len > 4)
        {
            var ux = dir.X / len;
            var uy = dir.Y / len;
            var p1 = new Point(b.X - ux * 6 - uy * 3.5, b.Y - uy * 6 + ux * 3.5);
            var p2 = new Point(b.X - ux * 6 + uy * 3.5, b.Y - uy * 6 - ux * 3.5);
            context.DrawLine(pen, b, p1);
            context.DrawLine(pen, b, p2);
        }
        var txt = ChartAxis.Mono(label, new SolidColorBrush(color));
        context.DrawText(txt, b + new Point(5, -7));
    }
}

/// <summary>
/// Interactive drag-to-rotate 3D Pareto surface cloud for 3-objective NSGA-II
/// (Glide Ratio × Peak Lift × Payload Area). Hover or click any 3D node to load that wing into the wind tunnel.
/// </summary>
public sealed class Pareto3DCanvas : Control
{
    private GliderFrame? _frame;
    private int _selectedIndex;
    private bool _pinned;
    private double _yaw = 0.62;
    private double _pitch = 0.42;
    private Point? _dragPrev;
    private readonly List<(int Index, Point Screen, double Depth)> _projected = [];

    public event Action<int, bool>? SelectionChanged;

    public void UpdateFrame(GliderFrame? frame, int selectedIndex, bool pinned)
    {
        _frame = frame;
        _selectedIndex = selectedIndex;
        _pinned = pinned;
        InvalidateVisual();
    }

    public void NudgeYaw(double delta)
    {
        _yaw += delta;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pos = e.GetPosition(this);
        int hit = HitTestNode(pos, maxDist: 14);
        if (hit >= 0)
        {
            SelectionChanged?.Invoke(hit, !(_pinned && hit == _selectedIndex));
            return;
        }
        _dragPrev = pos;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (_dragPrev is { } prev)
        {
            _yaw += (pos.X - prev.X) * 0.012;
            _pitch = Math.Clamp(_pitch + (pos.Y - prev.Y) * 0.010, -0.35, 1.25);
            _dragPrev = pos;
            InvalidateVisual();
            return;
        }

        if (!_pinned)
        {
            int hit = HitTestNode(pos, maxDist: 18);
            if (hit >= 0 && hit != _selectedIndex)
                SelectionChanged?.Invoke(hit, false);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_dragPrev != null)
        {
            _dragPrev = null;
            e.Pointer.Capture(null);
        }
    }

    private int HitTestNode(Point pos, double maxDist)
    {
        int best = -1;
        double bestD2 = maxDist * maxDist;
        foreach (var (idx, pt, _) in _projected)
        {
            double d2 = (pt.X - pos.X) * (pt.X - pos.X) + (pt.Y - pos.Y) * (pt.Y - pos.Y);
            if (d2 < bestD2) { bestD2 = d2; best = idx; }
        }
        return best;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_frame == null || _frame.ParetoCount == 0)
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "No 3D Pareto surface yet",
                "Press Start · Drag to orbit in 3D");
            return;
        }

        double cx = Bounds.Width * 0.50;
        double cy = Bounds.Height * 0.52;
        double scale = Math.Min(Bounds.Width, Bounds.Height) * 0.35;
        double cyaw = Math.Cos(_yaw), syaw = Math.Sin(_yaw);
        double cpitch = Math.Cos(_pitch), spitch = Math.Sin(_pitch);

        (Point Screen, double Depth) Project(double nx, double ny, double nz)
        {
            // Center cube [-0.5, +0.5]^3
            double x = nx - 0.5, y = ny - 0.5, z = nz - 0.5;
            double x1 = x * cyaw - z * syaw;
            double z1 = x * syaw + z * cyaw;
            double y2 = y * cpitch - z1 * spitch;
            double z2 = y * spitch + z1 * cpitch;
            double persp = 2.6 / (2.6 - z2 * 0.55);
            return (new Point(cx + x1 * scale * persp, cy - y2 * scale * persp), z2);
        }

        // Compute bounds over Rank-0 front
        int pc = _frame.ParetoCount;
        double minG = double.MaxValue, maxG = double.MinValue;
        double minL = double.MaxValue, maxL = double.MinValue;
        double minP = double.MaxValue, maxP = double.MinValue;
        for (int i = 0; i < pc; i++)
        {
            var c = _frame.Candidates[i];
            minG = Math.Min(minG, c.GlideRatio); maxG = Math.Max(maxG, c.GlideRatio);
            minL = Math.Min(minL, c.Lift); maxL = Math.Max(maxL, c.Lift);
            minP = Math.Min(minP, c.PayloadArea); maxP = Math.Max(maxP, c.PayloadArea);
        }
        double sG = Math.Max(1.0, maxG - minG);
        double sL = Math.Max(0.1, maxL - minL);
        double sP = Math.Max(0.5, maxP - minP);

        // Draw 3D wireframe cube & axis labels
        var boxPen = new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1);
        var axisPen = new Pen(Ui.Resolve(this, Ui.BorderStrong), 1.4);
        var p000 = Project(0, 0, 0).Screen;
        var p100 = Project(1, 0, 0).Screen;
        var p010 = Project(0, 1, 0).Screen;
        var p001 = Project(0, 0, 1).Screen;
        var p110 = Project(1, 1, 0).Screen;
        var p101 = Project(1, 0, 1).Screen;
        var p011 = Project(0, 1, 1).Screen;
        var p111 = Project(1, 1, 1).Screen;

        context.DrawLine(axisPen, p000, p100);
        context.DrawLine(axisPen, p000, p010);
        context.DrawLine(axisPen, p000, p001);
        context.DrawLine(boxPen, p100, p110); context.DrawLine(boxPen, p100, p101);
        context.DrawLine(boxPen, p010, p110); context.DrawLine(boxPen, p010, p011);
        context.DrawLine(boxPen, p001, p101); context.DrawLine(boxPen, p001, p011);
        context.DrawLine(boxPen, p110, p111); context.DrawLine(boxPen, p101, p111); context.DrawLine(boxPen, p011, p111);

        var lGlide = ChartAxis.Mono("L/D", new SolidColorBrush(Color.Parse("#22D3EE")));
        var lLift = ChartAxis.Mono("Lift", new SolidColorBrush(Color.Parse("#10B981")));
        var lPay = ChartAxis.Mono("Payload", new SolidColorBrush(Color.Parse("#FACC15")));
        context.DrawText(lGlide, p100 + new Point(4, -6));
        context.DrawText(lLift, p010 + new Point(-lLift.Width / 2, -16));
        context.DrawText(lPay, p001 + new Point(-lPay.Width - 4, -6));

        // Project all Rank-0 solutions and sort back-to-front by depth
        _projected.Clear();
        for (int i = 0; i < pc; i++)
        {
            var c = _frame.Candidates[i];
            double nx = (c.GlideRatio - minG) / sG;
            double ny = (c.Lift - minL) / sL;
            double nz = (c.PayloadArea - minP) / sP;
            var (screen, depth) = Project(nx, ny, nz);
            _projected.Add((i, screen, depth));
        }
        _projected.Sort((a, b) => a.Depth.CompareTo(b.Depth));

        // Floor shadow projection + 3D nodes colored by RGB-mixing the 3 normalized objectives!
        var shadowBrush = new SolidColorBrush(Color.Parse("#64748B"), 0.18);
        foreach (var (idx, pt, depth) in _projected)
        {
            var c = _frame.Candidates[idx];
            double nx = (c.GlideRatio - minG) / sG;
            double ny = (c.Lift - minL) / sL;
            double nz = (c.PayloadArea - minP) / sP;

            var floor = Project(nx, 0, nz).Screen;
            context.DrawEllipse(shadowBrush, null, floor, 2.1, 1.3);

            var col = Color.FromRgb(
                (byte)(40 + 210 * nz),   // Gold/Warm for Payload
                (byte)(90 + 145 * ny),   // Emerald for Lift
                (byte)(95 + 155 * nx));  // Cyan for Glide L/D

            bool active = idx == _selectedIndex;
            double radius = Math.Clamp(3.2 + depth * 1.4, 2.4, 5.2);
            if (active)
            {
                context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#38BDF8"), 0.45), 1, new DashStyle([3, 2], 0)), pt, floor);
                var ring = _pinned ? Color.Parse("#FACC15") : Color.Parse("#38BDF8");
                context.DrawEllipse(new SolidColorBrush(ring, 0.28), null, pt, 10.5, 10.5);
                context.DrawEllipse(new SolidColorBrush(col), new Pen(Brushes.White, 2), pt, 5.6, 5.6);
            }
            else
            {
                context.DrawEllipse(new SolidColorBrush(col), new Pen(Ui.Resolve(this, Ui.BgCard), 0.8), pt, radius, radius);
            }
        }
    }
}

/// <summary>3-Axis Parallel Coordinates ribbon plot showing every Rank-0 airfoil's 3-way trade-off across Glide, Lift, and Payload.</summary>
public sealed class ParallelCoordinatesChart : Control
{
    private const double PadX = 40, PadTop = 18, PadBottom = 16;
    private GliderFrame? _frame;
    private int _selectedIndex;

    public void UpdateFrame(GliderFrame? frame, int selectedIndex)
    {
        _frame = frame;
        _selectedIndex = selectedIndex;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_frame == null || _frame.ParetoCount == 0)
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "No parallel trade-off ribbons yet",
                "Each line shows one Rank-0 airfoil across Glide (L/D), Lift (CL), and Payload");
            return;
        }

        int pc = _frame.ParetoCount;
        double[] mins = [double.MaxValue, double.MaxValue, double.MaxValue];
        double[] maxs = [double.MinValue, double.MinValue, double.MinValue];
        for (int i = 0; i < pc; i++)
        {
            var c = _frame.Candidates[i];
            mins[0] = Math.Min(mins[0], c.GlideRatio); maxs[0] = Math.Max(maxs[0], c.GlideRatio);
            mins[1] = Math.Min(mins[1], c.Lift); maxs[1] = Math.Max(maxs[1], c.Lift);
            mins[2] = Math.Min(mins[2], c.PayloadArea); maxs[2] = Math.Max(maxs[2], c.PayloadArea);
        }

        double w = Math.Max(1, Bounds.Width - PadX * 2);
        double h = Math.Max(1, Bounds.Height - PadTop - PadBottom);
        double[] xs = [PadX, PadX + w * 0.5, PadX + w];
        string[] titles = ["Glide (L/D)", "Lift (CL)", "Payload (%)"];

        double Y(int axis, double v)
        {
            double span = Math.Max(1e-4, maxs[axis] - mins[axis]);
            return PadTop + h * (1.0 - Math.Clamp((v - mins[axis]) / span, 0, 1));
        }

        // Faint ribbons for all Rank-0 solutions
        var ribbonPen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8"), 0.22), 1.1);
        for (int i = 0; i < pc; i++)
        {
            if (i == _selectedIndex) continue;
            var c = _frame.Candidates[i];
            var p0 = new Point(xs[0], Y(0, c.GlideRatio));
            var p1 = new Point(xs[1], Y(1, c.Lift));
            var p2 = new Point(xs[2], Y(2, c.PayloadArea));
            context.DrawLine(ribbonPen, p0, p1);
            context.DrawLine(ribbonPen, p1, p2);
        }

        // Vertical axis bars & titles
        var axisPen = new Pen(Ui.Resolve(this, Ui.BorderStrong), 1.6);
        var muted = Ui.Resolve(this, Ui.TextMuted);
        for (int a = 0; a < 3; a++)
        {
            context.DrawLine(axisPen, new Point(xs[a], PadTop), new Point(xs[a], PadTop + h));
            var t = ChartAxis.Mono(titles[a], muted);
            context.DrawText(t, new Point(xs[a] - t.Width / 2, 2));
            var hi = ChartAxis.Mono(maxs[a].ToString("0.0", CultureInfo.InvariantCulture), muted);
            var lo = ChartAxis.Mono(mins[a].ToString("0.0", CultureInfo.InvariantCulture), muted);
            context.DrawText(hi, new Point(xs[a] + 4, PadTop - 2));
            context.DrawText(lo, new Point(xs[a] + 4, PadTop + h - lo.Height + 2));
        }

        // Highlighted active airfoil ribbon on top
        if (_selectedIndex >= 0 && _selectedIndex < pc)
        {
            var c = _frame.Candidates[_selectedIndex];
            var p0 = new Point(xs[0], Y(0, c.GlideRatio));
            var p1 = new Point(xs[1], Y(1, c.Lift));
            var p2 = new Point(xs[2], Y(2, c.PayloadArea));
            var activePen = new Pen(new SolidColorBrush(Color.Parse("#FACC15")), 2.6, lineJoin: PenLineJoin.Round);
            context.DrawLine(activePen, p0, p1);
            context.DrawLine(activePen, p1, p2);
            foreach (var p in new[] { p0, p1, p2 })
                context.DrawEllipse(new SolidColorBrush(Color.Parse("#FACC15")), new Pen(Ui.Resolve(this, Ui.BgCard), 1.5), p, 4, 4);
        }
    }
}

/// <summary>
/// 3-Objective Aerodynamic Wing Studio powered by <see cref="Nsga2{TGenome}"/> (3+ objective bitset front-peeling sorter):
/// simultaneously optimizes Glide Ratio (L/D), Peak Lift (CL), and Payload Volume in a rotatable 3D Pareto surface.
/// </summary>
public sealed class GliderPage : RunPage
{
    private readonly AirfoilTunnelCanvas _tunnel = new();
    private readonly Pareto3DCanvas _pareto3d = new();
    private readonly ParallelCoordinatesChart _parallel = new() { Height = 82 };

    private readonly TextBlock _gen = Value(), _paretoCount = Value(highlight: true), _bestGlide = Value(), _bestLift = Value();
    private readonly TextBlock _bestPayload = Value(), _feasible = Value(), _genTime = Value(), _elapsed = Value();

    private readonly ComboBox _regime;
    private readonly NumericUpDown _knots, _population, _mutationRate;
    private readonly CheckBox _autoSpin;
    private readonly DispatcherTimer _spinTimer;

    private GliderFrame? _lastFrame;
    private int _selectedIndex;
    private bool _pinned;

    public GliderPage() : base(generationsPerSecond: 60)
    {
        AddButton("Best L/D", () => SelectExtreme(c => c.GlideRatio));
        AddButton("Max Lift", () => SelectExtreme(c => c.Lift));
        AddButton("Max Payload", () => SelectExtreme(c => c.PayloadArea));
        AddButton("Balanced", SelectKnee);

        _regime = new ComboBox { ItemsSource = FlightRegime.All, SelectedIndex = 0 };
        AddParameter("Flight regime", _regime);
        _knots = AddNumber("CST shape knots", 3, 7, 5, 1);
        _autoSpin = new CheckBox { Content = "Auto-rotate 3D front", IsChecked = true };
        AddParameter("3D view", _autoSpin);

        _population = AddEngineNumber("Population size", 36, 240, 96, 12);
        _mutationRate = AddEngineNumber("Mutation rate", 0, 1, 0.14, 0.02);

        _regime.SelectionChanged += (_, _) => RestartIfActive();
        _pareto3d.SelectionChanged += (idx, pinned) =>
        {
            _selectedIndex = idx;
            _pinned = pinned;
            _tunnel.SetSelectedIndex(idx);
            _pareto3d.UpdateFrame(_lastFrame, _selectedIndex, _pinned);
            _parallel.UpdateFrame(_lastFrame, _selectedIndex);
        };

        _spinTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        _spinTimer.Tick += (_, _) => { if (_autoSpin.IsChecked == true && _lastFrame != null) _pareto3d.NudgeYaw(0.012); };

        var stage = new Grid { ColumnDefinitions = new ColumnDefinitions("1.3*,12,1*") };
        var tunnelCard = Group("Live wind tunnel (Bernoulli flow)", _tunnel);
        var cloudCard = Group("3D NSGA-II Pareto surface (drag to orbit)", _pareto3d);
        Grid.SetColumn(tunnelCard, 0);
        Grid.SetColumn(cloudCard, 2);
        stage.Children.Add(tunnelCard);
        stage.Children.Add(cloudCard);

        var kpis = BuildKpiStrip(
            ("Generation", _gen),
            ("3D Pareto front", _paretoCount),
            ("Best Glide (L/D)", _bestGlide),
            ("Peak Lift (CL)", _bestLift),
            ("Max Payload", _bestPayload),
            ("Feasible", _feasible),
            ("Time / gen", _genTime),
            ("Elapsed", _elapsed));

        var parallelCard = Group("3-Objective trade-off ribbons (Parallel Coordinates)", _parallel);

        Build("3-Objective Airfoil Studio", stage,
            "3-objective NSGA-II (bitset front-peeling sorter) evolves CST airfoils simultaneously maximizing Glide Ratio (L/D), Peak Lift (CL), and Payload Area. Orbit the 3D Pareto surface and hover any node to test it in the wind tunnel.",
            kpis, parallelCard);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _spinTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _spinTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void SelectExtreme(Func<AirfoilCandidate, double> selector)
    {
        if (_lastFrame == null || _lastFrame.ParetoCount == 0) return;
        int best = 0;
        double bestVal = double.NegativeInfinity;
        for (int i = 0; i < _lastFrame.ParetoCount; i++)
        {
            double v = selector(_lastFrame.Candidates[i]);
            if (v > bestVal) { bestVal = v; best = i; }
        }
        _selectedIndex = best;
        _pinned = true;
        _tunnel.SetSelectedIndex(best);
        _pareto3d.UpdateFrame(_lastFrame, best, true);
        _parallel.UpdateFrame(_lastFrame, best);
    }

    private void SelectKnee()
    {
        if (_lastFrame == null || _lastFrame.ParetoCount == 0) return;
        int pc = _lastFrame.ParetoCount;
        double maxG = 1e-6, maxL = 1e-6, maxP = 1e-6;
        for (int i = 0; i < pc; i++)
        {
            var c = _lastFrame.Candidates[i];
            maxG = Math.Max(maxG, c.GlideRatio);
            maxL = Math.Max(maxL, c.Lift);
            maxP = Math.Max(maxP, c.PayloadArea);
        }
        SelectExtreme(c => c.GlideRatio / maxG + c.Lift / maxL + c.PayloadArea / maxP);
    }

    protected override Action<RunContext> Prepare(bool warm)
    {
        var regime = _regime.SelectedItem as FlightRegime ?? FlightRegime.All[0];
        var problem = new AirfoilProblem(regime, ReadInt(_knots));
        var options = new Nsga2Options
        {
            PopulationSize = ReadInt(_population),
            MutationRate = Rate.Fixed((float)Read(_mutationRate)),
            CrossoverRate = 0.90f,
            MaxDegreeOfParallelism = EngineThreads,
        };

        _lastFrame = null;
        _selectedIndex = 0;
        _pinned = false;
        _tunnel.ClearFrame();
        _pareto3d.UpdateFrame(null, 0, false);
        _parallel.UpdateFrame(null, 0);

        return run => Work(run, problem, options);
    }

    private void Work(RunContext run, AirfoilProblem problem, Nsga2Options options)
    {
        var nsga = new Nsga2<AirfoilGenome>(problem, options);
        var elapsed = nsga.Elapsed;
        double genMs = 0;

        void Publish()
        {
            int pop = nsga.PopulationSize;
            int pc = nsga.ParetoFrontCount;
            var cands = new AirfoilCandidate[pop];
            int feas = 0;
            double bestG = 0, bestL = 0, bestP = 0;

            for (int i = 0; i < pop; i++)
            {
                double glide = nsga.GetObjective(i, 0);
                double lift = nsga.GetObjective(i, 1);
                double payload = nsga.GetObjective(i, 2);
                double viol = nsga.GetViolation(i);
                int rank = nsga.GetRank(i);
                if (viol == 0)
                {
                    feas++;
                    if (glide > bestG) bestG = glide;
                    if (lift > bestL) bestL = lift;
                    if (payload > bestP) bestP = payload;
                }

                if (i < pc)
                {
                    var g = nsga[i];
                    cands[i] = new AirfoilCandidate(glide, lift, payload, viol, rank, g.AngleOfAttackDeg, g.Camber.ToArray(), g.Thickness.ToArray());
                }
                else
                {
                    cands[i] = new AirfoilCandidate(glide, lift, payload, viol, rank, 0, null, null);
                }
            }

            var frame = new GliderFrame(nsga.Generation, pop, pc, feas, bestG, bestL, bestP, genMs, nsga.Elapsed, problem, cands);
            run.Post(() =>
            {
                _lastFrame = frame;
                if (_selectedIndex >= frame.ParetoCount) _selectedIndex = Math.Max(0, frame.ParetoCount - 1);
                _tunnel.UpdateFrame(frame, _selectedIndex);
                _pareto3d.UpdateFrame(frame, _selectedIndex, _pinned);
                _parallel.UpdateFrame(frame, _selectedIndex);
                ShowStats(frame);
            });
        }

        nsga.GenerationCompleted += eng =>
        {
            genMs = (eng.Elapsed - elapsed).TotalMilliseconds;
            elapsed = eng.Elapsed;
            run.AfterGeneration(Publish);
        };

        Publish();
        run.WaitWhilePaused();
        nsga.Run(int.MaxValue, run.Token);
    }

    private void ShowStats(GliderFrame f)
    {
        _gen.Text = f.Generation.ToString("N0", CultureInfo.InvariantCulture);
        _paretoCount.Text = FormattableString.Invariant($"{f.ParetoCount} / {f.PopulationSize}");
        _bestGlide.Text = f.FeasibleCount > 0 ? f.BestGlide.ToString("0.0", CultureInfo.InvariantCulture) : "–";
        _bestLift.Text = f.FeasibleCount > 0 ? f.BestLift.ToString("0.00", CultureInfo.InvariantCulture) : "–";
        _bestPayload.Text = f.FeasibleCount > 0 ? FormattableString.Invariant($"{f.BestPayload:0.0}%") : "–";
        _feasible.Text = FormattableString.Invariant($"{100.0 * f.FeasibleCount / f.PopulationSize:0.0}%");
        _feasible[!TextBlock.ForegroundProperty] = Ui.Dynamic(f.FeasibleCount > 0 ? Ui.Success : Ui.Warning);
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
}
