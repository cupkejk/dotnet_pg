using Ledger.Core.Log;

namespace Ledger.Node.Raft;

public enum RaftRole
{
    Follower,
    Candidate,
    Leader
}

public sealed record VoteRequest(long Term, string CandidateId, long LastLogIndex, long LastLogTerm);

public sealed record VoteResponse(long Term, bool Granted);

public sealed record AppendRequest(
    long Term,
    string LeaderId,
    long PrevLogIndex,
    long PrevLogTerm,
    List<LogEntry> Entries,
    long LeaderCommit);

/// <summary>
/// MatchIndex is the last index known to match the leader after a success.
/// On failure ConflictIndex tells the leader where to continue from.
/// </summary>
public sealed record AppendResponse(long Term, bool Success, long MatchIndex, long ConflictIndex);

public sealed record RaftStatus(
    string NodeId,
    RaftRole Role,
    long Term,
    string? LeaderId,
    long CommitIndex,
    long LastApplied,
    long LastLogIndex,
    string LastLogHash,
    IReadOnlyList<string> Peers);
