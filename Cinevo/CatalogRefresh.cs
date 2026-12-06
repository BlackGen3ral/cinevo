namespace Cinevo;

public partial class MainWindow
{
    private int manualPortalImports;
    private readonly SemaphoreSlim catalogRequests = new(1);

    private async Task<PortalImportBatch> ImportTrackedBatchAsync(string address, bool continuation, string? root = null, bool probeLocal = false)
    {
        manualPortalImports++;
        try
        {
            await catalogRequests.WaitAsync(lifetime.Token);
            try { return await FetchTrackedBatchAsync(address, continuation, root, probeLocal); }
            finally { catalogRequests.Release(); }
        }
        finally { manualPortalImports--; }
    }

    private async Task<PortalImportBatch> FetchTrackedBatchAsync(string address, bool continuation, string? root, bool probeLocal)
    {
        PortalImportBatch? result = null;
        var host = new Uri(root ?? address).Host;
        var useLocal = library.CatalogSources.Any(source => source.LocalImport &&
            Uri.TryCreate(source.Address, UriKind.Absolute, out var saved) && host == saved.Host);
        if (useLocal)
            result = await ImportLocalCatalogAsync(address, lifetime.Token);
        else if (probeLocal)
        {
            try { result = await TryImportStructuredCatalogAsync(new Uri(address), lifetime.Token); }
            catch (System.IO.InvalidDataException) { /* Let the portal attempt its other public formats. */ }
        }
        if (result == null)
        {
            try
            {
                var connection = await PortalService.GetOrCreateConnectionAsync(lifetime.Token);
                result = await PortalService.ImportBatchAsync(connection, address, continuation, lifetime.Token);
            }
            catch (Exception portalError) when (!lifetime.IsCancellationRequested && portalError is
                System.IO.InvalidDataException or System.Net.Http.HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
            {
                try { result = await ImportLocalCatalogAsync(address, lifetime.Token); }
                catch (System.IO.InvalidDataException originError)
                {
                    var portalMessage = portalError is System.IO.InvalidDataException
                        ? portalError.Message : "O portal não respondeu à consulta.";
                    if (portalError is System.Net.Http.HttpRequestException unavailable)
                        throw new System.Net.Http.HttpRequestException(unavailable.Message + " " + originError.Message,
                            unavailable, unavailable.StatusCode);
                    throw new System.IO.InvalidDataException(portalMessage + " " + originError.Message, originError);
                }
            }
        }
        if ((!continuation || result.Local && !useLocal) && result.Count > 0)
        {
            var source = CatalogWatch.Register(library, root ?? address);
            if (source != null) { source.LastCompletedUtc = DateTime.UtcNow; source.LocalImport = result.Local; }
            library.Save();
        }
        return result;
    }

    private async Task WatchCatalogsAsync()
    {
        var syncNeeded = false;
        var nextSync = DateTime.MinValue;
        while (!closed)
        {
            try
            {
                if (!webImporting && manualPortalImports == 0)
                {
                    var connection = PortalService.LoadConnection();
                    CatalogWatch.Discover(library);
                    foreach (var source in library.CatalogSources.ToArray())
                    {
                        if (closed || webImporting || manualPortalImports > 0) break;
                        if (!source.LocalImport && connection == null) continue;
                        if (library.ImportCheckpoints.Any(item => item.Root == source.Address && item.Next.Length > 0 &&
                            (item.Managed || item.Count > 0))) continue;
                        if (!CatalogWatch.IsDue(source, DateTime.UtcNow)) continue;
                        try
                        {
                            await catalogRequests.WaitAsync(lifetime.Token);
                            try
                            {
                                var batch = await CatalogWatch.AdvanceAsync(source,
                                    (address, continuation, token) => source.LocalImport ? ImportLocalCatalogAsync(address, token) :
                                        PortalService.ImportBatchAsync(connection!, address, continuation, token),
                                    DateTime.UtcNow, lifetime.Token);
                                syncNeeded |= !source.LocalImport && (batch.Changed ?? batch.Count) > 0;
                            }
                            finally { catalogRequests.Release(); }
                        }
                        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
                        catch (Exception)
                        {
                            // A request can fail after the portal has already saved part of a batch.
                            syncNeeded |= !source.LocalImport;
                            source.RetryAfterUtc = DateTime.UtcNow.AddMinutes(5);
                        }
                        if (closed) return;
                        library.Save();
                    }
                    if (connection != null && syncNeeded && DateTime.UtcNow >= nextSync && !webImporting && manualPortalImports == 0)
                    {
                        var synced = await SyncPortalAsync(false);
                        if (synced) syncNeeded = false;
                        nextSync = DateTime.UtcNow.AddMinutes(5);
                    }
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
            catch (Exception) { /* A failed check is retried without interrupting playback. */ }
            try { await Task.Delay(TimeSpan.FromSeconds(30), lifetime.Token); }
            catch (OperationCanceledException) { return; }
        }
    }
}
