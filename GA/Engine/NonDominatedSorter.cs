namespace GA;

/// <summary>
/// Reusable, zero-allocation fast non-dominated sorting (Deb et al. 2002 constrained domination) and crowding-distance
/// calculator for <see cref="Nsga2{TGenome}"/>.
/// </summary>
/// <remarks>
/// Uses an <c>O(K log K)</c> sweep-line binary-search algorithm for 2-objective feasible sets and a bitset-accelerated
/// <c>O(M K^2)</c> front-peeling algorithm for 3+ objectives, stopping as soon as <c>targetCount</c> individuals have
/// been placed (completing the critical front). Infeasible individuals are partitioned directly by ascending violation
/// in <c>O(K_inf log K_inf)</c> per Deb's constrained domination rules.
/// </remarks>
internal sealed class NonDominatedSorter
{
    private readonly int _objectiveCount;
    private readonly int[] _feasible;
    private readonly int[] _infeasible;
    private readonly int[] _frontMembers;
    private readonly int[] _frontOffsets;
    private readonly int[] _sortBuf;

    // 2-objective O(K log K) buffers
    private readonly double[] _tailS1;
    private readonly int[] _assignedFront;
    private readonly int[] _frontCounts;
    private readonly int[] _writePos;

    // 3+-objective bitset front-peeling buffers
    private readonly ulong[] _domBits;
    private readonly int[] _domCount;
    private int[] _currentFront;
    private int[] _nextFront;

    public NonDominatedSorter(int maxCount, int objectiveCount)
    {
        _objectiveCount = objectiveCount;
        _feasible = new int[maxCount];
        _infeasible = new int[maxCount];
        _frontMembers = new int[maxCount];
        _frontOffsets = new int[maxCount + 1];
        _sortBuf = new int[maxCount];

        if (objectiveCount == 2)
        {
            _tailS1 = new double[maxCount];
            _assignedFront = new int[maxCount];
            _frontCounts = new int[maxCount];
            _writePos = new int[maxCount];
            _domBits = [];
            _domCount = [];
            _currentFront = [];
            _nextFront = [];
        }
        else
        {
            int maxWordStride = (maxCount + 63) >> 6;
            _domBits = new ulong[maxCount * maxWordStride];
            _domCount = new int[maxCount];
            _currentFront = new int[maxCount];
            _nextFront = new int[maxCount];
            _tailS1 = [];
            _assignedFront = [];
            _frontCounts = [];
            _writePos = [];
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
                while (k < iCount && violations[infSpan[k]] == v)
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
                    int mid = (lo + hi) >> 1;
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

        for (int k = 0; k < fCount; k++)
        {
            int f = _assignedFront[k];
            if (f < keptFronts)
                _frontMembers[_writePos[f]++] = feasSpan[k];
        }

        written = total;
        return keptFronts;
    }

    private int SortGeneralFeasible(double[] scores, int fCount, int targetCount, out int written)
    {
        int m = _objectiveCount;
        int wordStride = (fCount + 63) >> 6;
        _domCount.AsSpan(0, fCount).Clear();
        _domBits.AsSpan(0, fCount * wordStride).Clear();

        for (int a = 0; a < fCount; a++)
        {
            int offA = _feasible[a] * m;
            int rowA = a * wordStride;
            for (int b = a + 1; b < fCount; b++)
            {
                int offB = _feasible[b] * m;
                bool aBetter = false, bBetter = false;
                for (int o = 0; o < m; o++)
                {
                    double sa = scores[offA + o];
                    double sb = scores[offB + o];
                    if (sa > sb) aBetter = true;
                    else if (sb > sa) bBetter = true;
                    if (aBetter & bBetter) break;
                }

                if (aBetter & !bBetter)
                {
                    _domBits[rowA + (b >> 6)] |= 1UL << (b & 63);
                    _domCount[b]++;
                }
                else if (bBetter & !aBetter)
                {
                    _domBits[b * wordStride + (a >> 6)] |= 1UL << (a & 63);
                    _domCount[a]++;
                }
            }
        }

        int curLen = 0;
        written = 0;
        _frontOffsets[0] = 0;
        for (int a = 0; a < fCount; a++)
        {
            if (_domCount[a] == 0)
            {
                _currentFront[curLen++] = a;
                _frontMembers[written++] = _feasible[a];
            }
        }

        int numFronts = 1;
        _frontOffsets[1] = written;

        while (curLen > 0 && written < targetCount)
        {
            int nextLen = 0;
            for (int k = 0; k < curLen; k++)
            {
                int p = _currentFront[k];
                int rowOff = p * wordStride;
                for (int w = 0; w < wordStride; w++)
                {
                    ulong bits = _domBits[rowOff + w];
                    while (bits != 0)
                    {
                        int bit = BitOperations.TrailingZeroCount(bits);
                        bits &= bits - 1;
                        int q = (w << 6) + bit;
                        if (--_domCount[q] == 0)
                            _nextFront[nextLen++] = q;
                    }
                }
            }

            if (nextLen == 0) break;
            for (int k = 0; k < nextLen; k++)
                _frontMembers[written++] = _feasible[_nextFront[k]];

            numFronts++;
            _frontOffsets[numFronts] = written;
            (_currentFront, _nextFront) = (_nextFront, _currentFront);
            curLen = nextLen;
        }

        return numFronts;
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
            double a0 = scores[a * 2], b0 = scores[b * 2];
            if (a0 != b0) return a0 > b0 ? -1 : 1;
            double a1 = scores[a * 2 + 1], b1 = scores[b * 2 + 1];
            if (a1 != b1) return a1 > b1 ? -1 : 1;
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
                double sa = scores[offA + m], sb = scores[offB + m];
                if (sa != sb) return sa > sb ? -1 : 1;
            }
            return a.CompareTo(b);
        }
    }

    internal readonly struct CrowdingDescComparer(double[] crowding) : IComparer<int>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Compare(int a, int b)
        {
            double ca = crowding[a], cb = crowding[b];
            if (ca != cb) return ca > cb ? -1 : 1;
            return a.CompareTo(b);
        }
    }

    private readonly struct ObjectiveAscComparer(double[] scores, int stride, int objective) : IComparer<int>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Compare(int a, int b)
        {
            double sa = scores[a * stride + objective];
            double sb = scores[b * stride + objective];
            if (sa != sb) return sa < sb ? -1 : 1;
            return a.CompareTo(b);
        }
    }

    private readonly struct ViolationAscComparer(double[] violations) : IComparer<int>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Compare(int a, int b)
        {
            double va = violations[a], vb = violations[b];
            if (va != vb) return va < vb ? -1 : 1;
            return a.CompareTo(b);
        }
    }
}
