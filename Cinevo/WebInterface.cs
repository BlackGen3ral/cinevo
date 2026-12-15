using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using Microsoft.Win32;

namespace Cinevo;

public partial class MainWindow
{
    private LocalWeb? web;
    private Process? webWindow;
    private bool openingWeb;
    private bool webShown;
    private int webRevision;
    private readonly Dictionary<Movie, string> webIds = new();
    private readonly Dictionary<string, Movie> webMovies = new(StringComparer.Ordinal);

    private async Task OpenWebAsync()
    {
        if (closed || openingWeb) return;
        if (webShown && webWindow is { HasExited: false }) { if (IsVisible) Hide(); return; }
        openingWeb = true;
        string? unstartedProfile = null;
        try
        {
            if (web == null)
            {
                var server = new LocalWeb(
                    (section, search, page, limit, site, type) => Dispatcher.InvokeAsync(() => WebCatalog(section, search, page, limit, site, type)).Task.Unwrap(),
                    command => Dispatcher.InvokeAsync(() => DispatchWebActionAsync(command)).Task.Unwrap(),
                    ReadWebCoverAsync,
                    () => Dispatcher.InvokeAsync<object>(() => new
                    {
                        revision = webRevision, status = Status.Text, scanning = scan != null,
                        canUpdate = Updater.IsInstalled, version = Updater.CurrentVersion, update = updateProgress, updateRequested = installRequested
                    }).Task,ReadSeasonPosterAsync,ReadBackdropAsync,ReadProfilePhotoAsync,WriteDesktopFramesAsync,DesktopPreviewAsync);
                try { await server.StartAsync(lifetime.Token); }
                catch { server.Stop(); throw; }
                if (closed) { server.Stop(); return; }
                web = server;
            }
            if (Environment.GetEnvironmentVariable("CINEVO_TEST_DATA") is { Length: > 0 } &&
                Environment.GetEnvironmentVariable("CINEVO_TEST_HEADLESS") == "1")
            {
                await File.WriteAllTextAsync(Path.Combine(Library.DataDirectory, "web-test-url"), web.Address, lifetime.Token);
                webShown = true;
                return;
            }
            var roots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) };
            var browser = new[] { Path.Combine("Google", "Chrome", "Application", "chrome.exe"), Path.Combine("Microsoft", "Edge", "Application", "msedge.exe") }
                .SelectMany(relative => roots.Select(root => Path.Combine(root, relative)))
                .FirstOrDefault(File.Exists);
            if (browser == null)
            {
                Process.Start(new ProcessStartInfo(web.Address) { UseShellExecute = true });
                return;
            }
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            using var response = await http.GetAsync(new Uri(web.Address), lifetime.Token);
            response.EnsureSuccessStatusCode();
            if (closed) return;

            // Each launch owns its browser process. Sharing a profile lets Edge hand
            // the window to an existing process and exit before Cinevo can track it.
            var dataDirectory = Library.DataDirectory;
            var sessions = WebProfiles.Sessions(dataDirectory);
            var profile = Path.Combine(sessions, Guid.NewGuid().ToString("N"));
            unstartedProfile = profile;
            var preferences = Directory.CreateDirectory(Path.Combine(profile, "Default"));
            await File.WriteAllTextAsync(Path.Combine(preferences.FullName, "Preferences"),
                """{"translate":{"enabled":false}}""", lifetime.Token);
            if (closed) return;
            web.PrepareWindow();
            var launch = new ProcessStartInfo(browser) { UseShellExecute = false };
            launch.ArgumentList.Add("--app=" + web.Address);
            launch.ArgumentList.Add("--user-data-dir=" + profile);
            launch.ArgumentList.Add("--no-first-run");
            launch.ArgumentList.Add("--no-default-browser-check");
            launch.ArgumentList.Add("--no-proxy-server");
            launch.ArgumentList.Add("--disable-background-mode");
            launch.ArgumentList.Add("--disable-extensions");
            launch.ArgumentList.Add("--disable-sync");
            launch.ArgumentList.Add("--disable-component-update");
            launch.ArgumentList.Add("--disk-cache-size=16777216");
            launch.ArgumentList.Add("--media-cache-size=16777216");
            launch.ArgumentList.Add("--disable-gpu-shader-disk-cache");
            launch.ArgumentList.Add("--disable-features=msEdgeStartupBoost,msEdgeFirstRunExperience");
            var process = Process.Start(launch) ?? throw new IOException("A janela do Cinevo não abriu.");
            unstartedProfile = null;
            webWindow = process;
            var opened = false;
            process.Exited += (_, _) =>
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (webWindow == process) webWindow = null;
                    if (opened) webShown = false;
                    process.Dispose();
                    _ = FinishWebSessionAsync(dataDirectory, profile, opened);
                });
            };
            process.EnableRaisingEvents = true;
            var timeout = Stopwatch.StartNew();
            while (!closed && webWindow == process && !process.HasExited && timeout.Elapsed < TimeSpan.FromSeconds(12))
            {
                if (web.IsConnected)
                {
                    opened = true;
                    webShown = true;
                    if (IsVisible) Hide();
                    return;
                }
                await Task.Delay(150, lifetime.Token);
            }
            if (!closed)
            {
                Status.Text = "A interface web não confirmou a abertura. Você pode usar a interface clássica ou tentar abrir a web novamente.";
                if (webWindow == process && !process.HasExited) process.CloseMainWindow();
            }
        }
        catch (Exception ex)
        {
            if (!closed) Status.Text = "Interface web indisponível. " + ex.Message;
        }
        finally
        {
            openingWeb = false;
            if (unstartedProfile != null) _ = WebProfiles.RemoveClosedAsync(Library.DataDirectory, unstartedProfile);
        }
    }

    private async Task FinishWebSessionAsync(string dataDirectory, string profile, bool opened)
    {
        await WebProfiles.RemoveClosedAsync(dataDirectory, profile);
        if (!closed && opened && webWindow == null && !openingWeb && !IsVisible &&
            !waitingIntegratedTorrentShutdown && !KeepTorrentWindowClosed()) Close();
    }

    private sealed record ImportRow(LibrarySearch.Entry Entry, ImportedTitle Kind, string Site, object Key);
    private (int Revision, Task<ImportRow[]>? Rows) importRows;
    private sealed record SiteCount(string Name, int Count);
    private sealed record ImportView(Movie[] Titles, SiteCount[] Sites);
    private (int Revision, string? Site, string? Type, Task<ImportView> View)? importView;

    // Keep only the active ordering. All pages in a refresh share the same snapshot.
    private Task<ImportView> ReadImportViewAsync(string? site, string? type)
    {
        if (importView is { } cached && cached.Revision == webRevision &&
            cached.Site == site && cached.Type == type && !cached.View.IsFaulted)
            return cached.View;

        var rows = ReadImportRowsAsync();
        var view = Task.Run(async () =>
        {
            var snapshot = await rows;
            var sites = snapshot.GroupBy(item => item.Site).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => new SiteCount(group.Key, group.Count())).ToArray();
            var titles = snapshot.Where(item => string.IsNullOrEmpty(site) || item.Site == site)
                .Where(item => string.IsNullOrEmpty(type) || item.Kind.Type == type)
                .GroupBy(item => item.Key).Select(group => group.MaxBy(row => (row.Entry.ImportPriority, row.Entry.Added))!)
                .OrderBy(item => item.Site, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Kind.Type)
                .ThenBy(item => item.Kind.Series, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Kind.Season ?? -1).ThenBy(item => item.Kind.Episode ?? -1)
                .ThenByDescending(item => item.Entry.Added).Select(item => item.Entry.Movie).ToArray();
            return new ImportView(titles, sites);
        });
        importView = (webRevision, site, type, view);
        return view;
    }

    private Task<ImportRow[]> ReadImportRowsAsync()
    {
        if (importRows.Revision == webRevision && importRows.Rows is { } cached) return cached;
        var snapshot = library.Movies.Where(movie => movie.IsOnline).Select(LibrarySearch.Entry.Capture).ToArray();
        var rows = Task.Run(() =>
        {
            var entries = snapshot.Select(entry => (Entry: entry, Kind: entry.Kind())).ToArray();
            var keys = LibrarySearch.FilmKeys(entries.Where(row => row.Kind.Type == "movie")
                .Select(row => LibrarySearch.FilmEntry.Capture(row.Entry)).ToArray());
            return entries.Select(row => new ImportRow(row.Entry, row.Kind, row.Entry.Site,
                keys.GetValueOrDefault(row.Entry.Movie) ?? row.Entry.Movie)).ToArray();
        });
        importRows = (webRevision, rows);
        return rows;
    }

    private async Task<object> WebCatalog(string section, string search, int page, int limit, string? site, string? type, string? viewer=null)
    {
        var profile=CheckViewer(viewer??library.ActiveViewer);
        var libraryImports = section == "library" && site == "imported";
        var importedView = section == "imports" ? await ReadImportViewAsync(site, type) : null;
        var saved = library.Movies.Where(movie => !movie.ImportedOnly).ToList();
        var titles = section == "library" && viewer == null && !libraryImports
            ? CollapseEditions(saved).ToList() : saved;
        IEnumerable<Movie> collection = section switch
        {
            "imports" => importedView!.Titles,
            "favorites" => library.Movies.Where(movie => Viewers.Get(movie,profile,library.ActiveViewer).Favorite)
                .OrderBy(movie => movie.Title, StringComparer.CurrentCultureIgnoreCase),
            "continue" => saved.Where(movie => !movie.Watched && movie.ResumeMilliseconds > 30000).OrderByDescending(movie => movie.Added),
            "library" when libraryImports => library.Movies.Where(movie => movie.IsOnline).OrderByDescending(movie => movie.Added),
            _ => saved.OrderByDescending(movie => movie.Added)
        };
        if(section=="library"&&type is "movie" or "series")collection=collection.Where(m=>ImportedTitle.Describe(m).Type==type);
        var smart = SmartFilter.Parse(ref search);
        if (smart != new SmartFilter()) collection = smart.Apply(collection);
        if (search.Length > 0) collection = collection.Where(movie =>
            $"{movie.Title} {movie.Year} {movie.Genre} {ImportedTitle.Describe(movie).Series}".Contains(search, StringComparison.CurrentCultureIgnoreCase));
        if (section != "imports")
            collection = collection.GroupBy(movie => ImportedTitle.Describe(movie).Type == "series"
                ? "series:" + SeriesCenter.Key(movie) : (object)movie)
                .Select(group => group.FirstOrDefault(movie => movie.Cover.Length > 0 || movie.PortalCoverUrl.Length > 0) ?? group.First());
        if (section == "library" && viewer == null && !libraryImports && !smart.Duplicates)
            collection = CollapseEditions(collection);
        var offset = (page - 1) * limit;
        var matches = collection as IReadOnlyList<Movie> ?? collection.ToList();
        var feed=section == "library" ? titles.Where(m=>!WatchJournal.Dropped(library,m,profile)).ToList() : [];
        var returning = HomeFeed.Returning(feed,profile,library.ActiveViewer);
        var favorites = CollapseEditions(saved.Where(movie => Viewers.Get(movie,profile,library.ActiveViewer).Favorite)
            .OrderByDescending(movie => movie.Added)).Take(12);
        var spotlight = page == 1 && section == "library" && !libraryImports && string.IsNullOrEmpty(type) && search.Length == 0 && smart == new SmartFilter()
            ? returning.FirstOrDefault() ?? feed.OrderByDescending(movie => movie.Added).FirstOrDefault() : null;
        return new
        {
            movies = matches.Skip(offset).Take(limit).Select(m=>WebMovieFor(m,profile)).ToArray(),
            homeRows = section == "library" && page == 1 ? Space(profile).Layout() : null,
            smartRows = section == "library" && viewer == null && page == 1 && !libraryImports &&
                string.IsNullOrEmpty(type) && search.Length == 0 && smart == new SmartFilter()
                ? SmartRows(saved,profile) : null,
            desktopViewer = viewer == null ? profile : null,
            watchlist = section == "library" && page == 1 && viewer == null && !libraryImports && string.IsNullOrEmpty(type) && search.Length == 0
                ? Space(profile).OrderedMovies(library.Movies).Take(16).Select(WebMovie).ToArray() : null,
            more = matches.Count > offset + limit,
            resultCount = matches.Count,
            spotlight = spotlight == null ? null : WebMovieFor(spotlight,profile),
            returning = spotlight == null ? null : returning.Select(m=>WebMovieFor(m,profile, includeEpisodeName: true)).ToArray(),
            favorites = spotlight == null ? null : favorites.Select(m=>WebMovieFor(m,profile)).ToArray(),
            nextEpisodes=spotlight==null?null:HomeFeed.Next(feed,profile,library.ActiveViewer).Select(m=>WebMovieFor(m,profile)).ToArray(),
            recentDownloads=spotlight==null?null:CollapseEditions(saved.Where(m=>m.DownloadedAt!=null&&m.HasLocalFile).OrderByDescending(m=>m.DownloadedAt)).Take(12).Select(m=>WebMovieFor(m,profile)).ToArray(),
            librarySummary=section=="library"?new{films=titles.Count(m=>ImportedTitle.Describe(m).Type!="series"),series=saved.Where(m=>ImportedTitle.Describe(m).Type=="series").Select(SeriesCenter.Key).Distinct().Count(),watching=feed.Where(m=>!Viewers.Get(m,profile,library.ActiveViewer).Watched&&Viewers.Get(m,profile,library.ActiveViewer).Resume>1000).GroupBy(m=>ImportedTitle.Describe(m).Type=="series"?"series:"+SeriesCenter.Key(m):(object)m).Count()}:null,
            viewerName=library.Profiles.First(p=>p.Id==profile).Name,
            total = titles.Count,
            folderCount = library.Folders.Count,
            imported = library.Movies.Count(movie => movie.ImportedOnly && movie.IsOnline),
            sites = importedView?.Sites ?? [],
            version = Updater.CurrentVersion
        };
    }

    private static string SourceSite(Movie movie) => LibrarySearch.SiteName(movie.ImportedFrom.Length > 0 ? movie.ImportedFrom : movie.SourceUrl);

    private string WebId(Movie movie){WebMovie(movie);return webIds[movie];}
    private object WebMovie(Movie movie)=>WebMovieFor(movie,library.ActiveViewer);
    private object WebMovieFor(Movie movie,string profile, bool includeEpisodeName = false)
    {
        var viewing=Viewers.Get(movie,profile,library.ActiveViewer);
        var kind = ImportedTitle.Describe(movie);
        if (!webIds.TryGetValue(movie, out var id))
        {
            if (webIds.Count > library.Movies.Count + 100)
            {
                var present = library.Movies.ToHashSet();
                foreach (var removed in webIds.Keys.Where(key => !present.Contains(key)).ToArray())
                {
                    webMovies.Remove(webIds[removed]);
                    webIds.Remove(removed);
                }
            }
            id = Guid.NewGuid().ToString("N");
            webIds.Add(movie, id);
            webMovies.Add(id, movie);
        }
        var local = movie.HasLocalFile;
        var journal = WatchJournal.Find(library,movie,profile);
        return new
        {
            inWatchlist = Space(profile).Contains(movie),
            id, movie.Title, movie.Year, movie.Genre, resolution=SmartFilter.Quality(movie), movie.Language, movie.Collections, movie.DurationMilliseconds, resumeMilliseconds=viewing.Resume, movie.UserScore, description = movie.CustomSynopsis.Length > 0 ? movie.CustomSynopsis : movie.Description, favorite=viewing.Favorite, watched=viewing.Watched,
            hasBackdrop = movie.BackdropKey.Length > 0,
            site = movie.IsOnline ? SourceSite(movie) : "",
            mediaType = kind.Type,
            seriesTitle = kind.Series,
            kind.Season,
            kind.Episode,
            episodeName = includeEpisodeName ? kind.EpisodeName(movie) : null,
            customTrailer = MovieTrailer.FromUrl(movie.TrailerUrl)?.VideoId,
            tmdbLink = movie.TmdbUrl,
            tmdbConfigured = File.Exists(TmdbClient.CredentialPath),
            tmdbRevision,
            trackingStatus=journal?.Status??(viewing.Watched?"completed":viewing.Resume>1000?"watching":""),historyId=journal?.Id, movie.IsOnline, movie.ImportedOnly, progress=movie.DurationMilliseconds>0?Math.Clamp(viewing.Resume*100d/movie.DurationMilliseconds,0,100):0, movie.Rating, playLabel=viewing.Resume>1000&&!viewing.Watched?"▶ Continuar":movie.PlayLabel, movie.Available, hasLocalFile=local, canPlay=local||RemoteFiles.IsPublicHttps(movie.StreamUrl),
            hasDownloadOptions = movie.PortalId.Length > 0,
            hasCover = movie.Cover.Length > 0 || movie.PortalCoverUrl.Length > 0,
            canFindCover = library.AutoCovers,
            coverVersion = HashCode.Combine(movie.Cover, movie.PortalCoverUrl, coverRepairs.GetValueOrDefault(movie))
        };
    }

    private readonly SemaphoreSlim portalCoverSlots = new(6);

    private sealed record CoverRequest(string LocalPath, string PortalId, string Source, string Title, string Year, string? TmdbRoute, bool Series, bool Lookup);

    private static CoverRequest CoverRequestFor(Movie movie, bool lookup)
    {
        var kind = ImportedTitle.Describe(movie);
        var (title, year) = MetadataTitle(movie);
        return new(movie.Cover, movie.PortalId, movie.PortalCoverUrl,
            kind.Type == "series" ? kind.Series : title, year,
            TmdbClient.RouteFromUrl(movie.TmdbUrl) ?? TmdbClient.RouteFromUrl(movie.SourceUrl),
            kind.Type == "series", lookup);
    }

    private static string FallbackCoverPath(CoverRequest cover) =>
        CoverCachePath(CoverService.Normalize(cover.Title) + "|" + cover.Year, $"lookup:{cover.Series}:{cover.TmdbRoute}:{cover.Source}");

    private async Task<byte[]?> ReadWebCoverAsync(string id, bool lookup = false, CancellationToken requestToken = default)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, requestToken);
        var token = request.Token;
        var cover = await Dispatcher.InvokeAsync(() =>
        {
            if (!webMovies.TryGetValue(id, out var movie) || !library.Movies.Contains(movie)) return null;
            return CoverRequestFor(movie, lookup && library.AutoCovers);
        });
        if (cover == null) return null;
        var local = await ReadCoverFileAsync(cover.LocalPath).ConfigureAwait(false);
        if (local != null) return local;
        var fallback = FallbackCoverPath(cover);
        if (lookup && await ReadCoverFileAsync(fallback).ConfigureAwait(false) is { } previous)
        {
            PortalCoverCache.Touch(fallback);
            return previous;
        }

        var image = await ReadImportedCoverAsync(cover, token, allowProxy: !cover.Lookup).ConfigureAwait(false);
        if (image != null || !cover.Lookup) return image;
        return await FindLibraryCoverAsync(cover, fallback, token).ConfigureAwait(false) ??
            await ReadPortalCoverAsync(cover, token).ConfigureAwait(false);
    }

    private static string CoverCachePath(string identity, string source)
    {
        static string Hash(string value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
        return Path.Combine(Library.DataDirectory, "covers", $"portal-{(identity.Length == 64 && identity.All(Uri.IsHexDigit) ? identity : Hash(identity))}-{Hash(source)}.img");
    }

    private static string? SourceCoverPath(CoverRequest cover)
    {
        var hasSource = RemoteFiles.IsPublicHttps(cover.Source);
        var hasPortalId = cover.PortalId.Length == 64 && cover.PortalId.All(Uri.IsHexDigit);
        return hasSource || hasPortalId ? CoverCachePath(hasPortalId ? cover.PortalId : cover.Source, cover.Source) : null;
    }

    private async Task<byte[]?> ReadImportedCoverAsync(CoverRequest cover, CancellationToken token, bool allowProxy = true)
    {
        var cache = SourceCoverPath(cover);
        if (cache == null) return null;
        if (await ReadCoverFileAsync(cache).ConfigureAwait(false) is { } cached)
        {
            PortalCoverCache.Touch(cache);
            return cached;
        }
        if (!allowProxy && !RemoteFiles.IsPublicHttps(cover.Source)) return null;
        await portalCoverSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (await ReadCoverFileAsync(cache).ConfigureAwait(false) is { } recent) return recent;
            byte[]? image = null;
            if (RemoteFiles.IsPublicHttps(cover.Source))
            {
                using var sourceLimit = CancellationTokenSource.CreateLinkedTokenSource(token);
                if (!allowProxy) sourceLimit.CancelAfter(TimeSpan.FromSeconds(4));
                try { image = await PortalService.FetchSourceCoverAsync(cover.Source, sourceLimit.Token).ConfigureAwait(false); }
                catch (Exception ex) when (!token.IsCancellationRequested && IsCoverFailure(ex)) { }
            }
            if (image == null && allowProxy) image = await FetchPortalCoverAsync(cover, token).ConfigureAwait(false);
            if (image != null) await PortalCoverCache.StoreAsync(cache, image, token).ConfigureAwait(false);
            return image;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && IsCoverFailure(ex))
        {
            return null;
        }
        finally { portalCoverSlots.Release(); }
    }

    private static async Task<byte[]?> FetchPortalCoverAsync(CoverRequest cover, CancellationToken token)
    {
        if (cover.PortalId.Length != 64 || !cover.PortalId.All(Uri.IsHexDigit) || PortalService.LoadConnection() is not { } connection) return null;
        return await PortalService.FetchCoverAsync(connection, cover.PortalId, token).ConfigureAwait(false);
    }

    private async Task<byte[]?> ReadPortalCoverAsync(CoverRequest cover, CancellationToken token)
    {
        var cache = SourceCoverPath(cover);
        if (cache == null) return null;
        await portalCoverSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (await ReadCoverFileAsync(cache).ConfigureAwait(false) is { } cached) return cached;
            var image = await FetchPortalCoverAsync(cover, token).ConfigureAwait(false);
            if (image != null) await PortalCoverCache.StoreAsync(cache, image, token).ConfigureAwait(false);
            return image;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && IsCoverFailure(ex)) { return null; }
        finally { portalCoverSlots.Release(); }
    }

    private static bool IsCoverFailure(Exception ex) => ex is HttpRequestException or IOException or InvalidDataException
        or OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
        or System.Net.Sockets.SocketException or System.Text.Json.JsonException;

    private readonly SemaphoreSlim libraryCoverSlots = new(4);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> missedLibraryCovers = new();

    private async Task<byte[]?> FindLibraryCoverAsync(CoverRequest cover, string cache, CancellationToken token, bool retry = false)
    {
        if (string.IsNullOrWhiteSpace(cover.Title)) return null;
        await libraryCoverSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (await ReadCoverFileAsync(cache).ConfigureAwait(false) is { } cached) return cached;
            if (!retry && missedLibraryCovers.TryGetValue(cache, out var tried) && DateTime.UtcNow - tried < TimeSpan.FromMinutes(15))
                return null;
            if (missedLibraryCovers.Count >= 512) missedLibraryCovers.Clear();
            missedLibraryCovers[cache] = DateTime.UtcNow;

            byte[]? image = null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            try
            {
                var credential = TmdbClient.ReadCredential();
                if (credential.Length > 0)
                {
                    using var client = new TmdbClient(credential);
                    var poster = cover.TmdbRoute is { } route
                        ? (await client.LookupLinkedAsync(route, timeout.Token, includeVideos: false).ConfigureAwait(false)).Poster
                        : await client.FindPosterAsync(cover.Title, cover.Year, cover.Series, timeout.Token).ConfigureAwait(false);
                    if (TmdbClient.PosterUrl(poster) is { } url)
                        image = await PortalService.FetchSourceCoverAsync(url, timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsCoverFailure(ex)) { }

            if (image == null && !timeout.IsCancellationRequested)
            {
                var matches = await covers.SearchAsync(cover.Title, cover.Year, timeout.Token, series: cover.Series).ConfigureAwait(false);
                if (matches.FirstOrDefault(match => match.Score >= 16) is { } match)
                    image = await PortalService.FetchSourceCoverAsync(match.ImageUrl, timeout.Token).ConfigureAwait(false);
            }
            if (image != null)
                await PortalCoverCache.StoreAsync(cache, image, token).ConfigureAwait(false);
            return image;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && IsCoverFailure(ex)) { return null; }
        finally { libraryCoverSlots.Release(); }
    }

    private async Task<byte[]?> ReadBackdropAsync(string id){var key=await Dispatcher.InvokeAsync(()=>webMovies.TryGetValue(id,out var m)&&library.Movies.Contains(m)?m.BackdropKey:"");return await BackdropArtwork.FetchAsync(key,lifetime.Token);}
    private async Task<byte[]?> ReadCoverFileAsync(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            await using var input = File.OpenRead(path);
            if (input.Length is < 9 or > 12 * 1024 * 1024) return null;
            var bytes = new byte[(int)input.Length];
            await input.ReadExactlyAsync(bytes, lifetime.Token);
            return RemoteFiles.IsImage(bytes) || bytes[0] == 'B' && bytes[1] == 'M' ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private bool webDialogOpen;
    private bool webImporting;
    private async Task<object?> DispatchWebActionAsync(WebAction command)
    {
        if (command.Name == "editions") return Editions(command.Id);
        if (command.Name == "batch") return Batch(command);
        if (command.Name.StartsWith("space-", StringComparison.Ordinal)) return PersonalAction(command);
        if (command.Name.StartsWith("reconnect-", StringComparison.Ordinal)) return await ReconnectAsync(command);
        if (command.Name.StartsWith("player-", StringComparison.Ordinal))
            return await DesktopPlayerActionAsync(command);
        if (command.Name.StartsWith("cover-batch-", StringComparison.Ordinal))
            return CoverBatchAction(command);
        if (command.Name.StartsWith("movie-edit-", StringComparison.Ordinal))
            return await MovieEditorActionAsync(command);
        if (command.Name == "play")
        {
            if (command.Id == null || !webMovies.TryGetValue(command.Id, out var selected) || !library.Movies.Contains(selected))
                throw new InvalidDataException("O título não está mais disponível.");
            return await StartDesktopPlaybackAsync(selected);
        }
        if (command.Name == "resume-episode-name")
        {
            if (command.Id == null || !webMovies.TryGetValue(command.Id, out var movie) || !library.Movies.Contains(movie))
                throw new InvalidDataException("O episódio não está mais disponível.");
            return await ResumeEpisodeAsync(movie);
        }
        if (command.Name == "import-checkpoints")
            return ImportJobs();
        if (command.Name == "import-start")
        {
            StartCatalogImport(command.Address ?? "");
            return ImportJobs();
        }
        if (command.Name is "import-pause" or "import-resume")
        {
            SetCatalogImportPaused(command.Address ?? "", command.Name == "import-pause");
            return ImportJobs();
        }
        if (command.Name == "movie-sources")
        {
            if (command.Id == null || !webMovies.TryGetValue(command.Id, out var selected) || !library.Movies.Contains(selected))
                throw new InvalidDataException("Filme indisponível.");
            var rows = await ReadImportRowsAsync();
            var selectedEntry = LibrarySearch.Entry.Capture(selected);
            var selectedRow = rows.FirstOrDefault(row => row.Entry.Movie == selected);
            var studios = studioSearchCache.Values.Select(value => (Index: value.Index, Id: value.Index.Identify(selectedEntry)))
                .Where(value => value.Id.HasValue).ToArray();
            var sources = await Task.Run(() => rows.Where(row => row.Kind.Type == "movie" &&
                    (selectedRow != null && Equals(row.Key, selectedRow.Key) ||
                     studios.Any(studio => studio.Index.Identify(row.Entry) == studio.Id)))
                .Select(row => row.Entry.Movie).ToArray());
            if (selectedRow == null && FilmIdentity(selected) is { } identity)
                sources = rows.Where(row => row.Kind.Type == "movie" && ImportedTitle.FilmKey(row.Entry.Title, row.Entry.Year) == identity)
                    .Select(row => row.Entry.Movie).ToArray();
            return sources.Prepend(selected).Where(movie => movie.IsOnline && RemoteFiles.IsPublicHttps(movie.SourceUrl))
                .DistinctBy(movie => movie.SourceUrl).Select(WebMovie).ToArray();
        }
        if (command.Name == "series-episodes")
        {
            if (command.Id == null || !webMovies.TryGetValue(command.Id, out var selected)) throw new InvalidDataException("Série indisponível.");
            var series = ImportedTitle.Describe(selected);
            if (series.Type != "series") return Array.Empty<object>();
            return library.Movies.Select(movie => (Movie: movie, Kind: ImportedTitle.Describe(movie)))
                .Where(item => item.Kind.Type == "series" && CoverService.Normalize(item.Kind.Series) == CoverService.Normalize(series.Series))
                .OrderBy(item => item.Kind.Season ?? 1).ThenBy(item => item.Kind.Episode ?? 0)
                .Select(item => WebMovie(item.Movie)).ToArray();
        }
        if (command.Name == "catalog-sources")
        {
            CatalogWatch.Discover(library);
            return library.CatalogSources.Select(source => source.Address)
                .Concat(library.Movies.Where(movie => movie.IsOnline &&
                    (movie.IsTmdbImport || movie.ImportedFrom.Length == 0 || movie.ImportedFrom == movie.SourceUrl))
                    .Select(movie => movie.ImportedFrom.Length > 0 ? movie.ImportedFrom : movie.SourceUrl))
                .Where(RemoteFiles.IsPublicHttps).Distinct(StringComparer.Ordinal)
                .OrderBy(address => address, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        if (command.Name.StartsWith("visual-", StringComparison.Ordinal)) return await VisualActionAsync(command);
        if (command.Name.StartsWith("search-", StringComparison.Ordinal)) return await SearchActionAsync(command);
        if (command.Name.StartsWith("history-", StringComparison.Ordinal)) return await HistoryActionAsync(command);
        if (command.Name.StartsWith("profile-", StringComparison.Ordinal)) return await ProfileActionAsync(command);
        if (command.Name.StartsWith("media-", StringComparison.Ordinal)) return await MediaActionAsync(command);
        if (command.Name.StartsWith("series-", StringComparison.Ordinal) && command.Name!="series-episodes") return await SeriesActionAsync(command);
        if (command.Name.StartsWith("account-", StringComparison.Ordinal)) return await AccountActionAsync(command);
        if (command.Name.StartsWith("tv-", StringComparison.Ordinal)) return await TvActionAsync(command);
        if (command.Name.StartsWith("smart-", StringComparison.Ordinal)) return await SmartActionAsync(command);
        if (command.Name.StartsWith("settings-", StringComparison.Ordinal)) return await WebSettingsAsync(command);
        if (command.Name.StartsWith("torrent-", StringComparison.Ordinal)) return await TorrentActionAsync(command);
        if (command.Name is "movie-details" or "movie-details-refresh" or "movie-trailer-preview")
        {
            if (command.Id == null || !webMovies.TryGetValue(command.Id, out var movie) || !library.Movies.Contains(movie))
                throw new InvalidDataException("O título não está mais disponível.");
            if (command.Name == "movie-trailer-preview") return await MoviePreviewVideosAsync(movie);
            return await MovieDetailsAsync(movie,command.Name=="movie-details-refresh");
        }
        if (command.Name == "hero-slide")
        {
            if (!int.TryParse(command.Address, out var offset) || offset < 0) throw new InvalidDataException("Destaque inválido.");
            var movie = CollapseEditions(library.Movies.Where(movie => !movie.ImportedOnly))
                .OrderByDescending(movie => !movie.Watched && movie.ResumeMilliseconds > 30000)
                .ThenByDescending(movie => movie.Added).Skip(offset).FirstOrDefault();
            return movie == null ? null : WebMovie(movie);
        }
        if (command.Name is "download-options" or "download-source" or "download-resolve")
        {
            if (command.Id == null || !webMovies.TryGetValue(command.Id, out var movie) || !library.Movies.Contains(movie) || !movie.IsOnline)
                throw new InvalidDataException("Título indisponível.");
            List<PortalDownload> options;
            try { options = await PortalService.GetDownloadsAsync(movie.PortalId, movie.SourceUrl, lifetime.Token); }
            catch (Exception ex) when (ex is IOException or System.Net.Http.HttpRequestException or System.Text.Json.JsonException)
            {
                if (!RemoteFiles.IsPublicHttps(movie.DownloadUrl))
                    throw new InvalidDataException(ex is System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                        ? "O título não está mais na coleção do portal. Importe o endereço novamente ou abra a página original."
                        : ex is InvalidDataException ? ex.Message : "A consulta de downloads falhou. Tente novamente ou abra a página original.");
                options = [];
            }
            if (RemoteFiles.IsPublicHttps(movie.DownloadUrl) && !options.Any(option => option.Url == movie.DownloadUrl))
                options.Insert(0, new PortalDownload(movie.DownloadUrl, "Baixar no PC", "file"));
            options = options.Where(option => option.Kind == "torrent" ? TorrentClient.IsMagnet(option.Url) :
                option.Kind is "file" or "link" or "resolve" && RemoteFiles.IsPublicHttps(option.Url)).ToList();
            options = options.Select(option => DynamicDownloads.IsLinkLiberado(option.Url) ? option with { Kind = "resolve" } : option).ToList();
            if (command.Name == "download-options") return options;
            var selected = options.Find(option => option.Url == command.Address && option.Kind != "torrent")
                ?? throw new InvalidDataException("A opção escolhida não está mais disponível.");
            if (selected.Kind == "resolve") selected = await DynamicDownloads.ResolveAsync(movie.SourceUrl, selected, lifetime.Token);
            if (command.Name == "download-resolve") return selected;
            if (selected.Kind == "file") RunWebDialog(() => DownloadMovie(movie, this, selected.Url));
            else using (Process.Start(new ProcessStartInfo(selected.Url) { UseShellExecute = true })) { }
            return null;
        }
        if (command.Name == "import-batch")
        {
            var address = CatalogWatch.NormalizeImportAddress(command.Address ?? "");
            if (address.Length > 4000 || !RemoteFiles.IsPublicHttps(address))
                throw new InvalidDataException("Cole um endereço HTTPS público completo.");
            if (webImporting) throw new InvalidDataException("Já existe uma importação em andamento.");
            webImporting = true;
            try
            {
                if (TmdbClient.IsSiteUrl(address)) return await ImportTmdbAsync(address);
                var root = command.ImportRoot ?? address;
                if (!RemoteFiles.IsPublicHttps(root) || root.Length > 4000) throw new InvalidDataException("Origem da importação inválida.");
                var checkpoint = library.ImportCheckpoints.FirstOrDefault(item => item.Root == root);
                if (checkpoint?.Managed == true)
                    throw new InvalidDataException("Acompanhe esta importação pela lista de importações.");
                var batch = await ImportTrackedBatchAsync(address, command.Continuation, root);
                if (batch.Count == 0) return batch;
                if (!command.Continuation || checkpoint == null)
                {
                    checkpoint = new ImportCheckpoint { Root = root };
                    library.ImportCheckpoints.RemoveAll(item => item.Root == root);
                    library.ImportCheckpoints.Add(checkpoint);
                }
                checkpoint.ApplyBatch(address, batch, DateTime.UtcNow);
                library.Save();
                return batch;
            }
            catch (System.Net.Http.HttpRequestException)
            {
                throw new InvalidDataException("Não foi possível acessar o endereço. Confira a conexão e tente novamente.");
            }
            catch (System.Net.Sockets.SocketException)
            {
                throw new InvalidDataException("Não foi possível localizar o endereço. Confira o link e tente novamente.");
            }
            catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
            {
                throw new InvalidDataException("A resposta demorou demais. Você pode tentar continuar.");
            }
            finally { webImporting = false; }
        }
        if (command.Name == "import-finish")
        {
            library.ImportCheckpoints.RemoveAll(item => item.Root == command.Address && !item.Managed && item.Next.Length == 0);
            library.Save();
            return null;
        }
        if (command.Name == "sync-imports")
        {
            var titlesReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = SyncPortalAsync(true, titlesReady: titlesReady);
            if (!await titlesReady.Task) throw new InvalidDataException("A importação foi salva no portal. Sincronize novamente para ver os títulos.");
            return null;
        }
        if (command.Name is "move-downloaded-file" or "recycle-downloaded-file")
        {
            if (command.Id == null || !webMovies.TryGetValue(command.Id, out var downloaded) || !library.Movies.Contains(downloaded))
                throw new InvalidDataException("O título não está mais disponível.");
            return await ManageDownloadedFileAsync(downloaded, command.Name == "move-downloaded-file");
        }
        if (command.Name == "link-local-video")
        {
            if (command.Id == null || !webMovies.TryGetValue(command.Id, out var selected) || !library.Movies.Contains(selected))
                throw new InvalidDataException("O título não está mais disponível.");
            return LinkLocalVideo(selected);
        }
        await RunWebActionAsync(command);
        return null;
    }

    private async Task RunWebActionAsync(WebAction command)
    {
        if (closed) return;
        var args = new RoutedEventArgs();
        switch (command.Name)
        {
            case "add-folder": RunWebDialog(() => AddFolder_Click(this, args)); return;
            case "portal": RunWebDialog(() => Portal_Click(this, args)); return;
            case "folders": RunWebDialog(() => Folders_Click(this, args)); return;
            case "settings": RunWebDialog(() => Settings_Click(this, args)); return;
            case "tmdb-settings": RunWebDialog(ConfigureTmdb); return;
            case "classic": Show(); Activate(); return;
            case "quit": Close(); return;
            case "scan": await ScanAsync(); return;
            case "cancel-scan": scan?.Cancel(); return;
            case "sync": await SyncPortalAsync(true); return;
            case "covers": Covers_Click(this, args); return;
            case "update": _ = CheckUpdate(true); return;
            case "clear-library": ClearLibrary(); return;
        }
        if (command.Id == null || !webMovies.TryGetValue(command.Id, out var movie) || !library.Movies.Contains(movie))
            throw new InvalidDataException("O título não está mais disponível.");
        switch (command.Name)
        {
            case "add-to-library": AddImportedMovie(movie); return;
            case "remove-movie": RemoveFromLibrary(movie); return;
            case "open-video-folder":
                var folder = movie.HasLocalFile && Path.IsPathFullyQualified(movie.Path)
                    ? Path.GetDirectoryName(movie.Path) : null;
                if (folder == null || !Directory.Exists(folder))
                    throw new InvalidDataException("A pasta do vídeo não está mais disponível.");
                using (Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })) { }
                return;
            case "favorite": movie.Favorite = !movie.Favorite; break;
            case "watched": movie.Watched = !movie.Watched; break;
            default: throw new InvalidDataException("Ação desconhecida.");
        }
        library.Save();
        Refresh();
    }

    private void RunWebDialog(Action show)
    {
        if (webDialogOpen) return;
        webDialogOpen = true;
        try { show(); }
        finally { webDialogOpen = false; }
    }

    private void AddImportedMovie(Movie movie)
    {
        if (!movie.ImportedOnly) return;
        movie.ImportedOnly = false;
        try { library.Save(); }
        catch { movie.ImportedOnly = true; throw; }
        Status.Text = $"Adicionado à biblioteca · {movie.Title}";
        Refresh();
    }

    private object? LinkLocalVideo(Movie movie)
    {
        string? path = null;
        RunWebDialog(() =>
        {
            var picker = new OpenFileDialog
            {
                Title = "Escolher vídeo para " + movie.Title,
                Filter = "Vídeos|" + string.Join(';', Scanner.Extensions.Select(extension => "*" + extension)),
                CheckFileExists = true
            };
            if (picker.ShowDialog() == true) path = picker.FileName;
        });
        if (path == null) return null;
        if (!library.Movies.Contains(movie) || !Scanner.Extensions.Contains(Path.GetExtension(path)))
            throw new InvalidDataException("O título ou o formato do vídeo está indisponível.");
        SaveLibraryVideo(movie, path, completedDownload: false);
        return WebMovie(movie);
    }

    private void SaveLibraryVideo(Movie movie, string path, bool completedDownload)
    {
        var size = new FileInfo(path).Length;
        var previous = (movie.Path, movie.Bytes, movie.ImportedOnly, movie.Available, movie.DownloadedAt);
        movie.Path = path;
        movie.Bytes = size;
        movie.ImportedOnly = false;
        movie.Available = true;
        if (completedDownload) movie.DownloadedAt = DateTime.UtcNow;
        try { library.Save(); }
        catch
        {
            (movie.Path, movie.Bytes, movie.ImportedOnly, movie.Available, movie.DownloadedAt) = previous;
            throw;
        }
        Refresh();
    }

    private void RemoveFromLibrary(Movie movie)
    {
        if (movie.ImportedOnly) return;
        var index = library.Movies.IndexOf(movie);
        var ignored = movie.Path.Length > 0 && library.RemovedPaths.Add(movie.Path);
        if (movie.IsOnline) movie.ImportedOnly = true;
        else library.Movies.RemoveAt(index);
        try { library.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (ignored) library.RemovedPaths.Remove(movie.Path);
            if (movie.IsOnline) movie.ImportedOnly = false;
            else library.Movies.Insert(index, movie);
            throw new InvalidDataException("Não foi possível salvar a remoção.", ex);
        }
        Status.Text = $"Removido da biblioteca · {movie.Title}";
        Refresh();
    }

    private void ClearLibrary()
    {
        var originalMovies = library.Movies;
        var originalFolders = library.Folders;
        var promoted = originalMovies.Where(movie => movie.IsOnline && !movie.ImportedOnly).ToArray();
        library.Movies = originalMovies.Where(movie => movie.IsOnline).ToList();
        library.Folders = [];
        foreach (var movie in promoted) movie.ImportedOnly = true;
        try { library.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            library.Movies = originalMovies;
            library.Folders = originalFolders;
            foreach (var movie in promoted) movie.ImportedOnly = false;
            throw new InvalidDataException("Não foi possível gravar a biblioteca. Os registros foram preservados.", ex);
        }
        scan?.Cancel();
        coverSearch?.Cancel();
        Status.Text = "Biblioteca limpa. Seus arquivos continuam no PC.";
        Refresh();
    }
}
