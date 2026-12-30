using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace PaperLoom.Core;

/// <summary>Per-job credentials and destinations behind a shared, loopback-only model endpoint.</summary>
public sealed class ModelRelay(RequestBudget budget)
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly ConcurrentDictionary<string, Route> _routes = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private WebApplication? _server;

    private sealed class Route(Preferences settings, CancellationToken cancel)
    {
        public readonly string Model = settings.Model;
        public readonly string Url = settings.Endpoint + "/chat/completions";
        public readonly string Key = settings.ReadKey();
        public readonly CancellationToken Cancellation = cancel;
    }

    public sealed class Session : IAsyncDisposable
    {
        private readonly ModelRelay _owner;
        public string BaseUrl { get; }
        public string Token { get; }

        internal Session(ModelRelay owner, string baseUrl, string token)
        {
            _owner = owner;
            BaseUrl = baseUrl;
            Token = token;
        }

        public ValueTask DisposeAsync() => _owner.RemoveAsync(Token);
    }

    public async Task<Session> OpenAsync(Preferences settings, CancellationToken token)
    {
        var route = new Route(settings, token);
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_server is null)
            {
                var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
                {
                    Args = [], ContentRootPath = AppContext.BaseDirectory, ApplicationName = "PaperLoom"
                });
                builder.Services.AddRoutingCore();
                builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
                {
                    options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http1);
                    options.AddServerHeader = false;
                    options.Limits.MaxRequestBodySize = 16 * 1024 * 1024;
                    options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
                });
                var app = builder.Build();
                app.Run(ForwardAsync);
                try { await app.StartAsync(token).ConfigureAwait(false); }
                catch
                {
                    await app.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
                _server = app;
            }
            var id = RandomNumberGenerator.GetHexString(64);
            _routes[id] = route;
            return new Session(this, _server.Urls.Single() + "/v1", id);
        }
        finally { _lifecycle.Release(); }
    }

    private async ValueTask RemoveAsync(string id)
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_routes.TryRemove(id, out _) || !_routes.IsEmpty || _server is null) return;
            var server = _server;
            _server = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await server.StopAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            finally { await server.DisposeAsync().ConfigureAwait(false); }
        }
        finally { _lifecycle.Release(); }
    }

    private async Task ForwardAsync(HttpContext context)
    {
        var incoming = context.Request;
        var outgoing = context.Response;
        if (!HttpMethods.IsPost(incoming.Method) || incoming.Path != "/v1/chat/completions" ||
            incoming.Host.Host != "127.0.0.1")
        {
            outgoing.StatusCode = 404;
            return;
        }
        string auth = incoming.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.Ordinal) ||
            !_routes.TryGetValue(auth[7..], out var route))
        {
            outgoing.StatusCode = 401;
            return;
        }

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(route.Cancellation, context.RequestAborted);
        cancel.CancelAfter(TimeSpan.FromMinutes(10));
        var token = cancel.Token;
        try
        {
            using var body = new MemoryStream();
            await incoming.Body.CopyToAsync(body, token).ConfigureAwait(false);
            var payload = body.GetBuffer().AsMemory(0, (int)body.Length);
            using (var json = JsonDocument.Parse(payload))
            {
                if (json.RootElement.ValueKind != JsonValueKind.Object ||
                    !json.RootElement.TryGetProperty("model", out var model) ||
                    model.ValueKind != JsonValueKind.String || model.GetString() != route.Model)
                {
                    outgoing.StatusCode = 400;
                    return;
                }
            }

            for (int attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, route.Url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", route.Key);
                request.Content = new ReadOnlyMemoryContent(payload);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                using var response = await budget.SendAsync(Client, request, token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0)
                    continue; // Retry through the same global gate after Retry-After.
                int status = (int)response.StatusCode;
                if (status is >= 300 and < 400)
                {
                    outgoing.StatusCode = 502;
                    return;
                }
                outgoing.StatusCode = status;
                outgoing.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
                if (response.Headers.RetryAfter is { } retry) outgoing.Headers.RetryAfter = retry.ToString();
                await response.Content.CopyToAsync(outgoing.Body, token).ConfigureAwait(false);
                return;
            }
        }
        catch (JsonException) { outgoing.StatusCode = 400; }
        catch (OperationCanceledException) { context.Abort(); }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            if (!outgoing.HasStarted) outgoing.StatusCode = 502;
            else context.Abort();
        }
    }
}
