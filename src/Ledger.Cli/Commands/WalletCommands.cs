using Ledger.Core.Crypto;
using Ledger.Core.Wallet;

namespace Ledger.Cli.Commands;

public static class WalletCommands
{
    public static int Keygen(WalletStore wallet, CliArgs args)
    {
        var name = args.Arg(1, "user name");
        if (wallet.Exists(name))
            throw new CliException($"wallet '{name}' already exists");
        var path = wallet.Create(name, Passwords.Get(name, confirm: true));
        var publicKey = wallet.PublicKey(name);
        Console.WriteLine($"created wallet '{name}'");
        Console.WriteLine($"  private key file: {path} (encrypted with the password)");
        Console.WriteLine($"  fingerprint:      {KeyPair.Fingerprint(publicKey)}");
        Console.WriteLine($"  public key:       {publicKey}");
        return 0;
    }

    public static int Keys(WalletStore wallet)
    {
        var keys = wallet.List();
        if (keys.Count == 0)
        {
            Console.WriteLine($"no wallets in {wallet.Directory}");
            return 0;
        }
        Console.WriteLine($"wallets in {wallet.Directory}:");
        foreach (var (name, publicKey) in keys)
            Console.WriteLine($"  {name,-10} key:{KeyPair.Fingerprint(publicKey)}");
        return 0;
    }

    public static int PublicKey(WalletStore wallet, CliArgs args)
    {
        Console.WriteLine(wallet.PublicKey(args.Arg(1, "user name")));
        return 0;
    }
}
