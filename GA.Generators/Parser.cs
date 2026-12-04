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
internal static class Parser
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
    private const string OptionsAttribute = "GA.OptionsAttribute";
    private const string ConstraintAttribute = "GA.ConstraintAttribute";
    private const string RepairAttribute = "GA.RepairAttribute";
    private const string InitializeAttribute = "GA.InitializeAttribute";
    private const string EvaluateAttribute = "GA.EvaluateAttribute";
    private const string RandomAttribute = "GA.RandomAttribute";
    private const string RandomResetAttribute = "GA.RandomResetMutationAttribute";
    private const string LengthMutationAttribute = "GA.LengthMutationAttribute";
    private const string WorkspaceAttribute = "GA.WorkspaceAttribute";
    private const string RngType = "GA.Rng";
    private const string GaOptionsType = "GA.GaOptions";
    private const string StructLayoutAttribute = "System.Runtime.InteropServices.StructLayoutAttribute";
    private const string FieldOffsetAttribute = "System.Runtime.InteropServices.FieldOffsetAttribute";
    private const string InlineArrayAttribute = "System.Runtime.CompilerServices.InlineArrayAttribute";

    private static readonly HashSet<string> ReservedNames =
    [
        "RecordSize", "GeneCount", "Create", "CopyTo", "Randomize", "Mutate", "Crossover", "DefaultProblem", "DefaultProblemImpl", "RecommendedOptions",
        "__data", "__bits", "__Span", "__Ref", "__Format", "__AppendJoin", "__Mutate", "__Crossover",
    ];

    private const double DefaultSigma = 0.1, DefaultAlpha = 0.5; // the attributes' constructor defaults

    private static readonly (string Attribute, string Label)[] ProblemOnlyAttributes =
        [(ConstraintAttribute, "Constraint"), (RepairAttribute, "Repair"), (InitializeAttribute, "Initialize")];

    private static readonly (string Attribute, string Label)[] GenomeMethodAttributes = [.. ProblemOnlyAttributes, (RandomAttribute, "Random")];

    private static readonly (string Attribute, string Label)[] NotOnGenomeAttributes =
        [.. ProblemOnlyAttributes, (EvaluateAttribute, "Evaluate"), (WorkspaceAttribute, "Workspace")];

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
        public Dictionary<INamedTypeSymbol, GenomeModel?> Children { get; } = new(SymbolEqualityComparer.Default);
        public int Depth;

        /// <summary>Set when a genome below was cut short for being nested too deeply, so its model cannot be trusted or cached.</summary>
        public bool Truncated;
    }

    /// <summary>Nesting deeper than this is reported (GA046) rather than followed, so the generator can never overflow its stack.</summary>
    private const int MaxNestingDepth = 32;

    /// <summary>
    /// Parses a genome's declaration. Also used for the children of nested genes, whose model supplies the parent's
    /// layout and complexity; the diagnostics of such a child are discarded (the child reports them itself).
    /// </summary>
    private static GenomeModel ParseGenome(INamedTypeSymbol symbol, TypeDeclarationSyntax syntax, ParseContext context, CancellationToken ct)
    {
        var compilation = context.Compilation;
        var diagnostics = new List<DiagnosticInfo>();
        var genomeLocation = LocationInfo.From(syntax.Identifier.GetLocation());

        string? ns = NamespaceOf(symbol);
        string hintName = HintName(symbol, "");

        bool fatal = false;
        if (symbol.TypeKind != TypeKind.Struct || !symbol.IsRefLikeType || !syntax.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            Report(diagnostics, Diagnostics.GenomeMustBeRefPartialStruct, genomeLocation, symbol.Name);
            fatal = true;
        }
        if (symbol.TypeParameters.Length > 0)
        {
            Report(diagnostics, Diagnostics.GenericGenomeNotSupported, genomeLocation, symbol.Name);
            fatal = true;
        }

        var containing = ContainingTypes(symbol, genomeLocation, diagnostics, ref fatal, ct);

        if (fatal)
            return new GenomeModel(ns, containing, symbol.Name, hintName, Fatal: true, ImplementsInterface: false,
                SelfEvaluating: false, HasToString: false, Array.Empty<GeneModel>(), Array.Empty<StubModel>(), null, null, diagnostics);

        var genes = new List<GeneModel>();
        var nested = new List<NestedModel>();
        var nestedProperties = new List<IPropertySymbol>();
        var stubs = new List<StubModel>();
        var fitnessMethods = new List<IMethodSymbol>();
        var optionsMethods = new List<IMethodSymbol>();
        string? randomMethod = null;
        bool hasToString = false;
        bool anyGene = false;

        // A variable-length gene adds Set{Name}Length and {Name}MaxLength to the genome.
        var reserved = new HashSet<string>(ReservedNames);
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
            if (GetAttribute(property, GeneAttribute) is { } variableGene && VariableArguments(variableGene).Given)
            {
                reserved.Add(SetLengthName(property.Name));
                reserved.Add(MaxLengthName(property.Name));
            }

        foreach (var member in symbol.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member.IsImplicitlyDeclared) continue;

            if (reserved.Contains(member.Name))
                Report(diagnostics, Diagnostics.ReservedMemberName, LocationInfo.Of(member), symbol.Name, member.Name);

            switch (member)
            {
                case IPropertySymbol property:
                    anyGene |= IsGene(property);
                    var gene = TryParseGene(property, symbol, context, diagnostics, ct, out var nestedGene);
                    if (gene is not null) genes.Add(gene);
                    else if (nestedGene is not null) { nested.Add(nestedGene); nestedProperties.Add(property); }
                    else if (IsStubCandidate(property)) stubs.Add(Stub(property, ct));
                    break;
                case IMethodSymbol { Name: "ToString", Parameters.Length: 0, IsStatic: false }:
                    hasToString = true;
                    break;
                case IMethodSymbol method when HasAttribute(method, FitnessAttribute):
                    fitnessMethods.Add(method);
                    break;
                case IMethodSymbol method when HasAttribute(method, OptionsAttribute):
                    optionsMethods.Add(method);
                    break;
            }
            ReportFitnessNotOnMethod(member, diagnostics);
            if (member is IMethodSymbol m)
            {
                if (HasAttribute(m, RandomAttribute))
                {
                    void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidRandom, LocationInfo.Of(m), m.Name, reason);
                    if (randomMethod is not null) Invalid($"is the second one of genome '{symbol.Name}'; only one is allowed");
                    else if (m.IsStatic || m.IsGenericMethod || !m.ReturnsVoid || m.Parameters.Length != 1 || !IsRng(m.Parameters[0]))
                        Invalid("of a genome must be an instance method 'void Name(ref Rng rng)'");
                    else randomMethod = m.Name;
                }
                foreach (var (attribute, label) in NotOnGenomeAttributes)
                    if (HasAttribute(m, attribute))
                        Report(diagnostics, Diagnostics.ConstraintOnGenome, LocationInfo.Of(m), label, m.Name, symbol.Name);
            }
        }

        // The record must stay addressable with an int, with room to spare for the population.
        if (nested.Count > 0 && Layout.RecordSize(genes, nested) > int.MaxValue / 2)
        {
            Report(diagnostics, Diagnostics.InvalidNestedGene, genomeLocation, symbol.Name, "the nested genomes make the record larger than 1 GiB");
            foreach (var property in nestedProperties) stubs.Add(Stub(property, ct));
            nested.Clear();
        }

        // A gene that failed to parse has its own diagnostic; "no genes" would only add noise.
        if (!anyGene)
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

        // Invalid genes become throwing stubs and an invalid [Fitness] a throwing DefaultProblem, so the genome
        // keeps implementing IGenome<T> and use sites don't drown in cascading CS0311 errors. Only a user member
        // clashing with a generated one (GA018) makes the generated members, and so the interface, unusable.
        bool implementsInterface = !diagnostics.Any(d => d.Descriptor.Id == Diagnostics.ReservedMemberName.Id);
        return new GenomeModel(ns, containing, symbol.Name, hintName, Fatal: false, implementsInterface,
            SelfEvaluating: fitnessMethods.Count > 0, hasToString, genes, stubs, fitness, options, diagnostics, nested, randomMethod);
    }

    /// <summary>Parses a [Problem] class; null for every annotated partial declaration but the first.</summary>
    public static ProblemModel? ParseProblem(GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        if (context.TargetSymbol is not INamedTypeSymbol symbol || context.TargetNode is not TypeDeclarationSyntax syntax ||
            !IsPrimaryDeclaration(symbol, syntax, ProblemAttribute, ct))
            return null;

        var diagnostics = new List<DiagnosticInfo>();
        var location = LocationInfo.From(syntax.Identifier.GetLocation());
        string? ns = NamespaceOf(symbol);
        string hintName = HintName(symbol, ".Problem");

        bool fatal = false;
        if (symbol.TypeKind != TypeKind.Class || symbol.IsStatic || symbol.TypeParameters.Length > 0 ||
            !syntax.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            Report(diagnostics, Diagnostics.ProblemMustBePartialClass, location, symbol.Name);
            fatal = true;
        }
        var containing = ContainingTypes(symbol, location, diagnostics, ref fatal, ct);
        if (fatal)
            return new ProblemModel(ns, containing, symbol.Name, hintName, Array.Empty<FitnessModel>(), Array.Empty<OptionsModel>(),
                Array.Empty<ConstraintModel>(), Array.Empty<RepairModel>(), Array.Empty<InitializeModel>(), Array.Empty<RepairModel>(), Array.Empty<WorkspaceModel>(), diagnostics);

        if (!symbol.IsSealed)
            Report(diagnostics, Diagnostics.ProblemShouldBeSealed, location, symbol.Name);

        // One pass sorts the methods; each kind is then processed in declaration order.
        var fitnessMethods = new List<IMethodSymbol>();
        var optionsMethods = new List<IMethodSymbol>();
        var genomeMethods = new List<IMethodSymbol>(); // [Constraint], [Repair], [Initialize] and [Random]
        // Every genome with a [Fitness] method, valid or not: GA036 is only reported for genomes with none.
        var evaluated = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var workspaces = new List<Workspace>();
        foreach (var member in symbol.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (!member.IsImplicitlyDeclared) ReportFitnessNotOnMethod(member, diagnostics);
            if (member is not IMethodSymbol method) continue;
            if (HasAttribute(method, FitnessAttribute) || HasAttribute(method, EvaluateAttribute))
            {
                fitnessMethods.Add(method);
                if (method.Parameters.Length >= 1) evaluated.Add(method.Parameters[0].Type);
            }
            if (GetAttribute(method, WorkspaceAttribute) is { } workspace && ParseWorkspace(method, workspace, workspaces, diagnostics) is { } parsed)
                workspaces.Add(parsed);
            if (HasAttribute(method, OptionsAttribute)) optionsMethods.Add(method);
            if (HasAttribute(method, ConstraintAttribute) || HasAttribute(method, RepairAttribute) || HasAttribute(method, InitializeAttribute) || HasAttribute(method, RandomAttribute)) genomeMethods.Add(method);
        }

        var fitness = new List<FitnessModel>();
        foreach (var method in fitnessMethods)
        {
            var model = HasAttribute(method, EvaluateAttribute)
                ? ParseEvaluate(symbol, method, workspaces, context.SemanticModel.Compilation, diagnostics)
                : ParseFitness(symbol, method, onProblem: true, diagnostics, workspaces);
            if (model is null) continue;
            if (fitness.Any(f => f.GenomeType == model.GenomeType))
            {
                Report(diagnostics, Diagnostics.MultipleFitness, LocationInfo.Of(method), symbol.Name, method.Parameters[0].Type.Name);
                continue;
            }
            fitness.Add(model);
        }
        if (fitnessMethods.Count == 0)
            Report(diagnostics, Diagnostics.MissingFitness, location, symbol.Name);

        var options = new List<OptionsModel>();
        foreach (var method in optionsMethods)
        {
            var model = ParseOptions(method, onProblem: true, diagnostics);
            if (model is null) continue;
            var methodLocation = LocationInfo.Of(method);
            if (model.GenomeType is not null && fitness.All(f => f.GenomeType != model.GenomeType))
            {
                Report(diagnostics, Diagnostics.OptionsTargetNotEvaluated, methodLocation, method.Name, Text.ShortName(model.GenomeType), symbol.Name);
                continue;
            }
            if (options.Any(o => o.GenomeType == model.GenomeType))
            {
                Report(diagnostics, Diagnostics.DuplicateOptions, methodLocation, symbol.Name,
                    model.GenomeType is null ? "all genomes" : $"genome '{Text.ShortName(model.GenomeType)}'");
                continue;
            }
            options.Add(model);
        }

        var constraints = new List<ConstraintModel>();
        var repairs = new List<RepairModel>();
        var initializers = new List<InitializeModel>();
        var randomizers = new List<RepairModel>();
        foreach (var method in genomeMethods)
        {
            var labels = GenomeMethodAttributes.Where(a => HasAttribute(method, a.Attribute)).Select(a => a.Label).ToList();
            var methodLocation = LocationInfo.Of(method);
            if (labels.Count > 1)
            {
                Report(diagnostics, Diagnostics.InvalidConstraintOrRepair, methodLocation, labels[0], method.Name,
                    $"cannot also be a [{labels[1]}] method");
                continue;
            }
            string label = labels[0];
            bool isConstraint = label == "Constraint", isRepair = label == "Repair";
            var genome = ParseGenomeMethod(symbol, method, label, workspaces, diagnostics, out string prefix, out bool takesIndex, out bool takesRng, out var extra);
            if (genome is null) continue;
            if (fitness.All(f => f.GenomeType != genome))
            {
                // Only meaningful when the problem has no (valid or invalid) fitness method for that genome at all.
                if (!evaluated.Contains(method.Parameters[0].Type))
                    Report(diagnostics, Diagnostics.ConstraintTargetNotEvaluated, methodLocation, label, method.Name, Text.ShortName(genome), symbol.Name);
                continue;
            }
            if (isConstraint)
            {
                constraints.Add(new ConstraintModel(method.Name, genome, prefix, extra));
            }
            else if (isRepair ? repairs.Any(r => r.GenomeType == genome)
                : label == "Random" ? randomizers.Any(r => r.GenomeType == genome) : initializers.Any(r => r.GenomeType == genome))
            {
                Report(diagnostics, Diagnostics.MultipleRepairs, methodLocation, symbol.Name, label, Text.ShortName(genome));
            }
            else if (isRepair)
            {
                repairs.Add(new RepairModel(method.Name, genome, prefix, extra));
            }
            else if (label == "Random")
            {
                randomizers.Add(new RepairModel(method.Name, genome, prefix, extra));
            }
            else
            {
                initializers.Add(new InitializeModel(method.Name, genome, prefix, takesIndex, takesRng));
            }
        }

        var used = new HashSet<string>(fitness.SelectMany(f => f.Extra.Workspaces).Concat(constraints.SelectMany(c => c.Extra.Workspaces)).Concat(repairs.Concat(randomizers).SelectMany(x => x.Extra.Workspaces)));
        var workspaceModels = workspaces.Where(x => used.Contains(x.Method.Name))
            .Select(x => new WorkspaceModel(x.Method.Name, x.Method.ReturnType.ToDisplayString(NullableFormat))).ToList();
        return new ProblemModel(ns, containing, symbol.Name, hintName, fitness, options, constraints, repairs, initializers, randomizers, workspaceModels, diagnostics);
    }

    private static readonly SymbolDisplayFormat NullableFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>[Fitness] and [Constraint] are also allowed on members of the struct an [Evaluate] method returns, but not on those of a genome or problem.</summary>
    private static void ReportFitnessNotOnMethod(ISymbol member, List<DiagnosticInfo> diagnostics)
    {
        if (member is not (IPropertySymbol or IFieldSymbol)) return;
        const string reason = "must be a method; only the struct that an [Evaluate] method returns has such fields and properties";
        if (HasAttribute(member, FitnessAttribute))
            Report(diagnostics, Diagnostics.InvalidFitnessSignature, LocationInfo.Of(member), member.Name, reason);
        if (HasAttribute(member, ConstraintAttribute))
            Report(diagnostics, Diagnostics.InvalidConstraintOrRepair, LocationInfo.Of(member), "Constraint", member.Name, reason);
    }

    // ---- workspaces ---------------------------------------------------------------------------

    /// <summary>A valid [Workspace] method and the name parameters can ask for.</summary>
    private sealed record Workspace(IMethodSymbol Method, string Name);

    private static Workspace? ParseWorkspace(IMethodSymbol method, AttributeData attribute, List<Workspace> others, List<DiagnosticInfo> diagnostics)
    {
        int errorsBefore = CountErrors(diagnostics);
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidWorkspace, LocationInfo.Of(method), $"method '{method.Name}' {reason}");

        if (method.Parameters.Length > 0) Invalid("cannot take parameters");
        if (method.IsGenericMethod) Invalid("cannot be generic");
        if (method.ReturnsByRef || method.ReturnsByRefReadonly || !method.ReturnType.IsReferenceType)
            Invalid("must return a class, array or other reference type, so that changes to it are kept");
        string name = WorkspaceName(attribute) ?? method.Name;
        if (others.FirstOrDefault(o => o.Name == name) is { } same)
            Invalid($"has the same name '{name}' as '{same.Method.Name}'");
        return CountErrors(diagnostics) > errorsBefore ? null : new Workspace(method, name);
    }

    private static string? WorkspaceName(AttributeData attribute) =>
        attribute.ConstructorArguments.Length == 1 && TryGet(attribute.ConstructorArguments[0], out string name) ? name : null;

    /// <summary>
    /// Resolves the parameters after the genome: workspaces by type, or by the name in their [Workspace] attribute, and
    /// optionally a <c>ref Rng</c>. Wrong workspaces are reported as GA053; false when a parameter is something else entirely.
    /// </summary>
    private static bool TryParseExtraArguments(
        IMethodSymbol method, List<Workspace> workspaces, bool allowRng, List<DiagnosticInfo> diagnostics, out ExtraArguments extra)
    {
        extra = default;
        string text = "";
        var used = new List<string>();
        bool takesRng = false;
        foreach (var parameter in method.Parameters.Skip(1))
        {
            if (allowRng && !takesRng && IsRng(parameter))
            {
                takesRng = true;
                text += ", ref rng";
                continue;
            }
            void Invalid(string reason) =>
                Report(diagnostics, Diagnostics.InvalidWorkspace, LocationInfo.Of(parameter), $"parameter '{parameter.Name}' of '{method.Name}' {reason}");

            string type = parameter.Type.ToDisplayString();
            var attribute = GetAttribute(parameter, WorkspaceAttribute);
            var candidates = workspaces.Where(x => SymbolEqualityComparer.Default.Equals(x.Method.ReturnType, parameter.Type)).ToList();
            if (attribute is null && candidates.Count == 0) return false;
            if (attribute is not null && WorkspaceName(attribute) is { } name)
            {
                candidates = candidates.Where(x => x.Name == name).ToList();
                if (candidates.Count == 0)
                {
                    Invalid($"asks for '{name}', but no [Workspace] method of that name returns '{type}'");
                    continue;
                }
            }
            if (candidates.Count != 1)
            {
                Invalid(candidates.Count == 0
                    ? $"has type '{type}', which no [Workspace] method returns"
                    : $"could be {string.Join(" or ", candidates.Select(x => $"'{x.Name}'"))}; choose one with [Workspace(nameof({candidates[0].Method.Name}))] on the parameter");
                continue;
            }
            string factory = candidates[0].Method.Name;
            if (parameter.RefKind != RefKind.None) Invalid("must be passed by value");
            else if (used.Contains(factory)) Invalid($"would be the same object as another parameter, because both come from '{factory}'");
            used.Add(factory);
            text += ", " + WorkspaceModel.Local(factory);
        }
        extra = new ExtraArguments(text, used, takesRng);
        return true;
    }

    private static bool IsRng(IParameterSymbol p) => p.RefKind == RefKind.Ref && FullName(p.Type as INamedTypeSymbol) == RngType;

    // ---- [Evaluate] ---------------------------------------------------------------------------

    /// <summary>Validates <c>TResult Name(TGenome g[, workspaces])</c>, where TResult is a struct with [Fitness] and [Constraint] members.</summary>
    private static FitnessModel? ParseEvaluate(
        INamedTypeSymbol owner, IMethodSymbol method, List<Workspace> workspaces, Compilation compilation, List<DiagnosticInfo> diagnostics)
    {
        var location = LocationInfo.Of(method);
        int errorsBefore = CountErrors(diagnostics);
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidEvaluate, location, method.Name, reason);

        CheckInstanceMethod(method, Invalid);
        foreach (var (attribute, label) in ProblemOnlyAttributes.Append((FitnessAttribute, "Fitness")))
            if (HasAttribute(method, attribute)) Invalid($"cannot also be a [{label}] method");

        string? genomeType = null;
        string prefix = "";
        ExtraArguments extra = default;
        if (method.Parameters.Length == 0 || !HasAttribute(method.Parameters[0].Type, GenomeAttribute) ||
            !TryParseExtraArguments(method, workspaces, allowRng: false, diagnostics, out extra))
            Invalid("must take (TGenome genome), where TGenome is marked with [Genome], optionally followed by objects that a [Workspace] method of the problem returns");
        else
            genomeType = ParseGenomeParameter(owner, method.Parameters[0], Invalid,
                (genome, problem) => Report(diagnostics, Diagnostics.GenomeLessAccessibleThanProblem, location, method.Name, genome, problem),
                out prefix);

        if (method.ReturnType.TypeKind == TypeKind.Error) return null; // the compiler reports it
        var fitness = new List<(ISymbol Member, AttributeData Attribute)>();
        var constraints = new List<(ISymbol Member, AttributeData Attribute)>();
        if (method.ReturnsByRef || method.ReturnsByRefReadonly || method.ReturnType is not INamedTypeSymbol { TypeKind: TypeKind.Struct } result)
        {
            Invalid("must return a struct with [Fitness] and [Constraint] members, by value");
        }
        else
        {
            foreach (var member in result.GetMembers())
            {
                var type = member switch { IPropertySymbol p => p.Type, IFieldSymbol f => f.Type, _ => null };
                if (type is null || member.IsImplicitlyDeclared && member is IFieldSymbol) continue;
                // Attributes of a record's primary constructor parameter belong to the property it declares.
                var parameters = result.IsRecord
                    ? result.InstanceConstructors.SelectMany(c => c.Parameters).Where(p => p.Name == member.Name) : [];
                var attributes = parameters.SelectMany(p => p.GetAttributes()).Concat(member.GetAttributes()).ToList();
                var asFitness = attributes.FirstOrDefault(a => FullName(a.AttributeClass) == FitnessAttribute);
                var asConstraint = attributes.FirstOrDefault(a => FullName(a.AttributeClass) == ConstraintAttribute);
                if (asFitness is null && asConstraint is null) continue;

                if (asFitness is not null && asConstraint is not null)
                    Invalid($"returns a struct whose member '{member.Name}' is both [Fitness] and [Constraint]");
                if (type.SpecialType is not (SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Int32))
                    Invalid($"returns a struct whose member '{member.Name}' is not a float, double or int");
                if (member.IsStatic || member is IPropertySymbol { IsIndexer: true })
                    Invalid($"returns a struct whose member '{member.Name}' is static or an indexer");
                else if (member is IPropertySymbol { GetMethod: null } ||
                         !compilation.IsSymbolAccessibleWithin(member is IPropertySymbol { GetMethod: { } get } ? get : member, owner))
                    Invalid($"returns a struct whose member '{member.Name}' cannot be read from '{owner.Name}'");
                if (asFitness is not null) fitness.Add((member, asFitness));
                else constraints.Add((member, asConstraint!));
            }
            if (fitness.Count != 1)
                Invalid($"must return a struct with exactly one [Fitness] member, but '{result.ToDisplayString()}' has {fitness.Count}");
            // A plain struct with a primary constructor has no member for a parameter, so its attributes would be lost.
            if (!result.IsRecord)
                foreach (var parameter in result.InstanceConstructors.SelectMany(c => c.Parameters))
                    if (HasAttribute(parameter, FitnessAttribute) || HasAttribute(parameter, ConstraintAttribute))
                        Invalid($"returns a struct with an attribute on constructor parameter '{parameter.Name}', which only works in a record struct; put it on a field or property");
        }

        if (CountErrors(diagnostics) > errorsBefore) return null;
        return new FitnessModel(method.Name, genomeType, prefix, IsMinimize(fitness[0].Attribute), extra,
            Escaped(fitness[0].Member.Name), constraints.Select(c => Escaped(c.Member.Name)).ToList());
    }

    private static string Escaped(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private static bool IsMinimize(AttributeData fitness) =>
        fitness.ConstructorArguments.Length == 1 && TryGet(fitness.ConstructorArguments[0], out int goal) && goal == 1;

    /// <summary>
    /// Validates a [Constraint] (<c>float|double Name(TGenome g)</c>), [Repair] (<c>void Name(TGenome g[, ref Rng rng])</c>), both with optional workspaces, or
    /// [Initialize] (<c>void Name(TGenome g, int index[, ref Rng rng])</c> or <c>void Name(TGenome g, ref Rng rng)</c>)
    /// method; returns the fully qualified genome type, or null when invalid (reported as GA035).
    /// </summary>
    private static string? ParseGenomeMethod(
        INamedTypeSymbol owner, IMethodSymbol method, string label, List<Workspace> workspaces, List<DiagnosticInfo> diagnostics,
        out string prefix, out bool takesIndex, out bool takesRng, out ExtraArguments extra)
    {
        prefix = "";
        extra = default;
        takesIndex = takesRng = false;
        bool isRepair = label is "Repair" or "Random" /* same signature */, isInitialize = label == "Initialize";
        var location = LocationInfo.Of(method);
        int errorsBefore = CountErrors(diagnostics);
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidConstraintOrRepair, location, label, method.Name, reason);

        CheckInstanceMethod(method, Invalid);
        if (isRepair || isInitialize)
        {
            if (!method.ReturnsVoid) Invalid("must return void");
        }
        else if (!ReturnsFloatOrDouble(method))
        {
            Invalid("must return float or double (the amount of violation; <= 0 means satisfied)");
        }

        string expected = isInitialize ? "(TGenome genome, int index), (TGenome genome, ref Rng rng) or (TGenome genome, int index, ref Rng rng)"
            : isRepair ? "(TGenome genome) or (TGenome genome, ref Rng rng), optionally with [Workspace] objects," : "(TGenome genome), optionally followed by [Workspace] objects,";
        var parameters = method.Parameters;
        bool shapeOk = isInitialize ? parameters.Length is 2 or 3 : parameters.Length >= 1;
        if (!shapeOk || !HasAttribute(parameters[0].Type, GenomeAttribute))
        {
            Invalid($"must take {expected}, where TGenome is marked with [Genome]");
            return null;
        }
        if (isInitialize)
        {
            bool indexFirst = parameters[1].Type.SpecialType == SpecialType.System_Int32 && parameters[1].RefKind == RefKind.None;
            takesIndex = parameters.Length == 3 || indexFirst;
            takesRng = parameters.Length == 3 || !indexFirst;
            if (!(parameters.Length == 3 ? indexFirst && IsRng(parameters[2]) : indexFirst || IsRng(parameters[1])))
                Invalid($"must take {expected}");
        }
        else if (!TryParseExtraArguments(method, workspaces, allowRng: isRepair, diagnostics, out extra))
        {
            Invalid($"must take {expected} where TGenome is marked with [Genome]");
        }

        string genomeType = ParseGenomeParameter(owner, parameters[0], Invalid,
            (genome, problem) => Invalid($"takes genome '{genome}', which is less accessible than problem '{problem}'"), out prefix);

        if (CountErrors(diagnostics) > errorsBefore) return null;
        return genomeType;
    }

    /// <summary>
    /// Checks how a problem method takes its genome; returns the fully qualified genome type and the
    /// argument prefix for the generated call.
    /// </summary>
    private static string ParseGenomeParameter(
        INamedTypeSymbol owner, IParameterSymbol parameter, Action<string> invalid, Action<string, string> lessAccessible, out string prefix)
    {
        if (parameter.RefKind is RefKind.Ref or RefKind.Out)
            invalid("must take the genome by value, 'in' or 'ref readonly'");
        else if (parameter.Type is INamedTypeSymbol genome && !IsAtLeastAsVisibleAs(genome, owner))
            lessAccessible(genome.ToDisplayString(), owner.ToDisplayString());
        // The generated loop passes a local, so 'in' works for both 'in' and 'ref readonly' parameters.
        prefix = parameter.RefKind is RefKind.In or RefKind.RefReadOnlyParameter ? "in " : "";
        return parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }

    private static void CheckInstanceMethod(IMethodSymbol method, Action<string> invalid)
    {
        if (method.IsStatic) invalid("must be an instance method");
        if (method.IsGenericMethod) invalid("cannot be generic");
    }

    private static bool ReturnsFloatOrDouble(IMethodSymbol method) =>
        !method.ReturnsByRef && !method.ReturnsByRefReadonly &&
        method.ReturnType.SpecialType is SpecialType.System_Single or SpecialType.System_Double;

    /// <summary>
    /// When the attribute is repeated on several partial declarations of one type, only the first of them
    /// generates code (the compiler reports the duplicate attribute itself, CS0579).
    /// </summary>
    private static bool IsPrimaryDeclaration(INamedTypeSymbol symbol, TypeDeclarationSyntax node, string attributeName, CancellationToken ct)
    {
        var annotated = new List<SyntaxNode>();
        foreach (var attribute in symbol.GetAttributes())
        {
            if (FullName(attribute.AttributeClass) != attributeName) continue;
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
            .Replace("global::", "").Replace('<', '[').Replace('>', ']');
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
            containing.Insert(0, new ContainingTypeModel(TypeKeyword(t, decl), t.Name + decl.TypeParameterList));
        }
        return containing;
    }

    /// <summary>The generated method that sets the length of a variable-length gene.</summary>
    public static string SetLengthName(string gene) => "Set" + gene + "Length";

    /// <summary>The generated constant with the capacity of a variable-length gene.</summary>
    public static string MaxLengthName(string gene) => gene + "MaxLength";

    /// <summary>The MinLength and MaxLength arguments of a [Gene]; Given when either is set.</summary>
    private static (bool Given, int Min, int? Max) VariableArguments(AttributeData? gene)
    {
        bool given = false;
        int min = 0;
        int? max = null;
        foreach (var named in gene?.NamedArguments ?? [])
        {
            switch (named.Key)
            {
                case "MinLength": given = true; if (TryGet(named.Value, out int lo)) min = lo; break;
                case "MaxLength": given = true; if (TryGet(named.Value, out int hi)) max = hi; break;
            }
        }
        return (given, min, max);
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

    private static GeneModel? TryParseGene(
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
                case "Length": lengthGiven = true; if (TryGet(named.Value, out int l)) length = l; break;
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

    private static bool IsBitSet(ITypeSymbol type) => type is INamedTypeSymbol named && FullName(named) == BitSetType;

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
            else if (!method.IsStatic || method.IsGenericMethod || method.ReturnsByRef || method.ReturnsByRefReadonly ||
                     !SymbolEqualityComparer.Default.Equals(method.ReturnType, type) || method.Parameters.Length != 1 || !IsRng(method.Parameters[0]))
                Invalid($"of a struct must be 'static {type.Name} Name(ref Rng rng)'");
            else if (!compilation.IsSymbolAccessibleWithin(method, genome))
                Invalid($"is not accessible from genome '{genome.Name}'");
            else
                result = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + method.Name;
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
            if (Operators.ContainsKey(FullName(attribute.AttributeClass) ?? "") && !(resetsItems && FullName(attribute.AttributeClass) == RandomResetAttribute))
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
        return new NestedModel(
            name, Accessors(property, ct),
            property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            "__Item_" + name, IsSpan: shape == GeneShape.Span, length, factor, size,
            OptionsHeuristic.Compute(fields),
            new StructItemModel(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), shape, fields, offsets, randomMethod, resetsItems),
            variable);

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
                var domainAttribute = attributes.FirstOrDefault(a => FullName(a.AttributeClass) == DomainAttribute);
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
                    var members = isBool ? new List<string> { "false", "true" } : EnumMembers((INamedTypeSymbol)field.Type);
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
            if (definition is "System.Span`1" or "System.ReadOnlySpan`1" && HasAttribute(generic.TypeArguments[0], GenomeAttribute))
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
        IPropertySymbol property, ITypeSymbol? element, INamedTypeSymbol declaring, ParseContext context,
        LocationInfo? location, List<DiagnosticInfo> diagnostics, int errorsBefore, CancellationToken ct)
    {
        string name = property.Name;
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidNestedGene, location, name, reason);

        var kind = NestedShape(property, out _);
        bool isSpan = kind == NestedKind.GenomeSpan;

        int length = 0;
        bool lengthGiven = false;
        double factor = 1;
        foreach (var attribute in property.GetAttributes())
        {
            string? attributeName = FullName(attribute.AttributeClass);
            if (attributeName is not GeneAttribute) continue;
            foreach (var named in attribute.NamedArguments)
            {
                switch (named.Key)
                {
                    case "Length": lengthGiven = true; if (TryGet(named.Value, out int l)) length = l; break;
                    case "MutationRateFactor": if (TryGetDouble(named.Value) is { } f) factor = f; break;
                }
            }
        }

        if (HasAttribute(property, BinaryAttribute)) Invalid("[Binary] does not apply; the child declares its own genes");
        if (HasAttribute(property, PermutationAttribute)) Invalid("[Permutation] does not apply; the child declares its own genes");
        if (HasAttribute(property, DomainAttribute)) Invalid("[Domain] does not apply; the genes of the child declare their own domains");

        if (property.ReturnsByRef || property.ReturnsByRefReadonly)
            Invalid("must not return by 'ref'; declare 'partial Child Name { get; }' or 'partial GenomeSpan<Child> Name { get; }'");
        else if (property.SetMethod is not null)
            Invalid("must be get-only: a nested genome is a view into the parent's record and cannot be assigned");
        if (kind == NestedKind.Span)
            Invalid("a Span cannot hold genomes; declare 'partial GenomeSpan<Child> Name { get; }' with Length");
        else if (isSpan)
        {
            if (length < 1) Invalid("GenomeSpan<T> genes require Length >= 1");
        }
        else if (lengthGiven)
            Invalid("Length is only valid for GenomeSpan<T> genes; a single nested genome has none");
        if (!isSpan) length = 1;

        if (!IsFinite(factor) || factor < 0)
            Report(diagnostics, Diagnostics.InvalidMutationRateFactor, location, name, Format(factor));

        // The creation operators of the child are the only operators: nothing can be chosen here.
        foreach (var attribute in property.GetAttributes())
            if (Operators.ContainsKey(FullName(attribute.AttributeClass) ?? ""))
                Report(diagnostics, Diagnostics.OperatorNotApplicable, location, attribute.AttributeClass!.Name, "nested", name);

        if (element is not INamedTypeSymbol child || child.TypeKind == TypeKind.Error)
            return null; // the compiler reports the missing type

        GenomeModel? childModel = null;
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
            else if (childModel is null || childModel.Fatal || !childModel.ImplementsInterface)
            {
                Invalid($"'{child.ToDisplayString()}' is not a usable genome (see the diagnostics on it)");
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
            OptionsHeuristic.Compute(childModel.Genes, childModel.Nested));
    }

    /// <summary>
    /// The model of a child genome (cached per parse): the same parser as for its own generated half. A model cut short by
    /// the nesting limit is neither cached nor trusted (<paramref name="tooDeep"/>): its size would depend on where it is nested.
    /// </summary>
    private static GenomeModel? ChildModel(INamedTypeSymbol child, ParseContext context, out bool tooDeep, CancellationToken ct)
    {
        tooDeep = false;
        if (context.Children.TryGetValue(child, out var cached)) return cached;
        GenomeModel? model = null;
        bool outer = context.Truncated;
        context.Truncated = false;
        foreach (var reference in child.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(ct) is TypeDeclarationSyntax declaration && IsPrimaryDeclaration(child, declaration, GenomeAttribute, ct))
            {
                context.Depth++;
                try { model = ParseGenome(child, declaration, context, ct); }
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

        var members = EnumMembers(enumType);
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
            Variable: variable);
    }

    /// <summary>Fully qualified distinct values in declaration order; aliases (members sharing a value) are one value.</summary>
    private static List<string> EnumMembers(INamedTypeSymbol enumType)
    {
        var members = new List<string>();
        var seen = new HashSet<object>();
        foreach (var field in enumType.GetMembers().OfType<IFieldSymbol>())
        {
            if (!field.HasConstantValue || field.ConstantValue is null || !seen.Add(field.ConstantValue)) continue;
            string member = SyntaxFacts.GetKeywordKind(field.Name) != SyntaxKind.None ? "@" + field.Name : field.Name;
            members.Add(enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + member);
        }
        return members;
    }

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
                case "Length": if (TryGet(named.Value, out int l)) length = l; break;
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

    private static FitnessModel? ParseFitness(INamedTypeSymbol owner, IMethodSymbol method, bool onProblem, List<DiagnosticInfo> diagnostics, List<Workspace>? workspaces = null)
    {
        var location = LocationInfo.Of(method);
        int errorsBefore = CountErrors(diagnostics);

        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidFitnessSignature, location, method.Name, reason);

        CheckInstanceMethod(method, Invalid);
        if (!ReturnsFloatOrDouble(method))
            Invalid("must return float or double");

        string? genomeType = null;
        string prefix = "";
        ExtraArguments extra = default;
        if (onProblem)
        {
            if (method.Parameters.Length == 0 || !HasAttribute(method.Parameters[0].Type, GenomeAttribute) ||
                !TryParseExtraArguments(method, workspaces!, allowRng: false, diagnostics, out extra))
            {
                Report(diagnostics, Diagnostics.FitnessParameterNotGenome, location, method.Name);
            }
            else
            {
                genomeType = ParseGenomeParameter(owner, method.Parameters[0], Invalid,
                    (genome, problem) => Report(diagnostics, Diagnostics.GenomeLessAccessibleThanProblem, location, method.Name, genome, problem),
                    out prefix);
            }
        }
        else if (method.Parameters.Length > 0)
        {
            Report(diagnostics, Diagnostics.FitnessOnGenomeWithParameters, location, method.Name);
        }

        if (CountErrors(diagnostics) > errorsBefore) return null;

        if (!onProblem && !method.IsReadOnly && !owner.IsReadOnly)
            Report(diagnostics, Diagnostics.FitnessNotReadOnly, location, method.Name);

        return new FitnessModel(method.Name, genomeType, prefix, IsMinimize(GetAttribute(method, FitnessAttribute)!), extra);
    }

    private static OptionsModel? ParseOptions(IMethodSymbol method, bool onProblem, List<DiagnosticInfo> diagnostics)
    {
        var location = LocationInfo.Of(method);
        int errorsBefore = CountErrors(diagnostics);

        if (onProblem && method.IsStatic)
            Report(diagnostics, Diagnostics.InvalidOptionsMethod, location, method.Name, "must be an instance method of the problem");
        if (!onProblem && !method.IsStatic)
            Report(diagnostics, Diagnostics.InvalidOptionsMethod, location, method.Name, "must be static on a genome (a genome has no instance when options are created)");
        if (method.IsGenericMethod)
            Report(diagnostics, Diagnostics.InvalidOptionsMethod, location, method.Name, "cannot be generic");
        if (method.ReturnsByRef || method.ReturnsByRefReadonly || FullName(method.ReturnType as INamedTypeSymbol) != GaOptionsType)
            Report(diagnostics, Diagnostics.InvalidOptionsMethod, location, method.Name, "must return GaOptions");
        bool takesDefaults = method.Parameters.Length == 1;
        if (method.Parameters.Length > 1 ||
            (takesDefaults && (FullName(method.Parameters[0].Type as INamedTypeSymbol) != GaOptionsType ||
                               method.Parameters[0].RefKind is RefKind.Ref or RefKind.Out)))
            Report(diagnostics, Diagnostics.InvalidOptionsMethod, location, method.Name, "must take no parameters or a single 'GaOptions defaults' parameter");

        string? genomeType = null;
        var attr = GetAttribute(method, OptionsAttribute)!;
        if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0] is { Kind: TypedConstantKind.Type, Value: ITypeSymbol target } &&
            target.TypeKind != TypeKind.Error)
        {
            if (!onProblem)
                Report(diagnostics, Diagnostics.InvalidOptionsMethod, location, method.Name, "on a genome cannot target another genome; remove the typeof argument");
            genomeType = target.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }

        if (CountErrors(diagnostics) > errorsBefore) return null;
        return new OptionsModel(method.Name, genomeType, takesDefaults);
    }

    // ---- accessibility ----------------------------------------------------------------------

    /// <summary>
    /// Whether <paramref name="type"/> (and every type containing it) is at least as accessible as
    /// <paramref name="symbol"/>, i.e. whether <c>symbol</c> may implement an interface constructed over
    /// <c>type</c> without CS0060. Mirrors the C# compiler's <c>IsAtLeastAsVisibleAs</c> rules.
    /// </summary>
    private static bool IsAtLeastAsVisibleAs(INamedTypeSymbol type, ISymbol symbol)
    {
        for (INamedTypeSymbol? t = type; t is not null; t = t.ContainingType)
        {
            if (!IsAsRestrictive(t, symbol)) return false;
            foreach (var argument in t.TypeArguments.OfType<INamedTypeSymbol>())
                if (!IsAtLeastAsVisibleAs(argument, symbol)) return false;
        }
        return true;
    }

    /// <summary>Whether <paramref name="s2"/>'s accessibility domain is contained in <paramref name="s1"/>'s.</summary>
    private static bool IsAsRestrictive(INamedTypeSymbol s1, ISymbol s2)
    {
        var acc1 = s1.DeclaredAccessibility;
        if (acc1 is Accessibility.Public or Accessibility.NotApplicable) return true;

        for (ISymbol? s = s2; s is not null && s.Kind != SymbolKind.Namespace; s = s.ContainingSymbol)
        {
            var acc2 = s.DeclaredAccessibility;
            bool sameAssembly = s1.ContainingAssembly is { } a1 && s.ContainingAssembly is { } a2 &&
                (SymbolEqualityComparer.Default.Equals(a1, a2) || a1.GivesAccessTo(a2));
            bool internalTest = acc2 is Accessibility.Private or Accessibility.Internal or Accessibility.ProtectedAndInternal && sameAssembly;
            var parent1 = s1.ContainingType;
            switch (acc1)
            {
                case Accessibility.Internal:
                    if (internalTest) return true;
                    break;
                case Accessibility.ProtectedAndInternal:
                    if (internalTest && ProtectedTest(parent1, s, acc2)) return true;
                    break;
                case Accessibility.Protected:
                    if (ProtectedTest(parent1, s, acc2)) return true;
                    break;
                case Accessibility.ProtectedOrInternal:
                    if (parent1 is null) break;
                    switch (acc2)
                    {
                        case Accessibility.Private:
                            if (sameAssembly) return true;
                            for (var parent2 = s.ContainingType; parent2 is not null; parent2 = parent2.ContainingType)
                                if (InheritsFromOrEquals(parent2, parent1)) return true;
                            break;
                        case Accessibility.Internal:
                            if (sameAssembly) return true;
                            break;
                        case Accessibility.Protected:
                            if (s.ContainingType is { } p2 && InheritsFromOrEquals(p2, parent1)) return true;
                            break;
                        case Accessibility.ProtectedAndInternal:
                            if (sameAssembly || (s.ContainingType is { } p3 && InheritsFromOrEquals(p3, parent1))) return true;
                            break;
                        case Accessibility.ProtectedOrInternal:
                            if (sameAssembly && s.ContainingType is { } p4 && InheritsFromOrEquals(p4, parent1)) return true;
                            break;
                    }
                    break;
                case Accessibility.Private:
                    if (acc2 == Accessibility.Private && parent1 is not null)
                        for (var parent2 = s.ContainingType; parent2 is not null; parent2 = parent2.ContainingType)
                            if (SymbolEqualityComparer.Default.Equals(parent2.OriginalDefinition, parent1.OriginalDefinition)) return true;
                    break;
            }
        }
        return false;
    }

    private static bool ProtectedTest(INamedTypeSymbol? parent1, ISymbol s, Accessibility acc2)
    {
        if (parent1 is null) return false;
        if (acc2 == Accessibility.Private)
        {
            for (var parent2 = s.ContainingType; parent2 is not null; parent2 = parent2.ContainingType)
                if (InheritsFromOrEquals(parent2, parent1)) return true;
        }
        else if (acc2 is Accessibility.Protected or Accessibility.ProtectedAndInternal)
        {
            if (s.ContainingType is { } parent2 && InheritsFromOrEquals(parent2, parent1)) return true;
        }
        return false;
    }

    private static bool InheritsFromOrEquals(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? t = type; t is not null; t = t.BaseType)
            if (SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, baseType.OriginalDefinition)) return true;
        return false;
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

    private static AttributeData? GetAttribute(ISymbol symbol, string fullName) =>
        symbol.GetAttributes().FirstOrDefault(a => FullName(a.AttributeClass) == fullName);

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
