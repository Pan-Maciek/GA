namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    /// <summary>Mutates children that equal an earlier individual of the new generation until they differ, in a few rounds.</summary>
    private void MutateDuplicates()
    {
        if (_mutationRate == 0) return;
        for (int i = 0; i < _elite.Length; i++) _hashes[i] = XxHash3.HashToUInt64(_next.RecordBytes<TGenome>(i));
        for (_duplicateRound = 0; _duplicateRound < DuplicateRounds && FindDuplicates(); _duplicateRound++)
            ForRange(_elite.Length, PopulationSize, _mutateDuplicatesRange, ref _duplicateTicks);
    }

    /// <summary>Fills <see cref="_duplicateOf"/>. Serial and in index order, so the result does not depend on threads.</summary>
    private bool FindDuplicates()
    {
        Array.Clear(_hashTable);
        int mask = _hashTable.Length - 1;
        bool found = false;
        for (int i = 0; i < _hashes.Length; i++)
        {
            int slot = (int)_hashes[i] & mask, same = -1;
            for (; _hashTable[slot] != 0; slot = (slot + 1) & mask)
            {
                int other = _hashTable[slot] - 1;
                if (_hashes[other] != _hashes[i] || !_next.RecordBytes<TGenome>(other).SequenceEqual(_next.RecordBytes<TGenome>(i))) continue;
                same = other;
                break;
            }
            _duplicateOf[i] = same;
            if (same < 0) _hashTable[slot] = i + 1;
            else found |= i >= _elite.Length;
        }
        return found;
    }

    private void MutateDuplicatesRange(int start, int end)
    {
        ulong stream = RngStreams.Duplicate(Generation, _duplicateRound, DuplicateRounds);
        int currentIndex = start;
        bool inRepair = false;
        try
        {
            for (int i = start; i < end; i++)
            {
                int same = _duplicateOf[i]; // not a duplicate itself, so no thread writes it
                if (same < 0) continue;
                currentIndex = i;
                var rng = new Rng(_seed, stream, (ulong)i);
                for (int k = 0; k < MutationsPerRound && _next.RecordBytes<TGenome>(i).SequenceEqual(_next.RecordBytes<TGenome>(same)); k++)
                    TGenome.Mutate(_next.ViewUnchecked<TGenome>(i), _mutationSkip, ref rng);
                inRepair = true;
                _problem.Repair(_next, i, i + 1, _seed, stream + 1);
                inRepair = false;
                _hashes[i] = XxHash3.HashToUInt64(_next.RecordBytes<TGenome>(i));
            }
        }
        catch (Exception ex) when (inRepair && ex is not EvaluationException and not OperationCanceledException)
        {
            EvaluationErrors.ThrowSingle<TGenome>(
                EngineNames.GeneticAlgorithm, "Repair", Generation + 1, currentIndex, _seed, _next, currentIndex, ex);
        }
    }
}
