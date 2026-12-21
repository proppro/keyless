using System.Diagnostics;
using Keyless.Core;

// Offline benchmark. Build once per revision, run Release with DOTNET_TieredCompilation=0.
// Measure steady-state time and current-thread managed allocations, not process RSS.
Console.WriteLine($"Core {typeof(PersonalAI).Assembly.GetName().Version} | {Environment.Version}");
var prefs = new Preferences();
const string sentence = "这次更新保留原来的界面和操作方式，重点检查录音结束后的输入体验。";
string paragraph = string.Concat(Enumerable.Repeat(sentence, 50));
int middle = paragraph.Length / 2;
string corrected = paragraph.Remove(middle, 1).Insert(middle, "本");
string changed = paragraph.Replace("更新", "升级").Replace("检查", "验证");
string noBreak = string.Concat(Enumerable.Repeat("请帮我核对这份项目材料中的关键内容", 100));
var notes = Enumerable.Range(0, 499).Select(i => new PersonalNote("专名", $"Project{i}", $"Project{i}"))
    .Append(new("纠错", "吉米妮", "Gemini")).ToArray();
var memory = new MemoryBook(notes, _ => { });
var writer = new Writing([], true);
string[] dictations = ["请用吉米妮检查文件。", "让吉米妮确认进度。", "打开吉米妮。"];
int turn = 0;
Measure("short correction", () => PersonalAI.SafeToInsert("稍后在检查一次。", "稍后再检查一次。"));
Measure($"one edit / {paragraph.Length} chars", () => PersonalAI.SafeToInsert(paragraph, corrected));
Measure("distributed edits", () => PersonalAI.SafeToInsert(paragraph, changed));
Measure($"sensitivity / {noBreak.Length} chars", () => PersonalAI.ShouldCorrect(noBreak));
Measure("list formatting", () => AutomaticWriting.Apply("首先检查语音输入，然后优化设置，最后发布更新。", prefs).Contains("3."));
Measure("paragraph formatting", () => AutomaticWriting.Apply(paragraph, prefs).Contains('\n'));
Measure("dictionary / 500 notes", () =>
    memory.Apply(dictations[turn++ % dictations.Length], Scene.Editor, prefs, writer).Contains("Gemini"));
Measure("context / 500 notes", () => memory.Relevant("使用吉米妮", Scene.Editor).First().Value == "Gemini");

static void Measure(string name, Func<bool> action)
{
    for (int i = 0; i < 5; i++) Run(1);
    int batch = 1;
    while (Run(batch) < 10 && batch < 65536) batch *= 2;
    var times = new double[7];
    var bytes = new long[7];
    for (int i = 0; i < times.Length; i++)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        times[i] = Run(batch) * 1000 / batch;
        bytes[i] = (GC.GetAllocatedBytesForCurrentThread() - start) / batch;
    }
    Array.Sort(times);
    Array.Sort(bytes);
    Console.WriteLine($"{name,-30} {times[3],11:F3} us {bytes[3],10} B/op");

    double Run(int count)
    {
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
            if (!action()) throw new InvalidOperationException(name);
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
}
