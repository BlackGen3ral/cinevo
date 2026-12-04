using System.IO;

namespace Cinevo;

public partial class MainWindow
{
    private sealed class CoverBatch(int total, CancellationTokenSource cancellation)
    {
        internal readonly int Total = total;
        internal readonly CancellationTokenSource Cancellation = cancellation;
        internal int Checked, Existing, Found, Missing;
        internal string State = "running";
    }

    private CoverBatch? coverBatch;
    private readonly Dictionary<Movie, int> coverRepairs = new();
    private int coverRepairSequence;

    private object CoverBatchAction(WebAction command)
    {
        switch (command.Name)
        {
            case "cover-batch-start" when coverBatch?.State != "running":
                var selected = (command.Address ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Take(150).ToHashSet();
                var targets = library.Movies.Where(movie => !movie.ImportedOnly ||
                        webIds.TryGetValue(movie, out var id) && selected.Contains(id))
                    .Select(movie => (Movie: movie, Cover: CoverRequestFor(movie, true))).ToArray();
                coverBatch = new(targets.Length, CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token));
                _ = RunCoverBatchAsync(coverBatch, targets);
                break;
            case "cover-batch-cancel":
                if (coverBatch?.State == "running") coverBatch.Cancellation.Cancel();
                break;
            case "cover-batch-start":
            case "cover-batch-status":
                break;
            default: throw new InvalidDataException("Ação de capas inválida.");
        }

        var batch = coverBatch;
        return new
        {
            state = batch?.State ?? "idle",
            total = batch?.Total ?? 0,
            checkedCount = batch == null ? 0 : Volatile.Read(ref batch.Checked),
            existing = batch == null ? 0 : Volatile.Read(ref batch.Existing),
            found = batch == null ? 0 : Volatile.Read(ref batch.Found),
            missing = batch == null ? 0 : Volatile.Read(ref batch.Missing)
        };
    }

    private async Task RunCoverBatchAsync(CoverBatch batch, (Movie Movie, CoverRequest Cover)[] targets)
    {
        var recovered = new System.Collections.Concurrent.ConcurrentBag<Movie>();
        var token = batch.Cancellation.Token;
        try
        {
            await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token }, async (item, cancel) =>
            {
                var fallback = FallbackCoverPath(item.Cover);
                if (await ReadCoverFileAsync(item.Cover.LocalPath).ConfigureAwait(false) != null ||
                    await ReadCoverFileAsync(SourceCoverPath(item.Cover) ?? "").ConfigureAwait(false) != null ||
                    await ReadCoverFileAsync(fallback).ConfigureAwait(false) != null)
                    Interlocked.Increment(ref batch.Existing);
                else if (await ReadImportedCoverAsync(item.Cover, cancel).ConfigureAwait(false) != null ||
                    await FindLibraryCoverAsync(item.Cover, fallback, cancel, retry: true).ConfigureAwait(false) != null)
                {
                    recovered.Add(item.Movie);
                    Interlocked.Increment(ref batch.Found);
                }
                else Interlocked.Increment(ref batch.Missing);
                Interlocked.Increment(ref batch.Checked);
            });
            batch.State = "complete";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { batch.State = "cancelled"; }
        catch (Exception ex) when (IsCoverFailure(ex)) { batch.State = "error"; }
        finally
        {
            batch.Cancellation.Dispose();
            if (!closed && !recovered.IsEmpty)
            {
                foreach (var movie in recovered.Where(library.Movies.Contains))
                    coverRepairs[movie] = ++coverRepairSequence;
                foreach (var movie in coverRepairs.Keys.Where(movie => !library.Movies.Contains(movie)).ToArray())
                    coverRepairs.Remove(movie);
                webRevision++;
            }
        }
    }
}
