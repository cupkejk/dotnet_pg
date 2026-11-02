using Ledger.Core.Log;
using Ledger.Core.State;

namespace Ledger.Node.Raft;

/// <summary>Sends RPCs to other nodes. A null result means the peer did not answer.</summary>
public interface IRaftTransport
{
    Task<VoteResponse?> RequestVoteAsync(string peer, VoteRequest request, CancellationToken ct);

    Task<AppendResponse?> AppendEntriesAsync(string peer, AppendRequest request, CancellationToken ct);
}

/// <summary>Durable Raft state: current term, vote and the log.</summary>
public interface IRaftStorage
{
    (long Term, string? VotedFor) LoadVote();

    void SaveVote(long term, string? votedFor);

    /// <summary>Highest index known to be committed; survives restarts.</summary>
    long LoadCommitIndex();

    void SaveCommitIndex(long index);

    long LastIndex();

    /// <summary>Term of the entry at index, 0 for index 0.</summary>
    long TermAt(long index);

    string HashAt(long index);

    /// <summary>First index at or before upTo whose entry has the given term.</summary>
    long FirstIndexOfTerm(long term, long upTo);

    List<LogEntry> ReadLog(long fromIndex, long toIndex);

    void Append(IReadOnlyList<LogEntry> entries);

    /// <summary>Removes the entry at index and everything after it.</summary>
    void TruncateFrom(long index);
}

public interface IRaftStateMachine
{
    ApplyResult Apply(LogEntry entry);
}
