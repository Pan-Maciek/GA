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
    [Gene(Length = 3), Domain(-5, 5)]          // real genes, Gaussian mutation + BLX-α by default
    public partial Span<float> Coefficients { get; }

    [BinaryGene(Bits = 20), Domain(-5, 5)]     // 20-bit Gray-coded fixed point, bit-flip mutation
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
ga.Run(stop: g => g.BestFitness < 1e-5);     // up to Options.MaxGenerations
Console.WriteLine(ga.Best.ToString());
```

For problems with no data, put `[Fitness]` directly on the genome and use
`GeneticAlgorithm.Create<MyGenome>()`.

## Projects

| Path | What |
|---|---|
| `GA` | Runtime: attributes, `IGenome<T>` / `IProblem<T>`, operators, `Rng`, `GeneticAlgorithm<T>` |
| `GA.Generators` | Incremental source generator (netstandard2.0), shipped inside the GA package |
| `GA.Samples` | Point spreading, Rastrigin, curve fitting, plus constraint and repair samples: backpack (both), tin can (`[Constraint]` only), team split (`[Repair]` with an `Rng`). Generated code lands in `obj/.../generated` |
| `GA.Tests` | Generator diagnostics, bit operators, engine determinism and correctness |
| `GA.Benchmarks` | BenchmarkDotNet: a whole generation (`EngineBenchmarks`), and each operator, record copies and evaluation on their own (`OperatorBenchmarks`) |

```sh
dotnet test
dotnet run -c Release --project GA.Samples
dotnet run -c Release --project GA.Benchmarks -- --filter '*'                      # all benchmarks
dotnet run -c Release --project GA.Benchmarks -- --filter '*OperatorBenchmarks*'   # one class
```

The benchmarks use a BenchmarkDotNet 0.16 preview, because 0.15 doesn't recognise .NET 11. A steady-state
serial generation allocates nothing; `[MemoryDiagnoser]` reports it, and a test guards it.

Requires the .NET 11 SDK. The library uses `allows ref struct`, static abstract interface members
and partial properties.

## Concepts

### Genome: the representation
A `ref partial struct` (preferably `readonly`) is a **view** over one individual's slice of the
population storage. It lives only as long as you hold it. The population is one pinned,
cache-line-aligned buffer holding a fixed-size *record* per individual, and each record is split
into *lanes* ordered by alignment:

```
individual i at byte i * RecordSize:
┌──────────────┬──────────────┬─────────────┬───────────┬─────────┐
│ double lane  │ bit lane     │ float lane  │ int lane  │ padding │  RecordSize = multiple of 8
│              │ (ulong words)│             │           │         │
└──────────────┴──────────────┴─────────────┴───────────┴─────────┘
```

All of an individual's genes are therefore adjacent in memory, and copying an individual is one
block copy. To the engine a record is just `RecordSize` bytes; only the generated genome knows what
is inside. The view holds a single `ref byte` to its record, and the generator bakes every lane's byte
offset in as a constant, so a gene access is a fixed offset from that reference with no bounds
checks. Each gene gets a contiguous range in its lane, so an operator runs one tight loop over a span.
Scores and constraint violations are kept in separate dense `double[]` arrays, not in the records,
because tournament selection reads them at random indices.

| Gene shape | Example |
|---|---|
| `Span<T>` with `Length` | `[Gene(Length = 32), Domain(-10, 10)] public partial Span<Point> Points { get; }` |
| `ref T` | `[Gene, Domain(0, 100)] public partial ref int Count { get; }` |
| `T { get; set; }` | `[Gene, Domain(-1, 1)] public partial double Bias { get; set; }` |
| Binary scalar | `[BinaryGene(Bits = 12), Domain(0, 1)] public partial float Ratio { get; set; }` |
| Enum | `[Gene] public partial Direction Heading { get; set; }` |

`T` can be `float`, `double`, `int`, or any struct whose fields all share one of those types, for
example `record struct Point(float X, float Y)`. Nested structs are fine too. A `Span<Point>` is just
a reinterpretation of the float lane.

The values a gene may take are set with `[Domain(min, max)]` (both inclusive), separately from the
`[Gene]` / `[BinaryGene]` attribute that picks the representation. Real genes without `[Domain]` use
[-1, 1]; integer genes must declare one (GA033).

An enum gene's values are the enum's declared members, so it takes no `[Domain]`. It stores the
*index* of a member in the bit lane, using the fewest bits that fit them (4 members → 2 bits, 5 → 3).
Members that share a value count once, and `[Flags]` combinations that aren't declared are never
produced. Its operators only ever write a whole valid index, so the gene always holds a declared
value. Setting an undeclared value such as `(Direction)42` throws. Enum genes are scalar
`{ get; set; }` properties only; for several, declare several properties.

### Problem: data and objective
A `sealed partial class` holds the data and one `[Fitness]` method per genome type it can evaluate.
The parameter type links the two. One problem can serve several encodings, each with its own `Goal`.
The generator implements `IProblem<TGenome>` with a batched `Evaluate(population, scores, start, end)`
loop that calls your method directly. The engine calls that loop once per chunk of 64 individuals,
so there's no virtual call per evaluation even though the problem is a class.

Chunks run in parallel, so **fitness, constraint and repair methods must be safe to call concurrently**.

### Constraints and repair
A `[Constraint]` method returns by how much a genome **violates** a constraint: `<= 0` means satisfied,
a positive value is the amount of violation, and NaN counts as infinitely violated. Return an amount
rather than a `bool`, so the engine can tell a pack that is 1 kg over from one that is 30 kg over.
A problem can declare several constraints per genome, and their violations are summed, so give them
comparable scales.

A `[Repair]` method (`void Name(TGenome g)` or `void Name(TGenome g, ref Rng rng)`, at most one per
genome) runs on every new genome, both initial and bred, before it is evaluated. It changes the genes
in place, so children inherit the repaired version.

```csharp
[Problem]
public sealed partial class BackpackProblem
{
    [Fitness]    public float Value(BackpackGenome g) => Totals(g).Value;
    [Constraint] public float Weight(BackpackGenome g) => Totals(g).Weight - Capacity;   // kg over capacity
    [Repair]     public void CapCounts(BackpackGenome g) { /* clamp each count to its item's max */ }
}

ga.Run(stop: g => g.BestIsFeasible && g.BestFitness >= 164);
```

Selection follows **Deb's feasibility rules**:

1. A feasible genome beats an infeasible one.
2. Two infeasible genomes are ranked by total violation.
3. Two feasible genomes are ranked by fitness.

These rules apply to tournaments, truncation, elitism and `Best`, so there is no penalty weight to tune.
`BestIsFeasible`, `BestViolation`, `GetViolation(i)` and `Violations` report feasibility. Use constraints
for limits a genome can break and still be worth comparing, and repair when fixing a genome is cheap and
always possible. Hand-written `IProblem<T>` implementations get no-op defaults for both.

### Options: generated defaults, problem overrides
The generator gives every genome a `static GaOptions RecommendedOptions`, derived at compile time
from its complexity:

- **D**: decision variables. Every real or integer scalar counts once, and each binary or enum gene
  counts once regardless of its bit count.
- **U**: mutable units, meaning scalars, enum genes and the bits of binary genes.

| Option | Recommended value |
|---|---|
| `PopulationSize` | 10 × D, rounded up to 10, clamped to [50, 1000] |
| `EliteCount` | 1% of the population, at least 1 |
| `Selection` | `Selection.Tournament(size)`: size 2 below 200 individuals, 3 from 200 up |
| `MutationRate` | 1 / U (one mutated unit per child on average) |
| `CrossoverRate` | 0.9 |
| `MaxGenerations` | 50 × D, rounded up to 100, clamped to [200, 5000] |

The generated `<remarks>` on `RecommendedOptions` show the actual numbers and how each was derived.
These rules live in one place (`GA.Generators/OptionsHeuristic.cs`).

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
1 / number of genes) and applies per scalar, per enum gene or per bit.

| | Real | Integer | Binary | Enum |
|---|---|---|---|---|
| Mutation | **`[GaussianMutation(σ)]`**, `[RandomResetMutation]`, `[Mutation<T>]` | **`[RandomResetMutation]`**, `[CreepMutation(step)]`, `[Mutation<T>]` | **bit flip** | **`[RandomResetMutation]`** (always to a different member) |
| Crossover | **`[BlendCrossover(α)]`**, `[SbxCrossover(η)]`, `[ArithmeticCrossover]`, `[UniformCrossover]`, `[SinglePointCrossover]`, `[TwoPointCrossover]`, `[Crossover<T>]` | **`[UniformCrossover]`**, `[ArithmeticCrossover]`, `[SinglePointCrossover]`, `[TwoPointCrossover]`, `[Crossover<T>]` | **`[UniformCrossover]`**, `[SinglePointCrossover]`, `[TwoPointCrossover]` | **`[UniformCrossover]`** (whole value from one parent) |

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

- parent selection chosen with `Selection` (see below; by feasibility first when the problem has constraints)
- elitism (`EliteCount`, default 2)
- crossover probability (`CrossoverRate`, default 0.9)
- parallel breeding and evaluation

| `Selection = …` | Parents are drawn |
|---|---|
| `Selection.Tournament(size)` (default, size 3) | as the best of `size` random individuals |
| `Selection.RouletteWheel` | in proportion to fitness, scaled so the worst individual weighs 0 |
| `Selection.StochasticUniversalSampling` | like the roulette wheel, but with equally spaced pointers (less sampling noise) |
| `Selection.Truncation(fraction)` | uniformly from the best `fraction` (default 0.5) of the population |
| `Selection.Elite` | uniformly from the `EliteCount` best; very greedy unless `EliteCount` is raised |

```csharp
var ga = GeneticAlgorithm.Create<Rastrigin>(o => o with { Selection = Selection.Truncation(0.3f) });
```

For a custom method implement `ISelection` (immutable parameters) and `IParentSelector` (per-engine state).
`Prepare` runs once per generation; `Select` runs in parallel and returns a parent's index:

```csharp
sealed record RandomSelection : ISelection, IParentSelector
{
    public IParentSelector CreateSelector(int populationSize, int eliteCount) => this; // stateless
    public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
        => rng.NextInt(population.Scores.Length);
}
```

Elitism is independent of the method: the `EliteCount` best are always copied over unchanged. With constraints,
the two wheel methods never give an infeasible genome a larger slice than a feasible one.

Every individual gets its own `Rng(seed, generation, index)`, with a separate stream for repair, so
a run with the same seed is identical whether it runs in parallel or sequentially.

## Diagnostics

| Id | Meaning |
|---|---|
| GA001 / GA002 / GA003 | Genome must be a non-generic `ref partial struct`; containing types must be `partial` |
| GA004 / GA005 | Gene must be a `partial` instance property; `[Gene]` and `[BinaryGene]` are exclusive |
| GA006 / GA007 / GA008 | Invalid gene shape (e.g. `Span<T>` without `Length`) or operator parameter (e.g. non-finite σ), unsupported type, invalid binary gene (e.g. `Bits` outside 1-52) |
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
| GA028 | Domain not representable in the gene type (e.g. `int` bounds outside Int32 or not whole numbers, `float` bounds beyond `float.MaxValue`) |
| GA029 | Gene item struct has a non-default layout (`LayoutKind.Explicit`, `Size`, `[InlineArray]`), so it is not a contiguous run of scalars |
| GA030 | Custom operator type is an interface or abstract class |
| GA031 | `[Fitness]` genome is less accessible than its `[Problem]` class (the generated `IProblem<T>` would not compile) |
| GA032 / GA033 | `[Domain]` on a property without `[Gene]` / `[BinaryGene]`; integer gene without `[Domain]` |
| GA034 | Invalid enum gene: `[BinaryGene]`, `Span` / `ref` shape, `[Domain]`, or an enum with no members |
| GA035 / GA036 | Invalid `[Constraint]` / `[Repair]` signature; it takes a genome the problem has no `[Fitness]` method for |
| GA037 / GA038 | More than one `[Repair]` method for a genome; `[Constraint]` / `[Repair]` declared on a genome instead of a problem |

Invalid genes still get a throwing stub (and an invalid genome `[Fitness]` a throwing `DefaultProblem`),
so the genome keeps implementing `IGenome<T>` and you see the GA diagnostic rather than a pile of
"partial member has no implementation" or CS0311 errors at every use site.

## Roadmap
- Permutation genes (`[PermutationGene]` with OX / PMX / cycle crossover, swap / inversion mutation)
- Multi-objective `[Objective]` methods on problems (NSGA-II, with constrained domination from `[Constraint]`)
- Per-item domains for `Span` genes (e.g. a different max count per item)
- Problem-aware operators (e.g. `[Mutation] void TwoOpt(Tour g, ref Rng rng)` on the problem)
- User-written `[BatchFitness]` for SIMD/GPU evaluation of a whole chunk
- Merging adjacent genes with identical operators into a single call; BenchmarkDotNet suite
