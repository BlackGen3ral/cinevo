using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Cinevo;

public partial class MainWindow
{
    private readonly SemaphoreSlim resumeEpisodeRequests = new(2);
    private readonly Dictionary<(string Series, string Year, string? Route, int Season, int Revision),
        (DateTime Expires, Task<Dictionary<int, string>> Result)> resumeEpisodeCache = new();

    private async Task<object> ResumeEpisodeAsync(Movie movie)
    {
        var kind = ImportedTitle.Describe(movie);
        var name = kind.EpisodeName(movie);
        if (name.Length > 0 || kind is not { Type: "series", Season: int season, Episode: int episode } ||
            season is < 0 or > 999 || episode is < 1 or > 9999)
            return new { name };

        var key = (CoverService.Normalize(kind.Series), movie.Year, TmdbClient.RouteFromUrl(movie.TmdbUrl), season, tmdbRevision);
        if (!resumeEpisodeCache.TryGetValue(key, out var entry) || entry.Expires <= DateTime.UtcNow)
        {
            if (resumeEpisodeCache.Count >= 72) resumeEpisodeCache.Clear();
            entry = (DateTime.UtcNow.AddMinutes(30), LoadResumeEpisodeNamesAsync(kind.Series, movie.Year, season, movie.TmdbUrl));
            resumeEpisodeCache[key] = entry;
        }
        var names = await entry.Result;
        return new { name = names.GetValueOrDefault(episode, "") };
    }

    private async Task<Dictionary<int, string>> LoadResumeEpisodeNamesAsync(string series, string year, int season, string link)
    {
        await resumeEpisodeRequests.WaitAsync(lifetime.Token);
        try
        {
            var credential = TmdbClient.ReadCredential();
            if (credential.Length == 0) return [];
            using var client = new TmdbClient(credential);
            return await client.EpisodeNamesAsync(series, year, season, link, lifetime.Token);
        }
        catch (Exception ex) when (!lifetime.IsCancellationRequested &&
            ex is HttpRequestException or IOException or InvalidDataException or JsonException or
                OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return [];
        }
        finally { resumeEpisodeRequests.Release(); }
    }
}
