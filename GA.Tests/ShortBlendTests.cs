namespace GA.Tests;

public class ShortBlendTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Short_float_blend_stays_in_the_blx_interval_and_may_alias_a_parent(int length)
    {
        var rng = new Rng(7);
        float[] a = new float[length + 1], b = new float[length + 1], child = new float[length + 1];
        for (int round = 0; round < 2000; round++)
        {
            RealOperators.RandomUniform<float>(a, -1, 1, ref rng);
            RealOperators.RandomUniform<float>(b, -1, 1, ref rng);
            child[length] = 42;
            var replay = rng;
            RealOperators.Blend<float>(a.AsSpan(0, length), b.AsSpan(0, length), child.AsSpan(0, length), -10, 10, 0.5f, ref rng);
            Assert.Equal(42f, child[length]); // nothing past the end
            for (int i = 0; i < length; i++)
            {
                float lo = MathF.Min(a[i], b[i]), hi = MathF.Max(a[i], b[i]), reach = 0.5f * (hi - lo) + 1e-6f;
                Assert.InRange(child[i], lo - reach, hi + reach);
            }
            var inPlace = a.AsSpan(0, length).ToArray();
            RealOperators.Blend<float>(inPlace, b.AsSpan(0, length), inPlace, -10, 10, 0.5f, ref replay);
            Assert.Equal(child.AsSpan(0, length).ToArray(), inPlace);
        }
    }
}
