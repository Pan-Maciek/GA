# GA: a source-generated genetic algorithm framework for .NET

You describe **what a solution looks like** (a `[Genome]`) and **how good it is** (a `[Fitness]`
method). A Roslyn source generator writes everything else at compile time:

- the flat storage layout
- zero-copy gene accessors
- per-gene mutation and crossover calls

The engine has no reflection, no boxing and no virtual calls per gene.

```csharp
[Genome]
public readonly ref partial struct CurveFit
{
    [Gene(-5, 5, Length = 3)]                  // real genes, Gaussian mutation + BLX-α by default
    public partial Span<float> Coefficients { get; }

    [BinaryGene(-5, 5, Bits = 20)]             // 20-bit Gray-coded fixed point, bit-flip mutation
    public partial float Offset { get; set; }
}

[Problem]
public sealed partial class CurveProblem
{
    public required float[] Xs, Ys;

    [Fitness(Goal.Minimize)]
    public float MeanSquaredError(CurveFit genome) { /* ... */ }

    [Options]                                  // optional: tweak the generated defaults
    public GaOptions Options(GaOptions defaults) => defaults with { PopulationSize = 300 };
}

var ga = new GeneticAlgorithm<CurveFit>(problem, o => o with { Seed = 3 });
ga.Run(stop: g => g.BestFitness < 1e-5f);     // up to Options.MaxGenerations
Console.WriteLine(ga.Best.ToString());
```

For problems with no data, put `[Fitness]` directly on the genome and use
`GeneticAlgorithm.Create<MyGenome>()`.

## Projects

| Path | What |
|---|---|
| `src/GA` | Runtime: attributes, `IGenome<T>` / `IProblem<T>`, operators, `Rng`, `GeneticAlgorithm<T>` |
| `src/GA.Generators` | Incremental source generator (netstandard2.0), shipped inside the GA package |
| `samples/GA.Samples` | Point spreading, Rastrigin, curve fitting. Generated code lands in `obj/.../generated` |
| `tests/GA.Tests` | Generator diagnostics, bit operators, engine determinism and correctness |

```sh
dotnet test
dotnet run -c Release --project samples/GA.Samples
```

Requires the .NET 11 SDK. The library uses `allows ref struct`, static abstract interface members
and partial properties.

## Concepts

### Genome: the representation
A `ref partial struct` (preferably `readonly`) is a **view** over one individual's slice of the
population storage. It lives only as long as you hold it. The population owns one array per *lane*:

```
float[]  singles   ┐
double[] doubles   │  individual i owns [i * stride, (i + 1) * stride) of each lane
int[]    ints      │
ulong[]  bits      ┘
```

Each gene gets a contiguous range in its lane, so an operator runs one tight loop over a span.

| Gene shape | Example |
|---|---|
| `Span<T>` with `Length` | `[Gene(-10, 10, Length = 32)] public partial Span<Point> Points { get; }` |
| `ref T` | `[Gene(0, 100)] public partial ref int Count { get; }` |
| `T { get; set; }` | `[Gene(-1, 1)] public partial double Bias { get; set; }` |
| Binary scalar | `[BinaryGene(0, 1, Bits = 12)] public partial float Ratio { get; set; }` |

`T` can be `float`, `double`, `int`, or any struct whose fields all share one of those types, for
example `record struct Point(float X, float Y)`. Nested structs are fine too. A `Span<Point>` is just
`MemoryMarshal.Cast` over the float lane. Domains default to [-1, 1] for reals and [-100, 100] for
integers.

### Problem: data and objective
A `sealed partial class` holds the data and one `[Fitness]` method per genome type it can evaluate.
The parameter type links the two. One problem can serve several encodings, each with its own `Goal`.
The generator implements `IProblem<TGenome>` with a batched `Evaluate(population, scores, start, end)`
loop that calls your method directly. The engine calls that loop once per chunk of 64 individuals,
so there's no virtual call per evaluation even though the problem is a class.

Chunks run in parallel, so **fitness methods must be safe to call concurrently**.

### Options: generated defaults, problem overrides
The generator gives every genome a `static GaOptions RecommendedOptions`, derived at compile time
from its complexity:

- **D**: decision variables. Every real or integer scalar counts once, and each binary gene counts
  once regardless of its bit count.
- **U**: mutable units, meaning scalars plus bits.

| Option | Recommended value |
|---|---|
| `PopulationSize` | 10 × D, rounded up to 10, clamped to [50, 1000] |
| `EliteCount` | 1% of the population, at least 1 |
| `TournamentSize` | 2 below 200 individuals, 3 from 200 up |
| `MutationRate` | 1 / U (one mutated unit per child on average) |
| `CrossoverRate` | 0.9 |
| `MaxGenerations` | 50 × D, rounded up to 100, clamped to [200, 5000] |

The generated `<remarks>` on `RecommendedOptions` show the actual numbers and how each was derived.
These rules live in one place (`src/GA.Generators/OptionsHeuristic.cs`).

The options used for a run are resolved in this order:
1. Options passed to the engine: `new GeneticAlgorithm<T>(problem, options)`. Or adjust the problem's
   options per run with `new GeneticAlgorithm<T>(problem, o => o with { Seed = 1 })`.
2. The problem's `[Options(typeof(MyGenome))]` method, then its `[Options]` method (all genomes).
   Signature: `GaOptions Name(GaOptions defaults)`, where `defaults` is the genome's
   recommendation, or `GaOptions Name()`.
3. `TGenome.RecommendedOptions`. This is also the default for hand-written `IProblem<T>`
   implementations.

For the genome-level `[Fitness]` shortcut, use a `static` `[Options]` method on the genome.

### Operators
Operators are chosen per gene with attributes. Their parameters are compile-time constants baked
into the generated calls. Mutation rate is a runtime option (`GaOptions.MutationRate`, default
1 / number of genes) and applies per scalar or per bit.

| | Real | Integer | Binary |
|---|---|---|---|
| Mutation | **`[GaussianMutation(σ)]`**, `[RandomResetMutation]`, `[Mutation<T>]` | **`[RandomResetMutation]`**, `[CreepMutation(step)]`, `[Mutation<T>]` | **bit flip** |
| Crossover | **`[BlendCrossover(α)]`**, `[SbxCrossover(η)]`, `[ArithmeticCrossover]`, `[UniformCrossover]`, `[SinglePointCrossover]`, `[TwoPointCrossover]`, `[Crossover<T>]` | **`[UniformCrossover]`**, `[ArithmeticCrossover]`, `[SinglePointCrossover]`, `[TwoPointCrossover]`, `[Crossover<T>]` | **`[UniformCrossover]`**, `[SinglePointCrossover]`, `[TwoPointCrossover]` |

Defaults are in bold. Gaussian σ is relative to the domain width. Custom operators implement
`IMutation<T>` / `ICrossover<T>` with static methods, so they inline like the built-in ones.

### Generated code is documented
Like the Regex source generator, the output is meant to be read:

- each genome starts with a **layout table** (lane, range, gene, type, totals, default mutation rate)
- every gene accessor has **`<remarks>`** shown in IntelliSense: storage, domain, encoding resolution,
  and both operators with their effective parameters
- each operator call in `Randomize` / `Mutate` / `Crossover` is preceded by a one-line explanation

### Engine
`GeneticAlgorithm<TGenome>` is generational and double-buffered:

- tournament selection
- elitism (`EliteCount`, default 2)
- crossover probability (`CrossoverRate`, default 0.9)
- parallel breeding and evaluation

Every individual gets its own `Rng(seed, generation, index)`, so a run with the same seed is
identical whether it runs in parallel or sequentially.

## Diagnostics

| Id | Meaning |
|---|---|
| GA001 / GA002 / GA003 | Genome must be a non-generic `ref partial struct`; containing types must be `partial` |
| GA004 / GA005 | Gene must be a `partial` instance property; `[Gene]` and `[BinaryGene]` are exclusive |
| GA006 / GA007 / GA008 | Invalid gene shape (e.g. `Span<T>` without `Length`), unsupported type, invalid binary gene |
| GA009 | Invalid domain (Min > Max or not finite) |
| GA011 / GA012 / GA013 | Duplicate operator, operator not applicable to the gene kind, bad custom operator type |
| GA014 / GA015 / GA016 | Problem without fitness, two fitness methods for one genome, bad fitness signature |
| GA017 (warning) | Genome fitness method should be `readonly` |
| GA018 / GA019 | Member name reserved for generated code; genome without genes |
| GA020 / GA021 (warning) | Problem must be a `partial class`; it should be `sealed` |
| GA022 / GA023 | Problem fitness must take a `[Genome]`; genome fitness can't take parameters |
| GA024 / GA025 | Invalid `[Options]` signature; more than one `[Options]` method for the same target |
| GA026 | `[Options(typeof(X))]` where the problem has no `[Fitness]` method for `X` |
| GA027 (warning) | `[Options]` on a genome without its own `[Fitness]` method is unused |

Invalid genes still get a throwing stub, so you see the GA diagnostic rather than a pile of
"partial member has no implementation" errors.

## Roadmap
- Permutation genes (`[PermutationGene]` with OX / PMX / cycle crossover, swap / inversion mutation)
- Multi-objective `[Objective]` methods on problems (NSGA-II) and `[Constraint]` violations
- Problem-aware operators (e.g. `[Mutation] void TwoOpt(Tour g, ref Rng rng)` on the problem)
- User-written `[BatchFitness]` for SIMD/GPU evaluation of a whole chunk
- Merging adjacent genes with identical operators into a single call; BenchmarkDotNet suite
