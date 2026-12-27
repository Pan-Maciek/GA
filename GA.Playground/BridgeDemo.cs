using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace GA.Playground;

public enum Section : byte { None, Light, Medium, Heavy }

/// <summary>
/// The left half of a symmetric truss; the right half mirrors it. Sized at run time via <see cref="Gene.Runtime"/>
/// to match any even number of panels.
/// </summary>
[Genome]
public readonly ref partial struct Bridge
{
    [Gene(Length = Gene.Runtime)] public partial Span<Section> Sections { get; }
    [Gene(Length = Gene.Runtime), Domain(-1.4, 1.4)] public partial Span<float> Lift { get; } // of the joints above the road, in metres
}

/// <param name="Mass">Tonnes of steel, with 50 kg per beam for its connections.</param>
/// <param name="Strength">Order of magnitude by which the most loaded beam is overloaded.</param>
/// <param name="Stiffness">Order of magnitude by which the bridge sags too much. A bridge that isn't rigid collapses, which is a huge number.</param>
public readonly record struct BridgeResult([Fitness(Goal.Minimize)] double Mass, [Constraint] double Strength, [Constraint] double Stiffness);

/// <summary>Reusable finite-element solver buffers per thread.</summary>
public sealed class TrussWorkspace(int unknowns, int band)
{
    public readonly double[] Matrix = new double[unknowns * band];
    public readonly double[] Displacement = new double[unknowns];
}

/// <summary>The lightest steel bridge that carries its load, held at both ends of the road.</summary>
[Problem]
public sealed partial class BridgeProblem
{
    public const int Rows = 3;
    public const double PanelLength = 4;

    private const int Band = 2 * (Rows + 1) + 2; // neighbours differ by at most Rows + 1 joints
    private const double Elasticity = 200e9, Density = 7850, Connection = 50;

    private readonly double[] _loads;
    private readonly int _beamGenes;

    private readonly double _yield, _sagRatio;

    public BridgeProblem(double[] loads, double yield = 235e6, double sagRatio = 100)
    {
        (_yield, _sagRatio) = (yield, sagRatio);
        _loads = loads;
        Columns = loads.Length;
        Joints = Columns * Rows;
        Unknowns = 2 * Joints;
        Span = PanelLength * (Columns - 1);
        FreeJoints = (Columns / 2 + 1) * (Rows - 1);
        (AllBeams, _beamGenes) = ListBeams(Columns);
    }

    public int Columns { get; }
    public int Joints { get; }
    public int Unknowns { get; }
    public int FreeJoints { get; }
    public double Span { get; }
    public double MaxDeflection => Span / _sagRatio;

    /// <summary>Every possible beam with the gene that describes it. Beams of the road are always present.</summary>
    public (int A, int B, int Gene, bool Road)[] AllBeams { get; }

    /// <summary>Extra load on each joint of the road, in newtons.</summary>
    public double[] Loads => _loads;

    [Shape]
    public Bridge.Shape Shape() => new(sectionsLength: _beamGenes, liftLength: FreeJoints);

    [Workspace]
    public TrussWorkspace CreateWorkspace() => new(Unknowns, Band);

    private static ((int A, int B, int Gene, bool Road)[] Beams, int Genes) ListBeams(int columns)
    {
        var beams = new List<(int, int, int, bool)>();
        int gene = 0;
        void Add(int columnA, int rowA, int columnB, int rowB)
        {
            bool road = rowA == 0 && rowB == 0;
            beams.Add((columnA * Rows + rowA, columnB * Rows + rowB, gene, road));
            int mirrorA = columns - 1 - columnA, mirrorB = columns - 1 - columnB;
            if (mirrorA != columnA || mirrorB != columnB) beams.Add((mirrorA * Rows + rowA, mirrorB * Rows + rowB, gene, road));
            gene++;
        }
        for (int column = 0; column <= columns / 2; column++)
            for (int row = 0; row < Rows; row++)
            {
                if (row + 1 < Rows) Add(column, row, column, row + 1);
                if (column == columns / 2) continue;
                Add(column, row, column + 1, row);
                if (row + 1 == Rows) continue;
                Add(column, row, column + 1, row + 1);
                Add(column, row + 1, column + 1, row);
            }
        return ([.. beams], gene);
    }

    /// <summary>Converged bridges are often exact copies, which say nothing new.</summary>
    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { MutateDuplicates = true };

    public Section EffectiveSection(Bridge g, int beam)
    {
        var b = AllBeams[beam];
        var s = g.Sections[b.Gene];
        return b.Road && s == Section.None ? Section.Light : s;
    }

    public static double Area(Section section) => section switch { Section.Light => 20e-4, Section.Medium => 50e-4, Section.Heavy => 120e-4, _ => 0 };

    public (double X, double Y) Position(Bridge g, int joint)
    {
        int column = joint / Rows, row = joint % Rows;
        if (row == 0) return (column * PanelLength, 0);
        int mirrored = Math.Min(column, Columns - 1 - column);
        return (column * PanelLength, 0.5 + 3 * row + g.Lift[mirrored * (Rows - 1) + row - 1]);
    }

    private (double Dx, double Dy, double Length) Direction(Bridge g, int beam)
    {
        var (a, b) = (Position(g, AllBeams[beam].A), Position(g, AllBeams[beam].B));
        double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
        return (dx / length, dy / length, length);
    }

    [Evaluate]
    public BridgeResult Evaluate(Bridge g, TrussWorkspace workspace)
    {
        var displacement = workspace.Displacement.AsSpan();
        Solve(g, workspace.Matrix, displacement);
        double mass = 0, utilization = 1e-9, sag = 1e-9;
        for (int i = 0; i < AllBeams.Length; i++)
        {
            var section = EffectiveSection(g, i);
            if (section == Section.None) continue;
            mass += Direction(g, i).Length * Area(section) * Density + Connection;
            utilization = Math.Max(utilization, Math.Abs(Utilization(g, i, section, displacement)));
        }
        for (int column = 0; column < Columns; column++) sag = Math.Max(sag, Math.Abs(displacement[2 * column * Rows + 1]));
        return new(mass / 1000, Math.Log10(utilization), Math.Log10(sag / MaxDeflection));
    }

    /// <summary>Force in a beam as a fraction of what it can carry; negative under compression, where long thin beams buckle.</summary>
    public double Utilization(Bridge g, int beam, Section section, ReadOnlySpan<double> displacement)
    {
        var (a, b, _, _) = AllBeams[beam];
        var (dx, dy, length) = Direction(g, beam);
        double area = Area(section);
        double stretch = (displacement[2 * b] - displacement[2 * a]) * dx + (displacement[2 * b + 1] - displacement[2 * a + 1]) * dy;
        double force = stretch * Elasticity * area / length, capacity = _yield * area;
        if (force < 0) // Euler, for a tube whose radius is ten times its wall
            capacity = Math.Min(capacity, Math.PI * Math.PI * Elasticity * 0.8 * area * area / (length * length));
        return force / capacity;
    }

    /// <summary>Joint displacements of the truss (finite elements, banded Cholesky).</summary>
    public void Solve(Bridge g, Span<double> matrix, Span<double> displacement)
    {
        matrix.Clear();
        displacement.Clear();
        for (int i = 0; i < Unknowns; i++) matrix[i * Band] = 100; // N/m; keeps loose joints solvable, but far too weak to carry
        for (int i = 0; i < AllBeams.Length; i++)
        {
            var section = EffectiveSection(g, i);
            if (section == Section.None) continue;
            var (a, b, _, _) = AllBeams[i];
            var (dx, dy, length) = Direction(g, i);
            double area = Area(section), k = Elasticity * area / length;
            double weight = (length * area * Density + Connection) * 9.81 / 2;
            displacement[2 * a + 1] -= weight;
            displacement[2 * b + 1] -= weight;
            ReadOnlySpan<int> index = [2 * a, 2 * a + 1, 2 * b, 2 * b + 1];
            ReadOnlySpan<double> part = [-dx, -dy, dx, dy];
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    if (index[r] >= index[c]) matrix[index[r] * Band + index[r] - index[c]] += k * part[r] * part[c];
        }
        for (int column = 0; column < Columns; column++) displacement[2 * column * Rows + 1] -= _loads[column];

        const double support = 1e13;
        matrix[0] += support;                                     // left end: fixed
        matrix[Band] += support;
        matrix[(2 * (Columns - 1) * Rows + 1) * Band] += support; // right end: may slide

        for (int i = 0; i < Unknowns; i++)
            for (int k = Math.Min(i, Band - 1); k >= 0; k--)
            {
                int j = i - k;
                double sum = matrix[i * Band + k];
                for (int m = Math.Max(0, i - Band + 1); m < j; m++) sum -= matrix[i * Band + i - m] * matrix[j * Band + j - m];
                matrix[i * Band + k] = k == 0 ? Math.Sqrt(Math.Max(sum, 1e-3)) : sum / matrix[j * Band];
            }
        for (int i = 0; i < Unknowns; i++)
        {
            for (int m = Math.Max(0, i - Band + 1); m < i; m++) displacement[i] -= matrix[i * Band + i - m] * displacement[m];
            displacement[i] /= matrix[i * Band];
        }
        for (int i = Unknowns - 1; i >= 0; i--)
        {
            for (int m = i + 1; m < Math.Min(Unknowns, i + Band); m++) displacement[i] -= matrix[m * Band + m - i] * displacement[m];
            displacement[i] /= matrix[i * Band];
        }
    }
}

/// <summary>A beam to draw, with the positions of its ends under load.</summary>
public readonly record struct BeamShape(Point A, Point B, Section Section, double Utilization);

public sealed record BridgeFrame(BeamShape[] Beams);

public sealed class BridgeView : Control
{
    private static readonly Color Tension = Color.Parse("#3B82F6"), Compression = Color.Parse("#EF4444");
    private static readonly IBrush LoadBrush = new SolidColorBrush(Color.Parse("#F97316"));
    private static readonly IPen LoadPen = new Pen(LoadBrush, 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    public const double Exaggeration = 5;

    private int? _hoverColumn;

    public double[] Loads { get; private set; } = DefaultLoads(8);
    public BridgeFrame? Frame { get; set; }

    public int Columns => Loads.Length;
    public double Span => BridgeProblem.PanelLength * (Columns - 1);

    /// <summary>The user changed a load.</summary>
    public event Action? Edited;

    public void SetPanels(int panels)
    {
        int columns = panels + 1;
        if (columns == Loads.Length) return;
        Loads = DefaultLoads(panels);
        Frame = null;
        _hoverColumn = null;
        InvalidateVisual();
    }

    private static double[] DefaultLoads(int panels)
    {
        var loads = new double[panels + 1];
        for (int i = 1; i < panels; i++) loads[i] = 100e3;
        return loads;
    }

    private double Scale => Math.Min(Bounds.Width / (Span + 6), Bounds.Height / 16);

    private Point ToScreen(double x, double y) =>
        new(Bounds.Width / 2 + (x - Span / 2) * Scale, Bounds.Height * 0.56 + (3.2 - y) * Scale);

    private int? ColumnAt(Point pos)
    {
        double x = (pos.X - ToScreen(0, 0).X) / Scale / BridgeProblem.PanelLength;
        int column = (int)Math.Round(x);
        return column is >= 1 && column < Columns - 1 ? column : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        int? col = ColumnAt(e.GetPosition(this));
        if (col == _hoverColumn) return;
        _hoverColumn = col;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        if (_hoverColumn == null) return;
        _hoverColumn = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (ColumnAt(e.GetPosition(this)) is not { } column) return; // the ends rest on the ground
        Loads[column] = Loads[column] >= 300e3 ? 0 : Loads[column] + 100e3;
        InvalidateVisual();
        Edited?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        bool dark = Ui.IsDark(this);
        context.FillRectangle(Brushes.Transparent, area);

        // Subtle engineering blueprint grid
        var gridPen = new Pen(new SolidColorBrush(dark ? Colors.White : Colors.Black, dark ? 0.045 : 0.05), 1);
        double step = Math.Max(14, 2 * Scale);
        for (double x = ToScreen(0, 0).X % step; x < Bounds.Width; x += step)
            context.DrawLine(gridPen, new Point(x, 0), new Point(x, Bounds.Height));
        for (double y = ToScreen(0, 0).Y % step; y < Bounds.Height; y += step)
            context.DrawLine(gridPen, new Point(0, y), new Point(Bounds.Width, y));

        // Interactive hover column highlight
        if (_hoverColumn is { } hc)
        {
            double cx = ToScreen(hc * BridgeProblem.PanelLength, 0).X;
            double colW = BridgeProblem.PanelLength * Scale * 0.7;
            context.FillRectangle(new SolidColorBrush(Color.Parse("#F97316"), 0.07), new Rect(cx - colW / 2, 0, colW, Bounds.Height));
        }

        var pierFill = new SolidColorBrush(Color.Parse(dark ? "#2E3748" : "#CBD5E1"));
        var pierStroke = new Pen(new SolidColorBrush(Color.Parse(dark ? "#475569" : "#94A3B8")), 1.5);
        var textBrush = Ui.Resolve(this, Ui.TextMuted);
        var neutral = Color.Parse(dark ? "#64748B" : "#94A3B8");

        // Structural supports: pinned (left) and roller (right) on concrete abutments
        for (int end = 0; end < 2; end++)
        {
            var pin = ToScreen(end == 0 ? 0 : Span, 0);
            var tri = new StreamGeometry();
            using (var p = tri.Open())
            {
                p.BeginFigure(pin + new Point(0, 2), true);
                p.LineTo(pin + new Point(-10, 17));
                p.LineTo(pin + new Point(10, 17));
                p.EndFigure(true);
            }
            context.DrawGeometry(pierFill, pierStroke, tri);
            double pierTop = pin.Y + (end == 0 ? 17 : 24);
            if (end == 1)
            {
                context.DrawEllipse(pierFill, pierStroke, pin + new Point(-5.5, 20.5), 2.8, 2.8);
                context.DrawEllipse(pierFill, pierStroke, pin + new Point(5.5, 20.5), 2.8, 2.8);
            }
            context.DrawRectangle(pierFill, pierStroke, new Rect(pin.X - 16, pierTop, 32, Math.Max(0, Bounds.Height - pierTop)), 3, 3);
        }

        // Road baseline reference
        var deckL = ToScreen(0, 0);
        var deckR = ToScreen(Span, 0);
        context.DrawLine(new Pen(Ui.Resolve(this, Ui.BorderStrong), 1.5, new DashStyle([4, 4], 0)), deckL, deckR);

        if (Frame != null)
        {
            var joints = new HashSet<Point>();
            foreach (var beam in Frame.Beams)
            {
                double t = Math.Clamp(Math.Abs(beam.Utilization), 0, 1);
                var pole = beam.Utilization < 0 ? Compression : Tension;
                byte Mix(byte from, byte to) => (byte)(from + t * (to - from));
                var color = Color.FromRgb(Mix(neutral.R, pole.R), Mix(neutral.G, pole.G), Mix(neutral.B, pole.B));
                double width = beam.Section switch { Section.Light => 2.5, Section.Medium => 5.0, _ => 8.5 };
                var a = ToScreen(beam.A.X, beam.A.Y);
                var b = ToScreen(beam.B.X, beam.B.Y);
                if (Math.Abs(beam.Utilization) > 1.0)
                    context.DrawLine(new Pen(new SolidColorBrush(Compression, 0.25), width + 5, lineCap: PenLineCap.Round), a, b);
                context.DrawLine(new Pen(new SolidColorBrush(color), width, lineCap: PenLineCap.Round), a, b);
                joints.Add(a);
                joints.Add(b);
            }
            var pinBrush = Ui.Resolve(this, Ui.BgCard);
            var pinPen = new Pen(new SolidColorBrush(Color.Parse(dark ? "#94A3B8" : "#475569")), 1.4);
            double pinR = Columns > 13 ? 2.5 : 3.2;
            foreach (var joint in joints)
                context.DrawEllipse(pinBrush, pinPen, joint, pinR, pinR);
        }
        else
        {
            Ui.DrawEmptyState(context, this, new Rect(0, 20, Bounds.Width, Math.Max(40, deckL.Y - 20)),
                $"Ready ({Span:0} m span)", "Press Start — click any road column below to adjust loads");
        }

        // Load force arrows + weight labels
        double labelFont = Columns > 13 ? 9.5 : 11;
        for (int i = 1; i < Columns - 1; i++)
        {
            var road = ToScreen(i * BridgeProblem.PanelLength, 0);
            double loadUnits = Loads[i] / 1e5;
            double arrowTop = road.Y + 14;
            if (loadUnits <= 0)
            {
                var emptyPen = new Pen(LoadBrush, 1.4, new DashStyle([2, 2], 0));
                context.DrawEllipse(null, emptyPen, new Point(road.X, arrowTop + 14), 5.5, 5.5);
                WriteCentered(context, "0t", new Point(road.X, arrowTop + 26), textBrush, labelFont);
            }
            else
            {
                double len = 10 + loadUnits * 11;
                double tipY = arrowTop + len;
                context.DrawLine(LoadPen, new Point(road.X, arrowTop), new Point(road.X, tipY));
                context.DrawLine(LoadPen, new Point(road.X - 4.5, tipY - 5.5), new Point(road.X, tipY));
                context.DrawLine(LoadPen, new Point(road.X + 4.5, tipY - 5.5), new Point(road.X, tipY));
                WriteCentered(context, $"{Loads[i] / 9810:0}t", new Point(road.X, tipY + 6), LoadBrush, labelFont);
            }
        }

        DrawLegend(context, dark);
    }

    private void DrawLegend(DrawingContext context, bool dark)
    {
        var items = new (string Label, Color Color)[]
        {
            ("Tension", Tension),
            ("Compression", Compression),
            ("Idle", Color.Parse(dark ? "#64748B" : "#94A3B8")),
        };
        double x = 18, y = 14;
        var textBrush = Ui.Resolve(this, Ui.TextPrimary);
        var mutedBrush = Ui.Resolve(this, Ui.TextMuted);
        var suffix = new FormattedText($"·  {Span:0} m span  ·  {Exaggeration:0}× sag", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, mutedBrush);
        double totalW = 16;
        var labels = items.Select(it => new FormattedText(it.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, textBrush)).ToArray();
        foreach (var l in labels) totalW += 12 + l.Width + 12;
        totalW += suffix.Width + 4;

        context.DrawRectangle(Ui.Resolve(this, Ui.BgHud), new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1),
            new Rect(10, 10, totalW, 26), 7, 7);
        for (int i = 0; i < items.Length; i++)
        {
            context.DrawEllipse(new SolidColorBrush(items[i].Color), null, new Point(x + 4, y + 9), 4, 4);
            context.DrawText(labels[i], new Point(x + 12, y + 2));
            x += 12 + labels[i].Width + 12;
        }
        context.DrawText(suffix, new Point(x - 2, y + 2));
    }

    private static void WriteCentered(DrawingContext context, string text, Point topCenter, IBrush brush, double fontSize)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Ui.MonoFont), fontSize, brush);
        context.DrawText(ft, new Point(topCenter.X - ft.Width / 2, topCenter.Y));
    }
}

public sealed class BridgePage : DemoPage<Bridge, BridgeFrame>
{
    protected override string FitnessName => "steel mass";
    protected override string FormatFitness(double value) => FormattableString.Invariant($"{value:0.000} t");

    private readonly BridgeView _view = new();
    private readonly NumericUpDown _panels;

    protected override bool HasConstraints => true;

    private static readonly string[] Grades = ["S235", "S355", "S460"];
    private readonly ComboBox _grade = new() { ItemsSource = Grades, SelectedIndex = 0 };
    private readonly NumericUpDown _sagRatio;

    public BridgePage() : base(new EngineDefaults(Population: 300, Tournament: 3, MutationRate: 0.02, GenerationsPerSecond: 60))
    {
        _panels = AddNumber("Panels (even)", 4, 16, 8, 2);
        AddParameter("Steel grade", _grade);
        _sagRatio = AddNumber("Max. sag (span / N)", 50, 800, 100, 50);
        _panels.ValueChanged += (_, _) => _view.SetPanels(EvenPanels());
        AddButton("Clear loads", () => { Array.Clear(_view.Loads); _view.InvalidateVisual(); RestartIfActive(); });
        _view.Edited += RestartIfActive;
        Build("Steel Truss Bridge", Group("Structural analysis", Ui.Well(_view), headerRight: Ui.HintBadge("Click road columns to cycle loads")),
            "Span sized at run time via Gene.Runtime (16–64 m). Click any road column to cycle its load (0–30 t); fitness is steel mass in tonnes.");
    }

    private int EvenPanels() => Math.Clamp(ReadInt(_panels) / 2 * 2, 4, 16);

    protected override IProblem<Bridge> CreateProblem()
    {
        _view.SetPanels(EvenPanels());
        return new BridgeProblem([.. _view.Loads], double.Parse(Grades[_grade.SelectedIndex][1..]) * 1e6, Read(_sagRatio));
    }

    protected override void SeedWarm(GeneticAlgorithm<Bridge> ga, Solution<Bridge> previous, int count)
    {
        if (previous.Genome.Sections.Length == ga.Best.Sections.Length) ga.Inject(previous.Genome, count);
    }

    protected override BridgeFrame Capture(GeneticAlgorithm<Bridge> ga)
    {
        var problem = (BridgeProblem)ga.Problem;
        var best = ga.Best;
        var ws = problem.CreateWorkspace();
        problem.Solve(best, ws.Matrix, ws.Displacement);
        var beams = new List<BeamShape>();
        for (int i = 0; i < problem.AllBeams.Length; i++)
        {
            var section = problem.EffectiveSection(best, i);
            if (section == Section.None) continue;
            var (a, b, _, _) = problem.AllBeams[i];
            beams.Add(new BeamShape(Moved(problem, best, a, ws.Displacement), Moved(problem, best, b, ws.Displacement), section,
                problem.Utilization(best, i, section, ws.Displacement)));
        }
        return new BridgeFrame([.. beams]);
    }

    /// <summary>A collapsing bridge would leave the screen, so the visible part is limited.</summary>
    private static Point Moved(BridgeProblem problem, Bridge g, int joint, double[] displacement)
    {
        var (x, y) = problem.Position(g, joint);
        double Visible(double d) => Math.Clamp(d * BridgeView.Exaggeration, -2, 2);
        return new Point(x + Visible(displacement[2 * joint]), y + Visible(displacement[2 * joint + 1]));
    }

    protected override void Show(BridgeFrame frame)
    {
        _view.Frame = frame;
        _view.InvalidateVisual();
    }
}
