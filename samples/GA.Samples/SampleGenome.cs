using GA;

namespace GA.Samples;

/// <summary>
/// Spread 32 points inside a 20x20 square so that the closest pair is as far apart as possible.
/// </summary>
[Genome]
public readonly ref partial struct SampleGenome
{
    [Gene(Length = 32), Domain(-10, 10)]
    public partial Span<Point> Points { get; }

    [Fitness(Goal.Maximize)]
    public float MinDistance()
    {
        var points = Points;
        float best = float.MaxValue;
        for (int i = 0; i < points.Length; i++)
            for (int j = i + 1; j < points.Length; j++)
            {
                float dx = points[i].X - points[j].X, dy = points[i].Y - points[j].Y;
                best = MathF.Min(best, dx * dx + dy * dy);
            }
        return MathF.Sqrt(best);
    }
}

public record struct Point(float X, float Y);
