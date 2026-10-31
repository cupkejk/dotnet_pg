namespace Ledger.Node.Raft;

public sealed record RaftOptions
{
    public TimeSpan ElectionTimeoutMin { get; init; } = TimeSpan.FromMilliseconds(1500);
    public TimeSpan ElectionTimeoutMax { get; init; } = TimeSpan.FromMilliseconds(3000);
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan RpcTimeout { get; init; } = TimeSpan.FromMilliseconds(1000);
    public TimeSpan Tick { get; init; } = TimeSpan.FromMilliseconds(50);
    public int MaxEntriesPerAppend { get; init; } = 100;
}
