namespace Ledger.Core.State;

public sealed record ApplyResult(bool Accepted, string? Reason)
{
    public static readonly ApplyResult Ok = new(true, null);

    public static ApplyResult Reject(string reason) => new(false, reason);
}
