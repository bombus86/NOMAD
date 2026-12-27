using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;

namespace Nomad.Ai;

/// <summary>
/// Пошук локального runtime llama.cpp (llama-server). Джерела: явний шлях ai.runtimePath із
/// локальної конфігурації або portable runtime у корені NOMAD (engines/llama.cpp, runtime/llama.cpp,
/// tools/llama.cpp). Повне сканування дисків і завантаження з інтернету не виконуються.
/// </summary>
public static class LlamaRuntimeLocator
{
    private static readonly string[] PortableRoots = { "engines/llama.cpp", "runtime/llama.cpp", "tools/llama.cpp" };

    public static string ExecutableName => OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";

    public static AiRuntimeInfo Locate(NomadPaths paths, AiConfig config, Dictionary<string, string>? versionCache = null)
    {
        var configured = (config.RuntimePath ?? "").Trim();
        if (configured.Length > 0)
        {
            string resolved;
            try
            {
                resolved = paths.Resolve(configured);
            }
            catch
            {
                resolved = configured;
            }

            string? exe = null;
            if (Directory.Exists(resolved))
            {
                var candidate = Path.Combine(resolved, ExecutableName);
                if (File.Exists(candidate)) exe = candidate;
            }
            else if (File.Exists(resolved))
            {
                exe = resolved;
            }

            if (exe is not null)
                return Found(paths, exe, "configured", versionCache);

            var configuredRoot = Path.GetPathRoot(resolved) ?? "";
            var actualRoot = Path.GetPathRoot(paths.Root) ?? "";
            var driveHint = configuredRoot.Length > 0 && actualRoot.Length > 0 &&
                            !string.Equals(configuredRoot, actualRoot, StringComparison.OrdinalIgnoreCase)
                ? $" Шлях вказує на інший диск ({configuredRoot.TrimEnd('\\')}), ніж фактичний корінь NOMAD ({actualRoot.TrimEnd('\\')}); підтримуються відносні шляхи від кореня."
                : "";
            return new AiRuntimeInfo
            {
                Found = false,
                Status = "NOT FOUND",
                Source = "configured",
                Path = paths.Display(resolved),
                Detail = $"У ai.runtimePath вказано «{paths.Display(resolved)}», але {ExecutableName} там не знайдено. " +
                         $"Фактичний корінь NOMAD: {paths.Root}.{driveHint} " +
                         "Виправте шлях у config/nomad.local.json (ai.runtimePath) або приберіть його, " +
                         "щоб NOMAD використав portable runtime у корені. NOMAD працює без LLM."
            };
        }

        foreach (var relative in PortableRoots)
        {
            var baseDir = Path.Combine(paths.Root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(baseDir)) continue;

            var direct = Path.Combine(baseDir, ExecutableName);
            if (File.Exists(direct)) return Found(paths, direct, "portable", versionCache);

            string[] subDirs;
            try
            {
                subDirs = Directory.GetDirectories(baseDir);
            }
            catch
            {
                continue;
            }
            Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
            Array.Reverse(subDirs);
            foreach (var sub in subDirs)
            {
                var candidate = Path.Combine(sub, ExecutableName);
                if (File.Exists(candidate)) return Found(paths, candidate, "portable", versionCache);
            }
        }

        return new AiRuntimeInfo
        {
            Found = false,
            Status = "NOT FOUND",
            Source = "none",
            Detail = $"Локальний runtime llama.cpp ({ExecutableName}) не знайдено. Розмістіть portable runtime " +
                     "у каталозі engines/llama.cpp/ у корені NOMAD або вкажіть ai.runtimePath у config/nomad.local.json. " +
                     "Автоматичне завантаження runtime з інтернету вимкнено; NOMAD працює без LLM."
        };
    }

    private static AiRuntimeInfo Found(NomadPaths paths, string exePath, string source, Dictionary<string, string>? versionCache)
    {
        var full = Path.GetFullPath(exePath);
        var dir = Path.GetDirectoryName(full) ?? paths.Root;
        var version = ReadVersion(full, versionCache);
        return new AiRuntimeInfo
        {
            Found = true,
            Status = "FOUND",
            Kind = "llama.cpp",
            Path = paths.Display(full),
            Directory = paths.Display(dir),
            Source = source,
            Version = version,
            Detail = $"Runtime llama.cpp знайдено: {paths.Display(full)} (версія {version}, джерело: {(source == "portable" ? "portable у корені NOMAD" : "ai.runtimePath")}). " +
                     "Запуск типово на CPU (-ngl 0); GPU offload — лише за планом GPU ENGINE і з сумісним GPU-runtime (GPU-04); HTTP лише на 127.0.0.1."
        };
    }

    /// <summary>Версія runtime через `llama-server --version` (робочий каталог — тека runtime, бо DLL лежать поруч).</summary>
    public static string ReadVersion(string exePath, Dictionary<string, string>? cache)
    {
        string key;
        try
        {
            key = exePath.ToLowerInvariant() + "|" + File.GetLastWriteTimeUtc(exePath).Ticks;
        }
        catch
        {
            return "UNKNOWN";
        }
        if (cache is not null && cache.TryGetValue(key, out var cached)) return cached;

        var version = "UNKNOWN";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--version");
            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                var stdout = proc.StandardOutput.ReadToEndAsync();
                var stderr = proc.StandardError.ReadToEndAsync();
                if (proc.WaitForExit(5000))
                {
                    var text = (stdout.GetAwaiter().GetResult() + "\n" + stderr.GetAwaiter().GetResult()).Trim();
                    version = ParseVersion(text);
                }
                else
                {
                    try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                }
            }
        }
        catch
        {
            version = "UNKNOWN";
        }
        cache?[key] = version;
        return version;
    }

    private static string ParseVersion(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "UNKNOWN";
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var line = lines.FirstOrDefault(l => l.Contains("version", StringComparison.OrdinalIgnoreCase)) ?? lines.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(line)) return "UNKNOWN";
        line = Regex.Replace(line, @"\s+", " ").Trim();
        return line.Length <= 140 ? line : line[..140];
    }
}

/// <summary>
/// Керований дочірній процес llama-server: CPU-only, loopback HTTP із випадковим API-ключем,
/// очікування готовності /health, читання tail stdout/stderr лише для діагностики помилок.
/// </summary>
public sealed class LlamaServerProcess : IDisposable
{
    private const int TailLimit = 80;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly Process _process;
    private readonly Queue<string> _tail = new();
    private readonly object _tailLock = new();
    private bool _stopped;

    public string Endpoint { get; }
    public int Port { get; }
    public int ProcessId { get; }
    public string ApiKey { get; }
    public int ContextSize { get; }
    public int Threads { get; }
    /// <summary>GPU-04: фактичні опції запуску (gpuLayers, пристрій, KV-cache).</summary>
    public LlamaLaunchOptions LaunchOptions { get; } = LlamaLaunchOptions.CpuOnly;
    public int GpuLayers => LaunchOptions.GpuLayers;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    /// <summary>GPU-05: спостерігач рядків журналу runtime (benchmark аналізує фактичні буфери/VRAM). Не впливає на роботу runtime.</summary>
    public Action<string>? LineObserver { get; set; }

    /// <summary>GPU-05: робочий набір процесу runtime (байт); 0 — недоступно.</summary>
    public long WorkingSetBytes
    {
        get
        {
            try { _process.Refresh(); return _process.WorkingSet64; }
            catch { return 0; }
        }
    }

    /// <summary>GPU-05: піковий робочий набір процесу runtime (байт); 0 — недоступно.</summary>
    public long PeakWorkingSetBytes
    {
        get
        {
            try { _process.Refresh(); return _process.PeakWorkingSet64; }
            catch { return 0; }
        }
    }

    private LlamaServerProcess(Process process, int port, string apiKey, int contextSize, int threads, LlamaLaunchOptions launchOptions)
    {
        _process = process;
        Port = port;
        ProcessId = process.Id;
        ApiKey = apiKey;
        ContextSize = contextSize;
        Threads = threads;
        LaunchOptions = launchOptions ?? LlamaLaunchOptions.CpuOnly;
        Endpoint = $"http://127.0.0.1:{port}";
    }

    public bool HasExited
    {
        get
        {
            try { return _process.HasExited; }
            catch { return true; }
        }
    }

    public int? ExitCode
    {
        get
        {
            try { return _process.HasExited ? _process.ExitCode : null; }
            catch { return null; }
        }
    }

    public string TailHint()
    {
        lock (_tailLock)
        {
            if (_tail.Count == 0) return "";
            var important = _tail.LastOrDefault(l =>
                l.Contains("unknown model architecture", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("error loading model", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("failed to load model", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("out of memory", StringComparison.OrdinalIgnoreCase));
            var last = !string.IsNullOrWhiteSpace(important) ? important : _tail.LastOrDefault(l => l.Length > 0);
            return string.IsNullOrWhiteSpace(last) ? "" : " Останній рядок журналу runtime: " + last;
        }
    }

    /// <summary>
    /// Аргументи llama-server для запуску моделі. Типово CPU-only (-ngl 0); GPU-04: за планом GPU ENGINE
    /// передаються -ngl N, (за потреби) -dev DEVICE та -ctk/-ctv TYPE (KV-cache, якщо не AUTO).
    /// --reasoning-budget 0: без «роздумів» моделі в контексті чату (thinking-моделі повертали порожній content).
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(string modelPath, int port, int contextSize, int threads,
        string apiKey, LlamaLaunchOptions? launch = null, bool verbose = false)
    {
        var options = launch ?? LlamaLaunchOptions.CpuOnly;
        var layers = Math.Max(0, options.GpuLayers);
        var args = new List<string>
        {
            "-m", modelPath, "--host", "127.0.0.1", "--port", port.ToString(),
            "-c", contextSize.ToString(), "-t", threads.ToString(), "-ngl", layers.ToString(),
            "-np", "1", "--no-webui", "--api-key", apiKey, "--alias", "nomad-local",
            "--reasoning-budget", "0"
        };
        // GPU-05: benchmark вмикає докладний журнал runtime (фактичні розміри буферів пристроїв), чат — ні.
        if (verbose) args.Add("--verbose");
        if (layers > 0 && !string.IsNullOrWhiteSpace(options.DeviceArgument))
        {
            args.Add("-dev");
            args.Add(options.DeviceArgument.Trim());
        }
        var kv = (options.KvCacheType ?? "AUTO").Trim();
        if (layers > 0 && !string.IsNullOrWhiteSpace(kv) && !string.Equals(kv, "AUTO", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-ctk");
            args.Add(kv);
            args.Add("-ctv");
            args.Add(kv);
        }
        return args;
    }

    public static async Task<LlamaServerProcess> StartAsync(string exePath, string modelPath, int contextSize, int threads,
        int timeoutSeconds, CancellationToken cancellationToken, LlamaLaunchOptions? launch = null, bool verbose = false,
        Action<string>? lineObserver = null)
    {
        var port = FreeLoopbackPort();
        var apiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var options = launch ?? LlamaLaunchOptions.CpuOnly;

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // Типово CPU-only (-ngl 0); GPU-04: -ngl N / -dev / -ctk / -ctv з плану GPU ENGINE; один слот,
        // контекст обмежений; веб-UI вимкнено.
        foreach (var arg in BuildArguments(modelPath, port, contextSize, threads, apiKey, options, verbose))
            psi.ArgumentList.Add(arg);

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Exception ex)
        {
            throw new LocalAiException(NomadErrorCodes.AiRuntimeStartFailed,
                $"Не вдалося запустити runtime llama.cpp ({Path.GetFileName(exePath)}): {ex.Message}",
                severity: ErrorSeverity.High);
        }
        if (process is null)
            throw new LocalAiException(NomadErrorCodes.AiRuntimeStartFailed,
                "Не вдалося запустити runtime llama.cpp: процес не створено.", severity: ErrorSeverity.High);

        var server = new LlamaServerProcess(process, port, apiKey, contextSize, threads, options)
        {
            LineObserver = lineObserver
        };
        process.OutputDataReceived += (_, e) => server.AppendTail(e.Data);
        process.ErrorDataReceived += (_, e) => server.AppendTail(e.Data);
        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch
        {
            // Діагностичний tail не є критичним для роботи runtime.
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(10, timeoutSeconds));
        while (true)
        {
            if (server.HasExited)
            {
                var code = server.ExitCode;
                var hint = server.TailHint();
                server.Dispose();
                throw new LocalAiException(NomadErrorCodes.AiModelLoadFailed,
                    $"Модель не завантажується: runtime llama.cpp завершився з кодом {code?.ToString() ?? "н/д"}.{hint}",
                    severity: ErrorSeverity.High);
            }

            if (await server.IsHealthyAsync(http, cancellationToken))
                return server;

            if (DateTimeOffset.UtcNow >= deadline)
            {
                var hint = server.TailHint();
                server.Dispose();
                throw new LocalAiException(NomadErrorCodes.AiModelLoadFailed,
                    $"Модель не завантажилася за {Math.Max(10, timeoutSeconds)} с (таймаут очікування готовності runtime).{hint}",
                    severity: ErrorSeverity.High);
            }

            try
            {
                await Task.Delay(250, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                server.Dispose();
                throw;
            }
        }
    }

    private async Task<bool> IsHealthyAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Endpoint + "/health");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return false;
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(body)) return true;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("status", out var status))
                    return string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase);
                return true;
            }
            catch (JsonException)
            {
                return true;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private void AppendTail(string? line)
    {
        if (line is null) return;
        var trimmed = line.Trim();
        if (trimmed.Length == 0) return;
        if (trimmed.Length > 300) trimmed = trimmed[..300];
        lock (_tailLock)
        {
            _tail.Enqueue(trimmed);
            while (_tail.Count > TailLimit) _tail.Dequeue();
        }
        try { LineObserver?.Invoke(trimmed); }
        catch { /* спостерігач (benchmark) не має ламати роботу runtime */ }
    }

    public async Task<LlmResponse> CompleteAsync(HttpClient http, LlmRequest request, CancellationToken cancellationToken)
    {
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
            messages.Add(new { role = "system", content = request.SystemPrompt });
        foreach (var m in request.Messages)
            messages.Add(new { role = m.Role, content = m.Content });

        var payload = JsonSerializer.Serialize(new
        {
            model = "nomad-local",
            messages,
            max_tokens = Math.Clamp(request.MaxOutputTokens, 1, 4096),
            temperature = Math.Clamp(request.Temperature, 0.0, 2.0),
            stream = false
        }, JsonOptions);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(180));

        HttpResponseMessage response;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint + "/v1/chat/completions");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new LocalAiException(NomadErrorCodes.AiRequestFailed,
                "Запит до локальної моделі перевищив час очікування (180 с).", severity: ErrorSeverity.Medium);
        }
        catch (HttpRequestException ex)
        {
            if (HasExited)
                throw Crashed();
            throw new LocalAiException(NomadErrorCodes.AiRequestFailed,
                $"Не вдалося звернутися до локального runtime llama.cpp: {ex.Message}");
        }

        using (response)
        {
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new LocalAiException(NomadErrorCodes.AiRequestFailed,
                    "Читання відповіді локальної моделі перевищило час очікування.", severity: ErrorSeverity.Medium);
            }

            if (!response.IsSuccessStatusCode)
            {
                if (HasExited) throw Crashed();
                throw new LocalAiException(NomadErrorCodes.AiRequestFailed,
                    $"Локальна модель повернула помилку HTTP {(int)response.StatusCode}: {ExtractError(body)}");
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                string? content = null;
                string? reasoning = null;
                int? promptTokens = null, completionTokens = null;

                if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                {
                    var first = choices[0];
                    if (first.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object)
                    {
                        if (msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String) content = c.GetString();
                        if (msg.TryGetProperty("reasoning_content", out var r) && r.ValueKind == JsonValueKind.String) reasoning = r.GetString();
                    }
                }
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    if (usage.TryGetProperty("prompt_tokens", out var pt) && pt.TryGetInt32(out var pti)) promptTokens = pti;
                    if (usage.TryGetProperty("completion_tokens", out var ct2) && ct2.TryGetInt32(out var cti)) completionTokens = cti;
                }

                var text = CleanContent(string.IsNullOrWhiteSpace(content) ? reasoning : content);
                if (string.IsNullOrWhiteSpace(text))
                    throw new LocalAiException(NomadErrorCodes.AiRequestFailed,
                        "Локальна модель повернула порожню відповідь.");
                return new LlmResponse(text, "llama.cpp", "nomad-local", promptTokens, completionTokens);
            }
            catch (JsonException ex)
            {
                throw new LocalAiException(NomadErrorCodes.AiRequestFailed,
                    $"Не вдалося розібрати відповідь локальної моделі: {ex.Message}");
            }
        }
    }

    private LocalAiException Crashed() =>
        new(NomadErrorCodes.AiRuntimeCrashed,
            $"Runtime llama.cpp аварійно завершився під час запиту (код {ExitCode?.ToString() ?? "н/д"}).{TailHint()}",
            severity: ErrorSeverity.High);

    private static string CleanContent(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var value = text.Trim();
        if (value.Contains("<think>", StringComparison.OrdinalIgnoreCase))
        {
            var cleaned = Regex.Replace(value, @"<think>[\s\S]*?</think>", "", RegexOptions.IgnoreCase).Trim();
            if (cleaned.Length == 0)
                cleaned = Regex.Replace(value, @"^[\s\S]*?</think>", "", RegexOptions.IgnoreCase).Trim();
            if (cleaned.Length > 0) return cleaned;
        }
        return value;
    }

    private static string ExtractError(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "порожня відповідь";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg))
                    return Truncate(msg.GetString() ?? body, 240);
                if (err.ValueKind == JsonValueKind.String)
                    return Truncate(err.GetString() ?? body, 240);
            }
        }
        catch (JsonException)
        {
            // Нижче — сирий текст.
        }
        return Truncate(body, 240);
    }

    private static string Truncate(string value, int max)
    {
        var line = value.Replace("\r", " ").Replace('\n', ' ').Trim();
        return line.Length <= max ? line : line[..max] + "…";
    }

    private static int FreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }
        }
        catch
        {
            // Процес уже завершився або недоступний.
        }
        try { _process.CancelOutputRead(); } catch { /* ignore */ }
        try { _process.CancelErrorRead(); } catch { /* ignore */ }
        try { _process.Dispose(); } catch { /* ignore */ }
    }

    public void Dispose() => Stop();
}
