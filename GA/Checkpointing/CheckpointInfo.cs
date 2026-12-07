
namespace GA;

/// <summary>
/// The metadata at the start of a checkpoint. Reading it needs neither the genome nor the problem, e.g. to list saved runs.
/// </summary>
/// <remarks>
/// The file: 8 bytes magic, format version (int), header length (int), the header (this metadata), the payload (the best record,
/// all scores, all violations (only when the problem has constraints), all records, as they are in memory) and a 64-bit checksum of header and payload.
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
    public bool HasConstraints { get; init; }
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
                HasConstraints = r.ReadBoolean(),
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
        w.Write(HasConstraints);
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
