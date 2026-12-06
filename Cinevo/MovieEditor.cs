using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Cinevo;

public partial class MainWindow
{
    private sealed class EditSession(Movie movie, string viewer)
    {
        internal readonly Movie Movie = movie;
        internal readonly string Viewer = viewer;
        internal readonly EditFields Original = EditFields.For(movie);
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal CoverCandidate[] Covers = [];
        internal (string Token, string Source, byte[] Bytes)? Selected;
        internal bool Saving;
    }

    private sealed record EditFields(string Title, string Year, string Genre, string Synopsis, string Trailer,
        string Tmdb, string Notes, int Rating, bool Watched, bool Favorite)
    {
        internal static EditFields For(Movie movie) => new(movie.Title, movie.Year, movie.Genre, movie.CustomSynopsis,
            movie.TrailerUrl, movie.TmdbUrl, movie.Notes, movie.Rating, movie.Watched, movie.Favorite);

        internal void Apply(Movie movie)
        {
            movie.Title = Title;
            movie.Year = Year;
            movie.Genre = Genre;
            movie.CustomSynopsis = Synopsis;
            movie.TrailerUrl = Trailer;
            movie.TmdbUrl = Tmdb;
            movie.Notes = Notes;
            movie.Rating = Rating;
            movie.Watched = Watched;
            movie.Favorite = Favorite;
        }
    }

    private sealed record EditRequest(string Session, EditFields? Fields = null, string? Title = null,
        string? Year = null, int Index = -1, string? CoverToken = null, string? LocalCover = null);

    private static readonly JsonSerializerOptions EditorJson = new(JsonSerializerDefaults.Web);
    private EditSession? movieEditor;

    private async Task<object?> MovieEditorActionAsync(WebAction command)
    {
        if (command.Id == null || !webMovies.TryGetValue(command.Id, out var movie) || !library.Movies.Contains(movie))
            throw new InvalidDataException("O título não está mais disponível.");
        if (command.Name == "movie-edit-read")
        {
            if (movieEditor?.Saving == true) throw new InvalidDataException("Aguarde o salvamento dos detalhes.");
            movieEditor = new(movie, library.ActiveViewer);
            return new
            {
                session = movieEditor.Id, fields = movieEditor.Original with { Rating = Math.Clamp(movie.Rating, 0, 5) },
                movie = WebMovie(movie), hasFile = movie.HasLocalFile,
                coverSource = CoverService.IsWikiPage(movie.CoverSource) ? movie.CoverSource : ""
            };
        }

        var data = JsonSerializer.Deserialize<EditRequest>(command.Address ?? "{}", EditorJson);
        var session = movieEditor;
        if (data == null || session == null || data.Session != session.Id || movie != session.Movie ||
            session.Viewer != library.ActiveViewer)
            throw new InvalidDataException("Reabra o editor para atualizar os detalhes deste título.");

        switch (command.Name)
        {
            case "movie-edit-close":
                if (!session.Saving) movieEditor = null;
                return null;
            case "movie-edit-reveal":
                if (!movie.HasLocalFile) throw new InvalidDataException("O arquivo de vídeo não está disponível no PC.");
                var explorer = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                explorer.ArgumentList.Add("/select," + movie.Path);
                using (Process.Start(explorer)) { }
                return null;
            case "movie-edit-search":
                var title = data.Title?.Trim() ?? "";
                if (title.Length is < 1 or > 400 || data.Year?.Length > 30)
                    throw new InvalidDataException("Informe um título de até 400 caracteres para buscar capas.");
                var found = await covers.SearchAsync(title, data.Year?.Trim() ?? "", lifetime.Token,
                    series: ImportedTitle.Describe(movie).Type == "series");
                session.Covers = found.Take(6).ToArray();
                return session.Covers.Select((cover, index) => new { index, cover.Title, cover.PageUrl }).ToArray();
            case "movie-edit-preview":
                if (data.Index < 0 || data.Index >= session.Covers.Length)
                    throw new InvalidDataException("Escolha uma capa dos resultados da busca.");
                var candidate = session.Covers[data.Index];
                var bytes = await covers.FetchImageAsync(candidate, lifetime.Token);
                var token = Guid.NewGuid().ToString("N");
                session.Selected = (token, candidate.PageUrl, bytes);
                return new { token, bytes, type = bytes[0] == 0xff ? "image/jpeg" : "image/png", source = candidate.PageUrl };
            case "movie-edit-save":
                if (session.Saving) throw new InvalidDataException("Aguarde o salvamento dos detalhes.");
                session.Saving = true;
                try
                {
                    var updated = await SaveMovieEditorAsync(session, data);
                    movieEditor = null;
                    return updated;
                }
                finally { session.Saving = false; }
            default:
                throw new InvalidDataException("Opção do editor indisponível.");
        }
    }

    private async Task<object> SaveMovieEditorAsync(EditSession session, EditRequest request)
    {
        var movie = session.Movie;
        var fields = request.Fields ?? throw new InvalidDataException("Preencha os detalhes do título.");
        var title = fields.Title?.Trim() ?? "";
        var synopsis = fields.Synopsis?.Trim() ?? "";
        if (title.Length == 0 || synopsis.Length > 3000 || fields.Rating is < 0 or > 5)
            throw new InvalidDataException("Informe o título, uma sinopse de até 3.000 caracteres e uma avaliação de 0 a 5.");
        var trailer = MovieTrailer.FromUrl(fields.Trailer ?? "");
        if (!string.IsNullOrWhiteSpace(fields.Trailer) && trailer == null)
            throw new InvalidDataException("Cole o endereço de um vídeo do YouTube ou deixe o campo vazio.");
        var tmdb = TmdbClient.RouteFromUrl(fields.Tmdb ?? "");
        if (!string.IsNullOrWhiteSpace(fields.Tmdb) && tmdb == null)
            throw new InvalidDataException("Cole o endereço de um filme, série ou temporada no TMDB.");
        fields = fields with
        {
            Title = title, Year = fields.Year?.Trim() ?? "", Genre = fields.Genre?.Trim() ?? "",
            Synopsis = synopsis, Notes = fields.Notes ?? "",
            Trailer = trailer == null ? "" : "https://www.youtube.com/watch?v=" + trailer.VideoId,
            Tmdb = tmdb == null ? "" : "https://www.themoviedb.org/" + tmdb
        };

        (byte[] Bytes, string Source)? replacement = null;
        if (request.LocalCover is { Length: > 0 } jpeg)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(jpeg); }
            catch (FormatException) { throw new InvalidDataException("A imagem selecionada é inválida."); }
            if (bytes is not [0xff, 0xd8, 0xff, ..] || bytes.Length > 1024 * 1024)
                throw new InvalidDataException("Não foi possível preparar a imagem. Escolha outra capa.");
            replacement = (bytes, "");
        }
        else if (request.CoverToken != null)
        {
            if (session.Selected is not { } cover || cover.Token != request.CoverToken)
                throw new InvalidDataException("Selecione novamente a capa antes de salvar.");
            replacement = (cover.Bytes, cover.Source);
        }

        var path = replacement is { } image ? await StoreEditorCoverAsync(image.Bytes, lifetime.Token) : null;
        if (!library.Movies.Contains(movie) || session.Viewer != library.ActiveViewer)
            throw new InvalidDataException("O título ou perfil mudou. Reabra o editor para salvar.");
        var previous = EditFields.For(movie);
        fields = fields with
        {
            Watched = fields.Watched == session.Original.Watched ? previous.Watched : fields.Watched,
            Favorite = fields.Favorite == session.Original.Favorite ? previous.Favorite : fields.Favorite
        };
        var oldCover = (movie.Cover, movie.CoverSource, movie.BackdropKey);
        var originalTitle = movie.OriginalTitle;
        fields.Apply(movie);
        if (TmdbClient.RouteFromUrl(previous.Tmdb) != tmdb) movie.OriginalTitle = null;
        if (path != null && replacement is { } selected)
        {
            movie.Cover = path;
            movie.CoverSource = selected.Source;
        }
        if (previous.Tmdb != fields.Tmdb || previous.Title != fields.Title) movie.BackdropKey = "";
        try { library.Save(); }
        catch
        {
            previous.Apply(movie);
            movie.OriginalTitle = originalTitle;
            (movie.Cover, movie.CoverSource, movie.BackdropKey) = oldCover;
            throw;
        }
        Refresh();
        return WebMovie(movie);
    }

    private static async Task<string> StoreEditorCoverAsync(byte[] bytes, CancellationToken token)
    {
        var folder = Path.Combine(Library.DataDirectory, "covers");
        Directory.CreateDirectory(folder);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        var path = Path.Combine(folder, "editor-" + digest + ".img");
        if (File.Exists(path)) return path;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, token);
            File.Move(temporary, path, true);
            return path;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
