namespace GA.Tests;

[Genome]
public readonly ref partial struct ErrorTestGenome
{
    [Gene(Length = 4), Domain(-5, 5)]
    public partial Span<float> X { get; }
}

public readonly record struct ErrorMoResult(
    [Objective(Goal.Minimize)] double A,
    [Objective(Goal.Minimize)] double B);

public readonly record struct ErrorQdResult(
    [Fitness(Goal.Minimize)] double Loss,
    [Descriptor(-5, 5, Bins = 8)] double D0);

[Problem]
public sealed partial class ErrorSingleProblem
{
    public volatile int FailInitIndex = -1;
    public volatile int FailRepairCall = -1;
    public volatile bool FailMutate;
    public volatile bool FailCrossover;
    public volatile bool FailEval;
    public volatile float FailThreshold = float.PositiveInfinity;
    public volatile bool CancelOnEval;

    [Initialize]
    public void Init(ErrorTestGenome g, int index)
    {
        if (index == FailInitIndex)
            throw new InvalidOperationException($"init boom at {index}");
    }

    [Crossover]
    public void Cross(ErrorTestGenome a, ErrorTestGenome b, ErrorTestGenome child, ref Rng rng)
    {
        if (FailCrossover)
            throw new InvalidOperationException("crossover boom");
        for (int i = 0; i < child.X.Length; i++)
            child.X[i] = 0.5f * (a.X[i] + b.X[i]);
    }

    [Mutation]
    public void Mutate(ErrorTestGenome g, float rate, ref Rng rng)
    {
        if (FailMutate)
            throw new InvalidOperationException("mutate boom");
    }

    [Repair]
    public void Repair(ErrorTestGenome g)
    {
        if (FailRepairCall >= 0 && g.X[0] > FailThreshold)
            throw new InvalidOperationException("repair boom");
    }

    [Fitness(Goal.Minimize)]
    public double Score(ErrorTestGenome g)
    {
        if (CancelOnEval)
            throw new OperationCanceledException("canceled by user");
        if (FailEval && g.X[0] > FailThreshold)
            throw new ArithmeticException("eval boom");
        double sum = 0;
        for (int i = 0; i < g.X.Length; i++) sum += g.X[i] * g.X[i];
        return sum;
    }
}

[Problem]
public sealed partial class ErrorMultiObjectiveProblem
{
    public volatile bool FailEval;
    public volatile bool FailCrossover;
    public volatile bool FailMutate;
    public volatile bool FailRepair;

    [Crossover]
    public void Cross(ErrorTestGenome a, ErrorTestGenome b, ErrorTestGenome child, ref Rng rng)
    {
        if (FailCrossover) throw new InvalidOperationException("mo crossover boom");
        for (int i = 0; i < child.X.Length; i++) child.X[i] = 0.5f * (a.X[i] + b.X[i]);
    }

    [Mutation]
    public void Mutate(ErrorTestGenome g, float rate, ref Rng rng)
    {
        if (FailMutate) throw new InvalidOperationException("mo mutate boom");
    }

    [Repair]
    public void Repair(ErrorTestGenome g)
    {
        if (FailRepair) throw new InvalidOperationException("mo repair boom");
    }

    [Evaluate]
    public ErrorMoResult Evaluate(ErrorTestGenome g)
    {
        if (FailEval) throw new InvalidOperationException("mo eval boom");
        double a = g.X[0] * g.X[0];
        double b = (g.X[0] - 2.0) * (g.X[0] - 2.0);
        return new(a, b);
    }
}

[Problem]
public sealed partial class ErrorQdProblem
{
    public volatile bool FailEval;
    public volatile bool FailCrossover;
    public volatile bool FailMutate;
    public volatile bool FailRepair;

    [Crossover]
    public void Cross(ErrorTestGenome a, ErrorTestGenome b, ErrorTestGenome child, ref Rng rng)
    {
        if (FailCrossover) throw new InvalidOperationException("qd crossover boom");
        for (int i = 0; i < child.X.Length; i++) child.X[i] = 0.5f * (a.X[i] + b.X[i]);
    }

    [Mutation]
    public void Mutate(ErrorTestGenome g, float rate, ref Rng rng)
    {
        if (FailMutate) throw new InvalidOperationException("qd mutate boom");
    }

    [Repair]
    public void Repair(ErrorTestGenome g)
    {
        if (FailRepair) throw new InvalidOperationException("qd repair boom");
    }

    [Evaluate]
    public ErrorQdResult Evaluate(ErrorTestGenome g)
    {
        if (FailEval) throw new InvalidOperationException("qd eval boom");
        return new(g.X[0] * g.X[0], g.X[0]);
    }
}

public class EvaluationExceptionTests
{
    private sealed class OneShotChunkProblem : IProblem<Sphere>
    {
        public bool ShouldThrowOnce;
        public Goal Goal => Goal.Minimize;

        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end)
        {
            if (ShouldThrowOnce && end - start > 1)
            {
                ShouldThrowOnce = false;
                throw new InvalidOperationException("transient chunk glitch");
            }
            scores[start..end].Clear();
        }
    }

    private sealed class ExactIndexProblem(int failGeneration, int failIndex) : IProblem<ErrorTestGenome>
    {
        public bool Armed;
        public Goal Goal => Goal.Minimize;

        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                if (Armed && i == failIndex)
                    throw new InvalidOperationException($"bad individual {i} at gen {failGeneration}");
                scores[i] = -population.View<ErrorTestGenome>(i).X[0];
            }
        }
    }

    [Fact]
    public void GeneticAlgorithm_init_exception_reports_generation_0_index_seed_and_genome()
    {
        var problem = new ErrorSingleProblem { FailInitIndex = 7 };
        var ex = Assert.Throws<EvaluationException>(() =>
            new GeneticAlgorithm<ErrorTestGenome>(problem, new GaOptions { PopulationSize = 24, Seed = 12345, Parallel = false }));

        Assert.Equal("GeneticAlgorithm", ex.Engine);
        Assert.Equal("Initialize", ex.Phase);
        Assert.Equal(0, ex.Generation);
        Assert.Equal(7, ex.IndividualIndex);
        Assert.Equal(-1, ex.IslandIndex);
        Assert.Equal(12345UL, ex.Seed);
        Assert.NotNull(ex.Genome);
        Assert.Contains("ErrorTestGenome", ex.Genome);
        var inner = Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("init boom at 7", inner.Message);
        Assert.Contains("generation 0", ex.Message);
        Assert.Contains("individual 7", ex.Message);
        Assert.Contains("seed 12345", ex.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GeneticAlgorithm_step_evaluation_reports_exact_individual_and_generation(bool parallel)
    {
        var problem = new ExactIndexProblem(failGeneration: 2, failIndex: 19);
        var ga = new GeneticAlgorithm<ErrorTestGenome>(problem, new GaOptions
        {
            PopulationSize = 64,
            EliteCount = 2,
            Seed = 999,
            Parallel = parallel,
        });
        ga.Step(); // generation 1 succeeds

        problem.Armed = true;
        var ex = Assert.Throws<EvaluationException>(() => ga.Step());

        Assert.Equal("GeneticAlgorithm", ex.Engine);
        Assert.Equal("Evaluate", ex.Phase);
        Assert.Equal(2, ex.Generation);
        Assert.Equal(19, ex.IndividualIndex);
        Assert.Equal(999UL, ex.Seed);
        Assert.NotNull(ex.Genome);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Equal(1, ga.Generation); // failed step did not advance generation
    }

    [Fact]
    public void GeneticAlgorithm_operator_hooks_report_exact_phase()
    {
        var crossProb = new ErrorSingleProblem();
        var gaCross = new GeneticAlgorithm<ErrorTestGenome>(crossProb, new GaOptions { PopulationSize = 16, CrossoverRate = 1f, Seed = 11, Parallel = false });
        crossProb.FailCrossover = true;
        var exCross = Assert.Throws<EvaluationException>(() => gaCross.Step());
        Assert.Equal("Crossover", exCross.Phase);
        Assert.Equal(1, exCross.Generation);
        Assert.True(exCross.IndividualIndex >= gaCross.Options.EliteCount);

        var mutProb = new ErrorSingleProblem();
        var gaMut = new GeneticAlgorithm<ErrorTestGenome>(mutProb, new GaOptions { PopulationSize = 16, Seed = 12, Parallel = false });
        mutProb.FailMutate = true;
        var exMut = Assert.Throws<EvaluationException>(() => gaMut.Step());
        Assert.Equal("Mutation", exMut.Phase);
        Assert.Equal(1, exMut.Generation);
        Assert.True(exMut.IndividualIndex >= gaMut.Options.EliteCount);

        var repProb = new ErrorSingleProblem();
        var gaRep = new GeneticAlgorithm<ErrorTestGenome>(repProb, new GaOptions { PopulationSize = 16, Seed = 13, Parallel = false });
        repProb.FailRepairCall = 1;
        repProb.FailThreshold = -100f;
        var exRep = Assert.Throws<EvaluationException>(() => gaRep.Step());
        Assert.Equal("Repair", exRep.Phase);
        Assert.Equal(1, exRep.Generation);
        Assert.True(exRep.IndividualIndex >= gaRep.Options.EliteCount);
    }

    [Fact]
    public void GeneticAlgorithm_replace_and_inject_report_expected_index_and_genome()
    {
        var problem = new ErrorSingleProblem();
        var ga = new GeneticAlgorithm<ErrorTestGenome>(problem, new GaOptions { PopulationSize = 16, Seed = 77, Parallel = false });
        ga.Step();

        var store = PopulationStorage.For<ErrorTestGenome>(1);
        store.View<ErrorTestGenome>(0).X[0] = 3.5f;
        problem.FailEval = true;
        problem.FailThreshold = 1f;

        var repEx = Assert.Throws<EvaluationException>(() => ga.Replace(5, store.View<ErrorTestGenome>(0)));
        Assert.Equal("GeneticAlgorithm", repEx.Engine);
        Assert.Equal("Evaluate", repEx.Phase);
        Assert.Equal(1, repEx.Generation);
        Assert.Equal(5, repEx.IndividualIndex);
        Assert.Equal(77UL, repEx.Seed);
        Assert.NotNull(repEx.Genome);
        Assert.IsType<ArithmeticException>(repEx.InnerException);

        var injEx = Assert.Throws<EvaluationException>(() => ga.Inject(store.View<ErrorTestGenome>(0), count: 2));
        Assert.Equal("GeneticAlgorithm", injEx.Engine);
        Assert.Equal("Evaluate", injEx.Phase);
        Assert.Equal(1, injEx.Generation);
        Assert.Equal(-1, injEx.IndividualIndex);
        Assert.NotNull(injEx.Genome);
    }

    [Fact]
    public void DifferentialEvolution_reports_step_mutation_and_inject_errors()
    {
        var problem = new ErrorSingleProblem();
        var de = new DifferentialEvolution<ErrorTestGenome>(problem, new DeOptions { PopulationSize = 20, Seed = 42, Parallel = false });

        problem.FailMutate = true;
        var mutEx = Assert.Throws<EvaluationException>(() => de.Step());
        Assert.Equal("DifferentialEvolution", mutEx.Engine);
        Assert.Equal("Mutation", mutEx.Phase);
        Assert.Equal(1, mutEx.Generation);
        Assert.Equal(0, mutEx.IndividualIndex);
        Assert.Equal(42UL, mutEx.Seed);

        problem.FailMutate = false;
        de.Step();
        problem.FailEval = true;
        problem.FailThreshold = -100f;
        var evalEx = Assert.Throws<EvaluationException>(() => de.Step());
        Assert.Equal("DifferentialEvolution", evalEx.Engine);
        Assert.Equal("Evaluate", evalEx.Phase);
        Assert.Equal(2, evalEx.Generation);
        Assert.Equal(0, evalEx.IndividualIndex);
        Assert.IsType<ArithmeticException>(evalEx.InnerException);

        var store = PopulationStorage.For<ErrorTestGenome>(1);
        store.View<ErrorTestGenome>(0).X[0] = 2f;
        var injEx = Assert.Throws<EvaluationException>(() => de.Inject(store.View<ErrorTestGenome>(0)));
        Assert.Equal("DifferentialEvolution", injEx.Engine);
        Assert.Equal("Evaluate", injEx.Phase);
        Assert.Equal(1, injEx.Generation);
        Assert.Equal(-1, injEx.IndividualIndex);
    }

    [Fact]
    public void Nsga2_reports_crossover_mutation_repair_eval_and_replace_errors()
    {
        var problem = new ErrorMultiObjectiveProblem();
        var nsga = new Nsga2<ErrorTestGenome>(problem, new Nsga2Options { PopulationSize = 16, CrossoverRate = 1f, Seed = 314, Parallel = false });

        problem.FailCrossover = true;
        var crossEx = Assert.Throws<EvaluationException>(() => nsga.Step());
        Assert.Equal("Nsga2", crossEx.Engine);
        Assert.Equal("Crossover", crossEx.Phase);
        Assert.Equal(1, crossEx.Generation);
        Assert.Equal(0, crossEx.IndividualIndex);
        Assert.Equal(314UL, crossEx.Seed);

        problem.FailCrossover = false;
        problem.FailMutate = true;
        var mutEx = Assert.Throws<EvaluationException>(() => nsga.Step());
        Assert.Equal("Nsga2", mutEx.Engine);
        Assert.Equal("Mutation", mutEx.Phase);

        problem.FailMutate = false;
        problem.FailRepair = true;
        var repEx = Assert.Throws<EvaluationException>(() => nsga.Step());
        Assert.Equal("Nsga2", repEx.Engine);
        Assert.Equal("Repair", repEx.Phase);

        problem.FailRepair = false;
        problem.FailEval = true;
        var evalEx = Assert.Throws<EvaluationException>(() => nsga.Step());
        Assert.Equal("Nsga2", evalEx.Engine);
        Assert.Equal("Evaluate", evalEx.Phase);
        Assert.Equal(0, evalEx.IndividualIndex);
        Assert.NotNull(evalEx.Genome);

        var store = PopulationStorage.For<ErrorTestGenome>(1);
        var replEx = Assert.Throws<EvaluationException>(() => nsga.Replace(3, store.View<ErrorTestGenome>(0)));
        Assert.Equal("Nsga2", replEx.Engine);
        Assert.Equal("Evaluate", replEx.Phase);
        Assert.Equal(0, replEx.Generation);
        Assert.Equal(3, replEx.IndividualIndex);
    }

    [Fact]
    public void MapElites_reports_init_step_and_inject_errors()
    {
        var initProb = new ErrorQdProblem { FailEval = true };
        var initEx = Assert.Throws<EvaluationException>(() =>
            new MapElites<ErrorTestGenome>(initProb, new MapElitesOptions { BatchSize = 16, InitialPopulationSize = 16, Seed = 55, Parallel = false }));
        Assert.Equal("MapElites", initEx.Engine);
        Assert.Equal("Evaluate", initEx.Phase);
        Assert.Equal(0, initEx.Generation);
        Assert.Equal(0, initEx.IndividualIndex);
        Assert.Equal(55UL, initEx.Seed);

        var prob = new ErrorQdProblem();
        var qd = new MapElites<ErrorTestGenome>(prob, new MapElitesOptions { BatchSize = 16, InitialPopulationSize = 32, CrossoverRate = 1f, Seed = 56, Parallel = false });

        prob.FailCrossover = true;
        var crossEx = Assert.Throws<EvaluationException>(() => qd.Step());
        Assert.Equal("MapElites", crossEx.Engine);
        Assert.Equal("Crossover", crossEx.Phase);
        Assert.Equal(1, crossEx.Generation);

        prob.FailCrossover = false;
        prob.FailEval = true;
        var evalEx = Assert.Throws<EvaluationException>(() => qd.Step());
        Assert.Equal("MapElites", evalEx.Engine);
        Assert.Equal("Evaluate", evalEx.Phase);
        Assert.Equal(1, evalEx.Generation);
        Assert.Equal(0, evalEx.IndividualIndex);

        var store = PopulationStorage.For<ErrorTestGenome>(1);
        var injEx = Assert.Throws<EvaluationException>(() => qd.Inject(store.View<ErrorTestGenome>(0)));
        Assert.Equal("MapElites", injEx.Engine);
        Assert.Equal("Evaluate", injEx.Phase);
        Assert.Equal(0, injEx.Generation);
        Assert.Equal(-1, injEx.IndividualIndex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IslandModel_attaches_island_index_and_master_seed_without_double_wrapping(bool parallel)
    {
        var problem = new ExactIndexProblem(failGeneration: 2, failIndex: 9);
        var islands = new IslandModel<ErrorTestGenome>(
            problem,
            new IslandOptions { Count = 4, MigrationInterval = 10, Seed = 888, Parallel = parallel },
            o => o with { PopulationSize = 20, EliteCount = 1 });
        islands.Step(); // generation 1 succeeds

        problem.Armed = true;
        var ex = Assert.Throws<EvaluationException>(() => islands.Step());

        Assert.Equal("IslandModel", ex.Engine);
        Assert.InRange(ex.IslandIndex, 0, 3);
        Assert.Equal(888UL, ex.Seed);
        Assert.Equal("Evaluate", ex.Phase);
        Assert.Equal(2, ex.Generation);
        Assert.Equal(9, ex.IndividualIndex);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains($"island {ex.IslandIndex}", ex.Message);
    }

    [Fact]
    public void Non_deterministic_chunk_failure_falls_back_to_chunk_range()
    {
        var problem = new OneShotChunkProblem();
        var ga = new GeneticAlgorithm<Sphere>(problem, new GaOptions { PopulationSize = 32, EliteCount = 2, Seed = 7, Parallel = false });

        problem.ShouldThrowOnce = true;
        var ex = Assert.Throws<EvaluationException>(() => ga.Step());

        Assert.Equal("GeneticAlgorithm", ex.Engine);
        Assert.Equal("Evaluate", ex.Phase);
        Assert.Equal(1, ex.Generation);
        Assert.Equal(-1, ex.IndividualIndex);
        Assert.Null(ex.Genome);
        Assert.Contains("chunk [2, 32)", ex.Message);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }

    [Fact]
    public void OperationCanceledException_is_not_wrapped()
    {
        var problem = new ErrorSingleProblem();
        var ga = new GeneticAlgorithm<ErrorTestGenome>(problem, new GaOptions { PopulationSize = 16, Seed = 5, Parallel = false });
        problem.CancelOnEval = true;

        Assert.Throws<OperationCanceledException>(() => ga.Step());
    }

    [Fact]
    public void Happy_path_serial_steps_allocate_zero_bytes_across_all_engines()
    {
        var ga = new GeneticAlgorithm<ErrorTestGenome>(new ErrorSingleProblem(), new GaOptions { PopulationSize = 32, Seed = 1, Parallel = false });
        var de = new DifferentialEvolution<ErrorTestGenome>(new ErrorSingleProblem(), new DeOptions { PopulationSize = 24, Seed = 1, Parallel = false });
        var nsga = new Nsga2<ErrorTestGenome>(new ErrorMultiObjectiveProblem(), new Nsga2Options { PopulationSize = 24, Seed = 1, Parallel = false });
        var qd = new MapElites<ErrorTestGenome>(new ErrorQdProblem(), new MapElitesOptions { BatchSize = 24, InitialPopulationSize = 32, Seed = 1, Parallel = false });
        var islands = new IslandModel<ErrorTestGenome>(new ErrorSingleProblem(), new IslandOptions { Count = 3, MigrationInterval = 5, Seed = 1, Parallel = false }, o => o with { PopulationSize = 20 });

        // Warm up JIT
        ga.Run(3);
        de.Run(3);
        nsga.Run(3);
        qd.Run(3);
        islands.Run(6);

        long CheckZero(Action action)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, CheckZero(() => ga.Run(10)));
        Assert.Equal(0, CheckZero(() => de.Run(10)));
        Assert.Equal(0, CheckZero(() => nsga.Run(10)));
        Assert.Equal(0, CheckZero(() => qd.Run(10)));
        Assert.Equal(0, CheckZero(() => islands.Run(10)));
    }
}
