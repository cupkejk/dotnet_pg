using Ledger.Core.Crypto;

namespace Ledger.Tests;

public sealed class TestUsers : IDisposable
{
    public KeyPair Operator { get; } = KeyPair.Generate();
    public KeyPair Alice { get; } = KeyPair.Generate();
    public KeyPair Bob { get; } = KeyPair.Generate();
    public KeyPair Charlie { get; } = KeyPair.Generate();

    public void Dispose()
    {
        Operator.Dispose();
        Alice.Dispose();
        Bob.Dispose();
        Charlie.Dispose();
    }
}
