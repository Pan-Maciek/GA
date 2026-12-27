# Running

Options, stopping, events, selection and checkpoints of `GeneticAlgorithm<TGenome>`.

## Options: generated defaults, problem overrides
The generator gives every genome a `static GaOptions RecommendedOptions`, derived at compile time
from its complexity:

- **D**: decision variables. Every real or integer scalar counts once, and each binary or enum gene
  counts once regardless of its bit count. Every `bool` / `BitSet` flag counts once.
- **U**: mutable units, meaning scalars, enum genes and the bits of binary genes. What the mutation rate applies to.
- **B**: real scalars bred by BLX-α, the default real crossover. They count twice in the mutation rate.

Nested genomes add their children's D and U, times each `Length`. A permutation gene of n items is n decision variables (D) but exactly **one** mutable unit (U): a mutation
rearranges it at most once per child. A real or integer `Span` gene with a [sequence mutation](operators.md) counts the same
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

## Engine
`GeneticAlgorithm<TGenome>` is generational and double-buffered:

- parent selection chosen with `Selection` (see the table below; by feasibility first when the problem has constraints)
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

`Replacement` decides who stays in the population after a generation:

| `Replacement = …` | The next population |
|---|---|
| `Replacement.Generational` (default) | the children and the `EliteCount` best |
| `Replacement.Plus(children)` | the best of parents and children together, (μ+λ); `children` is the number bred per generation, as many as the population when omitted |

With `Plus` nothing good is thrown away and a child wins a tie, so the population still moves on plateaus. `EliteCount` is
ignored. With few children, good ones become parents sooner (close to a steady-state GA), but a generation is then fewer
evaluations: raise `MaxGenerations`. Don't use it with a random fitness, where a lucky score would stay forever.

`Plus` makes copies pile up, so combine it with `MutateDuplicates` for permutations, bits and small integers. Median distance
from the reference after 100,000 evaluations (20 seeds, `GA.Benchmarks -- quality replacement`; in brackets the seeds that beat the defaults):

| Problem | Defaults | `MutateDuplicates` | `Plus()` | both |
|---|---|---|---|---|
| `tsp50` | 4.87% | 1.95% (17) | 5.35% (9) | **1.56%** (17) |
| `knapsack100` | 0.38% | 0.14% (18) | 0.62% (3) | **0.00%** (20) |
| `assignment60` | 16.88% | **14.93%** (14) | 16.30% (12) | 15.83% (13) |

On its own `Plus` mostly helps when evaluations are scarce: after 10,000 evaluations `Plus(10)` reached 27% instead of 55% on `tsp50`
(20 of 20 seeds) and 10.5 instead of 21.2 on `rastrigin20` (20 of 20), but after 100,000 it was no better than the defaults.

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

## Checkpoints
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
