using System.Text.RegularExpressions;

namespace Cinevo;

public sealed class ImportCheckpoint
{
    public string Root { get; set; } = "";
    public string Next { get; set; } = "";
    public int Count { get; set; }
    public int Total { get; set; }
    public int Pages { get; set; }
    public int TotalPages { get; set; }
    public bool Managed { get; set; }
    public bool Paused { get; set; }
    public bool Failed { get; set; }
    public int Failures { get; set; }
    public DateTime RetryAfterUtc { get; set; }
    public string Message { get; set; } = "";
    public HashSet<string> Visited { get; set; } = new(StringComparer.Ordinal);
    public bool SyncNeeded { get; set; }
    public DateTime Updated { get; set; } = DateTime.UtcNow;

    internal bool CanRun(DateTime now) => Managed && !Paused && !Failed && Next.Length > 0 && RetryAfterUtc <= now;

    internal void Retry(string message, DateTime now)
    {
        Failures = Math.Min(Failures + 1, 6);
        RetryAfterUtc = now.AddSeconds(Math.Min(300, 15 * (1 << (Failures - 1))));
        Message = message;
        Updated = now;
    }

    internal void ApplyBatch(string address, PortalImportBatch batch, DateTime now)
    {
        Count += batch.Count;
        var firstPage = CatalogWatch.PageNumber(address);
        var nextPage = CatalogWatch.PageNumber(batch.Next);
        var pageCount = batch.Pages > 0 ? batch.Pages :
            firstPage > 0 && nextPage > firstPage ? nextPage - firstPage : batch.Count > 0 ? 1 : 0;
        Pages += pageCount;
        if (batch.Total > 0) Total = batch.Total;
        if (batch.TotalPages > 0) TotalPages = batch.TotalPages;
        SyncNeeded |= !batch.Local && batch.Count > 0;
        Updated = now;
        var next = batch.Next.Length > 0 ? CatalogWatch.NormalizeImportAddress(batch.Next) : "";
        if (batch.Partial.Length > 0 && next.Length == 0 && batch.Count == 0) next = address;
        if (pageCount > 0) Visited.Add(address);
        if (next.Length > 0 && (!RemoteFiles.IsPublicHttps(next) || Visited.Contains(next)))
        {
            Failed = true;
            Message = "A origem repetiu uma página ou retornou uma continuação inválida.";
            return;
        }
        Next = next;
        if (batch.Partial.Length > 0 && Next.Length > 0)
        {
            if (pageCount > 0) Failures = 0;
            Retry(batch.Partial, now);
            return;
        }
        Failures = 0;
        RetryAfterUtc = default;
        Message = batch.Partial.Length > 0 ? batch.Partial : batch.Message;
    }
}

public sealed class CatalogSource
{
    public bool LocalImport { get; set; }
    public string Address { get; set; } = "";
    public string Next { get; set; } = "";
    public DateTime LastCompletedUtc { get; set; }
    public DateTime LastHeadCheckUtc { get; set; }
    public DateTime RetryAfterUtc { get; set; }
    public HashSet<string> Visited { get; set; } = [];
    public int ImportRevision { get; set; }
}

public static class CatalogWatch
{
    private static readonly TimeSpan HeadInterval = TimeSpan.FromMinutes(30);
    private const int AutomaticBatchLimit = 4;

    internal static int PageNumber(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return 0;
        var query = Regex.Match(uri.Query, @"[?&](?:page|paged)=(\d+)(?:&|$)", RegexOptions.IgnoreCase);
        var path = Regex.Match(uri.AbsolutePath, @"/(?:page|pagina)/(\d+)/?$", RegexOptions.IgnoreCase);
        return int.TryParse((query.Success ? query : path).Groups[1].Value, out var number) && number > 0
            ? number : uri.AbsolutePath == "/" ? 1 : 0;
    }

    public static string NormalizeImportAddress(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            !uri.AbsolutePath.TrimEnd('/').EndsWith("/wp-json/wp/v2/posts", StringComparison.Ordinal)) return address;
        var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        var unique = parts.GroupBy(part => part.Split('=', 2)[0], StringComparer.Ordinal).Select(group => group.Last());
        return new UriBuilder(uri) { Query = string.Join("&", unique) }.Uri.AbsoluteUri;
    }

    public static CatalogSource? Register(Library library, string address)
    {
        if (!RemoteFiles.IsPublicHttps(address) || TmdbClient.IsSiteUrl(address)) return null;
        address = new UriBuilder(address) { Fragment = "" }.Uri.AbsoluteUri;
        var source = library.CatalogSources.FirstOrDefault(item => item.Address == address);
        if (source != null) return source;
        source = new CatalogSource { Address = address, ImportRevision = 2 };
        library.CatalogSources.Add(source);
        return source;
    }

    public static void Discover(Library library)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var movie in library.Movies.Where(movie => movie.PortalId.Length > 0 &&
            movie.ImportedFrom.Length > 0 && movie.ImportedFrom != movie.SourceUrl))
        {
            if (!seen.Add(movie.ImportedFrom) || !RemoteFiles.IsPublicHttps(movie.ImportedFrom)) continue;
            var url = new UriBuilder(movie.ImportedFrom) { Fragment = "" };
            url.Path = Regex.Replace(url.Path, @"/page/\d+/?$", "/", RegexOptions.IgnoreCase);
            url.Query = string.Join("&", url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(part => !Regex.IsMatch(part, @"^(?:page|paged)=\d+$", RegexOptions.IgnoreCase)));
            Register(library, url.Uri.AbsoluteUri);
        }
        foreach (var source in library.CatalogSources.Where(source => source.ImportRevision < 2))
        {
            source.Next = "";
            source.Visited.Clear();
            source.LastCompletedUtc = source.LastHeadCheckUtc = source.RetryAfterUtc = default;
            source.ImportRevision = 2;
        }
    }

    public static bool IsDue(CatalogSource source, DateTime now) => source.RetryAfterUtc <= now &&
        (source.Next.Length > 0 ||
         now - (source.LastHeadCheckUtc > source.LastCompletedUtc ? source.LastHeadCheckUtc : source.LastCompletedUtc) >= HeadInterval);

    public static async Task<PortalImportBatch> AdvanceAsync(CatalogSource source,
        Func<string, bool, CancellationToken, Task<PortalImportBatch>> fetch, DateTime now, CancellationToken token)
    {
        var checkHead = source.Next.Length > 0 && now - source.LastHeadCheckUtc >= HeadInterval;
        var continuation = source.Next.Length > 0 && !checkHead;
        var address = continuation ? source.Next : source.Address;
        var batch = await fetch(address, continuation, token);
        token.ThrowIfCancellationRequested();
        if (batch.Partial.Length > 0)
        {
            if (!checkHead && batch.Count > 0 && RemoteFiles.IsPublicHttps(batch.Next) &&
                !source.Visited.Contains(batch.Next) && source.Visited.Count < AutomaticBatchLimit - 1)
            {
                source.Visited.Add(address);
                source.Next = batch.Next;
            }
            source.RetryAfterUtc = now.AddMinutes(5);
            return batch;
        }
        if (!continuation) source.LastHeadCheckUtc = now;
        source.RetryAfterUtc = default;
        // Manual imports have separate checkpoints. Background scans stop as soon
        // as we reach existing titles, even after a long time away from the app.
        if (checkHead) return batch;
        source.Visited.Add(address);
        var next = batch.Next;
        if (batch.Count == 0 || batch.Changed < batch.Count || source.Visited.Count >= AutomaticBatchLimit ||
            !RemoteFiles.IsPublicHttps(next) || source.Visited.Contains(next)) next = "";
        source.Next = next;
        if (next.Length == 0)
        {
            source.LastCompletedUtc = now;
            source.Visited.Clear();
        }
        return batch;
    }
}
