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
    private static readonly IBrush SpotBrush = new SolidColorBrush(Colors.White, 0.85);
    private static readonly IPen SpotPen = new Pen(Brushes.Black);
    private static readonly IPen MinimumPen = new Pen(new SolidColorBrush(Color.Parse("#FF3B3B")), 2.5);

    private WriteableBitmap? _map;
    private Landscape _landscape = Landscape.All[0];

    public SpotsFrame? Frame { get; set; }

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
        using var clip = context.PushClip(Square);
        context.DrawImage(_map ??= DrawMap(), Square);
        foreach (var minimum in _landscape.Minima)
        {
            var at = ToScreen(_landscape.ToUnit(minimum));
            context.DrawEllipse(null, MinimumPen, at, 11, 11);
        }
        if (Frame == null) return;
        foreach (var spot in Frame.Spots) context.DrawEllipse(SpotBrush, SpotPen, ToScreen(spot), 3.5, 3.5);
        context.DrawEllipse(Brushes.Orange, SpotPen, ToScreen(Frame.Best), 5, 5);
    }

    private Point ToScreen(Point unit) => ToScreen(unit.X, 1 - unit.Y); // y points up

    /// <summary>Dark is low. Heights are ranked, so every function uses the whole range of colours.</summary>
    private unsafe WriteableBitmap DrawMap()
    {
        const int size = 256;
        var heights = new double[size * size];
        for (int i = 0; i < heights.Length; i++)
            heights[i] = _landscape.At((i % size + 0.5) / size, 1 - (i / size + 0.5) / size);
        var sorted = heights.Order().ToArray();

        (int R, int G, int B)[] colors = [(13, 8, 60), (59, 82, 139), (33, 145, 140), (94, 201, 98), (253, 231, 37)];
        var map = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = map.Lock();
        for (int i = 0; i < heights.Length; i++)
        {
            int rank = Array.BinarySearch(sorted, heights[i]);
            double t = (double)rank / heights.Length * (colors.Length - 1);
            var (a, b) = (colors[(int)t], colors[(int)t + 1]);
            double f = t - (int)t;
            byte* pixel = (byte*)buffer.Address + i / size * buffer.RowBytes + i % size * 4;
            pixel[0] = (byte)(a.B + f * (b.B - a.B));
            pixel[1] = (byte)(a.G + f * (b.G - a.G));
            pixel[2] = (byte)(a.R + f * (b.R - a.R));
            pixel[3] = 255;
        }
        return map;
    }
}

public sealed class LandscapePage : DemoPage<Spot, SpotsFrame>
{
    private readonly LandscapeView _view = new();

    public LandscapePage() : base(new EngineDefaults(Population: 100, Tournament: 2, MutationRate: 0.2, GenerationsPerSecond: 10))
    {
        var function = new ComboBox { ItemsSource = Landscape.All, SelectedIndex = 0, Width = 200 };
        function.SelectionChanged += (_, _) => _view.Landscape = (Landscape)function.SelectedItem!;
        AddParameter("Function", function);
        Build(Group("Population", _view), "Every dot is an individual looking for the lowest (darkest) point; the global minima are circled. Try other tournament sizes and mutation rates.");
    }

    protected override IProblem<Spot> CreateProblem(bool warm) => new LandscapeProblem(_view.Landscape);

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
