namespace Ledger.Core.Domain;

/// <summary>
/// Parking reservation: the right to use one spot on one day.
/// </summary>
public sealed class Asset
{
    public required string Id { get; init; }
    public required string Owner { get; set; }
    public AssetStatus Status { get; set; } = AssetStatus.Active;
    public string? Spot { get; init; }
    public string? Date { get; init; }

    public Asset Clone() => (Asset)MemberwiseClone();
}
