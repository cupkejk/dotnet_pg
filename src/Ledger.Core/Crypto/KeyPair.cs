using System.Security.Cryptography;
using System.Text;

namespace Ledger.Core.Crypto;

/// <summary>
/// ECDSA P-256 key pair. The public key (base64 SubjectPublicKeyInfo) is the
/// user's identity in the ledger; the private key never leaves the wallet.
/// </summary>
public sealed class KeyPair : IDisposable
{
    private const DSASignatureFormat SignatureFormat = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;

    private readonly ECDsa _ecdsa;

    private KeyPair(ECDsa ecdsa)
    {
        _ecdsa = ecdsa;
        PublicKey = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
    }

    public string PublicKey { get; }

    public static KeyPair Generate() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    public static KeyPair FromPrivateKey(string pkcs8Base64)
    {
        var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(pkcs8Base64), out _);
        return new KeyPair(ecdsa);
    }

    public string ExportPrivateKey() => Convert.ToBase64String(_ecdsa.ExportPkcs8PrivateKey());

    /// <summary>Private key as encrypted PKCS#8 (AES-256, key derived from the password with PBKDF2).</summary>
    public string ExportEncryptedPrivateKey(string password) =>
        Convert.ToBase64String(_ecdsa.ExportEncryptedPkcs8PrivateKey(password, EncryptionParameters));

    public static KeyPair FromEncryptedPrivateKey(string encryptedPkcs8Base64, string password)
    {
        var ecdsa = ECDsa.Create();
        ecdsa.ImportEncryptedPkcs8PrivateKey(password, Convert.FromBase64String(encryptedPkcs8Base64), out _);
        return new KeyPair(ecdsa);
    }

    private static readonly PbeParameters EncryptionParameters =
        new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, iterationCount: 200_000);

    public string Sign(byte[] data) =>
        Convert.ToBase64String(_ecdsa.SignData(data, HashAlgorithmName.SHA256, SignatureFormat));

    public static bool Verify(string publicKey, byte[] data, string signature)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return ecdsa.VerifyData(data, Convert.FromBase64String(signature), HashAlgorithmName.SHA256, SignatureFormat);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return false;
        }
    }

    public static bool IsValidPublicKey(string? publicKey)
    {
        if (string.IsNullOrWhiteSpace(publicKey))
            return false;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return true;
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Short, human friendly form of a public key.</summary>
    public static string Fingerprint(string publicKey) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(publicKey)))[..12];

    public void Dispose() => _ecdsa.Dispose();
}
