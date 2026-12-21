using System;

namespace Keyless.InputCheck;

// No user text in a scenario. The expected word is deliberately NOT an input to TryLocate.
internal sealed class Scenario
{
    internal static readonly Scenario[] All =
    {
        new("英文纠错", "A[", "]B", "key less", "Keyless"),
        new("中文专名", "请打开「", "」看看", "吉米妮", "Gemini"),
        new("连续增删", "检查[", "]版本", "Key", "Keyless", "Keyles", "Keyless"),
        new("已有前后文", "这次用", "开发。", "key less", "Keyless") { Prefix = "Keyless 已安装，", Suffix = "保留后文" }
    };
    internal readonly string Name, Left, Right;
    internal readonly string[] Words;
    Scenario(string name, string left, string right, params string[] words)
    {
        Name = name; Left = left; Right = right; Words = words;
    }
    private string Prefix = "", Suffix = "";
    public override string ToString() => Name;
    internal string Sample(int step) => Prefix +
        Left + Words[step] + Right + Suffix;

    internal bool TryLocate(string text, out string word)
    {
        word = "";
        int left = text.IndexOf(Left, StringComparison.Ordinal);
        int end = text.IndexOf(Right, StringComparison.Ordinal);
        if (left < 0 || end <= left + Left.Length ||
            left != text.LastIndexOf(Left, StringComparison.Ordinal) ||
            end != text.LastIndexOf(Right, StringComparison.Ordinal)) return false;
        word = text.Substring(left + Left.Length, end - left - Left.Length);
        return true;
    }

    // Only replay this fixed test pair, never persist a rule or send it to Keyless.
    internal bool Replay(string original, string correction) =>
        original == Words[0] && correction == Words[1] &&
        ("示例：" + original + "。").Replace(original, correction) == "示例：" + Words[1] + "。";
}

internal sealed class Target
{
    internal static readonly Target[] All =
    {
        new("Codex", "codex", "chatgpt"), new("QQ", "qq", "qqnt"), new("微信", "weixin", "wechat"),
        new("Edge", "msedge"), new("记事本", "notepad"), new("Chrome", "chrome"),
        new("Antigravity", "antigravity", "antigravity insiders"),
        new("Gemini 网页 / PWA", "chrome", "msedge", "firefox", "brave"),
        new("Gemini 桌面", "gemini"), new("Firefox", "firefox"), new("Brave", "brave"),
        new("ChatGPT", "chatgpt", "codex"), new("VS Code", "code", "code - insiders"),
        new("Cursor", "cursor"), new("Windsurf", "windsurf"), new("企业微信", "wxwork", "wecom"),
        new("飞书", "feishu", "lark"), new("钉钉", "dingtalk"), new("Telegram", "telegram"),
        new("Discord", "discord"), new("Slack", "slack"), new("Word", "winword"), new("WPS 文字", "wps")
    };
    internal readonly string Label;
    private readonly string[] processes;
    Target(string label, params string[] processes) { Label = label; this.processes = processes; }
    internal bool Matches(string name) => Array.Exists(processes, p => string.Equals(name, p, StringComparison.OrdinalIgnoreCase));
    public override string ToString() => Label;
}
