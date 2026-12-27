namespace GA;

/// <summary>
/// Reusable, zero-allocation fast non-dominated sorting (Deb et al. 2002 constrained domination) and crowding-distance
/// calculator for <see cref="Nsga2{TGenome}"/>.
/// </summary>
/// <remarks>
/// Uses an <c>O(K log K)</c> sweep-line binary-search algorithm for 2-objective feasible sets and Efficient Non-Dominated
/// Sort with Binary Search (ENS-BS, Zhang et al. 2015) with O(K) front linked lists for 3+ objectives, keeping only fronts
/// up to <c>targetCount</c> (completing the critical front). Infeasible individuals are partitioned directly by ascending
/// violation in <c>O(K_inf log K_inf)</c> per Deb's constrained domination rules.
/// </remarks>
internal sealed class NonDominatedSorter
{
    private readonly int _objectiveCount;
    private readonly int[] _feasible;
    private readonly int[] _infeasible;
    private readonly int[] _frontMembers;
    private readonly int[] _frontOffsets;
    private readonly int[] _sortBuf;

    // Shared front-assignment buffers (O(K) memory for both 2D and 3+D)
    private readonly int[] _assignedFront;
    private readonly int[] _frontCounts;
    private readonly int[] _writePos;

    // 2-objective O(K log K) buffer
    private readonly double[] _tailS1;

    // 3+-objective ENS-BS per-front reverse linked lists (O(K) memory, no O(K^2) bitset matrix)
    private readonly int[] _frontHead;
    private readonly int[] _nextInFront;

    public NonDominatedSorter(int maxCount, int objectiveCount)
    {
        _objectiveCount = objectiveCount;
        _feasible = new int[maxCount];
        _infeasible = new int[maxCount];
        _frontMembers = new int[maxCount];
        _frontOffsets = new int[maxCount + 1];
        _sortBuf = new int[maxCount];
        _assignedFront = new int[maxCount];
        _frontCounts = new int[maxCount];
        _writePos = new int[maxCount];

        if (objectiveCount == 2)
        {
            _tailS1 = new double[maxCount];
            _frontHead = [];
            _nextInFront = [];
        }
        else
        {
            _tailS1 = [];
            _frontHead = new int[maxCount];
            _nextInFront = new int[maxCount];
        }
    }

    public ReadOnlySpan<int> GetFront(int frontIndex)
        => _frontMembers.AsSpan(_frontOffsets[frontIndex], _frontOffsets[frontIndex + 1] - _frontOffsets[frontIndex]);

    public Span<int> GetFrontMutable(int frontIndex)
        => _frontMembers.AsSpan(_frontOffsets[frontIndex], _frontOffsets[frontIndex + 1] - _frontOffsets[frontIndex]);

    /// <summary>
    /// Partitions individuals <c>[0, count)</c> into non-domination fronts until at least <paramref name="targetCount"/>
    /// individuals have been placed (the critical front is always included in full). Returns the number of fronts built.
    /// </summary>
    public int Sort(double[] scores, double[] violations, int count, int targetCount, bool constrained, out int feasibleCount)
    {
        int fCount = 0;
        int iCount = 0;
        if (!constrained)
        {
            for (int i = 0; i < count; i++) _feasible[i] = i;
            fCount = count;
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                if (violations[i] == 0.0) _feasible[fCount++] = i;
                else _infeasible[iCount++] = i;
            }
        }
        feasibleCount = fCount;

        int numFronts = 0;
        int written = 0;
        _frontOffsets[0] = 0;

        if (fCount > 0)
        {
            numFronts = _objectiveCount == 2
                ? SortBiObjectiveFeasible(scores, fCount, targetCount, out written)
                : SortGeneralFeasible(scores, fCount, targetCount, out written);
        }

        if (written < targetCount && iCount > 0)
        {
            var infSpan = _infeasible.AsSpan(0, iCount);
            infSpan.Sort(new ViolationAscComparer(violations));
            int k = 0;
            while (k < iCount && written < targetCount)
            {
                double v = violations[infSpan[k]];
                bool vNaN = double.IsNaN(v);
                while (k < iCount && (vNaN ? double.IsNaN(violations[infSpan[k]]) : violations[infSpan[k]] == v))
                    _frontMembers[written++] = infSpan[k++];
                numFronts++;
                _frontOffsets[numFronts] = written;
            }
        }

        return numFronts;
    }

    private int SortBiObjectiveFeasible(double[] scores, int fCount, int targetCount, out int written)
    {
        var feasSpan = _feasible.AsSpan(0, fCount);
        feasSpan.Sort(new BiObjectiveDescComparer(scores));

        int numFronts = 0;
        double prevS0 = 0, prevS1 = 0;
        int prevFront = 0;

        for (int k = 0; k < fCount; k++)
        {
            int idx = feasSpan[k];
            double s0 = scores[idx * 2];
            double s1 = scores[idx * 2 + 1];
            if (double.IsNaN(s0)) s0 = double.NegativeInfinity;
            if (double.IsNaN(s1)) s1 = double.NegativeInfinity;

            int front;
            if (k > 0 && s0 == prevS0 && s1 == prevS1)
            {
                front = prevFront;
            }
            else
            {
                int lo = 0, hi = numFronts;
                while (lo < hi)
                {
                    int mid = (lo + hi) >>> 1;
                    if (_tailS1[mid] >= s1) lo = mid + 1;
                    else hi = mid;
                }
                front = lo;
                if (front == numFronts) numFronts++;
                _tailS1[front] = s1;
            }

            _assignedFront[k] = front;
            _frontCounts[front]++;
            prevS0 = s0;
            prevS1 = s1;
            prevFront = front;
        }

        return ScatterFronts(feasSpan, numFronts, targetCount, out written);
    }

    private int SortGeneralFeasible(double[] scores, int fCount, int targetCount, out int written)
    {
        int m = _objectiveCount;
        var feasSpan = _feasible.AsSpan(0, fCount);
        feasSpan.Sort(new CanonicalObjective0DescComparer(scores, m));

        int numFronts = 0;
        int prevOff = -1;
        int prevFront = 0;

        for (int k = 0; k < fCount; k++)
        {
            int id = feasSpan[k];
            int qOff = id * m;

            int front;
            if (k > 0 && EqualObjectives(scores, prevOff, qOff, m))
            {
                front = prevFront;
            }
            else
            {
                bool qHasNaN = HasNaN(scores, qOff, m);
                int lo = 0, hi = numFronts;
                if (m == 3 && !qHasNaN)
                {
                    double q1 = scores[qOff + 1], q2 = scores[qOff + 2];
                    while (lo < hi)
                    {
                        int mid = (lo + hi) >>> 1;
                        if (DominatedByFront3(scores, mid, q1, q2)) lo = mid + 1;
                        else hi = mid;
                    }
                }
                else
                {
                    while (lo < hi)
                    {
                        int mid = (lo + hi) >>> 1;
                        if (DominatedByFront(scores, m, mid, qOff, qHasNaN)) lo = mid + 1;
                        else hi = mid;
                    }
                }
                front = lo;
                if (front == numFronts) _frontHead[numFronts++] = -1;
            }

            _nextInFront[k] = _frontHead[front];
            _frontHead[front] = k;
            _assignedFront[k] = front;
            _frontCounts[front]++;
            prevOff = qOff;
            prevFront = front;
        }

        return ScatterFronts(feasSpan, numFronts, targetCount, out written);
    }

    private int ScatterFronts(ReadOnlySpan<int> feasSpan, int numFronts, int targetCount, out int written)
    {
        int keptFronts = 0;
        int total = 0;
        _frontOffsets[0] = 0;
        for (int f = 0; f < numFronts; f++)
        {
            int c = _frontCounts[f];
            _frontCounts[f] = 0;
            if (total < targetCount)
            {
                _writePos[f] = total;
                total += c;
                keptFronts++;
                _frontOffsets[keptFronts] = total;
            }
        }

        for (int k = 0; k < feasSpan.Length; k++)
        {
            int f = _assignedFront[k];
            if (f < keptFronts)
                _frontMembers[_writePos[f]++] = feasSpan[k];
        }

        written = total;
        return keptFronts;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool DominatedByFront3(double[] scores, int front, double q1, double q2)
    {
        ref double sRef = ref MemoryMarshal.GetArrayDataReference(scores);
        ref int feasRef = ref MemoryMarshal.GetArrayDataReference(_feasible);
        ref int nextRef = ref MemoryMarshal.GetArrayDataReference(_nextInFront);
        // Earlier points in the lexicographic descending sort already satisfy p0 >= q0 and are distinct from q,
        // so p1 >= q1 && p2 >= q2 guarantees p dominates q.
        for (int idx = _frontHead[front]; idx >= 0; idx = Unsafe.Add(ref nextRef, (nint)(uint)idx))
        {
            nint pOff = (nint)(uint)Unsafe.Add(ref feasRef, (nint)(uint)idx) * 3;
            if (Unsafe.Add(ref sRef, pOff + 1) >= q1 && Unsafe.Add(ref sRef, pOff + 2) >= q2)
                return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool DominatedByFront(double[] scores, int m, int front, int qOff, bool qHasNaN)
    {
        ref double sRef = ref MemoryMarshal.GetArrayDataReference(scores);
        ref int feasRef = ref MemoryMarshal.GetArrayDataReference(_feasible);
        ref int nextRef = ref MemoryMarshal.GetArrayDataReference(_nextInFront);
        for (int idx = _frontHead[front]; idx >= 0; idx = Unsafe.Add(ref nextRef, (nint)(uint)idx))
        {
            nint pOff = (nint)(uint)Unsafe.Add(ref feasRef, (nint)(uint)idx) * m;
            bool dominated = true;
            if (!qHasNaN)
            {
                for (int o = 1; o < m; o++)
                {
                    if (!(Unsafe.Add(ref sRef, pOff + o) >= Unsafe.Add(ref sRef, (nint)(uint)(qOff + o))))
                    {
                        dominated = false;
                        break;
                    }
                }
            }
            else
            {
                bool strictlyBetter = false;
                for (int o = 0; o < m; o++)
                {
                    double po = Unsafe.Add(ref sRef, pOff + o);
                    double qo = Unsafe.Add(ref sRef, (nint)(uint)(qOff + o));
                    if (double.IsNaN(po)) po = double.NegativeInfinity;
                    if (double.IsNaN(qo)) qo = double.NegativeInfinity;
                    if (po < qo) { dominated = false; break; }
                    if (po > qo) strictlyBetter = true;
                }
                dominated &= strictlyBetter;
            }
            if (dominated) return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EqualObjectives(double[] scores, int offA, int offB, int m)
    {
        for (int o = 0; o < m; o++)
        {
            double a = scores[offA + o], b = scores[offB + o];
            if (a != b && !(double.IsNaN(a) && double.IsNaN(b))) return false;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasNaN(double[] scores, int off, int m)
    {
        for (int o = 0; o < m; o++)
            if (double.IsNaN(scores[off + o])) return true;
        return false;
    }

    /// <summary>
    /// Fast O(L) crowding distance for a 2-objective non-dominated front that is already sorted by objective 0 descending
    /// (and therefore objective 1 ascending). Zero copies and zero sorts.
    /// </summary>
    public void ComputeCrowdingDistance2DSorted(ReadOnlySpan<int> front, double[] scores, double[] crowding)
    {
        int len = front.Length;
        if (len == 0) return;
        if (len <= 2)
        {
            for (int k = 0; k < len; k++) crowding[front[k]] = double.PositiveInfinity;
            return;
        }

        // Objective 0 is descending (front[0] has max s0, front[^1] has min s0); objective 1 is ascending.
        double max0 = scores[front[0] * 2], min0 = scores[front[len - 1] * 2];
        double min1 = scores[front[0] * 2 + 1], max1 = scores[front[len - 1] * 2 + 1];
        double range0 = max0 - min0, range1 = max1 - min1;
        bool valid0 = range0 > 0.0 && double.IsFinite(range0);
        bool valid1 = range1 > 0.0 && double.IsFinite(range1);
        double inv0 = valid0 ? 1.0 / range0 : 0.0;
        double inv1 = valid1 ? 1.0 / range1 : 0.0;

        crowding[front[0]] = double.PositiveInfinity;
        crowding[front[len - 1]] = double.PositiveInfinity;

        for (int k = 1; k < len - 1; k++)
        {
            int prev = front[k - 1], next = front[k + 1];
            double dist = 0.0;
            if (valid0)
            {
                double d0 = scores[prev * 2] - scores[next * 2];
                if (double.IsFinite(d0)) dist += d0 * inv0;
                else { crowding[front[k]] = double.PositiveInfinity; continue; }
            }
            if (valid1)
            {
                double d1 = scores[next * 2 + 1] - scores[prev * 2 + 1];
                if (double.IsFinite(d1)) dist += d1 * inv1;
                else { crowding[front[k]] = double.PositiveInfinity; continue; }
            }
            crowding[front[k]] = dist;
        }
    }

    /// <summary>Computes NSGA-II crowding distances for <paramref name="front"/> into <paramref name="crowding"/>.</summary>
    public void ComputeCrowdingDistance(ReadOnlySpan<int> front, double[] scores, double[] crowding)
    {
        int len = front.Length;
        if (len == 0) return;
        if (len <= 2)
        {
            for (int k = 0; k < len; k++) crowding[front[k]] = double.PositiveInfinity;
            return;
        }

        for (int k = 0; k < len; k++) crowding[front[k]] = 0.0;

        int m = _objectiveCount;
        var buf = _sortBuf.AsSpan(0, len);
        for (int obj = 0; obj < m; obj++)
        {
            front.CopyTo(buf);
            buf.Sort(new ObjectiveAscComparer(scores, m, obj));

            crowding[buf[0]] = double.PositiveInfinity;
            crowding[buf[len - 1]] = double.PositiveInfinity;

            double minVal = scores[buf[0] * m + obj];
            double maxVal = scores[buf[len - 1] * m + obj];
            double range = maxVal - minVal;
            if (!(range > 0.0) || !double.IsFinite(range)) continue;

            double invRange = 1.0 / range;
            for (int k = 1; k < len - 1; k++)
            {
                int id = buf[k];
                if (double.IsPositiveInfinity(crowding[id])) continue;
                double delta = scores[buf[k + 1] * m + obj] - scores[buf[k - 1] * m + obj];
                if (double.IsFinite(delta)) crowding[id] += delta * invRange;
                else crowding[id] = double.PositiveInfinity;
            }
        }
    }

    internal readonly struct BiObjectiveDescComparer(double[] scores) : IComparer<int>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Compare(int a, int b)
        {
            int cmp = scores[b * 2].CompareTo(scores[a * 2]);
            if (cmp != 0) return cmp;
            cmp = scores[b * 2 + 1].CompareTo(scores[a * 2 + 1]);
            if (cmp != 0) return cmp;
            return a.CompareTo(b);
        }
    }

    internal readonly struct CanonicalObjective0DescComparer(double[] scores, int stride) : IComparer<int>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Compare(int a, int b)
        {
            int offA = a * stride, offB = b * stride;
            for (int m = 0; m < stride; m++)
            {
                int cmp = scores[offB + m].CompareTo(scores[offA + m]);
                if (cmp != 0) return cmp;
            }
            return a.CompareTo(b);
        }
    }

    internal readonly struct CrowdingDescComparer(double[] crowding) : IComparer<int>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Compare(int a, int b)
        {
            int cmp = crowding[b].CompareTo(crowding[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        }
    }

    private readonly struct ObjectiveAscComparer(double[] scores, int stride, int objective) : IComparer<int>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Compare(int a, int b)
        {
            int cmp = scores[a * stride + objective].CompareTo(scores[b * stride + objective]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        }
    }

    private readonly struct ViolationAscComparer(double[] violations) : IComparer<int>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Compare(int a, int b)
        {
            // NaN violations are infinitely bad (placed last, after finite violations).
            double va = violations[a], vb = violations[b];
            bool aNaN = double.IsNaN(va), bNaN = double.IsNaN(vb);
            if (aNaN | bNaN) return aNaN == bNaN ? a.CompareTo(b) : (aNaN ? 1 : -1);
            int cmp = va.CompareTo(vb);
            return cmp != 0 ? cmp : a.CompareTo(b);
        }
    }
}
