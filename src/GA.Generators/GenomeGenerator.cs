using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GA.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class GenomeGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var genomes = context.SyntaxProvider.ForAttributeWithMetadataName(
            Parser.GenomeAttribute,
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (ctx, ct) => Parser.Parse(ctx, ct));

        context.RegisterSourceOutput(genomes, static (spc, model) =>
        {
            foreach (var diagnostic in model.Diagnostics)
                spc.ReportDiagnostic(diagnostic.ToDiagnostic());

            // A genome that is not a ref partial struct cannot get a generated part at all.
            if (model.HasErrors && model.Genes.Length == 0 && model.Stubs.Length == 0)
                return;

            spc.AddSource(model.HintName, Emitter.Emit(model));
        });

        var problems = context.SyntaxProvider.ForAttributeWithMetadataName(
            Parser.ProblemAttribute,
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (ctx, ct) => Parser.ParseProblem(ctx, ct));

        context.RegisterSourceOutput(problems, static (spc, model) =>
        {
            foreach (var diagnostic in model.Diagnostics)
                spc.ReportDiagnostic(diagnostic.ToDiagnostic());

            if (model.Fitness.Length > 0)
                spc.AddSource(model.HintName, Emitter.EmitProblem(model));
        });
    }
}
