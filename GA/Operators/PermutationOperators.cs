using System.Buffers;

namespace GA;

/// <summary>
/// Operators for permutation genes: a <c>Span&lt;int&gt;</c> holding each of 0..n-1 exactly once. Initialisation and
/// every crossover produce a valid permutation from valid parents, in O(n) time and without managed allocations:
/// scratch memory is <c>stackalloc</c>ed for up to <see cref="StackLimit"/> items and borrowed from
/// <see cref="ArrayPool{T}.Shared"/> (and always returned) above that. The mutations live in <see cref="SequenceOperators"/>.
/// </summary>
/// <remarks>
/// The crossovers are alias-safe like <see cref="CrossoverOperators"/>: the child is built in scratch memory and copied
/// to <c>child</c> only when complete, so <c>child</c> may be the same memory as <c>a</c> or <c>b</c>. With a parent that
/// is not a valid permutation (duplicates or out-of-range values written through the span) the operator either throws
/// before it writes anything or produces an invalid child. It never writes out of bounds and never loops without end.
/// </remarks>
public static class PermutationOperators
{
    /// <summary>Genes up to this length use stack memory for scratch space; longer ones rent from the shared array pool.</summary>
    public const int StackLimit = 256;

    /// <summary>Writes a uniformly random permutation of 0..n-1 (Fisher-Yates).</summary>
    public static void Randomize(Span<int> genes, ref Rng rng)
    {
        for (int i = 0; i < genes.Length; i++) genes[i] = i;
        for (int i = genes.Length - 1; i > 0; i--)
        {
            int j = rng.NextInt(i + 1);
            (genes[i], genes[j]) = (genes[j], genes[i]);
        }
    }

    /// <summary>
    /// Order crossover (OX1): a random section of <paramref name="a"/> stays at its positions; the other positions, from the
    /// end of the section on and wrapping around, are filled with the remaining values in the order they appear in
    /// <paramref name="b"/> (also starting after the section).
    /// </summary>
    public static void OrderCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, ref Rng rng)
    {
        int n = Check(a, b, child);
        (int p, int q) = Cuts(n, ref rng);
        OrderCrossover(a, b, child, p, q);
    }

    /// <summary>
    /// Partially mapped crossover (PMX): a random section of <paramref name="a"/> stays at its positions; every other
    /// position takes the value of <paramref name="b"/>, replaced through the section's pairs (a[i] to b[i]) until it
    /// no longer repeats a value of the section.
    /// </summary>
    public static void PartiallyMappedCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, ref Rng rng)
    {
        int n = Check(a, b, child);
        (int p, int q) = Cuts(n, ref rng);
        PartiallyMappedCrossover(a, b, child, p, q);
    }

    /// <summary>
    /// Cycle crossover (CX): the positions fall into cycles (position i leads to the position where <paramref name="a"/>
    /// holds b[i]); the child takes whole cycles alternately from <paramref name="a"/> and <paramref name="b"/>, the first
    /// from a random parent. So every position of the child holds the value one of the parents has there.
    /// </summary>
    public static void CycleCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, ref Rng rng)
    {
        int n = Check(a, b, child);
        bool startWithA = n == 0 || (rng.NextUInt64() & 1) == 0;
        CycleCrossover(a, b, child, startWithA);
    }

    // ---- the algorithms, with the random choices (cuts, first parent) made by the caller -----------------

    /// <summary>OX1 with the section [p, q) of <paramref name="a"/> kept.</summary>
    internal static void OrderCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, int p, int q)
    {
        int n = CheckCuts(a, b, child, p, q);
        int[]? rented = null;
        try
        {
            Span<int> scratch = n <= StackLimit ? stackalloc int[2 * StackLimit] : Rent(2 * n, ref rented);
            scratch = scratch[..(2 * n)];
            scratch.Clear();
            Span<int> result = scratch[..n], used = scratch[n..]; // used[v] != 0: v is placed already

            for (int i = p; i < q; i++)
            {
                int v = a[i];
                result[i] = v;
                used[v] = 1; // an out-of-range value throws here, before anything was written to child
            }

            int need = n - (q - p), filled = 0;
            int read = q == n ? 0 : q, write = read;
            for (int k = 0; k < n; k++)
            {
                int v = b[read];
                if (++read == n) read = 0;
                if (used[v] != 0) continue;
                if (filled == need) throw Corrupt();
                used[v] = 1;
                result[write] = v;
                if (++write == n) write = 0;
                filled++;
            }
            if (filled != need) throw Corrupt();
            result.CopyTo(child);
        }
        finally
        {
            if (rented is not null) ArrayPool<int>.Shared.Return(rented);
        }
    }

    /// <summary>PMX with the section [p, q) of <paramref name="a"/> kept.</summary>
    internal static void PartiallyMappedCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, int p, int q)
    {
        int n = CheckCuts(a, b, child, p, q);
        int[]? rented = null;
        try
        {
            Span<int> scratch = n <= StackLimit ? stackalloc int[2 * StackLimit] : Rent(2 * n, ref rented);
            scratch = scratch[..(2 * n)];
            scratch.Clear();
            Span<int> result = scratch[..n], section = scratch[n..]; // section[v] = i + 1 when a[i] = v lies in [p, q), else 0

            for (int i = p; i < q; i++)
            {
                int v = a[i];
                result[i] = v;
                section[v] = i + 1; // an out-of-range value throws here, before anything was written to child
            }

            int length = q - p;
            for (int j = 0; j < n; j++)
            {
                if (j == p && q > p) { j = q - 1; continue; } // the section is already in place
                int v = b[j];
                // Follow v -> b[position of v in a's section] until it leaves the section. Chains are disjoint paths
                // (each value has one position in each parent), so the whole loop is O(n); the bound only stops
                // corrupt parents from cycling.
                for (int steps = 0; section[v] != 0; steps++)
                {
                    if (steps >= length) throw Corrupt();
                    v = b[section[v] - 1];
                }
                result[j] = v;
            }
            result.CopyTo(child);
        }
        finally
        {
            if (rented is not null) ArrayPool<int>.Shared.Return(rented);
        }
    }

    /// <summary>CX, taking the first cycle from <paramref name="a"/> when <paramref name="startWithA"/>, else from <paramref name="b"/>.</summary>
    internal static void CycleCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, bool startWithA)
    {
        int n = CheckCuts(a, b, child, 0, 0);
        int[]? rented = null;
        try
        {
            Span<int> scratch = n <= StackLimit ? stackalloc int[2 * StackLimit] : Rent(2 * n, ref rented);
            scratch = scratch[..(2 * n)];
            scratch.Clear();
            Span<int> result = scratch[..n], position = scratch[n..]; // position[v] = i + 1 when a[i] = v
            for (int i = 0; i < n; i++) position[a[i]] = i + 1;
            result.Fill(-1);

            bool fromA = startWithA;
            for (int i = 0; i < n; i++)
            {
                if (result[i] != -1) continue;
                var source = fromA ? a : b;
                int j = i;
                do
                {
                    if (result[j] != -1) throw Corrupt(); // each position belongs to exactly one cycle
                    result[j] = source[j];
                    j = position[b[j]] - 1;
                    if (j < 0) throw Corrupt();
                } while (j != i);
                fromA = !fromA;
            }
            result.CopyTo(child);
        }
        finally
        {
            if (rented is not null) ArrayPool<int>.Shared.Return(rented);
        }
    }

    // ---- helpers -----------------------------------------------------------------------------------------

    /// <summary>Borrows at least <paramref name="size"/> ints from the shared pool; the caller returns <paramref name="rented"/>.</summary>
    private static Span<int> Rent(int size, ref int[]? rented) => rented = ArrayPool<int>.Shared.Rent(size);

    private static (int P, int Q) Cuts(int n, ref Rng rng)
    {
        int p = rng.NextInt(n + 1), q = rng.NextInt(n + 1);
        return p <= q ? (p, q) : (q, p);
    }

    private static int Check(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child)
    {
        if (a.Length != b.Length || a.Length != child.Length)
            throw new ArgumentException("Both parents and the child must have the same length.");
        return a.Length;
    }

    private static int CheckCuts(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, int p, int q)
    {
        int n = Check(a, b, child);
        if (p < 0 || p > q || q > n) throw new ArgumentOutOfRangeException(nameof(q), "The cuts must satisfy 0 <= p <= q <= n.");
        return n;
    }

    private static InvalidOperationException Corrupt() =>
        new("A parent is not a permutation of 0..n-1 (duplicate or out-of-range values).");
}
