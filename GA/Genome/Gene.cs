namespace GA;

/// <summary>Values for <see cref="GeneAttribute"/> properties.</summary>
public static class Gene
{
    /// <summary>
    /// The value is known only at run time: <c>[Gene(Length = Gene.Runtime)]</c> or <c>[Gene(MaxLength = Gene.Runtime)]</c>.
    /// The generator then adds a nested <c>Shape</c> class to the genome, with a constructor parameter for every such value,
    /// and the problem's <see cref="ShapeAttribute"/> method returns one.
    /// </summary>
    /// <remarks>
    /// Genes with a runtime length sit after all other genes in the record, so the other genes keep offsets that are
    /// compile-time constants. Only a runtime gene's own offset and length are read from the shape.
    /// </remarks>
    public const int Runtime = int.MinValue;
}
