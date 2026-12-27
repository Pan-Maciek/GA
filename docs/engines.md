# Other engines

`GeneticAlgorithm<TGenome>` is described in [Running](running.md). These five engines use the same genomes (`CmaEs` only those made of real numbers).

## Island model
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

## Differential Evolution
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

## CMA-ES
`CmaEs<TGenome>` samples every generation from a normal distribution, moves it to the better half and learns its shape: which
numbers depend on each other, and how far to step in each direction. It is usually the best choice for up to a few hundred
real numbers that depend on each other or have very different scales, when every evaluation counts.

```csharp
var cma = CmaEs.Create<Rosenbrock>(new CmaOptions { Seed = 1 });
cma.Run(3000);
Console.WriteLine($"{cma.BestFitness} (step size {cma.StepSize:E1}, {cma.Restarts} restarts)");
```

**It needs a genome of `float` and `double` genes only**, also in structs and nested genomes, of a fixed or runtime length. The
generator gives such genomes the interface `IRealGenome<T>`; any other genome is a compile error. The interface also reads and
writes a genome as a flat list of coordinates in [0, 1], scaled by the genes' domains, e.g. for a local search of your own.

| `CmaOptions` | Default | Meaning |
|---|---|---|
| `PopulationSize` | 4 + 3 ln n | Individuals per generation (`>= 4`). With a slow fitness, use at least as many as there are threads |
| `InitialStepSize` | `0.3` | First step size as a fraction of the domains, in `(0, 1]`. Smaller to refine a solution from `[Initialize]` |
| `Restart` | `true` | Starts again from a random point once it has converged; `Best` is kept. When `false`, stop with `cma.Run(e => e.HasConverged)` |
| `PopulationGrowth` | `2` | How much larger the population gets at each restart (IPOP), in `[1, 10]`, up to 512 times the first one |
| `Seed`, `Parallel`, `MaxDegreeOfParallelism`, `MaxGenerations`, `MaxDuration` | | As for the other engines |

The first population is random (or from `[Initialize]`), and the search starts at the best of it. `[Constraint]` follows the
feasibility rules. `[Repair]` changes what is evaluated and stored, but not what the distribution learns from. The operators of the genes and the
problem's `[Mutation]` and `[Crossover]` methods are not used. Bounds are handled by mirroring the landscape
at the edge of the domain, so an optimum on a bound is found.

Seeded runs are identical sequentially and in parallel, and a serial generation allocates nothing except after a restart that enlarges the population.
The covariance matrix has n² numbers. The engine's own work per individual was about 13 µs with 50 numbers and
0.2 ms with 200 (one thread), against under 1 µs for DE, so for a large genome with a cheap fitness use DE.

Median value after 100,000 evaluations (optimum 0; 10 seeds, `GA.Benchmarks -- quality cma --problem real`, default options):

| Problem | GA | DE | CMA-ES |
|---|---|---|---|
| `rosenbrock20` after 30,000 | 16.67 | 6.87 | **0.00** |
| `rosenbrock50` | 96.39 | 24.36 | **0.00** |
| `ackley50` after 10,000 | 4.10 | 1.78 | **1.5e-6** |
| `rastrigin20` | **0.00** | **0.00** | 7.46 |
| `rastrigin50` | 14.85 | **10.41** | 26.86 |

Landscapes with many regular local optima, like Rastrigin, are better left to the GA or DE.

## Multi-objective optimization (NSGA-II)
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

## Quality-Diversity (MAP-Elites)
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

All six engines (`GeneticAlgorithm<T>`, `DifferentialEvolution<T>`, `CmaEs<T>`, `IslandModel<T>`, `Nsga2<T>`, and `MapElites<T>`) implement the non-generic `IEvolutionEngine` interface (`Generation`, `StagnantGenerations`, `Elapsed`, `Step`, `Run`). Single-objective and QD engines expose zero-allocation `GetStats()` returning `PopulationStats` (`Count`, `FeasibleCount`, `FeasibleFraction`, `Best`, `Worst`, `Mean`, `StandardDeviation`, `Median`, `BestViolation`, `MeanViolation`); `GeneticAlgorithm<T>`, `DifferentialEvolution<T>` and `CmaEs<T>` also expose `WorstIndex` and `IsBetter(a, b)`.
