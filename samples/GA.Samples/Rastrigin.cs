using GA;

namespace GA.Samples;

/// <summary>Classic multimodal benchmark; global minimum 0 at the origin.</summary>
[Genome]
public readonly ref partial struct Rastrigin
{
    [Gene(Length = 20), Domain(-5.12, 5.12), GaussianMutation(0.05), SbxCrossover(15)]
    public partial Span<double> X { get; }

    [Fitness(Goal.Minimize)]
    public double Value()
    {
        double sum = 10.0 * X.Length;
        foreach (double x in X)
            sum += x * x - 10.0 * Math.Cos(2.0 * Math.PI * x);
        return sum;
    }
}
