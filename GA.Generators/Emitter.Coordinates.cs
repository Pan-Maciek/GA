using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static GA.Generators.Text;

namespace GA.Generators;

/// <summary>
/// The members of a genome made of real numbers only: a flat list of coordinates in [0, 1], scaled by each gene's domain, for
/// engines that see a solution as a point (<c>CmaEs</c>).
/// </summary>
internal static partial class Emitter
{
    /// <summary>Whether the genome gets <c>IRealGenome</c>: every gene, also of its nested genomes, is a real of a fixed or runtime length.</summary>
    internal static bool IsReal(EquatableArray<GeneModel> genes, EquatableArray<NestedModel> nested) =>
        genes.Length + nested.Length > 0
        && genes.All(IsRealGene)
        && nested.All(n => n.Variable is null && (n.Struct is { } item ? item.Fields.All(IsRealGene) : n.ChildIsReal));

    private static bool IsRealGene(GeneModel gene) => gene.Kind == GeneKind.Real && gene.Variable is null;

    private static void EmitRealInterface(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested, bool sized)
    {
        // The JIT folds the counts of nested genomes, which the parent asks the child for.
        long own = placed.Where(p => !p.IsRuntime).Sum(p => (long)p.Gene.Count)
            + nested.Where(n => n.Nested.Struct is not null).Sum(n => (long)n.Nested.Length * n.Nested.Struct!.Fields.Sum(f => f.Count));
        var terms = new List<string>();
        if (own > 0) terms.Add(own.ToString(CultureInfo.InvariantCulture));
        foreach (var p in placed.Where(p => p.IsRuntime))
            terms.Add((p.PerItem == 1 ? "" : $"{p.PerItem} * ") + $"{Unsafe}.As<Shape>(shape)!.{p.ShapeLength}");
        foreach (var n in nested.Where(n => n.Nested.Struct is null))
            terms.Add($"{n.Nested.Length} * {n.Nested.ChildType}.__CoordinateCount(null)");
        string count = string.Join(" + ", terms);
        w.Block($$"""

            {{Never}}
            internal static int __CoordinateCount(global::GA.GenomeShape? shape) => {{(sized ? $"checked({count})" : count)}};

            static int global::GA.IRealGenome<{{name}}>.CoordinateCount(global::GA.GenomeShape? shape) => __CoordinateCount(shape);

            static void global::GA.IRealGenome<{{name}}>.GetCoordinates({{name}} genome, global::System.Span<double> coordinates) => __GetCoordinates(genome, coordinates);

            static void global::GA.IRealGenome<{{name}}>.SetCoordinates({{name}} genome, global::System.ReadOnlySpan<double> coordinates) => __SetCoordinates(genome, coordinates);
            """);
        EmitCoordinates(w, name, placed, nested);
    }

    /// <summary>The two methods that copy between the genes and their coordinates; each returns the coordinates it did not use.</summary>
    private static void EmitCoordinates(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested)
    {
        foreach (var (method, span) in new[] { ("Get", "Span"), ("Set", "ReadOnlySpan") })
        {
            w.Line();
            w.Line(method == "Get"
                ? "// Writes every gene as a coordinate in [0, 1] of its domain and returns the rest of the span."
                : "// Sets every gene from its coordinate in [0, 1] and returns the rest of the span.");
            w.Line(Never);
            w.Line($"internal static global::System.{span}<double> __{method}Coordinates({name} genome, global::System.{span}<double> coordinates)");
            w.Open();
            foreach (var p in placed)
                w.Line($"coordinates = global::GA.RealCoordinates.{method}<{p.Scalar}>({p.ScalarsOf("genome")}, {Bounds(p.Gene)}, coordinates); // {p.Gene.Name}");
            foreach (var n in nested)
            {
                string Call(string? index) => $"coordinates = {n.Nested.ChildType}.__{method}Coordinates({n.View("genome", index)}, coordinates); // {n.Nested.Name}";
                if (n.Nested.IsSpan)
                {
                    w.Line($"for (int i = 0; i < {n.Nested.Length}; i++)");
                    w.Line("    " + Call("i"));
                }
                else
                {
                    w.Line(Call(null));
                }
            }
            w.Line("return coordinates;");
            w.Close();
        }
    }
}
