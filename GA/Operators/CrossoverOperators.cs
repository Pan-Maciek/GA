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
        // The vector paths live in their own method, so this one stays small (and inlinable) for short genes.
        if (Vector256.IsHardwareAccelerated && child.Length * Unsafe.SizeOf<T>() >= 32 && Unsafe.SizeOf<T>() is 1 or 2 or 4 or 8)
        {
            UniformWide(a, b, child, ref rng);
            return;
        }
        int i = 0;
        while (i < child.Length)
        {
            ulong mask = rng.NextUInt64();
            int end = Math.Min(child.Length, i + 64);
            for (; i < end; i++, mask >>= 1)
                child[i] = Pick(a[i], b[i], mask);
        }
    }

    /// <summary>
    /// <paramref name="x"/> if bit 0 of <paramref name="mask"/> is set, else <paramref name="y"/>. Values of 1, 2, 4 or 8 bytes
    /// are blended with a mask instead of a branch: the bit is random, so a branch mispredicts on half the elements.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Pick<T>(T x, T y, ulong mask)
        where T : unmanaged
    {
        if (Unsafe.SizeOf<T>() == 8)
        {
            ulong m = 0UL - (mask & 1);
            return Unsafe.BitCast<ulong, T>((Unsafe.BitCast<T, ulong>(x) & m) | (Unsafe.BitCast<T, ulong>(y) & ~m));
        }
        if (Unsafe.SizeOf<T>() == 4)
        {
            uint m = 0u - (uint)(mask & 1);
            return Unsafe.BitCast<uint, T>((Unsafe.BitCast<T, uint>(x) & m) | (Unsafe.BitCast<T, uint>(y) & ~m));
        }
        if (Unsafe.SizeOf<T>() == 2)
        {
            uint m = 0u - (uint)(mask & 1);
            return Unsafe.BitCast<ushort, T>((ushort)((Unsafe.BitCast<T, ushort>(x) & m) | (Unsafe.BitCast<T, ushort>(y) & ~m)));
        }
        if (Unsafe.SizeOf<T>() == 1)
        {
            uint m = 0u - (uint)(mask & 1);
            return Unsafe.BitCast<byte, T>((byte)((Unsafe.BitCast<T, byte>(x) & m) | (Unsafe.BitCast<T, byte>(y) & ~m)));
        }
        return (mask & 1) != 0 ? x : y;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UniformWide<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged
    {
        if (a.Length < child.Length || b.Length < child.Length)
        {
            // Trigger the standard IndexOutOfRangeException at the exact offending index if callers pass short parents.
            int i = 0;
            while (i < child.Length)
            {
                ulong mask = rng.NextUInt64();
                int end = Math.Min(child.Length, i + 64);
                for (; i < end; i++, mask >>= 1)
                    child[i] = Pick(a[i], b[i], mask);
            }
            return;
        }
        Rng r = rng;
        if (Unsafe.SizeOf<T>() == 8)
            Uniform64(MemoryMarshal.Cast<T, ulong>(a), MemoryMarshal.Cast<T, ulong>(b), MemoryMarshal.Cast<T, ulong>(child), ref r);
        else if (Unsafe.SizeOf<T>() == 4)
            Uniform32(MemoryMarshal.Cast<T, uint>(a), MemoryMarshal.Cast<T, uint>(b), MemoryMarshal.Cast<T, uint>(child), ref r);
        else if (Unsafe.SizeOf<T>() == 2)
            Uniform16(MemoryMarshal.Cast<T, ushort>(a), MemoryMarshal.Cast<T, ushort>(b), MemoryMarshal.Cast<T, ushort>(child), ref r);
        else
            Uniform8(MemoryMarshal.Cast<T, byte>(a), MemoryMarshal.Cast<T, byte>(b), MemoryMarshal.Cast<T, byte>(child), ref r);
        rng = r;
    }

    private static void Uniform64(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, ref Rng r)
    {
        var bits = Vector256.Create(1UL, 2UL, 4UL, 8UL);
        ref ulong ra = ref MemoryMarshal.GetReference(a);
        ref ulong rb = ref MemoryMarshal.GetReference(b);
        ref ulong rc = ref MemoryMarshal.GetReference(child);
        int i = 0, n = child.Length;
        while (i < n)
        {
            ulong mask = r.NextUInt64();
            int end = Math.Min(n, i + 64);
            for (; i <= end - 4; i += 4, mask >>= 4)
            {
                var sel = Vector256.Equals(Vector256.Create(mask) & bits, bits);
                var va = Vector256.LoadUnsafe(ref ra, (nuint)i);
                var vb = Vector256.LoadUnsafe(ref rb, (nuint)i);
                Vector256.ConditionalSelect(sel, va, vb).StoreUnsafe(ref rc, (nuint)i);
            }
            for (; i < end; i++, mask >>= 1)
                Unsafe.Add(ref rc, (nint)(uint)i) = Pick(Unsafe.Add(ref ra, (nint)(uint)i), Unsafe.Add(ref rb, (nint)(uint)i), mask);
        }
    }

    private static void Uniform32(ReadOnlySpan<uint> a, ReadOnlySpan<uint> b, Span<uint> child, ref Rng r)
    {
        var bits = Vector256.Create(1u, 2u, 4u, 8u, 16u, 32u, 64u, 128u);
        ref uint ra = ref MemoryMarshal.GetReference(a);
        ref uint rb = ref MemoryMarshal.GetReference(b);
        ref uint rc = ref MemoryMarshal.GetReference(child);
        int i = 0, n = child.Length;
        while (i < n)
        {
            ulong mask = r.NextUInt64();
            int end = Math.Min(n, i + 64);
            for (; i <= end - 8; i += 8, mask >>= 8)
            {
                var sel = Vector256.Equals(Vector256.Create((uint)mask) & bits, bits);
                var va = Vector256.LoadUnsafe(ref ra, (nuint)i);
                var vb = Vector256.LoadUnsafe(ref rb, (nuint)i);
                Vector256.ConditionalSelect(sel, va, vb).StoreUnsafe(ref rc, (nuint)i);
            }
            for (; i < end; i++, mask >>= 1)
                Unsafe.Add(ref rc, (nint)(uint)i) = Pick(Unsafe.Add(ref ra, (nint)(uint)i), Unsafe.Add(ref rb, (nint)(uint)i), mask);
        }
    }

    private static void Uniform16(ReadOnlySpan<ushort> a, ReadOnlySpan<ushort> b, Span<ushort> child, ref Rng r)
    {
        var bits = Vector256.Create((ushort)1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768);
        ref ushort ra = ref MemoryMarshal.GetReference(a);
        ref ushort rb = ref MemoryMarshal.GetReference(b);
        ref ushort rc = ref MemoryMarshal.GetReference(child);
        int i = 0, n = child.Length;
        while (i < n)
        {
            ulong mask = r.NextUInt64();
            int end = Math.Min(n, i + 64);
            for (; i <= end - 16; i += 16, mask >>= 16)
            {
                var sel = Vector256.Equals(Vector256.Create((ushort)mask) & bits, bits);
                var va = Vector256.LoadUnsafe(ref ra, (nuint)i);
                var vb = Vector256.LoadUnsafe(ref rb, (nuint)i);
                Vector256.ConditionalSelect(sel, va, vb).StoreUnsafe(ref rc, (nuint)i);
            }
            for (; i < end; i++, mask >>= 1)
                Unsafe.Add(ref rc, (nint)(uint)i) = Pick(Unsafe.Add(ref ra, (nint)(uint)i), Unsafe.Add(ref rb, (nint)(uint)i), mask);
        }
    }

    private static void Uniform8(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, Span<byte> child, ref Rng r)
    {
        var shuffle = Vector256.Create(
            (byte)0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1,
            2, 2, 2, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3);
        var bits = Vector256.Create(
            (byte)1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128,
            1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128);
        ref byte ra = ref MemoryMarshal.GetReference(a);
        ref byte rb = ref MemoryMarshal.GetReference(b);
        ref byte rc = ref MemoryMarshal.GetReference(child);
        int i = 0, n = child.Length;
        while (i < n)
        {
            ulong mask = r.NextUInt64();
            int end = Math.Min(n, i + 64);
            for (; i <= end - 32; i += 32, mask >>= 32)
            {
                var expanded = Vector256.Shuffle(Vector256.Create((uint)mask).AsByte(), shuffle);
                var sel = Vector256.Equals(expanded & bits, bits);
                var va = Vector256.LoadUnsafe(ref ra, (nuint)i);
                var vb = Vector256.LoadUnsafe(ref rb, (nuint)i);
                Vector256.ConditionalSelect(sel, va, vb).StoreUnsafe(ref rc, (nuint)i);
            }
            for (; i < end; i++, mask >>= 1)
                Unsafe.Add(ref rc, (nint)(uint)i) = Pick(Unsafe.Add(ref ra, (nint)(uint)i), Unsafe.Add(ref rb, (nint)(uint)i), mask);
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
        (int p, int q) = OrderedCuts(n, ref rng);
        a[..p].CopyTo(child[..p]);
        b[p..q].CopyTo(child[p..q]);
        a[q..n].CopyTo(child[q..]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static (int P, int Q) OrderedCuts(int n, ref Rng rng)
    {
        int p = rng.NextInt(n + 1), q = rng.NextInt(n + 1);
        return p <= q ? (p, q) : (q, p);
    }
}
