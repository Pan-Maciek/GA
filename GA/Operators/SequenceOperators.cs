namespace GA;

/// <summary>
/// Mutations that rearrange the items of a sequence: permutation genes and <c>Span&lt;T&gt;</c> genes with a sequence
/// mutation attribute. Each is applied at most once per call, with probability <c>rate</c>, at random positions;
/// for two or more items a swap, inversion or insertion always uses two distinct positions, so on distinct items it
/// changes the sequence. Items move whole (a struct item is never split) and nothing is allocated.
/// </summary>
/// <remarks>
/// They only rearrange existing values, so on ordinary genes new values come from crossover and initialisation.
/// </remarks>
public static class SequenceOperators
{
    /// <summary>With probability <paramref name="rate"/>, reverses the items between two distinct random positions.</summary>
    public static void Inversion<T>(Span<T> items, float rate, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2 || rng.NextDouble() >= rate) return;
        (int i, int j) = DistinctPair(items.Length, ref rng);
        items.Slice(i, j - i + 1).Reverse();
    }

    /// <summary>With probability <paramref name="rate"/>, exchanges the items at two distinct random positions.</summary>
    public static void Swap<T>(Span<T> items, float rate, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2 || rng.NextDouble() >= rate) return;
        (int i, int j) = DistinctPair(items.Length, ref rng);
        (items[i], items[j]) = (items[j], items[i]);
    }

    /// <summary>
    /// With probability <paramref name="rate"/>, removes the item at a random position and inserts it at a different
    /// one; the items in between shift by one.
    /// </summary>
    public static void Insertion<T>(Span<T> items, float rate, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2 || rng.NextDouble() >= rate) return;
        int from = rng.NextInt(items.Length);
        int to = rng.NextInt(items.Length - 1);
        if (to >= from) to++; // a different position
        Move(items, from, to);
    }

    /// <summary>
    /// With probability <paramref name="rate"/>, shuffles the items between two distinct random positions
    /// (Fisher-Yates). The shuffle may leave them unchanged by chance.
    /// </summary>
    public static void Scramble<T>(Span<T> items, float rate, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2 || rng.NextDouble() >= rate) return;
        (int i, int j) = DistinctPair(items.Length, ref rng);
        var segment = items.Slice(i, j - i + 1);
        for (int k = segment.Length - 1; k > 0; k--)
        {
            int r = rng.NextInt(k + 1);
            (segment[k], segment[r]) = (segment[r], segment[k]);
        }
    }

    /// <summary>Moves the item at <paramref name="from"/> to <paramref name="to"/>, shifting the items between by one.</summary>
    internal static void Move<T>(Span<T> items, int from, int to) where T : unmanaged
    {
        T item = items[from];
        if (from < to) items.Slice(from + 1, to - from).CopyTo(items.Slice(from)); // Span.CopyTo handles overlap
        else items.Slice(to, from - to).CopyTo(items.Slice(to + 1));
        items[to] = item;
    }

    /// <summary>Two distinct positions in [0, n), n >= 2, as (low, high).</summary>
    private static (int Low, int High) DistinctPair(int n, ref Rng rng)
    {
        int i = rng.NextInt(n), j = rng.NextInt(n - 1);
        if (j >= i) j++;
        return i < j ? (i, j) : (j, i);
    }
}
