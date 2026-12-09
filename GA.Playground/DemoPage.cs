using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace GA.Playground;

/// <summary>Starting values of the engine parameters every page has.</summary>
public sealed record EngineDefaults(
    int Population, int Tournament, double MutationRate, double CrossoverRate = 0.9, int GenerationsPerSecond = 0);

/// <summary>
/// A page with one engine: pictures, statistics and engine parameters. About 30 times per second the thread of the engine
/// turns the population into a <typeparamref name="TFrame"/>, which the UI thread then draws.
/// </summary>
public abstract class DemoPage<TGenome, TFrame> : RunPage
    where TGenome : IGenome<TGenome>, allows ref struct
    where TFrame : class
{
    private readonly TextBlock _generation = Value(), _fitness = Value(), _time = Value(), _mean = Value();
    private readonly TextBlock _bestGeneration = Value(), _bestFitness = Value(highlight: true), _elapsed = Value(), _stagnant = Value();
    private readonly NumericUpDown _population, _tournament, _mutationRate, _crossoverRate;

    private readonly ProgressChart _progress = new() { Height = 74 };
    private readonly ConstraintChart _constraints = new() { Height = 74 };
    private Solution<TGenome>? _best; // of the last frame; a run that the user edits goes on from it

    private sealed record Stats(
        int Generation, double Fitness, double Mean, double Milliseconds, double BestFitness, double BestViolation, bool BestIsFeasible, int Stagnant, TimeSpan Elapsed);

    protected DemoPage(EngineDefaults defaults) : base(defaults.GenerationsPerSecond)
    {
        _population = AddEngineNumber("Population size", 4, 2000, defaults.Population, 10);
        _tournament = AddEngineNumber("Tournament size", 1, 20, defaults.Tournament, 1);
        _mutationRate = AddEngineNumber("Mutation rate", 0, 1, defaults.MutationRate, 0.01);
        _crossoverRate = AddEngineNumber("Crossover rate", 0, 1, defaults.CrossoverRate, 0.05);
    }

    /// <summary>Override to true on constrained problems to show the feasibility &amp; violation plot alongside fitness.</summary>
    protected virtual bool HasConstraints => false;

    /// <summary>Builds the problem from the current inputs (UI thread). It must not read controls afterwards.</summary>
    protected abstract IProblem<TGenome> CreateProblem();

    /// <summary>Copies what is drawn out of the engine (engine thread).</summary>
    protected abstract TFrame Capture(GeneticAlgorithm<TGenome> ga);

    /// <summary>Draws a frame (UI thread).</summary>
    protected abstract void Show(TFrame frame);

    protected virtual GaOptions Configure(GaOptions options) => options;

    /// <summary>Seeds a warm-restarted run from the previous best solution. Override when edits can change the genome shape.</summary>
    protected virtual void SeedWarm(GeneticAlgorithm<TGenome> ga, Solution<TGenome> previous, int count) =>
        ga.Inject(previous.Genome, count);

    /// <summary>Puts the page together; called once at the end of the constructor of each page.</summary>
    protected void Build(string title, Control pictures, string hint)
    {
        var kpis = BuildKpiStrip(
            ("Generation", _generation),
            ("Best fitness", _bestFitness),
            ("Current best", _fitness),
            ("Mean fitness", _mean),
            ("Best at gen", _bestGeneration),
            ("Stagnant", _stagnant),
            ("Time / gen", _time),
            ("Elapsed", _elapsed));

        var axisToggles = Ui.AxisToggles(
            logX => { _progress.LogX = logX; _constraints.LogX = logX; },
            logY => _progress.LogY = logY);

        Control charts;
        if (HasConstraints)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*") };
            var fitCard = Group("Best fitness", _progress, headerRight: axisToggles);
            var legend = BuildConstraintLegend();
            var conCard = Group("Constraints", _constraints, headerRight: legend);
            Grid.SetColumn(conCard, 2);
            grid.Children.Add(fitCard);
            grid.Children.Add(conCard);
            charts = grid;
        }
        else
        {
            charts = Group("Best fitness over the generations", _progress, headerRight: axisToggles);
        }

        Build(title, pictures, hint, kpis, charts);
    }

    private static StackPanel BuildConstraintLegend()
    {
        static StackPanel Item(string label, string colorKey)
        {
            var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
            dot[!Shape.FillProperty] = Ui.Dynamic(colorKey);
            var tb = new TextBlock { Text = label, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
            tb[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { dot, tb } };
        }
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Item("Feasible %", Ui.Success), Item("Best viol", Ui.Warning) },
        };
    }

    protected sealed override Action<RunContext> Prepare(bool warm)
    {
        var problem = CreateProblem();
        int population = ReadInt(_population);
        var options = Configure(problem.CreateOptions() with
        {
            PopulationSize = population,
            EliteCount = Math.Max(1, population / 50),
            Selection = Selection.Tournament(ReadInt(_tournament)),
            MutationRate = Rate.Fixed((float)Read(_mutationRate)),
            CrossoverRate = (float)Read(_crossoverRate),
            MaxDegreeOfParallelism = EngineThreads,
        });
        _progress.Clear();
        _constraints.Clear();
        if (!warm) _best = null;
        var start = _best;
        return run => Work(run, problem, options, start);
    }

    private void Work(RunContext run, IProblem<TGenome> problem, GaOptions options, Solution<TGenome>? start)
    {
        var ga = new GeneticAlgorithm<TGenome>(problem, options);
        if (start is not null) SeedWarm(ga, start, Math.Clamp(ga.PopulationSize / 20, 1, 10));
        var improvements = new List<Improvement>(); // since the last frame
        var violations = new List<Improvement>();
        double lastViolation = double.PositiveInfinity;
        var elapsed = ga.Elapsed;
        double milliseconds = 0;

        // An infeasible best says nothing about the fitness that is possible, while its violation tracks progress toward feasibility.
        void Note(GeneticAlgorithm<TGenome> g)
        {
            if (g.BestIsFeasible) improvements.Add(new(g.Generation, g.BestFitness));
            if (problem.HasConstraints && g.BestViolation < lastViolation)
            {
                lastViolation = g.BestViolation;
                violations.Add(new(g.Generation, g.BestViolation));
            }
        }
        void Publish() => this.Publish(run, ga, problem.HasConstraints, improvements, violations, milliseconds);

        Note(ga);
        ga.BestImproved += Note;
        ga.GenerationCompleted += g =>
        {
            milliseconds = (g.Elapsed - elapsed).TotalMilliseconds;
            elapsed = g.Elapsed;
            run.AfterGeneration(Publish);
        };
        Publish();
        run.WaitWhilePaused(); // an edit during a pause
        ga.Run(int.MaxValue, run.Token);
    }

    private void Publish(
        RunContext run, GeneticAlgorithm<TGenome> ga, bool constrained,
        List<Improvement> newImprovements, List<Improvement> newViolations, double milliseconds)
    {
        double sum = 0;
        for (int i = 0; i < ga.PopulationSize; i++) sum += ga.GetFitness(i);
        float feasibleFraction = 1f;
        if (constrained)
        {
            int ok = 0;
            foreach (double v in ga.Violations)
                if (v == 0) ok++;
            feasibleFraction = (float)ok / ga.PopulationSize;
        }

        var stats = new Stats(ga.Generation, ga.GetFitness(ga.BestIndex), sum / ga.PopulationSize, milliseconds,
            ga.BestFitness, ga.BestViolation, ga.BestIsFeasible, ga.StagnantGenerations, ga.Elapsed);
        var frame = Capture(ga);
        var best = ga.SnapshotBest();
        Improvement[] improvements = [.. newImprovements];
        Improvement[] violations = [.. newViolations];
        newImprovements.Clear();
        newViolations.Clear();
        var sample = new FeasibilitySample(stats.Generation, feasibleFraction);
        run.Post(() =>
        {
            _best = best;
            Show(frame);
            Show(stats);
            _progress.Add(improvements, stats.Generation);
            if (constrained) _constraints.Add(violations, sample, stats.Generation);
        });
    }

    private void Show(Stats s)
    {
        _generation.Text = s.Generation.ToString("N0", CultureInfo.InvariantCulture);
        _fitness.Text = Format(s.Fitness);
        if (s.Milliseconds > 0) _time.Text = s.Milliseconds.ToString("0.00", CultureInfo.InvariantCulture) + " ms";
        _mean.Text = Format(s.Mean);
        _bestGeneration.Text = (s.Generation - s.Stagnant).ToString("N0", CultureInfo.InvariantCulture);
        _bestFitness.Text = s.BestIsFeasible
            ? Format(s.BestFitness)
            : FormattableString.Invariant($"viol {(s.BestViolation >= 100 ? s.BestViolation.ToString("0.0", CultureInfo.InvariantCulture) : s.BestViolation.ToString("0.000", CultureInfo.InvariantCulture))}");
        _bestFitness[!TextBlock.ForegroundProperty] = Ui.Dynamic(s.BestIsFeasible ? Ui.Accent : Ui.Warning);
        _elapsed.Text = s.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        _stagnant.Text = s.Stagnant.ToString("N0", CultureInfo.InvariantCulture);
    }

    private static string Format(double value) => value.ToString("0.0000", CultureInfo.InvariantCulture);

    private static TextBlock Value(bool highlight = false)
    {
        var tb = new TextBlock
        {
            Text = "–",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            FontFamily = Ui.MonoFont,
        };
        if (highlight) tb[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.Accent);
        return tb;
    }

    private static Border BuildKpiStrip(params (string Label, TextBlock Value)[] items)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*,12,*,12,*"),
            RowDefinitions = new RowDefinitions("Auto,8,Auto"),
        };
        for (int i = 0; i < items.Length; i++)
        {
            var label = new TextBlock
            {
                Text = items[i].Label.ToUpperInvariant(),
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                LetterSpacing = 0.5,
            };
            label[!TextBlock.ForegroundProperty] = Ui.Dynamic(Ui.TextMuted);
            var cell = new StackPanel { Spacing = 2, Children = { label, items[i].Value } };
            Grid.SetRow(cell, i / 4 * 2);
            Grid.SetColumn(cell, i % 4 * 2);
            grid.Children.Add(cell);
        }
        return Ui.Card(grid, padding: new Thickness(14, 10));
    }
}
