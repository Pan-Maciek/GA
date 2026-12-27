
namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    public void Step()
    {
        long start = Stopwatch.GetTimestamp();
        UpdateMutationRate();
        int elite = _elite.Length;
        SelectElite();
        for (int k = 0; k < elite; k++)
        {
            int e = _elite[k];
            _current.CopyTo<TGenome>(e, _next, k);
            _nextScores[k] = _scores[e];
            if (_constrained) _nextViolations[k] = _violations[e];
        }

        // Children use indices below PopulationSize of this stream, so the last index is free.
        var rng = new Rng(_seed, (ulong)Generation, ulong.MaxValue);
        _ranking.Invalidate();
        _selector.Prepare(CreateSelectionContext(), ref rng);
        if (_hashes.Length == 0)
        {
            ForRange(elite, PopulationSize, _breedRange, ref _ticksPerIndividual);
        }
        else
        {
            ForRange(elite, PopulationSize, _breedRange, ref _breedTicks);
            MutateDuplicates();
            ForRange(elite, PopulationSize, _evaluateRange, ref _ticksPerIndividual);
        }

        (_current, _next) = (_next, _current);
        (_scores, _nextScores) = (_nextScores, _scores);
        if (_constrained) (_violations, _nextViolations) = (_nextViolations, _violations);
        Generation++;
        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        if (_bestGeneration == Generation) BestImproved?.Invoke(this);
        GenerationCompleted?.Invoke(this);
    }

    /// <summary>Asks for the rate of the generation about to be bred; the skip sampler is only rebuilt when it changes.</summary>
    private void UpdateMutationRate()
    {
        float rate = _rate.Get(new RateContext(Generation, Options.MaxGenerations, StagnantGenerations, _geneCount));
        ThrowIfNotProbability(rate, nameof(GaOptions.MutationRate));
        if (rate == _mutationRate) return;
        _mutationRate = rate;
        _mutationSkip = new GeometricSkip(rate);
    }

    private static void ThrowIfNotProbability(float value, string paramName)
    {
        if (!(value >= 0f && value <= 1f)) // also rejects NaN
            throw new ArgumentOutOfRangeException(paramName, value, "Must be a probability in [0, 1].");
    }

    private void InitRange(int start, int end)
    {
        _problem.Randomize(_current, start, end, _seed, RandomizeStream);
        _problem.Initialize(_current, start, end, _seed, InitializeStream);
        _problem.Repair(_current, start, end, _seed, RepairStream(0));
        _problem.Evaluate(_current, _scores, _violations, start, end);
    }

    private void BreedRange(int start, int end)
    {
        if (start >= end) return;
        float crossoverRate = Options.CrossoverRate;
        var selector = _selector;
        var population = CreateSelectionContext();
        int elite = _elite.Length;
        bool skipUnchanged = _parentA.Length > 0;
        PopulationStorage current = _current, next = _next;
        GeometricSkip mutationSkip = _mutationSkip;
        ulong streamKey = Rng.StreamKey(_seed, (ulong)Generation);
        // Selection runs one child ahead and prefetches the parents it picked, so their records (random rows of the
        // population) are on their way into cache while the current child is bred. Each child has its own generator and
        // selectors are stateless per child, so the results are the same as selecting just in time.
        var nextRng = Rng.FromStreamKey(streamKey, (ulong)start);
        var (nextA, nextB) = selector.Select(in population, start - elite, ref nextRng);
        for (int i = start; i < end; i++)
        {
            var rng = nextRng;
            var (pa, pb) = (nextA, nextB);
            if (i + 1 < end)
            {
                nextRng = Rng.FromStreamKey(streamKey, (ulong)(i + 1));
                (nextA, nextB) = selector.Select(in population, i + 1 - elite, ref nextRng);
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
            if (skipUnchanged) (_parentA[i], _parentB[i]) = (pa, pb);
        }
        // Repair and evaluate the chunk while it is still hot in cache.
        _problem.Repair(next, start, end, _seed, RepairStream(Generation + 1));
        if (_hashes.Length == 0)
        {
            EvaluateChildren(start, end);
            return;
        }
        for (int i = start; i < end; i++) _hashes[i] = XxHash3.HashToUInt64(next.RecordBytes<TGenome>(i));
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
        _problem.Evaluate(_next, _nextScores, _nextViolations, start, end);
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
