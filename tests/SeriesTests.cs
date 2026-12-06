using Cinevo;

internal static class SeriesTests
{
    internal static void Run(string root)
    {
        var path = Path.Combine(root,"episode.mp4");
        File.WriteAllText(path,"fixture");
        var current = new Movie { Title="Aurora.S01E02.1080p", Path=path };
        var next = new Movie { Title="Aurora S01E03", Path=path };
        var later = new Movie { Title="Aurora S02E01", Path=path };
        var unavailable = new Movie { Title="Aurora S01E04" };
        var other = new Movie { Title="Outra Série S01E03", Path=path };
        if (ImportedTitle.Describe(current) is not {Series:"Aurora",Season:1,Episode:2})
            throw new Exception("Temporada e episódio do arquivo não foram identificados.");
        if (ImportedTitle.NextEpisode(current,[later,other,next,unavailable]) != next ||
            ImportedTitle.NextEpisode(next,[later,unavailable]) != later || ImportedTitle.NextEpisode(later,[next]) != null)
            throw new Exception("A seleção do próximo episódio deve respeitar ordem e disponibilidade.");
        var first = new Movie { Title="Aurora S01E01", Path=path, ResumeMilliseconds=30000 };
        var alternate = new Movie { Title="Aurora S01E02", StreamUrl="https://example.org/episode.mp4" };
        var pack = new Movie { Title="Aurora 1ª Temporada", SourceUrl="https://example.org/aurora-1", PortalId="pack" };
        var otherPack = new Movie { Title="Aurora 1ª Temporada", SourceUrl="https://example.net/aurora-1", PortalId="other-pack" };
        var generalSource = new Movie { Title="Aurora", MediaType="series", SourceUrl="https://example.org/aurora" };
        var bonus = new Movie { Title="Aurora Temporada 1 Extras", Path=path };
        var members = SeriesCenter.Episodes(pack,[generalSource, later, otherPack, current, alternate, first, pack, other, bonus]);
        var seasons = SeriesCenter.Seasons(members, Viewers.Default, Viewers.Default).ToArray();
        if (seasons.Length!=3 || seasons[0].Number!=1 || !seasons[0].Episodes.SequenceEqual([first,current]) ||
            seasons[0].Sources.Length!=2 || !seasons[0].Alternatives.SequenceEqual([alternate]) ||
            !seasons[0].Extras.SequenceEqual([bonus]) || seasons[2].Number!=null || !seasons[2].Sources.SequenceEqual([generalSource]))
            throw new Exception("As fontes e os pacotes devem ficar separados dos episódios, que priorizam o arquivo local.");
        if (ImportedTitle.NextEpisode(first,[alternate,current])!=current ||
            SeriesCenter.Continue(seasons.SelectMany(season=>season.Episodes), Viewers.Default, Viewers.Default)!=first)
            throw new Exception("A retomada e o próximo episódio devem priorizar o vídeo local certo.");
        Console.WriteLine("PASS: séries locais, temporadas em ordem e próximo episódio disponível.");
        File.Delete(path);
    }
}
