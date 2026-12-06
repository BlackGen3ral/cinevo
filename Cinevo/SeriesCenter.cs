namespace Cinevo;

internal sealed record SeriesSeason(int? Number, Movie[] Episodes, Movie[] Sources, Movie[] Extras, Movie[] Alternatives);

internal static class SeriesCenter
{
    public static string Key(Movie movie)=>CoverService.Normalize(ImportedTitle.Describe(movie).Series);
    public static IEnumerable<Movie> Episodes(Movie selected,IEnumerable<Movie> movies)=>movies.Where(m=>ImportedTitle.Describe(m).Type=="series"&&Key(m)==Key(selected))
        .OrderBy(m=>ImportedTitle.Describe(m).Season??1).ThenBy(m=>ImportedTitle.Describe(m).Episode??0).ThenBy(m=>m.Title);

    public static IEnumerable<SeriesSeason> Seasons(IEnumerable<Movie> movies, string viewer, string active)
    {
        var entries = movies.Select(movie => (Movie: movie, Info: ImportedTitle.Describe(movie)));
        foreach (var season in entries.GroupBy(entry => entry.Info.Season ?? (entry.Info.Episode.HasValue ? 1 : (int?)null))
            .OrderBy(group => group.Key ?? int.MaxValue))
        {
            var numbered = season.Where(entry => entry.Info.Episode.HasValue)
                .GroupBy(entry => entry.Info.Episode!.Value).OrderBy(group => group.Key);
            var versions = numbered.Select(group => group.Select(entry => entry.Movie)
                .OrderByDescending(movie => movie.HasLocalFile)
                .ThenByDescending(movie => RemoteFiles.IsPublicHttps(movie.StreamUrl))
                .ThenByDescending(movie => Viewers.Get(movie, viewer, active).Resume)
                .ToArray()).ToArray();
            var unnumbered = season.Where(entry => !entry.Info.Episode.HasValue).Select(entry => entry.Movie).ToArray();
            var sources = unnumbered.Where(movie => !movie.HasLocalFile && RemoteFiles.IsPublicHttps(movie.SourceUrl)).ToArray();
            yield return new(season.Key, versions.Select(group => group[0]).ToArray(), sources,
                unnumbered.Except(sources).ToArray(), versions.SelectMany(group => group.Skip(1)).ToArray());
        }
    }
    public static Movie? Continue(IEnumerable<Movie> movies,string viewer,string active)
    {
        var playable=movies.Where(m=>m.HasLocalFile||RemoteFiles.IsPublicHttps(m.StreamUrl)).ToArray();
        return playable.Where(m=>!Viewers.Get(m,viewer,active).Watched&&Viewers.Get(m,viewer,active).Resume>1000).OrderByDescending(m=>m.Added).FirstOrDefault()
            ??playable.FirstOrDefault(m=>!Viewers.Get(m,viewer,active).Watched)??playable.FirstOrDefault();
    }
}
