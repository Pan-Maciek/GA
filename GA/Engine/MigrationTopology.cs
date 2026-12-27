namespace GA;

/// <summary>How islands exchange migrants during a migration round of <see cref="IslandModel{TGenome}"/>.</summary>
public enum MigrationTopology
{
    /// <summary>Unidirectional ring: island <c>i</c> sends migrants to <c>(i + 1) % count</c>. Preserves distinct niches longest.</summary>
    Ring,

    /// <summary>Bidirectional ring: island <c>i</c> sends migrants to both immediate neighbours (or the other island when there are two).</summary>
    BidirectionalRing,

    /// <summary>Deterministic random derangement per migration round: every island sends to one random other island and receives from one.</summary>
    Random,

    /// <summary>Broadcast: every island sends migrants to every other island.</summary>
    AllToAll,
}
