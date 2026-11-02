using Ledger.Core;
using Ledger.Core.Log;
using Microsoft.Data.Sqlite;

namespace Ledger.Verifier;

/// <summary>
/// Where the signed log is read from. None of the sources uses the node's
/// materialized asset tables: the state is recomputed from signed operations.
/// </summary>
public abstract record LogSource(string Name)
{
    public abstract Task<List<LogEntry>> ReadAsync();

    public static LogSource Parse(string kind, string value) => kind switch
    {
        "db" => new DatabaseSource(value),
        "node" => new NodeSource(value),
        "file" => new FileSource(value),
        _ => throw new ArgumentException($"unknown source {kind}")
    };
}

/// <summary>Reads the log table straight from a node's SQLite file (node may be stopped).</summary>
public sealed record DatabaseSource(string Path) : LogSource($"db:{Path}")
{
    public override Task<List<LogEntry>> ReadAsync()
    {
        if (!File.Exists(Path))
            throw new FileNotFoundException($"database not found: {Path}");

        using var db = new SqliteConnection($"Data Source={Path};Mode=ReadOnly");
        db.Open();
        using var cmd = db.CreateCommand();
        // Only committed entries are final; an uncommitted tail may still be replaced.
        cmd.CommandText = """
            SELECT idx, term, kind, payload, hash FROM log
            WHERE idx <= COALESCE((SELECT CAST(value AS INTEGER) FROM meta WHERE key = 'commitIndex'), 0)
            ORDER BY idx
            """;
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
        return Task.FromResult(entries);
    }
}

/// <summary>Downloads the raw signed log of a node (GET /log) and checks it locally.</summary>
public sealed record NodeSource(string Url) : LogSource($"node:{Url}")
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public override async Task<List<LogEntry>> ReadAsync() =>
        LedgerJson.Deserialize<List<LogEntry>>(await Http.GetStringAsync(Url.TrimEnd('/') + "/log"));
}

/// <summary>Log exported earlier to a JSON file.</summary>
public sealed record FileSource(string Path) : LogSource($"file:{Path}")
{
    public override async Task<List<LogEntry>> ReadAsync() =>
        LedgerJson.Deserialize<List<LogEntry>>(await File.ReadAllTextAsync(Path));
}
