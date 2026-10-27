using System.Globalization;
using System.Text;

namespace Ledger.Core.Domain;

public sealed record Operation
{
    public required string OpId { get; init; }
    public required OperationType Type { get; init; }
    public required string AssetId { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public long Nonce { get; init; }
    public string? Spot { get; init; }
    public string? Date { get; init; }
    public required string Timestamp { get; init; }

    public static Operation Issue(string assetId, string to, string? spot, string? date) => new()
    {
        OpId = NewId(),
        Type = OperationType.Issue,
        AssetId = assetId,
        To = to,
        Spot = spot,
        Date = date,
        Timestamp = Now()
    };

    public static Operation Transfer(string assetId, string from, string to, long nonce) => new()
    {
        OpId = NewId(),
        Type = OperationType.Transfer,
        AssetId = assetId,
        From = from,
        To = to,
        Nonce = nonce,
        Timestamp = Now()
    };

    public static Operation Redeem(string assetId, string owner, long nonce) => new()
    {
        OpId = NewId(),
        Type = OperationType.Redeem,
        AssetId = assetId,
        From = owner,
        Nonce = nonce,
        Timestamp = Now()
    };

    /// <summary>
    /// Exact bytes covered by the signature. Field order is fixed so every
    /// party computes the same message.
    /// </summary>
    public byte[] CanonicalBytes()
    {
        var fields = new[]
        {
            "parking-ledger/v1",
            OpId,
            Type.ToString().ToUpperInvariant(),
            AssetId,
            From ?? "",
            To ?? "",
            Nonce.ToString(CultureInfo.InvariantCulture),
            Spot ?? "",
            Date ?? "",
            Timestamp
        };
        return Encoding.UTF8.GetBytes(string.Join('\n', fields));
    }

    private static string NewId() => Guid.NewGuid().ToString();

    private static string Now() => DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
