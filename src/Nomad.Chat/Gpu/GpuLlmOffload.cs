using System.Globalization;
using Nomad.Ai;

namespace Nomad.Chat.Gpu;

/// <summary>
/// GPU-04: пошук сумісного з GPU backend runtime llama.cpp у корені NOMAD. Перевіряється лише
/// наявність файлів runtime і бібліотеки backend (факт файлової системи); виконання процесу,
/// завантаження з інтернету та встановлення компонентів не виконуються. Наявність файлу не є
/// доказом працездатності backend — остаточну перевірку дає фактичний запуск моделі (fallback на CPU у разі помилки).
/// </summary>
public static class GpuLlmRuntimeLocator
{
    private static readonly string[] PortableRoots = { "engines/llama.cpp", "runtime/llama.cpp", "tools/llama.cpp" };

    private static string ExecutableName => OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";

    public static IReadOnlyList<string> LibraryNames(string backend) => backend.Trim().ToUpperInvariant() switch
    {
        GpuBackends.Cuda => new[] { "ggml-cuda.dll", "ggml-cuda.so", "libggml-cuda.so", "ggml-cuda.dylib" },
        GpuBackends.Vulkan => new[] { "ggml-vulkan.dll", "ggml-vulkan.so", "libggml-vulkan.so", "ggml-vulkan.dylib" },
        GpuBackends.OpenCl => new[] { "ggml-opencl.dll", "ggml-opencl.so", "libggml-opencl.so", "ggml-opencl.dylib" },
        GpuBackends.Sycl => new[] { "ggml-sycl.dll", "ggml-sycl.so", "libggml-sycl.so", "ggml-sycl.dylib" },
        _ => Array.Empty<string>()
    };

    /// <summary>
    /// Пошук runtime для конкретного backend. preferredRuntimeExe — runtime, який обрав LLM Engine
    /// (перевіряється першим); root — корінь NOMAD (portable-каталоги). Без сканування дисків.
    /// </summary>
    public static GpuLlmRuntimeMatch? FindForBackend(string backend, string? preferredRuntimeExe, string? root)
    {
        var libs = LibraryNames(backend);
        if (libs.Count == 0) return null;
        foreach (var dir in CandidateDirectories(preferredRuntimeExe, root))
        {
            var exe = Path.Combine(dir, ExecutableName);
            if (!File.Exists(exe)) continue;
            string? library = null;
            try
            {
                var files = Directory.GetFiles(dir).Select(Path.GetFileName).Where(n => n is not null).ToList();
                library = files.FirstOrDefault(f => libs.Contains(f!, StringComparer.OrdinalIgnoreCase));
            }
            catch
            {
                // Каталог недоступний — пропускаємо.
            }
            if (library is null) continue;
            return new GpuLlmRuntimeMatch
            {
                Backend = backend, RuntimeExe = Path.GetFullPath(exe), Library = library,
                Evidence = new[]
                {
                    $"runtime: {Path.GetFileName(exe)}",
                    $"бібліотека backend: {library}",
                    $"каталог runtime: {Path.GetRelativePath(root ?? dir, dir).Replace('\\', '/')}"
                }
            };
        }
        return null;
    }

    public static IReadOnlyDictionary<string, GpuLlmRuntimeMatch> FindAll(string? root, string? preferredRuntimeExe,
        IEnumerable<string> backends)
    {
        var result = new Dictionary<string, GpuLlmRuntimeMatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var backend in backends)
        {
            if (string.Equals(backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase)) continue;
            var match = FindForBackend(backend, preferredRuntimeExe, root);
            if (match is not null) result[match.Backend] = match;
        }
        return result;
    }

    private static IEnumerable<string> CandidateDirectories(string? preferredRuntimeExe, string? root)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in RawCandidates(preferredRuntimeExe, root))
        {
            string full;
            try { full = Path.GetFullPath(dir); }
            catch { continue; }
            if (!Directory.Exists(full)) continue;
            if (seen.Add(full)) yield return full;
        }
    }

    private static IEnumerable<string> RawCandidates(string? preferredRuntimeExe, string? root)
    {
        if (!string.IsNullOrWhiteSpace(preferredRuntimeExe))
        {
            var exeDir = Path.GetDirectoryName(Path.GetFullPath(preferredRuntimeExe));
            if (!string.IsNullOrEmpty(exeDir))
            {
                yield return exeDir;
                var parent = Path.GetDirectoryName(exeDir);
                if (!string.IsNullOrEmpty(parent))
                {
                    foreach (var sub in SortedSubDirectories(parent)) yield return sub;
                }
            }
        }
        if (string.IsNullOrWhiteSpace(root)) yield break;
        foreach (var relative in PortableRoots)
        {
            var baseDir = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(baseDir)) continue;
            yield return baseDir;
            foreach (var sub in SortedSubDirectories(baseDir)) yield return sub;
        }
    }

    private static IEnumerable<string> SortedSubDirectories(string dir)
    {
        string[] subs;
        try { subs = Directory.GetDirectories(dir); }
        catch { return Array.Empty<string>(); }
        Array.Sort(subs, StringComparer.OrdinalIgnoreCase);
        Array.Reverse(subs);
        return subs;
    }
}

public sealed record GpuLlmRuntimeMatch
{
    public string Backend { get; init; } = "";
    public string RuntimeExe { get; init; } = "";
    public string Library { get; init; } = "";
    public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();
}

/// <summary>Вхідні дані для оцінки пам'яті GPU-04 (метадані GGUF + бюджет пам'яті пристрою).</summary>
public sealed record GpuLlmMemoryInput
{
    public int? LayerCount { get; init; }
    public int? EmbeddingLength { get; init; }
    public long ModelSizeBytes { get; init; }
    public int ContextSize { get; init; }
    /// <summary>Пам'ять пристрою (байт), заявлена API/драйвером; null — невідомо.</summary>
    public ulong? DeviceMemoryBytes { get; init; }
    /// <summary>Інтегрований GPU зі спільною RAM (бюджет обмежується вільною RAM).</summary>
    public bool Integrated { get; init; }
    /// <summary>Фактично вільна RAM (байт) для інтегрованих GPU; null — невідомо.</summary>
    public ulong? AvailableRamBytes { get; init; }
    /// <summary>"AUTO" або ціле 0–999.</summary>
    public string GpuLayersSetting { get; init; } = "AUTO";
    /// <summary>"AUTO" або тип KV-cache llama.cpp (f16, q8_0, q4_0…).</summary>
    public string KvCacheType { get; init; } = "AUTO";
}

public sealed record GpuLlmMemoryPlan
{
    public bool Ok { get; init; }
    public string Code { get; init; } = LlmGpuFallbackCodes.None;
    public string Reason { get; init; } = "";
    public int GpuLayers { get; init; }
    public int? TotalLayers { get; init; }
    public string KvCacheType { get; init; } = "AUTO";
    public ulong EstimatedBytes { get; init; }
    public ulong? BudgetBytes { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>
/// GPU-04: контроль пам'яті при розподілі шарів LLM між GPU і CPU. Оцінки прозорі й навмисно
/// консервативні: ваги на шар = розмір файлу / block_count; KV-cache на шар = 2 × context ×
/// embedding_length × розмір елемента (верхня межа, GQA може потребувати менше); буфери — 64 МіБ;
/// резерв пристрою — max(64 МіБ, 10% пам'яті). Невідомі дані не вигадуються: AUTO без метаданих →
/// відмова з причиною; ручне значення дозволене з попередженням (fallback на CPU у разі OOM).
/// </summary>
public static class GpuLlmMemoryPlanner
{
    public const ulong OverheadBytes = 64UL * 1024 * 1024;

    public static readonly string[] KvCacheTypes =
    {
        "AUTO", "f32", "f16", "bf16", "f8_e4m3", "q8_0", "q4_0", "q4_1", "iq4_nl", "q5_0", "q5_1"
    };

    public static string NormalizeKvCacheType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "AUTO";
        var v = value.Trim();
        var match = KvCacheTypes.FirstOrDefault(t => string.Equals(t, v, StringComparison.OrdinalIgnoreCase));
        return match is null ? "AUTO" : match;
    }

    private static double BytesPerElement(string kvCacheType) => kvCacheType switch
    {
        "f32" => 4.0,
        "f16" or "bf16" => 2.0,
        "f8_e4m3" => 1.0,
        "q8_0" => 1.0625,
        "q4_0" => 0.5625,
        "q4_1" => 0.625,
        "iq4_nl" => 0.5625,
        "q5_0" => 0.6875,
        "q5_1" => 0.75,
        _ => 2.0 // AUTO: llama.cpp типово f16
    };

    public static GpuLlmMemoryPlan Plan(GpuLlmMemoryInput input)
    {
        var notes = new List<string>();
        var kv = NormalizeKvCacheType(input.KvCacheType);
        if (!string.Equals(kv, (input.KvCacheType ?? "AUTO").Trim(), StringComparison.OrdinalIgnoreCase))
            notes.Add($"gpuEngine.kvCacheType '{input.KvCacheType}' невідомий — використано AUTO (f16).");
        var totalLayers = input.LayerCount is > 0 ? input.LayerCount : null;

        var setting = string.IsNullOrWhiteSpace(input.GpuLayersSetting)
            ? "AUTO" : input.GpuLayersSetting.Trim().ToUpperInvariant();
        int? manualLayers = null;
        if (setting != "AUTO")
        {
            if (int.TryParse(setting, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed is >= 0 and <= 999)
                manualLayers = parsed;
            else
            {
                notes.Add($"gpuLayers '{input.GpuLayersSetting}' некоректне — використано AUTO.");
                setting = "AUTO";
            }
        }
        if (manualLayers == 0)
            return Fail(LlmGpuFallbackCodes.GpuLayersZero,
                "gpuLayers=0 — GPU-шари для цієї моделі не виділяються (явний CPU-only); обрано CPU.", totalLayers, kv, notes);

        if (manualLayers is null && totalLayers is null)
            return Fail(LlmGpuFallbackCodes.LayerCountUnknown,
                "кількість шарів моделі невідома (block_count відсутній у GGUF) — автоматичний GPU offload неможливий; обрано CPU.",
                totalLayers, kv, notes);
        if (manualLayers is null && input.EmbeddingLength is not > 0)
            return Fail(LlmGpuFallbackCodes.InsufficientGpuMemory,
                "недостатньо метаданих для оцінки пам'яті GPU (embedding_length відсутній у GGUF) — автоматичний offload неможливий; обрано CPU.",
                totalLayers, kv, notes);
        if (manualLayers is null && input.ModelSizeBytes <= 0)
            return Fail(LlmGpuFallbackCodes.InsufficientGpuMemory,
                "розмір файлу моделі невідомий — оцінка пам'яті GPU неможлива; обрано CPU.", totalLayers, kv, notes);

        // Бюджет пам'яті пристрою.
        ulong? total = input.DeviceMemoryBytes is > 0 ? input.DeviceMemoryBytes : null;
        if (input.Integrated)
        {
            if (input.AvailableRamBytes is > 0)
            {
                total = total is ulong dev ? Math.Min(dev, input.AvailableRamBytes.Value) : input.AvailableRamBytes.Value;
                notes.Add($"інтегрований GPU: спільна RAM, бюджет обмежено вільною RAM ({Gb(input.AvailableRamBytes.Value)}).");
            }
            else if (total is not null)
            {
                notes.Add("інтегрований GPU: вільна RAM невідома — використано заявлену пам'ять пристрою.");
            }
        }
        ulong? budget = null;
        if (total is ulong t && t > 0)
        {
            var reserve = Math.Max(64UL * 1024 * 1024, t / 10);
            budget = t > reserve ? t - reserve : 0;
            notes.Add($"пам'ять пристрою {Gb(t)}; резерв {Gb(reserve)}; доступно для шарів {Gb(budget.Value)}.");
        }
        else
        {
            notes.Add("пам'ять GPU невідома (API/драйвер не повідомили) — AUTO offload неможливий без бюджету.");
        }

        // Оцінка пам'яті на шар.
        ulong? weightsPerLayer = totalLayers is > 0 && input.ModelSizeBytes > 0
            ? (ulong)Math.Ceiling(input.ModelSizeBytes / (double)totalLayers.Value)
            : null;
        ulong? kvPerLayer = null;
        if (input.EmbeddingLength is > 0 && input.ContextSize > 0)
        {
            var bytes = 2.0 * input.ContextSize * input.EmbeddingLength.Value * BytesPerElement(kv);
            kvPerLayer = (ulong)Math.Ceiling(bytes);
            notes.Add($"оцінка KV-cache на шар: {Mb(kvPerLayer.Value)} (K+V, {input.ContextSize} токенів, n_embd={input.EmbeddingLength}, тип {kv}; верхня межа).");
        }
        ulong? perLayer = weightsPerLayer is not null && kvPerLayer is not null
            ? weightsPerLayer.Value + kvPerLayer.Value
            : null;
        if (weightsPerLayer is not null)
            notes.Add($"оцінка ваг на шар: {Mb(weightsPerLayer.Value)} ({totalLayers} шарів).");

        if (manualLayers is int requested)
        {
            var layers = requested;
            if (totalLayers is int tl && layers > tl)
            {
                notes.Add($"ручне gpuLayers={layers} перевищує кількість шарів моделі ({tl}) — обмежено до {tl}.");
                layers = tl;
            }
            if (budget is ulong b && perLayer is ulong pl)
            {
                var maxLayers = b > OverheadBytes ? (int)Math.Min(int.MaxValue, (b - OverheadBytes) / pl) : 0;
                if (layers > maxLayers)
                {
                    notes.Add($"ручне gpuLayers={layers} перевищує бюджет пам'яті — обмежено до {maxLayers}.");
                    layers = maxLayers;
                }
                if (layers <= 0)
                    return Fail(LlmGpuFallbackCodes.InsufficientGpuMemory,
                        $"недостатньо пам'яті GPU навіть для одного шару (бюджет {Gb(b)}, буфери {Mb(OverheadBytes)}, шар {Mb(pl)}); обрано CPU.",
                        totalLayers, kv, notes);
                var est = OverheadBytes + (ulong)layers * pl;
                return Ok(layers, totalLayers, kv, est, b, notes);
            }
            notes.Add("ручне gpuLayers: бюджет пам'яті або метадані неповні — значення не перевірено; у разі помилки запуску/OOM буде fallback на CPU.");
            var estManual = perLayer is ulong p ? OverheadBytes + (ulong)layers * p : 0;
            return Ok(layers, totalLayers, kv, estManual, budget, notes);
        }

        // AUTO.
        if (budget is null)
            return Fail(LlmGpuFallbackCodes.InsufficientGpuMemory,
                "пам'ять GPU невідома — автоматичний розподіл шарів неможливий; обрано CPU (можна задати gpuEngine.gpuLayers вручну).",
                totalLayers, kv, notes);
        if (perLayer is null)
            return Fail(LlmGpuFallbackCodes.InsufficientGpuMemory,
                "недостатньо метаданих (ваги шару або KV-cache) для автоматичної оцінки; обрано CPU.", totalLayers, kv, notes);
        if (budget.Value <= OverheadBytes)
            return Fail(LlmGpuFallbackCodes.InsufficientGpuMemory,
                $"бюджет пам'яті GPU {Gb(budget.Value)} менший за службові буфери {Mb(OverheadBytes)}; обрано CPU.",
                totalLayers, kv, notes);
        var fitLayers = (budget.Value - OverheadBytes) / perLayer.Value;
        var autoLayers = fitLayers >= (ulong)totalLayers!.Value ? totalLayers.Value : (int)fitLayers;
        if (autoLayers <= 0)
            return Fail(LlmGpuFallbackCodes.InsufficientGpuMemory,
                $"недостатньо пам'яті GPU навіть для одного шару (бюджет {Gb(budget.Value)}, буфери {Mb(OverheadBytes)}, шар {Mb(perLayer.Value)}); обрано CPU.",
                totalLayers, kv, notes);
        var estimated = OverheadBytes + (ulong)autoLayers * perLayer.Value;
        if (autoLayers == totalLayers.Value) notes.Add("усі шари моделі вміщуються в бюджет GPU (повний offload).");
        else notes.Add($"частковий offload: {autoLayers} із {totalLayers} шарів на GPU, решта — на CPU.");
        return Ok(autoLayers, totalLayers, kv, estimated, budget, notes);
    }

    private static GpuLlmMemoryPlan Ok(int layers, int? totalLayers, string kv, ulong estimated, ulong? budget, List<string> notes) => new()
    {
        Ok = true, Code = LlmGpuFallbackCodes.None, GpuLayers = layers, TotalLayers = totalLayers, KvCacheType = kv,
        EstimatedBytes = estimated, BudgetBytes = budget, Notes = notes
    };

    private static GpuLlmMemoryPlan Fail(string code, string reason, int? totalLayers, string kv, List<string> notes) => new()
    {
        Ok = false, Code = code, Reason = reason, GpuLayers = 0, TotalLayers = totalLayers, KvCacheType = kv,
        Notes = notes
    };

    private static string Gb(ulong bytes) => (bytes / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " ГБ";
    private static string Mb(ulong bytes) => (bytes / 1048576.0).ToString("0.#", CultureInfo.InvariantCulture) + " МБ";
}

/// <summary>
/// GPU-04: чистий планувальник запуску LLM через сумісний GGUF-runtime (llama.cpp). Політика режимів
/// узгоджена з GPU-03 (GpuExecutionPlanner): CPU — без GPU; CPU-GPU — частковий/повний offload;
/// GPU — повний offload (за AUTO-шарів; ручне gpuLayers=0 → CPU); AUTO — без рішення планувальника GPU-06
/// обирає CPU (AUTO_CPU), з рішенням GPU-06 — вибраний ним CPU або CPU-GPU (шари й пам'ять перевіряються тут
/// для конкретної моделі); вимкнений GPU ENGINE → fallback/відхилення; fallback на CPU лише коли cpuFallback=true.
/// Планувальник не запускає процесів і не змінює конфігурацію.
/// </summary>
public static class GpuLlmOffloadPlanner
{
    public static LlmGpuLaunchPlan Plan(LlmGpuOffloadRequest request, GpuExecutionPolicy policy,
        GpuBackendDiscoveryReport? backends, IReadOnlyDictionary<string, GpuLlmRuntimeMatch> runtimeMatches,
        Func<DateTimeOffset> clock, GpuSchedulerDecision? schedulerDecision = null)
    {
        var now = clock().ToString("O");
        var op = string.IsNullOrWhiteSpace(request.Operation)
            ? GpuOperations.LlmInference : request.Operation.Trim().ToUpperInvariant();
        var configured = GpuExecutionPlanner.NormalizeMode(policy.ConfiguredMode) ?? GpuModes.Cpu;
        var asked = GpuExecutionPlanner.NormalizeMode(request.RequestedMode) ?? configured;
        var requested = asked;
        var scheduler = schedulerDecision is { Adaptive: true } ? schedulerDecision : null;
        var layersSetting = GpuExecutionPlanner.NormalizeGpuLayers(request.GpuLayers ?? policy.GpuLayers);
        var kvRequested = request.KvCacheType ?? policy.KvCacheType ?? "AUTO";
        var diagnostics = new List<string>
        {
            $"режим: запит {asked}; конфігурація {configured}; gpuEngine.enabled={Bool(policy.Enabled)}; " +
            $"cpuFallback={Bool(policy.CpuFallback)}; preferredBackend={NormalizeBackend(policy.PreferredBackend)}; " +
            $"gpuLayers={layersSetting}; kvCacheType={kvRequested}",
            $"модель: id={request.ModelId}; формат={request.ModelFormat}; квантизація={request.Quantization}; " +
            $"архітектура={request.Architecture}; шарів={(request.LayerCount is int lc ? lc.ToString(CultureInfo.InvariantCulture) : "UNKNOWN")}; " +
            $"contextSize={request.ContextSize}; розмір={request.ModelSizeBytes} Б"
        };

        // GPU-06: параметри рішення планувальника додаються до LaunchParameters (лише для адаптивного AUTO).
        LlmGpuLaunchPlan AttachScheduler(LlmGpuLaunchPlan plan)
        {
            if (scheduler is null) return plan;
            var p = new Dictionary<string, string>(plan.LaunchParameters)
            {
                ["scheduler"] = "GPU-06",
                ["schedulerRequested"] = scheduler.RequestedMode,
                ["schedulerSelected"] = scheduler.SelectedMode,
                ["schedulerReason"] = scheduler.ReasonCode
            };
            if (!string.IsNullOrEmpty(scheduler.ProfileKey))
                p["schedulerProfile"] = scheduler.ProfileKey.Length > 16 ? scheduler.ProfileKey[..16] : scheduler.ProfileKey;
            if (scheduler.GainPercent is double gain) p["schedulerGainPercent"] = gain.ToString("0.0", CultureInfo.InvariantCulture);
            return plan with { LaunchParameters = p };
        }

        IReadOnlyDictionary<string, string> Parameters(string mode, string backend, string device, string gpuLayers,
            string kvCache)
        {
            var p = new Dictionary<string, string>
            {
                ["operation"] = op,
                ["mode"] = mode,
                ["backend"] = backend,
                ["device"] = device,
                ["gpuLayers"] = gpuLayers,
                ["kvCacheType"] = kvCache,
                ["contextSize"] = request.ContextSize.ToString(CultureInfo.InvariantCulture)
            };
            if (!string.IsNullOrWhiteSpace(request.ModelId)) p["modelId"] = request.ModelId;
            if (!string.IsNullOrWhiteSpace(request.ModelFormat)) p["modelFormat"] = request.ModelFormat;
            if (!string.IsNullOrWhiteSpace(request.Quantization)) p["quantization"] = request.Quantization;
            if (!string.IsNullOrWhiteSpace(request.Architecture)) p["architecture"] = request.Architecture;
            if (request.LayerCount is int layers) p["totalLayers"] = layers.ToString(CultureInfo.InvariantCulture);
            if (request.ModelSizeBytes > 0) p["modelSizeBytes"] = request.ModelSizeBytes.ToString(CultureInfo.InvariantCulture);
            return p;
        }

        LlmGpuLaunchPlan CpuPlan(bool fallbackUsed, string code, string reason)
        {
            if (fallbackUsed && !string.IsNullOrWhiteSpace(request.FailureReason) && string.IsNullOrEmpty(reason))
                reason = request.FailureReason!;
            return AttachScheduler(new LlmGpuLaunchPlan
            {
                Runnable = true, Mode = GpuModes.Cpu, RequestedMode = asked, Backend = GpuBackends.Cpu,
                Device = "CPU", DeviceArgument = "", GpuLayers = 0, GpuLayersSetting = "0",
                TotalLayers = request.LayerCount, KvCacheType = "AUTO", RuntimePath = null,
                AccelerationStatus = GpuAccelerationStatuses.NotImplemented, FallbackUsed = fallbackUsed,
                FallbackReasonCode = code, FallbackReason = reason,
                LaunchParameters = Parameters(GpuModes.Cpu, GpuBackends.Cpu, "CPU", "0", "AUTO"),
                Diagnostics = diagnostics, CreatedAt = now
            });
        }

        LlmGpuLaunchPlan Reject(string code, string reason)
        {
            diagnostics.Add($"запуск відхилено ({code}): {reason}");
            return AttachScheduler(new LlmGpuLaunchPlan
            {
                Runnable = false, Mode = GpuModes.None, RequestedMode = asked, Backend = GpuBackends.None,
                Device = "NONE", GpuLayers = 0, GpuLayersSetting = "0", TotalLayers = request.LayerCount,
                AccelerationStatus = GpuAccelerationStatuses.NotImplemented, FallbackUsed = false,
                FallbackReasonCode = code, FallbackReason = reason, Error = reason,
                LaunchParameters = Parameters(GpuModes.None, GpuBackends.None, "NONE", "0", "AUTO"),
                Diagnostics = diagnostics, CreatedAt = now
            });
        }

        LlmGpuLaunchPlan FallbackOrReject(string code, string reason)
        {
            if (!policy.CpuFallback)
            {
                diagnostics.Add("gpuEngine.cpuFallback=false — повернення на CPU заборонено; запуск відхилено.");
                return Reject(LlmGpuFallbackCodes.CpuFallbackDisabled,
                    $"{reason} Повернення на CPU заборонено (gpuEngine.cpuFallback=false).");
            }
            diagnostics.Add($"Fallback на CPU ({code}): {reason}");
            return CpuPlan(true, code, reason);
        }

        // 0. Повернення на CPU після збою GPU-запуску (ініціює LLM Engine; політика cpuFallback дотримується).
        if (request.ForceCpu)
        {
            var why = string.IsNullOrWhiteSpace(request.FailureReason)
                ? "GPU-запуск не вдався; обрано CPU." : $"GPU-запуск не вдався: {request.FailureReason}; обрано CPU.";
            if (!policy.CpuFallback)
                return Reject(LlmGpuFallbackCodes.CpuFallbackDisabled,
                    $"{why} Повернення на CPU заборонено (gpuEngine.cpuFallback=false).");
            diagnostics.Add($"вимушений CPU ({LlmGpuFallbackCodes.GpuExecutionFailed}): {why}");
            return CpuPlan(true, LlmGpuFallbackCodes.GpuExecutionFailed, why);
        }

        // 1. Режим CPU: GPU не використовується.
        if (requested == GpuModes.Cpu)
        {
            diagnostics.Add("режим CPU: GPU offload не застосовується (CPU-only).");
            return CpuPlan(false, LlmGpuFallbackCodes.None, "");
        }

        // 2. GPU ENGINE вимкнено конфігурацією.
        if (!policy.Enabled)
        {
            const string reason = "gpuEngine.enabled=false — GPU ENGINE вимкнено конфігурацією; GPU offload не застосовується.";
            diagnostics.Add(reason);
            return FallbackOrReject(LlmGpuFallbackCodes.Disabled, reason);
        }

        // 3. AUTO: адаптивний вибір режиму (GPU-06) за профілем benchmark конкретної моделі, порогом вигоди
        //    та доступністю GPU ENGINE; без рішення планувальника — чесно CPU (AUTO_CPU).
        if (asked == GpuModes.Auto)
        {
            if (scheduler is null || scheduler.SelectedMode is not (GpuModes.CpuGpu or GpuModes.Gpu))
            {
                var reason = scheduler is null
                    ? "AUTO: даних benchmark для вибору GPU offload немає (GPU-05); обрано CPU (ТЗ §4.4)."
                    : $"AUTO: {scheduler.Reason}";
                diagnostics.Add(reason);
                return CpuPlan(false, LlmGpuFallbackCodes.AutoCpu, reason);
            }
            requested = scheduler.SelectedMode;
            diagnostics.Add($"GPU-06: {scheduler.Summary}");
            foreach (var note in scheduler.Notes) diagnostics.Add(note);
        }

        // 4. Вибір GPU backend (правила узгоджені з GpuExecutionPlanner, GPU-03).
        var pref = NormalizeBackend(policy.PreferredBackend);
        if (pref == GpuBackends.Cpu)
            return FallbackOrReject(LlmGpuFallbackCodes.PreferredCpu,
                "gpuEngine.preferredBackend=CPU — GPU backend не вибирається.");
        if (pref != GpuBackends.Auto && !GpuBackends.All.Contains(pref))
            return FallbackOrReject(LlmGpuFallbackCodes.NoGpuBackend,
                $"невідомий gpuEngine.preferredBackend '{policy.PreferredBackend}'; GPU backend не вибрано.");
        if (backends is null || backends.Backends.Count == 0)
            return FallbackOrReject(LlmGpuFallbackCodes.BackendCheckPending,
                "перевірка backend не дала результатів (див. /gpu backends).");

        var candidates = pref == GpuBackends.Auto
            ? backends.Backends.Where(b => !string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase)).ToList()
            : backends.Backends.Where(b => string.Equals(b.Backend, pref, StringComparison.OrdinalIgnoreCase)).ToList();
        if (candidates.Count == 0)
            return FallbackOrReject(LlmGpuFallbackCodes.NoGpuBackend,
                pref == GpuBackends.Auto
                    ? "у перевірці backend немає жодного GPU backend (див. /gpu backends)."
                    : $"backend {pref} відсутній у перевірці backend (див. /gpu backends).");

        bool StatusAllows(string status) => status is GpuSupportStatuses.Supported or GpuSupportStatuses.Partial
            || (status == GpuSupportStatuses.Experimental && policy.AllowExperimental);
        string? EntryStatus(string backend) => backends.Matrix.Entries
            .FirstOrDefault(e => string.Equals(e.Backend, backend, StringComparison.OrdinalIgnoreCase) && e.Operation == op)?.Status;

        // GPU-02 повертає для доступного API статус UNSUPPORTED («GPU-04+»); у GPU-04 backend стає придатним
        // для LLM_INFERENCE, якщо API підтверджено (AVAILABLE) і знайдено сумісний GPU-runtime llama.cpp.
        bool ApiAvailableCandidate(GpuBackendInfo b) =>
            b.ApiStatus == GpuApiStatuses.Available &&
            (b.SupportStatus != GpuSupportStatuses.Experimental || policy.AllowExperimental);

        var usable = candidates.Where(b =>
            (StatusAllows(b.SupportStatus) && EntryStatus(b.Backend) is string es && StatusAllows(es)) ||
            (ApiAvailableCandidate(b) && runtimeMatches.ContainsKey(b.Backend))).ToList();
        var summary = string.Join("; ", candidates.Select(b => $"{b.Backend}={b.SupportStatus}"));
        if (usable.Count == 0)
        {
            var experimentalBlocked = !policy.AllowExperimental &&
                candidates.Any(b => b.SupportStatus == GpuSupportStatuses.Experimental || EntryStatus(b.Backend) == GpuSupportStatuses.Experimental);
            if (experimentalBlocked)
                return FallbackOrReject(LlmGpuFallbackCodes.ExperimentalNotAllowed,
                    $"GPU backend має статус EXPERIMENTAL, а gpuEngine.allowExperimental=false ({summary}).");
            if (candidates.Any(b => StatusAllows(b.SupportStatus)))
                return FallbackOrReject(LlmGpuFallbackCodes.OperationUnsupported,
                    $"операція {op} не підтримується GPU backend ({summary}).");
            var apiAvailable = candidates.Where(b => b.ApiStatus == GpuApiStatuses.Available).ToList();
            if (apiAvailable.Count > 0)
            {
                var expected = string.Join("; ", apiAvailable.Select(b =>
                    $"{b.Backend}: {string.Join(", ", GpuLlmRuntimeLocator.LibraryNames(b.Backend))}"));
                return FallbackOrReject(LlmGpuFallbackCodes.GpuRuntimeNotCompatible,
                    $"GPU backend {string.Join("/", apiAvailable.Select(b => b.Backend))} має доступний API, але сумісний " +
                    $"GPU-runtime llama.cpp не знайдено (потрібен llama-server і бібліотека backend: {expected} у теці runtime, " +
                    "напр. engines/llama.cpp/<gpu-build>); GPU offload неможливий, обрано CPU.");
            }
            return FallbackOrReject(LlmGpuFallbackCodes.NoGpuBackend,
                $"жоден GPU backend не здатен виконати операцію {op}: {summary}.");
        }

        // 5. Сумісний GPU-runtime llama.cpp: для кожного придатного backend шукаємо runtime із бібліотекою backend.
        var chosen = usable.FirstOrDefault(b => runtimeMatches.ContainsKey(b.Backend));
        if (chosen is null)
        {
            var backend = usable[0];
            var expected = string.Join(", ", GpuLlmRuntimeLocator.LibraryNames(backend.Backend));
            return FallbackOrReject(LlmGpuFallbackCodes.GpuRuntimeNotCompatible,
                $"GPU backend {backend.Backend} ({backend.SupportStatus}) доступний, але сумісний GPU-runtime llama.cpp " +
                $"не знайдено (потрібен llama-server і бібліотека {expected} у теці runtime, напр. engines/llama.cpp/<gpu-build>); " +
                "GPU offload неможливий, обрано CPU.");
        }
        var match = runtimeMatches[chosen.Backend];
        var chosenEntryStatus = EntryStatus(chosen.Backend);
        if (!StatusAllows(chosen.SupportStatus) || chosenEntryStatus is null || !StatusAllows(chosenEntryStatus))
            diagnostics.Add($"GPU-02 статус {chosen.Backend}={chosen.SupportStatus} (API {chosen.ApiStatus}) не враховує GPU-04; " +
                            "для LLM_INFERENCE backend придатний завдяки підтвердженому API і сумісному GPU-runtime llama.cpp.");
        diagnostics.Add($"вибрано GPU backend {chosen.Backend} ({chosen.SupportStatus}); runtime {match.RuntimeExe} " +
                        $"({match.Library}); операція {op}.");

        // 6. Пристрій: назва з API — для звіту; -dev передається лише якщо preferredDevice є ідентифікатором
        //    пристрою llama.cpp (напр. Vulkan0/CUDA0), бо назва драйвера Windows не збігається з ідентифікатором llama.cpp.
        var preferredDevice = string.IsNullOrWhiteSpace(policy.PreferredDevice) ? "AUTO" : policy.PreferredDevice.Trim();
        string device;
        var deviceArgument = "";
        if (IsLlamaDeviceToken(preferredDevice))
        {
            device = preferredDevice;
            deviceArgument = preferredDevice;
            diagnostics.Add($"пристрій: {device} (ідентифікатор llama.cpp із gpuEngine.preferredDevice; передається як -dev).");
        }
        else
        {
            device = GpuExecutionPlanner.PickDevice(chosen, policy.PreferredDevice, out var deviceNote);
            diagnostics.Add($"пристрій: {device}; {deviceNote}; -dev не передається — llama.cpp використає пристрій свого backend за замовчуванням.");
        }

        GpuApiDevice? apiDevice = chosen.Devices.FirstOrDefault(d => string.Equals(d.Name, device, StringComparison.OrdinalIgnoreCase))
            ?? chosen.Devices.FirstOrDefault(d => string.Equals(d.DeviceType, "GPU", StringComparison.OrdinalIgnoreCase))
            ?? chosen.Devices.FirstOrDefault();
        var integrated = string.Equals(apiDevice?.DeviceType, GpuDeviceTypes.Integrated, StringComparison.OrdinalIgnoreCase);
        var deviceMemoryBytes = apiDevice?.MemoryBytes;
        if (deviceMemoryBytes is not > 0 && apiDevice is not null)
        {
            // Some APIs (notably Vulkan) do not report VRAM in the discovery probe. Reuse memory facts from
            // another API only when the adapter name matches exactly and known vendors do not conflict.
            var corroboratingMemory = backends.Backends
                .Where(b => !string.Equals(b.Backend, chosen.Backend, StringComparison.OrdinalIgnoreCase))
                .SelectMany(b => b.Devices)
                .Where(d => d.MemoryBytes is > 0 && SamePhysicalAdapter(apiDevice, d))
                .Select(d => d.MemoryBytes!.Value)
                .ToArray();
            if (corroboratingMemory.Length > 0)
            {
                deviceMemoryBytes = corroboratingMemory.Min();
                diagnostics.Add($"Vulkan/API не повідомив пам'ять пристрою; для тієї самої відеокарти підтверджено {deviceMemoryBytes.Value} Б іншим API; використано найменше відоме значення.");
            }
        }

        // 7. Контроль пам'яті та розподіл шарів (AUTO або ручне gpuLayers).
        var memPlan = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = request.LayerCount,
            EmbeddingLength = request.EmbeddingLength,
            ModelSizeBytes = request.ModelSizeBytes,
            ContextSize = request.ContextSize,
            DeviceMemoryBytes = deviceMemoryBytes,
            Integrated = integrated,
            AvailableRamBytes = request.AvailableRamBytes,
            GpuLayersSetting = layersSetting,
            KvCacheType = kvRequested
        });
        diagnostics.AddRange(memPlan.Notes);
        if (!memPlan.Ok)
            return FallbackOrReject(memPlan.Code, memPlan.Reason);

        var totalLayers = memPlan.TotalLayers;
        var layers = memPlan.GpuLayers;
        if (string.Equals(requested, GpuModes.Gpu, StringComparison.OrdinalIgnoreCase) &&
            layersSetting == "AUTO" && totalLayers is int total && layers < total)
        {
            return FallbackOrReject(LlmGpuFallbackCodes.InsufficientGpuMemory,
                $"режим GPU потребує повного розміщення моделі на GPU, але в бюджет пам'яті вміщується лише " +
                $"{layers} із {total} шарів; для часткового offload оберіть режим CPU-GPU або ручне gpuEngine.gpuLayers.");
        }
        if (layers <= 0)
            return FallbackOrReject(LlmGpuFallbackCodes.InsufficientGpuMemory,
                "у бюджеті пам'яті GPU не виділено жодного шару; обрано CPU.");

        // Фактичний режим: CPU-GPU, якщо частина шарів на CPU або режим CPU-GPU; GPU — повний offload.
        string effectiveMode;
        if (string.Equals(requested, GpuModes.CpuGpu, StringComparison.OrdinalIgnoreCase)) effectiveMode = GpuModes.CpuGpu;
        else if (totalLayers is int tl && layers < tl) effectiveMode = GpuModes.CpuGpu;
        else effectiveMode = GpuModes.Gpu;
        if (effectiveMode != requested)
            diagnostics.Add($"режим {requested}: фактично {effectiveMode} ({layers} із {totalLayers?.ToString(CultureInfo.InvariantCulture) ?? "UNKNOWN"} шарів на GPU).");

        var parameters = new Dictionary<string, string>(Parameters(effectiveMode, chosen.Backend, device, layers.ToString(CultureInfo.InvariantCulture), memPlan.KvCacheType))
        {
            ["gpuLayersSetting"] = layersSetting,
            ["layersOnCpu"] = totalLayers is int t ? Math.Max(0, t - layers).ToString(CultureInfo.InvariantCulture) : "UNKNOWN"
        };
        if (memPlan.EstimatedBytes > 0) parameters["estimatedGpuMemoryBytes"] = memPlan.EstimatedBytes.ToString(CultureInfo.InvariantCulture);
        if (memPlan.BudgetBytes is ulong budget) parameters["gpuMemoryBudgetBytes"] = budget.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(deviceArgument)) parameters["deviceArgument"] = deviceArgument;

        return AttachScheduler(new LlmGpuLaunchPlan
        {
            Runnable = true, Mode = effectiveMode, RequestedMode = asked, Backend = chosen.Backend,
            Device = device, DeviceArgument = deviceArgument, GpuLayers = layers, GpuLayersSetting = layersSetting,
            TotalLayers = totalLayers, KvCacheType = memPlan.KvCacheType, RuntimePath = match.RuntimeExe,
            AccelerationStatus = GpuAccelerationStatuses.Implemented, FallbackUsed = false,
            FallbackReasonCode = LlmGpuFallbackCodes.None, FallbackReason = "",
            LaunchParameters = parameters, Diagnostics = diagnostics, CreatedAt = now
        });
    }

    private static bool IsLlamaDeviceToken(string value) =>
        value.Length is >= 4 and <= 32 && char.IsLetter(value[0]) &&
        value.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == ':') &&
        value.Any(char.IsDigit) &&
        new[] { "VULKAN", "CUDA", "SYCL", "OPENCL", "GPU", "CPU" }.Any(p =>
            value.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    private static bool SamePhysicalAdapter(GpuApiDevice left, GpuApiDevice right)
    {
        if (string.IsNullOrWhiteSpace(left.Name) ||
            string.Equals(left.Name, GpuDetectionStatuses.Unknown, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(left.Name.Trim(), right.Name?.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        var leftVendor = (left.Vendor ?? "").Trim();
        var rightVendor = (right.Vendor ?? "").Trim();
        var leftKnown = leftVendor.Length > 0 && !string.Equals(leftVendor, GpuDetectionStatuses.Unknown, StringComparison.OrdinalIgnoreCase);
        var rightKnown = rightVendor.Length > 0 && !string.Equals(rightVendor, GpuDetectionStatuses.Unknown, StringComparison.OrdinalIgnoreCase);
        return !leftKnown || !rightKnown || string.Equals(leftVendor, rightVendor, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeBackend(string? backend) =>
        string.IsNullOrWhiteSpace(backend) ? GpuBackends.Auto : backend.Trim().ToUpperInvariant();

    private static string Bool(bool value) => value ? "true" : "false";
}
