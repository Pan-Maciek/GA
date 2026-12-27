namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    /// <summary>Mutates children that equal an earlier individual of the new generation (or a parent they compete with) until they differ, in a few rounds.</summary>
    private void MutateDuplicates()
    {
        if (_mutationRate == 0) return;
        for (int i = 0; i < _hashedParents + _elite.Length; i++) _hashes[i] = XxHash3.HashToUInt64(HashedRecord(i));
        for (_duplicateRound = 0; _duplicateRound < DuplicateRounds && FindDuplicates(); _duplicateRound++)
            ForRange(_elite.Length, _nextScores.Length, _mutateDuplicatesRange, ref _duplicateTicks);
    }

    /// <summary>The record that <see cref="_hashes"/>[<paramref name="i"/>] belongs to.</summary>
    private Span<byte> HashedRecord(int i)
        => i < _hashedParents ? _current.RecordBytes<TGenome>(i) : _next.RecordBytes<TGenome>(i - _hashedParents);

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
                if (_hashes[other] != _hashes[i] || !HashedRecord(other).SequenceEqual(HashedRecord(i))) continue;
                same = other;
                break;
            }
            _duplicateOf[i] = same;
            if (same < 0) _hashTable[slot] = i + 1;
            else found |= i >= _hashedParents + _elite.Length;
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
                int same = _duplicateOf[_hashedParents + i]; // not a duplicate itself, so no thread writes it
                if (same < 0) continue;
                currentIndex = i;
                var rng = new Rng(_seed, stream, (ulong)i);
                for (int k = 0; k < MutationsPerRound && _next.RecordBytes<TGenome>(i).SequenceEqual(HashedRecord(same)); k++)
                    TGenome.Mutate(_next.ViewUnchecked<TGenome>(i), _mutationSkip, ref rng);
                inRepair = true;
                _problem.Repair(_next, i, i + 1, _seed, stream + 1);
                inRepair = false;
                _hashes[_hashedParents + i] = XxHash3.HashToUInt64(_next.RecordBytes<TGenome>(i));
            }
        }
        catch (Exception ex) when (inRepair && ex is not EvaluationException and not OperationCanceledException)
        {
            EvaluationErrors.ThrowSingle<TGenome>(
                EngineNames.GeneticAlgorithm, "Repair", Generation + 1, currentIndex, _seed, _next, currentIndex, ex);
        }
    }
}
