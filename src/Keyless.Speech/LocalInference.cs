using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Keyless.Speech;

/// <summary>A single private llama.cpp worker. Only the speech worker calls this class.
/// Swap models instead of requiring both sets of weights to fit in video memory.</summary>
internal sealed class LocalInference(string folder) : IDisposable
{
    private readonly string _folder = Path.GetFullPath(folder);
    private readonly HashSet<string> _verified = [];
    private DirectoryInfo? _runtime;
    private Process? _process;
    private HttpClient? _http;
    private string? _model;
    private string _alias = "";

    public bool HasSpeech => File.Exists(Path.Combine(_folder, "asr.gguf"));
    public bool HasWriter => File.Exists(Path.Combine(_folder, "writer.gguf"));
    public bool SpeechUnavailable { get; private set; }
    public bool NotesUnavailable { get; private set; }

    // Called once on the model loading worker. Never charge multi-GB file
    // verification or first-time GPU initialization to the key-up deadline.
    public async Task PrepareAsync()
    {
        if (!HasSpeech && !HasWriter) return;
        if (HasWriter)
        {
            try { await VerifyAsync("writer.gguf", default).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            { NotesUnavailable = true; }
        }
        if (!HasSpeech) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        try { await StartAsync("asr.gguf", deadline.Token).ConfigureAwait(false); }
        catch (Exception e) when (CanRecover(e))
        {
            Stop();
            SpeechUnavailable = true;
        }
    }

    private async Task VerifyAsync(string file, CancellationToken token)
    {
        if (_verified.Contains(file)) return;
        using var stream = typeof(LocalInference).Assembly.GetManifestResourceStream("precision.lock.json")!;
        using var manifest = JsonDocument.Parse(stream);
        var expected = manifest.RootElement.GetProperty(file).GetProperty("sha256").GetString();
        using var input = new FileStream(Path.Combine(_folder, file), FileMode.Open, FileAccess.Read,
            FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
        if (!Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("本地模型包校验失败。");
        _verified.Add(file);
    }

    private async Task PrepareRuntimeAsync(CancellationToken token)
    {
        if (_runtime != null) return;
        const string archive = "runtime.zip";
        // Hold a read-only handle across validation and extraction.
        using var input = File.OpenRead(Path.Combine(_folder, archive));
        _verified.Remove(archive);
        await VerifyAsync(archive, token).ConfigureAwait(false);
        var directory = Directory.CreateTempSubdirectory("Keyless-");
        try
        {
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                if (entry.Name != "llama-server.exe" && !entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                entry.ExtractToFile(Path.Combine(directory.FullName, entry.Name));
            }
            _runtime = directory;
        }
        finally { if (_runtime == null) Clean(directory); }
    }

    private static void Clean(DirectoryInfo directory)
    {
        try
        {
            foreach (var file in directory.GetFiles()) file.Delete();
            directory.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private async Task StartAsync(string model, CancellationToken token)
    {
        if (_model == model && _process is { HasExited: false }) return;
        Stop();
        await PrepareRuntimeAsync(token).ConfigureAwait(false);
        await VerifyAsync(model, token).ConfigureAwait(false);
        if (model == "asr.gguf") await VerifyAsync("mm.gguf", token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        int port;
        using (var socket = new TcpListener(IPAddress.Loopback, 0))
        {
            socket.Start();
            port = ((IPEndPoint)socket.LocalEndpoint).Port;
        }
        _alias = Guid.NewGuid().ToString("N");
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var start = new ProcessStartInfo(Path.Combine(_runtime!.FullName, "llama-server.exe"))
        {
            WorkingDirectory = _runtime.FullName, UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (var name in start.Environment.Keys.Where(n => n.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase) ||
            n.StartsWith("GGML_", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(name);
        start.Environment["LLAMA_API_KEY"] = key;
        foreach (var arg in new[] { "-m", Path.Combine(_folder, model), "--alias", _alias,
            "--host", "127.0.0.1", "--port", port.ToString(), "--offline", "--no-ui", "--no-agent",
            "--no-slots", "--no-cache-prompt", "--cache-ram", "0", "--log-disable", "--no-warmup",
            "-np", "1", "-c", model == "asr.gguf" ? "2048" : "6144", "--sleep-idle-seconds", "120" })
            start.ArgumentList.Add(arg);
        if (model == "asr.gguf")
        {
            start.ArgumentList.Add("--mmproj");
            start.ArgumentList.Add(Path.Combine(_folder, "mm.gguf"));
        }
        _http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/v1/"), MaxResponseContentBufferSize = 128 * 1024
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        _process = Process.Start(start) ?? throw new InvalidOperationException();
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        // No audio or text is sent until the child reports its unique model alias.
        while (!_process.HasExited)
        {
            await Task.Delay(100, token).ConfigureAwait(false);
            try
            {
                using var response = await _http.GetAsync("models", token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.ServiceUnavailable) continue;
                response.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
                if (json.RootElement.GetProperty("data")[0].GetProperty("id").GetString() != _alias)
                    throw new InvalidDataException();
                _model = model;
                return;
            }
            catch (HttpRequestException e) when (e.InnerException is SocketException) { }
        }
        throw new InvalidOperationException("本机推理进程未能启动。");
    }

    public async Task<string?> RunAsync(string model, object request, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        var token = deadline.Token;
        try
        {
            await StartAsync(model, token).ConfigureAwait(false);
            using var response = await _http!.PostAsJsonAsync("chat/completions", request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            var choice = json.RootElement.GetProperty("choices")[0];
            if (choice.GetProperty("finish_reason").GetString() != "stop") return null;
            return choice.GetProperty("message").GetProperty("content").GetString()?.Trim();
        }
        catch (Exception ex) when (CanRecover(ex))
        {
            Stop();
            cancellation.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool CanRecover(Exception ex) => ex is IOException or InvalidDataException or InvalidOperationException or
        HttpRequestException or JsonException or KeyNotFoundException or IndexOutOfRangeException or
        UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException or SocketException;

    private void OnExit(object? sender, EventArgs e) => Dispose();

    private void Stop()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        _model = null;
        _http?.Dispose();
        _http = null;
        if (_process == null) return;
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            _process.WaitForExit(3000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _process.Dispose();
        _process = null;
    }

    public void Dispose()
    {
        Stop();
        if (_runtime != null) Clean(_runtime);
        _runtime = null;
    }
}
