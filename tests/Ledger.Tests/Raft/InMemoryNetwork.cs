using Ledger.Node.Raft;

namespace Ledger.Tests.Raft;

/// <summary>
/// Delivers RPCs between nodes in the same process. Links can be cut to
/// simulate crashed nodes and network partitions.
/// </summary>
public sealed class InMemoryNetwork
{
    private readonly object _gate = new();
    private readonly Dictionary<string, RaftNode> _nodes = new();
    private readonly HashSet<(string, string)> _cut = new();

    public void Attach(RaftNode node)
    {
        lock (_gate)
            _nodes[node.Id] = node;
    }

    public void Detach(string id)
    {
        lock (_gate)
            _nodes.Remove(id);
    }

    public void Partition(IEnumerable<string> left, IEnumerable<string> right)
    {
        lock (_gate)
        {
            foreach (var a in left)
            foreach (var b in right)
            {
                _cut.Add((a, b));
                _cut.Add((b, a));
            }
        }
    }

    public void Heal()
    {
        lock (_gate)
            _cut.Clear();
    }

    public IRaftTransport TransportFor(string from) => new Transport(this, from);

    private RaftNode? Route(string from, string to)
    {
        lock (_gate)
            return _cut.Contains((from, to)) ? null : _nodes.GetValueOrDefault(to);
    }

    private sealed class Transport(InMemoryNetwork network, string from) : IRaftTransport
    {
        public async Task<VoteResponse?> RequestVoteAsync(string peer, VoteRequest request, CancellationToken ct)
        {
            await Task.Yield();
            return network.Route(from, peer)?.HandleRequestVote(request);
        }

        public async Task<AppendResponse?> AppendEntriesAsync(string peer, AppendRequest request, CancellationToken ct)
        {
            await Task.Yield();
            return network.Route(from, peer)?.HandleAppendEntries(request);
        }
    }
}
