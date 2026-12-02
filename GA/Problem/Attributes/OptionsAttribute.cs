namespace GA;

/// <summary>
/// Marks a method that supplies the GA parameters. It receives the generated defaults
/// (<c>TGenome.RecommendedOptions</c>, derived from the genome's complexity) and returns the options
/// to use, typically <c>defaults with { ... }</c>. Signature: <c>GaOptions Name(GaOptions defaults)</c>
/// or <c>GaOptions Name()</c>.
/// <list type="bullet">
/// <item>On a <see cref="ProblemAttribute"/> class: an instance method. <c>[Options]</c> applies to every
/// genome the problem evaluates; <c>[Options(typeof(MyGenome))]</c> applies to one and takes precedence.</item>
/// <item>On a <see cref="GenomeAttribute"/> struct with its own <see cref="FitnessAttribute"/> method: a static
/// method used by <c>GeneticAlgorithm.Create&lt;TGenome&gt;()</c>.</item>
/// </list>
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class OptionsAttribute : Attribute
{
    public OptionsAttribute() { }
    public OptionsAttribute(Type genome) => Genome = genome;

    /// <summary>The genome these options apply to, or null for all genomes of the problem.</summary>
    public Type? Genome { get; }
}
