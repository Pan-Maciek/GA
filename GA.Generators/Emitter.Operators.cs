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
    /// <summary>All the room of a variable-length struct gene.</summary>
    private static string NestedCapacity(PlacedNested n, string instance) =>
        $"{instance}.__Span<{n.Nested.Struct!.Type}>({n.ItemsOffset}, {n.Nested.Length})";

    /// <summary>Picks a uniform length in [MinLength, MaxLength] and clears the items past it.</summary>
    /// <param name="runtimeMax">MaxLength as an expression, for a gene sized at run time; null for a constant one.</param>
    private static string RandomLength(VariableLength v, string capacity, string length, string? runtimeMax = null) =>
        $"{{ int length = {v.Min} + rng.NextInt({(runtimeMax is null ? (v.Max - v.Min + 1).ToString(CultureInfo.InvariantCulture) : (v.Min == 1 ? runtimeMax : v.Min == 0 ? $"{runtimeMax} + 1" : $"{runtimeMax} - {v.Min - 1}"))}); {capacity}.Slice(length).Clear(); {length} = length; }}";

    private static void EmitRandomize(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested, string? randomMethod = null, bool isItemView = false)
    {
        w.Block($$"""

            /// <summary>{{(randomMethod is null ? "Initialises every gene with uniform random values from its domain." : $"Constructs the genome with its [Random] method <c>{randomMethod}</c>.")}}</summary>
            {{Never}}
            """);
        if (isItemView) w.Line(AggressiveInlining);
        w.Line($"public static void Randomize({name} genome, ref global::GA.Rng rng)");
        w.Open();
        if (randomMethod is not null)
        {
            w.Line("// Nothing is randomized before: the method writes every gene.");
            w.Line($"genome.{randomMethod}(ref rng);");
            w.Close();
            return;
        }
        GroupBitRuns(placed, static p => p.Gene.Kind is GeneKind.Binary or GeneKind.Bool, static (_, _) => true, out var randRuns, out var randCovered);
        GroupByteRuns(
            placed,
            static p => p.Gene.RandomMethod is null && p.Gene.Kind is GeneKind.Real or GeneKind.Integer,
            static (first, p) => first.Gene.Kind == p.Gene.Kind && first.Scalar == p.Scalar && Bounds(first.Gene) == Bounds(p.Gene),
            out var scalarRandRuns,
            out var scalarRandCovered);
        foreach (var p in placed)
        {
            if (randCovered.Contains(p) || scalarRandCovered.Contains(p)) continue;
            if (randRuns.TryGetValue(p, out var run) && run.Count > 1)
            {
                int offset = run[0].Offset, count = run.Sum(x => x.Gene.Count);
                w.Line($"// {string.Join(", ", run.Select(x => x.Gene.Name))}: bits [{offset}, {offset + count}), uniform random bits.");
                w.Line($"global::GA.BitOperators.Randomize(genome.__bits, {offset}, {count}, ref rng);");
                continue;
            }
            if (scalarRandRuns.TryGetValue(p, out var srun) && srun.Count > 1)
            {
                int offset = srun[0].Offset, count = srun.Sum(x => x.Gene.Count);
                string t = srun[0].Scalar;
                long endByte = offset + (long)count * srun[0].Gene.Storage.Size();
                w.Line($"// {string.Join(", ", srun.Select(x => x.Gene.Name))}: bytes [{offset}, {endByte}), uniform in {Domain(srun[0])}.");
                w.Line($"global::GA.{Family(srun[0].Gene)}.RandomUniform<{t}>(genome.__Span<{t}>({offset}, {count}), {Bounds(srun[0].Gene)}, ref rng);");
                continue;
            }
            if (p.Gene.Variable is { } v)
            {
                w.Line($"// {p.Gene.Name}: length at byte {p.LengthOffset}, uniform in [{v.Min}, {p.LengthText}]; the items past it stay zero.");
                w.Statements(RandomLength(v, p.CapacityOf("genome"), p.LengthOf("genome"), p.RuntimeMaxOf("genome")));
            }
            w.Line(p.Gene.RandomMethod is not null ? $"// {p.Gene.Name}: {p.Where}, every item from {ShortCall(p.Gene.RandomMethod)}."
                : p.Gene.Kind == GeneKind.Permutation
                ? $"// {p.Gene.Name}: {p.Where}, random permutation of 0..{p.LastIndexText} (Fisher-Yates)."
                : $"// {p.Gene.Name}: {p.Where}, {(p.Gene.Kind == GeneKind.Binary ? "uniform random bits, decoded to" : "uniform in")} {Domain(p)}.");
            w.Line(RandomizeCall(p));
        }
        foreach (var n in nested)
        {
            if (n.Nested.Variable is { } v)
            {
                w.Line($"// {n.Nested.Name}: length at byte {n.Offset}, uniform in [{v.Min}, {v.Max}]; the items past it stay zero.");
                w.Statements(RandomLength(v, NestedCapacity(n, "genome"), n.LengthOf("genome")));
            }
            if (n.Nested.Struct is { RandomMethod: { } random } item)
            {
                w.Line($"// {n.Nested.Name}: {NestedWhere(n)}, {n.Nested.Label()}: every item from {ShortCall(random)}.");
                w.Statements($"{{ var __rng = rng; foreach (ref {item.Type} item in {ItemsOf(n, item)}) item = {random}(ref __rng); rng = __rng; }}");
                continue;
            }
            w.Line($"// {n.Nested.Name}: {NestedWhere(n)}, {n.Nested.Label()}: its own Randomize.");
            if (n.Nested.IsSpan)
                w.Statements($"{{ var __rng = rng; {NestedCall(n, i => $"{n.Nested.ChildType}.Randomize({n.View("genome", i)}, ref __rng);")} rng = __rng; }}");
            else
                EmitNestedCall(w, n, i => $"{n.Nested.ChildType}.Randomize({n.View("genome", i)}, ref rng);");
        }
        w.Close();
    }

    /// <summary>The items of a struct gene with its own fields, as a span of the struct.</summary>
    private static string ItemsOf(PlacedNested n, StructItemModel item, string instance = "genome") =>
        $"{instance}.__Span<{item.Type}>({n.ItemsOffset}, {n.ItemCount(instance)})";

    /// <summary><c>Point.Create</c> for <c>global::Demo.Point.Create</c>.</summary>
    private static string ShortCall(string method)
    {
        int dot = method.LastIndexOf('.');
        return ShortName(method.Substring(0, dot)) + method.Substring(dot);
    }

    /// <summary>
    /// Replaces each item with probability <paramref name="rateOrSkip"/>, which the caller scales by the units of an item so
    /// that as many units are mutated on average as one by one. With a skip, only the replaced items cost random numbers.
    /// </summary>
    private static string ResetItems(string items, string type, string method, string rateOrSkip, bool usesSkip) => usesSkip
        ? $"{{ var items = {items}; for (int i = {rateOrSkip}.Next(ref rng); i < items.Length; i += 1 + {rateOrSkip}.Next(ref rng)) items[i] = {method}(ref rng); }}"
        : $"foreach (ref {type} item in {items}) if (rng.NextDouble() < {rateOrSkip}) item = {method}(ref rng);";

    private static void EmitCrossover(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested, bool isItemView = false)
    {
        w.Block($$"""

            /// <summary>Writes a child of <paramref name="a"/> and <paramref name="b"/> into <paramref name="child"/>, gene by gene.</summary>
            {{Never}}
            """);
        if (isItemView) w.Line(AggressiveInlining);
        w.Line($"public static void Crossover({name} a, {name} b, {name} child, ref global::GA.Rng rng)");
        w.Open();
        var bitWords = UniformBitWords(placed);
        var inBitWord = new HashSet<Placed>(bitWords.Values.SelectMany(genes => genes), PlacedByReference.Instance);
        GroupBitRuns(placed, p => p.Gene.Kind is GeneKind.Binary or GeneKind.Bool && p.Gene.Crossover.Kind == OpKind.Uniform && !inBitWord.Contains(p), static (_, _) => true, out var crossRuns, out var crossCovered);
        GroupByteRuns(
            placed,
            static p => UniformElementSize(p) > 0,
            static (first, p) => UniformElementSize(first) == UniformElementSize(p),
            out var uniformRuns,
            out var uniformCovered);
        GroupByteRuns(
            placed,
            static p => p.Gene.Kind == GeneKind.Real && p.Gene.Crossover.Kind is OpKind.Blend or OpKind.Sbx,
            static (first, p) => first.Gene.Crossover.Kind == p.Gene.Crossover.Kind
                && first.Scalar == p.Scalar
                && Bounds(first.Gene) == Bounds(p.Gene)
                && Literal(first.Gene.Crossover.Parameter, first.Scalar) == Literal(p.Gene.Crossover.Parameter, p.Scalar),
            out var realCrossRuns,
            out var realCrossCovered);
        foreach (var p in placed)
        {
            if (crossCovered.Contains(p) || uniformCovered.Contains(p) || realCrossCovered.Contains(p)) continue;
            if (inBitWord.Contains(p))
            {
                if (bitWords.TryGetValue(p, out var genes)) EmitUniformBitWord(w, placed, genes);
                continue;
            }
            if (crossRuns.TryGetValue(p, out var run) && run.Count > 1)
            {
                int offset = run[0].Offset, count = run.Sum(x => x.Gene.Count);
                w.Line($"// {string.Join(", ", run.Select(x => x.Gene.Name))}: bits [{offset}, {offset + count}), uniform.");
                w.Line($"global::GA.BitOperators.Uniform(a.__bits, b.__bits, child.__bits, {offset}, {count}, ref rng);");
                continue;
            }
            if (uniformRuns.TryGetValue(p, out var urun) && urun.Count > 1)
            {
                int offset = urun[0].Offset;
                int elemSize = UniformElementSize(urun[0]);
                int count = urun.Sum(UniformElementCount);
                long endByte = offset + (long)count * elemSize;
                bool sameScalar = urun.All(x => x.Gene.ElementIsScalar && x.Gene.Kind != GeneKind.EnumSpan && x.Scalar == urun[0].Scalar);
                string t = sameScalar ? urun[0].Scalar : elemSize switch { 1 => "byte", 2 => "ushort", 4 => "uint", _ => "ulong" };
                w.Line($"// {string.Join(", ", urun.Select(x => x.Gene.Name))}: bytes [{offset}, {endByte}), uniform.");
                w.Line($"global::GA.CrossoverOperators.Uniform<{t}>(a.__Span<{t}>({offset}, {count}), b.__Span<{t}>({offset}, {count}), child.__Span<{t}>({offset}, {count}), ref rng);");
                continue;
            }
            if (realCrossRuns.TryGetValue(p, out var rrun) && rrun.Count > 1)
            {
                int offset = rrun[0].Offset, count = rrun.Sum(x => x.Gene.Count);
                string t = rrun[0].Scalar;
                long endByte = offset + (long)count * rrun[0].Gene.Storage.Size();
                string opName = rrun[0].Gene.Crossover.Kind == OpKind.Sbx ? "Sbx" : "Blend";
                w.Line($"// {string.Join(", ", rrun.Select(x => x.Gene.Name))}: bytes [{offset}, {endByte}), {CrossoverText(rrun[0], brief: true)}.");
                w.Line($"global::GA.RealOperators.{opName}<{t}>(a.__Span<{t}>({offset}, {count}), b.__Span<{t}>({offset}, {count}), child.__Span<{t}>({offset}, {count}), {Bounds(rrun[0].Gene)}, {Literal(rrun[0].Gene.Crossover.Parameter, t)}, ref rng);");
                continue;
            }
            w.Line($"// {p.Gene.Name}: {p.Where}, {CrossoverText(p, brief: true)}.");
            w.Statements(CrossoverCall(p));
        }
        foreach (var n in nested)
        {
            if (n.Nested is { Variable: { } v, Struct: { } item })
            {
                w.Line($"// {n.Nested.Name}: {NestedWhere(n)}, {n.Nested.Label()}: cut-and-splice of whole items, length in [{v.Min}, {v.Max}].");
                w.Line($"{n.LengthOf("child")} = global::GA.VariableLengthOperators.CutAndSplice<{item.Type}>({ItemsOf(n, item, "a")}, {ItemsOf(n, item, "b")}, {NestedCapacity(n, "child")}, {v.Min}, ref rng);");
                continue;
            }
            w.Line($"// {n.Nested.Name}: {NestedWhere(n)}, {n.Nested.Label()}: its own Crossover.");
            if (n.Nested.IsSpan)
                w.Statements($"{{ var __rng = rng; {NestedCall(n, i => $"{n.Nested.ChildType}.Crossover({n.View("a", i)}, {n.View("b", i)}, {n.View("child", i)}, ref __rng);")} rng = __rng; }}");
            else
                EmitNestedCall(w, n, i => $"{n.Nested.ChildType}.Crossover({n.View("a", i)}, {n.View("b", i)}, {n.View("child", i)}, ref rng);");
        }
        w.Close();
    }

    /// <summary>
    /// The bit genes with uniform crossover that lie within one word of the bit block, when an enum gene is among them (binary
    /// genes and flags alone are a run for BitOperators.Uniform). Keyed by the first gene of each group.
    /// </summary>
    private static Dictionary<Placed, List<Placed>> UniformBitWords(List<Placed> placed)
    {
        var words = new Dictionary<Placed, List<Placed>>(PlacedByReference.Instance);
        foreach (var word in placed
            .Where(p => p.InBits && p.Gene.Shape != GeneShape.BitSet && p.Gene.Crossover.Kind == OpKind.Uniform && p.Offset >> 6 == (p.Offset + p.Gene.Count - 1) >> 6)
            .GroupBy(p => p.Offset >> 6))
        {
            var genes = word.ToList();
            if (genes.Count > 1 && genes.Any(p => p.Gene.Kind == GeneKind.Enum)) words[genes[0]] = genes;
        }
        return words;
    }

    /// <summary>
    /// Uniform crossover of all genes of a <see cref="UniformBitWords"/> group with one random word: a binary gene uses the
    /// random bits at its own place, an enum gene spreads the first of them over its width so that it moves as a whole.
    /// </summary>
    private static void EmitUniformBitWord(CodeWriter w, List<Placed> placed, List<Placed> genes)
    {
        static ulong Mask(Placed p) => (p.Gene.Count == 64 ? ~0UL : (1UL << p.Gene.Count) - 1) << (p.Offset & 63);
        static string Hex(ulong mask) => $"0x{mask:X}UL";
        int word = genes[0].Offset >> 6;
        ulong all = genes.Aggregate(0UL, (mask, p) => mask | Mask(p));
        ulong single = genes.Where(p => p.Gene.Kind != GeneKind.Enum || p.Gene.Count == 1).Aggregate(0UL, (mask, p) => mask | Mask(p));
        var terms = new List<string>();
        if (single != 0) terms.Add($"(pick & {Hex(single)})");
        foreach (var p in genes.Where(p => p.Gene.Kind == GeneKind.Enum && p.Gene.Count > 1))
            terms.Add($"((0UL - ((pick >> {p.Offset & 63}) & 1UL)) & {Hex(Mask(p))})");
        // Without other genes in the word its unused bits are 0 in both parents, so the whole word can be written.
        bool whole = placed.Where(p => p.InBits).All(p => genes.Contains(p, PlacedByReference.Instance) || p.Offset >> 6 > word || (p.Offset + p.Gene.Count - 1) >> 6 < word);

        w.Line($"// {string.Join(", ", genes.Select(p => p.Gene.Name))}: uniform with one random word, in which every enum gene uses a single bit.");
        w.Open();
        w.Line("ulong pick = rng.NextUInt64();");
        w.Line($"ulong fromA = {string.Join(" | ", terms)};");
        w.Line(whole
            ? $"child.__bits[{word}] = (a.__bits[{word}] & fromA) | (b.__bits[{word}] & ~fromA);"
            : $"child.__bits[{word}] = (child.__bits[{word}] & ~{Hex(all)}) | (a.__bits[{word}] & fromA) | (b.__bits[{word}] & {Hex(all)} & ~fromA);");
        w.Close();
    }

    /// <summary>The private view over one struct item, with the members of a genome that the parent calls.</summary>
    private static void EmitItemView(CodeWriter w, PlacedNested n)
    {
        var item = n.Nested.Struct!;
        string name = n.Nested.ChildType;
        var fields = item.Fields.Select((f, i) => new Placed(f, item.Offsets[i])).ToList();
        var none = new List<PlacedNested>();
        w.Block($$"""

            /// <summary>Breeds one {{Xml(ShortName(item.Type))}} of {{n.Nested.Name}} field by field.</summary>
            private readonly ref struct {{name}}
            """);
        w.Open();
        w.Block($$"""
            private readonly ref byte __data;

            private {{name}}(ref byte data) => this.__data = ref data;

            {{AggressiveInlining}}
            public static {{name}} Create(ref byte item) => new {{name}}(ref item);
            """);
        EmitReferenceHelpers(w);
        foreach (var f in fields.Where(f => f.Gene.Kind == GeneKind.EnumSpan)) EmitMembers(w, f);
        EmitRandomize(w, name, fields, none, isItemView: true);
        EmitMutate(w, name, fields, none);
        if (UsesMutateSpan(n.Nested))
            EmitMutateSpan(w, fields, n.Nested.ChildRecordSize, hidden: false);
        EmitCrossover(w, name, fields, none, isItemView: true);
        EmitDifferentialRecombine(w, name, fields, none, isItemView: true);
        if (fields.All(f => IsRealGene(f.Gene))) EmitCoordinates(w, name, fields, none);
        EmitOperatorTrampolines(w, fields);
        w.Close();
    }

    private static void EmitDifferentialRecombine(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested, bool isItemView = false)
    {
        bool dynamicUnits = placed.Any(p => p.IsVariable || p.IsRuntime)
            || nested.Any(n => n.IsVariable || n.Nested.Struct is null);

        if (!isItemView)
        {
            // Helper returning this genome's live DE coordinate count so parent genomes can pick one genome-wide forced index.
            w.Line();
            w.Line(Never);
            w.Line(AggressiveInlining);
            if (!dynamicUnits)
            {
                int fixedTotal = placed.Sum(DifferentialFixedUnits) + nested.Sum(DifferentialNestedFixedUnits);
                w.Line($"internal static int __DifferentialUnits({name} target) => {fixedTotal};");
            }
            else if (nested.Any(n => n.Nested.Struct is null && n.Nested.IsSpan))
            {
                w.Line($"internal static int __DifferentialUnits({name} target)");
                w.Open();
                var terms = placed.Select(DifferentialUnitsExpr)
                    .Concat(nested.Where(n => !(n.Nested.Struct is null && n.Nested.IsSpan)).Select(DifferentialNestedUnitsExpr)).ToList();
                w.Line($"int __total = {(terms.Count == 0 ? "0" : string.Join(" + ", terms))};");
                foreach (var n in nested.Where(n => n.Nested.Struct is null && n.Nested.IsSpan))
                    w.Line($"for (int i = 0; i < {n.Nested.Length}; i++) __total += {n.Nested.ChildType}.__DifferentialUnits({n.View("target", "i")});");
                w.Line("return __total;");
                w.Close();
            }
            else
            {
                var terms = placed.Select(DifferentialUnitsExpr).Concat(nested.Select(DifferentialNestedUnitsExpr)).ToList();
                w.Line($"internal static int __DifferentialUnits({name} target) => {(terms.Count == 0 ? "0" : string.Join(" + ", terms))};");
            }

            w.Block($$"""

                /// <summary>Writes a Differential Evolution trial of <paramref name="target"/>, <paramref name="baseDonor"/>, <paramref name="diffA"/> and <paramref name="diffB"/> into <paramref name="trial"/>.</summary>
                {{Never}}
                public static void DifferentialRecombine({{name}} target, {{name}} baseDonor, {{name}} diffA, {{name}} diffB, {{name}} trial, float scaleFactor, float crossoverRate, bool currentToBase, ref global::GA.Rng rng)
                """);
            w.Open();
            w.Line("var __rng = rng;");
            w.Line("int __totalUnits = __DifferentialUnits(target);");
            w.Line("int __forced = __totalUnits > 0 ? __rng.NextInt(__totalUnits) : -1;");
            w.Line("ulong __cr = global::GA.Rng.ChanceThreshold(crossoverRate);");
            w.Line("DifferentialRecombine(target, baseDonor, diffA, diffB, trial, scaleFactor, crossoverRate, __cr, currentToBase, __forced, ref __rng);");
            w.Line("rng = __rng;");
            w.Close();
        }

        w.Line();
        if (!isItemView) w.Line(Never);
        w.Line($"{(isItemView ? "public" : "internal")} static void DifferentialRecombine({name} target, {name} baseDonor, {name} diffA, {name} diffB, {name} trial, float scaleFactor, float crossoverRate, ulong __cr, bool currentToBase, int __forced, ref global::GA.Rng rng)");
        w.Open();

        // Neighbours with the same operator and domain are one call. The order of the genes doesn't matter to the forced unit,
        // as long as every unit is counted once.
        GroupByteRuns(
            placed,
            static p => p.Gene.Kind is GeneKind.Real or GeneKind.Integer,
            static (first, p) => first.Gene.Kind == p.Gene.Kind && first.Scalar == p.Scalar && Bounds(first.Gene) == Bounds(p.Gene),
            out var scalarRuns,
            out var scalarCovered);
        GroupBitRuns(placed, static p => p.Gene.Kind is GeneKind.Binary or GeneKind.Bool, static (_, _) => true, out var bitRuns, out var bitCovered);
        // Measured: a merged call only pays off once its vector path has enough scalars; below that the calls per gene are faster.
        foreach (var tooShort in scalarRuns.Where(r => r.Value.Sum(p => p.Gene.Count) < (r.Key.Gene.Storage == Storage.Single ? 8 : 16)).ToList())
        {
            scalarCovered.ExceptWith(tooShort.Value);
            scalarRuns.Remove(tooShort.Key);
        }
        placed = placed.Where(p => !scalarCovered.Contains(p) && !bitCovered.Contains(p)).ToList();
        List<Placed> RunOf(Placed p) =>
            scalarRuns.TryGetValue(p, out var scalars) ? scalars : bitRuns.TryGetValue(p, out var bits) ? bits : [p];

        int totalSteps = placed.Count + nested.Count;
        // Children of a GenomeSpan advance the cursor one by one, so they need it even when they are all there is.
        if (dynamicUnits && (totalSteps > 1 || nested.Any(n => n.Nested.IsSpan && n.Nested.Struct is null)))
            w.Line("int __cursor = 0;");

        int fixedCursor = 0;
        int stepIdx = 0;
        for (int idx = 0; idx < placed.Count; idx++, stepIdx++)
        {
            var p = placed[idx];
            bool isLast = stepIdx == totalSteps - 1;
            string forcedOffset = dynamicUnits
                ? (stepIdx == 0 ? "__forced" : "__forced - __cursor")
                : (fixedCursor == 0 ? "__forced" : $"__forced - {fixedCursor}");
            string forcedEq = dynamicUnits
                ? (stepIdx == 0 ? "__forced == 0" : "__forced == __cursor")
                : $"__forced == {fixedCursor}";

            var run = RunOf(p);
            if (run.Count > 1) EmitDifferentialRun(w, run, forcedOffset);
            else EmitDifferentialGene(w, p, forcedOffset, forcedEq);

            if (!isLast)
            {
                if (dynamicUnits)
                    w.Line($"__cursor += {(run.Count > 1 ? run.Sum(DifferentialFixedUnits).ToString(CultureInfo.InvariantCulture) : DifferentialUnitsExpr(p))};");
                else
                    fixedCursor += run.Sum(DifferentialFixedUnits);
            }
        }

        for (int ni = 0; ni < nested.Count; ni++, stepIdx++)
        {
            var n = nested[ni];
            bool isLast = stepIdx == totalSteps - 1;
            string baseForced = dynamicUnits
                ? (stepIdx == 0 ? "__forced" : "__forced - __cursor")
                : (fixedCursor == 0 ? "__forced" : $"__forced - {fixedCursor}");

            if (n.Nested is { Variable: { } v, Struct: { } item })
            {
                int perItem = item.Fields.Sum(DifferentialFixedUnitsOfGene);
                string tLen = n.LengthOf("target"), bLen = n.LengthOf("baseDonor"), aLen = n.LengthOf("diffA"), cLen = n.LengthOf("diffB"), uLen = n.LengthOf("trial");
                w.Line($"if ({tLen} == {bLen} && {tLen} == {aLen} && {tLen} == {cLen})");
                w.Open();
                w.Line($"int __len = {tLen};");
                w.Line($"{uLen} = __len;");
                w.Line($"{NestedCapacity(n, "trial")}.Slice(__len).Clear();");
                string itemForced = perItem == 1 ? $"({baseForced}) - i" : $"({baseForced}) - i * {perItem}";
                w.Line($"for (int i = 0; i < __len; i++) {n.Nested.ChildType}.DifferentialRecombine({n.View("target", "i")}, {n.View("baseDonor", "i")}, {n.View("diffA", "i")}, {n.View("diffB", "i")}, {n.View("trial", "i")}, scaleFactor, crossoverRate, __cr, currentToBase, {itemForced}, ref rng);");
                w.Close();
                w.Line("else");
                w.Open();
                w.Line($"{uLen} = global::GA.VariableLengthOperators.CutAndSplice<{item.Type}>({ItemsOf(n, item, "target")}, {ItemsOf(n, item, "baseDonor")}, {NestedCapacity(n, "trial")}, {v.Min}, ref rng);");
                w.Close();
            }
            else if (n.Nested.Struct is { } fixedItem)
            {
                int perItem = fixedItem.Fields.Sum(DifferentialFixedUnitsOfGene);
                if (n.Nested.IsSpan)
                {
                    string itemForced = perItem == 1 ? $"({baseForced}) - i" : $"({baseForced}) - i * {perItem}";
                    w.Line($"for (int i = 0; i < {n.Nested.Length}; i++) {n.Nested.ChildType}.DifferentialRecombine({n.View("target", "i")}, {n.View("baseDonor", "i")}, {n.View("diffA", "i")}, {n.View("diffB", "i")}, {n.View("trial", "i")}, scaleFactor, crossoverRate, __cr, currentToBase, {itemForced}, ref rng);");
                }
                else
                {
                    w.Line($"{n.Nested.ChildType}.DifferentialRecombine({n.View("target")}, {n.View("baseDonor")}, {n.View("diffA")}, {n.View("diffB")}, {n.View("trial")}, scaleFactor, crossoverRate, __cr, currentToBase, {baseForced}, ref rng);");
                }
            }
            else if (n.Nested.IsSpan)
            {
                w.Line($"for (int i = 0; i < {n.Nested.Length}; i++)");
                w.Open();
                w.Line($"var __t = {n.View("target", "i")};");
                w.Line($"{n.Nested.ChildType}.DifferentialRecombine(__t, {n.View("baseDonor", "i")}, {n.View("diffA", "i")}, {n.View("diffB", "i")}, {n.View("trial", "i")}, scaleFactor, crossoverRate, __cr, currentToBase, {(dynamicUnits ? "__forced - __cursor" : baseForced)}, ref rng);");
                if (dynamicUnits) w.Line($"__cursor += {n.Nested.ChildType}.__DifferentialUnits(__t);");
                w.Close();
                continue; // __cursor already advanced per child
            }
            else
            {
                w.Line($"{n.Nested.ChildType}.DifferentialRecombine({n.View("target")}, {n.View("baseDonor")}, {n.View("diffA")}, {n.View("diffB")}, {n.View("trial")}, scaleFactor, crossoverRate, __cr, currentToBase, {baseForced}, ref rng);");
            }

            if (!isLast)
            {
                if (dynamicUnits)
                    w.Line($"__cursor += {DifferentialNestedUnitsExpr(n)};");
                else
                    fixedCursor += DifferentialNestedFixedUnits(n);
            }
        }

        w.Close();
    }

    private static int DifferentialFixedUnitsOfGene(GeneModel g) => g.Kind switch
    {
        GeneKind.Enum or GeneKind.Permutation => 1,
        GeneKind.EnumSpan => g.Length,
        _ => g.Count,
    };

    private static int DifferentialFixedUnits(Placed p) => DifferentialFixedUnitsOfGene(p.Gene);

    private static int DifferentialNestedFixedUnits(PlacedNested n) =>
        n.Nested.Struct is { } item ? n.Nested.Length * item.Fields.Sum(DifferentialFixedUnitsOfGene) : 0;

    private static string DifferentialNestedUnitsExpr(PlacedNested n)
    {
        if (n.Nested.Struct is { } item)
        {
            int perItem = item.Fields.Sum(DifferentialFixedUnitsOfGene);
            if (n.IsVariable) return perItem == 1 ? n.LengthOf("target") : $"({n.LengthOf("target")} * {perItem})";
            return (n.Nested.Length * perItem).ToString(CultureInfo.InvariantCulture);
        }
        if (n.Nested.IsSpan)
            return $"({n.Nested.Length} * {n.Nested.ChildType}.__DifferentialUnits({n.View("target", "0")}))";
        return $"{n.Nested.ChildType}.__DifferentialUnits({n.View("target")})";
    }

    private static string DifferentialUnitsExpr(Placed p)
    {
        var g = p.Gene;
        if (g.Kind is GeneKind.Enum or GeneKind.Permutation) return "1";
        if (g.Kind == GeneKind.EnumSpan)
            return p.IsVariable ? p.LengthOf("target") : p.IsRuntime ? p.FullLengthOf("target") : g.Length.ToString(CultureInfo.InvariantCulture);
        if (p.IsVariable)
            return p.PerItem == 1 ? p.LengthOf("target") : $"({p.LengthOf("target")} * {p.PerItem})";
        if (p.IsRuntime)
            return p.PerItem == 1 ? p.FullLengthOf("target") : $"({p.FullLengthOf("target")} * {p.PerItem})";
        return g.Count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>One call for neighbouring scalar genes with the same type and domain, or for neighbouring bit genes.</summary>
    private static void EmitDifferentialRun(CodeWriter w, List<Placed> run, string forcedOffset)
    {
        var g = run[0].Gene;
        int offset = run[0].Offset, count = run.Sum(p => p.Gene.Count);
        string names = string.Join(", ", run.Select(p => p.Gene.Name));
        if (run[0].InBits)
        {
            w.Line($"// {names}: bits [{offset}, {offset + count}).");
            w.Line($"global::GA.BitOperators.Binomial(target.__bits, baseDonor.__bits, trial.__bits, {offset}, {count}, crossoverRate, {forcedOffset}, ref rng);");
            return;
        }
        string t = run[0].Scalar;
        string Span(string instance) => $"{instance}.__Span<{t}>({offset}, {count})";
        w.Line($"// {names}: bytes [{offset}, {offset + (long)count * g.Storage.Size()}).");
        w.Line($"global::GA.{Family(g)}.DifferentialTrial<{t}>({Span("target")}, {Span("baseDonor")}, {Span("diffA")}, {Span("diffB")}, {Span("trial")}, {Bounds(g)}, scaleFactor, crossoverRate, currentToBase, {forcedOffset}, ref rng);");
    }

    private static void EmitDifferentialGene(CodeWriter w, Placed p, string forcedOffset, string forcedEq)
    {
        var g = p.Gene;
        string t = p.Scalar;

        if (g.Variable is { } v)
        {
            string tLen = p.LengthOf("target"), bLen = p.LengthOf("baseDonor"), aLen = p.LengthOf("diffA"), cLen = p.LengthOf("diffB"), uLen = p.LengthOf("trial");
            w.Line($"if ({tLen} == {bLen} && {tLen} == {aLen} && {tLen} == {cLen})");
            w.Open();
            w.Line($"int __len = {tLen};");
            w.Line($"{uLen} = __len;");
            w.Line($"{p.CapacityOf("trial")}.Slice(__len).Clear();");
            if (g.Kind == GeneKind.EnumSpan)
                w.Line($"global::GA.EnumOperators.Binomial<{g.ElementType}>({p.ItemsOf("target", "__len")}, {p.ItemsOf("baseDonor", "__len")}, {p.ItemsOf("trial", "__len")}, crossoverRate, {forcedOffset}, ref rng);");
            else
                w.Line($"global::GA.{Family(g)}.DifferentialTrial<{t}>({p.ScalarsOf("target", "__len")}, {p.ScalarsOf("baseDonor", "__len")}, {p.ScalarsOf("diffA", "__len")}, {p.ScalarsOf("diffB", "__len")}, {p.ScalarsOf("trial", "__len")}, {Bounds(g)}, scaleFactor, crossoverRate, currentToBase, {forcedOffset}, ref rng);");
            w.Close();
            w.Line("else");
            w.Open();
            w.Line($"{uLen} = global::GA.VariableLengthOperators.CutAndSplice<{g.ElementType}>({p.ItemsOf("target")}, {p.ItemsOf("baseDonor")}, {p.CapacityOf("trial")}, {v.Min}, ref rng);");
            w.Close();
            return;
        }

        switch (g.Kind)
        {
            case GeneKind.Real:
            case GeneKind.Integer:
                if (g.Shape != GeneShape.Span && g.Count == 1 && !p.IsRuntime)
                {
                    w.Line($"trial.__Ref<{t}>({p.Offset}) = global::GA.{Family(g)}.DifferentialTrialSingle<{t}>(target.__Ref<{t}>({p.Offset}), baseDonor.__Ref<{t}>({p.Offset}), diffA.__Ref<{t}>({p.Offset}), diffB.__Ref<{t}>({p.Offset}), {Bounds(g)}, scaleFactor, __cr, currentToBase, {forcedEq}, ref rng);");
                }
                else
                {
                    w.Line($"global::GA.{Family(g)}.DifferentialTrial<{t}>({p.ScalarsOf("target")}, {p.ScalarsOf("baseDonor")}, {p.ScalarsOf("diffA")}, {p.ScalarsOf("diffB")}, {p.ScalarsOf("trial")}, {Bounds(g)}, scaleFactor, crossoverRate, currentToBase, {forcedOffset}, ref rng);");
                }
                break;

            case GeneKind.Binary:
            case GeneKind.Bool:
                w.Line($"global::GA.BitOperators.Binomial(target.__bits, baseDonor.__bits, trial.__bits, {p.Offset}, {g.Count}, crossoverRate, {forcedOffset}, ref rng);");
                break;

            case GeneKind.Enum:
                w.Line($"global::GA.EnumOperators.BinomialBits(target.__bits, baseDonor.__bits, trial.__bits, {p.Offset}, {g.Count}, __cr, {forcedEq}, ref rng);");
                break;

            case GeneKind.EnumSpan:
                w.Line($"global::GA.EnumOperators.Binomial<{g.ElementType}>({p.ItemsOf("target")}, {p.ItemsOf("baseDonor")}, {p.ItemsOf("trial")}, crossoverRate, {forcedOffset}, ref rng);");
                break;

            case GeneKind.Permutation:
            {
                string method = g.Crossover.Kind switch
                {
                    OpKind.Pmx => "PartiallyMappedCrossover",
                    OpKind.CycleX => "CycleCrossover",
                    OpKind.PositionX => "PositionBasedCrossover",
                    OpKind.AlternatingX => "AlternatingPositionCrossover",
                    OpKind.EdgeX => "EdgeRecombinationCrossover",
                    _ => "OrderCrossover",
                };
                w.Line($"if ({forcedEq} || rng.Chance(__cr)) global::GA.PermutationOperators.{method}({p.ScalarsOf("target")}, {p.ScalarsOf("baseDonor")}, {p.ScalarsOf("trial")}, ref rng);");
                w.Line($"else {p.ScalarsOf("target")}.CopyTo({p.ScalarsOf("trial")});");
                break;
            }
        }
    }

    internal static bool CanMutateStructSpan(IEnumerable<GeneModel> fields) =>
        !fields.Any(f => f.Mutation.Kind == OpKind.CustomMutation || f.IsSequenceMutated);

    /// <summary>
    /// Whether every mutable unit of the genome (a scalar, a bit, an enum gene, an enum item) is mutated on its own with the
    /// plain rate, so that a span of such genomes can be mutated with one skip over the units of all of them (MutateSpan).
    /// </summary>
    internal static bool CanMutateUnits(EquatableArray<GeneModel> genes, EquatableArray<NestedModel> nested) =>
        nested.Length == 0 && genes.Length > 0 && genes.All(g => g.MutationRateFactor == 1 && MutatesUnits(g));

    /// <summary>Whether each unit of the gene is mutated on its own, independently, with the gene's rate (see <see cref="UnitCall"/>).</summary>
    private static bool MutatesUnits(GeneModel g) =>
        g.Variable is null && !g.Runtime && !g.ResetsItems && g.Mutation.Mix.Length == 0 &&
        g.Kind is GeneKind.Real or GeneKind.Integer or GeneKind.Binary or GeneKind.Bool or GeneKind.Enum or GeneKind.EnumSpan &&
        g.Mutation.Kind is OpKind.Gaussian or OpKind.Polynomial or OpKind.RandomReset or OpKind.Creep or OpKind.BitFlip;

    /// <summary>
    /// Genes mutated unit by unit with the same rate factor, at least two of them with at least
    /// <see cref="BernoulliThreshold"/> units in all: their units form one index space that a single skip walks, so a
    /// genome costs random numbers per mutation rather than per gene. Each unit is still mutated independently with
    /// the same probability. Keyed by the group's first gene.
    /// </summary>
    private static Dictionary<Placed, List<Placed>> SharedSkipGroups(List<Placed> placed, out HashSet<Placed> covered)
    {
        var groups = new Dictionary<Placed, List<Placed>>(PlacedByReference.Instance);
        covered = new HashSet<Placed>(PlacedByReference.Instance);
        foreach (var byFactor in placed.Where(p => p.Gene.MutationRateFactor != 0 && MutatesUnits(p.Gene)).GroupBy(p => p.Gene.MutationRateFactor))
        {
            var genes = byFactor.ToList();
            if (genes.Count < 2 || genes.Sum(p => (long)UnitsOf(p.Gene)) < BernoulliThreshold || IsOneBitRun(genes)) continue;
            groups[genes[0]] = genes;
            foreach (var p in genes) covered.Add(p);
        }
        return groups;
    }

    /// <summary>Bit-flip genes back to back in the bit block: one <c>BitOperators.Flip</c> pass covers them, in a tighter loop.</summary>
    private static bool IsOneBitRun(List<Placed> genes)
    {
        for (int i = 0; i < genes.Count; i++)
        {
            if (!genes[i].InBits || genes[i].Gene.Mutation.Kind != OpKind.BitFlip) return false;
            if (i > 0 && genes[i].Offset != genes[i - 1].Offset + genes[i - 1].Gene.Count) return false;
        }
        return true;
    }

    /// <summary>One skip over the units of a <see cref="SharedSkipGroups"/> group; <c>u</c> is the unit index within it.</summary>
    private static string SharedSkipCall(List<Placed> genes, string skip)
    {
        int total = genes.Sum(p => UnitsOf(p.Gene));
        var call = new StringBuilder($"{{ int u = {skip}.Next(ref rng); if (u < {total}) {{ var __rng = rng; do {{ ");
        AppendUnitDispatch(call, genes, "__rng");
        return call.Append($" u += 1 + {skip}.Next(ref __rng); }} while (u < {total}); rng = __rng; }} }}").ToString();
    }

    /// <summary>Dispatches unit index <c>u</c> to the owning gene in O(1) (switch) or O(log K) (balanced tree).</summary>
    private static void AppendUnitDispatch(StringBuilder sb, List<Placed> genes, string rngVar)
    {
        int n = genes.Count;
        if (n == 1)
        {
            sb.Append(UnitCall(genes[0], 0, rngVar));
            return;
        }
        var starts = new int[n];
        int acc = 0;
        for (int i = 0; i < n; i++)
        {
            starts[i] = acc;
            acc += UnitsOf(genes[i].Gene);
        }
        if (n >= 4 && acc == n)
        {
            sb.Append("switch (u) { ");
            for (int i = 0; i < n; i++)
                sb.Append($"case {i}: {UnitCall(genes[i], i, rngVar)} break; ");
            sb.Append('}');
            return;
        }
        if (n >= 4)
        {
            AppendBinaryTree(sb, genes, starts, 0, n, rngVar);
            return;
        }
        for (int i = 0; i < n; i++)
        {
            string unit = UnitCall(genes[i], starts[i], rngVar);
            sb.Append(i == n - 1 ? unit : $"if (u < {starts[i + 1]}) {{ {unit} }} else ");
        }
    }

    private static void AppendBinaryTree(StringBuilder sb, List<Placed> genes, int[] starts, int lo, int hi, string rngVar)
    {
        if (hi - lo == 1)
        {
            sb.Append(UnitCall(genes[lo], starts[lo], rngVar));
            return;
        }
        int mid = (lo + hi) >> 1;
        sb.Append($"if (u < {starts[mid]}) {{ ");
        AppendBinaryTree(sb, genes, starts, lo, mid, rngVar);
        sb.Append(" } else { ");
        AppendBinaryTree(sb, genes, starts, mid, hi, rngVar);
        sb.Append(" }");
    }

    /// <summary>The mutable units of a gene that is mutated unit by unit: one per enum gene, else one per scalar, bit or item.</summary>
    private static int UnitsOf(GeneModel g) => g.Kind == GeneKind.Enum ? 1 : g.Count;

    /// <summary>A span of children or struct items that the parent mutates with MutateSpan: one skip over all their units.</summary>
    private static bool UsesMutateSpan(NestedModel nested)
    {
        if (!nested.IsSpan) return false;
        int units;
        if (nested.Struct is { } item)
        {
            if (item.ResetsItems || !CanMutateStructSpan(item.Fields)) return false;
            units = item.Fields.Sum(UnitsOf);
        }
        else
        {
            if (!nested.ChildMutatesUnits) return false;
            units = nested.Child.Units;
        }
        return (long)nested.Length * units >= BernoulliThreshold;
    }

    /// <summary>
    /// MutateSpan of a struct item view or of a genome whose units are all mutated one by one: mutates <c>length</c> records
    /// in a row with one <see cref="global::GA.GeometricSkip"/> over the units of all of them.
    /// </summary>
    private static void EmitMutateSpan(CodeWriter w, List<Placed> fields, int itemSize, bool hidden)
    {
        int unitsPerItem = fields.Sum(f => UnitsOf(f.Gene));
        bool needsUnitIndex = fields.Count > 1 || UnitsOf(fields[0].Gene) > 1;
        w.Line();
        w.Line(hidden
            ? "/// <summary>Mutates <paramref name=\"length\"/> records in a row, with one <see cref=\"global::GA.GeometricSkip\"/> across all their units (each with probability skip.Rate).</summary>"
            : "/// <summary>Mutates a span of items with <see cref=\"global::GA.GeometricSkip\"/> across all items and fields.</summary>");
        if (hidden) w.Line(Never);
        w.Line("public static void MutateSpan(ref byte data, int length, global::GA.GeometricSkip skip, ref global::GA.Rng rng)");
        w.Open();
        w.Line($"int total = length * {unitsPerItem};");
        w.Line($"if (total < {BernoulliThreshold})");
        w.Open();
        w.Line("float rate = skip.Rate;");
        w.Line($"for (int i = 0; i < length; i++) Mutate(Create(ref {Unsafe}.Add(ref data, i * {itemSize})), rate, ref rng);");
        w.Line("return;");
        w.Close();
        w.Line("int idx = skip.Next(ref rng);");
        w.Line("if (idx < total)");
        w.Open();
        w.Line("var __rng = rng;");
        w.Line("do");
        w.Open();
        if (needsUnitIndex)
        {
            w.Line($"int __item = global::System.Math.DivRem(idx, {unitsPerItem}, out int u);");
            w.Line($"var genome = Create(ref {Unsafe}.Add(ref data, __item * {itemSize}));");
        }
        else
        {
            w.Line($"var genome = Create(ref {Unsafe}.Add(ref data, idx * {itemSize}));");
        }
        var dispatch = new StringBuilder();
        AppendUnitDispatch(dispatch, fields, "__rng");
        w.Statements(dispatch.ToString());
        w.Line("idx += 1 + skip.Next(ref __rng);");
        w.Close();
        w.Line("while (idx < total);");
        w.Line("rng = __rng;");
        w.Close();
        w.Close();
    }

    /// <summary>
    /// Mutates unit <c>u</c> of a record (counted from <paramref name="unitStart"/>, the gene's first unit) for sure, with the
    /// operator's single-element body: no rate check and no draw for it.
    /// </summary>
    private static string UnitCall(Placed f, int unitStart, string rngVar = "rng")
    {
        var g = f.Gene;
        int units = UnitsOf(g);
        string idx = units == 1 ? "0" : (unitStart == 0 ? "u" : $"u - {unitStart}");
        if (g.Kind == GeneKind.Enum)
            return $"global::GA.EnumOperators.ResetSingle(genome.__bits, {f.Offset}, {g.Count}, {g.EnumMembers.Length}, ref {rngVar});";
        if (g.Kind is GeneKind.Binary or GeneKind.Bool)
            return g.Count == 1
                ? $"genome.__bits[{f.Offset >> 6}] ^= 1UL << {f.Offset & 63};"
                : $"{{ int bit = {BitIndex(f.Offset - unitStart)}; genome.__bits[bit >> 6] ^= 1UL << (bit & 63); }}";
        if (g.Kind == GeneKind.EnumSpan)
        {
            string itemRef = units == 1
                ? $"ref genome.__Ref<{g.ElementType}>({f.Offset})"
                : $"ref {Unsafe}.Add(ref genome.__Ref<{g.ElementType}>({f.Offset}), {idx})";
            return $"global::GA.EnumOperators.ResetSingle<{g.ElementType}>({itemRef}, {MembersField(f)}, ref {rngVar});";
        }
        string scalarRef = units == 1
            ? $"ref genome.__Ref<{f.Scalar}>({f.Offset})"
            : $"ref {Unsafe}.Add(ref genome.__Ref<{f.Scalar}>({f.Offset}), {idx})";
        return SingleMutationCall(g, f.Scalar, scalarRef, rngVar);
    }

    /// <summary>The bit of unit <c>u</c>, whose gene's bits start <paramref name="shift"/> further than its units.</summary>
    private static string BitIndex(int shift) => shift == 0 ? "u" : shift > 0 ? $"u + {shift}" : $"u - {-shift}";

    /// <summary>The single-element body of a Gaussian, polynomial, creep or (otherwise) random-reset mutation.</summary>
    private static string SingleMutationCall(GeneModel g, string t, string gene, string rngVar = "rng") => g.Mutation.Kind switch
    {
        OpKind.Gaussian => $"global::GA.RealOperators.GaussianSingle<{t}>({gene}, {Bounds(g)}, {Literal(g.Mutation.Parameter, t)}, ref {rngVar});",
        OpKind.Polynomial => $"global::GA.RealOperators.PolynomialSingle<{t}>({gene}, {Bounds(g)}, {Literal(g.Mutation.Parameter, t)}, ref {rngVar});",
        OpKind.Creep => $"global::GA.IntegerOperators.CreepSingle<{t}>({gene}, {Bounds(g)}, {Long(g.Mutation.Parameter)}, ref {rngVar});",
        _ => $"global::GA.{Family(g)}.RandomResetSingle<{t}>({gene}, {Bounds(g)}, ref {rngVar});",
    };

    /// <summary>The operators class of a real or integer gene.</summary>
    private static string Family(GeneModel g) => g.Kind == GeneKind.Integer ? "IntegerOperators" : "RealOperators";

    /// <summary>A Gaussian, polynomial, creep or (otherwise) random-reset mutation of a span of scalars.</summary>
    private static string ScalarMutationCall(GeneModel g, string t, string span, string rate) => g.Mutation.Kind switch
    {
        OpKind.Gaussian => $"global::GA.RealOperators.Gaussian<{t}>({span}, {Bounds(g)}, {Literal(g.Mutation.Parameter, t)}, {rate}, ref rng);",
        OpKind.Polynomial => $"global::GA.RealOperators.Polynomial<{t}>({span}, {Bounds(g)}, {Literal(g.Mutation.Parameter, t)}, {rate}, ref rng);",
        OpKind.Creep => $"global::GA.IntegerOperators.Creep<{t}>({span}, {Bounds(g)}, {Long(g.Mutation.Parameter)}, {rate}, ref rng);",
        _ => $"global::GA.{Family(g)}.RandomReset<{t}>({span}, {Bounds(g)}, {rate}, ref rng);",
    };

    // ---- code -----------------------------------------------------------------------------

    /// <summary>Variable expression for the single item of a non-Span, non-binary gene.</summary>
    private static string ItemExpression(Placed p) => $"this.__Ref<{p.Gene.ElementType}>({p.Offset})";

    private static string BitArgs(Placed p)
    {
        var g = p.Gene;
        return $"this.__bits, {p.Offset}, {g.Count}, {Bounds(g)}, {Bool(g.Gray)}";
    }

    /// <summary>Reads a non-Span gene's value straight from storage (usable from readonly members).</summary>
    private static string ValueExpression(Placed p)
    {
        var g = p.Gene;
        if (g.Storage != Storage.Bits) return ItemExpression(p);
        if (g.Shape == GeneShape.BitSet) return $"new global::GA.BitSet(ref this.__Ref<ulong>({p.Offset / 8}), {g.Count})";
        if (g.Kind == GeneKind.Bool) return $"(this.__bits[{p.Offset / 64}] & {1UL << (p.Offset % 64)}UL) != 0";
        if (g.Kind == GeneKind.Enum)
        {
            if (g.ContiguousEnum)
            {
                return g.EnumMembers.Length == (1 << g.Count)
                    ? $"({g.ElementType})global::GA.BitCodec.Read(this.__bits, {p.Offset}, {g.Count})"
                    : $"({g.ElementType})global::GA.BitCodec.ReadBounded(this.__bits, {p.Offset}, {g.Count}, {g.EnumMembers.Length}UL)";
            }
            // Operators only write indices < count; the default arm maps anything else to the first value.
            var arms = g.EnumMembers.Select((m, i) => $"{i} => {m}").Skip(1).Append($"_ => {g.EnumMembers[0]}");
            return $"(int)global::GA.BitCodec.Read(this.__bits, {p.Offset}, {g.Count}) switch {{ {string.Join(", ", arms)} }}";
        }
        return g.IsInteger
            ? $"global::GA.BitCodec.DecodeInteger<{g.ElementType}>({BitArgs(p)})"
            : $"global::GA.BitCodec.DecodeReal<{g.ElementType}>({BitArgs(p)})";
    }

    private static string Accessor(string? modifiers, string keyword, string body) =>
        $"{(string.IsNullOrEmpty(modifiers) ? "" : modifiers + " ")}{keyword}{(body.StartsWith("{", StringComparison.Ordinal) ? " " + body : $" => {body};")}";

    private static string MembersField(Placed p) => "__Values_" + p.Gene.Name.Replace('.', '_');

    private static void EmitMembers(CodeWriter w, Placed p)
    {
        w.Line();
        w.Line($"// The values of {p.Gene.Name}: the only ones its operators write.");
        w.Line($"private static readonly {p.Gene.ElementType}[] {MembersField(p)} = {{ {string.Join(", ", p.Gene.EnumMembers)} }};");
    }

    private static void EmitAccessor(CodeWriter w, Placed p)
    {
        var g = p.Gene;
        var a = g.Accessors;

        // The implementation mirrors the declaration: modifiers (incl. readonly), get/set/init and accessor accessibility.
        (string type, string? get, string? set) = g.Shape switch
        {
            GeneShape.Span => (g.PropertyType, p.ItemsOf("this"), null),
            GeneShape.Ref => ($"ref {g.ElementType}", $"ref {ItemExpression(p)}", null),
            GeneShape.RefReadOnly => ($"ref readonly {g.ElementType}", $"ref {ItemExpression(p)}", null),
            GeneShape.BitSet => (g.PropertyType, ValueExpression(p), null),
            _ when g.Kind == GeneKind.Bool => ("bool", ValueExpression(p), $"{{ ref ulong __w = ref this.__Ref<ulong>({(p.Offset >> 6) * 8}); __w = (__w & ~{1UL << (p.Offset & 63)}UL) | (value ? {1UL << (p.Offset & 63)}UL : 0UL); }}"),
            _ when g.Kind == GeneKind.Enum => (g.ElementType, ValueExpression(p), EnumSetter(p)),
            _ when g.Kind == GeneKind.Binary => (g.ElementType, ValueExpression(p), g.IsInteger
                ? $"global::GA.BitCodec.EncodeInteger<{g.ElementType}>({BitArgs(p)}, value)"
                : $"global::GA.BitCodec.EncodeReal<{g.ElementType}>({BitArgs(p)}, value)"),
            _ => (g.ElementType, ItemExpression(p), $"{ItemExpression(p)} = value"),
        };

        w.Line($"{a.Modifiers} {type} {Escaped(g.Name)}");
        w.Open();
        if (a.GetModifiers is not null) w.Line(Accessor(a.GetModifiers, "get", get));
        if (a.HasSetter && set is not null) w.Line(Accessor(a.SetModifiers, a.SetKeyword!, set));
        w.Close();
        if (g.Kind == GeneKind.EnumSpan) EmitMembers(w, p);
    }

    /// <summary>Writes the index of <c>value</c>; values that are not declared members (e.g. <c>(TEnum)42</c>) are rejected.</summary>
    private static string EnumSetter(Placed p)
    {
        var g = p.Gene;
        if (g.ContiguousEnum)
            return $"global::GA.BitCodec.WriteBounded(this.__bits, {p.Offset}, {g.Count}, unchecked((ulong)value), {g.EnumMembers.Length}UL, value, \"{TypeName(g.ElementType)}\", \"{g.Name}\")";
        var arms = g.EnumMembers.Select((m, i) => $"{m} => {i}UL")
            .Append($"_ => throw new global::System.ArgumentOutOfRangeException(nameof(value), value, \"{TypeName(g.ElementType)} gene '{g.Name}' only accepts declared values.\")");
        return $"global::GA.BitCodec.Write(this.__bits, {p.Offset}, {g.Count}, value switch {{ {string.Join(", ", arms)} }})";
    }

    /// <summary>Generic trampolines: static abstract operators may be implemented explicitly, so they are called through a constrained type parameter.</summary>
    private static void EmitOperatorTrampolines(CodeWriter w, List<Placed> placed)
    {
        if (placed.Any(p => p.Gene.Mutation.Kind == OpKind.CustomMutation))
        {
            w.Block($$"""

                /// <summary>Calls a custom <see cref="global::GA.IMutation{T}"/>, also when it is implemented explicitly.</summary>
                {{AggressiveInlining}}
                private static void __Mutate<TOp, T>(global::System.Span<T> genes, T min, T max, float rate, ref global::GA.Rng rng)
                    where TOp : global::GA.IMutation<T>
                    where T : unmanaged
                    => TOp.Mutate(genes, min, max, rate, ref rng);
                """);
        }
        if (placed.Any(p => p.Gene.Crossover.Kind == OpKind.CustomCrossover))
        {
            w.Block($$"""

                /// <summary>Calls a custom <see cref="global::GA.ICrossover{T}"/>, also when it is implemented explicitly.</summary>
                {{AggressiveInlining}}
                private static void __Crossover<TOp, T>(global::System.ReadOnlySpan<T> a, global::System.ReadOnlySpan<T> b, global::System.Span<T> child, T min, T max, ref global::GA.Rng rng)
                    where TOp : global::GA.ICrossover<T>
                    where T : unmanaged
                    => TOp.Crossover(a, b, child, min, max, ref rng);
                """);
        }
    }

    private static string RandomizeCall(Placed p)
    {
        var g = p.Gene;
        string t = p.Scalar;
        if (g.RandomMethod is not null)
            return $"foreach (ref {g.ElementType} item in {p.ItemsOf("genome")}) item = {g.RandomMethod}(ref rng);";
        bool singleScalar = g.Shape != GeneShape.Span && g.Count == 1 && !p.IsRuntime;
        return g.Kind switch
        {
            GeneKind.Enum => $"global::GA.EnumOperators.Randomize(genome.__bits, {p.Offset}, {g.Count}, {g.EnumMembers.Length}, ref rng);",
            GeneKind.Binary or GeneKind.Bool => $"global::GA.BitOperators.Randomize(genome.__bits, {p.Offset}, {g.Count}, ref rng);",
            GeneKind.EnumSpan => $"global::GA.EnumOperators.Randomize<{g.ElementType}>({p.ItemsOf("genome")}, {MembersField(p)}, ref rng);",
            GeneKind.Permutation => $"global::GA.PermutationOperators.Randomize({p.ScalarsOf("genome")}, ref rng);",
            GeneKind.Integer when singleScalar => $"genome.__Ref<{t}>({p.Offset}) = global::GA.IntegerOperators.RandomUniformSingle<{t}>({Bounds(p.Gene)}, ref rng);",
            GeneKind.Integer => $"global::GA.IntegerOperators.RandomUniform<{t}>({p.ScalarsOf("genome")}, {Bounds(p.Gene)}, ref rng);",
            _ when singleScalar => $"genome.__Ref<{t}>({p.Offset}) = global::GA.RealOperators.RandomUniformSingle<{t}>({Bounds(p.Gene)}, ref rng);",
            _ => $"global::GA.RealOperators.RandomUniform<{t}>({p.ScalarsOf("genome")}, {Bounds(p.Gene)}, ref rng);",
        };
    }

    /// <param name="Call">Null when the gene is never mutated (factor 0).</param>
    /// <param name="Factor">Mutation rate factor of the gene(s): the call uses the rate or skip scaled by it.</param>
    /// <param name="Independent">Uses neither the rate nor the skip (length mutation, with fixed probabilities).</param>
    private sealed record MutationStep(string Comment, string? Call, bool UsesSkip, double Factor = 1, bool Independent = false);

    /// <summary>Local names of the rate and skip scaled by a factor other than 1 (e.g. <c>rate2</c>, <c>skip2</c>).</summary>
    private static string RateName(List<double> factors, double factor) =>
        factor == 1 ? "rate" : "rate" + (factors.IndexOf(factor) + 1);

    private static string SkipName(List<double> factors, double factor) =>
        factor == 1 ? "skip" : "skip" + (factors.IndexOf(factor) + 1);

    private static string SkipCacheName(List<double> factors, double factor) =>
        "__skipCache" + (factors.IndexOf(factor) + 1);

    private static string FactorSuffix(double factor) => factor == 1 ? "" : factor == 0 ? ", never mutated (MutationRateFactor = 0)" : $", rate × {Number(factor)}";

    private static void EmitMutationSteps(CodeWriter w, List<MutationStep> steps, List<double> factors, bool rateIsLocal)
    {
        // rateIsLocal: the method receives a skip, so "rate" is derived from it when some step needs it.
        bool needsRate = steps.Any(s => s.Call is not null && !s.Independent && s.Factor == 1 && !s.UsesSkip) || factors.Count > 0;
        if (rateIsLocal && needsRate) w.Line("float rate = skip.Rate;");
        foreach (double f in factors)
        {
            string rate = RateName(factors, f);
            // A MutationRateFactor, or the units of an item that whole-item reset replaces at once.
            w.Line($"float {rate} = (float)global::System.Math.Min(1d, rate * {Literal(f, "double")}); // rate × {Number(f)}");
            if (steps.Any(s => s.Factor == f && s.UsesSkip))
                w.Line($"var {SkipName(factors, f)} = global::GA.GeometricSkip.Cached(ref {SkipCacheName(factors, f)}, {rate});");
        }
        foreach (var step in steps)
        {
            w.Line(step.Comment);
            if (step.Call is not null) w.Statements(step.Call);
        }
    }

    private static void EmitMutate(CodeWriter w, string modelName, List<Placed> placed, List<PlacedNested> nested)
    {
        var factors = new List<double>();
        var steps = BuildMutationSteps(placed, nested, factors);
        bool anyUsesSkip = steps.Any(s => s.UsesSkip);

        foreach (double f in factors)
        {
            if (steps.Any(s => s.Factor == f && s.UsesSkip))
            {
                w.Line();
                w.Line($"[global::System.ThreadStatic] private static global::GA.GeometricSkip {SkipCacheName(factors, f)};");
            }
        }

        const string rateSummary = """

            /// <summary>Mutates every gene with its operator.</summary>
            /// <param name="rate">Probability that any single scalar (or bit) is mutated.</param>
            """;
        const string skipSummary = """

            /// <summary>Mutates every gene using a precomputed <see cref="global::GA.GeometricSkip"/>.</summary>
            """;
        string rateSignature = $"public static void Mutate({modelName} genome, float rate, ref global::GA.Rng rng)";
        string skipSignature = $"public static void Mutate({modelName} genome, global::GA.GeometricSkip skip, ref global::GA.Rng rng)";

        // The overload that does the work has a body; the other one forwards to it.
        w.Block(rateSummary);
        w.Line(Never);
        if (anyUsesSkip)
        {
            w.Line($"{rateSignature} => Mutate(genome, new global::GA.GeometricSkip(rate), ref rng);");
        }
        else
        {
            w.Line(rateSignature);
            w.Open();
            EmitMutationSteps(w, steps, factors, rateIsLocal: false);
            w.Close();
        }

        w.Block(skipSummary);
        w.Line(Never);
        if (anyUsesSkip)
        {
            w.Line(skipSignature);
            w.Open();
            EmitMutationSteps(w, steps, factors, rateIsLocal: true);
            w.Close();
        }
        else
        {
            w.Line($"{skipSignature} => Mutate(genome, skip.Rate, ref rng);");
        }
    }

    /// <summary>Each gene has its own <see cref="Placed"/>: identity is enough, and cheaper than hashing the whole gene model.</summary>
    private sealed class PlacedByReference : IEqualityComparer<Placed>
    {
        public static readonly PlacedByReference Instance = new();
        public bool Equals(Placed? x, Placed? y) => ReferenceEquals(x, y);
        public int GetHashCode(Placed obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static void GroupByteRuns(
        List<Placed> placed,
        Func<Placed, bool> eligible,
        Func<Placed, Placed, bool> canJoin,
        out Dictionary<Placed, List<Placed>> runs,
        out HashSet<Placed> covered)
    {
        runs = new Dictionary<Placed, List<Placed>>(PlacedByReference.Instance);
        covered = new HashSet<Placed>(PlacedByReference.Instance);
        List<Placed>? current = null;
        long runEnd = -1;
        foreach (var p in placed.Where(p => !p.InBits && !p.IsVariable && !p.IsRuntime).OrderBy(p => p.Offset))
        {
            long byteLen = (long)p.Gene.Count * p.Gene.Storage.Size();
            if (eligible(p))
            {
                if (current is not null && p.Offset == runEnd && canJoin(current[0], p))
                {
                    current.Add(p);
                    covered.Add(p);
                    runEnd += byteLen;
                }
                else
                {
                    current = [p];
                    runs[p] = current;
                    runEnd = p.Offset + byteLen;
                }
            }
            else
            {
                current = null;
                runEnd = -1;
            }
        }
    }

    private static int UniformElementSize(Placed p)
    {
        var g = p.Gene;
        if (p.InBits || p.IsVariable || p.IsRuntime || g.Crossover.Kind != OpKind.Uniform) return 0;
        if (g.Kind == GeneKind.EnumSpan) return g.Storage.Size();
        if (g.Kind is not (GeneKind.Real or GeneKind.Integer)) return 0;
        int size = g.ElementIsScalar || g.Crossover.PerScalar ? g.Storage.Size() : g.PerItem * g.Storage.Size();
        return size is 1 or 2 or 4 or 8 ? size : 0;
    }

    private static int UniformElementCount(Placed p)
    {
        var g = p.Gene;
        if (g.Kind == GeneKind.EnumSpan) return g.Length;
        return g.ElementIsScalar || g.Crossover.PerScalar ? g.Count : g.Length;
    }

    private static void GroupBitRuns(
        List<Placed> placed,
        Func<Placed, bool> eligible,
        Func<Placed, Placed, bool> canJoin,
        out Dictionary<Placed, List<Placed>> runs,
        out HashSet<Placed> covered)
    {
        runs = new Dictionary<Placed, List<Placed>>(PlacedByReference.Instance);
        covered = new HashSet<Placed>(PlacedByReference.Instance);
        List<Placed>? current = null;
        int runEnd = -1;
        foreach (var p in placed.Where(p => p.InBits).OrderBy(p => p.Offset))
        {
            if (eligible(p))
            {
                if (current is not null && p.Offset == runEnd && canJoin(current[0], p))
                {
                    current.Add(p);
                    covered.Add(p);
                    runEnd += p.Gene.Count;
                }
                else
                {
                    current = [p];
                    runs[p] = current;
                    runEnd = p.Offset + p.Gene.Count;
                }
            }
            else
            {
                current = null;
                runEnd = -1;
            }
        }
    }

    /// <summary>Whether the Mutate of a genome with these genes does its work with a skip (its rate overload forwards to it).</summary>
    internal static bool MutateUsesSkip(EquatableArray<GeneModel> genes, EquatableArray<NestedModel> nestedGenes)
    {
        var (placed, nested) = PlaceModel(genes, nestedGenes, out _, out _, out _);
        return BuildMutationSteps(placed, nested, new List<double>()).Any(s => s.UsesSkip);
    }

    private static List<MutationStep> BuildMutationSteps(List<Placed> placed, List<PlacedNested> nested, List<double> factors)
    {
        var shared = SharedSkipGroups(placed, out var coveredShared);
        // Group contiguous bit-flip (binary) genes in the bit block so a whole run flips in a single pass.
        GroupBitRuns(
            placed,
            p => p.Gene.Mutation.Kind == OpKind.BitFlip && p.Gene.MutationRateFactor != 0 && !coveredShared.Contains(p),
            static (first, p) => p.Gene.MutationRateFactor == first.Gene.MutationRateFactor,
            out var bitFlipRuns,
            out var coveredBitFlip);

        // Each rate factor other than 1 gets its own scaled rate (or skip) local.
        void Register(double factor)
        {
            if (factor != 1 && !factors.Contains(factor)) factors.Add(factor);
        }

        var steps = new List<MutationStep>();
        foreach (var p in placed)
        {
            if (shared.TryGetValue(p, out var group))
            {
                double groupFactor = p.Gene.MutationRateFactor;
                Register(groupFactor);
                int units = group.Sum(x => UnitsOf(x.Gene));
                steps.Add(new MutationStep(
                    $"// {string.Join(", ", group.Select(x => x.Gene.Name))}: one skip over their {units} units{FactorSuffix(groupFactor)}.",
                    SharedSkipCall(group, SkipName(factors, groupFactor)),
                    true, groupFactor));
                continue;
            }
            if (coveredShared.Contains(p) || coveredBitFlip.Contains(p)) continue;
            if (bitFlipRuns.TryGetValue(p, out var run))
            {
                int offset = run[0].Offset;
                int count = run.Sum(x => x.Gene.Count);
                bool usesSkip = count >= BernoulliThreshold;
                string names = string.Join(", ", run.Select(x => x.Gene.Name));
                double runFactor = run[0].Gene.MutationRateFactor;
                Register(runFactor);
                string rateArg = usesSkip ? SkipName(factors, runFactor) : RateName(factors, runFactor);
                steps.Add(new MutationStep(
                    $"// {names}: bits [{offset}, {offset + count}), bit flip{FactorSuffix(runFactor)}.",
                    $"global::GA.BitOperators.Flip(genome.__bits, {offset}, {count}, {rateArg}, ref rng);",
                    usesSkip, runFactor));
                continue;
            }

            double factor = p.Gene.MutationRateFactor;
            if (factor == 0)
            {
                steps.Add(new MutationStep($"// {p.Gene.Name}: {p.Where}, {MutationText(p, brief: true)}{FactorSuffix(0)}.", null, false, 0));
                continue;
            }
            bool skipGene = UsesGeometricSkip(p.Gene);
            // Whole-item reset draws once per item, with the probability of all the item's units.
            double stepFactor = p.Gene.ResetsItems ? factor * p.PerItem : factor;
            Register(stepFactor);
            string rateOrSkip = skipGene ? SkipName(factors, stepFactor) : RateName(factors, stepFactor);
            steps.Add(new MutationStep(
                $"// {p.Gene.Name}: {p.Where}, {MutationText(p, brief: true)}{(p.IsVariable ? " on the live items" : "")}{FactorSuffix(factor)}.",
                p.Gene.ResetsItems
                    ? ResetItems(p.ItemsOf("genome"), p.Gene.ElementType, p.Gene.RandomMethod!, rateOrSkip, skipGene)
                    : MutationCall(p, rateOrSkip),
                skipGene, stepFactor));
            if (p.Gene.Variable is { MutatesLength: true } v)
                steps.Add(LengthStep(p.Gene.Name, v, factor, p.Gene.ElementType, p.CapacityOf("genome"), p.LengthOf("genome"), NewItem(p), p.RuntimeMaxOf("genome")));
        }

        // Nested genomes come last. Each child mutates itself with the skip (scaled by the factor, if any); the child's own
        // Mutate overloads agree with each other, so a child never needs the plain rate.
        foreach (var n in nested)
        {
            double factor = n.Nested.MutationRateFactor;
            string comment = $"// {n.Nested.Name}: {NestedWhere(n)}, {n.Nested.Label()}: its own Mutate{FactorSuffix(factor)}.";
            if (factor == 0)
            {
                steps.Add(new MutationStep(comment, null, false, 0));
                continue;
            }
            if (n.Nested.Struct is { ResetsItems: true } item)
            {
                double perItem = factor * n.Nested.Child.Units;
                Register(perItem);
                bool usesSkip = n.Nested.Length >= BernoulliThreshold;
                steps.Add(new MutationStep($"// {n.Nested.Name}: {NestedWhere(n)}, {n.Nested.Label()}: random reset of whole items{FactorSuffix(factor)}.",
                    ResetItems(ItemsOf(n, item), item.Type, item.RandomMethod!, usesSkip ? SkipName(factors, perItem) : RateName(factors, perItem), usesSkip),
                    usesSkip, perItem));
            }
            else if (UsesMutateSpan(n.Nested))
            {
                Register(factor);
                string skip = SkipName(factors, factor);
                steps.Add(new MutationStep(comment,
                    $"{n.Nested.ChildType}.MutateSpan(ref {Unsafe}.Add(ref genome.__data, {n.ItemsOffset}), {n.ItemCount("genome")}, {skip}, ref rng);",
                    true, factor));
            }
            else
            {
                Register(factor);
                bool usesSkip = n.Nested.ChildUsesSkip;
                string arg = usesSkip ? SkipName(factors, factor) : RateName(factors, factor);
                steps.Add(new MutationStep(comment, NestedCall(n, i => $"{n.Nested.ChildType}.Mutate({n.View("genome", i)}, {arg}, ref rng);"), usesSkip, factor));
            }
            if (n.Nested is { Variable: { MutatesLength: true } v, Struct: { } structItem })
            {
                string fill = structItem.RandomMethod is { } random
                    ? $"items[at] = {random}(ref rng);"
                    : $"{n.Nested.ChildType}.Randomize({n.View("genome", "at")}, ref rng);";
                steps.Add(LengthStep(n.Nested.Name, v, factor, structItem.Type, NestedCapacity(n, "genome"), n.LengthOf("genome"), fill));
            }
        }
        return steps;
    }

    /// <summary>
    /// Inserts a random item and deletes one, each with its fixed probability per child (times the gene's rate factor).
    /// <paramref name="fill"/> writes the new item <c>items[at]</c>.
    /// </summary>
    private static MutationStep LengthStep(string name, VariableLength v, double factor, string itemType, string capacity, string length, string fill, string? runtimeMax = null)
    {
        string max = runtimeMax ?? v.Max.ToString(CultureInfo.InvariantCulture);
        double insert = Math.Min(1, v.Insert * factor), delete = Math.Min(1, v.Delete * factor);
        var call = new StringBuilder($"{{ ref int length = ref {length}; var items = {capacity};");
        if (insert > 0)
            call.Append($" if (length < {max} && rng.Chance({ChanceLiteral(insert)})) {{ int at = global::GA.VariableLengthOperators.Insert<{itemType}>(items, ref length, ref rng); {fill} }}");
        if (delete > 0)
            call.Append($" if (length > {v.Min} && rng.Chance({ChanceLiteral(delete)})) global::GA.VariableLengthOperators.Delete<{itemType}>(items, ref length, ref rng);");
        call.Append(" }");
        return new MutationStep($"// {name}: {LengthMutationText(v, factor, brief: false)}.", call.ToString(), false, Independent: true);
    }

    /// <summary>Writes a new random item <c>items[at]</c> of a variable-length gene, as Randomize would.</summary>
    private static string NewItem(Placed p)
    {
        var g = p.Gene;
        if (g.RandomMethod is not null) return $"items[at] = {g.RandomMethod}(ref rng);";
        if (g.Kind == GeneKind.EnumSpan) return $"items[at] = {MembersField(p)}[rng.NextInt({g.EnumMembers.Length})];";
        string scalars = $"genome.__Span<{p.Scalar}>({p.OffsetOf("genome")} + at * {p.PerItem * g.Storage.Size()}, {p.PerItem})";
        return $"global::GA.{Family(g)}.RandomUniform<{p.Scalar}>({scalars}, {Bounds(g)}, ref rng);";
    }

    internal static bool UsesGeometricSkip(GeneModel g)
    {
        // Sequence mutations happen once per gene with the rate itself: nothing to skip over.
        if (g.Kind == GeneKind.Enum || g.Mutation.Kind == OpKind.CustomMutation || g.IsSequenceMutated) return false;
        // A gene sized at run time may be long; the skip overloads of the operators handle short spans as well.
        // Whole-item reset draws once per item, so it is the number of items that counts.
        return g.Runtime || (g.ResetsItems ? g.Length : g.Count) >= BernoulliThreshold;
    }

    private static string MutationCall(Placed p, string rateOrSkip)
    {
        var g = p.Gene;
        var op = g.Mutation;
        string t = p.Scalar;
        if (g.Kind == GeneKind.Enum)
            return $"global::GA.EnumOperators.Reset(genome.__bits, {p.Offset}, {g.Count}, {g.EnumMembers.Length}, {rateOrSkip}, ref rng);";
        if (g.Kind == GeneKind.EnumSpan)
            return $"global::GA.EnumOperators.Reset<{g.ElementType}>({p.ItemsOf("genome")}, {MembersField(p)}, {rateOrSkip}, ref rng);";
        return op.Kind switch
        {
            _ when op.Mix.Length > 0 => MixedSequenceCall(p, rateOrSkip),
            _ when op.IsSequenceMutation => SequenceCall(p, op, rateOrSkip),
            OpKind.BitFlip => $"global::GA.BitOperators.Flip(genome.__bits, {p.Offset}, {g.Count}, {rateOrSkip}, ref rng);",
            OpKind.Gaussian or OpKind.Polynomial or OpKind.RandomReset or OpKind.Creep => ScalarMutationCall(g, t, p.ScalarsOf("genome"), rateOrSkip),
            OpKind.CustomMutation => $"__Mutate<{op.CustomType}, {t}>({p.ScalarsOf("genome")}, {Bounds(p.Gene)}, {rateOrSkip}, ref rng);",
            _ => $"// unsupported mutation {op.Kind}",
        };
    }

    private static string SequenceCall(Placed p, OpModel op, string? rate) => rate is null
        ? $"global::GA.SequenceOperators.{op.Kind}<{p.Gene.ElementType}>({p.ItemsOf("genome")}, ref rng);"
        : $"global::GA.SequenceOperators.{op.Kind}<{p.Gene.ElementType}>({p.ItemsOf("genome")}, {rate}, ref rng);";

    /// <summary>Decides once whether the gene is mutated, then picks one of its mutations by weight and always applies it.</summary>
    private static string MixedSequenceCall(Placed p, string rate)
    {
        var mix = p.Gene.Mutation.Mix.AsArray();
        var shares = MixShares(mix);
        double upTo = 0;
        var branches = new List<string>();
        for (int i = 0; i < mix.Length - 1; i++)
        {
            upTo += shares[i];
            branches.Add($"if (pick < {ChanceLiteral(upTo)}) {SequenceCall(p, mix[i], null)}");
        }
        branches.Add(SequenceCall(p, mix[mix.Length - 1], null));
        return $"if (rng.NextDouble() < {rate}) {{ ulong pick = rng.NextUInt64() >> 11; {string.Join(" else ", branches)} }}";
    }

    /// <param name="items">The number of items to breed (an expression), instead of the gene's own; for the common prefix of variable-length genes.</param>
    private static string CrossoverCall(Placed p, string? items = null)
    {
        var g = p.Gene;
        var op = g.Crossover;
        string t = p.Scalar;

        if (g.Variable is { } v && items is null)
        {
            string parents = $"{p.ItemsOf("a")}, {p.ItemsOf("b")}, {p.CapacityOf("child")}";
            if (op.Kind == OpKind.SinglePoint)
                return $"{p.LengthOf("child")} = global::GA.VariableLengthOperators.CutAndSplice<{g.ElementType}>({parents}, {v.Min}, ref rng);";
            return $"{{ int common = global::GA.VariableLengthOperators.Align<{g.ElementType}>({parents}, ref {p.LengthOf("child")}, ref rng); {CrossoverCall(p, "common")} }}";
        }

        if (g.Kind == GeneKind.Enum)
            return $"global::GA.EnumOperators.Uniform(a.__bits, b.__bits, child.__bits, {p.Offset}, {g.Count}, ref rng);";
        if (g.Kind is GeneKind.Binary or GeneKind.Bool)
            return $"global::GA.BitOperators.{op.Kind}(a.__bits, b.__bits, child.__bits, {p.Offset}, {g.Count}, ref rng);";

        string spans = $"{p.ScalarsOf("a", items)}, {p.ScalarsOf("b", items)}, {p.ScalarsOf("child", items)}";
        if (g.Kind == GeneKind.Permutation)
        {
            string method = op.Kind switch
            {
                OpKind.Pmx => "PartiallyMappedCrossover",
                OpKind.CycleX => "CycleCrossover",
                OpKind.PositionX => "PositionBasedCrossover",
                OpKind.AlternatingX => "AlternatingPositionCrossover",
                OpKind.EdgeX => "EdgeRecombinationCrossover",
                _ => "OrderCrossover",
            };
            return $"global::GA.PermutationOperators.{method}({spans}, ref rng);";
        }
        if (op.Kind is OpKind.Uniform or OpKind.SinglePoint or OpKind.TwoPoint && !g.ElementIsScalar && !op.PerScalar)
        {
            // Whole items: the operator runs over spans of the struct item type, so it never splits one.
            string whole = $"{p.ItemsOf("a", items)}, {p.ItemsOf("b", items)}, {p.ItemsOf("child", items)}";
            return $"global::GA.CrossoverOperators.{op.Kind}<{g.ElementType}>({whole}, ref rng);";
        }
        bool singleScalar = items is null && g.Shape != GeneShape.Span && g.Count == 1 && !p.IsRuntime;
        return op.Kind switch
        {
            OpKind.Uniform or OpKind.SinglePoint or OpKind.TwoPoint => $"global::GA.CrossoverOperators.{op.Kind}<{t}>({spans}, ref rng);",
            OpKind.Arithmetic when singleScalar => $"child.__Ref<{t}>({p.Offset}) = global::GA.{Family(g)}.ArithmeticSingle<{t}>(a.__Ref<{t}>({p.Offset}), b.__Ref<{t}>({p.Offset}), ref rng);",
            OpKind.Arithmetic => $"global::GA.{Family(g)}.Arithmetic<{t}>({spans}, ref rng);",
            OpKind.Blend when singleScalar => $"child.__Ref<{t}>({p.Offset}) = global::GA.RealOperators.BlendSingle<{t}>(a.__Ref<{t}>({p.Offset}), b.__Ref<{t}>({p.Offset}), {Bounds(p.Gene)}, {Literal(op.Parameter, t)}, ref rng);",
            OpKind.Blend => $"global::GA.RealOperators.Blend<{t}>({spans}, {Bounds(p.Gene)}, {Literal(op.Parameter, t)}, ref rng);",
            OpKind.Sbx when singleScalar => $"child.__Ref<{t}>({p.Offset}) = global::GA.RealOperators.SbxSingle<{t}>(a.__Ref<{t}>({p.Offset}), b.__Ref<{t}>({p.Offset}), {Bounds(p.Gene)}, {Literal(op.Parameter, t)}, ref rng);",
            OpKind.Sbx => $"global::GA.RealOperators.Sbx<{t}>({spans}, {Bounds(p.Gene)}, {Literal(op.Parameter, t)}, ref rng);",
            OpKind.CustomCrossover => $"__Crossover<{op.CustomType}, {t}>({spans}, {Bounds(p.Gene)}, ref rng);",
            _ => $"// unsupported crossover {op.Kind}",
        };
    }
}
