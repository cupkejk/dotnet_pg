using Ledger.Core;
using Ledger.Core.Domain;
using Ledger.Core.Log;
using Ledger.Node;
using Ledger.Node.Raft;

namespace Ledger.Tests.Raft;

/// <summary>Reservation rules running on top of the replicated log (T11-T14).</summary>
public class ClusterLedgerTests : IDisposable
{
    private static readonly string[] Nodes = ["A", "B", "C"];
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    private readonly TestUsers _u = new();

    public void Dispose() => _u.Dispose();

    private TestCluster NewCluster() => new(Nodes, store =>
    {
        var ledger = new LedgerService(_u.Operator.PublicKey, store);
        ledger.Reset();
        return ledger;
    });

    private static LedgerService Ledger(TestCluster cluster, string id) => (LedgerService)cluster.StateMachine(id);

    private static Task<SubmitResult> Submit(RaftNode leader, SignedOperation op, TimeSpan? timeout = null) =>
        leader.SubmitAsync(LogEntry.OperationKind, LedgerJson.Serialize(op), timeout ?? Timeout);

    private async Task<string> IssueToAliceAsync(RaftNode leader)
    {
        var id = Guid.NewGuid().ToString();
        var result = await Submit(leader, SignedOperation.Sign(Operation.Issue(id, _u.Alice.PublicKey, "P-12", null), _u.Operator));
        Assert.True(result.Result!.Accepted);
        return id;
    }

    [Fact]
    public async Task ConcurrentConflictingTransfersOnlyOneWins()
    {
        await using var cluster = NewCluster();
        var leader = await cluster.WaitForLeaderAsync();
        var id = await IssueToAliceAsync(leader);
        var toBob = SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Bob.PublicKey, 1), _u.Alice);
        var toCharlie = SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Charlie.PublicKey, 1), _u.Alice);

        var results = await Task.WhenAll(Submit(leader, toBob), Submit(leader, toCharlie));

        Assert.Single(results, r => r.Result!.Accepted);
        var winner = results[0].Result!.Accepted ? _u.Bob.PublicKey : _u.Charlie.PublicKey;
        await TestCluster.WaitUntilAsync(() => Nodes.All(n => Ledger(cluster, n).GetAsset(id)?.Owner == winner));
    }

    [Fact]
    public async Task PartitionedConflictConvergesToMajorityChoice()
    {
        await using var cluster = NewCluster();
        var oldLeader = await cluster.WaitForLeaderAsync();
        var id = await IssueToAliceAsync(oldLeader);
        await TestCluster.WaitUntilAsync(() => Nodes.All(n => Ledger(cluster, n).GetAsset(id) is not null));
        var toBob = SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Bob.PublicKey, 1), _u.Alice);
        var toCharlie = SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Charlie.PublicKey, 1), _u.Alice);
        var majority = Nodes.Where(n => n != oldLeader.Id).ToList();

        cluster.Network.Partition([oldLeader.Id], majority);
        var minority = await Submit(oldLeader, toBob, TimeSpan.FromMilliseconds(500));
        var newLeader = await cluster.WaitForLeaderAsync(majority);
        var winner = await Submit(newLeader, toCharlie);
        cluster.Network.Heal();

        Assert.NotEqual(SubmitOutcome.Committed, minority.Outcome);
        Assert.True(winner.Result!.Accepted);
        await TestCluster.WaitUntilAsync(() =>
            Nodes.All(n => Ledger(cluster, n).GetAsset(id)?.Owner == _u.Charlie.PublicKey));
        Assert.All(Nodes, n => Assert.Equal(2, Ledger(cluster, n).GetHistory(id).Count));
    }
}
