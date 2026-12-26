using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Keyless.App;
using Keyless.App.Audio;
using Keyless.Core;

namespace Keyless.Probe;

internal static partial class UiChecks
{
    [DllImport("user32.dll")]
    private static extern int GetGuiResources(nint process, int flags);

    // Isolated services and offscreen windows only. No global keystrokes or live account.
    private static async Task StressDesktop(int cycles)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cycles, 1);
        var root = Directory.CreateTempSubdirectory("KeylessStress");
        try
        {
            var full = root.CreateSubdirectory("full");
            SeedMeasurement(full.FullName);
            var closed = new List<WeakReference>();
            await CheckModelRecovery(root.CreateSubdirectory("models").FullName);
            CheckStartupRecovery(root.CreateSubdirectory("settings").FullName, closed);
            await CheckInputRecovery(root.CreateSubdirectory("faults").FullName, closed);
            await StressPages(full.FullName, cycles, closed);
            await StressSessions(root.CreateSubdirectory("capture").FullName, cycles, closed);
            for (int i = 0; i < 12; i++)
            {
                CreateAndClose(full.FullName, closed);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            for (int i = 0; i < 4; i++)
            {
                await Task.Delay(200);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Collect();
            }
            int remaining = closed.Count(w => w.IsAlive);
            Console.WriteLine($"Closed windows: {closed.Count}, reachable after drain + GC: {remaining}, registered: {Application.Current.Windows.Count}");
            Require(remaining == 0 && Application.Current.Windows.Count == 0, "Closed window retained");
            Console.WriteLine("Desktop stress passed");
        }
        finally { root.Delete(true); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateAndClose(string root, List<WeakReference> closed)
    {
        var window = new CloudWindow(root, false, () => new TestCapture(), new SyntheticSpeech());
        closed.Add(new WeakReference(window));
        Show(window);
        window.OpenSettings("Capsule");
        window.UpdateLayout();
        window.Close();
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static void SampleRetention(int completed)
    {
        Collect();
        var metrics = new Dictionary<string, double> { ["cycles"] = completed };
        Memory(metrics, "sample");
        using var proc = Process.GetCurrentProcess();
        metrics["gdi"] = GetGuiResources(proc.Handle, 0);
        metrics["user"] = GetGuiResources(proc.Handle, 1);
        Console.WriteLine(JsonSerializer.Serialize(metrics));
    }

    private static async Task StressPages(string root, int cycles, List<WeakReference> closed)
    {
        var window = new CloudWindow(root, false, () => new TestCapture(), new SyntheticSpeech());
        closed.Add(new WeakReference(window));
        try
        {
            Show(window);
            Require(window.StatsHost.Child == null && window.PersonalPane.Child == null &&
                window.LexiconPane.Child == null && window.OptionsHost.Child == null &&
                window.CapsulePane.Child == null && window.ModelPicker.Child == null, "An inactive page loaded on startup");
            await ExercisePages(window, [], 4);
            await CheckVirtualRows(window, root);
            window.SelectPage("Stats");
            window.UpdateLayout();
            var field = window.StatsPane.Calendar;
            for (int slot = 0; slot < ActivityMap.Weeks * 7; slot++)
            {
                int actual = field.HitDay(new Point((slot / 7 + .5) * field.ActualWidth / ActivityMap.Weeks,
                    (slot % 7 + .5) * field.ActualHeight / 7));
                int expected = slot >= field.FirstSlot && slot <= field.LastSlot ? slot - field.FirstSlot : -1;
                Require(actual == expected, "Calendar coordinate shifted");
            }
            Require(field.Navigate(Key.Home) && field.SelectedSlot == field.FirstSlot && field.Navigate(Key.Right) &&
                field.SelectedSlot == field.FirstSlot + 7 && field.Navigate(Key.Up) && field.SelectedSlot == field.FirstSlot + 6 &&
                field.Navigate(Key.End) && field.SelectedSlot == field.LastSlot && !field.Navigate(Key.Tab), "Calendar keyboard");
            window.SelectPage("Dictate");
            window.UpdateLayout();
            Require(window.Week.IsVisible && window.Week.Day(6) == DateOnly.FromDateTime(DateTime.Now), "Weekly activity lost");
            await Task.Delay(400);
            SampleRetention(0);
            int completed = 0;
            while (completed < cycles)
            {
                int batch = Math.Min(20, cycles - completed);
                await ExercisePages(window, [], batch - 1);
                completed += batch;
                await Task.Delay(300);
                SampleRetention(completed);
            }
            window.SelectPage("Lexicon", "Book");
            var list = window.Library.LexiconList;
            list.SelectedIndex = 5;
            window.Library.BookQuery.Text = "Product090";
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var delete = Descendants<Button>(list).Single(b => b.Tag is "DeleteEntry");
            Require(System.Windows.Automation.AutomationProperties.GetName(delete).Contains("Product090"),
                "Stale row automation label");
            delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Library.BookQuery.Clear();
            window.UpdateLayout();
            var persisted = new PreferencesStore(Path.Combine(root, "settings.json")).Load(out _);
            Require(list.Items.Count == Writing.MaxRules - 1 && persisted.Words.Length == Writing.MaxRules - 1 &&
                !persisted.Words.Any(w => w.Written == "Product090"), "Recycled row removed a different term");
            Console.WriteLine($"Completed {completed * 10} measured page and filter operations plus setup. Calendar verified across 371 slots.");
        }
        finally { window.Close(); }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var item = VisualTreeHelper.GetChild(root, i);
            if (item is T typed) yield return typed;
            foreach (var child in Descendants<T>(item)) yield return child;
        }
    }

    private static async Task CheckVirtualRows(CloudWindow window, string root)
    {
        window.SelectPage("Lexicon", "Book");
        var book = window.Library;
        var list = book.LexiconList;
        window.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        int realized = Descendants<ListBoxItem>(list).Count();
        Console.WriteLine($"Dictionary: {list.Items.Count} entries, {realized} realized at first layout");
        Require(list.Items.Count == Writing.MaxRules && realized > 0 && realized < Writing.MaxRules / 2, "Virtualization inactive");
        list.ScrollIntoView(list.Items[list.Items.Count - 1]);
        window.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var last = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count - 1);
        var toggle = Descendants<Button>(last).Single(b => b.Tag is "BookAction");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var prefs = new PreferencesStore(Path.Combine(root, "settings.json"));
        Require(prefs.Load(out _).SharedNames.SequenceEqual(["Product001"]), "Recycled row applied to the wrong item");
        book.HotOnly.IsChecked = true;
        book.HotOnly.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(list.Items.Count == 1, "Hotword filter");
        book.AllWords.IsChecked = true;
        book.AllWords.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        book.BookQuery.Text = "Product001";
        window.UpdateLayout();
        Descendants<Button>(list).Single(b => b.Tag is "BookAction").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        book.BookQuery.Text = "NOT_PRESENT";
        Require(list.Items.Count == 0 && book.NoWords.IsVisible && prefs.Load(out _).SharedNames.Length == 0, "Empty search or toggle");
        book.BookQuery.Clear();
        Require(list.Items.Count == Writing.MaxRules, "Filter reset");
    }

    private static async Task CheckModelRecovery(string root)
    {
        string destination = Path.Combine(root, "installed");
        string staged = Path.Combine(root, "staging");
        string[] files = ["model.int8.onnx", "silero_vad.onnx", "tokens.txt"];
        string Read(string name) => File.ReadAllText(Path.Combine(destination, name));
        void Stage(string contents)
        {
            Directory.CreateDirectory(staged);
            foreach (var name in files) File.WriteAllText(Path.Combine(staged, name), contents);
        }
        Stage("before");
        OfflineSpeech.InstallVerified(staged, destination, files, default);
        Require(OfflineSpeech.Installed(destination), "Missing freshly installed model");
        File.WriteAllText(Path.Combine(destination, "keep.txt"), "unrelated");
        File.Delete(Path.Combine(destination, files[1]));
        Stage("after");
        try
        {
            OfflineSpeech.InstallVerified(staged, destination, files, new CancellationToken(true));
            throw new InvalidOperationException("Cancelled install accepted");
        }
        catch (OperationCanceledException) { }
        Require(Read(files[0]) == "before" && File.Exists(Path.Combine(staged, files[0])), "Cancellation changed files");
        using (File.Open(Path.Combine(destination, files[2]), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try
            {
                OfflineSpeech.InstallVerified(staged, destination, files, default);
                throw new InvalidOperationException("Expected a sharing violation");
            }
            catch (IOException) { }
        }
        Require(Read(files[0]) == "before" && Read(files[2]) == "before" && !OfflineSpeech.Installed(destination),
            "Failed replacement left a partial model");
        Stage("after");
        OfflineSpeech.InstallVerified(staged, destination, files, default);
        Require(files.All(n => Read(n) == "after") && Read("keep.txt") == "unrelated" &&
            Directory.GetFiles(destination).Length == files.Length + 1, "Retry left wrong model contents");
        var service = new OfflineSpeech(destination);
        Parallel.For(0, 64, _ => service.Dispose());
        try
        {
            await service.TranscribeAsync(new TestCapture().Read(default), new Preferences(), WritingStyle.Natural, _ => { }, default);
            throw new InvalidOperationException("Disposed offline provider accepted new work");
        }
        catch (ObjectDisposedException) { }
        Console.WriteLine("Model fixtures: install, cancel, locked destination, rollback, retry and 64 concurrent disposals passed.");
    }

    private static void CheckStartupRecovery(string root, List<WeakReference> closed)
    {
        string settings = Path.Combine(root, "settings.json");
        string days = Path.Combine(root, "dictation-days.json");
        File.WriteAllText(settings, "{broken");
        File.WriteAllText(days, "[broken");
        var window = new CloudWindow(root, false, () => new TestCapture(), new SyntheticSpeech());
        closed.Add(new WeakReference(window));
        try
        {
            Show(window);
            Require(window.Editor.IsEnabled && window.TotalWords.Text == "—", "Corrupt data should not block the editor");
            window.OpenSettings("Input");
            window.Options.SettingLong.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(File.ReadAllText(settings) == "{broken" && File.ReadAllText(days) == "[broken", "Damaged files overwritten");
        }
        finally { window.Close(); }
        File.Delete(days);
        new PreferencesStore(settings).Save(new Preferences { CloudKey = DictationKey.F8, Theme = AppTheme.Dark });
        var valid = new CloudWindow(root, false, () => new TestCapture(), new SyntheticSpeech());
        closed.Add(new WeakReference(valid));
        try
        {
            Show(valid);
            valid.OpenSettings("Input");
            Require(valid.DeviceSection.Child == null && valid.Options.CommandHint.Text == "F8 + 空格" &&
                valid.Options.Night.IsChecked == true, "Settings depend on visiting another tab first");
        }
        finally { valid.Close(); }
        Console.WriteLine("Damaged settings and statistics preserved; saved theme and hotkey restored on a new window.");
    }

    private enum Fault { Start, Stop, Dispose, None }

    private sealed class FaultyInput(Fault fault) : IAudioInput
    {
        private readonly TestCapture _source = new();
        internal int Releases { get; private set; }
        public float Level => _source.Level;
        public long LastFrameTicks => _source.LastFrameTicks;
        public bool CaptureEnded => _source.CaptureEnded;
        public void Start()
        {
            if (fault == Fault.Start) throw new InvalidOperationException("Injected device start failure");
            _source.Start();
        }
        public IAsyncEnumerable<float[]> Read(CancellationToken token) => _source.Read(token);
        public void Stop()
        {
            if (fault == Fault.Stop) throw new InvalidOperationException("Injected device stop failure");
            _source.Stop();
        }
        public void Dispose()
        {
            Releases++;
            _source.Dispose();
            if (fault == Fault.Dispose) throw new InvalidOperationException("Injected device disposal failure");
        }
    }

    private static async Task CheckInputRecovery(string root, List<WeakReference> closed)
    {
        var speech = new SyntheticSpeech { Source = "恢复成功。" };
        var fault = Fault.None;
        FaultyInput? input = null;
        var window = new CloudWindow(root, false, () => input = new FaultyInput(fault), speech);
        closed.Add(new WeakReference(window));
        try
        {
            Show(window);
            foreach (var next in new[] { Fault.Start, Fault.Stop, Fault.Dispose, Fault.None })
            {
                fault = next;
                window.Editor.Text = "保留草稿";
                var active = window.BeginAsync(false);
                if (fault != Fault.Start)
                {
                    await WaitForCapture(window);
                    window.End(false);
                }
                await active.WaitAsync(TimeSpan.FromSeconds(5));
                Require(input?.Releases == 1 && !window.Editor.IsReadOnly && !window.CaptureReady,
                    $"Device {fault} failed to return to idle");
                Require(window.Editor.Text == (fault is Fault.Start or Fault.Stop ? "保留草稿" : speech.Source),
                    $"Device {fault} lost text");
            }
            Console.WriteLine("Injected device start, stop and disposal failures recovered; next trial succeeded.");
        }
        finally { window.Close(); }
    }

    private static async Task StressSessions(string root, int cycles, List<WeakReference> closed)
    {
        var speech = new SyntheticSpeech { Source = "今天测试听写。" };
        TestCapture? capture = null;
        var window = new CloudWindow(root, false, () => capture = new TestCapture(), speech);
        closed.Add(new WeakReference(window));
        try
        {
            Show(window);
            int success = 0, cancelled = 0, failed = 0;
            for (int i = 0; i < cycles; i++)
            {
                const string original = "手改草稿";
                window.Editor.Text = original;
                speech.Fail = i % 3 == 2;
                bool cancel = i % 3 == 1;
                var active = window.BeginAsync(false);
                await WaitForCapture(window);
                await window.BeginAsync(false);
                window.End(cancel);
                window.End(cancel);
                await active.WaitAsync(TimeSpan.FromSeconds(5));
                Require(capture?.Disposed == true && !window.Editor.IsReadOnly && !window.RecordingCapsuleVisible,
                    "Capture or editor leaked");
                string expected = cancel || speech.Fail ? original : speech.Source;
                speech.Revise?.Invoke("过期的识别结果");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Require(window.Editor.Text == expected, "Stale preview or failed rollback");
                if (cancel) cancelled++;
                else if (speech.Fail) failed++;
                else success++;
            }
            var day = new DictationStatsStore(Path.Combine(root, "dictation-days.json")).Load(DateOnly.FromDateTime(DateTime.Now));
            Require(day?.Total(1).Sessions == success, "Cancelled or failed sessions counted");
            Console.WriteLine($"Synthetic trials: {success} committed, {cancelled} cancelled, {failed} injected failures; captures released and late callbacks ignored.");
        }
        finally { window.Close(); }
    }
}
