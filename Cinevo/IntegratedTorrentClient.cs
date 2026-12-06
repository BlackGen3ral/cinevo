using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Cinevo;

internal sealed class IntegratedTorrentClient : ITorrentClient, IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static string EnginePath => Path.Combine(AppContext.BaseDirectory, "torrent-engine");
    private readonly string dataPath = Path.Combine(Library.DataDirectory, "torrents");
    private readonly SemaphoreSlim commands = new(1);
    private Process? engine;
    private bool closed;
    public static bool Available => File.Exists(Path.Combine(EnginePath, "python.exe")) &&
        File.Exists(Path.Combine(EnginePath, "worker.py"));
    public static bool HasQueue
    {
        get
        {
            var path = Path.Combine(Library.DataDirectory, "torrents", "queue.json");
            if (!File.Exists(path)) return false;
            try
            {
                using var queue = JsonDocument.Parse(File.ReadAllBytes(path));
                return queue.RootElement.GetProperty("items").EnumerateObject().Any();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
            { return true; }
        }
    }

    public Task<TorrentTransfer[]> TransfersAsync(CancellationToken token, string? hash = null) =>
        CallAsync<TorrentTransfer[]>("list", new { hash }, token);
    public Task<TorrentFile[]> FilesAsync(string hash, CancellationToken token) =>
        CallAsync<TorrentFile[]>("files", new { hash }, token);
    public Task<TorrentTracker[]> TrackersAsync(string hash, CancellationToken token) =>
        CallAsync<TorrentTracker[]>("trackers", new { hash }, token);
    public Task<TorrentNetwork> NetworkAsync(CancellationToken token) =>
        CallAsync<TorrentNetwork>("network", new { }, token);
    public Task SetRunningAsync(string hash, bool start, CancellationToken token) =>
        CallAsync<JsonElement>("run", new { hash, start }, token);
    public Task ReannounceAsync(string hash, CancellationToken token) =>
        CallAsync<JsonElement>("announce", new { hash }, token);
    public Task RemoveAsync(string hash, CancellationToken token) =>
        CallAsync<JsonElement>("remove", new { hash }, token);
    public Task<JsonElement> PreferencesAsync(CancellationToken token) =>
        CallAsync<JsonElement>("preferences", new { }, token);
    public Task ConfigureAsync(Dictionary<string,string> values, CancellationToken token) =>
        CallAsync<JsonElement>("configure", JsonSerializer.Deserialize<JsonElement>(values["json"]), token);

    public Task ControlAsync(string method, Dictionary<string,string> values, CancellationToken token) => method switch
    {
        "topPrio" or "bottomPrio" => CallAsync<JsonElement>(method, new { hash = values["hashes"] }, token),
        "filePrio" => CallAsync<JsonElement>(method, new
        {
            hash = values["hash"], indexes = values["id"].Split('|').Select(int.Parse).ToArray(),
            priority = int.Parse(values["priority"])
        }, token),
        _ => throw new InvalidDataException("Operação de download indisponível.")
    };

    public Task AddAsync(string address, CancellationToken token, string? folder = null, bool metadataOnly = false)
    {
        var hash = TorrentClient.MagnetHash(address) ?? throw new InvalidDataException("Cole um link magnet válido.");
        folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Cinevo");
        Directory.CreateDirectory(folder);
        return CallAsync<JsonElement>("add", new { hash, magnet = address, folder, metadata = metadataOnly }, token);
    }

    private async Task<T> CallAsync<T>(string method, object payload, CancellationToken token)
    {
        await commands.WaitAsync(token);
        try
        {
            if (closed) throw new OperationCanceledException("O motor de downloads está encerrando.");
            if (!Available) throw new InvalidDataException("O motor de downloads não foi encontrado. Instale o pacote completo do Cinevo.");
            if (engine == null || engine.HasExited) Start();
            var child = engine!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            JsonDocument response;
            try
            {
                var command = JsonSerializer.Serialize(new { method, payload }, Json);
                await child.StandardInput.WriteLineAsync(command.AsMemory(), timeout.Token);
                var line = await child.StandardOutput.ReadLineAsync(timeout.Token) ??
                    throw new IOException("O motor integrado foi encerrado.");
                response = JsonDocument.Parse(line);
            }
            catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException)
            {
                // A response interrupted halfway cannot be reused for another command.
                await StopAsync();
                token.ThrowIfCancellationRequested();
                throw new InvalidDataException("O motor integrado não respondeu. Tente novamente.", ex);
            }
            using (response)
            {
                if (response.RootElement.TryGetProperty("error", out var error))
                    throw new InvalidDataException(error.GetString() ?? "O motor integrado não concluiu a operação.");
                return response.RootElement.GetProperty("data").Deserialize<T>(Json)!;
            }
        }
        finally { commands.Release(); }
    }

    private void Start()
    {
        engine?.Dispose();
        var launch = new ProcessStartInfo(Path.Combine(EnginePath, "python.exe"))
        {
            WorkingDirectory = EnginePath, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        launch.ArgumentList.Add("-I");
        launch.ArgumentList.Add("-B");
        launch.ArgumentList.Add(Path.Combine(EnginePath, "worker.py"));
        launch.ArgumentList.Add(dataPath);
        if (Environment.GetEnvironmentVariable("CINEVO_TEST_HEADLESS") == "1")
            launch.ArgumentList.Add("--test-loopback");
        engine = Process.Start(launch) ?? throw new IOException("Não foi possível abrir o motor de downloads.");
        engine.BeginErrorReadLine();
    }

    private async Task StopAsync()
    {
        var child = engine;
        engine = null;
        if (child == null) return;
        using (child)
        {
            if (child.HasExited) return;
            try { child.StandardInput.Close(); } catch (IOException) { }
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { await child.WaitForExitAsync(wait.Token); }
            catch (OperationCanceledException)
            {
                try { child.Kill(); } catch (InvalidOperationException) { }
                await child.WaitForExitAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        closed = true;
        await commands.WaitAsync();
        try { await StopAsync(); }
        finally { commands.Release(); }
    }
}
