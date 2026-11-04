using Ledger.Cli;
using Ledger.Cli.Commands;
using Ledger.Core.Wallet;

const string Usage = """
    parking - parking reservation wallet

    wallet:
      parking keygen <name>          create a key pair for a user (alice, bob, charlie, operator);
                                     the private key is stored encrypted with the user's password
      parking keys                   list local wallets
      parking pubkey <name>          print the public key of a user

    reservations (asset = id or local label such as A1):
      parking issue --to <user> [--spot P-17] [--date 2026-11-05] [--label A1]
                                     operator issues a reservation (signed with --as, default operator)
      parking transfer <asset> --as <user> --to <user>
      parking redeem <asset> --as <user>
      parking show <asset>           current state of the reservation
      parking owner <asset>          current owner only
      parking history <asset>        all ISSUE / TRANSFER / REDEEM operations of the reservation
      parking assets                 list all reservations

    cluster:
      parking cluster [--nodes url1,url2,url3]
                                     role, term, leader and log head of every node

    signed operations kept in files (replay and conflict tests):
      parking sign transfer <asset> --as <user> --to <user> --out op.json
      parking sign redeem <asset> --as <user> --out op.json
      parking submit <op.json>       send the exact content of the file again

    authorization options for transfer/redeem/sign:
      --as <user>                    whose private key signs the operation
      --from <user>                  claimed sender (default: same as --as)
      --unsigned                     send without any signature
      --nonce <n>                    override the nonce (default: current asset version)

    common options:
      --wallet <dir>                 wallet directory (default: $PARKING_WALLET or ~/.parking-wallet)
      --node <url>                   node to talk to (default: $PARKING_NODE or http://127.0.0.1:5001)

    passwords are typed when needed, or read from PARKING_PASSWORD_<USER>
    (e.g. PARKING_PASSWORD_ALICE) in scripts
    """;

try
{
    var cli = new CliArgs(args);
    if (cli.Positional.Count == 0 || cli.Has("help"))
    {
        Console.WriteLine(Usage);
        return 0;
    }

    var wallet = new WalletStore(cli.Get("wallet"));
    var assets = new AssetCommands(wallet, new NodeClient(cli.Get("node")));
    return cli.Positional[0] switch
    {
        "issue" => await assets.IssueAsync(cli),
        "transfer" => await assets.TransferAsync(cli),
        "redeem" => await assets.RedeemAsync(cli),
        "sign" => await assets.SignAsync(cli),
        "submit" => await assets.SubmitAsync(cli),
        "show" => await assets.ShowAsync(cli),
        "owner" => await assets.OwnerAsync(cli),
        "history" => await assets.HistoryAsync(cli),
        "assets" => await assets.ListAsync(),
        "cluster" => await ClusterCommand.RunAsync(cli),
        "keygen" => WalletCommands.Keygen(wallet, cli),
        "keys" => WalletCommands.Keys(wallet),
        "pubkey" => WalletCommands.PublicKey(wallet, cli),
        var other => throw new CliException($"unknown command '{other}'")
    };
}
catch (Exception e) when (e is CliException or InvalidOperationException or IOException or FormatException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 2;
}
