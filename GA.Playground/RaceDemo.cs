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
    private static readonly Color[] Light = [Color.Parse("#2563EB"), Color.Parse("#EA580C"), Color.Parse("#059669"), Color.Parse("#D97706")];
    private static readonly Color[] Dark = [Color.Parse("#3B82F6"), Color.Parse("#F97316"), Color.Parse("#10B981"), Color.Parse("#F59E0B")];
    private const double Left = 64, Right = 10, Top = 6, Bottom = 18;

    private readonly List<Improvement>[] _lines = [[], [], [], []];
    private int _generation;
    private double? _pointer;
    private bool _logX, _logY;

    public bool LogX
    {
        get => _logX;
        set { _logX = value; InvalidateVisual(); }
    }

    public bool LogY
    {
        get => _logY;
        set { _logY = value; InvalidateVisual(); }
    }

    public static IBrush Brush(Control control, int lane) =>
        new SolidColorBrush((control.ActualThemeVariant == ThemeVariant.Dark ? Dark : Light)[lane]);

    public void Clear()
    {
        foreach (var line in _lines) line.Clear();
        _generation = 0;
        _pointer = null;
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
        if (_generation == 0 || _lines.Any(l => l.Count == 0))
        {
            Ui.DrawEmptyState(context, this, new Rect(Bounds.Size), "No race data yet", "Press Start to compare all four lanes over time");
            return;
        }
        double low = _lines.Min(l => l[^1].Fitness), high = _lines.Max(l => l[0].Fitness); // every problem here is minimized
        double width = Math.Max(1, Bounds.Width - Left - Right), height = Math.Max(1, Bounds.Height - Top - Bottom);
        double X(double generation) => ChartAxis.MapX(generation, _generation, Left, width, _logX);
        double Y(double fitness) => ChartAxis.MapY(fitness, low, high, Top, height, _logY);

        var textBrush = Ui.Resolve(this, Ui.TextMuted);
        var gridPen = new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1, new DashStyle([3, 3], 0));
        double baseY = Top + height;

        ChartAxis.DrawYAxis(context, low, high, Left, width, Top, height, _logY, showMiddleLabel: true, gridPen, textBrush);
        context.DrawLine(new Pen(Ui.Resolve(this, Ui.BorderStrong), 1), new Point(Left, baseY), new Point(Left + width, baseY));
        ChartAxis.DrawXAxis(context, _generation, Left, width, Top, baseY, Bounds.Height - Bottom + 3, _logX, gridPen, textBrush);

        for (int lane = 0; lane < _lines.Length; lane++)
        {
            var line = new StreamGeometry();
            double y = Y(_lines[lane][0].Fitness);
            using (var path = line.Open())
            {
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
            var brush = Brush(this, lane);
            context.DrawGeometry(null, new Pen(brush, 2.2, lineJoin: PenLineJoin.Round), line);
            var tip = new Point(Left + width, y);
            if (brush is ISolidColorBrush sb)
                context.DrawEllipse(new SolidColorBrush(sb.Color, 0.25), null, tip, 5.5, 5.5);
            context.DrawEllipse(brush, null, tip, 3, 3);
        }
        if (_pointer is { } pointer && pointer >= Left && pointer <= Left + width)
            DrawValues(context, ChartAxis.UnmapX(pointer, _generation, Left, width, _logX), X);
    }

    private void DrawValues(DrawingContext context, int generation, Func<double, double> x)
    {
        double at = x(generation);
        var textBrush = Ui.Resolve(this, Ui.TextPrimary);
        var mutedBrush = Ui.Resolve(this, Ui.TextMuted);
        context.DrawLine(new Pen(mutedBrush, 1), new Point(at, Top), new Point(at, Bounds.Height - Bottom));
        const double boxW = 132, boxH = 88;
        double left = at + 10 + boxW > Bounds.Width ? at - 10 - boxW : at + 10;
        context.DrawRectangle(Ui.Resolve(this, Ui.BgHud), new Pen(Ui.Resolve(this, Ui.BorderSubtle), 1),
            new Rect(left, 2, boxW, boxH), 7, 7);
        context.DrawText(Text($"gen {generation}", mutedBrush), new Point(left + 8, 6));
        for (int lane = 0; lane < _lines.Length; lane++)
        {
            double fitness = _lines[lane].FindLast(p => p.Generation <= generation).Fitness;
            context.DrawEllipse(Brush(this, lane), null, new Point(left + 13, 29 + 15 * lane), 3.8, 3.8);
            context.DrawText(Text(FormattableString.Invariant($"Lane {lane + 1}: {fitness:0.0000}"), textBrush), new Point(left + 22, 22 + 15 * lane));
        }
    }

    private static FormattedText Text(string text, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Ui.MonoFont), 10.5, brush);
}

/// <summary>Four engines solve the same problem from the same initial population, one generation at a time, with different settings.</summary>
public sealed class RacePage : RunPage
{
    private const int Lanes = 4;

    private static readonly (string Name, Selection Selection)[] Selections =
    [
        ("Tournament (2)", Selection.Tournament(2)),
        ("Tournament (2, no repl.)", Selection.Tournament(2, replacement: false)),
        ("Tournament (7)", Selection.Tournament(7)),
        ("Tournament (7, no repl.)", Selection.Tournament(7, replacement: false)),
        ("Roulette wheel", Selection.Proportional(Sampling.Independent)),
        ("Stochastic universal", Selection.Proportional()),
        ("Rank", Selection.Rank()),
        ("Truncation (30%)", Selection.Truncation(0.3f)),
        ("Truncation (2%)", Selection.Truncation(0.02)),
        ("Sigma scaled", Selection.SigmaScaled()),
    ];

    private static readonly (string Name, Func<float, IRate> Create)[] Rates =
    [
        ("Fixed rate", r => Rate.Fixed(r)),
        ("Decaying rate", r => Rate.Decay(Math.Min(1, 3 * r), r / 3, generations: 500)),
        ("Higher when stuck", r => Rate.Stagnation(r, Math.Min(1, 3 * r), after: 30)),
    ];

    private sealed class Lane
    {
        public readonly ComboBox Selection = new() { FontSize = 11.5, MinHeight = 26, Padding = new Thickness(8, 3), HorizontalAlignment = HorizontalAlignment.Stretch };
        public readonly ComboBox Rate = new() { FontSize = 11.5, MinHeight = 26, Padding = new Thickness(8, 3), HorizontalAlignment = HorizontalAlignment.Stretch };
        public readonly TextBlock Best = new() { VerticalAlignment = VerticalAlignment.Center, FontFamily = Ui.MonoFont, FontSize = 12.5 };
        public readonly Border BestPill = new() { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(8, 2) };
        public readonly Ellipse Dot = new() { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
        public readonly Border AccentBar = new() { Height = 3, CornerRadius = new CornerRadius(11, 11, 0, 0), Margin = new Thickness(-10, -10, -10, 8) };
        public readonly LandscapeView Landscape = new() { IsHitTestVisible = false, ShowLegend = false };
        public readonly TspView Tour = new() { IsHitTestVisible = false, IsVisible = false, ShowBadge = false };
        public Border? Card;
    }

    private readonly Lane[] _lanes = new Lane[Lanes];
    private readonly RaceChart _chart = new() { Height = 104 };
    private readonly ComboBox _problem;
    private readonly NumericUpDown _cities, _population, _rate;

    protected override string EngineBadge => "4-Way Race";

    private readonly NumericUpDown _crossover;
    private readonly Func<ulong?> _seed;

    public RacePage() : base(generationsPerSecond: 60)
    {
        _problem = new ComboBox { ItemsSource = new object[] { "Travelling salesman" }.Concat(Landscape.All).ToArray(), SelectedIndex = 0 };
        AddParameter("Problem", _problem);
        _cities = AddNumber("Cities", 10, 500, 60, 10);
        _population = AddEngineNumber("Population size", 10, 1000, 100, 10);
        _rate = AddEngineNumber("Mutation rate", 0, 1, 0.2, 0.01);
        _crossover = AddEngineNumber("Crossover rate", 0, 1, 0.9, 0.05);
        _seed = AddSeed();

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*"), RowDefinitions = new RowDefinitions("*,10,*") };
        int[] selections = [0, 1, 2, 7];
        for (int i = 0; i < Lanes; i++)
        {
            var lane = _lanes[i] = new Lane();
            lane.Selection.ItemsSource = Selections.Select(s => s.Name).ToArray();
            lane.Selection.SelectedIndex = selections[i];
            lane.Rate.ItemsSource = Rates.Select(r => r.Name).ToArray();
            lane.Rate.SelectedIndex = 0;
            lane.BestPill.Child = lane.Best;
            lane.BestPill[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgWell);

            // Row 1: Colored dot + Lane label on left, fitness pill on right
            DockPanel.SetDock(lane.BestPill, Dock.Right);
            var titleRow = new DockPanel
            {
                Children =
                {
                    lane.BestPill,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children = { lane.Dot, new TextBlock { Text = $"Lane {i + 1}", FontWeight = FontWeight.SemiBold, FontSize = 12.5 } },
                    },
                },
            };

            // Row 2: Two compact dropdowns sharing the card width cleanly
            var controlsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,6,*"), Margin = new Thickness(0, 6, 0, 8) };
            Grid.SetColumn(lane.Selection, 0);
            Grid.SetColumn(lane.Rate, 2);
            controlsRow.Children.Add(lane.Selection);
            controlsRow.Children.Add(lane.Rate);

            var top = new StackPanel { Children = { lane.AccentBar, titleRow, controlsRow } };
            DockPanel.SetDock(top, Dock.Top);

            var cardBody = new DockPanel { Children = { top, new Panel { Children = { lane.Landscape, lane.Tour } } } };
            var card = lane.Card = Ui.Card(cardBody, padding: new Thickness(10));
            Grid.SetColumn(card, i % 2 * 2);
            Grid.SetRow(card, i / 2 * 2);
            grid.Children.Add(card);
        }
        _problem.SelectionChanged += (_, _) => { Stop(); ShowProblem(); };
        _cities.ValueChanged += (_, _) => { if (_problem.SelectedItem is not Landscape) { Stop(); ShowProblem(); } };
        ActualThemeVariantChanged += (_, _) => ColorDots();
        ColorDots();
        ShowProblem();
        Build("Selection Race", grid,
            "Four engines start from the exact same initial population. Compare selection methods and mutation schedules — the lowest fitness line wins.",
            Group("Best fitness over the generations", _chart, headerRight: Ui.AxisToggles(x => _chart.LogX = x, y => _chart.LogY = y)));
    }

    private void ColorDots()
    {
        for (int i = 0; i < Lanes; i++)
        {
            var brush = RaceChart.Brush(this, i);
            _lanes[i].Dot.Fill = brush;
            _lanes[i].AccentBar.Background = brush;
        }
    }

    private void ShowProblem()
    {
        bool isLandscape = _problem.SelectedItem is Landscape;
        _cities.IsEnabled = !isLandscape;
        int cityCount = ReadInt(_cities);
        var random = new Random(3);
        var cities = Enumerable.Range(0, cityCount).Select(_ => new Point(0.03 + 0.94 * random.NextDouble(), 0.03 + 0.94 * random.NextDouble())).ToArray();
        foreach (var lane in _lanes)
        {
            lane.Best.Text = "–";
            lane.Best.FontWeight = FontWeight.Normal;
            lane.BestPill[!Border.BackgroundProperty] = Ui.Dynamic(Ui.BgWell);
            lane.BestPill[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderSubtle);
            lane.Best[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextSecondary);
            if (lane.Card != null) lane.Card[!Border.BorderBrushProperty] = Ui.Dynamic(Ui.BorderCard);
            if (_problem.SelectedItem is Landscape landscape) lane.Landscape.Landscape = landscape;
            lane.Landscape.IsVisible = isLandscape;
            lane.Tour.IsVisible = !isLandscape;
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
        ulong seed = _seed() ?? (ulong)Random.Shared.NextInt64(); // the same for all, so nobody starts with better luck
        float crossover = (float)Read(_crossover);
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
                MutationRate = settings[i].Rate, CrossoverRate = crossover, MaxDegreeOfParallelism = EngineThreads,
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
            var tour = ga.Best.Order.ToArray();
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
                    bool isLeader = best[i] == leader;
                    _lanes[i].Best.Text = best[i].ToString("0.0000", CultureInfo.InvariantCulture);
                    _lanes[i].Best.FontWeight = isLeader ? FontWeight.Bold : FontWeight.Normal;
                    _lanes[i].BestPill[!Border.BackgroundProperty] = Ui.Dynamic(isLeader ? Ui.SuccessSoft : Ui.BgWell);
                    _lanes[i].BestPill[!Border.BorderBrushProperty] = Ui.Dynamic(isLeader ? Ui.SuccessBorder : Ui.BorderSubtle);
                    _lanes[i].Best[!TextBlock.ForegroundProperty] = Ui.Dynamic(isLeader ? Ui.Success : Ui.TextPrimary);
                    if (_lanes[i].Card != null) _lanes[i].Card![!Border.BorderBrushProperty] = Ui.Dynamic(isLeader ? Ui.SuccessBorder : Ui.BorderCard);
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
