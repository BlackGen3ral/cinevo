using System.Threading;
using System.Windows;
using System.Windows.Interop;
namespace Cinevo;
public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? activationWait;
    protected override void OnStartup(StartupEventArgs e)
    {
        if (!e.Args.Contains("--after-update") && Mutex.TryOpenExisting("Cinevo.Setup", out var setup))
        {
            setup.Dispose();
            Shutdown();
            return;
        }
        var testProfile = Environment.GetEnvironmentVariable("CINEVO_TEST_DATA");
        var suffix = string.IsNullOrEmpty(testProfile) ? "" : ".Test." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(testProfile)))[..12];
        instance = new Mutex(true, "Local\\Cinevo.Desktop" + suffix, out var first);
        var activationName = "Local\\Cinevo.Activate" + suffix;
        if (!first)
        {
            if (EventWaitHandle.TryOpenExisting(activationName, out var running)) { using (running) running.Set(); }
            else MessageBox.Show("O Cinevo já está aberto.", "Cinevo");
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, args) => { MessageBox.Show("Não foi possível concluir a operação.\n" + args.Exception.Message, "Cinevo"); args.Handled = true; };
        base.OnStartup(e);
        var window = new MainWindow();
        if (!window.IsReady) return;
        MainWindow = window;
        activate = new EventWaitHandle(false, EventResetMode.AutoReset, activationName);
        activationWait = ThreadPool.RegisterWaitForSingleObject(activate,
            (_, _) => _ = Dispatcher.InvokeAsync(window.RestoreWindow), null, Timeout.Infinite, false);
        new WindowInteropHelper(window).EnsureHandle();
        window.Start();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        activationWait?.Unregister(null);
        activate?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
