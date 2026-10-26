namespace Ledger.Core.Domain;

public sealed record Operation
{
    public required string OpId { get; init; }
    public required OperationType Type { get; init; }
    public required string AssetId { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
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

    public static Operation Transfer(string assetId, string from, string to) => new()
    {
        OpId = NewId(),
        Type = OperationType.Transfer,
        AssetId = assetId,
        From = from,
        To = to,
        Timestamp = Now()
    };

    public static Operation Redeem(string assetId, string owner) => new()
    {
        OpId = NewId(),
        Type = OperationType.Redeem,
        AssetId = assetId,
        From = owner,
        Timestamp = Now()
    };

    private static string NewId() => Guid.NewGuid().ToString();

    private static string Now() => DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
}
