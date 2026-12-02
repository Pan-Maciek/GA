namespace GA;

/// <summary>Type-agnostic crossover operators that only move values around.</summary>
/// <remarks>
/// All of them are alias-safe: <c>child</c> may be the same memory as <c>a</c> or <c>b</c>.
/// </remarks>
public static class CrossoverOperators
{
    public static void Uniform<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged
    {
        int i = 0;
        while (i < child.Length)
        {
            ulong mask = rng.NextUInt64();
            int end = Math.Min(child.Length, i + 64);
            for (; i < end; i++, mask >>= 1)
                child[i] = (mask & 1) != 0 ? a[i] : b[i];
        }
    }

    public static void SinglePoint<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged
    {
        int n = child.Length;
        int cut = rng.NextInt(n + 1);
        // Each region of child is read from the same indices of one parent only.
        a[..cut].CopyTo(child[..cut]);
        b[cut..n].CopyTo(child[cut..]);
    }

    public static void TwoPoint<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged
    {
        int n = child.Length;
        int p = rng.NextInt(n + 1), q = rng.NextInt(n + 1);
        if (p > q) (p, q) = (q, p);
        a[..p].CopyTo(child[..p]);
        b[p..q].CopyTo(child[p..q]);
        a[q..n].CopyTo(child[q..]);
    }
}
