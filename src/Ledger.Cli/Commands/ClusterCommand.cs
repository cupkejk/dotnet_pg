using Ledger.Core.Api;

namespace Ledger.Cli.Commands;

public static class ClusterCommand
{
    private const string DefaultNodes = "http://127.0.0.1:5001,http://127.0.0.1:5002,http://127.0.0.1:5003";

    public static async Task<int> RunAsync(CliArgs args)
    {
        var urls = (args.Get("nodes") ?? Environment.GetEnvironmentVariable("PARKING_NODES") ?? DefaultNodes)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Console.WriteLine($"{"url",-24} {"node",-5} {"role",-10} {"term",5} {"leader",-7} {"commit",7} {"applied",8}  {"head hash",-14} blocked");
        var tasks = urls.Select(async url =>
        {
            try
            {
                return (url, await new NodeClient(url).GetAsync<NodeStatus>("/status"));
            }
            catch (CliException)
            {
                return (url, (NodeStatus?)null);
            }
        }).ToList();

        foreach (var (url, status) in await Task.WhenAll(tasks))
        {
            if (status is null)
            {
                Console.WriteLine($"{url,-24} {"-",-5} {"DOWN",-10}");
                continue;
            }
            var blocked = status.Blocked.Count == 0 ? "-" : string.Join(",", status.Blocked);
            Console.WriteLine($"{url,-24} {status.NodeId,-5} {status.Role,-10} {status.Term,5} {status.LeaderId ?? "-",-7} {status.CommitIndex,7} {status.LastApplied,8}  {status.LastLogHash[..12],-14} {blocked}");
        }
        return 0;
    }
}
