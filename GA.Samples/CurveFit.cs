namespace GA.Samples;

/// <summary>Fits y = a x^3 + b x^2 + c x + d (mixed gene kinds: a real span and a binary scalar).</summary>
[Genome]
public readonly ref partial struct CurveFit
{
    /// <summary>a, b, c</summary>
    [Gene(Length = 3), Domain(-5, 5)]
    public partial Span<float> Coefficients { get; }

    /// <summary>d, encoded as a 20-bit Gray-coded fixed-point number.</summary>
    [Binary(Bits = 20), Gene, Domain(-5, 5)]
    public partial float Offset { get; set; }

    public float At(float x)
    {
        var c = Coefficients;
        return ((c[0] * x + c[1]) * x + c[2]) * x + Offset;
    }
}

/// <summary>The problem owns the data and the objective; the genome is only the encoding.</summary>
[Problem]
public sealed partial class CurveProblem
{
    public required float[] Xs { get; init; }
    public required float[] Ys { get; init; }

    /// <summary>Starts from the generated recommendation and tweaks it for this problem.</summary>
    [Options]
    public GaOptions Options(GaOptions defaults) => defaults with
    {
        PopulationSize = 300,
        MaxGenerations = 2000
    };

    [Fitness(Goal.Minimize)]
    public float MeanSquaredError(CurveFit genome)
    {
        float sum = 0;
        for (int i = 0; i < Xs.Length; i++)
        {
            float e = genome.At(Xs[i]) - Ys[i];
            sum += e * e;
        }
        return sum / Xs.Length;
    }

    public static CurveProblem FromCubic(float a, float b, float c, float d, int samples = 200)
    {
        var xs = new float[samples];
        var ys = new float[samples];
        for (int i = 0; i < samples; i++)
        {
            float x = -2f + 4f * i / (samples - 1);
            xs[i] = x;
            ys[i] = ((a * x + b) * x + c) * x + d;
        }
        return new CurveProblem { Xs = xs, Ys = ys };
    }
}
