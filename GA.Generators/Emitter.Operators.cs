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

    private static void EmitRandomize(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested, string? randomMethod = null)
    {
        w.Block($$"""

            /// <summary>{{(randomMethod is null ? "Initialises every gene with uniform random values from its domain." : $"Constructs the genome with its [Random] method <c>{randomMethod}</c>.")}}</summary>
            {{Never}}
            public static void Randomize({{name}} genome, ref global::GA.Rng rng)
            """);
        w.Open();
        if (randomMethod is not null)
        {
            w.Line("// Nothing is randomized before: the method writes every gene.");
            w.Line($"genome.{randomMethod}(ref rng);");
            w.Close();
            return;
        }
        GroupBitRuns(placed, static p => p.Gene.Kind is GeneKind.Binary or GeneKind.Bool, static (_, _) => true, out var randRuns, out var randCovered);
        foreach (var p in placed)
        {
            if (randCovered.Contains(p)) continue;
            if (randRuns.TryGetValue(p, out var run) && run.Count > 1)
            {
                int offset = run[0].Offset, count = run.Sum(x => x.Gene.Count);
                w.Line($"// {string.Join(", ", run.Select(x => x.Gene.Name))}: bits [{offset}, {offset + count}), uniform random bits.");
                w.Line($"global::GA.BitOperators.Randomize(genome.__bits, {offset}, {count}, ref rng);");
                continue;
            }
            if (p.Gene.Variable is { } v)
            {
                w.Line($"// {p.Gene.Name}: length at byte {p.LengthOffset}, uniform in [{v.Min}, {p.LengthText}]; the items past it stay zero.");
                w.Line(RandomLength(v, p.CapacityOf("genome"), p.LengthOf("genome"), p.IsRuntime ? p.MaxOf("genome") : null));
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
                w.Line(RandomLength(v, NestedCapacity(n, "genome"), n.LengthOf("genome")));
            }
            if (n.Nested.Struct is { RandomMethod: { } random } item)
            {
                w.Line($"// {n.Nested.Name}: {NestedWhere(n)}, {n.Nested.Label()}: every item from {ShortCall(random)}.");
                w.Line($"foreach (ref {item.Type} item in {ItemsOf(n, item)}) item = {random}(ref rng);");
                continue;
            }
            w.Line($"// {n.Nested.Name}: {NestedWhere(n)}, {n.Nested.Label()}: its own Randomize.");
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

    /// <summary>Replaces each item with probability rate × units, so as many units are mutated on average as one by one.</summary>
    private static string ResetItems(string items, string type, string method, string rate, int units) =>
        $"foreach (ref {type} item in {items}) if (rng.NextDouble() < {rate} * {units}) item = {method}(ref rng);";

    private static void EmitCrossover(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested)
    {
        w.Block($$"""

            /// <summary>Writes a child of <paramref name="a"/> and <paramref name="b"/> into <paramref name="child"/>, gene by gene.</summary>
            {{Never}}
            public static void Crossover({{name}} a, {{name}} b, {{name}} child, ref global::GA.Rng rng)
            """);
        w.Open();
        GroupBitRuns(placed, static p => p.Gene.Kind is GeneKind.Binary or GeneKind.Bool && p.Gene.Crossover.Kind == OpKind.Uniform, static (_, _) => true, out var crossRuns, out var crossCovered);
        foreach (var p in placed)
        {
            if (crossCovered.Contains(p)) continue;
            if (crossRuns.TryGetValue(p, out var run) && run.Count > 1)
            {
                int offset = run[0].Offset, count = run.Sum(x => x.Gene.Count);
                w.Line($"// {string.Join(", ", run.Select(x => x.Gene.Name))}: bits [{offset}, {offset + count}), uniform.");
                w.Line($"global::GA.BitOperators.Uniform(a.__bits, b.__bits, child.__bits, {offset}, {count}, ref rng);");
                continue;
            }
            w.Line($"// {p.Gene.Name}: {p.Where}, {CrossoverText(p, brief: true)}.");
            w.Line(CrossoverCall(p));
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
            EmitNestedCall(w, n, i => $"{n.Nested.ChildType}.Crossover({n.View("a", i)}, {n.View("b", i)}, {n.View("child", i)}, ref rng);");
        }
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
        EmitRandomize(w, name, fields, none);
        EmitMutate(w, name, fields, none);
        if (UsesStructMutateSpan(n.Nested))
            EmitStructMutateSpan(w, fields, n.Nested.ChildRecordSize);
        EmitCrossover(w, name, fields, none);
        EmitOperatorTrampolines(w, fields);
        w.Close();
    }

    internal static bool CanMutateStructSpan(IEnumerable<GeneModel> fields) =>
        !fields.Any(f => f.Mutation.Kind == OpKind.CustomMutation || f.IsSequenceMutated);

    private static bool UsesStructMutateSpan(NestedModel nested) =>
        nested.IsSpan && nested.Struct is { ResetsItems: false } item &&
        CanMutateStructSpan(item.Fields) &&
        (long)nested.Length * item.Fields.Sum(f => f.Count) >= BernoulliThreshold;

    private static void EmitStructMutateSpan(CodeWriter w, List<Placed> fields, int itemSize)
    {
        int unitsPerItem = fields.Sum(f => f.Gene.Count);
        bool needsUnitIndex = fields.Count > 1 || fields[0].Gene.Count > 1;
        w.Block($$"""

            /// <summary>Mutates a span of items with <see cref="global::GA.GeometricSkip"/> across all items and fields.</summary>
            public static void MutateSpan(ref byte data, int length, global::GA.GeometricSkip skip, ref global::GA.Rng rng)
            """);
        w.Open();
        w.Line($"int total = length * {unitsPerItem};");
        w.Line($"if (total < {BernoulliThreshold})");
        w.Open();
        w.Line("float rate = skip.Rate;");
        w.Line($"for (int i = 0; i < length; i++) Mutate(Create(ref {Unsafe}.Add(ref data, i * {itemSize})), rate, ref rng);");
        w.Line("return;");
        w.Close();
        w.Line("for (int idx = skip.Next(ref rng); idx < total; idx += 1 + skip.Next(ref rng))");
        w.Open();
        w.Line($"var genome = Create(ref {Unsafe}.Add(ref data, (idx / {unitsPerItem}) * {itemSize}));");
        if (needsUnitIndex) w.Line($"int u = idx % {unitsPerItem};");
        int start = 0;
        for (int i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            int count = f.Gene.Count;
            bool isLast = i == fields.Count - 1;
            string call = StructFieldUnitCall(f, start);
            if (isLast)
            {
                w.Line(call);
            }
            else
            {
                w.Line($"if (u < {start + count}) {{ {call} continue; }}");
            }
            start += count;
        }
        w.Close();
        w.Close();
    }

    private static string StructFieldUnitCall(Placed f, int unitStart)
    {
        var g = f.Gene;
        string idx = g.Count == 1 ? "" : (unitStart == 0 ? "u" : $"u - {unitStart}");
        if (g.Kind == GeneKind.EnumSpan)
        {
            string span = g.Count == 1 ? f.ItemsOf("genome") : $"{f.ItemsOf("genome")}.Slice({idx}, 1)";
            return $"global::GA.EnumOperators.Reset<{g.ElementType}>({span}, {MembersField(f)}, 1f, ref rng);";
        }
        string t = f.Scalar;
        string scalarSpan = g.Count == 1 ? f.ScalarsOf("genome") : $"{f.ScalarsOf("genome")}.Slice({idx}, 1)";
        string family = g.Kind == GeneKind.Integer ? "IntegerOperators" : "RealOperators";
        return g.Mutation.Kind switch
        {
            OpKind.Gaussian => $"global::GA.RealOperators.Gaussian<{t}>({scalarSpan}, {Bounds(g)}, {Literal(g.Mutation.Parameter, t)}, 1f, ref rng);",
            OpKind.Polynomial => $"global::GA.RealOperators.Polynomial<{t}>({scalarSpan}, {Bounds(g)}, {Literal(g.Mutation.Parameter, t)}, 1f, ref rng);",
            OpKind.Creep => $"global::GA.IntegerOperators.Creep<{t}>({scalarSpan}, {Bounds(g)}, {Long(g.Mutation.Parameter)}, 1f, ref rng);",
            _ => $"global::GA.{family}.RandomReset<{t}>({scalarSpan}, {Bounds(g)}, 1f, ref rng);",
        };
    }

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
        $"{(string.IsNullOrEmpty(modifiers) ? "" : modifiers + " ")}{keyword} => {body};";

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
            _ when g.Kind == GeneKind.Bool => ("bool", ValueExpression(p), $"global::GA.BitCodec.Write(this.__bits, {p.Offset}, 1, value ? 1UL : 0UL)"),
            _ when g.Kind == GeneKind.Enum => (g.ElementType, ValueExpression(p), EnumSetter(p)),
            _ when g.Kind == GeneKind.Binary => (g.ElementType, ValueExpression(p), g.IsInteger
                ? $"global::GA.BitCodec.EncodeInteger<{g.ElementType}>({BitArgs(p)}, value)"
                : $"global::GA.BitCodec.EncodeReal<{g.ElementType}>({BitArgs(p)}, value)"),
            _ => (g.ElementType, ItemExpression(p), $"{ItemExpression(p)} = value"),
        };

        w.Line($"{a.Modifiers} {type} {g.Name}");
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
        return g.Kind switch
        {
            GeneKind.Enum => $"global::GA.EnumOperators.Randomize(genome.__bits, {p.Offset}, {g.Count}, {g.EnumMembers.Length}, ref rng);",
            GeneKind.Binary or GeneKind.Bool => $"global::GA.BitOperators.Randomize(genome.__bits, {p.Offset}, {g.Count}, ref rng);",
            GeneKind.EnumSpan => $"global::GA.EnumOperators.Randomize<{g.ElementType}>({p.ItemsOf("genome")}, {MembersField(p)}, ref rng);",
            GeneKind.Permutation => $"global::GA.PermutationOperators.Randomize({p.ScalarsOf("genome")}, ref rng);",
            GeneKind.Integer => $"global::GA.IntegerOperators.RandomUniform<{t}>({p.ScalarsOf("genome")}, {Bounds(p.Gene)}, ref rng);",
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
            w.Line($"float {rate} = (float)global::System.Math.Min(1d, rate * {Literal(f, "double")}); // MutationRateFactor = {Number(f)}");
            if (steps.Any(s => s.Factor == f && s.UsesSkip))
                w.Line($"var {SkipName(factors, f)} = global::GA.GeometricSkip.Cached(ref {SkipCacheName(factors, f)}, {rate});");
        }
        foreach (var step in steps)
        {
            w.Line(step.Comment);
            if (step.Call is not null) w.Line(step.Call);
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

    private static void GroupBitRuns(
        List<Placed> placed,
        Func<Placed, bool> eligible,
        Func<Placed, Placed, bool> canJoin,
        out Dictionary<Placed, List<Placed>> runs,
        out HashSet<Placed> covered)
    {
        runs = new Dictionary<Placed, List<Placed>>();
        covered = new HashSet<Placed>();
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

    internal static bool ModelUsesGeometricSkip(GenomeModel model)
    {
        var offsets = Place(model.Genes, out _, out _, out var lengthOffsets);
        var placed = model.Genes.Select((gene, i) => new Placed(gene, offsets[i], lengthOffsets[i])).ToList();
        var nestedOffsets = NestedOffsets(0, model.Nested);
        var nested = model.Nested.Select((n, i) => new PlacedNested(n, nestedOffsets[i])).ToList();
        return BuildMutationSteps(placed, nested, new List<double>()).Any(s => s.UsesSkip);
    }

    private static List<MutationStep> BuildMutationSteps(List<Placed> placed, List<PlacedNested> nested, List<double> factors)
    {
        // Group contiguous bit-flip (binary) genes in the bit block so a whole run flips in a single pass.
        GroupBitRuns(
            placed,
            static p => p.Gene.Mutation.Kind == OpKind.BitFlip && p.Gene.MutationRateFactor != 0,
            static (first, p) => p.Gene.MutationRateFactor == first.Gene.MutationRateFactor,
            out var bitFlipRuns,
            out var coveredBitFlip);

        var steps = new List<MutationStep>();
        foreach (var p in placed)
        {
            if (coveredBitFlip.Contains(p)) continue;
            if (bitFlipRuns.TryGetValue(p, out var run))
            {
                int offset = run[0].Offset;
                int count = run.Sum(x => x.Gene.Count);
                bool usesSkip = count >= BernoulliThreshold;
                string names = string.Join(", ", run.Select(x => x.Gene.Name));
                double runFactor = run[0].Gene.MutationRateFactor;
                if (runFactor != 1 && !factors.Contains(runFactor)) factors.Add(runFactor);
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
            if (factor != 1 && !factors.Contains(factor)) factors.Add(factor);

            bool skipGene = UsesGeometricSkip(p);
            steps.Add(new MutationStep(
                $"// {p.Gene.Name}: {p.Where}, {MutationText(p, brief: true)}{(p.IsVariable ? " on the live items" : "")}{FactorSuffix(factor)}.",
                MutationCall(p, skipGene ? SkipName(factors, factor) : RateName(factors, factor)),
                skipGene, factor));
            if (p.Gene.Variable is { MutatesLength: true } v)
                steps.Add(LengthStep(p.Gene.Name, v, factor, p.Gene.ElementType, p.CapacityOf("genome"), p.LengthOf("genome"), NewItem(p), p.IsRuntime ? p.MaxOf("genome") : null));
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
            if (factor != 1 && !factors.Contains(factor)) factors.Add(factor);
            if (n.Nested.Struct is { ResetsItems: true } item)
            {
                steps.Add(new MutationStep($"// {n.Nested.Name}: {NestedWhere(n)}, {n.Nested.Label()}: random reset of whole items{FactorSuffix(factor)}.",
                    ResetItems(ItemsOf(n, item), item.Type, item.RandomMethod!, RateName(factors, factor), n.Nested.Child.Units), false, factor));
            }
            else if (UsesStructMutateSpan(n.Nested))
            {
                string skip = SkipName(factors, factor);
                steps.Add(new MutationStep(comment,
                    $"{n.Nested.ChildType}.MutateSpan(ref {Unsafe}.Add(ref genome.__data, {n.ItemsOffset}), {n.ItemCount("genome")}, {skip}, ref rng);",
                    true, factor));
            }
            else
            {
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
            call.Append($" if (length < {max} && rng.NextDouble() < {Literal(insert, "double")}) {{ int at = global::GA.VariableLengthOperators.Insert<{itemType}>(items, ref length, ref rng); {fill} }}");
        if (delete > 0)
            call.Append($" if (length > {v.Min} && rng.NextDouble() < {Literal(delete, "double")}) global::GA.VariableLengthOperators.Delete<{itemType}>(items, ref length, ref rng);");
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
        string family = g.Kind == GeneKind.Integer ? "IntegerOperators" : "RealOperators";
        return $"global::GA.{family}.RandomUniform<{p.Scalar}>({scalars}, {Bounds(g)}, ref rng);";
    }

    internal static bool UsesGeometricSkip(GeneModel g)
    {
        // Sequence mutations happen once per gene with the rate itself: nothing to skip over.
        if (g.Kind == GeneKind.Enum || g.Mutation.Kind == OpKind.CustomMutation || g.IsSequenceMutated || g.ResetsItems) return false;
        // A gene sized at run time may be long; the skip overloads of the operators handle short spans as well.
        return g.Runtime || g.Count >= BernoulliThreshold;
    }

    private static bool UsesGeometricSkip(Placed p) => UsesGeometricSkip(p.Gene);

    private static string MutationCall(Placed p, string rateOrSkip)
    {
        var g = p.Gene;
        var op = g.Mutation;
        string t = p.Scalar;
        string span = p.ScalarsOf("genome");
        string family = g.Kind == GeneKind.Integer ? "IntegerOperators" : "RealOperators";
        if (g.Kind == GeneKind.Enum)
            return $"global::GA.EnumOperators.Reset(genome.__bits, {p.Offset}, {g.Count}, {g.EnumMembers.Length}, {rateOrSkip}, ref rng);";
        if (g.Kind == GeneKind.EnumSpan)
            return $"global::GA.EnumOperators.Reset<{g.ElementType}>({p.ItemsOf("genome")}, {MembersField(p)}, {rateOrSkip}, ref rng);";
        if (g.ResetsItems)
            return ResetItems(p.ItemsOf("genome"), g.ElementType, g.RandomMethod!, rateOrSkip, p.PerItem);
        return op.Kind switch
        {
            _ when op.Mix.Length > 0 => MixedSequenceCall(p, rateOrSkip),
            OpKind.Inversion or OpKind.Swap or OpKind.Insertion or OpKind.Scramble or OpKind.Displacement or OpKind.OrOpt => SequenceCall(p, op, rateOrSkip),
            OpKind.BitFlip => $"global::GA.BitOperators.Flip(genome.__bits, {p.Offset}, {g.Count}, {rateOrSkip}, ref rng);",
            OpKind.Gaussian => $"global::GA.RealOperators.Gaussian<{t}>({span}, {Bounds(p.Gene)}, {Literal(op.Parameter, t)}, {rateOrSkip}, ref rng);",
            OpKind.Polynomial => $"global::GA.RealOperators.Polynomial<{t}>({span}, {Bounds(p.Gene)}, {Literal(op.Parameter, t)}, {rateOrSkip}, ref rng);",
            OpKind.RandomReset => $"global::GA.{family}.RandomReset<{t}>({span}, {Bounds(p.Gene)}, {rateOrSkip}, ref rng);",
            OpKind.Creep => $"global::GA.IntegerOperators.Creep<{t}>({span}, {Bounds(p.Gene)}, {Long(op.Parameter)}, {rateOrSkip}, ref rng);",
            OpKind.CustomMutation => $"__Mutate<{op.CustomType}, {t}>({span}, {Bounds(p.Gene)}, {rateOrSkip}, ref rng);",
            _ => $"// unsupported mutation {op.Kind}",
        };
    }

    private static string SequenceCall(Placed p, OpModel op, string rate) =>
        $"global::GA.SequenceOperators.{op.Kind}<{p.Gene.ElementType}>({p.ItemsOf("genome")}, {rate}, ref rng);";

    /// <summary>Decides once whether the gene is mutated, then picks one of its mutations by weight and always applies it.</summary>
    private static string MixedSequenceCall(Placed p, string rate)
    {
        var mix = p.Gene.Mutation.Mix.AsArray();
        // Relative to the largest weight, so that the sum cannot overflow.
        double largest = mix.Max(m => m.Weight), sum = mix.Sum(m => m.Weight / largest), upTo = 0;
        var branches = new List<string>();
        foreach (var op in mix.Take(mix.Length - 1))
        {
            upTo += op.Weight / largest / sum;
            branches.Add($"if (pick < {Literal(upTo, "double")}) {SequenceCall(p, op, "1f")}");
        }
        branches.Add(SequenceCall(p, mix[mix.Length - 1], "1f"));
        return $"if (rng.NextDouble() < {rate}) {{ double pick = rng.NextDouble(); {string.Join(" else ", branches)} }}";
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
        string family = g.Kind == GeneKind.Integer ? "IntegerOperators" : "RealOperators";
        return op.Kind switch
        {
            OpKind.Uniform or OpKind.SinglePoint or OpKind.TwoPoint => $"global::GA.CrossoverOperators.{op.Kind}<{t}>({spans}, ref rng);",
            OpKind.Arithmetic => $"global::GA.{family}.Arithmetic<{t}>({spans}, ref rng);",
            OpKind.Blend => $"global::GA.RealOperators.Blend<{t}>({spans}, {Bounds(p.Gene)}, {Literal(op.Parameter, t)}, ref rng);",
            OpKind.Sbx => $"global::GA.RealOperators.Sbx<{t}>({spans}, {Bounds(p.Gene)}, {Literal(op.Parameter, t)}, ref rng);",
            OpKind.CustomCrossover => $"__Crossover<{op.CustomType}, {t}>({spans}, {Bounds(p.Gene)}, ref rng);",
            _ => $"// unsupported crossover {op.Kind}",
        };
    }
}
