# GA

**Evolutionary algorithms for .NET where you only write the interesting part.**

Describe what a solution looks like. Say how good it is. A source generator writes the rest at compile time.

![You write a genome and a fitness method, the compiler generates the rest, an engine evolves it](docs/images/how-it-works.svg)

## A travelling salesman, complete

```csharp
[Genome]
public readonly ref partial struct Tour
{
    [Permutation, Gene(Length = 30)]
    public partial Span<int> Order { get; }
}

[Problem]
public sealed partial class Salesman(Vector2[] cities)
{
    [Fitness(Goal.Minimize)]
    public double Length(Tour tour)
    {
        double total = 0;
        int previous = tour.Order[^1];
        foreach (int city in tour.Order)
        {
            total += Vector2.Distance(cities[previous], cities[city]);
            previous = city;
        }
        return total;
    }
}
```

```csharp
var ga = new GeneticAlgorithm<Tour>(new Salesman(cities));
ga.Run();
Console.WriteLine($"{ga.BestFitness}: {ga.Best.ToString()}");
```

There are no operators to wire up, no chromosome classes and no casts. `[Permutation]` picks order crossover and
inversion mutation, so every child is a valid tour. Population size, rates and generation count are derived from the genome.
Override any of them when you want to.

## Genes are just properties

Mix representations freely. Each gene gets operators that suit its type, and an attribute swaps them.

```csharp
[Genome]
public readonly ref partial struct Walker
{
    [Gene(Length = 4), Domain(-90, 90), SbxCrossover]
    public partial Span<float> Joints { get; }

    [Gene, Domain(0.5, 3)]
    public partial ref double Stride { get; }

    [Permutation, Gene(Length = 4)]
    public partial Span<int> StepOrder { get; }

    [Gene] public partial Gait Gait { get; set; }      // an enum
    [Gene] public partial bool HasTail { get; set; }
}
```

There are also bit sets, structs, variable-length lists, lengths chosen at run time, and genomes nested inside genomes.

## Constraints without penalty weights

Return how far a solution breaks the rules. Feasible solutions win, and there is no weight to tune.

```csharp
[Fitness]    public double Value(Backpack b)  => /* total value */;
[Constraint] public double Weight(Backpack b) => /* kilograms over the limit */;
```

`[Repair]`, `[Initialize]`, `[Mutation]` and `[Crossover]` methods let the problem step in where it knows better.

## One model, six engines

![Genetic algorithm, island model, differential evolution, NSGA-II and MAP-Elites](docs/images/engines.svg)

| You want | Engine | Fitness side |
|---|---|---|
| A solid default | `GeneticAlgorithm<T>` | `[Fitness]` |
| To avoid getting stuck in one place | `IslandModel<T>` | the same problem |
| Real-valued genes that depend on each other | `DifferentialEvolution<T>` | the same problem |
| The same, with only real genes and few evaluations | `CmaEs<T>` | the same problem |
| The best trade-offs between goals | `Nsga2<T>` | two or more `[Objective]` |
| Many good solutions that differ | `MapElites<T>` | `[Fitness]` and `[Descriptor]` |

The genome stays the same whichever engine you choose.

## Close to the metal, out of sight

This is how the `Walker` above is stored. A genome is a view over its record, so `walker.Joints` is a real `Span<float>` into
the population.

![The population is one buffer, and each individual is a 48-byte record of adjacent genes](docs/images/memory-layout.svg)

- **No garbage.** A steady-state serial generation allocates nothing.
- **No reflection or boxing.** Operators are direct calls generated for your genome.
- **Reproducible.** The same seed gives the same run, parallel or not.
- **Readable.** The generated code is commented, and IntelliSense shows each gene's storage and operators.
- **Checked early.** Mistakes in a genome or problem are compiler errors, not surprises at run time.

## Try it

Clone the repository. You need the .NET 11 SDK.

```sh
dotnet run -c Release --project GA.Playground   # watch creatures, rockets, lenses and more evolve
dotnet run -c Release --project GA.Samples      # small console examples
```

To use it in your own project, reference the library and its generator:

```xml
<ProjectReference Include="../GA/GA.csproj" />
<ProjectReference Include="../GA.Generators/GA.Generators.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

## Documentation

- [Genomes](docs/genomes.md): gene types, variable and run-time lengths, nesting, storage
- [Problems](docs/problems.md): fitness, constraints, repair, seeding, custom operators
- [Operators](docs/operators.md): mutation and crossover, defaults, rates
- [Running](docs/running.md): options, stopping, events, selection, checkpoints
- [Other engines](docs/engines.md): islands, differential evolution, NSGA-II, MAP-Elites
- [Diagnostics](docs/diagnostics.md): compiler messages
- [Development](docs/development.md): project layout, tests, benchmarks
