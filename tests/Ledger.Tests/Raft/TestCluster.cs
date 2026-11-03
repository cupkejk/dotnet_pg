using Ledger.Core.Log;
using Ledger.Core.State;
using Ledger.Node.Raft;
using Ledger.Node.Storage;

namespace Ledger.Tests.Raft;

public sealed class RecordingStateMachine : IRaftStateMachine
{
    private readonly List<LogEntry> _applied = new();

    public List<string> Payloads
    {
        get
        {
            lock (_applied)
                return _applied.Where(e => e.Kind != RaftNode.NoopKind).Select(e => e.Payload).ToList();
        }
    }

    public ApplyResult Apply(LogEntry entry)
    {
        lock (_applied)
            _applied.Add(entry);
        return ApplyResult.Ok;
    }
}

/// <summary>Raft cluster running in one process with fast timeouts.</summary>
public sealed class TestCluster : IAsyncDisposable
{
    public static readonly RaftOptions FastOptions = new()
    {
        ElectionTimeoutMin = TimeSpan.FromMilliseconds(150),
        ElectionTimeoutMax = TimeSpan.FromMilliseconds(300),
        HeartbeatInterval = TimeSpan.FromMilliseconds(40),
        RpcTimeout = TimeSpan.FromMilliseconds(200),
        Tick = TimeSpan.FromMilliseconds(10)
    };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "raft-test-" + Guid.NewGuid());
    private readonly Dictionary<string, Member> _members = new();
    private readonly Func<SqliteStore, IRaftStateMachine> _stateMachineFactory;

    public TestCluster(IEnumerable<string> ids, Func<SqliteStore, IRaftStateMachine>? stateMachineFactory = null)
    {
        Ids = ids.ToList();
        _stateMachineFactory = stateMachineFactory ?? (_ => new RecordingStateMachine());
        foreach (var id in Ids)
            Start(id);
    }

    public List<string> Ids { get; }
    public InMemoryNetwork Network { get; } = new();

    public RaftNode Node(string id) => _members[id].Node;

    public IRaftStateMachine StateMachine(string id) => _members[id].StateMachine;

    public bool IsRunning(string id) => _members.ContainsKey(id);

    public void Start(string id)
    {
        var store = new SqliteStore(Path.Combine(_dir, id, "ledger.db"));
        var stateMachine = _stateMachineFactory(store);
        var node = new RaftNode(id, Ids.Where(p => p != id).ToList(), store,
            Network.TransportFor(id), stateMachine, FastOptions);
        var cts = new CancellationTokenSource();
        Network.Attach(node);
        _members[id] = new Member(node, store, stateMachine, cts, node.RunAsync(cts.Token));
    }

    public async Task StopAsync(string id)
    {
        if (!_members.Remove(id, out var member))
            return;
        Network.Detach(id);
        await member.Cts.CancelAsync();
        await member.Loop;
        member.Store.Dispose();
    }

    public async Task<RaftNode> WaitForLeaderAsync(IEnumerable<string>? among = null, TimeSpan? timeout = null)
    {
        var candidates = (among ?? Ids).ToList();
        RaftNode? leader = null;
        await WaitUntilAsync(() =>
        {
            leader = candidates.Where(IsRunning).Select(Node)
                .Where(n => n.Role == RaftRole.Leader)
                .MaxBy(n => n.Status().Term);
            return leader is not null;
        }, timeout);
        return leader!;
    }

    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("condition not reached");
            await Task.Delay(20);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var id in _members.Keys.ToList())
            await StopAsync(id);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private sealed record Member(
        RaftNode Node,
        SqliteStore Store,
        IRaftStateMachine StateMachine,
        CancellationTokenSource Cts,
        Task Loop);
}
