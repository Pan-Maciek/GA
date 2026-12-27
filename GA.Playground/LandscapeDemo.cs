using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace GA.Playground;

/// <summary>A point of the landscape, with both coordinates scaled to [0, 1].</summary>
[Genome]
public readonly ref partial struct Spot
{
    [Gene(Length = 2), Domain(0, 1), GaussianMutation(0.05)] // blend crossover by default
    public partial ReadOnlySpan<double> Position { get; }
}

/// <summary>A classic test function of two variables on a square, with its global minima.</summary>
public sealed record Landscape(string Name, double Min, double Max, Func<double, double, double> Value, params (double X, double Y)[] Minima)
{
    public static readonly Landscape[] All =
    [
        new("Rastrigin", -5.12, 5.12, (x, y) => 20 + x * x + y * y - 10 * (Math.Cos(2 * Math.PI * x) + Math.Cos(2 * Math.PI * y)), (0, 0)),
        new("Ackley", -5, 5, (x, y) => 20 + Math.E - 20 * Math.Exp(-0.2 * Math.Sqrt((x * x + y * y) / 2))
            - Math.Exp((Math.Cos(2 * Math.PI * x) + Math.Cos(2 * Math.PI * y)) / 2), (0, 0)),
        new("Himmelblau (4 optima)", -5, 5, (x, y) => Math.Pow(x * x + y - 11, 2) + Math.Pow(x + y * y - 7, 2),
            (3, 2), (-2.805118, 3.131312), (-3.779310, -3.283186), (3.584428, -1.848127)),
        new("Schwefel", -500, 500, (x, y) => 837.9657745 - x * Math.Sin(Math.Sqrt(Math.Abs(x))) - y * Math.Sin(Math.Sqrt(Math.Abs(y))),
            (420.9687, 420.9687)),
        new("Eggholder", -512, 512, (x, y) => -(y + 47) * Math.Sin(Math.Sqrt(Math.Abs(x / 2 + y + 47)))
            - x * Math.Sin(Math.Sqrt(Math.Abs(x - y - 47))), (512, 404.2319)),
    ];

    /// <summary>The same function turned about the centre, which couples the two variables.</summary>
    public Landscape Rotated(double degrees)
    {
        if (degrees == 0) return this;
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        double centre = (Min + Max) / 2;
        (double X, double Y) Turn(double x, double y, double s) =>
            (centre + cos * (x - centre) - s * (y - centre), centre + s * (x - centre) + cos * (y - centre));
        var value = Value;
        return this with
        {
            Value = (x, y) => { var p = Turn(x, y, sin); return value(Math.Clamp(p.X, Min, Max), Math.Clamp(p.Y, Min, Max)); },
            Minima = [.. Minima.Select(m => Turn(m.X, m.Y, -sin)).Where(m => m.X >= Min && m.X <= Max && m.Y >= Min && m.Y <= Max)],
        };
    }

    public double At(double u, double v) => Value(Min + u * (Max - Min), Min + v * (Max - Min));

    public Point ToUnit((double X, double Y) p) => new((p.X - Min) / (Max - Min), (p.Y - Min) / (Max - Min));

    public override string ToString() => Name;
}

[Problem]
public sealed partial class LandscapeProblem(Landscape landscape)
{
    [Fitness(Goal.Minimize)]
    public double Height(Spot g) => landscape.At(g.Position[0], g.Position[1]);
}

public sealed record SpotsFrame(Point[] Spots, Point Best);

public sealed class LandscapeView : UnitCanvas
{
    private static readonly IBrush SpotBrush = new SolidColorBrush(Colors.White, 0.9);
    private static readonly IPen SpotPen = new Pen(new SolidColorBrush(Color.Parse("#0F172A"), 0.85), 1.1);
    private static readonly IBrush BestBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush BestHalo = new SolidColorBrush(Color.Parse("#F59E0B"), 0.35);
    private static readonly IPen MinimumHaloPen = new Pen(new SolidColorBrush(Colors.Black, 0.45), 3.6);
    private static readonly IPen MinimumPen = new Pen(new SolidColorBrush(Color.Parse("#FF4D6D")), 2);

    private WriteableBitmap? _map;
    private Landscape _landscape = Landscape.All[0];

    public SpotsFrame? Frame { get; set; }
    public bool ShowLegend { get; set; } = true;

    public Landscape Landscape
    {
        get => _landscape;
        set
        {
            _landscape = value;
            _map = null;
            Frame = null;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var sq = Square;
        using (context.PushClip(new RoundedRect(sq, 6)))
        {
            context.DrawImage(_map ??= DrawMap(), sq);

            // Global minimum target crosshairs
            double r = sq.Width < 240 ? 7 : 11;
            foreach (var minimum in _landscape.Minima)
            {
                var at = ToScreen(_landscape.ToUnit(minimum));
                context.DrawEllipse(null, MinimumHaloPen, at, r, r);
                context.DrawEllipse(null, MinimumPen, at, r, r);
                context.DrawLine(MinimumPen, at - new Point(r + 3, 0), at - new Point(r * 0.45, 0));
                context.DrawLine(MinimumPen, at + new Point(r * 0.45, 0), at + new Point(r + 3, 0));
                context.DrawLine(MinimumPen, at - new Point(0, r + 3), at - new Point(0, r * 0.45));
                context.DrawLine(MinimumPen, at + new Point(0, r * 0.45), at + new Point(0, r + 3));
            }

            if (Frame != null)
            {
                double dotR = sq.Width < 240 ? 2.6 : 3.5;
                foreach (var spot in Frame.Spots) context.DrawEllipse(SpotBrush, SpotPen, ToScreen(spot), dotR, dotR);
                var bestPt = ToScreen(Frame.Best);
                context.DrawEllipse(BestHalo, null, bestPt, dotR + 6, dotR + 6);
                context.DrawEllipse(BestBrush, SpotPen, bestPt, dotR + 1.8, dotR + 1.8);
            }

            if (ShowLegend && sq.Width >= 240)
                Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10),
                    $"{_landscape.Name}  ·  [{_landscape.Min}, {_landscape.Max}]", dot: BestBrush);
        }
        context.DrawRectangle(null, new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);
    }

    private Point ToScreen(Point unit) => ToScreen(unit.X, 1 - unit.Y); // y points up

    /// <summary>Dark is low. Heights are ranked with subtle topographic contour lines so valleys pop.</summary>
    private unsafe WriteableBitmap DrawMap()
    {
        const int size = 320;
        var heights = new double[size * size];
        for (int i = 0; i < heights.Length; i++)
            heights[i] = _landscape.At((i % size + 0.5) / size, 1 - (i / size + 0.5) / size);
        var sorted = heights.Order().ToArray();

        var bands = new byte[size * size];
        var tValues = new double[size * size];
        for (int i = 0; i < heights.Length; i++)
        {
            double frac = (double)Array.BinarySearch(sorted, heights[i]) / heights.Length;
            tValues[i] = frac;
            bands[i] = (byte)(frac * 12); // 12 topographic contour levels
        }

        (int R, int G, int B)[] colors = [(13, 8, 60), (59, 82, 139), (33, 145, 140), (94, 201, 98), (253, 231, 37)];
        var map = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = map.Lock();
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int i = y * size + x;
                double t = tValues[i] * (colors.Length - 1);
                int idx = Math.Min((int)t, colors.Length - 2);
                var (a, b) = (colors[idx], colors[idx + 1]);
                double f = t - idx;
                double r = a.R + f * (b.R - a.R), g = a.G + f * (b.G - a.G), bl = a.B + f * (b.B - a.B);
                bool contour = (x + 1 < size && bands[i] != bands[i + 1]) || (y + 1 < size && bands[i] != bands[i + size]);
                if (contour)
                {
                    r = r * 0.86 + 12;
                    g = g * 0.86 + 12;
                    bl = bl * 0.86 + 12;
                }
                byte* pixel = (byte*)buffer.Address + y * buffer.RowBytes + x * 4;
                pixel[0] = (byte)Math.Clamp(bl, 0, 255);
                pixel[1] = (byte)Math.Clamp(g, 0, 255);
                pixel[2] = (byte)Math.Clamp(r, 0, 255);
                pixel[3] = 255;
            }
        return map;
    }
}

public sealed class LandscapePage : DemoPage<Spot, SpotsFrame>
{
    protected override string FitnessName => "height";

    private readonly LandscapeView _view = new();

    public LandscapePage() : base(new EngineDefaults(Population: 100, Tournament: 2, MutationRate: 0.2, GenerationsPerSecond: 10))
    {
        var function = new ComboBox { ItemsSource = Landscape.All, SelectedIndex = 0 };
        AddParameter("Function", function);
        var rotation = AddNumber("Rotation (°)", 0, 355, 0, 15);
        void Apply() => _view.Landscape = ((Landscape)function.SelectedItem!).Rotated(Read(rotation));
        function.SelectionChanged += (_, _) => Apply();
        rotation.ValueChanged += (_, _) => Apply();
        Build("Function Landscape", Group("Population terrain", _view),
            "Every dot is an individual seeking the darkest valley; global minima are marked with crosshairs. Experiment with tournament size and mutation rate.");
    }

    protected override IProblem<Spot> CreateProblem() => new LandscapeProblem(_view.Landscape);

    protected override SpotsFrame Capture(GeneticAlgorithm<Spot> ga) => CaptureSpots(ga);

    public static SpotsFrame CaptureSpots(GeneticAlgorithm<Spot> ga)
    {
        var spots = new Point[ga.PopulationSize];
        for (int i = 0; i < spots.Length; i++) spots[i] = new Point(ga[i].Position[0], ga[i].Position[1]);
        return new SpotsFrame(spots, new Point(ga.Best.Position[0], ga.Best.Position[1]));
    }

    protected override void Show(SpotsFrame frame)
    {
        _view.Frame = frame;
        _view.InvalidateVisual();
    }
}
