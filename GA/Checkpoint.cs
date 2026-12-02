using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace GA;

/// <summary>
/// The metadata at the start of a checkpoint. Reading it needs neither the genome nor the problem, e.g. to list saved runs.
/// </summary>
/// <remarks>
/// The file: 8 bytes magic, format version (int), header length (int), the header (this metadata), the payload (the best record,
/// all scores, all violations, all records, as they are in memory) and a 64-bit checksum of header and payload.
/// </remarks>
public sealed record CheckpointInfo
{
    /// <summary>The version this library writes, and the only one it reads.</summary>
    public const int CurrentFormatVersion = 1;

    internal const ulong Magic = 0x0054504B43_4147; // "GACKPT"
    private const int MaxHeaderLength = 1 << 16;

    /// <summary>Full name of the genome type when it was saved. Informative: a renamed genome can still be resumed.</summary>
    public required string GenomeType { get; init; }

    /// <summary>See <see cref="IGenome{TSelf}.LayoutHash"/>.</summary>
    public required ulong LayoutHash { get; init; }

    public required int RecordSize { get; init; }
    public required int PopulationSize { get; init; }
    public required Goal Goal { get; init; }
    public required ulong Seed { get; init; }

    /// <summary>Generations completed.</summary>
    public required int Generation { get; init; }

    /// <summary>The generation the best individual comes from.</summary>
    public required int BestGeneration { get; init; }

    public required double BestFitness { get; init; }

    /// <summary>Total constraint violation of the best individual; 0 = feasible.</summary>
    public required double BestViolation { get; init; }

    public required float MutationRate { get; init; }

    /// <summary><see cref="GeneticAlgorithm{TGenome}.Elapsed"/> when it was saved.</summary>
    public required TimeSpan Elapsed { get; init; }

    /// <summary>When it was saved (UTC).</summary>
    public required DateTime SavedAt { get; init; }

    /// <summary>Reads only the metadata of a checkpoint file. The checksum is not verified.</summary>
    /// <exception cref="InvalidDataException">Not a checkpoint, or of an unknown format version.</exception>
    public static CheckpointInfo Read(string path)
    {
        using var file = File.OpenRead(path);
        return Read(file);
    }

    /// <inheritdoc cref="Read(string)"/>
    public static CheckpointInfo Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Parse(ReadHeader(stream));
    }

    internal static byte[] ReadHeader(Stream stream)
    {
        Span<byte> start = stackalloc byte[16];
        if (stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length || MemoryMarshal.Read<ulong>(start) != Magic)
            throw new InvalidDataException("This is not a checkpoint.");
        int version = MemoryMarshal.Read<int>(start[8..]), length = MemoryMarshal.Read<int>(start[12..]);
        if (version != CurrentFormatVersion)
            throw new InvalidDataException($"The checkpoint has format version {version}, but this library reads version {CurrentFormatVersion}.");
        if (length is < 0 or > MaxHeaderLength) throw new InvalidDataException("The checkpoint is damaged.");
        var header = new byte[length];
        CheckpointReader.Fill(stream, header);
        return header;
    }

    internal static CheckpointInfo Parse(byte[] header)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(header), Encoding.UTF8);
            return new CheckpointInfo
            {
                GenomeType = r.ReadString(),
                LayoutHash = r.ReadUInt64(),
                RecordSize = r.ReadInt32(),
                PopulationSize = r.ReadInt32(),
                Goal = (Goal)r.ReadInt32(),
                Seed = r.ReadUInt64(),
                Generation = r.ReadInt32(),
                BestGeneration = r.ReadInt32(),
                BestFitness = r.ReadDouble(),
                BestViolation = r.ReadDouble(),
                MutationRate = r.ReadSingle(),
                Elapsed = new TimeSpan(r.ReadInt64()),
                SavedAt = new DateTime(r.ReadInt64(), DateTimeKind.Utc),
            };
        }
        catch (Exception e) when (e is IOException or ArgumentException or FormatException)
        {
            throw new InvalidDataException("The checkpoint is damaged.", e);
        }
    }

    internal byte[] ToHeader()
    {
        var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer, Encoding.UTF8);
        w.Write(GenomeType);
        w.Write(LayoutHash);
        w.Write(RecordSize);
        w.Write(PopulationSize);
        w.Write((int)Goal);
        w.Write(Seed);
        w.Write(Generation);
        w.Write(BestGeneration);
        w.Write(BestFitness);
        w.Write(BestViolation);
        w.Write(MutationRate);
        w.Write(Elapsed.Ticks);
        w.Write(SavedAt.Ticks);
        w.Flush();
        return buffer.ToArray();
    }
}

/// <summary>Reads a checkpoint: the metadata at once, the payload piece by piece into the engine's own buffers.</summary>
internal sealed class CheckpointReader
{
    private readonly Stream _stream;
    private ulong _checksum;

    public CheckpointReader(Stream stream)
    {
        _stream = stream;
        byte[] header = CheckpointInfo.ReadHeader(stream);
        _checksum = RecordHash.Compute(header);
        Info = CheckpointInfo.Parse(header);
    }

    public CheckpointInfo Info { get; }

    public void Read(Span<byte> target)
    {
        Fill(_stream, target);
        _checksum = RecordHash.Compute(target, _checksum);
    }

    public void VerifyChecksum()
    {
        ulong expected = 0;
        Fill(_stream, MemoryMarshal.AsBytes(new Span<ulong>(ref expected)));
        if (expected != _checksum) throw new InvalidDataException("The checkpoint is damaged: its checksum does not match.");
    }

    public static void Fill(Stream stream, Span<byte> target)
    {
        if (stream.ReadAtLeast(target, target.Length, throwOnEndOfStream: false) < target.Length)
            throw new InvalidDataException("The checkpoint is damaged: it ends too early.");
    }
}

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
    /// options, the problem's data and the state of a custom <see cref="IParentSelector"/> or <see cref="IRate"/>.
    /// </summary>
    public void SaveCheckpoint(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] header = new CheckpointInfo
        {
            GenomeType = typeof(TGenome).FullName ?? typeof(TGenome).Name,
            LayoutHash = TGenome.LayoutHash,
            RecordSize = TGenome.RecordSize,
            PopulationSize = PopulationSize,
            Goal = _problem.Goal,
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
        ulong checksum = RecordHash.Compute(header);
        Write(_bestStore.AllBytes);
        Write(MemoryMarshal.AsBytes(_scores.AsSpan()));
        Write(MemoryMarshal.AsBytes(_violations.AsSpan()));
        Write(_current.AllBytes);
        stream.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<ulong>(in checksum)));

        void Write(ReadOnlySpan<byte> bytes)
        {
            stream.Write(bytes);
            checksum = RecordHash.Compute(bytes, checksum);
        }
    }

    private void CheckCompatible(CheckpointInfo info)
    {
        if (info.RecordSize != TGenome.RecordSize || info.LayoutHash != TGenome.LayoutHash)
            throw new InvalidDataException($"The checkpoint was saved for {info.GenomeType} with other genes than {typeof(TGenome).FullName} has now (names, types, order or domains differ).");
        if (info.Goal != _problem.Goal)
            throw new InvalidDataException($"The checkpoint was saved with Goal.{info.Goal}, but the problem has Goal.{_problem.Goal}.");
        if (info.PopulationSize != Options.PopulationSize)
            throw new InvalidDataException($"The checkpoint has {info.PopulationSize} individuals, but PopulationSize is {Options.PopulationSize}.");
        if (info.Generation < 0 || info.BestGeneration < 0 || info.BestGeneration > info.Generation || !(info.MutationRate >= 0 && info.MutationRate <= 1))
            throw new InvalidDataException("The checkpoint is damaged.");
    }

    private void Restore(CheckpointReader checkpoint)
    {
        checkpoint.Read(_bestStore.AllBytes);
        checkpoint.Read(MemoryMarshal.AsBytes(_scores.AsSpan()));
        checkpoint.Read(MemoryMarshal.AsBytes(_violations.AsSpan()));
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

/// <summary>A fast, non-cryptographic 64-bit hash, the same on every run and machine.</summary>
internal static class RecordHash
{
    public static ulong Compute(ReadOnlySpan<byte> bytes, ulong seed = 0)
    {
        const ulong k = 0x9E3779B97F4A7C15;
        ulong h = seed ^ ((ulong)bytes.Length * k);
        for (; bytes.Length >= 8; bytes = bytes[8..])
            h = BitOperations.RotateLeft((h ^ MemoryMarshal.Read<ulong>(bytes)) * k, 29);
        foreach (byte b in bytes) h = BitOperations.RotateLeft((h ^ b) * k, 29);
        h = (h ^ (h >> 32)) * 0xD6E8FEB86659FD93;
        return h ^ (h >> 32);
    }
}

/// <summary>Used by generated code to build <see cref="IGenome{TSelf}.LayoutHash"/> for nested genomes.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GenomeLayout
{
    public static ulong Of<TGenome>() where TGenome : IGenome<TGenome>, allows ref struct => TGenome.LayoutHash;

    public static ulong Combine(ulong a, ulong b) => (BitOperations.RotateLeft(a, 5) ^ b) * 1099511628211;
}
