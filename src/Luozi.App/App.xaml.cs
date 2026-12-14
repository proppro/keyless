using System.Windows;

namespace Luozi.App;

public partial class App : Application
{
    private EventWaitHandle? _showWindow;
    private RegisteredWaitHandle? _listener;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Luozi.Show.v1", out var first);
        if (!first)
        {
            _showWindow.Set();
            Shutdown();
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        _listener = ThreadPool.RegisterWaitForSingleObject(_showWindow,
            (_, _) => Dispatcher.InvokeAsync(window.Restore), null, Timeout.Infinite, false);
        window.Show();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        (MainWindow as MainWindow)?.PrepareShutdown();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _listener?.Unregister(null);
        _showWindow?.Dispose();
        base.OnExit(e);
    }
}
