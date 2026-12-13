using System.IO;
using System.Text.RegularExpressions;

namespace Cinevo;

public sealed record HomeRow(string Id, bool Visible = true);
public sealed record SeriesPreferences(string Audio = "", string Subtitle = "", Dictionary<int,long>? IntroEnds = null);
public sealed record PersonalSpace
{
    internal record Shelf(string Name, SmartFilter Filter, bool Unwatched, bool Local, bool MoviesOnly);
    [System.Text.Json.Serialization.JsonInclude]
    internal Dictionary<string,Shelf> Shelves { get; init; } = new()
    {
        ["tonight"] = new("Para ver hoje",new(MaxMinutes:100),true,true,true)
    };
    public HomeRow[] Rows { get; init; } = [new("returning"), new("next-episodes"), new("watchlist"), new("recent-downloads"), new("favorites")];
    internal HomeRow[] Layout() => Rows.Concat(Shelves.Keys.Where(id => !Rows.Any(row => row.Id == id))
        .Select(id => new HomeRow(id))).ToArray();
    public List<string> Watchlist { get; init; } = [];
    public Dictionary<string,SeriesPreferences> Series { get; init; } = [];
    public Dictionary<string,string> Keys { get; init; } = new()
    {
        ["toggle"]="Space", ["back"]="ArrowLeft", ["forward"]="ArrowRight",
        ["fullscreen"]="KeyF", ["mute"]="KeyM", ["intro"]="KeyI"
    };

    public bool Contains(Movie movie) => movie.HistoryId is {} id && Watchlist.Contains(id);
    public IEnumerable<Movie> OrderedMovies(IEnumerable<Movie> movies)
    {
        if (Watchlist.Count == 0) yield break;
        var indexed = new Dictionary<string,Movie>();
        foreach (var movie in movies)
            if (movie.HistoryId is {} key) indexed.TryAdd(key, movie);
        foreach (var key in Watchlist)
            if (indexed.TryGetValue(key, out var movie)) yield return movie;
    }

    public static bool ValidKeys(Dictionary<string,string> keys)
    {
        var defaults = new PersonalSpace().Keys;
        return keys.Count == defaults.Count && defaults.Keys.All(keys.ContainsKey) &&
            keys.Values.Distinct().Count() == keys.Count && keys.Values.All(key => key != null &&
                Regex.IsMatch(key, @"^(Space|Arrow(Left|Right|Up|Down)|Key[A-Z]|Digit[0-9])$"));
    }
}

internal record VideoLink(string Source, string Target, long Bytes);
internal static class VideoRelinker
{
    public static (VideoLink[] Links, int Missing, int Errors) Find(
        (string Path,long Bytes)[] catalog, string directory, CancellationToken token)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var known = catalog.ToLookup(m => m.Path, comparer);
        var missing = catalog.Where(m => Path.IsPathFullyQualified(m.Path) && !File.Exists(m.Path))
            .DistinctBy(m => m.Path, comparer).ToArray();
        if (missing.Length == 0) return ([],0,0);
        var scan = Scanner.Scan([directory],token);
        static string Key(string path,long bytes) => bytes + "|" + Path.GetFileName(path);
        var available = scan.Movies.Where(m => m.Bytes > 0 && !known.Contains(m.Path))
            .ToLookup(m => Key(m.Path,m.Bytes), comparer);
        var links = new List<VideoLink>();
        foreach (var group in missing.GroupBy(m => Key(m.Path,m.Bytes), comparer))
        {
            var matches = available[group.Key];
            if (group.Count() != 1 || matches.Count() != 1) continue;
            var source = group.First();
            if (known[source.Path].Any(m => m.Bytes != source.Bytes)) continue;
            links.Add(new(source.Path,matches.First().Path,source.Bytes));
        }
        return (links.ToArray(),missing.Length,scan.Errors.Count);
    }
}

internal static class SeriesLanguage
{
    public static string Identify(string? code, string name)
    {
        var tag = code?.ToLowerInvariant().Split('-', '_')[0];
        if (tag is "pt" or "por") return "por";
        if (tag is "en" or "eng") return "eng";
        if (tag is "es" or "spa") return "spa";
        if (tag is "fr" or "fra" or "fre") return "fra";
        if (tag is "de" or "deu" or "ger") return "deu";
        if (tag is "ja" or "jpn") return "jpn";
        if (tag is "it" or "ita") return "ita";
        if (tag is "ko" or "kor") return "kor";
        if (tag is { Length: 2 or 3 } && tag is not ("und" or "mul" or "zxx")) return tag;
        var label = CoverService.Normalize(name).ToLowerInvariant();
        foreach (var (pattern,language) in Labels)
            if (Regex.IsMatch(label, @"\b(" + pattern + @")\b")) return language;
        return "";
    }

    private static readonly (string Pattern,string Language)[] Labels = [
        ("portugues|portuguese|pt br|ptbr|por","por"), ("ingles|english|eng","eng"),
        ("espanhol|espanol|spanish|spa","spa"), ("frances|french|fra","fra"),
        ("alemao|german|deu","deu"), ("japones|japanese|jpn","jpn"),
        ("italiano|italian|ita","ita"), ("coreano|korean|kor","kor") ];
}
