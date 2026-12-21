using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Keyless.InputCheck;

internal sealed class Probe
{
    internal const string Before = "A[key less]B", After = "A[Keyless]B";
    internal static readonly string[] Apps = { "Codex", "QQ", "微信", "Edge", "记事本" };
    private static readonly string[][] Names = {
        new[] { "codex", "chatgpt" }, new[] { "qq", "qqnt" }, new[] { "weixin", "wechat" },
        new[] { "msedge" }, new[] { "notepad" }
    };

    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    internal string Result = "尚未检查";
    internal string Details = "";
    internal bool Matched, Located, Caret, Tracked, Changed;
    private IntPtr window;
    private int pid;
    private int[]? id;
    private TextPatternRange? original;
    private static string Flag(bool yes) => yes ? "通过" : "未确认";
    internal static string Clean(string s) => s.TrimEnd('\r', '\n');

    // Only inspect a focused control in the selected foreground app on explicit request.
    // UIA data stays in this method. Never put a provider's text or exception into a report.
    internal static Probe Read(int index, IntPtr hwnd, Probe? prior, CancellationToken token)
    {
        var p = new Probe { window = hwnd };
        Probe Stop(string reason) { p.Result = reason; return p; }
        try
        {
            if (hwnd == IntPtr.Zero || hwnd != GetForegroundWindow()) return Stop("前台窗口已变化，请重新开始");
            GetWindowThreadProcessId(hwnd, out p.pid);
            using var app = Process.GetProcessById(p.pid);
            // Negative index reserved for the built-in self-test window in this process.
            if (index < 0 ? p.pid != Process.GetCurrentProcess().Id :
                !Names[index].Contains(app.ProcessName, StringComparer.OrdinalIgnoreCase))
                return Stop("请切到所选应用的空白测试框");
            if (prior != null && (p.pid != prior.pid || hwnd != prior.window))
                return Stop("目标窗口已变化，请重新开始");
            var version = "未知";
            try
            {
                var v = app.MainModule.FileVersionInfo;
                version = $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart}";
            }
            catch { /* version metadata is optional */ }
            p.Details = "程序文件版本 " + version;
            token.ThrowIfCancellationRequested();
            var field = AutomationElement.FocusedElement;
            if (field == null || field.Current.ProcessId != p.pid || !field.Current.HasKeyboardFocus)
                return Stop("无法确认焦点控件属于目标进程");
            if (!(field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is false))
                return Stop("密码属性为真或未知，已跳过");
            var type = field.Current.ControlType;
            if (type != ControlType.Edit && type != ControlType.Document)
                return Stop("控件未报告为 Edit 或 Document");
            p.id = field.GetRuntimeId();
            if (p.id == null || p.id.Length == 0) return Stop("无法确认控件身份");
            if (prior != null && (prior.id == null || !p.id.SequenceEqual(prior.id)))
                return Stop("输入框身份已变化，请重新开始");
            bool hasValue = field.TryGetCurrentPattern(ValuePattern.Pattern, out var value);
            bool hasText = field.TryGetCurrentPattern(TextPattern.Pattern, out var text);
            p.Details += $"\n{(type == ControlType.Edit ? "Edit" : "Document")}    ValuePattern {hasValue}    TextPattern {hasText}";
            if (hasValue && ((ValuePattern)value).Current.IsReadOnly) return Stop("只读控件，已跳过");
            if (!hasText) return Stop("没有 TextPattern，范围检查不可用");
            var tp = (TextPattern)text;
            var doc = tp.DocumentRange;
            if (doc.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is true)
                return Stop("只读文字范围，已跳过");
            bool Focused() => !token.IsCancellationRequested && hwnd == GetForegroundWindow()
                && field.Current.HasKeyboardFocus && !field.Current.IsPassword &&
                Automation.Compare(field, AutomationElement.FocusedElement);
            if (!Focused()) return Stop("焦点已变化，已停止");
            string expected = prior == null ? Before : After;
            string sample = Clean(doc.GetText(32));
            if (sample != expected) return Stop("未匹配固定样本，请检查大小写、空格及多余文字");
            string word = sample.Substring(2, sample.Length - 4);
            TextPatternRange? found = null;
            try { found = doc.FindText(word, false, false); p.Located = found?.GetText(16) == word; }
            catch { /* FindText is optional on some providers */ }
            try
            {
                var ranges = tp.GetSelection();
                if (ranges.Length == 1 && ranges[0].CompareEndpoints(TextPatternRangeEndpoint.Start,
                    ranges[0], TextPatternRangeEndpoint.End) == 0)
                {
                    var prefix = doc.Clone();
                    prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, ranges[0], TextPatternRangeEndpoint.Start);
                    var left = Clean(prefix.GetText(32));
                    p.Caret = sample.StartsWith(left, StringComparison.Ordinal);
                    if (p.Caret) p.Details += "\n光标偏移 " + left.Length;
                }
            }
            catch { /* No collapsed selection */ }
            if (!Focused()) return Stop("焦点已变化，已停止");
            if (prior == null) p.original = found;
            else
            {
                try
                {
                    p.Tracked = prior.Located && p.Located && prior.original!.GetText(16) == word &&
                        prior.original.Compare(found!);
                }
                catch { /* A replaced document may invalidate a retained range. */ }
                p.Changed = prior.Matched && word == "Keyless";
            }
            if (!Focused() || Clean(tp.DocumentRange.GetText(32)) != expected) return Stop("控件或文字不稳定，请重新测试");
            p.Matched = true;
            p.Details += $"\n样本读取 通过    光标 {Flag(p.Caret)}    定位 {Flag(p.Located)}";
            if (prior != null)
                p.Details += $"\n修改 {Flag(p.Changed)}    原范围跟随 {Flag(p.Tracked)}\n固定样本差异    key less → Keyless";
            return Stop(prior == null ? "第一次读取通过" :
                p.Tracked ? "原范围跟随成功" : "已读到修改，原范围跟随未确认");
        }
        catch (OperationCanceledException) { return Stop("已取消"); }
        catch { return Stop("控件失效或接口异常，未完成检查"); }
    }
}
