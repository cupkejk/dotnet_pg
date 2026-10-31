using Ledger.Core;
using Ledger.Core.Domain;
using Ledger.Core.Log;
using Ledger.Core.State;
using Ledger.Node.Raft;
using Ledger.Node.Storage;

namespace Ledger.Node;

/// <summary>
/// Applies committed log entries to the in-memory state and keeps the SQLite
/// view in sync. Entries reach it only through Raft, in log order.
/// </summary>
public sealed class LedgerService : IRaftStateMachine
{
    private readonly object _gate = new();
    private readonly SqliteStore _store;
    private readonly LedgerState _state;

    public LedgerService(string operatorKey, SqliteStore store)
    {
        _store = store;
        _state = new LedgerState(operatorKey);
    }

    public long LastApplied { get; private set; }

    /// <summary>
    /// Starts from an empty view; Raft re-applies committed entries once the
    /// commit index is known again.
    /// </summary>
    public void Reset()
    {
        lock (_gate)
            _store.ClearMaterialized();
    }

    public ApplyResult Validate(SignedOperation op)
    {
        lock (_gate)
            return _state.Validate(op);
    }

    public ApplyResult Apply(LogEntry entry)
    {
        lock (_gate)
            return ApplyLocked(entry);
    }

    public Asset? GetAsset(string id)
    {
        lock (_gate)
            return _state.Get(id);
    }

    public IReadOnlyList<HistoryEntry> GetHistory(string id)
    {
        lock (_gate)
            return _state.History(id);
    }

    public List<Asset> GetAssets()
    {
        lock (_gate)
            return _state.Assets.ToList();
    }

    private ApplyResult ApplyLocked(LogEntry entry)
    {
        LastApplied = entry.Index;
        if (entry.Kind != LogEntry.OperationKind)
            return ApplyResult.Ok;

        var op = LedgerJson.Deserialize<SignedOperation>(entry.Payload);
        var result = _state.Apply(op, entry.Index);
        if (result.Accepted)
        {
            _store.SaveAsset(_state.Get(op.Op.AssetId)!, entry.Index);
            _store.SaveHistory(_state.History(op.Op.AssetId)[^1]);
        }
        return result;
    }
}
