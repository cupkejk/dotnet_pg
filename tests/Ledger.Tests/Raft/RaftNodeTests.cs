using Ledger.Core.Log;
using Ledger.Node.Raft;

namespace Ledger.Tests.Raft;

public class RaftNodeTests
{
    private static readonly string[] Nodes = ["A", "B", "C"];
    private static readonly TimeSpan SubmitTimeout = TimeSpan.FromSeconds(3);

    private static List<string> Applied(TestCluster cluster, string id) =>
        ((RecordingStateMachine)cluster.StateMachine(id)).Payloads;

    [Fact]
    public async Task ElectsExactlyOneLeader()
    {
        await using var cluster = new TestCluster(Nodes);

        var leader = await cluster.WaitForLeaderAsync();
        await Task.Delay(300);

        Assert.Single(Nodes, id => cluster.Node(id).Role == RaftRole.Leader);
        var term = leader.Status().Term;
        Assert.All(Nodes, id => Assert.Equal(term, cluster.Node(id).Status().Term));
    }

    [Fact]
    public async Task CommittedEntryIsAppliedOnAllNodes()
    {
        await using var cluster = new TestCluster(Nodes);
        var leader = await cluster.WaitForLeaderAsync();

        var result = await leader.SubmitAsync(LogEntry.OperationKind, "x1", SubmitTimeout);

        Assert.Equal(SubmitOutcome.Committed, result.Outcome);
        await TestCluster.WaitUntilAsync(() => Nodes.All(id => Applied(cluster, id).SequenceEqual(["x1"])));
    }

    [Fact]
    public async Task FollowerRejectsSubmit()
    {
        await using var cluster = new TestCluster(Nodes);
        var leader = await cluster.WaitForLeaderAsync();
        var follower = cluster.Node(Nodes.First(id => id != leader.Id));

        var result = await follower.SubmitAsync(LogEntry.OperationKind, "x", SubmitTimeout);

        Assert.Equal(SubmitOutcome.NotLeader, result.Outcome);
        Assert.Equal(leader.Id, result.LeaderId);
    }

    [Fact]
    public async Task ClusterSurvivesLeaderCrash()
    {
        await using var cluster = new TestCluster(Nodes);
        var first = await cluster.WaitForLeaderAsync();
        await first.SubmitAsync(LogEntry.OperationKind, "before", SubmitTimeout);

        await cluster.StopAsync(first.Id);
        var survivors = Nodes.Where(id => id != first.Id).ToList();
        var second = await cluster.WaitForLeaderAsync(survivors);
        var result = await second.SubmitAsync(LogEntry.OperationKind, "after", SubmitTimeout);

        Assert.Equal(SubmitOutcome.Committed, result.Outcome);
        await TestCluster.WaitUntilAsync(() =>
            survivors.All(id => Applied(cluster, id).SequenceEqual(["before", "after"])));
    }

    [Fact]
    public async Task MinorityCannotCommitAndConvergesAfterHeal()
    {
        await using var cluster = new TestCluster(Nodes);
        var oldLeader = await cluster.WaitForLeaderAsync();
        var majority = Nodes.Where(id => id != oldLeader.Id).ToList();

        cluster.Network.Partition([oldLeader.Id], majority);
        var minorityResult = await oldLeader.SubmitAsync(LogEntry.OperationKind, "minority", TimeSpan.FromMilliseconds(500));
        var newLeader = await cluster.WaitForLeaderAsync(majority);
        var majorityResult = await newLeader.SubmitAsync(LogEntry.OperationKind, "majority", SubmitTimeout);

        Assert.NotEqual(SubmitOutcome.Committed, minorityResult.Outcome);
        Assert.Equal(SubmitOutcome.Committed, majorityResult.Outcome);

        cluster.Network.Heal();
        await TestCluster.WaitUntilAsync(() => Nodes.All(id => Applied(cluster, id).SequenceEqual(["majority"])));
        await TestCluster.WaitUntilAsync(() =>
            Nodes.Select(id => cluster.Node(id).Status().LastLogHash).Distinct().Count() == 1);
    }

    [Fact]
    public async Task RestartedNodeCatchesUp()
    {
        await using var cluster = new TestCluster(Nodes);
        var leader = await cluster.WaitForLeaderAsync();
        var lagging = Nodes.First(id => id != leader.Id);

        await cluster.StopAsync(lagging);
        for (var i = 0; i < 5; i++)
            Assert.Equal(SubmitOutcome.Committed, (await leader.SubmitAsync(LogEntry.OperationKind, $"e{i}", SubmitTimeout)).Outcome);

        cluster.Start(lagging);
        await TestCluster.WaitUntilAsync(() => Applied(cluster, lagging).Count == 5);
        Assert.Equal(["e0", "e1", "e2", "e3", "e4"], Applied(cluster, lagging));
    }

    [Fact]
    public async Task RestartedNodeRestoresCommittedStateWithoutLeader()
    {
        await using var cluster = new TestCluster(Nodes);
        var leader = await cluster.WaitForLeaderAsync();
        for (var i = 0; i < 3; i++)
            await leader.SubmitAsync(LogEntry.OperationKind, $"e{i}", SubmitTimeout);

        foreach (var id in Nodes)
            await cluster.StopAsync(id);
        cluster.Start(leader.Id);

        Assert.Equal(["e0", "e1", "e2"], Applied(cluster, leader.Id));
    }

    [Fact]
    public async Task DivergentFollowerLogIsRepaired()
    {
        await using var cluster = new TestCluster(Nodes);
        var oldLeader = await cluster.WaitForLeaderAsync();
        var others = Nodes.Where(id => id != oldLeader.Id).ToList();

        cluster.Network.Partition([oldLeader.Id], others);
        for (var i = 0; i < 4; i++)
            await oldLeader.SubmitAsync(LogEntry.OperationKind, $"stale{i}", TimeSpan.FromMilliseconds(100));
        var newLeader = await cluster.WaitForLeaderAsync(others);
        for (var i = 0; i < 3; i++)
            await newLeader.SubmitAsync(LogEntry.OperationKind, $"fresh{i}", SubmitTimeout);

        cluster.Network.Heal();
        await TestCluster.WaitUntilAsync(() =>
            Nodes.All(id => Applied(cluster, id).SequenceEqual(["fresh0", "fresh1", "fresh2"])));
    }

    [Fact]
    public async Task IsolatedLeaderStepsDown()
    {
        await using var cluster = new TestCluster(Nodes);
        var leader = await cluster.WaitForLeaderAsync();

        cluster.Network.Partition([leader.Id], Nodes.Where(id => id != leader.Id));

        await TestCluster.WaitUntilAsync(() => leader.Role != RaftRole.Leader);
    }

    [Fact]
    public async Task ReturningIsolatedFollowerDoesNotDisruptLeader()
    {
        await using var cluster = new TestCluster(Nodes);
        var leader = await cluster.WaitForLeaderAsync();
        var term = leader.Status().Term;
        var follower = Nodes.First(id => id != leader.Id);

        cluster.Network.Partition([follower], Nodes.Where(id => id != follower));
        await Task.Delay(1000);
        cluster.Network.Heal();
        await Task.Delay(500);

        Assert.Equal(RaftRole.Leader, leader.Role);
        Assert.Equal(term, leader.Status().Term);
        Assert.Equal(term, cluster.Node(follower).Status().Term);
    }
}
