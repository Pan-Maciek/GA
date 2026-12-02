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

Status: items 2 (docs), 3, 4, 5, 6, 7, 9, 12 and 16 are implemented in the worktree
`.claude/worktrees/agent-ae3834679e7452a91`, committed on its branch
`worktree-agent-ae3834679e7452a91`, not yet merged into the main working tree.

### A. Engine and selection
- [ ] **5. Keep the best solution.** The engine copies the best individual ever seen into its own one-record storage.
  `Best`, `BestFitness`, `BestViolation` and `BestIsFeasible` describe that copy, so nothing is lost with `EliteCount = 0`.
  `BestIndex` stays the best of the *current* generation. `Best` is a live view: it stays valid, but shows the new best
  after an improvement. `SnapshotBest()` returns a `Solution<TGenome>` (genes, fitness, violation) that never changes.
- [ ] **6. Duration limit.** `Elapsed` = total time spent in the initial evaluation and in `Step`. `GaOptions.MaxDuration`
  (`TimeSpan?`, default none) ends every `Run` overload once `Elapsed` reaches it. It is checked between generations, so a
  run can overshoot by one generation. It is a budget for the engine, not per `Run` call.
- [ ] **9. Rank selection.** `Selection.Rank(pressure = 2)`, linear ranking, pressure in [1, 2]. Ties share their average
  rank; ranking follows the feasibility rules.
- **2. Re-scoring.** Dropped: `[Initialize]` and `[Repair]` cover the usual reasons.

### B. Generator: gene granularity
- [ ] **3. Atomic items by default.** Uniform, single-point and two-point crossover move whole items of struct genes
  (a `Point` is never split). Opt out with `PerScalar = true`. Numeric crossovers (blend, SBX, arithmetic) stay per scalar.
- [ ] **12. Per-gene mutation rate.** `MutationRateFactor` (default 1) on `[Gene]` and `[BinaryGene]` multiplies the
  mutation rate of that gene, capped at 1. 0 = never mutated (crossover still applies). Ids GA042-GA043.

### C. Initialisation
- [ ] **4. `[Initialize]` on a `[Problem]`.** Called once per individual: `void Name(G g, int index)`,
  `(G g, ref Rng rng)` or `(G g, int index, ref Rng rng)`. A `Span<G>` is impossible because genomes are ref structs.
  Order: randomize every gene, `[Initialize]`, `[Repair]`, evaluate. Whatever the method does not write therefore keeps
  its random value, so nothing has to be tracked. It reuses GA035-GA038; GA039-GA041 stayed unused.

## Wave 2 (implemented on top of wave 1 in the same worktree)

- [ ] **7. Permutation genes.** `[PermutationGene(Length = n)] partial Span<int> Name { get; }`, always a permutation of
  0..n-1. Crossover: OX1 (default), PMX, cycle. Mutation: inversion (default), swap, insertion, scramble. O(n), no
  allocations. Counts as n decision variables (D) and 1 mutable unit (U). Comes with a TSP sample. Uses GA044; GA045-GA049 stayed unused.
- [ ] **16. Sequence mutations on ordinary `Span` genes.** The same four mutations, moving whole items. Applied once per
  gene with the mutation rate, so such a gene also counts as 1 unit.

## Waiting for a decision

- [ ] **1. Small chunks for slow fitness.** Implemented: each generation measures thread time per individual (two clock
  readings per thread) and sizes the next generation's chunks from it, 1 to 512. 5 ms fitness, population 50,
  12 threads: 81 ms -> 25.5 ms per generation. No measurable change for cheap fitness.
- **2. Re-scoring.** Dropped: `[Initialize]` and `[Repair]` cover the usual reasons.
- [ ] **6b. Other stop conditions.** Implemented: `StagnantGenerations`, a `CancellationToken` on every `Run`, and a
  returned `StopReason`. Cancellation takes effect after the current generation.
- **10. Pluggable replacement.** Postponed until NSGA-II needs it.
- [ ] **11. Rates that change during a run.** Implemented: `Rate.Fixed`, `Rate.Decay`, `Rate.Stagnation` or a custom `IRate`.
- [ ] **13. Nested genomes.** In progress. `[Gene] partial Engine Engine { get; }` for one, and
  `[Gene(Length = 4)] partial GenomeSpan<Wheel> Wheels { get; }` for several (a `Span` of ref structs is impossible).
  Each child is a contiguous block inside the parent's record, and the parent's Randomize / Mutate / Crossover call the
  child's generated ones, so a child keeps its own operators. D and U are summed. `MutationRateFactor` scales the whole
  child. The child's `[Fitness]` and `[Options]` are ignored. Children must be declared in the same project. Ids
  GA045-GA047. Genomes without children keep the same generated code.
- [ ] **17. Skip unchanged children.** Saves about 4% of evaluations at the default rates.
- [ ] **19. Uniform crossover bias, tournaments without replacement.**

## Later

- [ ] **8. Runtime-sized problems.** Lengths and domains only known at run time.
- [ ] **14. Observability:** improvement callback, population statistics.
- [ ] **15. Fitness errors** that name the individual, generation and seed.
- [ ] **18. Multi-parent crossover.**

## Not discussed yet

- [ ] **20-25.** Meta-GA sample; licence, CI and NuGet metadata; `dotnet new` templates; more samples; selection and
  per-operator benchmarks; wider target frameworks.
