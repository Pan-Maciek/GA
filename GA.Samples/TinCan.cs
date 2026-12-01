namespace GA.Samples;

/// <summary>A cylindrical can: radius and height in cm.</summary>
[Genome]
public readonly ref partial struct TinCan
{
    // The optimum lies exactly on a constraint boundary, so mutation needs a fine step to settle onto
    // it: σ = 0.01 × (20 − 1) ≈ 0.19 cm instead of the default 1.9 cm.
    [Gene, Domain(1, 20), GaussianMutation(0.01)]
    public partial double Radius { get; set; }

    [Gene, Domain(1, 20), GaussianMutation(0.01)]
    public partial double Height { get; set; }

    public double Volume => Math.PI * Radius * Radius * Height;

    public double Area => 2 * Math.PI * Radius * (Radius + Height);
}

/// <summary>
/// Constraints only: use as little metal as possible for a can that holds at least 1 litre and fits
/// on an 8 cm shelf.
/// </summary>
/// <remarks>
/// <para>
/// Without the shelf, the best can has h = 2r (area 553.6 cm²). The shelf rules that can out, so the
/// optimum is h = 8, r = √(1000 / 8π) ≈ 6.308, area ≈ 567.07 cm².
/// </para>
/// <para>
/// The two constraints are in different units (cm³ and cm). Violations are summed, so each one returns
/// its violation as a fraction of its limit: "10% too small" and "10% too tall" weigh the same.
/// Returning raw cm³ would let the volume constraint drown out the height one.
/// </para>
/// </remarks>
[Problem]
public sealed partial class TinCanProblem
{
    public const double MinVolume = 1000; // cm³
    public const double MaxHeight = 8;    // cm

    /// <summary>Two variables would get only 50 individuals and 200 generations by default; give the search more room.</summary>
    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { PopulationSize = 100, MaxGenerations = 1000 };

    [Fitness(Goal.Minimize)]
    public double Area(TinCan can) => can.Area;

    /// <summary>Relative shortfall of volume; &lt;= 0 when the can holds enough.</summary>
    [Constraint]
    public double HoldsALitre(TinCan can) => (MinVolume - can.Volume) / MinVolume;

    /// <summary>Relative excess of height; &lt;= 0 when the can fits on the shelf.</summary>
    [Constraint]
    public double FitsOnShelf(TinCan can) => (can.Height - MaxHeight) / MaxHeight;
}
