using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core.V2;

/// <summary>
/// Six automatic, zero-click application &amp; web-page tone scenarios ("打开即说，说完即写").
/// </summary>
public enum ToneScene
{
    General,
    InstantChat,
    AiCodingPrompt,
    FormalEmail,
    DocumentNotes,
    ShortSearch
}

/// <summary>
/// Distinguishes hosts where same-conversation identity can be reliably verified (Strong)
/// from multi-contact hubs where switching conversations cannot be observed (Weak).
/// </summary>
public enum AnchorStrength
{
    Weak,
    Strong
}

public sealed record WindowContextInfo(
    string AppName,
    nint WindowHandle,
    string WindowTitle,
    ToneScene ToneScene,
    Scene LegacyScene,
    string? ProjectName,
    string SessionKey,
    AnchorStrength AnchorStrength,
    string[] TitleTerms);

/// <summary>
/// Zero-privacy-risk foreground window metadata analyzer (v2.2 Improvements 1, 2, 3):
/// - Automatically maps desktop apps AND browser page titles to the right ToneScene (zero user clicks).
/// - Extracts up to 10 pure English/code identifiers &amp; filenames from window title as one-shot L1 hotwords
///   (never captures screenshots, never uploads Chinese personal/contact names).
/// - Produces privacy-safe hashed SessionKeys and Strong/Weak anchor classifications.
/// </summary>
public static partial class WindowContextExtractor
{
    public const int MaxTitleTerms = 10;

    // Matches technical identifiers, CamelCase, acronyms, filenames (DictationTarget.cs), PR-42, C++, .NET, GPT-5
    [GeneratedRegex(@"(?:\.NET|C\+\+|C#|[A-Za-z][A-Za-z0-9_.-]{1,36}(?:\.[A-Za-z0-9]{1,8})?)")]
    private static partial Regex TitleIdentifierRegex();

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "edge", "google", "chrome", "firefox", "mozilla", "brave", "arc", "browser",
        "visual", "studio", "code", "insiders", "window", "windows", "untitled", "new", "tab",
        "home", "settings", "app", "desktop", "client", "beta", "preview", "release", "debug",
        "the", "and", "for", "with", "from", "into", "page", "file", "edit", "view", "help",
        "http", "https", "www", "com", "org", "net", "cn", "io", "html", "htm", "exe", "tmp",
        "inbox", "mail", "chat", "work", "personal", "profile", "default", "document", "untitled"
    };

    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge", "chrome", "firefox", "arc", "brave", "opera", "vivaldi", "chromium"
    };

    private static readonly HashSet<string> GenericChatHubTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "微信", "wechat", "weixin", "企业微信", "wecom", "wxwork",
        "飞书", "feishu", "lark", "钉钉", "dingtalk", "qq", "tim", "slack", "discord", "telegram"
    };

    public static WindowContextInfo Analyze(
        string processName,
        string windowTitle,
        nint windowHandle,
        string? explicitConversationId = null,
        IReadOnlyDictionary<string, ToneScene>? perAppOverrides = null)
    {
        string app = (processName ?? "").Trim();
        string lowerApp = app.ToLowerInvariant();
        string title = (windowTitle ?? "").Trim();

        ToneScene tone = DetectToneScene(lowerApp, title, perAppOverrides);
        Scene legacy = MapLegacyScene(tone);
        string? project = ExtractProjectName(lowerApp, title);
        var (sessionKey, strength) = ResolveSessionAnchor(lowerApp, title, windowHandle, project, explicitConversationId);
        string[] titleTerms = ExtractTitleTerms(title, project);

        return new WindowContextInfo(
            AppName: app.Length == 0 ? "Unknown" : app,
            WindowHandle: windowHandle,
            WindowTitle: title,
            ToneScene: tone,
            LegacyScene: legacy,
            ProjectName: project,
            SessionKey: sessionKey,
            AnchorStrength: strength,
            TitleTerms: titleTerms);
    }

    public static ToneScene DetectToneScene(
        string lowerApp,
        string title,
        IReadOnlyDictionary<string, ToneScene>? overrides = null)
    {
        if (overrides != null && lowerApp.Length > 0 && overrides.TryGetValue(lowerApp, out var custom))
            return custom;

        // 1. Desktop app exact classification
        switch (lowerApp)
        {
            case "wechat" or "weixin" or "wecom" or "wxwork" or "qq" or "qqnt" or "tim"
                or "feishu" or "lark" or "dingtalk" or "slack" or "discord" or "telegram" or "teams" or "ms-teams":
                return ToneScene.InstantChat;

            case "codex" or "chatgpt" or "claude" or "cursor" or "code" or "code - insiders"
                or "windsurf" or "devenv" or "rider64" or "idea64" or "pycharm64" or "webstorm64"
                or "antigravity" or "zed" or "trae":
                return ToneScene.AiCodingPrompt;

            case "outlook" or "olk" or "foxmail" or "thunderbird" or "mailmaster":
                return ToneScene.FormalEmail;

            case "winword" or "wps" or "notion" or "obsidian" or "typora" or "onenote" or "logseq":
                return ToneScene.DocumentNotes;
        }

        // 2. Browser page-aware automatic classification (zero user setup!)
        if (BrowserProcesses.Contains(lowerApp))
        {
            string lt = title.ToLowerInvariant();
            if (lt.Contains("gmail") || lt.Contains("outlook") || lt.Contains("qq邮箱") ||
                lt.Contains("网易邮箱") || lt.Contains("163邮箱") || lt.Contains("foxmail") ||
                lt.Contains("proton mail") || lt.Contains("写信") || lt.Contains("compose"))
                return ToneScene.FormalEmail;

            if (lt.Contains("github") || lt.Contains("gitlab") || lt.Contains("chatgpt") ||
                lt.Contains("claude") || lt.Contains("codex") || lt.Contains("deepseek") ||
                lt.Contains("gemini") || lt.Contains("stackoverflow") || lt.Contains("pull request") ||
                lt.Contains("localhost"))
                return ToneScene.AiCodingPrompt;

            if (lt.Contains("notion") || lt.Contains("google docs") || lt.Contains("飞书文档") ||
                lt.Contains("腾讯文档") || lt.Contains("语雀") || lt.Contains("石墨") || lt.Contains("confluence"))
                return ToneScene.DocumentNotes;

            if (lt.Contains("微信") || lt.Contains("飞书") || lt.Contains("slack") ||
                lt.Contains("discord") || lt.Contains("telegram") || lt.Contains("teams"))
                return ToneScene.InstantChat;

            if (lt.Contains("新标签页") || lt.Contains("new tab") || lt.Contains("百度一下") ||
                lt.Contains("google search") || lt.Contains("bing") || lt.EndsWith("- google", StringComparison.Ordinal))
                return ToneScene.ShortSearch;
        }

        return ToneScene.General;
    }

    public static Scene MapLegacyScene(ToneScene tone) => tone switch
    {
        ToneScene.InstantChat => Scene.Chat,
        ToneScene.AiCodingPrompt => Scene.Editor,
        ToneScene.FormalEmail or ToneScene.DocumentNotes => Scene.Document,
        _ => Scene.General
    };

    /// <summary>
    /// Extracts project/workspace name from IDE window titles like "Dictation.cs - keyless - Visual Studio Code".
    /// </summary>
    public static string? ExtractProjectName(string lowerApp, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        if (lowerApp is "code" or "code - insiders" or "cursor" or "windsurf" or "trae")
        {
            var parts = title.Split(" - ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 3)
            {
                string candidate = parts[^2];
                if (candidate.Length is >= 2 and <= 48 && !StopWords.Contains(candidate))
                    return candidate;
            }
            if (parts.Length == 2 && parts[0].Length is >= 2 and <= 48 && !StopWords.Contains(parts[0]))
                return parts[0];
        }
        if (lowerApp is "devenv" or "rider64" or "idea64" or "pycharm64" or "webstorm64")
        {
            int dash = title.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 1 && dash <= 48)
            {
                string candidate = title[..dash].Trim();
                if (!StopWords.Contains(candidate)) return candidate;
            }
        }
        return null;
    }

    /// <summary>
    /// L1 zero-privacy-risk hotword extractor: pulls up to 10 pure English / code / technical tokens
    /// from the foreground window title without touching body text or screenshots.
    /// </summary>
    public static string[] ExtractTitleTerms(string windowTitle, string? projectName = null)
    {
        var results = new List<string>(MaxTitleTerms);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string raw)
        {
            if (results.Count >= MaxTitleTerms) return;
            string clean = raw.Trim('.', '-', '_', ' ');
            if (clean.Length is < 2 or > 36) return;
            if (StopWords.Contains(clean)) return;
            if (clean.All(char.IsDigit)) return;
            // Require at least 2 ASCII letters OR technical marker (CamelCase, dot-ext, +, #, digits mixed)
            int letters = clean.Count(char.IsAsciiLetter);
            if (letters < 2 && clean is not ("C++" or "C#")) return;
            // Skip all-lowercase plain short English filler words (<= 4 chars) unless they contain digits/symbols
            bool hasSpecial = clean.Any(c => char.IsAsciiLetterUpper(c) || char.IsDigit(c) || c is '.' or '+' or '#' or '_' or '-');
            if (!hasSpecial && clean.Length <= 4) return;
            if (seen.Add(clean)) results.Add(clean);
        }

        if (!string.IsNullOrWhiteSpace(projectName))
            TryAdd(projectName);

        if (!string.IsNullOrWhiteSpace(windowTitle))
        {
            foreach (Match m in TitleIdentifierRegex().Matches(windowTitle))
            {
                TryAdd(m.Value);
                // Also extract stem of filenames like "SessionCoordinator.cs" -> "SessionCoordinator"
                int dot = m.Value.IndexOf('.');
                if (dot >= 3 && dot < m.Value.Length - 1)
                    TryAdd(m.Value[..dot]);
                if (results.Count >= MaxTitleTerms) break;
            }
        }

        return results.ToArray();
    }

    private static (string SessionKey, AnchorStrength Strength) ResolveSessionAnchor(
        string lowerApp,
        string title,
        nint hwnd,
        string? project,
        string? explicitConversationId)
    {
        // 1. Explicit conversation/draft ID (e.g. in-app draft or verified host conversation ID) -> Strong!
        if (!string.IsNullOrWhiteSpace(explicitConversationId))
            return ($"{lowerApp}:conv:{HashShort(explicitConversationId)}", AnchorStrength.Strong);

        // 2. IDE with project workspace -> Strong!
        if (!string.IsNullOrWhiteSpace(project))
            return ($"{lowerApp}:proj:{HashShort(project)}", AnchorStrength.Strong);

        // 3. Standalone chat window (title is NOT generic hub name like "微信"/"飞书") -> Strong hashed key!
        if (lowerApp is "wechat" or "weixin" or "wecom" or "wxwork" or "qq" or "qqnt" or "feishu" or "lark" or "dingtalk" or "slack" or "discord")
        {
            if (title.Length > 0 && !GenericChatHubTitles.Contains(title))
                return ($"{lowerApp}:chat:{HashShort(title)}", AnchorStrength.Strong);
            return ($"{lowerApp}:hub:{hwnd}", AnchorStrength.Weak);
        }

        // 4. Codex / ChatGPT / Claude desktop with specific non-generic title -> Strong; generic title -> Weak
        if (lowerApp is "codex" or "chatgpt" or "claude")
        {
            bool generic = title.Length == 0 ||
                title.Equals("codex", StringComparison.OrdinalIgnoreCase) ||
                title.Equals("chatgpt", StringComparison.OrdinalIgnoreCase) ||
                title.Equals("claude", StringComparison.OrdinalIgnoreCase);
            if (!generic)
                return ($"{lowerApp}:task:{HashShort(title)}", AnchorStrength.Strong);
            return ($"{lowerApp}:hwnd:{hwnd}", AnchorStrength.Weak);
        }

        // 5. Document/Email apps with specific open document title -> Strong
        if (lowerApp is "winword" or "wps" or "notion" or "obsidian" or "typora" or "outlook" or "olk" or "foxmail")
        {
            if (title.Length >= 3)
                return ($"{lowerApp}:doc:{HashShort(title)}", AnchorStrength.Strong);
            return ($"{lowerApp}:hwnd:{hwnd}", AnchorStrength.Weak);
        }

        // 6. Browsers with specific page title (not blank/new tab) -> Strong per tab title
        if (BrowserProcesses.Contains(lowerApp))
        {
            string lt = title.ToLowerInvariant();
            bool generic = title.Length < 4 || lt.StartsWith("new tab") || lt.StartsWith("新标签页");
            if (!generic)
                return ($"{lowerApp}:page:{HashShort(title)}", AnchorStrength.Strong);
            return ($"{lowerApp}:hwnd:{hwnd}", AnchorStrength.Weak);
        }

        // 7. Other apps: strong only if window title is meaningful & specific
        if (title.Length >= 3)
            return ($"{lowerApp}:win:{hwnd}:{HashShort(title)}", AnchorStrength.Weak);
        return ($"{lowerApp}:hwnd:{hwnd}", AnchorStrength.Weak);
    }

    private static string HashShort(string value)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
    }
}
