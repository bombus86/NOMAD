using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Nomad.Ai;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;
using Nomad.Core.Resources;

namespace Nomad.Chat.Gpu;

/// <summary>Статуси виконання benchmark (GPU-05).</summary>
public static class GpuBenchmarkStatuses
{
    public const string Pass = "PASS";
    /// <summary>CPU виміряно, але кандидат CPU-GPU завершився помилкою/тайм-аутом.</summary>
    public const string Partial = "PARTIAL";
    public const string Failed = "FAILED";
    public const string Timeout = "TIMEOUT";
    /// <summary>Кандидат не виконувався (GPU-шлях недоступний, benchmark вимкнено).</summary>
    public const string Skipped = "SKIPPED";
    public const string NotRun = "NOT_RUN";
}

/// <summary>Стійкість результатів вимірювання (GPU-05, ТЗ §9.2).</summary>
public static class GpuBenchmarkStabilities
{
    public const string Stable = "STABLE";
    public const string Unstable = "UNSTABLE";
    public const string Failed = "FAILED";
    public const string NotMeasured = "NOT_MEASURED";
}

/// <summary>Рекомендований режим benchmark (ТЗ §9.3); UNKNOWN — вимірювань немає.</summary>
public static class GpuBenchmarkRecommendations
{
    public const string Unknown = "UNKNOWN";
}

/// <summary>Запит на виконання benchmark (/gpu benchmark run [модель]).</summary>
public sealed record GpuBenchmarkRequest
{
    /// <summary>Назва/файл/фрагмент назви моделі; null — найменша сумісна чат-модель у каталогах моделей.</summary>
    public string? ModelQuery { get; init; }
    /// <summary>Розмір контексту; 0 — gpuEngine.benchmarkContextSize (типово 512, обмежений context_length моделі).</summary>
    public int ContextSize { get; init; }
    /// <summary>Кількість вимірюваних прогонів; 0 — gpuEngine.benchmarkRuns.</summary>
    public int Runs { get; init; }
    /// <summary>Максимум токенів генерації; 0 — gpuEngine.benchmarkMaxTokens.</summary>
    public int MaxTokens { get; init; }
}

/// <summary>Один виміряний прогін генерації (потік токенів від llama-server).</summary>
public sealed record GpuBenchmarkSample
{
    public int Run { get; init; }
    public bool Ok { get; init; }
    public double TimeToFirstTokenMs { get; init; }
    public int PromptTokens { get; init; }
    public double PromptTokensPerSecond { get; init; }
    public int GeneratedTokens { get; init; }
    public double GenerationTokensPerSecond { get; init; }
    public double TotalMs { get; init; }
    public string Error { get; init; } = "";
}

/// <summary>Параметри запуску одного кандидата benchmark (CPU або CPU-GPU) у probe.</summary>
public sealed record GpuBenchmarkProbeRequest
{
    public string Mode { get; init; } = GpuModes.Cpu;
    public string Backend { get; init; } = GpuBackends.Cpu;
    public string Device { get; init; } = "CPU";
    public int GpuLayers { get; init; }
    public string DeviceArgument { get; init; } = "";
    public string KvCacheType { get; init; } = "AUTO";
    public string RuntimeExe { get; init; } = "";
    public string ModelPath { get; init; } = "";
    public int ContextSize { get; init; } = 512;
    public int Threads { get; init; } = 1;
    public string Prompt { get; init; } = "";
    public int MaxTokens { get; init; } = 32;
    public int WarmupRuns { get; init; } = 1;
    public int MeasuredRuns { get; init; } = 2;
    public int LoadTimeoutSeconds { get; init; } = 60;
    public int RunTimeoutMs { get; init; } = 60000;
    public bool CaptureRuntimeLog { get; init; } = true;
}

/// <summary>Результат запуску кандидата benchmark у probe (реальний llama-server або підміна в тестах).</summary>
public sealed record GpuBenchmarkProbeResult
{
    public bool Ok { get; init; }
    public string Error { get; init; } = "";
    public double LoadTimeMs { get; init; }
    public long WorkingSetBytes { get; init; }
    public long PeakWorkingSetBytes { get; init; }
    public ulong? VramBytes { get; init; }
    public string VramStatus { get; init; } = "UNKNOWN";
    public IReadOnlyList<GpuBenchmarkSample> Samples { get; init; } = Array.Empty<GpuBenchmarkSample>();
}

/// <summary>Probe виконання benchmark: реальний llama-server (loopback) або підміна в тестах.</summary>
public interface IGpuBenchmarkProbe
{
    Task<GpuBenchmarkProbeResult> RunAsync(GpuBenchmarkProbeRequest request, CancellationToken cancellationToken);
}

/// <summary>Вимірювання одного кандидата режиму (CPU / CPU-GPU): метрики ТЗ §9.2 і причина пропуску/помилки.</summary>
public sealed record GpuBenchmarkMeasurement
{
    public string Mode { get; init; } = GpuModes.Cpu;
    public string RequestedMode { get; init; } = GpuModes.Cpu;
    public string Status { get; init; } = GpuBenchmarkStatuses.Skipped;
    public string ReasonCode { get; init; } = LlmGpuFallbackCodes.None;
    public string Reason { get; init; } = "";
    public string Backend { get; init; } = GpuBackends.Cpu;
    public string Device { get; init; } = "CPU";
    public int GpuLayers { get; init; }
    public int? TotalLayers { get; init; }
    public string KvCacheType { get; init; } = "AUTO";
    public double LoadTimeMs { get; init; }
    public double TimeToFirstTokenMs { get; init; }
    public int PromptTokens { get; init; }
    public double PromptTokensPerSecond { get; init; }
    public int GeneratedTokens { get; init; }
    public double GenerationTokensPerSecond { get; init; }
    public double TotalMs { get; init; }
    public long WorkingSetBytes { get; init; }
    public long PeakWorkingSetBytes { get; init; }
    public ulong? VramBytes { get; init; }
    public string VramStatus { get; init; } = "UNKNOWN";
    public string Stability { get; init; } = GpuBenchmarkStabilities.NotMeasured;
    public int RunsRequested { get; init; }
    public int RunsCompleted { get; init; }
    public IReadOnlyList<GpuBenchmarkSample> Samples { get; init; } = Array.Empty<GpuBenchmarkSample>();
    public bool FallbackUsed { get; init; }
    public string FallbackReasonCode { get; init; } = LlmGpuFallbackCodes.None;
    public string FallbackReason { get; init; } = "";
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>Звіт GPU-05 Hardware Benchmark (ТЗ §9): вимірювання, профіль, рекомендований режим.</summary>
public sealed record GpuBenchmarkReport
{
    public string GeneratedAt { get; init; } = "";
    public double DurationMs { get; init; }
    public string Status { get; init; } = GpuBenchmarkStatuses.Failed;
    public string Platform { get; init; } = "";
    public string CpuName { get; init; } = "UNKNOWN";
    public string GpuName { get; init; } = "UNKNOWN";
    public string GpuDriver { get; init; } = "UNKNOWN";
    public string ModelName { get; init; } = "";
    public string ModelFile { get; init; } = "";
    public string ModelId { get; init; } = "";
    public long ModelSizeBytes { get; init; }
    public string Quantization { get; init; } = "UNKNOWN";
    public string Architecture { get; init; } = "UNKNOWN";
    public int? LayerCount { get; init; }
    public int ContextSize { get; init; }
    public int Threads { get; init; }
    public string Backend { get; init; } = GpuBackends.Cpu;
    public string EngineVersion { get; init; } = "UNKNOWN";
    public string RuntimePath { get; init; } = "";
    public IReadOnlyList<GpuBenchmarkMeasurement> Measurements { get; init; } = Array.Empty<GpuBenchmarkMeasurement>();
    public string RecommendedMode { get; init; } = GpuBenchmarkRecommendations.Unknown;
    public string RecommendationReason { get; init; } = "";
    public string ProfileKey { get; init; } = "";
    public IReadOnlyDictionary<string, string> ProfileComponents { get; init; } = new Dictionary<string, string>();
    public string ReportFile { get; init; } = "";
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

    [JsonIgnore] public GpuBenchmarkMeasurement? Cpu => Measurements.FirstOrDefault(m => m.Mode == GpuModes.Cpu);
    [JsonIgnore] public GpuBenchmarkMeasurement? CpuGpu => Measurements.FirstOrDefault(m => m.Mode == GpuModes.CpuGpu);
}

/// <summary>Збережений профіль обладнання (ТЗ §9.4): ключ враховує CPU/GPU/драйвер/backend/рушій/модель/квантизацію/контекст.</summary>
public sealed record GpuBenchmarkProfile
{
    public string Key { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public IReadOnlyDictionary<string, string> Components { get; init; } = new Dictionary<string, string>();
    public string ModelName { get; init; } = "";
    public string ModelFile { get; init; } = "";
    public string Quantization { get; init; } = "";
    public int ContextSize { get; init; }
    public int Threads { get; init; }
    public string CpuName { get; init; } = "";
    public string GpuName { get; init; } = "";
    public string GpuDriver { get; init; } = "";
    public string Backend { get; init; } = "";
    public string EngineVersion { get; init; } = "";
    public string RecommendedMode { get; init; } = "";
    public string RecommendationReason { get; init; } = "";
    public double? CpuGenerationTokensPerSecond { get; init; }
    public double? CpuGpuGenerationTokensPerSecond { get; init; }
    public string CpuGpuStatus { get; init; } = "";
    public string ReportFile { get; init; } = "";
}

/// <summary>Стан профілю benchmark для /gpu benchmark і /gpu status (актуальність обчислюється за поточною конфігурацією).</summary>
public sealed record GpuBenchmarkView
{
    public bool HasProfile { get; init; }
    public GpuBenchmarkProfile? Profile { get; init; }
    public bool Stale { get; init; }
    public IReadOnlyList<string> ChangedComponents { get; init; } = Array.Empty<string>();
    public string Summary { get; init; } = "";
}

/// <summary>Результат перевірки актуальності збереженого профілю.</summary>
public sealed record GpuBenchmarkStaleness
{
    public bool Stale { get; init; }
    public IReadOnlyList<string> ChangedComponents { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Чисті функції GPU-05: ключ/актуальність профілю, оцінка стійкості, рекомендація режиму,
/// розбір фактичних буферів пристроїв із журналу runtime. Не запускають процесів і не змінюють конфігурацію.
/// </summary>
public static class GpuBenchmarkPlanner
{
    /// <summary>Фіксований промпт benchmark (однаковий для CPU та CPU-GPU).</summary>
    public const string DefaultPrompt = "Write a short paragraph about why the sky is blue.";

    /// <summary>Порог розкиду швидкості генерації між прогонами для оцінки STABLE (частка від середнього).</summary>
    public const double MaxStableSpread = 0.25;

    public static readonly string[] ComponentNames =
    {
        "cpu", "gpu", "gpuDriver", "backend", "engineVersion", "model", "quantization", "contextSize", "threads"
    };

    private static readonly Regex BufferSizeRegex = new(
        @"(?<dev>[A-Za-z0-9_]+)\s+(?:model|compute)\s+buffer size\s*=\s*(?<mb>[0-9]+(?:\.[0-9]+)?)\s*MiB",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>Компоненти ключа профілю (ТЗ §9.4) у стабільному порядку.</summary>
    public static IReadOnlyDictionary<string, string> Components(string cpu, string gpu, string gpuDriver, string backend,
        string engineVersion, string model, string quantization, int contextSize, int threads)
    {
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["cpu"] = Clean(cpu),
            ["gpu"] = Clean(gpu),
            ["gpuDriver"] = Clean(gpuDriver),
            ["backend"] = Clean(backend),
            ["engineVersion"] = Clean(engineVersion),
            ["model"] = Clean(model),
            ["quantization"] = Clean(quantization),
            ["contextSize"] = contextSize.ToString(CultureInfo.InvariantCulture),
            ["threads"] = threads.ToString(CultureInfo.InvariantCulture)
        };
        return values;
    }

    private static string Clean(string? value) => string.IsNullOrWhiteSpace(value) ? "UNKNOWN" : value.Trim();

    /// <summary>Ключ профілю — SHA-256 (hex) від канонічного переліку «компонент=значення».</summary>
    public static string Key(IReadOnlyDictionary<string, string> components)
    {
        var sb = new StringBuilder();
        foreach (var name in ComponentNames)
            sb.Append(name).Append('=').Append(components.TryGetValue(name, out var v) ? v : "").Append('\n');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Профіль застарілий, якщо будь-який компонент ключа відрізняється від поточного (ТЗ §9.4).</summary>
    public static GpuBenchmarkStaleness EvaluateStaleness(GpuBenchmarkProfile profile, IReadOnlyDictionary<string, string> current)
    {
        var changed = new List<string>();
        foreach (var name in ComponentNames)
        {
            var saved = profile.Components.TryGetValue(name, out var s) ? s : "";
            var now = current.TryGetValue(name, out var c) ? c : "";
            if (!string.Equals(saved, now, StringComparison.Ordinal)) changed.Add(name);
        }
        return new GpuBenchmarkStaleness { Stale = changed.Count > 0, ChangedComponents = changed };
    }

    /// <summary>Оцінка стійкості: FAILED — жодного успішного прогону; UNSTABLE — частина прогонів не вдалася або розкид > 25%; інакше STABLE.</summary>
    public static string EvaluateStability(IReadOnlyList<GpuBenchmarkSample>? samples, int requestedRuns)
    {
        if (samples is null || samples.Count == 0 || requestedRuns <= 0) return GpuBenchmarkStabilities.NotMeasured;
        var ok = samples.Where(s => s.Ok && s.GenerationTokensPerSecond > 0).ToList();
        if (ok.Count == 0) return GpuBenchmarkStabilities.Failed;
        if (ok.Count < requestedRuns) return GpuBenchmarkStabilities.Unstable;
        var mean = ok.Average(s => s.GenerationTokensPerSecond);
        if (mean <= 0) return GpuBenchmarkStabilities.Failed;
        var spread = (ok.Max(s => s.GenerationTokensPerSecond) - ok.Min(s => s.GenerationTokensPerSecond)) / mean;
        return spread <= MaxStableSpread ? GpuBenchmarkStabilities.Stable : GpuBenchmarkStabilities.Unstable;
    }

    /// <summary>
    /// Рекомендація режиму (ТЗ §9.3, §2.4): CPU-GPU лише якщо він реально виміряний, стабільний і швидший за CPU;
    /// інакше CPU. Без виміряного CPU — UNKNOWN (без вигаданих рекомендацій).
    /// </summary>
    public static (string Mode, string Reason) Recommend(GpuBenchmarkMeasurement? cpu, GpuBenchmarkMeasurement? cpuGpu)
    {
        if (cpu is null || cpu.Status != GpuBenchmarkStatuses.Pass || cpu.GenerationTokensPerSecond <= 0)
        {
            var detail = cpu is null ? "вимірювань немає" : $"{cpu.Status}: {cpu.Reason}";
            return (GpuBenchmarkRecommendations.Unknown, "CPU benchmark не виконано (" + detail + ").");
        }

        var cpuTps = cpu.GenerationTokensPerSecond;
        if (cpuGpu is null || cpuGpu.Status != GpuBenchmarkStatuses.Pass || cpuGpu.GenerationTokensPerSecond <= 0)
        {
            string detail;
            if (cpuGpu is null) detail = "кандидат не виконувався";
            else
            {
                detail = cpuGpu.Status;
                if (!string.IsNullOrEmpty(cpuGpu.ReasonCode) && cpuGpu.ReasonCode != LlmGpuFallbackCodes.None) detail += " " + cpuGpu.ReasonCode;
                if (!string.IsNullOrEmpty(cpuGpu.Reason)) detail += ": " + cpuGpu.Reason;
            }
            return (GpuModes.Cpu, Inv($"GPU-шлях CPU-GPU не дає виміряного результату ({detail}); рекомендовано CPU ({cpuTps:0.0} tok/s)."));
        }

        var gpuTps = cpuGpu.GenerationTokensPerSecond;
        if (cpuGpu.Stability == GpuBenchmarkStabilities.Unstable)
            return (GpuModes.Cpu, Inv($"CPU-GPU нестабільний ({cpuGpu.Stability}, {cpuGpu.RunsCompleted}/{cpuGpu.RunsRequested} прогонів); рекомендовано CPU ({cpuTps:0.0} tok/s)."));

        if (gpuTps > cpuTps)
        {
            var gain = (gpuTps - cpuTps) / cpuTps * 100d;
            return (GpuModes.CpuGpu, Inv($"CPU-GPU швидший за CPU: {gpuTps:0.0} проти {cpuTps:0.0} tok/s (+{gain:0.0}%)."));
        }

        var loss = (cpuTps - gpuTps) / cpuTps * 100d;
        return (GpuModes.Cpu, Inv($"CPU-GPU не швидший за CPU: {gpuTps:0.0} проти {cpuTps:0.0} tok/s (−{loss:0.0}%); рекомендовано CPU."));
    }

    /// <summary>
    /// Фактичний обсяг буферів GPU-пристроїв із докладного журналу llama.cpp (рядки «&lt;device&gt; model/compute buffer size = N MiB»).
    /// CPU-буфери (CPU, CPU_Mapped) не враховуються; якщо таких рядків немає — null (UNKNOWN, без вигадок).
    /// </summary>
    public static ulong? ParseVramBytes(IEnumerable<string>? lines)
    {
        if (lines is null) return null;
        double totalMb = 0;
        var found = false;
        foreach (var line in lines)
        {
            if (string.IsNullOrEmpty(line)) continue;
            foreach (Match m in BufferSizeRegex.Matches(line))
            {
                var dev = m.Groups["dev"].Value;
                if (dev.StartsWith("CPU", StringComparison.OrdinalIgnoreCase)) continue;
                if (!double.TryParse(m.Groups["mb"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var mb)) continue;
                totalMb += mb;
                found = true;
            }
        }
        return found ? (ulong)Math.Round(totalMb * 1048576d) : null;
    }

    /// <summary>Стислий підсумок для /gpu status і журналу.</summary>
    public static string Summary(GpuBenchmarkProfile? profile, bool stale, IReadOnlyList<string> changed)
    {
        if (profile is null) return "Benchmark: не виконувався (/gpu benchmark run).";
        var cpu = profile.CpuGenerationTokensPerSecond is double c ? Inv($"{c:0.0} tok/s") : "н/д";
        var gpu = profile.CpuGpuStatus == GpuBenchmarkStatuses.Pass && profile.CpuGpuGenerationTokensPerSecond is double g
            ? Inv($"{g:0.0} tok/s")
            : profile.CpuGpuStatus is { Length: > 0 } ? profile.CpuGpuStatus : "н/д";
        var state = stale
            ? "профіль застарілий (змінено: " + string.Join(", ", changed) + "); повторіть /gpu benchmark run"
            : "профіль актуальний";
        return $"Benchmark: {profile.CreatedAt}; рекомендовано {profile.RecommendedMode} (CPU {cpu}; CPU-GPU {gpu}); {state}.";
    }
}

/// <summary>
/// GPU-05: сервіс Hardware Benchmark. Вимірює CPU та (за наявності придатного плану) CPU-GPU через probe,
/// зберігає звіт у GPU/Benchmarks/ і профіль у GPU/Profiles/, формує рекомендацію режиму.
/// Не змінює конфігурацію/режим власника, не запускається при старті (ТЗ §9.5).
/// </summary>
public sealed class GpuBenchmarkService
{
    private const int MaxSavedReports = 20;

    private readonly NomadConfig _config;
    private readonly INomadLog _log;
    private readonly string? _root;
    private readonly Func<GpuHardwareReport> _hardware;
    private readonly Func<LlmGpuOffloadRequest, LlmGpuLaunchPlan> _planCandidate;
    private readonly IGpuBenchmarkProbe _probe;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string> _cpuName;
    private readonly Func<ResourceSnapshot?>? _resourcesOverride;
    private readonly Dictionary<string, string> _versionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _fileLock = new();
    private readonly SemaphoreSlim _runGate = new(1, 1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public GpuBenchmarkService(NomadConfig config, INomadLog log, string? root,
        Func<GpuHardwareReport> hardware, Func<LlmGpuOffloadRequest, LlmGpuLaunchPlan> planCandidate,
        IGpuBenchmarkProbe probe, Func<DateTimeOffset>? clock = null, Func<string>? cpuName = null,
        Func<ResourceSnapshot?>? resourcesOverride = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _root = string.IsNullOrWhiteSpace(root) ? null : root;
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _planCandidate = planCandidate ?? throw new ArgumentNullException(nameof(planCandidate));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _clock = clock ?? (() => DateTimeOffset.Now);
        _cpuName = cpuName ?? DefaultCpuName;
        _resourcesOverride = resourcesOverride;
    }

    private sealed record BenchmarkModel(string FullPath, string RelativePath, string Name, string Id, long SizeBytes,
        string Quantization, string Architecture, int? LayerCount, int? EmbeddingLength, int? ContextLength);

    private sealed record RunContext(BenchmarkModel Model, string RuntimeExe, string RuntimeVersion, int ContextSize,
        int Threads, ulong? AvailableRamBytes, int Runs, int MaxTokens, int LoadTimeoutSeconds, int RunTimeoutMs);

    // ==================== виконання benchmark ====================

    public async Task<GpuBenchmarkReport> RunAsync(GpuBenchmarkRequest? request = null, CancellationToken cancellationToken = default)
    {
        // Один активний benchmark (ТЗ §10.5: одна GPU-операція); паралельний виклик очікує завершення поточного.
        await _runGate.WaitAsync(cancellationToken);
        try
        {
            return await RunCoreAsync(request ?? new GpuBenchmarkRequest(), cancellationToken);
        }
        finally
        {
            _runGate.Release();
        }
    }

    private async Task<GpuBenchmarkReport> RunCoreAsync(GpuBenchmarkRequest request, CancellationToken cancellationToken)
    {
        var startedAt = _clock();
        var sw = Stopwatch.StartNew();
        var notes = new List<string>();
        var measurements = new List<GpuBenchmarkMeasurement>();
        var hardware = SafeHardware();
        var cpuName = SafeCpuName();
        var gpuName = hardware.Devices.Count == 0 ? "NONE" : string.Join("; ", hardware.Devices.Select(d => d.Name));
        var gpuDriver = hardware.Devices.Count == 0
            ? "UNKNOWN"
            : string.Join("; ", hardware.Devices.Select(d => d.DriverVersion));

        var model = default(BenchmarkModel);
        var runtimeExe = "";
        var engineVersion = "UNKNOWN";
        var backend = GpuBackends.Cpu;
        var components = (IReadOnlyDictionary<string, string>)new Dictionary<string, string>();
        var profileKey = "";
        var statusOverride = default(string);
        var persist = true;
        var appliedContext = 0;
        var appliedThreads = 0;

        GpuBenchmarkReport Complete()
        {
            sw.Stop();
            var cpu = measurements.FirstOrDefault(m => m.Mode == GpuModes.Cpu);
            var cpuGpu = measurements.FirstOrDefault(m => m.Mode == GpuModes.CpuGpu);
            var (recommended, reason) = GpuBenchmarkPlanner.Recommend(cpu, cpuGpu);

            string status;
            if (statusOverride is not null) status = statusOverride;
            else if (cpu is null) status = GpuBenchmarkStatuses.Failed;
            else if (cpu.Status == GpuBenchmarkStatuses.Timeout) status = GpuBenchmarkStatuses.Timeout;
            else if (cpu.Status != GpuBenchmarkStatuses.Pass) status = GpuBenchmarkStatuses.Failed;
            else if (cpuGpu is not null && cpuGpu.Status is GpuBenchmarkStatuses.Failed or GpuBenchmarkStatuses.Timeout) status = GpuBenchmarkStatuses.Partial;
            else status = GpuBenchmarkStatuses.Pass;

            var report = new GpuBenchmarkReport
            {
                GeneratedAt = startedAt.ToString("O", CultureInfo.InvariantCulture),
                DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                Status = status,
                Platform = hardware.Platform,
                CpuName = cpuName,
                GpuName = gpuName,
                GpuDriver = gpuDriver,
                ModelName = model?.Name ?? "",
                ModelFile = model?.RelativePath ?? "",
                ModelId = model?.Id ?? "",
                ModelSizeBytes = model?.SizeBytes ?? 0,
                Quantization = model?.Quantization ?? "UNKNOWN",
                Architecture = model?.Architecture ?? "UNKNOWN",
                LayerCount = model?.LayerCount,
                ContextSize = appliedContext,
                Threads = appliedThreads,
                Backend = backend,
                EngineVersion = engineVersion,
                RuntimePath = runtimeExe,
                Measurements = measurements,
                RecommendedMode = recommended,
                RecommendationReason = reason,
                ProfileKey = profileKey,
                ProfileComponents = components,
                Notes = notes
            };

            if (persist && _root is not null)
                report = Persist(report, notes);
            return report;
        }

        if (!_config.GpuEngine.BenchmarkEnabled)
        {
            notes.Add("benchmarkEnabled=false — benchmark вимкнено конфігурацією (gpuEngine.benchmarkEnabled); запуск не виконувався.");
            statusOverride = GpuBenchmarkStatuses.Skipped;
            persist = false;
            return Complete();
        }

        if (_root is null)
        {
            notes.Add("корінь NOMAD невідомий — неможливо знайти runtime/моделі та зберегти результати.");
            statusOverride = GpuBenchmarkStatuses.Failed;
            persist = false;
            return Complete();
        }

        NomadPaths paths;
        try { paths = NomadPaths.Discover(_root); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            notes.Add("не вдалося визначити шляхи NOMAD: " + ex.Message);
            statusOverride = GpuBenchmarkStatuses.Failed;
            persist = false;
            return Complete();
        }

        var runtime = LlamaRuntimeLocator.Locate(paths, _config.Ai, _versionCache);
        if (!runtime.Found)
        {
            notes.Add("runtime llama.cpp не знайдено: " + runtime.Detail);
            statusOverride = GpuBenchmarkStatuses.Failed;
            return Complete();
        }
        runtimeExe = paths.Resolve(runtime.Path);
        engineVersion = runtime.Version;

        var discovered = DiscoverModels(paths, notes);
        model = ResolveModel(discovered, request.ModelQuery);
        if (model is null)
        {
            notes.Add(request.ModelQuery is null
                ? "сумісних чат-моделей GGUF не знайдено в каталогах моделей (models/, ai.modelsDirectories)."
                : $"модель '{request.ModelQuery}' не знайдено серед сумісних GGUF: " +
                  (discovered.Count == 0 ? "каталог порожній" : string.Join(", ", discovered.Select(m => m.Name))));
            statusOverride = GpuBenchmarkStatuses.Failed;
            return Complete();
        }

        var snapshot = SafeSnapshot(paths);
        var threads = ComputeThreads(snapshot);
        ulong? availRamBytes = snapshot is { AvailableRamGb: > 0 }
            ? (ulong)Math.Min(ulong.MaxValue, snapshot.AvailableRamGb * 1073741824d)
            : null;
        var contextSize = ComputeContextSize(model, request.ContextSize, notes);
        var runs = request.Runs > 0 ? Math.Clamp(request.Runs, 1, 5) : Math.Clamp(_config.GpuEngine.BenchmarkRuns, 1, 5);
        var maxTokens = request.MaxTokens > 0 ? Math.Clamp(request.MaxTokens, 4, 512) : Math.Clamp(_config.GpuEngine.BenchmarkMaxTokens, 4, 512);
        var loadTimeout = Math.Clamp(Math.Max(60, _config.GpuEngine.InitTimeoutMs / 1000), 30, 300);
        var runTimeout = Math.Clamp(_config.GpuEngine.BenchmarkTimeoutMs / 4, 10000, 120000);
        appliedContext = contextSize;
        appliedThreads = threads;

        notes.Add($"застосовані параметри: контекст {contextSize}, потоки {threads}, прогонів {runs} (прогрів 1), max_tokens {maxTokens}, " +
                  $"тайм-аут benchmark {_config.GpuEngine.BenchmarkTimeoutMs} мс; оцінка кандидата CPU-GPU виконується з gpuEngine.enabled=true без зміни конфігурації.");

        var ctx = new RunContext(model, runtimeExe, runtime.Version, contextSize, threads, availRamBytes, runs, maxTokens,
            loadTimeout, runTimeout);

        // ---------- кандидат CPU ----------
        _log.Info(GpuModule.LogSource, $"GPU-05: початок benchmark: модель «{model.Name}» ({model.Quantization}), контекст {contextSize}, потоки {threads}, прогонів {runs}.");
        var cpuPlan = SafePlan(CpuRequest(ctx, GpuModes.Cpu));
        if (!cpuPlan.Runnable)
        {
            measurements.Add(new GpuBenchmarkMeasurement
            {
                Mode = GpuModes.Cpu, RequestedMode = GpuModes.Cpu, Status = GpuBenchmarkStatuses.Failed,
                ReasonCode = cpuPlan.FallbackReasonCode, Reason = cpuPlan.FallbackReason,
                Backend = GpuBackends.Cpu, Device = "CPU", TotalLayers = model.LayerCount, RunsRequested = runs
            });
        }
        else
        {
            var cpuResult = await RunProbeAsync(ctx, GpuModes.Cpu, cpuPlan, runtimeExe, cancellationToken);
            measurements.Add(BuildMeasurement(GpuModes.Cpu, cpuPlan, cpuResult, runs));
        }

        // ---------- кандидат CPU-GPU ----------
        var cpuMeasurement = measurements[0];
        if (cpuMeasurement.Status != GpuBenchmarkStatuses.Timeout)
        {
            var gpuPlan = SafePlan(CpuRequest(ctx, GpuModes.CpuGpu));
            if (gpuPlan.GpuLayers > 0 && gpuPlan.Backend != GpuBackends.Cpu) backend = gpuPlan.Backend;
            if (!gpuPlan.Runnable || gpuPlan.GpuLayers <= 0 || string.Equals(gpuPlan.Mode, GpuModes.Cpu, StringComparison.OrdinalIgnoreCase))
            {
                var code = !gpuPlan.Runnable
                    ? gpuPlan.FallbackReasonCode
                    : gpuPlan.FallbackReasonCode != LlmGpuFallbackCodes.None ? gpuPlan.FallbackReasonCode : "NO_GPU_LAYERS";
                var reason = !gpuPlan.Runnable
                    ? gpuPlan.FallbackReason
                    : !string.IsNullOrWhiteSpace(gpuPlan.FallbackReason)
                        ? gpuPlan.FallbackReason
                        : "план не передбачає GPU-шарів (gpuLayers=0) — GPU-шлях недоступний.";
                measurements.Add(new GpuBenchmarkMeasurement
                {
                    Mode = GpuModes.CpuGpu, RequestedMode = GpuModes.CpuGpu, Status = GpuBenchmarkStatuses.Skipped,
                    ReasonCode = code, Reason = reason, Backend = gpuPlan.Backend, Device = gpuPlan.Device,
                    GpuLayers = 0, TotalLayers = gpuPlan.TotalLayers ?? model.LayerCount, KvCacheType = gpuPlan.KvCacheType,
                    RunsRequested = runs, FallbackUsed = gpuPlan.FallbackUsed, FallbackReasonCode = gpuPlan.FallbackReasonCode,
                    FallbackReason = gpuPlan.FallbackReason,
                    Notes = gpuPlan.Diagnostics.Take(8).ToArray()
                });
                _log.Info(GpuModule.LogSource, $"GPU-05: кандидат CPU-GPU пропущено ({code}): {reason}");
            }
            else
            {
                var gpuExe = runtimeExe;
                if (!string.IsNullOrWhiteSpace(gpuPlan.RuntimePath))
                {
                    try { gpuExe = paths.Resolve(gpuPlan.RuntimePath!); }
                    catch { gpuExe = gpuPlan.RuntimePath!; }
                }
                var gpuResult = await RunProbeAsync(ctx, GpuModes.CpuGpu, gpuPlan, gpuExe, cancellationToken);
                measurements.Add(BuildMeasurement(GpuModes.CpuGpu, gpuPlan, gpuResult, runs));
            }
        }

        // ---------- ключ профілю (ТЗ §9.4) ----------
        components = GpuBenchmarkPlanner.Components(cpuName, gpuName, gpuDriver, backend, engineVersion,
            model.RelativePath, model.Quantization, contextSize, threads);
        profileKey = GpuBenchmarkPlanner.Key(components);

        var report = Complete();
        _log.Info(GpuModule.LogSource, $"GPU-05: benchmark завершено: статус {report.Status}; рекомендовано {report.RecommendedMode}; " +
                                       $"тривалість {report.DurationMs.ToString("0", CultureInfo.InvariantCulture)} мс; профіль {profileKey[..Math.Min(16, profileKey.Length)]}.");
        return report;
    }

    // ==================== перегляд збереженого профілю ====================

    public GpuBenchmarkView GetView()
    {
        var profile = LoadLatestProfile();
        if (profile is null)
            return new GpuBenchmarkView { HasProfile = false, Summary = GpuBenchmarkPlanner.Summary(null, false, Array.Empty<string>()) };

        IReadOnlyDictionary<string, string> current;
        try { current = CurrentComponents(profile); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn(GpuModule.LogSource, $"GPU-05: не вдалося перевірити актуальність профілю benchmark: {ex.GetType().Name}.");
            return new GpuBenchmarkView { HasProfile = true, Profile = profile, Stale = false, Summary = GpuBenchmarkPlanner.Summary(profile, false, Array.Empty<string>()) };
        }

        var stale = GpuBenchmarkPlanner.EvaluateStaleness(profile, current);
        return new GpuBenchmarkView
        {
            HasProfile = true,
            Profile = profile,
            Stale = stale.Stale,
            ChangedComponents = stale.ChangedComponents,
            Summary = GpuBenchmarkPlanner.Summary(profile, stale.Stale, stale.ChangedComponents)
        };
    }

    private IReadOnlyDictionary<string, string> CurrentComponents(GpuBenchmarkProfile profile)
    {
        var hardware = SafeHardware();
        var gpuName = hardware.Devices.Count == 0 ? "NONE" : string.Join("; ", hardware.Devices.Select(d => d.Name));
        var gpuDriver = hardware.Devices.Count == 0 ? "UNKNOWN" : string.Join("; ", hardware.Devices.Select(d => d.DriverVersion));
        var engineVersion = "MISSING";
        int contextSize = profile.ContextSize;
        var quantization = "MISSING";
        var threads = profile.Threads;
        NomadPaths? paths = null;
        if (_root is not null)
        {
            try { paths = NomadPaths.Discover(_root); }
            catch { paths = null; }
        }
        if (paths is not null)
        {
            var runtime = LlamaRuntimeLocator.Locate(paths, _config.Ai, _versionCache);
            if (runtime.Found) engineVersion = runtime.Version;
            var full = "";
            try { full = Path.GetFullPath(Path.Combine(_root!, profile.ModelFile.Replace('/', Path.DirectorySeparatorChar))); }
            catch { full = ""; }
            if (full.Length > 0 && File.Exists(full))
            {
                var info = GgufInspector.Inspect(full);
                quantization = ModelQuantization(info, full);
                var model = new BenchmarkModel(full, profile.ModelFile, profile.ModelName, "", new FileInfo(full).Length,
                    quantization, info.Architecture ?? "UNKNOWN", info.LayerCount, info.EmbeddingLength, info.ContextLength);
                contextSize = ComputeContextSize(model, 0, new List<string>());
            }
            threads = ComputeThreads(SafeSnapshot(paths));
        }
        return GpuBenchmarkPlanner.Components(SafeCpuName(), gpuName, gpuDriver, profile.Backend, engineVersion,
            profile.ModelFile, quantization, contextSize, threads);
    }

    /// <summary>GPU-06: усі збережені профілі benchmark (найновіші першими); пошкоджені файли пропускаються.</summary>
    public IReadOnlyList<GpuBenchmarkProfile> GetProfiles()
    {
        if (_root is null) return Array.Empty<GpuBenchmarkProfile>();
        var dir = Path.Combine(_root, "GPU", "Profiles");
        if (!Directory.Exists(dir)) return Array.Empty<GpuBenchmarkProfile>();
        var result = new List<GpuBenchmarkProfile>();
        lock (_fileLock)
        {
            FileInfo[] files;
            try { files = new DirectoryInfo(dir).GetFiles("benchmark-*.json"); }
            catch { return Array.Empty<GpuBenchmarkProfile>(); }
            foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc))
            {
                try
                {
                    var profile = JsonSerializer.Deserialize<GpuBenchmarkProfile>(File.ReadAllText(file.FullName), JsonOptions);
                    if (profile is not null && !string.IsNullOrWhiteSpace(profile.Key) && !string.IsNullOrWhiteSpace(profile.RecommendedMode))
                        result.Add(profile);
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    // пошкоджений файл профілю — пропускаємо
                }
            }
        }
        return result;
    }

    /// <summary>GPU-06: актуальність збереженого профілю за поточними компонентами (без запуску вимірювань).</summary>
    public GpuBenchmarkStaleness EvaluateStaleness(GpuBenchmarkProfile profile)
    {
        try
        {
            return GpuBenchmarkPlanner.EvaluateStaleness(profile, CurrentComponents(profile));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn(GpuModule.LogSource, $"GPU-05: не вдалося перевірити актуальність профілю benchmark: {ex.GetType().Name}.");
            // Fail closed: AUTO must not trust a profile when freshness could not be verified.
            return new GpuBenchmarkStaleness { Stale = true, ChangedComponents = new[] { "freshness-check-unavailable" } };
        }
    }

    /// <summary>
    /// GPU-06: формує запит планування для конкретної моделі (/gpu scheduler [модель]): метадані GGUF, контекст
    /// запуску (ai.contextSize, обмежений context_length моделі — як у LocalAiService), потоки, вільна RAM, runtime.
    /// Повертає null, якщо корінь/рушій/модель не знайдено; причини — у notes.
    /// </summary>
    public GpuSchedulerRequestInfo? BuildSchedulerRequest(string? modelQuery, out IReadOnlyList<string> notes)
    {
        var list = new List<string>();
        notes = list;
        if (_root is null)
        {
            list.Add("корінь NOMAD невідомий — модель і runtime не визначено.");
            return null;
        }
        NomadPaths paths;
        try { paths = NomadPaths.Discover(_root); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            list.Add("не вдалося визначити шляхи NOMAD: " + ex.Message);
            return null;
        }
        var runtime = LlamaRuntimeLocator.Locate(paths, _config.Ai, _versionCache);
        if (!runtime.Found)
        {
            list.Add("runtime llama.cpp не знайдено: " + runtime.Detail);
            return null;
        }
        var discovered = DiscoverModels(paths, list);
        var model = ResolveModel(discovered, modelQuery);
        if (model is null)
        {
            list.Add(modelQuery is null
                ? "сумісних чат-моделей GGUF не знайдено в каталогах моделей (models/, ai.modelsDirectories)."
                : $"модель '{modelQuery}' не знайдено серед сумісних GGUF: " +
                  (discovered.Count == 0 ? "каталог порожній" : string.Join(", ", discovered.Select(m => m.Name))));
            return null;
        }
        var snapshot = SafeSnapshot(paths);
        var threads = ComputeThreads(snapshot);
        ulong? availRamBytes = snapshot is { AvailableRamGb: > 0 }
            ? (ulong)Math.Min(ulong.MaxValue, snapshot.AvailableRamGb * 1073741824d)
            : null;
        var configuredContext = Math.Clamp(_config.Ai.ContextSize, 512, 32768);
        var contextSize = model.ContextLength is int trained && trained > 0 ? Math.Min(trained, configuredContext) : configuredContext;
        contextSize = Math.Max(512, contextSize);
        string runtimeExe;
        try { runtimeExe = paths.Resolve(runtime.Path); }
        catch { runtimeExe = runtime.Path; }

        var request = new LlmGpuOffloadRequest
        {
            Operation = GpuOperations.LlmInference,
            ModelId = model.Id,
            ModelName = model.Name,
            ModelPath = model.FullPath,
            ModelFormat = "GGUF",
            Quantization = model.Quantization,
            Architecture = model.Architecture,
            LayerCount = model.LayerCount,
            EmbeddingLength = model.EmbeddingLength,
            ContextSize = contextSize,
            ModelSizeBytes = model.SizeBytes,
            AvailableRamBytes = availRamBytes,
            RuntimePath = runtimeExe
        };
        return new GpuSchedulerRequestInfo
        {
            Request = request, ModelName = model.Name, ModelFile = model.RelativePath, Quantization = model.Quantization,
            ContextSize = contextSize, Threads = threads, RuntimeVersion = runtime.Version
        };
    }

    // ==================== probe ====================

    private async Task<GpuBenchmarkProbeResult> RunProbeAsync(RunContext ctx, string mode, LlmGpuLaunchPlan plan,
        string runtimeExe, CancellationToken cancellationToken)
    {
        var request = new GpuBenchmarkProbeRequest
        {
            Mode = mode,
            Backend = plan.Backend,
            Device = plan.Device,
            GpuLayers = Math.Max(0, plan.GpuLayers),
            DeviceArgument = plan.DeviceArgument ?? "",
            KvCacheType = string.IsNullOrWhiteSpace(plan.KvCacheType) ? "AUTO" : plan.KvCacheType,
            RuntimeExe = runtimeExe,
            ModelPath = ctx.Model.FullPath,
            ContextSize = ctx.ContextSize,
            Threads = ctx.Threads,
            Prompt = GpuBenchmarkPlanner.DefaultPrompt,
            MaxTokens = ctx.MaxTokens,
            WarmupRuns = 1,
            MeasuredRuns = ctx.Runs,
            LoadTimeoutSeconds = ctx.LoadTimeoutSeconds,
            RunTimeoutMs = ctx.RunTimeoutMs,
            CaptureRuntimeLog = true
        };
        try
        {
            return await _probe.RunAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new GpuBenchmarkProbeResult { Ok = false, Error = "тайм-аут виконання benchmark." };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new GpuBenchmarkProbeResult { Ok = false, Error = ex.GetType().Name + ": " + ex.Message };
        }
    }

    private static GpuBenchmarkMeasurement BuildMeasurement(string mode, LlmGpuLaunchPlan plan, GpuBenchmarkProbeResult result, int runsRequested)
    {
        var baseFields = new
        {
            Mode = mode,
            RequestedMode = plan.RequestedMode,
            Backend = plan.Backend,
            Device = plan.Device,
            GpuLayers = Math.Max(0, plan.GpuLayers),
            TotalLayers = plan.TotalLayers,
            KvCacheType = string.IsNullOrWhiteSpace(plan.KvCacheType) ? "AUTO" : plan.KvCacheType,
            RunsRequested = runsRequested,
            FallbackUsed = plan.FallbackUsed,
            FallbackReasonCode = plan.FallbackReasonCode,
            FallbackReason = plan.FallbackReason
        };
        if (!result.Ok)
        {
            return new GpuBenchmarkMeasurement
            {
                Mode = baseFields.Mode, RequestedMode = baseFields.RequestedMode, Status = GpuBenchmarkStatuses.Failed,
                ReasonCode = LlmGpuFallbackCodes.GpuExecutionFailed, Reason = result.Error,
                Backend = baseFields.Backend, Device = baseFields.Device, GpuLayers = baseFields.GpuLayers,
                TotalLayers = baseFields.TotalLayers, KvCacheType = baseFields.KvCacheType,
                LoadTimeMs = Math.Round(result.LoadTimeMs, 1), RunsRequested = runsRequested,
                Samples = result.Samples, Stability = GpuBenchmarkPlanner.EvaluateStability(result.Samples, runsRequested),
                FallbackUsed = baseFields.FallbackUsed, FallbackReasonCode = baseFields.FallbackReasonCode,
                FallbackReason = baseFields.FallbackReason
            };
        }

        var okSamples = result.Samples.Where(s => s.Ok && s.GenerationTokensPerSecond > 0).ToList();
        double Median(Func<GpuBenchmarkSample, double> selector)
        {
            var values = okSamples.Select(selector).OrderBy(v => v).ToList();
            if (values.Count == 0) return 0;
            var mid = values.Count / 2;
            return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2d;
        }

        var vramStatus = result.VramStatus;
        ulong? vramBytes = result.VramBytes;
        if (baseFields.GpuLayers == 0)
        {
            vramStatus = "NOT_APPLICABLE";
            vramBytes = 0;
        }
        else if (vramBytes is null)
        {
            vramStatus = "UNKNOWN";
        }
        else if (vramStatus is "UNKNOWN" or "")
        {
            vramStatus = "MEASURED";
        }

        return new GpuBenchmarkMeasurement
        {
            Mode = baseFields.Mode,
            RequestedMode = baseFields.RequestedMode,
            Status = okSamples.Count == 0 ? GpuBenchmarkStatuses.Failed : GpuBenchmarkStatuses.Pass,
            Reason = okSamples.Count == 0 ? "жодного успішного прогону: " + string.Join("; ", result.Samples.Where(s => !s.Ok).Select(s => s.Error).Take(3)) : "",
            Backend = baseFields.Backend,
            Device = baseFields.Device,
            GpuLayers = baseFields.GpuLayers,
            TotalLayers = baseFields.TotalLayers,
            KvCacheType = baseFields.KvCacheType,
            LoadTimeMs = Math.Round(result.LoadTimeMs, 1),
            TimeToFirstTokenMs = Math.Round(Median(s => s.TimeToFirstTokenMs), 1),
            PromptTokens = okSamples.Count > 0 ? (int)Math.Round(Median(s => s.PromptTokens)) : 0,
            PromptTokensPerSecond = Math.Round(Median(s => s.PromptTokensPerSecond), 2),
            GeneratedTokens = okSamples.Count > 0 ? (int)Math.Round(Median(s => s.GeneratedTokens)) : 0,
            GenerationTokensPerSecond = Math.Round(Median(s => s.GenerationTokensPerSecond), 2),
            TotalMs = Math.Round(Median(s => s.TotalMs), 1),
            WorkingSetBytes = result.WorkingSetBytes,
            PeakWorkingSetBytes = result.PeakWorkingSetBytes,
            VramBytes = vramBytes,
            VramStatus = vramStatus,
            Stability = GpuBenchmarkPlanner.EvaluateStability(result.Samples, runsRequested),
            RunsRequested = runsRequested,
            RunsCompleted = okSamples.Count,
            Samples = result.Samples,
            FallbackUsed = baseFields.FallbackUsed,
            FallbackReasonCode = baseFields.FallbackReasonCode,
            FallbackReason = baseFields.FallbackReason,
            Notes = plan.Diagnostics.Take(8).ToArray()
        };
    }

    // ==================== запити/контекст ====================

    private LlmGpuOffloadRequest CpuRequest(RunContext ctx, string mode) => new()
    {
        Operation = GpuOperations.LlmInference,
        ModelId = ctx.Model.Id,
        ModelName = ctx.Model.Name,
        ModelPath = ctx.Model.FullPath,
        ModelFormat = "GGUF",
        Quantization = ctx.Model.Quantization,
        Architecture = ctx.Model.Architecture,
        LayerCount = ctx.Model.LayerCount,
        EmbeddingLength = ctx.Model.EmbeddingLength,
        ContextSize = ctx.ContextSize,
        ModelSizeBytes = ctx.Model.SizeBytes,
        AvailableRamBytes = ctx.AvailableRamBytes,
        RuntimePath = ctx.RuntimeExe,
        RequestedMode = mode
    };

    private LlmGpuLaunchPlan SafePlan(LlmGpuOffloadRequest request)
    {
        try
        {
            return _planCandidate(request) ?? new LlmGpuLaunchPlan
            {
                Runnable = true, Mode = GpuModes.Cpu, RequestedMode = request.RequestedMode ?? GpuModes.Cpu, Backend = GpuBackends.Cpu,
                Device = "CPU", GpuLayers = 0, GpuLayersSetting = "0",
                FallbackUsed = true, FallbackReasonCode = LlmGpuFallbackCodes.GpuExecutionFailed,
                FallbackReason = "планувальник GPU ENGINE не повернув план; обрано CPU."
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn(GpuModule.LogSource, $"GPU-05: помилка планувальника GPU ENGINE: {ex.GetType().Name}: {ex.Message}; кандидат виконується як CPU (fallback).");
            return new LlmGpuLaunchPlan
            {
                Runnable = true, Mode = GpuModes.Cpu, RequestedMode = request.RequestedMode ?? GpuModes.Cpu, Backend = GpuBackends.Cpu,
                Device = "CPU", GpuLayers = 0, GpuLayersSetting = "0",
                FallbackUsed = true, FallbackReasonCode = LlmGpuFallbackCodes.GpuExecutionFailed,
                FallbackReason = "помилка планувальника GPU ENGINE: " + ex.Message
            };
        }
    }

    private List<BenchmarkModel> DiscoverModels(NomadPaths paths, List<string> notes)
    {
        var dirs = new List<string> { paths.ModelsDir };
        foreach (var d in _config.Ai.ModelsDirectories ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            try { dirs.Add(paths.Resolve(d)); } catch { /* некоректний шлях каталогу — пропускаємо */ }
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<BenchmarkModel>();
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.gguf", SearchOption.AllDirectories); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files)
            {
                string full;
                try { full = Path.GetFullPath(file); } catch { continue; }
                if (!seen.Add(full)) continue;
                GgufHeaderInfo info;
                try { info = GgufInspector.Inspect(full); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { continue; }
                if (!info.IsGguf || !info.Readable) continue;
                var arch = info.Architecture ?? "UNKNOWN";
                if (IsNonChatArchitecture(arch)) continue;
                long size;
                try { size = new FileInfo(full).Length; } catch { continue; }
                if (size <= 0) continue;
                var relative = Path.GetRelativePath(paths.Root, full).Replace('\\', '/');
                var name = string.IsNullOrWhiteSpace(info.GeneralName) ? Path.GetFileNameWithoutExtension(full) : info.GeneralName!;
                result.Add(new BenchmarkModel(full, relative, name, relative, size, ModelQuantization(info, full), arch,
                    info.LayerCount, info.EmbeddingLength, info.ContextLength));
            }
        }
        return result.OrderBy(m => m.SizeBytes).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static BenchmarkModel? ResolveModel(List<BenchmarkModel> models, string? query)
    {
        if (models.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(query)) return models[0];
        var q = query.Trim();
        return models.FirstOrDefault(m => string.Equals(m.Id, q, StringComparison.OrdinalIgnoreCase))
               ?? models.FirstOrDefault(m => string.Equals(m.RelativePath, q.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
               ?? models.FirstOrDefault(m => string.Equals(Path.GetFileName(m.FullPath), q, StringComparison.OrdinalIgnoreCase))
               ?? models.FirstOrDefault(m => m.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
               ?? models.FirstOrDefault(m => m.RelativePath.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsNonChatArchitecture(string architecture)
    {
        var a = architecture.ToLowerInvariant();
        if (a is "clip" or "whisper" or "t5encoder" or "mmproj") return true;
        if (LocalEmbeddingProvider.IsEmbeddingArchitecture(a)) return true;
        return a.EndsWith("-assistant", StringComparison.Ordinal) || a.Contains("mtp", StringComparison.Ordinal);
    }

    private static string ModelQuantization(GgufHeaderInfo info, string fullPath)
    {
        if (info.FileType is uint ft)
        {
            var fromType = GgufInspector.QuantizationFromFileType(ft);
            if (!string.IsNullOrWhiteSpace(fromType)) return fromType!;
        }
        return GgufInspector.QuantizationFromName(Path.GetFileName(fullPath)) ?? "UNKNOWN";
    }

    private int ComputeContextSize(BenchmarkModel model, int requested, List<string> notes)
    {
        var configured = requested > 0 ? requested : _config.GpuEngine.BenchmarkContextSize > 0 ? _config.GpuEngine.BenchmarkContextSize : 512;
        var ctx = Math.Clamp(configured, 64, 32768);
        if (model.ContextLength is int max && max > 0 && ctx > max)
        {
            ctx = Math.Max(64, max);
            notes.Add($"контекст benchmark обмежено до context_length моделі ({max}).");
        }
        return ctx;
    }

    private int ComputeThreads(ResourceSnapshot? snapshot)
    {
        if (snapshot is not null && snapshot.LogicalCores > 0)
            return Math.Max(1, Math.Min(snapshot.LogicalCores,
                (int)Math.Floor(snapshot.LogicalCores * Math.Clamp(snapshot.CpuLimitPercent, 1, 100) / 100d)));
        return Math.Max(1, Environment.ProcessorCount);
    }

    private ResourceSnapshot? SafeSnapshot(NomadPaths paths)
    {
        if (_resourcesOverride is not null)
        {
            try { return _resourcesOverride(); }
            catch { return null; }
        }
        try
        {
            using var policy = new ResourcePolicy(paths, _config.Resources, _log, applyCpuLimit: false);
            return policy.Snapshot();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn(GpuModule.LogSource, $"GPU-05: не вдалося отримати знімок ресурсів: {ex.GetType().Name}; використано Environment.ProcessorCount.");
            return null;
        }
    }

    private GpuHardwareReport SafeHardware()
    {
        try { return _hardware(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new GpuHardwareReport { DetectionStatus = GpuDetectionStatuses.Failed, DetectionDetail = ex.GetType().Name };
        }
    }

    private string SafeCpuName()
    {
        try { return _cpuName(); }
        catch { return "UNKNOWN"; }
    }

    private static string DefaultCpuName()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                var name = key?.GetValue("ProcessorNameString") as string;
                if (!string.IsNullOrWhiteSpace(name)) return name!.Trim();
            }
            catch
            {
                // Реєстр недоступний — нижче запасний варіант.
            }
        }
        var identifier = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER");
        return string.IsNullOrWhiteSpace(identifier) ? "UNKNOWN" : identifier.Trim();
    }

    // ==================== збереження/завантаження ====================

    private GpuBenchmarkReport Persist(GpuBenchmarkReport report, List<string> notes)
    {
        var root = _root!;
        try
        {
            var dir = Path.Combine(root, "GPU", "Benchmarks");
            Directory.CreateDirectory(dir);
            var stamp = _clock().ToUniversalTime().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var rel = "GPU/Benchmarks/benchmark-" + stamp + ".json";
            var reportWithFile = report with { ReportFile = rel };
            File.WriteAllText(Path.Combine(dir, "benchmark-" + stamp + ".json"),
                JsonSerializer.Serialize(reportWithFile, JsonOptions) + Environment.NewLine, new UTF8Encoding(false));
            PruneReports(dir);
            _log.Info(GpuModule.LogSource, $"GPU-05: звіт benchmark збережено: {rel}.");

            if (report.Status is GpuBenchmarkStatuses.Pass or GpuBenchmarkStatuses.Partial &&
                !string.IsNullOrEmpty(report.ProfileKey) &&
                report.RecommendedMode != GpuBenchmarkRecommendations.Unknown)
            {
                var profile = new GpuBenchmarkProfile
                {
                    Key = report.ProfileKey,
                    CreatedAt = report.GeneratedAt,
                    Components = report.ProfileComponents,
                    ModelName = report.ModelName,
                    ModelFile = report.ModelFile,
                    Quantization = report.Quantization,
                    ContextSize = report.ContextSize,
                    Threads = report.Threads,
                    CpuName = report.CpuName,
                    GpuName = report.GpuName,
                    GpuDriver = report.GpuDriver,
                    Backend = report.Backend,
                    EngineVersion = report.EngineVersion,
                    RecommendedMode = report.RecommendedMode,
                    RecommendationReason = report.RecommendationReason,
                    CpuGenerationTokensPerSecond = report.Cpu?.GenerationTokensPerSecond,
                    CpuGpuGenerationTokensPerSecond = report.CpuGpu?.GenerationTokensPerSecond,
                    CpuGpuStatus = report.CpuGpu?.Status ?? "",
                    ReportFile = rel
                };
                var profilesDir = Path.Combine(root, "GPU", "Profiles");
                Directory.CreateDirectory(profilesDir);
                var profileRel = "GPU/Profiles/benchmark-" + report.ProfileKey + ".json";
                File.WriteAllText(Path.Combine(profilesDir, "benchmark-" + report.ProfileKey + ".json"),
                    JsonSerializer.Serialize(profile, JsonOptions) + Environment.NewLine, new UTF8Encoding(false));
                _log.Info(GpuModule.LogSource, $"GPU-05: профіль benchmark збережено: {profileRel} (рекомендовано {profile.RecommendedMode}).");
            }
            return reportWithFile;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            _log.Warn(GpuModule.LogSource, $"GPU-05: не вдалося зберегти результати benchmark: {ex.GetType().Name}: {ex.Message}. NOMAD продовжує роботу.");
            notes.Add("не вдалося зберегти результати benchmark: " + ex.GetType().Name);
            return report;
        }
    }

    private static void PruneReports(string dir)
    {
        try
        {
            var files = new DirectoryInfo(dir).GetFiles("benchmark-*.json").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList();
            foreach (var old in files.Skip(MaxSavedReports))
            {
                try { old.Delete(); } catch { /* прибирання не критичне */ }
            }
        }
        catch
        {
            // Прибирання старих звітів не критичне.
        }
    }

    private GpuBenchmarkProfile? LoadLatestProfile()
    {
        if (_root is null) return null;
        var dir = Path.Combine(_root, "GPU", "Profiles");
        if (!Directory.Exists(dir)) return null;
        lock (_fileLock)
        {
            FileInfo[] files;
            try { files = new DirectoryInfo(dir).GetFiles("benchmark-*.json"); }
            catch { return null; }
            foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc))
            {
                try
                {
                    var profile = JsonSerializer.Deserialize<GpuBenchmarkProfile>(File.ReadAllText(file.FullName), JsonOptions);
                    if (profile is not null && !string.IsNullOrWhiteSpace(profile.Key) && !string.IsNullOrWhiteSpace(profile.RecommendedMode))
                        return profile;
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    // пошкоджений файл профілю — пробуємо наступний
                }
            }
        }
        return null;
    }
}

/// <summary>
/// GPU-05: реальний probe benchmark через llama-server (loopback HTTP). Запускає runtime з параметрами плану
/// GPU ENGINE (або CPU-only), вимірює час завантаження, TTFT, швидкість обробки промпту й генерації (timings
/// потоку SSE), робочий набір процесу та (за наявності рядків журналу) фактичні буфери GPU-пристроїв.
/// Процес завжди зупиняється у finally; помилка не блокує NOMAD.
/// </summary>
public sealed class LlamaGpuBenchmarkProbe : IGpuBenchmarkProbe
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<GpuBenchmarkProbeResult> RunAsync(GpuBenchmarkProbeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var lines = new List<string>();
        var lineLock = new object();
        var launch = new LlamaLaunchOptions
        {
            GpuLayers = Math.Max(0, request.GpuLayers),
            DeviceArgument = request.DeviceArgument ?? "",
            KvCacheType = string.IsNullOrWhiteSpace(request.KvCacheType) ? "AUTO" : request.KvCacheType
        };

        LlamaServerProcess? proc = null;
        var loadSw = Stopwatch.StartNew();
        try
        {
            proc = await LlamaServerProcess.StartAsync(request.RuntimeExe, request.ModelPath, request.ContextSize, request.Threads,
                request.LoadTimeoutSeconds, cancellationToken, launch, verbose: request.CaptureRuntimeLog,
                lineObserver: request.CaptureRuntimeLog
                    ? line => { lock (lineLock) { if (lines.Count < 20000) lines.Add(line); } }
                    : null);
            loadSw.Stop();

            var workingSet = proc.WorkingSetBytes;
            var peak = proc.PeakWorkingSetBytes;
            var samples = new List<GpuBenchmarkSample>();
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var totalRuns = Math.Max(0, request.WarmupRuns) + Math.Max(1, request.MeasuredRuns);
            var measuredIndex = 0;
            for (var i = 0; i < totalRuns; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var warmup = i < Math.Max(0, request.WarmupRuns);
                var sample = await RunSampleAsync(http, proc, request.Prompt, request.MaxTokens, request.RunTimeoutMs,
                    warmup ? 0 : ++measuredIndex, cancellationToken);
                workingSet = Math.Max(workingSet, proc.WorkingSetBytes);
                peak = Math.Max(peak, proc.PeakWorkingSetBytes);
                if (!warmup) samples.Add(sample);
                if (!warmup && !sample.Ok && proc.HasExited) break;
            }

            ulong? vram = null;
            var vramStatus = "UNKNOWN";
            if (request.GpuLayers == 0)
            {
                vram = 0;
                vramStatus = "NOT_APPLICABLE";
            }
            else if (request.CaptureRuntimeLog)
            {
                List<string> snapshot;
                lock (lineLock) snapshot = lines.ToList();
                vram = GpuBenchmarkPlanner.ParseVramBytes(snapshot);
                vramStatus = vram is null ? "UNKNOWN" : "MEASURED";
            }

            var okSamples = samples.Count(s => s.Ok);
            var error = okSamples == 0
                ? (samples.Count == 0 ? "жодного виміряного прогону." : string.Join("; ", samples.Select(s => s.Error).Where(e => e.Length > 0).Take(3)))
                : "";
            return new GpuBenchmarkProbeResult
            {
                Ok = okSamples > 0,
                Error = error,
                LoadTimeMs = loadSw.Elapsed.TotalMilliseconds,
                WorkingSetBytes = workingSet,
                PeakWorkingSetBytes = peak,
                VramBytes = vram,
                VramStatus = vramStatus,
                Samples = samples
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new GpuBenchmarkProbeResult
            {
                Ok = false,
                Error = ex is LocalAiException lai ? $"{lai.Code}: {lai.Message}" : ex.GetType().Name + ": " + ex.Message,
                LoadTimeMs = loadSw.Elapsed.TotalMilliseconds
            };
        }
        finally
        {
            try { proc?.Stop(); } catch { /* зупинка процесу не має маскувати результат */ }
        }
    }

    private static async Task<GpuBenchmarkSample> RunSampleAsync(HttpClient http, LlamaServerProcess proc, string prompt,
        int maxTokens, int timeoutMs, int run, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new
        {
            model = "nomad-local",
            messages = new[] { new { role = "user", content = prompt } },
            max_tokens = Math.Clamp(maxTokens, 1, 4096),
            temperature = 0.0,
            stream = true
        }, JsonOptions);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Max(1000, timeoutMs));
        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, proc.Endpoint + "/v1/chat/completions");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", proc.ApiKey);
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                var body = "";
                try { body = await resp.Content.ReadAsStringAsync(timeoutCts.Token); } catch { /* нижче статус */ }
                return Failed(run, $"HTTP {(int)resp.StatusCode}: {Truncate(body, 200)}", sw.Elapsed.TotalMilliseconds);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(timeoutCts.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var ttft = -1d;
            var hasTimings = false;
            var promptTokens = 0;
            var predictedTokens = 0;
            var promptPerSecond = 0d;
            var predictedPerSecond = 0d;
            var promptMs = 0d;
            var predictedMs = 0d;

            while (true)
            {
                var line = await reader.ReadLineAsync(timeoutCts.Token);
                if (line is null) break;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line[5..].Trim();
                if (data.Length == 0) continue;
                if (data == "[DONE]") break;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(data); }
                catch (JsonException) { continue; }
                using (doc)
                {
                    var root = doc.RootElement;
                    if (ttft < 0 && root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                    {
                        var first = choices[0];
                        if (first.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object &&
                            delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String &&
                            (content.GetString()?.Length ?? 0) > 0)
                        {
                            ttft = sw.Elapsed.TotalMilliseconds;
                        }
                    }
                    if (root.TryGetProperty("timings", out var timings) && timings.ValueKind == JsonValueKind.Object)
                    {
                        hasTimings = true;
                        promptTokens = ReadInt(timings, "prompt_n", promptTokens);
                        predictedTokens = ReadInt(timings, "predicted_n", predictedTokens);
                        promptMs = ReadDouble(timings, "prompt_ms", promptMs);
                        predictedMs = ReadDouble(timings, "predicted_ms", predictedMs);
                        promptPerSecond = ReadDouble(timings, "prompt_per_second", promptPerSecond);
                        predictedPerSecond = ReadDouble(timings, "predicted_per_second", predictedPerSecond);
                    }
                }
            }

            sw.Stop();
            if (!hasTimings)
                return Failed(run, "runtime не повернув timings у потоці відповіді.", sw.Elapsed.TotalMilliseconds);
            if (ttft < 0)
                return Failed(run, "у потоці відповіді не отримано жодного токена (TTFT не виміряно).", sw.Elapsed.TotalMilliseconds);
            if (predictedPerSecond <= 0 && predictedMs > 0 && predictedTokens > 0) predictedPerSecond = predictedTokens / (predictedMs / 1000d);
            if (promptPerSecond <= 0 && promptMs > 0 && promptTokens > 0) promptPerSecond = promptTokens / (promptMs / 1000d);
            if (predictedPerSecond <= 0)
                return Failed(run, "некоректні timings: швидкість генерації <= 0.", sw.Elapsed.TotalMilliseconds);

            return new GpuBenchmarkSample
            {
                Run = run,
                Ok = true,
                TimeToFirstTokenMs = Math.Round(ttft, 1),
                PromptTokens = promptTokens,
                PromptTokensPerSecond = Math.Round(promptPerSecond, 2),
                GeneratedTokens = predictedTokens,
                GenerationTokensPerSecond = Math.Round(predictedPerSecond, 2),
                TotalMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Failed(run, $"тайм-аут прогону ({timeoutMs} мс).", sw.Elapsed.TotalMilliseconds);
        }
        catch (HttpRequestException ex)
        {
            return Failed(run, "HTTP: " + ex.Message, sw.Elapsed.TotalMilliseconds);
        }
    }

    private static GpuBenchmarkSample Failed(int run, string error, double totalMs) => new()
    {
        Run = run, Ok = false, Error = error, TotalMs = Math.Round(totalMs, 1)
    };

    private static int ReadInt(JsonElement obj, string name, int fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : fallback;

    private static double ReadDouble(JsonElement obj, string name, double fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : fallback;

    private static string Truncate(string value, int max)
    {
        var line = (value ?? "").Replace("\r", " ").Replace('\n', ' ').Trim();
        return line.Length <= max ? line : line[..max] + "…";
    }
}
