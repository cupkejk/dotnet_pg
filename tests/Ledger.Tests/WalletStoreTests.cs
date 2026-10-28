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
        wallet.Create("Alice");

        using var key = wallet.Load("alice");

        Assert.Equal(wallet.PublicKey("alice"), key.PublicKey);
        Assert.Equal("alice", wallet.NameOf(key.PublicKey));
        Assert.Equal(key.PublicKey, wallet.ResolveKey("alice"));
    }

    [Fact]
    public void CannotOverwriteExistingWallet()
    {
        var wallet = new WalletStore(_dir);
        wallet.Create("bob");

        Assert.Throws<InvalidOperationException>(() => wallet.Create("bob"));
    }
}
