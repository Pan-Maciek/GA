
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
    private int _start;
    private int _end;
    private int _chunkSize;
    private int _chunks;
    private int _nextChunk;
    private int _remainingParticipants;
    private Exception? _exception;
    private long _busyTicks;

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
        _nextChunk = 0;
        _exception = null;
        _busyTicks = 0;
        Volatile.Write(ref _remainingParticipants, workerCount + 1);

        for (int i = 0; i < workerCount; i++)
            ThreadPool.UnsafeQueueUserWorkItem(_workers[i], preferLocal: false);

        DrainChunks(isCaller: true);

        if (_exception is Exception ex)
        {
            _exception = null;
            _body = null;
            ExceptionDispatchInfo.Capture(ex).Throw();
        }
        return _busyTicks;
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
                int c = Interlocked.Increment(ref _nextChunk) - 1;
                if ((uint)c >= (uint)chunks) break;
                int s = start + c * chunkSize;
                body(s, Math.Min(s + chunkSize, end));
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _nextChunk, chunks);
            Interlocked.CompareExchange(ref _exception, ex, null);
        }
        finally
        {
            Interlocked.Add(ref _busyTicks, Stopwatch.GetTimestamp() - started);
            int left = Interlocked.Decrement(ref _remainingParticipants);
            if (isCaller)
            {
                if (left != 0) _done.Wait();
            }
            else if (left == 0)
            {
                _done.Release();
            }
        }
    }

    private sealed class Worker(ParallelChunkRunner owner) : IThreadPoolWorkItem
    {
        public void Execute() => owner.DrainChunks(isCaller: false);
    }
}
