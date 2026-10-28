namespace Ledger.Core.Log;

/// <summary>
/// One entry of the replicated operation log.
/// </summary>
public sealed record LogEntry
{
    public const string OperationKind = "op";

    public required long Index { get; init; }
    public required long Term { get; init; }
    public required string Kind { get; init; }
    public required string Payload { get; init; }
}
