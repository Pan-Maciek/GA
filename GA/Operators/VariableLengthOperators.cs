namespace GA;

/// <summary>
/// Operators of variable-length <c>Span</c> genes (<c>[Gene(MaxLength = n)]</c>). Each takes the gene's whole capacity
/// (<c>MaxLength</c> items) where it writes, and keeps the invariant that items at positions &gt;= length are zero.
/// Items move whole, and nothing is allocated.
/// </summary>
public static class VariableLengthOperators
{
    /// <summary>
    /// Cut-and-splice: the child is <c>a[..i]</c> followed by <c>b[j..]</c>, with <c>i</c> uniform in [0, a.Length] and
    /// <c>j</c> uniform among the cuts that keep the length in [<paramref name="minLength"/>, child.Length]. Returns the child's length.
    /// </summary>
    /// <param name="child">The child's whole capacity; its tail is cleared.</param>
    /// <remarks>Alias-safe: <paramref name="child"/> may be the same memory as <paramref name="a"/> or <paramref name="b"/>.</remarks>
    public static int CutAndSplice<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, int minLength, ref Rng rng)
        where T : unmanaged
    {
        int la = a.Length, lb = b.Length, max = child.Length;
        int i = rng.NextInt(la + 1);
        // The length i + lb - j must lie in [min, max]. For parents in range neither bound can cross the other.
        int low = Math.Max(0, i + lb - max), high = Math.Min(lb, i + lb - minLength);
        int j = high <= low ? low : low + rng.NextInt(high - low + 1);
        int length = i + lb - j;
        // b's part first: when the child is b, its part only moves; a's part never overlaps b's in the child.
        b[j..].CopyTo(child[i..]);
        a[..i].CopyTo(child);
        child[length..].Clear();
        return length;
    }

    /// <summary>
    /// The part of an aligned crossover that is not bred: the child gets the length of a random parent P, and the items of P
    /// past the common prefix. Returns the length of the common prefix, which the caller breeds as on a fixed gene.
    /// </summary>
    /// <param name="child">The child's whole capacity; its tail is cleared.</param>
    /// <param name="childLength">Set to the child's new length.</param>
    public static int Align<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref int childLength, ref Rng rng)
        where T : unmanaged
    {
        ReadOnlySpan<T> parent = (rng.NextUInt64() & 1) == 0 ? a : b;
        int common = Math.Min(a.Length, b.Length);
        parent[common..].CopyTo(child[common..]);
        child[parent.Length..].Clear();
        childLength = parent.Length;
        return common;
    }

    /// <summary>
    /// Makes room for one item at a uniformly random position in [0, length], shifting the later items right, and returns
    /// the position. The new item is zero: the caller writes it. The gene must be shorter than its capacity.
    /// </summary>
    public static int Insert<T>(Span<T> items, ref int length, ref Rng rng) where T : unmanaged
    {
        int at = rng.NextInt(length + 1);
        items[at..length].CopyTo(items[(at + 1)..]); // Span.CopyTo handles the overlap
        items[at] = default;
        length++;
        return at;
    }

    /// <summary>Removes the item at a uniformly random position, shifting the later items left and clearing the freed slot.</summary>
    public static void Delete<T>(Span<T> items, ref int length, ref Rng rng) where T : unmanaged
    {
        int at = rng.NextInt(length);
        items[(at + 1)..length].CopyTo(items[at..]);
        length--;
        items[length] = default;
    }

    /// <summary>
    /// Sets the length of a gene: clears the items that a shorter length drops. A longer length exposes zero items, which the
    /// caller is expected to write.
    /// </summary>
    public static void SetLength<T>(Span<T> items, ref int length, int value) where T : unmanaged
    {
        if (value < length) items[value..length].Clear();
        length = value;
    }
}
