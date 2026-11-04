using System.Runtime.InteropServices;
using Ledger.Node;
using Ledger.Node.Http;
using Ledger.Node.Raft;
using Ledger.Node.Storage;

NodeOptions options;
try
{
    options = NodeOptions.Parse(args);
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine("usage: Ledger.Node --id A --port 5001 --operator-key <key|@file> [--data dir] [--peers B=http://127.0.0.1:5002,C=http://127.0.0.1:5003]");
    return 1;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
{
    context.Cancel = true;
    cts.Cancel();
});

using var server = new HttpServer(options.Port);
try
{
    server.Start();
}
catch (System.Net.HttpListenerException e)
{
    Console.Error.WriteLine($"node {options.Id}: cannot listen on port {options.Port}: {e.Message}");
    return 1;
}

using var store = new SqliteStore(options.DatabasePath);
var ledger = new LedgerService(options.OperatorKey, store);
ledger.Reset();

var guard = new NetworkGuard();
var raft = new RaftNode(
    options.Id,
    options.Peers.Keys.ToList(),
    store,
    new HttpRaftTransport(options.Id, options.Peers, guard),
    ledger,
    log: message => Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [{options.Id}] {message}"));

new NodeApi(options, ledger, store, raft, guard).MapRoutes(server);

var peers = options.Peers.Count == 0 ? "none" : string.Join(", ", options.Peers.Select(p => $"{p.Key}={p.Value}"));
Console.WriteLine($"node {options.Id} listening on {options.Url} (data: {options.DataDir}, peers: {peers})");
await Task.WhenAll(server.RunAsync(cts.Token), raft.RunAsync(cts.Token));
Console.WriteLine($"node {options.Id} stopped");
return 0;
