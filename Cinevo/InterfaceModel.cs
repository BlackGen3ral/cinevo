namespace Cinevo;
public sealed record VisualStyle(string Covers="medium",int Glow=65,int ClickVolume=30,string Density="comfortable",int ImportCoverWidth=0,string Accent="indigo")
{
 public bool Valid()=>Covers is "small" or "medium" or "large"&&Glow is >=0 and <=100&&ClickVolume is >=0 and <=100&&Density is "compact" or "comfortable" or "spacious"&&(ImportCoverWidth==0||ImportCoverWidth is >=124 and <=280)
    && Accent is "indigo" or "blue" or "violet" or "teal" or "amber" or "rose";
}
internal sealed class TransferArtworkIndex
{
 internal sealed record Entry(Movie Source,string Title,string Year,string[] Hashes,bool Covered);
 private readonly Dictionary<string,Movie> hashes=new(StringComparer.OrdinalIgnoreCase);
 private readonly Dictionary<string,List<Entry>> titles=[];
 private static string Key(string title)=>CoverService.Normalize(Scanner.Parse(title+".mkv").Title);
 internal static Entry[] Capture(IEnumerable<Movie> movies)=>movies.Select(m=>new Entry(m,m.Title,m.Year,[..m.TorrentHashes],m.Cover.Length>0||m.PortalCoverUrl.Length>0)).ToArray();
 internal TransferArtworkIndex(IEnumerable<Movie> movies):this(Capture(movies)){}
 internal TransferArtworkIndex(IEnumerable<Entry> entries){foreach(var entry in entries){foreach(var hash in entry.Hashes)hashes.TryAdd(hash,entry.Source);var key=Key(entry.Title);if(key.Length==0)continue;if(!titles.TryGetValue(key,out var list))titles[key]=list=[];list.Add(entry);}}
 internal Movie? Find(string hash,string name){if(hashes.TryGetValue(hash,out var known))return known;var parsed=Scanner.Parse(name+".mkv");return titles.GetValueOrDefault(Key(name))?.Where(m=>parsed.Year.Length==0||m.Year==parsed.Year).OrderByDescending(m=>m.Covered).FirstOrDefault()?.Source;}
}
internal static class LibrarySearch
{
    internal readonly record struct Entry(Movie Movie, string Title, string? OriginalTitle, string SeriesTitle, string Year,
        string Genre, string MediaType, int? Season, int? Episode, string Source, string Catalog, bool Online, List<string> Cast, string TmdbUrl)
    {
        internal static Entry Capture(Movie movie) => new(movie, movie.Title, movie.OriginalTitle, movie.SeriesTitle, movie.Year,
            movie.Genre, movie.MediaType, movie.Season, movie.Episode, movie.SourceUrl, movie.ImportedFrom, movie.IsOnline, movie.CastNames, movie.TmdbUrl);

        internal ImportedTitle Kind() => ImportedTitle.Describe(new Movie
        {
            Title = Title, SeriesTitle = SeriesTitle, MediaType = MediaType, Season = Season, Episode = Episode, SourceUrl = Source
        });

        internal string Site => SiteName(Catalog.Length > 0 ? Catalog : Source);
    }

    internal sealed record SiteCount(string Name, int Count);
    internal sealed record Result(Movie[] Films, Movie[] Series, Movie[] Episodes, string[] People, SiteCount[] Sites, int FilmCount)
    {
        internal bool HasTitles => Films.Length > 0 || Series.Length > 0 || Episodes.Length > 0;
    }

    internal sealed class StudioIndex(IEnumerable<TmdbClient.StudioFilm> films)
    {
        private readonly HashSet<int> ids = films.Select(film => film.Id).ToHashSet();
        private readonly ILookup<string, TmdbClient.StudioFilm> titles = films
            .SelectMany(film => new[] { CoverService.Normalize(film.Title), CoverService.Normalize(film.OriginalTitle) }
                .Where(title => title.Length > 0).Distinct().Select(title => (Title: title, Film: film)))
            .ToLookup(row => row.Title, row => row.Film);

        internal bool Matches(Entry entry)
        {
            if (TmdbClient.RouteFromUrl(entry.TmdbUrl) is { } route)
                return route.StartsWith("movie/", StringComparison.Ordinal) && int.TryParse(route.AsSpan(6), out var id) && ids.Contains(id);

            var parsed = Scanner.Parse(entry.Title.Replace('/', ' ').Replace('\\', ' ') + ".mkv");
            var year = entry.Year.Length == 4 ? entry.Year : parsed.Year;
            return MatchTitle(entry.Title, year) || MatchTitle(entry.OriginalTitle ?? "", year) ||
                (parsed.Title != entry.Title && MatchTitle(parsed.Title, year));
        }

        private bool MatchTitle(string title, string year)
        {
            if (title.Length == 0) return false;
            var candidates = titles[CoverService.Normalize(title)];
            return year.Length > 0 ? candidates.Any(film => film.Year == year) : candidates.Take(2).Count() == 1;
        }
    }

    internal static string SiteName(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return "Origem desconhecida";
        return uri.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.IdnHost[4..] : uri.IdnHost;
    }

    internal static bool TitleStartsWith(string title, string name) =>
        name.Length > 0 && title.StartsWith(name, StringComparison.Ordinal) &&
        (title.Length == name.Length || title[name.Length] == ' ');

    internal static (Entry Entry, string Name)[] LearnOriginalTitles(Entry[] source, IReadOnlyList<TmdbClient.SearchAlias> aliases,
        CancellationToken token)
    {
        var names = aliases.Where(alias => alias.OriginalTitle.Length is > 0 and <= 240)
            .Select(alias => (Key: CoverService.Normalize(alias.Title), Alias: alias)).ToArray();
        var learned = new List<(Entry, string)>();
        foreach (var entry in source)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Online || !string.IsNullOrEmpty(entry.OriginalTitle)) continue;
            var title = CoverService.Normalize(entry.Title);
            var series = CoverService.Normalize(entry.SeriesTitle);
            var candidates = names.Where(name =>
                (entry.Year.Length == 0 || entry.Year == name.Alias.Year) &&
                (title == name.Key || series == name.Key ||
                 entry.Year.Length > 0 && TitleStartsWith(title, name.Key))).ToArray();
            if (candidates.Length == 0) continue;
            var kind = entry.Kind();
            var ranked = candidates.Where(name => name.Alias.MediaType == kind.Type)
                .GroupBy(name => name.Key.Length).OrderByDescending(group => group.Key).FirstOrDefault();
            var originals = ranked?.Select(name => name.Alias.OriginalTitle).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            if (originals is { Length: 1 }) learned.Add((entry, originals[0]));
        }
        return learned.ToArray();
    }

    internal static Result Find(Entry[] source, string normalizedQuery, bool imports, string site, string type,
        IReadOnlyList<TmdbClient.SearchAlias> aliases, CancellationToken token, StudioIndex? studio = null, int offset = 0)
    {
        var sites = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var translated = aliases.Select(alias => (Name: CoverService.Normalize(alias.Title), Alias: alias)).ToArray();
        var matches = new List<(Entry Entry, ImportedTitle Kind, int Rank)>();
        var people = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in source)
        {
            token.ThrowIfCancellationRequested();
            if (imports)
            {
                if (!entry.Online) continue;
                var host = entry.Site;
                sites[host] = sites.GetValueOrDefault(host) + 1;
                if (site.Length > 0 && !host.Equals(site, StringComparison.OrdinalIgnoreCase)) continue;
            }
            if (studio != null)
            {
                if (type == "series" || !studio.Matches(entry)) continue;
                var film = entry.Kind();
                if (film.Type == "movie") matches.Add((entry, film, 0));
                continue;
            }
            var title = CoverService.Normalize(entry.Title);
            var original = entry.OriginalTitle == null ? "" : CoverService.Normalize(entry.OriginalTitle);
            var series = CoverService.Normalize(entry.SeriesTitle);
            var rank = title == normalizedQuery || original == normalizedQuery || series == normalizedQuery ? 0 :
                TitleStartsWith(title, normalizedQuery) || TitleStartsWith(original, normalizedQuery) ? 1 :
                title.Contains(normalizedQuery, StringComparison.Ordinal) || original.Contains(normalizedQuery, StringComparison.Ordinal) ||
                series.Contains(normalizedQuery, StringComparison.Ordinal) || entry.Year == normalizedQuery ||
                CoverService.Normalize(entry.Genre).Contains(normalizedQuery, StringComparison.Ordinal) ? 2 : -1;
            var aliasKind = "";
            if (rank < 0)
            {
                foreach (var candidate in translated)
                {
                    if (entry.MediaType.Length > 0 && entry.MediaType != candidate.Alias.MediaType ||
                        entry.Year.Length > 0 && candidate.Alias.Year.Length > 0 && entry.Year != candidate.Alias.Year) continue;
                    if (!TitleStartsWith(title, candidate.Name) && !TitleStartsWith(series, candidate.Name)) continue;
                    aliasKind = candidate.Alias.MediaType;
                    break;
                }
            }
            var names = people.Count < 20 && entry.Cast.Count > 0 ? entry.Cast.Where(name => CoverService.Normalize(name)
                .Contains(normalizedQuery, StringComparison.Ordinal)).ToArray() : [];
            if (rank < 0 && aliasKind.Length == 0 && names.Length == 0) continue;
            var kind = entry.Kind();
            if (type.Length > 0 && kind.Type != type) continue;
            if (rank >= 0 || kind.Type == aliasKind)
                matches.Add((entry, kind, rank >= 0 ? rank : 3));
            foreach (var name in names)
                if (people.Count < 20) people.Add(name);
        }
        var ordered = matches.OrderBy(match => match.Rank).ThenBy(match => match.Entry.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var tv = ordered.Where(match => match.Kind.Type == "series").ToArray();
        var films = ordered.Where(match => match.Kind.Type != "series").ToArray();
        return new(
            films.Skip(offset).Take(60).Select(match => match.Entry.Movie).ToArray(),
            tv.DistinctBy(match => CoverService.Normalize(match.Kind.Series)).Take(60).Select(match => match.Entry.Movie).ToArray(),
            tv.Where(match => match.Kind.Episode != null).Take(60).Select(match => match.Entry.Movie).ToArray(),
            people.ToArray(), sites.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => new SiteCount(pair.Key, pair.Value)).ToArray(), films.Length);
    }
}
