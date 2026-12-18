using System.Windows;
using System.Windows.Interop;
using Keyless.Core;

namespace Keyless.App;

public partial class App : Application
{
    private EventWaitHandle? _showWindow;
    private RegisteredWaitHandle? _listener;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--self-test"])
        {
            _ = TestPackageAsync();
            return;
        }
        bool tray = e.Args is ["--tray"];
        _showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Keyless.Show.v1", out var first);
        if (!first)
        {
            if (!tray) _showWindow.Set();
            Shutdown();
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        _listener = ThreadPool.RegisterWaitForSingleObject(_showWindow,
            (_, _) => Dispatcher.InvokeAsync(window.Restore), null, Timeout.Infinite, false);
        if (tray) _ = window.StartInTrayAsync();
        else window.Show();
    }

    // Check the packaged WPF resources and native model runtime without opening the microphone,
    // writing user preferences, registering shortcuts or showing a tray icon.
    private async Task TestPackageAsync()
    {
        int status = 1;
        try
        {
            var store = new PreferencesStore(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json"));
            var window = new MainWindow(store, _ => throw new InvalidOperationException(), false);
            new WindowInteropHelper(window).EnsureHandle();
            Keyless.Speech.ModelFiles.Verify(Path.Combine(AppContext.BaseDirectory, "models"));
            await window.LoadEngineAsync();
            status = window.EngineReady ? 0 : 2;
            window.PrepareShutdown();
            window.Close();
        }
        finally { Shutdown(status); }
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
