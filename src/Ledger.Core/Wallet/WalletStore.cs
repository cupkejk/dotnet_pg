using System.Security.Cryptography;
using Ledger.Core.Crypto;

namespace Ledger.Core.Wallet;

/// <summary>
/// User side key storage. Private keys live only in files in the user's
/// wallet directory (default ~/.parking-wallet), encrypted with the user's
/// password; nodes only ever see public keys.
/// </summary>
public sealed class WalletStore
{
    private const string KeySuffix = ".key.json";
    private const string LabelsFile = "labels.json";

    public WalletStore(string? directory = null)
    {
        Directory = directory
            ?? Environment.GetEnvironmentVariable("PARKING_WALLET")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".parking-wallet");
    }

    public string Directory { get; }

    public string KeyPath(string name) => Path.Combine(Directory, Normalize(name) + KeySuffix);

    public bool Exists(string name) => File.Exists(KeyPath(name));

    public const int MinPasswordLength = 4;

    public string Create(string name, string password)
    {
        if (Exists(name))
            throw new InvalidOperationException($"wallet '{name}' already exists");
        if (password.Length < MinPasswordLength)
            throw new InvalidOperationException($"password must have at least {MinPasswordLength} characters");

        System.IO.Directory.CreateDirectory(Directory);
        using var key = KeyPair.Generate();
        var file = new WalletFile(Normalize(name), key.PublicKey, key.ExportEncryptedPrivateKey(password));
        var path = KeyPath(name);
        File.WriteAllText(path, LedgerJson.Serialize(file, indented: true));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return path;
    }

    public KeyPair Load(string name, string password)
    {
        var file = Read(name);
        try
        {
            return KeyPair.FromEncryptedPrivateKey(file.EncryptedPrivateKey, password);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException($"wrong password for wallet '{file.Name}'");
        }
    }

    public string PublicKey(string name) => Read(name).PublicKey;

    public IReadOnlyList<(string Name, string PublicKey)> List()
    {
        if (!System.IO.Directory.Exists(Directory))
            return [];
        return System.IO.Directory.GetFiles(Directory, "*" + KeySuffix)
            .Order()
            .Select(p => LedgerJson.Deserialize<WalletFile>(File.ReadAllText(p)))
            .Select(w => (w.Name, w.PublicKey))
            .ToList();
    }

    /// <summary>Returns the local name of a public key, if the key belongs to a known wallet.</summary>
    public string? NameOf(string? publicKey) =>
        publicKey is null ? null : List().FirstOrDefault(w => w.PublicKey == publicKey).Name;

    /// <summary>Accepts a wallet name or a raw public key.</summary>
    public string ResolveKey(string nameOrKey) =>
        Exists(nameOrKey) ? PublicKey(nameOrKey)
        : KeyPair.IsValidPublicKey(nameOrKey) ? nameOrKey
        : throw new InvalidOperationException($"unknown user '{nameOrKey}' (run: parking keygen {nameOrKey})");

    public string Describe(string? publicKey)
    {
        if (publicKey is null)
            return "-";
        var name = NameOf(publicKey);
        var fingerprint = KeyPair.Fingerprint(publicKey);
        return name is null ? $"key:{fingerprint}" : $"{name} (key:{fingerprint})";
    }

    /// <summary>Remembers a short local label (e.g. A1) for an asset id.</summary>
    public void SetLabel(string label, string assetId)
    {
        var labels = Labels();
        labels[label.ToUpperInvariant()] = assetId;
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(Path.Combine(Directory, LabelsFile), LedgerJson.Serialize(labels, indented: true));
    }

    public Dictionary<string, string> Labels()
    {
        var path = Path.Combine(Directory, LabelsFile);
        return File.Exists(path)
            ? LedgerJson.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))
            : new Dictionary<string, string>();
    }

    /// <summary>Accepts a label (A1) or a raw asset id.</summary>
    public string ResolveAsset(string labelOrId) =>
        Labels().TryGetValue(labelOrId.ToUpperInvariant(), out var id) ? id : labelOrId;

    public string? LabelOf(string assetId) =>
        Labels().FirstOrDefault(l => l.Value == assetId).Key;

    private WalletFile Read(string name)
    {
        var path = KeyPath(name);
        if (!File.Exists(path))
            throw new InvalidOperationException($"no wallet '{name}' in {Directory} (run: parking keygen {name})");
        return LedgerJson.Deserialize<WalletFile>(File.ReadAllText(path));
    }

    private static string Normalize(string name) => name.Trim().ToLowerInvariant();

    private sealed record WalletFile(string Name, string PublicKey, string EncryptedPrivateKey);
}
