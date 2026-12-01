using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Ga.Generators;

// All model types are value-equatable so the incremental pipeline can cache them.

internal enum Lane { Single, Double, Int32, Bits }

internal enum GeneShape { Span, Ref, RefReadOnly, Value }

internal enum OpKind
{
    // mutation
    Gaussian, RandomReset, Creep, BitFlip, CustomMutation,
    // crossover
    Uniform, SinglePoint, TwoPoint, Arithmetic, Blend, Sbx, CustomCrossover,
}

internal sealed record OpModel(OpKind Kind, double Parameter, string? CustomType, bool IsDefault = false);

internal sealed record GeneModel(
    string Name,
    string Accessibility,
    GeneShape Shape,
    bool HasSetter,
    string PropertyType,   // fully qualified type of the property (e.g. global::System.Span<global::Point>)
    string ElementType,    // fully qualified element type (e.g. global::Point)
    bool ElementIsScalar,  // element type is the lane scalar itself
    Lane Lane,
    int Length,            // items for Span<T> genes, 1 otherwise
    int Count,             // scalars in the lane (or bits for Lane.Bits)
    double Min,
    double Max,
    bool Gray,
    OpModel Mutation,
    OpModel Crossover);

/// <summary>An invalid gene: implemented as a throwing stub so its diagnostic is not buried in cascading errors.</summary>
internal sealed record StubModel(string Name, string Accessibility, string RefKind, string PropertyType, bool HasSetter);

/// <summary>
/// A [Fitness] method. On a genome (shortcut) <see cref="GenomeType"/> is null; on a problem it is the
/// fully qualified genome type taken from the method's single parameter.
/// </summary>
internal sealed record FitnessModel(string MethodName, string? GenomeType, string ArgumentPrefix, bool Minimize, bool ReturnsDouble);

/// <summary>An [Options] method. <see cref="GenomeType"/> is the targeted genome, or null for all genomes.</summary>
internal sealed record OptionsModel(string MethodName, string? GenomeType, bool TakesDefaults);

internal sealed record ProblemModel(
    string? Namespace,
    EquatableArray<ContainingTypeModel> ContainingTypes,
    string Name,
    string HintName,
    EquatableArray<FitnessModel> Fitness,
    EquatableArray<OptionsModel> Options,
    EquatableArray<DiagnosticInfo> Diagnostics);

internal sealed record ContainingTypeModel(string Keyword, string Name);

internal sealed record GenomeModel(
    string? Namespace,
    EquatableArray<ContainingTypeModel> ContainingTypes,
    string Name,
    string HintName,
    bool HasErrors,
    bool HasToString,
    EquatableArray<GeneModel> Genes,
    EquatableArray<StubModel> Stubs,
    FitnessModel? Fitness,
    OptionsModel? Options,
    EquatableArray<DiagnosticInfo> Diagnostics);

internal sealed record LocationInfo(string FilePath, TextSpan Span, LinePositionSpan LineSpan)
{
    public Location ToLocation() => Location.Create(FilePath, Span, LineSpan);

    public static LocationInfo? From(Location? location)
    {
        if (location?.SourceTree is null) return null;
        return new LocationInfo(location.SourceTree.FilePath, location.SourceSpan, location.GetLineSpan().Span);
    }
}

internal sealed record DiagnosticInfo(DiagnosticDescriptor Descriptor, LocationInfo? Location, EquatableArray<string> Arguments)
{
    public Diagnostic ToDiagnostic() =>
        Diagnostic.Create(Descriptor, Location?.ToLocation(), Arguments.AsArray().Cast<object>().ToArray());
}

internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IEnumerable<T>
    where T : IEquatable<T>
{
    private readonly T[]? _items;

    public EquatableArray(T[] items) => _items = items;

    public static implicit operator EquatableArray<T>(T[] items) => new(items);

    public static implicit operator EquatableArray<T>(List<T> items) => new(items.ToArray());

    public int Length => _items?.Length ?? 0;

    public T this[int index] => _items![index];

    public T[] AsArray() => _items ?? Array.Empty<T>();

    public bool Equals(EquatableArray<T> other) => AsArray().SequenceEqual(other.AsArray());

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode()
    {
        int hash = 17;
        foreach (var item in AsArray()) hash = hash * 31 + (item?.GetHashCode() ?? 0);
        return hash;
    }

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)AsArray()).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
