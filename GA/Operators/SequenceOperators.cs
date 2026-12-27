namespace GA;

/// <summary>
/// Mutations that rearrange the items of a sequence: permutation genes and <c>Span&lt;T&gt;</c> genes with a sequence
/// mutation attribute. Each is applied at most once per call, with probability <c>rate</c>, at random positions;
/// for two or more items every mutation but the scramble uses distinct positions, so on distinct items it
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
        Inversion(items, ref rng);
    }

    /// <summary>Reverses the items between two distinct random positions unconditionally. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Inversion<T>(Span<T> items, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2) return;
        (int i, int j) = DistinctPair(items.Length, ref rng);
        items.Slice(i, j - i + 1).Reverse();
    }

    /// <summary>With probability <paramref name="rate"/>, exchanges the items at two distinct random positions.</summary>
    public static void Swap<T>(Span<T> items, float rate, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2 || rng.NextDouble() >= rate) return;
        Swap(items, ref rng);
    }

    /// <summary>Exchanges the items at two distinct random positions unconditionally. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Swap<T>(Span<T> items, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2) return;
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
        Insertion(items, ref rng);
    }

    /// <summary>Removes one random item and inserts it at a different position unconditionally. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Insertion<T>(Span<T> items, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2) return;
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
        Scramble(items, ref rng);
    }

    /// <summary>Shuffles the items between two distinct random positions unconditionally. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Scramble<T>(Span<T> items, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2) return;
        Rng r = rng;
        (int i, int j) = DistinctPair(items.Length, ref r);
        var segment = items.Slice(i, j - i + 1);
        for (int k = segment.Length - 1; k > 0; k--)
        {
            int pick = r.NextInt(k + 1);
            (segment[k], segment[pick]) = (segment[pick], segment[k]);
        }
        rng = r;
    }

    /// <summary>
    /// With probability <paramref name="rate"/>, moves a random section to another place, keeping its order. Moving a
    /// section exchanges it with the items it passes, so this picks three distinct cuts and exchanges the two sections between them.
    /// </summary>
    public static void Displacement<T>(Span<T> items, float rate, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2 || rng.NextDouble() >= rate) return;
        Displacement(items, ref rng);
    }

    /// <summary>Moves a random section to another place unconditionally. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Displacement<T>(Span<T> items, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2) return;
        (int low, int high) = DistinctPair(items.Length + 1, ref rng); // cuts lie in [0, n]
        int cut = rng.NextInt(items.Length - 1);
        if (cut >= low) cut++;
        if (cut >= high) cut++;
        if (cut < low) (cut, low) = (low, cut);
        else if (cut > high) (cut, high) = (high, cut);
        // Reversing each section and then both together exchanges them without extra memory.
        items[low..cut].Reverse();
        items[cut..high].Reverse();
        items[low..high].Reverse();
    }

    /// <summary>
    /// With probability <paramref name="rate"/>, moves a section of one to three items (fewer than all) to a different
    /// place, reversed half of the time.
    /// </summary>
    public static void OrOpt<T>(Span<T> items, float rate, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2 || rng.NextDouble() >= rate) return;
        OrOpt(items, ref rng);
    }

    /// <summary>Moves a random 1..3-item section to another place unconditionally. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void OrOpt<T>(Span<T> items, ref Rng rng) where T : unmanaged
    {
        if (items.Length < 2) return;
        int length = 1 + rng.NextInt(Math.Min(3, items.Length - 1));
        int places = items.Length - length + 1;
        int from = rng.NextInt(places), to = rng.NextInt(places - 1);
        if (to >= from) to++; // a different place
        bool reverse = (rng.NextUInt64() & 1) != 0;

        // Reversing the section, the items it passes and then both together exchanges them without extra memory.
        // Without the first step the section ends up reversed.
        if (!reverse) items.Slice(from, length).Reverse();
        if (from < to)
        {
            items.Slice(from + length, to - from).Reverse();
            items.Slice(from, to - from + length).Reverse();
        }
        else
        {
            items.Slice(to, from - to).Reverse();
            items.Slice(to, from - to + length).Reverse();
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
