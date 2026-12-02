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
- [ ] **2. Stale scores (docs only for now).** Document that genes written through a view between steps are not re-scored.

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

- [ ] **1. Small chunks for slow fitness.** Chunks hold at least 16 individuals, so a population of 50 uses 4 of 12 cores.
  Proposal: measure evaluation time and shrink chunks down to 1 when fitness is slow.
- [ ] **2. Re-scoring.** Optional `Reevaluate()` that re-scores the whole population after manual edits.
- [ ] **6b. Other stop conditions.** `StagnantGenerations` (generations since the best last improved) is implemented.
  Undecided: a `CancellationToken` on `Run`, and a returned stop reason.
- [ ] **10. Pluggable replacement.** Who survives into the next generation. Today: elites + children. Proposal: add
  (μ+λ), the best N of parents and children together. NSGA-II needs it.
- [ ] **11. Rates that change during a run.** Proposal: a `GaOptions` callback called once per generation that returns the
  mutation rate. The engine rebuilds its `GeometricSkip` once per generation, so the hot path is unchanged. Wants 6b.
- [ ] **13. Nested genomes.** A `[Genome]` property inside another genome, flattened into the parent's record.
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
