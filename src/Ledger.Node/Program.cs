using Ledger.Node;
using Ledger.Node.Http;
using Ledger.Node.Storage;

NodeOptions options;
try
{
    options = NodeOptions.Parse(args);
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine("usage: Ledger.Node --id A --port 5001 --operator-key <key|@file> [--data dir]");
    return 1;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

using var store = new SqliteStore(options.DatabasePath);
var ledger = new LedgerService(options.OperatorKey, store);
ledger.Rebuild();

using var server = new HttpServer(options.Port);
new NodeApi(options, ledger, store).MapRoutes(server);

Console.WriteLine($"node {options.Id} listening on http://127.0.0.1:{options.Port} (data: {options.DataDir})");
await server.RunAsync(cts.Token);
return 0;
