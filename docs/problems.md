# Problems

How a solution is scored, constrained, repaired and seeded.

## Problem: data and objective
A `sealed partial class` holds the data and one `[Fitness]` (or `[Evaluate]`, see below) method per genome type it can evaluate.
The parameter type links the two. One problem can serve several encodings, each with its own `Goal`.
The generator implements `IProblem<TGenome>` with a batched `Evaluate(population, scores, start, end)`
loop that calls your method directly. The engine calls that loop once per chunk of 1 to 512 individuals,
so there's no virtual call per evaluation even though the problem is a class.

Chunks run in parallel, so **fitness, constraint, repair and initialize methods must be safe to call concurrently**.

## Constraints and repair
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

## Workspaces: reusable buffers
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

## Random values of your own: `[Random]`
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

## Seeding the initial population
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

## Problem-aware operators (`[Mutation]` and `[Crossover]` on `[Problem]`)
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

## Contextual evaluation errors (`EvaluationException`)
When a user problem hook (`[Fitness]`, `[Evaluate]`, `[Repair]`, `[Initialize]`, `[Random]`, `[Mutation]`, or
`[Crossover]`) throws during initialization, `Step()`, `Run()`, `Inject()`, or `Replace()`, every engine wraps the
failure in `EvaluationException` with zero happy-path overhead or allocation:

- `Engine`, `IslandIndex` (for `IslandModel`), `Phase` (`Evaluate`, `Repair`, `Initialize`, `Randomize`, `Mutation`, or `Crossover`)
- `Generation`, `IndividualIndex` (pinpointed by re-probing the failing chunk on error, or `-1` if non-deterministic / `Inject`), `Seed`, and formatted `Genome`
- `InnerException` holds the original exception directly; `OperationCanceledException` passes through unwrapped.

