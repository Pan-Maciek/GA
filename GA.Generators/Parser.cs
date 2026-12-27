using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GA.Generators;

/// <remarks>
/// The parser must never throw: user code is often incomplete while it is being typed, so every
/// attribute argument is read defensively (erroneous arguments are already reported by the compiler).
/// </remarks>
internal static partial class Parser
{
    public const string GenomeAttribute = "GA.GenomeAttribute";
    public const string ProblemAttribute = "GA.ProblemAttribute";
    private const string GeneAttribute = "GA.GeneAttribute";
    private const string BinaryAttribute = "GA.BinaryAttribute";
    private const string PermutationAttribute = "GA.PermutationAttribute";
    private const string GenomeSpanType = "GA.GenomeSpan`1";
    private const string BitSetType = "GA.BitSet";
    private const string DomainAttribute = "GA.DomainAttribute";
    private const string FitnessAttribute = "GA.FitnessAttribute";
    private const string ObjectiveAttribute = "GA.ObjectiveAttribute";
    private const string DescriptorAttribute = "GA.DescriptorAttribute";
    private const string OptionsAttribute = "GA.OptionsAttribute";
    private const string ConstraintAttribute = "GA.ConstraintAttribute";
    private const string RepairAttribute = "GA.RepairAttribute";
    private const string InitializeAttribute = "GA.InitializeAttribute";
    private const string ProblemMutationAttribute = "GA.MutationAttribute";
    private const string ProblemCrossoverAttribute = "GA.CrossoverAttribute";
    private const string EvaluateAttribute = "GA.EvaluateAttribute";
    private const string RandomAttribute = "GA.RandomAttribute";
    private const string RandomResetAttribute = "GA.RandomResetMutationAttribute";
    private const string LengthMutationAttribute = "GA.LengthMutationAttribute";
    private const string WorkspaceAttribute = "GA.WorkspaceAttribute";
    private const string ShapeAttribute = "GA.ShapeAttribute";
    private const string RngType = "GA.Rng";
    private const string GaOptionsType = "GA.GaOptions";
    private const string StructLayoutAttribute = "System.Runtime.InteropServices.StructLayoutAttribute";
    private const string FieldOffsetAttribute = "System.Runtime.InteropServices.FieldOffsetAttribute";
    private const string InlineArrayAttribute = "System.Runtime.CompilerServices.InlineArrayAttribute";

    private static readonly HashSet<string> ReservedNames =
    [
        "RecordSize", "GeneCount", "Create", "CopyTo", "Randomize", "Mutate", "MutateSpan", "Crossover", "DifferentialRecombine",
        "DefaultProblem", "DefaultProblemImpl", "RecommendedOptions",
        "__data", "__bits", "__Span", "__Ref", "__AppendJoin", "__Mutate", "__Crossover", "__DifferentialUnits",
    ];

    private const double DefaultSigma = 0.1, DefaultAlpha = 0.5; // the attributes' constructor defaults

    private static readonly (string Attribute, string Label)[] ProblemOnlyAttributes =
        [(ConstraintAttribute, "Constraint"), (RepairAttribute, "Repair"), (InitializeAttribute, "Initialize"),
         (ProblemMutationAttribute, "Mutation"), (ProblemCrossoverAttribute, "Crossover")];

    private static readonly (string Attribute, string Label)[] GenomeMethodAttributes = [.. ProblemOnlyAttributes, (RandomAttribute, "Random")];

    private static readonly (string Attribute, string Label)[] NotOnGenomeAttributes =
        [.. ProblemOnlyAttributes, (EvaluateAttribute, "Evaluate"), (WorkspaceAttribute, "Workspace"), (ShapeAttribute, "Shape")];

    // DefaultParameter only applies while an argument is erroneous: Roslyn fills in omitted optional arguments.
    private static readonly Dictionary<string, (OpKind Kind, bool IsMutation, double DefaultParameter)> Operators = new()
    {
        ["GA.GaussianMutationAttribute"] = (OpKind.Gaussian, true, DefaultSigma),
        ["GA.PolynomialMutationAttribute"] = (OpKind.Polynomial, true, 20),
        ["GA.RandomResetMutationAttribute"] = (OpKind.RandomReset, true, 0),
        ["GA.CreepMutationAttribute"] = (OpKind.Creep, true, 1),
        ["GA.MutationAttribute`1"] = (OpKind.CustomMutation, true, 0),
        ["GA.InversionMutationAttribute"] = (OpKind.Inversion, true, 0),
        ["GA.SwapMutationAttribute"] = (OpKind.Swap, true, 0),
        ["GA.InsertionMutationAttribute"] = (OpKind.Insertion, true, 0),
        ["GA.ScrambleMutationAttribute"] = (OpKind.Scramble, true, 0),
        ["GA.DisplacementMutationAttribute"] = (OpKind.Displacement, true, 0),
        ["GA.OrOptMutationAttribute"] = (OpKind.OrOpt, true, 0),
        ["GA.UniformCrossoverAttribute"] = (OpKind.Uniform, false, 0),
        ["GA.SinglePointCrossoverAttribute"] = (OpKind.SinglePoint, false, 0),
        ["GA.TwoPointCrossoverAttribute"] = (OpKind.TwoPoint, false, 0),
        ["GA.ArithmeticCrossoverAttribute"] = (OpKind.Arithmetic, false, 0),
        ["GA.BlendCrossoverAttribute"] = (OpKind.Blend, false, DefaultAlpha),
        ["GA.SbxCrossoverAttribute"] = (OpKind.Sbx, false, 15),
        ["GA.CrossoverAttribute`1"] = (OpKind.CustomCrossover, false, 0),
        ["GA.OrderCrossoverAttribute"] = (OpKind.OrderX, false, 0),
        ["GA.PartiallyMappedCrossoverAttribute"] = (OpKind.Pmx, false, 0),
        ["GA.CycleCrossoverAttribute"] = (OpKind.CycleX, false, 0),
        ["GA.PositionBasedCrossoverAttribute"] = (OpKind.PositionX, false, 0),
        ["GA.AlternatingPositionCrossoverAttribute"] = (OpKind.AlternatingX, false, 0),
        ["GA.EdgeRecombinationCrossoverAttribute"] = (OpKind.EdgeX, false, 0),
    };

    /// <summary>Per gene kind: the operators it accepts, and its default mutation and crossover.</summary>
    private static readonly Dictionary<GeneKind, (HashSet<OpKind> Allowed, OpModel Mutation, OpModel Crossover)> KindOperators = new()
    {
        [GeneKind.Real] = (
            [OpKind.Gaussian, OpKind.Polynomial, OpKind.RandomReset, OpKind.CustomMutation,
             OpKind.Inversion, OpKind.Swap, OpKind.Insertion, OpKind.Scramble, OpKind.Displacement, OpKind.OrOpt,
             OpKind.Uniform, OpKind.SinglePoint, OpKind.TwoPoint, OpKind.Arithmetic, OpKind.Blend, OpKind.Sbx, OpKind.CustomCrossover],
            new(OpKind.Gaussian, DefaultSigma, null, true), new(OpKind.Blend, DefaultAlpha, null, true)),
        [GeneKind.Integer] = (
            [OpKind.RandomReset, OpKind.Creep, OpKind.CustomMutation,
             OpKind.Inversion, OpKind.Swap, OpKind.Insertion, OpKind.Scramble, OpKind.Displacement, OpKind.OrOpt,
             OpKind.Uniform, OpKind.SinglePoint, OpKind.TwoPoint, OpKind.Arithmetic, OpKind.CustomCrossover],
            new(OpKind.RandomReset, 0, null, true), new(OpKind.Uniform, 0, null, true)),
        [GeneKind.Binary] = (
            [OpKind.Uniform, OpKind.SinglePoint, OpKind.TwoPoint],
            new(OpKind.BitFlip, 0, null, true), new(OpKind.Uniform, 0, null, true)),
        [GeneKind.Bool] = (
            [OpKind.Uniform, OpKind.SinglePoint, OpKind.TwoPoint],
            new(OpKind.BitFlip, 0, null, true), new(OpKind.Uniform, 0, null, true)),
        [GeneKind.Enum] = (
            [OpKind.RandomReset, OpKind.Uniform],
            new(OpKind.RandomReset, 0, null, true), new(OpKind.Uniform, 0, null, true)),
        [GeneKind.EnumSpan] = (
            [OpKind.RandomReset, OpKind.Uniform, OpKind.SinglePoint, OpKind.TwoPoint],
            new(OpKind.RandomReset, 0, null, true), new(OpKind.Uniform, 0, null, true)),
        [GeneKind.Permutation] = (
            [OpKind.Inversion, OpKind.Swap, OpKind.Insertion, OpKind.Scramble, OpKind.Displacement, OpKind.OrOpt,
             OpKind.OrderX, OpKind.Pmx, OpKind.CycleX, OpKind.PositionX, OpKind.AlternatingX, OpKind.EdgeX],
            new(OpKind.Inversion, 0, null, true), new(OpKind.OrderX, 0, null, true)),
    };

    /// <summary>Parses a [Genome] struct; null for every annotated partial declaration but the first.</summary>
    public static GenomeModel? Parse(GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        if (context.TargetSymbol is not INamedTypeSymbol symbol || context.TargetNode is not TypeDeclarationSyntax syntax ||
            !IsPrimaryDeclaration(symbol, syntax, GenomeAttribute, ct))
            return null;

        return ParseGenome(symbol, syntax, new ParseContext(context.SemanticModel.Compilation), ct);
    }

    /// <summary>What one parse shares between a genome and the children it nests: the compilation, the children parsed so far, the depth.</summary>
    private sealed class ParseContext(Compilation compilation)
    {
        public Compilation Compilation { get; } = compilation;
        public Dictionary<INamedTypeSymbol, ChildGenome?> Children { get; } = new(SymbolEqualityComparer.Default);
        public int Depth;

        /// <summary>Set when a genome below was cut short for being nested too deeply, so its model cannot be trusted or cached.</summary>
        public bool Truncated;
    }

    /// <summary>Nesting deeper than this is reported (GA046) rather than followed, so the generator can never overflow its stack.</summary>
    private const int MaxNestingDepth = 32;

    /// <summary>Parses a genome's declaration: its genes (<see cref="ParseGenes"/>), then its genome-level methods.</summary>
    private static GenomeModel ParseGenome(INamedTypeSymbol symbol, TypeDeclarationSyntax syntax, ParseContext context, CancellationToken ct)
    {
        var diagnostics = new List<DiagnosticInfo>();
        var genomeLocation = LocationInfo.From(syntax.Identifier.GetLocation());
        string? ns = NamespaceOf(symbol);
        string hintName = HintName(symbol, "");

        if (!CheckDeclaration(symbol, syntax, genomeLocation, diagnostics, out var containing, ct))
            return new GenomeModel(ns, containing, Text.Escaped(symbol.Name), hintName, Fatal: true, ImplementsInterface: false,
                SelfEvaluating: false, HasToString: false, Array.Empty<GeneModel>(), Array.Empty<StubModel>(), null, null, diagnostics);

        var parsed = ParseGenes(symbol, genomeLocation, context, diagnostics, ct);
        // Invalid genes become throwing stubs, so their diagnostic is not buried in cascading errors.
        var stubs = parsed.Failed.Select(property => Stub(property, ct)).ToList();

        var fitnessMethods = new List<IMethodSymbol>();
        var optionsMethods = new List<IMethodSymbol>();
        string? randomMethod = null;
        bool hasToString = false;
        foreach (var member in symbol.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member.IsImplicitlyDeclared) continue;
            ReportFitnessNotOnMethod(member, diagnostics);
            if (member is not IMethodSymbol m) continue;

            if (m is { Name: "ToString", Parameters.Length: 0, IsStatic: false }) hasToString = true;
            else if (HasAttribute(m, FitnessAttribute)) fitnessMethods.Add(m);
            else if (HasAttribute(m, OptionsAttribute)) optionsMethods.Add(m);
            if (HasAttribute(m, RandomAttribute))
            {
                void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidRandom, LocationInfo.Of(m), m.Name, reason);
                if (randomMethod is not null) Invalid($"is the second one of genome '{symbol.Name}'; only one is allowed");
                else if (m.IsStatic || m.IsGenericMethod || !m.ReturnsVoid || m.Parameters.Length != 1 || !IsRng(m.Parameters[0]))
                    Invalid("of a genome must be an instance method 'void Name(ref Rng rng)'");
                else randomMethod = Text.Escaped(m.Name);
            }
            foreach (var (attribute, label) in NotOnGenomeAttributes)
                if (HasAttribute(m, attribute))
                    Report(diagnostics, Diagnostics.ConstraintOnGenome, LocationInfo.Of(m), label, m.Name, symbol.Name);
        }

        // A gene that failed to parse has its own diagnostic; "no genes" would only add noise.
        if (!parsed.AnyGene)
            Report(diagnostics, Diagnostics.EmptyGenome, genomeLocation, symbol.Name);

        // [Fitness] on the genome is optional: the shortcut for problems that need no data.
        FitnessModel? fitness = null;
        if (fitnessMethods.Count > 1)
            Report(diagnostics, Diagnostics.MultipleFitness, LocationInfo.Of(fitnessMethods[1]), symbol.Name, symbol.Name);
        else if (fitnessMethods.Count == 1)
            fitness = ParseFitness(symbol, fitnessMethods[0], onProblem: false, diagnostics);

        OptionsModel? options = null;
        if (optionsMethods.Count > 1)
            Report(diagnostics, Diagnostics.DuplicateOptions, LocationInfo.Of(optionsMethods[1]), symbol.Name, "this genome");
        else if (optionsMethods.Count == 1)
        {
            options = ParseOptions(optionsMethods[0], onProblem: false, diagnostics);
            if (options is not null && fitnessMethods.Count == 0)
                Report(diagnostics, Diagnostics.UnusedGenomeOptions, LocationInfo.Of(optionsMethods[0]), optionsMethods[0].Name, symbol.Name);
        }

        // An invalid [Fitness] becomes a throwing DefaultProblem, so the genome keeps implementing IGenome<T> and use sites
        // don't drown in cascading CS0311 errors. Only a user member clashing with a generated one (GA018) makes the
        // generated members, and so the interface, unusable.
        return new GenomeModel(ns, containing, Text.Escaped(symbol.Name), hintName, Fatal: false, ImplementsInterface: !parsed.ReservedClash,
            SelfEvaluating: fitnessMethods.Count > 0, hasToString, parsed.Genes, stubs, fitness, options, diagnostics, parsed.Nested, randomMethod,
            IsSized: parsed.IsSized);
    }

    /// <summary>
    /// The checks on the declaration itself: a ref partial struct, not generic, in partial containing types. False when the
    /// genome is unusable (Fatal): nothing is generated for it.
    /// </summary>
    private static bool CheckDeclaration(
        INamedTypeSymbol symbol, TypeDeclarationSyntax syntax, LocationInfo? location, List<DiagnosticInfo> diagnostics,
        out List<ContainingTypeModel> containing, CancellationToken ct)
    {
        bool fatal = false;
        if (symbol.TypeKind != TypeKind.Struct || !symbol.IsRefLikeType || !syntax.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            Report(diagnostics, Diagnostics.GenomeMustBeRefPartialStruct, location, symbol.Name);
            fatal = true;
        }
        if (symbol.TypeParameters.Length > 0)
        {
            Report(diagnostics, Diagnostics.GenericGenomeNotSupported, location, symbol.Name);
            fatal = true;
        }
        containing = ContainingTypes(symbol, location, diagnostics, ref fatal, ct);
        return !fatal;
    }

    /// <param name="Failed">Gene properties that did not parse; the genome implements them as throwing stubs.</param>
    /// <param name="AnyGene">Some property is declared as a gene, valid or not.</param>
    /// <param name="IsSized">Some gene is sized at run time (valid or not).</param>
    /// <param name="ReservedClash">A user member has the name of a generated one (GA018).</param>
    private sealed record ParsedGenes(
        List<GeneModel> Genes, List<NestedModel> Nested, List<IPropertySymbol> Failed, bool AnyGene, bool IsSized, bool ReservedClash);

    /// <summary>
    /// The genes and nested genomes of a genome, and whether its members leave room for the generated ones: everything a
    /// parent needs from a child, and the part of <see cref="ParseGenome"/> that child genomes go through.
    /// </summary>
    private static ParsedGenes ParseGenes(
        INamedTypeSymbol symbol, LocationInfo? location, ParseContext context, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        // A variable-length gene adds Set{Name}Length and {Name}MaxLength to the genome.
        var reserved = new HashSet<string>(ReservedNames);
        bool isSized = false;
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
        {
            if (GetAttribute(property, GeneAttribute) is not { } geneAttribute) continue;
            var arguments = GeneArguments.Of(geneAttribute);
            isSized |= arguments.HasRuntimeLength;
            if (arguments.Variable)
            {
                reserved.Add(SetLengthName(property.Name));
                reserved.Add(MaxLengthName(property.Name));
            }
        }
        // A genome with genes sized at run time gets a nested Shape class, a view field holding it, and CreateProblem.
        if (isSized)
            reserved.UnionWith(["Shape", "__shape", "CreateProblem"]);

        var genes = new List<GeneModel>();
        var nested = new List<NestedModel>();
        var nestedProperties = new List<IPropertySymbol>();
        var failed = new List<IPropertySymbol>();
        bool anyGene = false, reservedClash = false;
        foreach (var member in symbol.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member.IsImplicitlyDeclared) continue;

            if (reserved.Contains(member.Name))
            {
                Report(diagnostics, Diagnostics.ReservedMemberName, LocationInfo.Of(member), symbol.Name, member.Name);
                reservedClash = true;
            }
            if (member is not IPropertySymbol property) continue;

            anyGene |= IsGene(property);
            var gene = TryParseGene(property, symbol, context, diagnostics, ct, out var nestedGene);
            if (gene is not null) genes.Add(gene);
            else if (nestedGene is not null) { nested.Add(nestedGene); nestedProperties.Add(property); }
            else if (IsStubCandidate(property)) failed.Add(property);
        }

        // The record must stay addressable with an int, with room to spare for the population.
        if (nested.Count > 0 && Layout.RecordSize(genes, nested) > int.MaxValue / 2)
        {
            Report(diagnostics, Diagnostics.InvalidNestedGene, location, symbol.Name, "the nested genomes make the record larger than 1 GiB");
            failed.AddRange(nestedProperties);
            nested.Clear();
        }
        return new ParsedGenes(genes, nested, failed, anyGene, isSized, reservedClash);
    }

    /// <summary>
    /// When the attribute is repeated on several partial declarations of one type, only the first of them
    /// generates code (the compiler reports the duplicate attribute itself, CS0579).
    /// </summary>
    private static bool IsPrimaryDeclaration(INamedTypeSymbol symbol, TypeDeclarationSyntax node, string attributeName, CancellationToken ct)
    {
        var annotated = new List<SyntaxNode>();
        foreach (var attribute in symbol.GetAttributes())
        {
            if (!IsFullName(attribute.AttributeClass, attributeName)) continue;
            var owner = attribute.ApplicationSyntaxReference?.GetSyntax(ct).FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if (owner is not null) annotated.Add(owner);
        }
        if (annotated.Count <= 1) return true;

        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            var decl = reference.GetSyntax(ct);
            if (annotated.Any(a => SameNode(a, decl)))
                return SameNode(decl, node);
        }
        return true;
    }

    private static bool SameNode(SyntaxNode a, SyntaxNode b) => a.SyntaxTree == b.SyntaxTree && a.Span == b.Span;

    private static string HintName(INamedTypeSymbol symbol, string suffix)
    {
        string name = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            .Replace("global::", "").Replace("@", "").Replace('<', '[').Replace('>', ']'); // AddSource rejects '@' and angle brackets
        // File-local types of the same name in different files would otherwise collide.
        if (symbol.IsFileLocal)
            name += "." + StableHash(symbol.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree.FilePath ?? "").ToString("x8", CultureInfo.InvariantCulture);
        return name + suffix + ".g.cs";
    }

    private static uint StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text) hash = (hash ^ c) * 16777619;
        return hash;
    }

    private static List<ContainingTypeModel> ContainingTypes(
        INamedTypeSymbol symbol, LocationInfo? location, List<DiagnosticInfo> diagnostics, ref bool fatal, CancellationToken ct)
    {
        var containing = new List<ContainingTypeModel>();
        for (var t = symbol.ContainingType; t is not null; t = t.ContainingType)
        {
            var decl = t.DeclaringSyntaxReferences.Select(r => r.GetSyntax(ct)).OfType<TypeDeclarationSyntax>().FirstOrDefault();
            if (decl is null || !decl.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                Report(diagnostics, Diagnostics.ContainingTypeMustBePartial, location, t.Name, symbol.Name);
                fatal = true;
                continue;
            }
            containing.Insert(0, new ContainingTypeModel(TypeKeyword(t, decl), Text.Escaped(t.Name) + decl.TypeParameterList));
        }
        return containing;
    }


    // ---- nested genomes -------------------------------------------------------------------

    private enum NestedKind { None, Single, GenomeSpan, Span }

    /// <summary>Whether the property's type nests genomes, and the genome type it names (null when it names none).</summary>
    private static NestedKind NestedShape(IPropertySymbol property, out ITypeSymbol? element)
    {
        element = null;
        var type = property.Type;
        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } generic)
        {
            string? definition = FullName(generic.OriginalDefinition);
            if (definition == GenomeSpanType)
            {
                element = generic.TypeArguments[0];
                return NestedKind.GenomeSpan;
            }
            if (SpanElement(type) is { } item && HasAttribute(item, GenomeAttribute))
            {
                element = generic.TypeArguments[0];
                return NestedKind.Span;
            }
        }
        if (type.TypeKind != TypeKind.Error && HasAttribute(type, GenomeAttribute))
        {
            element = type;
            return NestedKind.Single;
        }
        return NestedKind.None;
    }

    /// <summary>
    /// A nested genome gene: <c>[Gene] partial Engine Engine { get; }</c> or
    /// <c>[Gene(Length = 4)] partial GenomeSpan&lt;Wheel&gt; Wheels { get; }</c>. The child's layout and complexity are read from
    /// the child's own model, which is parsed with the code that parses it for its own generated half.
    /// </summary>
    private static NestedModel? ParseNestedGene(
        IPropertySymbol property, GeneArguments arguments, ITypeSymbol? element, INamedTypeSymbol declaring, ParseContext context,
        LocationInfo? location, List<DiagnosticInfo> diagnostics, int errorsBefore, CancellationToken ct)
    {
        string name = property.Name;
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidNestedGene, location, name, reason);

        var kind = NestedShape(property, out _);
        bool isSpan = kind == NestedKind.GenomeSpan;

        int length = arguments.Length;
        bool lengthGiven = arguments.LengthGiven;
        double factor = arguments.Factor;

        if (HasAttribute(property, BinaryAttribute)) Invalid("[Binary] does not apply; the child declares its own genes");
        if (HasAttribute(property, PermutationAttribute)) Invalid("[Permutation] does not apply; the child declares its own genes");
        if (HasAttribute(property, DomainAttribute)) Invalid("[Domain] does not apply; the genes of the child declare their own domains");

        if (property.RefKind != RefKind.None)
            Invalid("must not return by 'ref'; declare 'partial Child Name { get; }' or 'partial GenomeSpan<Child> Name { get; }'");
        else if (property.SetMethod is not null)
            Invalid("must be get-only: a nested genome is a view into the parent's record and cannot be assigned");
        if (kind == NestedKind.Span)
            Invalid("a Span cannot hold genomes; declare 'partial GenomeSpan<Child> Name { get; }' with Length");
        else if (isSpan)
        {
            if (length == RuntimeLength) length = 1; // reported as GA061 by the caller
            else if (length < 1) Invalid("GenomeSpan<T> genes require Length >= 1");
        }
        else if (lengthGiven)
            Invalid("Length is only valid for GenomeSpan<T> genes; a single nested genome has none");
        if (!isSpan) length = 1;

        CheckFactor(factor, name, location, diagnostics);

        // The creation operators of the child are the only operators: nothing can be chosen here.
        foreach (var attribute in property.GetAttributes())
            if (Operators.ContainsKey(FullName(attribute.AttributeClass) ?? ""))
                Report(diagnostics, Diagnostics.OperatorNotApplicable, location, attribute.AttributeClass!.Name, "nested", name);

        if (element is not INamedTypeSymbol child || child.TypeKind == TypeKind.Error)
            return null; // the compiler reports the missing type

        ChildGenome? childModel = null;
        if (!HasAttribute(child, GenomeAttribute))
            Invalid($"'{child.ToDisplayString()}' is not a [Genome]");
        else if (!SymbolEqualityComparer.Default.Equals(child.ContainingAssembly, context.Compilation.Assembly))
            Invalid($"genome '{child.ToDisplayString()}' comes from another assembly; a nested genome must be declared in the same project, because the generator needs its source");
        else if (FindPath(child, declaring, ct) is { } path)
            Report(diagnostics, Diagnostics.RecursiveGenome, location, name, declaring.Name, string.Join(" -> ", new[] { declaring.Name }.Concat(path)));
        else if (context.Depth >= MaxNestingDepth)
        {
            context.Truncated = true;
            Report(diagnostics, Diagnostics.RecursiveGenome, location, name, declaring.Name, $"nested more than {MaxNestingDepth} levels deep");
        }
        else
        {
            childModel = ChildModel(child, context, out bool tooDeep, ct);
            if (tooDeep)
            {
                // Somewhere below, the nesting went past the limit: this gene holds a genome that cannot be built.
                Report(diagnostics, Diagnostics.RecursiveGenome, location, name, declaring.Name, $"nested more than {MaxNestingDepth} levels deep");
                childModel = null;
            }
            // The child's own diagnostics say why it is unusable; repeating them here would only be noise.
            else if (childModel is null)
            {
                Invalid($"'{child.ToDisplayString()}' is not a usable genome (see the diagnostics on it)");
                childModel = null;
            }
            else if (childModel.IsSized)
            {
                Invalid($"genome '{child.ToDisplayString()}' has genes sized at run time; such genomes cannot be nested yet");
                childModel = null;
            }
        }

        if (CountErrors(diagnostics) > errorsBefore || childModel is null) return null;

        long childSize = Layout.RecordSize(childModel.Genes, childModel.Nested);
        if (childSize * length > int.MaxValue / 2)
        {
            Invalid("Length is too large");
            return null;
        }
        return new NestedModel(
            name,
            Accessors(property, ct),
            property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            child.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            isSpan,
            length,
            factor,
            (int)childSize,
            OptionsHeuristic.Compute(childModel.Genes, childModel.Nested),
            ChildUsesSkip: Emitter.MutateUsesSkip(childModel.Genes, childModel.Nested),
            ChildIsReal: Emitter.IsReal(childModel.Genes, childModel.Nested),
            ChildMutatesUnits: Emitter.CanMutateUnits(childModel.Genes, childModel.Nested));
    }

    /// <summary>What a parent needs from a usable child genome: its genes and nested genomes, from which it works out the layout and complexity.</summary>
    private sealed record ChildGenome(EquatableArray<GeneModel> Genes, EquatableArray<NestedModel> Nested, bool IsSized);

    /// <summary>
    /// The genes of a child genome, parsed as for its own generated half; null when the child is unusable (a fatal declaration,
    /// or members clashing with generated ones). Its diagnostics are discarded: the child reports them itself.
    /// </summary>
    private static ChildGenome? ParseChild(INamedTypeSymbol child, TypeDeclarationSyntax declaration, ParseContext context, CancellationToken ct)
    {
        var diagnostics = new List<DiagnosticInfo>();
        if (!CheckDeclaration(child, declaration, null, diagnostics, out _, ct)) return null;
        var parsed = ParseGenes(child, null, context, diagnostics, ct);
        return parsed.ReservedClash ? null : new ChildGenome(parsed.Genes.ToArray(), parsed.Nested.ToArray(), parsed.IsSized);
    }

    /// <summary>
    /// The model of a child genome (cached per parse): the same parser as for its own generated half. A model cut short by
    /// the nesting limit is neither cached nor trusted (<paramref name="tooDeep"/>): its size would depend on where it is nested.
    /// </summary>
    private static ChildGenome? ChildModel(INamedTypeSymbol child, ParseContext context, out bool tooDeep, CancellationToken ct)
    {
        tooDeep = false;
        if (context.Children.TryGetValue(child, out var cached)) return cached;
        ChildGenome? model = null;
        bool outer = context.Truncated;
        context.Truncated = false;
        foreach (var reference in child.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(ct) is TypeDeclarationSyntax declaration && IsPrimaryDeclaration(child, declaration, GenomeAttribute, ct))
            {
                context.Depth++;
                try { model = ParseChild(child, declaration, context, ct); }
                finally { context.Depth--; }
                break;
            }
        }
        tooDeep = context.Truncated;
        context.Truncated |= outer;
        if (!tooDeep) context.Children[child] = model;
        return model;
    }

    /// <summary>
    /// The shortest chain of nested genomes from <paramref name="start"/> down to <paramref name="target"/> (both included), or
    /// null when <paramref name="start"/> does not contain <paramref name="target"/>. Iterative with a visited set, so cycles
    /// anywhere and very deep nesting cannot overflow the stack.
    /// </summary>
    private static List<string>? FindPath(INamedTypeSymbol start, INamedTypeSymbol target, CancellationToken ct)
    {
        var assembly = target.ContainingAssembly;
        var parents = new Dictionary<INamedTypeSymbol, INamedTypeSymbol?>(SymbolEqualityComparer.Default) { [start] = null };
        var queue = new Queue<INamedTypeSymbol>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = queue.Dequeue();
            if (SymbolEqualityComparer.Default.Equals(current, target))
            {
                var path = new List<string>();
                for (INamedTypeSymbol? t = current; t is not null; t = parents[t]) path.Insert(0, t.Name);
                return path;
            }
            foreach (var next in NestedChildrenOf(current, assembly))
                if (!parents.ContainsKey(next))
                {
                    parents[next] = current;
                    queue.Enqueue(next);
                }
        }
        return null;
    }

    /// <summary>The genomes of this assembly that a genome nests, as declared (valid or not).</summary>
    private static IEnumerable<INamedTypeSymbol> NestedChildrenOf(INamedTypeSymbol genome, IAssemblySymbol assembly)
    {
        foreach (var property in genome.GetMembers().OfType<IPropertySymbol>())
        {
            if (!HasAttribute(property, GeneAttribute) || NestedShape(property, out var element) == NestedKind.None) continue;
            if (element is INamedTypeSymbol type && HasAttribute(type, GenomeAttribute) &&
                SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, assembly))
                yield return type;
        }
    }


    private static SpecialType StorageSpecialType(Storage storage) => storage switch
    {
        Storage.Single => SpecialType.System_Single,
        Storage.Double => SpecialType.System_Double,
        Storage.SByte => SpecialType.System_SByte,
        Storage.Byte => SpecialType.System_Byte,
        Storage.Int16 => SpecialType.System_Int16,
        Storage.UInt16 => SpecialType.System_UInt16,
        Storage.Int32 => SpecialType.System_Int32,
        Storage.UInt32 => SpecialType.System_UInt32,
        Storage.Int64 => SpecialType.System_Int64,
        _ => SpecialType.System_UInt64,
    };

    private static string TypeKeyword(INamedTypeSymbol type, TypeDeclarationSyntax decl)
    {
        string keyword = decl switch
        {
            RecordDeclarationSyntax r => r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "record struct" : "record",
            StructDeclarationSyntax => "struct",
            InterfaceDeclarationSyntax => "interface",
            _ => "class",
        };
        return type.IsRefLikeType ? "ref partial " + keyword : "partial " + keyword;
    }

    private static bool HasAttribute(ISymbol symbol, string fullName) => GetAttribute(symbol, fullName) is not null;

    private static AttributeData? GetAttribute(ISymbol symbol, string fullName)
    {
        foreach (var a in symbol.GetAttributes())
            if (IsFullName(a.AttributeClass, fullName)) return a;
        return null;
    }

    private static bool IsFullName(INamedTypeSymbol? type, string fullName)
    {
        if (type is null || type.ContainingType is not null) return false;
        int dot = fullName.LastIndexOf('.');
        string meta = type.MetadataName;
        if (dot < 0)
            return (type.ContainingNamespace is null or { IsGlobalNamespace: true }) && meta == fullName;
        if (meta.Length != fullName.Length - dot - 1 || string.CompareOrdinal(fullName, dot + 1, meta, 0, meta.Length) != 0)
            return false;
        var ns = type.ContainingNamespace;
        int end = dot;
        while (end > 0)
        {
            if (ns is null || ns.IsGlobalNamespace) return false;
            int prev = fullName.LastIndexOf('.', end - 1);
            int start = prev + 1, len = end - start;
            string seg = ns.Name;
            if (seg.Length != len || string.CompareOrdinal(fullName, start, seg, 0, len) != 0)
                return false;
            ns = ns.ContainingNamespace;
            end = prev;
        }
        return ns is null or { IsGlobalNamespace: true };
    }

    private static string? NamespaceOf(INamedTypeSymbol symbol) =>
        symbol.ContainingNamespace is null or { IsGlobalNamespace: true } ? null : symbol.ContainingNamespace.ToDisplayString();

    private static string? FullName(INamedTypeSymbol? type)
    {
        if (type is null) return null;
        var ns = type.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace ? type.MetadataName : ns.ToDisplayString() + "." + type.MetadataName;
    }

    // ---- attribute arguments: never throw on erroneous or ill-typed arguments -------------

    private static bool IsUsable(TypedConstant constant) =>
        constant.Kind is TypedConstantKind.Primitive or TypedConstantKind.Enum && !constant.IsNull;

    private static bool TryGet<T>(TypedConstant constant, out T value)
    {
        if (IsUsable(constant) && constant.Value is T v)
        {
            value = v;
            return true;
        }
        value = default!;
        return false;
    }

    private static int? TryGetInt(TypedConstant constant) => TryGet(constant, out int value) ? value : null;

    private static double? TryGetDouble(TypedConstant constant)
    {
        if (!IsUsable(constant)) return null;
        return constant.Value switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            short s => s,
            sbyte sb => sb,
            byte b => b,
            ushort us => us,
            uint ui => ui,
            ulong ul => ul,
            _ => null,
        };
    }

    /// <summary>The exact value of a whole number that fits a long or ulong; null for anything else.</summary>
    private static decimal? TryGetInteger(TypedConstant constant)
    {
        if (!IsUsable(constant)) return null;
        switch (constant.Value)
        {
            case long l: return l;
            case ulong ul: return ul;
            default:
                // Not (decimal)double: that conversion rounds to 15 digits.
                if (TryGetDouble(constant) is not { } value || Math.Floor(value) != value) return null;
                if (value >= long.MinValue && value < 9223372036854775808.0) return (long)value;
                return value >= 0 && value < 18446744073709551616.0 ? (ulong)value : null;
        }
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    /// <summary>Culture-independent text of a number for diagnostics.</summary>
    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static int CountErrors(List<DiagnosticInfo> diagnostics) =>
        diagnostics.Count(d => d.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    private static void Report(List<DiagnosticInfo> diagnostics, DiagnosticDescriptor descriptor, LocationInfo? location, params string[] args) =>
        diagnostics.Add(new DiagnosticInfo(descriptor, location, args));
}
