using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using static GA.Generators.Layout;
using static GA.Generators.Text;

namespace GA.Generators;

/// <summary>
/// Writes the generated half of a genome. Like the Regex source generator, the output is meant to
/// be read: every gene accessor carries XML remarks (shown in IntelliSense) describing its storage,
/// domain and operators, and every operator call is preceded by a comment explaining it.
/// </summary>
internal static class Emitter
{
    private const string MemoryMarshal = "global::System.Runtime.InteropServices.MemoryMarshal";
    private const string Unsafe = "global::System.Runtime.CompilerServices.Unsafe";
    private const string GeneratedCode = "[global::System.CodeDom.Compiler.GeneratedCode(\"GA.Generators\", \"1.0.0\")]";
    private const string Never = "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]";
    private const string AggressiveInlining = "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]";
    private const int BernoulliThreshold = 8; // matches GeometricSkip.BernoulliThreshold

    /// <summary>A gene together with its byte offset in the record (bit-packed genes: its bit offset in the bit block).</summary>
    /// <param name="LengthOffset">Byte offset of the <c>int</c> length of a variable-length gene; -1 for the others.</param>
    private sealed record Placed(GeneModel Gene, int Offset, int LengthOffset = -1)
    {
        /// <summary>The C# keyword of the scalars the gene is stored as.</summary>
        public string Scalar => Gene.Storage.Keyword();
        /// <summary>A variable-length Span gene: its spans hold the current length, read from the record.</summary>
        public bool IsVariable => Gene.Variable is not null;
        /// <summary>Scalars per item.</summary>
        public int PerItem => Gene.Count / Math.Max(1, Gene.Length);
        /// <summary>The current length of a variable-length gene, as a variable.</summary>
        public string LengthOf(string instance) => $"{instance}.__Ref<int>({LengthOffset})";
        private string Items(string instance, string? items) =>
            items ?? (IsVariable ? LengthOf(instance) : Gene.Length.ToString(CultureInfo.InvariantCulture));
        /// <summary>All scalars of the gene as one span; of the first <paramref name="items"/> items, when given, or of the live items of a variable-length gene.</summary>
        public string ScalarsOf(string instance, string? items = null)
        {
            if (items is null && !IsVariable) return $"{instance}.__Span<{Scalar}>({Offset}, {Gene.Count})";
            string n = Items(instance, items);
            return $"{instance}.__Span<{Scalar}>({Offset}, {(PerItem == 1 ? n : $"{n} * {PerItem}")})";
        }
        /// <summary>The gene's items as a span of its item type (whole structs for struct items); the live ones of a variable-length gene.</summary>
        public string ItemsOf(string instance, string? items = null) => $"{instance}.__Span<{Gene.ElementType}>({Offset}, {Items(instance, items)})";
        /// <summary>All the room of a variable-length gene: <c>MaxLength</c> items.</summary>
        public string CapacityOf(string instance) => $"{instance}.__Span<{Gene.ElementType}>({Offset}, {Gene.Length})";
        /// <summary>Bit-packed (binary and enum genes): shares the bit block.</summary>
        public bool InBits => Gene.Storage == Storage.Bits;
        /// <summary>Where the gene is: a bit range of the bit block or a byte range of the record.</summary>
        public string Where => InBits
            ? $"bits [{Offset}, {Offset + Gene.Count})"
            : $"bytes [{Offset}, {Offset + (long)Gene.Count * Gene.Storage.Size()})";
    }

    /// <summary>A nested genome together with the byte offset of its block inside the record.</summary>
    private sealed record PlacedNested(NestedModel Nested, int Offset)
    {
        public int Size => (int)BlockSize(Nested);
        public string Range => $"[{Offset}, {Offset + Size})";
        /// <summary>A variable-length struct gene: its block starts with the length, then the items.</summary>
        public bool IsVariable => Nested.Variable is not null;
        /// <summary>Where the first item (or child) is.</summary>
        public int ItemsOffset => Offset + (IsVariable ? NestedLengthBytes : 0);
        /// <summary>The current length of a variable-length struct gene, as a variable.</summary>
        public string LengthOf(string instance) => $"{instance}.__Ref<int>({Offset})";
        /// <summary>The number of items in use: the live length of a variable-length gene, else <c>Length</c>.</summary>
        public string ItemCount(string instance) => IsVariable ? LengthOf(instance) : Nested.Length.ToString(CultureInfo.InvariantCulture);

        /// <summary>Expression for the view over child <paramref name="index"/> (an expression of type int, or null for the only child) of <paramref name="instance"/>.</summary>
        public string View(string instance, string? index = null) =>
            $"{Nested.ChildType}.Create(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref {instance}.__data, " +
            (index is null ? ItemsOffset.ToString(CultureInfo.InvariantCulture) : $"{ItemsOffset} + {index} * {Nested.ChildRecordSize}") + "))";
    }

    public static string Emit(GenomeModel model)
    {
        // ---- layout: one block per gene, see Layout.cs -------------------------------------
        var offsets = Place(model.Genes, out int words, out long ownBytes, out var lengthOffsets);
        int ownSize = (int)ownBytes;
        var placed = model.Genes.Select((gene, i) => new Placed(gene, offsets[i], lengthOffsets[i])).ToList();
        int bitCount = placed.Where(p => p.InBits).Sum(p => p.Gene.Count);
        var heuristic = OptionsHeuristic.Compute(model.Genes, model.Nested);
        // Nested genomes follow the own genes, one contiguous block each, in declaration order.
        var nestedOffsets = NestedOffsets(ownSize, model.Nested);
        var nested = model.Nested.Select((n, i) => new PlacedNested(n, nestedOffsets[i])).ToList();
        int recordSize = ownSize + (int)model.Nested.Sum(BlockSize);
        // Mutable units: what the mutation rate applies to (an enum gene is one unit, whatever its bit count).
        int geneCount = heuristic.Units;

        var w = new CodeWriter();
        OpenFile(w, model.Namespace, model.ContainingTypes);

        // Invalid genes are emitted as throwing stubs, so the generated members (and the interface) stay
        // valid; they are only left out when they would clash with user members (GA018).
        bool complete = model.ImplementsInterface;
        string genomeInterface = model.SelfEvaluating ? "ISelfEvaluatingGenome" : "IGenome";
        EmitLayoutComment(w, model, placed, nested, bitCount, words, heuristic, ownSize);
        w.Line(GeneratedCode);
        w.Line(complete
            ? $"ref partial struct {model.Name} : global::GA.{genomeInterface}<{model.Name}>"
            : $"ref partial struct {model.Name}");
        w.Open();

        // ---- storage ----------------------------------------------------------------------
        // The record layout lives only in Layout.cs: the bit block, one block per gene, then the nested genomes.
        w.Block($$"""
            // This individual's record in the population buffer: every gene lives at a fixed byte offset from here.
            private readonly ref byte __data;

            private {{model.Name}}(ref byte data) => this.__data = ref data;
            """);
        if (bitCount > 0)
        {
            w.Block($$"""

                // Bit block: {{Plural(bitCount, "bit")}}, bytes [0, {{8 * words}}) of the record.
                private readonly global::System.Span<ulong> __bits => {{MemoryMarshal}}.CreateSpan(ref {{Unsafe}}.As<byte, ulong>(ref this.__data), {{words}});
                """);
        }
        if (placed.Any(p => !p.InBits || p.Gene.Shape == GeneShape.BitSet) || nested.Any(n => n.Nested.Struct is not null))
            EmitReferenceHelpers(w);

        // ---- gene accessors ---------------------------------------------------------------
        foreach (var p in placed)
        {
            w.Line();
            EmitGeneDocs(w, p, heuristic.RateText, model.RandomMethod);
            EmitAccessor(w, p);
            if (p.IsVariable && complete) EmitLengthMembers(w, p.Gene.Name, p.Gene.Variable!, p.Gene.ElementType, p.CapacityOf("this"), p.LengthOf("this"));
        }
        foreach (var n in nested)
        {
            w.Line();
            EmitNestedDocs(w, n, heuristic.RateText);
            EmitNestedAccessor(w, n);
            if (n.IsVariable && complete)
                EmitLengthMembers(w, n.Nested.Name, n.Nested.Variable!, n.Nested.Struct!.Type, NestedCapacity(n, "this"), n.LengthOf("this"));
            if (n.Nested.Struct is not null) EmitItemView(w, n);
        }
        foreach (var stub in model.Stubs)
        {
            w.Line();
            w.Line("/// <remarks>This gene is invalid (see the GA diagnostics); the accessor throws.</remarks>");
            var a = stub.Accessors;
            string getter = a.GetModifiers is null ? "" : $" {Accessor(a.GetModifiers, "get", "throw null!")}";
            string setter = a.HasSetter ? $" {Accessor(a.SetModifiers, a.SetKeyword!, "throw null!")}" : "";
            w.Line($"{a.Modifiers} {stub.RefKind}{stub.PropertyType} {stub.Name} {{{getter}{setter} }}");
        }

        if (complete)
        {
            w.Line();
            w.Line("/// <summary>Size in bytes of one individual's record in the population buffer.</summary>");
            w.Line($"/// <remarks>{RecordSummary(placed, bitCount, words, nested, recordSize)}</remarks>");
            var structGenes = placed.Where(p => !p.Gene.ElementIsScalar && !p.InBits)
                .GroupBy(p => p.Gene.ElementType).Select(g => g.First()).ToList();
            if (structGenes.Count == 0 && nested.Count == 0)
            {
                w.Line($"public static int RecordSize => {recordSize};");
            }
            else
            {
                // Source structs with a non-default layout are rejected (GA029), but the layout of structs from
                // referenced assemblies is not visible to the generator. The JIT folds these checks to constants.
                w.Line("public static int RecordSize");
                w.Open();
                w.Line(AggressiveInlining);
                w.Line("get");
                w.Open();
                if (structGenes.Count > 0)
                    w.Line("// Gene items are reinterpreted as runs of scalars: their size must be exactly that of their fields.");
                foreach (var p in structGenes)
                {
                    int perItem = p.Gene.Count / Math.Max(1, p.Gene.Length);
                    w.Line($"if (global::System.Runtime.CompilerServices.Unsafe.SizeOf<{p.Gene.ElementType}>() != {perItem} * sizeof({p.Scalar}))");
                    w.Line($"    throw new global::System.InvalidOperationException(\"{TypeName(p.Gene.ElementType)} must be {perItem} contiguous {p.Scalar} values to be used as a gene item; it has a non-default struct layout.\");");
                }
                foreach (var n in nested.Where(n => n.Nested.Struct is not null))
                {
                    w.Line($"if ({Unsafe}.SizeOf<{n.Nested.Struct!.Type}>() != {n.Nested.ChildRecordSize})");
                    w.Line($"    throw new global::System.InvalidOperationException(\"{TypeName(n.Nested.Struct.Type)} must be {n.Nested.ChildRecordSize} bytes with its fields in declaration order to be used as a gene item.\");");
                }
                if (nested.Any(n => n.Nested.Struct is null))
                    w.Line("// Nested blocks sit at offsets baked in from each child's size; asking the child also runs its own layout checks.");
                foreach (var childType in nested.Select(n => n.Nested).Where(n => n.Struct is null).GroupBy(n => n.ChildType).Select(g => g.First()))
                {
                    w.Line($"if ({childType.ChildType}.RecordSize != {childType.ChildRecordSize})");
                    w.Line($"    throw new global::System.InvalidOperationException(\"{TypeName(childType.ChildType)} changed size: it must be {childType.ChildRecordSize} bytes.\");");
                }
                w.Line($"return {recordSize};");
                w.Close();
                w.Close();
            }

            w.Line();
            string units = placed.Any(p => p.Gene.IsSequenceMutated)
                ? "Independently mutable units: scalars, bits of binary genes, and one per enum, permutation or sequence-mutated gene"
                : "Independently mutable units: scalars, bits of binary genes, and one per enum gene";
            if (placed.Any(p => p.Gene.Variable is { MutatesLength: true }) || nested.Any(n => n.Nested.Variable is { MutatesLength: true }))
                units += ", plus one per variable-length gene for its length mutation (the items are counted at MaxLength)";
            w.Line($"/// <summary>{units}.</summary>");
            if (nested.Count > 0)
                w.Line("/// <remarks>Includes the units of every nested genome, once per child.</remarks>");
            w.Line($"public static int GeneCount => {geneCount};");
            EmitLayoutHash(w, model.Name, placed, nested);

            EmitRecommendedOptions(w, heuristic, nested);

            w.Block($$"""

                /// <summary>Creates a view over one individual's record in the population buffer. Nothing is copied.</summary>
                {{Never}}
                public static {{model.Name}} Create(ref byte record) => new {{model.Name}}(ref record);

                /// <summary>Copies every gene to <paramref name="destination"/>{{(nested.Count > 0 ? ", including those of nested genomes" : "")}}.</summary>
                public readonly void CopyTo({{model.Name}} destination)
                    => {{MemoryMarshal}}.CreateReadOnlySpan(ref this.__data, RecordSize).CopyTo({{MemoryMarshal}}.CreateSpan(ref destination.__data, RecordSize));

                static void global::GA.IGenome<{{model.Name}}>.Copy({{model.Name}} source, {{model.Name}} destination) => source.CopyTo(destination);
                """);

            EmitRandomize(w, model.Name, placed, nested, model.RandomMethod);
            EmitMutate(w, model.Name, placed, nested);
            EmitCrossover(w, model.Name, placed, nested);

            if (model.Fitness is { } fitness)
            {
                string signature = $"{fitness.MethodName}()";
                w.Block($$"""

                    /// <summary>Problem that scores this genome with its own <c>{{signature}}</c> method.</summary>
                    /// <remarks>Used by <c>GeneticAlgorithm.Create&lt;{{model.Name}}&gt;()</c>. For problems that need data, use a <c>[Problem]</c> class instead.</remarks>
                    public static global::GA.IProblem<{{model.Name}}> DefaultProblem => DefaultProblemImpl.Instance;

                    /// <summary>Wraps <c>{{signature}}</c> as a <see cref="global::GA.IProblem{TGenome}"/>.</summary>
                    private sealed class DefaultProblemImpl : global::GA.IProblem<{{model.Name}}>
                    """);
                w.Open();
                w.Line("public static readonly DefaultProblemImpl Instance = new();");
                w.Line();
                var (expr, doc) = OptionsCall(model.Options, model.Name, receiver: model.Name);
                EmitProblemMembers(w, model.Name, fitness, receiver: null, signature, expr, doc);
                w.Close();
            }
            else if (model.SelfEvaluating)
            {
                w.Block($$"""

                    /// <remarks>The genome's <c>[Fitness]</c> method is invalid (see the GA diagnostics); this property throws.</remarks>
                    public static global::GA.IProblem<{{model.Name}}> DefaultProblem => throw null!;
                    """);
            }

            EmitOperatorTrampolines(w, placed);

            if (!model.HasToString) EmitToString(w, model.Name, placed, nested);
        }

        w.Close();
        CloseFile(w, model.Namespace, model.ContainingTypes);
        return w.ToString();
    }

    private static void EmitReferenceHelpers(CodeWriter w)
    {
        w.Block($$"""

            // The offsets are constants, so after inlining an access is a single load or store.
            {{AggressiveInlining}}
            private readonly ref T __Ref<T>(int byteOffset) where T : unmanaged
                => ref {{Unsafe}}.As<byte, T>(ref {{Unsafe}}.Add(ref this.__data, byteOffset));

            {{AggressiveInlining}}
            private readonly global::System.Span<T> __Span<T>(int byteOffset, int length) where T : unmanaged
                => {{MemoryMarshal}}.CreateSpan(ref this.__Ref<T>(byteOffset), length);
            """);
    }

    /// <summary><c>Set{Name}Length</c> and <c>{Name}MaxLength</c> of a variable-length gene.</summary>
    private static void EmitLengthMembers(CodeWriter w, string name, VariableLength v, string itemType, string capacity, string length)
    {
        w.Block($$"""

            /// <summary>Sets the number of items of <see cref="{{name}}"/>, between {{v.Min}} and {{v.Max}}.</summary>
            /// <remarks>
            /// Items that a shorter length drops are cleared. A longer length adds items that are all zero bytes, which may lie
            /// outside the domain: write them.
            /// </remarks>
            /// <exception cref="global::System.ArgumentOutOfRangeException"><paramref name="length"/> is outside [{{v.Min}}, {{v.Max}}].</exception>
            public readonly void {{Parser.SetLengthName(name)}}(int length)
            {
                if (length < {{v.Min}} || length > {{v.Max}})
                    throw new global::System.ArgumentOutOfRangeException(nameof(length), length, "{{name}} holds between {{v.Min}} and {{v.Max}} items.");
                global::GA.VariableLengthOperators.SetLength<{{itemType}}>({{capacity}}, ref {{length}}, length);
            }

            /// <summary>The most items <see cref="{{name}}"/> can hold: its <c>MaxLength</c>.</summary>
            public const int {{Parser.MaxLengthName(name)}} = {{v.Max}};
            """);
    }

    /// <summary>All the room of a variable-length struct gene.</summary>
    private static string NestedCapacity(PlacedNested n, string instance) =>
        $"{instance}.__Span<{n.Nested.Struct!.Type}>({n.ItemsOffset}, {n.Nested.Length})";

    /// <summary>Picks a uniform length in [MinLength, MaxLength] and clears the items past it.</summary>
    private static string RandomLength(VariableLength v, string capacity, string length) =>
        $"{{ int length = {v.Min} + rng.NextInt({v.Max - v.Min + 1}); {capacity}.Slice(length).Clear(); {length} = length; }}";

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
        foreach (var p in placed)
        {
            if (p.Gene.Variable is { } v)
            {
                w.Line($"// {p.Gene.Name}: length at byte {p.LengthOffset}, uniform in [{v.Min}, {v.Max}]; the items past it stay zero.");
                w.Line(RandomLength(v, p.CapacityOf("genome"), p.LengthOf("genome")));
            }
            w.Line(p.Gene.RandomMethod is not null ? $"// {p.Gene.Name}: {p.Where}, every item from {ShortCall(p.Gene.RandomMethod)}."
                : p.Gene.Kind == GeneKind.Permutation
                ? $"// {p.Gene.Name}: {p.Where}, random permutation of 0..{p.Gene.Length - 1} (Fisher-Yates)."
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
        foreach (var p in placed)
        {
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
        EmitCrossover(w, name, fields, none);
        EmitOperatorTrampolines(w, fields);
        w.Close();
    }

    /// <summary>The file header, then the namespace and containing types the generated type is nested in.</summary>
    private static void OpenFile(CodeWriter w, string? ns, EquatableArray<ContainingTypeModel> containingTypes)
    {
        w.Block("""
            // <auto-generated/>
            #nullable enable
            #pragma warning disable CS1591

            """);
        if (ns is not null)
        {
            w.Line($"namespace {ns}");
            w.Open();
        }
        foreach (var c in containingTypes)
        {
            w.Line($"{c.Keyword} {c.Name}");
            w.Open();
        }
    }

    private static void CloseFile(CodeWriter w, string? ns, EquatableArray<ContainingTypeModel> containingTypes)
    {
        foreach (var _ in containingTypes) w.Close();
        if (ns is not null) w.Close();
    }

    public static string EmitProblem(ProblemModel model)
    {
        var w = new CodeWriter();
        OpenFile(w, model.Namespace, model.ContainingTypes);

        w.Line("// -----------------------------------------------------------------------------");
        w.Line($"// Problem {model.Name} evaluates:");
        foreach (var f in model.Fitness)
        {
            string genome = ShortName(f.GenomeType!);
            w.Line($"//   {genome,-24} with {f.MethodName}({f.ArgumentPrefix}{genome}){(f.FitnessMember is null ? "" : "." + f.FitnessMember)}, {(f.Minimize ? "minimized" : "maximized")}");
            var constraints = f.ConstraintMembers.Select(c => $"{f.MethodName}.{c}")
                .Concat(model.Constraints.Where(c => c.GenomeType == f.GenomeType).Select(c => c.MethodName)).ToList();
            if (constraints.Count > 0)
                w.Line($"//   {"",-24}   subject to {string.Join(", ", constraints)} (Deb's feasibility rules)");
            if (model.Repairs.FirstOrDefault(r => r.GenomeType == f.GenomeType) is { } repair)
                w.Line($"//   {"",-24}   repaired by {repair.MethodName}() before evaluation");
            if (model.Randomizers.FirstOrDefault(r => r.GenomeType == f.GenomeType) is { } random)
                w.Line($"//   {"",-24}   initial population created by {random.MethodName}()");
            if (model.Initializers.FirstOrDefault(r => r.GenomeType == f.GenomeType) is { } init)
                w.Line($"//   {"",-24}   initial population seeded by {init.MethodName}()");
        }
        w.Block("""
            //
            // The engine calls IProblem<T>.Evaluate once per chunk of individuals; the loop below
            // calls the fitness method directly (no virtual call per individual). Chunks are evaluated
            // in parallel, so fitness methods must be safe to run concurrently.
            // -----------------------------------------------------------------------------
            """);
        w.Line(GeneratedCode);
        string interfaces = string.Join(", ", model.Fitness.Select(f => $"global::GA.IProblem<{f.GenomeType}>"));
        w.Line(model.Fitness.Length == 0 ? $"partial class {model.Name}" : $"partial class {model.Name} : {interfaces}");
        w.Open();
        bool first = true;
        foreach (var f in model.Fitness)
        {
            if (!first) w.Line();
            first = false;
            string signature = $"{f.MethodName}({ShortName(f.GenomeType!)})";
            var options = model.Options.FirstOrDefault(o => o.GenomeType == f.GenomeType)
                ?? model.Options.FirstOrDefault(o => o.GenomeType is null);
            var (expr, doc) = OptionsCall(options, f.GenomeType!, receiver: "this");
            EmitProblemMembers(w, f.GenomeType!, f, receiver: "this", signature, expr, doc, explicitInterface: true);
            EmitConstraintMembers(w, f.GenomeType!, f, model.Constraints.Where(c => c.GenomeType == f.GenomeType).ToList());
            if (model.Repairs.FirstOrDefault(r => r.GenomeType == f.GenomeType) is { } repair)
                EmitRepair(w, f.GenomeType!, repair);
            if (model.Initializers.FirstOrDefault(r => r.GenomeType == f.GenomeType) is { } initialize)
                EmitInitialize(w, f.GenomeType!, initialize);
            if (model.Randomizers.FirstOrDefault(r => r.GenomeType == f.GenomeType) is { } randomize)
                EmitRepair(w, f.GenomeType!, randomize, "Randomize", "of the initial population, instead of the genome's own Randomize");
        }
        foreach (var workspace in model.Workspaces) EmitWorkspace(w, workspace);
        if (model.Constraints.Length > 0 || model.Fitness.Any(f => f.ConstraintMembers.Length > 0))
        {
            w.Block($$"""

                /// <summary>A constraint's value as a violation: &lt;= 0 is satisfied (0), NaN is infinitely violated.</summary>
                {{AggressiveInlining}}
                private static double __Violation(double value) => value > 0 ? value : double.IsNaN(value) ? double.PositiveInfinity : 0;
                """);
        }
        w.Close();

        CloseFile(w, model.Namespace, model.ContainingTypes);
        return w.ToString();
    }

    /// <summary>Emits Goal and the batched Evaluate loop of an <c>IProblem&lt;TGenome&gt;</c> implementation.</summary>
    private static void EmitProblemMembers(
        CodeWriter w, string genomeType, FitnessModel f, string? receiver, string signature,
        string optionsExpression, string optionsDoc, bool explicitInterface = false)
    {
        string iface = $"global::GA.IProblem<{genomeType}>";
        string goalName = explicitInterface ? $"{iface}.Goal" : "Goal";
        string optionsName = explicitInterface ? $"{iface}.CreateOptions" : "CreateOptions";
        string evaluateName = explicitInterface ? $"{iface}.Evaluate" : "Evaluate";
        string modifier = explicitInterface ? "" : "public ";

        string source = f.FitnessMember is null ? "of" : $"on <c>{f.FitnessMember}</c>, returned by";
        string scores = f.Minimize
            ? "the result is negated because the goal is Minimize."
            : "the goal is Maximize, so the result is used as is.";
        w.Block($$"""
            /// <summary>Taken from the <c>[Fitness]</c> attribute {{source}} <c>{{Xml(signature)}}</c>.</summary>
            {{modifier}}global::GA.Goal {{goalName}} => global::GA.Goal.{{(f.Minimize ? "Minimize" : "Maximize")}};

            /// <summary>GA parameters used when none are passed to the engine.</summary>
            /// <remarks>{{optionsDoc}}</remarks>
            {{modifier}}global::GA.GaOptions {{optionsName}}() => {{optionsExpression}};

            /// <summary>Scores individuals [<paramref name="start"/>, <paramref name="end"/>) with <c>{{Xml(signature)}}</c>.</summary>
            /// <remarks>
            /// Scores are canonical (higher is better): {{scores}}
            /// NaN is mapped to negative infinity so a broken individual never wins a tournament.
            /// </remarks>
            {{modifier}}void {{evaluateName}}(global::GA.PopulationStorage population, global::System.Span<double> scores, int start, int end)
            """);
        w.Open();
        OpenLoop(w, genomeType, f.Extra.Workspaces);
        w.Line("// The genome is a view over the population storage: nothing is copied.");
        EmitScore(w, f, receiver);
        w.Close();
        w.Close();
    }

    /// <summary>Emits the loop over a chunk; the thread's workspaces are looked up once, before it.</summary>
    private static void OpenLoop(CodeWriter w, string genomeType, IEnumerable<string> workspaces)
    {
        foreach (string workspace in workspaces.Distinct())
            w.Line($"var {WorkspaceModel.Local(workspace)} = this.{WorkspaceModel.Property(workspace)};");
        w.Line("for (int i = start; i < end; i++)");
        w.Open();
        w.Line($"var genome = population.View<{genomeType}>(i);");
    }

    /// <summary>Calls the [Fitness] or [Evaluate] method (whose <c>result</c> stays in scope) and stores the canonical score.</summary>
    private static void EmitScore(CodeWriter w, FitnessModel f, string? receiver)
    {
        // The genome is a local, so 'in' and 'ref readonly' parameters get a variable (CS9193).
        string call = receiver is null
            ? $"{f.ArgumentPrefix}genome.{f.MethodName}()"
            : $"{receiver}.{f.MethodName}({f.ArgumentPrefix}genome{f.Extra.Text})";
        if (f.FitnessMember is not null)
        {
            w.Line($"var result = {call};");
            call = $"(double)result.{f.FitnessMember}"; // before negating: an int has no -int.MinValue
        }
        w.Line($"double score = {(f.Minimize ? "-" : "")}{call};");
        w.Line("scores[i] = double.IsNaN(score) ? double.NegativeInfinity : score;");
    }

    /// <summary>The thread's object of a [Workspace] method.</summary>
    private static void EmitWorkspace(CodeWriter w, WorkspaceModel workspace)
    {
        string type = $"global::System.Threading.ThreadLocal<{workspace.Type}>";
        string property = WorkspaceModel.Property(workspace.MethodName), field = property + "_threads";
        w.Block($$"""

            private {{type}}? {{field}};

            /// <summary>The object that <c>{{workspace.MethodName}}()</c> created for this thread and problem; created when first needed.</summary>
            private {{workspace.Type}} {{property}}
                => ({{field}} ?? global::System.Threading.Interlocked.CompareExchange(ref {{field}}, new {{type}}({{workspace.MethodName}}), null) ?? {{field}}).Value!;
            """);
    }

    /// <summary>HasConstraints and the batched EvaluateConstraints loop, summing every [Constraint] method of the genome.</summary>
    /// <remarks>With an [Evaluate] method that has constraints, also the loop that gets scores and violations from one call.</remarks>
    private static void EmitConstraintMembers(CodeWriter w, string genomeType, FitnessModel f, List<ConstraintModel> constraints)
    {
        if (constraints.Count == 0 && f.ConstraintMembers.Length == 0) return;
        string iface = $"global::GA.IProblem<{genomeType}>";
        string names = string.Join(", ", f.ConstraintMembers.Select(c => $"<c>{f.MethodName}().{c}</c>").Concat(constraints.Select(c => $"<c>{c.MethodName}</c>")));
        var workspaces = constraints.SelectMany(c => c.Extra.Workspaces).ToList();
        if (f.ConstraintMembers.Length > 0) workspaces.InsertRange(0, f.Extra.Workspaces);

        w.Block($$"""

            /// <summary>True: violations come from {{names}}.</summary>
            bool {{iface}}.HasConstraints => true;

            /// <summary>Sums the violations of {{names}} for individuals [<paramref name="start"/>, <paramref name="end"/>).</summary>
            /// <remarks>
            /// Each value &lt;= 0 counts as satisfied (0) and NaN as infinitely violated. The engine ranks genomes by
            /// total violation first and fitness second, so feasible genomes always beat infeasible ones.
            /// </remarks>
            void {{iface}}.EvaluateConstraints(global::GA.PopulationStorage population, global::System.Span<double> violations, int start, int end)
            """);
        w.Open();
        OpenLoop(w, genomeType, workspaces);
        if (f.ConstraintMembers.Length > 0) w.Line($"var result = this.{f.MethodName}({f.ArgumentPrefix}genome{f.Extra.Text});");
        EmitViolation();
        w.Close();
        w.Close();

        if (f.ConstraintMembers.Length == 0) return;
        w.Block($$"""

            /// <summary>Scores and violations of individuals [<paramref name="start"/>, <paramref name="end"/>) with one call of <c>{{f.MethodName}}</c> each. This is what the engine calls.</summary>
            void {{iface}}.Evaluate(global::GA.PopulationStorage population, global::System.Span<double> scores, global::System.Span<double> violations, int start, int end)
            """);
        w.Open();
        OpenLoop(w, genomeType, workspaces);
        EmitScore(w, f, "this");
        EmitViolation();
        w.Close();
        w.Close();

        void EmitViolation()
        {
            w.Line("double total = 0;");
            foreach (string member in f.ConstraintMembers)
                w.Line($"total += __Violation(result.{member});");
            foreach (var c in constraints)
                w.Line($"total += __Violation(this.{c.MethodName}({c.ArgumentPrefix}genome{c.Extra.Text}));");
            w.Line("violations[i] = total;");
        }
    }

    private static void EmitRepair(CodeWriter w, string genomeType, RepairModel r, string member = "Repair", string when = "before they are evaluated")
    {
        string iface = $"global::GA.IProblem<{genomeType}>";
        w.Block($$"""

            /// <summary>Calls <c>{{r.MethodName}}</c> on individuals [<paramref name="start"/>, <paramref name="end"/>) {{when}}.</summary>
            void {{iface}}.{{member}}(global::GA.PopulationStorage population, int start, int end, ulong seed, ulong stream)
            """);
        w.Open();
        OpenLoop(w, genomeType, r.Extra.Workspaces);
        if (r.Extra.TakesRng)
        {
            w.Block("""
                // One generator per individual: results don't depend on how chunks are split between threads.
                var rng = new global::GA.Rng(seed, stream, (ulong)i);
                """);
        }
        w.Line($"this.{r.MethodName}({r.ArgumentPrefix}genome{r.Extra.Text});");
        w.Close();
        w.Close();
    }

    private static void EmitInitialize(CodeWriter w, string genomeType, InitializeModel r)
    {
        string iface = $"global::GA.IProblem<{genomeType}>";
        w.Block($$"""

            /// <summary>Calls <c>{{r.MethodName}}</c> on individuals [<paramref name="start"/>, <paramref name="end"/>) of the initial population, after they were randomized.</summary>
            void {{iface}}.Initialize(global::GA.PopulationStorage population, int start, int end, ulong seed, ulong stream)
            """);
        w.Open();
        w.Line("for (int i = start; i < end; i++)");
        w.Open();
        w.Line($"var genome = population.View<{genomeType}>(i);");
        if (r.TakesRng) w.Line("var rng = new global::GA.Rng(seed, stream, (ulong)i);");
        w.Line($"this.{r.MethodName}({r.ArgumentPrefix}genome{(r.TakesIndex ? ", i" : "")}{(r.TakesRng ? ", ref rng" : "")});");
        w.Close();
        w.Close();
    }

    /// <summary>Expression and remarks for <c>CreateOptions()</c>, given the [Options] method that applies (if any).</summary>
    private static (string Expression, string Doc) OptionsCall(OptionsModel? options, string genomeType, string receiver)
    {
        string defaults = $"{genomeType}.RecommendedOptions";
        string genome = ShortName(genomeType);
        if (options is null)
            return (defaults,
                $"No <c>[Options]</c> method, so this is <c>{Xml(genome)}.RecommendedOptions</c>, derived from the genome's complexity. " +
                "Add <c>[Options] GaOptions Options(GaOptions defaults) =&gt; defaults with { ... };</c> to change it.");

        string target = options.GenomeType is null ? "<c>[Options]</c>" : $"<c>[Options(typeof({Xml(genome)}))]</c>";
        return options.TakesDefaults
            ? ($"{receiver}.{options.MethodName}({defaults})",
               $"Calls {target} <c>{options.MethodName}(defaults)</c> with <c>{Xml(genome)}.RecommendedOptions</c> as the defaults.")
            : ($"{receiver}.{options.MethodName}()",
               $"Calls {target} <c>{options.MethodName}()</c>; the generated <c>{Xml(genome)}.RecommendedOptions</c> are not used.");
    }

    /// <summary>
    /// Identifies the record layout for checkpoints. An explicit implementation, so the name stays free for user members.
    /// A nested genome contributes its own hash at run time.
    /// </summary>
    private static void EmitLayoutHash(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested)
    {
        var text = new StringBuilder();
        foreach (var p in placed)
        {
            Describe(p.Gene, p.Offset);
            if (p.Gene.Variable is { } v) text.Append($"length {p.LengthOffset}|variable {v.Min}..{v.Max}\n");
        }
        foreach (var n in nested)
        {
            text.Append($"{n.Nested.Name}|{n.Offset}|{n.Nested.Length}|{n.Nested.ChildRecordSize}")
                .Append(n.Nested.Variable is { } v ? $"|variable {v.Min}..{v.Max}" : "").Append('\n');
            if (n.Nested.Struct is { } item)
                for (int i = 0; i < item.Fields.Length; i++) Describe(item.Fields[i], item.Offsets[i]);
        }
        ulong hash = 14695981039346656037; // FNV-1a
        foreach (char c in text.ToString()) hash = unchecked((hash ^ c) * 1099511628211);

        string value = $"0x{hash:X16}UL";
        foreach (var n in nested.Where(n => n.Nested.Struct is null))
            value = $"global::GA.GenomeLayout.Combine({value}, global::GA.GenomeLayout.Of<{n.Nested.ChildType}>())";
        w.Line();
        w.Line("// Identifies the names, positions, types and domains of the genes: a checkpoint of another layout is rejected.");
        w.Line($"static ulong global::GA.IGenome<{name}>.LayoutHash => {value};");

        // The bits of a double, because its text differs between the runtimes a generator can run on.
        void Describe(GeneModel g, int offset) => text.Append(string.Join("|",
            g.Name, g.Kind, g.Storage, g.ValueStorage, g.ElementType, offset.ToString(CultureInfo.InvariantCulture),
            g.Length.ToString(CultureInfo.InvariantCulture), g.Count.ToString(CultureInfo.InvariantCulture),
            BitConverter.DoubleToInt64Bits(g.Domain.Min).ToString(CultureInfo.InvariantCulture), BitConverter.DoubleToInt64Bits(g.Domain.Max).ToString(CultureInfo.InvariantCulture),
            g.Domain.IntegerMin.ToString(CultureInfo.InvariantCulture), g.Domain.IntegerMax.ToString(CultureInfo.InvariantCulture),
            g.Gray, string.Join(",", g.EnumMembers)))
            .Append(g.Kind == GeneKind.Binary && g.IsInteger ? "|runs" : "") // how BitCodec maps codes to integers; change it with the mapping
            .Append('\n');
    }

    private static void EmitRecommendedOptions(CodeWriter w, OptionsHeuristic o, List<PlacedNested> nested)
    {
        w.Line();
        w.Line("/// <summary>GA parameters derived from this genome's complexity; used when no options are given.</summary>");
        w.Line("/// <remarks>");
        w.Line("/// <code>");
        foreach (var (key, value) in o.Explain())
            w.Line($"/// {key.PadRight(15)} {Xml(value)}");
        if (nested.Count > 0)
            w.Line($"/// {"Nested".PadRight(15)} {Xml("D and U include " + string.Join(", ", nested.Select(n => n.Nested.IsSpan ? $"{n.Nested.Name} × {n.Nested.Length}" : n.Nested.Name)) + ": each child counts in full")}");
        w.Block($$"""
            /// </code>
            /// Customise per problem with an <c>[Options]</c> method, e.g. <c>defaults with { PopulationSize = 1000 }</c>,
            /// or per run with <c>new GeneticAlgorithm&lt;T&gt;(problem, o =&gt; o with { Seed = 1 })</c>.
            /// </remarks>
            public static global::GA.GaOptions RecommendedOptions { get; } = new()
            {
                PopulationSize = {{o.PopulationSize}},
                EliteCount = {{o.EliteCount}},
                Selection = global::GA.Selection.Tournament({{o.TournamentSize}}),
                MutationRate = global::GA.Rate.Fixed({{Literal(o.MutationRate, "float")}}),
                CrossoverRate = {{Literal(o.CrossoverRate, "float")}},
                MaxGenerations = {{o.MaxGenerations}},
            };
            """);
    }

    private static string RecordSummary(List<Placed> placed, int bitCount, int words, List<PlacedNested> nested, int recordSize)
    {
        var parts = new List<string>();
        if (bitCount > 0) parts.Add($"{Plural(bitCount, "bit")} in {Plural(words, "ulong")} at byte 0");
        foreach (var p in placed.Where(p => !p.InBits).OrderBy(p => p.Offset))
            parts.Add(p.IsVariable ? $"{p.Gene.Name} at byte {p.Offset} (its length at byte {p.LengthOffset})" : $"{p.Gene.Name} at byte {p.Offset}");
        foreach (var n in nested)
            parts.Add(n.IsVariable ? $"nested {n.Nested.Name} at byte {n.Offset} ({n.Size} bytes, its length first)" : $"nested {n.Nested.Name} at byte {n.Offset} ({n.Size} bytes)");
        return parts.Count == 0 ? "Empty record." : $"{string.Join(", ", parts)}; {recordSize} bytes in all (padded to a multiple of 8).";
    }

    // ---- documentation --------------------------------------------------------------------

    private static void EmitLayoutComment(
        CodeWriter w, GenomeModel model, List<Placed> placed, List<PlacedNested> nested, int bitCount, int words, OptionsHeuristic heuristic, int ownSize)
    {
        var rows = placed.SelectMany(p => p.IsVariable
            ? new[] { new[] { $"bytes [{p.LengthOffset}, {p.LengthOffset + 4})", p.Gene.Name + " length", $"int, the current length of {p.Gene.Name}" }, new[] { p.Where, p.Gene.Name, TypeText(p) } }
            : new[] { new[] { p.Where, p.Gene.Name, TypeText(p) } }).ToList();
        var header = new[] { "Where", "Gene", "Type" };
        var widths = Enumerable.Range(0, header.Length)
            .Select(i => rows.Select(r => r[i].Length).DefaultIfEmpty(0).Max())
            .Select((wd, i) => Math.Max(wd, header[i].Length))
            .ToArray();
        string Row(string[] cells) => "//   " + string.Join("   ", cells.Select((c, i) => c.PadRight(widths[i]))).TrimEnd();

        w.Line("// -----------------------------------------------------------------------------");
        w.Line($"// Genome layout of {model.Name} (one individual):");
        w.Line("//");
        w.Line(Row(header));
        foreach (var r in rows) w.Line(Row(r));
        if (nested.Count > 0)
        {
            // The nested genomes follow the own genes (bytes [0, ownSize)), one contiguous block of child records each.
            var nestedRows = nested.Select(n => new[] { "bytes " + n.Range, n.Nested.Name, NestedTypeText(n) }).ToList();
            var nestedHeader = new[] { "Block", "Gene", "Type" };
            var nestedWidths = Enumerable.Range(0, nestedHeader.Length)
                .Select(i => Math.Max(nestedHeader[i].Length, nestedRows.Max(r => r[i].Length))).ToArray();
            string NestedRow(string[] cells) => "//   " + string.Join("   ", cells.Select((c, i) => c.PadRight(nestedWidths[i]))).TrimEnd();
            w.Line("//");
            w.Line($"//   Nested genomes follow the own genes (bytes [0, {ownSize}) of the record), each a block of child records:");
            w.Line(NestedRow(nestedHeader));
            foreach (var r in nestedRows) w.Line(NestedRow(r));
        }
        w.Line("//");
        int Scalars(Storage storage) => placed.Where(p => p.Gene.Storage == storage).Sum(p => p.Gene.Count);
        // The other integer types are listed only when used.
        string others = string.Concat(new[] { Storage.SByte, Storage.Byte, Storage.Int16, Storage.UInt16, Storage.UInt32, Storage.Int64, Storage.UInt64 }
            .Where(s => Scalars(s) > 0).Select(s => $"{Scalars(s)} {s.Keyword()}, "));
        w.Line($"//   Totals: {Scalars(Storage.Single)} float, {Scalars(Storage.Double)} double, {Scalars(Storage.Int32)} int, {others}" +
               $"{bitCount} bits ({Plural(words, "ulong word")}) = {heuristic.Units} mutable units.");
        if (nested.Count > 0)
            w.Line($"//   The units above and the recommended options include the nested genomes, each counted once per child.");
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
            lines.Add(("Encoding", $"permutation of 0..{g.Length - 1} stored as ints; every operator keeps each value exactly once"));
            lines.Add(("Initial", "uniformly random permutation (Fisher-Yates)"));
            lines.Add(("Complexity", $"{g.Length} decision variables, 1 mutable unit"));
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
            lines.Add(("Domain", g.Kind == GeneKind.Binary || g.Count == 1 ? Domain(p) : $"{Domain(p)} for every scalar"));
            lines.Add(("Initial", g.RandomMethod is not null ? $"every item from {ShortCall(g.RandomMethod)}" : g.Kind == GeneKind.Binary ? "uniform random bits" : "uniform random in the domain"));
            if (g.IsSequenceMutated)
                lines.Add(("Complexity", $"{g.Count} decision variables, 1 mutable unit (the gene is mutated as a whole)"));
        }
        if (g.Variable is { } variable)
        {
            lines.Insert(2, ("Length", $"variable, {variable.Min} to {variable.Max} items; the current length is an int at byte {p.LengthOffset}"));
            lines.Insert(3, ("", $"room for {variable.Max} items; those past the length are always zero"));
            int initial = lines.FindIndex(l => l.Item1 == "Initial");
            lines[initial] = ("Initial", $"length uniform in [{variable.Min}, {variable.Max}], then {lines[initial].Item2}");
        }
        if (randomMethod is not null) // the genome's [Random] method constructs all genes
            lines[lines.FindIndex(l => l.Item1 == "Initial")] = ("Initial", $"written by the genome's [Random] method {randomMethod}");
        lines.Add(("Mutation", MutationText(p, brief: false)));
        lines.Add(("", g.Kind switch
        {
            _ when g.IsSequenceMutated => $"at most once per gene, with probability = mutation rate (default {defaultRate}); moves whole items",
            _ when g.ResetsItems => $"each item independently, with probability = mutation rate × {g.Count / g.Length} (default {defaultRate} per scalar)",
            GeneKind.Enum => $"each enum gene with probability = mutation rate (default {defaultRate})",
            GeneKind.Binary or GeneKind.Bool => "each bit independently, with probability = mutation rate",
            _ => $"each scalar independently, with probability = mutation rate (default {defaultRate})",
        }));
        if (g.MutationRateFactor != 1)
            lines.Add(("", g.MutationRateFactor == 0
                ? "MutationRateFactor = 0: never mutated (crossover still applies)"
                : $"MutationRateFactor = {Number(g.MutationRateFactor)}: effective rate = min(1, mutation rate × {Number(g.MutationRateFactor)})"));
        if (g.IsSequenceMutated && g.Kind != GeneKind.Permutation)
            lines.Add(("", g.IsVariable() ? "only rearranges existing values: new values come from crossover, length mutation and initialisation"
                : "only rearranges existing values: new values come from crossover and initialisation"));
        if (g.Variable is { } lengths) lines.Add(("Length", LengthMutationText(lengths, g.MutationRateFactor, brief: false)));
        lines.Add(("Crossover", CrossoverText(p, brief: false)));
        if (g.Mutation.IsDefault || g.Crossover.IsDefault)
            lines.Add(("", g.IsVariable() ? $"defaults for variable-length {g.Kind.Label()} genes; override with an operator attribute"
                : $"defaults for {g.Kind.Label()} genes; override with an operator attribute"));

        w.Line("/// <remarks>");
        w.Line("/// <para>Generated view into the genome's flat storage: reads and writes go straight to the population arrays.</para>");
        if (g.Variable is { } v)
            w.Line($"/// <para>Variable length: the span holds {v.Min} to {v.Max} items, and its <c>Length</c> is the current length. Change it with <c>{Parser.SetLengthName(g.Name)}</c>, which clears dropped items; new items start as zero bytes, so write them. Items past the length stay zero, so copies and duplicate checks see equal genes as equal.</para>");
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
                ? "MutationRateFactor = 0: never mutated (crossover still applies)"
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
        w.Line("/// <remarks>");
        w.Line($"/// <para>A view into the parent's record: {(g.IsSpan ? "each child" : "the child")} reads and writes the parent's own bytes, nothing is copied.</para>");
        if (g.Variable is { } variable)
            w.Line($"/// <para>Variable length: the span holds {variable.Min} to {variable.Max} items, and its <c>Length</c> is the current length. Change it with <c>{Parser.SetLengthName(g.Name)}</c>, which clears dropped items; new items start as zero bytes, so write them. Items past the length stay zero.</para>");
        w.Line("/// <code>");
        foreach (var (key, value) in lines)
            w.Line($"/// {key.PadRight(10)} {Xml(value)}");
        w.Line("/// </code>");
        w.Line("/// </remarks>");
    }

    private static void EmitNestedAccessor(CodeWriter w, PlacedNested n)
    {
        var g = n.Nested;
        var a = g.Accessors;
        string get = g.IsSpan
            ? $"new global::GA.GenomeSpan<{g.ChildType}>(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref this.__data, {n.Offset}), {g.Length})"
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
        w.Line($"{a.Modifiers} {type} {g.Name}");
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
        int perItem = p.InBits ? 0 : g.Count / Math.Max(1, g.Length);
        string span = g.PropertyType.StartsWith("global::System.ReadOnlySpan<", StringComparison.Ordinal) ? "ReadOnlySpan" : "Span";
        string items = g.ElementIsScalar || p.InBits || g.Kind == GeneKind.EnumSpan ? "" : $" ({perItem} {p.Scalar}s each)";
        return g.Shape switch
        {
            GeneShape.Span when g.Kind == GeneKind.Permutation => $"{span}<int>, permutation of 0..{g.Length - 1} (D = {g.Length}, U = 1)",
            GeneShape.Span when g.Variable is { } v => $"{span}<{element}>, {v.Min}..{v.Max} × {element}{items} (variable{(g.IsSequenceMutated ? $", U = {(v.MutatesLength ? 2 : 1)}" : "")})",
            GeneShape.Span when g.IsSequenceMutated => $"{span}<{element}>, {g.Length} × {element}{items} (U = 1)",
            GeneShape.Span => $"{span}<{element}>, {g.Length} × {element}{items}",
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
        : p.Gene.Kind == GeneKind.Permutation ? $"permutations of 0..{p.Gene.Length - 1}"
        : p.Gene.IsInteger ? $"[{Text.Integer(p.Gene.Domain.IntegerMin)}, {Text.Integer(p.Gene.Domain.IntegerMax)}]"
        : $"[{Number(p.Gene.Domain.Min)}, {Number(p.Gene.Domain.Max)}]";

    private static string MemberName(string fullyQualified) => fullyQualified.Substring(fullyQualified.LastIndexOf('.') + 1).TrimStart('@');

    private static string MutationText(Placed p, bool brief)
    {
        var mix = p.Gene.Mutation.Mix.AsArray();
        if (mix.Length == 0) return MutationText(p, p.Gene.Mutation, brief);
        double largest = mix.Max(m => m.Weight), sum = mix.Sum(m => m.Weight / largest);
        return "one of: " + string.Join(brief ? ", " : "; ", mix.Select(m => $"{MutationText(p, m, brief)} ({Number(Math.Round(100 * (m.Weight / largest) / sum, 1))}%)"));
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
                    : $"cut-and-splice: a prefix of parent A, then a suffix of parent B cut at a point that keeps the length in [{v.Min}, {v.Max}]; items move whole";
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
                w.Line($"var {SkipName(factors, f)} = new global::GA.GeometricSkip({rate});");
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

    private static List<MutationStep> BuildMutationSteps(List<Placed> placed, List<PlacedNested> nested, List<double> factors)
    {
        // Group contiguous bit-flip (binary) genes in the bit block so a whole run flips in a single pass.
        var bitFlipRuns = new Dictionary<Placed, List<Placed>>();
        var coveredBitFlip = new HashSet<Placed>();
        List<Placed>? currentRun = null;
        int runEnd = -1;
        foreach (var p in placed.Where(p => p.InBits).OrderBy(p => p.Offset))
        {
            if (p.Gene.Mutation.Kind == OpKind.BitFlip && p.Gene.MutationRateFactor != 0)
            {
                if (currentRun is not null && p.Offset == runEnd && p.Gene.MutationRateFactor == currentRun[0].Gene.MutationRateFactor)
                {
                    currentRun.Add(p);
                    coveredBitFlip.Add(p);
                    runEnd += p.Gene.Count;
                }
                else
                {
                    currentRun = [p];
                    bitFlipRuns[p] = currentRun;
                    runEnd = p.Offset + p.Gene.Count;
                }
            }
            else
            {
                currentRun = null;
                runEnd = -1;
            }
        }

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
                steps.Add(LengthStep(p.Gene.Name, v, factor, p.Gene.ElementType, p.CapacityOf("genome"), p.LengthOf("genome"), NewItem(p)));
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
            else
            {
                string skip = SkipName(factors, factor);
                steps.Add(new MutationStep(comment, NestedCall(n, i => $"{n.Nested.ChildType}.Mutate({n.View("genome", i)}, {skip}, ref rng);"), true, factor));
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
    private static MutationStep LengthStep(string name, VariableLength v, double factor, string itemType, string capacity, string length, string fill)
    {
        double insert = Math.Min(1, v.Insert * factor), delete = Math.Min(1, v.Delete * factor);
        var call = new StringBuilder($"{{ ref int length = ref {length}; var items = {capacity};");
        if (insert > 0)
            call.Append($" if (length < {v.Max} && rng.NextDouble() < {Literal(insert, "double")}) {{ int at = global::GA.VariableLengthOperators.Insert<{itemType}>(items, ref length, ref rng); {fill} }}");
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
        string scalars = $"genome.__Span<{p.Scalar}>({p.Offset} + at * {p.PerItem * g.Storage.Size()}, {p.PerItem})";
        string family = g.Kind == GeneKind.Integer ? "IntegerOperators" : "RealOperators";
        return $"global::GA.{family}.RandomUniform<{p.Scalar}>({scalars}, {Bounds(g)}, ref rng);";
    }

    private static bool UsesGeometricSkip(Placed p)
    {
        var g = p.Gene;
        // Sequence mutations happen once per gene with the rate itself: nothing to skip over.
        if (g.Kind == GeneKind.Enum || g.Mutation.Kind == OpKind.CustomMutation || g.IsSequenceMutated || g.ResetsItems) return false;
        return g.Count >= BernoulliThreshold;
    }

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
            return ResetItems(p.ItemsOf("genome"), g.ElementType, g.RandomMethod!, rateOrSkip, g.Count / g.Length);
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

    private static void EmitToString(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested)
    {
        w.Block("""

            /// <summary>Formats every gene with the invariant culture, e.g. for logging the best individual.</summary>
            /// <remarks>Reads storage directly, so it is <c>readonly</c> without defensive copies whatever the declared accessors.</remarks>
            public override readonly string ToString()
            """);
        w.Open();
        w.Line("var sb = new global::System.Text.StringBuilder();");
        w.Line($"sb.Append(\"{name} {{ \");");
        for (int i = 0; i < placed.Count; i++)
        {
            var p = placed[i];
            string sep = i == 0 ? "" : ", ";
            w.Line(p.Gene.Shape == GeneShape.Span
                ? $"sb.Append(\"{sep}{p.Gene.Name} = [\"); __AppendJoin(sb, {p.ItemsOf("this")}); sb.Append(']');"
                : p.Gene.Shape == GeneShape.BitSet
                ? $"sb.Append(\"{sep}{p.Gene.Name} = \").Append({ValueExpression(p)}.ToString());"
                : $"sb.Append(\"{sep}{p.Gene.Name} = \").Append(__Format({ValueExpression(p)}));");
        }
        for (int i = 0; i < nested.Count; i++)
        {
            var n = nested[i];
            string sep = placed.Count + i == 0 ? "" : ", ";
            if (n.Nested.Struct is { } item)
                w.Line(n.Nested.IsSpan
                    ? $"sb.Append(\"{sep}{n.Nested.Name} = [\"); __AppendJoin(sb, {ItemsOf(n, item, "this")}); sb.Append(']');"
                    : $"sb.Append(\"{sep}{n.Nested.Name} = \").Append(__Format(this.__Ref<{item.Type}>({n.Offset})));");
            else if (n.Nested.IsSpan)
                w.Line($"sb.Append(\"{sep}{n.Nested.Name} = [\"); for (int i = 0; i < {n.Nested.Length}; i++) {{ if (i > 0) sb.Append(\", \"); sb.Append({n.View("this", "i")}.ToString()); }} sb.Append(']');");
            else
                w.Line($"sb.Append(\"{sep}{n.Nested.Name} = \").Append({n.View("this")}.ToString());");
        }
        w.Line("sb.Append(\" }\");");
        w.Line("return sb.ToString();");
        w.Close();

        w.Block("""

            private static string __Format<T>(T value) where T : struct =>
                value is global::System.IFormattable formattable
                    ? formattable.ToString(null, global::System.Globalization.CultureInfo.InvariantCulture)
                    : value.ToString() ?? "";
            """);
        if (placed.Any(p => p.Gene.Shape == GeneShape.Span) || nested.Any(n => n.Nested.Struct is { Shape: GeneShape.Span }))
        {
            w.Block("""

                private static void __AppendJoin<T>(global::System.Text.StringBuilder sb, global::System.Span<T> items) where T : struct
                {
                    for (int i = 0; i < items.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(__Format(items[i]));
                    }
                }
                """);
        }
    }

    // ---- literals -------------------------------------------------------------------------

    /// <summary>
    /// The bounds of an integer, real or binary gene as two arguments. Integer literals are constants that convert to
    /// the gene's scalar type, which they fit (GA028).
    /// </summary>
    private static string Bounds(GeneModel g)
    {
        if (g.IsInteger) return $"{Text.Integer(g.Domain.IntegerMin)}, {Text.Integer(g.Domain.IntegerMax)}";
        string type = g.ValueStorage.Keyword();
        return $"{Literal(g.Domain.Min, type)}, {Literal(g.Domain.Max, type)}";
    }

    /// <summary>
    /// A C# literal of the given scalar type. The parser guarantees finite values that fit the type
    /// (GA009/GA028); non-finite values still produce compilable code instead of "Infinityf".
    /// </summary>
    private static string Literal(double value, string type)
    {
        switch (type)
        {
            case "float":
                float f = (float)value;
                if (float.IsNaN(f)) return "float.NaN";
                if (float.IsInfinity(f)) return f > 0 ? "float.PositiveInfinity" : "float.NegativeInfinity";
                string single = f.ToString("R", CultureInfo.InvariantCulture);
                if (float.Parse(single, NumberStyles.Float, CultureInfo.InvariantCulture) != f)
                    single = f.ToString("G9", CultureInfo.InvariantCulture);
                return single + "f";
            case "double":
                if (double.IsNaN(value)) return "double.NaN";
                if (double.IsInfinity(value)) return value > 0 ? "double.PositiveInfinity" : "double.NegativeInfinity";
                string d = value.ToString("R", CultureInfo.InvariantCulture);
                if (double.Parse(d, NumberStyles.Float, CultureInfo.InvariantCulture) != value)
                    d = value.ToString("G17", CultureInfo.InvariantCulture);
                return d + "d";
            default:
                return Long(value);
        }
    }

    private static string Long(double value) =>
        double.IsNaN(value) ? "0" : ((long)Math.Max(long.MinValue, Math.Min(long.MaxValue, value))).ToString(CultureInfo.InvariantCulture);

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Xml(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private sealed class CodeWriter
    {
        private readonly StringBuilder _sb = new();
        private int _indent;

        public void Line(string text = "")
        {
            if (text.Length > 0) _sb.Append(' ', _indent * 4);
            _sb.AppendLine(text);
        }

        /// <summary>Writes a template line by line at the current indentation; its own relative indentation is kept.</summary>
        public void Block(string template)
        {
            foreach (string line in template.Split('\n')) Line(line.TrimEnd('\r'));
        }

        public void Open() { Line("{"); _indent++; }

        public void Close(string suffix = "") { _indent--; Line("}" + suffix); }

        public override string ToString() => _sb.ToString();
    }
}
