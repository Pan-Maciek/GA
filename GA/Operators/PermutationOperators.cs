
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
        SelectionMath.Shuffle(genes, ref rng);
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

    /// <summary>
    /// Position-based crossover (POS): each position keeps the value of <paramref name="a"/> with probability 1/2; the
    /// remaining values fill the other positions from left to right in the order of <paramref name="b"/>. The same
    /// distribution of children as order-based crossover (OX2).
    /// </summary>
    [SkipLocalsInit]
    public static void PositionBasedCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, ref Rng rng)
    {
        int n = Check(a, b, child);
        using var resultScratch = new Scratch<int>(n <= StackLimit ? stackalloc int[n] : default, n);
        using var usedScratch = new Scratch<byte>(n <= StackLimit * 4 ? stackalloc byte[n] : default, n, clear: true);
        Span<int> result = resultScratch.Span;
        Span<byte> used = usedScratch.Span; // used[v] != 0: v is placed already

        Rng r = rng;
        ulong bits = 0;
        for (int i = 0; i < n; i++, bits >>= 1)
        {
            if ((i & 63) == 0) bits = r.NextUInt64();
            if ((bits & 1) == 0)
            {
                result[i] = -1;
                continue;
            }
            int v = a[i];
            result[i] = v;
            used[v] = 1; // an out-of-range value throws here, before anything was written to child
        }
        rng = r;

        int read = 0;
        for (int i = 0; i < n; i++)
        {
            if (result[i] != -1) continue;
            while (read < n && used[b[read]] != 0) read++;
            if (read == n) throw Corrupt();
            used[result[i] = b[read++]] = 1;
        }
        result.CopyTo(child);
    }

    /// <summary>
    /// Alternating-position crossover (AP): reads the values of the parents in turn, starting with a random parent, and
    /// appends each one the child does not have yet.
    /// </summary>
    public static void AlternatingPositionCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, ref Rng rng)
    {
        Check(a, b, child);
        if ((rng.NextUInt64() & 1) == 0) AlternatingPositionCrossover(a, b, child);
        else AlternatingPositionCrossover(b, a, child);
    }

    /// <summary>
    /// Edge recombination crossover (ERX) for closed tours. Starts at a[0] and goes on to an unvisited neighbour of the
    /// current value: one that is its neighbour in both parents if there is one, else the one with the fewest unvisited
    /// neighbours itself (ties at random). Without an unvisited neighbour it continues at a random unvisited value.
    /// Parents that are the same tour, in either direction, give <paramref name="a"/> itself.
    /// </summary>
    [SkipLocalsInit]
    public static void EdgeRecombinationCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, ref Rng rng)
    {
        int n = Check(a, b, child);
        if (n == 0) return;
        using var scratch = new Scratch<int>(n <= StackLimit ? stackalloc int[7 * n] : default, 7 * n);
        Span<int> result = scratch.Span[..n];
        Span<int> open = scratch.Span.Slice(n, n);      // open[..remaining]: the unvisited values
        Span<int> place = scratch.Span.Slice(2 * n, n); // place[v]: index of v in open, -1 once visited
        Span<int> edges = scratch.Span[(3 * n)..];      // edges[4v..]: next and previous value in a, then in b, each + 1
        edges.Clear();                                  // result, open and place are completely overwritten below
        AddEdges(a, edges, 0);
        AddEdges(b, edges, 2);
        for (int v = 0; v < n; v++) open[v] = place[v] = v;

        Rng r = rng;
        int current = a[0], remaining = n;
        for (int i = 0; ; i++)
        {
            result[i] = current;
            int last = open[--remaining], hole = place[current];
            open[hole] = last;
            place[last] = hole;
            place[current] = -1;
            if (remaining == 0) break;

            var near = edges.Slice(4 * current, 4);
            int next = -1, fewest = int.MaxValue, ties = 0;
            for (int k = 0; k < 4; k++)
            {
                int candidate = near[k] - 1;
                if (place[candidate] < 0) continue;
                if (k < 2 && (near[k] == near[2] || near[k] == near[3]))
                {
                    next = candidate;
                    break;
                }
                int count = OpenNeighbours(edges.Slice(4 * candidate, 4), place);
                if (count < fewest) (next, fewest, ties) = (candidate, count, 1);
                else if (count == fewest && r.NextInt(++ties) == 0) next = candidate;
            }
            current = next >= 0 ? next : open[r.NextInt(remaining)];
        }
        rng = r;
        result.CopyTo(child);
    }

    // ---- the algorithms, with the random choices (cuts, first parent) made by the caller -----------------

    /// <summary>OX1 with the section [p, q) of <paramref name="a"/> kept.</summary>
    [SkipLocalsInit]
    internal static void OrderCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, int p, int q)
    {
        int n = CheckCuts(a, b, child, p, q);
        using var resultScratch = new Scratch<int>(n <= StackLimit ? stackalloc int[n] : default, n);
        using var usedScratch = new Scratch<byte>(n <= StackLimit * 4 ? stackalloc byte[n] : default, n, clear: true);
        Span<int> result = resultScratch.Span;
        Span<byte> used = usedScratch.Span; // used[v] != 0: v is placed already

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

    /// <summary>PMX with the section [p, q) of <paramref name="a"/> kept.</summary>
    [SkipLocalsInit]
    internal static void PartiallyMappedCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, int p, int q)
    {
        int n = CheckCuts(a, b, child, p, q);
        using var scratch = new Scratch<int>(n <= StackLimit ? stackalloc int[2 * n] : default, 2 * n);
        Span<int> result = scratch.Span[..n], section = scratch.Span[n..]; // section[v] = i + 1 when a[i] = v lies in [p, q), else 0
        section.Clear(); // result is written at every index below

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

    /// <summary>CX, taking the first cycle from <paramref name="a"/> when <paramref name="startWithA"/>, else from <paramref name="b"/>.</summary>
    [SkipLocalsInit]
    internal static void CycleCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, bool startWithA)
    {
        int n = CheckCuts(a, b, child, 0, 0);
        using var scratch = new Scratch<int>(n <= StackLimit ? stackalloc int[2 * n] : default, 2 * n);
        Span<int> result = scratch.Span[..n], position = scratch.Span[n..]; // position[v] = i + 1 when a[i] = v
        position.Clear();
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

    /// <summary>AP, taking the first value from <paramref name="a"/>.</summary>
    [SkipLocalsInit]
    internal static void AlternatingPositionCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child)
    {
        int n = Check(a, b, child);
        using var resultScratch = new Scratch<int>(n <= StackLimit ? stackalloc int[n] : default, n);
        using var usedScratch = new Scratch<byte>(n <= StackLimit * 4 ? stackalloc byte[n] : default, n, clear: true);
        Span<int> result = resultScratch.Span;
        Span<byte> used = usedScratch.Span; // used[v] != 0: v is placed already
        int filled = 0;
        for (int i = 0; i < n && filled < n; i++)
        {
            int v = a[i];
            if (used[v] == 0) { used[v] = 1; result[filled++] = v; }
            v = b[i];
            if (used[v] == 0) { used[v] = 1; result[filled++] = v; }
        }
        if (filled != n) throw Corrupt();
        result.CopyTo(child);
    }

    // ---- helpers -----------------------------------------------------------------------------------------

    private static (int P, int Q) Cuts(int n, ref Rng rng) => CrossoverOperators.OrderedCuts(n, ref rng);

    /// <summary>Stores both neighbours of every value (+ 1) at <paramref name="offset"/> of its four slots; rejects anything but a permutation.</summary>
    private static void AddEdges(ReadOnlySpan<int> tour, Span<int> edges, int offset)
    {
        int n = tour.Length;
        for (int i = 0; i < n; i++)
        {
            int v = tour[i];
            if ((uint)v >= (uint)n || edges[4 * v + offset] != 0) throw Corrupt();
            edges[4 * v + offset] = tour[i + 1 == n ? 0 : i + 1] + 1;
            edges[4 * v + offset + 1] = tour[i == 0 ? n - 1 : i - 1] + 1;
        }
    }

    /// <summary>Number of distinct unvisited values among the four neighbours.</summary>
    private static int OpenNeighbours(ReadOnlySpan<int> near, ReadOnlySpan<int> place)
    {
        int n0 = near[0], n1 = near[1], n2 = near[2], n3 = near[3];
        int count = 0;
        if (place[n0 - 1] >= 0) count++;
        if (n1 != n0 && place[n1 - 1] >= 0) count++;
        if (n2 != n0 && n2 != n1 && place[n2 - 1] >= 0) count++;
        if (n3 != n0 && n3 != n1 && n3 != n2 && place[n3 - 1] >= 0) count++;
        return count;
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

    private const int ThreadCacheLimit = 4096 * 7;

    private static class TlsScratch<T> where T : unmanaged
    {
        [ThreadStatic] public static T[]? Buffer;
    }

    /// <summary>
    /// Scratch memory: the caller's stack buffer when large enough, else a thread-local cache up to
    /// <see cref="ThreadCacheLimit"/>, else borrowed from <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    private readonly ref struct Scratch<T> where T : unmanaged
    {
        private readonly T[]? _rented;

        public Scratch(Span<T> stack, int size, bool clear = false)
        {
            if (size <= stack.Length)
            {
                Span = stack[..size];
            }
            else if (size <= ThreadCacheLimit)
            {
                var buf = TlsScratch<T>.Buffer;
                if (buf is null || buf.Length < size) TlsScratch<T>.Buffer = buf = new T[size];
                Span = buf.AsSpan(0, size);
            }
            else
            {
                _rented = ArrayPool<T>.Shared.Rent(size);
                Span = _rented.AsSpan(0, size);
            }
            if (clear) Span.Clear();
        }

        public Span<T> Span { get; }

        public void Dispose()
        {
            if (_rented is not null) ArrayPool<T>.Shared.Return(_rented);
        }
    }
}
