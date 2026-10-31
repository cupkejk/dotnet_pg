namespace Ledger.Node;

public sealed record NodeOptions
{
    public required string Id { get; init; }
    public required int Port { get; init; }
    public required string DataDir { get; init; }
    public required string OperatorKey { get; init; }

    /// <summary>Other cluster members: node id -> base URL.</summary>
    public IReadOnlyDictionary<string, string> Peers { get; init; } = new Dictionary<string, string>();

    public string DatabasePath => Path.Combine(DataDir, "ledger.db");

    public string Url => $"http://127.0.0.1:{Port}";

    public static NodeOptions Parse(string[] args)
    {
        var values = new Dictionary<string, string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--") || i + 1 >= args.Length)
                throw new ArgumentException($"unexpected argument '{args[i]}'");
            values[args[i][2..]] = args[++i];
        }

        string Required(string name) =>
            values.TryGetValue(name, out var v) ? v : throw new ArgumentException($"missing --{name}");

        var id = Required("id");
        var operatorKey = Required("operator-key");
        if (operatorKey.StartsWith('@'))
            operatorKey = File.ReadAllText(operatorKey[1..]).Trim();

        return new NodeOptions
        {
            Id = id,
            Port = int.Parse(Required("port")),
            DataDir = values.GetValueOrDefault("data", Path.Combine("data", id)),
            OperatorKey = operatorKey,
            Peers = ParsePeers(values.GetValueOrDefault("peers", ""))
        };
    }

    private static Dictionary<string, string> ParsePeers(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(
                p => p.Length == 2 ? p[0] : throw new ArgumentException($"peer '{p[0]}' must look like B=http://host:port"),
                p => p[1].TrimEnd('/'));
}
