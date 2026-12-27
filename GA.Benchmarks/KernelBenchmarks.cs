using BenchmarkDotNet.Attributes;
using GA;

namespace GA.Benchmarks;

/// <summary>The vectorized operator kernels on their own, so a regression in one shows up without the engine around it.</summary>
[MemoryDiagnoser]
public class KernelBenchmarks
{
    private const int Words = 1024;

    private double[] _da = null!, _db = null!, _dc = null!;
    private float[] _fa = null!, _fb = null!, _fc = null!;
    private int[] _ia = null!, _ib = null!, _ic = null!;
    private byte[] _ba = null!, _bb = null!, _bc = null!;
    private ulong[] _wa = null!, _wb = null!, _wc = null!;
    private Rng _rng;

    [Params(64, 1024)]
    public int Length { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _rng = new Rng(1);
        (_da, _db, _dc) = (new double[Length], new double[Length], new double[Length]);
        (_fa, _fb, _fc) = (new float[Length], new float[Length], new float[Length]);
        (_ia, _ib, _ic) = (new int[Length], new int[Length], new int[Length]);
        (_ba, _bb, _bc) = (new byte[Length], new byte[Length], new byte[Length]);
        (_wa, _wb, _wc) = (new ulong[Words], new ulong[Words], new ulong[Words]);
        RealOperators.RandomUniform<double>(_da, -5, 5, ref _rng);
        RealOperators.RandomUniform<double>(_db, -5, 5, ref _rng);
        RealOperators.RandomUniform<float>(_fa, -5, 5, ref _rng);
        RealOperators.RandomUniform<float>(_fb, -5, 5, ref _rng);
        IntegerOperators.RandomUniform(_ia, -1000, 1000, ref _rng);
        IntegerOperators.RandomUniform(_ib, -1000, 1000, ref _rng);
        IntegerOperators.RandomUniform<byte>(_ba, 10, 200, ref _rng);
        IntegerOperators.RandomUniform<byte>(_bb, 10, 200, ref _rng);
        BitOperators.Randomize(_wa, 0, Words * 64, ref _rng);
        BitOperators.Randomize(_wb, 0, Words * 64, ref _rng);
    }

    // Length is in genes for the numeric kernels and in bits (times 8) for the bit kernels.
    private int Bits => Length * 8;

    [Benchmark] public void RandomUniformDouble() => RealOperators.RandomUniform<double>(_dc, -5, 5, ref _rng);
    [Benchmark] public void RandomUniformInt() => IntegerOperators.RandomUniform(_ic, -1000, 1000, ref _rng);
    [Benchmark] public void RandomUniformByte() => IntegerOperators.RandomUniform<byte>(_bc, 10, 200, ref _rng);
    [Benchmark] public void BlendDouble() => RealOperators.Blend<double>(_da, _db, _dc, -5, 5, 0.5, ref _rng);
    [Benchmark] public void BlendFloat() => RealOperators.Blend<float>(_fa, _fb, _fc, -5, 5, 0.5f, ref _rng);
    [Benchmark] public void SbxDouble() => RealOperators.Sbx<double>(_da, _db, _dc, -5, 5, 15, ref _rng);
    [Benchmark] public void SbxFloat() => RealOperators.Sbx<float>(_fa, _fb, _fc, -5, 5, 15, ref _rng);
    [Benchmark] public void ArithmeticInt() => IntegerOperators.Arithmetic<int>(_ia, _ib, _ic, ref _rng);
    [Benchmark] public void ArithmeticByte() => IntegerOperators.Arithmetic<byte>(_ba, _bb, _bc, ref _rng);
    [Benchmark] public void BitRandomize() => BitOperators.Randomize(_wc, 0, Bits, ref _rng);
    [Benchmark] public void BitUniform() => BitOperators.Uniform(_wa, _wb, _wc, 0, Bits, ref _rng);
    [Benchmark] public void BitBinomial() => BitOperators.Binomial(_wa, _wb, _wc, 0, Bits, 0.7f, 0, ref _rng);
    [Benchmark] public void BitFlipHalf() => BitOperators.Flip(_wc, 0, Bits, new GeometricSkip(0.5f), ref _rng);
}

/// <summary>A long list of mixed-type struct items: operators are called per item and field (TODO.md, item 31).</summary>
[MemoryDiagnoser]
public class StructListBenchmarks
{
    private const int Individuals = 256;
    private PopulationStorage _a = null!, _b = null!;
    private Rng _rng;

    [GlobalSetup]
    public void Setup()
    {
        _rng = new Rng(1);
        _a = PopulationStorage.For<LongList>(Individuals);
        _b = PopulationStorage.For<LongList>(Individuals);
        for (int i = 0; i < Individuals; i++) LongList.Randomize(_a.View<LongList>(i), ref _rng);
    }

    [Benchmark(OperationsPerInvoke = Individuals)]
    public void Randomize()
    {
        for (int i = 0; i < Individuals; i++) LongList.Randomize(_b.View<LongList>(i), ref _rng);
    }

    [Benchmark(OperationsPerInvoke = Individuals)]
    public void Crossover()
    {
        for (int i = 0; i < Individuals; i++)
            LongList.Crossover(_a.View<LongList>(i), _a.View<LongList>((i + 1) % Individuals), _b.View<LongList>(i), ref _rng);
    }

    [Benchmark(OperationsPerInvoke = Individuals)]
    public void Mutate()
    {
        for (int i = 0; i < Individuals; i++) LongList.Mutate(_a.View<LongList>(i), 0.01f, ref _rng);
    }
}
