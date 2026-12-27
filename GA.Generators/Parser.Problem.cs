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
            return new ProblemModel(ns, containing, Text.Escaped(symbol.Name), hintName, Array.Empty<FitnessModel>(), Array.Empty<OptionsModel>(),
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
        var shapeMethods = new List<IMethodSymbol>();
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
            if (HasAttribute(method, ShapeAttribute)) shapeMethods.Add(method);
            if (GenomeMethodAttributes.Any(a => HasAttribute(method, a.Attribute))) genomeMethods.Add(method);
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

        var shapes = ParseShapes(symbol, fitnessMethods, fitness, shapeMethods, context.SemanticModel, location, diagnostics, ct);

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
        var mutations = new List<ProblemMutationModel>();
        var crossovers = new List<ProblemCrossoverModel>();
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
            if (label == "Crossover")
            {
                var crossModel = ParseProblemCrossover(symbol, method, workspaces, diagnostics);
                if (crossModel is null) continue;
                if (fitness.All(f => f.GenomeType != crossModel.GenomeType))
                {
                    if (!evaluated.Contains(method.Parameters[0].Type))
                        Report(diagnostics, Diagnostics.ConstraintTargetNotEvaluated, methodLocation, label, method.Name, Text.ShortName(crossModel.GenomeType), symbol.Name);
                    continue;
                }
                if (crossovers.Any(c => c.GenomeType == crossModel.GenomeType))
                {
                    Report(diagnostics, Diagnostics.MultipleRepairs, methodLocation, symbol.Name, label, Text.ShortName(crossModel.GenomeType));
                    continue;
                }
                crossovers.Add(crossModel);
                continue;
            }

            bool isConstraint = label == "Constraint", isRepair = label == "Repair", isMutation = label == "Mutation";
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
                constraints.Add(new ConstraintModel(Text.Escaped(method.Name), genome, prefix, extra));
            }
            else if (isRepair ? repairs.Any(r => r.GenomeType == genome)
                : isMutation ? mutations.Any(m => m.GenomeType == genome)
                : label == "Random" ? randomizers.Any(r => r.GenomeType == genome) : initializers.Any(r => r.GenomeType == genome))
            {
                Report(diagnostics, Diagnostics.MultipleRepairs, methodLocation, symbol.Name, label, Text.ShortName(genome));
            }
            else if (isRepair)
            {
                repairs.Add(new RepairModel(Text.Escaped(method.Name), genome, prefix, extra));
            }
            else if (isMutation)
            {
                bool replace = false;
                foreach (var arg in GetAttribute(method, ProblemMutationAttribute)!.NamedArguments)
                    if (arg.Key == "Replace" && TryGet(arg.Value, out bool rep)) replace = rep;
                mutations.Add(new ProblemMutationModel(Text.Escaped(method.Name), genome, prefix, replace, extra));
            }
            else if (label == "Random")
            {
                randomizers.Add(new RepairModel(Text.Escaped(method.Name), genome, prefix, extra));
            }
            else
            {
                initializers.Add(new InitializeModel(Text.Escaped(method.Name), genome, prefix, takesIndex, takesRng));
            }
        }

        var used = new HashSet<string>(fitness.SelectMany(f => f.Extra.Workspaces)
            .Concat(constraints.SelectMany(c => c.Extra.Workspaces))
            .Concat(repairs.Concat(randomizers).SelectMany(x => x.Extra.Workspaces))
            .Concat(mutations.SelectMany(m => m.Extra.Workspaces))
            .Concat(crossovers.SelectMany(c => c.Extra.Workspaces)));
        var workspaceModels = workspaces.Where(x => used.Contains(x.Method.Name))
            .Select(x => new WorkspaceModel(x.Method.Name, x.Method.ReturnType.ToDisplayString(NullableFormat))).ToList();
        return new ProblemModel(ns, containing, Text.Escaped(symbol.Name), hintName, fitness, options, constraints, repairs, initializers, randomizers, workspaceModels, diagnostics, shapes, mutations, crossovers);
    }

    // ---- shapes -------------------------------------------------------------------------------

    /// <summary>
    /// The [Shape] method of every evaluated genome with genes sized at run time. A genome without one is reported (GA062),
    /// and so is a [Shape] method that is invalid or has no such genome to serve (GA063).
    /// </summary>
    private static List<ShapeModel> ParseShapes(
        INamedTypeSymbol problem, List<IMethodSymbol> fitnessMethods, List<FitnessModel> fitness, List<IMethodSymbol> shapeMethods,
        SemanticModel semanticModel, LocationInfo? location, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        // The genomes this problem evaluates, by the fully qualified name their models use.
        var evaluated = new Dictionary<string, INamedTypeSymbol>();
        foreach (var method in fitnessMethods)
            if (method.Parameters.Length >= 1 && method.Parameters[0].Type is INamedTypeSymbol genome)
                evaluated[genome.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)] = genome;

        var methods = new Dictionary<string, string>();
        var attempted = new HashSet<string>(); // genomes with a [Shape] method, valid or not: GA062 only for the others
        foreach (var method in shapeMethods)
        {
            var methodLocation = LocationInfo.Of(method);
            int errorsBefore = CountErrors(diagnostics);
            void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidShapeMethod, methodLocation, method.Name, reason);

            if (method.IsStatic) Invalid("must be an instance method of the problem");
            if (method.IsGenericMethod) Invalid("cannot be generic");
            if (method.Parameters.Length > 0) Invalid("must take no parameters");
            if (method.RefKind != RefKind.None) Invalid("must not return by reference");
            var owner = ShapeOwner(method, semanticModel, ct);
            if (owner is null)
            {
                Invalid("must return the generated Shape of a genome with genes sized at run time, e.g. 'MyGenome.Shape'");
                continue;
            }
            string genome = owner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            attempted.Add(genome);
            if (!IsSizedGenome(owner))
                Invalid($"genome '{owner.Name}' has no genes sized at run time (Length = Gene.Runtime), so it has no Shape");
            else if (!evaluated.ContainsKey(genome))
                Invalid($"problem '{problem.Name}' has no [Fitness] or [Evaluate] method for genome '{owner.Name}'");
            else if (methods.ContainsKey(genome))
                Invalid($"is the second one for genome '{owner.Name}'; only one is allowed");
            if (CountErrors(diagnostics) == errorsBefore) methods[genome] = Text.Escaped(method.Name);
        }

        var shapes = new List<ShapeModel>();
        foreach (var f in fitness)
        {
            if (!evaluated.TryGetValue(f.GenomeType!, out var genome) || !IsSizedGenome(genome)) continue;
            methods.TryGetValue(f.GenomeType!, out string? name);
            if (name is null && !attempted.Contains(f.GenomeType!))
                Report(diagnostics, Diagnostics.MissingShape, location, problem.Name, genome.Name);
            shapes.Add(new ShapeModel(f.GenomeType!, name));
        }
        return shapes;
    }

    /// <summary>The genome whose <c>Shape</c> a [Shape] method returns, or null when it returns something else.</summary>
    private static INamedTypeSymbol? ShapeOwner(IMethodSymbol method, SemanticModel semanticModel, CancellationToken ct)
    {
        // A genome from a referenced assembly has its Shape class compiled already.
        if (method.ReturnType is INamedTypeSymbol { TypeKind: not TypeKind.Error, Name: "Shape", ContainingType: { } owner })
            return HasAttribute(owner, GenomeAttribute) ? owner : null;
        // The Shape classes this generator writes are not visible to it: bind the qualifier of the declared return type instead.
        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(ct) is not MethodDeclarationSyntax { ReturnType: QualifiedNameSyntax { Right.Identifier.ValueText: "Shape" } returnType })
                continue;
            var model = semanticModel.SyntaxTree == returnType.SyntaxTree ? semanticModel : semanticModel.Compilation.GetSemanticModel(returnType.SyntaxTree);
            if (model.GetSymbolInfo(returnType.Left, ct).Symbol is INamedTypeSymbol genome && HasAttribute(genome, GenomeAttribute))
                return genome;
        }
        return null;
    }

    private static readonly SymbolDisplayFormat NullableFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>[Fitness], [Objective], [Descriptor] and [Constraint] are also allowed on members of the struct an [Evaluate] method returns, but not on those of a genome or problem.</summary>
    private static void ReportFitnessNotOnMethod(ISymbol member, List<DiagnosticInfo> diagnostics)
    {
        if (member is not (IPropertySymbol or IFieldSymbol)) return;
        const string reason = "must be a method; only the struct that an [Evaluate] method returns has such fields and properties";
        if (HasAttribute(member, FitnessAttribute))
            Report(diagnostics, Diagnostics.InvalidFitnessSignature, LocationInfo.Of(member), member.Name, reason);
        if (HasAttribute(member, ConstraintAttribute))
            Report(diagnostics, Diagnostics.InvalidConstraintOrRepair, LocationInfo.Of(member), "Constraint", member.Name, reason);
        if (HasAttribute(member, ObjectiveAttribute))
            Report(diagnostics, Diagnostics.InvalidEvaluate, LocationInfo.Of(member), member.Name,
                "has [Objective], which is only valid on fields, properties or record parameters of the struct returned by an [Evaluate] method");
        if (HasAttribute(member, DescriptorAttribute))
            Report(diagnostics, Diagnostics.InvalidEvaluate, LocationInfo.Of(member), member.Name,
                "has [Descriptor], which is only valid on fields, properties or record parameters of the struct returned by an [Evaluate] method");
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
        if (method.RefKind != RefKind.None || !method.ReturnType.IsReferenceType)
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
        IMethodSymbol method, List<Workspace> workspaces, bool allowRng, List<DiagnosticInfo> diagnostics, out ExtraArguments extra,
        int skip = 1, bool allowRate = false)
    {
        extra = default;
        string text = "";
        var used = new List<string>();
        bool takesRng = false;
        bool takesRate = false;
        foreach (var parameter in method.Parameters.Skip(skip))
        {
            if (allowRng && !takesRng && IsRng(parameter))
            {
                takesRng = true;
                text += ", ref rng";
                continue;
            }
            if (allowRate && !takesRate && parameter.RefKind == RefKind.None && parameter.Type.SpecialType == SpecialType.System_Single)
            {
                takesRate = true;
                text += ", rate";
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

    private static bool IsRng(IParameterSymbol p) => p.RefKind == RefKind.Ref && IsFullName(p.Type as INamedTypeSymbol, RngType);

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
        var objectives = new List<(ISymbol Member, AttributeData Attribute)>();
        var descriptors = new List<(ISymbol Member, double Min, double Max, int Bins)>();
        var constraints = new List<(ISymbol Member, AttributeData Attribute)>();
        if (method.RefKind != RefKind.None || method.ReturnType is not INamedTypeSymbol { TypeKind: TypeKind.Struct } result)
        {
            Invalid("must return a struct with [Fitness] (or two or more [Objective]) and optional [Descriptor] / [Constraint] members, by value");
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
                var asFitness = attributes.FirstOrDefault(a => IsFullName(a.AttributeClass, FitnessAttribute));
                var asObjective = attributes.FirstOrDefault(a => IsFullName(a.AttributeClass, ObjectiveAttribute));
                var asDescriptor = attributes.FirstOrDefault(a => IsFullName(a.AttributeClass, DescriptorAttribute));
                var asConstraint = attributes.FirstOrDefault(a => IsFullName(a.AttributeClass, ConstraintAttribute));
                int roles = (asFitness is not null ? 1 : 0) + (asObjective is not null ? 1 : 0) + (asDescriptor is not null ? 1 : 0) + (asConstraint is not null ? 1 : 0);
                if (roles == 0) continue;

                if (roles > 1)
                    Invalid($"returns a struct whose member '{member.Name}' combines more than one of [Fitness], [Objective], [Descriptor] and [Constraint]");
                if (type.SpecialType is not (SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Int32))
                    Invalid($"returns a struct whose member '{member.Name}' is not a float, double or int");
                if (member.IsStatic || member is IPropertySymbol { IsIndexer: true })
                    Invalid($"returns a struct whose member '{member.Name}' is static or an indexer");
                else if (member is IPropertySymbol { GetMethod: null } ||
                         !compilation.IsSymbolAccessibleWithin(member is IPropertySymbol { GetMethod: { } get } ? get : member, owner))
                    Invalid($"returns a struct whose member '{member.Name}' cannot be read from '{owner.Name}'");
                if (asFitness is not null) fitness.Add((member, asFitness));
                else if (asObjective is not null) objectives.Add((member, asObjective));
                else if (asDescriptor is not null)
                {
                    if (TryParseDescriptor(asDescriptor, out double min, out double max, out int bins, out string? error))
                        descriptors.Add((member, min, max, bins));
                    else if (error is not null)
                        Invalid($"returns a struct whose [Descriptor] member '{member.Name}' {error}");
                }
                else constraints.Add((member, asConstraint!));
            }
            if (fitness.Count > 0 && objectives.Count > 0)
                Invalid($"returns a struct '{result.ToDisplayString()}' that combines [Fitness] and [Objective]; use one [Fitness] for single-objective or at least two [Objective] members for multi-objective optimization");
            else if (objectives.Count > 0 && descriptors.Count > 0)
                Invalid($"returns a struct '{result.ToDisplayString()}' that combines [Objective] and [Descriptor]; use one [Fitness] member with [Descriptor] for MAP-Elites");
            else if (objectives.Count == 1)
                Invalid($"must return a struct with at least two [Objective] members for multi-objective optimization (or one [Fitness] member for single-objective), but '{result.ToDisplayString()}' has 1 [Objective]");
            else if (objectives.Count == 0 && fitness.Count != 1)
                Invalid($"must return a struct with either one [Fitness] member or at least two [Objective] members, but '{result.ToDisplayString()}' has {fitness.Count}");
            // A plain struct with a primary constructor has no member for a parameter, so its attributes would be lost.
            if (!result.IsRecord)
                foreach (var parameter in result.InstanceConstructors.SelectMany(c => c.Parameters))
                    if (HasAttribute(parameter, FitnessAttribute) || HasAttribute(parameter, ObjectiveAttribute) ||
                        HasAttribute(parameter, DescriptorAttribute) || HasAttribute(parameter, ConstraintAttribute))
                        Invalid($"returns a struct with an attribute on constructor parameter '{parameter.Name}', which only works in a record struct; put it on a field or property");
        }

        if (CountErrors(diagnostics) > errorsBefore) return null;
        if (objectives.Count >= 2)
        {
            return new FitnessModel(Text.Escaped(method.Name), genomeType, prefix, Minimize: false, extra,
                FitnessMember: null,
                constraints.Select(c => Text.Escaped(c.Member.Name)).ToList(),
                objectives.Select(o => new ObjectiveModel(Text.Escaped(o.Member.Name), o.Member.Name, IsMinimize(o.Attribute))).ToList());
        }
        return new FitnessModel(Text.Escaped(method.Name), genomeType, prefix, IsMinimize(fitness[0].Attribute), extra,
            Text.Escaped(fitness[0].Member.Name),
            constraints.Select(c => Text.Escaped(c.Member.Name)).ToList(),
            default,
            descriptors.Select(d => new DescriptorModel(Text.Escaped(d.Member.Name), d.Member.Name, d.Min, d.Max, d.Bins)).ToList());
    }

    private static bool TryParseDescriptor(AttributeData attribute, out double min, out double max, out int bins, out string? error)
    {
        min = max = 0;
        bins = 10;
        error = null;
        if (attribute.ConstructorArguments.Length != 2 ||
            TryGetDouble(attribute.ConstructorArguments[0]) is not { } lo ||
            TryGetDouble(attribute.ConstructorArguments[1]) is not { } hi)
            return false; // compiler reports malformed constructor arguments

        min = lo;
        max = hi;
        foreach (var named in attribute.NamedArguments)
        {
            if (named.Key == "Bins")
            {
                if (TryGetInt(named.Value) is not { } b) return false;
                bins = b;
            }
        }
        if (!IsFinite(min) || !IsFinite(max) || !(min < max))
        {
            error = $"has invalid bounds [{Format(min)}, {Format(max)}]; Min and Max must be finite with Min < Max";
            return false;
        }
        if (bins < 1)
        {
            error = $"has invalid Bins = {bins}; Bins must be at least 1";
            return false;
        }
        return true;
    }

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
        bool isRepair = label is "Repair" or "Random" /* same signature */, isInitialize = label == "Initialize", isMutation = label == "Mutation";
        var location = LocationInfo.Of(method);
        int errorsBefore = CountErrors(diagnostics);
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidConstraintOrRepair, location, label, method.Name, reason);

        CheckInstanceMethod(method, Invalid);
        if (isRepair || isInitialize || isMutation)
        {
            if (!method.ReturnsVoid) Invalid("must return void");
        }
        else if (!ReturnsFloatOrDouble(method))
        {
            Invalid("must return float or double (the amount of violation; <= 0 means satisfied)");
        }

        string expected = isInitialize ? "(TGenome genome, int index), (TGenome genome, ref Rng rng) or (TGenome genome, int index, ref Rng rng)"
            : isMutation ? "(TGenome genome), (TGenome genome, float rate), (TGenome genome, ref Rng rng) or (TGenome genome, float rate, ref Rng rng), optionally with [Workspace] objects,"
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
        else if (!TryParseExtraArguments(method, workspaces, allowRng: isRepair || isMutation, diagnostics, out extra, allowRate: isMutation))
        {
            Invalid($"must take {expected} where TGenome is marked with [Genome]");
        }

        string genomeType = ParseGenomeParameter(owner, parameters[0], Invalid,
            (genome, problem) => Invalid($"takes genome '{genome}', which is less accessible than problem '{problem}'"), out prefix);

        if (CountErrors(diagnostics) > errorsBefore) return null;
        return genomeType;
    }

    private static ProblemCrossoverModel? ParseProblemCrossover(
        INamedTypeSymbol owner, IMethodSymbol method, List<Workspace> workspaces, List<DiagnosticInfo> diagnostics)
    {
        var location = LocationInfo.Of(method);
        int errorsBefore = CountErrors(diagnostics);
        void Invalid(string reason) => Report(diagnostics, Diagnostics.InvalidConstraintOrRepair, location, "Crossover", method.Name, reason);

        CheckInstanceMethod(method, Invalid);
        if (!method.ReturnsVoid) Invalid("must return void");

        const string expected = "(TGenome a, TGenome b, TGenome child) or (TGenome a, TGenome b, TGenome child, ref Rng rng), optionally with [Workspace] objects,";
        var parameters = method.Parameters;
        if (parameters.Length < 3 ||
            !HasAttribute(parameters[0].Type, GenomeAttribute) ||
            !SymbolEqualityComparer.Default.Equals(parameters[0].Type, parameters[1].Type) ||
            !SymbolEqualityComparer.Default.Equals(parameters[0].Type, parameters[2].Type))
        {
            Invalid($"must take {expected} where TGenome is marked with [Genome]");
            return null;
        }

        if (!TryParseExtraArguments(method, workspaces, allowRng: true, diagnostics, out var extra, skip: 3))
            Invalid($"must take {expected} where TGenome is marked with [Genome]");

        string genomeType = ParseGenomeParameter(owner, parameters[0], Invalid,
            (genome, problem) => Invalid($"takes genome '{genome}', which is less accessible than problem '{problem}'"), out string prefixA);
        ParseGenomeParameter(owner, parameters[1], Invalid, (_, _) => { }, out string prefixB);
        ParseGenomeParameter(owner, parameters[2], Invalid, (_, _) => { }, out string prefixChild);

        if (CountErrors(diagnostics) > errorsBefore) return null;
        return new ProblemCrossoverModel(Text.Escaped(method.Name), genomeType, prefixA, prefixB, prefixChild, extra);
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
        method.RefKind == RefKind.None &&
        method.ReturnType.SpecialType is SpecialType.System_Single or SpecialType.System_Double;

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

        return new FitnessModel(Text.Escaped(method.Name), genomeType, prefix, IsMinimize(GetAttribute(method, FitnessAttribute)!), extra);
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
        if (method.RefKind != RefKind.None || !IsFullName(method.ReturnType as INamedTypeSymbol, GaOptionsType))
            Report(diagnostics, Diagnostics.InvalidOptionsMethod, location, method.Name, "must return GaOptions");
        bool takesDefaults = method.Parameters.Length == 1;
        if (method.Parameters.Length > 1 ||
            (takesDefaults && (!IsFullName(method.Parameters[0].Type as INamedTypeSymbol, GaOptionsType) ||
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
        return new OptionsModel(Text.Escaped(method.Name), genomeType, takesDefaults);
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
}
