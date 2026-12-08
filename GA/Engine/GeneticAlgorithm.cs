namespace GA;

public static class GeneticAlgorithm
{
    /// <summary>
    /// Creates an engine for a genome that declares its own [Fitness] method. Without
    /// <paramref name="options"/> the genome's [Options] method or recommended options are used.
    /// </summary>
    public static GeneticAlgorithm<TGenome> Create<TGenome>(GaOptions? options = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, options);

    /// <summary>Like <see cref="Create{TGenome}(GaOptions?)"/>, adjusting the default options, e.g. <c>o =&gt; o with { Seed = 1 }</c>.</summary>
    public static GeneticAlgorithm<TGenome> Create<TGenome>(Func<GaOptions, GaOptions> configure)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, configure);

    /// <summary>
    /// Creates an engine for a genome that declares its own [Fitness] method and has genes sized at run time
    /// (<c>[Gene(Length = Gene.Runtime)]</c>), with the sizes in <paramref name="shape"/>, e.g. <c>new MyGenome.Shape(...)</c>.
    /// </summary>
    public static GeneticAlgorithm<TGenome> Create<TGenome>(GenomeShape shape, GaOptions? options = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(shape);
        return new(TGenome.CreateProblem(shape), options);
    }

    /// <summary>Like <see cref="Create{TGenome}(GenomeShape, GaOptions?)"/>, adjusting the default options.</summary>
    public static GeneticAlgorithm<TGenome> Create<TGenome>(GenomeShape shape, Func<GaOptions, GaOptions> configure)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(shape);
        return new(TGenome.CreateProblem(shape), configure);
    }

    /// <summary>
    /// Continues a run saved with <see cref="GeneticAlgorithm{TGenome}.SaveCheckpoint(string)"/>. The options are not part of
    /// a checkpoint: pass the same <paramref name="configure"/> as for the original run to get exactly the run that would
    /// have happened without the interruption. See <see cref="Resume{TGenome}(IProblem{TGenome}, Stream, Func{GaOptions, GaOptions})"/>.
    /// </summary>
    public static GeneticAlgorithm<TGenome> Resume<TGenome>(IProblem<TGenome> problem, string path, Func<GaOptions, GaOptions>? configure = null)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        using var file = File.OpenRead(path);
        return Resume(problem, file, configure);
    }

    /// <summary>Continues a run saved with <see cref="GeneticAlgorithm{TGenome}.SaveCheckpoint(Stream)"/>.</summary>
    /// <param name="problem">Must hold the same data as in the original run: the saved scores are not computed again.</param>
    /// <param name="checkpoint">Read from its current position up to the end of the checkpoint.</param>
    /// <param name="configure">
    /// Adjusts the problem's default options. <see cref="GaOptions.PopulationSize"/> must be the saved one; everything else may
    /// differ. Without a <see cref="GaOptions.Seed"/> the saved seed is used.
    /// </param>
    /// <exception cref="InvalidDataException">Not a checkpoint, damaged, or of a different genome, goal or population size.</exception>
    public static GeneticAlgorithm<TGenome> Resume<TGenome>(IProblem<TGenome> problem, Stream checkpoint, Func<GaOptions, GaOptions>? configure = null)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(checkpoint);
        var options = configure is null ? null : GeneticAlgorithm<TGenome>.Configure(problem, configure);
        return new GeneticAlgorithm<TGenome>(problem, options, new CheckpointReader(checkpoint));
    }

    /// <summary>Continues the run of a genome that declares its own [Fitness] method.</summary>
    public static GeneticAlgorithm<TGenome> Resume<TGenome>(string path, Func<GaOptions, GaOptions>? configure = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => Resume(TGenome.DefaultProblem, path, configure);

    /// <summary>Continues the run of a genome that declares its own [Fitness] method.</summary>
    public static GeneticAlgorithm<TGenome> Resume<TGenome>(Stream checkpoint, Func<GaOptions, GaOptions>? configure = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => Resume(TGenome.DefaultProblem, checkpoint, configure);
}
