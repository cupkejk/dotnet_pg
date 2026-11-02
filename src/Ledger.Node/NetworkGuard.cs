namespace Ledger.Node;

/// <summary>
/// Simulated network partition. Traffic to and from blocked peers is dropped
/// in both directions (Raft RPCs and forwarded client requests).
/// </summary>
public sealed class NetworkGuard
{
    private readonly object _gate = new();
    private readonly HashSet<string> _blocked = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Blocked
    {
        get
        {
            lock (_gate)
                return _blocked.Order().ToList();
        }
    }

    public bool IsBlocked(string? peer)
    {
        if (peer is null)
            return false;
        lock (_gate)
            return _blocked.Contains(peer);
    }

    public void Block(IEnumerable<string> peers)
    {
        lock (_gate)
            _blocked.UnionWith(peers);
    }

    public void Clear()
    {
        lock (_gate)
            _blocked.Clear();
    }
}
