
namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    private const int GroupedChunkSize = 16;      // cheap individuals are never handed out in smaller chunks
    private const int MaxChunkSize = 512;
    private const int TargetChunksPerThread = 4;
    private const double MinChunkMicroseconds = 50; // slower individuals may go below GroupedChunkSize
    private const double MaxChunkMicroseconds = 500; // limits how long threads wait for the last chunk


    private void ForRange(int start, int end, Action<int, int> body, ref double ticksPerIndividual)
    {
        int count = end - start;
        if (count <= 0) return;
        if (_runner is null)
        {
            body(start, end);
            return;
        }
        int chunkSize = ChunkSize(count, _runner.Degree, ticksPerIndividual);
        // A single chunk runs on this thread only.
        long busy = _runner.Run(start, end, chunkSize, body);
        ticksPerIndividual = Math.Max((double)busy / count, double.Epsilon);
    }

    /// <summary>
    /// Individuals per chunk. Cheap individuals are grouped (up to <see cref="GroupedChunkSize"/>) so that handing out a
    /// chunk stays negligible; slow ones are handed out in small chunks, down to one, so every thread stays busy.
    /// Individuals have their own <see cref="Rng"/>, so the size never affects results.
    /// </summary>
    /// <param name="count">Individuals to hand out.</param>
    /// <param name="degree">Threads that share them.</param>
    /// <param name="ticksPerIndividual">Thread time per individual in the last generation, in Stopwatch ticks; 0 when not measured yet.</param>
    internal static int ChunkSize(int count, int degree, double ticksPerIndividual)
    {
        // The initial population: assume slow individuals, but never hand out more than about 1024 chunks.
        if (ticksPerIndividual <= 0) return Math.Clamp(count / 1024, 1, MaxChunkSize);
        double ticksPerMicrosecond = Stopwatch.Frequency / 1e6;
        int min = (int)Math.Clamp(Math.Ceiling(MinChunkMicroseconds * ticksPerMicrosecond / ticksPerIndividual), 1, GroupedChunkSize);
        int max = (int)Math.Clamp(MaxChunkMicroseconds * ticksPerMicrosecond / ticksPerIndividual, min, MaxChunkSize);
        return Math.Clamp(count / (degree * TargetChunksPerThread), min, max);
    }
}
