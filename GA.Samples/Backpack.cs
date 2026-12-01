using System.Text;

namespace GA.Samples;

[Problem]
public sealed partial class BackpackProblem
{
    public const int Capacity = 40;

    /// <summary>Score lost per kg over capacity: more than any item's value per kg, so overweight never pays.</summary>
    private const int PenaltyPerKg = 10;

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

    /// <summary>How many of item <paramref name="i"/> are packed: the gene, capped at the item's max count.</summary>
    public static int Count(BackpackGenome genome, int i) => Math.Min(genome.Items[i], Items[i].MaxCount);

    public static (int Weight, int Value) Totals(BackpackGenome genome)
    {
        int weight = 0, value = 0;
        for (int i = 0; i < Items.Count; i++)
        {
            int count = Count(genome, i);
            weight += count * Items[i].Weight;
            value += count * Items[i].Value;
        }
        return (weight, value);
    }

    [Fitness]
    public float Score(BackpackGenome genome)
    {
        var (weight, value) = Totals(genome);
        int overweight = Math.Max(0, weight - Capacity);
        return value - PenaltyPerKg * overweight;
    }

    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with { PopulationSize = 200 };

    public static string Describe(BackpackGenome genome)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Items.Count; i++)
        {
            int count = Count(genome, i);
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
    // One count per item. The domain is the largest MaxCount (6); counts above an item's own max are capped
    // in BackpackProblem.Count, so every genome decodes to a packing that respects the max counts.
    [Gene(Length = 10)]
    [Domain(min: 0, max: 6)]
    public partial Span<int> Items { get; }
}

public record Item(string Name, int Weight, int Value, int MaxCount);
