
namespace GA;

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
