using Ledger.Core;
using Ledger.Core.Api;
using Ledger.Core.Domain;
using Ledger.Core.Log;
using Ledger.Node.Http;
using Ledger.Node.Raft;
using Ledger.Node.Storage;

namespace Ledger.Node;

public sealed class NodeApi
{
    private const string ForwardedHeader = "X-Forwarded-By";
    private static readonly TimeSpan CommitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LeaderWait = TimeSpan.FromSeconds(8);
    private static readonly HttpClient ForwardClient = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly NodeOptions _options;
    private readonly LedgerService _ledger;
    private readonly SqliteStore _store;
    private readonly RaftNode _raft;
    private readonly NetworkGuard _guard;

    public NodeApi(NodeOptions options, LedgerService ledger, SqliteStore store, RaftNode raft, NetworkGuard guard)
    {
        _options = options;
        _ledger = ledger;
        _store = store;
        _raft = raft;
        _guard = guard;
    }

    public void MapRoutes(HttpServer server)
    {
        server.Map("POST", "/ops", SubmitAsync);
        server.Map("GET", "/assets", _ => Response.Ok(_ledger.GetAssets()));
        server.Map("GET", "/assets/{id}", GetAsset);
        server.Map("GET", "/assets/{id}/owner", GetOwner);
        server.Map("GET", "/assets/{id}/history", GetHistory);
        server.Map("GET", "/log", GetLog);
        server.Map("GET", "/status", _ => Response.Ok(Status()));

        server.Map("POST", "/raft/vote", r => FromPeer(r, () => _raft.HandleRequestVote(r.ReadJson<VoteRequest>())));
        server.Map("POST", "/raft/append", r => FromPeer(r, () => _raft.HandleAppendEntries(r.ReadJson<AppendRequest>())));

        server.Map("GET", "/admin/partition", _ => Response.Ok(new { node = _options.Id, blocked = _guard.Blocked }));
        server.Map("POST", "/admin/partition", BlockPeers);
        server.Map("DELETE", "/admin/partition", _ =>
        {
            _guard.Clear();
            Console.WriteLine($"[{_options.Id}] partition removed");
            return Response.Ok(new { node = _options.Id, blocked = _guard.Blocked });
        });
    }

    private NodeStatus Status()
    {
        var raft = _raft.Status();
        return new NodeStatus
        {
            NodeId = raft.NodeId,
            Role = raft.Role.ToString().ToUpperInvariant(),
            Term = raft.Term,
            LeaderId = raft.LeaderId,
            CommitIndex = raft.CommitIndex,
            LastApplied = raft.LastApplied,
            LastLogIndex = raft.LastLogIndex,
            LastLogHash = raft.LastLogHash,
            Peers = raft.Peers,
            Blocked = _guard.Blocked
        };
    }

    private Response FromPeer(Request request, Func<object?> handle)
    {
        var peer = request.Headers[HttpRaftTransport.NodeHeader];
        if (_guard.IsBlocked(peer))
            return new Response(503, new { error = $"traffic from {peer} is blocked (simulated partition)" });
        return handle() is { } result ? Response.Ok(result) : new Response(503, new { error = "node stopping" });
    }

    private Response BlockPeers(Request request)
    {
        var body = request.ReadJson<PartitionRequest>();
        var unknown = body.Block.Where(p => !_options.Peers.ContainsKey(p)).ToList();
        if (unknown.Count > 0)
            return Response.BadRequest($"unknown peers: {string.Join(", ", unknown)}");
        _guard.Block(body.Block);
        Console.WriteLine($"[{_options.Id}] simulated partition: blocking {string.Join(", ", _guard.Blocked)}");
        return Response.Ok(new { node = _options.Id, blocked = _guard.Blocked });
    }

    private sealed record PartitionRequest(List<string> Block);

    private async Task<Response> SubmitAsync(Request request)
    {
        SignedOperation op;
        try
        {
            op = request.ReadJson<SignedOperation>();
        }
        catch (Exception e)
        {
            return Response.BadRequest($"malformed operation: {e.Message}");
        }

        if (_raft.Role != RaftRole.Leader)
            return await ForwardToLeaderAsync(request, op);

        // Cheap early rejection against the current state; the final decision
        // is made when the committed entry is applied in log order.
        var check = _ledger.Validate(op);
        if (!check.Accepted)
            return Reply(400, OperationResponse.Rejected, op, check.Reason);

        var result = await _raft.SubmitAsync(LogEntry.OperationKind, LedgerJson.Serialize(op), CommitTimeout);
        return result.Outcome switch
        {
            SubmitOutcome.Committed when result.Result!.Accepted =>
                Reply(200, OperationResponse.Success, op, null, result.Index),
            SubmitOutcome.Committed =>
                Reply(400, OperationResponse.Rejected, op, result.Result!.Reason, result.Index),
            SubmitOutcome.NotLeader =>
                Reply(503, OperationResponse.Failed, op, $"node {_options.Id} lost leadership (leader: {result.LeaderId ?? "unknown"})"),
            SubmitOutcome.Lost =>
                Reply(409, OperationResponse.Failed, op, "entry was discarded by the cluster after a leader change", result.Index),
            _ =>
                Reply(503, OperationResponse.Failed, op, "not committed in time: no majority of nodes reachable", result.Index)
        };
    }

    /// <summary>
    /// Clients may talk to any node; followers pass writes on to the current leader.
    /// If the leader is unknown or unreachable (e.g. right after a crash or a
    /// partition) the request waits a moment for a new election.
    /// </summary>
    private async Task<Response> ForwardToLeaderAsync(Request request, SignedOperation op)
    {
        if (request.Headers[ForwardedHeader] is { } from)
            return Reply(503, OperationResponse.Failed, op, $"node {_options.Id} is not the leader (request forwarded by {from})");

        var deadline = DateTime.UtcNow + LeaderWait;
        var problem = "no leader known (election in progress or no majority reachable)";
        while (true)
        {
            if (_raft.Role == RaftRole.Leader)
                return await SubmitAsync(request);

            var leader = _raft.LeaderId;
            if (leader is not null && _options.Peers.TryGetValue(leader, out var url))
            {
                if (_guard.IsBlocked(leader))
                {
                    problem = $"leader {leader} is unreachable from node {_options.Id} (partition)";
                }
                else
                {
                    var forwarded = await TryForwardAsync(url, request.Body);
                    if (forwarded is not null)
                        return forwarded;
                    problem = $"leader {leader} is unreachable from node {_options.Id}";
                }
            }

            if (DateTime.UtcNow >= deadline)
                return Reply(503, OperationResponse.Failed, op, problem);
            await Task.Delay(200);
        }
    }

    private async Task<Response?> TryForwardAsync(string leaderUrl, string body)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, leaderUrl + "/ops")
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
            };
            message.Headers.Add(ForwardedHeader, _options.Id);
            using var response = await ForwardClient.SendAsync(message);
            var result = LedgerJson.Deserialize<OperationResponse>(await response.Content.ReadAsStringAsync());
            return new Response((int)response.StatusCode, result with { ForwardedBy = _options.Id });
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private Response Reply(int code, string status, SignedOperation op, string? reason, long? index = null) =>
        new(code, new OperationResponse
        {
            Status = status,
            Reason = reason,
            OpId = op.Op.OpId,
            LogIndex = index,
            Asset = _ledger.GetAsset(op.Op.AssetId),
            Node = _options.Id
        });

    private Response GetAsset(Request request)
    {
        var asset = _ledger.GetAsset(request.RouteValues["id"]);
        return asset is null ? Response.NotFound("asset not found") : Response.Ok(asset);
    }

    private Response GetHistory(Request request)
    {
        var id = request.RouteValues["id"];
        return _ledger.GetAsset(id) is null
            ? Response.NotFound("asset not found")
            : Response.Ok(_ledger.GetHistory(id));
    }

    /// <summary>Raw signed log with hashes (applied entries only), for independent verification.</summary>
    private Response GetLog(Request request)
    {
        var from = request.Query.TryGetValue("from", out var f) ? long.Parse(f) : 1;
        var to = request.Query.TryGetValue("to", out var t) ? long.Parse(t) : _ledger.LastApplied;
        return Response.Ok(_store.ReadLog(from, Math.Min(to, _ledger.LastApplied)));
    }

    private Response GetOwner(Request request)
    {
        var asset = _ledger.GetAsset(request.RouteValues["id"]);
        return asset is null
            ? Response.NotFound("asset not found")
            : Response.Ok(new { assetId = asset.Id, owner = asset.Owner, status = asset.Status });
    }
}
