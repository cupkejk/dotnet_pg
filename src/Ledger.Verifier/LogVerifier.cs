using Ledger.Core;
using Ledger.Core.Domain;
using Ledger.Core.Log;
using Ledger.Core.State;

namespace Ledger.Verifier;

public sealed record VerificationReport(
    bool ChainValid,
    string? Problem,
    int Entries,
    int Accepted,
    int Rejected,
    string HeadHash,
    LedgerState State);

/// <summary>
/// Checks the hash chain, every signature and every rule by replaying the
/// log into a fresh state machine.
/// </summary>
public static class LogVerifier
{
    public static VerificationReport Verify(IReadOnlyList<LogEntry> entries, string operatorKey)
    {
        var state = new LedgerState(operatorKey);
        var previous = LogEntry.GenesisHash;
        int accepted = 0, rejected = 0;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Index != i + 1)
                return Fail($"gap in log: expected index {i + 1}, found {entry.Index}");
            if (!entry.HashMatches(previous))
                return Fail($"hash mismatch at index {entry.Index}: log was modified");
            previous = entry.Hash;

            if (entry.Kind != LogEntry.OperationKind)
                continue;

            SignedOperation op;
            try
            {
                op = LedgerJson.Deserialize<SignedOperation>(entry.Payload);
            }
            catch (Exception e)
            {
                return Fail($"unreadable operation at index {entry.Index}: {e.Message}");
            }

            if (state.Apply(op, entry.Index).Accepted)
                accepted++;
            else
                rejected++;
        }

        return new VerificationReport(true, null, entries.Count, accepted, rejected, previous, state);

        VerificationReport Fail(string problem) =>
            new(false, problem, entries.Count, accepted, rejected, previous, state);
    }
}
