namespace GA;

/// <summary>Custom crossover operator, used with <see cref="CrossoverAttribute{TOperator}"/>.</summary>
public interface ICrossover<T> where T : unmanaged
{
    static abstract void Crossover(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T min, T max, ref Rng rng);
}
