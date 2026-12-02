using System.Collections.Generic;
using System.Linq;

namespace GA.Generators;

/// <summary>
/// The record layout of a genome, shared by the emitter (which bakes the offsets into the generated code) and the
/// parser (which needs the size of a nested genome's record), so the two can never disagree.
/// </summary>
/// <remarks>
/// A record starts with the genome's own lanes, ordered by alignment (double, bit words, float, int) and padded to a
/// multiple of 8. The nested genomes follow in declaration order, each a contiguous block of
/// <c>Length</c> child records; every child record size is a multiple of 8, so the alignment holds.
/// </remarks>
internal static class Layout
{
    /// <param name="Size">Bytes per element: one scalar, or one 64-bit word of the bit lane.</param>
    internal sealed record LaneInfo(Lane Lane, string Field, int Size)
    {
        public string Type => Lane.Keyword();
        public string Span => $"global::System.Span<{Type}>";
        public string Display => Lane == Generators.Lane.Bits ? "bits" : Type;

        /// <summary>Elements the lane needs in a record to hold <paramref name="count"/> scalars (or bits).</summary>
        public int Elements(int count) => Lane == Generators.Lane.Bits ? (count + 63) / 64 : count;
    }

    public static readonly Dictionary<Lane, LaneInfo> Lanes = new()
    {
        [Lane.Single] = new(Lane.Single, "__singles", 4),
        [Lane.Double] = new(Lane.Double, "__doubles", 8),
        [Lane.Int32] = new(Lane.Int32, "__ints", 4),
        [Lane.Bits] = new(Lane.Bits, "__bits", 8),
    };

    /// <summary>Order of the lane accessors in the generated code.</summary>
    public static readonly Lane[] LaneOrder = [Lane.Single, Lane.Double, Lane.Int32, Lane.Bits];

    /// <summary>Order of the lanes inside a record: by alignment, so none needs padding.</summary>
    public static readonly Lane[] RecordOrder = [Lane.Double, Lane.Bits, Lane.Single, Lane.Int32];

    /// <summary>
    /// Packs the genes per lane in declaration order. Returns each gene's offset inside its lane (in lane elements)
    /// and, in <paramref name="counts"/>, how many elements each lane holds.
    /// </summary>
    public static int[] Place(IEnumerable<GeneModel> genes, out Dictionary<Lane, int> counts)
    {
        counts = LaneOrder.ToDictionary(l => l, _ => 0);
        var offsets = new List<int>();
        foreach (var gene in genes)
        {
            offsets.Add(counts[gene.Lane]);
            counts[gene.Lane] += gene.Count;
        }
        return offsets.ToArray();
    }

    /// <summary>Byte offset of each lane inside a record, in <see cref="RecordOrder"/>.</summary>
    public static Dictionary<Lane, int> RecordOffsets(Dictionary<Lane, int> counts)
    {
        var offsets = new Dictionary<Lane, int>();
        int offset = 0;
        foreach (var lane in RecordOrder)
        {
            offsets[lane] = offset;
            offset += Lanes[lane].Elements(counts[lane]) * Lanes[lane].Size;
        }
        return offsets;
    }

    /// <summary>Size in bytes of the genome's own lanes: the end of the last lane rounded up to 8, so every record stays 8-byte aligned.</summary>
    public static int OwnSize(Dictionary<Lane, int> counts, Dictionary<Lane, int> byteOffsets)
    {
        var last = Lanes[RecordOrder[RecordOrder.Length - 1]];
        return (byteOffsets[last.Lane] + last.Elements(counts[last.Lane]) * last.Size + 7) & ~7;
    }

    /// <summary>Bytes of one nested member's block: <c>Length</c> child records.</summary>
    public static long BlockSize(NestedModel nested) => (long)nested.ChildRecordSize * nested.Length;

    /// <summary>Byte offset of each nested block: they follow the own lanes, in declaration order.</summary>
    public static int[] NestedOffsets(int ownSize, IEnumerable<NestedModel> nested)
    {
        var offsets = new List<int>();
        long offset = ownSize;
        foreach (var n in nested)
        {
            offsets.Add((int)offset);
            offset += BlockSize(n);
        }
        return offsets.ToArray();
    }

    /// <summary>The size in bytes of a whole record: own lanes plus every nested block (a long, so the parser can reject sizes beyond int).</summary>
    public static long RecordSize(IEnumerable<GeneModel> genes, IEnumerable<NestedModel> nested)
    {
        Place(genes, out var counts);
        long size = OwnSize(counts, RecordOffsets(counts));
        foreach (var n in nested) size += BlockSize(n);
        return size;
    }
}
