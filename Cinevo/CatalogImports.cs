using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace Cinevo;

public partial class MainWindow
{
    private readonly SemaphoreSlim importWake = new(0, 1);
    private ImportCheckpoint? activeImport;

    private object ImportJobs() => library.ImportCheckpoints.Where(job => job.Managed || job.Count > 0)
        .OrderByDescending(job => job.Updated)
        .Select(job => new
        {
            job.Root, job.Next, job.Count, job.Total, job.Pages, job.TotalPages, job.Message, job.RetryAfterUtc,
            State = job.Paused ? "paused" : job.Failed ? "failed" : ReferenceEquals(job, activeImport) ? "running" :
                job.RetryAfterUtc > DateTime.UtcNow ? "waiting" : job.Next.Length > 0 ? "queued" :
                job.SyncNeeded ? "syncing" : "complete"
        }).ToArray();

    private void StartCatalogImport(string address)
    {
        if (address.Length > 4000 || !RemoteFiles.IsPublicHttps(address))
            throw new InvalidDataException("Cole um endereço HTTPS público completo.");
        var root = CatalogWatch.NormalizeImportAddress(new UriBuilder(address) { Fragment = "" }.Uri.AbsoluteUri);
        var previous = library.ImportCheckpoints.FirstOrDefault(job => job.Root == root);
        if (previous != null && (previous.Next.Length > 0 || previous.SyncNeeded))
        {
            SetCatalogImportPaused(root, false);
            return;
        }
        if (ReferenceEquals(previous, activeImport) && previous != null) return;
        library.ImportCheckpoints.RemoveAll(job => job.Root == root);
        library.ImportCheckpoints.Add(new ImportCheckpoint { Root = root, Next = root, Managed = true });
        library.Save();
        WakeCatalogImports();
    }

    private void SetCatalogImportPaused(string root, bool paused)
    {
        var job = library.ImportCheckpoints.FirstOrDefault(item => item.Root == root)
            ?? throw new InvalidDataException("Importação indisponível.");
        AdoptCatalogImport(job);
        job.Paused = paused;
        if (!paused)
        {
            job.Failed = false;
            job.Failures = 0;
            job.RetryAfterUtc = default;
            job.Message = "";
        }
        job.Updated = DateTime.UtcNow;
        library.Save();
        WakeCatalogImports();
    }

    private void WakeCatalogImports()
    {
        if (importWake.CurrentCount == 0) importWake.Release();
    }

    private static void AdoptCatalogImport(ImportCheckpoint job)
    {
        if (job.Managed) return;
        var rootPage = CatalogWatch.PageNumber(job.Root);
        var nextPage = CatalogWatch.PageNumber(job.Next);
        if (rootPage > 0 && nextPage > rootPage) job.Pages = nextPage - rootPage;
        job.Managed = true;
    }

    private async Task RunCatalogImportsAsync()
    {
        if (Updater.IsInstalled)
            foreach (var job in library.ImportCheckpoints.Where(job => job.Count > 0 && job.Next.Length > 0))
                AdoptCatalogImport(job);

        try
        {
            while (!closed)
            {
                var now = DateTime.UtcNow;
                var job = library.ImportCheckpoints.OrderBy(item => item.Updated)
                    .FirstOrDefault(item => item.CanRun(now) || CanSync(item) && item.RetryAfterUtc <= now);
                if (job == null)
                {
                    var due = library.ImportCheckpoints.Where(item => (CanSync(item) ||
                        item.Managed && !item.Paused && !item.Failed && item.Next.Length > 0) && item.RetryAfterUtc > now)
                        .Select(item => item.RetryAfterUtc).DefaultIfEmpty(now.AddMinutes(5)).Min();
                    await importWake.WaitAsync(due - now, lifetime.Token);
                    continue;
                }
                activeImport = job;
                try
                {
                    if (job.CanRun(now)) await RunCatalogImportBatchAsync(job);
                    else if (await SyncPortalAsync(false))
                    {
                        job.SyncNeeded = false;
                        job.RetryAfterUtc = default;
                        job.Failures = 0;
                    }
                    else job.Retry("Sincronização pendente. O Cinevo tentará novamente.", DateTime.UtcNow);
                    if (!closed) library.Save();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    job.Failed = true;
                    job.Message = "Não foi possível salvar o progresso no PC.";
                }
                finally { activeImport = null; }
                await Task.Delay(350, lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private static bool CanSync(ImportCheckpoint job) => job.Managed && !job.Failed && job.SyncNeeded &&
        (job.Next.Length == 0 || job.Paused);

    private async Task RunCatalogImportBatchAsync(ImportCheckpoint job)
    {
        var address = CatalogWatch.NormalizeImportAddress(job.Next);
        try
        {
            if (address.Length > 4000 || !RemoteFiles.IsPublicHttps(address))
                throw new InvalidDataException("A continuação retornada pela origem é inválida.");
            var continuation = job.Count > 0 || job.Pages > 0 || address != job.Root;
            var batch = TmdbClient.IsSiteUrl(address) ? await ImportTmdbAsync(address) :
                await ImportTrackedBatchAsync(address, continuation, job.Root, probeLocal: !continuation);
            lifetime.Token.ThrowIfCancellationRequested();
            job.ApplyBatch(address, batch, DateTime.UtcNow);
            if (job.Next.Length == 0 && !job.Failed)
            {
                var source = library.CatalogSources.FirstOrDefault(item => item.Address == job.Root);
                if (source != null)
                {
                    source.Next = "";
                    source.Visited.Clear();
                    source.LastCompletedUtc = source.LastHeadCheckUtc = DateTime.UtcNow;
                }
                job.Visited.Clear();
            }
        }
        catch (Exception ex) when (!lifetime.IsCancellationRequested && ex is HttpRequestException or SocketException or OperationCanceledException or JsonException)
        {
            job.Retry("A origem não respondeu. O Cinevo tentará novamente.", DateTime.UtcNow);
        }
        catch (InvalidDataException ex)
        {
            job.Failed = true;
            job.Message = ex.Message;
            job.Updated = DateTime.UtcNow;
        }
    }
}
