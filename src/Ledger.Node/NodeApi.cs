using Ledger.Core;
using Ledger.Core.Api;
using Ledger.Core.Domain;
using Ledger.Core.Log;
using Ledger.Node.Http;
using Ledger.Node.Storage;

namespace Ledger.Node;

public sealed class NodeApi
{
    private readonly NodeOptions _options;
    private readonly LedgerService _ledger;
    private readonly SqliteStore _store;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public NodeApi(NodeOptions options, LedgerService ledger, SqliteStore store)
    {
        _options = options;
        _ledger = ledger;
        _store = store;
    }

    public void MapRoutes(HttpServer server)
    {
        server.Map("POST", "/ops", SubmitAsync);
        server.Map("GET", "/assets", _ => Response.Ok(_ledger.GetAssets()));
        server.Map("GET", "/assets/{id}", GetAsset);
        server.Map("GET", "/assets/{id}/owner", GetOwner);
        server.Map("GET", "/status", _ => Response.Ok(new
        {
            node = _options.Id,
            lastApplied = _ledger.LastApplied
        }));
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

        await _writeLock.WaitAsync();
        try
        {
            var check = _ledger.Validate(op);
            if (!check.Accepted)
                return Reply(400, OperationResponse.Rejected, op, check.Reason);

            var entry = new LogEntry
            {
                Index = _store.LastIndex() + 1,
                Term = 0,
                Kind = LogEntry.OperationKind,
                Payload = LedgerJson.Serialize(op)
            };
            _store.Append(entry);
            var result = _ledger.Apply(entry);
            return result.Accepted
                ? Reply(200, OperationResponse.Success, op, null, entry.Index)
                : Reply(400, OperationResponse.Rejected, op, result.Reason, entry.Index);
        }
        finally
        {
            _writeLock.Release();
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

    private Response GetOwner(Request request)
    {
        var asset = _ledger.GetAsset(request.RouteValues["id"]);
        return asset is null
            ? Response.NotFound("asset not found")
            : Response.Ok(new { assetId = asset.Id, owner = asset.Owner, status = asset.Status });
    }
}
