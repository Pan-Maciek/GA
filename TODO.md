# TODO

Open work only. Finished features are described in [docs/](docs/), smaller ideas in [docs/development.md](docs/development.md#ideas).
Remove an item once it is merged and `dotnet test` passes.

## Rules for every change

- A steady-state serial generation allocates nothing; a seeded run is identical in parallel and sequentially.
- Genomes that don't use a new feature keep the same generated code.
- Every change comes with tests and an update of the matching page in `docs/`.
- New generator errors get an id and a row in `docs/diagnostics.md`. Next free id: GA064.
- **Machine safety:** one build, test or benchmark at a time across all agents, under a hard memory cap without swap
  (4 GB, `systemd-run --user --scope -p MemoryMax=4G -p MemorySwapMax=0`, serialised with `flock`). One implementing
  agent at a time. The PC froze in swap on 2026-12-02 while agents ran in parallel.

## Genes

- [ ] **Runtime-sized problems, the rest.** `Gene.Runtime` lengths of `Span` genes are done. Still to discuss: runtime
  domains (`[RuntimeDomain]`), runtime `MinLength`, runtime lengths for `BitSet`, `GenomeSpan<T>` and structs with their
  own fields, and nesting a genome with runtime genes.
- [ ] **Subset genes** (k of n distinct items). Needs a decision.
- [ ] **Custom operators on variable-length genes** (GA060 today). Waits for genome-level operators.
- [ ] **Faster mixed-type struct lists.** Operators are called per item and field; not optimised for long lists.
  Measure with `StructListBenchmarks`.

## Engine

- [ ] **Crowding replacement and custom replacement rules.** `Replacement.Plus` is done. Crowding needs a generated distance between genomes.
- [ ] **Multi-parent crossover.**

## Project (not discussed yet)

- [ ] Licence, CI and NuGet metadata
- [ ] `dotnet new` templates
- [ ] Wider target frameworks (only `net11.0` now)
- [ ] Meta-GA sample
- [ ] More samples
- [ ] Speed benchmarks for the permutation and sequence operators (they only have quality runs)

## Decided against

- Re-scoring: `[Initialize]` and `[Repair]` cover the usual reasons.
- `Half`, `decimal`, date and `[Flags]` genes.
- Seeding individuals in the constructor: use `Inject`; evaluating a few random individuals for nothing is cheap.
