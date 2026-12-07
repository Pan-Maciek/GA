
namespace GA;

/// <summary>
/// Reusable zero-allocation work-stealing chunk runner over <see cref="ThreadPool.UnsafeQueueUserWorkItem(IThreadPoolWorkItem, bool)"/>.
/// Avoids <see cref="Parallel.For(int, int, Action{int})"/>'s per-generation closure/replicator allocations and per-chunk clock polling.
/// </summary>
internal sealed class ParallelChunkRunner
{
    private readonly Worker[] _workers;
    private readonly SemaphoreSlim _done = new(0, 1);
    private Action<int, int>? _body;
    private Exception? _exception;
    private int _start;
    private int _end;
    private int _chunkSize;
    private int _chunks;

    // Separate cache line from the read-only dispatch parameters above to avoid false sharing while workers start up.
    private MutableState _state;

    [StructLayout(LayoutKind.Explicit, Size = 128)]
    private struct MutableState
    {
        [FieldOffset(64)] public int NextChunk;
        [FieldOffset(68)] public int RemainingParticipants;
        [FieldOffset(72)] public long BusyTicks;
    }

    public ParallelChunkRunner(int maxWorkers)
    {
        if (maxWorkers <= 0)
        {
            _workers = [];
            return;
        }
        _workers = new Worker[maxWorkers];
        for (int i = 0; i < maxWorkers; i++)
            _workers[i] = new Worker(this);
    }

    public int Degree => _workers.Length + 1;

    /// <returns>Time spent in <paramref name="body"/>, summed over the threads, in Stopwatch ticks.</returns>
    public long Run(int start, int end, int chunkSize, Action<int, int> body)
    {
        int chunks = (end - start + chunkSize - 1) / chunkSize;
        int workerCount = Math.Min(chunks - 1, _workers.Length);
        if (workerCount <= 0)
        {
            long started = Stopwatch.GetTimestamp();
            body(start, end);
            return Stopwatch.GetTimestamp() - started;
        }

        _body = body;
        _start = start;
        _end = end;
        _chunkSize = chunkSize;
        _chunks = chunks;
        _state.NextChunk = 0;
        _exception = null;
        _state.BusyTicks = 0;
        Volatile.Write(ref _state.RemainingParticipants, workerCount + 1);

        for (int i = 0; i < workerCount; i++)
            ThreadPool.UnsafeQueueUserWorkItem(_workers[i], preferLocal: false);

        DrainChunks(isCaller: true);

        if (_exception is Exception ex)
        {
            _exception = null;
            _body = null;
            ExceptionDispatchInfo.Capture(ex).Throw();
        }
        return _state.BusyTicks;
    }

    private void DrainChunks(bool isCaller)
    {
        var body = _body!;
        int start = _start, end = _end, chunkSize = _chunkSize, chunks = _chunks;
        long started = Stopwatch.GetTimestamp(); // two readings per thread and generation, not per chunk
        try
        {
            while (true)
            {
                int c = Interlocked.Increment(ref _state.NextChunk) - 1;
                if ((uint)c >= (uint)chunks) break;
                int s = start + c * chunkSize;
                body(s, Math.Min(s + chunkSize, end));
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _state.NextChunk, chunks);
            Interlocked.CompareExchange(ref _exception, ex, null);
        }
        finally
        {
            Interlocked.Add(ref _state.BusyTicks, Stopwatch.GetTimestamp() - started);
            int left = Interlocked.Decrement(ref _state.RemainingParticipants);
            if (isCaller)
            {
                if (left != 0) WaitForWorkers();
            }
            else if (left == 0)
            {
                _done.Release();
            }
        }
    }

    private void WaitForWorkers()
    {
        // Spin briefly in user mode before blocking on the semaphore: workers finishing right alongside the caller avoid a futex syscall.
        var spin = new SpinWait();
        while (!spin.NextSpinWillYield)
        {
            if (Volatile.Read(ref _state.RemainingParticipants) == 0)
            {
                // Drain the release token that the last worker posted (or is about to post).
                _done.Wait();
                return;
            }
            spin.SpinOnce();
        }
        _done.Wait();
    }

    private sealed class Worker(ParallelChunkRunner owner) : IThreadPoolWorkItem
    {
        public void Execute() => owner.DrainChunks(isCaller: false);
    }
}
