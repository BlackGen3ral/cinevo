using Cinevo;
internal static class InterfaceTests
{
 internal static void Run(){
  if(!new VisualStyle().Valid()||!new VisualStyle("small",0,100,"compact").Valid()||new VisualStyle("huge").Valid()||new VisualStyle(Glow:101).Valid()||new VisualStyle(ClickVolume:-1).Valid()||new VisualStyle(Density:"other").Valid())throw new Exception("Preferências fora dos limites devem ser recusadas");
  if(!new VisualStyle(ImportCoverWidth:124).Valid()||!new VisualStyle(ImportCoverWidth:280).Valid()||new VisualStyle(ImportCoverWidth:123).Valid()||new VisualStyle(ImportCoverWidth:281).Valid())throw new Exception("Limites das capas importadas inválidos");
  var legacy = System.Text.Json.JsonSerializer.Deserialize<VisualStyle>("""{"Covers":"small"}""");
  if(legacy?.Accent!="indigo"||!legacy.Valid()||!new VisualStyle(Accent:"teal").Valid()||new VisualStyle(Accent:"invalid").Valid())
   throw new Exception("As cores devem preservar perfis anteriores e aceitar apenas as opções da interface.");
  var old=new Movie{Title="Duna",Year="1984"};var recent=new Movie{Title="Duna",Year="2021",TorrentHashes=[new string('a',40)]};var index=new TransferArtworkIndex([old,recent]);
  if(index.Find(new string('a',40),"Nome alternativo")!=recent||index.Find("","Duna.2021.1080p.WEB-DL")!=recent||index.Find("","Duna.1984.720p")!=old||index.Find("","Duna.2000.1080p")!=null||index.Find("","Outro.2021")!=null)throw new Exception("Capas devem respeitar hash, título e ano sem associar outro filme");
  var film=new Movie{Title="Aurora",Year="2024"};var e1=new Movie{Title="Aurora S01E01",SeriesTitle="Aurora",Season=1,Episode=1};var e2=new Movie{Title="Aurora S01E02",SeriesTitle="Aurora",Season=1,Episode=2};Movie[] all=[film,e1,e2];
  var aurora=LibrarySearch.Find(all.Select(LibrarySearch.Entry.Capture).ToArray(),"aurora",false,"","",[],CancellationToken.None);
  if(aurora.Films.Single()!=film||aurora.Series.Length!=1||aurora.Episodes.Length!=2)throw new Exception("Busca precisa separar filmes, séries agrupadas e episódios");
  var translated=new Movie{Title="Homem de Ferro",Year="2008",SourceUrl="https://www.catalogo.example.org/titulo",PortalId="a"};
  var stored=new Movie{Title="A Outra Série",OriginalTitle="Iron Man",MediaType="series",SourceUrl="https://www.catalogo.example.org/serie",PortalId="b"};
  var differentSite=new Movie{Title="Iron Man",Year="2008",SourceUrl="https://outro.example.org/titulo",PortalId="c"};
  var local=new Movie{Title="Iron Man",Year="2008"};
  var search=new[]{translated,stored,differentSite,local}.Select(LibrarySearch.Entry.Capture).ToArray();
  var alias=new TmdbClient.SearchAlias("Homem de Ferro","2008","movie","Iron Man");
  var scoped=LibrarySearch.Find(search,"iron man",true,"catalogo.example.org","movie",[alias],CancellationToken.None);
  if(scoped.Films.Single()!=translated||scoped.Series.Length!=0||scoped.Sites.Length!=2)throw new Exception("Busca importada deve usar o título alternativo e respeitar site e categoria.");
  var everyone=LibrarySearch.Find(search,"iron man",true,"","",[],CancellationToken.None);
  if(everyone.Films.Single()!=differentSite||everyone.Series.Single()!=stored)throw new Exception("Todos os sites deve incluir apenas importados e manter os tipos explícitos.");
  var otherYear = new Movie { Title = "Homem de Ferro", Year = "1991", PortalId = "d" };
  var learned = LibrarySearch.LearnOriginalTitles([..search, LibrarySearch.Entry.Capture(otherYear)], [alias], CancellationToken.None);
  if (learned.Length != 1 || learned[0].Entry.Movie != translated || learned[0].Name != "Iron Man")
   throw new Exception("O título original deve ser associado apenas ao filme importado do ano correto.");
  translated.OriginalTitle = learned[0].Name;
  var restored = System.Text.Json.JsonSerializer.Deserialize<Movie>(System.Text.Json.JsonSerializer.Serialize(translated))!;
  if (LibrarySearch.Find([LibrarySearch.Entry.Capture(restored)], "iron man", true, "", "", [], CancellationToken.None).Films.Single() != restored)
   throw new Exception("O título original deve continuar pesquisável após carregar o catálogo salvo.");
  var marvel = new LibrarySearch.StudioIndex([new(1726, "Homem de Ferro", "Iron Man", "2008")]);
  var dc = new LibrarySearch.StudioIndex([new(268, "Batman", "Batman", "1989")]);
  var release = new Movie { Title = "Homem de Ferro (2008) 1080p Dual Áudio", PortalId = "e", SourceUrl = translated.SourceUrl };
  var unrelated = new Movie { Title = "Marvel", PortalId = "f", SourceUrl = translated.SourceUrl };
  var sequel = new Movie { Title = "Homem de Ferro 2 (2008)", PortalId = "g", SourceUrl = translated.SourceUrl };
  var linked = new Movie { Title = "Batman (1989)", TmdbUrl = "https://www.themoviedb.org/movie/10138", PortalId = "h" };
  var batman = new Movie { Title = "O Cavaleiro", TmdbUrl = "https://www.themoviedb.org/movie/268-batman", PortalId = "i" };
  var brands = search.Concat(new[] { otherYear, release, unrelated, sequel, linked, batman }.Select(LibrarySearch.Entry.Capture)).ToArray();
  var marvelMatches = LibrarySearch.Find(brands, "marvel", true, "catalogo.example.org", "", [], CancellationToken.None, marvel);
  var dcMatches = LibrarySearch.Find(brands, "dc", true, "", "", [], CancellationToken.None, dc);
  var seriesOnly = LibrarySearch.Find(brands, "marvel", true, "", "series", [], CancellationToken.None, marvel);
  var nextPage = LibrarySearch.Find(brands, "marvel", true, "catalogo.example.org", "", [], CancellationToken.None, marvel, 1);
  if (marvelMatches.Films.Single() != translated || marvelMatches.FilmCount != 1 ||
      dcMatches.Films.Single() != batman || seriesOnly.HasTitles || nextPage.HasTitles || nextPage.FilmCount != 1)
   throw new Exception("Busca por estúdio deve cruzar créditos, títulos e ano sem misturar sites, séries, homônimos ou continuações.");
  var loki = new Movie { Title = "Loki 2ª Temporada (2023) Dublado", Year = "2023", Season = 2, SeriesTitle = "Loki", PortalId = "s2", SourceUrl = translated.SourceUrl };
  var lokiEpisode = new Movie { Title = "Loki S01E01", Year = "2021", PortalId = "s1", SourceUrl = differentSite.SourceUrl };
  var daredevil = new Movie { Title = "Demolidor (2015)", TmdbUrl = "https://www.themoviedb.org/tv/61889-demolidor/season/2", PortalId = "tv", SourceUrl = translated.SourceUrl };
  var avengers = new Movie { Title = "Os Vingadores (2012) Dublado", PortalId = "av", SourceUrl = translated.SourceUrl };
  var shield = new Movie { Title = "Agentes da SHIELD 5ª Temporada", SeriesTitle = "Agentes da SHIELD", Year = "2017", PortalId = "sh", SourceUrl = differentSite.SourceUrl };
  var mixedMarvel = new LibrarySearch.StudioIndex([
      new(24428, "Os Vingadores: The Avengers", "The Avengers", "2012"),
      new(84958, "Loki", "Loki", "2021", "series"), new(61889, "Marvel - Demolidor", "Marvel's Daredevil", "2015", "series"),
      new(1403, "Agentes da S.H.I.E.L.D. da Marvel", "Marvel's Agents of S.H.I.E.L.D.", "2013", "series")]);
  var catalog = new[] { loki, lokiEpisode, daredevil, avengers, shield }.Select(LibrarySearch.Entry.Capture).ToArray();
  var mixed = LibrarySearch.Find(catalog, "marvel", true, "", "", [], CancellationToken.None, mixedMarvel, filmLimit: 1);
  var showsOnly = LibrarySearch.Find(catalog, "marvel", true, "catalogo.example.org", "series", [], CancellationToken.None, mixedMarvel);
  if (mixed.Films.Single() != avengers || mixed.SeriesCount != 3 || mixed.Series.Length != 1 || mixed.FilmCount != 1 ||
      !showsOnly.Series.ToHashSet().SetEquals([loki, daredevil]) || showsOnly.Films.Length != 0 || showsOnly.Episodes.Length != 0)
   throw new Exception("A busca Marvel precisa contar séries únicas de todas as páginas e reconhecer temporadas de outros anos e títulos antigos.");
  var captain = new Movie { Title = "Capitão América: O Primeiro Vingador (2011)", PortalId = "cap", SourceUrl = translated.SourceUrl };
  var blade = new Movie { Title = "Blade (1998)", PortalId = "blade", SourceUrl = translated.SourceUrl };
  var timelineIndex = new LibrarySearch.StudioIndex([new(1726, "Homem de Ferro", "Iron Man", "2008"),
      new(1771, "Capitão América: O Primeiro Vingador", "Captain America: The First Avenger", "2011"),
      new(36647, "Blade: O Caçador de Vampiros", "Blade", "1998"), new(84958, "Loki", "Loki", "2021", "series")]);
  var timelineCatalog = new[] { translated, captain, loki, lokiEpisode, blade }.Select(LibrarySearch.Entry.Capture).ToArray();
  var timeline = LibrarySearch.Find(timelineCatalog, "marvel", true, "", "", [], CancellationToken.None, timelineIndex, chronological: true);
  var nextTimeline = LibrarySearch.Find(timelineCatalog, "marvel", true, "", "", [], CancellationToken.None, timelineIndex,
      offset: 2, filmLimit: 1, chronological: true);
  if (!timeline.Timeline.SequenceEqual([captain, translated, loki]) || timeline.TimelineCount != 3 || nextTimeline.Timeline.Single() != loki)
   throw new Exception("A cronologia deve intercalar os filmes e séries importados em ordem do MCU e conservar o total ao paginar.");
  var spiderman = new Movie { Title = "Homem-Aranha 2 (2004)", OriginalTitle = "Spider-Man 2", PortalId = "x" };
  var duplicate = new Movie { Title = "Spider-Man 2", Year = "2004", PortalId = "y", PortalCoverUrl = "https://example.org/cover.jpg" };
  var remake = new Movie { Title = "Homem-Aranha 2 (2023)", PortalId = "z" };
  var withoutYear = new Movie { Title = "Homem-Aranha 2", PortalId = "w" };
  var unique = LibrarySearch.UniqueFilms(new[] { spiderman, duplicate, remake, withoutYear }
      .Select(movie => LibrarySearch.FilmEntry.Capture(LibrarySearch.Entry.Capture(movie))).ToArray());
  if (!unique.ToHashSet().SetEquals([duplicate, remake, withoutYear]))
   throw new Exception("A lista deve reunir aliases do mesmo ano, preferir a capa disponível e preservar títulos de outros anos.");
  var activity=new PlayerActivity();activity.Touch(100);if(activity.Hide(3099,true,false)||!activity.Hide(3100,true,false)||activity.Hide(10000,false,false)||activity.Hide(10000,true,true))throw new Exception("Controles devem permanecer acessíveis em pausa e durante interação");activity.Touch(10000);if(activity.Hide(10001,true,false))throw new Exception("Entrada deve revelar os controles imediatamente");
  Console.WriteLine("PASS: limites visuais, capa por hash/título/ano, categorias da busca e inatividade do player.");
 }
}
