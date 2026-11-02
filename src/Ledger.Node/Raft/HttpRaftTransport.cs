using System.Text;
using Ledger.Core;

namespace Ledger.Node.Raft;

/// <summary>Raft RPCs as JSON POST requests to /raft/* of the peer.</summary>
public sealed class HttpRaftTransport : IRaftTransport
{
    public const string NodeHeader = "X-Node-Id";

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly string _self;
    private readonly IReadOnlyDictionary<string, string> _peerUrls;
    private readonly NetworkGuard _guard;

    public HttpRaftTransport(string self, IReadOnlyDictionary<string, string> peerUrls, NetworkGuard guard)
    {
        _self = self;
        _peerUrls = peerUrls;
        _guard = guard;
    }

    public Task<VoteResponse?> RequestVoteAsync(string peer, VoteRequest request, CancellationToken ct) =>
        PostAsync<VoteResponse>(peer, "/raft/vote", request, ct);

    public Task<AppendResponse?> AppendEntriesAsync(string peer, AppendRequest request, CancellationToken ct) =>
        PostAsync<AppendResponse>(peer, "/raft/append", request, ct);

    private async Task<T?> PostAsync<T>(string peer, string path, object body, CancellationToken ct) where T : class
    {
        if (_guard.IsBlocked(peer))
            return null;

        using var message = new HttpRequestMessage(HttpMethod.Post, _peerUrls[peer] + path)
        {
            Content = new StringContent(LedgerJson.Serialize(body), Encoding.UTF8, "application/json")
        };
        message.Headers.Add(NodeHeader, _self);
        using var response = await Http.SendAsync(message, ct);
        if (!response.IsSuccessStatusCode)
            return null;
        return LedgerJson.Deserialize<T>(await response.Content.ReadAsStringAsync(ct));
    }
}
