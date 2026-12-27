namespace GA;

/// <summary>Grid specification for one behavioral descriptor axis of an <see cref="IQualityDiversityProblem{TGenome}"/>.</summary>
public readonly record struct DescriptorAxis
{
    public DescriptorAxis(string name, double min, double max, int bins)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!double.IsFinite(min) || !double.IsFinite(max) || !(min < max))
            throw new ArgumentOutOfRangeException(nameof(min), $"Descriptor axis '{name}' bounds [{min}, {max}] must be finite with Min < Max.");
        ArgumentOutOfRangeException.ThrowIfLessThan(bins, 1, nameof(bins));
        Name = name;
        Min = min;
        Max = max;
        Bins = bins;
    }

    public string Name { get; }
    public double Min { get; }
    public double Max { get; }
    public int Bins { get; }
}
