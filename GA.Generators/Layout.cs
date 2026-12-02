using System.Collections.Generic;
using System.Linq;

namespace GA.Generators;

/// <summary>
/// The record layout of a genome, shared by the emitter (which bakes the offsets into the generated code) and the
/// parser (which needs the size of a nested genome's record), so the two can never disagree.
/// </summary>
/// <remarks>
/// A record is a sequence of blocks at fixed byte offsets: first the bit block (<c>ulong</c> words shared by all bit-packed
/// genes; each <c>BitSet</c> starts on its own word after the small ones), then one block per other gene, largest scalar first and otherwise in declaration order, so no block needs
/// padding in front of it. That part is padded to a multiple of 8. The nested genomes follow in declaration order, each a
/// contiguous block of <c>Length</c> child records; every child record size is a multiple of 8, so the alignment holds.
/// </remarks>
internal static class Layout
{
    /// <summary>Bytes per scalar, or per 64-bit word of the bit block.</summary>
    public static int Size(this Storage storage) => storage switch
    {
        Storage.SByte or Storage.Byte => 1,
        Storage.Int16 or Storage.UInt16 => 2,
        Storage.Single or Storage.Int32 or Storage.UInt32 => 4,
        _ => 8,
    };

    /// <summary>64-bit words needed for <paramref name="bits"/> bits.</summary>
    public static int Words(int bits) => (int)(((long)bits + 63) / 64);

    /// <summary>
    /// Places a genome's own genes. Returns each gene's byte offset in the record (for bit-packed genes: its bit offset
    /// in the bit block, which starts at byte 0); <paramref name="ownSize"/> is the size of all of them, padded to 8 bytes
    /// (a long, so the parser can reject sizes beyond int).
    /// </summary>
    public static int[] Place(IEnumerable<GeneModel> genes, out int words, out long ownSize)
    {
        var all = genes.ToArray();
        var offsets = new int[all.Length];
        int bit = 0;
        foreach (int i in Enumerable.Range(0, all.Length).Where(i => all[i].Storage == Storage.Bits).OrderBy(i => all[i].Shape == GeneShape.BitSet)) // stable
        {
            if (all[i].Shape == GeneShape.BitSet) bit = 64 * Words(bit);
            offsets[i] = bit;
            bit += all[i].Count;
        }
        words = Words(bit);
        long offset = 8L * words;
        foreach (int i in Enumerable.Range(0, all.Length).Where(i => all[i].Storage != Storage.Bits).OrderByDescending(i => all[i].Storage.Size())) // stable
        {
            offsets[i] = (int)offset;
            offset += (long)all[i].Count * all[i].Storage.Size();
        }
        ownSize = (offset + 7) & ~7L;
        return offsets;
    }

    /// <summary>Bytes of one nested member's block: <c>Length</c> child records or structs (the latter padded to 8 bytes as a whole).</summary>
    public static long BlockSize(NestedModel nested) => ((long)nested.ChildRecordSize * nested.Length + 7) & ~7L;

    /// <summary>Byte offset of each nested block: they follow the own genes, in declaration order.</summary>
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

    /// <summary>The size in bytes of a whole record: own genes plus every nested block (a long, so the parser can reject sizes beyond int).</summary>
    public static long RecordSize(IEnumerable<GeneModel> genes, IEnumerable<NestedModel> nested)
    {
        Place(genes, out _, out long size);
        foreach (var n in nested) size += BlockSize(n);
        return size;
    }
}
