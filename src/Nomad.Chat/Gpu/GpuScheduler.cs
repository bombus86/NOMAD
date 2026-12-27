using System.Globalization;
using System.Text.Json.Serialization;
using Nomad.Ai;

namespace Nomad.Chat.Gpu;

/// <summary>Коди рішень GPU-06 Adaptive GPU Scheduler (чому AUTO обрав CPU або CPU-GPU).</summary>
public static class GpuSchedulerCodes
{
    /// <summary>Режим задано явно (не AUTO) — адаптивний вибір не застосовується.</summary>
    public const string Explicit = "EXPLICIT";
    /// <summary>gpuEngine.enabled=false — GPU ENGINE вимкнено, обрано CPU.</summary>
    public const string Disabled = "DISABLED";
    /// <summary>Збережених профілів benchmark немає.</summary>
    public const string NoProfile = "AUTO_NO_PROFILE";
    /// <summary>Профілі benchmark є, але для цієї моделі (файл/квантизація) профілю немає.</summary>
    public const string ModelMismatch = "AUTO_MODEL_MISMATCH";
    /// <summary>Профіль для моделі застарілий (конфігурація/обладнання/рушій змінилися).</summary>
    public const string ProfileStale = "AUTO_PROFILE_STALE";
    /// <summary>Профіль є, але рекомендація/вимірювання неповні.</summary>
    public const string ProfileIncomplete = "AUTO_PROFILE_INCOMPLETE";
    /// <summary>Профіль рекомендував CPU (GPU-шлях не швидший / не виміряний / нестабільний).</summary>
    public const string ProfileRecommendsCpu = "AUTO_PROFILE_CPU";
    /// <summary>Профіль рекомендував CPU-GPU, виміряна вигода ≥ порогу — обрано CPU-GPU.</summary>
    public const string ProfileCpuGpu = "AUTO_PROFILE_CPU_GPU";
    /// <summary>CPU-GPU швидший, але вигода нижча за gpuEngine.autoMinGainPercent — обрано CPU.</summary>
    public const string GainBelowThreshold = "AUTO_GAIN_BELOW_THRESHOLD";
}

/// <summary>Профіль benchmark разом із результатом перевірки актуальності (для планувальника GPU-06).</summary>
public sealed record GpuSchedulerProfileInfo
{
    public GpuBenchmarkProfile Profile { get; init; } = new();
    public bool Stale { get; init; }
    public IReadOnlyList<string> ChangedComponents { get; init; } = Array.Empty<string>();
}

/// <summary>Вхідні дані чистого рішення планувальника (ТЗ §5.4, GPU-06).</summary>
public sealed record GpuSchedulerInput
{
    /// <summary>Запитаний режим (CPU / CPU-GPU / GPU / AUTO).</summary>
    public string RequestedMode { get; init; } = GpuModes.Auto;
    public bool Enabled { get; init; }
    /// <summary>Відносний шлях файлу моделі (як у profile.ModelFile) або id моделі.</summary>
    public string ModelKey { get; init; } = "";
    public string Quantization { get; init; } = "";
    /// <summary>Контекст конкретного запуску (для перерахунку GPU-шарів під пам'ять).</summary>
    public int ContextSize { get; init; }
    /// <summary>Мінімальна вигода CPU-GPU над CPU у відсотках (gpuEngine.autoMinGainPercent).</summary>
    public double MinGainPercent { get; init; } = 5;
    public IReadOnlyList<GpuSchedulerProfileInfo> Profiles { get; init; } = Array.Empty<GpuSchedulerProfileInfo>();
}

/// <summary>Рішення GPU-06: вибраний режим, причина, використаний профіль і виміряна вигода.</summary>
public sealed record GpuSchedulerDecision
{
    public string RequestedMode { get; init; } = GpuModes.Auto;
    public string SelectedMode { get; init; } = GpuModes.Cpu;
    public string ReasonCode { get; init; } = GpuSchedulerCodes.Explicit;
    public string Reason { get; init; } = "";
    public string ProfileKey { get; init; } = "";
    public string ProfileModel { get; init; } = "";
    public string ProfileQuantization { get; init; } = "";
    public int? ProfileContextSize { get; init; }
    public string RecommendedMode { get; init; } = "";
    public double? CpuTokensPerSecond { get; init; }
    public double? CpuGpuTokensPerSecond { get; init; }
    public double? GainPercent { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

    [JsonIgnore]
    public bool Adaptive => string.Equals(RequestedMode, GpuModes.Auto, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string Summary => Adaptive
        ? $"AUTO → {SelectedMode} ({ReasonCode}: {Reason})"
        : $"{SelectedMode} (режим задано явно; адаптивний вибір не застосовується)";
}

/// <summary>Результат попереднього перегляду рішення планувальника (/gpu scheduler [модель]).</summary>
public sealed record GpuSchedulerReport
{
    public string EvaluatedAt { get; init; } = "";
    public string RequestedMode { get; init; } = GpuModes.Auto;
    public bool Enabled { get; init; }
    public double MinGainPercent { get; init; }
    public string ModelName { get; init; } = "";
    public string ModelFile { get; init; } = "";
    public string Quantization { get; init; } = "";
    public int ContextSize { get; init; }
    public int Threads { get; init; }
    public GpuSchedulerDecision Decision { get; init; } = new();
    public LlmGpuLaunchPlan Plan { get; init; } = new();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>Запит планування для конкретної моделі (формує GpuBenchmarkService для /gpu scheduler).</summary>
public sealed record GpuSchedulerRequestInfo
{
    public LlmGpuOffloadRequest Request { get; init; } = new();
    public string ModelName { get; init; } = "";
    public string ModelFile { get; init; } = "";
    public string Quantization { get; init; } = "";
    public int ContextSize { get; init; }
    public int Threads { get; init; }
    public string RuntimeVersion { get; init; } = "";
}

/// <summary>
/// GPU-06: Adaptive GPU Scheduler. Чисте рішення для режиму AUTO (ТЗ §5.4, §17): враховує профіль benchmark
/// конкретної моделі (рекомендація, виміряна швидкість, стабільність — уже закладені в рекомендації GPU-05),
/// актуальність профілю, поріг вигоди gpuEngine.autoMinGainPercent і доступність GPU ENGINE. Кількість GPU-шарів
/// і бюджет пам'яті для конкретної моделі/контексту перевіряє планувальник GPU-04 (GpuLlmMemoryPlanner) після
/// вибору режиму; за відсутності придатного GPU-шляху план чесно повертається на CPU з кодом причини.
/// Планувальник не запускає процесів, не змінює конфігурацію і не вигадує даних: без профілю — CPU.
/// </summary>
public static class GpuScheduler
{
    public static GpuSchedulerDecision Explicit(string? mode)
    {
        var m = GpuExecutionPlanner.NormalizeMode(mode) ?? GpuModes.Cpu;
        return new GpuSchedulerDecision
        {
            RequestedMode = m, SelectedMode = m, ReasonCode = GpuSchedulerCodes.Explicit,
            Reason = "режим задано явно (не AUTO); адаптивний вибір не застосовується."
        };
    }

    public static GpuSchedulerDecision Decide(GpuSchedulerInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var requested = GpuExecutionPlanner.NormalizeMode(input.RequestedMode) ?? GpuModes.Cpu;
        if (requested != GpuModes.Auto) return Explicit(requested);

        if (!input.Enabled)
            return Cpu(input, GpuSchedulerCodes.Disabled, "gpuEngine.enabled=false — GPU ENGINE вимкнено; обрано CPU.");

        var valid = (input.Profiles ?? Array.Empty<GpuSchedulerProfileInfo>())
            .Where(p => p.Profile is not null && !string.IsNullOrWhiteSpace(p.Profile.Key)).ToList();
        if (valid.Count == 0)
            return Cpu(input, GpuSchedulerCodes.NoProfile,
                "профіль benchmark відсутній — адаптивний вибір спирається на /gpu benchmark run; обрано CPU.");

        var key = NormalizeModelKey(input.ModelKey);
        var matching = valid.Where(p => ModelMatches(p.Profile, key, input.Quantization)).ToList();
        if (matching.Count == 0)
        {
            var known = string.Join(", ", valid.Select(p => p.Profile.ModelFile).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().Take(5));
            return Cpu(input, GpuSchedulerCodes.ModelMismatch,
                $"немає профілю benchmark для моделі «{(key.Length == 0 ? "UNKNOWN" : key)}»" +
                (known.Length > 0 ? $" (збережені профілі: {known})" : "") + "; обрано CPU.");
        }

        var chosen = matching.FirstOrDefault(p => !p.Stale);
        if (chosen is null)
        {
            var changed = matching[0].ChangedComponents;
            return Cpu(input, GpuSchedulerCodes.ProfileStale,
                $"профіль benchmark для моделі «{matching[0].Profile.ModelFile}» застарілий" +
                (changed.Count > 0 ? $" (змінено: {string.Join(", ", changed)})" : "") +
                "; повторіть /gpu benchmark run; обрано CPU.", matching[0]);
        }

        var p = chosen.Profile;
        var rec = (p.RecommendedMode ?? "").Trim().ToUpperInvariant();
        var cpuTps = p.CpuGenerationTokensPerSecond;
        var gpuTps = p.CpuGpuGenerationTokensPerSecond;

        if (rec == GpuModes.CpuGpu)
        {
            if (!string.Equals(p.CpuGpuStatus, GpuBenchmarkStatuses.Pass, StringComparison.OrdinalIgnoreCase) ||
                cpuTps is not > 0 || gpuTps is not > 0)
            {
                return Cpu(input, GpuSchedulerCodes.ProfileIncomplete,
                    $"профіль рекомендує CPU-GPU, але вимірювання неповні (CPU-GPU {Show(p.CpuGpuStatus)}; " +
                    $"CPU {Tps(cpuTps)}; CPU-GPU {Tps(gpuTps)}); обрано CPU.", chosen);
            }
            if (gpuTps.Value <= cpuTps.Value)
            {
                return Cpu(input, GpuSchedulerCodes.ProfileRecommendsCpu,
                    $"профіль рекомендує CPU-GPU, але виміряна швидкість CPU-GPU ({Tps(gpuTps)}) не вища за CPU ({Tps(cpuTps)}); обрано CPU.",
                    chosen);
            }
            var gain = (gpuTps.Value - cpuTps.Value) / cpuTps.Value * 100d;
            var min = double.IsFinite(input.MinGainPercent) ? Math.Clamp(input.MinGainPercent, 0, 100) : 5;
            if (gain + 1e-9 < min)
            {
                return Cpu(input, GpuSchedulerCodes.GainBelowThreshold,
                    $"CPU-GPU швидший за CPU на {Inv($"{gain:0.0}")}% ({Tps(gpuTps)} проти {Tps(cpuTps)}), що нижче порогу " +
                    $"gpuEngine.autoMinGainPercent={Inv($"{min:0.#}")}%; обрано CPU.", chosen, gain);
            }

            var notes = new List<string>();
            if (p.ContextSize > 0 && input.ContextSize > 0 && p.ContextSize != input.ContextSize)
                notes.Add($"профіль виміряно для контексту {p.ContextSize}; для поточного контексту {input.ContextSize} " +
                          "кількість GPU-шарів і бюджет пам'яті перераховуються під конкретну модель (GPU-04).");
            if (p.Threads > 0)
                notes.Add($"профіль виміряно з потоками CPU {p.Threads}; поточна кількість потоків задається політикою ресурсів.");

            return new GpuSchedulerDecision
            {
                RequestedMode = GpuModes.Auto, SelectedMode = GpuModes.CpuGpu,
                ReasonCode = GpuSchedulerCodes.ProfileCpuGpu,
                Reason = $"профіль {ShortKey(p.Key)}: CPU-GPU швидший за CPU на {Inv($"{gain:0.0}")}% " +
                         $"({Tps(gpuTps)} проти {Tps(cpuTps)}; поріг {Inv($"{min:0.#}")}%); обрано CPU-GPU " +
                         "(backend, пам'ять і кількість GPU-шарів перевіряє планувальник GPU-04 для конкретної моделі).",
                ProfileKey = p.Key, ProfileModel = p.ModelFile, ProfileQuantization = p.Quantization,
                ProfileContextSize = p.ContextSize, RecommendedMode = p.RecommendedMode ?? "",
                CpuTokensPerSecond = cpuTps, CpuGpuTokensPerSecond = gpuTps, GainPercent = gain, Notes = notes
            };
        }

        if (rec == GpuModes.Cpu)
        {
            return Cpu(input, GpuSchedulerCodes.ProfileRecommendsCpu,
                $"benchmark рекомендував CPU ({Shorten(p.RecommendationReason, 200)}); обрано CPU.", chosen);
        }

        return Cpu(input, GpuSchedulerCodes.ProfileIncomplete,
            $"профіль не містить придатної рекомендації («{Show(p.RecommendedMode)}»); обрано CPU.", chosen);
    }

    private static GpuSchedulerDecision Cpu(GpuSchedulerInput input, string code, string reason,
        GpuSchedulerProfileInfo? chosen = null, double? gain = null)
    {
        var p = chosen?.Profile;
        return new GpuSchedulerDecision
        {
            RequestedMode = GpuModes.Auto, SelectedMode = GpuModes.Cpu, ReasonCode = code, Reason = reason,
            ProfileKey = p?.Key ?? "", ProfileModel = p?.ModelFile ?? "", ProfileQuantization = p?.Quantization ?? "",
            ProfileContextSize = p?.ContextSize, RecommendedMode = p?.RecommendedMode ?? "",
            CpuTokensPerSecond = p?.CpuGenerationTokensPerSecond, CpuGpuTokensPerSecond = p?.CpuGpuGenerationTokensPerSecond,
            GainPercent = gain
        };
    }

    private static bool ModelMatches(GpuBenchmarkProfile p, string modelKey, string? quantization)
    {
        if (modelKey.Length == 0) return false;
        var file = NormalizeModelKey(p.ModelFile);
        if (file.Length == 0 || !string.Equals(file, modelKey, StringComparison.OrdinalIgnoreCase)) return false;
        var pq = (p.Quantization ?? "").Trim();
        var q = (quantization ?? "").Trim();
        if (pq.Length > 0 && q.Length > 0 &&
            !pq.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase) &&
            !q.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase) &&
            !pq.Equals(q, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static string NormalizeModelKey(string? value)
    {
        var s = (value ?? "").Trim().Replace('\\', '/');
        while (s.StartsWith("./", StringComparison.Ordinal)) s = s[2..];
        return s;
    }

    private static string ShortKey(string key) => key.Length > 16 ? key[..16] : key;

    private static string Shorten(string? text, int max)
    {
        var s = (text ?? "").Trim();
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    private static string Show(string? value) => string.IsNullOrWhiteSpace(value) ? "UNKNOWN" : value.Trim();

    private static string Tps(double? value) => value is > 0 ? Inv($"{value.Value:0.0}") + " tok/s" : "н/д";

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
