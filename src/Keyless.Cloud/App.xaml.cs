using System.Windows;
using System.Windows.Interop;

namespace Keyless.App;

public partial class App : Application
{
    private EventWaitHandle? _single;
    private RegisteredWaitHandle? _listener;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--self-test"])
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var check = new CloudWindow(root, false);
            new WindowInteropHelper(check).EnsureHandle();
            check.Close();
            Shutdown(0);
            return;
        }
        _single = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Keyless.Show.v1", out var first);
        if (!first) { _single.Set(); Shutdown(); return; }
        var window = new CloudWindow(Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "Keyless"), true);
        MainWindow = window;
        window.Closed += (_, _) => Shutdown();
        _listener = ThreadPool.RegisterWaitForSingleObject(_single, (_, _) =>
            Dispatcher.InvokeAsync(window.Restore), null, Timeout.Infinite, false);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _listener?.Unregister(null);
        _single?.Dispose();
        base.OnExit(e);
    }
}
