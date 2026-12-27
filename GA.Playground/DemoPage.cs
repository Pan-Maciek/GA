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
    private Solution<TGenome>[] _best = []; // of every island in the last frame; a run that the user edits goes on from them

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

    /// <summary>Like the other one, for a run on islands (engine thread). The leader is the index of the island with the best.</summary>
    protected virtual TFrame Capture(IReadOnlyList<GeneticAlgorithm<TGenome>> islands, int leader) => Capture(islands[leader]);

    /// <summary>After a frame and its statistics were shown (UI thread). It may restart the run.</summary>
    protected virtual void OnProgress(int generation, double bestFitness) { }

    /// <summary>Draws a frame (UI thread).</summary>
    protected abstract void Show(TFrame frame);

    protected virtual GaOptions Configure(GaOptions options) => options;

    /// <summary>Override to divide the population among islands (UI thread); null is one population.</summary>
    protected virtual IslandOptions? CreateIslands() => null;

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
        if (!warm) _best = [];
        var start = _best;
        var islands = CreateIslands();
        return run => Work(run, problem, options, islands, start, limit > 0 ? limit : int.MaxValue);
    }

    /// <summary>Every island gets its share of the population and of the elite.</summary>
    private static IslandModel<TGenome> CreateIslandModel(IProblem<TGenome> problem, GaOptions options, IslandOptions islands)
    {
        const int smallest = 4; // individuals
        int count = Math.Clamp(options.PopulationSize / smallest, 1, islands.Count);
        int population = options.PopulationSize / count;
        return new IslandModel<TGenome>(
            problem,
            islands with { Count = count, Seed = options.Seed, Parallel = options.Parallel, MaxDegreeOfParallelism = options.MaxDegreeOfParallelism },
            (_, island) => options with
            {
                Seed = island.Seed, Parallel = island.Parallel, PopulationSize = population,
                EliteCount = options.EliteCount == 0 ? 0 : Math.Clamp(options.EliteCount / count, 1, population - 1),
            });
    }

    /// <summary>The island with the best individual so far.</summary>
    private static int FindLeader(IReadOnlyList<GeneticAlgorithm<TGenome>> islands, Goal goal)
    {
        int leader = 0;
        for (int i = 1; i < islands.Count; i++)
        {
            GeneticAlgorithm<TGenome> a = islands[i], b = islands[leader];
            bool better = goal == Goal.Minimize ? a.BestFitness < b.BestFitness : a.BestFitness > b.BestFitness;
            if (a.BestViolation < b.BestViolation || (a.BestViolation == b.BestViolation && better)) leader = i;
        }
        return leader;
    }

    private void Work(RunContext run, IProblem<TGenome> problem, GaOptions options, IslandOptions? islandOptions, Solution<TGenome>[] start, int generations)
    {
        var model = islandOptions is null ? null : CreateIslandModel(problem, options, islandOptions);
        var single = model is null ? new GeneticAlgorithm<TGenome>(problem, options) : null;
        IEvolutionEngine engine = model is null ? single! : model;
        IReadOnlyList<GeneticAlgorithm<TGenome>> islands = model is null ? [single!] : model.Islands;
        for (int i = 0; i < islands.Count && start.Length > 0; i++)
            SeedWarm(islands[i], start[i % start.Length], Math.Clamp(islands[i].PopulationSize / 20, 1, 10)); // each its own, to stay different
        var improvements = new List<Improvement>(); // since the last frame
        var violations = new List<Improvement>();
        double lastViolation = double.PositiveInfinity;
        var elapsed = engine.Elapsed;
        double milliseconds = 0;

        // An infeasible best says nothing about the fitness that is possible, while its violation tracks progress toward feasibility.
        void Note()
        {
            var best = islands[FindLeader(islands, problem.Goal)];
            if (best.BestIsFeasible) improvements.Add(new(engine.Generation, best.BestFitness));
            if (problem.HasConstraints && best.BestViolation < lastViolation)
            {
                lastViolation = best.BestViolation;
                violations.Add(new(engine.Generation, best.BestViolation));
            }
        }
        void Publish() => this.Publish(run, engine, islands, FindLeader(islands, problem.Goal), problem.HasConstraints, improvements, violations, milliseconds);

        void Next()
        {
            milliseconds = (engine.Elapsed - elapsed).TotalMilliseconds;
            elapsed = engine.Elapsed;
            run.AfterGeneration(Publish);
        }

        Note();
        if (model is not null)
        {
            model.BestImproved += _ => Note();
            model.GenerationCompleted += _ => Next();
        }
        else
        {
            single!.BestImproved += _ => Note();
            single.GenerationCompleted += _ => Next();
        }
        Publish();
        run.WaitWhilePaused(); // an edit during a pause
        engine.Run(generations, run.Token);
        Publish(); // where it ended
    }

    private void Publish(
        RunContext run, IEvolutionEngine engine, IReadOnlyList<GeneticAlgorithm<TGenome>> islands, int leader, bool constrained,
        List<Improvement> newImprovements, List<Improvement> newViolations, double milliseconds)
    {
        double sum = 0;
        int population = 0, feasible = 0;
        foreach (var island in islands)
        {
            population += island.PopulationSize;
            for (int i = 0; i < island.PopulationSize; i++) sum += island.GetFitness(i);
            if (!constrained) continue;
            foreach (double v in island.Violations)
                if (v == 0) feasible++;
        }

        var ga = islands[leader];
        var stats = new Stats(engine.Generation, ga.GetFitness(ga.BestIndex), sum / population, milliseconds,
            ga.BestFitness, ga.BestViolation, ga.BestIsFeasible, engine.StagnantGenerations, engine.Elapsed);
        var frame = Capture(islands, leader);
        double[] spread = [];
        if (_wantsSpread)
        {
            spread = new double[population];
            int at = 0;
            foreach (var island in islands)
                for (int i = 0; i < island.PopulationSize; i++) spread[at++] = island.GetFitness(i);
        }
        var best = new Solution<TGenome>[islands.Count];
        for (int i = 0; i < best.Length; i++) best[i] = islands[i].SnapshotBest();
        Improvement[] improvements = [.. newImprovements];
        Improvement[] violations = [.. newViolations];
        newImprovements.Clear();
        newViolations.Clear();
        var sample = new FeasibilitySample(stats.Generation, constrained ? (float)feasible / population : 1);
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
            if (stats.BestIsFeasible && !run.IsPaused) OnProgress(stats.Generation, stats.BestFitness);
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
