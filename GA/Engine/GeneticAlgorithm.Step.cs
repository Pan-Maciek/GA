using System.Runtime.Intrinsics.X86;

namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    public void Step()
    {
        long start = Stopwatch.GetTimestamp();
        UpdateMutationRate();
        int elite = _elite.Length, bred = _nextScores.Length;
        SelectElite();
        for (int k = 0; k < elite; k++)
        {
            int e = _elite[k];
            _current.CopyTo<TGenome>(e, _next, k);
            _nextScores[k] = _scores[e];
            if (_constrained) _nextViolations[k] = _violations[e];
        }

        // Children use small indices of this stream, so the last index is free.
        var rng = new Rng(_seed, (ulong)Generation, ulong.MaxValue);
        _ranking.Invalidate();
        _selector.Prepare(CreateSelectionContext(), ref rng);
        if (_hashes.Length == 0)
        {
            ForRange(elite, bred, _breedRange, ref _ticksPerIndividual);
        }
        else
        {
            ForRange(elite, bred, _breedRange, ref _breedTicks);
            MutateDuplicates();
            ForRange(elite, bred, _evaluateRange, ref _ticksPerIndividual);
        }

        if (_childRanking is not null)
        {
            ReplaceWorstParents(_childRanking);
        }
        else
        {
            (_current, _next) = (_next, _current);
            (_scores, _nextScores) = (_nextScores, _scores);
            if (_constrained) (_violations, _nextViolations) = (_nextViolations, _violations);
        }
        Generation++;
        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        if (_bestGeneration == Generation) BestImproved?.Invoke(this);
        GenerationCompleted?.Invoke(this);
    }

    /// <summary>Asks for the rate of the generation about to be bred; the skip sampler is only rebuilt when it changes.</summary>
    private void UpdateMutationRate()
        => EngineHelpers.UpdateMutationRate(_rate, new RateContext(Generation, Options.MaxGenerations, StagnantGenerations, _geneCount),
            nameof(GaOptions.MutationRate), ref _mutationRate, ref _mutationSkip);

    private void InitRange(int start, int end)
        => EngineHelpers.InitRange(_problem, _current, _scores, _violations, start, end, _seed, EngineNames.GeneticAlgorithm);

    private void BreedRange(int start, int end)
    {
        if (start >= end) return;
        float crossoverRate = Options.CrossoverRate;
        var selector = _selector;
        int elite = _elite.Length;
        bool skipUnchanged = _parentA.Length > 0;
        PopulationStorage current = _current, next = _next;
        GeometricSkip mutationSkip = _mutationSkip;
        ulong streamKey = Rng.StreamKey(_seed, (ulong)Generation);

        bool problemCrossover = _problem.HasProblemCrossover;
        bool replaceMutation = _problem.ReplaceGenomeMutation;

        int nextGeneration = Generation + 1;
        if (!problemCrossover && !replaceMutation)
        {
            if (!skipUnchanged)
            {
                if (selector is TournamentSelection.RandomDraw { IsFastUnconstrained: true } tournament)
                    BreedLoop(start, end, elite, new TournamentPicker(_scores, tournament.BaseSize), crossoverRate, current, next, mutationSkip, streamKey, default(NoTrack));
                else if (selector is WeightedSelection.Universal universal)
                    BreedLoop(start, end, elite, new UniversalPicker(universal.FirstParents, universal.SecondParents), crossoverRate, current, next, mutationSkip, streamKey, default(NoTrack));
                else if (selector is TruncationSelection.BestOnly bestOnly)
                    BreedLoop(start, end, elite, new TruncationPicker(bestOnly.PoolIndices, bestOnly.PoolCount), crossoverRate, current, next, mutationSkip, streamKey, default(NoTrack));
                else
                    BreedLoop(start, end, elite, new GenericPicker(selector, CreateSelectionContext()), crossoverRate, current, next, mutationSkip, streamKey, default(NoTrack));
            }
            else
            {
                BreedLoop(start, end, elite, new GenericPicker(selector, CreateSelectionContext()), crossoverRate, current, next, mutationSkip, streamKey, new TrackParents(_parentA, _parentB));
            }
        }
        else if (!skipUnchanged)
        {
            BreedLoopProblem(start, end, elite, new GenericPicker(selector, CreateSelectionContext()), crossoverRate, current, next, mutationSkip, streamKey, default(NoTrack), _problem, problemCrossover, replaceMutation, nextGeneration, _seed);
        }
        else
        {
            BreedLoopProblem(start, end, elite, new GenericPicker(selector, CreateSelectionContext()), crossoverRate, current, next, mutationSkip, streamKey, new TrackParents(_parentA, _parentB), _problem, problemCrossover, replaceMutation, nextGeneration, _seed);
        }

        // Problem-aware mutation, repair and evaluate the chunk while it is still hot in cache.
        if (_problem.HasProblemMutation)
        {
            ulong mutStream = RngStreams.ProblemMutate(nextGeneration);
            try { _problem.Mutate(next, start, end, _mutationRate, _seed, mutStream); }
            catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
            { EvaluationErrors.ThrowMutate(_problem, next, start, end, _mutationRate, _seed, mutStream, EngineNames.GeneticAlgorithm, nextGeneration, ex); }
        }
        ulong repairStream = RngStreams.Repair(nextGeneration);
        try { _problem.Repair(next, start, end, _seed, repairStream); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRepair(_problem, next, start, end, _seed, repairStream, EngineNames.GeneticAlgorithm, nextGeneration, ex); }
        if (_hashes.Length == 0)
        {
            EvaluateChildren(start, end);
            return;
        }
        for (int i = start; i < end; i++) _hashes[_hashedParents + i] = XxHash3.HashToUInt64(next.RecordBytes<TGenome>(i));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void BreedLoop<TPicker, TTracker>(
        int start, int end, int elite, TPicker picker, float crossoverRate,
        PopulationStorage current, PopulationStorage next, GeometricSkip mutationSkip, ulong streamKey, TTracker tracker)
        where TPicker : IParentPicker, allows ref struct
        where TTracker : struct, IParentTracker
    {
        // Selection runs one child ahead and prefetches the parents it picked, so their records (random rows of the
        // population) are on their way into cache while the current child is bred. Each child has its own generator and
        // selectors are stateless per child, so the results are the same as selecting just in time.
        var nextRng = Rng.FromStreamKey(streamKey, (ulong)start);
        var (nextA, nextB) = picker.Pick(start - elite, ref nextRng);
        for (int i = start; i < end; i++)
        {
            var rng = nextRng;
            int pa = nextA, pb = nextB;
            if (i + 1 < end)
            {
                nextRng = Rng.FromStreamKey(streamKey, (ulong)(i + 1));
                (nextA, nextB) = picker.Pick(i + 1 - elite, ref nextRng);
                current.Prefetch<TGenome>(nextA);
                current.Prefetch<TGenome>(nextB);
            }
            TGenome child = next.ViewUnchecked<TGenome>(i);
            if (rng.NextFloat() < crossoverRate)
            {
                TGenome.Crossover(current.ViewUnchecked<TGenome>(pa), current.ViewUnchecked<TGenome>(pb), child, ref rng);
            }
            else
            {
                pb = pa;
                current.CopyToUnchecked<TGenome>(pa, next, i);
            }
            TGenome.Mutate(child, mutationSkip, ref rng);
            tracker.Record(i, pa, pb);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void BreedLoopProblem<TPicker, TTracker>(
        int start, int end, int elite, TPicker picker, float crossoverRate,
        PopulationStorage current, PopulationStorage next, GeometricSkip mutationSkip, ulong streamKey, TTracker tracker,
        IProblem<TGenome> problem, bool problemCrossover, bool replaceMutation, int generation, ulong seed)
        where TPicker : IParentPicker, allows ref struct
        where TTracker : struct, IParentTracker
    {
        var nextRng = Rng.FromStreamKey(streamKey, (ulong)start);
        var (nextA, nextB) = picker.Pick(start - elite, ref nextRng);
        int crossoverIndex = -1;
        try
        {
            for (int i = start; i < end; i++)
            {
                var rng = nextRng;
                int pa = nextA, pb = nextB;
                if (i + 1 < end)
                {
                    nextRng = Rng.FromStreamKey(streamKey, (ulong)(i + 1));
                    (nextA, nextB) = picker.Pick(i + 1 - elite, ref nextRng);
                    current.Prefetch<TGenome>(nextA);
                    current.Prefetch<TGenome>(nextB);
                }
                TGenome child = next.ViewUnchecked<TGenome>(i);
                if (rng.NextFloat() < crossoverRate)
                {
                    if (problemCrossover)
                    {
                        crossoverIndex = i;
                        problem.Crossover(current, pa, pb, next, i, ref rng);
                        crossoverIndex = -1;
                    }
                    else
                    {
                        TGenome.Crossover(current.ViewUnchecked<TGenome>(pa), current.ViewUnchecked<TGenome>(pb), child, ref rng);
                    }
                }
                else
                {
                    pb = pa;
                    current.CopyToUnchecked<TGenome>(pa, next, i);
                }
                if (!replaceMutation)
                    TGenome.Mutate(child, mutationSkip, ref rng);
                tracker.Record(i, pa, pb);
            }
        }
        catch (Exception ex) when (crossoverIndex >= 0 && ex is not EvaluationException and not OperationCanceledException)
        {
            EvaluationErrors.ThrowSingle<TGenome>(EngineNames.GeneticAlgorithm, "Crossover", generation, crossoverIndex, seed, next, crossoverIndex, ex);
        }
    }

    private interface IParentPicker
    {
        Parents Pick(int child, ref Rng rng);
    }

    private interface IParentTracker
    {
        void Record(int childIndex, int pa, int pb);
    }

    private readonly struct NoTrack : IParentTracker
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Record(int childIndex, int pa, int pb) { }
    }

    private readonly struct TrackParents(int[] parentA, int[] parentB) : IParentTracker
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Record(int childIndex, int pa, int pb) => (parentA[childIndex], parentB[childIndex]) = (pa, pb);
    }

    /// <summary>
    /// <c>s &gt; best ? s : best</c> without a branch: which contender wins is close to random, so a branch mispredicts often.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Better(double s, double best)
        => Sse2.IsSupported
            ? Sse2.MaxScalar(Vector128.CreateScalarUnsafe(s), Vector128.CreateScalarUnsafe(best)).ToScalar() // best if unordered
            : s > best ? s : best;

    private readonly ref struct TournamentPicker(double[] scores, int size) : IParentPicker
    {
        private readonly ref double _scores = ref MemoryMarshal.GetArrayDataReference(scores);
        private readonly int _n = scores.Length;
        private readonly int _size = size;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Parents Pick(int child, ref Rng rng)
        {
            Rng r = rng;
            int n = _n, size = _size;
            int first = r.NextInt(n);
            double bestScore = Unsafe.Add(ref _scores, (nint)(uint)first);
            for (int k = 1; k < size; k++)
            {
                int c = r.NextInt(n);
                double s = Unsafe.Add(ref _scores, (nint)(uint)c);
                first ^= (first ^ c) & -Unsafe.BitCast<bool, byte>(s > bestScore); // first = s > bestScore ? c : first
                bestScore = Better(s, bestScore);
            }
            if (n == 1)
            {
                rng = r;
                return new(first, first);
            }
            int m = n - 1;
            int second = r.NextInt(m);
            second += (uint)second >= (uint)first ? 1 : 0;
            bestScore = Unsafe.Add(ref _scores, (nint)(uint)second);
            for (int k = 1; k < size; k++)
            {
                int c = r.NextInt(m);
                c += (uint)c >= (uint)first ? 1 : 0;
                double s = Unsafe.Add(ref _scores, (nint)(uint)c);
                second ^= (second ^ c) & -Unsafe.BitCast<bool, byte>(s > bestScore); // second = s > bestScore ? c : second
                bestScore = Better(s, bestScore);
            }
            rng = r;
            return new(first, second);
        }
    }

    private readonly ref struct UniversalPicker(int[] first, int[] second) : IParentPicker
    {
        private readonly ref int _first = ref MemoryMarshal.GetArrayDataReference(first);
        private readonly ref int _second = ref MemoryMarshal.GetArrayDataReference(second);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Parents Pick(int child, ref Rng rng)
            => new(Unsafe.Add(ref _first, (nint)(uint)child), Unsafe.Add(ref _second, (nint)(uint)child));
    }

    private readonly ref struct TruncationPicker(int[] indices, int count) : IParentPicker
    {
        private readonly ref int _indices = ref MemoryMarshal.GetArrayDataReference(indices);
        private readonly int _count = count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Parents Pick(int child, ref Rng rng)
        {
            Rng r = rng;
            int count = _count;
            int first = r.NextInt(count);
            if (count == 1)
            {
                rng = r;
                int only = _indices;
                return new(only, only);
            }
            int second = r.NextInt(count - 1);
            rng = r;
            if (second >= first) second++;
            return new(Unsafe.Add(ref _indices, (nint)(uint)first), Unsafe.Add(ref _indices, (nint)(uint)second));
        }
    }

    private readonly ref struct GenericPicker(Selector selector, SelectionContext population) : IParentPicker
    {
        private readonly Selector _selector = selector;
        private readonly SelectionContext _population = population;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Parents Pick(int child, ref Rng rng) => _selector.Select(in _population, child, ref rng);
    }

    /// <summary>Scores bred and repaired children, except unchanged ones when those are skipped.</summary>
    private void EvaluateChildren(int start, int end)
    {
        if (_parentA.Length == 0)
        {
            EvaluateNext(start, end);
            return;
        }
        // Evaluate the runs of changed children between the unchanged ones.
        int from = start;
        for (int i = start; i < end; i++)
        {
            int same = UnchangedFrom(i);
            if (same < 0) continue;
            _nextScores[i] = _scores[same];
            if (_constrained) _nextViolations[i] = _violations[same];
            EvaluateNext(from, i);
            from = i + 1;
        }
        EvaluateNext(from, end);
    }


    private void EvaluateNext(int start, int end)
    {
        if (start >= end) return;
        try { _problem.Evaluate(_next, _nextScores, _nextViolations, start, end); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowEvaluate(_problem, _next, _nextScores, _nextViolations, start, end, EngineNames.GeneticAlgorithm, Generation + 1, _seed, ex); }
    }

    /// <summary>The parent whose record is byte for byte the same as child <paramref name="i"/>'s, or -1.</summary>
    private int UnchangedFrom(int i)
    {
        var child = _next.RecordBytes<TGenome>(i);
        int a = _parentA[i], b = _parentB[i];
        if (child.SequenceEqual(_current.RecordBytes<TGenome>(a))) return a;
        return b != a && child.SequenceEqual(_current.RecordBytes<TGenome>(b)) ? b : -1;
    }
}
