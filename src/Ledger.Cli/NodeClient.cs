using System.Net;
using System.Text;
using Ledger.Core;
using Ledger.Core.Api;
using Ledger.Core.Domain;

namespace Ledger.Cli;

public sealed class NodeClient
{
    public const string DefaultUrl = "http://127.0.0.1:5001";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public NodeClient(string? url)
    {
        BaseUrl = (url ?? Environment.GetEnvironmentVariable("PARKING_NODE") ?? DefaultUrl).TrimEnd('/');
    }

    public string BaseUrl { get; }

    public async Task<OperationResponse> SubmitAsync(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var response = await SendAsync(() => Http.PostAsync($"{BaseUrl}/ops", content));
        var body = await response.Content.ReadAsStringAsync();
        try
        {
            var result = LedgerJson.Deserialize<OperationResponse>(body);
            if (result.Status is not null)
                return result;
        }
        catch (System.Text.Json.JsonException)
        {
        }
        return new OperationResponse { Status = OperationResponse.Failed, Reason = $"HTTP {(int)response.StatusCode}: {body}" };
    }

    public async Task<Asset?> GetAssetAsync(string id)
    {
        var response = await SendAsync(() => Http.GetAsync($"{BaseUrl}/assets/{Uri.EscapeDataString(id)}"));
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return LedgerJson.Deserialize<Asset>(await response.Content.ReadAsStringAsync());
    }

    public async Task<T> GetAsync<T>(string path)
    {
        var response = await SendAsync(() => Http.GetAsync(BaseUrl + path));
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new CliException($"node returned HTTP {(int)response.StatusCode}: {body}");
        return LedgerJson.Deserialize<T>(body);
    }

    private async Task<HttpResponseMessage> SendAsync(Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            return await send();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new CliException($"node {BaseUrl} is unreachable ({e.Message})");
        }
    }
}
