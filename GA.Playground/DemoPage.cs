using System.Globalization;
using Avalonia.Controls;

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
    private readonly TextBlock _generation = Ui.KpiValue(), _fitness = Ui.KpiValue(), _time = Ui.KpiValue(), _mean = Ui.KpiValue();
    private readonly TextBlock _bestGeneration = Ui.KpiValue(), _bestFitness = Ui.KpiValue(highlight: true), _elapsed = Ui.KpiValue(), _stagnant = Ui.KpiValue();
    private readonly NumericUpDown _population, _tournament, _mutationRate, _crossoverRate;

    private readonly ProgressChart _progress = new() { Height = 80 };
    private readonly ConstraintChart _constraints = new() { Height = 80 };
    private Solution<TGenome>? _best; // of the last frame; a run that the user edits goes on from it

    private static readonly string[] SelectionNames = ["Tournament", "Rank", "Truncation", "Fitness proportional", "Sigma scaled"];
    private readonly ComboBox _selection = new() { ItemsSource = SelectionNames, SelectedIndex = 0 };
    private readonly NumericUpDown _eliteShare, _seed, _limit;
    private readonly CheckBox _mutateDuplicates = new() { Content = "Mutate duplicates" };
    private readonly CheckBox _parallel = new() { Content = "Use all cores", IsChecked = true };

    private readonly FitnessSpreadChart _spread = new() { Height = 80 };
    private Border? _spreadCard;
    private volatile bool _wantsSpread;

    private const int HistoryLimit = 120;
    private readonly List<(int Generation, double Fitness, TFrame Frame)> _past = []; // one per improvement of the best
    private TFrame? _latest;

    private sealed record Stats(
        int Generation, double Fitness, double Mean, double Milliseconds, double BestFitness, double BestViolation, bool BestIsFeasible, int Stagnant, TimeSpan Elapsed);

    protected DemoPage(EngineDefaults defaults) : base(defaults.GenerationsPerSecond)
    {
        _population = AddEngineNumber("Population size", 4, 2000, defaults.Population, 10);
        _tournament = AddEngineNumber("Tournament size", 1, 20, defaults.Tournament, 1);
        _mutationRate = AddEngineNumber("Mutation rate", 0, 1, defaults.MutationRate, 0.01);
        _crossoverRate = AddEngineNumber("Crossover rate", 0, 1, defaults.CrossoverRate, 0.05);

        AddAdvanced("Selection method", _selection);
        _eliteShare = AddAdvancedNumber("Elites kept (%)", 0, 50, 2, 1);
        _seed = AddAdvancedNumber("Seed (0=any)", 0, 1_000_000, 0, 1);
        _limit = AddAdvancedNumber("Stop after (0=no)", 0, 10_000_000, 0, 100);
        AddAdvanced(_mutateDuplicates);
        AddAdvanced(_parallel);
    }

    /// <summary>Override to false when a frame cannot be shown again later, e.g. because its pictures are animated.</summary>
    protected virtual bool HasHistory => true;

    /// <summary>Override to true on constrained problems to show the feasibility &amp; violation plot alongside fitness.</summary>
    protected virtual bool HasConstraints => false;

    /// <summary>What the fitness measures, in lower case, e.g. "tour length".</summary>
    protected virtual string FitnessName => "fitness";

    /// <summary>A fitness value with its unit.</summary>
    protected virtual string FormatFitness(double value) => value.ToString("0.0000", CultureInfo.InvariantCulture);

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
        var kpis = Ui.KpiStrip(
            ("Generation", _generation),
            ($"Best {FitnessName}", _bestFitness),
            ("Current best", _fitness),
            ($"Mean {FitnessName}", _mean),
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
            var fitCard = Group($"Best {FitnessName}", _progress, headerRight: axisToggles);
            var legend = Ui.ChartLegend(("Feasible %", Ui.Success), ("Best viol", Ui.Warning));
            var conCard = Group("Constraints", _constraints, headerRight: legend);
            Grid.SetColumn(conCard, 2);
            grid.Children.Add(fitCard);
            grid.Children.Add(conCard);
            charts = grid;
        }
        else
        {
            charts = Group($"Best {FitnessName} over the generations", _progress, headerRight: axisToggles);
        }

        _spreadCard = Group($"Population: how many have which {FitnessName} (left is lower)", _spread);
        _spreadCard.IsVisible = false;

        Build(title, pictures, hint, kpis, charts, _spreadCard);
    }

    protected override void OnPlotsExpanded(bool expanded)
    {
        _wantsSpread = expanded;
        if (_spreadCard != null) _spreadCard.IsVisible = expanded;
    }

    /// <summary>Forgets the remembered moments, e.g. when they show another problem than the pictures do.</summary>
    protected void ClearHistory()
    {
        _past.Clear();
        _latest = null;
        SetHistory(0);
    }

    protected override string ShowHistory(int index, bool redraw)
    {
        if (index < 0 || index >= _past.Count) return "";
        var (generation, fitness, frame) = _past[index];
        if (redraw) Show(IsViewingPast || _latest is null ? frame : _latest);
        return FormattableString.Invariant($"gen {generation:N0} · {FormatFitness(fitness)}");
    }

    private void Remember(int generation, double fitness, TFrame frame)
    {
        _latest = frame;
        if (!HasHistory || (_past.Count > 0 && _past[^1].Fitness == fitness)) return;
        _past.Add((generation, fitness, frame));
        bool thinned = _past.Count > HistoryLimit;
        if (thinned)
            for (int i = _past.Count - 2; i > 0; i -= 2) _past.RemoveAt(i); // the first and the last stay
        SetHistory(_past.Count, thinned);
    }

    protected sealed override Action<RunContext> Prepare(bool warm)
    {
        var problem = CreateProblem();
        int population = ReadInt(_population);
        double elites = Read(_eliteShare);
        int seed = ReadInt(_seed), limit = ReadInt(_limit);
        var defaults = problem.CreateOptions();
        var options = Configure(defaults with
        {
            PopulationSize = population,
            EliteCount = elites == 0 ? 0 : Math.Clamp((int)(population * elites / 100), 1, population - 1),
            Selection = _selection.SelectedIndex switch
            {
                1 => Selection.Rank(),
                2 => Selection.Truncation(),
                3 => Selection.Proportional(),
                4 => Selection.SigmaScaled(),
                _ => Selection.Tournament(ReadInt(_tournament)),
            },
            MutationRate = Rate.Fixed((float)Read(_mutationRate)),
            CrossoverRate = (float)Read(_crossoverRate),
            MutateDuplicates = defaults.MutateDuplicates || _mutateDuplicates.IsChecked == true,
            Seed = seed == 0 ? defaults.Seed : (ulong)seed,
            Parallel = _parallel.IsChecked == true,
            MaxDegreeOfParallelism = EngineThreads,
        });
        _progress.Clear();
        _constraints.Clear();
        _spread.Values = [];
        ClearHistory();
        if (!warm) _best = null;
        var start = _best;
        return run => Work(run, problem, options, start, limit > 0 ? limit : int.MaxValue);
    }

    private void Work(RunContext run, IProblem<TGenome> problem, GaOptions options, Solution<TGenome>? start, int generations)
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
        ga.Run(generations, run.Token);
        Publish(); // where it ended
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
        double[] spread = [];
        if (_wantsSpread)
        {
            spread = new double[ga.PopulationSize];
            for (int i = 0; i < spread.Length; i++) spread[i] = ga.GetFitness(i);
        }
        var best = ga.SnapshotBest();
        Improvement[] improvements = [.. newImprovements];
        Improvement[] violations = [.. newViolations];
        newImprovements.Clear();
        newViolations.Clear();
        var sample = new FeasibilitySample(stats.Generation, feasibleFraction);
        run.Post(() =>
        {
            _best = best;
            if (stats.BestIsFeasible || _past.Count == 0) Remember(stats.Generation, stats.BestFitness, frame);
            _latest = frame;
            if (!IsViewingPast) Show(frame);
            if (spread.Length > 0) _spread.Values = spread;
            Show(stats);
            _progress.Add(improvements, stats.Generation);
            if (constrained) _constraints.Add(violations, sample, stats.Generation);
        });
    }

    private void Show(Stats s)
    {
        _generation.Text = s.Generation.ToString("N0", CultureInfo.InvariantCulture);
        _fitness.Text = FormatFitness(s.Fitness);
        if (s.Milliseconds > 0) _time.Text = s.Milliseconds.ToString("0.00", CultureInfo.InvariantCulture) + " ms";
        _mean.Text = FormatFitness(s.Mean);
        _bestGeneration.Text = (s.Generation - s.Stagnant).ToString("N0", CultureInfo.InvariantCulture);
        _bestFitness.Text = s.BestIsFeasible
            ? FormatFitness(s.BestFitness)
            : FormattableString.Invariant($"viol {(s.BestViolation >= 100 ? s.BestViolation.ToString("0.0", CultureInfo.InvariantCulture) : s.BestViolation.ToString("0.000", CultureInfo.InvariantCulture))}");
        _bestFitness[!TextBlock.ForegroundProperty] = Ui.Dynamic(s.BestIsFeasible ? Ui.AccentBright : Ui.Warning);
        _elapsed.Text = s.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        _stagnant.Text = s.Stagnant.ToString("N0", CultureInfo.InvariantCulture);
    }
}
