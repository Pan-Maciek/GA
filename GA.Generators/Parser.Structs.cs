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
    // ---- structs with operators per field ----------------------------------------------------

    /// <summary>
    /// Whether a struct item is bred field by field: its fields have different types, or one of them has its own [Domain] or
    /// operator. Other structs are runs of one scalar type. A struct of another project only counts when it has attributes
    /// (reported as an error); its fields may be hidden from the generator, so without them it is just an unsupported type.
    /// </summary>
    private static bool HasOwnFields(ITypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Struct || type.IsRefLikeType || type.SpecialType != SpecialType.None || type is not INamedTypeSymbol) return false;
        if (HasFieldAttributes(type, 0)) return true;
        return type.DeclaringSyntaxReferences.Length > 0 && TryFlatten(type, 0, out _, out _) is { Ok: false, Error: null } &&
               InstanceFields(type).Any();
    }

    private static bool HasFieldAttributes(ITypeSymbol type, int depth) =>
        depth <= 8 && type.TypeKind == TypeKind.Struct && type.SpecialType == SpecialType.None &&
        InstanceFields(type).Any(f => FieldAttributes(f).Any(IsFieldAttribute) || HasFieldAttributes(f.Type, depth + 1));

    private static bool IsFieldAttribute(AttributeData attribute) =>
        FullName(attribute.AttributeClass) is { } name && (name == DomainAttribute || Operators.ContainsKey(name));

    private static IEnumerable<IFieldSymbol> InstanceFields(ITypeSymbol type) =>
        type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst);

    /// <summary>Attributes of a field, of the auto-property it backs, and of the record parameter that declares that property.</summary>
    private static List<AttributeData> FieldAttributes(IFieldSymbol field)
    {
        var attributes = field.GetAttributes().ToList();
        if (field.AssociatedSymbol is IPropertySymbol property)
        {
            attributes.AddRange(property.GetAttributes());
            if (field.ContainingType.IsRecord)
                foreach (var constructor in field.ContainingType.InstanceConstructors)
                    foreach (var parameter in constructor.Parameters)
                        if (parameter.Name == property.Name && parameter.DeclaringSyntaxReferences.Any(r => r.GetSyntax().Parent?.Parent is RecordDeclarationSyntax))
                            attributes.AddRange(parameter.GetAttributes());
        }
        return attributes;
    }

    /// <summary>
    /// The fully qualified [Random] method of a gene's item struct (<c>static T Name(ref Rng rng)</c>), or null when it has none
    /// or an invalid one (GA055).
    /// </summary>
    private static string? RandomMethodOf(ITypeSymbol type, INamedTypeSymbol genome, Compilation compilation, List<DiagnosticInfo> diagnostics)
    {
        if (type.TypeKind != TypeKind.Struct || type.SpecialType != SpecialType.None) return null;
        string? result = null;
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(m => HasAttribute(m, RandomAttribute)))
        {
            void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidRandom, LocationInfo.Of(method), method.Name, reason);
            if (result is not null)
                Invalid($"is the second one of struct '{type.Name}'; only one is allowed");
            else if (!method.IsStatic || method.IsGenericMethod || method.RefKind != RefKind.None ||
                     !SymbolEqualityComparer.Default.Equals(method.ReturnType, type) || method.Parameters.Length != 1 || !IsRng(method.Parameters[0]))
                Invalid($"of a struct must be 'static {type.Name} Name(ref Rng rng)'");
            else if (!compilation.IsSymbolAccessibleWithin(method, genome))
                Invalid($"is not accessible from genome '{genome.Name}'");
            else
                result = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + Text.Escaped(method.Name);
        }
        return result;
    }

    private static NestedModel? ParseStructGene(
        IPropertySymbol property, INamedTypeSymbol type, GeneShape shape, int length, double factor, bool hasDomain,
        Compilation compilation, LocationInfo? location, List<DiagnosticInfo> diagnostics, int errorsBefore, CancellationToken ct,
        VariableLength? variable = null)
    {
        string name = property.Name;
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidStructGene, location, name, reason);

        if (!SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            Invalid($"'{type.ToDisplayString()}' has [Domain] or operator attributes on its fields, so it must be declared in the same project");
            return null;
        }
        if (hasDomain)
            Invalid($"put [Domain] on the fields of '{type.ToDisplayString()}'; they have their own domains");
        string? randomMethod = RandomMethodOf(type, property.ContainingType, compilation, diagnostics);
        bool resetsItems = randomMethod is not null && HasAttribute(property, RandomResetAttribute);
        foreach (var attribute in property.GetAttributes())
            if (Operators.ContainsKey(FullName(attribute.AttributeClass) ?? "") && !(resetsItems && IsFullName(attribute.AttributeClass, RandomResetAttribute)))
                Report(diagnostics, Diagnostics.OperatorNotApplicable, location, attribute.AttributeClass!.Name, "per-field struct", name);

        var fields = new List<GeneModel>();
        var offsets = new List<int>();
        var (size, _) = ParseFields(type, name + ".", "", 0, fields, offsets);
        if (CountErrors(diagnostics) > errorsBefore) return null;
        if ((long)size * length > int.MaxValue / 2)
        {
            Invalid("Length is too large");
            return null;
        }
        bool isSpan = shape == GeneShape.Span;
        bool canSkipSpan = isSpan && !resetsItems && Emitter.CanMutateStructSpan(fields);
        bool childUsesSkip = !resetsItems && (
            (canSkipSpan && (long)length * fields.Sum(f => f.Count) >= Emitter.BernoulliThreshold) ||
            fields.Any(Emitter.UsesGeometricSkip));
        return new NestedModel(
            name, Accessors(property, ct),
            property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            "__Item_" + name, IsSpan: isSpan, length, factor, size,
            OptionsHeuristic.Compute(fields),
            new StructItemModel(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), shape, fields, offsets, randomMethod, resetsItems),
            variable,
            ChildUsesSkip: childUsesSkip);

        // Adds the fields of a struct at their offsets (relative to the struct, then moved by the caller) and returns its size
        // and alignment: sequential layout, every field aligned to its own size.
        (int Size, int Alignment) ParseFields(ITypeSymbol structType, string display, string prefix, int depth, List<GeneModel> genes, List<int> at)
        {
            ct.ThrowIfCancellationRequested();
            if ((LayoutProblem(structType) ?? SequentialProblem(structType)) is { } problem)
            {
                Report(diagnostics, Diagnostics.UnsupportedStructLayout, location, name, structType.ToDisplayString(), problem);
                return (1, 1);
            }
            int offset = 0, alignment = 1;
            int repeat = InlineArrayLength(structType) ?? 1; // the only field of an [InlineArray] is stored this many times
            foreach (var field in InstanceFields(structType))
            {
                string fieldName = field.AssociatedSymbol?.Name ?? field.Name;
                string fullName = display + fieldName;
                var attributes = FieldAttributes(field);
                var domainAttribute = attributes.FirstOrDefault(a => IsFullName(a.AttributeClass, DomainAttribute));
                var inner = new List<GeneModel>();
                var innerAt = new List<int>();
                int fieldSize, fieldAlignment;

                GeneModel Field(GeneKind kind, Storage storage, string elementType, bool isScalar, int count, GeneDomain domain, List<string>? members) => new(
                    prefix + fieldName, new AccessorsModel("", null, null, ""), GeneShape.Value, elementType, elementType, isScalar, kind, storage,
                    ValueStorage: storage, Length: repeat, Count: count, domain, Gray: false,
                    ParseOperator(fullName, attributes, true, kind, GeneShape.Value, storage, compilation, location, diagnostics),
                    ParseOperator(fullName, attributes, false, kind, GeneShape.Value, storage, compilation, location, diagnostics),
                    members ?? (EquatableArray<string>)default);

                bool isBool = field.Type.SpecialType == SpecialType.System_Boolean;
                if (isBool || field.Type.TypeKind == TypeKind.Enum)
                {
                    var storage = Storage.Byte;
                    if (!isBool) TryScalarStorage(((INamedTypeSymbol)field.Type).EnumUnderlyingType!, out storage);
                    if ((long)repeat * storage.Size() > MaxInlineArrayBytes)
                    {
                        Report(diagnostics, Diagnostics.UnsupportedStructLayout, location, name, structType.ToDisplayString(), TooLarge);
                        return (1, 1);
                    }
                    var members = isBool ? new List<string> { "false", "true" } : EnumMembers((INamedTypeSymbol)field.Type, out _);
                    if (members.Count == 0) Invalid($"enum '{field.Type.ToDisplayString()}' of field '{fullName}' declares no members");
                    if (domainAttribute is not null) Invalid($"[Domain] does not apply to the {(isBool ? "bool" : "enum")} field '{fullName}'");
                    inner.Add(Field(GeneKind.EnumSpan, storage, field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), false, repeat, new(0, members.Count - 1), members));
                    innerAt.Add(0);
                    fieldAlignment = storage.Size();
                    fieldSize = repeat * fieldAlignment;
                }
                else if (!HasFieldAttributes(field.Type, 0) && TryFlatten(field.Type, 0, out var scalar, out int count).Ok)
                {
                    if ((long)repeat * count * scalar.Size() > MaxInlineArrayBytes && repeat > 1)
                    {
                        Report(diagnostics, Diagnostics.UnsupportedStructLayout, location, name, structType.ToDisplayString(), TooLarge);
                        return (1, 1);
                    }
                    var domain = ParseDomain(domainAttribute, scalar, fullName, location, diagnostics).GetValueOrDefault();
                    inner.Add(Field(scalar.IsInteger() ? GeneKind.Integer : GeneKind.Real, scalar,
                        field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), TryScalarStorage(field.Type, out _), repeat * count, domain, null));
                    innerAt.Add(0);
                    fieldAlignment = scalar.Size();
                    fieldSize = repeat * count * fieldAlignment;
                }
                else if (depth < 8 && HasOwnFields(field.Type) && SymbolEqualityComparer.Default.Equals(field.Type.ContainingAssembly, compilation.Assembly) && !field.IsFixedSizeBuffer)
                {
                    if (attributes.Any(IsFieldAttribute)) Invalid($"field '{fullName}' takes no [Domain] or operator; its own fields have them");
                    (fieldSize, fieldAlignment) = ParseFields(field.Type, fullName + ".", prefix + fieldName + ".", depth + 1, inner, innerAt);
                    if (repeat > 1 && !RepeatFields(fieldName, inner, innerAt, fieldSize, prefix)) return (1, 1);
                    fieldSize *= repeat;
                }
                else
                {
                    Report(diagnostics, Diagnostics.UnsupportedGeneType, location, fullName, field.Type.ToDisplayString());
                    continue;
                }

                offset = (offset + fieldAlignment - 1) / fieldAlignment * fieldAlignment;
                genes.AddRange(inner);
                at.AddRange(innerAt.Select(o => o + offset));
                offset += fieldSize;
                alignment = Math.Max(alignment, fieldAlignment);
            }
            return ((offset + alignment - 1) / alignment * alignment, alignment);

            // The items of an [InlineArray] whose item struct has its own fields: each field of each item becomes a field.
            bool RepeatFields(string fieldName, List<GeneModel> inner, List<int> innerAt, int itemSize, string prefix)
            {
                int perItem = inner.Count;
                if ((long)perItem * repeat > MaxInlineArrayFields || (long)itemSize * repeat > MaxInlineArrayBytes)
                {
                    Invalid($"[InlineArray] '{structType.ToDisplayString()}' has too many items whose fields are bred on their own; use a Span gene for them");
                    return false;
                }
                int skip = (prefix + fieldName).Length;
                for (int i = 1; i < repeat; i++)
                    for (int k = 0; k < perItem; k++)
                    {
                        inner.Add(inner[k] with { Name = prefix + fieldName + i.ToString(CultureInfo.InvariantCulture) + inner[k].Name.Substring(skip) });
                        innerAt.Add(innerAt[k] + i * itemSize);
                    }
                return true;
            }
        }
    }

    /// <summary>Why the offsets of a struct's fields are not the plain sequential ones, or null.</summary>
    private static string? SequentialProblem(ITypeSymbol type)
    {
        foreach (var field in InstanceFields(type))
            if (HasAttribute(field, FieldOffsetAttribute)) return $"field '{field.Name}' has [FieldOffset]";
        if (GetAttribute(type, StructLayoutAttribute) is not { } layout) return null;
        if (layout.ConstructorArguments.Length == 1 && TryGetInt(layout.ConstructorArguments[0]) != 0 /* Sequential */)
            return "it does not have [StructLayout(LayoutKind.Sequential)]";
        return layout.NamedArguments.Any(a => a.Key == "Pack" && TryGetInt(a.Value) is not (null or 0)) ? "its [StructLayout] sets Pack" : null;
    }

    private static bool TryScalarStorage(ITypeSymbol type, out Storage storage)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_Single: storage = Storage.Single; return true;
            case SpecialType.System_Double: storage = Storage.Double; return true;
            case SpecialType.System_SByte: storage = Storage.SByte; return true;
            case SpecialType.System_Byte: storage = Storage.Byte; return true;
            case SpecialType.System_Int16: storage = Storage.Int16; return true;
            case SpecialType.System_UInt16: storage = Storage.UInt16; return true;
            case SpecialType.System_Int32: storage = Storage.Int32; return true;
            case SpecialType.System_UInt32: storage = Storage.UInt32; return true;
            case SpecialType.System_Int64: storage = Storage.Int64; return true;
            case SpecialType.System_UInt64: storage = Storage.UInt64; return true;
            default: storage = default; return false;
        }
    }

    private readonly record struct FlattenResult(bool Ok, ITypeSymbol? Struct = null, string? Error = null);

    /// <summary>
    /// A struct is a valid gene item when all of its fields (recursively) share one scalar type and it has
    /// the default layout, so that <c>sizeof(T) == count * sizeof(scalar)</c> and the generated code can
    /// reinterpret a run of scalars as items with <c>MemoryMarshal.Cast</c>.
    /// </summary>
    private static FlattenResult TryFlatten(ITypeSymbol type, int depth, out Storage storage, out int count)
    {
        count = 1;
        if (TryScalarStorage(type, out storage)) return new(true);
        count = 0;
        if (depth > 8 || type.TypeKind != TypeKind.Struct || type.IsRefLikeType || type.SpecialType != SpecialType.None)
            return new(false);

        if (LayoutProblem(type) is { } problem) return new(false, type, problem);

        Storage? common = null;
        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst) continue;
            if (field.IsFixedSizeBuffer) return new(false);
            if (HasAttribute(field, FieldOffsetAttribute))
                return new(false, type, $"field '{field.Name}' has [FieldOffset]");
            var inner = TryFlatten(field.Type, depth + 1, out var fieldStorage, out int fieldCount);
            if (!inner.Ok) return inner;
            if (common is not null && common != fieldStorage) return new(false);
            common = fieldStorage;
            count += fieldCount;
        }
        if (common is null) return new(false);
        storage = common.Value;
        if (InlineArrayLength(type) is { } items)
        {
            if ((long)count * items * storage.Size() > MaxInlineArrayBytes) return new(false, type, TooLarge);
            count *= items;
        }
        return new(true);
    }

    /// <summary>The runtime rejects larger types.</summary>
    private const int MaxInlineArrayBytes = 1 << 20;

    private const string TooLarge = "it is an [InlineArray] of more than 1 MiB";

    /// <summary>Every field of every item gets its own operator calls in the generated code.</summary>
    private const int MaxInlineArrayFields = 1024;

    /// <summary>N when the struct is an <c>[InlineArray(N)]</c>, else null.</summary>
    private static int? InlineArrayLength(ITypeSymbol type) =>
        GetAttribute(type, InlineArrayAttribute) is { ConstructorArguments.Length: 1 } attribute ? TryGetInt(attribute.ConstructorArguments[0]) : null;

    /// <summary>
    /// Layout attributes that break the "contiguous run of scalars" assumption. Pack is allowed: with
    /// fields of a single scalar type there is never padding to remove. Layout of types from referenced
    /// assemblies is not visible to the generator; the generated <c>RecordSize</c> verifies it at run time.
    /// </summary>
    private static string? LayoutProblem(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { IsGenericType: true })
            return "it is a generic struct (the runtime forces LayoutKind.Auto and may reorder its fields)";
        foreach (var attribute in type.GetAttributes())
        {
            switch (FullName(attribute.AttributeClass))
            {
                case InlineArrayAttribute:
                    if (InlineArrayLength(type) is null or < 1) return "its [InlineArray] has no valid length"; // also a compiler error
                    break;
                case StructLayoutAttribute:
                    if (attribute.ConstructorArguments.Length == 1 && TryGetInt(attribute.ConstructorArguments[0]) == 2 /* Explicit */)
                        return "it has [StructLayout(LayoutKind.Explicit)]";
                    foreach (var named in attribute.NamedArguments)
                        if (named.Key == "Size" && TryGetInt(named.Value) is int size && size != 0)
                            return "its [StructLayout] sets Size";
                    break;
            }
        }
        return null;
    }
}
