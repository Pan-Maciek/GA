# Genomes

How a solution is described: gene types, variable and run-time lengths, nesting and storage.

## Representation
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

## Genes sized at run time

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

## Nested genomes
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

## Generated code is documented
Like the Regex source generator, the output is meant to be read:

- each genome starts with a **layout table** (position, gene, type, totals, default mutation rate)
- every gene accessor has **`<remarks>`** shown in IntelliSense: storage, domain, encoding resolution,
  and both operators with their effective parameters
- each operator call in `Randomize` / `Mutate` / `Crossover` is preceded by a one-line explanation
