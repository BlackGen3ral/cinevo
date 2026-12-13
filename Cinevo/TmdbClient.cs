using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cinevo;

internal sealed record ScheduledEpisode(int Number, string Name, string Date);
internal sealed record TmdbCredit(string Name, string Role);
internal sealed record TmdbDetails(string Url, string OriginalTitle, string Overview, double Score, int Votes,
    int Minutes, string[] Genres, string[] Directors, string[] Writers, string[] Creators, TmdbCredit[] Cast, string? TrailerId,
    string Title, string Year, string Poster, string Backdrop="", string[]? TrailerIds=null, ScheduledEpisode[]? Episodes=null);

internal sealed class TmdbClient : IDisposable
{
    internal static string CredentialPath => Path.Combine(Library.DataDirectory, "tmdb.dat");
    private readonly HttpClient http;
    private readonly string credential;
    private static readonly Uri Api = new("https://api.themoviedb.org/3/");
    private static readonly Regex Season = new(@"\s*[-–:]?\s*(?:(?<number>\d{1,2})\s*[ªºoa]?\s*temporada|temporada\s*(?<number>\d{1,2})|season\s*(?<number>\d{1,2}))\s*$", RegexOptions.IgnoreCase);

    public TmdbClient(string credential, HttpMessageHandler? handler = null)
    {
        this.credential = credential;
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = Api, Timeout = TimeSpan.FromSeconds(8)
        };
        if (credential.Length != 32) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
    }

    public static bool ValidCredential(string value) => Regex.IsMatch(value,
        @"\A(?:[0-9a-fA-F]{32}|[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,})\z") && value.Length <= 2048;

    public static string ReadCredential() => File.Exists(CredentialPath)
        ? System.Text.Encoding.UTF8.GetString(LocalSecret.Unprotect(File.ReadAllBytes(CredentialPath))) : "";

    public static void StoreCredential(string value)
    {
        Directory.CreateDirectory(Library.DataDirectory);
        var temp = CredentialPath + ".tmp";
        try
        {
            File.WriteAllBytes(temp, LocalSecret.Protect(System.Text.Encoding.UTF8.GetBytes(value)));
            File.Move(temp, CredentialPath, true);
        }
        finally { File.Delete(temp); }
    }

    public async Task VerifyAsync(CancellationToken token)
    {
        using var config = await GetAsync("configuration", token);
    }

    private async Task<JsonDocument> GetAsync(string route, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        if (credential.Length == 32) route += (route.Contains('?') ? "&" : "?") + "api_key=" + credential;
        using var response = await http.GetAsync(route, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidDataException("O TMDB recusou a credencial. Confira o token ou a chave em Configurar TMDB.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"O TMDB está indisponível no momento (HTTP {(int)response.StatusCode}).");
        return JsonDocument.Parse(await RemoteFiles.ReadBoundedAsync(response, 5 * 1024 * 1024, limit.Token));
    }

    public sealed record Person(int Id,string Name,string KnownFor);
    public sealed record Credit(string Route,string Title,string Year);
    public async Task<Person[]> PeopleAsync(string query,CancellationToken token){using var json=await GetAsync("search/person?language=pt-BR&include_adult=false&query="+Uri.EscapeDataString(query),token);return Items(json.RootElement,"results").Where(p=>Number(p,"id")>0).Take(20).Select(p=>new Person(Number(p,"id"),Text(p,"name"),string.Join(" · ",Items(p,"known_for").Select(c=>Text(c,"title").Length>0?Text(c,"title"):Text(c,"name"))))).ToArray();}
    public async Task<Credit[]> PersonCreditsAsync(int id,CancellationToken token){using var json=await GetAsync("person/"+id+"/combined_credits?language=pt-BR",token);return Items(json.RootElement,"cast").Where(c=>Text(c,"media_type") is "movie" or "tv").Select(c=>{var movie=Text(c,"media_type")=="movie";var date=Text(c,movie?"release_date":"first_air_date");return new Credit((movie?"movie/":"tv/")+Number(c,"id"),Text(c,movie?"title":"name"),date.Length>=4?date[..4]:"");}).ToArray();}

    internal sealed record SearchAlias(string Title, string Year, string MediaType, string OriginalTitle = "");
    internal sealed record StudioTitle(int Id, string Title, string OriginalTitle, string Year, string MediaType = "movie");
    internal sealed record StudioCatalog(StudioTitle[] Titles, bool Complete);

    internal async Task<StudioCatalog> StudioTitlesAsync(string companies, int[] collections, int[] classicFilms,
        string? tvCompanies, int? keyword, CancellationToken token)
    {
        using var slots = new SemaphoreSlim(4);

        async Task<JsonDocument> ReadAsync(string route)
        {
            await slots.WaitAsync(token).ConfigureAwait(false);
            try { return await GetAsync(route, token).ConfigureAwait(false); }
            finally { slots.Release(); }
        }

        static StudioTitle ReadTitle(JsonElement item, bool tv)
        {
            var date = Text(item, tv ? "first_air_date" : "release_date");
            var field = tv ? "name" : "title";
            return new(Number(item, "id"), Text(item, field), Text(item, "original_" + field),
                date.Length >= 4 ? date[..4] : "", tv ? "series" : "movie");
        }

        async Task<StudioTitle[]> Discover(bool tv, string filter, string value)
        {
            var endpoint = tv ? "discover/tv?include_null_first_air_dates=true" : "discover/movie?include_video=false";
            var route = endpoint + "&language=pt-BR&include_adult=false&" + filter + "=" + Uri.EscapeDataString(value);
            async Task<(int Pages, StudioTitle[] Titles)> ReadPage(int page)
            {
                using var json = await ReadAsync(route + "&page=" + page).ConfigureAwait(false);
                return (Math.Min(500, Number(json.RootElement, "total_pages")),
                    Items(json.RootElement, "results").Select(item => ReadTitle(item, tv)).ToArray());
            }

            var first = await ReadPage(1).ConfigureAwait(false);
            var results = new List<StudioTitle>(first.Titles);
            for (var next = 2; next <= first.Pages; next += 3)
            {
                var pages = await Task.WhenAll(Enumerable.Range(next, Math.Min(3, first.Pages - next + 1))
                    .Select(ReadPage)).ConfigureAwait(false);
                foreach (var page in pages) results.AddRange(page.Titles);
            }
            return results.ToArray();
        }

        async Task<StudioTitle[]> ReadCollection(int id)
        {
            using var json = await ReadAsync($"collection/{id}?language=pt-BR").ConfigureAwait(false);
            return Items(json.RootElement, "parts").Select(item => ReadTitle(item, false)).ToArray();
        }

        async Task<StudioTitle[]> ReadClassicFilm(int id)
        {
            using var json = await ReadAsync($"movie/{id}?language=pt-BR").ConfigureAwait(false);
            return [ReadTitle(json.RootElement, false)];
        }

        static async Task<StudioTitle[]?> KeepAvailable(Task<StudioTitle[]> lookup, CancellationToken token)
        {
            try { return await lookup.ConfigureAwait(false); }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
            { return null; }
        }

        var requests = new List<Task<StudioTitle[]>> { Discover(false, "with_companies", companies) };
        if (tvCompanies != null) requests.Add(Discover(true, "with_companies", tvCompanies));
        if (keyword is int tag)
        {
            requests.Add(Discover(false, "with_keywords", tag.ToString()));
            if (tvCompanies != null) requests.Add(Discover(true, "with_keywords", tag.ToString()));
        }
        requests.AddRange(collections.Select(ReadCollection));
        requests.AddRange(classicFilms.Select(ReadClassicFilm));
        var lists = await Task.WhenAll(requests.Select(lookup => KeepAvailable(lookup, token))).ConfigureAwait(false);
        return new(lists.SelectMany(titles => titles ?? []).Where(title => title.Id > 0)
            .DistinctBy(title => (title.MediaType, title.Id)).ToArray(), lists.All(list => list != null));
    }

    internal async Task<SearchAlias[]> SearchAliasesAsync(string query, CancellationToken token)
    {
        using var json = await GetAsync("search/multi?language=pt-BR&include_adult=false&query=" + Uri.EscapeDataString(query), token);
        var aliases = new List<SearchAlias>();
        var expected = CoverService.Normalize(query);
        foreach (var item in Items(json.RootElement, "results"))
        {
            var kind = Text(item, "media_type");
            if (kind is not ("movie" or "tv")) continue;
            var field = kind == "movie" ? "title" : "name";
            var name = Text(item, field);
            var originalTitle = Text(item, "original_" + field);
            var original = CoverService.Normalize(originalTitle);
            if (name.Length == 0 || CoverService.Normalize(name) == original ||
                !LibrarySearch.TitleStartsWith(original, expected)) continue;
            var date = Text(item, kind == "movie" ? "release_date" : "first_air_date");
            aliases.Add(new(name, date.Length >= 4 ? date[..4] : "", kind == "movie" ? "movie" : "series", originalTitle));
        }
        return aliases.Distinct().Take(15).ToArray();
    }

    public async Task<TmdbDetails?> LookupAsync(string title, string year, CancellationToken token, bool includeVideos = true, bool? seriesOnly = null)
    {
        var season = Season.Match(title);
        if (season.Success) title = title[..season.Index].Trim();
        if (CoverService.Normalize(title).Length == 0) return null;
        var result = await SearchTitleAsync(title, title, year, season, token, includeVideos, seriesOnly);
        // Some catalogs add a franchise number before the subtitle (e.g. Fallout).
        // Retry only that precise variation; keep the full subtitle and year checks.
        var alternate = TitleWithoutFranchiseNumber(title);
        return result ?? (alternate != title ? await SearchTitleAsync(alternate, alternate, year, season, token, includeVideos, seriesOnly) : null);
    }

    internal static string TitleWithoutFranchiseNumber(string title) =>
        Regex.Replace(title, @"(?<=\p{L})\s+[1-9][0-9]?\s*(?=[–—:\-]\s*\p{L})", " ");

    private async Task<TmdbDetails?> SearchTitleAsync(string query, string title, string year, Match season, CancellationToken token, bool includeVideos, bool? seriesOnly)
    {
        var route = await SearchTitleRouteAsync(query, title, year, season.Success, seriesOnly, token);
        if (route == null) return null;
        var seasonRoute = season.Success && int.TryParse(season.Groups["number"].Value, out var number) && number > 0
            ? $"{route}/season/{number}" : null;
        return await FetchDetailsAsync(route, seasonRoute, token, includeVideos);
    }

    private async Task<string?> SearchTitleRouteAsync(string query, string title, string year, bool season,
        bool? seriesOnly, CancellationToken token, bool rejectTies = false)
        => (await SearchTitleMatchAsync(query, title, year, season, seriesOnly, token, rejectTies).ConfigureAwait(false))?.Route;

    internal async Task<string> FindPosterAsync(string title, string year, bool series, CancellationToken token)
    {
        var match = await SearchTitleMatchAsync(title, title, year, false, series, token).ConfigureAwait(false);
        var alternate = TitleWithoutFranchiseNumber(title);
        if (match == null && alternate != title)
            match = await SearchTitleMatchAsync(alternate, alternate, year, false, series, token).ConfigureAwait(false);
        if (match is not { } found) return "";
        if (PosterUrl(found.Poster) != null) return found.Poster;
        using var details = await GetAsync(found.Route + "?language=pt-BR", token).ConfigureAwait(false);
        return Text(details.RootElement, "poster_path");
    }

    private async Task<(string Route, string Poster)?> SearchTitleMatchAsync(string query, string title, string year, bool season,
        bool? seriesOnly, CancellationToken token, bool rejectTies = false)
    {
        using var search = await GetAsync("search/multi?language=pt-BR&include_adult=false&query=" + Uri.EscapeDataString(query), token);
        var candidates = Items(search.RootElement, "results")
            .Select(item => (Item: item, Kind: Text(item, "media_type")))
            .Where(row => row.Kind is "movie" or "tv" && (!season || row.Kind == "tv"))
            .Where(row => seriesOnly == null || (row.Kind == "tv") == seriesOnly.Value)
            .Select(row => (row.Item, row.Kind, Score: MatchScore(row.Item, row.Kind, title, year, season)))
            .Where(row => row.Score > 0 && Number(row.Item, "id") > 0)
            .OrderByDescending(row => row.Score).ThenByDescending(row => Number(row.Item, "vote_count")).ToArray();
        if (candidates.Length == 0 || candidates.Length > 1 && candidates[0].Score == candidates[1].Score && (rejectTies || year.Length == 0))
            return null;

        var (_, kind, _) = candidates[0];
        var id = Number(candidates[0].Item, "id");
        return ($"{kind}/{id}", Text(candidates[0].Item, "poster_path"));
    }

    internal async Task<Dictionary<int, string>> EpisodeNamesAsync(string series, string year, int season,
        string? tmdbLink, CancellationToken token)
    {
        var linked = RouteFromUrl(tmdbLink ?? "");
        var route = linked?.StartsWith("tv/", StringComparison.Ordinal) == true
            ? string.Join('/', linked.Split('/').Take(2))
            : await SearchTitleRouteAsync(series, series, year, true, true, token, rejectTies: true);
        if (route == null) return [];
        using var details = await GetAsync($"{route}/season/{season}?language=pt-BR", token);
        return Items(details.RootElement, "episodes")
            .Select(item => (Number: Number(item, "episode_number"), Name: Text(item, "name").Trim()))
            .Where(item => item.Number > 0 && item.Name.Length is > 0 and <= 240)
            .GroupBy(item => item.Number).ToDictionary(group => group.Key, group => group.First().Name);
    }

    internal static string? RouteFromUrl(string value)
    {
        if (value.Length > 512 || !TrySiteUrl(value, out var url)) return null;
        var match = Regex.Match(url.AbsolutePath, @"\A/(movie|tv)/([1-9][0-9]{0,9})(?:-[^/]+)?(?:/season/([0-9]{1,3}))?/?\z");
        if (!match.Success || (match.Groups[1].Value == "movie" && match.Groups[3].Success)) return null;
        var route = $"{match.Groups[1].Value}/{match.Groups[2].Value}";
        return match.Groups[3].Success ? $"{route}/season/{int.Parse(match.Groups[3].Value)}" : route;
    }

    internal static bool IsSiteUrl(string value) => TrySiteUrl(value, out _);

    private static bool TrySiteUrl(string value, out Uri url)
    {
        if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var parsed) && parsed.Scheme == "https" &&
            parsed.IsDefaultPort && parsed.UserInfo.Length == 0 && parsed.IdnHost is "www.themoviedb.org" or "themoviedb.org")
        {
            url = parsed;
            return true;
        }
        url = null!;
        return false;
    }

    public Task<TmdbDetails> LookupLinkedAsync(string route, CancellationToken token, bool includeVideos = true)
    {
        var parts = route.Split('/');
        return FetchDetailsAsync($"{parts[0]}/{parts[1]}", parts.Length == 4 ? route : null, token, includeVideos);
    }

    private async Task<TmdbDetails> FetchDetailsAsync(string route, string? seasonRoute, CancellationToken token, bool includeVideos)
    {
        const string videosQuery = "&append_to_response=credits,videos&include_video_language=pt,en,null";
        using var details = await GetAsync(route + "?language=pt-BR" + (includeVideos ? videosQuery : ""), token);
        using var seasonDetails = seasonRoute == null ? null :
            await GetAsync(seasonRoute + "?language=pt-BR" + (includeVideos ? "&append_to_response=videos&include_video_language=pt,en,null" : ""), token);
        var root = details.RootElement;
        var selected = seasonDetails?.RootElement ?? root;
        var videos = Items(Property(selected, "videos"), "results").Select(v=>v.Clone()).ToList();
        if (includeVideos && !videos.Any(v=>Text(v,"site")=="YouTube"&&Text(v,"type")=="Trailer"&&MovieTrailer.IsVideoId(Text(v,"key"))))
        {
            try
            {
                var original=Text(root,"original_language");
                var languages="pt,en,null"+(Regex.IsMatch(original,@"\A[a-z]{2}\z")?","+original:"");
                using var fallback = await GetAsync((seasonRoute ?? route) + "/videos?language=en-US&include_video_language="+languages, token);
                videos.AddRange(Items(fallback.RootElement, "results").Select(v=>v.Clone()));
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is InvalidDataException or HttpRequestException or OperationCanceledException) { }
        }
        // A season may have no video of its own; use the identified series' video.
        if (seasonRoute != null && PickVideos(videos).Length == 0)
            videos.AddRange(Items(Property(root,"videos"),"results").Select(v=>v.Clone()));
        var trailers=includeVideos ? PickVideos(videos) : [];
        var trailer=trailers.FirstOrDefault();
        var credits = Property(root, "credits");
        var cast = Items(credits, "cast").Take(10)
            .Select(person => new TmdbCredit(Text(person, "name"), Text(person, "character"))).Where(person => person.Name.Length > 0).ToArray();
        var crew = Items(credits, "crew").ToArray();
        string[] Crew(params string[] jobs) => crew.Where(person => jobs.Contains(Text(person, "job")))
            .Select(person => Text(person, "name")).Where(name => name.Length > 0).Distinct().Take(8).ToArray();
        var duration = Number(root, "runtime");
        if (duration == 0 && Items(root, "episode_run_time").FirstOrDefault() is { ValueKind: JsonValueKind.Number } runtime)
            duration = runtime.GetInt32();
        var overview = Text(selected, "overview");
        if (overview.Length == 0) overview = Text(root, "overview");
        var movie = route.StartsWith("movie/", StringComparison.Ordinal);
        var title = Text(root, movie ? "title" : "name");
        if (title.Length == 0) title = Text(root, movie ? "original_title" : "original_name");
        if (seasonRoute != null) title += " Temporada " + seasonRoute.Split('/')[^1];
        var date = Text(selected, movie ? "release_date" : seasonRoute == null ? "first_air_date" : "air_date");
        var poster = Text(selected, "poster_path");
        if (poster.Length == 0) poster = Text(root, "poster_path");
        return new TmdbDetails($"https://www.themoviedb.org/{seasonRoute ?? route}?language=pt-BR",
            Text(root, route.StartsWith("movie/") ? "original_title" : "original_name"), overview,
            Property(selected, "vote_average") is { ValueKind: JsonValueKind.Number } score ? score.GetDouble() : 0,
            Number(selected, "vote_count"), duration, Items(root, "genres").Select(genre => Text(genre, "name")).ToArray(),
            Crew("Director"), Crew("Writer", "Screenplay", "Story"),
            Items(root, "created_by").Select(person => Text(person, "name")).Take(8).ToArray(), cast, trailer,
            title, date.Length >= 4 ? date[..4] : "", poster,Text(root,"backdrop_path"),trailers,
            Items(selected,"episodes").Select(ep => new ScheduledEpisode(Number(ep,"episode_number"),Text(ep,"name"),Text(ep,"air_date")))
                .Where(ep => ep.Number > 0).DistinctBy(ep => ep.Number).OrderBy(ep => ep.Number).ToArray());
    }

    internal static string? PosterUrl(string poster) => Regex.IsMatch(poster, @"\A/[A-Za-z0-9_-]+\.(?:jpg|png)\z")
        ? "https://image.tmdb.org/t/p/w780" + poster : null;

    public async Task<string> DownloadPosterAsync(string poster, string route, CancellationToken token)
    {
        var url = PosterUrl(poster);
        if (url == null) return "";
        var directory = Path.Combine(Library.DataDirectory, "covers");
        var path = Path.Combine(directory, "tmdb-" + route.Replace('/', '-') + "-" + poster[1..]);
        if (File.Exists(path)) return path;
        // Use a separate client so the TMDB API credential never goes to the image host.
        using var images = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var response = await images.GetAsync(url,
            HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode) return "";
        var bytes = await RemoteFiles.ReadBoundedAsync(response, 5 * 1024 * 1024, timeout.Token);
        if (!RemoteFiles.IsImage(bytes)) return "";
        Directory.CreateDirectory(directory);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, token);
            File.Move(temp, path, true);
            return path;
        }
        finally { File.Delete(temp); }
    }

    private static int MatchScore(JsonElement item, string kind, string title, string year, bool season)
    {
        var field = kind == "movie" ? "title" : "name";
        var expected = CoverService.Normalize(title);
        if (expected != CoverService.Normalize(Text(item, field)) && expected != CoverService.Normalize(Text(item, "original_" + field))) return 0;
        var date = Text(item, kind == "movie" ? "release_date" : "first_air_date");
        if (year.Length != 4) return 2;
        if (date.StartsWith(year + "-", StringComparison.Ordinal)) return 3;
        return season || date.Length == 0 ? 1 : 0;
    }

    internal static string? SelectTrailer(JsonElement details) => PickVideos(Items(Property(details, "videos"), "results")).FirstOrDefault();

    private static string[] PickVideos(IEnumerable<JsonElement> videos) => videos
        .Where(video => Text(video, "site") == "YouTube" && Text(video, "type") is "Trailer" or "Teaser" && MovieTrailer.IsVideoId(Text(video, "key")))
        .OrderByDescending(video => Text(video,"type")=="Trailer")
        .ThenByDescending(video => Text(video, "iso_639_1") == "pt" && Text(video, "iso_3166_1") == "BR")
        .ThenByDescending(video => Text(video,"iso_639_1")=="pt")
        .ThenByDescending(video => Property(video, "official").ValueKind == JsonValueKind.True)
        .Select(video => Text(video, "key")).Distinct().Take(6).ToArray();

    private static JsonElement Property(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) ? value : default;
    private static IEnumerable<JsonElement> Items(JsonElement data, string name) =>
        Property(data, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : [];
    private static string Text(JsonElement data, string name) =>
        Property(data, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() ?? "" : "";
    private static int Number(JsonElement data, string name) =>
        Property(data, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var n) ? n : 0;
    public void Dispose() => http.Dispose();
}
