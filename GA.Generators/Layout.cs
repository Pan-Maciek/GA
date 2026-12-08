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
/// A variable-length gene adds an <c>int</c> length: a 4-byte block before its items (own genes), or the first 8 bytes of
/// its block (struct items with their own fields).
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
    public static int[] Place(IEnumerable<GeneModel> genes, out int words, out long ownSize) => Place(genes, out words, out ownSize, out _);

    /// <summary>
    /// Like the other overload; <paramref name="lengthOffsets"/> is the byte offset of the <c>int</c> length of each
    /// variable-length gene (-1 for the others). The length is a 4-byte block placed just before the gene's items in
    /// declaration order, so genomes without such genes keep their layout.
    /// </summary>
    public static int[] Place(IEnumerable<GeneModel> genes, out int words, out long ownSize, out int[] lengthOffsets)
    {
        var all = genes.ToArray();
        var offsets = new int[all.Length];
        lengthOffsets = Enumerable.Repeat(-1, all.Length).ToArray();
        int bit = 0;
        foreach (int i in Enumerable.Range(0, all.Length).Where(i => all[i].Storage == Storage.Bits).OrderBy(i => all[i].Shape == GeneShape.BitSet)) // stable
        {
            if (all[i].Shape == GeneShape.BitSet) bit = 64 * Words(bit);
            offsets[i] = bit;
            bit += all[i].Count;
        }
        words = Words(bit);
        long offset = 8L * words;
        // The items of genes sized at run time go to the tail of the record (see RuntimeTail); a variable length stays here.
        var blocks = Enumerable.Range(0, all.Length).Where(i => all[i].Storage != Storage.Bits)
            .SelectMany(i => (all[i].Variable is null ? new (int Gene, bool IsLength)[0] : [(i, true)])
                .Concat(all[i].Runtime ? new (int Gene, bool IsLength)[0] : [(i, false)]));
        for (int i = 0; i < all.Length; i++) if (all[i].Runtime) offsets[i] = -1;
        foreach (var (i, isLength) in blocks.OrderByDescending(b => b.IsLength ? 4 : all[b.Gene].Storage.Size())) // stable
        {
            if (isLength)
            {
                lengthOffsets[i] = (int)offset;
                offset += 4;
                continue;
            }
            offsets[i] = (int)offset;
            offset += (long)all[i].Count * all[i].Storage.Size();
        }
        ownSize = (offset + 7) & ~7L;
        return offsets;
    }

    /// <summary>
    /// The genes sized at run time, in the order their items follow each other at the end of the record, after the own genes
    /// and the nested blocks: largest scalar first, otherwise in declaration order, so no block needs padding in front of it.
    /// Every other gene keeps a constant offset; only these are placed by the generated Shape when the lengths are known.
    /// </summary>
    public static int[] RuntimeTail(IEnumerable<GeneModel> genes)
    {
        var all = genes.ToArray();
        return Enumerable.Range(0, all.Length).Where(i => all[i].Runtime).OrderByDescending(i => all[i].Storage.Size()).ToArray(); // stable
    }

    /// <summary>Bytes in front of the items of a variable-length struct block: its <c>int</c> length, padded so the items stay 8-byte aligned.</summary>
    public const int NestedLengthBytes = 8;

    /// <summary>Bytes of one nested member's block: <c>Length</c> child records or structs (the latter padded to 8 bytes as a whole).</summary>
    /// <remarks>A variable-length struct gene starts with its length (<see cref="NestedLengthBytes"/>), then room for <c>MaxLength</c> items.</remarks>
    public static long BlockSize(NestedModel nested) =>
        (nested.Variable is null ? 0 : NestedLengthBytes) + (((long)nested.ChildRecordSize * nested.Length + 7) & ~7L);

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
