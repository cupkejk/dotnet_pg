using Ledger.Core.Domain;

namespace Ledger.Core.State;

/// <summary>
/// Accepted operation as it appears in the history of an asset.
/// </summary>
public sealed record HistoryEntry
{
    public required int Seq { get; init; }
    public required long LogIndex { get; init; }
    public required string OpId { get; init; }
    public required OperationType Type { get; init; }
    public required string AssetId { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public required string Signer { get; init; }
    public required string Signature { get; init; }
    public required string Timestamp { get; init; }
}
