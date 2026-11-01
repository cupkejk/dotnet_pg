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
    private static readonly TimeSpan LeaderWait = TimeSpan.FromSeconds(3);
    private static readonly HttpClient ForwardClient = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly NodeOptions _options;
    private readonly LedgerService _ledger;
    private readonly SqliteStore _store;
    private readonly RaftNode _raft;

    public NodeApi(NodeOptions options, LedgerService ledger, SqliteStore store, RaftNode raft)
    {
        _options = options;
        _ledger = ledger;
        _store = store;
        _raft = raft;
    }

    public void MapRoutes(HttpServer server)
    {
        server.Map("POST", "/ops", SubmitAsync);
        server.Map("GET", "/assets", _ => Response.Ok(_ledger.GetAssets()));
        server.Map("GET", "/assets/{id}", GetAsset);
        server.Map("GET", "/assets/{id}/owner", GetOwner);
        server.Map("GET", "/assets/{id}/history", GetHistory);
        server.Map("GET", "/log", GetLog);
        server.Map("GET", "/status", _ => Response.Ok(_raft.Status()));

        server.Map("POST", "/raft/vote", r => Response.Ok(_raft.HandleRequestVote(r.ReadJson<VoteRequest>())));
        server.Map("POST", "/raft/append", r => Response.Ok(_raft.HandleAppendEntries(r.ReadJson<AppendRequest>())));
    }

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
    /// </summary>
    private async Task<Response> ForwardToLeaderAsync(Request request, SignedOperation op)
    {
        if (request.Headers[ForwardedHeader] is { } from)
            return Reply(503, OperationResponse.Failed, op, $"node {_options.Id} is not the leader (request forwarded by {from})");

        var deadline = DateTime.UtcNow + LeaderWait;
        while (_raft.LeaderId is null && _raft.Role != RaftRole.Leader && DateTime.UtcNow < deadline)
            await Task.Delay(100);

        if (_raft.Role == RaftRole.Leader)
            return await SubmitAsync(request);

        var leader = _raft.LeaderId;
        if (leader is null || !_options.Peers.TryGetValue(leader, out var url))
            return Reply(503, OperationResponse.Failed, op, $"node {_options.Id} does not know a leader (election in progress or no majority)");

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, url + "/ops")
            {
                Content = new StringContent(request.Body, System.Text.Encoding.UTF8, "application/json")
            };
            message.Headers.Add(ForwardedHeader, _options.Id);
            using var response = await ForwardClient.SendAsync(message);
            var result = LedgerJson.Deserialize<OperationResponse>(await response.Content.ReadAsStringAsync());
            return new Response((int)response.StatusCode, result with { ForwardedBy = _options.Id });
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return Reply(503, OperationResponse.Failed, op, $"leader {leader} is unreachable from node {_options.Id}");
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
