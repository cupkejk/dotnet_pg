using Ledger.Core;
using Ledger.Core.Crypto;
using Ledger.Core.Log;
using Ledger.Core.Wallet;
using Ledger.Verifier;

const string Usage = """
    Ledger.Verifier - independent check of the signed parking ledger

    usage:
      Ledger.Verifier --db data/C/ledger.db [--asset A3]
      Ledger.Verifier --node http://127.0.0.1:5003 [--asset A3]
      Ledger.Verifier --file log.json [--asset A3]

    sources can be repeated or comma separated (--db data/A/ledger.db,data/B/ledger.db,data/C/ledger.db);
    all sources are compared: a source whose log is shorter than the longest valid one
    is reported as BEHIND (lagging or truncated), a different history as DIVERGED.

    options:
      --operator-key <key|@file>   trusted public key of the parking operator
                                   (default: public key of 'operator' in the wallet)
      --asset <id|label>           print state and history of one reservation
      --wallet <dir>               wallet used for names and labels only (public data)
      --save <file>                write the log of the first source to a JSON file
                                   (it can be checked later with --file)
    """;

var options = new Dictionary<string, List<string>>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] is "--help" or "-h")
    {
        Console.WriteLine(Usage);
        return 0;
    }
    if (!args[i].StartsWith("--") || i + 1 >= args.Length)
    {
        Console.Error.WriteLine($"unexpected argument '{args[i]}'\n\n{Usage}");
        return 2;
    }
    var name = args[i][2..];
    if (!options.TryGetValue(name, out var list))
        options[name] = list = new List<string>();
    list.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries));
}

var sources = new[] { "db", "node", "file" }
    .SelectMany(kind => options.GetValueOrDefault(kind, []).Select(v => LogSource.Parse(kind, v)))
    .ToList();
if (sources.Count == 0)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

var wallet = new WalletStore(options.GetValueOrDefault("wallet")?.FirstOrDefault());
string operatorKey;
try
{
    var keyOption = options.GetValueOrDefault("operator-key")?.FirstOrDefault();
    operatorKey = keyOption switch
    {
        null => wallet.PublicKey("operator"),
        _ when keyOption.StartsWith('@') => File.ReadAllText(keyOption[1..]).Trim(),
        _ => keyOption
    };
}
catch (Exception e)
{
    Console.Error.WriteLine($"cannot load operator key: {e.Message}");
    return 2;
}

var assetArg = options.GetValueOrDefault("asset")?.FirstOrDefault();
var assetId = assetArg is null ? null : wallet.ResolveAsset(assetArg);

Console.WriteLine($"trusted operator key: {KeyPair.Fingerprint(operatorKey)}");
var results = new List<(LogSource Source, VerificationReport Report)>();
List<LogEntry>? savedLog = null;
var ok = true;
foreach (var source in sources)
{
    Console.WriteLine();
    Console.WriteLine($"source {source.Name}");
    VerificationReport report;
    try
    {
        var entries = await source.ReadAsync();
        savedLog ??= entries;
        report = LogVerifier.Verify(entries, operatorKey);
    }
    catch (Exception e)
    {
        Console.WriteLine($"  UNAVAILABLE: {e.Message}");
        ok = false;
        continue;
    }

    results.Add((source, report));
    Console.WriteLine($"  hash chain:  {(report.ChainValid ? "VALID" : "BROKEN - " + report.Problem)}");
    Console.WriteLine($"  entries:     {report.Entries} ({report.Accepted} accepted, {report.Rejected} rejected by rules)");
    Console.WriteLine($"  head hash:   {report.HeadHash}");
    ok &= report.ChainValid;

    if (assetId is null)
    {
        foreach (var asset in report.State.Assets.OrderBy(a => a.Id))
            Console.WriteLine($"  {Label(asset.Id),-46} {asset.Status.ToString().ToUpperInvariant(),-9} {wallet.Describe(asset.Owner)}");
        continue;
    }

    var state = report.State.Get(assetId);
    if (state is null)
    {
        Console.WriteLine($"  asset {Label(assetId)} not found");
        continue;
    }
    Console.WriteLine($"  asset:       {Label(assetId)}");
    Console.WriteLine($"  owner:       {wallet.Describe(state.Owner)}");
    Console.WriteLine($"  status:      {state.Status.ToString().ToUpperInvariant()}");
    Console.WriteLine("  history:");
    foreach (var h in report.State.History(assetId))
        Console.WriteLine($"    {h.Seq}. {h.Type.ToString().ToUpperInvariant(),-8} {wallet.Describe(h.From)} -> {wallet.Describe(h.To)}  op {h.OpId}");
}

if (results.Count > 1)
{
    Console.WriteLine();
    Console.WriteLine("comparison of sources:");
    var (canonical, comparisons) = LogVerifier.Compare(results.Select(r => r.Report).ToList());
    foreach (var c in comparisons)
    {
        var text = c.Agreement switch
        {
            Agreement.InSync => "same log as the longest valid source",
            Agreement.Behind => $"BEHIND: {c.Detail} entries missing at the end (lagging or truncated)",
            Agreement.Diverged => $"DIVERGED: different history from index {c.Detail}",
            _ => "INVALID: hash chain broken"
        };
        Console.WriteLine($"  {results[c.Source].Source.Name}: {text}");
    }

    var agree = comparisons.All(c => c.Agreement == Agreement.InSync);
    Console.WriteLine(agree ? "all sources agree" : "SOURCES DISAGREE");
    if (!agree && canonical >= 0 && assetId is not null && results[canonical].Report.State.Get(assetId) is { } best)
        Console.WriteLine($"longest valid log ({results[canonical].Source.Name}): {Label(assetId)} owner {wallet.Describe(best.Owner)}, {best.Status.ToString().ToUpperInvariant()}");
    ok &= agree;
}

if (options.GetValueOrDefault("save")?.FirstOrDefault() is { } savePath && savedLog is not null)
{
    await File.WriteAllTextAsync(savePath, LedgerJson.Serialize(savedLog, indented: true));
    Console.WriteLine($"verified log of {sources[0].Name} saved to {savePath}");
}

return ok ? 0 : 1;

string Label(string id) => wallet.LabelOf(id) is { } label ? $"{label} ({id})" : id;
