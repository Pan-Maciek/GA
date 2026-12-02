
namespace GA;

/// <summary>The same rate in every generation.</summary>
public sealed record FixedRate : IRate
{
    public FixedRate(float value) => Value = Rate.CheckProbability(value, nameof(value));

    public float Value { get; }

    public float Get(in RateContext run) => Value;

    public override string ToString() => Value.ToString("G3", CultureInfo.InvariantCulture);
}
