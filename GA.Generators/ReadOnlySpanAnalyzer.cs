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
/// Every use is either known to only read, or counts as a write. Local variables that hold the span are followed: a write
/// through the local is a write to the gene. Genes without any use are not reported.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ReadOnlySpanAnalyzer : DiagnosticAnalyzer
{
    private enum Use { None, Read, Write }

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.GeneCanBeReadOnlySpan];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName(Parser.GenomeAttribute) is not { } genome) return;

            // Genes and locals holding spans, with what is done through them directly.
            var uses = new ConcurrentDictionary<ISymbol, ConcurrentBag<Use>>(SymbolEqualityComparer.Default);
            var holders = new ConcurrentBag<(ISymbol Source, ISymbol Local)>();

            start.RegisterOperationAction(c =>
            {
                ISymbol? symbol = c.Operation switch
                {
                    IPropertyReferenceOperation p when IsGene(p.Property, genome) => Definition(p.Property),
                    ILocalReferenceOperation l when IsSpan(l.Local.Type) => l.Local,
                    _ => null,
                };
                if (symbol is null) return;
                var use = SpanUse(c.Operation, out var local);
                uses.GetOrAdd(symbol, static _ => new()).Add(use);
                if (local is not null) holders.Add((symbol, local));
            }, OperationKind.PropertyReference, OperationKind.LocalReference);

            start.RegisterCompilationEndAction(end =>
            {
                var locals = holders.ToLookup<(ISymbol Source, ISymbol Local), ISymbol?, ISymbol>(h => h.Source, h => h.Local, SymbolEqualityComparer.Default);
                foreach (var property in uses.Keys.OfType<IPropertySymbol>())
                {
                    if (Total(property, uses, locals) != Use.Read) continue;
                    if (property.Locations.FirstOrDefault(l => l.IsInSource) is { } location)
                        end.ReportDiagnostic(Diagnostic.Create(Diagnostics.GeneCanBeReadOnlySpan, location, property.Name,
                            property.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                }
            });
        });
    }

    /// <summary>The strongest use of a gene, including the uses of every local it flows into.</summary>
    private static Use Total(ISymbol gene, ConcurrentDictionary<ISymbol, ConcurrentBag<Use>> uses, ILookup<ISymbol?, ISymbol> locals)
    {
        var total = Use.None;
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ISymbol>();
        pending.Push(gene);
        while (pending.Count > 0)
        {
            var symbol = pending.Pop();
            if (!seen.Add(symbol)) continue;
            if (uses.TryGetValue(symbol, out var direct))
                foreach (var use in direct)
                    if (use > total) total = use;
            foreach (var local in locals[symbol]) pending.Push(local);
        }
        return total;
    }

    private static ISymbol Definition(IPropertySymbol property) => property.PartialDefinitionPart ?? property;

    private static bool IsGene(IPropertySymbol property, INamedTypeSymbol genome) =>
        IsSpan(property.Type) && property.DeclaringSyntaxReferences.Length > 0 &&
        property.ContainingType.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, genome)) &&
        Definition(property).GetAttributes().Any(a => a.AttributeClass is { Name: "GeneAttribute" or "PermutationGeneAttribute" });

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
