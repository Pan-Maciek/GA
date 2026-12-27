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
internal static partial class Emitter
{
    private const string MemoryMarshal = "global::System.Runtime.InteropServices.MemoryMarshal";
    private const string Unsafe = "global::System.Runtime.CompilerServices.Unsafe";
    private const string GeneratedCode = "[global::System.CodeDom.Compiler.GeneratedCode(\"GA.Generators\", \"1.0.0\")]";
    private const string Never = "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]";
    private const string AggressiveInlining = "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]";
    internal const int BernoulliThreshold = 8; // matches GeometricSkip.BernoulliThreshold

    /// <summary>A gene together with its byte offset in the record (bit-packed genes: its bit offset in the bit block).</summary>
    /// <param name="LengthOffset">Byte offset of the <c>int</c> length of a variable-length gene; -1 for the others.</param>
    /// <param name="TailOffset">
    /// A gene sized at run time: its offset when it is a constant (the first gene of the record's tail), else null and the
    /// offset is read from the shape. <see cref="Offset"/> is -1 for such genes.
    /// </param>
    private sealed record Placed(GeneModel Gene, int Offset, int LengthOffset = -1, int? TailOffset = null)
    {
        /// <summary>The C# keyword of the scalars the gene is stored as.</summary>
        public string Scalar => Gene.Storage.Keyword();
        /// <summary>A variable-length Span gene: its spans hold the current length, read from the record.</summary>
        public bool IsVariable => Gene.Variable is not null;
        /// <summary>Sized at run time: its offset and length (or capacity) come from the genome's Shape.</summary>
        public bool IsRuntime => Gene.Runtime;
        /// <summary>Scalars per item.</summary>
        public int PerItem => Gene.PerItem;
        /// <summary>The current length of a variable-length gene, as a variable.</summary>
        public string LengthOf(string instance) => $"{instance}.__Ref<int>({LengthOffset})";

        /// <summary>The Shape property with the runtime length (or MaxLength) of this gene.</summary>
        public string ShapeLength => IsVariable ? Parser.MaxLengthName(Gene.Name) : Gene.Name + "Length";
        /// <summary>The Shape field with the runtime offset of this gene.</summary>
        public string ShapeOffset => "__" + Gene.Name + "Offset";

        /// <summary>The byte offset of the gene's first item: a constant unless the gene is sized at run time.</summary>
        public string OffsetOf(string instance) =>
            !IsRuntime ? Offset.ToString(CultureInfo.InvariantCulture)
            : TailOffset is int constant ? constant.ToString(CultureInfo.InvariantCulture)
            : $"{instance}.__shape.{ShapeOffset}";

        /// <summary>The number of items of a fixed gene, or the capacity (MaxLength) of a variable-length one.</summary>
        public string FullLengthOf(string instance) =>
            IsRuntime ? $"{instance}.__shape.{ShapeLength}" : Gene.Length.ToString(CultureInfo.InvariantCulture);

        /// <summary>MaxLength of a variable-length gene sized at run time, as an expression; null when it is a constant.</summary>
        public string? RuntimeMaxOf(string instance) => IsRuntime ? FullLengthOf(instance) : null;

        private string Items(string instance, string? items) => items ?? (IsVariable ? LengthOf(instance) : FullLengthOf(instance));
        /// <summary>All scalars of the gene as one span; of the first <paramref name="items"/> items, when given, or of the live items of a variable-length gene.</summary>
        public string ScalarsOf(string instance, string? items = null)
        {
            if (items is null && !IsVariable && !IsRuntime) return $"{instance}.__Span<{Scalar}>({Offset}, {Gene.Count})";
            string n = Items(instance, items);
            return $"{instance}.__Span<{Scalar}>({OffsetOf(instance)}, {(PerItem == 1 ? n : $"{n} * {PerItem}")})";
        }
        /// <summary>The gene's items as a span of its item type (whole structs for struct items); the live ones of a variable-length gene.</summary>
        public string ItemsOf(string instance, string? items = null) => $"{instance}.__Span<{Gene.ElementType}>({OffsetOf(instance)}, {Items(instance, items)})";
        /// <summary>All the room of a variable-length gene: <c>MaxLength</c> items.</summary>
        public string CapacityOf(string instance) => $"{instance}.__Span<{Gene.ElementType}>({OffsetOf(instance)}, {FullLengthOf(instance)})";
        /// <summary>Bit-packed (binary and enum genes): shares the bit block.</summary>
        public bool InBits => Gene.Storage == Storage.Bits;

        /// <summary>For docs: the number of items (or MaxLength), as a number or the Shape property that holds it.</summary>
        public string LengthText => IsRuntime ? ShapeLength : (Gene.Variable?.Max ?? Gene.Length).ToString(CultureInfo.InvariantCulture);
        /// <summary>For docs: the last value of a permutation.</summary>
        public string LastIndexText => IsRuntime ? ShapeLength + " - 1" : (Gene.Length - 1).ToString(CultureInfo.InvariantCulture);
        /// <summary>For docs: the scalars of the gene (of its MaxLength items when variable).</summary>
        public string CountText => IsRuntime ? (PerItem == 1 ? ShapeLength : $"{PerItem} × {ShapeLength}") : Gene.Count.ToString(CultureInfo.InvariantCulture);

        /// <summary>Where the gene is: a bit range of the bit block or a byte range of the record.</summary>
        public string Where => InBits
            ? $"bits [{Offset}, {Offset + Gene.Count})"
            : IsRuntime
            ? $"bytes [{(TailOffset is int t ? t.ToString(CultureInfo.InvariantCulture) : "Shape offset")}, + {LengthText} × {PerItem * Gene.Storage.Size()})"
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
            $"{Nested.ChildType}.Create(ref {Unsafe}.Add(ref {instance}.__data, " +
            (index is null ? ItemsOffset.ToString(CultureInfo.InvariantCulture) : $"{ItemsOffset} + {index} * {Nested.ChildRecordSize}") + "))";
    }

    /// <summary>The genome's genes and nested genomes at their places in the record; see Layout.cs.</summary>
    /// <param name="ownSize">The size of the own genes; the nested genomes follow them, one contiguous block each, in declaration order.</param>
    /// <param name="recordSize">Of a genome with genes sized at run time: the size of everything else, where the runtime genes begin.</param>
    private static (List<Placed> Placed, List<PlacedNested> Nested) PlaceModel(
        EquatableArray<GeneModel> genes, EquatableArray<NestedModel> nestedGenes, out int words, out int ownSize, out int recordSize)
    {
        var offsets = Place(genes, out words, out long ownBytes, out var lengthOffsets);
        int own = ownSize = (int)ownBytes;
        var nestedOffsets = NestedOffsets(own, nestedGenes);
        var nested = nestedGenes.Select((n, i) => new PlacedNested(n, nestedOffsets[i])).ToList();
        int size = recordSize = own + (int)nestedGenes.Sum(BlockSize);
        var tail = RuntimeTail(genes);
        var placed = genes.Select((gene, i) => new Placed(gene, offsets[i], lengthOffsets[i], tail.Length > 0 && tail[0] == i ? size : null)).ToList();
        return (placed, nested);
    }

    /// <summary>One gene per struct item type, whose layout is checked at run time.</summary>
    private static List<Placed> StructGenes(List<Placed> placed) =>
        placed.Where(p => !p.Gene.ElementIsScalar && !p.InBits).GroupBy(p => p.Gene.ElementType).Select(g => g.First()).ToList();

    public static string Emit(GenomeModel model)
    {
        // ---- layout: one block per gene, see Layout.cs -------------------------------------
        var (placed, nested) = PlaceModel(model.Genes, model.Nested, out int words, out int ownSize, out int recordSize);
        bool sized = model.IsSized;
        int bitCount = placed.Where(p => p.InBits).Sum(p => p.Gene.Count);
        var heuristic = OptionsHeuristic.Compute(model.Genes, model.Nested);
        // Mutable units: what the mutation rate applies to (an enum gene is one unit, whatever its bit count).
        int geneCount = heuristic.Units;

        var w = new CodeWriter();
        OpenFile(w, model.Namespace, model.ContainingTypes);

        // Invalid genes are emitted as throwing stubs, so the generated members (and the interface) stay
        // valid; they are only left out when they would clash with user members (GA018).
        bool complete = model.ImplementsInterface;
        string genomeInterface = model.SelfEvaluating ? "ISelfEvaluatingGenome" : "IGenome";
        bool real = complete && IsReal(model.Genes, model.Nested);
        string realInterface = real ? $", global::GA.IRealGenome<{model.Name}>" : "";
        EmitLayoutComment(w, model, placed, nested, bitCount, words, heuristic, ownSize);
        w.Line(GeneratedCode);
        w.Line(complete
            ? $"ref partial struct {model.Name} : global::GA.{genomeInterface}<{model.Name}>{realInterface}"
            : $"ref partial struct {model.Name}");
        w.Open();

        // ---- storage ----------------------------------------------------------------------
        // The record layout lives only in Layout.cs: the bit block, one block per gene, then the nested genomes.
        if (sized)
        {
            w.Block($$"""
                // This individual's record in the population buffer: every gene lives at a fixed byte offset from here,
                // except the genes sized at run time, which follow all others at offsets the shape works out.
                private readonly ref byte __data;

                // The lengths and offsets of the genes sized at run time; one object for the whole population.
                private readonly Shape __shape;

                private {{model.Name}}(ref byte data, Shape shape)
                {
                    this.__data = ref data;
                    this.__shape = shape;
                }
                """);
        }
        else
        {
            w.Block($$"""
                // This individual's record in the population buffer: every gene lives at a fixed byte offset from here.
                private readonly ref byte __data;

                private {{model.Name}}(ref byte data) => this.__data = ref data;
                """);
        }
        if (bitCount > 0)
        {
            w.Block($$"""

                // Bit block: {{Plural(bitCount, "bit")}}, bytes [0, {{8 * words}}) of the record.
                private readonly global::System.Span<ulong> __bits => {{MemoryMarshal}}.CreateSpan(ref {{Unsafe}}.As<byte, ulong>(ref this.__data), {{words}});
                """);
        }
        if (placed.Any(p => !p.InBits || p.Gene.Shape == GeneShape.BitSet || p.Gene.Kind == GeneKind.Bool) || nested.Any(n => n.Nested.Struct is not null))
            EmitReferenceHelpers(w);

        // ---- gene accessors ---------------------------------------------------------------
        foreach (var p in placed)
        {
            w.Line();
            EmitGeneDocs(w, p, sized ? "1 / U" : heuristic.RateText, model.RandomMethod);
            EmitAccessor(w, p);
            if (p.IsVariable && complete) EmitLengthMembers(w, p.Gene.Name, p.Gene.Variable!, p.Gene.ElementType, p.CapacityOf("this"), p.LengthOf("this"), p.RuntimeMaxOf("this"));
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
            var structGenes = StructGenes(placed);
            if (sized)
            {
                w.Line($"public static int RecordSize => throw new global::System.InvalidOperationException(\"{model.Name} has genes sized at run time: its record size is {model.Name}.Shape.RecordSize.\");");
            }
            else if (structGenes.Count == 0 && nested.Count == 0)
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
                EmitLayoutChecks(w, structGenes, nested);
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
            w.Line(sized
                ? $"public static int GeneCount => throw new global::System.InvalidOperationException(\"{model.Name} has genes sized at run time: its gene count is {model.Name}.Shape.GeneCount.\");"
                : $"public static int GeneCount => {geneCount};");
            EmitLayoutHash(w, model.Name, placed, nested);

            if (sized)
            {
                EmitSizedMembers(w, model.Name, nested.Count > 0);
                EmitShape(w, model, placed, nested, recordSize, heuristic);
            }
            else
            {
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
            }

            EmitRandomize(w, model.Name, placed, nested, model.RandomMethod);
            EmitMutate(w, model.Name, placed, nested);
            if (!model.IsSized && CanMutateUnits(model.Genes, model.Nested))
                EmitMutateSpan(w, placed, recordSize, hidden: true);
            EmitCrossover(w, model.Name, placed, nested);
            EmitDifferentialRecombine(w, model.Name, placed, nested);
            if (real) EmitRealInterface(w, model.Name, placed, nested, sized);

            if (model.Fitness is { } fitness && sized)
            {
                EmitSizedDefaultProblem(w, model, fitness);
            }
            else if (model.Fitness is { } fitness2)
            {
                string signature = $"{fitness2.MethodName}()";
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
                EmitProblemMembers(w, model.Name, fitness2, receiver: null, signature, expr, doc);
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

    /// <summary>
    /// Throws when a struct item or nested genome does not have the size its offsets were baked in with. Source structs with a
    /// non-default layout are rejected (GA029), but the layout of structs from referenced assemblies is not visible to the generator.
    /// </summary>
    private static void EmitLayoutChecks(CodeWriter w, List<Placed> structGenes, List<PlacedNested> nested)
    {
        if (structGenes.Count > 0)
            w.Line("// Gene items are reinterpreted as runs of scalars: their size must be exactly that of their fields.");
        foreach (var p in structGenes)
        {
            w.Line($"if ({Unsafe}.SizeOf<{p.Gene.ElementType}>() != {p.PerItem} * sizeof({p.Scalar}))");
            w.Line($"    throw new global::System.InvalidOperationException(\"{TypeName(p.Gene.ElementType)} must be {p.PerItem} contiguous {p.Scalar} values to be used as a gene item; it has a non-default struct layout.\");");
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
    /// <param name="runtimeMax">The MaxLength of a gene sized at run time, as an expression; null for a constant one.</param>
    private static void EmitLengthMembers(CodeWriter w, string name, VariableLength v, string itemType, string capacity, string length, string? runtimeMax = null)
    {
        string maxName = Parser.MaxLengthName(name);
        bool runtime = runtimeMax is not null;
        string max = runtime ? "max" : v.Max.ToString(CultureInfo.InvariantCulture);
        w.Block($$"""

            /// <summary>Sets the number of items of <see cref="{{Escaped(name)}}"/>, between {{v.Min}} and {{(runtime ? $"<see cref=\"{maxName}\"/>" : max)}}.</summary>
            /// <remarks>
            /// Items that a shorter length drops are cleared. A longer length adds items that are all zero bytes, which may lie
            /// outside the domain: write them.
            /// </remarks>
            /// <exception cref="global::System.ArgumentOutOfRangeException"><paramref name="length"/> is outside [{{v.Min}}, {{(runtime ? maxName : max)}}].</exception>
            public readonly void {{Parser.SetLengthName(name)}}(int length)
            {
            """);
        if (runtime) w.Line($"    int max = {runtimeMax};");
        w.Block($$"""
                if (length < {{v.Min}} || length > {{max}})
                    throw new global::System.ArgumentOutOfRangeException(nameof(length), length, {{(runtime ? "$" : "")}}"{{name}} holds between {{v.Min}} and {{(runtime ? "{max}" : max)}} items.");
                global::GA.VariableLengthOperators.SetLength<{{itemType}}>({{capacity}}, ref {{length}}, length);
            }

            """);
        w.Line(runtime
            ? $"/// <summary>The most items <see cref=\"{Escaped(name)}\"/> can hold: its <c>MaxLength</c>, from the shape.</summary>"
            : $"/// <summary>The most items <see cref=\"{Escaped(name)}\"/> can hold: its <c>MaxLength</c>.</summary>");
        w.Line(runtime ? $"public readonly int {maxName} => {runtimeMax};" : $"public const int {maxName} = {max};");
    }

    /// <summary>The file header, then the namespace and containing types the generated type is nested in.</summary>
    private static void OpenFile(CodeWriter w, string? ns, EquatableArray<ContainingTypeModel> containingTypes)
    {
        w.Block("""
            // <auto-generated/>
            #nullable enable
            #pragma warning disable CS1591 // members without documentation
            #pragma warning disable CS0693 // the T of a generated helper inside a generic containing type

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
            .Append(g.Runtime ? "|runtime" : "") // the lengths are added by the Shape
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


    private static void EmitToString(CodeWriter w, string name, List<Placed> placed, List<PlacedNested> nested)
    {
        w.Block("""

            /// <summary>Formats every gene with the invariant culture, e.g. for logging the best individual.</summary>
            /// <remarks>Reads storage directly, so it is <c>readonly</c> without defensive copies whatever the declared accessors.</remarks>
            public override readonly string ToString()
            """);
        w.Open();
        w.Line("var sb = new global::System.Text.StringBuilder();");
        w.Line($"sb.Append(\"{name.TrimStart('@')} {{ \");");
        for (int i = 0; i < placed.Count; i++)
        {
            var p = placed[i];
            string sep = i == 0 ? "" : ", ";
            w.Line(p.Gene.Shape == GeneShape.Span
                ? $"sb.Append(\"{sep}{p.Gene.Name} = [\"); __AppendJoin(sb, {p.ItemsOf("this")}); sb.Append(']');"
                : p.Gene.Shape == GeneShape.BitSet
                ? $"sb.Append(\"{sep}{p.Gene.Name} = \").Append({ValueExpression(p)}.ToString());"
                : $"sb.Append(\"{sep}{p.Gene.Name} = \").Append(global::System.Globalization.CultureInfo.InvariantCulture, $\"{{({ValueExpression(p)})}}\");");
        }
        for (int i = 0; i < nested.Count; i++)
        {
            var n = nested[i];
            string sep = placed.Count + i == 0 ? "" : ", ";
            if (n.Nested.Struct is { } item)
                w.Line(n.Nested.IsSpan
                    ? $"sb.Append(\"{sep}{n.Nested.Name} = [\"); __AppendJoin(sb, {ItemsOf(n, item, "this")}); sb.Append(']');"
                    : $"sb.Append(\"{sep}{n.Nested.Name} = \").Append(global::System.Globalization.CultureInfo.InvariantCulture, $\"{{(this.__Ref<{item.Type}>({n.Offset}))}}\");");
            else if (n.Nested.IsSpan)
                w.Line($"sb.Append(\"{sep}{n.Nested.Name} = [\"); for (int i = 0; i < {n.Nested.Length}; i++) {{ if (i > 0) sb.Append(\", \"); sb.Append({n.View("this", "i")}.ToString()); }} sb.Append(']');");
            else
                w.Line($"sb.Append(\"{sep}{n.Nested.Name} = \").Append({n.View("this")}.ToString());");
        }
        w.Line("sb.Append(\" }\");");
        w.Line("return sb.ToString();");
        w.Close();

        if (placed.Any(p => p.Gene.Shape == GeneShape.Span) || nested.Any(n => n.Nested.Struct is { Shape: GeneShape.Span }))
        {
            w.Block("""

                private static void __AppendJoin<T>(global::System.Text.StringBuilder sb, global::System.ReadOnlySpan<T> items) where T : struct
                {
                    for (int i = 0; i < items.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(global::System.Globalization.CultureInfo.InvariantCulture, $"{items[i]}");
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

    /// <summary>The <c>Rng.ChanceThreshold</c> of a constant probability, as a literal: <c>rng.Chance(t)</c> is <c>rng.NextDouble() &lt; p</c>.</summary>
    private static string ChanceLiteral(double probability)
    {
        ulong threshold = probability > 0 ? (ulong)Math.Ceiling(Math.Min(probability, 1.0) * (1UL << 53)) : 0;
        return threshold.ToString(CultureInfo.InvariantCulture) + "UL";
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

        /// <summary>
        /// Writes statements that were composed on one line, one per line and with their blocks indented. Only the white space
        /// between statements changes. The text must not contain braces that aren't blocks.
        /// </summary>
        public void Statements(string code)
        {
            int start = 0, parentheses = 0;
            for (int i = 0; i < code.Length; i++)
            {
                switch (code[i])
                {
                    case '(': parentheses++; break;
                    case ')': parentheses--; break;
                    case '{' when parentheses == 0:
                        Flush(i, i + 1);
                        Open();
                        break;
                    case '}' when parentheses == 0:
                        Flush(i, i + 1);
                        Close();
                        break;
                    case ';' when parentheses == 0:
                        // A switch arm without a block stays on one line, with its break.
                        string statement = code.Substring(start, i - start);
                        if (!statement.StartsWith("case ", StringComparison.Ordinal) || statement.EndsWith("break", StringComparison.Ordinal))
                            Flush(i + 1, i + 1);
                        break;
                }
            }
            Flush(code.Length, code.Length);

            void Flush(int end, int next)
            {
                string text = code.Substring(start, end - start).Trim();
                if (text.Length > 0) Line(text);
                start = next;
                while (start < code.Length && code[start] == ' ') start++;
            }
        }

        /// <summary>Writes a template line by line at the current indentation; its own relative indentation is kept.</summary>
        public void Block(string template)
        {
            int pos = 0;
            while (pos <= template.Length)
            {
                int nl = template.IndexOf('\n', pos);
                int end = nl < 0 ? template.Length : nl;
                int len = end - pos;
                if (len > 0 && template[end - 1] == '\r') len--;
                if (len > 0)
                {
                    _sb.Append(' ', _indent * 4);
                    _sb.Append(template, pos, len);
                }
                _sb.AppendLine();
                if (nl < 0) break;
                pos = nl + 1;
            }
        }

        public void Open() { Line("{"); _indent++; }

        public void Close() { _indent--; Line("}"); }

        public override string ToString() => _sb.ToString();
    }
}
