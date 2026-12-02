namespace GA.Tests;

public class SkipUnchangedTests
{
    /// <summary>Counts evaluated individuals; optionally constrained and repaired by rounding.</summary>
    private sealed class CountingProblem(bool constrained) : IProblem<Sphere>
    {
        public int Evaluated;
        public Goal Goal => Goal.Minimize;
        public bool HasConstraints => constrained;

        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end)
        {
            Interlocked.Add(ref Evaluated, end - start);
            for (int i = start; i < end; i++)
            {
                double sum = 0;
                foreach (float x in population.View<Sphere>(i).X) sum += (double)x * x;
                scores[i] = -sum;
            }
        }

        public void EvaluateConstraints(PopulationStorage population, Span<double> violations, int start, int end)
        {
            for (int i = start; i < end; i++) violations[i] = Math.Max(0, 0.5 - population.View<Sphere>(i).X[0]);
        }

        public void Repair(PopulationStorage population, int start, int end, ulong seed, ulong stream)
        {
            for (int i = start; i < end; i++)
                foreach (ref float x in population.View<Sphere>(i).X) x = MathF.Round(x, 1);
        }
    }

    private static (double[] Scores, double[] Violations, int Evaluated) Run(bool skip, bool constrained, bool parallel)
    {
        var problem = new CountingProblem(constrained);
        var ga = new GeneticAlgorithm<Sphere>(problem, new GaOptions { Seed = 3, PopulationSize = 200, Parallel = parallel, SkipUnchangedChildren = skip });
        ga.Run(60);
        return (ga.Scores.ToArray(), ga.Violations.ToArray(), problem.Evaluated);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Skipping_saves_evaluations_without_changing_results(bool constrained, bool parallel)
    {
        var skipped = Run(true, constrained, parallel);
        var full = Run(false, constrained, parallel);
        Assert.Equal(full.Scores, skipped.Scores);
        Assert.Equal(full.Violations, skipped.Violations);
        Assert.Equal(200 + 60 * 198, full.Evaluated); // initial population, then everything but the 2 elites
        Assert.True(skipped.Evaluated < full.Evaluated, $"{skipped.Evaluated} of {full.Evaluated}");
    }

    [Fact]
    public void Nothing_is_evaluated_when_children_are_copies()
    {
        var problem = new CountingProblem(constrained: true);
        var ga = new GeneticAlgorithm<Sphere>(problem, new GaOptions { Seed = 3, PopulationSize = 100, CrossoverRate = 0, MutationRate = Rate.Fixed(0), SkipUnchangedChildren = true });
        ga.Run(10);
        Assert.Equal(100, problem.Evaluated);
    }
}
