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

    private List<LogEntry> ThreeTransfersLog(out string id)
    {
        id = Guid.NewGuid().ToString();
        return BuildLog(
            SignedOperation.Sign(Operation.Issue(id, _u.Alice.PublicKey, null, null), _u.Operator),
            SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Bob.PublicKey, 1), _u.Alice),
            SignedOperation.Sign(Operation.Transfer(id, _u.Bob.PublicKey, _u.Charlie.PublicKey, 2), _u.Bob),
            SignedOperation.Sign(Operation.Redeem(id, _u.Charlie.PublicKey, 3), _u.Charlie));
    }

    [Fact]
    public void TruncatedSourceIsReportedAsBehind()
    {
        var full = ThreeTransfersLog(out var id);
        var truncated = full.Take(3).ToList();
        var key = _u.Operator.PublicKey;

        var (canonical, sources) = LogVerifier.Compare(
            [LogVerifier.Verify(truncated, key), LogVerifier.Verify(full, key), LogVerifier.Verify(full, key)]);

        Assert.Equal(1, canonical);
        Assert.Equal(Agreement.Behind, sources[0].Agreement);
        Assert.Equal(1, sources[0].Detail);
        Assert.Equal(Agreement.InSync, sources[2].Agreement);
        Assert.Equal(AssetStatus.Active, LogVerifier.Verify(truncated, key).State.Get(id)!.Status);
    }

    [Fact]
    public void DifferentHistoryIsReportedAsDiverged()
    {
        var log = ThreeTransfersLog(out var id);
        var other = log.Take(1).ToList();
        other.Add(LogEntry.Create(2, 1, LogEntry.OperationKind,
            LedgerJson.Serialize(SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Charlie.PublicKey, 1), _u.Alice)),
            other[0].Hash));
        var key = _u.Operator.PublicKey;

        var (_, sources) = LogVerifier.Compare([LogVerifier.Verify(log, key), LogVerifier.Verify(other, key)]);

        Assert.Equal(Agreement.InSync, sources[0].Agreement);
        Assert.Equal(Agreement.Diverged, sources[1].Agreement);
        Assert.Equal(2, sources[1].Detail);
    }

    [Fact]
    public void BrokenChainIsInvalidAndNotCanonical()
    {
        var log = ThreeTransfersLog(out _);
        var tampered = log.ToList();
        tampered[3] = tampered[3] with { Payload = tampered[3].Payload.Replace("REDEEM", "TRANSFER") };
        var key = _u.Operator.PublicKey;

        var (canonical, sources) = LogVerifier.Compare([LogVerifier.Verify(tampered, key), LogVerifier.Verify(log.Take(2).ToList(), key)]);

        Assert.Equal(1, canonical);
        Assert.Equal(Agreement.Invalid, sources[0].Agreement);
    }
}
