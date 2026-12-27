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

    [Binary(Bits = 20), Gene, Domain(-5, 5)]     // 20-bit Gray-coded fixed point, bit-flip mutation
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
| `GA.Samples` | Point spreading, Rastrigin, curve fitting, plus constraint and repair samples: backpack (all three; a greedy starting pack via `[Initialize]`), tin can (`[Constraint]` only), team split (`[Repair]` with an `Rng`), a travelling salesman problem on a circle with a known optimum (`[Permutation]`), a car made of an engine and four wheels with known targets (nested genomes), and genes sized at run time (`Gene.Runtime`): one tour genome solving 20 and 50 cities, Rastrigin with the dimension picked at run time, and making change with a list of coins whose longest length depends on the amount. Generated code lands in `obj/.../generated` |
| `GA.Playground` | Interactive desktop samples (Avalonia): evolving images, travelling salesman, walking creatures and box cars (nested genomes), a truss bridge (constraints), smart rockets, function landscape, epicycles, Game of Life, orbital slingshot, art gallery lights, robot arm illumination (`MapElites`), optical lens designer (`Nsga2`), lunar lander swarm (`DifferentialEvolution`), botanical forest atlas (`MapElites` with `[Binary]` and mixed structs), circular loom string art (`IslandModel` with custom crossover and sequence mutations), 3-objective airfoil studio (3D `Nsga2` Pareto surface), and a selection race |
| `GA.Tests` | Generator diagnostics, bit operators, engine determinism and correctness |
| `GA.Benchmarks` | BenchmarkDotNet: a whole generation (`EngineBenchmarks`), and each operator, record copies and evaluation on their own (`OperatorBenchmarks`). Also solution quality at fixed evaluation budgets (`QualityHarness`) |

```sh
dotnet test
dotnet run -c Release --project GA.Samples
dotnet run -c Release --project GA.Playground
dotnet run -c Release --project GA.Benchmarks -- --filter '*'                      # all benchmarks
dotnet run -c Release --project GA.Benchmarks -- --filter '*OperatorBenchmarks*'   # one class
dotnet run -c Release --project GA.Benchmarks -- quality                           # solution quality of the defaults
```

The benchmarks use a BenchmarkDotNet 0.16 preview, because 0.15 doesn't recognise .NET 11. A steady-state
serial generation allocates nothing; `[MemoryDiagnoser]` reports it, and a test guards it.

Requires the .NET 11 SDK. The library uses `allows ref struct`, static abstract interface members
and partial properties.

## Concepts

### Genome: the representation
A `ref partial struct` (preferably `readonly`) is a **view** over one individual's slice of the
population storage. It lives only as long as you hold it. The population is one pinned,
cache-line-aligned buffer holding a fixed-size *record* per individual, and each gene is one
contiguous *block* at a fixed offset in it:

```
individual i at byte i * RecordSize:
┌───────────────┬──────────────┬──────────────┬─────────┬────────────────┐
│ bit block     │ 8-byte genes │ 4, 2, 1-byte │ padding │ nested genomes │  RecordSize = multiple of 8
│ (ulong words) │ (double, …)  │ genes        │         │                │
└───────────────┴──────────────┴──────────────┴─────────┴────────────────┘
```

Binary, enum and `bool` genes are packed together in the bit block, followed by the `BitSet`s, each on its own word. The other genes are ordered by the size of their
scalars, then by declaration, so no padding is needed between them; they are padded
to a multiple of 8 as a whole. All of an individual's genes are adjacent in memory, and copying an individual is one block copy. To the
engine a record is just `RecordSize` bytes; only the generated genome knows what is inside. The view holds a single
`ref byte` to its record, and the generator bakes every gene's byte offset in as a constant, so reading a scalar gene
compiles to a single load without bounds checks, and an operator runs one tight loop over a gene's span.
Scores and constraint violations are kept in separate dense `double[]` arrays, not in the records,
because tournament selection reads them at random indices.

| Gene shape | Example |
|---|---|
| `Span<T>` with `Length` | `[Gene(Length = 32), Domain(-10, 10)] public partial Span<Point> Points { get; }` |
| `Span<T>` of variable length | `[Gene(MinLength = 1, MaxLength = 50), Domain(0, 999)] public partial Span<int> Stops { get; }` |
| `Span<T>` sized at run time | `[Gene(Length = Gene.Runtime), Domain(0, 1)] public partial Span<float> Weights { get; }` |
| `ReadOnlySpan<T>`, when your code never writes the gene | `[Gene(Length = 32), Domain(-1, 1)] public partial ReadOnlySpan<float> Weights { get; }` |
| `ref T` | `[Gene, Domain(0, 100)] public partial ref int Count { get; }` |
| `T { get; set; }` | `[Gene, Domain(-1, 1)] public partial double Bias { get; set; }` |
| Binary scalar | `[Binary(Bits = 12), Gene, Domain(0, 1)] public partial float Ratio { get; set; }` |
| Enum | `[Gene] public partial Direction Heading { get; set; }` |
| Enums | `[Gene(Length = 50)] public partial Span<Worker> Assignment { get; }` |
| Structs with mixed fields | `[Gene(Length = 8)] public partial Span<Layer> Layers { get; }` |
| Flag | `[Gene] public partial bool Enabled { get; set; }` |
| Flags | `[Gene(Length = 200)] public partial BitSet Selected { get; }` |
| Permutation | `[Permutation, Gene(Length = 30)] public partial Span<int> Tour { get; }` |
| Nested genome | `[Gene] public partial Engine Engine { get; }` |
| Nested genomes | `[Gene(Length = 4)] public partial GenomeSpan<Wheel> Wheels { get; }` |

`T` can be `float`, `double`, any integer type from `sbyte` to `ulong`, or any struct whose fields all share one of those types, for
example `record struct Point(float X, float Y)`. Nested structs are fine too. A `Span<Point>` is just
a view over contiguous floats.

An `[InlineArray(N)]` struct counts as N fields, as the item itself or as a field of it (up to 1 MiB). Keep it out of
`record struct`s that you compare: .NET doesn't support `Equals` on inline arrays, so `==` would throw.

```csharp
[InlineArray(6)] public struct Corners { private Point _first; }
public struct Polygon { public float R, G, B, A; public Corners Corners; }   // 16 floats
```

A struct declared in the same project can also have **fields of different types**, with `[Domain]` and operators on the fields:

```csharp
public record struct Layer([Domain(1, 64)] int Units, [Domain(0, 0.5)] float Dropout, bool Bias, Activation Activation);
```

Fields can be numbers, `bool`, enums and other structs. The items are stored as they are, so `Span<Layer>` is still a direct
view. Every field is bred on its own, so a child can get `Units` and `Dropout` of one item from different parents. The same
happens when the fields share one type but one of them has its own `[Domain]` or operator. The gene itself then takes no
`[Domain]` or operator. Operators run once per field and item, so for long lists a separate `Span` gene per field can be faster.

The values a gene may take are set with `[Domain(min, max)]` (both inclusive), separately from the
`[Gene]` attribute (plus `[Binary]` or `[Permutation]`) that picks the representation. Real genes without `[Domain]` use
[-1, 1]; integer genes must declare one (GA033). Integer bounds are exact up to the limits of `long` and `ulong`.
Binary genes take the same types, as single values.

An enum gene's values are the enum's declared members, so it takes no `[Domain]`. It stores the
*index* of a member in the bit block, using the fewest bits that fit them (4 members → 2 bits, 5 → 3).
Members that share a value count once, and `[Flags]` combinations that aren't declared are never
produced. Its operators only ever write a whole valid index, so the gene always holds a declared
value. Setting an undeclared value such as `(Direction)42` throws.

Several enum values are a `Span<TEnum>` gene. It stores the values themselves, in the enum's underlying type, so an
`enum Worker : byte` takes one byte per item. Every item is a decision variable and a mutable unit. The operators only write
declared values, but your own code can write any value through the span; declare it as `ReadOnlySpan<TEnum>` to prevent that.

A **binary gene** is Gray-coded by default, so neighbouring values differ in one bit. `[Binary(Gray = false)]` uses
regular binary coding instead, where one flipped bit can change the value by up to half the domain.

A **`bool` gene** takes one bit, and a **`BitSet`** one bit per flag. Neither takes a `[Domain]`; they use the operators of
binary genes, and every flag counts as one decision variable and one mutable unit. A `BitSet` is a view with an indexer,
`Set`, `Flip`, `CountSet()`, `Clear()`, `And` / `Or` / `Xor` and `SetBits`, which enumerates the set flags:

```csharp
foreach (int i in pack.Selected.SetBits) weight += Weights[i];
pack.Selected.Set(7, true);          // or: var selected = pack.Selected; selected[7] = true;
```

It works on whole 64-bit words, with popcnt, tzcnt and SIMD where the CPU has them.

A **permutation gene** is always a permutation of `0..n-1` (each value exactly once), stored as ints. It is
declared as `[Permutation, Gene(Length = n)] public partial Span<int> Name { get; }` with n >= 1, takes no `[Domain]`,
and cannot be combined with `[Binary]` (GA044). It starts as a random permutation (Fisher-Yates), and
its crossovers and mutations keep it one, so no repair or penalty is needed for orderings such as tours, schedules
or assignments. Writing duplicates or out-of-range values through the span breaks that promise: a crossover then
either throws (`IndexOutOfRangeException` or `InvalidOperationException`) or returns a child that is not a permutation
either. It never writes out of bounds or hangs. A permutation gene has `MutationRateFactor` like the other genes.

A **variable-length gene** is a `Span<T>` or `ReadOnlySpan<T>` gene with `MaxLength` (and optionally `MinLength`, default 0)
instead of `Length`. Its length changes during evolution: think of routes with an unknown number of stops, rule lists, or a
variable number of polygons. `Stops.Length` is the current length. The genome gets two members per such gene:

```csharp
g.SetStopsLength(12);              // throws ArgumentOutOfRangeException outside [MinLength, MaxLength]
int cap = Route.StopsMaxLength;    // a constant: 50
```

The record stays fixed-size: it holds an `int` length and room for `MaxLength` items, so the engine, copies and checkpoints
treat it like any other gene, and `D` and `U` count `MaxLength` items. The items past the current length are always zero
bytes. Every generated operator keeps it so, and `SetStopsLength` clears the items that a shorter length drops. A longer
length exposes zero items, which may lie outside the domain, so write them. Because of the zero tail, two genes with the
same items are equal byte for byte, so duplicate detection and `SkipUnchangedChildren` work as for fixed genes.

Items can be reals, integers, structs (also with fields bred on their own) and enums. Permutation, binary, `bool`,
`BitSet`, nested genome and single-value genes cannot be variable-length, and `Length` and `MaxLength` cannot be combined (GA059).

- **Initialisation**: a uniform length in `[MinLength, MaxLength]`, then items as for a fixed gene (uniform in the domain, or
  from the item's `[Random]` method).
- **Crossover**: **cut-and-splice** by default, for every item type. The child is a prefix of parent A followed by a suffix of
  parent B: the cut in A is uniform, and the cut in B is uniform among those that keep the child's length in range. Items move
  whole. Positions in two lists of different lengths rarely mean the same thing, so BLX on aligned positions isn't the
  default here. `[SinglePointCrossover]` is the same. With `[UniformCrossover]`, `[TwoPointCrossover]`, `[BlendCrossover]`,
  `[SbxCrossover]` or `[ArithmeticCrossover]` the child takes the length of a random parent P; the common prefix of both
  parents is bred as on a fixed gene, and the rest comes from P.
- **Mutation**: the gene's mutation (Gaussian, creep, random reset, sequence mutations, ...) runs on the live items. Then
  `[LengthMutation(Insert = 0.05, Delete = 0.05)]`, applied by default with these values: with probability
  `Insert × MutationRateFactor` a new random item is inserted at a random position (while the gene is shorter than
  `MaxLength`), then with probability `Delete × MutationRateFactor` an item at a random position is removed (while it is
  longer than `MinLength`). These are fixed probabilities per child, not scaled by `MutationRate`, so a decaying rate doesn't
  freeze the length. `[LengthMutation(Insert = 0, Delete = 0)]` turns it off. It counts as one mutable unit.

Custom `[Mutation<T>]` and `[Crossover<T>]` operators and the permutation crossovers are not supported on variable-length
genes (GA060).

### Genes sized at run time

When a length is only known at run time, for example the number of cities in the file a TSP reads, use
`Gene.Runtime` for `Length` or `MaxLength`:

```csharp
[Genome]
public readonly ref partial struct Delivery
{
    [Gene, Domain(0, 1)] public partial ref float Slack { get; }                         // constant size: unchanged
    [Permutation, Gene(Length = Gene.Runtime)] public partial Span<int> Order { get; }
    [Gene(Length = Gene.Runtime), Domain(5, 30)] public partial Span<float> Speeds { get; }
    [Gene(MinLength = 1, MaxLength = Gene.Runtime), Domain(0, 99)] public partial Span<short> Stops { get; }
}

[Problem]
public sealed partial class DeliveryProblem
{
    public required Point[] Cities;

    [Shape]                                                    // called once, when the engine is created
    public Delivery.Shape Shape() => new(orderLength: Cities.Length, speedsLength: Cities.Length, stopsMaxLength: 50);

    [Fitness(Goal.Minimize)] public double Time(Delivery d) { /* ... */ }
}
```

The generator adds a nested `Shape` class to the genome. Its constructor takes one length per runtime gene, named after the
gene (`{name}Length`, or `{name}MaxLength` for a variable-length gene), checks it (at least 1, and the record at most 1 GiB),
and works out the layout once. The engine lays out the population by the shape and every view carries it, so engines with
different shapes can run side by side. `Shape` has the lengths as properties, plus `RecordSize`, `GeneCount` and
`RecommendedOptions` (the same rules as for constant lengths, so a shape gives exactly the options of the genome with those
lengths written as constants). The genome's own static `RecordSize`, `GeneCount` and `RecommendedOptions` throw.

The generated code stays as fast as possible:

- **Other genes are untouched.** The runtime genes follow everything else in the record (own genes, then nested genomes),
  largest scalar first, so every other gene keeps its constant offset. The first runtime gene has a constant offset too. A
  variable-length gene's `int` length stays among the constant-size genes. A genome without runtime genes gets exactly the
  same code as before.
- **One load, not one per scalar.** A runtime gene's operators read its offset and length from the shape, once per call,
  and then run the same loops over spans as for constant lengths. The domains are still constants. The view is 16 bytes
  instead of 8 (the record and the shape).
- **Read a gene once** in your fitness code (`var order = d.Order;`), as with any span, so the length is read once too.

Runtime lengths work on `Span` genes of reals, integers, enums, permutations and structs whose fields share one type, fixed
or variable-length. `BitSet` genes, `GenomeSpan<T>` genes, structs with fields bred on their own, and `MinLength` cannot be
sized at run time yet, and a genome with runtime genes cannot be nested (GA061, GA045).

A genome with runtime genes and its own `[Fitness]` takes the shape when the engine is created:
`GeneticAlgorithm.Create<Ones>(new Ones.Shape(valuesLength: 25))`. To resume such a run, pass `Ones.CreateProblem(shape)` to
`GeneticAlgorithm.Resume`. Checkpoints include the lengths: a run is only resumed with the same shape.

Every genome has a generated `CopyTo(destination)`, which copies all genes, nested ones included, as one block:
`solution.Genome.CopyTo(g)`. Like other writes through a view, it doesn't update a stored fitness.

### Nested genomes
A genome can contain other genomes, so a car is built from an engine and four wheels that each keep their own genes,
domains and operators:

```csharp
[Genome] public readonly ref partial struct Engine { [Gene, Domain(50, 400)] public partial ref float Power { get; } }
[Genome] public readonly ref partial struct Wheel  { [Gene, Domain(1.5, 3.5)] public partial ref float Pressure { get; } }

[Genome]
public readonly ref partial struct Car
{
    [Gene, Domain(0.2, 0.5)] public partial ref float Drag { get; }
    [Gene] public partial Engine Engine { get; }                          // one nested genome
    [Gene(Length = 4)] public partial GenomeSpan<Wheel> Wheels { get; }   // several
}

double total = car.Engine.Power;
foreach (var wheel in car.Wheels) total += wheel.Pressure;     // or car.Wheels[i]; Length is 4
```

A `Span` of ref structs is impossible, so several children are a `GenomeSpan<T>`: `Length`, a bounds-checked indexer that
returns a view (an `IndexOutOfRangeException` outside `[0, Length)`), and `foreach`, all without allocating. Nested
genomes are views like any other: writes go straight to the parent's record.

- **Storage.** The parent's own genes keep their layout at the start of the record. The nested blocks follow in
  declaration order, each a contiguous child record (`Length` of them for a `GenomeSpan`), and the generator bakes their
  offsets in as constants. The record size is the sum: own genes + every child's `RecordSize` x its `Length`. Children can
  nest further, to any depth up to 32, and a genome may consist only of nested genomes.
- **Operators.** The parent's `Randomize`, `Mutate` (both overloads) and `Crossover` call the child's generated ones on
  each nested view, after the parent's own genes and in declaration order. A child therefore keeps its own per-gene
  operators, custom operators and `MutationRateFactor`s. Nothing is chosen at the nested gene: operator attributes and
  `[Domain]` on it are errors (GA012, GA045).
- **Rate factor.** `[Gene(MutationRateFactor = 0.5)]` on a nested gene gives the child (every child of a `GenomeSpan`)
  the rate `min(1, MutationRate x factor)`, which the child's genes then scale further by their own factors. With 0 the
  child is never mutated, but crossover still applies.
- **Complexity.** D and U (and so `PopulationSize`, `MaxGenerations` and the default mutation rate) include every child
  in full, once per child: a `GenomeSpan<Wheel>` of 4 counts as 4 wheels. A child's own `[Fitness]` and `[Options]` are
  ignored (only the parent's problem scores a car). The parent's `ToString` prints each child with the child's `ToString`.
- **Same project.** The generator needs the child's source, so a child must be declared in the same project (assembly)
  as its parent, and must itself be a usable `[Genome]`. A genome that contains itself, directly or through other
  genomes, is rejected (GA046): its record would be infinite.
- **Invalid nested genes** become throwing stubs, like other invalid genes. A child's own diagnostics are reported on the
  child only, and a child with an invalid gene of its own is still usable as a child (the invalid gene takes no space).

The generated layout table lists the nested members with their byte range and size, and each accessor has `<remarks>`.

### Problem: data and objective
A `sealed partial class` holds the data and one `[Fitness]` (or `[Evaluate]`, see below) method per genome type it can evaluate.
The parameter type links the two. One problem can serve several encodings, each with its own `Goal`.
The generator implements `IProblem<TGenome>` with a batched `Evaluate(population, scores, start, end)`
loop that calls your method directly. The engine calls that loop once per chunk of 1 to 512 individuals,
so there's no virtual call per evaluation even though the problem is a class.

Chunks run in parallel, so **fitness, constraint, repair and initialize methods must be safe to call concurrently**.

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

Here `Totals` runs twice per genome. When fitness and constraints come out of the same computation, use one `[Evaluate]` method
instead. It returns a struct whose members say what they are:

```csharp
public readonly record struct PackResult([Fitness(Goal.Maximize)] int Value, [Constraint] int Overweight);

[Evaluate]
public PackResult Evaluate(BackpackGenome g)
{
    var (weight, value) = Totals(g);
    return new(value, weight - Capacity);
}
```

The struct needs exactly one `[Fitness]` and any number of `[Constraint]` fields, properties or record parameters, of type
`float`, `double` or `int`. Each constraint is clamped on its own, then they are summed. Other members are ignored, so the struct
can carry values for your own display. The engine calls the method once per genome; nothing is allocated. `[Constraint]`
methods for the same genome still count. A genome has either a `[Fitness]` or an `[Evaluate]` method per problem.

Selection follows **Deb's feasibility rules**:

1. A feasible genome beats an infeasible one.
2. Two infeasible genomes are ranked by total violation.
3. Two feasible genomes are ranked by fitness.

These rules apply to tournaments, truncation, elitism and `Best`, so there is no penalty weight to tune.
`BestIsFeasible`, `BestViolation`, `GetViolation(i)` and `Violations` report feasibility. Use constraints
for limits a genome can break and still be worth comparing, and repair when fixing a genome is cheap and
always possible. Hand-written `IProblem<T>` implementations get no-op defaults for both.

### Workspaces: reusable buffers
An evaluation that needs a large buffer or a simulation object shouldn't allocate one per genome. A `[Workspace]` method creates
it, and `[Fitness]`, `[Evaluate]`, `[Constraint]` and `[Repair]` methods take it as an extra parameter, matched by type:

```csharp
[Workspace] private float[] CreateCanvas() => new float[_width * _height];

[Fitness] public double Similarity(Painting g, float[] canvas) { /* ... */ }
```

When several `[Workspace]` methods return the same type, the parameter names one; leaving that out is an error (GA053):

```csharp
[Workspace] private float[] CreateCanvas() => new float[_width * _height];
[Workspace] private float[] CreateDepth()  => new float[_width * _height];

[Fitness]
public double Similarity(Painting g, [Workspace(nameof(CreateCanvas))] float[] canvas, [Workspace(nameof(CreateDepth))] float[] depth)
```

`[Workspace("name")]` on the method replaces the method name. The method takes no parameters and returns exactly the type of the
parameter, which must be a reference type. It runs once per thread and problem instance, and the generated loop looks the object
up once per chunk. The object keeps its content from the previous genome, so reset what you read; a result that depends on old content
is not reproducible. Workspaces are not disposed. Methods of the same problem on the same thread share one object.

### Random values of your own: `[Random]`
Initial values are uniform in each gene's domain. A `[Random]` method replaces that; it always gets its own `ref Rng`, so
seeded runs stay reproducible. Where it goes decides what it creates:

```csharp
public readonly record struct Point(float X, float Y)
{
    [Random] public static Point Create(ref Rng rng)       // one item of a gene, e.g. [Gene(Length = 8), Domain(-1, 1)] Span<Point>
    {
        var (sin, cos) = MathF.SinCos(rng.NextFloat() * MathF.Tau);
        return new Point(cos, sin);                        // on the unit circle
    }
}

[Genome]
public readonly ref partial struct Wheel                   // also when nested in another genome
{
    [Gene, Domain(0, 1)] public partial ref float Radius { get; }
    [Random] void Start(ref Rng rng) => Radius = 0.5f + 0.1f * rng.NextFloat(); // writes every gene
}

[Problem]
public sealed partial class Packing
{
    [Random] public void Create(Pack g, ref Rng rng, int[] order) { /* ... */ } // [Workspace] objects work too
}
```

- **A gene's struct:** used for the initial population and for `[RandomResetMutation]`, which then replaces whole items. An item
  of k scalars is replaced with probability `rate × k`, so as many scalars change on average as without `[Random]`. A struct
  with operators per field takes `[RandomResetMutation]` on the gene for this; its fields are then not mutated on their own.
  Only the item's own struct counts, not structs inside it.
- **A genome:** constructs the whole genome for the initial population. Nothing is randomized before it, so it must write every
  gene (an unwritten one stays 0 in a new population, which is not a valid permutation). Construct nested genomes by hand too, or
  call their `Randomize`, e.g. `Wheel.Randomize(Front, ref rng)`. Don't call the genome's own `Randomize` there: it would call itself.
- **A problem:** the same, with access to the problem's data and `[Workspace]` objects. It replaces the genome's `[Random]` method
  and all generated randomization. For individuals that should be random after all, call `Pack.Randomize(g, ref rng)`.
- **Order:** `[Random]`, then `[Initialize]`, then `[Repair]`, then evaluation.

Values are not clamped to the domain, but later mutations and crossovers may clamp them. At most one `[Random]` method per struct and
genome, and per genome of a problem. Use `[Initialize]` instead to put known solutions at certain indices.

### Seeding the initial population
To start from known solutions, add an `[Initialize]` method to the problem. It takes the genome plus the
individual's index, a `ref Rng`, or both: `void Name(TGenome g, int index)`, `void Name(TGenome g, ref Rng rng)`
or `void Name(TGenome g, int index, ref Rng rng)` (at most one per genome). It is called once for every
individual of the initial population, with `index` running over `0 .. PopulationSize - 1`.

Each individual is first randomized completely (or constructed by `[Random]`), then `[Initialize]` runs, then `[Repair]`, then evaluation.
So whatever the method leaves alone keeps its random value: return early for indices without a known solution,
or write only some genes. There is nothing to track.

```csharp
[Problem]
public sealed partial class BackpackProblem
{
    [Initialize]
    public void GreedyStart(BackpackGenome g, int index)
    {
        if (index != 0) return;           // individual 0 is the greedy pack, the rest stay random
        /* fill g.Items by value per kg */
    }
}
```

Values you write are not clamped to the genes' domains (a `[Repair]` method can do that), and the method only
runs for the initial population, in parallel: it must only touch the genome it is given. The `Rng` is seeded
per individual, so results are the same with `Parallel = false`. A seeded solution takes part in elitism like
any other individual, so a seeded optimum is never lost.

### Options: generated defaults, problem overrides
The generator gives every genome a `static GaOptions RecommendedOptions`, derived at compile time
from its complexity:

- **D**: decision variables. Every real or integer scalar counts once, and each binary or enum gene
  counts once regardless of its bit count. Every `bool` / `BitSet` flag counts once.
- **U**: mutable units, meaning scalars, enum genes and the bits of binary genes. What the mutation rate applies to.
- **B**: real scalars bred by BLX-α, the default real crossover. They count twice in the mutation rate.

Nested genomes add their children's D and U, times each `Length`. A permutation gene of n items is n decision variables (D) but exactly **one** mutable unit (U): a mutation
rearranges it at most once per child. A real or integer `Span` gene with a sequence mutation (below) counts the same
way: its scalars are in D, and the whole gene is one unit. With few units, 1 / U would rearrange nearly every child, so
the default mutation rate of a genome with such a gene is capped at 0.2. On a 200-city tour that is 60% better than 1.

| Option | Recommended value |
|---|---|
| `PopulationSize` | 10 × D, rounded up to 10, clamped to [50, 200] |
| `EliteCount` | 1% of the population, at least 1 |
| `Selection` | `Selection.Tournament(5)` at every population |
| `MutationRate` | 1 / (U + B): one mutated unit per child on average, half a unit on BLX reals; at most 0.2 with a permutation or sequence-mutated gene |
| `CrossoverRate` | 0.9 |
| `MaxGenerations` | 50 × D, rounded up to 100, clamped to [200, 5000] |

BLX-α spreads children beyond their parents, so it explores on its own and needs fewer mutations. Measured on eight
test functions with 10, 20 and 50 variables (`GA.Benchmarks -- quality scale --problem real`), half the rate ended better
on 23 of the 24 after 1 million evaluations, mostly by orders of magnitude (Ackley with 50 variables after 100,000 evaluations: 2e-8 against 7e-3).
The exception was Rosenbrock with 10 variables (2.2 against 0.08 after 1 million). With SBX a lower rate was worse everywhere,
so other crossovers keep 1 / U.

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
1 / number of mutable units) and applies per scalar, per enum gene, per bit, and once per permutation or sequence-mutated gene.
The length mutation of variable-length genes has its own fixed probabilities (see above).

| | Real | Integer | Binary, `bool`, `BitSet` | Enum | Permutation |
|---|---|---|---|---|---|
| Mutation | **`[GaussianMutation(σ)]`**, `[PolynomialMutation(η)]`, `[RandomResetMutation]`, `[Mutation<T>]`, sequence mutations (`Span` genes) | **`[RandomResetMutation]`**, `[CreepMutation(step)]`, `[Mutation<T>]`, sequence mutations (`Span` genes) | **bit flip** | **`[RandomResetMutation]`** (always to a different member) | **`[InversionMutation]`**, `[SwapMutation]`, `[InsertionMutation]`, `[DisplacementMutation]`, `[OrOptMutation]`, `[ScrambleMutation]` |
| Crossover | **`[BlendCrossover(α)]`**, `[SbxCrossover(η)]`, `[ArithmeticCrossover]`, `[UniformCrossover]`, `[SinglePointCrossover]`, `[TwoPointCrossover]`, `[Crossover<T>]` | **`[UniformCrossover]`**, `[ArithmeticCrossover]`, `[SinglePointCrossover]`, `[TwoPointCrossover]`, `[Crossover<T>]` | **`[UniformCrossover]`**, `[SinglePointCrossover]`, `[TwoPointCrossover]` | **`[UniformCrossover]`** (whole value from one parent); `Span<TEnum>` also `[SinglePointCrossover]`, `[TwoPointCrossover]` | **`[OrderCrossover]`** (OX1), `[PartiallyMappedCrossover]` (PMX), `[CycleCrossover]` (CX), `[PositionBasedCrossover]` (POS), `[AlternatingPositionCrossover]` (AP), `[EdgeRecombinationCrossover]` (ERX) |

Defaults are in bold. Gaussian σ is relative to the domain width. Custom operators implement
`IMutation<T>` / `ICrossover<T>` with static methods, so they inline like the built-in ones.

**Struct items stay whole**, unless their fields are bred on their own (mixed types, or attributes on the fields). Uniform, single-point and two-point crossover move whole items, so a child never gets
`X` and `Y` of one `Point` from different parents. Opt out with e.g. `[UniformCrossover(PerScalar = true)]`.
Arithmetic, blend, SBX and custom crossovers work on the scalars.

**Permutation operators.** None of the other operators apply to a permutation gene, and these crossovers apply to
nothing else (GA012). Each crossover makes one child in O(n) and is valid by construction for valid parents; scratch
memory is `stackalloc`ed up to 256 items and rented from `ArrayPool<int>.Shared` beyond that, so `Step` still
allocates nothing. They are alias-safe (the child is assembled in scratch memory first), though the engine never aliases.

| Crossover | Child |
|---|---|
| OX1 | a random section of parent A stays at its positions; the other values follow in the order of parent B, starting after the section |
| PMX | a random section of A stays; every other position takes B's value, mapped through the section's value pairs when it would repeat one |
| CX | positions split into cycles (i leads to where A holds B's value i); cycles are taken alternately from A and B, the first from a random parent |
| POS | each position keeps A's value with probability 1/2; the other values follow in the order of B. With one child per crossover this is also order-based crossover (OX2) |
| AP | the parents' values in turn, skipping those already in the child |
| ERX | for closed tours: goes from value to value along neighbours in a parent, those in both parents first, else the one with the fewest unvisited neighbours |

| Mutation | Applied once per gene, with probability = rate |
|---|---|
| Inversion | reverses the items between two distinct random positions (a 2-opt move for tours) |
| Swap | exchanges the items at two distinct random positions |
| Insertion | moves one item to another position, shifting the items between |
| Displacement | moves a random section to another place, keeping its order |
| Or-opt | moves one to three neighbouring items to another place, reversed half of the time |
| Scramble | shuffles the items between two distinct random positions (the shuffle may leave them unchanged by chance) |

Swap, inversion, insertion, displacement and Or-opt always use distinct positions, so for n >= 2 they change the permutation; with
n = 1 nothing happens.

**Several mutations on one gene.** Sequence mutations can be combined:
`[Permutation, Gene(Length = 100), InversionMutation, OrOptMutation(Weight = 2)]`. The gene is still mutated at most once per child,
with the same rate; each time, one of the mutations is picked at random by `Weight` (default 1). The generated code is an `if` around the static
calls. They cannot be combined with per-scalar mutations such as Gaussian, and a gene has one crossover (GA011).

**Tours or assignments?** The default, inversion, suits tours, where neighbours matter. When the position itself matters (item i goes
to place `p[i]`), use `[SwapMutation]`: inversion moves many items at once. On a quadratic assignment problem of 60
items, the median result after 1 million evaluations was 16.9% above the reference cost with inversion and OX1, 4.0% with swap and OX1,
and 3.5% with swap and CX (`GA.Benchmarks -- quality tournament --problem assignment60`, tournament 5).

**Short or long runs?** Random tours of 100 cities, inversion mutation, median % above the reference tour over 20 seeds
(`GA.Benchmarks -- quality --problem tsp100`):

| Evaluations | OX1 (default) | ERX | POS | AP |
|---|---|---|---|---|
| 10,000 | 209 | **103** | 325 | 340 |
| 100,000 | 13.0 | **12.4** | 81.9 | 110 |
| 1,000,000 | 8.6 | 9.1 | 8.0 | 8.0 |

ERX pays off when evaluations are few. For long runs combine `[InversionMutation, OrOptMutation]`: 3.0% with OX1 and 3.5% with ERX
at 1 million evaluations, against 14.6% and 13.3% at 100,000. On their own with OX1, Or-opt (10.0%) and displacement (10.3%) ended behind inversion (8.6%).

**Real genes.** With 50 variables and 1 million evaluations, the defaults (Gaussian and BLX-α) and
`[SbxCrossover, PolynomialMutation]` both reach the optimum of Rastrigin, Ackley, Griewank, Sphere, Levy and
Schwefel 2.22. On Rosenbrock, where neighbouring variables depend on each other, the defaults end better (41 against 82),
and on the ill-conditioned ellipsoid they are faster. SBX is far ahead on Rastrigin at 100,000 evaluations (0.004 against 16).

**Sequence mutations on ordinary genes.** The same six mutation attributes also work on `[Gene(Length = n)] Span<T>`
genes of real and integer kind, e.g. `[Gene(Length = 20), Domain(0, 9), SwapMutation]`. They move whole items (a
`Point` stays whole), are applied once per gene with the gene's effective rate, and make the gene one mutable unit.
They are not applicable (GA012) to `ref` and value genes, binary genes and enum genes. They only rearrange values
that are already there, so new values come from crossover and initialisation alone; combine them with a
crossover that creates values, or accept that the value set is fixed by the initial population.

**Per-gene mutation rate.** `[Gene(MutationRateFactor = 0.5)]` (also with `[Binary]`) gives that gene the rate
`min(1, MutationRate × factor)`. With 0 the gene is never mutated, but crossover still applies. The default
rate counts such genes as if the factor were 1. A permutation gene takes `[Permutation, Gene(Length = n, MutationRateFactor = 0.5)]`.

**Rates that change during a run.** `GaOptions.MutationRate` is an `IRate`:

| `MutationRate = …` | Rate |
|---|---|
| `Rate.Fixed(0.02f)` | the same in every generation |
| `Rate.Decay(from: 0.10f, to: 0.01f)` | linear over `MaxGenerations` (or `generations: 500`), then constant |
| `Rate.Stagnation(normal: 0.02f, stuck: 0.10f, after: 50)` | `stuck` while the best hasn't improved for 50 generations |

For your own, implement `IRate`. `Get` is called once per generation on one thread, and `ga.MutationRate` shows the current
value. Let it depend only on its argument, so that seeded runs stay reproducible:

```csharp
sealed record Pulse(float Low, float High) : IRate
{
    public float Get(in RateContext run) => run.Generation % 100 < 10 ? High : Low;
}
```

### Generated code is documented
Like the Regex source generator, the output is meant to be read:

- each genome starts with a **layout table** (position, gene, type, totals, default mutation rate)
- every gene accessor has **`<remarks>`** shown in IntelliSense: storage, domain, encoding resolution,
  and both operators with their effective parameters
- each operator call in `Randomize` / `Mutate` / `Crossover` is preceded by a one-line explanation

### Engine
`GeneticAlgorithm<TGenome>` is generational and double-buffered:

- parent selection chosen with `Selection` (see below; by feasibility first when the problem has constraints)
- elitism (`EliteCount`, default 2)
- crossover probability (`CrossoverRate`, default 0.9)
- parallel breeding and evaluation; the engine measures how long individuals take and hands slow ones out in smaller chunks (down to 1), so all threads stay busy
- optional time budget: `MaxDuration` (default none, must be positive)

The engine keeps a copy of the **best individual ever seen**, including the initial population, in a buffer
of its own. `Best`, `BestFitness`, `BestViolation` and `BestIsFeasible` describe that copy, so they never get
worse, even with `EliteCount = 0`. `Best` is a live view: it stays valid as long as the engine lives, but shows
the new best after an improvement. `ga.SnapshotBest()` returns a `Solution<TGenome>` (`Genome`, `Fitness`,
`Violation`, `IsFeasible`) that never changes afterwards; it allocates, `Step` does not. `BestIndex` is
something else: the index of the best individual of the *current* generation (see `Scores`, `ga[i]`).

`Elapsed` is the time spent creating the initial population and inside `Step`. Every `Run` overload stops once
`Elapsed >= MaxDuration`, checked before each generation. A generation is never interrupted, so a run can
overshoot by one generation. The budget belongs to the engine, not to a `Run` call: after it is used up, a
further `Run` returns immediately. Calling `Step` directly ignores it.

Every `Run` overload also takes a `CancellationToken` and returns a `StopReason`: `Condition`, `Canceled`,
`MaxDuration` or `MaxGenerations` (the first that applies, in that order). Cancelling doesn't throw; it ends the run
after the current generation, `Best` is valid and the run can be continued. To stop on Ctrl+C:

```csharp
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
StopReason reason = ga.Run(stop: g => g.BestFitness < 1e-3, cts.Token);
```

`StagnantGenerations` counts the generations since `Best` last improved (by any amount), so a run can give up when it
is stuck: `ga.Run(stop: g => g.StagnantGenerations >= 200)`. `MaxGenerations` and `MaxDuration` still apply.

Two events let you follow a run, for example to draw it. Both are raised at the end of `Step`, on the thread that called
`Step` or `Run`:

```csharp
ga.BestImproved += g => Console.WriteLine($"{g.Generation}: {g.BestFitness}");   // only when Best improved
ga.GenerationCompleted += g => chart.Add(g.GetFitness(g.BestIndex));             // every generation, after BestImproved
```

The engine waits for the handlers, and their time doesn't count towards `Elapsed`. A slow visualization should copy what it
needs and draw on another thread; `GA.Playground` does that. `BestImproved` isn't raised for the initial population, which is
evaluated in the constructor. To stop from a handler, cancel the token given to `Run`.

Genes written through a view (`ga[i]`) between steps are not re-scored, so that individual's stored fitness
goes stale. The best-ever copy is not affected by such writes.

To put a known genome into a running population, with its right score, use one of these between steps:

```csharp
recipient.Inject(donor.Best);              // island migration: replaces the worst individual
ga.Inject(previous.Genome, count: 5);      // warm start: previous is a Solution<TGenome> of an earlier run
ga.Replace(index, genome);                 // replaces exactly this individual
```

The genome is repaired and evaluated by this engine's problem (once, however many copies), and `BestIndex` and `Best` are
updated. Nothing is allocated, up to 64 copies. A hand-written genome must implement `IGenome<T>.Copy` for this.

| `Selection = …` | Parents are drawn |
|---|---|
| `Selection.Tournament(size)` (the generated options use size 5; `size` is 3 when omitted) | as the best of `size` random individuals; 2.5 means 2 or 3, each half of the time |
| `Selection.Tournament(size, replacement: false)` | the same, but everyone takes part equally often (less sampling noise, a serial shuffle per generation) |
| `Selection.Truncation(fraction)` | uniformly from the best `fraction` (default 0.5) of the population |
| `Selection.Best(count)` | uniformly from the `count` best; very greedy when `count` is small |
| `Selection.Rank(pressure)` | by linear rank, from weight `2 - pressure` (worst) to `pressure` (best), `pressure` in [1, 2] (default 2); exact ties share an average weight; ignores score scale |
| `Selection.Proportional()` | in proportion to fitness, scaled so the worst individual weighs 0; sensitive to outliers |
| `Selection.SigmaScaled(deviations)` | by distance from the mean in standard deviations: the mean weighs 1, `deviations` (default 2) below it 0; tames very good outliers, not very bad ones |

```csharp
var ga = GeneticAlgorithm.Create<Rastrigin>(o => o with { Selection = Selection.Rank(1.8) });
```

The last three take a `Sampling`. `Sampling.Universal` (default) is stochastic universal sampling: everyone is first parent
of its expected number of children, rounded up or down. With `Sampling.Independent` every child spins the wheel on its own,
which is noisier; `Rank(2, Sampling.Independent)` selects like `Tournament(2)`, only slower.

The two parents of a child are different individuals whenever the method allows it, because crossing an individual with
itself only makes a copy. It still happens when one individual is the only candidate or has more than about half of the weight.

For a custom method derive from `Selection` (immutable parameters) and `Selector` (state of one engine). `SelectionSetup` holds
what stays fixed (`Population`, `Children`, `HasConstraints`, `MaxGenerations`), `SelectionContext` the current generation
(`Scores`, `Violations`, `IsBetter`, `Generation`, and `WorstToBest`, sorted only when used). `Prepare` can be overridden and runs
once per generation; `Select` runs in parallel and returns both parents of a child:

```csharp
sealed record RandomSelection : Selection
{
    public override Selector CreateSelector(in SelectionSetup setup) => new Uniform();

    private sealed class Uniform : Selector
    {
        public override Parents Select(in SelectionContext population, int child, ref Rng rng)
            => new(rng.NextInt(population.Count), rng.NextInt(population.Count));
    }
}
```

`SkipUnchangedChildren = true` copies the score of a child that is identical to one of its parents instead of evaluating
it again. With a deterministic fitness this never changes results. It pays off for expensive fitness (tens of microseconds
and up) and costs a few percent for cheap fitness, so it is off by default. Don't use it with a random fitness.

`MutateDuplicates = true` mutates a child again when it has exactly the same genes as another individual of the new
generation, before it is evaluated. Use it for genomes that converge to copies: permutations, small integer ranges, bits.
In 20 runs each with 1000 generations it was better on a 60-city TSP (17 better, 3 worse), a quadratic assignment problem
(14 / 6) and a 100-item knapsack (10 / 3), and worse on the real-valued Rastrigin function (3 / 17), so it is off by
default. With cheap fitness a generation takes up to about 15% longer. Duplicates can remain when the mutation rate is tiny
or there are fewer distinct genomes than individuals. The elite and the initial population are never changed.

Elitism is independent of the method: the `EliteCount` best are always copied over unchanged. With constraints,
the built-in weights never favour an infeasible genome over a feasible one.

Every individual gets its own `Rng(seed, generation, index)`, with a separate stream for repair, so
a run with the same seed is identical whether it runs in parallel or sequentially.

### Island model
`IslandModel<TGenome>` runs several `GeneticAlgorithm<TGenome>` subpopulations in parallel and periodically exchanges
their best individuals. Keeping populations partially isolated preserves separate basins of attraction and avoids
per-generation thread barriers between migrations.

```csharp
var islands = IslandModel.Create<Rastrigin>(
    new IslandOptions { Count = 4, MigrationInterval = 25, MigrantCount = 1, Topology = MigrationTopology.Ring, Seed = 1 },
    o => o with { PopulationSize = 50 });

islands.Run(500);
Console.WriteLine($"{islands.BestFitness} (from island {islands.BestIslandIndex}, {islands.Migrations} migrations)");
```

For problems with external data use `new IslandModel<MyGenome>(problem, options, configureIsland)`. Genomes sized at run
time take a `GenomeShape`: `IslandModel.Create<Ones>(new Ones.Shape(12), options)`.

To give each island different rates, selection pressure or population size (heterogeneous islands), pass a delegate that
takes the island index:

```csharp
float[] scales = [0.5f, 1.0f, 1.5f, 2.5f];
int[] tournaments = [7, 5, 3, 2];
var islands = new IslandModel<Assignment>(problem,
    new IslandOptions { Count = 4, MigrationInterval = 25, Topology = MigrationTopology.Ring, Seed = 1 },
    (i, o) => o with
    {
        PopulationSize = 50,
        Selection = Selection.Tournament(tournaments[i]),
        MutationRate = Rate.Fixed(Math.Min(1f, 0.05f * scales[i])),
    });
```

| `IslandOptions` | Default | Meaning |
|---|---|---|
| `Count` | `4` | Number of islands (`>= 1`); each island gets a distinct seed derived from `Seed` |
| `MigrationInterval` | `25` | Generations between migrations (`0` disables automatic migration; `Migrate()` still works) |
| `MigrantCount` | `1` | Distinct top individuals exported per island per migration |
| `Topology` | `Ring` | `Ring` (`i -> i+1`), `BidirectionalRing` (`i <-> i±1`), `Random` (random single cycle per round, no self-migration), or `AllToAll` |
| `Seed` | random | Master seed; derives per-island seeds and `Random` migration routing |
| `Parallel` | `true` | Runs islands in parallel (with each island's internal `Parallel` off); `MaxDegreeOfParallelism` caps threads |
| `MaxGenerations` / `MaxDuration` | problem's / none | Default generation budget and wall-clock limit for `Run` |

Migration snapshots every island's top `MigrantCount` individuals before replacing the worst slots of each recipient
(simultaneous exchange, so migrants never cascade across multiple hops in one round) and reuses the donor's already-computed
fitness and constraint violation without re-evaluating. Seeded runs are bit-identical sequentially, in parallel, and between
`Step()`-by-`Step()` and batched `Run()`; steady-state serial steps including migration allocate nothing.
`Best`, `BestFitness`, `BestViolation`, `BestIsFeasible`, `BestIslandIndex`, `StagnantGenerations`, `SnapshotBest()`,
`Elapsed`, `BestImproved`, `MigrationCompleted` and `GenerationCompleted` mirror `GeneticAlgorithm<TGenome>`.

At equal evaluation budgets (300,000 evaluations, 10 seeds), 4-island rings cut the median optimality gap on 60-city
quadratic assignment from `3.47%` to `1.92%` with swap+CX (10/10 seeds better) and from `15.50%` to `9.40%` with
heterogeneous inversion+CX (10/10), and on 50-city TSP from `3.51%` to `2.01%` with 4×100 islands (8/10).

### Differential Evolution
`DifferentialEvolution<TGenome>` evolves the same `[Genome]` and `[Problem]` types using difference-vector perturbation
(`DE/current-to-pbest/1/bin` with SHADE success-history adaptation by default). Because trial vectors move along
differences between population members, search automatically aligns with correlated valleys and non-separable
landscapes where coordinate-aligned crossovers (BLX-α, SBX) stall.

```csharp
var de = DifferentialEvolution.Create<Rosenbrock>(new DeOptions { Seed = 1 });
de.Run(3000);
Console.WriteLine($"{de.BestFitness} (F̄={de.MeanScaleFactor:F2}, CR̄={de.MeanCrossoverRate:F2}, archive={de.ArchiveCount})");
```

For problems with external data use `new DifferentialEvolution<MyGenome>(problem, options)`. Genomes sized at run
time take a `GenomeShape`: `DifferentialEvolution.Create<Ones>(new Ones.Shape(12), options)`.

| `DeOptions` | Default | Meaning |
|---|---|---|
| `PopulationSize` | half of problem default, clamped to `[20, 100]` | Number of target vectors (`>= 4`) |
| `MinPopulationSize` | `null` (fixed size) | Enables **L-SHADE** linear population size reduction down to `[4, PopulationSize]` across `MaxEvaluations` (or `PopulationSize * MaxGenerations`) |
| `MaxEvaluations` | `PopulationSize * MaxGenerations` | Explicit evaluation budget used by L-SHADE population reduction |
| `Strategy` | `CurrentToPBest1` | `CurrentToPBest1` (SHADE), `Rand1`, `Best1`, or `CurrentToBest1` |
| `ScaleFactor` | `null` (SHADE adaptive) | Fixed scale factor `F` in `(0, 2]`, or adaptive Cauchy draws from success history |
| `CrossoverRate` | `null` (SHADE adaptive) | Fixed binomial crossover rate `CR` in `[0, 1]`, or adaptive Gaussian draws from success history |
| `PBestFraction` | `null` (uniform in `[2/N, 0.2]`) | Fixed top fraction `p` in `(0, 1]` for `CurrentToPBest1` |
| `ArchiveSize` | `PopulationSize` | Capacity of the external archive of replaced parents (`0` disables it) |
| `MemorySize` | `6` | Number of SHADE historical memory slots (`>= 1`) |
| `Seed` | random | Seed for reproducible sequential and parallel runs |
| `Parallel` | `true` | Runs trial generation, repair and evaluation in parallel; `MaxDegreeOfParallelism` caps threads |
| `MaxGenerations` / `MaxDuration` | problem's / none | Default generation budget and wall-clock limit for `Run` |

Trial generation runs through source-generated `IGenome<T>.DifferentialRecombine` with AVX2-vectorized real operators,
JADE/SHADE midpoint boundary repair, and binomial / crossover fallbacks for discrete, enum, binary, nested and
variable-length genes. Selection is 1-to-1 greedy with Deb's feasibility rules for `[Constraint]` problems and full
`[Repair]` support. Seeded runs are bit-identical sequentially, in parallel, and between `Step()` and `Run()`;
steady-state serial steps allocate nothing. `Best`, `BestFitness`, `BestViolation`, `BestIsFeasible`, `BestIndex`,
`StagnantGenerations`, `SnapshotBest()`, `Inject`, `Replace`, `Elapsed`, `BestImproved` and `GenerationCompleted`
mirror `GeneticAlgorithm<TGenome>`.

At equal evaluation budgets (10 seeds, `GA.Benchmarks -- quality de --problem real --seeds 10 --evals 300000`), default
SHADE reaches the optimum on every 50-variable continuous benchmark, including non-separable Rosenbrock where
coordinate-aligned GA stalls:

| Problem | Evaluations | GA (`defaults`) | DE SHADE (`defaults`) | Seeds DE beats GA |
|---|---|---|---|---|
| `rosenbrock50` | 300,000 | `45.40` | **`0.00`** | **10 / 10** |
| `rosenbrock20` | 100,000 | `16.46` | **`0.00`** | **10 / 10** |
| `rosenbrock10` | 30,000 | `7.26` | **`0.00`** | **10 / 10** |
| `ackley50` | 30,000 | `0.02` | **`1.9e-4`** | **10 / 10** |
| `griewank50` | 30,000 | `0.02` | **`2.0e-6`** | **10 / 10** |
| `ellipsoid50` | 30,000 | `0.06` | **`1.6e-3`** | **10 / 10** |
| `schwefel22250` | 30,000 | `6.5e-3` | **`5.1e-4`** | **10 / 10** |

### Multi-objective optimization (NSGA-II)
When a problem optimises two or more competing objectives, mark the members of an `[Evaluate]` result struct with
`[Objective]` (instead of `[Fitness]`). The source generator implements `IMultiObjectiveProblem<TGenome>` for
`Nsga2<TGenome>`, with full support for `[Constraint]` (Deb's constrained domination), `[Workspace]`, `[Repair]`,
`[Initialize]`, `[Options]` and runtime-sized `[Shape]` genomes.

```csharp
public readonly record struct Design(
    [Objective(Goal.Minimize)] double Weight,
    [Objective(Goal.Maximize)] double Strength,
    [Constraint] double Stress);

[Problem]
public sealed partial class TrussProblem
{
    [Evaluate]
    public Design Evaluate(Truss g) => new(ComputeWeight(g), ComputeStrength(g), ComputeStress(g));
}

var nsga = new Nsga2<Truss>(new TrussProblem(), new Nsga2Options { PopulationSize = 100, Seed = 1 });
nsga.Run(250);

foreach (var sol in nsga.SnapshotParetoFront())
    Console.WriteLine($"Weight={sol.Objectives[0]:F2}, Strength={sol.Objectives[1]:F2}, Feasible={sol.IsFeasible}");
```

| `Nsga2Options` | Default | Meaning |
|---|---|---|
| `PopulationSize` | problem's default (at least 4) | Population size `N` (`>= 2`); each generation selects `N` survivors from `2N` parents + offspring |
| `CrossoverRate` | `0.9` | Probability of applying crossover in `[0, 1]` |
| `MutationRate` | problem/genome default | `IRate` schedule (supports `Rate.Fixed`, `Rate.Decay`, `Rate.Stagnation`) |
| `Seed` | random | Seed for reproducible sequential and parallel runs |
| `Parallel` | `true` | Runs breeding, repair and evaluation in parallel; `MaxDegreeOfParallelism` caps threads |
| `MaxGenerations` / `MaxDuration` | problem's / none | Default generation budget and wall-clock limit for `Run` |

`Nsga2<TGenome>` uses an `O(K log K)` sweep-line non-dominated sort for bi-objective fronts, a bitset-accelerated
front-peeling sort for 3+ objectives, and direct ascending-violation front partitioning for infeasible individuals.
After every `Step()`, indices `[0, ParetoFrontCount)` hold the rank-0 Pareto front ordered by canonical objective 0
descending. Use `GetObjective(i, m)`, `GetObjectives(i, span)`, `GetRank(i)`, `GetCrowdingDistance(i)`,
`HasFeasible`, `Hypervolume2D(ref0, ref1)`, `Snapshot(i)`, `SnapshotParetoFront()`, `Inject` and `Replace`. Seeded
runs are bit-identical sequentially, in parallel, and between `Step()` and `Run()`; steady-state serial generations
(including `Hypervolume2D`) allocate nothing.

### Quality-Diversity (MAP-Elites)
To illuminate a diverse repertoire of high-performing solutions rather than a single optimum, add one or more
`[Descriptor(min, max, Bins = ...)]` members alongside `[Fitness]` in an `[Evaluate]` result struct. The source
generator implements `IQualityDiversityProblem<TGenome>` (which inherits `IProblem<TGenome>`, so the exact same
problem also runs in `GeneticAlgorithm`, `IslandModel` and `DifferentialEvolution`), with full support for
`[Constraint]` (Deb's feasibility rules per cell), `[Workspace]`, `[Repair]`, `[Initialize]`, `[Options]` and
runtime-sized `[Shape]` genomes.

```csharp
public readonly record struct ArmResult(
    [Fitness(Goal.Minimize)] double AngleVariance,
    [Descriptor(-1, 1, Bins = 15)] double TipX,
    [Descriptor(-1, 1, Bins = 15)] double TipY);

[Problem]
public sealed partial class PlanarArmProblem
{
    [Evaluate]
    public ArmResult Evaluate(PlanarArm arm) => new(variance, tipX, tipY);
}

var qd = new MapElites<PlanarArm>(new PlanarArmProblem(), new MapElitesOptions { BatchSize = 64, Seed = 1 });
qd.Run(250);
Console.WriteLine($"Filled {qd.FilledCells}/{qd.CellCount} ({qd.Coverage:P1}), QD-Score={qd.ComputeQdScore(10):F1}, Best={qd.BestFitness:F4}");
```

| `MapElitesOptions` | Default | Meaning |
|---|---|---|
| `BatchSize` | problem's default (at least 16) | Offspring bred and evaluated per `Step()` (`>= 1`) |
| `InitialPopulationSize` | `2 * BatchSize` | Random initial individuals used to seed the archive (`>= 1`) |
| `Bins` | each `[Descriptor]`'s `Bins` (default 10) | Optional runtime override of bin counts per descriptor axis |
| `DescriptorBounds` | each `[Descriptor]`'s `(Min, Max)` | Optional runtime override of `(Min, Max)` bounds per descriptor axis |
| `ClampDescriptors` | `true` | Clamp out-of-range descriptors to the boundary bin (`false` discards them; NaN is always discarded) |
| `Selection` | `Uniform` | Parent sampling: `Uniform`, `FeasiblePriority` (favors feasible elites on constrained problems with probability `FeasibleSelectionProbability`, default `0.9`), or `Curiosity` (favors elites whose offspring recently discovered or improved cells) |
| `LineVariation` | `null` | Optional Iso+LineDD directional variation scale `σ₂` in `(0, 2]` (e.g. `0.2`); perturbs along `(B - A) * N(0, σ₂)` via SIMD `DifferentialRecombine` before mutation |
| `CrossoverRate` | `0.5` | Probability of crossing two distinct random archive elites instead of cloning one |
| `MutationRate` | problem/genome default | `IRate` schedule (supports `Rate.Fixed`, `Rate.Decay`, `Rate.Stagnation`) |
| `Seed` | random | Seed for reproducible sequential and parallel runs |
| `Parallel` | `true` | Runs batch breeding, repair and evaluation in parallel; `MaxDegreeOfParallelism` caps threads |
| `MaxGenerations` / `MaxDuration` | problem's / none | Default batch budget and wall-clock limit for `Run` |

`MapElites<TGenome>` stores the entire grid in a flat `PopulationStorage` and tracks occupied cells densely in
`FilledCellIndices` (and feasible ones in `FeasibleCellIndices`), giving `O(1)` elite sampling and `O(FilledCells)` metrics (`Coverage`, `FeasibleCoverage`, `FeasibleCells`, `QdScore`,
`ComputeQdScore(offset)`, `GetStats()`). Subscribe to `ArchiveChanged` and read `LastUpdatedCells` to track niches updated in the most recent batch. Inspect niches via `IsOccupied`, `GetCellIndex`, `GetCoordinates`, `LocateCell`,
`GetElite`, `GetFitness`, `GetViolation`, `GetDescriptors`, `SnapshotCell`, `SnapshotBest`, `SnapshotArchive`, and
`Inject`. Seeded runs are bit-identical sequentially, in parallel, and between `Step()` and `Run()`; steady-state
serial steps (including `FeasiblePriority`, `Curiosity`, `LineVariation`, `ComputeQdScore`, `LocateCell`, `GetCoordinates`, `GetStats()`, and `Inject`) allocate nothing.

All five engines (`GeneticAlgorithm<T>`, `DifferentialEvolution<T>`, `IslandModel<T>`, `Nsga2<T>`, and `MapElites<T>`) implement the non-generic `IEvolutionEngine` interface (`Generation`, `StagnantGenerations`, `Elapsed`, `Step`, `Run`). Single-objective and QD engines expose zero-allocation `GetStats()` returning `PopulationStats` (`Count`, `FeasibleCount`, `FeasibleFraction`, `Best`, `Worst`, `Mean`, `StandardDeviation`, `Median`, `BestViolation`, `MeanViolation`); `GeneticAlgorithm<T>` and `DifferentialEvolution<T>` also expose `WorstIndex` and `IsBetter(a, b)`.

### Problem-aware operators (`[Mutation]` and `[Crossover]` on `[Problem]`)
When a domain-specific operator needs access to the problem's data (city distances, target images, floorplans) or a
per-thread `[Workspace]`, declare `[Mutation]` or `[Crossover]` directly on the `[Problem]` class:

```csharp
[Problem]
public sealed partial class TspProblem(Point[] cities)
{
    [Mutation] // runs after genome mutation (memetic local search); use [Mutation(Replace = true)] to replace it
    public void TwoOpt(Tour g, ref Rng rng) { /* inspect cities and reverse improving sub-tours */ }

    [Crossover] // replaces genome crossover when crossover fires
    public void EdgeCrossover(Tour a, Tour b, Tour child, ref Rng rng) { /* ... */ }
}
```

`[Mutation]` accepts `(TGenome g)` with optional `float rate` (current generation's mutation rate), `ref Rng rng`, and
`[Workspace]` parameters in any order after `g`. `[Crossover]` accepts `(TGenome a, TGenome b, TGenome child)` with
optional `ref Rng rng` and `[Workspace]` parameters. Both run in parallel with deterministic per-individual RNG streams,
allocate nothing in steady state, and work across `GeneticAlgorithm`, `IslandModel`, `Nsga2`, and `MapElites` (`[Mutation]`
also runs on trial vectors in `DifferentialEvolution`, before `[Repair]`). Concrete domain operators stay in user/example
code (e.g. 2-opt in `TspDemo` and residual pin polishing in `StringArtDemo`), keeping the core `GA` library problem-agnostic.

### Contextual evaluation errors (`EvaluationException`)
When a user problem hook (`[Fitness]`, `[Evaluate]`, `[Repair]`, `[Initialize]`, `[Random]`, `[Mutation]`, or
`[Crossover]`) throws during initialization, `Step()`, `Run()`, `Inject()`, or `Replace()`, every engine wraps the
failure in `EvaluationException` with zero happy-path overhead or allocation:

- `Engine`, `IslandIndex` (for `IslandModel`), `Phase` (`Evaluate`, `Repair`, `Initialize`, `Randomize`, `Mutation`, or `Crossover`)
- `Generation`, `IndividualIndex` (pinpointed by re-probing the failing chunk on error, or `-1` if non-deterministic / `Inject`), `Seed`, and formatted `Genome`
- `InnerException` holds the original exception directly; `OperationCanceledException` passes through unwrapped.

### Checkpoints
A run can be saved and continued later, also in another process:

```csharp
ga.Run(stop: g => { if (g.Generation % 100 == 0) g.SaveCheckpoint("run.ga"); return false; });

var ga = GeneticAlgorithm.Resume(problem, "run.ga", o => o with { Seed = 1 });   // the same options as before
ga.Run(Math.Max(0, ga.Options.MaxGenerations - ga.Generation));                  // Run() would do MaxGenerations more

CheckpointInfo info = CheckpointInfo.Read("run.ga");   // only the metadata: no genome or problem needed
Console.WriteLine($"{info.GenomeType}, generation {info.Generation}, best {info.BestFitness}, saved {info.SavedAt:u}");
```

With the same options and problem data, a resumed run is **exactly** the run that would have happened without the
interruption. Both methods also take a `Stream`, and genomes with their own `[Fitness]` need no problem:
`GeneticAlgorithm.Resume<MyGenome>("run.ga")`.

- **The file** is binary: a metadata header (format version, genome, layout hash, population size, goal, seed, generation,
  best fitness, elapsed time, save time), then the best record, scores, violations and records as they are in memory, then a
  checksum. A save to a path goes to `run.ga.tmp` first and is then renamed, so a crash never harms the previous checkpoint.
- **Not in the file:** options, problem data, and the state of custom selectors or rates. Saved scores are not computed again,
  so don't resume with other data. Options may be changed, except `PopulationSize`. Without a `Seed` the saved one is used.
- **Changed genomes are rejected** (`InvalidDataException`) when a gene's name, type, order, domain or encoding differs;
  operators may change. So are damaged files. Hand-written genomes only compare the record size unless they implement `LayoutHash`.
- `Elapsed` continues, so a used-up `MaxDuration` must be raised to go on.

## Diagnostics

| Id | Meaning |
|---|---|
| GA001 / GA002 / GA003 | Genome must be a non-generic `ref partial struct`; containing types must be `partial` |
| GA004 | Gene must be a `partial` instance property |
| GA006 / GA007 / GA008 | Invalid gene shape (e.g. `Span<T>` without `Length`) or operator parameter (e.g. non-finite σ), unsupported type, invalid binary gene (e.g. no `[Gene]`, `Bits` outside 1-52, or 1-64 for `long` / `ulong`) |
| GA009 | Invalid domain (Min > Max or not finite) |
| GA011 / GA012 / GA013 | Second crossover or mutation on a gene (only sequence mutations can be combined), operator not applicable to the gene (e.g. Gaussian mutation or uniform crossover on a permutation gene; a permutation crossover on anything else; a sequence mutation on a `ref`, value, binary or enum gene; any operator on a nested genome), bad custom operator type |
| GA014 / GA015 / GA016 | Problem without fitness, two `[Fitness]` / `[Evaluate]` methods for one genome, bad fitness signature (or `[Fitness]` on a property or field of a genome or problem) |
| GA017 (warning) | Genome fitness method should be `readonly` |
| GA018 / GA019 | Member name reserved for generated code (also `Set{Name}Length` and `{Name}MaxLength` of a variable-length gene, and `Shape`, `__shape` and `CreateProblem` in a genome with genes sized at run time); genome without genes |
| GA020 / GA021 (warning) | Problem must be a `partial class`; it should be `sealed` |
| GA022 / GA023 | Problem fitness must take a `[Genome]`, optionally followed by workspaces; genome fitness can't take parameters |
| GA024 / GA025 | Invalid `[Options]` signature; more than one `[Options]` method for the same target |
| GA026 | `[Options(typeof(X))]` where the problem has no `[Fitness]` or `[Evaluate]` method for `X` |
| GA027 (warning) | `[Options]` on a genome without its own `[Fitness]` method is unused |
| GA028 | Domain not representable in the gene type (e.g. `int` bounds outside Int32 or not whole numbers, `float` bounds beyond `float.MaxValue`) |
| GA029 | Gene item struct has a non-default layout (`LayoutKind.Explicit`, `Size`, an `[InlineArray]` of more than 1 MiB; for fields bred on their own also `LayoutKind.Auto` and `Pack`), so the offsets of its fields are not the expected ones |
| GA030 | Custom operator type is an interface or abstract class |
| GA031 | `[Fitness]` genome is less accessible than its `[Problem]` class (the generated `IProblem<T>` would not compile) |
| GA032 / GA033 | `[Domain]` on a property without `[Gene]`; integer gene without `[Domain]` |
| GA034 | Invalid enum gene: `[Binary]`, `ref` shape, `[Domain]`, or an enum with no members |
| GA035 / GA036 | Invalid `[Constraint]` / `[Repair]` / `[Initialize]` / `[Mutation]` / `[Crossover]` signature; it takes a genome the problem has no `[Fitness]` or `[Evaluate]` method for |
| GA037 / GA038 | More than one `[Repair]` (or `[Initialize]`, `[Mutation]`, `[Crossover]`) method for a genome; `[Constraint]` / `[Repair]` / `[Initialize]` / `[Mutation]` / `[Crossover]` / `[Evaluate]` / `[Workspace]` declared on a genome instead of a problem |
| GA042 | `MutationRateFactor` is negative, NaN or infinite |
| GA045 | Invalid nested genome gene: a setter, `ref` or `Span` shape; `GenomeSpan` without `Length >= 1`; `Length` on a single child; `[Binary]`, `[Permutation]` or `[Domain]` on it; a child that is not a usable `[Genome]`, comes from another assembly or has genes sized at run time; a record beyond 1 GiB |
| GA046 | A genome contains itself directly or through other genomes, or nests more than 32 levels deep |
| GA047 (suggestion) | The domain of an integer `Span` gene fits a smaller type, which would save at least 64 bytes per individual |
| GA048 | Invalid `bool` / `BitSet` gene: `[Binary]`, `[Domain]`, `ref` or `Span<bool>` shape, missing `Length`, or a `BitSet` with a setter |
| GA049 | Invalid struct gene with its own fields: `[Domain]` on the gene, on a `bool` / enum field or on a nested struct, an enum without members, or a struct from another project |
| GA051 (suggestion) | No code in the project writes through a `Span<T>` gene, so it can be a `ReadOnlySpan<T>`. Found by an analyzer that looks at the whole project, so some IDEs show it only with full solution analysis on |
| GA052 | Invalid `[Evaluate]` method: wrong parameters, no struct returned, not one `[Fitness]` (with optional `[Descriptor]`) or at least two `[Objective]` members, combining `[Objective]` with `[Fitness]` or `[Descriptor]`, invalid `[Descriptor]` bounds/`Bins`, `[Objective]`/`[Descriptor]` outside an `[Evaluate]` struct, or a member that isn't a readable `float`, `double` or `int` |
| GA053 | Invalid `[Workspace]`: a method with parameters or a value type as result, a duplicate name, or a parameter that matches no workspace, several, or the same one as another parameter |
| GA059 | Invalid variable-length gene: `MaxLength` on a permutation, binary, `bool`, `BitSet`, nested genome or single-value gene; `Length` together with `MaxLength`; `MinLength` without `MaxLength`; `MaxLength` below 1 or `MinLength` outside [0, `MaxLength`]; `[LengthMutation]` without `MaxLength` or with a probability outside [0, 1] |
| GA060 | A custom or permutation operator on a variable-length gene |
| GA061 | `Gene.Runtime` where it isn't supported: `MinLength`, a `BitSet`, `GenomeSpan<T>`, single-value or binary gene, or a `Span` of structs with fields bred on their own |
| GA062 | A problem evaluates a genome with genes sized at run time but has no `[Shape]` method for it |
| GA063 | Invalid `[Shape]` method: static, generic, with parameters, returning anything but a genome's generated `Shape`, a genome without runtime genes, a genome the problem doesn't evaluate, or a second one for a genome |
| GA055 | Invalid `[Random]` method: a second one, a wrong signature (struct: `static T Name(ref Rng rng)`, genome: `void Name(ref Rng rng)`), or one the genome can't access |
| GA044 | Invalid permutation gene: not a get-only `partial Span<int>`, `[Permutation]` without `[Gene]`, `Length` below 1, or combined with `[Binary]` or `[Domain]` |

Invalid genes still get a throwing stub (and an invalid genome `[Fitness]` a throwing `DefaultProblem`),
so the genome keeps implementing `IGenome<T>` and you see the GA diagnostic rather than a pile of
"partial member has no implementation" or CS0311 errors at every use site.

## Roadmap
- Per-item domains for `Span` genes (e.g. a different max count per item)
- User-written `[BatchFitness]` for SIMD/GPU evaluation of a whole chunk
- Merging adjacent genes with identical operators into a single call; BenchmarkDotNet suite
