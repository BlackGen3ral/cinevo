namespace Cinevo;
public sealed record VisualStyle(string Covers="medium",int Glow=65,int ClickVolume=30,string Density="comfortable",int ImportCoverWidth=0,string Accent="indigo",
    int MusicVolume=14, bool MusicMuted=false, bool LightMode=false)
{
 public bool Valid()=>Covers is "small" or "medium" or "large"&&Glow is >=0 and <=100&&ClickVolume is >=0 and <=100&&Density is "compact" or "comfortable" or "spacious"&&(ImportCoverWidth==0||ImportCoverWidth is >=124 and <=280)
    && MusicVolume is >=0 and <=100 && Accent is "indigo" or "blue" or "violet" or "teal" or "amber" or "rose";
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
        string Genre, string MediaType, int? Season, int? Episode, string Source, string Catalog, bool Online, List<string> Cast,
        string TmdbUrl, int ImportPriority, DateTime Added)
    {
        internal static Entry Capture(Movie movie) => new(movie, movie.Title, movie.OriginalTitle, movie.SeriesTitle, movie.Year,
            movie.Genre, movie.MediaType, movie.Season, movie.Episode, movie.SourceUrl, movie.ImportedFrom, movie.IsOnline, movie.CastNames, movie.TmdbUrl,
            (movie.PortalId.Length > 0 ? 8 : 0) + (movie.Path.Length > 0 || movie.StreamUrl.Length > 0 ? 4 : 0) +
            (!movie.ImportedOnly ? 2 : 0) + (movie.Cover.Length > 0 || movie.PortalCoverUrl.Length > 0 ? 1 : 0), movie.Added);

        internal ImportedTitle Kind() => ImportedTitle.Describe(new Movie
        {
            Title = Title, SeriesTitle = SeriesTitle, MediaType = MediaType, Season = Season, Episode = Episode, SourceUrl = Source, TmdbUrl = TmdbUrl
        });

        internal string Site => SiteName(Catalog.Length > 0 ? Catalog : Source);
    }

    internal sealed record SiteCount(string Name, int Count);
    internal readonly record struct FilmEntry(Entry Source, int? TmdbId, (string Title, string Year)? Title,
        (string Title, string Year)? Original, int Priority)
    {
        internal static FilmEntry Capture(Entry entry, int? matchedId = null)
        {
            var route = TmdbClient.RouteFromUrl(entry.TmdbUrl) ?? TmdbClient.RouteFromUrl(entry.Source);
            var id = route?.StartsWith("movie/", StringComparison.Ordinal) == true && int.TryParse(route.AsSpan(6), out var parsed)
                ? parsed : matchedId;
            var key = ImportedTitle.FilmKey(entry.Title, entry.Year);
            var original = key.HasValue && !string.IsNullOrEmpty(entry.OriginalTitle)
                ? ImportedTitle.FilmKey(entry.OriginalTitle, key.Value.Year) : null;
            return new(entry, id, key, original, entry.ImportPriority);
        }
    }

    internal static Dictionary<Movie, object> FilmKeys(FilmEntry[] films)
    {
        var originalTitles = films.Where(film => film.Title.HasValue && film.Original.HasValue && film.Title != film.Original)
            .ToLookup(film => film.Title!.Value, film => film.Original!.Value);
        var canonical = films.Select(film =>
        {
            if (film.Title is not {} title) return (Film: film, Key: film.Original);
            var originals = originalTitles[title].Distinct().Take(2).ToArray();
            return (Film: film, Key: originals.Length == 1 ? originals[0] : film.Original ?? title);
        }).ToArray();
        var links = canonical.Where(row => row.Key.HasValue && row.Film.TmdbId.HasValue)
            .ToLookup(row => row.Key!.Value, row => row.Film.TmdbId!.Value);
        return canonical.ToDictionary(row => row.Film.Source.Movie, row =>
        {
            if (row.Film.TmdbId is int known) return (object)known;
            if (row.Key is not {} key) return row.Film.Source.Movie;
            var ids = links[key].Distinct().Take(2).ToArray();
            return ids.Length == 1 ? (object)ids[0] : key;
        });
    }

    internal static Movie[] UniqueFilms(FilmEntry[] films)
    {
        var keys = FilmKeys(films);
        return films.GroupBy(film => keys[film.Source.Movie]).Select(group => group.MaxBy(film => film.Priority).Source.Movie).ToArray();
    }
    internal sealed record Result(Movie[] Films, Movie[] Series, Movie[] Episodes, string[] People, SiteCount[] Sites,
        int FilmCount, int SeriesCount, Movie[] Timeline, int TimelineCount)
    {
        internal bool HasTitles => Films.Length > 0 || Series.Length > 0 || Episodes.Length > 0 || Timeline.Length > 0;
    }

    internal sealed class StudioIndex(IEnumerable<TmdbClient.StudioTitle> titles)
    {
        private readonly HashSet<(string Type, int Id)> ids = titles.Select(title => (title.MediaType, title.Id)).ToHashSet();
        private readonly ILookup<(string Type, string Name), TmdbClient.StudioTitle> names = titles
            .SelectMany(title => TitleKeys(title).Select(name => (Key: (title.MediaType, name), Title: title)))
            .ToLookup(row => row.Key, row => row.Title);

        internal bool HasSeries => ids.Any(id => id.Type == "series");

        internal int? Identify(Entry entry, ImportedTitle? series = null)
        {
            var mediaType = series == null ? "movie" : "series";
            if ((TmdbClient.RouteFromUrl(entry.TmdbUrl) ?? TmdbClient.RouteFromUrl(entry.Source)) is { } route)
            {
                var parts = route.Split('/');
                return parts[0] == (series == null ? "movie" : "tv") && int.TryParse(parts[1], out var id) && ids.Contains((mediaType, id))
                    ? id : null;
            }

            if (series != null)
            {
                var parsedName = ImportedTitle.FilmKey(series.Series, "");
                var year = entry.Year.Length == 4 ? entry.Year : parsedName?.Year ?? "";
                var name = parsedName?.Title ?? series.Series;
                var alternateSeasonYear = series.Season > 1 || series.Episode.HasValue;
                return MatchTitle(name, year, mediaType, alternateSeasonYear) ??
                    MatchTitle(entry.OriginalTitle ?? "", year, mediaType, alternateSeasonYear);
            }

            var parsed = Scanner.Parse(entry.Title.Replace('/', ' ').Replace('\\', ' ') + ".mkv");
            var filmYear = entry.Year.Length == 4 ? entry.Year : parsed.Year;
            var filmName = ImportedTitle.FilmKey(entry.Title, filmYear)?.Title ?? parsed.Title;
            var exact = MatchTitle(entry.Title, filmYear, mediaType) ?? MatchTitle(entry.OriginalTitle ?? "", filmYear, mediaType) ??
                (filmName != entry.Title ? MatchTitle(filmName, filmYear, mediaType) : null);
            if (exact.HasValue) return exact;
            var alternate = TmdbClient.TitleWithoutFranchiseNumber(parsed.Title);
            return alternate != parsed.Title ? MatchTitle(alternate, filmYear, mediaType) : null;
        }

        private static IEnumerable<string> TitleKeys(TmdbClient.StudioTitle title)
        {
            yield return StudioName(title.Title);
            var original = StudioName(title.OriginalTitle);
            yield return original;
            var separator = title.Title.IndexOf(':');
            if (separator > 0 && original.Length > 0 && StudioName(title.Title[(separator + 1)..]) == original)
                yield return StudioName(title.Title[..separator]);
        }

        private static string StudioName(string title)
        {
            var name = CoverService.Normalize(title).Replace("s h i e l d", "shield", StringComparison.Ordinal);
            if (name.StartsWith("marvel s ", StringComparison.Ordinal)) name = name[9..];
            else if (name.StartsWith("marvel ", StringComparison.Ordinal)) name = name[7..];
            if (name.EndsWith(" da marvel", StringComparison.Ordinal)) name = name[..^10];
            var space = name.IndexOf(' ');
            return space > 0 && name[..space] is "o" or "a" or "os" or "as" or "the" ? name[(space + 1)..] : name;
        }

        private int? MatchTitle(string title, string year, string type, bool allowOtherYear = false)
        {
            var name = StudioName(title);
            if (name.Length == 0) return null;
            var candidates = names[(type, name)];
            var matching = candidates.Where(candidate => year.Length == 0 || candidate.Year == year)
                .Select(candidate => candidate.Id).Distinct().Take(2).ToArray();
            if (matching.Length == 1) return matching[0];
            if (!allowOtherYear || matching.Length > 0) return null;
            var alternatives = candidates.Select(candidate => candidate.Id).Distinct().Take(2).ToArray();
            return alternatives.Length == 1 ? alternatives[0] : null;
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
        IReadOnlyList<TmdbClient.SearchAlias> aliases, CancellationToken token, StudioIndex? studio = null, int offset = 0, int filmLimit = 60,
        bool chronological = false)
    {
        var sites = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var translated = aliases.Select(alias => (Name: CoverService.Normalize(alias.Title), Alias: alias)).ToArray();
        var matches = new List<(Entry Entry, ImportedTitle Kind, int Rank, int? TmdbId)>();
        var people = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchStudioSeries = studio?.HasSeries == true && type != "movie";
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
                var filmId = type == "series" ? null : studio.Identify(entry);
                if (filmId == null && !matchStudioSeries) continue;
                var titleKind = entry.Kind();
                if (titleKind.Type == "movie" && filmId.HasValue) matches.Add((entry, titleKind, 0, filmId));
                if (titleKind.Type == "series" && matchStudioSeries && studio.Identify(entry, titleKind) is int showId)
                    matches.Add((entry, titleKind, 0, showId));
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
                matches.Add((entry, kind, rank >= 0 ? rank : 3, null));
            foreach (var name in names)
                if (people.Count < 20) people.Add(name);
        }
        var ordered = matches.OrderBy(match => match.Rank).ThenBy(match => match.Entry.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var tv = ordered.Where(match => match.Kind.Type == "series").ToArray();
        var filmMatches = ordered.Where(match => match.Kind.Type != "series");
        var films = imports ? UniqueFilms(filmMatches.Select(match => FilmEntry.Capture(match.Entry, match.TmdbId)).ToArray()) :
            filmMatches.Select(match => match.Entry.Movie).ToArray();
        var shows = studio == null
            ? tv.DistinctBy(match => CoverService.Normalize(match.Kind.Series)).Select(match => match.Entry.Movie).ToArray()
            : tv.GroupBy(match => match.TmdbId).Select(group => group.MaxBy(match =>
                (match.Kind.Episode == null, match.Entry.ImportPriority, -(match.Kind.Season ?? 0))).Entry.Movie).ToArray();
        Movie[] timeline = [];
        if (chronological)
        {
            var positions = matches.ToDictionary(match => match.Entry.Movie, match => MarvelTimeline.Position(match.Kind.Type, match.TmdbId));
            timeline = films.Concat(shows).Where(movie => positions[movie].HasValue).OrderBy(movie => positions[movie]).ToArray();
        }
        return new(
            chronological ? [] : films.Skip(offset).Take(filmLimit).ToArray(),
            chronological ? [] : shows.Skip(studio == null ? 0 : offset).Take(studio == null ? 60 : filmLimit).ToArray(),
            studio == null ? tv.Where(match => match.Kind.Episode != null).Take(60).Select(match => match.Entry.Movie).ToArray() : [],
            people.ToArray(), sites.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => new SiteCount(pair.Key, pair.Value)).ToArray(), films.Length, shows.Length,
            timeline.Skip(offset).Take(filmLimit).ToArray(), timeline.Length);
    }
}
