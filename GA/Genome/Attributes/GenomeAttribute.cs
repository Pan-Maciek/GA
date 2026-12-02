namespace GA;

/// <summary>
/// Marks a <c>ref partial struct</c> as a genome. The source generator emits the storage
/// layout, gene accessors and the genetic operators for it.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class GenomeAttribute : Attribute;
