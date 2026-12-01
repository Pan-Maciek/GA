namespace GA.Samples;

/// <summary>Which team each player is on: 0 = red, 1 = blue.</summary>
[Genome]
public readonly ref partial struct TeamSplit
{
    [Gene(Length = 20), Domain(0, 1)]
    public partial Span<int> Team { get; }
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

    [Fitness(Goal.Minimize)]
    public float SkillGap(TeamSplit split)
    {
        int red = 0, blue = 0;
        for (int i = 0; i < Skills.Length; i++)
        {
            if (split.Team[i] == 0) red += Skills[i];
            else blue += Skills[i];
        }
        return Math.Abs(red - blue);
    }

    [Repair]
    public void BalanceTeams(TeamSplit split, ref Rng rng)
    {
        var team = split.Team;
        int blue = 0;
        foreach (var t in team) blue += t;

        int half = team.Length / 2;
        while (blue != half)
        {
            // Move a random player from the bigger team to the smaller one.
            int from = blue > half ? 1 : 0;
            int i = rng.NextInt(team.Length);
            if (team[i] != from) continue;
            team[i] = 1 - from;
            blue += from == 1 ? -1 : 1;
        }
    }

    public string Describe(TeamSplit split)
    {
        var red = new List<int>();
        var blue = new List<int>();
        for (int i = 0; i < Skills.Length; i++)
            (split.Team[i] == 0 ? red : blue).Add(Skills[i]);
        return $"    red  ({red.Count}): {string.Join(" ", red)} = {red.Sum()}\n" +
               $"    blue ({blue.Count}): {string.Join(" ", blue)} = {blue.Sum()}";
    }
}
