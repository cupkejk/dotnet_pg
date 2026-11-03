using Ledger.Core.Crypto;
using Ledger.Core.Domain;

namespace Ledger.Core.State;

/// <summary>
/// Deterministic state machine. Every node applies the same operations
/// in the same order and ends up with the same set of assets.
/// </summary>
public sealed class LedgerState
{
    private readonly Dictionary<string, Asset> _assets = new();
    private readonly HashSet<string> _appliedOps = new();
    private readonly Dictionary<string, List<HistoryEntry>> _history = new();

    public LedgerState(string operatorKey)
    {
        OperatorKey = operatorKey;
    }

    /// <summary>Public key of the parking operator, the only party allowed to issue.</summary>
    public string OperatorKey { get; }

    public IEnumerable<Asset> Assets => _assets.Values.Select(a => a.Clone());

    public Asset? Get(string assetId) =>
        _assets.TryGetValue(assetId, out var asset) ? asset.Clone() : null;

    /// <summary>Chronological list of accepted operations of an asset.</summary>
    public IReadOnlyList<HistoryEntry> History(string assetId) =>
        _history.TryGetValue(assetId, out var entries) ? entries.ToList() : [];

    public bool IsApplied(string opId) => _appliedOps.Contains(opId);

    public ApplyResult Validate(SignedOperation signed)
    {
        if (!signed.IsSigned)
            return ApplyResult.Reject("missing signature");
        if (!signed.HasValidSignature())
            return ApplyResult.Reject("invalid signature");

        var op = signed.Op;
        var signer = signed.Signer!;
        if (_appliedOps.Contains(op.OpId))
            return ApplyResult.Reject("operation already executed (replay)");

        switch (op.Type)
        {
            case OperationType.Issue:
                if (signer != OperatorKey)
                    return ApplyResult.Reject("only the parking operator can issue reservations");
                if (_assets.ContainsKey(op.AssetId))
                    return ApplyResult.Reject("asset already exists");
                if (!KeyPair.IsValidPublicKey(op.To))
                    return ApplyResult.Reject("recipient is not a valid public key");
                if (op.Nonce != 0)
                    return ApplyResult.Reject("issue must use nonce 0");
                return ApplyResult.Ok;

            case OperationType.Transfer:
            case OperationType.Redeem:
                if (!_assets.TryGetValue(op.AssetId, out var asset))
                    return ApplyResult.Reject("asset not found");
                if (asset.Status == AssetStatus.Redeemed)
                    return ApplyResult.Reject("asset already redeemed");
                if (op.Nonce != asset.Version)
                    return ApplyResult.Reject(
                        $"stale nonce {op.Nonce}, expected {asset.Version}: the asset changed after the operation was signed");
                if (signer != asset.Owner)
                    return ApplyResult.Reject("signer is not the current owner");
                if (op.From != asset.Owner)
                    return ApplyResult.Reject("operation sender is not the current owner");
                if (op.Type == OperationType.Transfer)
                {
                    if (!KeyPair.IsValidPublicKey(op.To))
                        return ApplyResult.Reject("recipient is not a valid public key");
                    if (op.To == asset.Owner)
                        return ApplyResult.Reject("recipient already owns the asset");
                }
                return ApplyResult.Ok;

            default:
                return ApplyResult.Reject($"unknown operation type {op.Type}");
        }
    }

    public ApplyResult Apply(SignedOperation signed, long logIndex = 0)
    {
        var result = Validate(signed);
        if (!result.Accepted)
            return result;

        var op = signed.Op;
        switch (op.Type)
        {
            case OperationType.Issue:
                _assets[op.AssetId] = new Asset
                {
                    Id = op.AssetId,
                    Owner = op.To!,
                    Status = AssetStatus.Active,
                    Spot = op.Spot,
                    Date = op.Date,
                    Version = 1
                };
                break;
            case OperationType.Transfer:
                _assets[op.AssetId].Owner = op.To!;
                _assets[op.AssetId].Version++;
                break;
            case OperationType.Redeem:
                _assets[op.AssetId].Status = AssetStatus.Redeemed;
                _assets[op.AssetId].Version++;
                break;
        }

        _appliedOps.Add(op.OpId);

        if (!_history.TryGetValue(op.AssetId, out var history))
            _history[op.AssetId] = history = new List<HistoryEntry>();
        history.Add(new HistoryEntry
        {
            Seq = history.Count + 1,
            LogIndex = logIndex,
            OpId = op.OpId,
            Type = op.Type,
            AssetId = op.AssetId,
            From = op.From,
            To = op.To,
            Signer = signed.Signer!,
            Signature = signed.Signature!,
            Timestamp = op.Timestamp
        });

        return result;
    }
}
