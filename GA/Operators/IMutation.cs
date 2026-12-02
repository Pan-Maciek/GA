namespace GA;

/// <summary>Custom mutation operator, used with <see cref="MutationAttribute{TOperator}"/>.</summary>
public interface IMutation<T> where T : unmanaged
{
    static abstract void Mutate(Span<T> genes, T min, T max, float rate, ref Rng rng);
}
