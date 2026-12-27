using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace GA.Playground;

/// <summary>
/// A tour through any number of cities, sized at run time via <see cref="Gene.Runtime"/>.
/// Combines inversion (2-opt) and Or-opt sequence mutations with order crossover.
/// </summary>
[Genome]
public readonly ref partial struct CityTour
{
    [Permutation, Gene(Length = Gene.Runtime), InversionMutation, OrOptMutation]
    public partial Span<int> Order { get; }
}

[Problem]
public sealed partial class CityTourProblem(Point[] cities, bool twoOpt, bool manhattan = false)
{
    private readonly float[] _distances = Distances(cities, manhattan);

    public int Count => cities.Length;
    public Point[] Cities => cities;

    [Shape]
    public CityTour.Shape Shape() => new(orderLength: Math.Max(1, cities.Length));

    private static float[] Distances(Point[] cities, bool manhattan)
    {
        int n = cities.Length;
        var distances = new float[n * n];
        for (int a = 0; a < n; a++)
            for (int b = a + 1; b < n; b++)
            {
                double dx = cities[a].X - cities[b].X, dy = cities[a].Y - cities[b].Y;
                float d = (float)(manhattan ? Math.Abs(dx) + Math.Abs(dy) : Math.Sqrt(dx * dx + dy * dy));
                distances[a * n + b] = distances[b * n + a] = d;
            }
        return distances;
    }

    private float Distance(int a, int b) => _distances[a * cities.Length + b];

    /// <summary>Optional problem-aware local search: reverse stretches of the tour while that makes it shorter (2-opt), for one sweep.</summary>
    [Mutation]
    public void TwoOpt(CityTour g)
    {
        int n = cities.Length;
        if (!twoOpt || n < 4) return;
        var tour = g.Order;
        for (int i = 0; i < n - 1; i++)
            for (int j = i + 1; j < n; j++)
            {
                int before = tour[(i + n - 1) % n], after = tour[(j + 1) % n];
                if (before == tour[j]) continue; // the whole tour: reversing it changes nothing
                float gain = Distance(before, tour[i]) + Distance(tour[j], after) - Distance(before, tour[j]) - Distance(tour[i], after);
                if (gain > 1e-6f) tour[i..(j + 1)].Reverse();
            }
    }

    [Fitness(Goal.Minimize)]
    public double Length(CityTour g)
    {
        int n = cities.Length;
        if (n < 2) return 0;
        var order = g.Order;
        double total = 0;
        int previous = order[^1];
        foreach (int city in order)
        {
            total += Distance(previous, city);
            previous = city;
        }
        return total;
    }
}

public sealed record TourFrame(int[] Tour);

public sealed class TspView : UnitCanvas
{
    public const int MaxCities = 2000;

    private static readonly IBrush CityBrush = new SolidColorBrush(Color.Parse("#F97316"));
    private static readonly IBrush HoverHalo = new SolidColorBrush(Color.Parse("#F97316"), 0.25);
    private static readonly Color TourColor = Color.Parse("#3B82F6");
    private static readonly IPen TourGlowPen = new Pen(new SolidColorBrush(TourColor, 0.22), 5.5, lineJoin: PenLineJoin.Round);
    private static readonly IPen TourPen = new Pen(new SolidColorBrush(TourColor), 2.1, lineJoin: PenLineJoin.Round);
    private static readonly IPen DenseTourPen = new Pen(new SolidColorBrush(TourColor), 1.3, lineJoin: PenLineJoin.Round);

    private int? _hoveredCity;

    public List<Point> Cities { get; } = [];
    public int[] Tour { get; set; } = [];
    public bool ShowBadge { get; set; } = true;

    /// <summary>Index that was removed by the last right-click (replaced by the former last city), or null if a city was added.</summary>
    public int? LastRemovedIndex { get; private set; }

    /// <summary>The user added or removed cities.</summary>
    public event Action? Edited;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var at = ToUnit(e.GetPosition(this));
        int? nearest = null;
        if (Cities.Count > 0)
        {
            int idx = Enumerable.Range(0, Cities.Count).MinBy(i => Point.Distance(Cities[i], at));
            if (Point.Distance(Cities[idx], at) <= 0.035) nearest = idx;
        }
        if (nearest == _hoveredCity) return;
        _hoveredCity = nearest;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        if (_hoveredCity == null) return;
        _hoveredCity = null;
        InvalidateVisual();
    }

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
            LastRemovedIndex = nearest;
            _hoveredCity = null;
        }
        else
        {
            if (Cities.Count >= MaxCities) return;
            Cities.Add(at);
            LastRemovedIndex = null;
        }
        Edited?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // makes the whole area clickable
        var sq = Square;
        bool dark = Ui.IsDark(this);
        context.DrawRectangle(Ui.Resolve(this, Ui.BgWell), new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1), sq, 6, 6);

        // Subtle coordinate dot grid
        var dotBrush = new SolidColorBrush(dark ? Colors.White : Colors.Black, dark ? 0.07 : 0.08);
        for (int gx = 1; gx < 10; gx++)
            for (int gy = 1; gy < 10; gy++)
                context.DrawEllipse(dotBrush, null, ToScreen(gx / 10.0, gy / 10.0), 1, 1);

        bool dense = Cities.Count > 250;
        if (Tour.Length > 1 && Tour.Length == Cities.Count)
        {
            var route = new StreamGeometry();
            using (var path = route.Open())
            {
                Point first = Cities[Tour[0]];
                path.BeginFigure(ToScreen(first.X, first.Y), isFilled: false);
                for (int i = 1; i < Tour.Length; i++)
                {
                    Point c = Cities[Tour[i]];
                    path.LineTo(ToScreen(c.X, c.Y));
                }
                path.EndFigure(isClosed: true);
            }
            if (!dense) context.DrawGeometry(null, TourGlowPen, route);
            context.DrawGeometry(null, dense ? DenseTourPen : TourPen, route);
        }

        double r = sq.Width < 240 ? 2.8 : Cities.Count > 500 ? 2.0 : Cities.Count > 180 ? 3.0 : 4.6;
        IPen? rimPen = dense ? null : new Pen(Ui.Resolve(this, Ui.BgCard), sq.Width < 240 ? 1 : 1.6);
        for (int i = 0; i < Cities.Count; i++)
        {
            var pt = ToScreen(Cities[i].X, Cities[i].Y);
            if (_hoveredCity == i) context.DrawEllipse(HoverHalo, null, pt, r + 5, r + 5);
            context.DrawEllipse(CityBrush, rimPen, pt, r, r);
        }

        if (ShowBadge)
            Ui.DrawHudPill(context, this, sq.TopLeft + new Point(10, 10), $"{Cities.Count} cities", dot: CityBrush);
    }
}

public sealed class TspPage : DemoPage<CityTour, TourFrame>
{
    protected override string FitnessName => "tour length";
    protected override string FormatFitness(double value) => FormattableString.Invariant($"{value:0.000}");

    private readonly TspView _view = new();
    private readonly NumericUpDown _count;
    private readonly CheckBox _twoOpt = new() { Content = "2-opt sweep as [Mutation]" };

    private readonly ComboBox _metric = new() { ItemsSource = new[] { "Straight line", "City blocks (Manhattan)" }, SelectedIndex = 0 };

    public TspPage() : base(new EngineDefaults(Population: 300, Tournament: 4, MutationRate: 0.5))
    {
        _count = AddNumber("Cities to place", 3, TspView.MaxCities, 60, 10);
        AddParameter("Distance between cities", _metric);
        AddParameter("Local search", _twoOpt);
        AddButton("Random", () => Place(_ => new Point(0.03 + 0.94 * Random.Shared.NextDouble(), 0.03 + 0.94 * Random.Shared.NextDouble())));
        AddButton("Circle", () =>
        {
            int n = ReadInt(_count);
            var angles = Enumerable.Range(0, n).Select(k => 2 * Math.PI * k / n).ToArray();
            Random.Shared.Shuffle(angles); // the city numbers shouldn't give the tour away
            Place(i => new Point(0.5 + 0.45 * Math.Cos(angles[i]), 0.5 + 0.45 * Math.Sin(angles[i])));
        });
        AddButton("Clusters", () =>
        {
            int n = ReadInt(_count);
            int groups = Math.Clamp(n / 15, 4, 10);
            var centers = Enumerable.Range(0, groups)
                .Select(_ => new Point(0.14 + 0.72 * Random.Shared.NextDouble(), 0.14 + 0.72 * Random.Shared.NextDouble())).ToArray();
            Place(i =>
            {
                var c = centers[i % groups];
                double angle = Random.Shared.NextDouble() * 2 * Math.PI;
                double radius = 0.09 * Math.Sqrt(Random.Shared.NextDouble());
                return new Point(Math.Clamp(c.X + radius * Math.Cos(angle), 0.03, 0.97), Math.Clamp(c.Y + radius * Math.Sin(angle), 0.03, 0.97));
            });
        });
        AddButton("Grid", () =>
        {
            int n = ReadInt(_count), side = (int)Math.Ceiling(Math.Sqrt(n));
            var order = Enumerable.Range(0, n).ToArray();
            Random.Shared.Shuffle(order);
            Place(i => new Point(0.05 + 0.9 * (order[i] % side) / Math.Max(1, side - 1), 0.05 + 0.9 * (order[i] / side) / Math.Max(1, side - 1)));
        });
        AddButton("Clear", () => { Stop(); _view.Cities.Clear(); ClearTour(); });

        _view.Edited += () => { _view.Tour = []; _view.InvalidateVisual(); RestartIfActive(); };
        var random = new Random(1);
        for (int i = 0; i < 60; i++) _view.Cities.Add(new Point(0.03 + 0.94 * random.NextDouble(), 0.03 + 0.94 * random.NextDouble()));
        Build("Travelling Salesman", Group("Tour map", _view, headerRight: Ui.HintBadge("Click add · Right-click remove")),
            "Sized at run time with Gene.Runtime (up to 2,000 cities). Click to add a city or right-click to remove one — even mid-run. Plain evolution often settles a few percent above the shortest tour; the 2-opt sweep closes that gap within a few generations.");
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
        ClearHistory();
        _view.Tour = [];
        _view.InvalidateVisual();
    }

    protected override IProblem<CityTour> CreateProblem() =>
        new CityTourProblem([.. _view.Cities], _twoOpt.IsChecked == true, _metric.SelectedIndex == 1);

    protected override void SeedWarm(GeneticAlgorithm<CityTour> ga, Solution<CityTour> previous, int count)
    {
        var oldOrder = previous.Genome.Order;
        var problem = (CityTourProblem)ga.Problem;
        int n = problem.Count;
        if (n < 2) return;
        if (oldOrder.Length == n)
        {
            ga.Inject(previous.Genome, count);
            return;
        }

        // Adapt the previous tour to the new runtime shape when a city is added or removed mid-run.
        var storage = PopulationStorage.For<CityTour>(1, ga.Shape);
        var adapted = storage.View<CityTour>(0);
        var dst = adapted.Order;

        if (oldOrder.Length + 1 == n)
        {
            // Insert the new city (index n - 1) into the cheapest edge of the existing tour.
            var cities = problem.Cities;
            Point added = cities[n - 1];
            int bestPos = 0;
            double bestCost = double.PositiveInfinity;
            for (int i = 0; i < oldOrder.Length; i++)
            {
                Point a = cities[oldOrder[i]], b = cities[oldOrder[(i + 1) % oldOrder.Length]];
                double delta = Point.Distance(a, added) + Point.Distance(added, b) - Point.Distance(a, b);
                if (delta < bestCost) (bestCost, bestPos) = (delta, i + 1);
            }
            oldOrder[..bestPos].CopyTo(dst);
            dst[bestPos] = n - 1;
            oldOrder[bestPos..].CopyTo(dst[(bestPos + 1)..]);
            ga.Inject(adapted, count);
        }
        else if (oldOrder.Length - 1 == n && _view.LastRemovedIndex is { } removed)
        {
            // TspView moved the former last city (index n) into the removed slot.
            int k = 0;
            foreach (int city in oldOrder)
            {
                if (city == removed) continue;
                dst[k++] = city == n ? removed : city;
            }
            if (k == n) ga.Inject(adapted, count);
        }
    }

    protected override TourFrame Capture(GeneticAlgorithm<CityTour> ga)
    {
        var problem = (CityTourProblem)ga.Problem;
        return new TourFrame(problem.Count < 2 ? [] : ga.Best.Order.ToArray());
    }

    protected override void Show(TourFrame frame)
    {
        _view.Tour = frame.Tour;
        _view.InvalidateVisual();
    }
}
