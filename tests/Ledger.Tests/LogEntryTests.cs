using Ledger.Core.Log;

namespace Ledger.Tests;

public class LogEntryTests
{
    [Fact]
    public void HashChainDetectsTampering()
    {
        var first = LogEntry.Create(1, 1, LogEntry.OperationKind, "{\"a\":1}", LogEntry.GenesisHash);
        var second = LogEntry.Create(2, 1, LogEntry.OperationKind, "{\"a\":2}", first.Hash);

        Assert.True(first.HashMatches(LogEntry.GenesisHash));
        Assert.True(second.HashMatches(first.Hash));

        var tampered = first with { Payload = "{\"a\":3}" };
        Assert.False(tampered.HashMatches(LogEntry.GenesisHash));
        Assert.False(second.HashMatches(LogEntry.Create(1, 1, LogEntry.OperationKind, "{\"a\":3}", LogEntry.GenesisHash).Hash));
    }
}
