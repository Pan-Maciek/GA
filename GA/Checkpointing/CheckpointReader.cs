
namespace GA;

/// <summary>Reads a checkpoint: the metadata at once, the payload piece by piece into the engine's own buffers.</summary>
internal sealed class CheckpointReader
{
    private readonly Stream _stream;
    private readonly XxHash3 _checksum = new();

    public CheckpointReader(Stream stream)
    {
        _stream = stream;
        byte[] header = CheckpointInfo.ReadHeader(stream);
        _checksum.Append(header);
        Info = CheckpointInfo.Parse(header);
    }

    public CheckpointInfo Info { get; }

    public void Read(Span<byte> target)
    {
        Fill(_stream, target);
        _checksum.Append(target);
    }

    public void VerifyChecksum()
    {
        ulong expected = 0;
        Fill(_stream, MemoryMarshal.AsBytes(new Span<ulong>(ref expected)));
        if (expected != _checksum.GetCurrentHashAsUInt64()) throw new InvalidDataException("The checkpoint is damaged: its checksum does not match.");
    }

    public static void Fill(Stream stream, Span<byte> target)
    {
        if (stream.ReadAtLeast(target, target.Length, throwOnEndOfStream: false) < target.Length)
            throw new InvalidDataException("The checkpoint is damaged: it ends too early.");
    }
}
