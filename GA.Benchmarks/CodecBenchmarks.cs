using BenchmarkDotNet.Attributes;
using GA;

namespace GA.Benchmarks;

/// <summary>The codec of <c>[Binary]</c> real genes, with constant arguments as the generated accessors pass them.</summary>
[MemoryDiagnoser(false)]
public class RealCodecBenchmarks
{
    private const int Count = 1024;
    private ulong[] _bits = null!;

    [GlobalSetup]
    public void Setup()
    {
        var rng = new Rng(1);
        _bits = new ulong[Count];
        for (int i = 0; i < _bits.Length; i++) _bits[i] = rng.NextUInt64();
    }

    /// <summary>Decodes a 16-bit Gray float, a 40-bit double and a 7-bit float from every word.</summary>
    [Benchmark]
    public double RealDecode()
    {
        double sum = 0;
        ReadOnlySpan<ulong> bits = _bits;
        for (int i = 0; i < bits.Length - 1; i++)
        {
            int o = i * 64;
            sum += BitCodec.DecodeReal(bits, o, 16, -5f, 5f, true);
            sum += BitCodec.DecodeReal(bits, o + 16, 40, -3.5, 12.25, false);
            sum += BitCodec.DecodeReal(bits, o + 56, 7, 0f, 1f, false);
        }
        return sum;
    }

    [Benchmark]
    public void RealEncode()
    {
        Span<ulong> bits = _bits;
        for (int i = 0; i < bits.Length - 1; i++)
        {
            int o = i * 64;
            BitCodec.EncodeReal(bits, o, 16, -5f, 5f, true, i * 0.01f - 5f);
            BitCodec.EncodeReal(bits, o + 16, 40, -3.5, 12.25, false, i * 0.015);
            BitCodec.EncodeReal(bits, o + 56, 7, 0f, 1f, false, i * 0.001f);
        }
    }
}

/// <summary>
/// Spans shorter than <c>GeometricSkip.BernoulliThreshold</c>, which the rate overloads mutate with one trial per element,
/// as the generator calls them for short genes.
/// </summary>
[MemoryDiagnoser(false)]
public class BernoulliBenchmarks
{
    private const int Rows = 4096;
    private int[] _ints = null!;
    private ulong[] _bits = null!;
    private PopulationStorage _genomes = null!;

    [GlobalSetup]
    public void Setup()
    {
        _ints = new int[Rows * 6];
        _bits = new ulong[Rows];
        _genomes = PopulationStorage.For<Mutations>(Rows);
        var rng = new Rng(1);
        IntegerOperators.RandomUniform<int>(_ints, 0, 1000, ref rng);
        for (int i = 0; i < Rows; i++) Mutations.Randomize(_genomes.View<Mutations>(i), ref rng);
    }

    [Benchmark]
    public void IntReset1()
    {
        var rng = new Rng(2);
        for (int r = 0; r < Rows; r++) IntegerOperators.RandomReset(_ints.AsSpan(r, 1), 0, 1000, 0.3f, ref rng);
    }

    [Benchmark]
    public void IntReset6()
    {
        var rng = new Rng(3);
        for (int r = 0; r < Rows; r++) IntegerOperators.RandomReset(_ints.AsSpan(r * 6, 6), 0, 1000, 0.3f, ref rng);
    }

    [Benchmark]
    public void IntCreep6()
    {
        var rng = new Rng(4);
        for (int r = 0; r < Rows; r++) IntegerOperators.Creep(_ints.AsSpan(r * 6, 6), 0, 1000, 5, 0.3f, ref rng);
    }

    [Benchmark]
    public void BitFlip7()
    {
        var rng = new Rng(5);
        for (int r = 0; r < Rows; r++) BitOperators.Flip(_bits, r * 64 + 3, 7, 0.3f, ref rng);
    }

    /// <summary>The generated Mutate of a genome with long and short genes of every scalar mutation.</summary>
    [Benchmark]
    public void GenomeMutate()
    {
        var rng = new Rng(6);
        for (int i = 0; i < Rows; i++) Mutations.Mutate(_genomes.View<Mutations>(i), 0.05f, ref rng);
    }
}
