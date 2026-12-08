using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GA.Generators;

internal static partial class Parser
{
    /// <summary>The generated method that sets the length of a variable-length gene.</summary>
    public static string SetLengthName(string gene) => "Set" + gene + "Length";

    /// <summary>The generated constant with the capacity of a variable-length gene.</summary>
    public static string MaxLengthName(string gene) => gene + "MaxLength";

    /// <summary>The MinLength and MaxLength arguments of a [Gene]; Given when either is set.</summary>
    /// <remarks>A MaxLength of <c>Gene.Runtime</c> is read as the smallest valid one; the caller marks the gene as sized at run time.</remarks>
    private static (bool Given, int Min, int? Max) VariableArguments(AttributeData? gene)
    {
        bool given = false, runtimeMax = false;
        int min = 0;
        int? max = null;
        foreach (var named in gene?.NamedArguments ?? [])
        {
            switch (named.Key)
            {
                case "MinLength": given = true; if (TryGet(named.Value, out int lo)) min = Nominal(lo, 0); break;
                case "MaxLength": given = true; if (TryGet(named.Value, out int hi)) { max = hi; runtimeMax = hi == RuntimeLength; } break;
            }
        }
        if (runtimeMax) max = Math.Max(1, min);
        return (given, min, max);
    }

    /// <summary>The value of <c>GA.Gene.Runtime</c>: a Length, MinLength or MaxLength known only at run time.</summary>
    internal const int RuntimeLength = int.MinValue;

    /// <summary>A length argument, with <c>Gene.Runtime</c> replaced by <paramref name="nominal"/> so that parsing goes on as for a valid length.</summary>
    private static int Nominal(int value, int nominal = 1) => value == RuntimeLength ? nominal : value;

    /// <summary>Which of Length, MinLength and MaxLength of a [Gene] are <c>Gene.Runtime</c>.</summary>
    private static (bool Length, bool Min, bool Max) RuntimeArguments(AttributeData? gene)
    {
        bool length = false, min = false, max = false;
        foreach (var named in gene?.NamedArguments ?? [])
        {
            if (!TryGet(named.Value, out int value) || value != RuntimeLength) continue;
            switch (named.Key)
            {
                case "Length": length = true; break;
                case "MinLength": min = true; break;
                case "MaxLength": max = true; break;
            }
        }
        return (length, min, max);
    }

    /// <summary>Whether a property's [Gene] has a Length or MaxLength of <c>Gene.Runtime</c>; for problems, which only see the genome's symbol.</summary>
    internal static bool HasRuntimeLength(IPropertySymbol property)
    {
        var (length, _, max) = RuntimeArguments(GetAttribute(property, GeneAttribute));
        return length || max;
    }

    /// <summary>A genome with genes sized at run time, judged from its declaration.</summary>
    internal static bool IsSizedGenome(INamedTypeSymbol genome) =>
        genome.GetMembers().OfType<IPropertySymbol>().Any(HasRuntimeLength);

    /// <summary>
    /// Parses a gene and, when its Length or MaxLength is <c>Gene.Runtime</c>, checks that its shape supports it and marks it.
    /// A gene that doesn't is reported (GA061) and becomes a stub.
    /// </summary>
    private static GeneModel? TryParseGene(
        IPropertySymbol property, INamedTypeSymbol declaring, ParseContext context, List<DiagnosticInfo> diagnostics, CancellationToken ct,
        out NestedModel? nestedGene)
    {
        var runtime = RuntimeArguments(GetAttribute(property, GeneAttribute));
        var gene = TryParseGeneCore(property, declaring, context, diagnostics, ct, out nestedGene);
        if (!runtime.Length && !runtime.Min && !runtime.Max) return gene;

        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidRuntimeGene, LocationInfo.Of(property), property.Name, reason);
        if (runtime.Min)
        {
            Invalid("MinLength cannot be Gene.Runtime; only Length and MaxLength can");
        }
        else if (nestedGene is not null)
        {
            Invalid(nestedGene.Struct is null
                ? "nested genomes cannot be sized at run time yet"
                : "Span genes of structs whose fields have their own domains or operators cannot be sized at run time yet");
        }
        else if (gene is null)
        {
            return null; // already reported
        }
        else if (gene.Shape == GeneShape.BitSet)
        {
            Invalid("BitSet genes cannot be sized at run time yet");
        }
        else if (gene.Shape != GeneShape.Span || gene.Kind is not (GeneKind.Real or GeneKind.Integer or GeneKind.EnumSpan or GeneKind.Permutation))
        {
            Invalid("only Span genes have a length");
        }
        else
        {
            return gene with { Runtime = true };
        }
        nestedGene = null;
        return null;
    }

    private const double DefaultInsert = 0.05, DefaultDelete = 0.05; // the [LengthMutation] defaults

    /// <summary>
    /// Validates the length range and [LengthMutation] of a Span gene with MaxLength; null when invalid (reported as GA059).
    /// </summary>
    private static VariableLength? ParseVariable(
        IPropertySymbol property, (bool Given, int Min, int? Max) arguments, bool lengthGiven, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        int errorsBefore = CountErrors(diagnostics);
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidVariableLengthGene, location, property.Name, reason);

        var (_, min, max) = arguments;
        if (lengthGiven) Invalid("Length and MaxLength cannot be combined; MaxLength makes the length variable");
        if (max is null) Invalid("MinLength needs MaxLength");
        else if (max < 1 || max > int.MaxValue / 2) Invalid("MaxLength must be at least 1 (and at most 1073741823)");
        else if (min < 0 || min > max) Invalid($"MinLength must be between 0 and MaxLength ({max})");

        double insert = DefaultInsert, delete = DefaultDelete;
        if (GetAttribute(property, LengthMutationAttribute) is { } attribute)
            foreach (var named in attribute.NamedArguments)
            {
                if (named.Key == "Insert" && TryGetDouble(named.Value) is { } i) insert = i;
                if (named.Key == "Delete" && TryGetDouble(named.Value) is { } d) delete = d;
            }
        if (!(insert >= 0 && insert <= 1) || !(delete >= 0 && delete <= 1))
            Invalid($"[LengthMutation] Insert ({Format(insert)}) and Delete ({Format(delete)}) must be probabilities in [0, 1]");

        return CountErrors(diagnostics) > errorsBefore ? null : new VariableLength(min, max!.Value, insert, delete);
    }

    private static GeneModel? TryParseGeneCore(
        IPropertySymbol property, INamedTypeSymbol declaring, ParseContext context, List<DiagnosticInfo> diagnostics, CancellationToken ct,
        out NestedModel? nestedGene)
    {
        nestedGene = null;
        var compilation = context.Compilation;
        var geneAttr = GetAttribute(property, GeneAttribute);
        var binaryAttr = GetAttribute(property, BinaryAttribute);
        var domainAttr = GetAttribute(property, DomainAttribute);
        bool isPermutation = HasAttribute(property, PermutationAttribute);

        string name = property.Name;
        var location = LocationInfo.Of(property);
        if (geneAttr is null && binaryAttr is null && !isPermutation)
        {
            if (domainAttr is not null)
                Report(diagnostics, Diagnostics.DomainWithoutGene, location, name);
            return null;
        }
        int errorsBefore = CountErrors(diagnostics);

        if (property.IsStatic || !property.IsPartialDefinition || property.PartialImplementationPart is not null)
        {
            Report(diagnostics, Diagnostics.GeneMustBePartialProperty, location, name);
            return null;
        }

        // MinLength and MaxLength make a Span gene variable-length; the shapes that don't support it are reported here.
        var variableArguments = VariableArguments(geneAttr);
        bool lengthMutation = HasAttribute(property, LengthMutationAttribute);
        if (lengthMutation && !variableArguments.Given)
            Report(diagnostics, Diagnostics.InvalidVariableLengthGene, location, name, "[LengthMutation] only applies to genes with MaxLength");
        // True when reported: the gene then gets a stub without the cascade of "Length is missing" errors.
        bool NotVariable(string what)
        {
            if (variableArguments.Given)
                Report(diagnostics, Diagnostics.InvalidVariableLengthGene, location, name,
                    $"MinLength and MaxLength don't apply to {what}; only to Span genes of real, integer, struct or enum items");
            return variableArguments.Given;
        }

        // A property whose type is a genome (or a GenomeSpan of them) nests that genome; it takes no other kind of gene.
        if (NestedShape(property, out var nestedElement) != NestedKind.None)
        {
            if (NotVariable("nested genomes")) return null;
            nestedGene = ParseNestedGene(property, nestedElement, declaring, context, location, diagnostics, errorsBefore, ct);
            return null;
        }
        if (isPermutation && NotVariable("permutation genes")) return null;
        if (isPermutation)
            return ParsePermutationGene(property, geneAttr, binaryAttr is not null, domainAttr is not null,
                compilation, location, diagnostics, errorsBefore, ct);

        bool isBinary = binaryAttr is not null;
        if (geneAttr is null)
        {
            Report(diagnostics, Diagnostics.InvalidBinaryGene, location, name, "[Binary] needs [Gene] as well");
            return null;
        }

        // Erroneous arguments (Kind == Error) are reported by the compiler; they are ignored here.
        int length = 0;
        bool lengthGiven = false;
        int? bits = null;
        bool gray = true;
        double factor = 1;
        foreach (var named in binaryAttr is null ? geneAttr.NamedArguments : geneAttr.NamedArguments.AddRange(binaryAttr.NamedArguments))
        {
            switch (named.Key)
            {
                case "Length": lengthGiven = true; if (TryGet(named.Value, out int l)) length = Nominal(l); break;
                case "Bits": if (TryGet(named.Value, out int b)) bits = b; break;
                case "Gray": if (TryGet(named.Value, out bool g)) gray = g; break;
                case "MutationRateFactor": if (TryGetDouble(named.Value) is { } f) factor = f; break;
            }
        }

        if (IsBoolGene(property) && NotVariable("bool and BitSet genes")) return null;
        if (IsBoolGene(property))
            return ParseBoolGene(property, isBinary, domainAttr is not null, length, factor, location, compilation, diagnostics, errorsBefore, ct);

        // ---- shape ----------------------------------------------------------------------
        GeneShape shape;
        ITypeSymbol element;
        if (property.ReturnsByRef) { shape = GeneShape.Ref; element = property.Type; }
        else if (property.ReturnsByRefReadonly) { shape = GeneShape.RefReadOnly; element = property.Type; }
        else if (SpanElement(property.Type) is { } item) { shape = GeneShape.Span; element = item; }
        else { shape = GeneShape.Value; element = property.Type; }

        VariableLength? variable = null;
        if (isBinary) NotVariable("binary genes");
        else if (shape != GeneShape.Span) NotVariable("single-value and ref genes");
        else if (variableArguments.Given)
        {
            variable = ParseVariable(property, variableArguments, lengthGiven, location, diagnostics);
            length = variable?.Max ?? 1;
        }

        if (shape == GeneShape.Span)
        {
            if (property.SetMethod is not null)
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, name, "Span<T> genes must be get-only");
            if (length < 1 && !variableArguments.Given)
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, name, "Span<T> genes require Length >= 1");
        }
        else
        {
            if (length > 1)
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, name, "Length is only valid for Span<T> genes");
            length = 1;
        }

        if (!IsFinite(factor) || factor < 0)
            Report(diagnostics, Diagnostics.InvalidMutationRateFactor, location, name, Format(factor));

        if (element.TypeKind == TypeKind.Enum)
            return ParseEnumGene(property, (INamedTypeSymbol)element, shape, isBinary, domainAttr is not null, length, factor, location, compilation, diagnostics, errorsBefore, ct, variable);

        if (!isBinary && HasOwnFields(element))
        {
            nestedGene = ParseStructGene(property, (INamedTypeSymbol)element, shape, length, factor, domainAttr is not null,
                compilation, location, diagnostics, errorsBefore, ct, variable);
            return null;
        }

        // ---- element type -> storage -------------------------------------------------------
        Storage storage;
        Storage valueStorage; // the scalar type the bounds are expressed in
        int scalarsPerItem;
        if (isBinary)
        {
            if (shape != GeneShape.Value)
                Report(diagnostics, Diagnostics.InvalidBinaryGene, location, name, "must be declared as 'partial T Name { get; set; }'");
            if (!TryScalarStorage(element, out valueStorage))
            {
                Report(diagnostics, Diagnostics.InvalidBinaryGene, location, name, "type must be float, double or an integer type up to 64 bits");
                return null;
            }
            storage = Storage.Bits;
            scalarsPerItem = 1;
        }
        else
        {
            var flatten = TryFlatten(element, 0, out storage, out scalarsPerItem);
            if (flatten.Error is not null)
            {
                Report(diagnostics, Diagnostics.UnsupportedStructLayout, location, name, flatten.Struct!.ToDisplayString(), flatten.Error);
                return null;
            }
            if (!flatten.Ok)
            {
                Report(diagnostics, Diagnostics.UnsupportedGeneType, location, name, element.ToDisplayString());
                return null;
            }
            valueStorage = storage;
            if ((long)scalarsPerItem * length > int.MaxValue / 2)
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, name, "Length is too large");
        }

        bool isInteger = valueStorage.IsInteger();
        var parsedDomain = ParseDomain(domainAttr, valueStorage, name, location, diagnostics); // validated before anything is computed from it
        var domain = parsedDomain.GetValueOrDefault();

        if (isBinary)
        {
            // Explicit Bits (even 0) is validated; only an absent Bits argument means "choose for me".
            int? neededBits = isInteger && parsedDomain is not null ? BitsFor((ulong)(domain.IntegerMax - domain.IntegerMin)) : null;
            int resolvedBits = bits ?? neededBits ?? 16;
            int maxBits = valueStorage is Storage.Int64 or Storage.UInt64 ? 64 : 52;
            if (resolvedBits < 1 || resolvedBits > maxBits)
                Report(diagnostics, Diagnostics.InvalidBinaryGene, location, name, $"Bits must be between 1 and {maxBits}");
            else if (resolvedBits < neededBits)
                Report(diagnostics, Diagnostics.TooFewBits, location, name,
                    resolvedBits.ToString(CultureInfo.InvariantCulture), neededBits.Value.ToString(CultureInfo.InvariantCulture));
            bits = resolvedBits;
        }

        // ---- operators ------------------------------------------------------------------
        var kind = isBinary ? GeneKind.Binary : isInteger ? GeneKind.Integer : GeneKind.Real;
        var mutation = ParseOperator(property, true, kind, shape, storage, compilation, location, diagnostics, variable is not null);
        var crossover = VariableCrossover(ParseOperator(property, false, kind, shape, storage, compilation, location, diagnostics, variable is not null), variable);
        string? randomMethod = isBinary ? null : RandomMethodOf(element, declaring, compilation, diagnostics);

        if (CountErrors(diagnostics) > errorsBefore) return null;

        bool scalar = TryScalarStorage(element, out _);
        // A custom operator is written for the current type, so changing it is not a simple improvement.
        if (kind == GeneKind.Integer && shape == GeneShape.Span && scalar && mutation.CustomType is null && crossover.CustomType is null)
        {
            var smaller = SmallestStorage(domain.IntegerMin, domain.IntegerMax);
            long saved = (long)(storage.Size() - smaller.Size()) * length;
            if (saved >= 64) // a cache line; less is not worth a suggestion
                Report(diagnostics, Diagnostics.SmallerIntegerType, location, name, smaller.Keyword(), saved.ToString(CultureInfo.InvariantCulture));
        }
        return new GeneModel(
            name,
            Accessors(property, ct),
            shape,
            property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            element.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            scalar,
            kind,
            storage,
            valueStorage,
            length,
            isBinary ? bits!.Value : scalarsPerItem * length,
            domain,
            gray,
            mutation,
            crossover,
            MutationRateFactor: factor,
            RandomMethod: randomMethod,
            Variable: variable);
    }

    /// <summary>Cut-and-splice (a single point that may fall at different places in the parents) is the default of every variable-length gene.</summary>
    private static OpModel VariableCrossover(OpModel crossover, VariableLength? variable) =>
        variable is not null && crossover.IsDefault ? new OpModel(OpKind.SinglePoint, 0, null, IsDefault: true) : crossover;

    private static bool IsBitSet(ITypeSymbol type) => type is INamedTypeSymbol named && IsFullName(named, BitSetType);

    /// <summary>The property is a bool, a BitSet or (to point at BitSet) a Span of bools, in any shape.</summary>
    private static bool IsBoolGene(IPropertySymbol property) =>
        property.Type.SpecialType == SpecialType.System_Boolean || IsBitSet(property.Type) ||
        SpanElement(property.Type)?.SpecialType == SpecialType.System_Boolean;

    /// <summary>T when the type is <c>Span&lt;T&gt;</c> or <c>ReadOnlySpan&lt;T&gt;</c>, else null.</summary>
    private static ITypeSymbol? SpanElement(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named &&
        FullName(named.OriginalDefinition) is "System.Span`1" or "System.ReadOnlySpan`1" ? ((INamedTypeSymbol)type).TypeArguments[0] : null;

    /// <summary>
    /// <c>[Gene] partial bool Name { get; set; }</c> or <c>[Gene(Length = n)] partial BitSet Name { get; }</c>:
    /// one bit per flag, with the bit operators of binary genes.
    /// </summary>
    private static GeneModel? ParseBoolGene(
        IPropertySymbol property, bool isBinary, bool hasDomain, int length, double factor, LocationInfo? location,
        Compilation compilation, List<DiagnosticInfo> diagnostics, int errorsBefore, CancellationToken ct)
    {
        string name = property.Name;
        bool isSet = IsBitSet(property.Type);
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidBoolGene, location, name, reason);

        if (isBinary)
            Invalid("use [Gene]; flags are always stored as one bit each");
        if (hasDomain)
            Invalid("[Domain] does not apply; the values are false and true");
        if (property.ReturnsByRef || property.ReturnsByRefReadonly)
            Invalid("a single bit cannot be returned by reference; declare it as 'partial bool Name { get; set; }' or 'partial BitSet Name { get; }'");
        else if (!isSet && property.Type.SpecialType != SpecialType.System_Boolean)
            Invalid("use 'partial BitSet Name { get; }' instead of Span<bool>");
        else if (isSet && property.SetMethod is not null)
            Invalid("BitSet genes must be get-only");
        if (isSet && length is < 1 or > int.MaxValue / 2)
            Invalid("BitSet genes require Length >= 1 (and at most 1073741823)");
        if (!isSet && length > 1 && property.Type.SpecialType == SpecialType.System_Boolean)
            Invalid("Length is only valid for BitSet genes");
        if (!IsFinite(factor) || factor < 0)
            Report(diagnostics, Diagnostics.InvalidMutationRateFactor, location, name, Format(factor));

        var shape = isSet ? GeneShape.BitSet : GeneShape.Value;
        var mutation = ParseOperator(property, true, GeneKind.Bool, shape, Storage.Bits, compilation, location, diagnostics);
        var crossover = ParseOperator(property, false, GeneKind.Bool, shape, Storage.Bits, compilation, location, diagnostics);
        if (CountErrors(diagnostics) > errorsBefore) return null;

        int count = isSet ? length : 1;
        return new GeneModel(
            name, Accessors(property, ct), shape,
            property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            ElementType: "bool", ElementIsScalar: true, GeneKind.Bool, Storage.Bits, ValueStorage: Storage.Bits,
            Length: count, Count: count, new(0, 1), Gray: false, mutation, crossover, MutationRateFactor: factor);
    }

    /// <summary>
    /// An enum gene: <c>[Gene] partial TEnum Name { get; set; }</c>. It stores the index of one of the enum's
    /// distinct declared values in the fewest bits that fit them; its operators only ever write whole,
    /// valid indices, so the gene always holds a declared value. <c>Span&lt;TEnum&gt;</c> genes store the enum values themselves.
    /// </summary>
    private static GeneModel? ParseEnumGene(
        IPropertySymbol property, INamedTypeSymbol enumType, GeneShape shape, bool isBinary, bool hasDomain, int length, double factor,
        LocationInfo? location, Compilation compilation, List<DiagnosticInfo> diagnostics, int errorsBefore, CancellationToken ct,
        VariableLength? variable = null)
    {
        string name = property.Name;
        if (isBinary)
            Report(diagnostics, Diagnostics.InvalidEnumGene, location, name, "use [Gene]; enum genes are always stored in the fewest bits that fit their values");
        bool isSpan = shape == GeneShape.Span; // stored as whole enum values instead of packed indices
        if (!isSpan && shape != GeneShape.Value)
            Report(diagnostics, Diagnostics.InvalidEnumGene, location, name, "must be declared as 'partial TEnum Name { get; set; }' or 'partial Span<TEnum> Name { get; }'");
        if (isSpan && length > int.MaxValue / 2)
            Report(diagnostics, Diagnostics.InvalidEnumGene, location, name, "Length is too large");
        if (hasDomain)
            Report(diagnostics, Diagnostics.InvalidEnumGene, location, name, "[Domain] does not apply; the values are the enum's declared members");

        var members = EnumMembers(enumType, out bool contiguous);
        if (members.Count == 0)
            Report(diagnostics, Diagnostics.InvalidEnumGene, location, name, $"enum '{enumType.ToDisplayString()}' declares no members");

        var kind = isSpan ? GeneKind.EnumSpan : GeneKind.Enum;
        var storage = Storage.Bits;
        if (isSpan) TryScalarStorage(enumType.EnumUnderlyingType!, out storage);
        var mutation = ParseOperator(property, true, kind, shape, storage, compilation, location, diagnostics, variable is not null);
        var crossover = VariableCrossover(ParseOperator(property, false, kind, shape, storage, compilation, location, diagnostics, variable is not null), variable);

        if (CountErrors(diagnostics) > errorsBefore) return null;

        return new GeneModel(
            name,
            Accessors(property, ct),
            shape,
            property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            ElementIsScalar: false,
            kind,
            storage,
            ValueStorage: Storage.Int32,
            Length: isSpan ? length : 1,
            Count: isSpan ? length : BitsFor((ulong)(members.Count - 1)),
            new(0, members.Count - 1),
            Gray: false,
            mutation,
            crossover,
            members,
            factor,
            Variable: variable,
            ContiguousEnum: !isSpan && contiguous);
    }

    /// <summary>Fully qualified distinct values in declaration order; aliases (members sharing a value) are one value.</summary>
    private static List<string> EnumMembers(INamedTypeSymbol enumType, out bool contiguousFromZero)
    {
        var members = new List<string>();
        var seen = new HashSet<object>();
        contiguousFromZero = true;
        int expected = 0;
        foreach (var field in enumType.GetMembers().OfType<IFieldSymbol>())
        {
            if (!field.HasConstantValue || field.ConstantValue is null || !seen.Add(field.ConstantValue)) continue;
            if (contiguousFromZero && !EqualsIndex(field.ConstantValue, expected))
                contiguousFromZero = false;
            expected++;
            string member = SyntaxFacts.GetKeywordKind(field.Name) != SyntaxKind.None ? "@" + field.Name : field.Name;
            members.Add(enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + member);
        }
        return members;
    }

    private static bool EqualsIndex(object value, int index) => value switch
    {
        int v => v == index,
        byte v => v == index,
        short v => v == index,
        sbyte v => v == index,
        ushort v => v == index,
        uint v => v == (uint)index,
        long v => v == index,
        ulong v => v == (ulong)index,
        _ => false,
    };

    /// <summary>
    /// A permutation gene: <c>[Permutation, Gene(Length = n)] partial Span&lt;int&gt; Name { get; }</c>. It is stored as ints
    /// (n scalars), has no domain (the values are 0..n-1) and counts as n decision variables but one mutable unit.
    /// </summary>
    private static GeneModel? ParsePermutationGene(
        IPropertySymbol property, AttributeData? geneAttr, bool isBinary, bool hasDomain,
        Compilation compilation, LocationInfo? location, List<DiagnosticInfo> diagnostics, int errorsBefore, CancellationToken ct)
    {
        string name = property.Name;
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidPermutationGene, location, name, reason);

        if (isBinary) Invalid("cannot be combined with [Binary]");
        if (geneAttr is null)
        {
            Invalid("[Permutation] needs [Gene(Length = n)] as well");
            return null;
        }

        int length = 0;
        double factor = 1;
        foreach (var named in geneAttr.NamedArguments)
        {
            switch (named.Key)
            {
                case "Length": if (TryGet(named.Value, out int l)) length = Nominal(l); break;
                case "MutationRateFactor": if (TryGetDouble(named.Value) is { } f) factor = f; break;
            }
        }

        if (hasDomain) Invalid("[Domain] does not apply; the values are always 0..Length-1");
        if (property.ReturnsByRef || property.ReturnsByRefReadonly || SpanElement(property.Type)?.SpecialType != SpecialType.System_Int32)
            Invalid("must be declared as 'partial Span<int> Name { get; }' (or ReadOnlySpan<int>)");
        else if (property.SetMethod is not null)
            Invalid("must be get-only: 'partial Span<int> Name { get; }'");
        if (length < 1) Invalid("requires Length >= 1");
        else if (length > int.MaxValue / 2) Invalid("Length is too large");

        if (!IsFinite(factor) || factor < 0)
            Report(diagnostics, Diagnostics.InvalidMutationRateFactor, location, name, Format(factor));

        var mutation = ParseOperator(property, true, GeneKind.Permutation, GeneShape.Span, Storage.Int32, compilation, location, diagnostics);
        var crossover = ParseOperator(property, false, GeneKind.Permutation, GeneShape.Span, Storage.Int32, compilation, location, diagnostics);

        if (CountErrors(diagnostics) > errorsBefore) return null;

        return new GeneModel(
            name,
            Accessors(property, ct),
            GeneShape.Span,
            property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            "int",
            ElementIsScalar: true,
            GeneKind.Permutation,
            Storage.Int32,
            ValueStorage: Storage.Int32,
            Length: length,
            Count: length,
            new(0, length - 1),
            Gray: false,
            mutation,
            crossover,
            MutationRateFactor: factor);
    }

    /// <summary>The smallest integer type that holds the domain; unsigned when there are no negative values.</summary>
    private static Storage SmallestStorage(decimal min, decimal max)
    {
        Storage[] candidates = min >= 0
            ? [Storage.Byte, Storage.UInt16, Storage.UInt32, Storage.UInt64]
            : [Storage.SByte, Storage.Int16, Storage.Int32, Storage.Int64];
        return candidates.First(c => c.Limits() is var (lowest, highest) && min >= lowest && max <= highest);
    }

    /// <summary>
    /// Reads and validates a [Domain], or supplies the default one ([-1, 1] for reals, none for integers).
    /// Null when it was reported, or when the compiler reports its arguments.
    /// </summary>
    private static GeneDomain? ParseDomain(AttributeData? attribute, Storage storage, string name, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        bool isInteger = storage.IsInteger();
        if (attribute is null)
        {
            if (!isInteger) return new(-1, 1);
            Report(diagnostics, Diagnostics.IntegerGeneRequiresDomain, location, name);
            return null;
        }
        // An argument that failed to bind is already a compiler error; don't add a second one.
        var arguments = attribute.ConstructorArguments;
        if (arguments.Length != 2 || TryGetDouble(arguments[0]) is not { } min || TryGetDouble(arguments[1]) is not { } max) return null;
        decimal? exactMin = TryGetInteger(arguments[0]), exactMax = TryGetInteger(arguments[1]);
        string minText = exactMin is { } wholeMin ? Text.Integer(wholeMin) : Format(min);
        string maxText = exactMax is { } wholeMax ? Text.Integer(wholeMax) : Format(max);

        bool ordered = exactMin is { } lo && exactMax is { } hi ? lo <= hi : min <= max;
        if (!IsFinite(min) || !IsFinite(max) || !ordered)
        {
            Report(diagnostics, Diagnostics.InvalidDomain, location, name, minText, maxText);
            return null;
        }
        if (DomainProblem(storage, min, max, exactMin, exactMax) is { } problem)
        {
            Report(diagnostics, Diagnostics.DomainNotRepresentable, location, name, minText, maxText, storage.Keyword(), problem);
            return null;
        }
        return isInteger ? new(min, max, exactMin!.Value, exactMax!.Value) : new(min, max);
    }

    /// <summary>Why a finite, ordered domain cannot be used for the given scalar type, or null when it can.</summary>
    private static string? DomainProblem(Storage storage, double min, double max, decimal? exactMin, decimal? exactMax)
    {
        switch (storage)
        {
            case var _ when storage.IsInteger():
                if (Math.Floor(min) != min || Math.Floor(max) != max)
                    return "bounds of integer genes must be whole numbers";
                // A whole bound without an exact value is beyond every integer type; comparing null is false.
                var (lowest, highest) = storage.Limits();
                return exactMin >= lowest && exactMax <= highest
                    ? null
                    : $"bounds must be within [{Text.Integer(lowest)}, {Text.Integer(highest)}]";
            case Storage.Single:
                if (Math.Abs(min) > float.MaxValue || Math.Abs(max) > float.MaxValue)
                    return $"bounds must be within ±{Format(float.MaxValue)}";
                if ((double)(float)max - (float)min > float.MaxValue)
                    return $"Max - Min must not exceed {Format(float.MaxValue)}";
                return null;
            default:
                return IsFinite(max - min) ? null : "Max - Min must be finite";
        }
    }

    private static OpModel ParseOperator(
        IPropertySymbol property, bool mutation, GeneKind kind, GeneShape shape, Storage storage,
        Compilation compilation, LocationInfo? location, List<DiagnosticInfo> diagnostics, bool variable = false) =>
        ParseOperator(property.Name, property.GetAttributes(), mutation, kind, shape, storage, compilation, location, diagnostics, variable);

    private static OpModel ParseOperator(
        string name, IEnumerable<AttributeData> attributes, bool mutation, GeneKind kind, GeneShape shape, Storage storage,
        Compilation compilation, LocationInfo? location, List<DiagnosticInfo> diagnostics, bool variable = false)
    {
        var rules = KindOperators[kind];
        OpModel? result = null;
        var mix = new List<OpModel>(); // the sequence mutations, which can be combined
        foreach (var attr in attributes)
        {
            if (!Operators.TryGetValue(FullName(attr.AttributeClass) ?? "", out var op) || op.IsMutation != mutation) continue;

            if (result is not null && !(result.IsSequenceMutation && OpModel.IsSequence(op.Kind)))
            {
                Report(diagnostics, Diagnostics.MultipleOperators, location, name, mutation ? "mutation" : "crossover");
                continue;
            }

            // Custom operators get spans of one length for the parents and the child; permutation crossovers need permutations.
            if (variable && op.Kind is OpKind.CustomMutation or OpKind.CustomCrossover or OpKind.OrderX or OpKind.Pmx or OpKind.CycleX
                    or OpKind.PositionX or OpKind.AlternatingX or OpKind.EdgeX)
            {
                Report(diagnostics, Diagnostics.OperatorNotForVariableLength, location, attr.AttributeClass!.Name, name,
                    op.Kind is OpKind.CustomMutation or OpKind.CustomCrossover
                        ? "custom operators are not supported on variable-length genes yet"
                        : "permutation crossovers only apply to permutation genes, which have a fixed length");
                continue;
            }

            // Sequence mutations rearrange the items of a Span gene; a single-value or ref gene has nothing to rearrange.
            bool noSequence = OpModel.IsSequence(op.Kind) && shape != GeneShape.Span;
            if (!rules.Allowed.Contains(op.Kind) || noSequence)
            {
                string label = !noSequence ? kind.Label() : shape == GeneShape.Value ? $"single-value {kind.Label()}" : $"ref {kind.Label()}";
                Report(diagnostics, Diagnostics.OperatorNotApplicable, location, attr.AttributeClass!.Name, label, name);
                continue;
            }

            double parameter = op.DefaultParameter;
            if (attr.ConstructorArguments.Length > 0)
            {
                // An erroneous argument is a compiler error already; fall back to the default meanwhile.
                if (TryGetDouble(attr.ConstructorArguments[0]) is { } value) parameter = value;
            }

            string? custom = null;
            if (op.Kind is OpKind.CustomMutation or OpKind.CustomCrossover)
            {
                if (attr.AttributeClass!.TypeArguments.Length != 1) continue;
                var operatorType = attr.AttributeClass.TypeArguments[0];
                if (operatorType.TypeKind == TypeKind.Error) continue; // CS0246 already
                var scalarType = compilation.GetSpecialType(StorageSpecialType(storage));
                var iface = compilation.GetTypeByMetadataName(mutation ? "GA.IMutation`1" : "GA.ICrossover`1")?.Construct(scalarType);
                if (iface is null || !operatorType.AllInterfaces.Contains(iface, SymbolEqualityComparer.Default))
                {
                    Report(diagnostics, Diagnostics.InvalidCustomOperator, location, operatorType.ToDisplayString(), name,
                        iface?.ToDisplayString() ?? (mutation ? "GA.IMutation<T>" : "GA.ICrossover<T>"));
                    continue;
                }
                // Static abstract members can only be called through a type parameter that is a concrete type.
                if (operatorType.TypeKind is TypeKind.Interface or TypeKind.TypeParameter || operatorType.IsAbstract)
                {
                    Report(diagnostics, Diagnostics.AbstractCustomOperator, location, operatorType.ToDisplayString(), name);
                    continue;
                }
                custom = operatorType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            }

            // Parameters are emitted as literals of the storage type: they must be finite and fit it.
            bool representable = IsFinite(parameter) && (storage != Storage.Single || Math.Abs(parameter) <= float.MaxValue);
            (bool valid, string requirement) = op.Kind switch
            {
                OpKind.Gaussian => (parameter > 0, "a finite value > 0"),
                OpKind.Creep => (parameter >= 1, "a whole number >= 1"),
                OpKind.Blend or OpKind.Sbx or OpKind.Polynomial => (parameter >= 0, "a finite value >= 0"),
                _ => (true, "finite"),
            };
            if (!valid || !representable)
            {
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, name,
                    $"invalid parameter {Format(parameter)} for operator '{attr.AttributeClass!.Name}'; it must be {requirement}" +
                    (storage == Storage.Single ? " that fits in a float" : ""));
                continue;
            }

            bool perScalar = false;
            double weight = 1;
            foreach (var named in attr.NamedArguments)
            {
                if (named.Key == "PerScalar" && TryGet(named.Value, out bool ps)) perScalar = ps;
                if (named.Key == "Weight" && TryGetDouble(named.Value) is { } w) weight = w;
            }
            if (!IsFinite(weight) || weight <= 0)
            {
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, name,
                    $"invalid Weight {Format(weight)} for operator '{attr.AttributeClass!.Name}'; it must be a finite value > 0");
                continue;
            }
            var model = new OpModel(op.Kind, parameter, custom, PerScalar: perScalar, Weight: weight);
            if (model.IsSequenceMutation) mix.Add(model);
            result ??= model;
        }
        if (mix.Count > 1) result = result! with { Mix = mix };

        return result ?? (mutation ? rules.Mutation : rules.Crossover);
    }

    // ---- helpers ----------------------------------------------------------------------------

    private static bool IsGene(IPropertySymbol property) =>
        HasAttribute(property, GeneAttribute) || HasAttribute(property, BinaryAttribute) || HasAttribute(property, PermutationAttribute);

    private static bool IsStubCandidate(IPropertySymbol property) =>
        !property.IsStatic && property.IsPartialDefinition && property.PartialImplementationPart is null && IsGene(property);

    private static StubModel Stub(IPropertySymbol property, CancellationToken ct) => new(
        property.Name,
        Accessors(property, ct),
        property.ReturnsByRefReadonly ? "ref readonly " : property.ReturnsByRef ? "ref " : "",
        property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));

    /// <summary>
    /// Reads the declared modifiers and accessors of a partial property definition, so the generated
    /// implementation matches it (<c>readonly</c>, <c>init</c>, <c>private set</c>, ...).
    /// </summary>
    private static AccessorsModel Accessors(IPropertySymbol property, CancellationToken ct)
    {
        var decl = property.DeclaringSyntaxReferences.Select(r => r.GetSyntax(ct)).OfType<PropertyDeclarationSyntax>().FirstOrDefault();
        if (decl?.AccessorList is null)
        {
            string accessibility = SyntaxFacts.GetText(property.DeclaredAccessibility);
            return new AccessorsModel(
                (accessibility.Length > 0 ? accessibility + " " : "") + "partial",
                property.GetMethod is null ? null : "",
                property.SetMethod is null ? null : property.SetMethod.IsInitOnly ? "init" : "set",
                "");
        }

        var modifiers = decl.Modifiers.Where(m => !m.IsKind(SyntaxKind.PartialKeyword)).Select(m => m.Text).Append("partial");
        string? get = null, setKeyword = null, set = "";
        foreach (var accessor in decl.AccessorList.Accessors)
        {
            string text = string.Join(" ", accessor.Modifiers.Select(m => m.Text));
            switch (accessor.Kind())
            {
                case SyntaxKind.GetAccessorDeclaration: get = text; break;
                case SyntaxKind.SetAccessorDeclaration: setKeyword = "set"; set = text; break;
                case SyntaxKind.InitAccessorDeclaration: setKeyword = "init"; set = text; break;
            }
        }
        return new AccessorsModel(string.Join(" ", modifiers), get, setKeyword, set);
    }

    private static int BitsFor(ulong range)
    {
        int bits = 1;
        while (bits < 64 && (range >> bits) != 0) bits++;
        return bits;
    }
}
