namespace GA.Samples;

/// <summary>Who is on the blue team; everyone else is on the red team.</summary>
[Genome]
public readonly ref partial struct TeamSplit
{
    [Gene(Length = 20)]
    public partial BitSet Blue { get; }
}

/// <summary>
/// Repair only: split 20 players into two teams of exactly 10, with total skill as even as possible.
/// </summary>
/// <remarks>
/// <para>
/// "Exactly 10 per team" is an equality constraint, and random crossover and mutation almost never land
/// on it exactly. As a [Constraint] the GA would spend most of its effort just finding valid splits.
/// Fixing a split is cheap and always possible, so a [Repair] method moves random players across until
/// the teams are even. Every genome the fitness method sees is then valid.
/// </para>
/// <para>
/// It takes a <c>ref Rng</c>: always moving the <em>first</em> extra player would bias the search. The
/// engine gives each individual its own generator, so runs stay reproducible in parallel.
/// </para>
/// <para>
/// The total skill is 120315 (odd), so no split can do better than a gap of 1. Checking all 184756 splits
/// shows that 14 of them reach it.
/// </para>
/// </remarks>
[Problem]
public sealed partial class TeamSplitProblem
{
    public int[] Skills { get; } =
        [7511, 9271, 7729, 7502, 8420, 9723, 3211, 3125, 8487, 7894, 3150, 1642, 7416, 5070, 2423, 1585, 8925, 786, 9855, 6590];

    private readonly int _total;

    public TeamSplitProblem() => _total = Skills.Sum();

    [Fitness(Goal.Minimize)]
    public float SkillGap(TeamSplit split)
    {
        int blue = 0;
        foreach (int i in split.Blue.SetBits) blue += Skills[i];
        return Math.Abs(_total - 2 * blue); // red = total - blue
    }

    [Repair]
    public void BalanceTeams(TeamSplit split, ref Rng rng)
    {
        var isBlue = split.Blue;
        int blue = isBlue.CountSet();
        int half = isBlue.Length / 2;
        while (blue != half)
        {
            // Move a random player from the bigger team to the smaller one.
            bool fromBlue = blue > half;
            int i = rng.NextInt(isBlue.Length);
            if (isBlue[i] != fromBlue) continue;
            isBlue.Flip(i);
            blue += fromBlue ? -1 : 1;
        }
    }

    public string Describe(TeamSplit split)
    {
        var red = new List<int>();
        var blue = new List<int>();
        for (int i = 0; i < Skills.Length; i++)
            (split.Blue[i] ? blue : red).Add(Skills[i]);
        return $"    red  ({red.Count}): {string.Join(" ", red)} = {red.Sum()}\n" +
               $"    blue ({blue.Count}): {string.Join(" ", blue)} = {blue.Sum()}";
    }
}
