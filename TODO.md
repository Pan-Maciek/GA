# TODO: improvements learned from GeneticSharp

Coordinates the work that came out of comparing this library with GeneticSharp. Numbers are the item numbers
of that analysis. Tick a box only when the change is merged into the main working tree and `dotnet test` passes.

## Rules for every item

- A steady-state serial generation allocates nothing; a seeded run is identical in parallel and sequentially.
- Genomes that don't use a new feature keep the same generated code (exception: item 3 changes behaviour on purpose).
- Every item comes with tests and a README update. New generator errors get an id and a README diagnostics row.
- Diagnostic ids are reserved per item below, so parallel work cannot collide.

- **Machine safety:** one build, test or benchmark at a time across all agents, under a hard memory cap without swap
  (4 GB, `systemd-run --user --scope -p MemoryMax=4G -p MemorySwapMax=0`, serialised with `flock`). One implementing
  agent at a time. The PC froze in swap on 2026-12-02 while agents ran in parallel.

## Wave 1

Status: everything ticked below is merged into `main`.

### A. Engine and selection
- [x] **5. Keep the best solution.** The engine copies the best individual ever seen into its own one-record storage.
  `Best`, `BestFitness`, `BestViolation` and `BestIsFeasible` describe that copy, so nothing is lost with `EliteCount = 0`.
  `BestIndex` stays the best of the *current* generation. `Best` is a live view: it stays valid, but shows the new best
  after an improvement. `SnapshotBest()` returns a `Solution<TGenome>` (genes, fitness, violation) that never changes.
- [x] **6. Duration limit.** `Elapsed` = total time spent in the initial evaluation and in `Step`. `GaOptions.MaxDuration`
  (`TimeSpan?`, default none) ends every `Run` overload once `Elapsed` reaches it. It is checked between generations, so a
  run can overshoot by one generation. It is a budget for the engine, not per `Run` call.
- [x] **9. Rank selection.** `Selection.Rank(pressure = 2)`, linear ranking, pressure in [1, 2]. Ties share their average
  rank; ranking follows the feasibility rules.
- **2. Re-scoring.** Dropped: `[Initialize]` and `[Repair]` cover the usual reasons.

### B. Generator: gene granularity
- [x] **3. Atomic items by default.** Uniform, single-point and two-point crossover move whole items of struct genes
  (a `Point` is never split). Opt out with `PerScalar = true`. Numeric crossovers (blend, SBX, arithmetic) stay per scalar.
- [x] **12. Per-gene mutation rate.** `MutationRateFactor` (default 1) on `[Gene]` multiplies the
  mutation rate of that gene, capped at 1. 0 = never mutated (crossover still applies). Ids GA042-GA043.

### C. Initialisation
- [x] **4. `[Initialize]` on a `[Problem]`.** Called once per individual: `void Name(G g, int index)`,
  `(G g, ref Rng rng)` or `(G g, int index, ref Rng rng)`. A `Span<G>` is impossible because genomes are ref structs.
  Order: randomize every gene, `[Initialize]`, `[Repair]`, evaluate. Whatever the method does not write therefore keeps
  its random value, so nothing has to be tracked. It reuses GA035-GA038; GA039-GA041 stayed unused.

## Wave 2

- [x] **7. Permutation genes.** `[Permutation, Gene(Length = n)] partial Span<int> Name { get; }`, always a permutation of
  0..n-1. Crossover: OX1 (default), PMX, cycle. Mutation: inversion (default), swap, insertion, scramble. O(n), no
  allocations. Counts as n decision variables (D) and 1 mutable unit (U). Comes with a TSP sample. Uses GA044.
- [x] **16. Sequence mutations on ordinary `Span` genes.** The same four mutations, moving whole items. Applied once per
  gene with the mutation rate, so such a gene also counts as 1 unit.

## Wave 3, and items waiting for a decision (unticked)

- [x] **1. Small chunks for slow fitness.** Implemented: each generation measures thread time per individual (two clock
  readings per thread) and sizes the next generation's chunks from it, 1 to 512. 5 ms fitness, population 50,
  12 threads: 81 ms -> 25.5 ms per generation. No measurable change for cheap fitness.
- [x] **6b. Other stop conditions.** Implemented: `StagnantGenerations`, a `CancellationToken` on every `Run`, and a
  returned `StopReason`. Cancellation takes effect after the current generation.
- **10. Pluggable replacement.** Postponed until NSGA-II needs it.
- [x] **11. Rates that change during a run.** Implemented: `Rate.Fixed`, `Rate.Decay`, `Rate.Stagnation` or a custom `IRate`.
- [x] **13. Nested genomes.** Implemented: `[Gene] partial Engine Engine { get; }` and
  `[Gene(Length = 4)] partial GenomeSpan<Wheel> Wheels { get; }`, with the `Car` sample. Each child is a contiguous block
  in the parent's record and keeps its own operators; D and U are summed. Children must be in the same project (GA045),
  and a genome cannot contain itself (GA046).
- [x] **17. Skip unchanged children.** Implemented as `GaOptions.SkipUnchangedChildren`, off by default: about 6% faster
  with a 41 us fitness (`splat`), 1-10% slower with cheap fitness. Same results either way for a deterministic fitness.
- [x] **19. Uniform crossover bias.** Tournaments without replacement: `Selection.Tournament(size, replacement: false)`.

## Wave 4: gene types

One implementing agent at a time: every item touches the parser, layout and emitter. Ids are reserved from GA047.

- [x] **26. Replace the lanes with one block per gene.** Each gene gets its own aligned block; blocks are ordered by
  alignment (8, 4, 2, 1 bytes), so scalar genes still need no padding between them. Single-bit and other packed genes
  keep sharing one block of `ulong` words, so adjacent bit flips stay merged. Seeded results must not change.
  Exception to the "same generated code" rule.
- [x] **27. All integer types.** `sbyte`, `byte`, `short`, `ushort`, `uint`, `long`, `ulong` next to `int`
  (`IntegerOperators` already handles them). `[Domain]` gets `(long, long)` and `(ulong, ulong)` constructors and the
  generator keeps integer bounds exact. A domain stays required. Not planned: `Half`, `decimal`, dates, `[Flags]`.
- [x] **28. Smaller-type suggestion.** Info diagnostic, not a warning, when an integer `Span` gene's domain fits a smaller
  type and switching saves at least 64 bytes per record. Never for scalars or permutation genes. Id GA047. Needs 27.
- [x] **29. `bool` genes and `BitSet`.** `[Gene] partial bool X { get; set; }` (1 bit) and
  `[Gene(Length = 200)] partial BitSet Selected { get; }` with an indexer, `Length`, `CountSet()`, `SetBits` and bulk
  and/or/xor. A `BitSet` starts on its own word and its unused bits stay 0, so it works on whole words: popcnt/tzcnt through
  `BitOperations`, `Vector<T>` for bulk operations. The TeamSplit sample uses it. Id GA048.
- [x] **30. `Span<TEnum>` genes**. Stored as the enum's underlying type, items always move whole, mutation
  picks another declared member. User code can write undeclared values through the span. Needs 27.
- [x] **31. Mixed-type structs**. `Span<Layer>` for `record struct Layer(int Units, float Dropout, ...)`,
  stored as contiguous items like nested genomes, with `[Domain]` and operators per field. Needs 26. Id GA049. Operators are called per field and item; not yet optimised for long lists.
- [x] **32. `ReadOnlySpan<T>` genes**, and a suggestion (GA051) when a `Span<T>` gene is never written through.
- [x] **Variable-length `Span` genes.** `[Gene(MinLength = 1, MaxLength = 50)]` on spans of real, integer, struct and enum
  items: an `int` length plus room for `MaxLength` items, whose tail is always zero. Generated `Set{Name}Length` and
  `{Name}MaxLength`. Cut-and-splice crossover by default, aligned prefix breeding with the other crossovers, and
  `[LengthMutation(Insert, Delete)]` (0.05 each by default, fixed per child). Ids GA059-GA060. Custom operators wait for
  genome-level operators.

## Learned from Jenetics

- [x] **33. Default mutation rate of permutations.** Capped at 0.2 for genomes with a permutation or sequence-mutated gene
  (was 1 / U, so 1 for a single gene).
- [x] **34. Checkpoints.** `SaveCheckpoint`, `GeneticAlgorithm.Resume` and `CheckpointInfo`. Adds an explicit `LayoutHash` to every
  genome, an exception to the "same generated code" rule.
- [x] **35. `GaOptions.MutateDuplicates`**, off by default: better on permutations and bits, worse on real genes.
- [x] **37. `CopyTo`.** Generated for every genome: one block copy of the record. `CopyTo` is now a reserved name (GA018).

## Learned from the samples

- [x] **38. `[InlineArray]` structs** as gene items and fields of them.
- [x] **39. `Inject` and `Replace`** on the engine: island migration and warm starts with right scores. Seeding in the constructor
  was left out: evaluating a few random individuals for nothing is cheap.
- [x] **40. `[Evaluate]`**: fitness and constraints from one call, as a struct with `[Fitness]` and `[Constraint]` members. `[Objective]` and
  `[Descriptor]` members are meant for multi-objective and multi-modal engines later. Id GA052.
- [x] **41. `[Workspace]`**: reusable objects per thread and problem, injected by type, or by name when ambiguous. Id GA053.
- [x] **42. Operators on the problem instance:** `[Mutation]` (additive or `Replace = true`, optional `float rate`, `ref Rng`, `[Workspace]`) and `[Crossover]` on `[Problem]`, wired across `GeneticAlgorithm`, `IslandModel`, `Nsga2`, and `MapElites`.
- [x] **43. Small additions:** population statistics (`PopulationStats` / `GetStats()`), `IsBetter`, `WorstIndex`, and the non-generic `IEvolutionEngine` interface across all five engines.

## Waiting

- [ ] **36. Subset genes** (k of n distinct items). Waiting for a decision.

## Later

- [ ] **8. Runtime-sized problems.** Lengths and domains only known at run time. Lengths are in: `Gene.Runtime` for `Length` and
  `MaxLength` of `Span` genes, a generated `Shape` per genome, `[Shape]` on the problem; runtime genes sit at the end of the
  record, so the other genes keep constant offsets. Ids GA061-GA063. Still to discuss: runtime domains (`[RuntimeDomain]`),
  `BitSet`, `GenomeSpan<T>` and struct-with-own-fields genes, runtime `MinLength`, nesting a sized genome.
- [x] **14. Observability:** `PopulationStats` (`GetStats()`), `GenerationCompleted`, `BestImproved`, and `MapElites.ArchiveChanged` / `LastUpdatedCells`.
- [x] **15. Fitness errors** that name the individual, generation and seed (`EvaluationException` across all five engines, with zero happy-path overhead).
- [ ] **18. Multi-parent crossover.**

## Not discussed yet

- [ ] **20-25.** Meta-GA sample; licence, CI and NuGet metadata; `dotnet new` templates; more samples; selection and
  per-operator benchmarks; wider target frameworks.
