using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cinevo;

internal sealed class LocalWeb(Func<string, string, int, int, string?, string?, Task<object>> catalog, Func<WebAction, Task<object?>> action,
    Func<string, bool, CancellationToken, Task<byte[]?>> cover, Func<Task<object>> status,Func<string,Task<byte[]?>>? seasonCover=null,Func<string,Task<byte[]?>>? backdrop=null,Func<string,Task<byte[]?>>? avatar=null,
    Func<string, Stream, CancellationToken, Task<bool>>? frames=null,
    Func<string, long, CancellationToken, Task<byte[]?>>? preview=null)
{
    private readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private WebApplication? app;
    private string origin = "";
    private volatile bool connected;
    public bool IsConnected => connected;
    public void PrepareWindow() => connected = false;
    public string Address => origin + "/#" + key;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task StartAsync(CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [], ContentRootPath = AppContext.BaseDirectory, EnvironmentName = "Production"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 8192;
        });
        app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (origin.Length == 0 || context.Request.Host.Value != origin["http://".Length..] ||
                context.Request.Headers.Origin is { Count: > 0 } requestOrigin && requestOrigin != origin)
            {
                context.Response.StatusCode = 403;
                return;
            }
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self' https://www.youtube.com; style-src 'self'; img-src 'self' blob:; font-src 'self'; frame-src https://www.youtube-nocookie.com https://www.youtube.com; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'";
            if (context.Request.Path.StartsWithSegments("/api") && !Authorized(context.Request.Headers.Authorization))
            {
                context.Response.StatusCode = 401;
                return;
            }
            await next(context);
        });
        MapAsset("/avatar.svg", "avatar.svg", "image/svg+xml");
        MapAsset("/", "index.html", "text/html; charset=utf-8");
        MapAsset("/glass.css", "glass.css", "text/css; charset=utf-8");
        MapAsset("/lounge.css", "lounge.css", "text/css; charset=utf-8");
        MapAsset("/stage.css", "stage.css", "text/css; charset=utf-8");
        MapAsset("/stage.js", "stage.js", "application/javascript; charset=utf-8");
        MapAsset("/music.js", "music.js", "application/javascript; charset=utf-8");
        MapAsset("/surfaces.css", "surfaces.css", "text/css; charset=utf-8");
        MapAsset("/experience.css", "experience.css", "text/css; charset=utf-8");
        MapAsset("/trailers.js", "trailers.js", "application/javascript; charset=utf-8");
        MapAsset("/library.js", "library.js", "application/javascript; charset=utf-8");
        MapAsset("/desktop-player.js", "desktop-player.js", "application/javascript; charset=utf-8");
        MapAsset("/desktop-frames.js", "desktop-frames.js", "application/javascript; charset=utf-8");
        MapAsset("/desktop-player.css", "desktop-player.css", "text/css; charset=utf-8");
        MapAsset("/downloads.css", "downloads.css", "text/css; charset=utf-8");
        MapAsset("/navigation.css", "navigation.css", "text/css; charset=utf-8");
        MapAsset("/navigation.js", "navigation.js", "application/javascript; charset=utf-8");
        MapAsset("/history.css", "history.css", "text/css; charset=utf-8");
        MapAsset("/history.js", "history.js", "application/javascript; charset=utf-8");
        MapAsset("/glass.js", "glass.js", "application/javascript; charset=utf-8");
        MapAsset("/cinevo.css", "cinevo.css", "text/css; charset=utf-8");
        MapAsset("/cinevo.js", "cinevo.js", "application/javascript; charset=utf-8");
        MapAsset("/movie-editor.js", "movie-editor.js", "application/javascript; charset=utf-8");
        MapAsset("/movie-editor.css", "movie-editor.css", "text/css; charset=utf-8");
        MapAsset("/downloads.js", "downloads.js", "application/javascript; charset=utf-8");
        MapAsset("/interface.js", "interface.js", "application/javascript; charset=utf-8");
        MapAsset("/cinema.js", "cinema.js", "application/javascript; charset=utf-8");
        MapAsset("/features.js", "features.js", "application/javascript; charset=utf-8");
        MapAsset("/account.js", "account.js", "application/javascript; charset=utf-8");
        MapAsset("/controller.js", "controller.js", "application/javascript; charset=utf-8");
        MapAsset("/smart.js", "smart.js", "application/javascript; charset=utf-8");
        MapAsset("/settings.js", "settings.js", "application/javascript; charset=utf-8");
        MapAsset("/tmdb.svg", "tmdb.svg", "image/svg+xml");
        MapAsset("/cinema.jpg", "cinema.jpg", "image/jpeg");
        MapAsset("/instrument-serif.woff2", "instrument-serif.woff2", "font/woff2");
        app.MapGet("/favicon.ico", () => Results.Stream(typeof(LocalWeb).Assembly.GetManifestResourceStream("Cinevo.Assets.cinevo.ico")!, "image/x-icon"));
        app.MapGet("/cinevo.png", () => Results.Stream(typeof(LocalWeb).Assembly.GetManifestResourceStream("Cinevo.Assets.cinevo.png")!, "image/png"));
        app.MapGet("/api/avatar/{id}",async(string id)=>avatar!=null&&await avatar(id) is {} bytes?Results.Bytes(bytes,"image/jpeg"):Results.NotFound());
        app.MapGet("/api/status", async () =>
        {
            var data = await status();
            connected = true;
            return Results.Json(data);
        });
        app.MapGet("/api/catalog", async (string? section, string? search, int? page, int? limit, string? site, string? type) =>
            Results.Json(await catalog(section ?? "library", search ?? "", Math.Clamp(page ?? 1, 1, 100000), Math.Clamp(limit ?? 30, 1, 60), site, type)));
        app.MapGet("/api/backdrop/{id}",async(string id)=>backdrop!=null&&await backdrop(id) is {} bytes?Results.Bytes(bytes,ImageType(bytes)):Results.NotFound());
        app.MapGet("/api/season-cover/{id}",async(string id)=>seasonCover!=null&&await seasonCover(id) is {} bytes?Results.Bytes(bytes,ImageType(bytes)):Results.NotFound());
        app.MapGet("/api/cover/{id}", async (string id, bool? lookup, HttpContext context) =>
            await cover(id, lookup == true, context.RequestAborted) is { } data ? Results.Bytes(data, ImageType(data)) : Results.NotFound());
        app.MapGet("/api/player/frames/{id}", async (string id, HttpContext context) =>
        {
            context.Response.ContentType = "application/octet-stream";
            try
            {
                if (frames == null || !await frames(id, context.Response.Body, context.RequestAborted))
                    context.Response.StatusCode = 404;
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        });
        app.MapGet("/api/player/preview/{id}", async (string id, long position, HttpContext context) =>
            preview != null && await preview(id, position, context.RequestAborted) is { } data
                ? Results.Bytes(data, "image/jpeg") : Results.NotFound());
        app.MapPost("/api/action", async Task<IResult> (HttpContext context) => await ApplyAction(context, null));
        app.MapPost("/api/movie-editor/save", async Task<IResult> (HttpContext context) => await ApplyAction(context, "movie-edit-save"));
        app.MapPost("/api/watchlist/order", async Task<IResult> (HttpContext context) => await ApplyAction(context, "space-order"));

        async Task<IResult> ApplyAction(HttpContext context, string? bulkCommand)
        {
            if (context.Request.Headers.Origin != origin || !context.Request.HasJsonContentType()) return Results.StatusCode(403);
            if (bulkCommand != null && context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = bulkCommand == "space-order" ? 4 * 1024 * 1024 : 2 * 1024 * 1024;
            var command = await context.Request.ReadFromJsonAsync<WebAction>(JsonOptions, context.RequestAborted);
            if (string.IsNullOrWhiteSpace(command?.Name) || (bulkCommand != null ? command.Name != bulkCommand : command.Name is "movie-edit-save" or "space-order")) return Results.BadRequest();
            try { return await action(command) is { } result ? Results.Json(result) : Results.NoContent(); }
            catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (OperationCanceledException) { return Results.Json(new { error = "A operação demorou para responder ou foi cancelada. Tente novamente." }, statusCode: 503); }
            catch (System.Net.Http.HttpRequestException) { return Results.Json(new { error = "Não foi possível conectar ao serviço. Confira a internet e tente novamente." }, statusCode: 502); }
            catch (JsonException) { return Results.Json(new { error = "O serviço retornou dados inválidos. Tente novamente." }, statusCode: 502); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return Results.Json(new { error = "Não foi possível ler ou salvar os dados desta operação." }, statusCode: 500); }
        }
        await app.StartAsync(token).ConfigureAwait(false);
        origin = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    public void Stop()
    {
        if (app != null) _ = app.DisposeAsync();
    }

    private bool Authorized(string? value) => value?.Length == key.Length + 7 &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(value), Encoding.ASCII.GetBytes("Bearer " + key));

    private void MapAsset(string route, string name, string contentType) =>
        app!.MapGet(route, () => Results.Stream(typeof(LocalWeb).Assembly.GetManifestResourceStream("Cinevo.Web." + name)!, contentType));

    private static string ImageType(byte[] bytes) => bytes[0] switch
    {
        0xff => "image/jpeg",
        0x89 => "image/png",
        (byte)'G' => "image/gif",
        (byte)'B' => "image/bmp",
        _ => "image/webp"
    };
}

internal sealed record WebAction(string Name, string? Id, string? Address, bool Continuation, string? DownloadFolder = null,
    string? ImportRoot = null, string? Section = null, string? Site = null, string? MediaType = null, int? Limit = null,
    bool Chronological = false);
