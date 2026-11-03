using Ledger.Core.Log;
using Ledger.Core.State;

namespace Ledger.Node.Raft;

public enum SubmitOutcome
{
    Committed,
    NotLeader,
    Timeout,
    Lost
}

public sealed record SubmitResult(SubmitOutcome Outcome, long Index, ApplyResult? Result, string? LeaderId);

/// <summary>
/// Raft consensus: leader election, log replication and commitment by majority.
/// Only entries stored on a majority of nodes are committed and applied, so two
/// conflicting operations can never both become part of the canonical log.
/// </summary>
public sealed class RaftNode
{
    public const string NoopKind = "noop";

    private readonly object _gate = new();
    private readonly IRaftStorage _storage;
    private readonly IRaftTransport _transport;
    private readonly IRaftStateMachine _stateMachine;
    private readonly RaftOptions _options;
    private readonly Action<string> _log;

    private readonly Dictionary<string, long> _nextIndex = new();
    private readonly Dictionary<string, long> _matchIndex = new();
    private readonly HashSet<string> _inFlight = new();
    private readonly HashSet<string> _votes = new();
    private readonly HashSet<string> _preVotes = new();
    private readonly Dictionary<string, DateTime> _lastContact = new();
    private readonly Dictionary<long, (long Term, TaskCompletionSource<ApplyResult?> Done)> _waiters = new();

    private bool _stopped;
    private long _currentTerm;
    private string? _votedFor;
    private long _commitIndex;
    private long _lastApplied;
    private DateTime _electionDeadline;
    private DateTime _lastLeaderContact = DateTime.MinValue;
    private DateTime _nextHeartbeat;

    public RaftNode(
        string id,
        IReadOnlyList<string> peers,
        IRaftStorage storage,
        IRaftTransport transport,
        IRaftStateMachine stateMachine,
        RaftOptions? options = null,
        Action<string>? log = null)
    {
        Id = id;
        Peers = peers;
        _storage = storage;
        _transport = transport;
        _stateMachine = stateMachine;
        _options = options ?? new RaftOptions();
        _log = log ?? (_ => { });
        (_currentTerm, _votedFor) = storage.LoadVote();
        ResetElectionDeadline();

        // Committed entries are final, so a restarted node can rebuild its
        // state at once and then catch up with the rest from the leader.
        _commitIndex = Math.Min(storage.LoadCommitIndex(), storage.LastIndex());
        ApplyCommitted();
        if (_commitIndex > 0)
            _log($"restored state from {_commitIndex} committed log entries");
    }

    public string Id { get; }
    public IReadOnlyList<string> Peers { get; }
    public RaftRole Role { get; private set; } = RaftRole.Follower;
    public string? LeaderId { get; private set; }

    private int Majority => (Peers.Count + 1) / 2 + 1;

    public RaftStatus Status()
    {
        lock (_gate)
        {
            var last = _storage.LastIndex();
            return new RaftStatus(Id, Role, _currentTerm, LeaderId, _commitIndex, _lastApplied,
                last, _storage.HashAt(last), Peers);
        }
    }

    /// <summary>Stops all activity; pending RPC replies are ignored afterwards.</summary>
    public void Stop()
    {
        lock (_gate)
            _stopped = true;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        await using var stop = ct.Register(Stop);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_options.Tick, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var now = DateTime.UtcNow;
            lock (_gate)
            {
                if (_stopped)
                    break;
                if (Role == RaftRole.Leader)
                {
                    if (!HasRecentQuorum(now))
                    {
                        // A leader cut off from the majority cannot commit anything; step down
                        // so clients see that this side of the partition has no leader.
                        _log($"term {_currentTerm}: lost contact with majority, stepping down");
                        BecomeFollower(_currentTerm, _votedFor);
                    }
                    else if (now >= _nextHeartbeat)
                    {
                        _nextHeartbeat = now + _options.HeartbeatInterval;
                        ReplicateToAll();
                    }
                }
                else if (now >= _electionDeadline)
                {
                    StartPreVote();
                }
            }
        }
    }

    /// <summary>
    /// Appends a new entry on the leader and waits until it is committed and
    /// applied by the state machine.
    /// </summary>
    public async Task<SubmitResult> SubmitAsync(string kind, string payload, TimeSpan timeout)
    {
        long index;
        TaskCompletionSource<ApplyResult?> done;
        lock (_gate)
        {
            if (_stopped || Role != RaftRole.Leader)
                return new SubmitResult(SubmitOutcome.NotLeader, 0, null, LeaderId);

            index = AppendLocal(kind, payload);
            done = _waiters[index].Done;
            AdvanceCommitIndex();
            ReplicateToAll();
        }

        var finished = await Task.WhenAny(done.Task, Task.Delay(timeout));
        if (finished != done.Task)
        {
            lock (_gate)
                return new SubmitResult(SubmitOutcome.Timeout, index, null, LeaderId);
        }

        var result = await done.Task;
        lock (_gate)
        {
            return result is null
                ? new SubmitResult(SubmitOutcome.Lost, index, null, LeaderId)
                : new SubmitResult(SubmitOutcome.Committed, index, result, LeaderId);
        }
    }

    public VoteResponse? HandleRequestVote(VoteRequest request)
    {
        lock (_gate)
        {
            if (_stopped)
                return null;

            var lastIndex = _storage.LastIndex();
            var lastTerm = _storage.TermAt(lastIndex);
            var upToDate = request.LastLogTerm > lastTerm
                || (request.LastLogTerm == lastTerm && request.LastLogIndex >= lastIndex);

            if (request.PreVote)
            {
                // Refuse while a working leader is known; never changes local state.
                var leaderAlive = Role == RaftRole.Leader
                    || DateTime.UtcNow - _lastLeaderContact < _options.ElectionTimeoutMin;
                return new VoteResponse(_currentTerm, request.Term > _currentTerm && upToDate && !leaderAlive);
            }

            if (request.Term < _currentTerm)
                return new VoteResponse(_currentTerm, false);
            if (request.Term > _currentTerm)
                BecomeFollower(request.Term, null);

            if (upToDate && (_votedFor is null || _votedFor == request.CandidateId))
            {
                _votedFor = request.CandidateId;
                _storage.SaveVote(_currentTerm, _votedFor);
                ResetElectionDeadline();
                return new VoteResponse(_currentTerm, true);
            }
            return new VoteResponse(_currentTerm, false);
        }
    }

    public AppendResponse? HandleAppendEntries(AppendRequest request)
    {
        lock (_gate)
        {
            if (_stopped)
                return null;
            if (request.Term < _currentTerm)
                return new AppendResponse(_currentTerm, false, 0, 0);
            if (request.Term > _currentTerm || Role != RaftRole.Follower)
                BecomeFollower(request.Term, request.Term == _currentTerm ? _votedFor : null);

            if (LeaderId != request.LeaderId)
                _log($"term {_currentTerm}: following leader {request.LeaderId}");
            LeaderId = request.LeaderId;
            _lastLeaderContact = DateTime.UtcNow;
            ResetElectionDeadline();

            var lastIndex = _storage.LastIndex();
            if (request.PrevLogIndex > lastIndex)
                return new AppendResponse(_currentTerm, false, 0, lastIndex + 1);
            var localTerm = _storage.TermAt(request.PrevLogIndex);
            if (localTerm != request.PrevLogTerm)
            {
                // Skip the whole conflicting term instead of going back one entry at a time.
                var conflictIndex = _storage.FirstIndexOfTerm(localTerm, request.PrevLogIndex);
                return new AppendResponse(_currentTerm, false, 0, Math.Max(conflictIndex, _commitIndex + 1));
            }

            var toAppend = new List<LogEntry>();
            foreach (var entry in request.Entries)
            {
                if (toAppend.Count == 0 && entry.Index <= lastIndex)
                {
                    if (_storage.TermAt(entry.Index) == entry.Term)
                        continue;
                    if (entry.Index <= _commitIndex)
                        throw new InvalidOperationException($"leader tried to overwrite committed entry {entry.Index}");
                    Truncate(entry.Index);
                    lastIndex = entry.Index - 1;
                }

                var previousHash = toAppend.Count > 0 ? toAppend[^1].Hash : _storage.HashAt(entry.Index - 1);
                if (!entry.HashMatches(previousHash))
                    return new AppendResponse(_currentTerm, false, 0, entry.Index);
                toAppend.Add(entry);
            }
            if (toAppend.Count > 0)
                _storage.Append(toAppend);

            var matchIndex = request.PrevLogIndex + request.Entries.Count;
            if (request.LeaderCommit > _commitIndex)
            {
                _commitIndex = Math.Max(_commitIndex, Math.Min(request.LeaderCommit, matchIndex));
                ApplyCommitted();
            }
            return new AppendResponse(_currentTerm, true, matchIndex, 0);
        }
    }

    private long AppendLocal(string kind, string payload)
    {
        var index = _storage.LastIndex() + 1;
        var entry = LogEntry.Create(index, _currentTerm, kind, payload, _storage.HashAt(index - 1));
        _storage.Append([entry]);
        _waiters[index] = (_currentTerm, new TaskCompletionSource<ApplyResult?>(TaskCreationOptions.RunContinuationsAsynchronously));
        return index;
    }

    private void StartPreVote()
    {
        ResetElectionDeadline();
        LeaderId = null;
        _preVotes.Clear();
        _preVotes.Add(Id);
        if (_preVotes.Count >= Majority)
        {
            StartElection();
            return;
        }

        var lastIndex = _storage.LastIndex();
        var request = new VoteRequest(_currentTerm + 1, Id, lastIndex, _storage.TermAt(lastIndex), PreVote: true);
        foreach (var peer in Peers)
            _ = RequestPreVoteAsync(peer, request);
    }

    private async Task RequestPreVoteAsync(string peer, VoteRequest request)
    {
        VoteResponse? response;
        using (var cts = new CancellationTokenSource(_options.RpcTimeout))
            response = await Call(() => _transport.RequestVoteAsync(peer, request, cts.Token));
        if (response is null)
            return;

        lock (_gate)
        {
            if (_stopped || Role == RaftRole.Leader || _currentTerm + 1 != request.Term)
                return;
            if (response.Term > _currentTerm)
            {
                BecomeFollower(response.Term, null);
                return;
            }
            if (!response.Granted)
                return;

            _preVotes.Add(peer);
            if (_preVotes.Count >= Majority)
                StartElection();
        }
    }

    private void StartElection()
    {
        Role = RaftRole.Candidate;
        _currentTerm++;
        _votedFor = Id;
        _storage.SaveVote(_currentTerm, _votedFor);
        LeaderId = null;
        _votes.Clear();
        _votes.Add(Id);
        ResetElectionDeadline();
        _log($"term {_currentTerm}: election started");

        if (_votes.Count >= Majority)
        {
            BecomeLeader();
            return;
        }

        var lastIndex = _storage.LastIndex();
        var request = new VoteRequest(_currentTerm, Id, lastIndex, _storage.TermAt(lastIndex));
        foreach (var peer in Peers)
            _ = RequestVoteAsync(peer, request);
    }

    private async Task RequestVoteAsync(string peer, VoteRequest request)
    {
        VoteResponse? response;
        using (var cts = new CancellationTokenSource(_options.RpcTimeout))
            response = await Call(() => _transport.RequestVoteAsync(peer, request, cts.Token));
        if (response is null)
            return;

        lock (_gate)
        {
            if (_stopped)
                return;
            if (response.Term > _currentTerm)
            {
                BecomeFollower(response.Term, null);
                return;
            }
            if (Role != RaftRole.Candidate || _currentTerm != request.Term || !response.Granted)
                return;

            _votes.Add(peer);
            if (_votes.Count >= Majority)
                BecomeLeader();
        }
    }

    private void BecomeLeader()
    {
        Role = RaftRole.Leader;
        LeaderId = Id;
        var next = _storage.LastIndex() + 1;
        var now = DateTime.UtcNow;
        foreach (var peer in Peers)
        {
            _nextIndex[peer] = next;
            _matchIndex[peer] = 0;
            _lastContact[peer] = now;
        }
        _log($"term {_currentTerm}: became LEADER");

        // An entry from the current term lets earlier entries commit (Raft section 5.4.2).
        AppendLocal(NoopKind, "");
        AdvanceCommitIndex();
        _nextHeartbeat = DateTime.UtcNow + _options.HeartbeatInterval;
        ReplicateToAll();
    }

    private void BecomeFollower(long term, string? votedFor)
    {
        var changed = Role != RaftRole.Follower || term != _currentTerm;
        Role = RaftRole.Follower;
        if (term != _currentTerm || votedFor != _votedFor)
        {
            _currentTerm = term;
            _votedFor = votedFor;
            _storage.SaveVote(_currentTerm, _votedFor);
        }
        if (changed)
        {
            LeaderId = null;
            _log($"term {_currentTerm}: follower");
        }
        ResetElectionDeadline();
    }

    private void ReplicateToAll()
    {
        foreach (var peer in Peers)
        {
            if (_inFlight.Add(peer))
                _ = ReplicateAsync(peer);
        }
    }

    private async Task ReplicateAsync(string peer)
    {
        try
        {
            while (true)
            {
                AppendRequest request;
                lock (_gate)
                {
                    if (_stopped || Role != RaftRole.Leader)
                        return;
                    var next = _nextIndex[peer];
                    var last = _storage.LastIndex();
                    var entries = next <= last
                        ? _storage.ReadLog(next, Math.Min(last, next + _options.MaxEntriesPerAppend - 1))
                        : [];
                    request = new AppendRequest(_currentTerm, Id, next - 1, _storage.TermAt(next - 1), entries, _commitIndex);
                }

                AppendResponse? response;
                using (var cts = new CancellationTokenSource(_options.RpcTimeout))
                    response = await Call(() => _transport.AppendEntriesAsync(peer, request, cts.Token));
                if (response is null)
                    return;

                lock (_gate)
                {
                    if (_stopped)
                        return;
                    if (response.Term > _currentTerm)
                    {
                        BecomeFollower(response.Term, null);
                        return;
                    }
                    if (Role != RaftRole.Leader || _currentTerm != request.Term)
                        return;

                    _lastContact[peer] = DateTime.UtcNow;
                    if (response.Success)
                    {
                        _matchIndex[peer] = Math.Max(_matchIndex[peer], response.MatchIndex);
                        _nextIndex[peer] = _matchIndex[peer] + 1;
                        AdvanceCommitIndex();
                    }
                    else
                    {
                        _nextIndex[peer] = Math.Max(1, Math.Min(_nextIndex[peer] - 1, response.ConflictIndex));
                    }

                    // Keep going while the peer is behind or has not yet heard the latest commit index.
                    if (_nextIndex[peer] > _storage.LastIndex() && request.LeaderCommit >= _commitIndex)
                        return;
                }
            }
        }
        finally
        {
            lock (_gate)
                _inFlight.Remove(peer);
        }
    }

    private void AdvanceCommitIndex()
    {
        for (var n = _storage.LastIndex(); n > _commitIndex; n--)
        {
            if (_storage.TermAt(n) != _currentTerm)
                break;
            var replicas = 1 + Peers.Count(p => _matchIndex.GetValueOrDefault(p) >= n);
            if (replicas >= Majority)
            {
                _commitIndex = n;
                ApplyCommitted();
                ReplicateToAll();
                break;
            }
        }
    }

    private void ApplyCommitted()
    {
        if (_lastApplied >= _commitIndex)
            return;

        _storage.SaveCommitIndex(_commitIndex);
        foreach (var entry in _storage.ReadLog(_lastApplied + 1, _commitIndex))
        {
            var result = _stateMachine.Apply(entry);
            _lastApplied = entry.Index;
            if (_waiters.Remove(entry.Index, out var waiter))
                waiter.Done.TrySetResult(waiter.Term == entry.Term ? result : null);
        }
    }

    private void Truncate(long fromIndex)
    {
        _log($"term {_currentTerm}: dropping uncommitted entries from index {fromIndex}");
        _storage.TruncateFrom(fromIndex);
        foreach (var index in _waiters.Keys.Where(i => i >= fromIndex).ToList())
        {
            _waiters.Remove(index, out var waiter);
            waiter.Done.TrySetResult(null);
        }
    }

    private bool HasRecentQuorum(DateTime now)
    {
        var window = _options.ElectionTimeoutMax;
        var reachable = 1 + Peers.Count(p => now - _lastContact.GetValueOrDefault(p) <= window);
        return reachable >= Majority;
    }

    private void ResetElectionDeadline()
    {
        var min = _options.ElectionTimeoutMin.TotalMilliseconds;
        var max = _options.ElectionTimeoutMax.TotalMilliseconds;
        _electionDeadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(min + Random.Shared.NextDouble() * (max - min));
    }

    private static async Task<T?> Call<T>(Func<Task<T?>> rpc) where T : class
    {
        try
        {
            return await rpc();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
