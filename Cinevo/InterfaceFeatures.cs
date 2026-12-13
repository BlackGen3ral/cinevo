using System.IO;
using System.Net.Http;
using System.Text.Json;
namespace Cinevo;
public partial class MainWindow
{
 private object VisualInfo(string? viewer=null){var id=CheckViewer(viewer??library.ActiveViewer);return library.VisualStyles.GetValueOrDefault(id)??new VisualStyle();}
 private Task<object?> VisualActionAsync(WebAction command){
  if(command.Name=="visual-read")return Task.FromResult<object?>(VisualInfo());
  if(command.Name=="visual-import-covers"){
   if(!int.TryParse(command.Address,out var width)||width is <124 or >280)throw new InvalidDataException("Escolha um tamanho de capa válido.");
   var profile=CheckViewer(command.Id??library.ActiveViewer);var current=(VisualStyle)VisualInfo(profile);library.VisualStyles.TryGetValue(profile,out var old);var next=current with{ImportCoverWidth=width};library.VisualStyles[profile]=next;try{library.Save();}catch{if(old==null)library.VisualStyles.Remove(profile);else library.VisualStyles[profile]=old;throw;}return Task.FromResult<object?>(next);
  }
  VisualStyle value;
  if (command.Name == "visual-mute" && bool.TryParse(command.Address, out var muted))
  {
      var current = (VisualStyle)VisualInfo();
      value = current with { MusicMuted = muted, MusicVolume = !muted && current.MusicVolume == 0 ? 14 : current.MusicVolume };
  }
  else if (command.Name == "visual-save")
      value = JsonSerializer.Deserialize<VisualStyle>(command.Address??"{}",new JsonSerializerOptions(JsonSerializerDefaults.Web))??new();
  else throw new InvalidDataException("Preferência inválida.");
  if(!value.Valid())throw new InvalidDataException("Confira as preferências de aparência e sons.");
  var id=library.ActiveViewer;library.VisualStyles.TryGetValue(id,out var previous);library.VisualStyles[id]=value;
  try{library.Save();}catch{if(previous==null)library.VisualStyles.Remove(id);else library.VisualStyles[id]=previous;throw;}
  return Task.FromResult<object?>(value);
 }
 private CancellationTokenSource? organizedSearch;
 private readonly Dictionary<string, (DateTime Expires, TmdbClient.SearchAlias[] Aliases)> searchAliases = new(StringComparer.Ordinal);
 private readonly Dictionary<string, (DateTime Expires, LibrarySearch.StudioIndex Index, string Status)> studioSearchCache = [];

 private async Task<(LibrarySearch.StudioIndex Index, string Status)> FindStudioIndexAsync(string studio, CancellationToken token)
 {
    if (studioSearchCache.TryGetValue(studio, out var cached) && cached.Expires > DateTime.UtcNow)
        return (cached.Index, cached.Status);
    try
    {
        var credential = TmdbClient.ReadCredential();
        if (credential.Length == 0) return (new([]), "Conecte o TMDB em Configurações para identificar os títulos deste estúdio.");
        using var client = new TmdbClient(credential);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        await Task.Delay(180, limit.Token);
        const string marvelCompanies = "420|19551|11106|108634|2301|7505|213000|13252|38679";
        var catalog = studio == "Marvel"
            ? await client.StudioTitlesAsync(marvelCompanies,
                [735, 748, 556, 125574, 9744, 90306, 453993, 573436, 558216], [8867, 13995, 10658, 211387, 76535, 76122, 134758, 253980],
                marvelCompanies + "|270421", 180547, limit.Token)
            : await client.StudioTitlesAsync("429|9993|128064|184898|165407", [120794, 8537], [], null, null, limit.Token);
        var index = !catalog.Complete && cached.Index != null ? cached.Index :
            await Task.Run(() => new LibrarySearch.StudioIndex(catalog.Titles), token);
        var status = catalog.Complete ? "" : "Algumas informações do TMDB estão indisponíveis. Os resultados podem estar incompletos.";
        studioSearchCache[studio] = (DateTime.UtcNow.Add(catalog.Complete ? TimeSpan.FromHours(4) : TimeSpan.FromMinutes(1)), index, status);
        return (index, status);
    }
    catch (Exception ex) when (!token.IsCancellationRequested &&
        ex is HttpRequestException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or OperationCanceledException)
    {
        return (cached.Index ?? new([]), "O TMDB não respondeu. Tente buscar novamente em alguns instantes.");
    }
 }

 private async Task<object> OrganizedSearch(string query, WebAction command)
 {
    var normalized = CoverService.Normalize(query);
    if (normalized.Length == 0 || query.Length > 200) throw new InvalidDataException("Digite até 200 caracteres.");
    organizedSearch?.Cancel();
    using var search = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
    organizedSearch = search;
    try
    {
        var token = search.Token;
        var imports = command.Section == "imports";
        var site = imports ? command.Site ?? "" : "";
        var type = imports && command.MediaType is "movie" or "series" ? command.MediaType : "";
        var studio = !imports ? "" : normalized switch
        {
            "marvel" or "mcu" or "ucm" or "marvel studios" or "marvel comics" or "filmes da marvel" or "series da marvel" => "Marvel",
            "dc" or "dc studios" or "dc comics" or "filmes da dc" => "DC",
            _ => ""
        };
        var offset = studio.Length > 0 && int.TryParse(command.Id, out var start) ? Math.Clamp(start, 0, 1_000_000) : 0;
        var limit = studio.Length > 0 ? Math.Clamp(command.Limit ?? 60, 60, 10_000) : 60;
        var chronological = studio == "Marvel" && command.Chronological;
        LibrarySearch.StudioIndex? studioIndex = null;
        var studioStatus = "";
        if (studio.Length > 0)
        {
            if (studio == "DC" && type == "series") (studioIndex, studioStatus) = (new([]), "Selecione Filmes ou Filmes e séries no filtro de categoria.");
            else (studioIndex, studioStatus) = await FindStudioIndexAsync(studio, token);
        }
        token.ThrowIfCancellationRequested();
        var revision = webRevision;
        var source = library.Movies.Select(LibrarySearch.Entry.Capture).ToArray();
        Task<LibrarySearch.Result> Find(TmdbClient.SearchAlias[] aliases) =>
            Task.Run(() => LibrarySearch.Find(source, normalized, imports, site, type, aliases, token, studioIndex, offset, limit, chronological), token);
        var found = await Find([]);
        var translated = false;
        if (studioIndex == null && !found.HasTitles && normalized.Length >= 4)
        {
            var aliases = await ResolveSearchAliasesAsync(query, normalized, token);
            if (aliases.Length > 0)
            {
                var matches = Find(aliases);
                var learned = await Task.Run(() => LibrarySearch.LearnOriginalTitles(source, aliases, token), token);
                found = await matches;
                token.ThrowIfCancellationRequested();
                SaveSearchTitles(learned);
                translated = found.HasTitles;
            }
        }
        token.ThrowIfCancellationRequested();
        var current = revision == webRevision ? null : library.Movies.ToHashSet();
        object[] Map(Movie[] movies) => movies.Where(movie => current == null || current.Contains(movie)).Select(WebMovie).ToArray();
        return new { query, films = Map(found.Films), series = Map(found.Series), episodes = Map(found.Episodes), found.People, found.Sites,
            translated, studio, studioStatus, chronological, timeline = Map(found.Timeline), found.TimelineCount, found.FilmCount, found.SeriesCount };
    }
    finally
    {
        if (ReferenceEquals(organizedSearch, search)) organizedSearch = null;
    }
 }

 private void SaveSearchTitles((LibrarySearch.Entry Entry, string Name)[] learned)
 {
    if (learned.Length == 0) return;
    var current = library.Movies.ToHashSet();
    var changed = new List<(Movie Movie, string? Previous)>();
    foreach (var (entry, name) in learned)
    {
        var movie = entry.Movie;
        if (!current.Contains(movie) || !movie.IsOnline || !string.IsNullOrEmpty(movie.OriginalTitle) ||
            movie.Title != entry.Title || movie.Year != entry.Year || movie.MediaType != entry.MediaType ||
            movie.SeriesTitle != entry.SeriesTitle || movie.SourceUrl != entry.Source) continue;
        changed.Add((movie, movie.OriginalTitle));
        movie.OriginalTitle = name;
    }
    if (changed.Count == 0) return;
    try { library.Save(); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        foreach (var (movie, previous) in changed) movie.OriginalTitle = previous;
    }
 }

 private async Task<TmdbClient.SearchAlias[]> ResolveSearchAliasesAsync(string query, string normalized, CancellationToken token)
 {
    if (searchAliases.TryGetValue(normalized, out var cached) && cached.Expires > DateTime.UtcNow) return cached.Aliases;
    try
    {
        var credential = TmdbClient.ReadCredential();
        if (credential.Length == 0) return [];
        await Task.Delay(280, token);
        using var client = new TmdbClient(credential);
        var aliases = await client.SearchAliasesAsync(query, token);
        if (searchAliases.Count >= 80) searchAliases.Clear();
        searchAliases[normalized] = (DateTime.UtcNow.AddMinutes(20), aliases);
        return aliases;
    }
    catch (Exception ex) when (!token.IsCancellationRequested &&
        ex is HttpRequestException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or OperationCanceledException)
    {
        if (searchAliases.Count >= 80) searchAliases.Clear();
        searchAliases[normalized] = (DateTime.UtcNow.AddSeconds(30), []);
        return [];
    }
 }
 private async Task<object?> SearchActionAsync(WebAction command){
  var query=command.Address?.Trim()??"";
  if(command.Name=="search-organized")return await OrganizedSearch(query, command);
  if(command.Name=="search-person-local")return library.Movies.Where(m=>m.CastNames.Contains(query,StringComparer.CurrentCultureIgnoreCase)).Take(80).Select(WebMovie).ToArray();
  var credential=TmdbClient.ReadCredential();if(credential.Length==0)return new{configured=false};
  using var client=new TmdbClient(credential);
  if(command.Name=="search-people"){if(query.Length is <2 or >200)throw new InvalidDataException("Digite um nome válido.");return new{configured=true,people=await client.PeopleAsync(query,lifetime.Token)};}
  if(command.Name=="search-person-library"){
   if(!int.TryParse(command.Id,out var id)||id<1)throw new InvalidDataException("Pessoa inválida.");
   var credits=await client.PersonCreditsAsync(id,lifetime.Token);
   return library.Movies.Where(m=>credits.Any(c=>TmdbClient.RouteFromUrl(m.TmdbUrl)?.Split('/').Take(2).SequenceEqual(c.Route.Split('/'))==true||CoverService.Normalize(m.Title)==CoverService.Normalize(c.Title)&&(m.Year.Length==0||c.Year==m.Year))).Take(80).Select(WebMovie).ToArray();
  }
  throw new InvalidDataException("Busca inválida.");
 }
 private TransferArtworkIndex? transferArtwork;private int transferArtworkRevision=-1;
 private async Task PrepareTransferArtwork(){if(transferArtwork!=null&&transferArtworkRevision==webRevision)return;var revision=webRevision;var entries=TransferArtworkIndex.Capture(library.Movies);var index=await Task.Run(()=>new TransferArtworkIndex(entries),lifetime.Token);if(revision==webRevision){transferArtwork=index;transferArtworkRevision=revision;}}
 private Movie? TransferMovie(string hash,string name){var movie=transferArtwork?.Find(hash,name);return movie!=null&&library.Movies.Contains(movie)?movie:null;}
 private void RememberTransfer(string? id,string url){if(id!=null&&webMovies.TryGetValue(id,out var movie)&&TorrentClient.MagnetHash(url) is {} hash&&movie.TorrentHashes.Add(hash)){library.Save();transferArtwork=null;}}
}
