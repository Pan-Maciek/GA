using System.Runtime.CompilerServices;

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

    /// <summary>
    /// Fills <paramref name="wheel"/> with cumulative weights; the last entry is the (always positive) total.
    /// </summary>
    /// <remarks>
    /// Scores are scaled to [0, 1] between the worst and the best. When violations differ, with f the infeasible
    /// fraction of the population, feasible individuals weigh f + scaled score and infeasible ones f * closeness to
    /// feasibility. No infeasible individual outweighs a feasible one, and the wheel changes smoothly as f goes to 0.
    /// </remarks>
    public static void BuildWheel(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, double[] wheel)
    {
        int n = scores.Length;
        double minViolation = double.PositiveInfinity, maxViolation = 0; // max over finite values
        bool mixed = false;
        int infeasible = 0;
        for (int i = 0; i < n; i++)
        {
            double v = violations[i];
            if (v != violations[0]) mixed = true;
            if (v > 0) infeasible++;
            if (v < minViolation) minViolation = v;
            if (v > maxViolation && double.IsFinite(v)) maxViolation = v;
        }

        // Equal violations everywhere: only the scores matter.
        double f = mixed ? (double)infeasible / n : 0;
        double min = double.PositiveInfinity, max = double.NegativeInfinity; // over finite scores
        bool anyInfinite = false;
        for (int i = 0; i < n; i++)
        {
            if (mixed && violations[i] > 0) continue;
            double s = scores[i];
            if (double.IsPositiveInfinity(s)) anyInfinite = true;
            if (!double.IsFinite(s)) continue;
            if (s < min) min = s;
            if (s > max) max = s;
        }
        // Halved so that the range of two huge scores does not overflow.
        double range = max * 0.5 - min * 0.5;
        double violationRange = maxViolation - minViolation;

        double total = 0;
        for (int i = 0; i < n; i++)
        {
            double weight, v = violations[i];
            if (mixed && v > 0)
            {
                weight = !double.IsFinite(v) ? 0
                    : violationRange > 0 ? f * ((maxViolation - v) / violationRange)
                    : f;
            }
            else
            {
                double s = scores[i];
                weight = f + (anyInfinite ? (double.IsPositiveInfinity(s) ? 1 : 0)
                    : !double.IsFinite(s) ? 0
                    : range > 0 ? (s * 0.5 - min * 0.5) / range
                    : 1);
            }
            total += weight;
            wheel[i] = total;
        }
        if (total > 0) return;
        for (int i = 0; i < n; i++) wheel[i] = i + 1; // nothing to tell individuals apart (e.g. all scores -infinity)
    }

    /// <summary>Index of the slice containing a uniformly random point of the wheel, in O(log n).</summary>
    public static int Spin(double[] wheel, ref Rng rng)
    {
        double total = wheel[^1];
        double point = Math.Min(rng.NextDouble() * total, Math.BitDecrement(total));
        // First entry above the point: zero-width slices can never be hit.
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
        int slice = 0;
        for (int k = 0; k < selected.Length; k++)
        {
            double point = Math.Min((k + offset) / selected.Length * total, last);
            while (wheel[slice] <= point) slice++;
            selected[k] = slice;
        }
    }

    public static void Shuffle(Span<int> items, ref Rng rng)
    {
        for (int i = items.Length - 1; i > 0; i--)
        {
            int j = rng.NextInt(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    /// <summary>Quickselect: moves the <paramref name="count"/> best individuals to the front of <paramref name="indices"/>, in no particular order.</summary>
    public static void PartitionBest(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, int[] indices, int count, ref Rng rng)
    {
        for (int i = 0; i < indices.Length; i++) indices[i] = i;
        int lo = 0, hi = indices.Length - 1;
        while (lo < hi)
        {
            int pivot = indices[lo + rng.NextInt(hi - lo + 1)];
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
            else return;
        }
    }
}
