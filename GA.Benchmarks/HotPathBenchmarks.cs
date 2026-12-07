using System.Numerics;
using BenchmarkDotNet.Attributes;
using GA;

namespace GA.Benchmarks;

/// <summary>
/// The integer gene operators the generator calls, on 1024 genes of 64 elements each, single-threaded.
/// <see cref="FullRange"/> = false uses a domain whose width + 1 is not a power of two; true uses the whole type.
/// </summary>
[MemoryDiagnoser(false)]
[GenericTypeArguments(typeof(byte))]
[GenericTypeArguments(typeof(short))]
[GenericTypeArguments(typeof(int))]
[GenericTypeArguments(typeof(uint))]
[GenericTypeArguments(typeof(long))]
public class HotPathBenchmarks<T> where T : unmanaged, IBinaryInteger<T>, IMinMaxValue<T>
{
    private const int Rows = 1024, Length = 64;
    private T[] _a = null!, _b = null!, _c = null!;
    private T _min, _max;
    private GeometricSkip _low, _high;

    [Params(false, true)]
    public bool FullRange { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        (_min, _max) = FullRange
            ? (T.MinValue, T.MaxValue)
            : (T.CreateTruncating(3), T.MaxValue / T.CreateTruncating(3) + T.CreateTruncating(7));
        _a = new T[Rows * Length];
        _b = new T[Rows * Length];
        _c = new T[Rows * Length];
        var rng = new Rng(1);
        IntegerOperators.RandomUniform<T>(_a, _min, _max, ref rng);
        IntegerOperators.RandomUniform<T>(_b, _min, _max, ref rng);
        _low = new GeometricSkip(1f / Length);
        _high = new GeometricSkip(0.25f);
    }

    [Benchmark]
    public void Uniform()
    {
        var rng = new Rng(2);
        for (int r = 0; r < Rows; r++) IntegerOperators.RandomUniform(_c.AsSpan(r * Length, Length), _min, _max, ref rng);
    }

    [Benchmark]
    public void ResetLowRate()
    {
        var rng = new Rng(3);
        for (int r = 0; r < Rows; r++) IntegerOperators.RandomReset(_c.AsSpan(r * Length, Length), _min, _max, _low, ref rng);
    }

    [Benchmark]
    public void ResetHighRate()
    {
        var rng = new Rng(4);
        for (int r = 0; r < Rows; r++) IntegerOperators.RandomReset(_c.AsSpan(r * Length, Length), _min, _max, _high, ref rng);
    }

    [Benchmark]
    public void CreepMutate()
    {
        var rng = new Rng(5);
        for (int r = 0; r < Rows; r++) IntegerOperators.Creep(_c.AsSpan(r * Length, Length), _min, _max, 5, _high, ref rng);
    }

    [Benchmark]
    public void ArithCross()
    {
        var rng = new Rng(6);
        for (int r = 0; r < Rows; r++)
            IntegerOperators.Arithmetic<T>(_a.AsSpan(r * Length, Length), _b.AsSpan(r * Length, Length), _c.AsSpan(r * Length, Length), ref rng);
    }
}

/// <summary>Integer genes through the generated code, and the codec of <c>[Binary]</c> integer genes.</summary>
[MemoryDiagnoser(false)]
public class IntegerGenomeBenchmarks
{
    private const int Count = 1024;
    private PopulationStorage _a = null!, _b = null!;
    private ulong[] _bits = null!;

    [GlobalSetup]
    public void Setup()
    {
        _a = PopulationStorage.For<IntArith>(Count);
        _b = PopulationStorage.For<IntArith>(Count);
        var rng = new Rng(1);
        for (int i = 0; i < Count; i++) IntArith.Randomize(_a.View<IntArith>(i), ref rng);
        _bits = new ulong[Count];
        for (int i = 0; i < _bits.Length; i++) _bits[i] = rng.NextUInt64();
    }

    [Benchmark]
    public void IntArithRandomize()
    {
        var rng = new Rng(2);
        for (int i = 0; i < Count; i++) IntArith.Randomize(_b.View<IntArith>(i), ref rng);
    }

    [Benchmark]
    public void IntArithMutate()
    {
        var rng = new Rng(3);
        for (int i = 0; i < Count; i++) IntArith.Mutate(_b.View<IntArith>(i), 0.25f, ref rng);
    }

    [Benchmark]
    public void IntArithCross()
    {
        var rng = new Rng(4);
        for (int i = 0; i < Count; i++)
            IntArith.Crossover(_a.View<IntArith>(rng.NextInt(Count)), _a.View<IntArith>(rng.NextInt(Count)), _b.View<IntArith>(i), ref rng);
    }

    /// <summary>Decodes 20-bit int, 40-bit long and 7-bit byte codes from every word, as a fitness reading the genes would.</summary>
    [Benchmark]
    public long BinaryDecode()
    {
        long sum = 0;
        ReadOnlySpan<ulong> bits = _bits;
        for (int i = 0; i < bits.Length - 1; i++)
        {
            int o = i * 64;
            sum += BitCodec.DecodeInteger(bits, o, 20, -1000, 1000, false);
            sum += BitCodec.DecodeInteger(bits, o + 20, 40, -5_000_000_000L, 5_000_000_000L, true);
            sum += BitCodec.DecodeInteger<byte>(bits, o + 60, 7, 10, 109, false);
        }
        return sum;
    }

    [Benchmark]
    public void BinaryEncode()
    {
        Span<ulong> bits = _bits;
        for (int i = 0; i < bits.Length - 1; i++)
        {
            int o = i * 64;
            BitCodec.EncodeInteger(bits, o, 20, -1000, 1000, false, i - 500);
            BitCodec.EncodeInteger(bits, o + 20, 40, -5_000_000_000L, 5_000_000_000L, true, i * 7_000_000L);
            BitCodec.EncodeInteger<byte>(bits, o + 60, 7, 10, 109, false, (byte)i);
        }
    }
}
