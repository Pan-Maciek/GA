using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static GA.Generators.Text;

namespace GA.Generators;

/// <summary>
/// The members of a genome with genes sized at run time (<c>[Gene(Length = Gene.Runtime)]</c>): its views carry a nested
/// <c>Shape</c>, which takes the runtime lengths, places those genes after all others and derives the record size, gene
/// count, layout hash and recommended options from them. Every other gene keeps its constant offset.
/// </summary>
internal static partial class Emitter
{
    private static void EmitSizedMembers(CodeWriter w, string name, bool hasNested)
    {
        w.Block($$"""

            /// <summary>Not a constant for this genome: see <see cref="Shape"/>.<see cref="global::GA.GenomeShape.RecommendedOptions"/>.</summary>
            public static global::GA.GaOptions RecommendedOptions => throw new global::System.InvalidOperationException("{{name}} has genes sized at run time: its recommended options are {{name}}.Shape.RecommendedOptions.");

            // The engine asks for a Shape and creates the views with it.
            static bool global::GA.IGenome<{{name}}>.IsSized => true;

            static global::System.Type? global::GA.IGenome<{{name}}>.ShapeType => typeof(Shape);

            /// <summary>Throws: a view of this genome needs the shape its record was laid out by.</summary>
            {{Never}}
            public static {{name}} Create(ref byte record) => throw new global::System.InvalidOperationException("{{name}} has genes sized at run time: a view needs its Shape.");

            /// <summary>Creates a view over one individual's record, laid out by <paramref name="shape"/> (a <see cref="Shape"/>). Nothing is copied.</summary>
            {{Never}}
            public static {{name}} Create(ref byte record, global::GA.GenomeShape? shape) => new {{name}}(ref record, {{Unsafe}}.As<Shape>(shape)!);

            /// <summary>Copies every gene to <paramref name="destination"/>{{(hasNested ? ", including those of nested genomes" : "")}}, which must have the same shape.</summary>
            public readonly void CopyTo({{name}} destination)
            {
                if (destination.__shape.RecordSize != this.__shape.RecordSize)
                    throw new global::System.ArgumentException("The destination has another shape.", nameof(destination));
                {{MemoryMarshal}}.CreateReadOnlySpan(ref this.__data, this.__shape.RecordSize).CopyTo({{MemoryMarshal}}.CreateSpan(ref destination.__data, this.__shape.RecordSize));
            }

            static void global::GA.IGenome<{{name}}>.Copy({{name}} source, {{name}} destination) => source.CopyTo(destination);
            """);
    }

    /// <summary>
    /// DefaultProblem and CreateProblem of a genome with genes sized at run time that declares its own [Fitness] method. The
    /// problem holds the shape; DefaultProblem has none, so an engine created from it reports how to pass one.
    /// </summary>
    private static void EmitSizedDefaultProblem(CodeWriter w, GenomeModel model, FitnessModel fitness)
    {
        string name = model.Name, signature = $"{fitness.MethodName}()";
        w.Block($$"""

            /// <summary>Problem that scores this genome with its own <c>{{signature}}</c> method, without a shape.</summary>
            /// <remarks>{{Xml(name)}} has genes sized at run time, so an engine needs a shape: use <c>GeneticAlgorithm.Create&lt;{{Xml(name)}}&gt;(shape)</c> or <see cref="CreateProblem"/>.</remarks>
            public static global::GA.IProblem<{{name}}> DefaultProblem => DefaultProblemImpl.Instance;

            /// <summary>Problem that scores this genome with its own <c>{{signature}}</c> method, with the lengths in <paramref name="shape"/> (a <see cref="Shape"/>).</summary>
            /// <remarks>Used by <c>GeneticAlgorithm.Create&lt;{{Xml(name)}}&gt;(shape)</c>; pass it to <c>GeneticAlgorithm.Resume</c> to continue such a run.</remarks>
            public static global::GA.IProblem<{{name}}> CreateProblem(global::GA.GenomeShape shape)
                => new DefaultProblemImpl(shape as Shape ?? throw new global::System.ArgumentException("{{name}} needs a {{name}}.Shape.", nameof(shape)));

            /// <summary>Wraps <c>{{signature}}</c> as a <see cref="global::GA.IProblem{TGenome}"/>.</summary>
            private sealed class DefaultProblemImpl(Shape? shape) : global::GA.IProblem<{{name}}>
            """);
        w.Open();
        w.Block($$"""
            public static readonly DefaultProblemImpl Instance = new(null);

            /// <summary>The shape given to <see cref="CreateProblem"/>.</summary>
            public global::GA.GenomeShape? CreateShape() => shape ?? throw new global::System.InvalidOperationException("{{name}} has genes sized at run time: create the engine with GeneticAlgorithm.Create<{{name}}>(new {{name}}.Shape(...)).");

            """);
        var (expr, doc) = OptionsCall(model.Options, name, receiver: name, shapeDefaults: "this.CreateShape()!.RecommendedOptions");
        EmitProblemMembers(w, name, fitness, receiver: null, signature, expr, doc, sized: true);
        w.Close();
    }

    /// <summary>The name of a Shape constructor parameter: <c>orderLength</c> for the Shape property <c>OrderLength</c>.</summary>
    private static string Parameter(string property) => char.ToLowerInvariant(property[0]) + property.Substring(1);

    private static void EmitShape(CodeWriter w, GenomeModel model, List<Placed> placed, List<PlacedNested> nested, int fixedSize, OptionsHeuristic heuristic)
    {
        var runtime = placed.Where(p => p.IsRuntime).ToList();
        var tail = Layout.RuntimeTail(model.Genes).Select(i => placed[i]).ToList();
        string name = model.Name;

        w.Line();
        w.Line($"/// <summary>The lengths of the genes of <see cref=\"{name}\"/> that are sized at run time, and the record layout that follows from them.</summary>");
        w.Line("/// <remarks>");
        w.Line($"/// A problem's <c>[Shape]</c> method returns one; the engine lays out the population by it and every view of {Xml(name)} carries it.");
        w.Line($"/// These genes follow all the others in the record (from byte {fixedSize}), largest scalar first, so the other genes keep constant offsets.");
        w.Line("/// Immutable, and safe to share between engines.");
        w.Line("/// </remarks>");
        w.Line("public sealed class Shape : global::GA.GenomeShape");
        w.Open();

        // ---- constructor ----
        foreach (var p in runtime)
        {
            string what = p.IsVariable
                ? $"The most items <see cref=\"{name}.{p.Gene.Name}\"/> can hold (its MaxLength), at least {System.Math.Max(1, p.Gene.Variable!.Min)}."
                : $"The number of items of <see cref=\"{name}.{p.Gene.Name}\"/>, at least 1.";
            w.Line($"/// <param name=\"{Parameter(p.ShapeLength)}\">{what}</param>");
        }
        w.Line("/// <exception cref=\"global::System.ArgumentOutOfRangeException\">A length is out of range, or the record would be larger than 1 GiB.</exception>");
        w.Line($"public Shape({string.Join(", ", runtime.Select(p => "int " + Parameter(p.ShapeLength)))})");
        w.Open();
        foreach (var p in runtime)
        {
            int min = p.IsVariable ? System.Math.Max(1, p.Gene.Variable!.Min) : 1;
            string parameter = Parameter(p.ShapeLength);
            w.Line($"{p.ShapeLength} = CheckLength({parameter}, {min}, nameof({parameter}));");
        }
        var structGenes = placed.Where(p => !p.Gene.ElementIsScalar && !p.InBits).GroupBy(p => p.Gene.ElementType).Select(g => g.First()).ToList();
        EmitLayoutChecks(w, structGenes, nested);

        w.Line($"// The genes sized at run time follow everything else (bytes [0, {fixedSize})), largest scalar first.");
        w.Line($"long offset = {fixedSize};");
        foreach (var p in tail)
        {
            if (p.TailOffset is null) w.Line($"{p.ShapeOffset} = (int)offset;");
            w.Line($"offset += (long){p.ShapeLength} * {p.PerItem * p.Gene.Storage.Size()}; // {p.Gene.Name}: {p.PerItem * p.Gene.Storage.Size()} bytes per item");
        }

        // The counts are linear in the lengths: a constant part (every other gene) plus so much per item of each runtime gene.
        var withoutRuntime = model.Genes.Select(g => g.Runtime ? g with { Count = 0, Length = 0 } : g).ToList();
        var constant = OptionsHeuristic.Compute(withoutRuntime, model.Nested);
        var perItem = runtime.Select(p =>
        {
            var one = OptionsHeuristic.Compute([p.Gene with { Count = p.PerItem, Length = 1 }]);
            var none = OptionsHeuristic.Compute([p.Gene with { Count = 0, Length = 0 }]);
            return (p.ShapeLength, Variables: one.Variables - none.Variables, Units: one.Units - none.Units, Blend: one.BlendScalars - none.BlendScalars);
        }).ToList();
        string Sum(int c, IEnumerable<(string Length, int K)> terms) =>
            string.Join(" + ", new[] { c.ToString(CultureInfo.InvariantCulture) + "L" }
                .Concat(terms.Where(t => t.K != 0).Select(t => t.K == 1 ? $"{t.Length}" : $"{t.K}L * {t.Length}")));
        w.Line("// Complexity, as for a genome whose lengths are these constants: D decision variables, U mutable units, B scalars bred by BLX.");
        w.Line($"long variables = {Sum(constant.Variables, perItem.Select(t => (t.ShapeLength, t.Variables)))};");
        w.Line($"long units = {Sum(constant.Units, perItem.Select(t => (t.ShapeLength, t.Units)))};");
        w.Line($"long blend = {Sum(constant.BlendScalars, perItem.Select(t => (t.ShapeLength, t.Blend)))};");
        bool whole = heuristic.PermutationGenes + heuristic.SequenceGenes > 0;
        w.Line($"ulong hash = global::GA.GenomeLayout.Of<{name}>();");
        foreach (var p in runtime) w.Line($"hash = global::GA.GenomeLayout.Combine(hash, (ulong){p.ShapeLength});");
        w.Line($"Initialize(offset, units, hash, Recommend(variables, units, blend, wholeGenes: {Bool(whole)}));");
        w.Close();

        // ---- members ----
        foreach (var p in runtime)
        {
            w.Line();
            w.Line(p.IsVariable
                ? $"/// <summary>The most items <see cref=\"{name}.{p.Gene.Name}\"/> can hold.</summary>"
                : $"/// <summary>The number of items of <see cref=\"{name}.{p.Gene.Name}\"/>.</summary>");
            w.Line($"public int {p.ShapeLength} {{ get; }}");
        }
        foreach (var p in tail.Where(p => p.TailOffset is null))
        {
            w.Line();
            w.Line($"// Byte offset of {p.Gene.Name} in the record.");
            w.Line(Never);
            w.Line($"internal readonly int {p.ShapeOffset};");
        }
        w.Close();
    }
}
