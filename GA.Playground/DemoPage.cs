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
    private readonly TextBlock _generation = Value(), _fitness = Value(), _time = Value(), _mean = Value();
    private readonly TextBlock _bestGeneration = Value(), _bestFitness = Value(), _elapsed = Value(), _stagnant = Value();
    private readonly NumericUpDown _population, _tournament, _mutationRate, _crossoverRate;

    private readonly ProgressChart _progress = new() { Height = 56 };
    private Solution<TGenome>? _best; // of the last frame; a run that the user edits goes on from it

    private sealed record Stats(
        int Generation, double Fitness, double Mean, double Milliseconds, double BestFitness, bool BestIsFeasible, int Stagnant, TimeSpan Elapsed);

    protected DemoPage(EngineDefaults defaults) : base(defaults.GenerationsPerSecond)
    {
        _population = AddNumber("Population size", 4, 2000, defaults.Population, 10);
        _tournament = AddNumber("Tournament size", 1, 20, defaults.Tournament, 1);
        _mutationRate = AddNumber("Mutation rate", 0, 1, defaults.MutationRate, 0.01);
        _crossoverRate = AddNumber("Crossover rate", 0, 1, defaults.CrossoverRate, 0.05);

    }

    /// <summary>Builds the problem from the current inputs (UI thread). It must not read controls afterwards.</summary>
    protected abstract IProblem<TGenome> CreateProblem();

    /// <summary>Copies what is drawn out of the engine (engine thread).</summary>
    protected abstract TFrame Capture(GeneticAlgorithm<TGenome> ga);

    /// <summary>Draws a frame (UI thread).</summary>
    protected abstract void Show(TFrame frame);

    protected virtual GaOptions Configure(GaOptions options) => options;

    /// <summary>Puts the page together; called once at the end of the constructor of each page.</summary>
    protected void Build(Control pictures, string hint)
    {
        var stats = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        var current = Group("Current", StatGrid(("Generation", _generation), ("Best fitness", _fitness), ("Time / generation", _time), ("Mean fitness", _mean)));
        var best = Group("Best", StatGrid(("Generation", _bestGeneration), ("Best fitness", _bestFitness), ("Elapsed", _elapsed), ("Stagnant for", _stagnant)));
        Grid.SetColumn(best, 2);
        stats.Children.Add(current);
        stats.Children.Add(best);

        Build(pictures, hint, stats, Group("Best fitness over the generations", _progress));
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
        if (!warm) _best = null;
        var start = _best;
        return run => Work(run, problem, options, start);
    }

    private void Work(RunContext run, IProblem<TGenome> problem, GaOptions options, Solution<TGenome>? start)
    {
        var ga = new GeneticAlgorithm<TGenome>(problem, options);
        if (start is not null) ga.Inject(start.Genome, Math.Clamp(ga.PopulationSize / 20, 1, 10));
        var improvements = new List<Improvement>(); // since the last frame
        var elapsed = ga.Elapsed;
        double milliseconds = 0;
        // An infeasible best says nothing about the fitness that is possible.
        void Note(GeneticAlgorithm<TGenome> g)
        {
            if (g.BestIsFeasible) improvements.Add(new(g.Generation, g.BestFitness));
        }
        void Publish() => this.Publish(run, ga, improvements, milliseconds);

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

    private void Publish(RunContext run, GeneticAlgorithm<TGenome> ga, List<Improvement> newImprovements, double milliseconds)
    {
        double sum = 0;
        for (int i = 0; i < ga.PopulationSize; i++) sum += ga.GetFitness(i);
        var stats = new Stats(ga.Generation, ga.GetFitness(ga.BestIndex), sum / ga.PopulationSize, milliseconds,
            ga.BestFitness, ga.BestIsFeasible, ga.StagnantGenerations, ga.Elapsed);
        var frame = Capture(ga);
        var best = ga.SnapshotBest();
        Improvement[] improvements = [.. newImprovements];
        newImprovements.Clear();
        run.Post(() =>
        {
            _best = best;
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
        _bestFitness.Text = s.BestIsFeasible ? Format(s.BestFitness) : "infeasible";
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
