using Ledger.Core;
using Ledger.Core.Domain;
using Ledger.Core.Log;
using Ledger.Verifier;

namespace Ledger.Tests;

public class LogVerifierTests : IDisposable
{
    private readonly TestUsers _u = new();

    public void Dispose() => _u.Dispose();

    private List<LogEntry> BuildLog(params SignedOperation[] ops)
    {
        var log = new List<LogEntry>();
        var previous = LogEntry.GenesisHash;
        foreach (var op in ops)
        {
            var entry = LogEntry.Create(log.Count + 1, 1, LogEntry.OperationKind, LedgerJson.Serialize(op), previous);
            log.Add(entry);
            previous = entry.Hash;
        }
        return log;
    }

    [Fact]
    public void ReplaysSignedLogToFinalState()
    {
        var id = Guid.NewGuid().ToString();
        var log = BuildLog(
            SignedOperation.Sign(Operation.Issue(id, _u.Alice.PublicKey, "P-3", null), _u.Operator),
            SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Bob.PublicKey, 1), _u.Alice),
            SignedOperation.Sign(Operation.Transfer(id, _u.Bob.PublicKey, _u.Charlie.PublicKey, 2), _u.Bob),
            SignedOperation.Sign(Operation.Redeem(id, _u.Charlie.PublicKey, 3), _u.Charlie));

        var report = LogVerifier.Verify(log, _u.Operator.PublicKey);

        Assert.True(report.ChainValid);
        Assert.Equal(4, report.Accepted);
        var asset = report.State.Get(id)!;
        Assert.Equal(_u.Charlie.PublicKey, asset.Owner);
        Assert.Equal(AssetStatus.Redeemed, asset.Status);
    }

    [Fact]
    public void DetectsModifiedEntry()
    {
        var id = Guid.NewGuid().ToString();
        var log = BuildLog(
            SignedOperation.Sign(Operation.Issue(id, _u.Alice.PublicKey, null, null), _u.Operator),
            SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Bob.PublicKey, 1), _u.Alice));

        log[1] = log[1] with { Payload = log[1].Payload.Replace("\"nonce\":1", "\"nonce\":7") };

        Assert.False(LogVerifier.Verify(log, _u.Operator.PublicKey).ChainValid);
    }

    [Fact]
    public void ForgedEntryWithValidHashIsRejectedByRules()
    {
        var id = Guid.NewGuid().ToString();
        var log = BuildLog(
            SignedOperation.Sign(Operation.Issue(id, _u.Alice.PublicKey, null, null), _u.Operator),
            SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Charlie.PublicKey, 1), _u.Charlie));

        var report = LogVerifier.Verify(log, _u.Operator.PublicKey);

        Assert.True(report.ChainValid);
        Assert.Equal(1, report.Rejected);
        Assert.Equal(_u.Alice.PublicKey, report.State.Get(id)!.Owner);
    }
}
