using System.Net;
using System.Text;
using Ledger.Core;

namespace Ledger.Node.Http;

public sealed record Request(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string> RouteValues,
    IReadOnlyDictionary<string, string> Query,
    WebHeaderCollection Headers,
    string Body)
{
    public T ReadJson<T>() => LedgerJson.Deserialize<T>(Body);
}

public sealed record Response(int StatusCode, object? Body)
{
    public static Response Ok(object? body) => new(200, body);
    public static Response NotFound(string message) => new(404, new { error = message });
    public static Response BadRequest(string message) => new(400, new { error = message });
}

/// <summary>
/// Minimal JSON-over-HTTP server built on HttpListener.
/// </summary>
public sealed class HttpServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly List<(string Method, string[] Pattern, Func<Request, Task<Response>> Handler)> _routes = new();

    public HttpServer(int port)
    {
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add($"http://localhost:{port}/");
    }

    public void Map(string method, string pattern, Func<Request, Task<Response>> handler) =>
        _routes.Add((method, Split(pattern), handler));

    public void Map(string method, string pattern, Func<Request, Response> handler) =>
        Map(method, pattern, r => Task.FromResult(handler(r)));

    /// <summary>Binds the port; throws HttpListenerException when it is already taken.</summary>
    public void Start() => _listener.Start();

    public async Task RunAsync(CancellationToken ct)
    {
        if (!_listener.IsListening)
            _listener.Start();
        using var registration = ct.Register(() => _listener.Stop());
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                break;
            }
            _ = Task.Run(() => HandleAsync(context), CancellationToken.None);
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        Response response;
        try
        {
            response = await DispatchAsync(context.Request);
        }
        catch (Exception e)
        {
            response = new Response(500, new { error = e.Message });
        }

        try
        {
            var json = Encoding.UTF8.GetBytes(LedgerJson.Serialize(response.Body, indented: true));
            context.Response.StatusCode = response.StatusCode;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength64 = json.Length;
            await context.Response.OutputStream.WriteAsync(json);
            context.Response.Close();
        }
        catch (Exception)
        {
            // client went away
            context.Response.Abort();
        }
    }

    private async Task<Response> DispatchAsync(HttpListenerRequest request)
    {
        var path = request.Url!.AbsolutePath;
        var segments = Split(path);
        foreach (var (method, pattern, handler) in _routes)
        {
            if (method != request.HttpMethod || !TryMatch(pattern, segments, out var values))
                continue;

            using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            var query = request.QueryString.AllKeys
                .Where(k => k is not null)
                .ToDictionary(k => k!, k => request.QueryString[k] ?? "");
            return await handler(new Request(method, path, values, query, (WebHeaderCollection)request.Headers, body));
        }
        return Response.NotFound($"no route for {request.HttpMethod} {path}");
    }

    private static string[] Split(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static bool TryMatch(string[] pattern, string[] segments, out Dictionary<string, string> values)
    {
        values = new Dictionary<string, string>();
        if (pattern.Length != segments.Length)
            return false;
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i].StartsWith('{') && pattern[i].EndsWith('}'))
                values[pattern[i][1..^1]] = Uri.UnescapeDataString(segments[i]);
            else if (!string.Equals(pattern[i], segments[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    public void Dispose() => _listener.Close();
}
