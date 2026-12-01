using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GA.Generators;

internal static class Parser
{
    public const string GenomeAttribute = "GA.GenomeAttribute";
    public const string ProblemAttribute = "GA.ProblemAttribute";
    private const string GeneAttribute = "GA.GeneAttribute";
    private const string BinaryGeneAttribute = "GA.BinaryGeneAttribute";
    private const string FitnessAttribute = "GA.FitnessAttribute";
    private const string OptionsAttribute = "GA.OptionsAttribute";
    private const string GaOptionsType = "GA.GaOptions";

    private static readonly HashSet<string> ReservedNames =
    [
        "Layout", "Create", "Randomize", "Mutate", "Crossover", "DefaultProblem", "DefaultProblemImpl", "RecommendedOptions",
        "__singles", "__doubles", "__ints", "__bits",
    ];

    private static readonly Dictionary<string, (OpKind Kind, bool IsMutation, double DefaultParameter)> Operators = new()
    {
        ["GA.GaussianMutationAttribute"] = (OpKind.Gaussian, true, 0.1),
        ["GA.RandomResetMutationAttribute"] = (OpKind.RandomReset, true, 0),
        ["GA.CreepMutationAttribute"] = (OpKind.Creep, true, 1),
        ["GA.MutationAttribute`1"] = (OpKind.CustomMutation, true, 0),
        ["GA.UniformCrossoverAttribute"] = (OpKind.Uniform, false, 0),
        ["GA.SinglePointCrossoverAttribute"] = (OpKind.SinglePoint, false, 0),
        ["GA.TwoPointCrossoverAttribute"] = (OpKind.TwoPoint, false, 0),
        ["GA.ArithmeticCrossoverAttribute"] = (OpKind.Arithmetic, false, 0),
        ["GA.BlendCrossoverAttribute"] = (OpKind.Blend, false, 0.5),
        ["GA.SbxCrossoverAttribute"] = (OpKind.Sbx, false, 15),
        ["GA.CrossoverAttribute`1"] = (OpKind.CustomCrossover, false, 0),
    };

    public static GenomeModel Parse(GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        var symbol = (INamedTypeSymbol)context.TargetSymbol;
        var syntax = (TypeDeclarationSyntax)context.TargetNode;
        var diagnostics = new List<DiagnosticInfo>();
        var genomeLocation = LocationInfo.From(syntax.Identifier.GetLocation());

        string? ns = symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString();
        string hintName = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            .Replace("global::", "").Replace('<', '[').Replace('>', ']') + ".g.cs";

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
            return new GenomeModel(ns, containing, symbol.Name, hintName, true, false, Array.Empty<GeneModel>(), Array.Empty<StubModel>(), null, null, diagnostics);

        var genes = new List<GeneModel>();
        var stubs = new List<StubModel>();
        var fitnessMethods = new List<IMethodSymbol>();
        var optionsMethods = new List<IMethodSymbol>();
        bool hasToString = false;

        foreach (var member in symbol.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member.IsImplicitlyDeclared) continue;

            if (ReservedNames.Contains(member.Name))
                Report(diagnostics, Diagnostics.ReservedMemberName, LocationInfo.From(member.Locations.FirstOrDefault()), symbol.Name, member.Name);

            switch (member)
            {
                case IPropertySymbol property:
                    var gene = TryParseGene(property, context.SemanticModel.Compilation, diagnostics);
                    if (gene is not null) genes.Add(gene);
                    else if (IsStubCandidate(property)) stubs.Add(Stub(property));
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
        }

        if (genes.Count == 0 && !diagnostics.Any(d => d.Descriptor.Id is "GA004" or "GA005" or "GA006" or "GA007" or "GA008"))
            Report(diagnostics, Diagnostics.EmptyGenome, genomeLocation, symbol.Name);

        // [Fitness] on the genome is optional: the shortcut for problems that need no data.
        FitnessModel? fitness = null;
        if (fitnessMethods.Count > 1)
            Report(diagnostics, Diagnostics.MultipleFitness, LocationInfo.From(fitnessMethods[1].Locations.FirstOrDefault()), symbol.Name, symbol.Name);
        else if (fitnessMethods.Count == 1)
            fitness = ParseFitness(symbol, fitnessMethods[0], onProblem: false, diagnostics);

        OptionsModel? options = null;
        if (optionsMethods.Count > 1)
            Report(diagnostics, Diagnostics.DuplicateOptions, LocationInfo.From(optionsMethods[1].Locations.FirstOrDefault()), symbol.Name, "this genome");
        else if (optionsMethods.Count == 1)
        {
            options = ParseOptions(optionsMethods[0], onProblem: false, diagnostics);
            if (options is not null && fitnessMethods.Count == 0)
                Report(diagnostics, Diagnostics.UnusedGenomeOptions, LocationInfo.From(optionsMethods[0].Locations.FirstOrDefault()), optionsMethods[0].Name, symbol.Name);
        }

        bool hasErrors = diagnostics.Any(d => d.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);
        return new GenomeModel(ns, containing, symbol.Name, hintName, hasErrors, hasToString, genes, stubs, fitness, options, diagnostics);
    }

    public static ProblemModel ParseProblem(GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        var symbol = (INamedTypeSymbol)context.TargetSymbol;
        var syntax = (TypeDeclarationSyntax)context.TargetNode;
        var diagnostics = new List<DiagnosticInfo>();
        var location = LocationInfo.From(syntax.Identifier.GetLocation());
        string? ns = symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString();
        string hintName = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            .Replace("global::", "").Replace('<', '[').Replace('>', ']') + ".g.cs";

        bool fatal = false;
        if (symbol.TypeKind != TypeKind.Class || symbol.IsStatic || symbol.TypeParameters.Length > 0 ||
            !syntax.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            Report(diagnostics, Diagnostics.ProblemMustBePartialClass, location, symbol.Name);
            fatal = true;
        }
        var containing = ContainingTypes(symbol, location, diagnostics, ref fatal, ct);
        if (fatal)
            return new ProblemModel(ns, containing, symbol.Name, hintName, Array.Empty<FitnessModel>(), Array.Empty<OptionsModel>(), diagnostics);

        if (!symbol.IsSealed)
            Report(diagnostics, Diagnostics.ProblemShouldBeSealed, location, symbol.Name);

        var fitness = new List<FitnessModel>();
        bool anyFitness = false;
        foreach (var method in symbol.GetMembers().OfType<IMethodSymbol>())
        {
            ct.ThrowIfCancellationRequested();
            if (!HasAttribute(method, FitnessAttribute)) continue;
            anyFitness = true;
            var model = ParseFitness(symbol, method, onProblem: true, diagnostics);
            if (model is null) continue;
            if (fitness.Any(f => f.GenomeType == model.GenomeType))
            {
                Report(diagnostics, Diagnostics.MultipleFitness, LocationInfo.From(method.Locations.FirstOrDefault()),
                    symbol.Name, method.Parameters[0].Type.Name);
                continue;
            }
            fitness.Add(model);
        }
        if (!anyFitness)
            Report(diagnostics, Diagnostics.MissingFitness, location, symbol.Name);

        var options = new List<OptionsModel>();
        foreach (var method in symbol.GetMembers().OfType<IMethodSymbol>())
        {
            if (!HasAttribute(method, OptionsAttribute)) continue;
            var model = ParseOptions(method, onProblem: true, diagnostics);
            if (model is null) continue;
            var methodLocation = LocationInfo.From(method.Locations.FirstOrDefault());
            if (model.GenomeType is not null && fitness.All(f => f.GenomeType != model.GenomeType))
            {
                Report(diagnostics, Diagnostics.OptionsTargetNotEvaluated, methodLocation, method.Name, TypeShortName(model.GenomeType), symbol.Name);
                continue;
            }
            if (options.Any(o => o.GenomeType == model.GenomeType))
            {
                Report(diagnostics, Diagnostics.DuplicateOptions, methodLocation, symbol.Name,
                    model.GenomeType is null ? "all genomes" : $"genome '{TypeShortName(model.GenomeType)}'");
                continue;
            }
            options.Add(model);
        }

        return new ProblemModel(ns, containing, symbol.Name, hintName, fitness, options, diagnostics);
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

    private static GeneModel? TryParseGene(IPropertySymbol property, Compilation compilation, List<DiagnosticInfo> diagnostics)
    {
        var geneAttr = property.GetAttributes().FirstOrDefault(a => FullName(a.AttributeClass) == GeneAttribute);
        var binaryAttr = property.GetAttributes().FirstOrDefault(a => FullName(a.AttributeClass) == BinaryGeneAttribute);
        if (geneAttr is null && binaryAttr is null) return null;

        string name = property.Name;
        var location = LocationInfo.From(property.Locations.FirstOrDefault());
        int errorsBefore = CountErrors(diagnostics);

        if (geneAttr is not null && binaryAttr is not null)
        {
            Report(diagnostics, Diagnostics.ConflictingGeneAttributes, location, name);
            return null;
        }
        if (property.IsStatic || !property.IsPartialDefinition || property.PartialImplementationPart is not null)
        {
            Report(diagnostics, Diagnostics.GeneMustBePartialProperty, location, name);
            return null;
        }

        bool isBinary = binaryAttr is not null;
        var attr = (geneAttr ?? binaryAttr)!;

        double? min = null, max = null;
        int length = 0, bits = 0;
        bool gray = true;
        if (attr.ConstructorArguments.Length == 2)
        {
            min = ToDouble(attr.ConstructorArguments[0]);
            max = ToDouble(attr.ConstructorArguments[1]);
        }
        foreach (var named in attr.NamedArguments)
        {
            switch (named.Key)
            {
                case "Min": min = ToDouble(named.Value); break;
                case "Max": max = ToDouble(named.Value); break;
                case "Length": length = (int)named.Value.Value!; break;
                case "Bits": bits = (int)named.Value.Value!; break;
                case "Gray": gray = (bool)named.Value.Value!; break;
            }
        }

        // ---- shape ----------------------------------------------------------------------
        GeneShape shape;
        ITypeSymbol element;
        if (property.ReturnsByRef) { shape = GeneShape.Ref; element = property.Type; }
        else if (property.ReturnsByRefReadonly) { shape = GeneShape.RefReadOnly; element = property.Type; }
        else if (property.Type is INamedTypeSymbol { IsGenericType: true } named && named.ConstructedFrom.ToDisplayString() == "System.Span<T>")
        {
            shape = GeneShape.Span;
            element = named.TypeArguments[0];
        }
        else { shape = GeneShape.Value; element = property.Type; }

        if (shape == GeneShape.Span)
        {
            if (property.SetMethod is not null)
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, name, "Span<T> genes must be get-only");
            if (length < 1)
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, name, "Span<T> genes require Length >= 1");
        }
        else
        {
            if (length > 1)
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, name, "Length is only valid for Span<T> genes");
            length = 1;
        }

        // ---- element type -> lane -------------------------------------------------------
        Lane lane;
        int scalarsPerItem;
        if (isBinary)
        {
            if (shape != GeneShape.Value)
                Report(diagnostics, Diagnostics.InvalidBinaryGene, location, name, "must be declared as 'partial T Name { get; set; }'");
            if (!TryScalarLane(element, out var valueLane))
            {
                Report(diagnostics, Diagnostics.InvalidBinaryGene, location, name, "type must be float, double or int");
                return null;
            }
            lane = Lane.Bits;
            scalarsPerItem = 1;
            bool isInteger = valueLane == Lane.Int32;
            ResolveDomain(isInteger, ref min, ref max);
            if (bits == 0)
                bits = isInteger ? BitsFor((ulong)(max!.Value - min!.Value)) : 16;
            if (bits is < 1 or > 52)
                Report(diagnostics, Diagnostics.InvalidBinaryGene, location, name, "Bits must be between 1 and 52");
        }
        else
        {
            if (!TryFlatten(element, 0, out lane, out scalarsPerItem))
            {
                Report(diagnostics, Diagnostics.UnsupportedGeneType, location, name, element.ToDisplayString());
                return null;
            }
            ResolveDomain(lane == Lane.Int32, ref min, ref max);
        }

        if (double.IsNaN(min!.Value) || double.IsInfinity(min.Value) || double.IsNaN(max!.Value) || double.IsInfinity(max.Value) || min > max)
            Report(diagnostics, Diagnostics.InvalidDomain, location, name, min.Value.ToString(), max!.Value.ToString());

        // ---- operators ------------------------------------------------------------------
        var laneKind = isBinary ? "binary" : lane == Lane.Int32 ? "integer" : "real";
        var mutation = ParseOperator(property, true, isBinary, lane, laneKind, compilation, location, diagnostics);
        var crossover = ParseOperator(property, false, isBinary, lane, laneKind, compilation, location, diagnostics);

        if (CountErrors(diagnostics) > errorsBefore) return null;

        bool scalar = element.SpecialType is SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Int32;
        return new GeneModel(
            name,
            SyntaxFacts.GetText(property.DeclaredAccessibility),
            shape,
            property.SetMethod is not null,
            property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            element.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            scalar,
            lane,
            length,
            isBinary ? bits : scalarsPerItem * length,
            min.Value,
            max.Value,
            gray,
            mutation,
            crossover);
    }

    private static OpModel ParseOperator(
        IPropertySymbol property, bool mutation, bool isBinary, Lane lane, string laneKind,
        Compilation compilation, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        OpModel? result = null;
        foreach (var attr in property.GetAttributes())
        {
            if (!Operators.TryGetValue(FullName(attr.AttributeClass) ?? "", out var op) || op.IsMutation != mutation) continue;

            if (result is not null)
            {
                Report(diagnostics, Diagnostics.MultipleOperators, location, property.Name, mutation ? "mutation" : "crossover");
                continue;
            }

            if (!IsApplicable(op.Kind, isBinary, lane))
            {
                Report(diagnostics, Diagnostics.OperatorNotApplicable, location, attr.AttributeClass!.Name, laneKind, property.Name);
                continue;
            }

            double parameter = attr.ConstructorArguments.Length > 0 ? ToDouble(attr.ConstructorArguments[0]) : op.DefaultParameter;
            string? custom = null;
            if (op.Kind is OpKind.CustomMutation or OpKind.CustomCrossover)
            {
                var operatorType = attr.AttributeClass!.TypeArguments[0];
                var laneType = compilation.GetSpecialType(LaneSpecialType(lane));
                var iface = compilation.GetTypeByMetadataName(mutation ? "GA.IMutation`1" : "GA.ICrossover`1")?.Construct(laneType);
                if (iface is null || !operatorType.AllInterfaces.Contains(iface, SymbolEqualityComparer.Default))
                {
                    Report(diagnostics, Diagnostics.InvalidCustomOperator, location, operatorType.ToDisplayString(), property.Name,
                        iface?.ToDisplayString() ?? (mutation ? "GA.IMutation<T>" : "GA.ICrossover<T>"));
                    continue;
                }
                custom = operatorType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            }

            bool validParameter = op.Kind switch
            {
                OpKind.Gaussian => parameter > 0,
                OpKind.Creep => parameter >= 1,
                OpKind.Blend or OpKind.Sbx => parameter >= 0,
                _ => true,
            };
            if (!validParameter)
            {
                Report(diagnostics, Diagnostics.InvalidGeneShape, location, property.Name,
                    $"invalid parameter {parameter} for operator '{attr.AttributeClass!.Name}'");
                continue;
            }

            result = new OpModel(op.Kind, parameter, custom);
        }

        if (result is not null) return result;

        // defaults
        if (isBinary) return mutation ? new OpModel(OpKind.BitFlip, 0, null, true) : new OpModel(OpKind.Uniform, 0, null, true);
        if (lane == Lane.Int32) return mutation ? new OpModel(OpKind.RandomReset, 0, null, true) : new OpModel(OpKind.Uniform, 0, null, true);
        return mutation ? new OpModel(OpKind.Gaussian, 0.1, null, true) : new OpModel(OpKind.Blend, 0.5, null, true);
    }

    private static bool IsApplicable(OpKind kind, bool isBinary, Lane lane)
    {
        if (isBinary) return kind is OpKind.Uniform or OpKind.SinglePoint or OpKind.TwoPoint;
        if (lane == Lane.Int32)
            return kind is OpKind.RandomReset or OpKind.Creep or OpKind.CustomMutation
                or OpKind.Uniform or OpKind.SinglePoint or OpKind.TwoPoint or OpKind.Arithmetic or OpKind.CustomCrossover;
        return kind != OpKind.Creep && kind != OpKind.BitFlip;
    }

    private static FitnessModel? ParseFitness(INamedTypeSymbol owner, IMethodSymbol method, bool onProblem, List<DiagnosticInfo> diagnostics)
    {
        var location = LocationInfo.From(method.Locations.FirstOrDefault());
        int errorsBefore = CountErrors(diagnostics);

        if (method.IsStatic)
            Report(diagnostics, Diagnostics.InvalidFitnessSignature, location, method.Name, "must be an instance method");
        if (method.IsGenericMethod)
            Report(diagnostics, Diagnostics.InvalidFitnessSignature, location, method.Name, "cannot be generic");
        if (method.ReturnsByRef || method.ReturnsByRefReadonly ||
            method.ReturnType.SpecialType is not (SpecialType.System_Single or SpecialType.System_Double))
            Report(diagnostics, Diagnostics.InvalidFitnessSignature, location, method.Name, "must return float or double");

        string? genomeType = null;
        string prefix = "";
        if (onProblem)
        {
            if (method.Parameters.Length != 1 || !HasAttribute(method.Parameters[0].Type, GenomeAttribute))
            {
                Report(diagnostics, Diagnostics.FitnessParameterNotGenome, location, method.Name);
            }
            else
            {
                var p = method.Parameters[0];
                if (p.RefKind is RefKind.Ref or RefKind.Out)
                    Report(diagnostics, Diagnostics.InvalidFitnessSignature, location, method.Name, "must take the genome by value or 'in'");
                genomeType = p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                prefix = p.RefKind is RefKind.In or RefKind.RefReadOnlyParameter ? "in " : "";
            }
        }
        else if (method.Parameters.Length > 0)
        {
            Report(diagnostics, Diagnostics.FitnessOnGenomeWithParameters, location, method.Name);
        }

        if (CountErrors(diagnostics) > errorsBefore) return null;

        if (!onProblem && !method.IsReadOnly && !owner.IsReadOnly)
            Report(diagnostics, Diagnostics.FitnessNotReadOnly, location, method.Name);

        var attr = method.GetAttributes().First(a => FullName(a.AttributeClass) == FitnessAttribute);
        bool minimize = attr.ConstructorArguments.Length == 1 && Convert.ToInt32(attr.ConstructorArguments[0].Value) == 1;

        return new FitnessModel(method.Name, genomeType, prefix, minimize, method.ReturnType.SpecialType == SpecialType.System_Double);
    }

    private static OptionsModel? ParseOptions(IMethodSymbol method, bool onProblem, List<DiagnosticInfo> diagnostics)
    {
        var location = LocationInfo.From(method.Locations.FirstOrDefault());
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
        var attr = method.GetAttributes().First(a => FullName(a.AttributeClass) == OptionsAttribute);
        if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is ITypeSymbol target)
        {
            if (!onProblem)
                Report(diagnostics, Diagnostics.InvalidOptionsMethod, location, method.Name, "on a genome cannot target another genome; remove the typeof argument");
            genomeType = target.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }

        if (CountErrors(diagnostics) > errorsBefore) return null;
        return new OptionsModel(method.Name, genomeType, takesDefaults);
    }

    private static string TypeShortName(string fullyQualified)
    {
        int dot = fullyQualified.LastIndexOf('.');
        return (dot < 0 ? fullyQualified : fullyQualified.Substring(dot + 1)).Replace("global::", "");
    }

    // ---- helpers ----------------------------------------------------------------------------

    private static bool IsStubCandidate(IPropertySymbol property) =>
        !property.IsStatic && property.IsPartialDefinition && property.PartialImplementationPart is null &&
        (HasAttribute(property, GeneAttribute) || HasAttribute(property, BinaryGeneAttribute));

    private static StubModel Stub(IPropertySymbol property) => new(
        property.Name,
        SyntaxFacts.GetText(property.DeclaredAccessibility),
        property.ReturnsByRefReadonly ? "ref readonly " : property.ReturnsByRef ? "ref " : "",
        property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
        property.SetMethod is not null);

    private static void ResolveDomain(bool isInteger, ref double? min, ref double? max)
    {
        min ??= isInteger ? -100 : -1;
        max ??= isInteger ? 100 : 1;
        if (isInteger)
        {
            min = Math.Ceiling(min.Value);
            max = Math.Floor(max.Value);
        }
    }

    private static int BitsFor(ulong range)
    {
        int bits = 1;
        while (bits < 64 && (range >> bits) != 0) bits++;
        return bits;
    }

    private static bool TryScalarLane(ITypeSymbol type, out Lane lane)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_Single: lane = Lane.Single; return true;
            case SpecialType.System_Double: lane = Lane.Double; return true;
            case SpecialType.System_Int32: lane = Lane.Int32; return true;
            default: lane = default; return false;
        }
    }

    /// <summary>A struct is a valid gene item when all of its fields (recursively) share one scalar type.</summary>
    private static bool TryFlatten(ITypeSymbol type, int depth, out Lane lane, out int count)
    {
        count = 1;
        if (TryScalarLane(type, out lane)) return true;
        count = 0;
        if (depth > 8 || type.TypeKind != TypeKind.Struct || type.IsRefLikeType || type.SpecialType != SpecialType.None)
            return false;

        Lane? common = null;
        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst) continue;
            if (!TryFlatten(field.Type, depth + 1, out var fieldLane, out int fieldCount)) return false;
            if (common is not null && common != fieldLane) return false;
            common = fieldLane;
            count += fieldCount;
        }
        if (common is null) return false;
        lane = common.Value;
        return true;
    }

    private static SpecialType LaneSpecialType(Lane lane) => lane switch
    {
        Lane.Single => SpecialType.System_Single,
        Lane.Double => SpecialType.System_Double,
        Lane.Int32 => SpecialType.System_Int32,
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

    private static bool HasAttribute(ISymbol symbol, string fullName) =>
        symbol.GetAttributes().Any(a => FullName(a.AttributeClass) == fullName);

    private static string? FullName(INamedTypeSymbol? type)
    {
        if (type is null) return null;
        var ns = type.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace ? type.MetadataName : ns.ToDisplayString() + "." + type.MetadataName;
    }

    private static double ToDouble(TypedConstant constant) =>
        constant.Value is null ? 0 : Convert.ToDouble(constant.Value, System.Globalization.CultureInfo.InvariantCulture);

    private static int CountErrors(List<DiagnosticInfo> diagnostics) =>
        diagnostics.Count(d => d.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    private static void Report(List<DiagnosticInfo> diagnostics, DiagnosticDescriptor descriptor, LocationInfo? location, params string[] args) =>
        diagnostics.Add(new DiagnosticInfo(descriptor, location, args));
}
