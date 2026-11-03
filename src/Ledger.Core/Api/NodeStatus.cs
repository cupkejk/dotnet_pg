namespace Ledger.Core.Api;

public sealed record NodeStatus
{
    public required string NodeId { get; init; }
    public required string Role { get; init; }
    public long Term { get; init; }
    public string? LeaderId { get; init; }
    public long CommitIndex { get; init; }
    public long LastApplied { get; init; }
    public long LastLogIndex { get; init; }
    public string LastLogHash { get; init; } = "";
    public IReadOnlyList<string> Peers { get; init; } = [];
    public IReadOnlyList<string> Blocked { get; init; } = [];
}
