using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace GA.Generators;

// All model types are value-equatable so the incremental pipeline can cache them.

/// <summary>The scalar type a gene is stored as, or bits of the shared bit block.</summary>
internal enum Storage { Single, Double, SByte, Byte, Int16, UInt16, Int32, UInt32, Int64, UInt64, Bits }

/// <summary>What a gene encodes; decides its storage, the operators it accepts and its defaults.</summary>
internal enum GeneKind { Real, Integer, Binary, Enum, Permutation, Bool, EnumSpan }

internal enum GeneShape { Span, Ref, RefReadOnly, Value, BitSet }

internal enum OpKind
{
    // mutation
    Gaussian, Polynomial, RandomReset, Creep, BitFlip, CustomMutation,
    // sequence mutations: permutation genes, and Span genes of real and integer kind
    Inversion, Swap, Insertion, Scramble, Displacement, OrOpt,
    // crossover
    Uniform, SinglePoint, TwoPoint, Arithmetic, Blend, Sbx, CustomCrossover,
    // permutation crossovers
    OrderX, Pmx, CycleX, PositionX, AlternatingX, EdgeX,
}

/// <param name="Weight">Sequence mutations: relative probability of being picked from a mix.</param>
/// <param name="Mix">All sequence mutations of a gene that has several (this is the first one); empty otherwise.</param>
internal sealed record OpModel(
    OpKind Kind, double Parameter, string? CustomType, bool IsDefault = false, bool PerScalar = false,
    double Weight = 1, EquatableArray<OpModel> Mix = default)
{
    /// <summary>Rearranges the items of a gene, at most once per gene and child.</summary>
    public bool IsSequenceMutation => IsSequence(Kind);

    public static bool IsSequence(OpKind kind) =>
        kind is OpKind.Inversion or OpKind.Swap or OpKind.Insertion or OpKind.Scramble or OpKind.Displacement or OpKind.OrOpt;
}

/// <summary>
/// The accessors of a partial property definition, mirrored by the generated implementation (partial
/// declarations must agree on modifiers, <c>readonly</c>, accessor kinds and accessor accessibility).
/// </summary>
/// <param name="Modifiers">Property modifiers as declared, with <c>partial</c> moved last (e.g. <c>public readonly partial</c>).</param>
/// <param name="GetModifiers">Modifiers of the <c>get</c> accessor (e.g. <c>readonly</c>), or null when there is no getter.</param>
/// <param name="SetKeyword"><c>set</c>, <c>init</c>, or null when there is no setter.</param>
/// <param name="SetModifiers">Modifiers of the setter (e.g. <c>private</c>).</param>
internal sealed record AccessorsModel(string Modifiers, string? GetModifiers, string? SetKeyword, string SetModifiers)
{
    public bool HasSetter => SetKeyword is not null;
}

/// <summary>The inclusive bounds of every scalar of a gene.</summary>
/// <param name="IntegerMin">The exact bounds of an integer [Domain] (0 for other genes): a double is exact only up to 2^53.</param>
internal readonly record struct GeneDomain(double Min, double Max, decimal IntegerMin = 0, decimal IntegerMax = 0);

internal sealed record GeneModel(
    string Name,
    AccessorsModel Accessors,
    GeneShape Shape,
    string PropertyType,   // fully qualified type of the property (e.g. global::System.Span<global::Point>)
    string ElementType,    // fully qualified element type (e.g. global::Point)
    bool ElementIsScalar,  // element type is the storage scalar itself
    GeneKind Kind,
    Storage Storage,       // where the gene is stored
    Storage ValueStorage,  // the scalar type of its values and bounds (Int32 for enum indices)
    int Length,            // items for Span<T> genes, 1 otherwise
    int Count,             // scalars in the storage (or bits for Storage.Bits)
    GeneDomain Domain,
    bool Gray,
    OpModel Mutation,
    OpModel Crossover,
    EquatableArray<string> EnumMembers = default, // enum genes: the declared values (fully qualified, distinct), in index order
    double MutationRateFactor = 1, // effective mutation rate = min(1, rate * factor); 0 = never mutated
    string? RandomMethod = null,   // the [Random] method of the item struct, fully qualified
    VariableLength? Variable = null, // a Span gene whose length changes: Length is then its capacity (MaxLength)
    bool ContiguousEnum = false,     // enum gene whose declared values are 0, 1, ..., count - 1
    bool Runtime = false)            // Length (or MaxLength) = Gene.Runtime: Length is then 1 and Count the scalars per item
{
    /// <summary>Values are whole numbers: integer genes, binary-encoded ints and enum indices.</summary>
    public bool IsInteger => ValueStorage.IsInteger();

    /// <summary>Random reset replaces whole items with new ones from the struct's [Random] method.</summary>
    public bool ResetsItems => RandomMethod is not null && Mutation.Kind == OpKind.RandomReset;

    /// <summary>The gene is mutated by rearranging its items, once per gene: a permutation gene or a Span gene with a sequence mutation.</summary>
    public bool IsSequenceMutated => Mutation.IsSequenceMutation;

    /// <summary>Scalars per item: Count / Length (Length is 1 for genes sized at run time).</summary>
    public int PerItem => Count / Math.Max(1, Length);
}

/// <summary>
/// The length range of a variable-length <c>Span</c> gene (<c>[Gene(MinLength = 1, MaxLength = 50)]</c>) and its length
/// mutation (<c>[LengthMutation(Insert, Delete)]</c>). The record holds an <c>int</c> with the current length and room for
/// <see cref="Max"/> items; the items at positions &gt;= length are always zero bytes.
/// </summary>
/// <param name="Insert">Per-child probability of inserting a random item (before the mutation rate factor).</param>
/// <param name="Delete">Per-child probability of deleting an item (before the mutation rate factor).</param>
internal sealed record VariableLength(int Min, int Max, double Insert, double Delete)
{
    /// <summary>The length is mutated at all.</summary>
    public bool MutatesLength => Insert > 0 || Delete > 0;
}

/// <summary>
/// A nested genome: <c>[Gene] partial Engine Engine { get; }</c> (one) or <c>[Gene(Length = 4)] partial GenomeSpan&lt;Wheel&gt; Wheels { get; }</c>.
/// Everything the parent needs from the child is baked in here (record size and complexity counts, read by the parser
/// from the child's own model with the same layout and heuristic code as the child's generated code), so the model is
/// a plain value and a change to the child that matters to the parent changes this model.
/// </summary>
/// <param name="ChildType">Fully qualified type of the child genome.</param>
/// <param name="IsSpan">A <c>GenomeSpan&lt;T&gt;</c> of <see cref="Length"/> children rather than a single one.</param>
/// <param name="ChildRecordSize">Bytes of one child record (including the child's own nested genomes).</param>
/// <param name="Child">The child's complexity (D and U counts); the parent counts it <see cref="Length"/> times.</param>
internal sealed record NestedModel(
    string Name,
    AccessorsModel Accessors,
    string PropertyType,
    string ChildType,
    bool IsSpan,
    int Length,
    double MutationRateFactor,
    int ChildRecordSize,
    OptionsHeuristic Child,
    StructItemModel? Struct = null,
    VariableLength? Variable = null, // struct items only: Length is then the capacity (MaxLength)
    bool ChildUsesSkip = true,       // whether the child's Mutate benefits from a precomputed GeometricSkip
    bool ChildIsReal = false,        // a child genome of reals only, which has coordinates (see Emitter.Coordinates.cs)
    bool ChildMutatesUnits = false); // a child genome with a MutateSpan: one skip stream over the units of all children

/// <summary>
/// The items of a gene whose struct type has its own operators per field. It is handled like a nested genome: the generator
/// emits a private view type (<see cref="NestedModel.ChildType"/>) that has the fields as genes at the struct's own offsets.
/// </summary>
/// <param name="Type">Fully qualified type of the struct.</param>
/// <param name="Offsets">Byte offset of each field inside the struct.</param>
/// <param name="RandomMethod">The struct's [Random] method, fully qualified, or null.</param>
/// <param name="ResetsItems">[RandomResetMutation] on the gene: whole items are replaced instead of mutating the fields.</param>
internal sealed record StructItemModel(
    string Type, GeneShape Shape, EquatableArray<GeneModel> Fields, EquatableArray<int> Offsets, string? RandomMethod = null, bool ResetsItems = false);

/// <summary>An invalid gene: implemented as a throwing stub so its diagnostic is not buried in cascading errors.</summary>
internal sealed record StubModel(string Name, AccessorsModel Accessors, string RefKind, string PropertyType);

/// <summary>One [Objective] member of a multi-objective [Evaluate] result struct.</summary>
/// <param name="MemberName">C#-escaped member identifier (e.g. <c>@class</c>).</param>
/// <param name="DisplayName">Unescaped member name for <c>IMultiObjectiveProblem.ObjectiveNames</c>.</param>
internal sealed record ObjectiveModel(string MemberName, string DisplayName, bool Minimize);

/// <summary>One [Descriptor] member of a Quality-Diversity [Evaluate] result struct.</summary>
/// <param name="MemberName">C#-escaped member identifier (e.g. <c>@class</c>).</param>
/// <param name="DisplayName">Unescaped member name for <c>DescriptorAxis.Name</c>.</param>
internal sealed record DescriptorModel(string MemberName, string DisplayName, double Min, double Max, int Bins);

/// <summary>
/// A [Fitness] or [Evaluate] method. On a genome (shortcut) <see cref="GenomeType"/> is null; on a problem it is the
/// fully qualified genome type taken from the method's single parameter.
/// </summary>
/// <param name="FitnessMember">For a single-objective [Evaluate] method: the [Fitness] member of the returned struct; null otherwise.</param>
/// <param name="ConstraintMembers">For an [Evaluate] method: the [Constraint] members of the returned struct.</param>
/// <param name="Objectives">For a multi-objective [Evaluate] method: the [Objective] members of the returned struct (at least 2); empty otherwise.</param>
/// <param name="Descriptors">For a Quality-Diversity [Evaluate] method: the [Descriptor] members of the returned struct; empty otherwise.</param>
internal sealed record FitnessModel(
    string MethodName, string? GenomeType, string ArgumentPrefix, bool Minimize, ExtraArguments Extra = default,
    string? FitnessMember = null, EquatableArray<string> ConstraintMembers = default, EquatableArray<ObjectiveModel> Objectives = default,
    EquatableArray<DescriptorModel> Descriptors = default)
{
    public bool IsMultiObjective => Objectives.Length > 0;
    public bool HasDescriptors => Descriptors.Length > 0;
}

/// <summary>What a problem method takes after the genome.</summary>
/// <param name="Text">The arguments with a leading comma, e.g. <c>, workspace_CreateBody, ref rng</c>.</param>
/// <param name="Workspaces">Names of the [Workspace] methods whose objects are passed.</param>
internal readonly record struct ExtraArguments(string Text, EquatableArray<string> Workspaces, bool TakesRng);

/// <summary>A [Workspace] method: <see cref="Type"/> is the fully qualified type of the objects it creates.</summary>
internal sealed record WorkspaceModel(string MethodName, string Type)
{
    /// <summary>The local of a generated loop that holds the thread's object.</summary>
    public static string Local(string methodName) => "workspace_" + methodName;

    /// <summary>The generated property that returns the thread's object.</summary>
    public static string Property(string methodName) => "__Workspace_" + methodName;
}

/// <summary>A [Constraint] method of a problem, returning the violation of <see cref="GenomeType"/>.</summary>
internal sealed record ConstraintModel(string MethodName, string GenomeType, string ArgumentPrefix, ExtraArguments Extra);

/// <summary>A [Repair] method of a problem.</summary>
internal sealed record RepairModel(string MethodName, string GenomeType, string ArgumentPrefix, ExtraArguments Extra);

/// <summary>A problem-aware [Mutation] method of a problem.</summary>
internal sealed record ProblemMutationModel(string MethodName, string GenomeType, string ArgumentPrefix, bool Replace, ExtraArguments Extra);

/// <summary>A problem-aware [Crossover] method of a problem.</summary>
internal sealed record ProblemCrossoverModel(
    string MethodName, string GenomeType, string PrefixA, string PrefixB, string PrefixChild, ExtraArguments Extra);

/// <summary>An [Initialize] method of a problem; takes an <c>int index</c> and/or a <c>ref Rng</c> after the genome.</summary>
internal sealed record InitializeModel(string MethodName, string GenomeType, string ArgumentPrefix, bool TakesIndex, bool TakesRng);

/// <summary>An [Options] method. <see cref="GenomeType"/> is the targeted genome, or null for all genomes.</summary>
internal sealed record OptionsModel(string MethodName, string? GenomeType, bool TakesDefaults);

/// <summary>
/// A genome with genes sized at run time that a problem evaluates, and the problem's [Shape] method for it (null when it has
/// none, which is reported; the generated CreateShape then throws).
/// </summary>
internal sealed record ShapeModel(string GenomeType, string? MethodName);

internal sealed record ProblemModel(
    string? Namespace,
    EquatableArray<ContainingTypeModel> ContainingTypes,
    string Name,
    string HintName,
    EquatableArray<FitnessModel> Fitness,
    EquatableArray<OptionsModel> Options,
    EquatableArray<ConstraintModel> Constraints,
    EquatableArray<RepairModel> Repairs,
    EquatableArray<InitializeModel> Initializers,
    EquatableArray<RepairModel> Randomizers, // [Random] methods; they look like repair methods
    EquatableArray<WorkspaceModel> Workspaces, // the ones that are used
    EquatableArray<DiagnosticInfo> Diagnostics,
    EquatableArray<ShapeModel> Shapes = default, // genomes sized at run time
    EquatableArray<ProblemMutationModel> Mutations = default,
    EquatableArray<ProblemCrossoverModel> Crossovers = default);

internal sealed record ContainingTypeModel(string Keyword, string Name);

internal sealed record GenomeModel(
    string? Namespace,
    EquatableArray<ContainingTypeModel> ContainingTypes,
    string Name,
    string HintName,
    bool Fatal,              // the struct itself is unusable (not a ref partial struct, generic, ...): emit nothing
    bool ImplementsInterface,// false when generated members would clash with user members (GA018)
    bool SelfEvaluating,     // declares a [Fitness] method (Fitness is null when that method is invalid)
    bool HasToString,
    EquatableArray<GeneModel> Genes,
    EquatableArray<StubModel> Stubs,
    FitnessModel? Fitness,
    OptionsModel? Options,
    EquatableArray<DiagnosticInfo> Diagnostics,
    EquatableArray<NestedModel> Nested = default, // nested genomes: their blocks follow the own genes in a record
    string? RandomMethod = null,                  // the genome's own [Random] method
    bool IsSized = false);                        // declares genes sized at run time (valid or not): it gets a Shape, and its views carry one

internal sealed record LocationInfo(string FilePath, TextSpan Span, LinePositionSpan LineSpan)
{
    public Location ToLocation() => Location.Create(FilePath, Span, LineSpan);

    public static LocationInfo? From(Location? location)
    {
        if (location?.SourceTree is null) return null;
        return new LocationInfo(location.SourceTree.FilePath, location.SourceSpan, location.GetLineSpan().Span);
    }

    public static LocationInfo? Of(ISymbol symbol) => From(symbol.Locations.FirstOrDefault());
}

internal sealed record DiagnosticInfo(DiagnosticDescriptor Descriptor, LocationInfo? Location, EquatableArray<string> Arguments)
{
    public Diagnostic ToDiagnostic()
    {
        string[] args = Arguments.AsArray();
        object[]? boxed = args.Length == 0 ? null : Array.ConvertAll(args, static x => (object)x);
        return Diagnostic.Create(Descriptor, Location?.ToLocation(), boxed);
    }
}

/// <summary>Text helpers shared by the parser (diagnostics) and the emitter (generated code and docs).</summary>
internal static class Text
{
    public static string Label(this GeneKind kind) => kind switch
    {
        GeneKind.Real => "real",
        GeneKind.Integer => "integer",
        GeneKind.Binary => "binary",
        GeneKind.Permutation => "permutation",
        GeneKind.Bool => "bool",
        GeneKind.EnumSpan => "enum span",
        _ => "enum",
    };

    public static bool IsVariable(this GeneModel gene) => gene.Variable is not null;

    public static string Label(this NestedModel nested) => nested.Struct is null ? "nested genome" : "struct";

    public static bool IsInteger(this Storage storage) => storage is >= Storage.SByte and <= Storage.UInt64;

    /// <summary>The smallest and largest value of an integer storage type.</summary>
    public static (decimal Min, decimal Max) Limits(this Storage storage) => storage switch
    {
        Storage.SByte => (sbyte.MinValue, sbyte.MaxValue),
        Storage.Byte => (byte.MinValue, byte.MaxValue),
        Storage.Int16 => (short.MinValue, short.MaxValue),
        Storage.UInt16 => (ushort.MinValue, ushort.MaxValue),
        Storage.Int32 => (int.MinValue, int.MaxValue),
        Storage.UInt32 => (uint.MinValue, uint.MaxValue),
        Storage.Int64 => (long.MinValue, long.MaxValue),
        _ => (ulong.MinValue, ulong.MaxValue),
    };

    /// <summary>The C# keyword of the scalar a gene is stored as.</summary>
    public static string Keyword(this Storage storage) => storage switch
    {
        Storage.Single => "float",
        Storage.Double => "double",
        Storage.SByte => "sbyte",
        Storage.Byte => "byte",
        Storage.Int16 => "short",
        Storage.UInt16 => "ushort",
        Storage.Int32 => "int",
        Storage.UInt32 => "uint",
        Storage.Int64 => "long",
        _ => "ulong",
    };

    /// <summary>A fully qualified type name without <c>global::</c>.</summary>
    public static string TypeName(string fullyQualified) => fullyQualified.Replace("global::", "");

    /// <summary>The last segment of a fully qualified type name (e.g. <c>Point</c>).</summary>
    public static string ShortName(string fullyQualified)
    {
        string name = TypeName(fullyQualified);
        int dot = name.LastIndexOf('.');
        return dot < 0 ? name : name.Substring(dot + 1);
    }

    /// <summary>A symbol's name as it must be written in code: <c>@event</c> for a member declared as <c>@event</c>, whose Name is <c>event</c>.</summary>
    public static string Escaped(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    /// <summary>All digits of a whole number.</summary>
    public static string Integer(decimal value) => value.ToString("F0", CultureInfo.InvariantCulture);

    /// <summary>A number for generated comments and docs.</summary>
    public static string Number(double value) => value.ToString("G4", CultureInfo.InvariantCulture);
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

    public bool Equals(EquatableArray<T> other)
    {
        T[] a = AsArray(), b = other.AsArray();
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!a[i].Equals(b[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode()
    {
        T[] a = AsArray();
        int hash = 17;
        for (int i = 0; i < a.Length; i++) hash = hash * 31 + a[i].GetHashCode();
        return hash;
    }

    public Enumerator GetEnumerator() => new(AsArray());

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => ((IEnumerable<T>)AsArray()).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => AsArray().GetEnumerator();

    public struct Enumerator
    {
        private readonly T[] _items;
        private int _index;

        internal Enumerator(T[] items)
        {
            _items = items;
            _index = -1;
        }

        public readonly T Current => _items[_index];

        public bool MoveNext() => ++_index < _items.Length;
    }
}
