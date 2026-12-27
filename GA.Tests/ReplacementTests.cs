namespace GA.Tests;

/// <summary>Remembers what was evaluated, so that the survivors can be checked. Few distinct values, so there are ties.</summary>
[Problem]
public sealed partial class RecordingProblem
{
    public readonly List<double> Scores = [];

    [Fitness(Goal.Maximize)]
    public double Sum(SmallInts g)
    {
        double s = g.Sum();
        lock (Scores) Scores.Add(s);
        return s;
    }
}

/// <summary>The sum must stay at or below 20, so feasible and infeasible individuals compete.</summary>
[Problem]
public sealed partial class RecordingConstrainedProblem
{
    public readonly List<(double Violation, double Score)> Seen = [];

    public readonly record struct Result([Fitness(Goal.Maximize)] double Score, [Constraint] double Violation);

    [Evaluate]
    public Result Evaluate(SmallInts g)
    {
        var result = new Result(g.N[0] + g.N[1] * 2, Math.Max(0, g.Sum() - 20));
        lock (Seen) Seen.Add((result.Violation, result.Score));
        return result;
    }
}

public class ReplacementTests
{
    [Theory]
    [InlineData(40, 40)]
    [InlineData(40, 1)]
    [InlineData(100, 33)]
    [InlineData(10, 200)]
    [InlineData(1, 5)]
    [InlineData(1, 1)]
    public void The_best_of_parents_and_children_stay(int population, int children)
    {
        var problem = new RecordingProblem();
        var ga = new GeneticAlgorithm<SmallInts>(problem, o => o with
        {
            Seed = 3, Parallel = false, PopulationSize = population, Replacement = Replacement.Plus(children), MutationRate = Rate.Fixed(0.1f),
        });
        for (int step = 0; step < 60; step++)
        {
            var parents = ga.Scores.ToArray();
            problem.Scores.Clear();
            ga.Step();
            Assert.Equal(children, problem.Scores.Count);
            var expected = parents.Concat(problem.Scores).OrderDescending().Take(population);
            Assert.Equal(expected, ga.Scores.ToArray().OrderDescending());
            for (int i = 0; i < population; i++) Assert.Equal(ga[i].Sum(), ga.GetFitness(i));
            Assert.Equal(ga.BestFitness, ga.GetFitness(ga.BestIndex));
        }
    }

    [Theory]
    [InlineData(60, 60)]
    [InlineData(60, 7)]
    public void Feasible_individuals_stay_before_infeasible_ones(int population, int children)
    {
        var problem = new RecordingConstrainedProblem();
        var ga = new GeneticAlgorithm<SmallInts>(problem, o => o with
        {
            Seed = 3, Parallel = false, PopulationSize = population, Replacement = Replacement.Plus(children),
        });
        for (int step = 0; step < 40; step++)
        {
            var parents = Enumerable.Range(0, population).Select(i => (ga.GetViolation(i), ga.GetFitness(i))).ToArray();
            problem.Seen.Clear();
            ga.Step();
            var expected = parents.Concat(problem.Seen).OrderBy(p => p.Item1).ThenByDescending(p => p.Item2).Take(population);
            var actual = Enumerable.Range(0, population).Select(i => (ga.GetViolation(i), ga.GetFitness(i))).OrderBy(p => p.Item1).ThenByDescending(p => p.Item2);
            Assert.Equal(expected, actual);
        }
        Assert.True(ga.BestIsFeasible);
    }

    [Fact]
    public void A_child_wins_a_tie_so_the_population_drifts_on_a_plateau()
    {
        var ga = new GeneticAlgorithm<SmallInts>(new FlatProblem(), o => o with { Seed = 1, PopulationSize = 10, Replacement = Replacement.Plus(), MutationRate = Rate.Fixed(0.5f) });
        var before = Enumerable.Range(0, 10).Select(i => ga[i].ToString()).ToArray();
        ga.Step();
        Assert.All(Enumerable.Range(0, 10), i => Assert.NotEqual(before[i], ga[i].ToString()));
    }

    public static TheoryData<string> Selections => ["tournament", "dealt", "rank", "truncation", "proportional"];

    [Theory]
    [MemberData(nameof(Selections))]
    public void Results_do_not_depend_on_threads_or_on_skipping_unchanged_children(string selection)
    {
        GeneticAlgorithm<SmallInts> Run(bool parallel, bool skip, bool mutate)
        {
            var ga = GeneticAlgorithm.Create<SmallInts>(o => o with
            {
                Seed = 4, PopulationSize = 150, Replacement = Replacement.Plus(90), Parallel = parallel, SkipUnchangedChildren = skip, MutateDuplicates = mutate,
                Selection = selection switch
                {
                    "dealt" => Selection.Tournament(3, replacement: false),
                    "rank" => Selection.Rank(),
                    "truncation" => Selection.Truncation(),
                    "proportional" => Selection.Proportional(),
                    _ => Selection.Tournament(),
                },
            });
            ga.Run(40);
            return ga;
        }
        foreach (bool mutate in new[] { false, true })
        {
            var expected = Run(false, false, mutate);
            foreach (var ga in new[] { Run(true, false, mutate), Run(false, true, mutate), Run(true, true, mutate) })
            {
                Assert.Equal(expected.Scores.ToArray(), ga.Scores.ToArray());
                for (int i = 0; i < 150; i++) Assert.Equal(expected[i].ToString(), ga[i].ToString());
            }
        }
    }

    [Theory]
    [InlineData(200)]
    [InlineData(20)]
    public void Children_that_equal_a_parent_are_mutated_when_duplicates_are(int children)
    {
        int Distinct(bool mutate)
        {
            var ga = GeneticAlgorithm.Create<SmallInts>(o => o with
            {
                Seed = 4, PopulationSize = 100, Replacement = Replacement.Plus(children), MutateDuplicates = mutate, MutationRate = Rate.Fixed(0.05f),
            });
            ga.Run(6000 / children);
            return Enumerable.Range(0, 100).Select(i => ga[i].ToString()).Distinct().Count();
        }
        int without = Distinct(false), with = Distinct(true);
        // Best effort: only about 90 genomes have a sum of 34 or more, so the best 100 cannot stay distinct for long.
        Assert.True(without < 10 && with >= 75, $"{without} and {with} distinct");
    }

    [Fact]
    public void Replace_inject_islands_and_checkpoints_work_with_fewer_children_than_parents()
    {
        Func<GaOptions, GaOptions> options = o => o with { Seed = 9, PopulationSize = 50, Replacement = Replacement.Plus(3) };
        var ga = GeneticAlgorithm.Create<SmallInts>(options);
        ga.Run(10);
        ga.Replace(49, ga[ga.WorstIndex]);
        ga.Inject(ga.Best, 40);
        Assert.True(ga.Scores.ToArray().Count(s => s == ga.BestFitness) >= 40);

        var file = new MemoryStream();
        ga.SaveCheckpoint(file);
        file.Position = 0;
        var resumed = GeneticAlgorithm.Resume<SmallInts>(file, options);
        ga.Run(20);
        resumed.Run(20);
        Assert.Equal(ga.Scores.ToArray(), resumed.Scores.ToArray());

        var islands = IslandModel.Create<SmallInts>(new IslandOptions { Seed = 1, Count = 3, MigrationInterval = 5 }, options);
        islands.Run(100);
        Assert.Equal(36, islands.BestFitness);
    }

    [Fact]
    public void Options_are_checked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Replacement.Plus(0));
        Assert.Throws<ArgumentNullException>(() => GeneticAlgorithm.Create<SmallInts>(o => o with { Replacement = null! }));
        Assert.Equal(Replacement.Plus(5), Replacement.Plus(5));
        // The elite must leave room for children only when they replace the population.
        Assert.Throws<ArgumentOutOfRangeException>(() => GeneticAlgorithm.Create<SmallInts>(o => o with { PopulationSize = 1, EliteCount = 1 }));
        GeneticAlgorithm.Create<SmallInts>(o => o with { PopulationSize = 1, EliteCount = 1, Replacement = Replacement.Plus(4) }).Run(5);
    }
}

[Problem]
public sealed partial class FlatProblem
{
    [Fitness] public double Zero(SmallInts g) => 0;
}

[Collection("AllocationRegression")]
public class ReplacementAllocationTests
{
    [Theory]
    [InlineData(200)]
    [InlineData(4)]
    public void Serial_steps_do_not_allocate(int children)
    {
        var ga = GeneticAlgorithm.Create<SmallInts>(o => o with
        {
            Seed = 1, PopulationSize = 200, Parallel = false, Replacement = Replacement.Plus(children), MutateDuplicates = true, SkipUnchangedChildren = true,
        });
        ga.Run(60);
        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(300);
        Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
    }
}
