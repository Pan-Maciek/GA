using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace GA.Generators;

/// <summary>
/// Suggests <c>ReadOnlySpan&lt;T&gt;</c> for <c>Span&lt;T&gt;</c> genes that the compilation reads but never writes through.
/// The genetic operators do not use the property, so they are not affected by its type.
/// </summary>
/// <remarks>
/// Every use is either known to only read, or counts as a write. Local variables that hold the span are followed within
/// their operation block: a write through the local is a write to the gene. Genes without any use are not reported.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ReadOnlySpanAnalyzer : DiagnosticAnalyzer
{
    private enum Use : byte { None = 0, Read = 1, Write = 2 }

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.GeneCanBeReadOnlySpan];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName(Parser.GenomeAttribute) is not { } genome) return;

            // Bitmask per gene property across the compilation: 1 = read, 2 = written.
            var geneMask = new ConcurrentDictionary<IPropertySymbol, int>(SymbolEqualityComparer.Default);

            start.RegisterOperationBlockAction(block =>
            {
                List<(IPropertySymbol Gene, ISymbol Local)>? flowedToLocals = null;
                foreach (var root in block.OperationBlocks)
                    ScanGeneUses(root, genome, geneMask, ref flowedToLocals);

                if (flowedToLocals is null) return;

                // At least one gene span was stored into a local in this method: trace Span<T> locals within this block only.
                var localUses = new Dictionary<ISymbol, Use>(SymbolEqualityComparer.Default);
                List<(ISymbol Source, ISymbol Target)>? edges = null;
                foreach (var root in block.OperationBlocks)
                    ScanLocalUses(root, localUses, ref edges);

                foreach (var (gene, firstLocal) in flowedToLocals)
                {
                    if (geneMask.TryGetValue(gene, out int current) && (current & (int)Use.Write) != 0) continue;
                    var use = TraceLocals(firstLocal, localUses, edges);
                    if (use != Use.None) Record(geneMask, gene, use);
                }
            });

            start.RegisterCompilationEndAction(end =>
            {
                foreach (var kvp in geneMask)
                {
                    if (kvp.Value != (int)Use.Read) continue;
                    var property = kvp.Key;
                    if (property.Locations.FirstOrDefault(l => l.IsInSource) is { } location)
                        end.ReportDiagnostic(Diagnostic.Create(Diagnostics.GeneCanBeReadOnlySpan, location, property.Name,
                            property.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                }
            });
        });
    }

    private static void Record(ConcurrentDictionary<IPropertySymbol, int> geneMask, IPropertySymbol gene, Use use)
    {
        int bit = (int)use;
        if (bit == 0) return;
        geneMask.AddOrUpdate(gene, bit, (_, prev) => prev | bit);
    }

    private static void ScanGeneUses(
        IOperation op,
        INamedTypeSymbol genome,
        ConcurrentDictionary<IPropertySymbol, int> geneMask,
        ref List<(IPropertySymbol Gene, ISymbol Local)>? flowedToLocals)
    {
        if (op is IPropertyReferenceOperation p && IsGene(p.Property, genome))
        {
            var gene = Definition(p.Property);
            if (!geneMask.TryGetValue(gene, out int state) || (state & (int)Use.Write) == 0)
            {
                var use = SpanUse(p, out var local);
                if (use != Use.None) Record(geneMask, gene, use);
                if (local is not null) (flowedToLocals ??= new()).Add((gene, local));
            }
        }
        foreach (var child in op.ChildOperations)
            ScanGeneUses(child, genome, geneMask, ref flowedToLocals);
    }

    private static void ScanLocalUses(
        IOperation op,
        Dictionary<ISymbol, Use> localUses,
        ref List<(ISymbol Source, ISymbol Target)>? edges)
    {
        if (op is ILocalReferenceOperation l && IsSpan(l.Local.Type))
        {
            var use = SpanUse(l, out var nextLocal);
            if (!localUses.TryGetValue(l.Local, out var prev) || use > prev)
                localUses[l.Local] = use;
            if (nextLocal is not null)
                (edges ??= new()).Add((l.Local, nextLocal));
        }
        foreach (var child in op.ChildOperations)
            ScanLocalUses(child, localUses, ref edges);
    }

    private static Use TraceLocals(
        ISymbol startLocal,
        Dictionary<ISymbol, Use> localUses,
        List<(ISymbol Source, ISymbol Target)>? edges)
    {
        var total = Use.None;
        if (edges is null)
            return localUses.TryGetValue(startLocal, out var direct) ? direct : Use.None;

        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ISymbol>();
        pending.Push(startLocal);
        while (pending.Count > 0)
        {
            var symbol = pending.Pop();
            if (!seen.Add(symbol)) continue;
            if (localUses.TryGetValue(symbol, out var direct) && direct > total)
            {
                total = direct;
                if (total == Use.Write) return Use.Write;
            }
            for (int i = 0; i < edges.Count; i++)
                if (SymbolEqualityComparer.Default.Equals(edges[i].Source, symbol))
                    pending.Push(edges[i].Target);
        }
        return total;
    }

    private static IPropertySymbol Definition(IPropertySymbol property) => property.PartialDefinitionPart ?? property;

    private static bool IsGene(IPropertySymbol property, INamedTypeSymbol genome) =>
        IsSpan(property.Type) && property.DeclaringSyntaxReferences.Length > 0 &&
        HasAttributeType(property.ContainingType, genome) &&
        HasGeneAttribute(Definition(property));

    private static bool HasAttributeType(INamedTypeSymbol type, INamedTypeSymbol attributeType)
    {
        foreach (var a in type.GetAttributes())
            if (SymbolEqualityComparer.Default.Equals(a.AttributeClass, attributeType)) return true;
        return false;
    }

    private static bool HasGeneAttribute(IPropertySymbol property)
    {
        foreach (var a in property.GetAttributes())
            if (a.AttributeClass is { Name: "GeneAttribute", ContainingNamespace: { Name: "GA", ContainingNamespace.IsGlobalNamespace: true } }) return true;
        return false;
    }

    private static bool IsSpan(ITypeSymbol? type) => Is(type, "Span");

    private static bool Is(ITypeSymbol? type, string name) =>
        type is INamedTypeSymbol { IsGenericType: true, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } named && named.Name == name;

    /// <summary>What the code around a span value does with it; <paramref name="local"/> is the variable it is stored in, if any.</summary>
    private static Use SpanUse(IOperation span, out ISymbol? local)
    {
        local = null;
        if (span.Syntax.Parent is RefExpressionSyntax) return Use.Write;
        switch (span.Parent)
        {
            case IConversionOperation conversion:
                return Is(conversion.Type, "ReadOnlySpan") ? Use.Read : IsSpan(conversion.Type) ? SpanUse(conversion, out local) : Use.Write;
            case IParenthesizedOperation parenthesized:
                return SpanUse(parenthesized, out local);
            case IPropertyReferenceOperation member when member.Instance == span:
                return member.Property.IsIndexer ? ItemUse(member) : Use.Read; // Length, IsEmpty
            case IImplicitIndexerReferenceOperation indexer when indexer.Instance == span: // [^1] and [a..b]
                return IsSpan(indexer.Type) ? SpanUse(indexer, out local) : ItemUse(indexer);
            case IInvocationOperation call when call.Instance == span:
                return call.TargetMethod.Name switch
                {
                    "Slice" => SpanUse(call, out local),
                    "ToArray" or "CopyTo" or "TryCopyTo" or "ToString" => Use.Read,
                    _ => Use.Write,
                };
            case IForEachLoopOperation loop when loop.Collection == span:
                return loop.Locals.Any(l => l.RefKind == RefKind.Ref) ? Use.Write : Use.Read;
            case IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator }:
                local = declarator.Symbol;
                return Use.None;
            case ISimpleAssignmentOperation assignment when assignment.Target == span:
                return span is ILocalReferenceOperation ? Use.None : Use.Write; // the variable changes, not what it points to
            case ISimpleAssignmentOperation { Target: ILocalReferenceOperation target }:
                local = target.Local;
                return Use.None;
            case INameOfOperation:
                return Use.None;
            default:
                return Use.Write;
        }
    }

    /// <summary>What the code does with an item (or a member of an item) reached by reference.</summary>
    private static Use ItemUse(IOperation item)
    {
        if (item.Syntax.Parent is RefExpressionSyntax) return Use.Write;
        switch (item.Parent)
        {
            case IParenthesizedOperation parenthesized:
                return ItemUse(parenthesized);
            case IFieldReferenceOperation field when field.Instance == item:
                return ItemUse(field);
            case IPropertyReferenceOperation property when property.Instance == item:
                return property.Property.GetMethod is { } getter && ChangesInstance(getter) ? Use.Write : ItemUse(property);
            case IInvocationOperation call when call.Instance == item:
                return ChangesInstance(call.TargetMethod) ? Use.Write : Use.Read;
            case IAssignmentOperation assignment when assignment.Target == item:
            case IIncrementOrDecrementOperation:
            case IAddressOfOperation:
                return Use.Write;
            case ITupleOperation tuple:
                return IsDeconstructionTarget(tuple) ? Use.Write : Use.Read;
            case IArgumentOperation argument:
                return argument.Parameter?.RefKind is RefKind.None or RefKind.In or RefKind.RefReadOnlyParameter ? Use.Read : Use.Write;
            default:
                return Use.Read; // a reference can only be kept in the ways above; anywhere else the value is read
        }
    }

    private static bool IsDeconstructionTarget(IOperation tuple)
    {
        while (tuple.Parent is ITupleOperation outer) tuple = outer;
        return tuple.Parent is IDeconstructionAssignmentOperation assignment && assignment.Target == tuple;
    }

    /// <summary>Whether calling a member on an item could change the item.</summary>
    private static bool ChangesInstance(IMethodSymbol method) =>
        method.ContainingType is { IsValueType: true, IsReadOnly: false, SpecialType: SpecialType.None, TypeKind: not TypeKind.Enum } && !method.IsReadOnly;
}
