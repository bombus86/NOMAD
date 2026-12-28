using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Nomad.Chat.Gpu;

/// <summary>Wave 1: статуси парного порівняння p95.</summary>
public static class GpuPairedStatuses
{
    public const string Pass = "PASS";
    public const string Degraded = "DEGRADED";
    public const string Invalid = "INVALID";
    public const string Incomplete = "INCOMPLETE";
}

/// <summary>
/// Wave 1: фіксований профіль парного порівняння p95. Baseline і treatment ОБОВ'ЯЗКОВО мають однаковий профіль:
/// та сама модель, квантизація, контекст, потоки, backend, gpuLayers, KV-cache і сценарій навантаження
/// (той самий prompt, maxTokens, warmup/measured, опис фонового GPU-навантаження). Інакше порівняння недостовірне.
/// </summary>
public sealed record GpuPairedProfile
{
    public string ProfileId { get; init; } = "interactive-fixed-v1";
    public string ModelId { get; init; } = "";
    public string ModelPath { get; init; } = "";
    public string Quantization { get; init; } = "";
    public int ContextSize { get; init; }
    public int Threads { get; init; }
    /// <summary>Backend інтерактивної LLM (CPU / VULKAN / CUDA…).</summary>
    public string Backend { get; init; } = GpuBackends.Cpu;
    public int GpuLayers { get; init; }
    /// <summary>Аргумент llama.cpp -dev для GPU-запуску (порожньо для CPU/типового пристрою).</summary>
    public string DeviceArgument { get; init; } = "";
    public string KvCacheType { get; init; } = "AUTO";
    /// <summary>Ідентифікатор/опис сценарію навантаження інтерактивних запитів.</summary>
    public string LoadScenario { get; init; } = "interactive-chat-short";
    public string Prompt { get; init; } = "Short greeting";
    public int MaxTokens { get; init; } = 16;
    public int WarmupRequests { get; init; } = 1;
    public int MeasuredRequests { get; init; } = 5;
    /// <summary>Опис фонового GPU-навантаження (вид, модель, інтенсивність) — частина сценарію.</summary>
    public string BackgroundLoad { get; init; } = "embeddings-gpu";
    public string BackgroundModelId { get; init; } = "";
    public int BackgroundGpuLayers { get; init; }
    public int BackgroundIterations { get; init; }

    /// <summary>Канонічний відпечаток профілю (SHA-256); різні відпечатки → порівняння недійсне.</summary>
    [JsonIgnore]
    public string Fingerprint
    {
        get
        {
            var canonical = string.Join("\n", new[]
            {
                "profile=" + ProfileId, "model=" + ModelId, "quant=" + Quantization,
                "ctx=" + ContextSize.ToString(CultureInfo.InvariantCulture),
                "threads=" + Threads.ToString(CultureInfo.InvariantCulture),
                "backend=" + Backend.Trim().ToUpperInvariant(),
                "gpuLayers=" + GpuLayers.ToString(CultureInfo.InvariantCulture),
                "device=" + (DeviceArgument ?? "").Trim(),
                "kv=" + KvCacheType.Trim(), "scenario=" + LoadScenario, "prompt=" + Prompt,
                "maxTokens=" + MaxTokens.ToString(CultureInfo.InvariantCulture),
                "warmup=" + WarmupRequests.ToString(CultureInfo.InvariantCulture),
                "measured=" + MeasuredRequests.ToString(CultureInfo.InvariantCulture),
                "background=" + BackgroundLoad, "bgModel=" + BackgroundModelId,
                "bgLayers=" + BackgroundGpuLayers.ToString(CultureInfo.InvariantCulture),
                "bgIterations=" + BackgroundIterations.ToString(CultureInfo.InvariantCulture)
            });
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }

    /// <summary>Перелік складових профілю, що відрізняються між двома профілями (порожньо — ідентичні).</summary>
    public static IReadOnlyList<string> Diff(GpuPairedProfile baseline, GpuPairedProfile treatment)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(treatment);
        var diff = new List<string>();
        void Check(string name, string left, string right, bool ignoreCase = false)
        {
            if (!string.Equals(left ?? "", right ?? "", ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                diff.Add(name);
        }
        Check("profileId", baseline.ProfileId, treatment.ProfileId);
        Check("model", baseline.ModelId, treatment.ModelId);
        Check("quantization", baseline.Quantization, treatment.Quantization, ignoreCase: true);
        Check("contextSize", baseline.ContextSize.ToString(CultureInfo.InvariantCulture), treatment.ContextSize.ToString(CultureInfo.InvariantCulture));
        Check("threads", baseline.Threads.ToString(CultureInfo.InvariantCulture), treatment.Threads.ToString(CultureInfo.InvariantCulture));
        Check("backend", baseline.Backend, treatment.Backend, ignoreCase: true);
        Check("gpuLayers", baseline.GpuLayers.ToString(CultureInfo.InvariantCulture), treatment.GpuLayers.ToString(CultureInfo.InvariantCulture));
        Check("deviceArgument", baseline.DeviceArgument, treatment.DeviceArgument, ignoreCase: true);
        Check("kvCacheType", baseline.KvCacheType, treatment.KvCacheType, ignoreCase: true);
        Check("loadScenario", baseline.LoadScenario, treatment.LoadScenario);
        Check("prompt", baseline.Prompt, treatment.Prompt);
        Check("maxTokens", baseline.MaxTokens.ToString(CultureInfo.InvariantCulture), treatment.MaxTokens.ToString(CultureInfo.InvariantCulture));
        Check("warmupRequests", baseline.WarmupRequests.ToString(CultureInfo.InvariantCulture), treatment.WarmupRequests.ToString(CultureInfo.InvariantCulture));
        Check("measuredRequests", baseline.MeasuredRequests.ToString(CultureInfo.InvariantCulture), treatment.MeasuredRequests.ToString(CultureInfo.InvariantCulture));
        Check("backgroundLoad", baseline.BackgroundLoad, treatment.BackgroundLoad, ignoreCase: true);
        Check("backgroundModelId", baseline.BackgroundModelId, treatment.BackgroundModelId);
        Check("backgroundGpuLayers", baseline.BackgroundGpuLayers.ToString(CultureInfo.InvariantCulture), treatment.BackgroundGpuLayers.ToString(CultureInfo.InvariantCulture));
        Check("backgroundIterations", baseline.BackgroundIterations.ToString(CultureInfo.InvariantCulture), treatment.BackgroundIterations.ToString(CultureInfo.InvariantCulture));
        return diff;
    }
}

/// <summary>Wave 1: описові статистики затримки (мс). p95 — nearest-rank на відсортованих успішних вимірах.</summary>
public sealed record GpuLatencyStats
{
    public int Count { get; init; }
    public double MinMs { get; init; }
    public double MaxMs { get; init; }
    public double MeanMs { get; init; }
    public double P50Ms { get; init; }
    public double P95Ms { get; init; }
}

public static class GpuLatencyStatistics
{
    /// <summary>Обчислює статистики; порожній/некоректний набір → Count=0 (без вигаданих значень).</summary>
    public static GpuLatencyStats Compute(IReadOnlyList<double>? samples)
    {
        if (samples is null || samples.Count == 0) return new GpuLatencyStats();
        var sorted = samples.Where(v => !double.IsNaN(v) && !double.IsInfinity(v) && v >= 0).OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return new GpuLatencyStats();
        double Rank(double p)
        {
            var rank = (int)Math.Ceiling(p * sorted.Length);
            return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
        }
        return new GpuLatencyStats
        {
            Count = sorted.Length,
            MinMs = Math.Round(sorted[0], 2),
            MaxMs = Math.Round(sorted[^1], 2),
            MeanMs = Math.Round(sorted.Average(), 2),
            P50Ms = Math.Round(Rank(0.50), 2),
            P95Ms = Math.Round(Rank(0.95), 2)
        };
    }
}

/// <summary>Wave 1: вимірювання парного прогону (сирі вибірки + супутні факти прогону).</summary>
public sealed record GpuPairedRunData
{
    public GpuPairedProfile BaselineProfile { get; init; } = new();
    public GpuPairedProfile TreatmentProfile { get; init; } = new();
    public IReadOnlyList<double> BaselineLatencyMs { get; init; } = Array.Empty<double>();
    public IReadOnlyList<double> TreatmentLatencyMs { get; init; } = Array.Empty<double>();
    public int BaselineTimeouts { get; init; }
    public int TreatmentTimeouts { get; init; }
    public bool SwapDetected { get; init; }
    public string SwapDetail { get; init; } = "";
    public double PeakRamMb { get; init; }
    public double PeakVramMb { get; init; }
    public IReadOnlyList<string> OrphanProcesses { get; init; } = Array.Empty<string>();
    public double LimitPercent { get; init; } = 25;
    public string RunLog { get; init; } = "";
    /// <summary>Додаткова причина недійсності/неповноти (напр., фонове GPU-навантаження не запустилося).</summary>
    public string IncompleteReasonCode { get; init; } = "";
    public string IncompleteReason { get; init; } = "";
}

/// <summary>Wave 1: звіт парного порівняння p95 (фіксується в журналі прогону та /gpu p95).</summary>
public sealed record GpuPairedComparisonReport
{
    public string GeneratedAt { get; init; } = "";
    public string Status { get; init; } = GpuPairedStatuses.Incomplete;
    public string ReasonCode { get; init; } = GpuWave1Codes.None;
    public string Reason { get; init; } = "";
    /// <summary>Канонічний профіль (baseline), для якого виконано порівняння.</summary>
    public GpuPairedProfile Profile { get; init; } = new();
    public string ProfileFingerprint { get; init; } = "";
    public bool ProfilesMatch { get; init; }
    public IReadOnlyList<string> MismatchedComponents { get; init; } = Array.Empty<string>();
    public GpuLatencyStats Baseline { get; init; } = new();
    public GpuLatencyStats Treatment { get; init; } = new();
    public double DeltaP95Ms { get; init; }
    public double DeltaP95Percent { get; init; }
    public double LimitPercent { get; init; }
    public int BaselineTimeouts { get; init; }
    public int TreatmentTimeouts { get; init; }
    public bool SwapDetected { get; init; }
    public string SwapDetail { get; init; } = "";
    public double PeakRamMb { get; init; }
    public double PeakVramMb { get; init; }
    public IReadOnlyList<string> OrphanProcesses { get; init; } = Array.Empty<string>();
    public string BackgroundLoad { get; init; } = "";
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
    public string RunLog { get; init; } = "";
    public string? ReportFile { get; init; }
}

/// <summary>
/// Wave 1: чисте парне порівняння p95. Спочатку перевіряється ідентичність профілю (модель, контекст,
/// сценарій навантаження, фоновий GPU-сценарій); за розбіжності → INVALID (PAIRED_PROFILE_MISMATCH),
/// жодних висновків про деградацію не робиться. Далі фіксуються фактичне відхилення p95, тайм-аути,
/// своп, пікові RAM+VRAM, сирітські процеси.
/// </summary>
public static class GpuPairedComparison
{
    public static GpuPairedComparisonReport Compare(GpuPairedRunData data, Func<DateTimeOffset> clock)
    {
        ArgumentNullException.ThrowIfNull(data);
        var now = clock().ToString("O", CultureInfo.InvariantCulture);
        var baseline = data.BaselineProfile ?? new GpuPairedProfile();
        var treatment = data.TreatmentProfile ?? new GpuPairedProfile();
        var mismatch = GpuPairedProfile.Diff(baseline, treatment);
        var profilesMatch = mismatch.Count == 0 && string.Equals(baseline.Fingerprint, treatment.Fingerprint, StringComparison.Ordinal);
        var baseStats = GpuLatencyStatistics.Compute(data.BaselineLatencyMs);
        var treatStats = GpuLatencyStatistics.Compute(data.TreatmentLatencyMs);
        var notes = new List<string>();
        var limit = double.IsFinite(data.LimitPercent) && data.LimitPercent >= 0 ? data.LimitPercent : 25;

        double deltaMs = 0, deltaPct = 0;
        if (baseStats.P95Ms > 0)
        {
            deltaMs = Math.Round(treatStats.P95Ms - baseStats.P95Ms, 2);
            deltaPct = Math.Round((treatStats.P95Ms - baseStats.P95Ms) / baseStats.P95Ms * 100d, 2);
        }

        string status, code, reason;
        if (!string.IsNullOrWhiteSpace(data.IncompleteReasonCode))
        {
            status = GpuPairedStatuses.Incomplete;
            code = data.IncompleteReasonCode;
            reason = string.IsNullOrWhiteSpace(data.IncompleteReason) ? "прогін не завершено." : data.IncompleteReason;
        }
        else if (!profilesMatch)
        {
            status = GpuPairedStatuses.Invalid;
            code = GpuWave1Codes.PairedProfileMismatch;
            reason = "профілі baseline і treatment відрізняються (" + string.Join(", ", mismatch) + "); " +
                     "порівняння недостовірне — потрібні однаковий профіль, модель, контекст і сценарій навантаження.";
        }
        else if (baseStats.Count == 0 || treatStats.Count == 0)
        {
            status = GpuPairedStatuses.Invalid;
            code = GpuWave1Codes.PairedProfileMismatch;
            reason = "немає успішних вимірів для однієї з фаз; порівняння неможливе.";
        }
        else
        {
            var problems = new List<string>();
            var codes = new List<string>();
            if (data.BaselineTimeouts > 0 || data.TreatmentTimeouts > 0)
            {
                codes.Add(GpuWave1Codes.PairedTimeout);
                problems.Add($"тайм-аути: baseline {data.BaselineTimeouts}, treatment {data.TreatmentTimeouts}");
            }
            if (data.SwapDetected)
            {
                codes.Add(GpuWave1Codes.PairedSwapDetected);
                problems.Add("виявлено своп/тиск пам'яті" + (string.IsNullOrWhiteSpace(data.SwapDetail) ? "" : $" ({data.SwapDetail})"));
            }
            if (data.OrphanProcesses is { Count: > 0 })
            {
                codes.Add(GpuWave1Codes.PairedOrphanProcesses);
                problems.Add("сирітські процеси: " + string.Join(", ", data.OrphanProcesses));
            }
            var exceeds = deltaPct > limit;
            if (exceeds)
            {
                codes.Add(GpuWave1Codes.PairedDegraded);
                problems.Add($"відхилення p95 {Inv($"{deltaPct:+0.0;-0.0}")}% перевищує ліміт {Inv($"{limit:0.#}")}%");
            }
            if (codes.Count == 0)
            {
                status = GpuPairedStatuses.Pass;
                code = GpuWave1Codes.PairedWithinLimit;
                reason = $"p95 treatment {Inv($"{treatStats.P95Ms:0.0}")} мс проти baseline {Inv($"{baseStats.P95Ms:0.0}")} мс " +
                         $"(відхилення {Inv($"{deltaPct:+0.0;-0.0}")}%, ліміт {Inv($"{limit:0.#}")}%); тайм-аутів, свопу й сирітських процесів немає.";
            }
            else
            {
                status = GpuPairedStatuses.Degraded;
                code = codes[0];
                reason = string.Join("; ", problems) + $". Фактичне відхилення p95: {Inv($"{deltaPct:+0.0;-0.0}")}% ({Inv($"{deltaMs:+0.0;-0.0}")} мс).";
            }
        }

        notes.Add($"профіль: {baseline.ProfileId}; модель {baseline.ModelId}; квантизація {baseline.Quantization}; контекст {baseline.ContextSize}; " +
                  $"потоки {baseline.Threads}; backend {baseline.Backend}; gpuLayers {baseline.GpuLayers}; KV {baseline.KvCacheType}; сценарій {baseline.LoadScenario}");
        notes.Add($"сценарій навантаження: prompt «{baseline.Prompt}», maxTokens {baseline.MaxTokens}, прогрів {baseline.WarmupRequests}, вимірювань {baseline.MeasuredRequests} на фазу; " +
                  $"фонове GPU-навантаження: {baseline.BackgroundLoad} (модель {baseline.BackgroundModelId}, gpuLayers {baseline.BackgroundGpuLayers}, ітерацій {baseline.BackgroundIterations})");
        notes.Add($"baseline p95 {Inv($"{baseStats.P95Ms:0.0}")} мс (n={baseStats.Count}), treatment p95 {Inv($"{treatStats.P95Ms:0.0}")} мс (n={treatStats.Count}); " +
                  $"відхилення {Inv($"{deltaPct:+0.0;-0.0}")}% ({Inv($"{deltaMs:+0.0;-0.0}")} мс); ліміт {Inv($"{limit:0.#}")}%");
        notes.Add($"тайм-аути: baseline {data.BaselineTimeouts}, treatment {data.TreatmentTimeouts}; своп: {(data.SwapDetected ? "так" : "ні")}; " +
                  $"пік RAM {Inv($"{data.PeakRamMb:0.0}")} МБ, пік VRAM {Inv($"{data.PeakVramMb:0.0}")} МБ; сирітські процеси: {(data.OrphanProcesses is { Count: > 0 } ? string.Join(", ", data.OrphanProcesses) : "немає")}");
        if (!profilesMatch)
            notes.Add("висновок про деградацію не формується: профілі не ідентичні (" + string.Join(", ", mismatch) + ").");

        return new GpuPairedComparisonReport
        {
            GeneratedAt = now,
            Status = status,
            ReasonCode = code,
            Reason = reason,
            Profile = baseline,
            ProfileFingerprint = baseline.Fingerprint,
            ProfilesMatch = profilesMatch,
            MismatchedComponents = mismatch,
            Baseline = baseStats,
            Treatment = treatStats,
            DeltaP95Ms = deltaMs,
            DeltaP95Percent = deltaPct,
            LimitPercent = limit,
            BaselineTimeouts = data.BaselineTimeouts,
            TreatmentTimeouts = data.TreatmentTimeouts,
            SwapDetected = data.SwapDetected,
            SwapDetail = data.SwapDetail ?? "",
            PeakRamMb = Math.Round(data.PeakRamMb, 1),
            PeakVramMb = Math.Round(data.PeakVramMb, 1),
            OrphanProcesses = data.OrphanProcesses ?? Array.Empty<string>(),
            BackgroundLoad = baseline.BackgroundLoad,
            Notes = notes,
            RunLog = data.RunLog ?? ""
        };
    }

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
