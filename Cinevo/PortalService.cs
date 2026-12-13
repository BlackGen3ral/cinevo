using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
namespace Cinevo;
public sealed record PortalConnection(string Endpoint, string Key);
public sealed class PortalItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Year { get; set; } = "";
    public string Description { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string StreamUrl { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string ImportedFrom { get; set; } = "";
    public string MediaType { get; set; } = "";
    public string SeriesTitle { get; set; } = "";
    public int? Season { get; set; }
    public int? Episode { get; set; }
}
public sealed class PortalFeed
{
    public List<PortalItem> Items { get; set; } = [];
    public int? NextOffset { get; set; }
    public string? NextCursor { get; set; }
}
public sealed record PortalSyncResult(int Added, int Total);
public sealed record PortalDownload(string Url, string Label, string Kind);
public sealed record PortalDownloads(List<PortalDownload> Options);
public sealed record PortalImportBatch(int Count, string Next, string Message, string Partial, int Total = 0, bool Local = false,
    int? Changed = null, int Pages = 0, int TotalPages = 0, bool ViaPortal = false);
public static class PortalService
{
    public const string DefaultEndpoint = "https://cinevo-portal.arthurgabrielfera.workers.dev";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    public static string ConnectionFile => System.IO.Path.Combine(Library.DataDirectory, "portal.dat");
    public static PortalConnection? LoadConnection()
    {
        if (!File.Exists(ConnectionFile)) return null;
        var clear = LocalSecret.Unprotect(File.ReadAllBytes(ConnectionFile));
        return JsonSerializer.Deserialize<PortalConnection>(clear, JsonOptions);
    }
    public static void SaveConnection(PortalConnection connection)
    {
        ValidateConnection(connection); Directory.CreateDirectory(Library.DataDirectory);
        var encrypted = LocalSecret.Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(connection)));
        var temp = ConnectionFile + ".tmp"; File.WriteAllBytes(temp, encrypted); File.Move(temp, ConnectionFile, true);
    }
    public static void ValidateConnection(PortalConnection c)
    {
        if (!Uri.TryCreate(c.Endpoint, UriKind.Absolute, out var uri) || uri.GetLeftPart(UriPartial.Authority) != DefaultEndpoint || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 || c.Key.Length is < 30 or > 200) throw new InvalidDataException("O arquivo não contém uma conexão válida com o portal oficial do Cinevo.");
    }
    public static PortalConnection ReadPairing(string path)
    {
        if (new FileInfo(path).Length > 8192) throw new InvalidDataException("Arquivo de conexão inválido.");
        var c = JsonSerializer.Deserialize<PortalConnection>(File.ReadAllText(path), JsonOptions) ?? throw new InvalidDataException("Arquivo de conexão vazio."); ValidateConnection(c); return c;
    }
    private static HttpClient Client(PortalConnection c,HttpMessageHandler? handler=null)
    {
        ValidateConnection(c); var http = new HttpClient(handler??new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(45), BaseAddress = new Uri(c.Endpoint) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", c.Key); http.DefaultRequestHeaders.UserAgent.ParseAdd("Cinevo/" + Updater.CurrentVersion); return http;
    }
    public static async Task<PortalConnection> GetOrCreateConnectionAsync(CancellationToken token)
    {
        if (LoadConnection() is { } connection) return connection;

        var cookies = new CookieContainer();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = cookies })
        {
            BaseAddress = new Uri(DefaultEndpoint),
            Timeout = TimeSpan.FromSeconds(15)
        };
        using var request = new HttpRequestMessage(HttpMethod.Head, "/");
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var key = cookies.GetCookies(http.BaseAddress)["cinevo_session"]?.Value ?? "";
        connection = new PortalConnection(DefaultEndpoint, key);
        SaveConnection(connection);
        return connection;
    }

    // Desktop batches are returned directly, never staged in the shared D1 catalog.
    internal static async Task<PortalImportBatch> ImportBatchAsync(Library library, PortalConnection connection,
        string address, bool continuation, CancellationToken token, HttpMessageHandler? handler = null)
    {
        using var http = Client(connection, handler);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(100));
        http.Timeout = Timeout.InfiniteTimeSpan;
        using var content = new StringContent(JsonSerializer.Serialize(new { url = address, continuation }), Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/import-local") { Content = content };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var bytes = await RemoteFiles.ReadBoundedAsync(response, response.IsSuccessStatusCode ? 8 * 1024 * 1024 : 16 * 1024, timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            var error = ImportResponseError((int)response.StatusCode, bytes);
            if ((int)response.StatusCode is 408 or 429 or >= 500 ||
                error.Message == "O site não respondeu com uma página disponível.")
                throw new HttpRequestException(error.Message, error, response.StatusCode);
            throw error;
        }
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var page = document.RootElement;
            var batch = page.Deserialize<PortalImportBatch>(JsonOptions);
            if (batch == null || !page.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array ||
                list.GetArrayLength() != batch.Count || batch.Next == null || batch.Partial == null)
                throw new InvalidDataException("O portal retornou um lote incompleto.");
            var items = list.Deserialize<PortalItem[]>(JsonOptions)!;
            if (items.Any(item => item == null || !Valid(item)))
                throw new InvalidDataException("O portal retornou um título inválido.");
            token.ThrowIfCancellationRequested();
            var result = Merge(library, items, preserveId:true);
            return batch with { Local = true, ViaPortal = true, Changed = result.Added };
        }
        catch (JsonException) { throw new InvalidDataException("O portal retornou uma resposta inválida para a importação. Tente novamente."); }
    }
    internal static InvalidDataException ImportResponseError(int status, byte[] bytes)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String && error.GetString() is { Length: > 0 and <= 1000 } message)
                return new InvalidDataException(message);
        }
        catch (JsonException) { }
        return new InvalidDataException(status switch
        {
            401 or 403 => "O portal recusou a conexão da importação. Abra o Cinevo novamente e tente importar o endereço.",
            429 => "O portal recebeu muitas consultas. Aguarde um pouco e tente importar novamente.",
            502 or 503 or 504 => "O portal está temporariamente indisponível para importar este endereço. Tente novamente em alguns minutos.",
            _ => $"A importação falhou (HTTP {status}). Tente novamente ou confira a página original."
        });
    }
    public static async Task<List<PortalDownload>> GetDownloadsAsync(string itemId, string sourceUrl, CancellationToken token)
    {
        if (!RemoteFiles.IsPublicHttps(sourceUrl) && (itemId.Length != 64 || !itemId.All(Uri.IsHexDigit))) return [];
        try
        {
            var connection = await GetOrCreateConnectionAsync(token);
            using var http = Client(connection);
            using var request = RemoteFiles.IsPublicHttps(sourceUrl)
                ? new HttpRequestMessage(HttpMethod.Post, "/api/downloads")
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { url = sourceUrl }), Encoding.UTF8, "application/json")
                }
                : new HttpRequestMessage(HttpMethod.Get, $"/api/items/{itemId}/downloads");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            var bytes = await RemoteFiles.ReadBoundedAsync(response, 128 * 1024, token);
            var options = SourceDownloads.FilterOptions(JsonSerializer.Deserialize<PortalDownloads>(bytes, JsonOptions)?.Options ?? [],sourceUrl);
            return options.Count == 0 && RemoteFiles.IsPublicHttps(sourceUrl)
                ? await SourceDownloads.LoadAsync(sourceUrl, token) : options;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && RemoteFiles.IsPublicHttps(sourceUrl) &&
            ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            return await SourceDownloads.LoadAsync(sourceUrl, token);
        }
    }
    private static readonly HttpClient PortalCovers = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static async Task<byte[]?> FetchSourceCoverAsync(string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        for (var redirect = 0; redirect < 5; redirect++)
        {
            await RemoteFiles.ValidateAsync(url, timeout.Token);
            using var response = await PortalCovers.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location != null)
            { url = new Uri(new Uri(url), response.Headers.Location).AbsoluteUri; continue; }
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true) return null;
            var bytes = await RemoteFiles.ReadBoundedAsync(response, 5 * 1024 * 1024, timeout.Token);
            return RemoteFiles.IsImage(bytes) ? bytes : null;
        }
        return null;
    }

    internal static async Task<byte[]?> FetchCoverAsync(PortalConnection connection, string itemId, CancellationToken token)
    {
        ValidateConnection(connection);
        if (itemId.Length != 64 || !itemId.All(Uri.IsHexDigit)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(connection.Endpoint), $"/api/items/{itemId}/cover"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Key);
        using var response = await PortalCovers.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode) return null;
        var bytes = await RemoteFiles.ReadBoundedAsync(response, 5 * 1024 * 1024, timeout.Token);
        return RemoteFiles.IsImage(bytes) ? bytes : null;
    }

    public static async Task<PortalSyncResult> SyncAsync(Library library, PortalConnection connection, CancellationToken token, HttpMessageHandler? handler = null, bool incremental = false)
    {
        using var http = Client(connection,handler);
        var items = new Dictionary<string, PortalItem>(StringComparer.Ordinal);
        var address = "/api/items?offset=0&cursor=";
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var lastOffset = 0;
        while (address.Length > 0)
        {
            if (!visited.Add(address)) throw new InvalidDataException("O portal retornou uma página repetida.");
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw new InvalidDataException("A chave do portal não foi aceita. Importe novamente o arquivo de conexão.");
            response.EnsureSuccessStatusCode();
            var bytes = await RemoteFiles.ReadBoundedAsync(response, 8 * 1024 * 1024, token);
            var feed = JsonSerializer.Deserialize<PortalFeed>(bytes, JsonOptions) ?? throw new InvalidDataException("O portal retornou um catálogo inválido.");
            foreach (var item in feed.Items) items[item.Id] = item;
            if (incremental && library.LastPortalHead.Length == 64 && items.ContainsKey(library.LastPortalHead)) break;
            if (feed.NextOffset is int nextOffset)
            {
                if (nextOffset <= lastOffset) throw new InvalidDataException("O portal retornou uma página inválida.");
                lastOffset = nextOffset;
            }
            address = !string.IsNullOrEmpty(feed.NextCursor) ? "/api/items?cursor=" + Uri.EscapeDataString(feed.NextCursor) :
                feed.NextOffset is > 0 ? $"/api/items?offset={feed.NextOffset}" : "";
        }
        var result = Merge(library, items.Values, preserveId:false);
        library.LastPortalHead = items.Keys.FirstOrDefault() ?? "";
        return result;
    }

    private static bool Valid(PortalItem item) => item.Id is {Length:64} && item.Id.All(Uri.IsHexDigit) &&
        !string.IsNullOrWhiteSpace(item.Title) && RemoteFiles.IsPublicHttps(item.SourceUrl);

    private static PortalSyncResult Merge(Library library, IEnumerable<PortalItem> items, bool preserveId)
    {
        var imported = 0;
        var total = 0;
        var ids = new Dictionary<string,Movie>(StringComparer.Ordinal);
        var sources = new Dictionary<string,Movie>(StringComparer.Ordinal);
        foreach (var saved in library.Movies.Where(m => m.IsOnline))
        {
            ids.TryAdd(saved.PortalId, saved);
            sources.TryAdd(saved.SourceUrl, saved);
        }
        foreach (var item in items)
        {
            if (!Valid(item)) continue;
            total++;
            var movie = ids.GetValueOrDefault(item.Id) ?? sources.GetValueOrDefault(item.SourceUrl);
            if (movie == null)
            {
                movie = new Movie { PortalId = item.Id, Title = item.Title, Year = item.Year, ImportedOnly = true };
                library.Movies.Add(movie);
                imported++;
            }
            if (!preserveId) movie.PortalId = item.Id;
            movie.SourceUrl = item.SourceUrl;
            ids.TryAdd(item.Id,movie);
            sources.TryAdd(item.SourceUrl,movie);
            if (RemoteFiles.IsPublicHttps(item.StreamUrl)) movie.StreamUrl = item.StreamUrl;
            if (RemoteFiles.IsPublicHttps(item.DownloadUrl)) movie.DownloadUrl = item.DownloadUrl;
            if (!string.IsNullOrWhiteSpace(item.Description)) movie.Description = item.Description;
            if (item.MediaType is "movie" or "series") movie.MediaType = item.MediaType;
            if (!string.IsNullOrWhiteSpace(item.SeriesTitle)) movie.SeriesTitle = item.SeriesTitle;
            movie.Season = item.Season ?? movie.Season;
            movie.Episode = item.Episode ?? movie.Episode;
            if (RemoteFiles.IsPublicHttps(item.ImportedFrom)) movie.ImportedFrom = item.ImportedFrom;
            if (RemoteFiles.IsPublicHttps(item.CoverUrl)) movie.PortalCoverUrl = item.CoverUrl;
        }
        return new PortalSyncResult(imported, total);
    }
    public static string AccessLink(PortalConnection connection) => connection.Endpoint.TrimEnd('/') + "/#connect=" + Uri.EscapeDataString(connection.Key);
}
public static class RemoteFiles
{
    public static bool IsPublicHttps(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var u) || u.Scheme != "https" || u.UserInfo.Length > 0 || !u.IsDefaultPort || !u.Host.Contains('.') || IPAddress.TryParse(u.Host, out _) || u.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) return IsPublicAddress(address.MapToIPv4());
        var p = address.GetAddressBytes(); if (p.Length == 16) return (p[0] & 0xe0) == 0x20 && !(p[0]==0x20 && p[1]==1 && p[2]==0x0d && p[3]==0xb8);
        return !(p[0] is 0 or 10 or 127 || p[0]>=224 || p[0]==169&&p[1]==254 || p[0]==172&&p[1]>=16&&p[1]<=31 || p[0]==192&&(p[1] is 168 or 0 or 2) || p[0]==100&&p[1]>=64&&p[1]<=127 || p[0]==198&&(p[1] is 18 or 19 or 51) || p[0]==203&&p[1]==0);
    }
    public static async Task ValidateAsync(string url, CancellationToken token)
    {
        if (!IsPublicHttps(url)) throw new InvalidDataException("O link precisa ser HTTPS e de uma origem pública.");
        var addresses = await Dns.GetHostAddressesAsync(new Uri(url).Host, token); if (addresses.Length==0 || addresses.Any(a=>!IsPublicAddress(a))) throw new InvalidDataException("A origem não é um servidor público válido.");
    }
    public static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int max, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > max) throw new InvalidDataException("Resposta maior que o limite permitido.");
        await using var input = await response.Content.ReadAsStreamAsync(token); using var output = new MemoryStream(); var chunk=new byte[8192]; int count;
        while((count=await input.ReadAsync(chunk,token))>0){if(output.Length+count>max)throw new InvalidDataException("Resposta maior que o limite permitido.");output.Write(chunk,0,count);}return output.ToArray();
    }
    public static bool IsImage(byte[] bytes) => bytes.Length>8 && (bytes[0]==0xff&&bytes[1]==0xd8 || bytes.Take(8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) || Encoding.ASCII.GetString(bytes,0,4)=="RIFF" || Encoding.ASCII.GetString(bytes,0,3)=="GIF");
    public static async Task DownloadAsync(string url, string destination, IProgress<(long Received,long? Total)> progress, CancellationToken token,HttpMessageHandler? handler=null,Func<string,CancellationToken,Task>? validate=null)
    {
        using var http = new HttpClient(handler??new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false }) { Timeout=Timeout.InfiniteTimeSpan };
        var current=url; HttpResponseMessage? response=null;
        try
        {
            for(var redirects=0;redirects<5;redirects++)
            {
                await (validate??ValidateAsync)(current,token); using var request = new HttpRequestMessage(HttpMethod.Get,current); response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
                if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308) { current=new Uri(new Uri(current),response.Headers.Location??throw new InvalidDataException("Redirecionamento inválido.")).AbsoluteUri;response.Dispose();response=null;continue; } break;
            }
            if(response==null)throw new InvalidDataException("A origem redirecionou muitas vezes.");response.EnsureSuccessStatusCode();
            var type=response.Content.Headers.ContentType?.MediaType??"";
            if(!(type.StartsWith("video/")||type is "application/octet-stream" or "binary/octet-stream" or "application/mp4"))throw new InvalidDataException("A origem não forneceu um arquivo de vídeo para baixar.");
            var temp=destination+".cinevo-"+Guid.NewGuid().ToString("N")+".part";
            try
            {
                await using(var input=await response.Content.ReadAsStreamAsync(token))
                await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true))
                {
                    var chunk=new byte[128*1024];long received=0;int count;var last=Environment.TickCount64;
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                    while(true){timeout.CancelAfter(TimeSpan.FromSeconds(90));count=await input.ReadAsync(chunk,timeout.Token);if(count==0)break;await output.WriteAsync(chunk.AsMemory(0,count),token);received+=count;if(Environment.TickCount64-last>200){progress.Report((received,response.Content.Headers.ContentLength));last=Environment.TickCount64;}}
                    if(received==0 || response.Content.Headers.ContentLength is long expected && received!=expected)throw new InvalidDataException("O download ficou incompleto. Tente novamente.");
                    progress.Report((received,response.Content.Headers.ContentLength));
                }
                token.ThrowIfCancellationRequested(); File.Move(temp,destination,true);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
        finally{response?.Dispose();}
    }
}
// Windows DPAPI binds the portal credential to the signed-in Windows user.
public static class LocalSecret
{
    [StructLayout(LayoutKind.Sequential)]private struct Blob { public int Length; public IntPtr Data; }
    public static byte[] Protect(byte[] bytes)=>Convert(bytes,true);
    public static byte[] Unprotect(byte[] bytes)=>Convert(bytes,false);
    private static byte[] Convert(byte[] bytes,bool encrypt)
    {
        var input=new Blob{Length=bytes.Length,Data=Marshal.AllocHGlobal(bytes.Length)}; Marshal.Copy(bytes,0,input.Data,bytes.Length);Blob output=default;
        try{var ok=encrypt?CryptProtectData(ref input,null,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,1,out output):CryptUnprotectData(ref input,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,1,out output);if(!ok)throw new System.ComponentModel.Win32Exception();var result=new byte[output.Length];Marshal.Copy(output.Data,result,0,result.Length);return result;}
        finally{Marshal.FreeHGlobal(input.Data);if(output.Data!=IntPtr.Zero)LocalFree(output.Data);}
    }
    [DllImport("crypt32",CharSet=CharSet.Unicode,SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool CryptProtectData(ref Blob input,string? description,IntPtr entropy,IntPtr reserved,IntPtr prompt,int flags,out Blob output);
    [DllImport("crypt32",CharSet=CharSet.Unicode,SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool CryptUnprotectData(ref Blob input,IntPtr description,IntPtr entropy,IntPtr reserved,IntPtr prompt,int flags,out Blob output);
    [DllImport("kernel32")]private static extern IntPtr LocalFree(IntPtr memory);
}
