
namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    /// <summary>
    /// Saves the state of the run to a file, to be continued with <c>GeneticAlgorithm.Resume</c>. The file is written under a
    /// temporary name (<paramref name="path"/> + ".tmp") and then renamed, so an interrupted save never harms the previous one.
    /// Call it between generations, for example in a stop condition.
    /// </summary>
    public void SaveCheckpoint(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string temporary = path + ".tmp";
        using (var file = File.Create(temporary))
        {
            SaveCheckpoint(file);
            file.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// Writes the state of the run: population, scores, best individual, generation, seed and elapsed time. Not included are the
    /// options, the problem's data and the state of a custom <see cref="Selector"/> or <see cref="IRate"/>.
    /// </summary>
    public void SaveCheckpoint(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] header = new CheckpointInfo
        {
            GenomeType = typeof(TGenome).FullName ?? typeof(TGenome).Name,
            LayoutHash = LayoutHash,
            RecordSize = _current.RecordSize,
            PopulationSize = PopulationSize,
            Goal = _problem.Goal,
            HasConstraints = _constrained,
            Seed = _seed,
            Generation = Generation,
            BestGeneration = _bestGeneration,
            BestFitness = BestFitness,
            BestViolation = _bestViolation,
            MutationRate = _mutationRate,
            Elapsed = Elapsed,
            SavedAt = DateTime.UtcNow,
        }.ToHeader();

        Span<byte> start = stackalloc byte[16];
        MemoryMarshal.Write(start, CheckpointInfo.Magic);
        MemoryMarshal.Write(start[8..], CheckpointInfo.CurrentFormatVersion);
        MemoryMarshal.Write(start[12..], header.Length);
        stream.Write(start);
        stream.Write(header);
        var checksum = new XxHash3();
        checksum.Append(header);
        Write(_bestStore.AllBytes);
        Write(MemoryMarshal.AsBytes(_scores.AsSpan()));
        if (_constrained) Write(MemoryMarshal.AsBytes(_violations.AsSpan()));
        Write(_current.AllBytes);
        ulong sum = checksum.GetCurrentHashAsUInt64();
        stream.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<ulong>(in sum)));

        void Write(ReadOnlySpan<byte> bytes)
        {
            stream.Write(bytes);
            checksum.Append(bytes);
        }
    }

    private void CheckCompatible(CheckpointInfo info)
    {
        if (info.RecordSize != (_shape?.RecordSize ?? TGenome.RecordSize) || info.LayoutHash != LayoutHash)
            throw new InvalidDataException(_shape is null
                ? $"The checkpoint was saved for {info.GenomeType} with other genes than {typeof(TGenome).FullName} has now (names, types, order or domains differ)."
                : $"The checkpoint was saved for {info.GenomeType} with other genes or lengths than {typeof(TGenome).FullName} has now with this shape (names, types, order, domains or runtime lengths differ).");
        if (info.Goal != _problem.Goal)
            throw new InvalidDataException($"The checkpoint was saved with Goal.{info.Goal}, but the problem has Goal.{_problem.Goal}.");
        if (info.HasConstraints != _constrained)
            throw new InvalidDataException($"The checkpoint was saved {(info.HasConstraints ? "with" : "without")} constraints, which does not match the problem.");
        if (info.PopulationSize != Options.PopulationSize)
            throw new InvalidDataException($"The checkpoint has {info.PopulationSize} individuals, but PopulationSize is {Options.PopulationSize}.");
        if (info.Generation < 0 || info.BestGeneration < 0 || info.BestGeneration > info.Generation || !(info.MutationRate >= 0 && info.MutationRate <= 1))
            throw new InvalidDataException("The checkpoint is damaged.");
    }

    /// <summary>The layout hash of the genome, with the runtime lengths of the shape if it has one.</summary>
    private ulong LayoutHash => _shape?.LayoutHash ?? TGenome.LayoutHash;

    private void Restore(CheckpointReader checkpoint)
    {
        checkpoint.Read(_bestStore.AllBytes);
        checkpoint.Read(MemoryMarshal.AsBytes(_scores.AsSpan()));
        if (_constrained) checkpoint.Read(MemoryMarshal.AsBytes(_violations.AsSpan()));
        checkpoint.Read(_current.AllBytes);
        checkpoint.VerifyChecksum();

        var info = checkpoint.Info;
        Generation = info.Generation;
        _bestGeneration = info.BestGeneration;
        _bestScore = _minimize ? -info.BestFitness : info.BestFitness;
        _bestViolation = info.BestViolation;
        _hasBest = true;
        _elapsedTicks = info.Elapsed.Ticks;
        _mutationRate = info.MutationRate;
        _mutationSkip = new GeometricSkip(_mutationRate);
        UpdateBest(); // finds BestIndex; nothing in the population is strictly better than the saved best
    }
}
