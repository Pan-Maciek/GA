namespace GA.Samples;

/// <summary>The engine of a <see cref="Car"/>: power in kW and displacement in litres.</summary>
[Genome]
public readonly ref partial struct Engine
{
    [Gene, Domain(50, 400)]
    public partial ref float Power { get; }

    [Gene, Domain(1, 6)]
    public partial ref double Displacement { get; }
}

/// <summary>One wheel of a <see cref="Car"/>: tyre pressure in bar and camber in degrees.</summary>
[Genome]
public readonly ref partial struct Wheel
{
    [Gene, Domain(1.5, 3.5)]
    public partial ref float Pressure { get; }

    [Gene, Domain(-5, 5)]
    public partial ref float Camber { get; }
}

/// <summary>
/// A car built from other genomes: one <see cref="Engine"/> and four <see cref="Wheel"/>s. Each of them is an
/// ordinary <c>[Genome]</c> with its own genes, domains and operators; the car's record simply contains theirs, and the
/// car's mutation and crossover call theirs. <c>Wheels</c> is a <see cref="GenomeSpan{TGenome}"/> because a
/// <c>Span</c> of ref structs is impossible.
/// </summary>
[Genome]
public readonly ref partial struct Car
{
    public const int WheelCount = 4;

    [Gene, Domain(0.2, 0.5)]
    public partial ref float Drag { get; }

    [Gene]
    public partial Engine Engine { get; }

    // MutationRateFactor scales the rate the whole child gets: the wheels (and so their genes) mutate at half the car's rate.
    [Gene(Length = WheelCount, MutationRateFactor = 0.5)]
    public partial GenomeSpan<Wheel> Wheels { get; }
}

/// <summary>
/// A toy with a known optimum: the car is scored by how far every gene is from a target, as a fraction of its domain
/// (squared, summed), so the best possible score is 0. Targets: drag 0.3, 250 kW, 2.5 L, camber -1.5 degrees on every
/// wheel and, to show the wheels are independent genes, pressures of 2.2, 2.3, 2.4 and 2.5 bar.
/// </summary>
[Problem]
public sealed partial class CarProblem
{
    [Fitness(Goal.Minimize)]
    public double Distance(Car car)
    {
        double total = Square(car.Drag, 0.3, 0.2, 0.5) +
                       Square(car.Engine.Power, 250, 50, 400) +
                       Square(car.Engine.Displacement, 2.5, 1, 6);
        for (int i = 0; i < car.Wheels.Length; i++)
        {
            var wheel = car.Wheels[i];
            total += Square(wheel.Pressure, 2.2 + 0.1 * i, 1.5, 3.5) + Square(wheel.Camber, -1.5, -5, 5);
        }
        return total;
    }

    private static double Square(double value, double target, double min, double max)
    {
        double deviation = (value - target) / (max - min);
        return deviation * deviation;
    }
}
