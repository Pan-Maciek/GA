# Operators

Mutation and crossover per gene, their defaults, and rates.

Operators are chosen per gene with attributes. Their parameters are compile-time constants baked
into the generated calls. Mutation rate is a runtime option (`GaOptions.MutationRate`, default
1 / number of mutable units) and applies per scalar, per enum gene, per bit, and once per permutation or sequence-mutated gene.
The length mutation of variable-length genes has its own fixed probabilities (see [Genomes](genomes.md)).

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
