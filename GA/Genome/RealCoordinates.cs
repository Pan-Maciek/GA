namespace GA;

/// <summary>For generated code: converts the numbers of a real gene to and from <see cref="IRealGenome{TSelf}"/> coordinates.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class RealCoordinates
{
    /// <summary>Writes one coordinate per gene and returns the rest of <paramref name="coordinates"/>.</summary>
    public static Span<double> Get<T>(ReadOnlySpan<T> genes, T min, T max, Span<double> coordinates) where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        // Halved, so that the size of a huge domain does not overflow.
        double low = double.CreateTruncating(min) * 0.5, size = double.CreateTruncating(max) * 0.5 - low;
        var target = coordinates[..genes.Length];
        for (int i = 0; i < genes.Length; i++)
            target[i] = size > 0 ? (double.CreateTruncating(genes[i]) * 0.5 - low) / size : 0;
        return coordinates[genes.Length..];
    }

    /// <summary>Sets every gene from its coordinate and returns the rest of <paramref name="coordinates"/>.</summary>
    public static ReadOnlySpan<double> Set<T>(Span<T> genes, T min, T max, ReadOnlySpan<double> coordinates) where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double low = double.CreateTruncating(min), high = double.CreateTruncating(max);
        var source = coordinates[..genes.Length];
        for (int i = 0; i < genes.Length; i++)
        {
            double x = source[i];
            genes[i] = T.Clamp(T.CreateTruncating(low * (1 - x) + high * x), min, max);
        }
        return coordinates[genes.Length..];
    }
}
