using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace GA;

/// <summary>
/// Wraps an exception thrown by a problem hook (<c>[Fitness]</c>, <c>[Evaluate]</c>, <c>[Repair]</c>,
/// <c>[Initialize]</c>, <c>[Random]</c>, <c>[Mutation]</c>, or <c>[Crossover]</c>) with the engine
/// context needed to reproduce and debug the failure.
/// </summary>
public sealed class EvaluationException : Exception
{
    private const int MaxGenomeLength = 1024;
    private const int MaxMessageGenomeLength = 240;

    internal readonly string? _rangeDetail;

    public EvaluationException(
        string engine,
        string phase,
        int generation,
        int individualIndex,
        ulong seed,
        string? genome,
        Exception innerException,
        int islandIndex = -1)
        : this(engine, phase, generation, individualIndex, seed, genome, rangeDetail: null, innerException, islandIndex)
    {
    }

    internal EvaluationException(
        string engine,
        string phase,
        int generation,
        int individualIndex,
        ulong seed,
        string? genome,
        string? rangeDetail,
        Exception innerException,
        int islandIndex = -1)
        : base(FormatMessage(engine, phase, generation, individualIndex, seed, genome, rangeDetail, innerException, islandIndex), innerException)
    {
        Engine = engine;
        Phase = phase;
        Generation = generation;
        IndividualIndex = individualIndex;
        IslandIndex = islandIndex;
        Seed = seed;
        Genome = genome;
        _rangeDetail = rangeDetail;
    }

    /// <summary>Name of the engine that caught the failure (e.g. <c>GeneticAlgorithm</c>, <c>DifferentialEvolution</c>, <c>Nsga2</c>, <c>MapElites</c>, <c>IslandModel</c>).</summary>
    public string Engine { get; }

    /// <summary>Phase that threw (<c>Randomize</c>, <c>Initialize</c>, <c>Crossover</c>, <c>Mutation</c>, <c>Repair</c>, or <c>Evaluate</c>).</summary>
    public string Phase { get; }

    /// <summary>
    /// Generation index being built or evaluated (0 for the initial population, <c>Generation + 1</c> for offspring
    /// during <c>Step()</c>, or current <c>Generation</c> for <c>Inject</c> / <c>Replace</c>).
    /// </summary>
    public int Generation { get; }

    /// <summary>
    /// Zero-based index of the failing individual within the current population or batch, or <c>-1</c> when the failure
    /// was not attributable to a single index (e.g. <c>Inject</c> or a non-deterministic chunk failure).
    /// </summary>
    public int IndividualIndex { get; }

    /// <summary>Zero-based island index when thrown by <see cref="IslandModel{TGenome}"/>, or <c>-1</c> for single-population engines.</summary>
    public int IslandIndex { get; }

    /// <summary>Engine seed for the run so the failure can be reproduced deterministically.</summary>
    public ulong Seed { get; }

    /// <summary>Formatted representation of the failing genome when available, or <c>null</c>.</summary>
    public string? Genome { get; }

    internal EvaluationException WithIsland(int islandIndex, ulong modelSeed)
        => new(EngineNames.IslandModel, Phase, Generation, IndividualIndex, modelSeed, Genome, _rangeDetail, InnerException!, islandIndex);

    internal static string? SafeFormatGenome<TGenome>(PopulationStorage storage, int index)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        try
        {
            string? text = storage.View<TGenome>(index).ToString();
            if (string.IsNullOrEmpty(text)) return null;
            return text.Length <= MaxGenomeLength ? text : string.Concat(text.AsSpan(0, MaxGenomeLength), "...");
        }
        catch
        {
            return null;
        }
    }

    private static string FormatMessage(
        string engine,
        string phase,
        int generation,
        int individualIndex,
        ulong seed,
        string? genome,
        string? rangeDetail,
        Exception inner,
        int islandIndex)
    {
        var sb = new StringBuilder(160);
        sb.Append(engine);
        if (islandIndex >= 0)
            sb.Append(" (island ").Append(islandIndex.ToString(CultureInfo.InvariantCulture)).Append(')');
        sb.Append(" failed during ").Append(phase)
            .Append(" at generation ").Append(generation.ToString(CultureInfo.InvariantCulture));
        if (individualIndex >= 0)
            sb.Append(", individual ").Append(individualIndex.ToString(CultureInfo.InvariantCulture));
        else if (rangeDetail is not null)
            sb.Append(", chunk ").Append(rangeDetail);
        sb.Append(" (seed ").Append(seed.ToString(CultureInfo.InvariantCulture)).Append("): ");
        sb.Append(inner.GetType().Name);
        if (!string.IsNullOrEmpty(inner.Message))
            sb.Append(": ").Append(inner.Message);
        if (!string.IsNullOrEmpty(genome))
        {
            sb.Append(" | Genome: ");
            if (genome.Length <= MaxMessageGenomeLength)
                sb.Append(genome);
            else
                sb.Append(genome.AsSpan(0, MaxMessageGenomeLength)).Append("...");
        }
        return sb.ToString();
    }
}

internal static class EngineNames
{
    public const string GeneticAlgorithm = "GeneticAlgorithm";
    public const string DifferentialEvolution = "DifferentialEvolution";
    public const string CmaEs = "CmaEs";
    public const string Nsga2 = "Nsga2";
    public const string MapElites = "MapElites";
    public const string IslandModel = "IslandModel";
}

/// <summary>
/// Cold-path exception enrichment helpers called exclusively from <c>catch</c> blocks so the happy path executes zero
/// extra instructions and allocates zero bytes.
/// </summary>
internal static class EvaluationErrors
{
    [DoesNotReturn]
    public static void ThrowSingle<TGenome>(
        string engine, string phase, int generation, int reportIndex, ulong seed,
        PopulationStorage storage, int storageSlot, Exception inner)
        where TGenome : IGenome<TGenome>, allows ref struct
        => throw new EvaluationException(
            engine, phase, generation, reportIndex, seed,
            EvaluationException.SafeFormatGenome<TGenome>(storage, storageSlot),
            rangeDetail: null, inner);

    [DoesNotReturn]
    public static void ThrowChunkRange(
        string engine, string phase, int generation, int start, int end, ulong seed, Exception inner)
        => throw new EvaluationException(
            engine, phase, generation, individualIndex: -1, seed, genome: null,
            rangeDetail: $"[{start}, {end})", inner);

    [DoesNotReturn]
    public static void ThrowRandomize<TGenome>(
        IProblem<TGenome> problem, PopulationStorage storage, int start, int end,
        ulong seed, ulong stream, string engine, int generation, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Randomize", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Randomize(storage, i, i + 1, seed, stream); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Randomize", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Randomize", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowInitialize<TGenome>(
        IProblem<TGenome> problem, PopulationStorage storage, int start, int end,
        ulong seed, ulong stream, string engine, int generation, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Initialize", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Initialize(storage, i, i + 1, seed, stream); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Initialize", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Initialize", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowMutate<TGenome>(
        IProblem<TGenome> problem, PopulationStorage storage, int start, int end, float rate,
        ulong seed, ulong stream, string engine, int generation, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Mutation", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Mutate(storage, i, i + 1, rate, seed, stream); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Mutation", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Mutation", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowRepair<TGenome>(
        IProblem<TGenome> problem, PopulationStorage storage, int start, int end,
        ulong seed, ulong stream, string engine, int generation, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Repair", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Repair(storage, i, i + 1, seed, stream); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Repair", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Repair", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowEvaluate<TGenome>(
        IProblem<TGenome> problem, PopulationStorage storage, Span<double> scores, Span<double> violations,
        int start, int end, string engine, int generation, ulong seed, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Evaluate", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Evaluate(storage, scores, violations, i, i + 1); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Evaluate", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Evaluate", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowEvaluate<TGenome>(
        IQualityDiversityProblem<TGenome> problem, PopulationStorage storage,
        Span<double> scores, Span<double> descriptors, Span<double> violations,
        int start, int end, string engine, int generation, ulong seed, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Evaluate", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Evaluate(storage, scores, descriptors, violations, i, i + 1); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Evaluate", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Evaluate", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowRandomize<TGenome>(
        IMultiObjectiveProblem<TGenome> problem, PopulationStorage storage, int start, int end,
        ulong seed, ulong stream, string engine, int generation, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Randomize", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Randomize(storage, i, i + 1, seed, stream); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Randomize", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Randomize", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowInitialize<TGenome>(
        IMultiObjectiveProblem<TGenome> problem, PopulationStorage storage, int start, int end,
        ulong seed, ulong stream, string engine, int generation, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Initialize", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Initialize(storage, i, i + 1, seed, stream); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Initialize", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Initialize", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowMutate<TGenome>(
        IMultiObjectiveProblem<TGenome> problem, PopulationStorage storage, int start, int end, float rate,
        ulong seed, ulong stream, string engine, int generation, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Mutation", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Mutate(storage, i, i + 1, rate, seed, stream); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Mutation", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Mutation", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowRepair<TGenome>(
        IMultiObjectiveProblem<TGenome> problem, PopulationStorage storage, int start, int end,
        ulong seed, ulong stream, string engine, int generation, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Repair", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Repair(storage, i, i + 1, seed, stream); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Repair", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Repair", generation, start, end, seed, original);
    }

    [DoesNotReturn]
    public static void ThrowEvaluate<TGenome>(
        IMultiObjectiveProblem<TGenome> problem, PopulationStorage storage, Span<double> scores, Span<double> violations,
        int start, int end, string engine, int generation, ulong seed, Exception original)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (end - start == 1)
            ThrowSingle<TGenome>(engine, "Evaluate", generation, start, seed, storage, start, original);

        for (int i = start; i < end; i++)
        {
            try { problem.Evaluate(storage, scores, violations, i, i + 1); }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                ThrowSingle<TGenome>(engine, "Evaluate", generation, i, seed, storage, i, inner);
            }
        }
        ThrowChunkRange(engine, "Evaluate", generation, start, end, seed, original);
    }
}
