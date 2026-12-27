
namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    private void ForRange(int start, int end, Action<int, int> body, ref double ticksPerIndividual)
        => EngineHelpers.ForRange(_runner, start, end, body, ref ticksPerIndividual);

    internal static int ChunkSize(int count, int degree, double ticksPerIndividual)
        => EngineHelpers.ChunkSize(count, degree, ticksPerIndividual);
}
