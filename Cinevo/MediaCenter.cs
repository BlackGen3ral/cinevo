using System.IO;
namespace Cinevo;
public partial class MainWindow
{
    private readonly System.Windows.Threading.DispatcherTimer mediaTimer=new(){Interval=TimeSpan.FromSeconds(30)};
    private readonly Dictionary<string,(long Bytes,bool Finished)> mediaChecked=[];
    private bool mediaBusy;
    private string mediaStatus="Vídeos concluídos aparecem automaticamente na biblioteca e na TV.";
    private int mediaCursor;
    private void StartMediaCenter(){mediaTimer.Tick+=async(_,_)=>{if(closed){mediaTimer.Stop();return;}await IndexDownloadsAsync();};mediaTimer.Start();_ = IndexDownloadsAsync();}
    private async Task IndexDownloadsAsync(bool force=false)
    {
        if(mediaBusy||closed||!force&&!library.AutoImportDownloads||
           (library.ExternalTorrentClient ? TorrentConnection.Load()==null : !IntegratedTorrentClient.HasQueue))return;
        mediaBusy=true;
        try{
            var all=(await GetTorrentClient().TransfersAsync(lifetime.Token)).Where(t=>TorrentClient.IsHash(t.Hash)&&t.Completed>0&&
                (!mediaChecked.TryGetValue(t.Hash,out var previous)||previous!=(t.Completed,t.Progress>=1))).ToArray();
            if(all.Length==0)return;
            var added=new List<Movie>();
            var linked = new List<(Movie Movie, string Path, long Bytes)>();
            var byHash = library.Movies.Where(movie => movie.IsOnline && movie.TorrentHashes.Count != 0)
                .SelectMany(movie => movie.TorrentHashes.Select(hash => (Hash: hash, Movie: movie)))
                .ToLookup(entry => entry.Hash, entry => entry.Movie, StringComparer.OrdinalIgnoreCase);
            foreach(var torrent in all.Skip(mediaCursor%all.Length).Concat(all.Take(mediaCursor%all.Length)).Take(8)){
                var files=await GetTorrentClient().FilesAsync(torrent.Hash,lifetime.Token);
                var known=library.Movies.Concat(added).Select(m=>m.Path).Concat(linked.Select(entry=>entry.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                known.UnionWith(library.RemovedPaths);
                var videoFiles = files.Where(file => file.Priority > 0 &&
                    Scanner.Extensions.Contains(Path.GetExtension(file.Name))).ToArray();
                var matches = byHash[torrent.Hash].Take(2).ToArray();
                if (torrent.Progress >= 1 && videoFiles is [var video] && video.Progress >= 1 &&
                    matches is [var match] && !match.HasLocalFile && !linked.Any(entry => entry.Movie == match) &&
                    library.Movies.Contains(match) && VideoPath(torrent, video) is { } path && !library.RemovedPaths.Contains(path))
                {
                    var title = ImportedTitle.Describe(match);
                    // Keep a season pack as individual episodes unless the source identifies a single episode.
                    if (title.Type == "movie" || title.Episode != null)
                    {
                        linked.Add((match, path, video.Size));
                        mediaChecked[torrent.Hash] = (torrent.Completed, true);
                        continue;
                    }
                }
                var discovered=await Task.Run(()=>{
                    var result=new List<Movie>();
                    foreach(var file in files.Where(f=>f.Progress>=1&&f.Priority>0)){
                        var path=VideoPath(torrent,file);if(path==null||!known.Add(path))continue;
                        var (title,year)=Scanner.Parse(path);result.Add(new Movie{Title=title,Year=year,Path=path,Bytes=file.Size,DownloadedAt=DateTime.UtcNow});
                    }
                    return result;
                },lifetime.Token);
                added.AddRange(discovered);
                mediaChecked[torrent.Hash]=(torrent.Completed,torrent.Progress>=1);
            }
            mediaCursor+=8;
            if (linked.RemoveAll(entry => !library.Movies.Contains(entry.Movie) || entry.Movie.HasLocalFile ||
                library.RemovedPaths.Contains(entry.Path) || !File.Exists(entry.Path)) > 0)
                mediaChecked.Clear();
            if (added.Count + linked.Count > 0)
            {
                var previous = linked.Select(entry => (entry.Movie, entry.Movie.Path, entry.Movie.Bytes,
                    entry.Movie.ImportedOnly, entry.Movie.DownloadedAt, entry.Movie.Available)).ToArray();
                foreach (var entry in linked)
                {
                    entry.Movie.Path = entry.Path;
                    entry.Movie.Bytes = entry.Bytes;
                    entry.Movie.DownloadedAt = DateTime.UtcNow;
                    entry.Movie.ImportedOnly = false;
                    entry.Movie.Available = true;
                }
                library.Movies.AddRange(added);
                try { library.Save(); }
                catch
                {
                    foreach (var item in added) library.Movies.Remove(item);
                    foreach (var entry in previous)
                        (entry.Movie.Path, entry.Movie.Bytes, entry.Movie.ImportedOnly, entry.Movie.DownloadedAt, entry.Movie.Available)
                            = (entry.Path, entry.Bytes, entry.ImportedOnly, entry.DownloadedAt, entry.Available);
                    mediaChecked.Clear();
                    throw;
                }
                Refresh();
                if (library.AutoCovers && added.Count > 0) _ = FetchCoversAsync();
            }
            var changed = added.Count + linked.Count;
            mediaStatus = changed > 0 ? $"{changed} vídeos concluídos disponíveis na biblioteca."
                : "Vídeos concluídos verificados. A central está atualizada.";
        }catch(Exception ex) when(ex is IOException or InvalidDataException or System.Net.Http.HttpRequestException or OperationCanceledException){mediaStatus="Não foi possível consultar a fila. Confira a aba Downloads.";}
        finally{mediaBusy=false;}
    }
    private async Task<object?> MediaActionAsync(WebAction command)
    {
        if(command.Name=="media-auto"){var old=library.AutoImportDownloads;library.AutoImportDownloads=!old;try{library.Save();}catch{library.AutoImportDownloads=old;throw;}mediaChecked.Clear();}
        if(command.Name=="media-scan"){mediaChecked.Clear();await IndexDownloadsAsync();}
        if(command.Name=="media-folder"){
            string? folder=null;RunWebDialog(()=>{var picker=new Microsoft.Win32.OpenFolderDialog{Title="Pasta padrão dos downloads do Cinevo"};if(picker.ShowDialog()==true)folder=picker.FolderName;});
            if(folder!=null){var old=library.MediaFolder;library.MediaFolder=folder;try{library.Save();}catch{library.MediaFolder=old;throw;}}
        }
        var paths=library.Movies.Where(m=>!m.ImportedOnly).Select(m=>m.Path).ToArray();var ready=await Task.Run(()=>paths.Count(p=>p.Length>0&&File.Exists(p)),lifetime.Token);
        return new{ready,folder=library.MediaFolder,status=mediaStatus,automatic=library.AutoImportDownloads,tv=tv!=null};
    }
}
