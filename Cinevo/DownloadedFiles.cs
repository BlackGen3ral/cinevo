using System.IO;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace Cinevo;

public partial class MainWindow
{
    private readonly HashSet<string> managingDownloadedFiles = new(StringComparer.OrdinalIgnoreCase);

    private async Task<object> ManageDownloadedFileAsync(Movie movie, bool move)
    {
        var source = movie.Path;
        if (movie.DownloadedAt == null || !Path.IsPathFullyQualified(source) || !movie.HasLocalFile ||
            !Scanner.Extensions.Contains(Path.GetExtension(source)))
            throw new InvalidDataException("O vídeo baixado não está mais disponível no PC.");

        if (!managingDownloadedFiles.Add(source))
            throw new InvalidDataException("O Cinevo já está gerenciando este arquivo.");
        try
        {
            CheckDownloadedFile(movie, source);
            string? destination = null;
            if (move)
            {
                RunWebDialog(() =>
                {
                    var picker = new OpenFolderDialog { Title = "Escolher a nova pasta do vídeo" };
                    if (picker.ShowDialog() == true) destination = Path.Combine(picker.FolderName, Path.GetFileName(source));
                });
                if (destination == null || StringComparer.OrdinalIgnoreCase.Equals(source, destination)) return new { changed = false };
                if (File.Exists(destination) || Directory.Exists(destination))
                    throw new InvalidDataException("Já existe um arquivo ou pasta com esse nome no destino.");
            }

            CheckDownloadedFile(movie, source);
            await DetachCompletedDownloadAsync(movie, source);
            CheckDownloadedFile(movie, source);
            var records = library.Movies.Where(item => StringComparer.OrdinalIgnoreCase.Equals(item.Path, source)).ToArray();
            try
            {
                await Task.Run(() =>
                {
                    if (destination != null) File.Move(source, destination);
                    else FileSystem.DeleteFile(source, UIOption.AllDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                });
            }
            catch (OperationCanceledException) { return new { changed = false }; }

            foreach (var record in records)
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(record.Path, source)) continue;
                record.Path = destination ?? "";
                if (destination != null) continue;
                record.Bytes = 0;
                record.Available = false;
                record.DownloadedAt = null;
            }
            try { library.Save(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (destination != null)
                {
                    try { await Task.Run(() => File.Move(destination, source)); }
                    catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
                    {
                        throw new InvalidDataException("O vídeo está na nova pasta, mas o Cinevo não conseguiu salvar a mudança na biblioteca.", rollback);
                    }
                    foreach (var record in records)
                        if (StringComparer.OrdinalIgnoreCase.Equals(record.Path, destination)) record.Path = source;
                }
                throw new InvalidDataException(destination == null
                    ? "O vídeo foi para a Lixeira, mas o Cinevo não conseguiu salvar a alteração na biblioteca."
                    : "O Cinevo não conseguiu salvar a alteração. O vídeo voltou para a pasta anterior.", error);
            }
            finally { Refresh(); }
            return new { changed = true };
        }
        finally { managingDownloadedFiles.Remove(source); }
    }

    private void CheckDownloadedFile(Movie movie, string source)
    {
        if (!library.Movies.Contains(movie) || !StringComparer.OrdinalIgnoreCase.Equals(movie.Path, source) || !File.Exists(source))
            throw new InvalidDataException("O vídeo mudou desde que a ação foi aberta. Atualize a biblioteca e tente novamente.");
        if (changingPlayback || StringComparer.OrdinalIgnoreCase.Equals(desktopPlayback?.Path, source))
            throw new InvalidDataException("Feche o player deste vídeo antes de mover ou enviar o arquivo à Lixeira.");
    }

    private async Task DetachCompletedDownloadAsync(Movie movie, string source)
    {
        if (library.ExternalTorrentClient ? torrents == null && TorrentConnection.Load() == null : !IntegratedTorrentClient.HasQueue) return;

        var client = GetTorrentClient();
        var token = lifetime.Token;
        var matches = new List<TorrentTransfer>();
        foreach (var transfer in await client.TransfersAsync(token))
        {
            if (!Path.IsPathFullyQualified(transfer.SavePath ?? "") || !IsInside(source, Path.GetFullPath(transfer.SavePath!))) continue;
            if (!(await client.FilesAsync(transfer.Hash, token)).Any(file =>
                StringComparer.OrdinalIgnoreCase.Equals(VideoPath(transfer, file), source))) continue;
            if (transfer.Progress < 1)
                throw new InvalidDataException("A transferência que usa este vídeo ainda está em andamento.");
            matches.Add(transfer);
        }
        CheckDownloadedFile(movie, source);
        foreach (var transfer in matches)
        {
            await client.RemoveAsync(transfer.Hash, token);
            CancelTorrentFallback(transfer.Hash);
            library.DownloadSchedule.RemoveAll(item => item.Hash == transfer.Hash && item.External == library.ExternalTorrentClient);
        }
    }
}
