
namespace GA;

/// <summary>A fast, non-cryptographic 64-bit hash, the same on every run and machine.</summary>
internal static class RecordHash
{
    private const ulong P1 = 0x9E3779B97F4A7C15UL;
    private const ulong P2 = 0xBF58476D1CE4E5B9UL;
    private const ulong P3 = 0x94D049BB133111EBUL;
    private const ulong P4 = 0xD6E8FEB86659FD93UL;

    public static ulong Compute(ReadOnlySpan<byte> bytes, ulong seed = 0)
    {
        int len = bytes.Length;
        ref byte ptr = ref MemoryMarshal.GetReference(bytes);
        nint offset = 0;
        ulong h;

        if (len >= 32)
        {
            ulong v0 = seed + P1 + P2;
            ulong v1 = seed + P2;
            ulong v2 = seed;
            ulong v3 = seed - P1;
            nint limit = len - 32;
            do
            {
                v0 = Round(v0, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref ptr, offset)));
                v1 = Round(v1, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref ptr, offset + 8)));
                v2 = Round(v2, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref ptr, offset + 16)));
                v3 = Round(v3, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref ptr, offset + 24)));
                offset += 32;
            } while (offset <= limit);

            h = BitOperations.RotateLeft(v0, 1)
              + BitOperations.RotateLeft(v1, 7)
              + BitOperations.RotateLeft(v2, 12)
              + BitOperations.RotateLeft(v3, 18);
            h = MergeAccumulator(h, v0);
            h = MergeAccumulator(h, v1);
            h = MergeAccumulator(h, v2);
            h = MergeAccumulator(h, v3);
        }
        else
        {
            h = seed + P4;
        }

        h += (ulong)len;

        for (; offset <= len - 8; offset += 8)
        {
            ulong k1 = Round(0, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref ptr, offset)));
            h = BitOperations.RotateLeft(h ^ k1, 27) * P1 + P3;
        }
        if (offset <= len - 4)
        {
            h ^= Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref ptr, offset)) * P1;
            h = BitOperations.RotateLeft(h, 23) * P2 + P3;
            offset += 4;
        }
        for (; offset < len; offset++)
        {
            h ^= Unsafe.Add(ref ptr, offset) * P4;
            h = BitOperations.RotateLeft(h, 11) * P1;
        }

        h = (h ^ (h >> 33)) * P2;
        h = (h ^ (h >> 29)) * P3;
        return h ^ (h >> 32);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Round(ulong acc, ulong input)
        => BitOperations.RotateLeft(acc + input * P2, 31) * P1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MergeAccumulator(ulong h, ulong val)
        => (h ^ Round(0, val)) * P1 + P3;
}
