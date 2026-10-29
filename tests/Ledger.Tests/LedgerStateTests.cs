using Ledger.Core.Crypto;
using Ledger.Core.Domain;
using Ledger.Core.State;

namespace Ledger.Tests;

public class LedgerStateTests : IDisposable
{
    private readonly TestUsers _u = new();
    private readonly LedgerState _state;

    public LedgerStateTests()
    {
        _state = new LedgerState(_u.Operator.PublicKey);
    }

    public void Dispose() => _u.Dispose();

    private string Issue(KeyPair to)
    {
        var id = Guid.NewGuid().ToString();
        var result = _state.Apply(SignedOperation.Sign(Operation.Issue(id, to.PublicKey, "P-17", "2026-11-05"), _u.Operator));
        Assert.True(result.Accepted, result.Reason);
        return id;
    }

    private ApplyResult Transfer(string id, KeyPair signer, KeyPair to) =>
        _state.Apply(SignedOperation.Sign(
            Operation.Transfer(id, signer.PublicKey, to.PublicKey, _state.Get(id)!.Version), signer));

    private ApplyResult Redeem(string id, KeyPair signer) =>
        _state.Apply(SignedOperation.Sign(
            Operation.Redeem(id, signer.PublicKey, _state.Get(id)!.Version), signer));

    [Fact]
    public void IssueCreatesActiveAssetForRecipient()
    {
        var id = Issue(_u.Alice);

        var asset = _state.Get(id)!;
        Assert.Equal(_u.Alice.PublicKey, asset.Owner);
        Assert.Equal(AssetStatus.Active, asset.Status);
        Assert.Equal("P-17", asset.Spot);
    }

    [Fact]
    public void OnlyOperatorCanIssue()
    {
        var op = Operation.Issue(Guid.NewGuid().ToString(), _u.Alice.PublicKey, "P-1", null);

        var result = _state.Apply(SignedOperation.Sign(op, _u.Alice));

        Assert.False(result.Accepted);
        Assert.Null(_state.Get(op.AssetId));
    }

    [Fact]
    public void OwnerCanTransfer()
    {
        var id = Issue(_u.Alice);

        Assert.True(Transfer(id, _u.Alice, _u.Bob).Accepted);

        var asset = _state.Get(id)!;
        Assert.Equal(_u.Bob.PublicKey, asset.Owner);
        Assert.Equal(AssetStatus.Active, asset.Status);
    }

    [Fact]
    public void NonOwnerCannotTransfer()
    {
        var id = Issue(_u.Alice);
        Transfer(id, _u.Alice, _u.Bob);

        var result = Transfer(id, _u.Charlie, _u.Charlie);

        Assert.False(result.Accepted);
        Assert.Equal(_u.Bob.PublicKey, _state.Get(id)!.Owner);
    }

    [Fact]
    public void RedeemKeepsOwner()
    {
        var id = Issue(_u.Bob);

        Assert.True(Redeem(id, _u.Bob).Accepted);

        var asset = _state.Get(id)!;
        Assert.Equal(_u.Bob.PublicKey, asset.Owner);
        Assert.Equal(AssetStatus.Redeemed, asset.Status);
    }

    [Fact]
    public void RedeemedAssetCannotBeRedeemedOrTransferred()
    {
        var id = Issue(_u.Bob);
        Redeem(id, _u.Bob);

        Assert.False(Redeem(id, _u.Bob).Accepted);
        Assert.False(Transfer(id, _u.Bob, _u.Charlie).Accepted);

        var asset = _state.Get(id)!;
        Assert.Equal(_u.Bob.PublicKey, asset.Owner);
        Assert.Equal(AssetStatus.Redeemed, asset.Status);
    }

    [Fact]
    public void UnsignedTransferIsRejected()
    {
        var id = Issue(_u.Alice);
        var op = Operation.Transfer(id, _u.Alice.PublicKey, _u.Bob.PublicKey, 1);

        var result = _state.Apply(SignedOperation.Unsigned(op));

        Assert.False(result.Accepted);
        Assert.Equal(_u.Alice.PublicKey, _state.Get(id)!.Owner);
    }

    [Fact]
    public void TransferSignedByOtherUserIsRejected()
    {
        var id = Issue(_u.Alice);
        var op = Operation.Transfer(id, _u.Alice.PublicKey, _u.Bob.PublicKey, 1);

        var result = _state.Apply(SignedOperation.Sign(op, _u.Charlie));

        Assert.False(result.Accepted);
        Assert.Equal(_u.Alice.PublicKey, _state.Get(id)!.Owner);
    }

    [Fact]
    public void ReplayedOperationIsRejected()
    {
        var id = Issue(_u.Alice);
        var signed = SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Bob.PublicKey, 1), _u.Alice);

        Assert.True(_state.Apply(signed).Accepted);
        var replay = _state.Apply(signed);

        Assert.False(replay.Accepted);
        Assert.Equal(_u.Bob.PublicKey, _state.Get(id)!.Owner);
        Assert.Equal(2, _state.Get(id)!.Version);
    }

    [Fact]
    public void ConflictingOperationsOnSameNonceOnlyFirstWins()
    {
        var id = Issue(_u.Alice);
        var toBob = SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Bob.PublicKey, 1), _u.Alice);
        var toCharlie = SignedOperation.Sign(Operation.Transfer(id, _u.Alice.PublicKey, _u.Charlie.PublicKey, 1), _u.Alice);

        Assert.True(_state.Apply(toCharlie).Accepted);
        Assert.False(_state.Apply(toBob).Accepted);

        Assert.Equal(_u.Charlie.PublicKey, _state.Get(id)!.Owner);
    }

    [Fact]
    public void HistoryContainsAllOperationsInOrder()
    {
        var id = Issue(_u.Alice);
        Transfer(id, _u.Alice, _u.Bob);
        Transfer(id, _u.Bob, _u.Charlie);
        Redeem(id, _u.Charlie);
        Redeem(id, _u.Charlie);

        var history = _state.History(id);

        Assert.Equal(
            [OperationType.Issue, OperationType.Transfer, OperationType.Transfer, OperationType.Redeem],
            history.Select(h => h.Type));
        Assert.Null(history[0].From);
        Assert.Equal(_u.Alice.PublicKey, history[0].To);
        Assert.Equal(_u.Alice.PublicKey, history[1].From);
        Assert.Equal(_u.Bob.PublicKey, history[1].To);
        Assert.Equal(_u.Bob.PublicKey, history[2].From);
        Assert.Equal(_u.Charlie.PublicKey, history[2].To);
        Assert.Equal(_u.Charlie.PublicKey, history[3].From);
        Assert.Equal(4, history.Select(h => h.OpId).Distinct().Count());
    }
}
