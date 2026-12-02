using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace GA.Playground;

/// <summary>An engine in the race, without its genome type.</summary>
public interface ILaneEngine
{
    int Generation { get; }
    double BestFitness { get; }
    event Action<Improvement>? Improved;
    void Step();

    /// <summary>Copies what is drawn (thread of the run) and returns how to draw it (UI thread).</summary>
    Action Capture();
}

public sealed class LaneEngine<TGenome> : ILaneEngine
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private readonly GeneticAlgorithm<TGenome> _ga;
    private readonly Func<GeneticAlgorithm<TGenome>, Action> _capture;

    public LaneEngine(IProblem<TGenome> problem, Func<GaOptions, GaOptions> configure, Func<GeneticAlgorithm<TGenome>, Action> capture)
    {
        _ga = new GeneticAlgorithm<TGenome>(problem, configure);
        _capture = capture;
        _ga.BestImproved += g => Improved?.Invoke(new Improvement(g.Generation, g.BestFitness));
    }

    public int Generation => _ga.Generation;
    public double BestFitness => _ga.BestFitness;
    public event Action<Improvement>? Improved;
    public void Step() => _ga.Step();
    public Action Capture() => _capture(_ga);
}

/// <summary>The best fitness of every lane as step lines. Move the pointer over it to read the values of a generation.</summary>
public sealed class RaceChart : Control
{
    // In a fixed order, checked for colour blindness in this order and for both themes.
    private static readonly Color[] Light = [Color.Parse("#257DE0"), Color.Parse("#F47230"), Color.Parse("#00B894"), Color.Parse("#F2A600")];
    private static readonly Color[] Dark = [Color.Parse("#338CED"), Color.Parse("#E76624"), Color.Parse("#00A888"), Color.Parse("#D28E05")];
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#7A8288"));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Colors.Gray, 0.25));
    private const double Left = 64, Bottom = 18;

    private readonly List<Improvement>[] _lines = [[], [], [], []];
    private int _generation;
    private double? _pointer;

    public static IBrush Brush(Control control, int lane) =>
        new SolidColorBrush((control.ActualThemeVariant == ThemeVariant.Dark ? Dark : Light)[lane]);

    public void Clear()
    {
        foreach (var line in _lines) line.Clear();
        _generation = 0;
        InvalidateVisual();
    }

    public void Add(int lane, Improvement[] improvements, int generation)
    {
        _lines[lane].AddRange(improvements);
        _generation = generation;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e) => SetPointer(e.GetPosition(this).X);

    protected override void OnPointerExited(PointerEventArgs e) => SetPointer(null);

    private void SetPointer(double? x)
    {
        _pointer = x;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // the pointer counts everywhere
        if (_generation == 0 || _lines.Any(l => l.Count == 0)) return;
        double low = _lines.Min(l => l[^1].Fitness), high = _lines.Max(l => l[0].Fitness); // every problem here is minimized
        double range = Math.Max(high - low, 1e-12), width = Bounds.Width - Left - 8, height = Bounds.Height - Bottom - 8;
        double X(double generation) => Left + width * generation / _generation;
        double Y(double fitness) => 4 + height * (1 - (fitness - low) / range);

        for (int i = 0; i <= 2; i++)
        {
            double value = low + range * i / 2;
            context.DrawLine(GridPen, new Point(Left, Y(value)), new Point(Left + width, Y(value)));
            var label = Text(value.ToString("0.00", CultureInfo.InvariantCulture));
            context.DrawText(label, new Point(Left - 6 - label.Width, Y(value) - label.Height / 2));
        }
        context.DrawText(Text("generation 0"), new Point(Left, Bounds.Height - Bottom));
        var end = Text(_generation.ToString());
        context.DrawText(end, new Point(Left + width - end.Width, Bounds.Height - Bottom));

        for (int lane = 0; lane < _lines.Length; lane++)
        {
            var line = new StreamGeometry();
            using (var path = line.Open())
            {
                double y = Y(_lines[lane][0].Fitness);
                path.BeginFigure(new Point(Left, y), isFilled: false);
                foreach (var point in _lines[lane])
                {
                    path.LineTo(new Point(X(point.Generation), y));
                    y = Y(point.Fitness);
                    path.LineTo(new Point(X(point.Generation), y));
                }
                path.LineTo(new Point(Left + width, y));
                path.EndFigure(isClosed: false);
            }
            context.DrawGeometry(null, new Pen(Brush(this, lane), 2, lineJoin: PenLineJoin.Round), line);
        }
        if (_pointer is { } pointer && pointer >= Left && pointer <= Left + width) DrawValues(context, (int)Math.Round((pointer - Left) / width * _generation), X);
    }

    private void DrawValues(DrawingContext context, int generation, Func<double, double> x)
    {
        double at = x(generation);
        context.DrawLine(new Pen(TextBrush), new Point(at, 4), new Point(at, Bounds.Height - Bottom));
        double left = at + 8 + 120 > Bounds.Width ? at - 128 : at + 8;
        var background = ActualThemeVariant == ThemeVariant.Dark ? Color.Parse("#191919") : Colors.White;
        context.DrawRectangle(new SolidColorBrush(background, 0.92), GridPen, new Rect(left, 2, 120, 82), 4, 4);
        context.DrawText(Text($"generation {generation}"), new Point(left + 6, 4));
        for (int lane = 0; lane < _lines.Length; lane++)
        {
            double fitness = _lines[lane].FindLast(p => p.Generation <= generation).Fitness;
            context.DrawEllipse(Brush(this, lane), null, new Point(left + 12, 28 + 15 * lane), 4, 4);
            context.DrawText(Text(FormattableString.Invariant($"{lane + 1}: {fitness:0.0000}")), new Point(left + 22, 20 + 15 * lane));
        }
    }

    private static FormattedText Text(string text) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, TextBrush);
}

/// <summary>Four engines solve the same problem from the same initial population, one generation at a time, with different settings.</summary>
public sealed class RacePage : RunPage
{
    private const int Lanes = 4, CityCount = 60;

    private static readonly (string Name, Selection Selection)[] Selections =
    [
        ("Tournament (2)", Selection.Tournament(2)), ("Tournament (7)", Selection.Tournament(7)), ("Roulette wheel", Selection.Proportional(Sampling.Independent)),
        ("Stochastic universal", Selection.Proportional()), ("Rank", Selection.Rank()), ("Truncation (30%)", Selection.Truncation(0.3f)),
        ("Truncation (2%)", Selection.Truncation(0.02)), ("Sigma scaled", Selection.SigmaScaled()),
    ];

    private static readonly (string Name, Func<float, IRate> Create)[] Rates =
    [
        ("Fixed rate", r => Rate.Fixed(r)),
        ("Decaying rate", r => Rate.Decay(Math.Min(1, 3 * r), r / 3, generations: 500)),
        ("Higher when stuck", r => Rate.Stagnation(r, Math.Min(1, 3 * r), after: 30)),
    ];

    private sealed class Lane
    {
        public readonly ComboBox Selection = new(), Rate = new();
        public readonly TextBlock Best = new() { VerticalAlignment = VerticalAlignment.Center };
        public readonly Ellipse Dot = new() { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
        public readonly LandscapeView Landscape = new() { IsHitTestVisible = false };
        public readonly TspView Tour = new() { IsHitTestVisible = false, IsVisible = false };
    }

    private readonly Lane[] _lanes = new Lane[Lanes];
    private readonly RaceChart _chart = new() { Height = 104 };
    private readonly ComboBox _problem;
    private readonly NumericUpDown _population, _rate;

    public RacePage() : base(generationsPerSecond: 60)
    {
        _problem = new ComboBox { ItemsSource = new object[] { "Travelling salesman" }.Concat(Landscape.All).ToArray(), SelectedIndex = 0, Width = 200 };
        AddParameter("Problem", _problem);
        _population = AddNumber("Population size", 10, 1000, 100, 10);
        _rate = AddNumber("Mutation rate", 0, 1, 0.2, 0.01);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), RowDefinitions = new RowDefinitions("*,6,*") };
        int[] selections = [0, 1, 2, 5];
        for (int i = 0; i < Lanes; i++)
        {
            var lane = _lanes[i] = new Lane();
            lane.Selection.ItemsSource = Selections.Select(s => s.Name).ToArray();
            lane.Selection.SelectedIndex = selections[i];
            lane.Rate.ItemsSource = Rates.Select(r => r.Name).ToArray();
            lane.Rate.SelectedIndex = 0;
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 4),
                Children = { lane.Dot, new TextBlock { Text = $"{i + 1}", VerticalAlignment = VerticalAlignment.Center }, lane.Selection, lane.Rate, lane.Best },
            };
            DockPanel.SetDock(header, Dock.Top);
            var panel = new DockPanel { Children = { header, new Panel { Children = { lane.Landscape, lane.Tour } } } };
            Grid.SetColumn(panel, i % 2 * 2);
            Grid.SetRow(panel, i / 2 * 2);
            grid.Children.Add(panel);
        }
        _problem.SelectionChanged += (_, _) => { Stop(); ShowProblem(); };
        ActualThemeVariantChanged += (_, _) => ColorDots();
        ColorDots();
        ShowProblem();
        Build(grid, "Four engines with the same initial population. Choose a selection method and a mutation rate schedule for each; the lowest line wins.",
            Group("Best fitness over the generations", _chart));
    }

    private void ColorDots()
    {
        for (int i = 0; i < Lanes; i++) _lanes[i].Dot.Fill = RaceChart.Brush(this, i);
    }

    private void ShowProblem()
    {
        var random = new Random(3);
        var cities = Enumerable.Range(0, CityCount).Select(_ => new Point(0.03 + 0.94 * random.NextDouble(), 0.03 + 0.94 * random.NextDouble())).ToArray();
        foreach (var lane in _lanes)
        {
            lane.Best.Text = "";
            if (_problem.SelectedItem is Landscape landscape) lane.Landscape.Landscape = landscape;
            lane.Landscape.IsVisible = _problem.SelectedItem is Landscape;
            lane.Tour.IsVisible = !lane.Landscape.IsVisible;
            lane.Tour.Cities.Clear();
            lane.Tour.Cities.AddRange(cities);
            lane.Tour.Tour = [];
            lane.Tour.InvalidateVisual();
        }
        _chart.Clear();
    }

    protected override Action<RunContext> Prepare(bool warm)
    {
        _chart.Clear();
        ulong seed = (ulong)Random.Shared.NextInt64(); // the same for all, so nobody starts with better luck
        int population = ReadInt(_population);
        float rate = (float)Read(_rate);
        var landscape = _problem.SelectedItem as Landscape;
        Point[] cities = [.. _lanes[0].Tour.Cities];
        var settings = _lanes.Select(l => (Selections[l.Selection.SelectedIndex].Selection, Rate: Rates[l.Rate.SelectedIndex].Create(rate))).ToArray();
        return run => Work(run, Enumerable.Range(0, Lanes).Select(i =>
        {
            GaOptions Configure(GaOptions o) => o with
            {
                Seed = seed, PopulationSize = population, EliteCount = Math.Max(1, population / 50), Selection = settings[i].Selection,
                MutationRate = settings[i].Rate, MaxDegreeOfParallelism = EngineThreads,
            };
            return landscape != null ? CreateLandscapeEngine(_lanes[i], landscape, Configure) : CreateTourEngine(_lanes[i], cities, Configure);
        }).ToArray());
    }

    private static ILaneEngine CreateLandscapeEngine(Lane lane, Landscape landscape, Func<GaOptions, GaOptions> configure) =>
        new LaneEngine<Spot>(new LandscapeProblem(landscape), configure, ga =>
        {
            var frame = LandscapePage.CaptureSpots(ga);
            return () => { lane.Landscape.Frame = frame; lane.Landscape.InvalidateVisual(); };
        });

    private static ILaneEngine CreateTourEngine(Lane lane, Point[] cities, Func<GaOptions, GaOptions> configure) =>
        new LaneEngine<CityTour>(new CityTourProblem(cities, twoOpt: false), configure, ga =>
        {
            var tour = new int[cities.Length];
            ga.Best.CopyTour(tour.Length, tour);
            return () => { lane.Tour.Tour = tour; lane.Tour.InvalidateVisual(); };
        });

    private void Work(RunContext run, ILaneEngine[] engines)
    {
        var improvements = engines.Select(e => new List<Improvement> { new(0, e.BestFitness) }).ToArray();
        for (int i = 0; i < engines.Length; i++) engines[i].Improved += improvements[i].Add;
        void Publish()
        {
            int generation = engines[0].Generation;
            var draw = engines.Select(e => e.Capture()).ToArray();
            var best = engines.Select(e => e.BestFitness).ToArray();
            var lines = improvements.Select(l => l.ToArray()).ToArray();
            foreach (var line in improvements) line.Clear();
            run.Post(() =>
            {
                double leader = best.Min();
                for (int i = 0; i < draw.Length; i++)
                {
                    draw[i]();
                    _lanes[i].Best.Text = best[i].ToString("0.0000", CultureInfo.InvariantCulture);
                    _lanes[i].Best.FontWeight = best[i] == leader ? FontWeight.Bold : FontWeight.Normal;
                    _chart.Add(i, lines[i], generation);
                }
            });
        }

        Publish();
        run.WaitWhilePaused();
        while (!run.Token.IsCancellationRequested)
        {
            foreach (var engine in engines) engine.Step();
            run.AfterGeneration(Publish);
        }
    }
}
