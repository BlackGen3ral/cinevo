using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Cinevo;
public static class PortalTests
{
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static async Task Run(string root)
    {
        foreach(var url in new[]{"http://example.org/a.mp4","https://127.0.0.1/a.mp4","https://localhost/a.mp4","https://a.internal/a.mp4","https://user:pass@media.w3.org/a.mp4"})Check(!RemoteFiles.IsPublicHttps(url),"Origem inválida aceita");
        Check(!RemoteFiles.IsPublicAddress(IPAddress.Parse("::ffff:127.0.0.1")),"IP mapeado privado aceito");
        Check(RemoteFiles.IsPublicAddress(IPAddress.Parse("1.1.1.1")),"IP público rejeitado");
        var connection=new PortalConnection(PortalService.DefaultEndpoint,new string('x',64));
        try{PortalService.ValidateConnection(new("https://evil.org",connection.Key));throw new Exception("Portal externo aceito");}catch(InvalidDataException){}
        var id=new string('a',64);var item=new PortalItem{Id=id,Title="Online demo",SourceUrl="https://media.w3.org/demo",StreamUrl="https://media.w3.org/demo.mp4",DownloadUrl="https://media.w3.org/demo.mp4",Year="2020"};
        var library=new Library();
        await PortalService.SyncAsync(library,connection,CancellationToken.None,new FeedHandler(item));
        Check(library.Movies.Count==1&&library.Movies[0].Path==""&&library.Movies[0].IsOnline&&library.Movies[0].ImportedOnly,"Título remoto deve chegar à aba de importados");
        var movie=library.Movies[0];movie.Favorite=true;movie.Notes="Minha anotação";movie.Watched=true;movie.ImportedOnly=false;
        await PortalService.SyncAsync(library,connection,CancellationToken.None,new FeedHandler(item));
        Check(library.Movies.Count==1&&movie.Favorite&&movie.Watched&&movie.Notes=="Minha anotação"&&!movie.ImportedOnly,"Sincronização duplicou ou perdeu preferências");
        var newItem = new PortalItem { Id = new string('b', 64), Title = "Lançamento da origem",
            SourceUrl = "https://media.w3.org/novo", ImportedFrom = "https://media.w3.org/catalogo", CoverUrl = "https://media.w3.org/capa.jpg" };
        await PortalService.SyncAsync(library, connection, CancellationToken.None, new FeedHandler(item, newItem));
        Check(library.Movies.Count == 2 && library.Movies[1].ImportedOnly && movie.Favorite && !movie.ImportedOnly,
            "Novidades devem entrar nos importados sem duplicar os títulos existentes ou mudar sua biblioteca");
        Check(library.Movies[1].PortalCoverUrl == newItem.CoverUrl && library.Movies[1].Cover.Length == 0,
            "A sincronização deve disponibilizar a capa antes de baixar a imagem.");
        foreach (var legacyPaging in new[] { false, true })
        {
            var paging = new PagedFeedHandler(item, newItem, legacyPaging);
            var result = await PortalService.SyncAsync(library, connection, CancellationToken.None, paging);
            Check(result.Total == 2 && result.Added == 0 && paging.Requests == 2,
                "A sincronização deve percorrer o cursor novo e manter o suporte ao portal anterior.");
        }
        var head = new PagedFeedHandler(item,newItem,false);
        await PortalService.SyncAsync(library, connection, CancellationToken.None, head, incremental:true);
        Check(head.Requests == 1, "A abertura deve parar ao alcançar a última página já sincronizada.");
        var local = new Library();
        var post = new InlineHandler(item,newItem);
        var direct = await PortalService.ImportBatchAsync(local,connection,"https://media.w3.org/",false,CancellationToken.None,post);
        Check(direct.Local && direct.ViaPortal && direct.Changed == 2 && local.Movies.Count == 2,
            "O lote do app deve entrar no PC diretamente.");
        var checkpoint = new ImportCheckpoint();
        checkpoint.ApplyBatch("https://media.w3.org/",direct,DateTime.UtcNow);
        Check(!checkpoint.SyncNeeded && checkpoint.Next == direct.Next,"O lote não pode disparar uma releitura do D1.");
        local.Movies[0].Favorite = true;
        local.Movies[0].PortalId = new string('c',64);
        direct = await PortalService.ImportBatchAsync(local,connection,direct.Next,true,CancellationToken.None,new InlineHandler(item,newItem));
        Check(direct.Changed == 0 && local.Movies.Count == 2 && local.Movies[0].Favorite && local.Movies[0].PortalId == new string('c',64),
            "A atualização não deve substituir a identidade anterior ou duplicar os títulos.");
        var cache = Path.Combine(root, "portal-covers");
        Directory.CreateDirectory(cache);
        string Cached(char letter) => Path.Combine(cache, $"portal-{id}-{new string(letter, 64)}.img");
        var bytes = new byte[20];
        var selectedCover = Path.Combine(cache, "capa-escolhida.png");
        File.WriteAllBytes(selectedCover, bytes);
        await PortalCoverCache.StoreAsync(Cached('a'), bytes, CancellationToken.None, limit: 40);
        File.SetLastWriteTimeUtc(Cached('a'), DateTime.UtcNow.AddDays(-2));
        await PortalCoverCache.StoreAsync(Cached('b'), bytes, CancellationToken.None, limit: 40);
        await PortalCoverCache.StoreAsync(Cached('c'), bytes, CancellationToken.None, limit: 40);
        Check(!File.Exists(Cached('a')) && File.Exists(Cached('b')) && File.Exists(Cached('c')) && File.Exists(selectedCover),
            "O cache deve liberar apenas a capa automática mais antiga para respeitar o limite.");
        var legacy = JsonSerializer.Deserialize<Movie>("""{"Title":"Filme de versão anterior","PortalId":"legado"}""");
        Check(legacy is { ImportedOnly: false }, "A biblioteca existente deve continuar visível após atualizar");
        var target=Path.Combine(root,"download.mp4");var payload=new byte[350000];Random.Shared.NextBytes(payload);
        var progress=new ImmediateProgress();
        await RemoteFiles.DownloadAsync(item.DownloadUrl,target,progress,CancellationToken.None,new DownloadHandler(payload),(_,_)=>Task.CompletedTask);
        Check(File.ReadAllBytes(target).SequenceEqual(payload),"Download diverge do arquivo da origem");
        Check(progress.Received==payload.Length,"Progresso não reportado");
        try{await RemoteFiles.DownloadAsync(item.DownloadUrl,target,progress,CancellationToken.None,new DownloadHandler(payload,"text/html"),(_,_)=>Task.CompletedTask);throw new Exception("HTML baixado como vídeo");}catch(InvalidDataException){}
        Check(File.ReadAllBytes(target).SequenceEqual(payload),"Arquivo anterior alterado após falha");
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        try{await RemoteFiles.DownloadAsync(item.DownloadUrl,target,progress,cancel.Token,new DownloadHandler(payload),(_,t)=>{t.ThrowIfCancellationRequested();return Task.CompletedTask;});throw new Exception("Cancelamento ignorado");}catch(OperationCanceledException){}
        Check(Directory.GetFiles(root,"*.part").Length==0,"Arquivo parcial ficou no disco");
        if(OperatingSystem.IsWindows())
        {
            var original=Environment.GetEnvironmentVariable("CINEVO_TEST_DATA");Environment.SetEnvironmentVariable("CINEVO_TEST_DATA",Path.Combine(root,"secret-profile"));
            try{PortalService.SaveConnection(connection);Check(PortalService.LoadConnection()==connection,"Credencial DPAPI não restaurada");Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(PortalService.ConnectionFile)).Contains(connection.Key),"Credencial salva em texto aberto");}
            finally{Environment.SetEnvironmentVariable("CINEVO_TEST_DATA",original);}
        }
        Console.WriteLine("PASS: portal privado, sincronização sem duplicatas, preferências preservadas, download em disco, progresso, cancelamento e credencial DPAPI.");
    }
    private sealed class ImmediateProgress:IProgress<(long Received,long? Total)>{public long Received;public void Report((long Received,long? Total) p)=>Received=p.Received;}
    private sealed class InlineHandler(params PortalItem[] items):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Check(request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == "/api/import-local",
                "O Cinevo não pode usar o endpoint que grava no D1.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                JsonSerializer.Serialize(new {items,count=items.Length,next="https://media.w3.org/page/2/",partial="",message="OK",pages=1})) });
        }
    }
    private sealed class FeedHandler(params PortalItem[] items):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){Check(request.Headers.Authorization?.Scheme=="Bearer","Token de autenticação ausente");Check(request.RequestUri?.AbsolutePath=="/api/items","A sincronização não deve baixar todas as capas");return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{items}))});}
    }
    private sealed class PagedFeedHandler(PortalItem first, PortalItem second, bool legacy) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            const string cursor = "2026-11-14|";
            var query = request.RequestUri?.Query;
            var feed = ++Requests == 1
                ? new PortalFeed { Items = [first], NextCursor = legacy ? null : cursor + first.Id, NextOffset = legacy ? 200 : null }
                : new PortalFeed { Items = [second] };
            Check(query == (Requests == 1 ? "?offset=0&cursor=" :
                legacy ? "?offset=200" : "?cursor=" + Uri.EscapeDataString(cursor + first.Id)), "Página inesperada.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(feed)) });
        }
    }
    private sealed class DownloadHandler(byte[] payload,string type="video/mp4"):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){Check(request.Headers.Authorization==null,"Credencial do portal enviada à origem do vídeo");token.ThrowIfCancellationRequested();var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(payload)};response.Content.Headers.ContentType=new MediaTypeHeaderValue(type);return Task.FromResult(response);}
    }
}
