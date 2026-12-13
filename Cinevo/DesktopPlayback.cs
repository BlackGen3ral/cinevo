using System.Globalization;
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Cinevo;

public partial class MainWindow
{
    private sealed class DesktopPlayback(Movie movie, string path, VlcEngine engine, BrowserFrames frames)
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly Movie Movie = movie;
        internal readonly string Path = path;
        internal readonly VlcEngine Engine = engine;
        internal readonly BrowserFrames Frames = frames;
        internal readonly CancellationTokenSource Stop = new();
        internal bool Resumed, MarkedComplete, LanguageSaved;
        internal readonly ImportedTitle Info = ImportedTitle.Describe(movie);
        internal readonly string SeriesKey = SeriesCenter.Key(movie);
        internal Dictionary<(bool Audio, int Id),string> Languages = [];
        internal string Language(bool audio, MediaTrack track) => track.Id < 0 ? "off" :
            SeriesLanguage.Identify(Languages.GetValueOrDefault((audio,track.Id)),track.Name);
        internal long LastContact = Environment.TickCount64;
        internal long LastSave = Environment.TickCount64;
        internal long LastPosition = -1;
        internal long? SavePausedAt;
        internal int NextEpisodeRevision = -1;
        internal string? NextEpisodeId, NextEpisodeTitle;
    }

    private DesktopPlayback? desktopPlayback;
    private bool changingPlayback;
    private DispatcherTimer? playbackTimer;
    private int playbackVolume = 80;

    private async Task<object> StartDesktopPlaybackAsync(Movie movie)
    {
        if (closed || changingPlayback || OwnedWindows.OfType<PlayerWindow>().Any())
            throw new InvalidDataException("Aguarde o player ficar disponível.");
        changingPlayback = true;
        try
        {
            var path = movie.HasLocalFile ? movie.Path : movie.StreamUrl;
            if (managingDownloadedFiles.Contains(path))
                throw new InvalidDataException("Aguarde o Cinevo terminar de gerenciar este vídeo.");
            if (!movie.HasLocalFile)
            {
                if (!movie.IsOnline || !RemoteFiles.IsPublicHttps(path))
                    throw new InvalidDataException("Este título precisa de um vídeo direto ou de um arquivo no PC para ser reproduzido.");
                await RemoteFiles.ValidateAsync(path, lifetime.Token);
            }
            await StopDesktopPlaybackAsync();
            if (closed || !library.Movies.Contains(movie)) throw new InvalidDataException("O título não está mais disponível.");
            var frames = new BrowserFrames();
            VlcEngine? engine = null;
            try
            {
                bool silent = Environment.GetEnvironmentVariable("CINEVO_TEST_DATA") is { Length: > 0 } &&
                    Environment.GetEnvironmentVariable("CINEVO_TEST_HEADLESS") == "1";
                engine = new VlcEngine(Path.Combine(AppContext.BaseDirectory, "vlc"), silent: silent);
                engine.UseBrowserFrames(frames);
                engine.Open(path, IntPtr.Zero);
                engine.Volume = playbackVolume;
                desktopPlayback = new(movie, path, engine, frames);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                await Task.Run(() => engine?.Dispose());
                frames.Dispose();
                throw new InvalidDataException("Não foi possível iniciar o vídeo no Cinevo.", ex);
            }

            if (playbackTimer == null)
            {
                playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                playbackTimer.Tick += TickDesktopPlayback;
            }
            playbackTimer.Start();
            return PlaybackInfo(desktopPlayback);
        }
        finally { changingPlayback = false; }
    }

    private SeriesPreferences Preferences(DesktopPlayback session) =>
        Space(library.ActiveViewer).Series.GetValueOrDefault(session.SeriesKey) ?? new();

    private void SaveSeries(DesktopPlayback session, SeriesPreferences preferences)
    {
        if (session.SeriesKey.Length == 0) throw new InvalidDataException("Este vídeo não pertence a uma série.");
        var space = Space(library.ActiveViewer);
        SaveSpace(library.ActiveViewer, space with { Series = new(space.Series) { [session.SeriesKey] = preferences } });
    }

    private void SaveTrack(DesktopPlayback session, bool audio, int id)
    {
        var movie = session.Movie;
        var track = session.Engine.Tracks(audio).First(t => t.Id == id);
        if (session.SeriesKey.Length > 0 && session.Languages.Count == 0) session.Languages = session.Engine.TrackLanguages();
        var language = session.Language(audio,track);
        session.LanguageSaved = session.SeriesKey.Length > 0 && language.Length > 0;
        if (session.LanguageSaved)
        {
            var prefs = Preferences(session);
            SaveSeries(session, audio ? prefs with { Audio = language } : prefs with { Subtitle = language });
        }
        else
        {
            if (audio) movie.PreferredAudioTrack = id;
            else movie.PreferredSubtitleTrack = id;
            if (session.SeriesKey.Length > 0)
            {
                var prefs = Preferences(session);
                SaveSeries(session, audio ? prefs with { Audio = "" } : prefs with { Subtitle = "" });
            }
            else library.Save();
        }
    }

    private void RestoreTracks(DesktopPlayback session)
    {
        var engine = session.Engine;
        var movie = session.Movie;
        var preferences = Preferences(session);
        if (session.SeriesKey.Length > 0) session.Languages = engine.TrackLanguages();
        int? Match(bool audio, string language, int? fallback)
        {
            var tracks = engine.Tracks(audio);
            if (language == "off") return -1;
            if (language.Length > 0)
                return tracks.FirstOrDefault(t => session.Language(audio,t) == language)?.Id;
            return tracks.Any(t => t.Id == fallback) ? fallback : null;
        }
        if (Match(true,preferences.Audio,movie.PreferredAudioTrack) is int audio) engine.AudioTrack(audio);
        if (File.Exists(movie.ExternalSubtitlePath)) engine.AddSubtitle(movie.ExternalSubtitlePath);
        else if (Match(false,preferences.Subtitle,movie.PreferredSubtitleTrack) is int subtitle) engine.SubtitleTrack(subtitle);
    }

    private object PlaybackInfo(DesktopPlayback session)
    {
        var engine = session.Engine;
        if (session.NextEpisodeRevision != webRevision)
        {
            var next = ImportedTitle.NextEpisode(session.Movie, library.Movies);
            session.NextEpisodeId = next == null ? null : WebId(next);
            session.NextEpisodeTitle = next?.Title;
            session.NextEpisodeRevision = webRevision;
        }
        return new
        {
            session = session.Id,
            session.LanguageSaved,
            keys = Space(library.ActiveViewer).Keys,
            defaultKeys = DefaultSpace.Keys,
            series = session.SeriesKey.Length > 0,
            seriesAudio = Preferences(session).Audio,
            seriesSubtitle = Preferences(session).Subtitle,
            introEnd = Preferences(session).IntroEnds?.GetValueOrDefault(session.Info.Season ?? 1) ?? 0,
            session.Movie.Title,
            state = engine.State,
            position = Math.Max(0, engine.Time),
            duration = Math.Max(0, engine.Length),
            volume = playbackVolume,
            audio = engine.Tracks(true),
            subtitle = engine.Tracks(false),
            audioTrack = engine.CurrentAudioTrack,
            subtitleTrack = engine.CurrentSubtitleTrack,
            delay = session.Movie.SubtitleDelayMilliseconds / 1000d,
            nextId = session.NextEpisodeId,
            nextTitle = session.NextEpisodeTitle,
            previews = session.Movie.HasLocalFile
        };
    }

    private async void TickDesktopPlayback(object? sender, EventArgs args)
    {
        var session = desktopPlayback;
        if (session == null) return;
        if (!webDialogOpen && Environment.TickCount64 - session.LastContact > 20000)
        {
            try { await StopDesktopPlaybackAsync(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = "Não foi possível salvar o progresso do vídeo."; }
            return;
        }
        try
        {
            var engine = session.Engine;
            if (!session.Resumed && engine.State is 3 or 4 && engine.Length > 0)
            {
                session.Resumed = true;
                var movie = session.Movie;
                RestoreTracks(session);
                engine.SubtitleDelay = movie.SubtitleDelayMilliseconds * 1000L;
                if (!movie.Watched && movie.ResumeMilliseconds > 1000 && movie.ResumeMilliseconds < engine.Length)
                    engine.Time = movie.ResumeMilliseconds;
                else if (movie.Watched)
                {
                    movie.Watched = false;
                    movie.ResumeMilliseconds = 0;
                }
            }

            var state = engine.State;
            var now = Environment.TickCount64;
            var savePause = state == 4 && session.SavePausedAt is long due && now >= due;
            if (savePause) session.SavePausedAt = null;
            if (state == 6 && !session.MarkedComplete || savePause ||
                state == 3 && now - session.LastSave >= 12000)
                SaveDesktopProgress(session);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Text = "Não foi possível salvar o progresso do vídeo.";
        }
    }

    private void SaveDesktopProgress(DesktopPlayback session)
    {
        var engine = session.Engine;
        var movie = session.Movie;
        var state = engine.State;
        var position = engine.Time;
        session.LastSave = Environment.TickCount64;
        if (state == 6)
        {
            if (session.MarkedComplete) return;
            movie.Watched = true;
            movie.ResumeMilliseconds = 0;
        }
        else if (session.Resumed && state is 3 or 4 && position >= 0 && position != session.LastPosition)
        {
            movie.DurationMilliseconds = Math.Max(0, engine.Length);
            movie.ResumeMilliseconds = movie.DurationMilliseconds > 0 ? Math.Min(position, movie.DurationMilliseconds - 1) : position;
            movie.Watched = false;
        }
        else return;

        library.Save();
        session.LastPosition = position;
        session.MarkedComplete = state == 6;
    }

    private async Task StopDesktopPlaybackAsync()
    {
        if (desktopPlayback is not { } session) return;
        desktopPlayback = null;
        playbackTimer?.Stop();
        session.Stop.Cancel();
        try { SaveDesktopProgress(session); }
        finally
        {
            await Task.Run(() =>
            {
                try { session.Engine.Dispose(); }
                finally { session.Frames.Dispose(); }
            });
            session.Stop.Dispose();
            Refresh();
        }
    }

    private async Task<object?> DesktopPlayerActionAsync(WebAction command)
    {
        if (desktopPlayback is not { } session || session.Id != command.Id)
        {
            if (command.Name == "player-stop") return null;
            throw new InvalidDataException("A sessão do vídeo foi encerrada.");
        }
        session.LastContact = Environment.TickCount64;
        var engine = session.Engine;
        switch (command.Name)
        {
            case "player-status": break;
            case "player-keys":
                var keys = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(command.Address ?? "");
                if (keys == null || !PersonalSpace.ValidKeys(keys))
                    throw new InvalidDataException("Escolha uma tecla diferente para cada ação.");
                SaveSpace(library.ActiveViewer,Space(library.ActiveViewer) with { Keys = keys });
                break;
            case "player-intro" when session.SeriesKey.Length > 0:
                var preferences = Preferences(session);
                var ends = new Dictionary<int,long>(preferences.IntroEnds ?? []);
                var season = session.Info.Season ?? 1;
                var time = engine.Time;
                if (command.Address == "clear") ends.Remove(season);
                else if (time >= 1000 && time < engine.Length) ends[season] = time;
                else throw new InvalidDataException("Avance até o fim da abertura para marcar.");
                SaveSeries(session,preferences with { IntroEnds = ends });
                break;
            case "player-reset-languages":
                SaveSeries(session,Preferences(session) with { Audio = "", Subtitle = "" });
                break;
            case "player-stop": await StopDesktopPlaybackAsync(); return null;
            case "player-set-paused" when bool.TryParse(command.Address, out var paused):
                SetDesktopPaused(session, paused);
                break;
            case "player-toggle":
                if (engine.State == 6)
                {
                    session.MarkedComplete = false;
                    session.Resumed = false;
                    session.LastPosition = -1;
                    engine.Open(session.Path, IntPtr.Zero);
                    engine.Volume = playbackVolume;
                }
                else if (engine.State is 3 or 4)
                {
                    SetDesktopPaused(session, engine.State == 3);
                }
                break;
            case "player-seek" when long.TryParse(command.Address, out var position) && engine.Length > 0:
                engine.Time = Math.Clamp(position, 0, Math.Max(0, engine.Length - 100));
                break;
            case "player-volume" when int.TryParse(command.Address, out var volume) && volume is >= 0 and <= 100:
                playbackVolume = volume;
                engine.Volume = volume;
                break;
            case "player-audio" when int.TryParse(command.Address, out var audio) && engine.Tracks(true).Any(track => track.Id == audio):
                engine.AudioTrack(audio);
                SaveTrack(session,true,audio);
                break;
            case "player-subtitle" when int.TryParse(command.Address, out var subtitle) && engine.Tracks(false).Any(track => track.Id == subtitle):
                engine.SubtitleTrack(subtitle);
                SaveTrack(session,false,subtitle);
                break;
            case "player-delay" when double.TryParse(command.Address, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds is >= -600 and <= 600:
                session.Movie.SubtitleDelayMilliseconds = (int)Math.Round(seconds * 1000);
                engine.SubtitleDelay = session.Movie.SubtitleDelayMilliseconds * 1000L;
                library.Save();
                break;
            case "player-add-subtitle":
                RunWebDialog(() =>
                {
                    var picker = new OpenFileDialog { Title = "Adicionar legenda", Filter = "Legendas|*.srt;*.ass;*.ssa;*.vtt;*.sub", CheckFileExists = true };
                    if (picker.ShowDialog() != true || desktopPlayback != session) return;
                    if (engine.AddSubtitle(picker.FileName) != 0) throw new InvalidDataException("Não foi possível carregar essa legenda.");
                    session.Movie.ExternalSubtitlePath = picker.FileName;
                    session.Movie.PreferredSubtitleTrack = null;
                    library.Save();
                });
                break;
            default: throw new InvalidDataException("O comando do player está indisponível.");
        }
        if (desktopPlayback != session) throw new InvalidDataException("A sessão do vídeo foi encerrada.");
        session.LastContact = Environment.TickCount64;
        return PlaybackInfo(session);
    }

    private static void SetDesktopPaused(DesktopPlayback session, bool paused)
    {
        if (session.Engine.State is not (3 or 4)) return;
        session.Engine.Pause(paused);
        // Persist a settled pause outside the control request. Closing still saves immediately.
        session.SavePausedAt = paused ? Environment.TickCount64 + 1500 : null;
    }

    private async Task<bool> WriteDesktopFramesAsync(string id, Stream output, CancellationToken token)
    {
        var session = await Dispatcher.InvokeAsync(() =>
        {
            if (desktopPlayback is not { } player || player.Id != id || !player.Frames.BeginReading())
                return ((BrowserFrames Frames, CancellationTokenSource Stop)?)null;
            return (player.Frames, CancellationTokenSource.CreateLinkedTokenSource(token, player.Stop.Token));
        });
        if (session is not { } stream) return false;
        using (stream.Stop)
            await stream.Frames.WriteAsync(output, stream.Stop.Token).ConfigureAwait(false);
        return true;
    }

    private async Task<byte[]?> DesktopPreviewAsync(string id, long position, CancellationToken token)
    {
        var path = await Dispatcher.InvokeAsync(() => desktopPlayback is { } session && session.Id == id && session.Movie.HasLocalFile
            ? session.Path : null);
        return path == null ? null : await TimelinePreviews.GetAsync(path, position, token).ConfigureAwait(false);
    }
}
