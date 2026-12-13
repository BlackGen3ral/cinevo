using System.Text.Json;
using Cinevo;

internal static class CatalogWatchTests
{
    public static async Task Run()
    {
        var publicPage = new Uri("https://example.org/");
        var decoded = PublicCatalogPage.Parse("""
            <div>Página 1 de 1.445 (43.330 Itens)</div>
            <script type="application/ld+json">invalid</script>
            <script type="application/ld+json">
            {"@type":"CollectionPage","mainEntity":{"@type":"ItemList","itemListElement":[
              {"@type":"ListItem","item":{"@type":"Movie","name":"Filme &amp; Companhia","url":"/filme/","copyrightYear":"2023","image":"https://img.example.org/capa.webp"}},
              {"@type":"ListItem","url":"/serie/","name":"Série de teste","item":{"@type":["CreativeWork","TVEpisode"],"episodeNumber":3}},
              {"@type":"ListItem","item":{"@type":"Movie","name":"Repetido","url":"/filme/#trailer"}},
              {"@type":"ListItem","item":{"@type":"Movie","name":"Fora da origem","url":"https://other.example.org/filme/"}}]}}
            </script>
            <a rel="next" href="https://other.example.org/pg/"></a>
            <a aria-label="Próxima página" href="/pagina/2/?a=1&amp;b=2">Próxima</a>
            """, publicPage);
        if (decoded.Movies.Count != 2 || decoded.Movies[0].Title != "Filme & Companhia" || decoded.Movies[0].Year != "2023" ||
            decoded.Movies[0].PortalCoverUrl != "https://img.example.org/capa.webp" || decoded.Movies[1].MediaType != "series" ||
            decoded.Movies[1].Episode != 3 || decoded.Next != "https://example.org/pagina/2/?a=1&b=2" ||
            decoded.Total != 43330 || decoded.TotalPages != 1445)
            throw new Exception("Falha na leitura da listagem pública, capas, séries, deduplicação ou próxima página.");
        var empty = PublicCatalogPage.Parse("""<a rel="next" href="https://127.0.0.1/">Próxima</a>""", publicPage);
        if (empty.Movies.Count != 0 || empty.Next.Length != 0)
            throw new Exception("Uma página sem dados de filmes não pode importar um título ou seguir um link privado.");
        var nowForRetry = DateTime.UtcNow;
        var job = new ImportCheckpoint { Root = publicPage.AbsoluteUri, Next = publicPage.AbsoluteUri, Managed = true };
        job.ApplyBatch(job.Next, new PortalImportBatch(30, "https://example.org/pagina/2/", "", "", 90, true,
            Pages: 1, TotalPages: 3), nowForRetry);
        job.Retry("Indisponível.", nowForRetry);
        job = JsonSerializer.Deserialize<ImportCheckpoint>(JsonSerializer.Serialize(job))!;
        if (job.Pages != 1 || job.Count != 30 || job.Total != 90 || job.TotalPages != 3 ||
            job.Next != "https://example.org/pagina/2/" || job.CanRun(nowForRetry) || !job.CanRun(job.RetryAfterUtc))
            throw new Exception("A fila perdeu o cursor, os totais ou o intervalo de retomada.");
        job.Paused = true;
        if (job.CanRun(nowForRetry.AddHours(1))) throw new Exception("Uma pausa manual não pode ser retomada sozinha.");
        job.Paused = false;
        job.ApplyBatch(job.Next, new PortalImportBatch(30, "https://example.org/pagina/3/", "", "Indisponível.",
            90, true, Pages: 1, TotalPages: 3), nowForRetry.AddSeconds(15));
        if (job.Pages != 2 || job.Count != 60 || job.Next != "https://example.org/pagina/3/" ||
            job.CanRun(nowForRetry.AddSeconds(16)) || job.Failures != 1)
            throw new Exception("Um lote parcial precisa preservar seu progresso e a página que falhou.");
        var pendingLibrary = new Library
        {
            ImportCheckpoints = [new ImportCheckpoint
            {
                Root = "https://example.org/", Next = "https://example.org/page/5/",
                Count = 400, Total = 9412, SyncNeeded = true
            }]
        };
        var restoredPending = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(pendingLibrary))!;
        var pending = restoredPending.ImportCheckpoints.Single();
        if (pending.Count != 400 || pending.Total != 9412 || !pending.SyncNeeded || pending.Next != "https://example.org/page/5/")
            throw new Exception("O progresso manual e a sincronização pendente devem sobreviver ao reinício.");
        if (JsonSerializer.Deserialize<Library>("{}")!.ImportCheckpoints.Count != 0)
            throw new Exception("Bibliotecas antigas precisam abrir sem importações pendentes.");
        var legacy = "https://example.org/wp-json/wp/v2/posts?page=49" +
            string.Concat(Enumerable.Repeat("&per_page=16&_embed=wp:featuredmedia&_fields=id,link,title", 100));
        var normalized = CatalogWatch.NormalizeImportAddress(legacy);
        if (normalized.Length > 300 || !normalized.Contains("page=49&") ||
            normalized.Split("per_page=").Length != 2 || !normalized.Contains("per_page=16"))
            throw new Exception("A continuação antiga deve manter a página e o tamanho do lote sem acumular parâmetros.");
        if (CatalogWatch.NormalizeImportAddress("https://example.org/?tag=a&tag=b") != "https://example.org/?tag=a&tag=b")
            throw new Exception("Parâmetros de endereços comuns devem ser preservados.");
        var now = DateTime.UtcNow;
        var library = new Library
        {
            Movies = [new Movie { PortalId = "catalog", SourceUrl = "https://example.org/filme",
                ImportedFrom = "https://example.org/page/4/" }]
        };
        CatalogWatch.Discover(library);
        CatalogWatch.Discover(library);
        var source = library.CatalogSources.Single();
        if (source.Address != "https://example.org/" || !CatalogWatch.IsDue(source, now))
            throw new Exception("O catálogo antigo deve ser acompanhado desde a primeira página sem fontes duplicadas.");
        if (CatalogWatch.Register(library, "https://www.themoviedb.org/movie/41") != null ||
            CatalogWatch.Register(library, "https://127.0.0.1/catalog") != null)
            throw new Exception("Endereço inválido ou ficha TMDB incluída na varredura de catálogo.");
        await CatalogWatch.AdvanceAsync(source, (address, continuation, token) =>
        {
            if (address != source.Address || continuation) throw new Exception("A atualização deve começar pela origem.");
            return Task.FromResult(new PortalImportBatch(20, "https://example.org/page/5/", "", ""));
        }, now, CancellationToken.None);
        library = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(library))!;
        source = library.CatalogSources.Single();
        if (source.Next != "https://example.org/page/5/" || !CatalogWatch.IsDue(source, now))
            throw new Exception("O cursor de paginação precisa sobreviver ao reinício do app.");
        var longCatalog = JsonSerializer.Deserialize<CatalogSource>(JsonSerializer.Serialize(source))!;
        await CatalogWatch.AdvanceAsync(longCatalog, (address, continuation, token) =>
        {
            if (address != source.Address || continuation) throw new Exception("As páginas novas devem ser revisitadas durante catálogos longos.");
            return Task.FromResult(new PortalImportBatch(21, "https://example.org/page/5/", "", ""));
        }, now.AddMinutes(30), CancellationToken.None);
        if (longCatalog.Next != "https://example.org/page/5/") throw new Exception("A busca de novidades perdeu a paginação anterior.");
        await CatalogWatch.AdvanceAsync(source, (address, continuation, token) =>
            Task.FromResult(new PortalImportBatch(3, "https://example.org/page/7/", "", "Site indisponível")), now, CancellationToken.None);
        if (source.Next != "https://example.org/page/7/" || CatalogWatch.IsDue(source, now.AddMinutes(4)))
            throw new Exception("Uma página bloqueada precisa ser repetida depois, sem perder o cursor.");
        await CatalogWatch.AdvanceAsync(source, (address, continuation, token) =>
        {
            if (address != "https://example.org/page/7/" || !continuation) throw new Exception("A continuação foi perdida.");
            return Task.FromResult(new PortalImportBatch(10, "", "", ""));
        }, now.AddMinutes(5), CancellationToken.None);
        if (CatalogWatch.IsDue(source, now.AddMinutes(34)) || !CatalogWatch.IsDue(source, now.AddMinutes(35)) || source.Next.Length > 0)
            throw new Exception("O catálogo deve voltar a ser consultado após 30 minutos da conclusão.");
        await CatalogWatch.AdvanceAsync(source, (address, continuation, token) =>
            Task.FromResult(new PortalImportBatch(2, "https://example.org/page/2/", "", "", Changed: 0)), now.AddMinutes(35), CancellationToken.None);
        if (source.Next.Length > 0 || source.LastCompletedUtc != now.AddMinutes(35) ||
            CatalogWatch.IsDue(source, now.AddMinutes(64)))
            throw new Exception("A consulta de novidades não deve reiniciar toda a paginação do catálogo.");
        await CatalogWatch.AdvanceAsync(source, (address, continuation, token) =>
            Task.FromResult(new PortalImportBatch(2, "https://example.org/page/5/", "", "", Changed: 1)), now.AddDays(1).AddMinutes(5), CancellationToken.None);
        if (source.Next.Length > 0 || source.LastCompletedUtc != now.AddDays(1).AddMinutes(5))
            throw new Exception("Uma origem conhecida não deve ser varrida novamente no dia seguinte.");
        for (var index=0; index<4; index++)
        {
            await CatalogWatch.AdvanceAsync(source, (address, continuation, token) =>
                Task.FromResult(new PortalImportBatch(2, $"https://example.org/page/{index+2}/", "", "", Changed: 2)),
                now.AddDays(2).AddSeconds(index*30), CancellationToken.None);
            if ((source.Next.Length>0) != (index<3)) throw new Exception("Limite de consulta automática incorreto.");
        }
        source.ImportRevision = 1;
        source.Next = "https://example.org/page/53/";
        CatalogWatch.Discover(library);
        if (source.Next.Length > 0 || source.ImportRevision != 2 || !CatalogWatch.IsDue(source, now))
            throw new Exception("Fontes antigas devem descartar a varredura diária e conferir somente novidades.");
        Console.WriteLine("PASS: catálogos antigos, atualização periódica, paginação persistente e repetição após falha.");
    }
}
