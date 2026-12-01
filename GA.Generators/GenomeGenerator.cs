using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GA.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class GenomeGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Parse returns null for the second and later annotated partial declarations of one type,
        // so every type is generated (and its hint name added) exactly once.
        // Diagnostics are reported apart from the generated source: their locations move with every edit
        // above the type, which must not re-run the emitter when the generated text cannot change.
        var genomes = context.SyntaxProvider.ForAttributeWithMetadataName(
                Parser.GenomeAttribute,
                predicate: static (node, _) => node is TypeDeclarationSyntax,
                transform: static (ctx, ct) => Parser.Parse(ctx, ct))
            .Where(static model => model is not null)
            .Select(static (model, _) => model!);

        context.RegisterSourceOutput(genomes.Select(static (model, _) => model.Diagnostics), Report);
        context.RegisterSourceOutput(genomes.Select(static (model, _) => model with { Diagnostics = default }), static (spc, model) =>
        {
            // A genome that is not a ref partial struct cannot get a generated part at all.
            if (!model.Fatal)
                spc.AddSource(model.HintName, Emitter.Emit(model));
        });

        var problems = context.SyntaxProvider.ForAttributeWithMetadataName(
                Parser.ProblemAttribute,
                predicate: static (node, _) => node is TypeDeclarationSyntax,
                transform: static (ctx, ct) => Parser.ParseProblem(ctx, ct))
            .Where(static model => model is not null)
            .Select(static (model, _) => model!);

        context.RegisterSourceOutput(problems.Select(static (model, _) => model.Diagnostics), Report);
        context.RegisterSourceOutput(problems.Select(static (model, _) => model with { Diagnostics = default }), static (spc, model) =>
        {
            if (model.Fitness.Length > 0)
                spc.AddSource(model.HintName, Emitter.EmitProblem(model));
        });
    }

    private static void Report(SourceProductionContext spc, EquatableArray<DiagnosticInfo> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
            spc.ReportDiagnostic(diagnostic.ToDiagnostic());
    }
}
