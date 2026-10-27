using Ledger.Core.Crypto;
using Ledger.Core.Domain;

namespace Ledger.Tests;

public class SignatureTests
{
    [Fact]
    public void SignedOperationVerifies()
    {
        using var alice = KeyPair.Generate();
        using var bob = KeyPair.Generate();
        var op = Operation.Transfer(Guid.NewGuid().ToString(), alice.PublicKey, bob.PublicKey, 1);

        Assert.True(SignedOperation.Sign(op, alice).HasValidSignature());
    }

    [Fact]
    public void TamperedOperationFailsVerification()
    {
        using var alice = KeyPair.Generate();
        using var bob = KeyPair.Generate();
        using var charlie = KeyPair.Generate();
        var signed = SignedOperation.Sign(Operation.Transfer("a", alice.PublicKey, bob.PublicKey, 1), alice);

        var tampered = signed with { Op = signed.Op with { To = charlie.PublicKey } };

        Assert.False(tampered.HasValidSignature());
    }

    [Fact]
    public void SignatureFromAnotherKeyIsRejected()
    {
        using var alice = KeyPair.Generate();
        using var charlie = KeyPair.Generate();
        var signed = SignedOperation.Sign(Operation.Redeem("a", alice.PublicKey, 1), charlie);

        var forged = signed with { Signer = alice.PublicKey };

        Assert.False(forged.HasValidSignature());
    }

    [Fact]
    public void PrivateKeyRoundTrips()
    {
        using var key = KeyPair.Generate();
        using var restored = KeyPair.FromPrivateKey(key.ExportPrivateKey());

        Assert.Equal(key.PublicKey, restored.PublicKey);
    }
}
