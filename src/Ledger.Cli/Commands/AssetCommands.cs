using Ledger.Core;
using Ledger.Core.Api;
using Ledger.Core.Domain;
using Ledger.Core.State;
using Ledger.Core.Wallet;

namespace Ledger.Cli.Commands;

public sealed class AssetCommands(WalletStore wallet, NodeClient node)
{
    private readonly Printer _print = new(wallet);

    public async Task<int> IssueAsync(CliArgs args)
    {
        var to = wallet.ResolveKey(args.Require("to"));
        var assetId = args.Get("id") ?? Guid.NewGuid().ToString();
        var op = Operation.Issue(assetId, to, args.Get("spot"), args.Get("date"));
        var signed = Authorize(op, args, defaultSigner: "operator");

        var result = await node.SubmitAsync(LedgerJson.Serialize(signed));
        if (args.Get("label") is { } label && result.Status == OperationResponse.Success)
            wallet.SetLabel(label, assetId);
        return _print.Result(result, $"ISSUE {_print.AssetName(assetId)}");
    }

    public async Task<int> TransferAsync(CliArgs args)
    {
        var signed = await BuildTransferAsync(args, 1);
        var result = await node.SubmitAsync(LedgerJson.Serialize(signed));
        return _print.Result(result, $"TRANSFER {_print.AssetName(signed.Op.AssetId)}");
    }

    public async Task<int> RedeemAsync(CliArgs args)
    {
        var signed = await BuildRedeemAsync(args, 1);
        var result = await node.SubmitAsync(LedgerJson.Serialize(signed));
        return _print.Result(result, $"REDEEM {_print.AssetName(signed.Op.AssetId)}");
    }

    /// <summary>
    /// Prepares a signed operation and stores it in a file without sending it.
    /// The file can be submitted later (also more than once, to test replay).
    /// </summary>
    public async Task<int> SignAsync(CliArgs args)
    {
        var type = args.Arg(1, "operation type (transfer|redeem)");
        var signed = type switch
        {
            "transfer" => await BuildTransferAsync(args, 2),
            "redeem" => await BuildRedeemAsync(args, 2),
            _ => throw new CliException($"cannot sign '{type}', expected transfer or redeem")
        };
        var path = args.Require("out");
        await File.WriteAllTextAsync(path, LedgerJson.Serialize(signed, indented: true));
        Console.WriteLine($"signed {type.ToUpperInvariant()} {_print.AssetName(signed.Op.AssetId)} (nonce {signed.Op.Nonce}) -> {path}");
        Console.WriteLine($"  op id:  {signed.Op.OpId}");
        Console.WriteLine($"  signer: {wallet.Describe(signed.Signer)}");
        return 0;
    }

    public async Task<int> SubmitAsync(CliArgs args)
    {
        var path = args.Arg(1, "operation file");
        var json = await File.ReadAllTextAsync(path);
        var op = LedgerJson.Deserialize<SignedOperation>(json);
        var result = await node.SubmitAsync(json);
        return _print.Result(result, $"SUBMIT {op.Op.Type.ToString().ToUpperInvariant()} {_print.AssetName(op.Op.AssetId)} from {path}");
    }

    public async Task<int> ShowAsync(CliArgs args)
    {
        var id = wallet.ResolveAsset(args.Arg(1, "asset id or label"));
        var asset = await node.GetAssetAsync(id);
        if (asset is null)
        {
            Console.WriteLine($"asset {_print.AssetName(id)} not found on {node.BaseUrl}");
            return 1;
        }
        Console.WriteLine($"state on {node.BaseUrl}:");
        _print.Asset(asset);
        return 0;
    }

    public async Task<int> OwnerAsync(CliArgs args)
    {
        var id = wallet.ResolveAsset(args.Arg(1, "asset id or label"));
        var asset = await node.GetAssetAsync(id);
        if (asset is null)
        {
            Console.WriteLine($"asset {_print.AssetName(id)} not found on {node.BaseUrl}");
            return 1;
        }
        Console.WriteLine(wallet.Describe(asset.Owner));
        return 0;
    }

    public async Task<int> HistoryAsync(CliArgs args)
    {
        var id = wallet.ResolveAsset(args.Arg(1, "asset id or label"));
        var asset = await node.GetAssetAsync(id);
        if (asset is null)
        {
            Console.WriteLine($"asset {_print.AssetName(id)} not found on {node.BaseUrl}");
            return 1;
        }
        var history = await node.GetAsync<List<HistoryEntry>>($"/assets/{Uri.EscapeDataString(id)}/history");
        Console.WriteLine($"history of {_print.AssetName(id)} on {node.BaseUrl}:");
        _print.History(history);
        Console.WriteLine("current state:");
        _print.Asset(asset);
        return 0;
    }

    public async Task<int> ListAsync()
    {
        var assets = await node.GetAsync<List<Asset>>("/assets");
        Console.WriteLine($"{assets.Count} asset(s) on {node.BaseUrl}");
        foreach (var asset in assets)
            Console.WriteLine($"  {_print.AssetName(asset.Id),-46} {asset.Status.ToString().ToUpperInvariant(),-9} {wallet.Describe(asset.Owner)}");
        return 0;
    }

    private async Task<SignedOperation> BuildTransferAsync(CliArgs args, int assetArg)
    {
        var assetId = wallet.ResolveAsset(args.Arg(assetArg, "asset id or label"));
        var to = wallet.ResolveKey(args.Require("to"));
        var from = SenderKey(args);
        var op = Operation.Transfer(assetId, from, to, await NonceAsync(args, assetId));
        return Authorize(op, args, defaultSigner: null);
    }

    private async Task<SignedOperation> BuildRedeemAsync(CliArgs args, int assetArg)
    {
        var assetId = wallet.ResolveAsset(args.Arg(assetArg, "asset id or label"));
        var op = Operation.Redeem(assetId, SenderKey(args), await NonceAsync(args, assetId));
        return Authorize(op, args, defaultSigner: null);
    }

    /// <summary>--from names the claimed sender; by default it is the signer (--as).</summary>
    private string SenderKey(CliArgs args) =>
        wallet.ResolveKey(args.Get("from") ?? args.Get("as")
            ?? throw new CliException("missing option --as <user> (or --from <user> with --unsigned)"));

    private async Task<long> NonceAsync(CliArgs args, string assetId)
    {
        if (args.Get("nonce") is { } nonce)
            return long.Parse(nonce);
        var asset = await node.GetAssetAsync(assetId);
        return asset?.Version ?? 0;
    }

    private SignedOperation Authorize(Operation op, CliArgs args, string? defaultSigner)
    {
        if (args.Has("unsigned"))
            return SignedOperation.Unsigned(op);

        var signer = args.Get("as") ?? defaultSigner
            ?? throw new CliException("missing option --as <user>");
        using var key = wallet.Load(signer, Passwords.Get(signer));
        return SignedOperation.Sign(op, key);
    }
}
