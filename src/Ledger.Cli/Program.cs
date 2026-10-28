using Ledger.Cli;
using Ledger.Cli.Commands;
using Ledger.Core.Wallet;

const string Usage = """
    parking - parking reservation wallet

    wallet:
      parking keygen <name>          create a key pair for a user (alice, bob, charlie, operator)
      parking keys                   list local wallets
      parking pubkey <name>          print the public key of a user

    common options:
      --wallet <dir>                 wallet directory (default: $PARKING_WALLET or ~/.parking-wallet)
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
    return cli.Positional[0] switch
    {
        "keygen" => WalletCommands.Keygen(wallet, cli),
        "keys" => WalletCommands.Keys(wallet),
        "pubkey" => WalletCommands.PublicKey(wallet, cli),
        var other => throw new CliException($"unknown command '{other}'")
    };
}
catch (Exception e) when (e is CliException or InvalidOperationException)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 2;
}
