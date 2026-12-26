using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Keyless.Core;
using Keyless.Speech;

namespace Keyless.App;

internal sealed class OfflineSpeech(string directory) : ISpeechApi, IDisposable
{
    private SpeechEngine? _engine;
    private SpeechLanguage _language;
    private readonly SemaphoreSlim _gate = new(1);
    private int _closed;
    private static readonly Lock ModelAccess = new();

    public static bool Installed(string directory) =>
        File.Exists(Path.Combine(directory, "model.int8.onnx")) &&
        File.Exists(Path.Combine(directory, "tokens.txt")) &&
        File.Exists(Path.Combine(directory, "silero_vad.onnx"));

    public async Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences prefs,
        WritingStyle style, Action<string> preview, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
            if (_engine == null || _language != prefs.Language)
            {
                _engine?.Dispose();
                _engine = null;
                _language = prefs.Language;
                lock (ModelAccess)
                {
                    token.ThrowIfCancellationRequested();
                    _engine = new SpeechEngine(directory, language: _language == SpeechLanguage.Auto ? "auto" : "zh");
                }
            }
            return await _engine.TranscribeAsync(frames, preview, token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new OnlineSpeechException("本地模型文件不可用，请在模型设置中重新下载。");
        }
        finally { _gate.Release(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0) _ = ReleaseAsync();
    }

    private async Task ReleaseAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { _engine?.Dispose(); _engine = null; }
        finally { _gate.Release(); }
    }

    private sealed record Entry(string Name, string Sha256, bool InArchive = false);
    private sealed record Manifest(string BaseUrl, Entry Archive, Entry[] Files);

    public static async Task DownloadAsync(string directory, IProgress<string> progress, CancellationToken ct)
    {
        using var source = typeof(OfflineSpeech).Assembly.GetManifestResourceStream("Keyless.SenseVoice.json")!;
        var manifest = JsonSerializer.Deserialize<Manifest>(source, JsonSerializerOptions.Web)!;
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromMinutes(15) };
        string temp = Path.Combine(Path.GetDirectoryName(directory)!, "fetch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string name = manifest.Archive.Name;
            string archive = Path.Combine(temp, "speech.tar.bz2");
            await Fetch(name + ".tar.bz2", archive, manifest.Archive.Sha256);
            progress.Report("正在解压语音模型…");
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "-xf", archive, "-C", temp }
            };
            foreach (var entry in manifest.Files.Where(x => x.InArchive))
                start.ArgumentList.Add(name + "/" + entry.Name);
            using var unpack = Process.Start(start)!;
            try { await unpack.WaitForExitAsync(ct); }
            catch (OperationCanceledException)
            {
                try { if (!unpack.HasExited) unpack.Kill(); }
                catch (InvalidOperationException) when (unpack.HasExited) { }
                await unpack.WaitForExitAsync(CancellationToken.None);
                throw;
            }
            if (unpack.ExitCode != 0) throw new InvalidDataException();
            string extracted = Path.Combine(temp, name);
            foreach (var entry in manifest.Files.Where(x => !x.InArchive))
                await Fetch(entry.Name, Path.Combine(extracted, entry.Name), entry.Sha256);
            progress.Report("正在校验文件…");
            await Task.Run(() => ModelFiles.VerifyRecognizer(extracted), ct);
            InstallVerified(extracted, directory, manifest.Files.Select(x => x.Name).ToArray(), ct);
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        async Task Fetch(string file, string target, string expected)
        {
            using var response = await client.GetAsync(manifest.BaseUrl + file, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(target);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[131072];
            long count = 0, last = -1;
            int n;
            while ((n = await stream.ReadAsync(buffer, ct)) != 0)
            {
                count += n;
                if (count > 512L * 1024 * 1024) throw new InvalidDataException();
                hash.AppendData(buffer, 0, n);
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                if (last == count / 1048576) continue;
                last = count / 1048576;
                progress.Report(response.Content.Headers.ContentLength is > 0 and long length
                        ? $"正在下载 · {100d * count / length:0}%" : $"正在下载 · {last} MB");
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
        }
    }
    // Installation can race the first utterance. Keep the network and verification
    // outside the gate, and change only files named in the embedded manifest.
    internal static void InstallVerified(string extracted, string directory, string[] files, CancellationToken ct)
    {
        lock (ModelAccess)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(directory)) { Directory.Move(extracted, directory); return; }

            var changes = new Stack<(string Target, string? Backup)>(files.Length);
            try
            {
                foreach (var name in files)
                {
                    ct.ThrowIfCancellationRequested();
                    string source = Path.Combine(extracted, name);
                    string target = Path.Combine(directory, name);
                    string? backup = null;
                    if (File.Exists(target))
                    {
                        backup = target + "." + Guid.NewGuid().ToString("N") + ".bak";
                        File.Replace(source, target, backup);
                    }
                    else File.Move(source, target);
                    changes.Push((target, backup));
                }
            }
            catch
            {
                // On a second I/O error leave the affected backup beside the model
                // instead of letting cleanup of the staging folder destroy it.
                Exception? failure = null;
                foreach (var (target, backup) in changes)
                {
                    try
                    {
                        if (backup != null) File.Move(backup, target, true);
                        else File.Delete(target);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failure ??= e; }
                }
                if (failure != null) throw new IOException("模型还原失败，已保留可用的备份。", failure);
                throw;
            }
            foreach (var (_, backup) in changes)
                if (backup != null)
                {
                    try { File.Delete(backup); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
        }
    }
}
