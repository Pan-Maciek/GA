namespace GA;

/// <summary>Non-generic building blocks of the selection methods. None of them allocates.</summary>
internal static class SelectionMath
{
    /// <summary>
    /// Deb's feasibility rules: lower total violation wins; equal violation (e.g. both feasible) falls back to the score.
    /// Without constraints every violation is 0, so this is a plain score comparison.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Better(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, int a, int b)
    {
        double va = violations[a], vb = violations[b];
        return va != vb ? va < vb : scores[a] > scores[b];
    }

    /// <summary>Fills <paramref name="wheel"/> with the cumulative weights of <paramref name="weighting"/>; the last entry is the (always positive) total.</summary>
    public static void BuildWheel(IWeighting weighting, in SelectionContext population, double[] wheel)
    {
        Array.Clear(wheel);
        weighting.Fill(in population, wheel);
        double total = 0;
        for (int i = 0; i < wheel.Length; i++)
        {
            if (wheel[i] > 0) total += wheel[i]; // false for NaN
            wheel[i] = total;
        }
        if (!double.IsFinite(total)) throw new InvalidOperationException($"The sum of the weights of {weighting.GetType().Name} is not finite.");
        if (total > 0) return;
        for (int i = 0; i < wheel.Length; i++) wheel[i] = i + 1; // nothing to tell individuals apart
    }

    /// <summary>Weights that grow linearly with the score.</summary>
    /// <remarks>
    /// Scores are scaled to [0, 1] between the worst and the best or, with <paramref name="deviations"/>, so that the mean is 1 and that
    /// many standard deviations below it 0. When violations differ, with f the infeasible fraction of the population, feasible
    /// individuals weigh f + scaled score and infeasible ones f * closeness to feasibility. No infeasible individual outweighs a
    /// feasible one, and the weights change smoothly as f goes to 0.
    /// </remarks>
    public static void FillByScore(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, Span<double> weights, double? deviations)
        => FillByScore(scores, violations, constrained: true, weights, deviations);

    public static void FillByScore(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, bool constrained, Span<double> weights, double? deviations)
    {
        int n = scores.Length;
        double minViolation = 0, maxViolation = 0; // max over finite values
        bool mixed = false;
        int infeasible = 0;
        if (constrained)
        {
            minViolation = double.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                double v = violations[i];
                if (v != violations[0]) mixed = true;
                if (v > 0) infeasible++;
                if (v < minViolation) minViolation = v;
                if (v > maxViolation && double.IsFinite(v)) maxViolation = v;
            }
        }

        // Equal violations everywhere: only the scores matter.
        double f = mixed ? (double)infeasible / n : 0;
        double min = double.PositiveInfinity, max = double.NegativeInfinity; // over finite scores
        bool anyInfinite = false;
        if (!mixed)
        {
            for (int i = 0; i < n; i++)
            {
                double s = scores[i];
                if (double.IsPositiveInfinity(s)) anyInfinite = true;
                if (!double.IsFinite(s)) continue;
                if (s < min) min = s;
                if (s > max) max = s;
            }
        }
        else
        {
            for (int i = 0; i < n; i++)
            {
                if (violations[i] > 0) continue;
                double s = scores[i];
                if (double.IsPositiveInfinity(s)) anyInfinite = true;
                if (!double.IsFinite(s)) continue;
                if (s < min) min = s;
                if (s > max) max = s;
            }
        }
        // Halved so that the range of two huge scores does not overflow.
        double range = max * 0.5 - min * 0.5;
        double violationRange = maxViolation - minViolation;

        // weight = offset + slope * (score scaled to [0, 1])
        double offset = 0, slope = 1;
        if (deviations is double limit && range > 0)
        {
            double sum = 0, squares = 0;
            int count = 0;
            double halfMin = min * 0.5, invRange = 1.0 / range;
            for (int i = 0; i < n; i++)
            {
                if ((mixed && violations[i] > 0) || !double.IsFinite(scores[i])) continue;
                double x = (scores[i] * 0.5 - halfMin) * invRange;
                sum += x;
                squares += x * x;
                count++;
            }
            double mean = sum / count;
            slope = 1 / (limit * Math.Sqrt(Math.Max(squares / count - mean * mean, double.Epsilon)));
            offset = 1 - mean * slope;
        }

        if (!mixed && !anyInfinite && range > 0)
        {
            double halfMin = min * 0.5;
            double scale = slope / range;
            int i = 0;
            if (Vector.IsHardwareAccelerated && n >= Vector<double>.Count * 2)
            {
                int width = Vector<double>.Count;
                var vHalf = new Vector<double>(0.5);
                var vHalfMin = new Vector<double>(halfMin);
                var vScale = new Vector<double>(scale);
                var vOffset = new Vector<double>(f + offset);
                var vZero = Vector<double>.Zero;
                for (; i <= n - width; i += width)
                {
                    var s = new Vector<double>(scores.Slice(i, width));
                    var finite = Vector.Equals(s - s, vZero); // true iff s is finite (neither Inf nor NaN)
                    var w = Vector.Max(vZero, vOffset + (s * vHalf - vHalfMin) * vScale);
                    Vector.ConditionalSelect(finite, w, vZero).CopyTo(weights.Slice(i, width));
                }
            }
            for (; i < n; i++)
            {
                double s = scores[i];
                weights[i] = !double.IsFinite(s) ? 0 : Math.Max(0, offset + (s * 0.5 - halfMin) * scale);
            }
            return;
        }

        for (int i = 0; i < n; i++)
        {
            double s = scores[i];
            if (mixed && violations[i] > 0)
            {
                double v = violations[i];
                weights[i] = !double.IsFinite(v) ? 0
                    : violationRange > 0 ? f * ((maxViolation - v) / violationRange)
                    : f;
            }
            else
            {
                weights[i] = f + (anyInfinite ? (double.IsPositiveInfinity(s) ? 1 : 0)
                    : !double.IsFinite(s) ? 0
                    : range > 0 ? Math.Max(0, offset + slope * ((s * 0.5 - min * 0.5) / range))
                    : 1);
            }
        }
    }

    /// <summary>Index of the slice containing a uniformly random point of the wheel, in O(log n).</summary>
    public static int Spin(double[] wheel, ref Rng rng)
    {
        double total = wheel[^1];
        return Find(wheel, rng.NextDouble() * total);
    }

    /// <summary>Like <see cref="Spin"/>, as if slice <paramref name="excluded"/> were cut out. Returns it only when nothing else has weight.</summary>
    public static int SpinExcept(double[] wheel, int excluded, ref Rng rng)
    {
        double start = excluded > 0 ? wheel[excluded - 1] : 0, end = wheel[excluded];
        double rest = start + (wheel[^1] - end);
        if (!(rest > 0)) return excluded;
        double point = Math.Min(rng.NextDouble() * rest, Math.BitDecrement(rest));
        return Find(wheel, point < start ? point : end + (point - start));
    }

    /// <summary>First entry above the point: zero-width slices can never be hit.</summary>
    private static int Find(double[] wheel, double point)
    {
        point = Math.Min(point, Math.BitDecrement(wheel[^1]));
        int lo = 0, hi = wheel.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (wheel[mid] > point) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

    /// <summary>Stochastic universal sampling: one random offset, then equally spaced pointers. The result is sorted.</summary>
    public static void SampleUniversal(double[] wheel, Span<int> selected, ref Rng rng)
    {
        double total = wheel[^1], last = Math.BitDecrement(total);
        double offset = rng.NextDouble();
        double invLen = total / selected.Length;
        int slice = 0;
        for (int k = 0; k < selected.Length; k++)
        {
            double point = Math.Min((k + offset) * invLen, last);
            while (wheel[slice] <= point) slice++;
            selected[k] = slice;
        }
    }

    public static void Shuffle(Span<int> items, ref Rng rng)
    {
        Rng r = rng;
        for (int i = items.Length - 1; i > 0; i--)
        {
            int j = r.NextInt(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
        rng = r;
    }

    /// <summary>
    /// Swaps partners so that nobody is paired with itself, keeping how often everyone is selected. A few random tries per
    /// conflict: some stay when one individual dominates both lists.
    /// </summary>
    public static void SeparatePairs(ReadOnlySpan<int> first, Span<int> second, ref Rng rng)
    {
        Rng r = rng;
        for (int i = 0; i < first.Length; i++)
        {
            for (int tries = 0; tries < 16 && first[i] == second[i]; tries++)
            {
                int j = r.NextInt(first.Length);
                if (second[j] != first[i] && second[i] != first[j]) (second[i], second[j]) = (second[j], second[i]);
            }
        }
        rng = r;
    }

    /// <summary>Quickselect: moves the <paramref name="count"/> best individuals to the front of <paramref name="indices"/>, in no particular order.</summary>
    public static void PartitionBest(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, int[] indices, int count, ref Rng rng)
        => PartitionBest(scores, violations, constrained: true, indices, count, ref rng);

    public static void PartitionBest(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, bool constrained, int[] indices, int count, ref Rng rng)
    {
        for (int i = 0; i < indices.Length; i++) indices[i] = i;
        Rng r = rng;
        int lo = 0, hi = indices.Length - 1;
        if (!constrained)
        {
            while (lo < hi)
            {
                double pivotScore = scores[indices[lo + r.NextInt(hi - lo + 1)]];
                int i = lo, j = hi;
                while (i <= j)
                {
                    while (scores[indices[i]] > pivotScore) i++;
                    while (pivotScore > scores[indices[j]]) j--;
                    if (i > j) break;
                    (indices[i], indices[j]) = (indices[j], indices[i]);
                    i++;
                    j--;
                }
                if (count - 1 <= j) hi = j;
                else if (count - 1 >= i) lo = i;
                else break;
            }
            rng = r;
            return;
        }
        while (lo < hi)
        {
            int pivot = indices[lo + r.NextInt(hi - lo + 1)];
            int i = lo, j = hi;
            while (i <= j)
            {
                while (Better(scores, violations, indices[i], pivot)) i++;
                while (Better(scores, violations, pivot, indices[j])) j--;
                if (i > j) break;
                (indices[i], indices[j]) = (indices[j], indices[i]);
                i++;
                j--;
            }
            // [lo..j] is at least as good as the pivot, [i..hi] at most as good, anything between equals it.
            if (count - 1 <= j) hi = j;
            else if (count - 1 >= i) lo = i;
            else break;
        }
        rng = r;
    }
}
