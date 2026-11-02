using Ledger.Core.Domain;
using Ledger.Core.Log;
using Ledger.Core.State;
using Ledger.Node.Raft;
using Microsoft.Data.Sqlite;

namespace Ledger.Node.Storage;

/// <summary>
/// Durable state of a single node. Every node has its own database file.
/// </summary>
public sealed class SqliteStore : IRaftStorage, IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _gate = new();

    public SqliteStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _db = new SqliteConnection($"Data Source={path}");
        _db.Open();
        Execute("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS meta (
                key   TEXT PRIMARY KEY,
                value TEXT
            );
            CREATE TABLE IF NOT EXISTS log (
                idx     INTEGER PRIMARY KEY,
                term    INTEGER NOT NULL,
                kind    TEXT NOT NULL,
                payload TEXT NOT NULL,
                hash    TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS assets (
                id         TEXT PRIMARY KEY,
                owner      TEXT NOT NULL,
                status     TEXT NOT NULL,
                spot       TEXT,
                date       TEXT,
                version    INTEGER NOT NULL,
                log_index  INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS history (
                log_index INTEGER PRIMARY KEY,
                asset_id  TEXT NOT NULL,
                seq       INTEGER NOT NULL,
                op_id     TEXT NOT NULL UNIQUE,
                type      TEXT NOT NULL,
                from_key  TEXT,
                to_key    TEXT,
                signer    TEXT NOT NULL,
                signature TEXT NOT NULL,
                timestamp TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS history_asset ON history (asset_id, seq);
            """);
    }

    public (long Term, string? VotedFor) LoadVote()
    {
        var term = GetMeta("currentTerm");
        return (term is null ? 0 : long.Parse(term), GetMeta("votedFor"));
    }

    public void SaveVote(long term, string? votedFor)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            SetMeta("currentTerm", term.ToString(), tx);
            SetMeta("votedFor", votedFor, tx);
            tx.Commit();
        }
    }

    public long LoadCommitIndex() => GetMeta("commitIndex") is { } value ? long.Parse(value) : 0;

    public void SaveCommitIndex(long index)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            SetMeta("commitIndex", index.ToString(), tx);
            tx.Commit();
        }
    }

    public long FirstIndexOfTerm(long term, long upTo)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT COALESCE(MAX(idx), 0) + 1 FROM log WHERE term <> $term AND idx <= $upTo
                """;
            cmd.Parameters.AddWithValue("$term", term);
            cmd.Parameters.AddWithValue("$upTo", upTo);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public long TermAt(long index)
    {
        if (index <= 0)
            return 0;
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT term FROM log WHERE idx = $idx";
            cmd.Parameters.AddWithValue("$idx", index);
            return cmd.ExecuteScalar() as long?
                ?? throw new InvalidOperationException($"no log entry {index}");
        }
    }

    public void TruncateFrom(long index)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "DELETE FROM log WHERE idx >= $idx";
            cmd.Parameters.AddWithValue("$idx", index);
            cmd.ExecuteNonQuery();
        }
    }

    public long LastIndex()
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(MAX(idx), 0) FROM log";
            return (long)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>Hash of the entry at the given index, or the genesis hash for index 0.</summary>
    public string HashAt(long index)
    {
        if (index <= 0)
            return LogEntry.GenesisHash;
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT hash FROM log WHERE idx = $idx";
            cmd.Parameters.AddWithValue("$idx", index);
            return cmd.ExecuteScalar() as string
                ?? throw new InvalidOperationException($"no log entry {index}");
        }
    }

    public void Append(LogEntry entry) => Append([entry]);

    public void Append(IReadOnlyList<LogEntry> entries)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            foreach (var entry in entries)
            {
                using var cmd = _db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO log (idx, term, kind, payload, hash) VALUES ($idx, $term, $kind, $payload, $hash)";
                cmd.Parameters.AddWithValue("$idx", entry.Index);
                cmd.Parameters.AddWithValue("$term", entry.Term);
                cmd.Parameters.AddWithValue("$kind", entry.Kind);
                cmd.Parameters.AddWithValue("$payload", entry.Payload);
                cmd.Parameters.AddWithValue("$hash", entry.Hash);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public List<LogEntry> ReadLog(long fromIndex, long toIndex)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT idx, term, kind, payload, hash FROM log WHERE idx >= $from AND idx <= $to ORDER BY idx";
            cmd.Parameters.AddWithValue("$from", fromIndex);
            cmd.Parameters.AddWithValue("$to", toIndex);
            using var reader = cmd.ExecuteReader();
            var entries = new List<LogEntry>();
            while (reader.Read())
            {
                entries.Add(new LogEntry
                {
                    Index = reader.GetInt64(0),
                    Term = reader.GetInt64(1),
                    Kind = reader.GetString(2),
                    Payload = reader.GetString(3),
                    Hash = reader.GetString(4)
                });
            }
            return entries;
        }
    }

    public void SaveAsset(Asset asset, long logIndex)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO assets (id, owner, status, spot, date, version, log_index)
                VALUES ($id, $owner, $status, $spot, $date, $version, $idx)
                ON CONFLICT(id) DO UPDATE SET owner = $owner, status = $status, version = $version, log_index = $idx
                """;
            cmd.Parameters.AddWithValue("$id", asset.Id);
            cmd.Parameters.AddWithValue("$owner", asset.Owner);
            cmd.Parameters.AddWithValue("$status", asset.Status.ToString().ToUpperInvariant());
            cmd.Parameters.AddWithValue("$spot", (object?)asset.Spot ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$date", (object?)asset.Date ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$version", asset.Version);
            cmd.Parameters.AddWithValue("$idx", logIndex);
            cmd.ExecuteNonQuery();
        }
    }

    public void SaveHistory(HistoryEntry entry)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO history (log_index, asset_id, seq, op_id, type, from_key, to_key, signer, signature, timestamp)
                VALUES ($idx, $asset, $seq, $op, $type, $from, $to, $signer, $sig, $ts)
                """;
            cmd.Parameters.AddWithValue("$idx", entry.LogIndex);
            cmd.Parameters.AddWithValue("$asset", entry.AssetId);
            cmd.Parameters.AddWithValue("$seq", entry.Seq);
            cmd.Parameters.AddWithValue("$op", entry.OpId);
            cmd.Parameters.AddWithValue("$type", entry.Type.ToString().ToUpperInvariant());
            cmd.Parameters.AddWithValue("$from", (object?)entry.From ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$to", (object?)entry.To ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$signer", entry.Signer);
            cmd.Parameters.AddWithValue("$sig", entry.Signature);
            cmd.Parameters.AddWithValue("$ts", entry.Timestamp);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Drops the materialized views; they are rebuilt from the log.</summary>
    public void ClearMaterialized() => Execute("DELETE FROM assets; DELETE FROM history;");

    private string? GetMeta(string key)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT value FROM meta WHERE key = $key";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    private void SetMeta(string key, string? value, SqliteTransaction tx)
    {
        using var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = $value";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", (object?)value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private void Execute(string sql)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        lock (_gate)
            _db.Dispose();
    }
}
