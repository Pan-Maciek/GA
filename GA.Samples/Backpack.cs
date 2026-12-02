using System.Text;

namespace GA.Samples;

/// <param name="Overweight">Kilograms over capacity; &lt;= 0 means the pack fits. No penalty weight needed.</param>
public readonly record struct PackResult([Fitness] int Value, [Constraint] int Overweight);

[Problem]
public sealed partial class BackpackProblem
{
    public const int Capacity = 40;

    public static List<Item> Items =
    [
        new Item("Tent", 11, 30, 1),
        new Item("Sleeping bag", 4, 20, 1),
        new Item("Water bottle", 1, 6, 4),
        new Item("Energy bar", 1, 4, 6),
        new Item("Canned food", 2, 7, 5),
        new Item("Rope", 3, 8, 2),
        new Item("Stove", 5, 18, 1),
        new Item("Fuel canister", 2, 6, 3),
        new Item("Jacket", 3, 13, 2),
        new Item("Camera", 2, 9, 1),
    ];

    public static (int Weight, int Value) Totals(BackpackGenome genome)
    {
        int weight = 0, value = 0;
        for (int i = 0; i < Items.Count; i++)
        {
            int count = genome.Items[i];
            weight += count * Items[i].Weight;
            value += count * Items[i].Value;
        }
        return (weight, value);
    }

    [Evaluate]
    public PackResult Evaluate(BackpackGenome genome)
    {
        var (weight, value) = Totals(genome);
        return new(value, weight - Capacity);
    }

    /// <summary>Caps every count at its item's max count, so each genome is a packing that respects the limits.</summary>
    [Repair]
    public void CapCounts(BackpackGenome genome)
    {
        for (int i = 0; i < Items.Count; i++)
            genome.Items[i] = Math.Min(genome.Items[i], Items[i].MaxCount);
    }

    /// <summary>Seeds individual 0 with a greedy pack (best value per kg first); the rest of the population stays random.</summary>
    [Initialize]
    public void GreedyStart(BackpackGenome genome, int index)
    {
        if (index != 0) return;
        int free = Capacity;
        foreach (int i in Enumerable.Range(0, Items.Count).OrderByDescending(i => (double)Items[i].Value / Items[i].Weight))
        {
            int count = Math.Min(Items[i].MaxCount, free / Items[i].Weight);
            genome.Items[i] = count;
            free -= count * Items[i].Weight;
        }
    }

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { PopulationSize = 200 };

    public static string Describe(BackpackGenome genome)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Items.Count; i++)
        {
            int count = genome.Items[i];
            if (count > 0) sb.AppendLine($"    {count} × {Items[i].Name}");
        }
        var (weight, value) = Totals(genome);
        sb.Append($"    total: {weight} kg / {Capacity} kg, value {value}");
        return sb.ToString();
    }
}

[Genome]
public readonly ref partial struct BackpackGenome
{
    // One count per item. The domain is the largest MaxCount (6); BackpackProblem.CapCounts repairs
    // counts above an item's own max, so every genome is a packing that respects the max counts.
    [Gene(Length = 10)]
    [Domain(min: 0, max: 6)]
    public partial Span<int> Items { get; }
}

public record Item(string Name, int Weight, int Value, int MaxCount);
