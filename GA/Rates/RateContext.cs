namespace GA;

/// <summary>What an <see cref="IRate"/> sees of the run.</summary>
/// <param name="Generation">Generations completed so far: 0 while the first children are bred.</param>
/// <param name="MaxGenerations"><see cref="GaOptions.MaxGenerations"/>. A run may be given a different limit, so <paramref name="Generation"/> can exceed it.</param>
/// <param name="StagnantGenerations">Generations since the best individual last improved.</param>
/// <param name="GeneCount">Mutable units of the genome; a mutation rate of 1 / GeneCount mutates one unit per child on average.</param>
public readonly record struct RateContext(int Generation, int MaxGenerations, int StagnantGenerations, int GeneCount);
