
namespace GA;

/// <summary>Used by generated code to build <see cref="IGenome{TSelf}.LayoutHash"/> for nested genomes.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GenomeLayout
{
    public static ulong Of<TGenome>() where TGenome : IGenome<TGenome>, allows ref struct => TGenome.LayoutHash;

    public static ulong Combine(ulong a, ulong b) => (BitOperations.RotateLeft(a, 5) ^ b) * 1099511628211;
}
