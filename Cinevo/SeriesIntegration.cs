using System.IO;
namespace Cinevo;
public partial class MainWindow
{
    private readonly SemaphoreSlim seasonLookup=new(1);
    private readonly Dictionary<string,(DateTime Until,ScheduledEpisode[] Episodes)> episodeCache = [];
    private object SeriesHub(string id,string? viewer=null,bool savedOnly=false)
    {
        var profile=CheckViewer(viewer??library.ActiveViewer);
        if(!webMovies.TryGetValue(id,out var selected)||!library.Movies.Contains(selected)||ImportedTitle.Describe(selected).Type!="series")throw new InvalidDataException("Série indisponível.");
        var entries=SeriesCenter.Episodes(selected,library.Movies.Where(m=>!savedOnly||!m.ImportedOnly));
        var seasons=SeriesCenter.Seasons(entries,profile,library.ActiveViewer).ToArray();
        var next=SeriesCenter.Continue(seasons.SelectMany(s=>s.Episodes),profile,library.ActiveViewer);
        return new{title=ImportedTitle.Describe(selected).Series,description=selected.CustomSynopsis.Length>0?selected.CustomSynopsis:selected.Description,
            next=next==null?null:WebMovieFor(next,profile),
            seasons=seasons.Select(season =>
            {
                var art=season.Episodes.Concat(season.Sources).Concat(season.Extras).ToArray();
                return new
                {
                    number=season.Number,
                    coverId=WebId(art.FirstOrDefault(m=>m.SeasonPoster.Length>0)
                        ?? art.FirstOrDefault(m=>m.Cover.Length>0||m.PortalCoverUrl.Length>0) ?? art[0]),
                    episodes=season.Episodes.Select(m=>WebMovieFor(m,profile)).ToArray(),
                    sources=season.Sources.Select(m=>WebMovieFor(m,profile)).ToArray(),
                    extras=season.Extras.Select(m=>WebMovieFor(m,profile)).ToArray(),
                    alternatives=season.Alternatives.Select(m=>WebMovieFor(m,profile)).ToArray()
                };
            }).ToArray()};
    }
    private async Task<object?> SeriesActionAsync(WebAction command)
    {
        if(command.Id==null)throw new InvalidDataException("Série indisponível.");
        if(command.Name=="series-hub")return SeriesHub(command.Id);
        if(command.Name!="series-season"||!webMovies.TryGetValue(command.Id,out var selected)||!library.Movies.Contains(selected))throw new InvalidDataException("Temporada indisponível.");
        var info=ImportedTitle.Describe(selected);var season=info.Season??1;
        bool HasPoster() => selected.SeasonPoster.Length>0 && File.Exists(selected.SeasonPoster);
        var credential=TmdbClient.ReadCredential();
        if (credential.Length==0) return new { available=HasPoster() };
        await seasonLookup.WaitAsync(lifetime.Token);
        try {
            var key=SeriesCenter.Key(selected)+"|"+season;
            if (episodeCache.TryGetValue(key,out var cache) && cache.Until>DateTime.UtcNow)
                return new {available=HasPoster(),episodes=cache.Episodes};
            using var client=new TmdbClient(credential);
            var route=TmdbClient.RouteFromUrl(selected.TmdbUrl);
            var details = route?.StartsWith("tv/")==true
                ? await client.LookupLinkedAsync(string.Join('/',route.Split('/').Take(2))+"/season/"+season,lifetime.Token,false)
                : await client.LookupAsync(info.Series+" Temporada "+season,selected.Year,lifetime.Token,false,true);
            var episodes = details?.Episodes ?? [];
            episodeCache[key] = (DateTime.UtcNow.AddHours(episodes.Length>0?12:1),episodes);
            if (!HasPoster() && details?.Poster.Length>0)
            {
                var path=await client.DownloadPosterAsync(details.Poster,TmdbClient.RouteFromUrl(details.Url)!,lifetime.Token);
                if (path.Length>0)
                {
                    foreach(var movie in SeriesCenter.Episodes(selected,library.Movies).Where(m=>(ImportedTitle.Describe(m).Season??1)==season))
                        movie.SeasonPoster=path;
                    library.Save();
                }
            }
            return new {available=HasPoster(),episodes};
        }
        catch(Exception ex) when(ex is IOException or System.Net.Http.HttpRequestException or InvalidDataException or OperationCanceledException)
        {
            return new {available=HasPoster(),episodes=episodeCache.GetValueOrDefault(SeriesCenter.Key(selected)+"|"+season).Episodes};
        }
        finally{seasonLookup.Release();}
    }
    private async Task<byte[]?> ReadSeasonPosterAsync(string id)
    {
        var path=await Dispatcher.InvokeAsync(()=>webMovies.TryGetValue(id,out var m)&&library.Movies.Contains(m)?m.SeasonPoster:"");
        return await ReadCoverFileAsync(path)??await ReadWebCoverAsync(id,true);
    }
}
