[Genome]
public partial class SampleGenome
{
    [Gene]
    partial List<(float x, float y)> points { get; set; }


}

record struct Point(float x, float y);