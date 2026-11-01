using Ledger.Core.Domain;

namespace Ledger.Core.Api;

public sealed record OperationResponse
{
    public const string Success = "SUCCESS";
    public const string Rejected = "REJECTED";
    public const string Failed = "FAILED";

    public required string Status { get; init; }
    public string? Reason { get; init; }
    public string? OpId { get; init; }
    public long? LogIndex { get; init; }
    public Asset? Asset { get; init; }
    /// <summary>Node that decided the operation (the leader).</summary>
    public string? Node { get; init; }

    /// <summary>Node that received the request and forwarded it to the leader.</summary>
    public string? ForwardedBy { get; init; }
}
