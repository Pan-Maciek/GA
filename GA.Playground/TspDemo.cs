using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace GA.Playground;

/// <summary>
/// A tour through up to <see cref="MaxCities"/> cities. Gene lengths are fixed at compile time, so with n cities the
/// tour is the order of the values below n; the others are skipped. Every individual is still a valid tour.
/// </summary>
[Genome]
public readonly ref partial struct CityTour
{
    public const int MaxCities = 200;

    [PermutationGene(Length = MaxCities)] // order crossover and inversion (a 2-opt move) by default
    public partial Span<int> Order { get; }

    /// <summary>Writes the cities below <paramref name="count"/> in visiting order.</summary>
    public void CopyTour(int count, Span<int> tour)
    {
        int n = 0;
        foreach (int city in Order)
            if (city < count) tour[n++] = city;
    }
}

[Problem]
public sealed partial class CityTourProblem(Point[] cities, bool twoOpt, int[]? start)
{
    private readonly double[] _distances = Distances(cities);

    public int Count => cities.Length;

    private static double[] Distances(Point[] cities)
    {
        int n = cities.Length;
        var distances = new double[n * n];
        for (int a = 0; a < n; a++)
            for (int b = 0; b < n; b++)
                distances[a * n + b] = Math.Sqrt(Math.Pow(cities[a].X - cities[b].X, 2) + Math.Pow(cities[a].Y - cities[b].Y, 2));
        return distances;
    }

    private double Distance(int a, int b) => _distances[a * cities.Length + b];

    /// <summary>After an edit, the old best tour stays in the population.</summary>
    [Initialize]
    public void PreviousBest(CityTour g, int index)
    {
        if (index == 0) start?.CopyTo(g.Order);
    }

    /// <summary>Optional local search: reverse stretches of the tour while that makes it shorter (2-opt), for one sweep.</summary>
    [Repair]
    public void TwoOpt(CityTour g)
    {
        int n = cities.Length;
        if (!twoOpt || n < 4) return;
        Span<int> tour = stackalloc int[n];
        g.CopyTour(n, tour);
        for (int i = 0; i < n - 1; i++)
            for (int j = i + 1; j < n; j++)
            {
                int before = tour[(i + n - 1) % n], after = tour[(j + 1) % n];
                if (before == tour[j]) continue; // the whole tour: reversing it changes nothing
                double gain = Distance(before, tour[i]) + Distance(tour[j], after) - Distance(before, tour[j]) - Distance(tour[i], after);
                if (gain > 1e-12) tour[i..(j + 1)].Reverse();
            }
        int next = 0;
        foreach (ref int city in g.Order)
            if (city < n) city = tour[next++];
    }

    [Fitness(Goal.Minimize)]
    public double Length(CityTour g)
    {
        int n = cities.Length;
        if (n < 2) return 0;
        double total = 0;
        int first = -1, previous = -1;
        foreach (int city in g.Order)
        {
            if (city >= n) continue;
            if (first < 0) first = city; else total += Distance(previous, city);
            previous = city;
        }
        return total + Distance(previous, first);
    }
}

public sealed record TourFrame(int[] Order, int[] Tour);

public sealed class TspView : UnitCanvas
{
    private static readonly IBrush CityBrush = new SolidColorBrush(Color.Parse("#E4572E"));
    private static readonly IPen TourPen = new Pen(new SolidColorBrush(Color.Parse("#2E86AB")), 2, lineJoin: PenLineJoin.Round);

    public List<Point> Cities { get; } = [];
    public int[] Tour { get; set; } = [];

    /// <summary>The user added or removed cities.</summary>
    public event Action? Edited;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(this);
        var at = ToUnit(pointer.Position);
        if (pointer.Properties.IsRightButtonPressed)
        {
            if (Cities.Count == 0) return;
            int nearest = Enumerable.Range(0, Cities.Count).MinBy(i => Point.Distance(Cities[i], at));
            if (Point.Distance(Cities[nearest], at) > 0.03) return;
            Cities[nearest] = Cities[^1]; // the last city takes over the index
            Cities.RemoveAt(Cities.Count - 1);
        }
        else
        {
            if (Cities.Count == CityTour.MaxCities) return;
            Cities.Add(at);
        }
        Edited?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // makes the whole area clickable
        context.DrawRectangle(new SolidColorBrush(Colors.Gray, 0.08), null, Square);
        if (Tour.Length > 1 && Tour.Length == Cities.Count)
            for (int i = 0; i < Tour.Length; i++)
            {
                Point a = Cities[Tour[i]], b = Cities[Tour[(i + 1) % Tour.Length]];
                context.DrawLine(TourPen, ToScreen(a.X, a.Y), ToScreen(b.X, b.Y));
            }
        foreach (var city in Cities) context.DrawEllipse(CityBrush, null, ToScreen(city.X, city.Y), 5, 5);
    }
}

public sealed class TspPage : DemoPage<CityTour, TourFrame>
{
    private readonly TspView _view = new();
    private readonly NumericUpDown _count;
    private readonly CheckBox _twoOpt = new() { Content = "2-opt as [Repair]" };
    private int[]? _lastOrder;

    public TspPage() : base(new EngineDefaults(Population: 300, Tournament: 4, MutationRate: 0.5))
    {
        _count = AddNumber("Cities to place", 3, CityTour.MaxCities, 60, 10);
        AddParameter("Local search", _twoOpt);
        AddButton("Random", () => Place(_ => new Point(0.03 + 0.94 * Random.Shared.NextDouble(), 0.03 + 0.94 * Random.Shared.NextDouble())));
        AddButton("Circle", () =>
        {
            int n = ReadInt(_count);
            var angles = Enumerable.Range(0, n).Select(k => 2 * Math.PI * k / n).ToArray();
            Random.Shared.Shuffle(angles); // the city numbers shouldn't give the tour away
            Place(i => new Point(0.5 + 0.45 * Math.Cos(angles[i]), 0.5 + 0.45 * Math.Sin(angles[i])));
        });
        AddButton("Clear", () => { Stop(); _view.Cities.Clear(); ClearTour(); });

        _view.Edited += () => { _view.Tour = []; _view.InvalidateVisual(); RestartIfActive(); };
        var random = new Random(1);
        for (int i = 0; i < 60; i++) _view.Cities.Add(new Point(0.03 + 0.94 * random.NextDouble(), 0.03 + 0.94 * random.NextDouble()));
        Build(Group("Tour", _view), "Click to add a city, right-click a city to remove it, also during a run: it continues from the best tour so far.");
    }

    private void Place(Func<int, Point> position)
    {
        bool active = IsActive;
        Stop();
        _view.Cities.Clear();
        for (int i = 0; i < ReadInt(_count); i++) _view.Cities.Add(position(i));
        ClearTour();
        if (active) Start(warm: false);
    }

    private void ClearTour()
    {
        _view.Tour = [];
        _view.InvalidateVisual();
    }

    protected override IProblem<CityTour> CreateProblem(bool warm) =>
        new CityTourProblem([.. _view.Cities], _twoOpt.IsChecked == true, warm ? _lastOrder : null);

    protected override TourFrame Capture(GeneticAlgorithm<CityTour> ga)
    {
        var tour = new int[((CityTourProblem)ga.Problem).Count];
        ga.Best.CopyTour(tour.Length, tour);
        return new TourFrame(ga.Best.Order.ToArray(), tour);
    }

    protected override void Show(TourFrame frame)
    {
        _lastOrder = frame.Order;
        _view.Tour = frame.Tour;
        _view.InvalidateVisual();
    }
}
