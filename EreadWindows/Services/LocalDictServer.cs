using System.Net;
using EreadWindows.Core.Documents;
using EreadWindows.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EreadWindows.Services;

/// <summary>
/// Embedded Kestrel loopback HTTP server listening on http://127.0.0.1:0 (OS-assigned ephemeral port).
/// Serves GoldenDict-style dictionary HTML (/dict/lookup?q=...) and dictionary external/.mdd resources
/// (/d/{dictId}/{*path}) with native HTTP Range support for audio playback.
/// </summary>
public sealed class LocalDictServer : IAsyncDisposable
{
    private WebApplication? _app;
    private Func<string, bool, Task<DictionaryLookupResult>>? _lookupHandler;
    private Func<string, string, ResourcePayload?>? _resourceHandler;
    private readonly object _readerDocLock = new();
    private LoadedReflowableDocument? _activeReaderDocument;

    public int Port { get; private set; }
    public string BaseUrl => Port > 0 ? $"http://127.0.0.1:{Port}" : string.Empty;
    public bool IsRunning => _app is not null && Port > 0;

    public void ConfigureHandlers(
        Func<string, bool, Task<DictionaryLookupResult>> lookupHandler,
        Func<string, string, ResourcePayload?> resourceHandler)
    {
        _lookupHandler = lookupHandler;
        _resourceHandler = resourceHandler;
    }

    public void SetActiveReaderDocument(LoadedReflowableDocument? document)
    {
        lock (_readerDocLock)
        {
            _activeReaderDocument = document;
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_app is not null)
        {
            return;
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
        });

        var app = builder.Build();

        app.MapGet("/health", () => Results.Ok(new { status = "ok", port = Port }));

        app.MapGet("/dict/lookup", async (HttpContext ctx) =>
        {
            var q = ctx.Request.Query["q"].ToString();
            bool darkMode = ctx.Request.Query["dark"].ToString() == "1";
            string fallbackStyle = darkMode
                ? "font-family:Segoe UI,sans-serif;padding:16px;background:#0F172A;color:#94A3B8;"
                : "font-family:Segoe UI,sans-serif;padding:16px;background:#F8FAFC;color:#475569;";

            if (_lookupHandler is null)
            {
                return Results.Content(
                    $"<!DOCTYPE html><html><body style=\"{fallbackStyle}\">词典引擎尚未初始化。</body></html>",
                    "text/html; charset=utf-8");
            }

            var result = await _lookupHandler(q, darkMode).ConfigureAwait(false);
            var html = string.IsNullOrEmpty(result.CombinedHtml)
                ? $"<!DOCTYPE html><html><body style=\"{fallbackStyle}\">未找到词条：{WebUtility.HtmlEncode(q)}</body></html>"
                : result.CombinedHtml;

            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/d/{dictId}/{**resourcePath}", (HttpContext ctx, string dictId, string resourcePath) =>
        {
            return ServeResource(ctx, dictId, resourcePath);
        });

        app.MapGet("/reader/start", (HttpContext ctx) =>
        {
            bool darkMode = ctx.Request.Query["dark"].ToString() == "1";
            var engine = string.Equals(ctx.Request.Query["engine"].ToString(), "google", StringComparison.OrdinalIgnoreCase)
                ? WebSearchEngineKind.Google
                : WebSearchEngineKind.Bing;
            string html = WebStartPageBuilder.BuildHtml(darkMode, engine);
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/reader/doc/{docId}/chapter/{chapterIndex:int}", (HttpContext ctx, string docId, int chapterIndex) =>
        {
            LoadedReflowableDocument? doc;
            lock (_readerDocLock)
            {
                doc = _activeReaderDocument;
            }

            if (doc is null || !string.Equals(doc.DocumentId, docId, StringComparison.Ordinal))
            {
                return Results.NotFound();
            }

            bool darkMode = ctx.Request.Query["dark"].ToString() == "1";
            int zoom = int.TryParse(ctx.Request.Query["zoom"].ToString(), out int parsedZoom) ? parsedZoom : 100;
            string? anchor = ctx.Request.Query["anchor"].ToString();
            if (string.IsNullOrWhiteSpace(anchor))
            {
                anchor = null;
            }

            string html = ReflowableHtmlShellBuilder.BuildChapterHtml(doc, chapterIndex, darkMode, zoom, anchor);
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/reader/doc/{docId}/asset/{**assetPath}", (HttpContext ctx, string docId, string assetPath) =>
        {
            LoadedReflowableDocument? doc;
            lock (_readerDocLock)
            {
                doc = _activeReaderDocument;
            }

            if (doc?.AssetResolver is null || !string.Equals(doc.DocumentId, docId, StringComparison.Ordinal))
            {
                return Results.NotFound();
            }

            var payload = doc.AssetResolver(assetPath);
            if (payload is null)
            {
                return Results.NotFound();
            }

            ctx.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.Bytes(payload.Bytes, payload.MimeType, enableRangeProcessing: true);
        });

        app.MapGet("/{**fallbackPath}", (HttpContext ctx, string fallbackPath) =>
        {
            if (string.IsNullOrWhiteSpace(fallbackPath) ||
                fallbackPath.Equals("favicon.ico", StringComparison.OrdinalIgnoreCase))
            {
                return Results.NotFound();
            }

            return ServeResource(ctx, string.Empty, fallbackPath);
        });

        await app.StartAsync(cancellationToken).ConfigureAwait(false);

        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var bound = addresses?.FirstOrDefault();
        if (!string.IsNullOrEmpty(bound) && Uri.TryCreate(bound, UriKind.Absolute, out var uri))
        {
            Port = uri.Port;
        }

        _app = app;
    }

    private IResult ServeResource(HttpContext ctx, string dictId, string resourcePath)
    {
        if (_resourceHandler is null || string.IsNullOrWhiteSpace(resourcePath))
        {
            return Results.NotFound();
        }

        var payload = _resourceHandler(dictId, resourcePath);
        if (payload is null)
        {
            return Results.NotFound();
        }

        var mimeType = payload.MimeType;
        var secFetchDest = ctx.Request.Headers["Sec-Fetch-Dest"].ToString();
        if (secFetchDest.Equals("script", StringComparison.OrdinalIgnoreCase) &&
            (mimeType == "application/octet-stream" || mimeType == "text/plain"))
        {
            mimeType = "application/javascript";
        }

        ctx.Response.Headers.CacheControl = "no-store";
        return Results.File(
            fileContents: payload.Bytes,
            contentType: mimeType,
            enableRangeProcessing: true);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            var app = _app;
            _app = null;
            Port = 0;
            try
            {
                await app.StopAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore shutdown exceptions
            }
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }
}

