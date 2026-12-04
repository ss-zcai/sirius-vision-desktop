namespace Sirius.Core.Projects;

/// <summary>
/// How many of its recent parts a station keeps for a screen's film strip
/// (F35, runtime design 17.3): whichever limit is reached first lets the
/// oldest go.
/// </summary>
/// <param name="Parts">Parts, not pictures: 25 parts of four shots keep all hundred.</param>
/// <param name="MemoryMegabytes">The most their pictures may take.</param>
/// <param name="ClearAtBatchStart">Begin each batch with an empty strip (section 16), or keep the history across.</param>
public sealed record HistoryLimits(int Parts = 25, int MemoryMegabytes = 500, bool ClearAtBatchStart = true)
{
    /// <summary>25 parts within 500 MB, cleared at a batch's start.</summary>
    public static HistoryLimits Default { get; } = new();

    public const int FewestParts = 1;

    public const int MostParts = 200;

    public const int LeastMemory = 25;

    public const int MostMemory = 16_000;

    /// <summary>The same limits, each brought within its range.</summary>
    public HistoryLimits Tidied() => this with
    {
        Parts = Math.Clamp(Parts, FewestParts, MostParts),
        MemoryMegabytes = Math.Clamp(MemoryMegabytes, LeastMemory, MostMemory),
    };

    public bool IsDefault => this == Default;

    /// <summary>The memory limit in bytes.</summary>
    public long MemoryBytes => MemoryMegabytes * 1024L * 1024L;
}
