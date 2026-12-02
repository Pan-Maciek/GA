using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace GA.Playground;

public enum Section : byte { Light, Medium, Heavy }

/// <summary>
/// The left half of a truss; the right half mirrors it. Joints stand on a grid of nine columns and three rows, the lowest
/// of which carries the road.
/// </summary>
[Genome]
public readonly ref partial struct Bridge
{
    public const int Beams = 38, FreeJoints = 10;

    [Gene(Length = Beams)] public partial BitSet Present { get; }
    [Gene(Length = Beams)] public partial Span<Section> Sections { get; }
    [Gene(Length = FreeJoints), Domain(-1.4, 1.4)] public partial Span<float> Lift { get; } // of the joints above the road, in metres
}

/// <summary>The lightest bridge that carries its load: steel, 32 m long, held at both ends of the road.</summary>
[Problem]
public sealed partial class BridgeProblem(double[] loads, Solution<Bridge>? start)
{
    public const int Columns = 9, Rows = 3, Joints = Columns * Rows;
    public const double PanelLength = 4, Span = PanelLength * (Columns - 1);

    private const int Unknowns = 2 * Joints, Band = 2 * (Rows + 1) + 2; // neighbours differ by at most Rows + 1 joints
    private const double Elasticity = 200e9, Yield = 235e6, Density = 7850, MaxDeflection = Span / 100, Connection = 50;

    /// <summary>Every possible beam with the gene that describes it. Beams of the road are always there.</summary>
    public static readonly (int A, int B, int Gene, bool Road)[] AllBeams = ListBeams();

    /// <summary>Extra load on each joint of the road, in newtons.</summary>
    public double[] Loads => loads;

    private static (int, int, int, bool)[] ListBeams()
    {
        var beams = new List<(int, int, int, bool)>();
        int gene = 0;
        void Add(int columnA, int rowA, int columnB, int rowB)
        {
            bool road = rowA == 0 && rowB == 0;
            beams.Add((columnA * Rows + rowA, columnB * Rows + rowB, gene, road));
            int mirrorA = Columns - 1 - columnA, mirrorB = Columns - 1 - columnB;
            if (mirrorA != columnA || mirrorB != columnB) beams.Add((mirrorA * Rows + rowA, mirrorB * Rows + rowB, gene, road));
            gene++;
        }
        for (int column = 0; column <= Columns / 2; column++)
            for (int row = 0; row < Rows; row++)
            {
                if (row + 1 < Rows) Add(column, row, column, row + 1);
                if (column == Columns / 2) continue;
                Add(column, row, column + 1, row);
                if (row + 1 == Rows) continue;
                Add(column, row, column + 1, row + 1);
                Add(column, row + 1, column + 1, row);
            }
        return gene == Bridge.Beams ? [.. beams] : throw new InvalidOperationException($"{gene} beams, not {Bridge.Beams}.");
    }

    /// <summary>Converged bridges are often exact copies, which say nothing new.</summary>
    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { MutateDuplicates = true };

    /// <summary>After the load was edited, some copies of the old best bridge take part.</summary>
    [Initialize]
    public void PreviousBest(Bridge g, int index)
    {
        if (start is not null && index < 10) start.Genome.CopyTo(g);
    }

    public static bool Exists(Bridge g, int beam) => AllBeams[beam].Road || g.Present[AllBeams[beam].Gene];

    public static double Area(Section section) => section switch { Section.Light => 20e-4, Section.Medium => 50e-4, _ => 120e-4 };

    public static (double X, double Y) Position(Bridge g, int joint)
    {
        int column = joint / Rows, row = joint % Rows;
        if (row == 0) return (column * PanelLength, 0);
        int mirrored = Math.Min(column, Columns - 1 - column);
        return (column * PanelLength, 0.5 + 3 * row + g.Lift[mirrored * (Rows - 1) + row - 1]);
    }

    private static (double Dx, double Dy, double Length) Direction(Bridge g, int beam)
    {
        var (a, b) = (Position(g, AllBeams[beam].A), Position(g, AllBeams[beam].B));
        double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
        return (dx / length, dy / length, length);
    }

    /// <summary>Tonnes of steel, with 50 kg per beam for its connections.</summary>
    [Fitness(Goal.Minimize)]
    public double Mass(Bridge g)
    {
        double mass = 0;
        for (int i = 0; i < AllBeams.Length; i++)
            if (Exists(g, i)) mass += Direction(g, i).Length * Area(g.Sections[AllBeams[i].Gene]) * Density + Connection;
        return mass / 1000;
    }

    /// <summary>By which fraction the most loaded beam is overloaded.</summary>
    [Constraint]
    public double Strength(Bridge g)
    {
        Span<double> displacement = stackalloc double[Unknowns];
        Solve(g, displacement);
        double worst = 0;
        for (int i = 0; i < AllBeams.Length; i++)
            if (Exists(g, i)) worst = Math.Max(worst, Math.Abs(Utilization(g, i, displacement)));
        return Math.Log10(Math.Max(worst, 1e-9));
    }

    /// <summary>Order of magnitude by which the bridge sags too much. A bridge that isn't rigid collapses, which is a huge number.</summary>
    [Constraint]
    public double Stiffness(Bridge g)
    {
        Span<double> displacement = stackalloc double[Unknowns];
        Solve(g, displacement);
        double worst = 1e-9;
        for (int column = 0; column < Columns; column++) worst = Math.Max(worst, Math.Abs(displacement[2 * column * Rows + 1]));
        return Math.Log10(worst / MaxDeflection);
    }

    /// <summary>Force in a beam as a fraction of what it can carry; negative under compression, where long thin beams buckle.</summary>
    public static double Utilization(Bridge g, int beam, ReadOnlySpan<double> displacement)
    {
        var (a, b, gene, _) = AllBeams[beam];
        var (dx, dy, length) = Direction(g, beam);
        double area = Area(g.Sections[gene]);
        double stretch = (displacement[2 * b] - displacement[2 * a]) * dx + (displacement[2 * b + 1] - displacement[2 * a + 1]) * dy;
        double force = stretch * Elasticity * area / length, capacity = Yield * area;
        if (force < 0) // Euler, for a tube whose radius is ten times its wall
            capacity = Math.Min(capacity, Math.PI * Math.PI * Elasticity * 0.8 * area * area / (length * length));
        return force / capacity;
    }

    /// <summary>Joint displacements of the truss (finite elements, banded Cholesky).</summary>
    public void Solve(Bridge g, Span<double> displacement)
    {
        Span<double> matrix = stackalloc double[Unknowns * Band]; // lower triangle: row i, column i - k at [i * Band + k]
        matrix.Clear();
        displacement.Clear();
        for (int i = 0; i < Unknowns; i++) matrix[i * Band] = 100; // N/m; keeps loose joints solvable, but far too weak to carry
        for (int i = 0; i < AllBeams.Length; i++)
        {
            if (!Exists(g, i)) continue;
            var (a, b, gene, _) = AllBeams[i];
            var (dx, dy, length) = Direction(g, i);
            double area = Area(g.Sections[gene]), k = Elasticity * area / length;
            double weight = (length * area * Density + Connection) * 9.81 / 2;
            displacement[2 * a + 1] -= weight;
            displacement[2 * b + 1] -= weight;
            ReadOnlySpan<int> index = [2 * a, 2 * a + 1, 2 * b, 2 * b + 1];
            ReadOnlySpan<double> part = [-dx, -dy, dx, dy];
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    if (index[r] >= index[c]) matrix[index[r] * Band + index[r] - index[c]] += k * part[r] * part[c];
        }
        for (int column = 0; column < Columns; column++) displacement[2 * column * Rows + 1] -= loads[column];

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

public sealed record BridgeFrame(BeamShape[] Beams, Solution<Bridge> Best);

public sealed class BridgeView : Control
{
    private static readonly Color Neutral = Color.Parse("#A9AEB2"), Tension = Color.Parse("#257DE0"), Compression = Color.Parse("#EC4647");
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#7A8288"));
    private static readonly IBrush LoadBrush = new SolidColorBrush(Color.Parse("#F47230"));

    public const double Exaggeration = 5;

    public double[] Loads { get; } = [0, 100e3, 100e3, 100e3, 100e3, 100e3, 100e3, 100e3, 0];
    public BridgeFrame? Frame { get; set; }

    /// <summary>The user changed a load.</summary>
    public event Action? Edited;

    private double Scale => Math.Min(Bounds.Width / (BridgeProblem.Span + 4), Bounds.Height / 15);

    private Point ToScreen(double x, double y) =>
        new(Bounds.Width / 2 + (x - BridgeProblem.Span / 2) * Scale, Bounds.Height * 0.5 + (3.5 - y) * Scale);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        double x = (e.GetPosition(this).X - ToScreen(0, 0).X) / Scale / BridgeProblem.PanelLength;
        int column = (int)Math.Round(x);
        if (column is < 1 or >= BridgeProblem.Columns - 1) return; // the ends rest on the ground
        Loads[column] = Loads[column] >= 300e3 ? 0 : Loads[column] + 100e3;
        InvalidateVisual();
        Edited?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // makes the whole area clickable
        foreach (double x in new[] { 0, BridgeProblem.Span })
        {
            var top = ToScreen(x, 0);
            context.FillRectangle(TextBrush, new Rect(top.X - 12, top.Y + 8, 24, Math.Max(0, Bounds.Height - top.Y - 8)));
        }
        if (Frame != null)
            foreach (var beam in Frame.Beams)
            {
                double t = Math.Clamp(Math.Abs(beam.Utilization), 0, 1);
                var pole = beam.Utilization < 0 ? Compression : Tension;
                byte Mix(byte from, byte to) => (byte)(from + t * (to - from));
                var color = Color.FromRgb(Mix(Neutral.R, pole.R), Mix(Neutral.G, pole.G), Mix(Neutral.B, pole.B));
                double width = beam.Section switch { Section.Light => 3, Section.Medium => 6, _ => 10 };
                context.DrawLine(new Pen(new SolidColorBrush(color), width, lineCap: PenLineCap.Round),
                    ToScreen(beam.A.X, beam.A.Y), ToScreen(beam.B.X, beam.B.Y));
            }
        for (int i = 1; i < BridgeProblem.Columns - 1; i++)
        {
            var at = ToScreen(i * BridgeProblem.PanelLength, -2);
            double height = Loads[i] / 1e5 * 12;
            if (height == 0) context.DrawEllipse(null, new Pen(LoadBrush), at + new Point(0, 6), 4, 4);
            else context.FillRectangle(LoadBrush, new Rect(at.X - 9, at.Y, 18, height));
            Write(context, $"{Loads[i] / 9810:0} t", at + new Point(-12, 40));
        }
        Write(context, $"blue: tension, red: compression, grey: idle. Sagging is shown {Exaggeration:0} times too large.", new Point(6, 4));
    }

    private static void Write(DrawingContext context, string text, Point at) => context.DrawText(
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, TextBrush), at);
}

public sealed class BridgePage : DemoPage<Bridge, BridgeFrame>
{
    private readonly BridgeView _view = new();

    public BridgePage() : base(new EngineDefaults(Population: 300, Tournament: 3, MutationRate: 0.02, GenerationsPerSecond: 60))
    {
        AddButton("Clear loads", () => { Array.Clear(_view.Loads); _view.InvalidateVisual(); RestartIfActive(); });
        _view.Edited += RestartIfActive;
        Build(Group("Bridge", _view), "Click below the road to change a load, also during a run. Fitness is the mass in tonnes. No beam may be overloaded or buckle, and the road may sag by 1% of the span.");
    }

    protected override IProblem<Bridge> CreateProblem(bool warm) =>
        new BridgeProblem([.. _view.Loads], warm ? _view.Frame?.Best : null);

    protected override BridgeFrame Capture(GeneticAlgorithm<Bridge> ga)
    {
        var best = ga.Best;
        var displacement = new double[2 * BridgeProblem.Joints];
        ((BridgeProblem)ga.Problem).Solve(best, displacement);
        var beams = new List<BeamShape>();
        for (int i = 0; i < BridgeProblem.AllBeams.Length; i++)
        {
            if (!BridgeProblem.Exists(best, i)) continue;
            var (a, b, gene, _) = BridgeProblem.AllBeams[i];
            beams.Add(new BeamShape(Moved(best, a, displacement), Moved(best, b, displacement), best.Sections[gene],
                BridgeProblem.Utilization(best, i, displacement)));
        }
        return new BridgeFrame([.. beams], ga.SnapshotBest());
    }

    /// <summary>A collapsing bridge would leave the screen, so the visible part is limited.</summary>
    private static Point Moved(Bridge g, int joint, double[] displacement)
    {
        var (x, y) = BridgeProblem.Position(g, joint);
        double Visible(double d) => Math.Clamp(d * BridgeView.Exaggeration, -2, 2);
        return new Point(x + Visible(displacement[2 * joint]), y + Visible(displacement[2 * joint + 1]));
    }

    protected override void Show(BridgeFrame frame)
    {
        _view.Frame = frame;
        _view.InvalidateVisual();
    }
}
