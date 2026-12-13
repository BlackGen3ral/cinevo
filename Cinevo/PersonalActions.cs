using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Cinevo;

public partial class MainWindow
{
    private static readonly PersonalSpace DefaultSpace = new();
    private PersonalSpace Space(string viewer) => library.Spaces.GetValueOrDefault(viewer) ?? DefaultSpace;
    private void SaveSpace(string viewer, PersonalSpace value)
    {
        library.Spaces.TryGetValue(viewer, out var previous);
        library.Spaces[viewer] = value;
        try { library.Save(); }
        catch
        {
            if (previous == null) library.Spaces.Remove(viewer);
            else library.Spaces[viewer] = previous;
            throw;
        }
    }

    private object? PersonalAction(WebAction command)
    {
        var viewer = library.ActiveViewer;
        var space = Space(viewer);
        switch (command.Name)
        {
            case "space-layout":
                return new { viewer, rows = space.Layout(), space.Shelves };
            case "space-shelf" when command.Id == viewer:
                var shelf = JsonSerializer.Deserialize<PersonalSpace.Shelf>(command.Address ?? "",JsonSerializerOptions.Web);
                if (shelf?.Name?.Trim().Length is not (>= 1 and <= 45) || shelf.Filter == null ||
                    shelf.Filter.MinMinutes < 0 || shelf.Filter.MaxMinutes < 0 ||
                    shelf.Filter.MaxMinutes > 0 && shelf.Filter.MinMinutes > shelf.Filter.MaxMinutes ||
                    shelf.Filter.Score is < 0 or > 10 || space.Shelves.Count >= 12 ||
                    space.Shelves.Values.Any(s=>s.Name.Equals(shelf.Name.Trim(),StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Confira o nome e os filtros. Use nomes únicos e até 12 coleções inteligentes.");
                var key = Guid.NewGuid().ToString("N");
                SaveSpace(viewer,space with { Shelves = new(space.Shelves) { [key] = shelf with { Name=shelf.Name.Trim() } } });
                break;
            case "space-delete-shelf" when command.Id == viewer:
                var remaining = new Dictionary<string,PersonalSpace.Shelf>(space.Shelves);
                if (!remaining.Remove(command.Address ?? "")) throw new InvalidDataException("Coleção indisponível.");
                SaveSpace(viewer,space with { Shelves=remaining, Rows=space.Rows.Where(r=>r.Id!=command.Address).ToArray() });
                break;
            case "space-read":
                return new { viewer, space.Rows, watchlist = space.OrderedMovies(library.Movies).Select(WebMovie).ToArray() };
            case "space-rows" when command.Id == viewer:
                var rows = JsonSerializer.Deserialize<HomeRow[]>(command.Address ?? "", JsonSerializerOptions.Web);
                if (rows == null || rows.Length != space.Layout().Length ||
                    !space.Layout().All(r => rows.Any(row => row?.Id == r.Id)))
                    throw new InvalidDataException("Confira as fileiras da biblioteca.");
                SaveSpace(viewer, space with { Rows = rows });
                break;
            case "space-order" when command.Id == viewer:
                var ids = JsonSerializer.Deserialize<string[]>(command.Address ?? "");
                var current = space.OrderedMovies(library.Movies).ToDictionary(WebId);
                if (ids == null || ids.Distinct().Count() != ids.Length || ids.Length != current.Count ||
                    ids.Any(id => id == null || !current.ContainsKey(id)))
                    throw new InvalidDataException("A lista mudou. Abra novamente para organizar.");
                SaveSpace(viewer, space with { Watchlist = ids.Select(id => current[id].HistoryId!).ToList() });
                break;
            case "space-watch":
                if (!webMovies.TryGetValue(command.Id ?? "", out var movie) || !library.Movies.Contains(movie))
                    throw new InvalidDataException("O título não está disponível.");
                var list = space.Watchlist.ToList();
                var oldKey = movie.HistoryId;
                if (command.Address == "add")
                {
                    movie.HistoryId ??= Guid.NewGuid().ToString("N");
                    if (!list.Contains(movie.HistoryId)) list.Add(movie.HistoryId);
                }
                else if (command.Address == "remove" && oldKey != null) list.Remove(oldKey);
                else throw new InvalidDataException("Confira a seleção.");
                try { SaveSpace(viewer, space with { Watchlist = list }); }
                catch { movie.HistoryId = oldKey; throw; }
                break;
            default: throw new InvalidDataException("Reabra a lista no perfil atual.");
        }
        webRevision++;
        return null;
    }

    private (string Id, VideoLink[] Links)? pendingLinks;
    private async Task<object?> ReconnectAsync(WebAction command)
    {
        if (scan != null || changingPlayback || managingDownloadedFiles.Count > 0)
            throw new InvalidDataException("Aguarde a operação atual terminar.");
        if (command.Name == "reconnect-find")
        {
            string? folder = null;
            RunWebDialog(() =>
            {
                var picker = new OpenFolderDialog { Title = "Escolha a nova pasta dos vídeos" };
                if (picker.ShowDialog() == true) folder = picker.FolderName;
            });
            if (folder == null) return null;
            var catalog = library.Movies.Where(m => m.Path.Length > 0).Select(m => (m.Path,m.Bytes)).ToArray();
            var result = await Task.Run(() => VideoRelinker.Find(catalog,folder,lifetime.Token));
            var id = Guid.NewGuid().ToString("N");
            pendingLinks = (id,result.Links);
            return new { id, result.Missing, result.Errors, files = result.Links.Select(l => new {
                name = Path.GetFileName(l.Target), from = l.Source, to = l.Target }) };
        }
        if (pendingLinks is not {} plan || command.Id != plan.Id || command.Name != "reconnect-apply")
            throw new InvalidDataException("Faça uma nova busca de vídeos.");
        pendingLinks = null;
        var links = plan.Links.ToDictionary(l => l.Source,StringComparer.OrdinalIgnoreCase);
        var targets = plan.Links.Select(l => l.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var valid = await Task.Run(() => plan.Links.All(link => !File.Exists(link.Source) &&
            File.Exists(link.Target) && new FileInfo(link.Target).Length == link.Bytes));
        var changes = library.Movies.Where(m => links.ContainsKey(m.Path))
            .Select(m => (Movie:m, m.Path, m.Available, Link:links[m.Path])).ToList();
        if (!valid || scan != null || changingPlayback || managingDownloadedFiles.Count > 0 ||
            changes.Any(x => x.Movie.Bytes != x.Link.Bytes || x.Movie == desktopPlayback?.Movie) ||
            changes.Select(x => x.Link).Distinct().Count() != links.Count ||
            library.Movies.Any(m => targets.Contains(m.Path)))
            throw new InvalidDataException("Os arquivos ou a biblioteca mudaram. Faça a busca novamente.");
        foreach (var change in changes)
        {
            change.Movie.Path = change.Link.Target;
            change.Movie.Available = true;
        }
        try { library.Save(); }
        catch
        {
            foreach (var change in changes)
            {
                change.Movie.Path = change.Path;
                change.Movie.Available = change.Available;
            }
            throw;
        }
        Refresh();
        return new { count = links.Count };
    }
}
