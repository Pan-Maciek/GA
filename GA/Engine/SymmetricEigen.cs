namespace GA;

/// <summary>
/// Eigenvalues and eigenvectors of a symmetric matrix: Householder tridiagonalization, then implicit QL (the EISPACK
/// routines tred2 and tql2, as in the public domain JAMA library). Allocates nothing.
/// </summary>
/// <remarks>
/// Matrices are stored by rows. The routines work on whole columns of the eigenvector matrix, so here that matrix is
/// transposed: every eigenvector is a contiguous row.
/// </remarks>
internal static class SymmetricEigen
{
    private const int MaxIterations = 60; // per eigenvalue; 30 is already unusual

    /// <param name="v">In: the symmetric n × n matrix. Out: eigenvector i (length 1) in row i.</param>
    /// <param name="values">Out: eigenvalue i, in no particular order.</param>
    /// <param name="scratch">n numbers.</param>
    /// <param name="n">The number of rows.</param>
    /// <returns>False when the matrix has values that are not finite or the iteration does not converge; the results are then unusable.</returns>
    public static bool Decompose(double[] v, double[] values, double[] scratch, int n)
    {
        for (int i = 0; i < n * n; i++)
            if (!double.IsFinite(v[i])) return false;
        Tridiagonalize(v, values, scratch, n);
        return Diagonalize(v, values, scratch, n);
    }

    private static Span<double> Row(double[] v, int n, int row, int count) => v.AsSpan(row * n, count);

    private static void Tridiagonalize(double[] v, double[] d, double[] e, int n)
    {
        for (int j = 0; j < n; j++) d[j] = v[j * n + n - 1];
        for (int i = n - 1; i > 0; i--)
        {
            double scale = 0, h = 0;
            for (int k = 0; k < i; k++) scale += Math.Abs(d[k]);
            if (scale == 0)
            {
                e[i] = d[i - 1];
                for (int j = 0; j < i; j++)
                {
                    d[j] = v[j * n + i - 1];
                    v[j * n + i] = 0;
                    v[i * n + j] = 0;
                }
            }
            else
            {
                // Generate the Householder vector.
                for (int k = 0; k < i; k++)
                {
                    d[k] /= scale;
                    h += d[k] * d[k];
                }
                double f = d[i - 1], g = Math.Sqrt(h);
                if (f > 0) g = -g;
                e[i] = scale * g;
                h -= f * g;
                d[i - 1] = f - g;
                Array.Clear(e, 0, i);

                // Apply the similarity transformation to the remaining columns.
                for (int j = 0; j < i; j++)
                {
                    f = d[j];
                    v[i * n + j] = f;
                    var column = Row(v, n, j, i);
                    var rest = column[(j + 1)..];
                    e[j] += column[j] * f + VectorMath.Dot(rest, d.AsSpan(j + 1, rest.Length));
                    VectorMath.AddScaled(e.AsSpan(j + 1, rest.Length), rest, f);
                }
                f = 0;
                for (int j = 0; j < i; j++)
                {
                    e[j] /= h;
                    f += e[j] * d[j];
                }
                double hh = f / (h + h);
                for (int j = 0; j < i; j++) e[j] -= hh * d[j];
                for (int j = 0; j < i; j++)
                {
                    f = d[j];
                    g = e[j];
                    var column = Row(v, n, j, i)[j..];
                    VectorMath.AddScaled(column, e.AsSpan(j, column.Length), -f, d.AsSpan(j, column.Length), -g);
                    d[j] = v[j * n + i - 1];
                    v[j * n + i] = 0;
                }
            }
            d[i] = h;
        }

        // Accumulate the transformations.
        for (int i = 0; i < n - 1; i++)
        {
            v[i * n + n - 1] = v[i * n + i];
            v[i * n + i] = 1;
            double h = d[i + 1];
            if (h != 0)
            {
                var next = Row(v, n, i + 1, i + 1);
                for (int k = 0; k <= i; k++) d[k] = next[k] / h;
                for (int j = 0; j <= i; j++)
                {
                    var column = Row(v, n, j, i + 1);
                    VectorMath.AddScaled(column, d.AsSpan(0, i + 1), -VectorMath.Dot(next, column));
                }
            }
            Row(v, n, i + 1, i + 1).Clear();
        }
        for (int j = 0; j < n; j++)
        {
            d[j] = v[j * n + n - 1];
            v[j * n + n - 1] = 0;
        }
        v[n * n - 1] = 1;
        e[0] = 0;
    }

    private static bool Diagonalize(double[] v, double[] d, double[] e, int n)
    {
        for (int i = 1; i < n; i++) e[i - 1] = e[i];
        e[n - 1] = 0;
        double f = 0, largest = 0;
        for (int l = 0; l < n; l++)
        {
            // Find a small subdiagonal element. e[n - 1] is 0, so there is one.
            largest = Math.Max(largest, Math.Abs(d[l]) + Math.Abs(e[l]));
            double tiny = Math.ScaleB(largest, -52);
            int m = l;
            while (m < n - 1 && Math.Abs(e[m]) > tiny) m++;
            if (m > l)
            {
                int iterations = 0;
                do
                {
                    if (++iterations > MaxIterations) return false;
                    // The implicit shift.
                    double g = d[l], p = (d[l + 1] - g) / (2 * e[l]), r = Hypotenuse(p, 1);
                    if (p < 0) r = -r;
                    d[l] = e[l] / (p + r);
                    d[l + 1] = e[l] * (p + r);
                    double dl1 = d[l + 1], h = g - d[l];
                    for (int i = l + 2; i < n; i++) d[i] -= h;
                    f += h;

                    // The implicit QL transformation.
                    p = d[m];
                    double c = 1, c2 = 1, c3 = 1, el1 = e[l + 1], s = 0, s2 = 0;
                    for (int i = m - 1; i >= l; i--)
                    {
                        c3 = c2;
                        c2 = c;
                        s2 = s;
                        g = c * e[i];
                        h = c * p;
                        r = Hypotenuse(p, e[i]);
                        e[i + 1] = s * r;
                        s = e[i] / r;
                        c = p / r;
                        p = c * d[i] - s * g;
                        d[i + 1] = h + s * (c * g + s * d[i]);
                        VectorMath.Rotate(Row(v, n, i, n), Row(v, n, i + 1, n), c, s);
                    }
                    p = -s * s2 * c3 * el1 * e[l] / dl1;
                    e[l] = s * p;
                    d[l] = c * p;
                }
                while (Math.Abs(e[l]) > tiny);
            }
            d[l] += f;
            e[l] = 0;
        }
        return true;
    }

    private static double Hypotenuse(double a, double b)
    {
        a = Math.Abs(a);
        b = Math.Abs(b);
        if (a < b) (a, b) = (b, a);
        if (a == 0) return 0;
        double r = b / a;
        return a * Math.Sqrt(1 + r * r);
    }
}

/// <summary>Vector kernels on spans of the same length.</summary>
internal static class VectorMath
{
    /// <summary><paramref name="target"/> += <paramref name="scale"/> * <paramref name="source"/>.</summary>
    public static void AddScaled(Span<double> target, ReadOnlySpan<double> source, double scale)
    {
        source = source[..target.Length];
        int i = 0, width = Vector<double>.Count;
        ref double t = ref MemoryMarshal.GetReference(target);
        ref double s = ref MemoryMarshal.GetReference(source);
        var factor = new Vector<double>(scale);
        for (; i <= target.Length - width; i += width)
            (Vector.LoadUnsafe(ref t, (nuint)i) + factor * Vector.LoadUnsafe(ref s, (nuint)i)).StoreUnsafe(ref t, (nuint)i);
        for (; i < target.Length; i++) target[i] += scale * source[i];
    }

    /// <summary><paramref name="target"/> += <paramref name="scaleA"/> * <paramref name="a"/> + <paramref name="scaleB"/> * <paramref name="b"/>.</summary>
    public static void AddScaled(Span<double> target, ReadOnlySpan<double> a, double scaleA, ReadOnlySpan<double> b, double scaleB)
    {
        a = a[..target.Length];
        b = b[..target.Length];
        int i = 0, width = Vector<double>.Count;
        ref double t = ref MemoryMarshal.GetReference(target);
        ref double ra = ref MemoryMarshal.GetReference(a);
        ref double rb = ref MemoryMarshal.GetReference(b);
        Vector<double> va = new(scaleA), vb = new(scaleB);
        for (; i <= target.Length - width; i += width)
        {
            var sum = va * Vector.LoadUnsafe(ref ra, (nuint)i) + vb * Vector.LoadUnsafe(ref rb, (nuint)i);
            (Vector.LoadUnsafe(ref t, (nuint)i) + sum).StoreUnsafe(ref t, (nuint)i);
        }
        for (; i < target.Length; i++) target[i] += scaleA * a[i] + scaleB * b[i];
    }

    public static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        b = b[..a.Length];
        int i = 0, width = Vector<double>.Count;
        ref double ra = ref MemoryMarshal.GetReference(a);
        ref double rb = ref MemoryMarshal.GetReference(b);
        var sums = Vector<double>.Zero;
        for (; i <= a.Length - width; i += width)
            sums += Vector.LoadUnsafe(ref ra, (nuint)i) * Vector.LoadUnsafe(ref rb, (nuint)i);
        double sum = Vector.Sum(sums);
        for (; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    /// <summary>(low, high) = (c * low - s * high, s * low + c * high).</summary>
    public static void Rotate(Span<double> low, Span<double> high, double c, double s)
    {
        high = high[..low.Length];
        int i = 0, width = Vector<double>.Count;
        ref double rl = ref MemoryMarshal.GetReference(low);
        ref double rh = ref MemoryMarshal.GetReference(high);
        Vector<double> vc = new(c), vs = new(s);
        for (; i <= low.Length - width; i += width)
        {
            Vector<double> a = Vector.LoadUnsafe(ref rl, (nuint)i), b = Vector.LoadUnsafe(ref rh, (nuint)i);
            (vc * a - vs * b).StoreUnsafe(ref rl, (nuint)i);
            (vs * a + vc * b).StoreUnsafe(ref rh, (nuint)i);
        }
        for (; i < low.Length; i++)
        {
            double a = low[i], b = high[i];
            low[i] = c * a - s * b;
            high[i] = s * a + c * b;
        }
    }
}
