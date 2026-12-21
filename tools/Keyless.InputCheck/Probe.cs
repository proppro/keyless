using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Keyless.InputCheck;

internal sealed class Probe
{
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFullName(IntPtr process, ref uint length, StringBuilder fullName);

    internal string Result = "尚未检查";
    internal string Details = "";
    internal bool Matched, Anchor, Located, Caret, Tracked, Changed;
    internal int Step;
    private IntPtr window;
    private int pid;
    private int[]? id;
    private TextPatternRange? original;
    private string fixedWord = "";
    private static string Flag(bool yes) => yes ? "通过" : "未确认";
    private static string Clean(string s) => s.TrimEnd('\r', '\n');

    private static string VersionInfo(Process app)
    {
        var label = app.ProcessName;
        try
        {
            var v = app.MainModule.FileVersionInfo;
            label += $"  文件 {v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart}" +
                $"  产品 {v.ProductMajorPart}.{v.ProductMinorPart}.{v.ProductBuildPart}.{v.ProductPrivatePart}";
        }
        catch { label += "  文件版本未知"; }
        try
        {
            uint size = 512;
            var full = new StringBuilder((int)size);
            if (GetPackageFullName(app.Handle, ref size, full) == 0 &&
                Version.TryParse(full.ToString().Split('_')[1], out var version))
                label += "  包 " + version;
        }
        catch { /* Unpackaged or inaccessible metadata. */ }
        return label;
    }

    internal static string PasswordState(object? value) =>
        value is true ? "True" : value is false ? "False" : "未知";

    private static bool ExplicitlySafe(AutomationElement e) =>
        e.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is false;

    // Shallow structural hints only. Never redirect a read to another element.
    private static string Structure(AutomationElement e, int pid, CancellationToken token)
    {
        try
        {
            var walker = TreeWalker.RawViewWalker;
            var parent = walker.GetParent(e);
            var parentType = parent != null && parent.Current.ProcessId == pid
                ? parent.Current.ControlType.ProgrammaticName : "未知";
            int count = 0, editors = 0;
            var child = walker.GetFirstChild(e);
            while (child != null && count < 6)
            {
                token.ThrowIfCancellationRequested();
                if (child.Current.ProcessId != pid) break;
                var type = child.Current.ControlType;
                if (type == ControlType.Edit || type == ControlType.Document) editors++;
                count++;
                child = walker.GetNextSibling(child);
            }
            return $"\n父级 {parentType}  直系子控件 {count}{(child == null ? "" : "+")}  编辑类 {editors}" +
                (editors > 0 ? "\n可能聚焦在容器，请直接点击文字处重测" : "");
        }
        catch (Exception) when (!token.IsCancellationRequested) { return "\n无法确认控件层级"; }
    }

    // Rebuild a fresh UIA range using only the two boundaries, independent of
    // the previous provider range and independent of searching for the new word.
    private static TextPatternRange? Locate(TextPatternRange doc, Scenario plan, string word)
    {
        var left = doc.FindText(plan.Left, false, false);
        var right = doc.FindText(plan.Right, false, false);
        if (left == null || right == null || left.GetText(16) != plan.Left || right.GetText(16) != plan.Right)
            return null;
        var span = doc.Clone();
        span.MoveEndpointByRange(TextPatternRangeEndpoint.Start, left, TextPatternRangeEndpoint.End);
        span.MoveEndpointByRange(TextPatternRangeEndpoint.End, right, TextPatternRangeEndpoint.Start);
        return span.GetText(16) == word ? span : null;
    }

    internal static Probe Read(Target? target, Scenario plan, IntPtr hwnd, Probe? prior, CancellationToken token)
    {
        var p = new Probe { window = hwnd, Step = prior == null ? 0 : prior.Step + 1 };
        Probe Stop(string reason) { p.Result = reason; return p; }
        try
        {
            token.ThrowIfCancellationRequested();
            if (hwnd == IntPtr.Zero || hwnd != GetForegroundWindow()) return Stop("前台窗口已变化，请重新开始");
            GetWindowThreadProcessId(hwnd, out p.pid);
            using var app = Process.GetProcessById(p.pid);
            if (target == null ? p.pid != Process.GetCurrentProcess().Id : !target.Matches(app.ProcessName))
                return Stop("应用不匹配，请检查所选软件及当前前台窗口");
            if (prior != null && (p.pid != prior.pid || hwnd != prior.window))
                return Stop("目标窗口已变化，请重新开始");
            if (prior == null) p.Details = VersionInfo(app);
            var field = AutomationElement.FocusedElement;
            if (field == null || field.Current.ProcessId != p.pid || !field.Current.HasKeyboardFocus)
                return Stop("无法确认焦点控件属于目标进程");
            var type = field.Current.ControlType;
            var password = PasswordState(field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true));
            p.Details += $"\n{type.ProgrammaticName}  IsPassword {password}";
            if (password == "True") return Stop("密码控件，禁止读取");
            bool hasValue = field.TryGetCurrentPattern(ValuePattern.Pattern, out var value);
            bool hasText = field.TryGetCurrentPattern(TextPattern.Pattern, out var text);
            p.Details += $"\nValuePattern {hasValue}    TextPattern {hasText}";
            if (password != "False" || !hasText || type != ControlType.Edit && type != ControlType.Document)
            {
                if (hwnd == GetForegroundWindow() && field.Current.HasKeyboardFocus)
                    p.Details += Structure(field, p.pid, token);
                if (password != "False") return Stop("密码属性未知，仅检查结构，未读正文");
                if (!hasText) return Stop("聚焦控件无 TextPattern，未读正文");
                return Stop("控件不是 Edit 或 Document，未读正文");
            }
            p.id = field.GetRuntimeId();
            if (p.id == null || p.id.Length == 0) return Stop("无法确认控件身份");
            if (prior != null && (prior.id == null || !p.id.SequenceEqual(prior.id)))
                return Stop("输入框身份已变化，请重新开始");
            if (hasValue && ((ValuePattern)value).Current.IsReadOnly) return Stop("只读控件，已跳过");
            var tp = (TextPattern)text;
            var doc = tp.DocumentRange;
            if (doc.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is true)
                return Stop("只读文字范围，已跳过");
            bool Focused() => !token.IsCancellationRequested && hwnd == GetForegroundWindow()
                && field.Current.HasKeyboardFocus && ExplicitlySafe(field) &&
                Automation.Compare(field, AutomationElement.FocusedElement);
            if (!Focused()) return Stop("焦点或保护状态变化，已停止");
            string sample = Clean(doc.GetText(64));
            if (sample != plan.Sample(p.Step)) return Stop("与当前样本不符，请核对空格、大小写和步骤");
            p.Anchor = plan.TryLocate(sample, out var word);
            if (!p.Anchor || word != plan.Words[p.Step]) return Stop("无法唯一定位固定样本");
            p.fixedWord = word;
            TextPatternRange? found = null;
            try { found = Locate(doc, plan, word); p.Located = found != null; }
            catch { /* Providers may support reading without endpoint movement. */ }
            try
            {
                var ranges = tp.GetSelection();
                if (ranges.Length == 1 && ranges[0].CompareEndpoints(TextPatternRangeEndpoint.Start,
                    ranges[0], TextPatternRangeEndpoint.End) == 0)
                {
                    var prefix = doc.Clone();
                    prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, ranges[0], TextPatternRangeEndpoint.Start);
                    var left = Clean(prefix.GetText(64));
                    p.Caret = left == sample;
                    p.Details += $"\n光标偏移 {left.Length} / 预期末尾 {sample.Length}";
                }
            }
            catch { /* No collapsed selection. */ }
            if (!Focused()) return Stop("焦点已变化，已停止");
            p.original = prior == null ? found : prior.original;
            if (prior != null)
            {
                try
                {
                    p.Tracked = p.original != null && found != null &&
                        p.original.GetText(16) == word && p.original.Compare(found);
                }
                catch { /* Rerendering can invalidate the first range. */ }
                p.Changed = prior.Matched && prior.fixedWord != word;
            }
            if (!Focused() || Clean(tp.DocumentRange.GetText(64)) != sample) return Stop("控件或文字不稳定，请重新测试");
            p.Matched = true;
            p.Details += $"\n读取通过    光标末尾 {Flag(p.Caret)}\n文字锚点 {Flag(p.Anchor)}    UIA 重定位 {Flag(p.Located)}";
            if (prior != null)
            {
                p.Details += $"\n{prior.fixedWord} → {word}    原范围跟随 {Flag(p.Tracked)}";
                if (p.Step == 1 && plan.Words.Length == 2)
                    p.Details += "\n固定词对模拟复用 " + Flag(plan.Replay(prior.fixedWord, word));
            }
            return Stop(p.Located ? "锚点与 UIA 范围验证通过" : "文字锚点通过，UIA 重定位未确认");
        }
        catch (OperationCanceledException) { return Stop("已取消"); }
        catch { return Stop("控件失效或接口异常，未完成检查"); }
    }
}
