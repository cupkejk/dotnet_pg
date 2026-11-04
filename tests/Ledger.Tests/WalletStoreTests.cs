using Ledger.Core.Wallet;

namespace Ledger.Tests;

public class WalletStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wallet-test-" + Guid.NewGuid());

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void CreatedKeyCanBeLoadedAndResolved()
    {
        var wallet = new WalletStore(_dir);
        wallet.Create("Alice", "secret-a");

        using var key = wallet.Load("alice", "secret-a");

        Assert.Equal(wallet.PublicKey("alice"), key.PublicKey);
        Assert.Equal("alice", wallet.NameOf(key.PublicKey));
        Assert.Equal(key.PublicKey, wallet.ResolveKey("alice"));
    }

    [Fact]
    public void WrongPasswordIsRejected()
    {
        var wallet = new WalletStore(_dir);
        wallet.Create("alice", "secret-a");

        Assert.Throws<InvalidOperationException>(() => wallet.Load("alice", "secret-b"));
    }

    [Fact]
    public void KeyFileDoesNotContainPlainPrivateKey()
    {
        var wallet = new WalletStore(_dir);
        var path = wallet.Create("alice", "secret-a");
        using var key = wallet.Load("alice", "secret-a");

        Assert.DoesNotContain(key.ExportPrivateKey(), File.ReadAllText(path));
    }

    [Fact]
    public void CannotOverwriteExistingWallet()
    {
        var wallet = new WalletStore(_dir);
        wallet.Create("bob", "secret-b");

        Assert.Throws<InvalidOperationException>(() => wallet.Create("bob", "other"));
    }
}
