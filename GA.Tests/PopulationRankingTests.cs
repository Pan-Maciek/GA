namespace GA.Tests;

public class PopulationRankingTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Partial_ranking_matches_the_full_sort(int shape)
    {
        var rng = new Rng((ulong)shape + 1);
        for (int round = 0; round < 200; round++)
        {
            int n = 4 + rng.NextInt(500), top = 1 + rng.NextInt(n);
            var scores = new double[n];
            for (int i = 0; i < n; i++)
            {
                scores[i] = shape switch
                {
                    0 => rng.NextDouble(),
                    1 => rng.NextInt(4), // many ties
                    _ => rng.NextInt(5) == 0 ? double.NaN : rng.NextInt(8) == 0 ? double.NegativeInfinity : i,
                };
            }
            var full = new PopulationRanking(false).GetOrderArray(scores, default);
            var partial = new PopulationRanking(false).GetTopOrderArray(scores, default, top);
            // Ties may come in another order, so compare the scores, and that nobody appears twice.
            Assert.Equal(full.Skip(n - top).Select(i => scores[i]), partial.Skip(n - top).Select(i => scores[i]));
            Assert.Equal(top, partial.Skip(n - top).Distinct().Count());
        }
    }
}
