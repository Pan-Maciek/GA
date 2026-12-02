using BenchmarkDotNet.Attributes;
using GA;

namespace GA.Benchmarks;

/// <summary>One sequential generation with each selection method. Breeding and evaluation are the same for all, so differences are the selection.</summary>
[MemoryDiagnoser]
public class SelectionBenchmarks
{
    private static readonly Dictionary<string, Selection> Methods = new()
    {
        ["Tournament(2)"] = Selection.Tournament(2),
        ["Tournament(2.5)"] = Selection.Tournament(2.5),
        ["Tournament(2) dealt"] = Selection.Tournament(2, replacement: false),
        ["Truncation"] = Selection.Truncation(),
        ["Rank"] = Selection.Rank(),
        ["Rank independent"] = Selection.Rank(2, Sampling.Independent),
        ["Proportional"] = Selection.Proportional(),
        ["SigmaScaled"] = Selection.SigmaScaled(),
    };

    private GeneticAlgorithm<Mixed> _ga = null!;

    public static IEnumerable<string> Names => Methods.Keys;

    [ParamsSource(nameof(Names))]
    public string Method { get; set; } = "";

    [Params(1000, 100_000)]
    public int PopulationSize { get; set; }

    [GlobalSetup]
    public void Setup()
        => _ga = GeneticAlgorithm.Create<Mixed>(o => o with { Seed = 1, PopulationSize = PopulationSize, Parallel = false, Selection = Methods[Method] });

    [Benchmark] public void Step() => _ga.Step();
}
