using System.Globalization;
using System.Text.RegularExpressions;

namespace Nomad.Chat.Gpu;

/// <summary>
/// GPU-07: вердикти legacy-підтримки цільових поколінь GPU (ТЗ §3.1, §3.2, §17 GPU-07).
/// Підтримка конкретного GPU вважається підтвердженою лише після фактичного тестування (ТЗ §19),
/// тому CONFIRMED виставляється лише за наявності реального виміру NOMAD.
/// </summary>
public static class GpuLegacyVerdicts
{
    /// <summary>Підтверджено реальним виміром NOMAD на цьому поколінні (є звіт benchmark).</summary>
    public const string Confirmed = "CONFIRMED";
    /// <summary>API пристрою відповідає вимогам llama.cpp і сумісний GPU-runtime знайдено; у NOMAD не тестувалося.</summary>
    public const string Possible = "POSSIBLE";
    /// <summary>API відповідає вимогам, але сумісний GPU-runtime llama.cpp не знайдено.</summary>
    public const string NeedsRuntime = "NEEDS_RUNTIME";
    /// <summary>Задокументована причина неможливості LLM GPU offload (немає Vulkan ≥ 1.2 / придатного CUDA / обчислювального API).</summary>
    public const string Unsupported = "UNSUPPORTED";
    /// <summary>Недостатньо даних: перевірка backend не виконувалася або пристрій поза цільовим переліком GPU-07.</summary>
    public const string Unverified = "UNVERIFIED";
}

/// <summary>Коди причин вердикту GPU-07 (для журналу й звіту).</summary>
public static class GpuLegacyCodes
{
    public const string VulkanConfirmed = "VULKAN_CONFIRMED";
    public const string VulkanPath = "VULKAN_PATH";
    public const string CudaPath = "CUDA_PATH";
    public const string RuntimeMissing = "GPU_RUNTIME_MISSING";
    public const string VulkanTooOld = "VULKAN_TOO_OLD";
    public const string CudaTooOld = "CUDA_TOO_OLD";
    public const string NoLlmPath = "NO_LLM_PATH";
    public const string BackendCheckPending = "BACKEND_CHECK_PENDING";
    public const string NotInCatalog = "NOT_IN_CATALOG";

    public const string MatchedByPci = "pci-id";
    public const string MatchedByName = "name-pattern";
}

/// <summary>Шляхи LLM GPU offload, які підтримує NOMAD (сумісний GPU-runtime llama.cpp).</summary>
public static class GpuLegacyPaths
{
    public const string None = "NONE";
    public const string Vulkan = "VULKAN";
    public const string Cuda = "CUDA";
    public const string VulkanCuda = "VULKAN+CUDA";
}

/// <summary>
/// Запис каталогу цільового покоління GPU (GPU-07): офіційні API виробника, очікуваний шлях llama.cpp,
/// вердикт і задокументована причина. Характеристики не вигадуються: джерела — в Evidence.
/// </summary>
public sealed record GpuLegacyFamily
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Vendor { get; init; } = "";
    public string Architecture { get; init; } = "";
    /// <summary>Група цільового обладнання за ТЗ §3.1/§3.2.</summary>
    public string TargetGroup { get; init; } = "";
    /// <summary>Офіційна підтримка OpenCL (версія або N/A).</summary>
    public string OpenCl { get; init; } = "N/A";
    /// <summary>Офіційна підтримка Vulkan (версія або N/A).</summary>
    public string Vulkan { get; init; } = "N/A";
    /// <summary>Офіційна підтримка CUDA (compute capability або N/A).</summary>
    public string Cuda { get; init; } = "N/A";
    /// <summary>Очікуваний шлях LLM GPU offload у NOMAD (GpuLegacyPaths).</summary>
    public string LlmPath { get; init; } = GpuLegacyPaths.None;
    public string Verdict { get; init; } = GpuLegacyVerdicts.Unverified;
    public string Reason { get; init; } = "";
    public IReadOnlyList<string> PciIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> NamePatterns { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Каталог legacy-поколінь GPU-07 (ТЗ §17): Intel HD 2000–4600, Intel HD 510–630, Intel UHD 710,
/// NVIDIA GT 440/520, GTX 550/650/750, GT 710/1030. Статичні дані; не змінюють конфігурацію й не виконують обчислень.
/// </summary>
public static class GpuLegacyCatalog
{
    private const string SourceIntelApi = "Intel, Supported APIs for Intel Graphics (Article 000005524): офіційна таблиця API за поколіннями";
    private const string SourceLlamaVulkan = "llama.cpp ggml-vulkan: вимога Vulkan 1.2 (перевірка версії драйвера/пристрою)";
    private const string SourceCuda = "CUDA Toolkit: CUDA 12.0 прибрав Kepler (compute 3.x), CUDA 13.0 — Maxwell/Pascal/Volta; ggml-cuda збирається для compute ≥ 5.0";
    private const string SourceGpu06 = "docs/GPU-06.md, GPU/Benchmarks: реальний вимір NOMAD (GT 710, Vulkan, Qwen3.5-0.8B Q4_K_M)";

    private static readonly IReadOnlyList<GpuLegacyFamily> Families = new[]
    {
        new GpuLegacyFamily
        {
            Id = "intel-hd-2000-3000",
            Name = "Intel HD Graphics 2000/3000",
            Vendor = "Intel",
            Architecture = "Intel Sandy Bridge (Gen 6)",
            TargetGroup = "Intel HD 2000/3000 (ТЗ §3.1 — Legacy, експериментальна підтримка)",
            OpenCl = "N/A", Vulkan = "N/A", Cuda = "N/A",
            LlmPath = GpuLegacyPaths.None,
            Verdict = GpuLegacyVerdicts.Unsupported,
            PciIds = new[] { "8086:0102", "8086:0126" },
            NamePatterns = new[] { "hd graphics 2000", "hd graphics 3000" },
            Reason = "Офіційна таблиця Intel: OpenCL і Vulkan не підтримуються (DirectX 10.1, OpenGL 3.1). " +
                     "Жодного обчислювального API немає — GPU-прискорення NOMAD неможливе; CPU-only.",
            Evidence = new[] { SourceIntelApi + " (HD 2000/3000: OpenCL N/A, Vulkan N/A)", SourceLlamaVulkan }
        },
        new GpuLegacyFamily
        {
            Id = "intel-hd-2500-4000",
            Name = "Intel HD Graphics 2500/4000",
            Vendor = "Intel",
            Architecture = "Intel Ivy Bridge (Gen 7)",
            TargetGroup = "Intel HD 4000 (ТЗ §3.1 — Legacy, пріоритет дослідження)",
            OpenCl = "1.2", Vulkan = "N/A", Cuda = "N/A",
            LlmPath = GpuLegacyPaths.None,
            Verdict = GpuLegacyVerdicts.Unsupported,
            PciIds = new[] { "8086:0152", "8086:0166" },
            NamePatterns = new[] { "hd graphics 2500", "hd graphics 4000" },
            Reason = "Intel: OpenCL 1.2, Vulkan N/A (офіційно). llama.cpp не має OpenCL LLM-backend, а ggml-vulkan потребує Vulkan 1.2; " +
                     "NOMAD не реалізує OpenCL-обчислень → LLM GPU offload неможливий; CPU-only.",
            Evidence = new[] { SourceIntelApi + " (HD 2500/4000: OpenCL 1.2, Vulkan N/A)", SourceLlamaVulkan }
        },
        new GpuLegacyFamily
        {
            Id = "intel-hd-4200-4600",
            Name = "Intel HD Graphics 4200–4600 / Iris 5100–5200",
            Vendor = "Intel",
            Architecture = "Intel Haswell (Gen 7.5)",
            TargetGroup = "Intel HD 4200–4600 (ТЗ §3.1 — Legacy, пріоритет дослідження)",
            OpenCl = "1.2", Vulkan = "N/A", Cuda = "N/A",
            LlmPath = GpuLegacyPaths.None,
            Verdict = GpuLegacyVerdicts.Unsupported,
            PciIds = new[] { "8086:0412", "8086:0416" },
            NamePatterns = new[]
            {
                "hd graphics 4200", "hd graphics 4400", "hd graphics 4600", "hd graphics 5000",
                "iris graphics 5100", "iris graphics 5200"
            },
            Reason = "Intel: OpenCL 1.2, Vulkan N/A (офіційно; Haswell не отримав Vulkan-драйвера Intel для Windows). " +
                     "ggml-vulkan потребує Vulkan 1.2, CUDA немає, OpenCL LLM-backend у llama.cpp відсутній → LLM GPU offload неможливий; CPU-only. " +
                     "На Linux Mesa ANV може надавати Vulkan для Haswell, але NOMAD це не перевіряв.",
            Evidence = new[]
            {
                SourceIntelApi + " (HD 4200/4400/4600/5000, Iris 5100/5200: OpenCL 1.2, Vulkan N/A)",
                "Реальна перевірка API на цьому ПК (GPU-07): HD 4600, драйвер 20.19.15.4531 — OpenCL 1.2 перелічено, Vulkan ICD пристрій не перелічує (NO_DRIVER)",
                SourceLlamaVulkan
            }
        },
        new GpuLegacyFamily
        {
            Id = "intel-hd-500-630",
            Name = "Intel HD Graphics 500–630 / UHD Graphics 600–630",
            Vendor = "Intel",
            Architecture = "Intel Skylake/Kaby Lake/Coffee Lake (Gen 9/9.5)",
            TargetGroup = "Intel HD 510–630 (ТЗ §3.1 — пріоритет підтримки)",
            OpenCl = "1.2–2.1", Vulkan = "1.3 (нові драйвери)", Cuda = "N/A",
            LlmPath = GpuLegacyPaths.Vulkan,
            Verdict = GpuLegacyVerdicts.Possible,
            PciIds = new[] { "8086:1912", "8086:1916", "8086:5912", "8086:5916", "8086:3E92" },
            NamePatterns = new[]
            {
                "hd graphics 500", "hd graphics 505", "hd graphics 510", "hd graphics 515",
                "hd graphics 520", "hd graphics 530", "hd graphics 610", "hd graphics 615",
                "hd graphics 620", "hd graphics 630", "uhd graphics 600", "uhd graphics 605",
                "uhd graphics 610", "uhd graphics 620", "uhd graphics 630", "uhd graphics p630",
                "iris plus graphics 640", "iris plus graphics 650", "iris plus graphics 655"
            },
            Reason = "Intel: OpenCL 1.2–2.1, Vulkan 1.3 (офіційна таблиця Intel для нових драйверів) — відповідає вимозі ggml-vulkan (Vulkan ≥ 1.2). " +
                     "Очікуваний шлях LLM — Vulkan; у NOMAD на реальному обладнанні цього покоління не тестувалося (статус підтверджується лише виміром, ТЗ §19). " +
                     "Старіші драйвери можуть повідомляти Vulkan < 1.2 — тоді шлях недоступний; пам'ять спільна з RAM.",
            Evidence = new[] { SourceIntelApi + " (HD 500–630, UHD 600–630: OpenCL 1.2–2.1, Vulkan 1.3)", SourceLlamaVulkan }
        },
        new GpuLegacyFamily
        {
            Id = "intel-uhd-710",
            Name = "Intel UHD Graphics 710",
            Vendor = "Intel",
            Architecture = "Intel Alder Lake (Gen 12)",
            TargetGroup = "Intel UHD 710 (ТЗ §3.1 — пріоритет підтримки)",
            OpenCl = "3.0", Vulkan = "1.3", Cuda = "N/A",
            LlmPath = GpuLegacyPaths.Vulkan,
            Verdict = GpuLegacyVerdicts.Possible,
            NamePatterns = new[] { "uhd graphics 710" },
            Reason = "Intel: OpenCL 3.0, Vulkan 1.3 (офіційна таблиця Intel для 12-го покоління) — відповідає ggml-vulkan (Vulkan ≥ 1.2). " +
                     "Очікуваний шлях LLM — Vulkan; у NOMAD не тестувалося. 16 EU та спільна з RAM пам'ять: практична вигода сумнівна — потрібен /gpu benchmark run.",
            Evidence = new[] { SourceIntelApi + " (12th Gen Intel UHD Graphics: OpenCL 3.0, Vulkan 1.3)", SourceLlamaVulkan }
        },
        new GpuLegacyFamily
        {
            Id = "nvidia-gt-440-520",
            Name = "NVIDIA GeForce GT 440 / GT 520",
            Vendor = "NVIDIA",
            Architecture = "NVIDIA Fermi (GF108/GF119), compute 2.1",
            TargetGroup = "NVIDIA GT 440 / GT 520 (ТЗ §3.2 — Legacy)",
            OpenCl = "1.1", Vulkan = "N/A", Cuda = "compute 2.1 (не підтримується)",
            LlmPath = GpuLegacyPaths.None,
            Verdict = GpuLegacyVerdicts.Unsupported,
            NamePatterns = new[] { "geforce gt 440", "geforce gt 520" },
            Reason = "Fermi: Vulkan не підтримується (Vulkan-драйвер NVIDIA починається з Kepler); CUDA compute 2.1 не підтримується сучасними збірками llama.cpp " +
                     "(ggml-cuda — compute ≥ 5.0; Fermi прибрано ще в CUDA 9); OpenCL 1.1 без LLM-runtime. → LLM GPU offload неможливий; CPU-only.",
            Evidence = new[] { SourceCuda, SourceLlamaVulkan }
        },
        new GpuLegacyFamily
        {
            Id = "nvidia-gtx-550-ti",
            Name = "NVIDIA GeForce GTX 550 Ti",
            Vendor = "NVIDIA",
            Architecture = "NVIDIA Fermi (GF116), compute 2.1",
            TargetGroup = "NVIDIA GTX 550 Ti (ТЗ §3.2 — Legacy)",
            OpenCl = "1.1", Vulkan = "N/A", Cuda = "compute 2.1 (не підтримується)",
            LlmPath = GpuLegacyPaths.None,
            Verdict = GpuLegacyVerdicts.Unsupported,
            NamePatterns = new[] { "gtx 550" },
            Reason = "Fermi: Vulkan не підтримується (Vulkan-драйвер NVIDIA починається з Kepler); CUDA compute 2.1 не підтримується сучасними збірками llama.cpp " +
                     "(ggml-cuda — compute ≥ 5.0; Fermi прибрано ще в CUDA 9); OpenCL 1.1 без LLM-runtime. → LLM GPU offload неможливий; CPU-only.",
            Evidence = new[] { SourceCuda, SourceLlamaVulkan }
        },
        new GpuLegacyFamily
        {
            Id = "nvidia-gtx-650",
            Name = "NVIDIA GeForce GTX 650 / 650 Ti",
            Vendor = "NVIDIA",
            Architecture = "NVIDIA Kepler (GK106/GK107), compute 3.0",
            TargetGroup = "NVIDIA GTX 650 / 650 Ti (ТЗ §3.2 — Legacy)",
            OpenCl = "3.0", Vulkan = "1.2 (драйвер 470+)", Cuda = "compute 3.0 (не підтримується сучасними збірками)",
            LlmPath = GpuLegacyPaths.Vulkan,
            Verdict = GpuLegacyVerdicts.Possible,
            NamePatterns = new[] { "gtx 650" },
            Reason = "Kepler: Vulkan 1.2 підтримується драйверами NVIDIA 470+ (перевіряється фактичною перевіркою API) — шлях llama.cpp Vulkan можливий; " +
                     "CUDA compute 3.0 прибрано в CUDA 12, сучасні збірки ggml-cuda його не підтримують. VRAM 1–2 GB → лише частковий offload; у NOMAD не тестувалося.",
            Evidence = new[] { SourceCuda, SourceLlamaVulkan, SourceGpu06 }
        },
        new GpuLegacyFamily
        {
            Id = "nvidia-gtx-750",
            Name = "NVIDIA GeForce GTX 750 / 750 Ti",
            Vendor = "NVIDIA",
            Architecture = "NVIDIA Maxwell (GM107), compute 5.0",
            TargetGroup = "NVIDIA GTX 750 / 750 Ti (ТЗ §3.2 — пріоритет дослідження)",
            OpenCl = "3.0", Vulkan = "1.2/1.3", Cuda = "compute 5.0 (CUDA 12.x; CUDA 13 прибрав Maxwell)",
            LlmPath = GpuLegacyPaths.VulkanCuda,
            Verdict = GpuLegacyVerdicts.Possible,
            PciIds = new[] { "10de:1380", "10de:1381" },
            NamePatterns = new[] { "gtx 750" },
            Reason = "Maxwell: Vulkan 1.2+ і CUDA compute 5.0 (CUDA 12.x; CUDA 13.0 прибрав Maxwell). Обидва шляхи llama.cpp можливі за наявності відповідного runtime; " +
                     "VRAM 1–2 GB → частковий offload. У NOMAD не тестувалося.",
            Evidence = new[] { SourceCuda, SourceLlamaVulkan }
        },
        new GpuLegacyFamily
        {
            Id = "nvidia-gt-710",
            Name = "NVIDIA GeForce GT 710",
            Vendor = "NVIDIA",
            Architecture = "NVIDIA Kepler (GK208), compute 3.5",
            TargetGroup = "NVIDIA GT 710 (ТЗ §3.2 — пріоритет тестування)",
            OpenCl = "3.0", Vulkan = "1.2", Cuda = "compute 3.5 (не підтримується сучасними збірками)",
            LlmPath = GpuLegacyPaths.Vulkan,
            Verdict = GpuLegacyVerdicts.Confirmed,
            PciIds = new[] { "10de:128b" },
            NamePatterns = new[] { "geforce gt 710" },
            Reason = "Підтверджено реальним виміром NOMAD (GPU-06, 2026-12-27): драйвер 475.06, Vulkan 1.2.175, llama.cpp 13368 (windows-vulkan), Qwen3.5-0.8B Q4_K_M — " +
                     "24/24 шари, VRAM 599.8 MB, 5.8 tok/s проти 25.8 tok/s на CPU. GPU повільніший на 77.4% → практичної користі немає, AUTO обирає CPU. " +
                     "CUDA compute 3.5 сучасні збірки не підтримують.",
            Evidence = new[] { SourceGpu06, SourceCuda }
        },
        new GpuLegacyFamily
        {
            Id = "nvidia-gt-1030",
            Name = "NVIDIA GeForce GT 1030",
            Vendor = "NVIDIA",
            Architecture = "NVIDIA Pascal (GP108), compute 6.1",
            TargetGroup = "NVIDIA GT 1030 (ТЗ §3.2 — пріоритет тестування)",
            OpenCl = "3.0", Vulkan = "1.3", Cuda = "compute 6.1 (CUDA 12.x; CUDA 13 прибрав Pascal)",
            LlmPath = GpuLegacyPaths.VulkanCuda,
            Verdict = GpuLegacyVerdicts.Possible,
            PciIds = new[] { "10de:1d01" },
            NamePatterns = new[] { "geforce gt 1030" },
            Reason = "Pascal: Vulkan 1.3 і CUDA compute 6.1 (CUDA 12.x; CUDA 13.0 прибрав Pascal). Шляхи llama.cpp Vulkan/CUDA можливі за наявності runtime; " +
                     "VRAM 2 GB → частковий offload. У NOMAD не тестувалося.",
            Evidence = new[] { SourceCuda, SourceLlamaVulkan }
        }
    };

    public static IReadOnlyList<GpuLegacyFamily> All => Families;

    /// <summary>Пошук сімейства за PCI ID (точний збіг "вендор:пристрій") або назвою пристрою (шаблони з межами слова).</summary>
    public static (GpuLegacyFamily? Family, string MatchedBy) Match(string? pciId, string? name)
    {
        var pci = (pciId ?? "").Trim().ToLowerInvariant();
        if (pci.Length > 0 && pci != GpuDetectionStatuses.Unknown.ToLowerInvariant())
        {
            foreach (var family in Families)
                if (family.PciIds.Contains(pci, StringComparer.OrdinalIgnoreCase))
                    return (family, GpuLegacyCodes.MatchedByPci);
        }

        var normalized = NormalizeName(name);
        if (normalized.Length > 0)
        {
            foreach (var family in Families)
            {
                foreach (var pattern in family.NamePatterns)
                {
                    var regex = @"(?<![0-9a-z])" + Regex.Escape(pattern) + @"(?![0-9a-z])";
                    if (Regex.IsMatch(normalized, regex, RegexOptions.CultureInvariant))
                        return (family, GpuLegacyCodes.MatchedByName);
                }
            }
        }
        return (null, GpuLegacyCodes.NotInCatalog);
    }

    /// <summary>Нормалізація назви пристрою для зіставлення: нижній регістр, без (R)/(TM)/(C) і зайвих пробілів.</summary>
    internal static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var s = name.ToLowerInvariant()
            .Replace("(r)", " ").Replace("(tm)", " ").Replace("(c)", " ")
            .Replace("®", " ").Replace("™", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }

    /// <summary>Чи та сама назва пристрою (нормалізовано): рівність або входження довшої назви в коротшу.</summary>
    internal static bool SameDevice(string? left, string? right)
    {
        var a = NormalizeName(left);
        var b = NormalizeName(right);
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;
        return a.Length >= 6 && b.Length >= 6 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal));
    }
}

/// <summary>Факт перевірки API для конкретного пристрою (GPU-07): перелічено пристрій, версія API, драйвер.</summary>
public sealed record GpuLegacyApiFact
{
    public string Backend { get; init; } = "";
    public string ApiStatus { get; init; } = GpuApiStatuses.Unknown;
    public bool DeviceEnumerated { get; init; }
    public string ApiVersion { get; init; } = GpuDetectionStatuses.Unknown;
    public string DriverVersion { get; init; } = GpuDetectionStatuses.Unknown;
    public string? Note { get; init; }
}

/// <summary>Оцінка одного виявленого пристрою за каталогом GPU-07 і фактичною перевіркою API.</summary>
public sealed record GpuLegacyDeviceAssessment
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public string PciId { get; init; } = GpuDetectionStatuses.Unknown;
    public string FamilyId { get; init; } = "";
    public string FamilyName { get; init; } = "";
    public string MatchedBy { get; init; } = GpuLegacyCodes.NotInCatalog;
    public string CatalogOpenCl { get; init; } = "N/A";
    public string CatalogVulkan { get; init; } = "N/A";
    public string CatalogCuda { get; init; } = "N/A";
    /// <summary>Шлях LLM за фактичною перевіркою API: NONE / VULKAN / CUDA / VULKAN+CUDA.</summary>
    public string LlmPath { get; init; } = GpuLegacyPaths.None;
    public string Verdict { get; init; } = GpuLegacyVerdicts.Unverified;
    public string ReasonCode { get; init; } = "";
    public string Reason { get; init; } = "";
    public bool VulkanMeetsLlama { get; init; }
    public bool CudaMeetsLlama { get; init; }
    public IReadOnlyList<GpuLegacyApiFact> ApiFacts { get; init; } = Array.Empty<GpuLegacyApiFact>();
}

/// <summary>Звіт GPU-07: legacy-підтримка виявлених пристроїв і довідник цільових поколінь.</summary>
public sealed record GpuLegacyReport
{
    public string GeneratedAt { get; init; } = "";
    public string Platform { get; init; } = "";
    public string HardwareSummary { get; init; } = "";
    public bool BackendsChecked { get; init; }
    public IReadOnlyList<string> RuntimeBackends { get; init; } = Array.Empty<string>();
    public IReadOnlyList<GpuLegacyDeviceAssessment> Devices { get; init; } = Array.Empty<GpuLegacyDeviceAssessment>();
    public IReadOnlyList<GpuLegacyFamily> Families { get; init; } = Array.Empty<GpuLegacyFamily>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>
/// GPU-07: чиста оцінка legacy-підтримки. Спирається лише на факти перевірки API (GpuBackendDiscoveryReport)
/// і каталог; без вигаданих характеристик. Вирішальні вимоги llama.cpp: Vulkan ≥ 1.2 для ggml-vulkan,
/// CUDA compute ≥ 5.0 для сучасних збірок ggml-cuda; OpenCL LLM-backend у llama.cpp відсутній.
/// </summary>
public static class GpuLegacyAssessor
{
    public const int MinVulkanMajor = 1, MinVulkanMinor = 2;
    public const int MinCudaComputeMajor = 5;

    public static GpuLegacyReport Assess(GpuHardwareReport hardware, GpuBackendDiscoveryReport? backends,
        IReadOnlyCollection<string>? runtimeBackends = null, Func<DateTimeOffset>? clock = null)
    {
        var runtimes = (runtimeBackends ?? Array.Empty<string>())
            .Where(r => !string.Equals(r, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();

        var devices = new List<GpuLegacyDeviceAssessment>();
        foreach (var d in hardware.Devices)
            devices.Add(AssessDevice(d, backends, runtimes));

        var notes = new List<string>
        {
            "Вердикт описує можливість LLM GPU offload через сумісний GPU-runtime llama.cpp; підтримка конкретного GPU підтверджується лише фактичним тестуванням (ТЗ §19).",
            "Вимоги llama.cpp: Vulkan ≥ 1.2 (ggml-vulkan), CUDA compute ≥ 5.0 (сучасні збірки ggml-cuda); OpenCL LLM-backend відсутній.",
            "NOMAD не встановлює драйверів і не змінює систему; оцінка лише читає дані ОС/API. CPU-only завжди доступний."
        };
        if (backends is null) notes.Add("Перевірка backend не виконувалася — вердикти UNVERIFIED (BACKEND_CHECK_PENDING); виконайте /gpu backends або /gpu legacy.");
        if (hardware.Devices.Count == 0) notes.Add("Графічних адаптерів не виявлено — NOMAD працює у CPU-only режимі.");

        return new GpuLegacyReport
        {
            GeneratedAt = (clock ?? (() => DateTimeOffset.Now))().ToString("O", CultureInfo.InvariantCulture),
            Platform = hardware.Platform,
            HardwareSummary = GpuTexts.Summary(hardware),
            BackendsChecked = backends is not null,
            RuntimeBackends = runtimes,
            Devices = devices,
            Families = GpuLegacyCatalog.All,
            Notes = notes
        };
    }

    private static GpuLegacyDeviceAssessment AssessDevice(GpuDeviceInfo device, GpuBackendDiscoveryReport? backends,
        IReadOnlyCollection<string> runtimes)
    {
        var (family, matchedBy) = GpuLegacyCatalog.Match(device.PciId, device.Name);
        var facts = new List<GpuLegacyApiFact>();
        if (backends is not null)
        {
            foreach (var b in backends.Backends)
            {
                if (string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase)) continue;
                var apiDevice = b.Devices.FirstOrDefault(x => GpuLegacyCatalog.SameDevice(device.Name, x.Name));
                facts.Add(new GpuLegacyApiFact
                {
                    Backend = b.Backend,
                    ApiStatus = b.ApiStatus,
                    DeviceEnumerated = apiDevice is not null,
                    ApiVersion = apiDevice?.ApiVersion ?? GpuDetectionStatuses.Unknown,
                    DriverVersion = apiDevice?.DriverVersion ?? GpuDetectionStatuses.Unknown,
                    Note = apiDevice?.Note
                });
            }
        }

        GpuLegacyApiFact? Fact(string backend) =>
            facts.FirstOrDefault(f => string.Equals(f.Backend, backend, StringComparison.OrdinalIgnoreCase));
        var vk = Fact(GpuBackends.Vulkan);
        var cuda = Fact(GpuBackends.Cuda);
        var vkEnumerated = vk?.DeviceEnumerated == true;
        var cudaEnumerated = cuda?.DeviceEnumerated == true;
        var vkMeets = vkEnumerated && VulkanMeets(vk!.ApiVersion);
        var cudaMeets = cudaEnumerated && CudaMeets(cuda!.ApiVersion);
        var hasVulkanRuntime = runtimes.Contains(GpuBackends.Vulkan, StringComparer.OrdinalIgnoreCase);
        var hasCudaRuntime = runtimes.Contains(GpuBackends.Cuda, StringComparer.OrdinalIgnoreCase);

        string path = vkMeets && cudaMeets ? GpuLegacyPaths.VulkanCuda
            : vkMeets ? GpuLegacyPaths.Vulkan
            : cudaMeets ? GpuLegacyPaths.Cuda
            : GpuLegacyPaths.None;

        string verdict, code, reason;
        if (backends is null)
        {
            verdict = GpuLegacyVerdicts.Unverified;
            code = GpuLegacyCodes.BackendCheckPending;
            reason = "перевірка backend ще не виконувалася (див. /gpu backends); остаточна підтримка не визначена.";
        }
        else if (vkMeets && hasVulkanRuntime)
        {
            if (family?.Verdict == GpuLegacyVerdicts.Confirmed)
            {
                verdict = GpuLegacyVerdicts.Confirmed;
                code = GpuLegacyCodes.VulkanConfirmed;
                reason = family.Reason;
            }
            else
            {
                verdict = GpuLegacyVerdicts.Possible;
                code = GpuLegacyCodes.VulkanPath;
                reason = $"Vulkan {vk!.ApiVersion} відповідає вимозі ggml-vulkan (≥ 1.2), сумісний GPU-runtime знайдено; на цьому пристрої в NOMAD не тестувалося.";
            }
        }
        else if (vkMeets)
        {
            verdict = GpuLegacyVerdicts.NeedsRuntime;
            code = GpuLegacyCodes.RuntimeMissing;
            reason = $"Vulkan {vk!.ApiVersion} ≥ 1.2 доступний, але сумісний GPU-runtime llama.cpp (ggml-vulkan) не знайдено; LLM лишається на CPU.";
        }
        else if (cudaMeets && hasCudaRuntime)
        {
            verdict = GpuLegacyVerdicts.Possible;
            code = GpuLegacyCodes.CudaPath;
            reason = $"CUDA {cuda!.ApiVersion} (compute ≥ 5.0) відповідає вимозі ggml-cuda, сумісний GPU-runtime знайдено; на цьому пристрої в NOMAD не тестувалося.";
        }
        else if (cudaMeets)
        {
            verdict = GpuLegacyVerdicts.NeedsRuntime;
            code = GpuLegacyCodes.RuntimeMissing;
            reason = $"CUDA {cuda!.ApiVersion} (compute ≥ 5.0) доступний, але сумісний GPU-runtime llama.cpp (ggml-cuda) не знайдено; LLM лишається на CPU.";
        }
        else if (vkEnumerated)
        {
            verdict = GpuLegacyVerdicts.Unsupported;
            code = GpuLegacyCodes.VulkanTooOld;
            reason = $"Vulkan {vk!.ApiVersion} < 1.2 — ggml-vulkan вимагає Vulkan 1.2; іншого шляху LLM немає → CPU-only.";
        }
        else if (cudaEnumerated)
        {
            verdict = GpuLegacyVerdicts.Unsupported;
            code = GpuLegacyCodes.CudaTooOld;
            reason = $"CUDA {cuda!.ApiVersion} < compute 5.0 — сучасні збірки ggml-cuda не підтримують цю архітектуру; Vulkan не перелічено → CPU-only.";
        }
        else if (family is not null)
        {
            verdict = GpuLegacyVerdicts.Unsupported;
            code = GpuLegacyCodes.NoLlmPath;
            reason = family.Reason;
        }
        else
        {
            verdict = GpuLegacyVerdicts.Unverified;
            code = GpuLegacyCodes.NotInCatalog;
            reason = "пристрій не входить до цільового переліку GPU-07; жоден GPU backend не перелічує його як обчислювальний — підтримка не підтверджена, CPU-only.";
        }

        return new GpuLegacyDeviceAssessment
        {
            Index = device.Index,
            Name = device.Name,
            PciId = device.PciId,
            FamilyId = family?.Id ?? "",
            FamilyName = family?.Name ?? "",
            MatchedBy = matchedBy,
            CatalogOpenCl = family?.OpenCl ?? "N/A",
            CatalogVulkan = family?.Vulkan ?? "N/A",
            CatalogCuda = family?.Cuda ?? "N/A",
            LlmPath = path,
            Verdict = verdict,
            ReasonCode = code,
            Reason = reason,
            VulkanMeetsLlama = vkMeets,
            CudaMeetsLlama = cudaMeets,
            ApiFacts = facts
        };
    }

    /// <summary>Vulkan ≥ 1.2 (major.minor з рядка на кшталт "1.2.175").</summary>
    public static bool VulkanMeets(string? apiVersion)
    {
        var (major, minor) = ParsePair(apiVersion);
        return major is int ma && minor is int mi && (ma > MinVulkanMajor || (ma == MinVulkanMajor && mi >= MinVulkanMinor));
    }

    /// <summary>CUDA compute ≥ 5.0 (з рядка на кшталт "compute 3.5").</summary>
    public static bool CudaMeets(string? apiVersion)
    {
        var (major, minor) = ParsePair(apiVersion);
        return major is int ma && minor is int mi && (ma > MinCudaComputeMajor || (ma == MinCudaComputeMajor && mi >= 0));
    }

    private static (int? Major, int? Minor) ParsePair(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        var m = Regex.Match(text, @"(\d+)\s*\.\s*(\d+)", RegexOptions.CultureInvariant);
        if (!m.Success) return (null, null);
        return int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var major) &&
               int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minor)
            ? (major, minor) : (null, null);
    }
}
