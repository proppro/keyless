using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Keyless.App;
using Keyless.Core;

namespace Keyless.Probe;

internal static partial class UiChecks
{
    // All input is synthetic. No global hooks, tray, device, network or access to the user's profile.
    private static int MeasureSuite(string destination, int count, string? package,
        string? reference = null, string? referencePackage = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var output = Directory.CreateDirectory(destination);
        if (output.EnumerateFileSystemInfos().Any()) throw new IOException("Choose an empty output directory.");
        StreamWriter Open(string subdirectory)
        {
            var path = subdirectory.Length == 0 ? output : output.CreateSubdirectory(subdirectory);
            return new StreamWriter(Path.Combine(path.FullName, "results.jsonl")) { AutoFlush = true };
        }

        using var candidate = Open(reference == null ? "" : "optimized/metrics");
        using var control = reference == null ? null : Open("control/metrics");
        for (int i = 0; i <= count; i++)
        {
            foreach (string profile in i % 2 == 0 ? new[] { "empty", "full" } : new[] { "full", "empty" })
            {
                // Alternate which binary runs first, independently for both profiles.
                bool referenceFirst = (i / 2 + (profile == "full" ? 1 : 0)) % 2 == 0;
                if (control != null && referenceFirst) Sample(reference!, referencePackage, control, profile, i);
                Sample(Environment.ProcessPath!, package, candidate, profile, i);
                if (control != null && !referenceFirst) Sample(reference!, referencePackage, control, profile, i);
            }
        }
        return 0;
    }

    private static void Sample(string executable, string? package, StreamWriter writer, string profile, int i)
    {
        var root = Directory.CreateTempSubdirectory("KeylessMetrics");
        try
        {
            if (profile == "full") SeedMeasurement(root.FullName);
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--metric-child");
            start.ArgumentList.Add(root.FullName);
            start.ArgumentList.Add(profile);
            start.ArgumentList.Add(Stopwatch.GetTimestamp().ToString());
            RunMeasurement(start);
            var data = JsonSerializer.Deserialize<Dictionary<string, double>>(
                File.ReadAllBytes(Path.Combine(root.FullName, "sample.json")))!;
            if (package != null && profile == "empty")
            {
                var probe = new ProcessStartInfo(Path.GetFullPath(package), "--self-test") { UseShellExecute = false };
                long tick = Stopwatch.GetTimestamp();
                RunMeasurement(probe);
                data["portableSelfTestMs"] = Ms(tick);
            }
            writer.WriteLine(JsonSerializer.Serialize(new { iteration = i, profile, utc = DateTime.UtcNow, data }));
            Console.WriteLine($"{i} {profile}: first render {data["renderMs"]:F1} ms, private {data["startPrivateMiB"]:F1} MiB");
        }
        finally { root.Delete(true); }
    }

    private static void RunMeasurement(ProcessStartInfo info)
    {
        using var child = Process.Start(info)!;
        if (!child.WaitForExit(90000))
        {
            child.Kill(true);
            child.WaitForExit();
            throw new TimeoutException("Desktop probe stalled");
        }
        Require(child.ExitCode == 0, "Desktop measurement failed");
    }

    private static void SeedMeasurement(string directory)
    {
        var words = Enumerable.Range(1, Writing.MaxRules).Select(i => new WordRule($"项目代号{i:000}", $"Product{i:000}")).ToArray();
        new PreferencesStore(Path.Combine(directory, "settings.json")).Save(new Preferences
            { Words = words, Mode = DictationMode.Structured, Capsule = CapsuleStyle.Companion });
        var today = DateOnly.FromDateTime(DateTime.Now);
        var days = Enumerable.Range(0, 365).ToDictionary(i => today.AddDays(-i), i => new DictationDay(200 + i * 19 % 1201, 45000 + i * 50, i % 18 + 1));
        File.WriteAllBytes(Path.Combine(directory, "dictation-days.json"), JsonSerializer.SerializeToUtf8Bytes(days));
    }

    private static double Ms(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    private static void Memory(Dictionary<string, double> data, string phase)
    {
        using var process = Process.GetCurrentProcess();
        data[phase + "PrivateMiB"] = process.PrivateMemorySize64 / 1048576d;
        data[phase + "WorkingMiB"] = process.WorkingSet64 / 1048576d;
        data[phase + "AllocatedMiB"] = GC.GetTotalAllocatedBytes(true) / 1048576d;
        data[phase + "HeapMiB"] = GC.GetTotalMemory(false) / 1048576d;
        data[phase + "Handles"] = process.HandleCount;
        data[phase + "CpuMs"] = process.TotalProcessorTime.TotalMilliseconds;
    }

    private static async Task MeasureDesktop(string directory, string profile, long launched)
    {
        var data = new Dictionary<string, double>();
        long start = Stopwatch.GetTimestamp();
        var window = new CloudWindow(directory, false, () => new TestCapture(), profile == "full" ? new SyntheticSpeech() : null);
        double constructor = Ms(start);
        try
        {
            var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.ContentRendered += (_, _) => rendered.TrySetResult();
            Show(window);
            double layout = Ms(launched);
            await rendered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            data["renderMs"] = Ms(launched);
            data["layoutMs"] = layout;
            data["constructorMs"] = constructor;
            data["dpi"] = VisualTreeHelper.GetDpi(window).PixelsPerInchX;
            data["width"] = window.ActualWidth;
            data["height"] = window.ActualHeight;
            Require(window.Home.IsVisible && window.Editor.IsVisible && window.Editor.IsEnabled, "First usable editor missing");
            await Task.Delay(1000);
            Memory(data, "start");
            if (profile == "full")
            {
                Require(window.WordCount.Text == Writing.MaxRules.ToString(), "Wrong word fixture");
                await ExercisePages(window, data, 8);
                await Task.Delay(300);
                Memory(data, "used");
                data["retainedMiB"] = GC.GetTotalMemory(true) / 1048576d;
                MeasureText(directory, data);
            }
            File.WriteAllBytes(Path.Combine(directory, "sample.json"), JsonSerializer.SerializeToUtf8Bytes(data));
        }
        finally { window.Close(); }
    }

    private static async Task ExercisePages(CloudWindow window, Dictionary<string, double> data, int repeats)
    {
        // Includes UI work through dispatcher idle, not the duration of the visual transition.
        async Task Visit(int pass, string name, Action change)
        {
            long start = Stopwatch.GetTimestamp();
            change();
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            data[$"{name}.{pass}"] = Ms(start);
        }
        for (int i = 0; i <= repeats; i++)
        {
            long allocated = GC.GetTotalAllocatedBytes(true);
            long tick = Stopwatch.GetTimestamp();
            await Visit(i, "stats", () => window.SelectPage("Stats"));
            Require(window.StatsPane.IsVisible && window.StatsPane.Maximum.Text.Length != 0, "Missing chart");
            await Visit(i, "personal", () => window.SelectPage("Personal"));
            Require(window.PersonalPane.IsVisible && window.Overview.DayWords.Text.Contains("200"), "Missing calendar");
            await Visit(i, "settings", () => window.OpenSettings("Input"));
            Require(window.Options.DirectMode.IsVisible, "Missing delivery settings");
            await Visit(i, "profile", () => window.OpenSettings("Profile"));
            Require(window.ProfileEditor.FriendChoices.Children.Count == 8, "Missing characters");
            await Visit(i, "models", () => window.OpenSettings("Doubao"));
            Require(window.Models.DoubaoSection.IsVisible, "Missing recognition settings");
            await Visit(i, "words", () => window.SelectPage("Lexicon", "Book"));
            Require(window.Library.BookQuery.IsVisible, "Missing dictionary");
            await Visit(i, "filter", () => window.Library.BookQuery.Text = "Product122");
            Require(!window.Library.NoWords.IsVisible, "Missing search result");
            await Visit(i, "clear", () => window.Library.BookQuery.Clear());
            await Visit(i, "memory", () => window.SelectPage("Lexicon", "Chat"));
            await Visit(i, "home", () => window.SelectPage("Dictate"));
            data[$"cycle.{i}"] = Ms(tick);
            data[$"cycleMiB.{i}"] = (GC.GetTotalAllocatedBytes(true) - allocated) / 1048576d;
            await Task.Delay(40);
        }
    }

    private static void MeasureText(string directory, Dictionary<string, double> data)
    {
        var settings = new PreferencesStore(Path.Combine(directory, "settings.json")).Load(out bool recovered);
        Require(!recovered, "Invalid fixture");
        var writer = new Writing(settings.Words, true);
        string[] samples =
        [
            "今天下午三点在会议室碰面。",
            "嗯，帮我把项目代号122同步到git hub，并且。保留原有的说明。",
            "有三件事，第一，修复标点。第二，检查图标。第三，更新记录。",
            "请不要改动 https://example.org/v1.2/a 和 `data.json`。但是。这里要留空。",
            string.Concat(Enumerable.Repeat("先确认会议时间，再把材料发给同事。还有一个问题是下周的日程需要调整，并且。记得同步给所有人。", 5))
        ];
        int Run(int count)
        {
            int length = 0;
            for (int i = 0; i < count; i++)
            {
                var draft = settings.FinalizeDictation(writer, samples[i % samples.Length], Scene.Editor);
                length += AutomaticWriting.Apply(draft, settings).Length;
            }
            return length;
        }
        int check = Run(250);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long tick = Stopwatch.GetTimestamp();
        int total = Run(2000);
        data["formatMs"] = Ms(tick);
        data["formatBytes"] = (GC.GetAllocatedBytesForCurrentThread() - bytes) / 2000d;
        Require(total > 0 && total == 8 * check, "Inconsistent formatting");
        data["formatCharacters"] = total;
    }
}
