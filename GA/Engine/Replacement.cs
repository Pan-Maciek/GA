namespace GA;

/// <summary>
/// Who stays in the population after a generation: <see cref="Generational"/> (the default) or <see cref="Plus"/>.
/// Set with <see cref="GaOptions.Replacement"/>.
/// </summary>
public abstract record Replacement
{
    private protected Replacement() { }

    /// <summary>The children replace the whole population, except for the <see cref="GaOptions.EliteCount"/> best individuals.</summary>
    public static Replacement Generational { get; } = new GenerationalReplacement();

    /// <summary>
    /// (μ+λ): parents and children compete, and the best <see cref="GaOptions.PopulationSize"/> of them stay. Nothing good is ever
    /// thrown away, which suits expensive fitness functions and problems where most children are worse than their parents. It
    /// converges faster than <see cref="Generational"/>, so it also gets stuck sooner; and with a random fitness a lucky score stays forever.
    /// </summary>
    /// <remarks>
    /// A child wins a tie against a parent, so the population keeps moving on plateaus. Individuals that stay keep their index and are
    /// not evaluated again. <see cref="GaOptions.EliteCount"/> is ignored: the best always stay.
    /// </remarks>
    /// <param name="children">
    /// λ, the children bred and evaluated per generation (at least 1). Null means as many as the population. With only a few, good
    /// children become parents sooner (close to a steady-state GA), but a generation is less parallel and
    /// <see cref="GaOptions.MaxGenerations"/> generations are fewer evaluations.
    /// </param>
    public static Replacement Plus(int? children = null)
    {
        if (children is int count) ArgumentOutOfRangeException.ThrowIfLessThan(count, 1, nameof(children));
        return new PlusReplacement(children);
    }
}

internal sealed record GenerationalReplacement : Replacement;

internal sealed record PlusReplacement(int? Children) : Replacement;
