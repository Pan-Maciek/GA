using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace GA.Playground;

/// <summary>Starting values of the engine parameters every page has.</summary>
public sealed record EngineDefaults(
    int Population, int Tournament, double MutationRate, double CrossoverRate = 0.9, int GenerationsPerSecond = 0);

/// <summary>
/// One demo: pictures, run buttons, statistics and engine parameters. The engine runs on its own thread; about 30 times
/// per second that thread turns the population into a <typeparamref name="TFrame"/>, which the UI thread then draws.
/// </summary>
public abstract class DemoPage<TGenome, TFrame> : Decorator
    where TGenome : IGenome<TGenome>, allows ref struct
    where TFrame : class
{
    private static readonly (string Name, int PerSecond)[] Speeds = [("1 / s", 1), ("10 / s", 10), ("60 / s", 60), ("Max", 0)];

    private readonly Button _start = new() { Content = "Start" }, _stop = new() { Content = "Stop" }, _pause = new() { Content = "Pause" };
    private readonly StackPanel _buttons = new() { Spacing = 8, Width = 130, Margin = new Thickness(12, 24, 0, 0) };
    private readonly WrapPanel _parameters = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _generation = Value(), _fitness = Value(), _time = Value(), _mean = Value();
    private readonly TextBlock _bestGeneration = Value(), _bestFitness = Value(), _elapsed = Value(), _stagnant = Value();
    private readonly NumericUpDown _population, _tournament, _mutationRate, _crossoverRate;

    private readonly ProgressChart _progress = new() { Height = 56 };

    private Run? _run;
    private volatile int _generationsPerSecond;

    /// <summary>State of one engine run, shared between the UI thread and the thread of the engine.</summary>
    private sealed class Run
    {
        public readonly CancellationTokenSource Cancel = new();
        public readonly ManualResetEventSlim Resume = new(true);
        public readonly List<Improvement> Improvements = []; // since the last frame; only used by the thread of the engine
        public int FramePending; // 1 while the UI thread has not drawn the last frame yet
    }

    private sealed record Stats(
        int Generation, double Fitness, double Mean, double Milliseconds, double BestFitness, int Stagnant, TimeSpan Elapsed);

    protected DemoPage(EngineDefaults defaults)
    {
        _population = AddNumber("Population size", 4, 2000, defaults.Population, 10);
        _tournament = AddNumber("Tournament size", 1, 20, defaults.Tournament, 1);
        _mutationRate = AddNumber("Mutation rate", 0, 1, defaults.MutationRate, 0.01);
        _crossoverRate = AddNumber("Crossover rate", 0, 1, defaults.CrossoverRate, 0.05);

        var speed = new ComboBox
        {
            ItemsSource = Speeds.Select(s => s.Name).ToArray(),
            SelectedIndex = Array.FindIndex(Speeds, s => s.PerSecond == defaults.GenerationsPerSecond),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _generationsPerSecond = defaults.GenerationsPerSecond;
        speed.SelectionChanged += (_, _) => _generationsPerSecond = Speeds[Math.Max(0, speed.SelectedIndex)].PerSecond;

        _start.Click += (_, _) => Start(warm: false);
        _stop.Click += (_, _) => Stop();
        _pause.Click += (_, _) => SetPaused(_run is { Resume.IsSet: true });
        foreach (var button in new[] { _start, _stop, _pause }) AddToSidebar(button);
        AddToSidebar(new TextBlock { Text = "Generations", Margin = new Thickness(0, 12, 0, 0) });
        AddToSidebar(speed);
        UpdateButtons();
    }

    /// <summary>Whether an engine exists, running or paused.</summary>
    protected bool IsActive => _run != null;

    /// <summary>Builds the problem from the current inputs (UI thread). It must not read controls afterwards.</summary>
    /// <param name="warm">The user edited the problem during a run: start from the last best solution.</param>
    protected abstract IProblem<TGenome> CreateProblem(bool warm);

    /// <summary>Copies what is drawn out of the engine (engine thread).</summary>
    protected abstract TFrame Capture(GeneticAlgorithm<TGenome> ga);

    /// <summary>Draws a frame (UI thread).</summary>
    protected abstract void Show(TFrame frame);

    protected virtual GaOptions Configure(GaOptions options) => options;

    /// <summary>Puts the page together; called once at the end of the constructor of each page.</summary>
    protected void Build(Control pictures, string hint)
    {
        _status.Text = hint;
        var top = new DockPanel();
        DockPanel.SetDock(_buttons, Dock.Right);
        top.Children.Add(_buttons);
        top.Children.Add(pictures);

        var stats = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        var current = Group("Current", StatGrid(("Generation", _generation), ("Best fitness", _fitness), ("Time / generation", _time), ("Mean fitness", _mean)));
        var best = Group("Best", StatGrid(("Generation", _bestGeneration), ("Best fitness", _bestFitness), ("Elapsed", _elapsed), ("Stagnant for", _stagnant)));
        Grid.SetColumn(best, 2);
        stats.Children.Add(current);
        stats.Children.Add(best);

        var bottom = new StackPanel { Children = { _status, stats, Group("Best fitness over the generations", _progress), Group("Engine parameters", _parameters) } };
        DockPanel.SetDock(bottom, Dock.Bottom);
        Child = new DockPanel { Margin = new Thickness(4), Children = { bottom, top } };
    }

    /// <summary>A titled box like the ones in the classic Swing demo.</summary>
    protected static Control Group(string title, Control content)
    {
        var header = new TextBlock { Text = title, FontWeight = FontWeight.Bold, Margin = new Thickness(2, 8, 0, 4) };
        DockPanel.SetDock(header, Dock.Top);
        var box = new Border
        {
            BorderBrush = new SolidColorBrush(Colors.Gray, 0.5), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Child = content,
        };
        return new DockPanel { Children = { header, box } };
    }

    protected void AddToSidebar(Control control)
    {
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (control is Button button) button.HorizontalContentAlignment = HorizontalAlignment.Center;
        _buttons.Children.Add(control);
    }

    protected Button AddButton(string text, Action click)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => click();
        AddToSidebar(button);
        return button;
    }

    protected NumericUpDown AddNumber(string label, double min, double max, double value, double step)
    {
        var box = new NumericUpDown
        {
            Minimum = (decimal)min, Maximum = (decimal)max, Value = (decimal)value, Increment = (decimal)step,
            FormatString = step < 1 ? "0.####" : "0", NumberFormat = CultureInfo.InvariantCulture.NumberFormat, Width = 130,
        };
        AddParameter(label, box);
        return box;
    }

    protected void AddParameter(string label, Control control) => _parameters.Children.Add(new StackPanel
    {
        Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 18, 3),
        Children = { new TextBlock { Text = label, Width = 130, VerticalAlignment = VerticalAlignment.Center }, control },
    });

    /// <summary>The number in the box; an emptied box counts as its minimum.</summary>
    protected static double Read(NumericUpDown box) => (double)(box.Value ?? box.Minimum);

    protected static int ReadInt(NumericUpDown box) => (int)Read(box);

    protected void SetStatus(string text) => _status.Text = text;

    public void Start(bool warm)
    {
        bool paused = warm && _run is { Resume.IsSet: false };
        Stop();
        var problem = CreateProblem(warm);
        int population = ReadInt(_population);
        var options = Configure(problem.CreateOptions() with
        {
            PopulationSize = population,
            EliteCount = Math.Max(1, population / 50),
            Selection = Selection.Tournament(ReadInt(_tournament)),
            MutationRate = Rate.Fixed((float)Read(_mutationRate)),
            CrossoverRate = (float)Read(_crossoverRate),
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2), // leave room for the UI
        });
        var run = _run = new Run();
        if (paused) run.Resume.Reset();
        new Thread(() => Work(run, problem, options)) { IsBackground = true, Name = GetType().Name }.Start();
        _progress.Clear();
        UpdateButtons();
    }

    public void Stop()
    {
        _run?.Cancel.Cancel();
        _run = null;
        UpdateButtons();
    }

    /// <summary>The problem was edited: continue a run from its best solution.</summary>
    protected void RestartIfActive()
    {
        if (IsActive) Start(warm: true);
    }

    private void SetPaused(bool paused)
    {
        if (_run == null) return;
        if (paused) _run.Resume.Reset(); else _run.Resume.Set();
        UpdateButtons();
    }

    // A hidden tab shouldn't use the CPU.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SetPaused(true);
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateButtons()
    {
        _start.IsEnabled = !IsActive;
        _stop.IsEnabled = _pause.IsEnabled = IsActive;
        _pause.Content = _run is { Resume.IsSet: false } ? "Resume" : "Pause";
        _parameters.IsEnabled = !IsActive;
    }

    private void Work(Run run, IProblem<TGenome> problem, GaOptions options)
    {
        var token = run.Cancel.Token;
        try
        {
            var ga = new GeneticAlgorithm<TGenome>(problem, options);
            run.Improvements.Add(new(0, ga.BestFitness));
            Publish(run, ga, 0);

            long lastFrame = Stopwatch.GetTimestamp(), generationStart = lastFrame;
            var elapsed = ga.Elapsed;
            ga.BestImproved += g => run.Improvements.Add(new(g.Generation, g.BestFitness));
            ga.GenerationCompleted += g =>
            {
                double milliseconds = (g.Elapsed - elapsed).TotalMilliseconds;
                elapsed = g.Elapsed;
                if (Stopwatch.GetElapsedTime(lastFrame).TotalMilliseconds >= 33 && Volatile.Read(ref run.FramePending) == 0)
                {
                    lastFrame = Stopwatch.GetTimestamp();
                    Publish(run, g, milliseconds);
                }
                int perSecond = _generationsPerSecond;
                if (perSecond > 0)
                {
                    double wait = 1000.0 / perSecond - Stopwatch.GetElapsedTime(generationStart).TotalMilliseconds;
                    if (wait >= 1) token.WaitHandle.WaitOne((int)wait);
                }
                if (!run.Resume.IsSet)
                {
                    Publish(run, g, milliseconds); // show exactly where the run stands
                    run.Resume.Wait(token);
                }
                generationStart = Stopwatch.GetTimestamp();
            };
            if (!run.Resume.IsSet) run.Resume.Wait(token); // an edit during a pause
            ga.Run(int.MaxValue, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_run != run) return;
                Stop();
                SetStatus($"The run failed: {e.Message}");
            });
        }
    }

    private void Publish(Run run, GeneticAlgorithm<TGenome> ga, double milliseconds)
    {
        double sum = 0;
        for (int i = 0; i < ga.PopulationSize; i++) sum += ga.GetFitness(i);
        var stats = new Stats(ga.Generation, ga.GetFitness(ga.BestIndex), sum / ga.PopulationSize, milliseconds,
            ga.BestFitness, ga.StagnantGenerations, ga.Elapsed);
        var frame = Capture(ga);
        Improvement[] improvements = [.. run.Improvements];
        run.Improvements.Clear();
        Volatile.Write(ref run.FramePending, 1);
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref run.FramePending, 0);
            if (_run != run) return; // stopped or replaced in the meantime
            Show(frame);
            Show(stats);
            _progress.Add(improvements, stats.Generation);
        });
    }

    private void Show(Stats s)
    {
        _generation.Text = s.Generation.ToString();
        _fitness.Text = Format(s.Fitness);
        if (s.Milliseconds > 0) _time.Text = s.Milliseconds.ToString("0.00", CultureInfo.InvariantCulture) + " ms";
        _mean.Text = Format(s.Mean);
        _bestGeneration.Text = (s.Generation - s.Stagnant).ToString();
        _bestFitness.Text = Format(s.BestFitness);
        _elapsed.Text = s.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        _stagnant.Text = s.Stagnant.ToString();
    }

    private static string Format(double value) => value.ToString("0.0000", CultureInfo.InvariantCulture);

    private static TextBlock Value() => new() { Text = "–" };

    private static Grid StatGrid(params (string Label, TextBlock Value)[] items)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*,110,*"), RowDefinitions = new RowDefinitions("24,24") };
        for (int i = 0; i < items.Length; i++)
        {
            var label = new TextBlock { Text = items[i].Label + ":" };
            foreach (var (control, column) in new[] { (label, i % 2 * 2), (items[i].Value, i % 2 * 2 + 1) })
            {
                Grid.SetRow(control, i / 2);
                Grid.SetColumn(control, column);
                grid.Children.Add(control);
            }
        }
        return grid;
    }
}

/// <summary>Draws in a square of 1 x 1 units, as large as fits, and reports the pointer in those units.</summary>
public abstract class UnitCanvas : Control
{
    protected Rect Square
    {
        get
        {
            double size = Math.Min(Bounds.Width, Bounds.Height);
            return new Rect((Bounds.Width - size) / 2, (Bounds.Height - size) / 2, size, size);
        }
    }

    protected Point ToScreen(double x, double y) => new(Square.X + x * Square.Width, Square.Y + y * Square.Height);

    protected Point ToUnit(Point p) => new(
        Math.Clamp((p.X - Square.X) / Math.Max(1, Square.Width), 0, 1),
        Math.Clamp((p.Y - Square.Y) / Math.Max(1, Square.Height), 0, 1));
}
