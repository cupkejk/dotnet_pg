using Ledger.Core.Api;
using Ledger.Core.Domain;
using Ledger.Core.State;
using Ledger.Core.Wallet;

namespace Ledger.Cli;

public sealed class Printer(WalletStore wallet)
{
    public string AssetName(string assetId)
    {
        var label = wallet.LabelOf(assetId);
        return label is null ? assetId : $"{label} ({assetId})";
    }

    public void Asset(Asset asset)
    {
        Console.WriteLine($"  asset:   {AssetName(asset.Id)}");
        Console.WriteLine($"  owner:   {wallet.Describe(asset.Owner)}");
        Console.WriteLine($"  status:  {asset.Status.ToString().ToUpperInvariant()}");
        if (asset.Spot is not null || asset.Date is not null)
            Console.WriteLine($"  spot:    {asset.Spot ?? "-"} on {asset.Date ?? "-"}");
        Console.WriteLine($"  version: {asset.Version}");
    }

    public void History(IReadOnlyList<HistoryEntry> history)
    {
        foreach (var e in history)
        {
            Console.WriteLine($"  {e.Seq}. {e.Type.ToString().ToUpperInvariant(),-8} log #{e.LogIndex}  {e.Timestamp}");
            Console.WriteLine($"     op id:  {e.OpId}");
            Console.WriteLine($"     asset:  {e.AssetId}");
            Console.WriteLine($"     from:   {wallet.Describe(e.From)}");
            Console.WriteLine($"     to:     {wallet.Describe(e.To)}");
            Console.WriteLine($"     signer: {wallet.Describe(e.Signer)}");
        }
    }

    public int Result(OperationResponse result, string what)
    {
        var where = result switch
        {
            { ForwardedBy: not null, Node: not null } => $" via node {result.ForwardedBy} -> leader {result.Node}",
            { Node: not null } => $" via node {result.Node}",
            _ => ""
        };
        var index = result.LogIndex is null ? "" : $", log #{result.LogIndex}";
        Console.WriteLine($"{result.Status}  {what}{where}{index}");
        if (result.Reason is not null)
            Console.WriteLine($"  reason:  {result.Reason}");
        if (result.OpId is not null)
            Console.WriteLine($"  op id:   {result.OpId}");
        if (result.Asset is not null)
            Asset(result.Asset);
        return result.Status == OperationResponse.Success ? 0 : 1;
    }
}
