using System.Text.Json.Serialization;
using Ledger.Core.Crypto;

namespace Ledger.Core.Domain;

/// <summary>
/// Operation together with the authorization of the signer.
/// </summary>
public sealed record SignedOperation
{
    public required Operation Op { get; init; }
    public string? Signer { get; init; }
    public string? Signature { get; init; }

    public static SignedOperation Sign(Operation op, KeyPair key) => new()
    {
        Op = op,
        Signer = key.PublicKey,
        Signature = key.Sign(op.CanonicalBytes())
    };

    public static SignedOperation Unsigned(Operation op) => new() { Op = op };

    [JsonIgnore]
    public bool IsSigned => !string.IsNullOrEmpty(Signer) && !string.IsNullOrEmpty(Signature);

    public bool HasValidSignature() =>
        IsSigned && KeyPair.Verify(Signer!, Op.CanonicalBytes(), Signature!);
}
