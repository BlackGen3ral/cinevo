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
                result = await PortalService.ImportBatchAsync(library, connection, address, continuation, lifetime.Token);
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
        if (result.ViaPortal && result.Changed > 0) Refresh();
        if ((!continuation || result.Local && !result.ViaPortal && !useLocal) && result.Count > 0)
        {
            var source = CatalogWatch.Register(library, root ?? address);
            if (source != null) { source.LastCompletedUtc = DateTime.UtcNow; source.LocalImport = result.Local && !result.ViaPortal; }
            library.Save();
        }
        return result;
    }

    private async Task WatchCatalogsAsync()
    {
        CatalogWatch.Discover(library);
        while (!closed)
        {
            try
            {
                if (!webImporting && manualPortalImports == 0)
                {
                    var connection = PortalService.LoadConnection();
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
                                        PortalService.ImportBatchAsync(library, connection!, address, continuation, token),
                                    DateTime.UtcNow, lifetime.Token);
                                if (batch.ViaPortal && batch.Changed > 0) Refresh();
                            }
                            finally { catalogRequests.Release(); }
                        }
                        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
                        catch (Exception)
                        {
                            source.RetryAfterUtc = DateTime.UtcNow.AddMinutes(30);
                        }
                        if (closed) return;
                        library.Save();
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
