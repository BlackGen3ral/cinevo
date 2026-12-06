using System.IO;
using Forms = System.Windows.Forms;

namespace Cinevo;

public partial class MainWindow
{
    private Forms.NotifyIcon? downloadTray;
    private bool waitingIntegratedTorrentShutdown;

    private async Task ResumeIntegratedTorrentAsync()
    {
        if (closed || library.ExternalTorrentClient || !IntegratedTorrentClient.Available || !IntegratedTorrentClient.HasQueue) return;
        try { await GetTorrentClient().TransfersAsync(lifetime.Token); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException)
        {
            if (!closed) Status.Text = "A fila integrada está salva. Abra Downloads para tentar retomá-la.";
        }
    }

    private async Task StopIntegratedTorrentAsync()
    {
        if (integratedTorrents is not { } client) return;
        integratedTorrents = null;
        await client.DisposeAsync();
    }

    private bool KeepTorrentWindowClosed()
    {
        if (!library.TorrentBackground || library.ExternalTorrentClient || !IntegratedTorrentClient.Available) return false;
        if (downloadTray != null) return true;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir Cinevo", null, (_, _) => _ = Dispatcher.InvokeAsync(RestoreWindow));
        menu.Items.Add("Encerrar e salvar a fila", null, (_, _) => _ = Dispatcher.InvokeAsync(Close));
        var resource = typeof(MainWindow).Assembly.GetManifestResourceStream("Cinevo.Assets.cinevo.ico");
        using (resource)
        {
            using var icon = resource == null ? null : new System.Drawing.Icon(resource);
            downloadTray = new Forms.NotifyIcon
            {
                Icon = icon == null ? System.Drawing.SystemIcons.Application : (System.Drawing.Icon)icon.Clone(),
                Text = "Cinevo · downloads em segundo plano", ContextMenuStrip = menu, Visible = true
            };
        }
        downloadTray.DoubleClick += (_, _) => _ = Dispatcher.InvokeAsync(RestoreWindow);
        return true;
    }

    private void HideTorrentTray()
    {
        if (downloadTray == null) return;
        var icon = downloadTray.Icon;
        var menu = downloadTray.ContextMenuStrip;
        downloadTray.Dispose();
        menu?.Dispose();
        if (!ReferenceEquals(icon, System.Drawing.SystemIcons.Application)) icon?.Dispose();
        downloadTray = null;
    }

    internal async void RestoreWindow()
    {
        if (closed || waitingIntegratedTorrentShutdown) return;
        HideTorrentTray();
        if (webWindow is { HasExited: false } browser)
        {
            // The current browser window can still be selected from the taskbar.
            if (browser.MainWindowHandle != IntPtr.Zero) ShowBrowserWindow(browser.MainWindowHandle);
            return;
        }
        await OpenWebAsync();
        if (!closed && !webShown) { Show(); Activate(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    private static void ShowBrowserWindow(IntPtr window)
    {
        ShowWindowAsync(window, 9);
        SetForegroundWindow(window);
    }
}
