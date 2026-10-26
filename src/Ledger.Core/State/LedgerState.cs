using Ledger.Core.Domain;

namespace Ledger.Core.State;

/// <summary>
/// Deterministic state machine. Every node applies the same operations
/// in the same order and ends up with the same set of assets.
/// </summary>
public sealed class LedgerState
{
    private readonly Dictionary<string, Asset> _assets = new();

    public LedgerState(string operatorId)
    {
        OperatorId = operatorId;
    }

    public string OperatorId { get; }

    public IEnumerable<Asset> Assets => _assets.Values.Select(a => a.Clone());

    public Asset? Get(string assetId) =>
        _assets.TryGetValue(assetId, out var asset) ? asset.Clone() : null;

    public ApplyResult Validate(Operation op, string actor)
    {
        switch (op.Type)
        {
            case OperationType.Issue:
                if (actor != OperatorId)
                    return ApplyResult.Reject("only the parking operator can issue reservations");
                if (_assets.ContainsKey(op.AssetId))
                    return ApplyResult.Reject("asset already exists");
                if (string.IsNullOrWhiteSpace(op.To))
                    return ApplyResult.Reject("recipient is required");
                return ApplyResult.Ok;

            case OperationType.Transfer:
            case OperationType.Redeem:
                if (!_assets.TryGetValue(op.AssetId, out var asset))
                    return ApplyResult.Reject("asset not found");
                if (asset.Status == AssetStatus.Redeemed)
                    return ApplyResult.Reject("asset already redeemed");
                if (actor != asset.Owner)
                    return ApplyResult.Reject("caller is not the current owner");
                if (op.From != asset.Owner)
                    return ApplyResult.Reject("operation sender is not the current owner");
                if (op.Type == OperationType.Transfer)
                {
                    if (string.IsNullOrWhiteSpace(op.To))
                        return ApplyResult.Reject("recipient is required");
                    if (op.To == asset.Owner)
                        return ApplyResult.Reject("recipient already owns the asset");
                }
                return ApplyResult.Ok;

            default:
                return ApplyResult.Reject($"unknown operation type {op.Type}");
        }
    }

    public ApplyResult Apply(Operation op, string actor)
    {
        var result = Validate(op, actor);
        if (!result.Accepted)
            return result;

        switch (op.Type)
        {
            case OperationType.Issue:
                _assets[op.AssetId] = new Asset
                {
                    Id = op.AssetId,
                    Owner = op.To!,
                    Status = AssetStatus.Active,
                    Spot = op.Spot,
                    Date = op.Date
                };
                break;
            case OperationType.Transfer:
                _assets[op.AssetId].Owner = op.To!;
                break;
            case OperationType.Redeem:
                _assets[op.AssetId].Status = AssetStatus.Redeemed;
                break;
        }

        return result;
    }
}
