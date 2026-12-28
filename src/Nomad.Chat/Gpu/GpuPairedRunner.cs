using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Nomad.Ai;

namespace Nomad.Chat.Gpu;

/// <summary>Wave 1: параметри реального парного прогону p95 (фіксований профіль; baseline vs фоновий GPU-завантаження).</summary>
public sealed record GpuPairedRunOptions
{
    public string ProfileId { get; init; } = "interactive-fixed-v1";
    public string LoadScenario { get; init; } = "interactive-chat-short";
    public string InteractiveRuntimeExe { get; init; } = "";
    public string ModelPath { get; init; } = "";
    public string ModelId { get; init; } = "";
    public string Quantization { get; init; } = "";
    public int ContextSize { get; init; } = 512;
    /// <summary>0 — автоматично (половина логічних ядер, мінімум 1).</summary>
    public int Threads { get; init; }
    public string Backend { get; init; } = GpuBackends.Cpu;
    public int GpuLayers { get; init; }
    public string DeviceArgument { get; init; } = "";
    public string KvCacheType { get; init; } = "AUTO";
    public string Prompt { get; init; } = "Say hello in one short sentence.";
    public int MaxTokens { get; init; } = 16;
    public int WarmupRequests { get; init; } = 1;
    public int MeasuredRequests { get; init; } = 5;
    /// <summary>Вид фонового GPU-навантаження: embeddings-gpu | llm-gpu.</summary>
    public string BackgroundLoad { get; init; } = "embeddings-gpu";
    public string BackgroundRuntimeExe { get; init; } = "";
    public string BackgroundModelPath { get; init; } = "";
    public string BackgroundModelId { get; init; } = "";
    public int BackgroundGpuLayers { get; init; }
    public int BackgroundIterations { get; init; } = 40;
    public int RequestTimeoutMs { get; init; } = 60000;
    public int LoadTimeoutSeconds { get; init; } = 180;
    public double LimitPercent { get; init; } = 25;
    /// <summary>Постачальник пікового VRAM (МБ), напр. GpuMemoryResidency; null — оцінка за повним слідом моделей.</summary>
    public Func<double>? VramPeakMbProvider { get; init; }
}

/// <summary>
/// Wave 1: реальний виконавець парного порівняння p95. Обидві фази (baseline без фонового навантаження і
/// treatment із фоновим GPU-навантаженням) виконуються на ОДНОМУ фіксованому профілі: той самий інтерактивний
/// runtime/модель/контекст/потоки/backend/gpuLayers/KV, той самий prompt, maxTokens, warmup/measured.
/// Профілі baseline і treatment формуються ідентичними; будь-яка розбіжність фіксується Compare як INVALID.
/// Після прогону дочірні процеси зупиняються, перевіряються сирітські процеси llama-server/nomad.
/// </summary>
public static class GpuPairedRunner
{
    public static async Task<GpuPairedComparisonReport> RunAsync(GpuPairedRunOptions options, Func<DateTimeOffset> clock, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var log = new StringBuilder();
        void Log(string message) => log.Append('[').Append(clock().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append("] ").AppendLine(message);

        var threads = options.Threads > 0 ? options.Threads : Math.Max(1, Environment.ProcessorCount / 2);
        var modelId = string.IsNullOrWhiteSpace(options.ModelId) ? Path.GetFileName(options.ModelPath) : options.ModelId;
        var bgModelId = string.IsNullOrWhiteSpace(options.BackgroundModelId) ? Path.GetFileName(options.BackgroundModelPath) : options.BackgroundModelId;
        var profile = new GpuPairedProfile
        {
            ProfileId = options.ProfileId, ModelId = modelId, ModelPath = options.ModelPath, Quantization = options.Quantization,
            ContextSize = options.ContextSize, Threads = threads, Backend = options.Backend, GpuLayers = options.GpuLayers,
            DeviceArgument = options.DeviceArgument ?? "", KvCacheType = options.KvCacheType, LoadScenario = options.LoadScenario,
            Prompt = options.Prompt, MaxTokens = options.MaxTokens, WarmupRequests = options.WarmupRequests,
            MeasuredRequests = options.MeasuredRequests, BackgroundLoad = options.BackgroundLoad,
            BackgroundModelId = bgModelId, BackgroundGpuLayers = options.BackgroundGpuLayers, BackgroundIterations = options.BackgroundIterations
        };
        // Baseline і treatment — один і той самий профіль (різниця лише у фазі: без/з фоновим GPU-навантаженням).
        var baselineProfile = profile;
        var treatmentProfile = profile with { };

        Log($"профіль {profile.ProfileId} ({profile.Fingerprint[..16]}…): модель {modelId}, quant {options.Quantization}, ctx {options.ContextSize}, threads {threads}, " +
            $"backend {options.Backend}, gpuLayers {options.GpuLayers}, kv {options.KvCacheType}; сценарій {options.LoadScenario}: prompt «{options.Prompt}», " +
            $"maxTokens {options.MaxTokens}, warmup {options.WarmupRequests}, measured {options.MeasuredRequests}; фон: {options.BackgroundLoad} " +
            $"(модель {bgModelId}, gpuLayers {options.BackgroundGpuLayers}, ітерацій {options.BackgroundIterations}); ліміт відхилення {options.LimitPercent.ToString("0.#", CultureInfo.InvariantCulture)}%");

        GpuPairedComparisonReport Incomplete(string code, string reason)
        {
            Log("НЕПОВНИЙ ПРОГІН: " + code + " — " + reason);
            return GpuPairedComparison.Compare(new GpuPairedRunData
            {
                BaselineProfile = baselineProfile, TreatmentProfile = treatmentProfile, LimitPercent = options.LimitPercent,
                IncompleteReasonCode = code, IncompleteReason = reason, RunLog = log.ToString()
            }, clock);
        }

        if (string.IsNullOrWhiteSpace(options.InteractiveRuntimeExe) || !File.Exists(options.InteractiveRuntimeExe) ||
            string.IsNullOrWhiteSpace(options.ModelPath) || !File.Exists(options.ModelPath))
            return Incomplete("PAIRED_RUNTIME_UNAVAILABLE", "не знайдено runtime або модель інтерактивної LLM для парного прогону.");

        var beforeProcesses = SnapshotProcesses();
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        LlamaServerProcess? interactive = null;
        var childPids = new List<int>();
        double peakRamMb = 0, peakVramMb = 0;

        try
        {
            try
            {
                interactive = await LlamaServerProcess.StartAsync(options.InteractiveRuntimeExe, options.ModelPath, options.ContextSize, threads,
                    options.LoadTimeoutSeconds, cancellationToken, new LlamaLaunchOptions
                    {
                        GpuLayers = options.GpuLayers, DeviceArgument = options.DeviceArgument ?? "", KvCacheType = options.KvCacheType
                    });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Incomplete("PAIRED_RUNTIME_UNAVAILABLE", "інтерактивний runtime не запустився: " + ex.Message);
            }
            childPids.Add(interactive.ProcessId);
            Log($"інтерактивний runtime запущено: pid={interactive.ProcessId}, endpoint={interactive.Endpoint}, gpuLayers={interactive.GpuLayers}");

            async Task<(List<double> Samples, int Timeouts, string? Error)> MeasureAsync(string phase)
            {
                var samples = new List<double>();
                var timeouts = 0;
                for (var i = 0; i < options.WarmupRequests; i++)
                {
                    var (ok, timedOut, error) = await SendAsync(interactive, http, options.Prompt, options.MaxTokens, options.RequestTimeoutMs, cancellationToken);
                    if (!ok)
                    {
                        if (timedOut) timeouts++;
                        return (samples, timeouts, error ?? (timedOut ? "тайм-аут прогрівного запиту" : "помилка прогрівного запиту"));
                    }
                }
                for (var i = 0; i < options.MeasuredRequests; i++)
                {
                    var sw = Stopwatch.StartNew();
                    var (ok, timedOut, error) = await SendAsync(interactive, http, options.Prompt, options.MaxTokens, options.RequestTimeoutMs, cancellationToken);
                    sw.Stop();
                    if (ok)
                    {
                        samples.Add(Math.Round(sw.Elapsed.TotalMilliseconds, 2));
                        Log($"{phase}: запит {i + 1}/{options.MeasuredRequests} — {sw.Elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture)} мс");
                    }
                    else if (timedOut)
                    {
                        timeouts++;
                        Log($"{phase}: запит {i + 1}/{options.MeasuredRequests} — ТАЙМ-АУТ ({options.RequestTimeoutMs} мс)");
                    }
                    else
                    {
                        return (samples, timeouts, error ?? "помилка запиту");
                    }
                }
                return (samples, timeouts, null);
            }

            double PeakRamNow(LlamaServerProcess? background = null)
            {
                double mb = 0;
                try { mb += interactive?.PeakWorkingSetBytes ?? 0; } catch { }
                try { mb += background?.PeakWorkingSetBytes ?? 0; } catch { }
                try { mb += Process.GetCurrentProcess().PeakWorkingSet64; } catch { }
                return Math.Round(mb / 1048576.0, 1);
            }

            // ==================== Фаза 1: baseline (без фонового GPU-навантаження) ====================
            Log("фаза 1 (baseline): без фонового GPU-навантаження");
            List<double> baselineSamples;
            int baselineTimeouts;
            bool swapDetected;
            string swapDetail;
            using (var monitor = new GpuMemoryMonitor(clock))
            {
                monitor.Start();
                var (samples, timeouts, error) = await MeasureAsync("baseline");
                monitor.Stop();
                swapDetected = monitor.SwapDetected;
                swapDetail = monitor.Detail;
                if (error is not null) return Incomplete("PAIRED_RUNTIME_ERROR", "baseline: " + error);
                baselineSamples = samples;
                baselineTimeouts = timeouts;
            }
            peakRamMb = Math.Max(peakRamMb, PeakRamNow());
            Log($"baseline завершено: n={baselineSamples.Count}, тайм-аутів {baselineTimeouts}; пам'ять: {swapDetail}");

            // ==================== Фаза 2: treatment (той самий профіль + фонове GPU-навантаження) ====================
            Log("фаза 2 (treatment): той самий профіль + фонове GPU-навантаження " + options.BackgroundLoad);
            IDisposable? background = null;
            CancellationTokenSource? bgCts = null;
            Task? bgTask = null;
            int bgCompleted = 0, bgErrors = 0;
            string? bgStartError = null;
            var bgKind = (options.BackgroundLoad ?? "").Trim().ToLowerInvariant();
            try
            {
                if (bgKind == "embeddings-gpu")
                {
                    if (string.IsNullOrWhiteSpace(options.BackgroundRuntimeExe) || !File.Exists(options.BackgroundRuntimeExe) ||
                        string.IsNullOrWhiteSpace(options.BackgroundModelPath) || !File.Exists(options.BackgroundModelPath))
                        return Incomplete("PAIRED_BACKGROUND_LOAD_UNAVAILABLE", "не знайдено runtime/модель фонового GPU-навантаження embeddings.");
                    EmbeddingServerProcess emb;
                    try
                    {
                        emb = await EmbeddingServerProcess.StartAsync(options.BackgroundRuntimeExe, options.BackgroundModelPath, 512, threads,
                            options.LoadTimeoutSeconds, cancellationToken, new EmbeddingLaunchOptions
                            {
                                GpuLayers = options.BackgroundGpuLayers > 0 ? options.BackgroundGpuLayers : 99, KvCacheType = "AUTO"
                            });
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        return Incomplete("PAIRED_BACKGROUND_LOAD_UNAVAILABLE", "фонове GPU-навантаження embeddings не запустилося: " + ex.Message);
                    }
                    background = emb;
                    childPids.Add(emb.ProcessId);
                    Log($"фонове GPU-навантаження embeddings запущено: pid={emb.ProcessId}, gpuLayers={emb.GpuLayers}, endpoint={emb.Endpoint}");
                    bgCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var token = bgCts.Token;
                    bgTask = Task.Run(async () =>
                    {
                        var texts = new[]
                        {
                            "NOMAD background GPU load: embedding batch for interactive latency comparison, sample text about local offline AI systems and resources.",
                            "Фонове GPU-навантаження NOMAD: пакет текстів для порівняння затримки інтерактивного запиту.",
                            "Background embeddings keep the GPU busy while the interactive chat request is measured."
                        };
                        for (var i = 0; i < Math.Max(1, options.BackgroundIterations) && !token.IsCancellationRequested; i++)
                        {
                            try
                            {
                                await emb.EmbedAsync(http, texts, token);
                                Interlocked.Increment(ref bgCompleted);
                            }
                            catch (OperationCanceledException) { break; }
                            catch (Exception) when (!token.IsCancellationRequested)
                            {
                                if (Interlocked.Increment(ref bgErrors) >= 3) break;
                            }
                        }
                    }, token);
                }
                else if (bgKind == "llm-gpu")
                {
                    var bgModel = string.IsNullOrWhiteSpace(options.BackgroundModelPath) ? options.ModelPath : options.BackgroundModelPath;
                    var bgExe = string.IsNullOrWhiteSpace(options.BackgroundRuntimeExe) ? options.InteractiveRuntimeExe : options.BackgroundRuntimeExe;
                    if (!File.Exists(bgExe) || !File.Exists(bgModel))
                        return Incomplete("PAIRED_BACKGROUND_LOAD_UNAVAILABLE", "не знайдено runtime/модель фонового GPU-навантаження LLM.");
                    LlamaServerProcess bgProc;
                    try
                    {
                        bgProc = await LlamaServerProcess.StartAsync(bgExe, bgModel, options.ContextSize, threads, options.LoadTimeoutSeconds,
                            cancellationToken, new LlamaLaunchOptions { GpuLayers = options.BackgroundGpuLayers > 0 ? options.BackgroundGpuLayers : 99 });
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        return Incomplete("PAIRED_BACKGROUND_LOAD_UNAVAILABLE", "фонове GPU-навантаження LLM не запустилося: " + ex.Message);
                    }
                    background = bgProc;
                    childPids.Add(bgProc.ProcessId);
                    Log($"фонове GPU-навантаження LLM запущено: pid={bgProc.ProcessId}, gpuLayers={bgProc.GpuLayers}, endpoint={bgProc.Endpoint}");
                    bgCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var token = bgCts.Token;
                    bgTask = Task.Run(async () =>
                    {
                        for (var i = 0; i < Math.Max(1, options.BackgroundIterations) && !token.IsCancellationRequested; i++)
                        {
                            try
                            {
                                await bgProc.CompleteAsync(http, new LlmRequest(new[] { new LlmMessage("user", "Generate a detailed paragraph about offline AI.") },
                                    MaxOutputTokens: 96, Temperature: 0), token);
                                Interlocked.Increment(ref bgCompleted);
                            }
                            catch (OperationCanceledException) { break; }
                            catch (Exception) when (!token.IsCancellationRequested)
                            {
                                if (Interlocked.Increment(ref bgErrors) >= 3) break;
                            }
                        }
                    }, token);
                }
                else
                {
                    return Incomplete("PAIRED_BACKGROUND_LOAD_UNAVAILABLE", $"невідомий вид фонового GPU-навантаження '{options.BackgroundLoad}'.");
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                bgStartError = ex.GetType().Name + ": " + ex.Message;
            }
            if (bgStartError is not null)
            {
                bgCts?.Cancel();
                if (bgTask is not null) { try { await bgTask; } catch { } }
                bgCts?.Dispose();
                background?.Dispose();
                return Incomplete("PAIRED_BACKGROUND_LOAD_UNAVAILABLE", "фонове GPU-навантаження не запустилося: " + bgStartError);
            }

            List<double> treatmentSamples;
            int treatmentTimeouts;
            bool treatmentSwap;
            string treatmentSwapDetail;
            try
            {
                using var monitor = new GpuMemoryMonitor(clock);
                monitor.Start();
                var (samples, timeouts, error) = await MeasureAsync("treatment");
                monitor.Stop();
                treatmentSwap = monitor.SwapDetected;
                treatmentSwapDetail = monitor.Detail;
                if (error is not null) return Incomplete("PAIRED_RUNTIME_ERROR", "treatment: " + error);
                treatmentSamples = samples;
                treatmentTimeouts = timeouts;
            }
            finally
            {
                bgCts?.Cancel();
                if (bgTask is not null)
                {
                    try { await bgTask; } catch { /* фонове навантаження не має ламати вимірювання */ }
                }
                bgCts?.Dispose();
                background?.Dispose();
            }
            peakRamMb = Math.Max(peakRamMb, PeakRamNow(background as LlamaServerProcess));
            peakVramMb = options.VramPeakMbProvider?.Invoke() ?? EstimateVramMb(options, modelId, bgModelId);
            if (peakVramMb <= 0) peakVramMb = EstimateVramMb(options, modelId, bgModelId);
            Log($"treatment завершено: n={treatmentSamples.Count}, тайм-аутів {treatmentTimeouts}; фонове навантаження: ітерацій {bgCompleted}, помилок {bgErrors}; {treatmentSwapDetail}");
            if (bgCompleted == 0)
                return Incomplete("PAIRED_BACKGROUND_LOAD_UNAVAILABLE", "фонове GPU-навантаження не виконало жодної ітерації — treatment-фаза недійсна.");

            swapDetected = swapDetected || treatmentSwap;
            swapDetail = $"baseline: {swapDetail}; treatment: {treatmentSwapDetail}";
            Log($"пікові ресурси: RAM {peakRamMb.ToString("0.0", CultureInfo.InvariantCulture)} МБ, VRAM {peakVramMb.ToString("0.0", CultureInfo.InvariantCulture)} МБ (оцінка повного сліду резидентної пам'яті)");

            // Зупинка інтерактивного runtime і перевірка сирітських процесів.
            try { interactive.Dispose(); } catch { }
            interactive = null;
            await WaitForExitAsync(childPids, TimeSpan.FromSeconds(5));
            var orphans = FindOrphans(beforeProcesses, childPids);
            Log(orphans.Count == 0 ? "сирітських процесів llama-server/nomad не виявлено." : "СИРІТСЬКІ ПРОЦЕСИ: " + string.Join(", ", orphans));

            var report = GpuPairedComparison.Compare(new GpuPairedRunData
            {
                BaselineProfile = baselineProfile,
                TreatmentProfile = treatmentProfile,
                BaselineLatencyMs = baselineSamples,
                TreatmentLatencyMs = treatmentSamples,
                BaselineTimeouts = baselineTimeouts,
                TreatmentTimeouts = treatmentTimeouts,
                SwapDetected = swapDetected,
                SwapDetail = swapDetail,
                PeakRamMb = peakRamMb,
                PeakVramMb = peakVramMb,
                OrphanProcesses = orphans,
                LimitPercent = options.LimitPercent,
                RunLog = log.ToString()
            }, clock);
            Log($"результат: {report.Status} ({report.ReasonCode}) — {report.Reason}");
            return report with { RunLog = log.ToString() };
        }
        catch (OperationCanceledException)
        {
            return Incomplete("PAIRED_TIMEOUT", "парний прогін перервано (тайм-аут або скасування).");
        }
        finally
        {
            try { interactive?.Dispose(); } catch { }
            await WaitForExitAsync(childPids, TimeSpan.FromSeconds(3));
        }
    }

    private static async Task<(bool Ok, bool TimedOut, string? Error)> SendAsync(LlamaServerProcess proc, HttpClient http, string prompt, int maxTokens, int timeoutMs, CancellationToken outer)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        cts.CancelAfter(Math.Max(1000, timeoutMs));
        try
        {
            await proc.CompleteAsync(http, new LlmRequest(new[] { new LlmMessage("user", prompt) }, MaxOutputTokens: maxTokens, Temperature: 0), cts.Token);
            return (true, false, null);
        }
        catch (OperationCanceledException) when (!outer.IsCancellationRequested)
        {
            return (false, true, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (false, false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static double EstimateVramMb(GpuPairedRunOptions options, string modelId, string bgModelId)
    {
        double mb = 0;
        if (options.GpuLayers > 0 && File.Exists(options.ModelPath))
            mb += new FileInfo(options.ModelPath).Length / 1048576.0 + 64;
        var bgModel = string.IsNullOrWhiteSpace(options.BackgroundModelPath) ? options.ModelPath : options.BackgroundModelPath;
        if (string.Equals(options.BackgroundLoad, "embeddings-gpu", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(options.BackgroundLoad, "llm-gpu", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(bgModel)) mb += new FileInfo(bgModel).Length / 1048576.0 + 64;
        }
        return Math.Round(mb, 1);
    }

    private static Dictionary<string, int> SnapshotProcesses()
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "llama-server", "nomad" })
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { result[p.Id.ToString(CultureInfo.InvariantCulture)] = p.Id; } finally { p.Dispose(); }
                }
            }
            catch { /* перелік процесів недоступний — не валимо прогін */ }
        }
        return result;
    }

    private static async Task WaitForExitAsync(IEnumerable<int> pids, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        foreach (var pid in pids.Distinct())
        {
            while (DateTimeOffset.UtcNow < deadline)
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    if (p.HasExited) break;
                }
                catch (ArgumentException) { break; }
                catch { break; }
                await Task.Delay(100);
            }
        }
    }

    private static List<string> FindOrphans(Dictionary<string, int> before, List<int> childPids)
    {
        var orphans = new List<string>();
        foreach (var pid in childPids.Distinct())
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!p.HasExited) orphans.Add($"{p.ProcessName}(pid={pid})");
            }
            catch (ArgumentException) { /* процес завершився */ }
            catch { /* недоступно */ }
        }
        foreach (var name in new[] { "llama-server", "nomad" })
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        var key = p.Id.ToString(CultureInfo.InvariantCulture);
                        if (!before.ContainsKey(key) && !orphans.Any(o => o.Contains("pid=" + key, StringComparison.Ordinal)))
                            orphans.Add($"{name}(pid={p.Id})");
                    }
                    finally { p.Dispose(); }
                }
            }
            catch { /* перелік процесів недоступний */ }
        }
        return orphans;
    }
}

/// <summary>
/// Wave 1: монітор тиску пам'яті/свопу під час фази парного прогону (Windows: GlobalMemoryStatusEx).
/// Своп фіксується, якщо вільної фізичної RAM менше 5% або commit charge перевищує 90% ліміту коміту.
/// </summary>
internal sealed class GpuMemoryMonitor : IDisposable
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private Task? _task;
    private bool _running;
    private ulong _minAvailPhys;
    private ulong _maxCommit;
    private ulong _commitLimit;
    private ulong _totalPhys;
    private int _samples;

    public GpuMemoryMonitor(Func<DateTimeOffset> clock) => _clock = clock;

    public bool SwapDetected { get; private set; }
    public string Detail { get; private set; } = "моніторинг пам'яті недоступний";

    public void Start()
    {
        if (!OperatingSystem.IsWindows()) return;
        _running = true;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _task = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                Sample();
                try { await Task.Delay(100, token); } catch (OperationCanceledException) { break; }
            }
        }, token);
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        try { _cts?.Cancel(); } catch { }
        try { _task?.Wait(2000); } catch { }
        _cts?.Dispose();
        _cts = null;
        if (!OperatingSystem.IsWindows() || _samples == 0) return;
        lock (_lock)
        {
            var lowPhys = _totalPhys > 0 && _minAvailPhys < _totalPhys / 20; // < 5% фізичної RAM
            var highCommit = _commitLimit > 0 && _maxCommit > _commitLimit / 10 * 9; // > 90% ліміту коміту
            SwapDetected = lowPhys || highCommit;
            Detail = $"мін. вільно RAM {(_minAvailPhys / 1048576.0).ToString("0", CultureInfo.InvariantCulture)} МБ із {(_totalPhys / 1048576.0).ToString("0", CultureInfo.InvariantCulture)} МБ; " +
                     $"макс. commit {(_maxCommit / 1048576.0).ToString("0", CultureInfo.InvariantCulture)} МБ із {(_commitLimit / 1048576.0).ToString("0", CultureInfo.InvariantCulture)} МБ; " +
                     $"своп/тиск: {(SwapDetected ? "ТАК" : "ні")}";
        }
    }

    private void Sample()
    {
        try
        {
            var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status)) return;
            lock (_lock)
            {
                _samples++;
                _totalPhys = status.ullTotalPhys;
                if (_minAvailPhys == 0 || status.ullAvailPhys < _minAvailPhys) _minAvailPhys = status.ullAvailPhys;
                _commitLimit = status.ullTotalPageFile;
                var commit = status.ullTotalPageFile > status.ullAvailPageFile ? status.ullTotalPageFile - status.ullAvailPageFile : 0;
                if (commit > _maxCommit) _maxCommit = commit;
            }
        }
        catch { /* моніторинг не має ламати прогін */ }
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
}
