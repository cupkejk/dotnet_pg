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

    /// <summary>
    /// Number of operations applied to the asset. The next operation must
    /// carry it as its nonce, so a signed operation is valid for one state only.
    /// </summary>
    public long Version { get; set; }

    public Asset Clone() => (Asset)MemberwiseClone();
}
