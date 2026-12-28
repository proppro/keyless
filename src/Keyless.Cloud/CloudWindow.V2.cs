using System.Security.Cryptography;
using System.Windows;
using Keyless.App.Native;
using Keyless.Core;
using Keyless.Core.V2;

namespace Keyless.App;

public partial class CloudWindow
{
    private UnifiedLexicon _v2Lexicon = new();
    private HistoryStore _v2History = new();
    private readonly ContextResolver _v2Context = new();
    private readonly ResultInbox _v2Inbox = new();
    private readonly DiagnosticsRing _v2Diagnostics = new();
    private RememberReceipt? _lastRememberReceipt;
    private (Guid ResultId, string AppName, string RawText, string FinalText, int ClearGeneration, DateTimeOffset DeliveredUtc)? _lastExternalDelivery;

    private static byte[] ProtectLocal(byte[] plain) =>
        ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);

    private static byte[] UnprotectLocal(byte[] cipher) =>
        ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);

    private void InitV2Engine(string root)
    {
        // Store v2 data strictly in user data directory (never inside portable install directory).
        _v2Lexicon = new UnifiedLexicon(Path.Combine(root, "lexicon-v2.dat"), ProtectLocal, UnprotectLocal);
        _v2History = new HistoryStore(Path.Combine(root, "history-v2.dat"), ProtectLocal, UnprotectLocal);

        // D30: Migrate existing legacy words preserving prior cloud-sharing limits
        // (words not previously in SharedNames stay localOnly; new v2 terms follow D22).
        var sharedLegacy = new HashSet<string>(_prefs.SharedNames, StringComparer.OrdinalIgnoreCase);
        foreach (var rule in _prefs.Words)
        {
            try
            {
                bool localOnly = !sharedLegacy.Contains(rule.Written);
                if (string.Equals(rule.Heard, rule.Written, StringComparison.OrdinalIgnoreCase))
                    _v2Lexicon.AddManual(rule.Written, TermScope.Global, "", localOnly: localOnly);
                else
                    _v2Lexicon.AddManualRelation(rule.Heard, rule.Written, alwaysReplace: true, TermScope.Global, "", localOnly: localOnly);
            }
            catch { /* Ignore invalid legacy rule during migration. */ }
        }
    }

    private void ToggleDirectWrite(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        bool next = !_prefs.InsertAtCursor;
        Notify(SavePreferences(_prefs with { InsertAtCursor = next }) ??
            (next ? "已开启：直接写入当前应用输入框" : "已切换：仅在 Keyless 展示预览"));
    }

    private void RememberFocusedSelection()
    {
        var focused = InputTarget.DictationWatch.TryReadFocusedSelection();
        if (focused is not var (selected, process))
        {
            Notify("请先在可编辑框中选中要记住的词");
            return;
        }
        string app = process ?? "";
        var now = DateTimeOffset.UtcNow;
        Guid? relResultId = null;
        string? origInserted = null;
        if (_lastExternalDelivery is { } last &&
            now - last.DeliveredUtc <= TimeSpan.FromSeconds(30) &&
            last.AppName.Equals(app, StringComparison.OrdinalIgnoreCase))
        {
            relResultId = last.ResultId;
            origInserted = last.FinalText;
        }

        var receipt = _v2Lexicon.RememberExplicit(
            selectedWord: selected,
            resultId: relResultId,
            originalInsertedText: origInserted,
            currentObservedText: null,
            selectionStartInObserved: null,
            appName: app,
            projectName: null,
            nowUtc: now);

        if (receipt == null)
        {
            Notify("该内容无法加入词典");
            return;
        }

        _lastRememberReceipt = receipt;
        string msg = receipt.Heard != null
            ? $"已记住：{receipt.Heard} → {receipt.Written}"
            : $"已记住：{receipt.Written}";
        Notify(msg);
        Overlay.ShowNotice(msg, 2400);
    }

    private void RecordV2Outcome(
        Guid sessionId,
        Guid resultId,
        string appName,
        string windowTitle,
        string? conversationId,
        string rawText,
        string baseText,
        string finalText,
        TextChoice choice,
        DeliveryDisposition disposition,
        string[] reasons,
        long elapsedMs,
        long audioMs,
        long asrTailMs,
        long editMs,
        int termCount,
        int contextCount)
    {
        var now = DateTimeOffset.UtcNow;
        var record = new ResultRecord(resultId, sessionId, now, appName, rawText, baseText, finalText, choice, disposition, reasons);
        _v2Inbox.Add(record, now);

        if (!string.IsNullOrWhiteSpace(finalText) &&
            disposition is not (DeliveryDisposition.Blocked or DeliveryDisposition.Cancelled or DeliveryDisposition.Failed))
        {
            _v2History.Record(new Keyless.Core.V2.HistoryEntry(
                resultId, sessionId, now, appName, windowTitle, conversationId,
                rawText, finalText, null, choice, disposition), now);
        }

        _v2Diagnostics.Record(new DiagnosticsRecord(
            sessionId, "Ended", elapsedMs, audioMs, asrTailMs, editMs,
            termCount, contextCount, choice, disposition, reasons, now));
    }

    private async Task WatchExternalEditV2Async(
        InputTarget.DictationWatch watch,
        Guid resultId,
        string appName,
        string rawText,
        string deliveredText,
        Guid[] appliedRelationIds,
        AppContextInfo legacyContext)
    {
        int expectedGen = _v2History.ClearGeneration;
        _lastExternalDelivery = (resultId, appName, rawText, deliveredText, expectedGen, DateTimeOffset.UtcNow);
        using var pending = _watch = new CancellationTokenSource();
        try
        {
            await watch.WatchAsync(deliveredText, final =>
            {
                if (pending.IsCancellationRequested || _exiting || _watch != pending) return;
                if (final == deliveredText) return;
                var now = DateTimeOffset.UtcNow;
                bool learned = _v2Lexicon.ObserveExternalEdit(
                    resultId, rawText, deliveredText, final, appName, projectName: null, now, appliedRelationIds);
                _v2History.TryAttachObservedUpdate(resultId, expectedGen, final, hasDisputedEdit: !learned);
                if (learned)
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (!_exiting) Notify("已自动记住本次纠错");
                    });
                }
            }, pending.Token);
        }
        catch (Exception) { /* Accessibility glitches never disturb dictation or typing. */ }
        finally { if (_watch == pending) _watch = null; }
    }
}
