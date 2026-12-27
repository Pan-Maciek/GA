using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using static GA.Generators.Layout;
using static GA.Generators.Text;

namespace GA.Generators;

internal static partial class Emitter
{
    private static string RecordSummary(List<Placed> placed, int bitCount, int words, List<PlacedNested> nested, int recordSize)
    {
        var parts = new List<string>();
        if (bitCount > 0) parts.Add($"{Plural(bitCount, "bit")} in {Plural(words, "ulong")} at byte 0");
        foreach (var p in placed.Where(p => !p.InBits && !p.IsRuntime).OrderBy(p => p.Offset))
            parts.Add(p.IsVariable ? $"{p.Gene.Name} at byte {p.Offset} (its length at byte {p.LengthOffset})" : $"{p.Gene.Name} at byte {p.Offset}");
        foreach (var n in nested)
            parts.Add(n.IsVariable ? $"nested {n.Nested.Name} at byte {n.Offset} ({n.Size} bytes, its length first)" : $"nested {n.Nested.Name} at byte {n.Offset} ({n.Size} bytes)");
        var runtime = placed.Where(p => p.IsRuntime).ToList();
        if (runtime.Count > 0)
            return $"{string.Join(", ", parts.DefaultIfEmpty("nothing"))} in bytes [0, {recordSize}); then the genes sized at run time ({string.Join(", ", runtime.Select(p => p.Gene.Name))}), " +
                   "placed by the Shape, whose RecordSize is the size of the whole record.";
        return parts.Count == 0 ? "Empty record." : $"{string.Join(", ", parts)}; {recordSize} bytes in all (padded to a multiple of 8).";
    }

    // ---- documentation --------------------------------------------------------------------

    private static void EmitLayoutComment(
        CodeWriter w, GenomeModel model, List<Placed> placed, List<PlacedNested> nested, int bitCount, int words, OptionsHeuristic heuristic, int ownSize)
    {
        var rows = placed.SelectMany(p => p.IsVariable
            ? new[] { new[] { $"bytes [{p.LengthOffset}, {p.LengthOffset + 4})", p.Gene.Name + " length", $"int, the current length of {p.Gene.Name}" }, new[] { p.Where, p.Gene.Name, TypeText(p) } }
            : new[] { new[] { p.Where, p.Gene.Name, TypeText(p) } }).ToList();
        // A table whose columns are as wide as their widest cell.
        void Table(string[] header, List<string[]> cells)
        {
            var widths = Enumerable.Range(0, header.Length)
                .Select(i => Math.Max(header[i].Length, cells.Select(r => r[i].Length).DefaultIfEmpty(0).Max()))
                .ToArray();
            foreach (var row in cells.Prepend(header))
                w.Line("//   " + string.Join("   ", row.Select((c, i) => c.PadRight(widths[i]))).TrimEnd());
        }

        w.Line("// -----------------------------------------------------------------------------");
        w.Line($"// Genome layout of {model.Name} (one individual):");
        w.Line("//");
        Table(["Where", "Gene", "Type"], rows);
        if (nested.Count > 0)
        {
            // The nested genomes follow the own genes (bytes [0, ownSize)), one contiguous block of child records each.
            w.Line("//");
            w.Line($"//   Nested genomes follow the own genes (bytes [0, {ownSize}) of the record), each a block of child records:");
            Table(["Block", "Gene", "Type"], nested.Select(n => new[] { "bytes " + n.Range, n.Nested.Name, NestedTypeText(n) }).ToList());
        }
        w.Line("//");
        int Scalars(Storage storage) => placed.Where(p => p.Gene.Storage == storage && !p.IsRuntime).Sum(p => p.Gene.Count);
        // The other integer types are listed only when used.
        string others = string.Concat(new[] { Storage.SByte, Storage.Byte, Storage.Int16, Storage.UInt16, Storage.UInt32, Storage.Int64, Storage.UInt64 }
            .Where(s => Scalars(s) > 0).Select(s => $"{Scalars(s)} {s.Keyword()}, "));
        w.Line($"//   Totals: {Scalars(Storage.Single)} float, {Scalars(Storage.Double)} double, {Scalars(Storage.Int32)} int, {others}" +
               $"{bitCount} bits ({Plural(words, "ulong word")}) = {heuristic.Units} mutable units.");
        if (nested.Count > 0)
            w.Line($"//   The units above and the recommended options include the nested genomes, each counted once per child.");
        if (model.IsSized)
        {
            var runtime = placed.Where(p => p.IsRuntime).ToList();
            w.Line($"//   Sized at run time: {string.Join(", ", runtime.Select(p => $"{p.Gene.Name} ({p.LengthText} items)"))}. They follow");
            w.Line($"//   everything else, from byte {placed.FirstOrDefault(p => p.TailOffset is not null)?.TailOffset}, and are not in the totals above; Shape works out");
            w.Line("//   their offsets, the record size, the mutable units and the recommended options from the lengths.");
        }
        else
            w.Line($"//   Recommended options: {heuristic.Summary}.");
        w.Line(model.Fitness is { } f
            ? $"//   Fitness: {f.MethodName}(), {(f.Minimize ? "minimized" : "maximized")}; GeneticAlgorithm.Create<{model.Name}>() uses it."
            : $"//   Fitness: supplied by [Problem] classes with a [Fitness] method taking {model.Name}.");
        w.Line("// -----------------------------------------------------------------------------");
    }

    private static void EmitGeneDocs(CodeWriter w, Placed p, string defaultRate, string? randomMethod)
    {
        var g = p.Gene;
        var lines = new List<(string Key, string Value)>
        {
            ("Gene", $"{g.Kind.Label()}, {TypeText(p)}"),
            ("Storage", $"{p.Where}"),
        };
        if (g.Kind == GeneKind.Enum)
        {
            lines.Add(("Encoding", $"{g.Count}-bit index into the {Plural(g.EnumMembers.Length, "declared value")}; only valid indices are ever written"));
            lines.Add(("Values", Domain(p)));
            lines.Add(("Initial", "uniform random declared value"));
        }
        else if (g.Kind == GeneKind.Permutation)
        {
            lines.Add(("Encoding", $"permutation of 0..{p.LastIndexText} stored as ints; every operator keeps each value exactly once"));
            lines.Add(("Initial", "uniformly random permutation (Fisher-Yates)"));
            lines.Add(("Complexity", $"{p.LengthText} decision variables, 1 mutable unit"));
        }
        else
        {
            if (g.Kind == GeneKind.Binary)
            {
                double codes = Math.Pow(2, g.Count), range = g.Domain.Max - g.Domain.Min;
                string resolution = Number(g.IsInteger ? Math.Max(1, (range + 1) / codes) : range / (codes - 1));
                lines.Add(("Encoding", $"{g.Count}-bit fixed point{(g.Gray ? ", Gray-coded" : "")}; step ≈ {resolution}"));
            }
            if (g.Kind == GeneKind.Bool) lines.Add(("Encoding", "1 bit per flag"));
            lines.Add(("Domain", g.Kind == GeneKind.Binary || g.Count == 1 && !g.Runtime ? Domain(p) : $"{Domain(p)} for every scalar"));
            lines.Add(("Initial", g.RandomMethod is not null ? $"every item from {ShortCall(g.RandomMethod)}" : g.Kind == GeneKind.Binary ? "uniform random bits" : "uniform random in the domain"));
            if (g.IsSequenceMutated)
                lines.Add(("Complexity", $"{p.CountText} decision variables, 1 mutable unit (the gene is mutated as a whole)"));
        }
        if (g.Variable is { } variable)
        {
            lines.Insert(2, ("Length", $"variable, {variable.Min} to {p.LengthText} items; the current length is an int at byte {p.LengthOffset}"));
            lines.Insert(3, ("", $"room for {p.LengthText} items; those past the length are always zero"));
            int initial = lines.FindIndex(l => l.Item1 == "Initial");
            lines[initial] = ("Initial", $"length uniform in [{variable.Min}, {p.LengthText}], then {lines[initial].Item2}");
        }
        if (randomMethod is not null) // the genome's [Random] method constructs all genes
            lines[lines.FindIndex(l => l.Item1 == "Initial")] = ("Initial", $"written by the genome's [Random] method {randomMethod}");
        lines.Add(("Mutation", MutationText(p, brief: false)));
        lines.Add(("", g.Kind switch
        {
            _ when g.IsSequenceMutated => $"at most once per gene, with probability = mutation rate (default {defaultRate}); moves whole items",
            _ when g.ResetsItems => $"each item independently, with probability = mutation rate × {g.PerItem} (default {defaultRate} per scalar)",
            GeneKind.Enum => $"each enum gene with probability = mutation rate (default {defaultRate})",
            GeneKind.Binary or GeneKind.Bool => "each bit independently, with probability = mutation rate",
            _ => $"each scalar independently, with probability = mutation rate (default {defaultRate})",
        }));
        if (g.MutationRateFactor != 1)
            lines.Add(("", g.MutationRateFactor == 0
                ? NeverMutated
                : $"MutationRateFactor = {Number(g.MutationRateFactor)}: effective rate = min(1, mutation rate × {Number(g.MutationRateFactor)})"));
        if (g.IsSequenceMutated && g.Kind != GeneKind.Permutation)
            lines.Add(("", g.IsVariable() ? "only rearranges existing values: new values come from crossover, length mutation and initialisation"
                : "only rearranges existing values: new values come from crossover and initialisation"));
        if (g.Variable is { } lengths) lines.Add(("Length", LengthMutationText(lengths, g.MutationRateFactor, brief: false)));
        lines.Add(("Crossover", CrossoverText(p, brief: false)));
        if (g.Mutation.IsDefault || g.Crossover.IsDefault)
            lines.Add(("", g.IsVariable() ? $"defaults for variable-length {g.Kind.Label()} genes; override with an operator attribute"
                : $"defaults for {g.Kind.Label()} genes; override with an operator attribute"));

        var paragraphs = new List<string> { "Generated view into the genome's flat storage: reads and writes go straight to the population arrays." };
        if (g.Runtime)
            paragraphs.Add($"Sized at run time: {(g.IsVariable() ? "its MaxLength" : "its length")} is <c>Shape.{p.ShapeLength}</c>, given by the problem's <c>[Shape]</c> method. The gene follows all genes of constant size in the record, so their offsets stay constants.");
        if (g.Variable is { } v)
            paragraphs.Add($"Variable length: the span holds {v.Min} to {p.LengthText} items, and its <c>Length</c> is the current length. Change it with <c>{Parser.SetLengthName(g.Name)}</c>, which clears dropped items; new items start as zero bytes, so write them. Items past the length stay zero, so copies and duplicate checks see equal genes as equal.");
        WriteRemarks(w, paragraphs, lines);
    }

    private const string NeverMutated = "MutationRateFactor = 0: never mutated (crossover still applies)";

    /// <summary>The remarks of a gene accessor: its paragraphs (XML already), then a key/value block.</summary>
    private static void WriteRemarks(CodeWriter w, List<string> paragraphs, List<(string Key, string Value)> lines)
    {
        w.Line("/// <remarks>");
        foreach (var paragraph in paragraphs)
            w.Line($"/// <para>{paragraph}</para>");
        w.Line("/// <code>");
        foreach (var (key, value) in lines)
            w.Line($"/// {key.PadRight(10)} {Xml(value)}");
        w.Line("/// </code>");
        w.Line("/// </remarks>");
    }

    private static string NestedTypeText(PlacedNested n)
    {
        if (n.Nested.Struct is { } item)
        {
            string type = ShortName(item.Type);
            if (n.Nested.Variable is { } v)
                return $"span of {v.Min}..{v.Max} × {type} (variable; {n.Nested.ChildRecordSize} bytes each, after an int length)";
            return n.Nested.IsSpan ? $"span of {n.Nested.Length} × {type} ({n.Nested.ChildRecordSize} bytes each)" : $"{type} ({n.Nested.ChildRecordSize} bytes)";
        }
        string child = ShortName(n.Nested.ChildType);
        return n.Nested.IsSpan
            ? $"GenomeSpan<{child}>, {n.Nested.Length} × {child} ({n.Nested.ChildRecordSize} bytes each, {n.Size} in all)"
            : $"{child} ({n.Size} bytes)";
    }

    private static string NestedWhere(PlacedNested n) => $"bytes {n.Range}";

    private static void EmitNestedDocs(CodeWriter w, PlacedNested n, string defaultRate)
    {
        var g = n.Nested;
        string child = ShortName(g.Struct?.Type ?? g.ChildType);
        int variables = g.Child.Variables * g.Length, units = g.Child.Units * g.Length;
        var lines = new List<(string Key, string Value)>
        {
            ("Gene", $"{g.Label()}, {NestedTypeText(n)}"),
            ("Storage", $"{NestedWhere(n)} of the record"),
            ("Complexity", $"{variables} decision variables, {units} mutable units (counted once per child)"),
            ("Operators", g.Struct is { ResetsItems: true } reset ? $"mutation replaces whole items with new ones from {ShortCall(reset.RandomMethod!)}, each with probability = mutation rate × {g.Child.Units}; the mutations below are not used, the crossovers are:" : g.Struct is not null ? "each field of an item is bred on its own:" : $"Randomize, Mutate and Crossover call {child}'s own generated ones on {(g.IsSpan ? "each child" : "the child")}, so its per-gene operators and rate factors apply"),
        };
        if (g.MutationRateFactor != 1)
            lines.Add(("", g.MutationRateFactor == 0
                ? NeverMutated
                : $"MutationRateFactor = {Number(g.MutationRateFactor)}: {child} is mutated with rate min(1, mutation rate × {Number(g.MutationRateFactor)}) (default {defaultRate})"));
        if (g.Variable is { } v)
        {
            lines.Insert(2, ("Length", $"variable, {v.Min} to {v.Max} items; the current length is an int at byte {n.Offset}, the items follow at byte {n.ItemsOffset}"));
            lines.Add(("Length", LengthMutationText(v, g.MutationRateFactor, brief: false)));
            lines.Add(("Crossover", $"cut-and-splice of whole items: a prefix of parent A, then a suffix of parent B cut at a point that keeps the length in [{v.Min}, {v.Max}]"));
        }
        if (g.Struct is { } item)
            for (int i = 0; i < item.Fields.Length; i++)
            {
                var f = new Placed(item.Fields[i], item.Offsets[i]);
                lines.Add(("", $"{f.Gene.Name}: {Domain(f)}, {MutationText(f, brief: true)}, {CrossoverText(f, brief: true)}"));
            }
        var paragraphs = new List<string> { $"A view into the parent's record: {(g.IsSpan ? "each child" : "the child")} reads and writes the parent's own bytes, nothing is copied." };
        if (g.Variable is { } variable)
            paragraphs.Add($"Variable length: the span holds {variable.Min} to {variable.Max} items, and its <c>Length</c> is the current length. Change it with <c>{Parser.SetLengthName(g.Name)}</c>, which clears dropped items; new items start as zero bytes, so write them. Items past the length stay zero.");
        WriteRemarks(w, paragraphs, lines);
    }

    private static void EmitNestedAccessor(CodeWriter w, PlacedNested n)
    {
        var g = n.Nested;
        var a = g.Accessors;
        string get = g.IsSpan
            ? $"new global::GA.GenomeSpan<{g.ChildType}>(ref {Unsafe}.Add(ref this.__data, {n.Offset}), {g.Length})"
            : n.View("this");
        string? set = null;
        string type = g.PropertyType;
        if (g.Struct is { } item)
        {
            string reference = $"this.__Ref<{item.Type}>({n.Offset})";
            (type, get) = item.Shape switch
            {
                GeneShape.Span => (type, ItemsOf(n, item, "this")),
                GeneShape.Ref => ("ref " + item.Type, "ref " + reference),
                GeneShape.RefReadOnly => ("ref readonly " + item.Type, "ref " + reference),
                _ => (type, reference),
            };
            if (item.Shape == GeneShape.Value) set = $"{reference} = value";
        }
        w.Line($"{a.Modifiers} {type} {Escaped(g.Name)}");
        w.Open();
        if (a.GetModifiers is not null) w.Line(Accessor(a.GetModifiers, "get", get));
        if (a.HasSetter && set is not null) w.Line(Accessor(a.SetModifiers, a.SetKeyword!, set));
        w.Close();
    }

    /// <summary>A statement (one line) running <paramref name="call"/> on the child, or on each child of a span in a loop.</summary>
    /// <remarks>A variable-length gene loops over the live items of <paramref name="instance"/>.</remarks>
    private static string NestedCall(PlacedNested n, Func<string?, string> call, string instance = "genome") =>
        n.Nested.IsSpan ? $"for (int i = 0; i < {n.ItemCount(instance)}; i++) {call("i")}" : call(null);

    private static void EmitNestedCall(CodeWriter w, PlacedNested n, Func<string?, string> call) => w.Line(NestedCall(n, call));

    private static string TypeText(Placed p)
    {
        var g = p.Gene;
        string element = TypeName(g.ElementType);
        int perItem = p.InBits ? 0 : g.PerItem;
        string span = g.PropertyType.StartsWith("global::System.ReadOnlySpan<", StringComparison.Ordinal) ? "ReadOnlySpan" : "Span";
        string items = g.ElementIsScalar || p.InBits || g.Kind == GeneKind.EnumSpan ? "" : $" ({perItem} {p.Scalar}s each)";
        return g.Shape switch
        {
            GeneShape.Span when g.Kind == GeneKind.Permutation => $"{span}<int>, permutation of 0..{p.LastIndexText} (D = {p.LengthText}, U = 1)",
            GeneShape.Span when g.Variable is { } v => $"{span}<{element}>, {v.Min}..{p.LengthText} × {element}{items} (variable{(g.IsSequenceMutated ? $", U = {(v.MutatesLength ? 2 : 1)}" : "")})",
            GeneShape.Span when g.IsSequenceMutated => $"{span}<{element}>, {p.LengthText} × {element}{items} (U = 1)",
            GeneShape.Span => $"{span}<{element}>, {p.LengthText} × {element}{items}",
            GeneShape.BitSet => $"BitSet, {Plural(g.Count, "flag")}",
            _ when g.Kind == GeneKind.Bool => "bool (1 bit)",
            GeneShape.Ref => $"ref {element}{items}",
            GeneShape.RefReadOnly => $"ref readonly {element}{items}",
            _ when g.Kind == GeneKind.Enum => $"{element} ({Plural(g.EnumMembers.Length, "value")}, {Plural(g.Count, "bit")})",
            _ when g.Kind == GeneKind.Binary => $"{element} ({g.Count} bits)",
            _ => element + items,
        };
    }

    private static string Plural(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    private static string Domain(Placed p) => p.Gene.Kind is GeneKind.Enum or GeneKind.EnumSpan
        ? "{ " + string.Join(", ", p.Gene.EnumMembers.Select(MemberName)) + " }"
        : p.Gene.Kind == GeneKind.Bool ? "{ false, true }"
        : p.Gene.Kind == GeneKind.Permutation ? $"permutations of 0..{p.LastIndexText}"
        : p.Gene.IsInteger ? $"[{Text.Integer(p.Gene.Domain.IntegerMin)}, {Text.Integer(p.Gene.Domain.IntegerMax)}]"
        : $"[{Number(p.Gene.Domain.Min)}, {Number(p.Gene.Domain.Max)}]";

    private static string MemberName(string fullyQualified) => ShortName(fullyQualified).TrimStart('@');

    private static string MutationText(Placed p, bool brief)
    {
        var mix = p.Gene.Mutation.Mix.AsArray();
        if (mix.Length == 0) return MutationText(p, p.Gene.Mutation, brief);
        var shares = MixShares(mix);
        return "one of: " + string.Join(brief ? ", " : "; ", mix.Select((m, i) => $"{MutationText(p, m, brief)} ({Number(Math.Round(100 * shares[i], 1))}%)"));
    }

    /// <summary>The probability of each mutation of a weighted mix: its share of the total weight.</summary>
    private static double[] MixShares(OpModel[] mix)
    {
        // Relative to the largest weight, so that the sum cannot overflow.
        double largest = mix.Max(m => m.Weight), sum = mix.Sum(m => m.Weight / largest);
        return mix.Select(m => m.Weight / largest / sum).ToArray();
    }

    private static string MutationText(Placed p, OpModel op, bool brief)
    {
        double range = p.Gene.Domain.Max - p.Gene.Domain.Min;
        return op.Kind switch
        {
            OpKind.Gaussian => brief
                ? $"Gaussian σ = {Number(op.Parameter * range)}"
                : $"Gaussian: x += N(0, σ), σ = {Number(op.Parameter)} × (max − min) = {Number(op.Parameter * range)}, clamped to the domain",
            OpKind.Polynomial => brief
                ? $"polynomial (η = {Number(op.Parameter)})"
                : $"polynomial (η = {Number(op.Parameter)}): larger η keeps the value closer; the step never leaves the domain",
            OpKind.RandomReset when p.Gene.Kind is GeneKind.Enum or GeneKind.EnumSpan => brief ? "random reset" : "random reset: x = a different declared value, chosen uniformly",
            OpKind.RandomReset when p.Gene.ResetsItems => brief ? "random reset of whole items" : $"random reset: a whole new item from {ShortCall(p.Gene.RandomMethod!)}",
            OpKind.RandomReset => brief ? "random reset" : "random reset: x = uniform random value from the domain",
            OpKind.Creep => brief
                ? $"creep ±{Number(op.Parameter)}"
                : $"creep: x += ±U{{1..{Number(op.Parameter)}}}, clamped to the domain",
            OpKind.BitFlip => "bit flip",
            OpKind.Inversion => brief ? "inversion" : "inversion: reverse the items between two distinct random positions",
            OpKind.Swap => brief ? "swap" : "swap: exchange the items at two distinct random positions",
            OpKind.Insertion => brief ? "insertion" : "insertion: move one item to another random position, shifting those in between",
            OpKind.Scramble => brief ? "scramble" : "scramble: shuffle the items between two distinct random positions (may leave them unchanged by chance)",
            OpKind.Displacement => brief ? "displacement" : "displacement: move a random section of items to another place",
            OpKind.OrOpt => brief ? "Or-opt" : "Or-opt: move one to three neighbouring items to another place, reversed half of the time",
            OpKind.CustomMutation => $"custom {TypeName(op.CustomType!)}.Mutate",
            _ => op.Kind.ToString(),
        };
    }

    /// <summary>The length mutation of a variable-length gene.</summary>
    private static string LengthMutationText(VariableLength v, double factor, bool brief)
    {
        double insert = Math.Min(1, v.Insert * factor), delete = Math.Min(1, v.Delete * factor);
        if (insert == 0 && delete == 0) return "never changed by mutation";
        return brief
            ? $"length insert {Number(insert)} / delete {Number(delete)}"
            : $"insert a random item with p = {Number(insert)}, then delete one with p = {Number(delete)}, per child (not scaled by the mutation rate)";
    }

    private static string CrossoverText(Placed p, bool brief)
    {
        if (p.Gene.Variable is { } v)
        {
            if (p.Gene.Crossover.Kind == OpKind.SinglePoint)
                return brief ? "cut-and-splice"
                    : $"cut-and-splice: a prefix of parent A, then a suffix of parent B cut at a point that keeps the length in [{v.Min}, {p.LengthText}]; items move whole";
            var fixedGene = p with { Gene = p.Gene with { Variable = null } };
            return brief ? $"{CrossoverText(fixedGene, brief: true)} over the common prefix"
                : $"length and the items past the shorter parent from a random parent; over the common prefix {CrossoverText(fixedGene, brief: false)}";
        }
        var op = p.Gene.Crossover;
        string unit = p.InBits ? "bit" : "scalar";
        // Struct items: whole items by default, single scalars with PerScalar = true. Scalar items need no remark.
        bool structItems = !p.InBits && !p.Gene.ElementIsScalar && op.Kind is OpKind.Uniform or OpKind.SinglePoint or OpKind.TwoPoint;
        bool atomic = structItems && !op.PerScalar;
        string itemName = TypeName(p.Gene.ElementType);
        string mode = !structItems ? "" : atomic ? ", per item" : ", per scalar";
        return op.Kind switch
        {
            OpKind.Uniform when p.Gene.Kind == GeneKind.Enum => brief ? "uniform" : "uniform: the whole value taken from a random parent",
            OpKind.Uniform when structItems => brief
                ? $"uniform{mode}"
                : atomic ? $"uniform: each whole item ({itemName}) taken from a random parent, never mixing its scalars"
                         : "uniform per scalar: each scalar taken from a random parent, so an item can mix both parents",
            OpKind.Uniform => brief ? "uniform" : $"uniform: each {unit} taken from a random parent",
            OpKind.SinglePoint => brief
                ? $"single point{mode}"
                : "single point: prefix from parent A, suffix from parent B (" +
                  (!structItems ? "cut inside this gene" : atomic ? "cut between items" : "per scalar: the cut may fall inside an item") + ")",
            OpKind.TwoPoint => brief
                ? $"two point{mode}"
                : "two point: middle section from parent B, the rest from parent A" +
                  (!structItems ? "" : atomic ? " (cuts between items)" : " (per scalar: cuts may fall inside an item)"),
            OpKind.Arithmetic => brief
                ? "arithmetic"
                : $"arithmetic: child = t·a + (1 − t)·b with one t ~ U(0, 1) for the whole gene{(p.Gene.IsInteger ? ", rounded" : "")}",
            OpKind.Blend => brief
                ? $"BLX-α (α = {Number(op.Parameter)})"
                : $"BLX-α (α = {Number(op.Parameter)}): child ~ U[lo − α·d, hi + α·d] per scalar, clamped to the domain",
            OpKind.Sbx => brief
                ? $"SBX (η = {Number(op.Parameter)})"
                : $"simulated binary (η = {Number(op.Parameter)}): larger η keeps children closer to the parents",
            OpKind.OrderX => brief ? "order (OX1)" : "order crossover (OX1): a random section of parent A stays in place, the other values follow in the order of parent B",
            OpKind.Pmx => brief ? "PMX" : "partially mapped (PMX): a random section of parent A stays in place, other positions take parent B's value, mapped through the section's pairs on a clash",
            OpKind.CycleX => brief ? "cycle (CX)" : "cycle (CX): whole cycles of positions taken alternately from the parents, the first from a random one",
            OpKind.PositionX => brief ? "position-based (POS)" : "position-based (POS): each position keeps parent A's value with probability 1/2, the other values follow in the order of parent B",
            OpKind.AlternatingX => brief ? "alternating position (AP)" : "alternating position (AP): the parents' values in turn, skipping those already taken",
            OpKind.EdgeX => brief ? "edge recombination (ERX)" : "edge recombination (ERX): a closed tour built from neighbours in the parents, those in both parents first",
            OpKind.CustomCrossover => $"custom {TypeName(op.CustomType!)}.Crossover",
            _ => op.Kind.ToString(),
        };
    }
}
