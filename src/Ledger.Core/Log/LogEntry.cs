using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ledger.Core.Log;

/// <summary>
/// One entry of the replicated operation log. Entries form a hash chain:
/// every hash covers the entry content and the hash of the previous entry,
/// so changing any past entry breaks all following hashes.
/// </summary>
public sealed record LogEntry
{
    public const string OperationKind = "op";
    public static readonly string GenesisHash = new('0', 64);

    public required long Index { get; init; }
    public required long Term { get; init; }
    public required string Kind { get; init; }
    public required string Payload { get; init; }
    public required string Hash { get; init; }

    public static LogEntry Create(long index, long term, string kind, string payload, string previousHash) => new()
    {
        Index = index,
        Term = term,
        Kind = kind,
        Payload = payload,
        Hash = ComputeHash(previousHash, index, term, kind, payload)
    };

    public static string ComputeHash(string previousHash, long index, long term, string kind, string payload)
    {
        var text = string.Join('\n',
            previousHash,
            index.ToString(CultureInfo.InvariantCulture),
            term.ToString(CultureInfo.InvariantCulture),
            kind,
            payload);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public bool HashMatches(string previousHash) =>
        Hash == ComputeHash(previousHash, Index, Term, Kind, Payload);
}
