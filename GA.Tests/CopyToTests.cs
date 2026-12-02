namespace GA.Tests;

public class CopyToTests
{
    private static void Check<T>(Action<PopulationStorage> copyFirstToSecond) where T : IGenome<T>, allows ref struct
    {
        var storage = PopulationStorage.For<T>(3);
        var rng = new Rng(1);
        for (int i = 0; i < 3; i++) T.Randomize(storage.View<T>(i), ref rng);
        byte[] source = storage.RecordBytes(0).ToArray(), neighbour = storage.RecordBytes(2).ToArray();
        Assert.NotEqual(source, storage.RecordBytes(1).ToArray());

        copyFirstToSecond(storage);

        Assert.Equal(source, storage.RecordBytes(0).ToArray());
        Assert.Equal(source, storage.RecordBytes(1).ToArray());
        Assert.Equal(neighbour, storage.RecordBytes(2).ToArray()); // nothing beyond the record is written
    }

    [Fact]
    public void Copies_every_kind_of_gene()
    {
        Check<Sphere>(s => s.View<Sphere>(0).CopyTo(s.View<Sphere>(1)));
        Check<Flags>(s => s.View<Flags>(0).CopyTo(s.View<Flags>(1)));
        Check<StructFieldsGenome>(s => s.View<StructFieldsGenome>(0).CopyTo(s.View<StructFieldsGenome>(1)));
        Check<Fleet>(s => s.View<Fleet>(0).CopyTo(s.View<Fleet>(1)));
    }

    [Fact]
    public void A_nested_genome_copies_only_itself()
    {
        var storage = PopulationStorage.For<Car>(1);
        var rng = new Rng(2);
        var car = storage.View<Car>(0);
        Car.Randomize(car, ref rng);
        string first = car.Wheels[0].ToString(), third = car.Wheels[2].ToString(), engine = car.Engine.ToString();
        Assert.NotEqual(first, car.Wheels[1].ToString());

        car.Wheels[0].CopyTo(car.Wheels[1]);

        Assert.Equal(first, car.Wheels[1].ToString());
        Assert.Equal(third, car.Wheels[2].ToString());
        Assert.Equal(engine, car.Engine.ToString());
    }

    [Fact]
    public void The_name_is_reserved()
    {
        var result = GeneratorTests.Run("[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } public void CopyTo(G other) { } }");
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "GA018");
    }
}
