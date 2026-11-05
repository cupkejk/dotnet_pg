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
    IReadOnlyList<string> Hashes,
    LedgerState State);

public enum Agreement
{
    InSync,
    Behind,
    Diverged,
    Invalid
}

/// <summary>
/// How one source relates to the canonical (longest valid) log.
/// Detail is the number of missing entries (Behind) or the first differing index (Diverged).
/// </summary>
public sealed record SourceComparison(int Source, Agreement Agreement, long Detail);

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
        var hashes = new List<string>();
        int accepted = 0, rejected = 0;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Index != i + 1)
                return Fail($"gap in log: expected index {i + 1}, found {entry.Index}");
            if (!entry.HashMatches(previous))
                return Fail($"hash mismatch at index {entry.Index}: log was modified");
            previous = entry.Hash;
            hashes.Add(entry.Hash);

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

        return new VerificationReport(true, null, entries.Count, accepted, rejected, previous, hashes, state);

        VerificationReport Fail(string problem) =>
            new(false, problem, entries.Count, accepted, rejected, previous, hashes, state);
    }

    /// <summary>
    /// Compares logs read from several independent sources. A source holding a
    /// shorter prefix of the canonical log is only behind (or had entries removed);
    /// a source whose hashes differ at some index has a different history.
    /// Returns -1 as canonical when no source has a valid chain.
    /// </summary>
    public static (int Canonical, List<SourceComparison> Sources) Compare(IReadOnlyList<VerificationReport> reports)
    {
        var canonical = -1;
        for (var i = 0; i < reports.Count; i++)
        {
            if (reports[i].ChainValid && (canonical < 0 || reports[i].Entries > reports[canonical].Entries))
                canonical = i;
        }

        var result = new List<SourceComparison>();
        for (var i = 0; i < reports.Count; i++)
        {
            var report = reports[i];
            if (!report.ChainValid || canonical < 0)
            {
                result.Add(new SourceComparison(i, Agreement.Invalid, 0));
                continue;
            }

            var reference = reports[canonical].Hashes;
            var common = report.Hashes.Count;
            var diverged = Enumerable.Range(0, common).FirstOrDefault(k => report.Hashes[k] != reference[k], -1);
            if (diverged >= 0)
                result.Add(new SourceComparison(i, Agreement.Diverged, diverged + 1));
            else if (common < reference.Count)
                result.Add(new SourceComparison(i, Agreement.Behind, reference.Count - common));
            else
                result.Add(new SourceComparison(i, Agreement.InSync, 0));
        }
        return (canonical, result);
    }
}
