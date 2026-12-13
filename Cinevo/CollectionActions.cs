using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cinevo;

public partial class MainWindow
{
    // Only saved files participate. Keep remakes, conflicting TMDB IDs and
    // titles lacking a reliable year separate.
    private static object EditionKey(Movie movie)
    {
        if (movie.ImportedOnly || movie.Path.Length == 0 || ImportedTitle.Describe(movie).Type != "movie") return movie;
        var key = ImportedTitle.FilmKey(movie.Title,movie.Year);
        return key.HasValue ? key.Value : movie;
    }

    private static IEnumerable<IGrouping<object,Movie>> EditionGroups(IEnumerable<Movie> movies)
    {
        foreach (var group in movies.GroupBy(EditionKey))
        {
            if (group.Count() > 1 && group.Select(m=>TmdbClient.RouteFromUrl(m.TmdbUrl))
                .Where(route=>route != null).Distinct().Skip(1).Any())
            {
                foreach (var subgroup in group.GroupBy(m=>(object?)TmdbClient.RouteFromUrl(m.TmdbUrl) ?? m)) yield return subgroup;
            }
            else yield return group;
        }
    }

    private static IEnumerable<Movie> CollapseEditions(IEnumerable<Movie> movies) =>
        EditionGroups(movies).Select(group=>group.Count()==1 ? group.First() :
            group.OrderByDescending(m=>m.HasLocalFile).ThenByDescending(m=>m.ResumeMilliseconds > 1000 && !m.Watched)
                .ThenByDescending(m=>m.Cover.Length>0).First());

    private object Editions(string? id)
    {
        if (!webMovies.TryGetValue(id ?? "",out var selected) || !library.Movies.Contains(selected) ||
            EditionKey(selected) is Movie) return Array.Empty<object>();
        var key = EditionKey(selected);
        var matches = library.Movies.Where(m => !m.ImportedOnly && key.Equals(EditionKey(m)));
        var group = EditionGroups(matches).First(g => g.Contains(selected));
        return group.Select(m => new {
            movie=WebMovie(m), folder=Path.GetDirectoryName(m.Path), file=Path.GetFileName(m.Path), m.Bytes,
            audio=m.Language.Length > 0 ? m.Language : Regex.Match(m.Title + " " + Path.GetFileName(m.Path),
                @"\b(dual(?:[ .-][aá]udio)?|dublado|legendado)\b",RegexOptions.IgnoreCase).Value
        }).ToArray();
    }

    private object SmartRows(List<Movie> saved,string profile)
    {
        var space = Space(profile);
        var rows = new List<object>();
        foreach (var row in space.Layout())
        {
            if (!row.Visible || !space.Shelves.TryGetValue(row.Id,out var shelf)) continue;
            var matches = shelf.Filter.Apply(saved).Where(m =>
                (!shelf.Unwatched || !Viewers.Get(m,profile,library.ActiveViewer).Watched) &&
                (!shelf.MoviesOnly || ImportedTitle.Describe(m).Type=="movie") && (!shelf.Local || m.HasLocalFile));
            var items = CollapseEditions(matches.OrderByDescending(m=>m.Added))
                .DistinctBy(m=>ImportedTitle.Describe(m).Type=="series" ? (object)SeriesCenter.Key(m) : m)
                .Take(24).Select(WebMovie).ToArray();
            rows.Add(new {row.Id,shelf.Name,items,shelf});
        }
        return rows;
    }

    private record BatchRequest(string[] Ids,string Action,string? Collection,bool GroupVersions);
    private object Batch(WebAction command)
    {
        var request = JsonSerializer.Deserialize<BatchRequest>(command.Address ?? "",JsonSerializerOptions.Web);
        if (command.Id != library.ActiveViewer || request?.Ids is not {Length:>0 and <=100} ||
            request.Action is not ("watched" or "collection" or "remove" or "preview"))
            throw new InvalidDataException("Atualize a seleção neste perfil.");
        var selected = new HashSet<Movie>();
        var saved = library.Movies.Where(m=>!m.ImportedOnly).ToHashSet();
        foreach (var id in request.Ids)
        {
            if (id == null || !webMovies.TryGetValue(id,out var movie) || !saved.Contains(movie))
                throw new InvalidDataException("Um dos títulos saiu da biblioteca. Atualize a seleção.");
            if (ImportedTitle.Describe(movie).Type=="series")
                selected.UnionWith(SeriesCenter.Episodes(movie,saved));
            else selected.Add(movie);
        }
        if (request.GroupVersions)
        {
            foreach (var group in EditionGroups(saved))
                if (group.Any(selected.Contains)) selected.UnionWith(group);
        }
        var name = request.Collection?.Trim();
        if (request.Action=="collection" && name?.Length is not (>=1 and <=60))
            throw new InvalidDataException("Informe o nome da coleção.");
        if (request.Action=="preview") return new {count=selected.Count};
        if (changingPlayback || desktopPlayback != null || managingDownloadedFiles.Count>0 || scan != null)
            throw new InvalidDataException("Aguarde a operação atual ou feche o player.");
        var original = library.Movies;
        var ignored = library.RemovedPaths;
        var previous = selected.Select(m=>(Movie:m,m.ImportedOnly,m.Collections,m.Watched,m.ResumeMilliseconds,
            View:m.Viewers.GetValueOrDefault(library.ActiveViewer))).ToArray();
        try
        {
            if (request.Action=="remove")
            {
                library.RemovedPaths = new(ignored,StringComparer.OrdinalIgnoreCase);
                library.Movies = original.Where(m=>!selected.Contains(m) || m.IsOnline).ToList();
            }
            foreach (var movie in selected)
            {
                switch (request.Action)
                {
                    case "collection":
                        if (!movie.Collections.Contains(name!,StringComparer.OrdinalIgnoreCase))
                            movie.Collections = [..movie.Collections,name!];
                        break;
                    case "watched":
                        movie.Watched = true;
                        movie.ResumeMilliseconds = 0;
                        break;
                    case "remove":
                        if (movie.Path.Length>0) library.RemovedPaths.Add(movie.Path);
                        if (movie.IsOnline) movie.ImportedOnly=true;
                        break;
                }
            }
            library.Save();
        }
        catch
        {
            library.Movies = original;
            library.RemovedPaths = ignored;
            foreach (var item in previous)
            {
                item.Movie.ImportedOnly=item.ImportedOnly;
                item.Movie.Collections=item.Collections;
                item.Movie.Watched=item.Watched;
                item.Movie.ResumeMilliseconds=item.ResumeMilliseconds;
                if (item.View != null) item.Movie.Viewers[library.ActiveViewer]=item.View;
                else item.Movie.Viewers.Remove(library.ActiveViewer);
            }
            throw;
        }
        Refresh();
        return new {count=selected.Count};
    }
}
