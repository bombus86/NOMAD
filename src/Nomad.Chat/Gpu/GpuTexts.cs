using System.Globalization;
using Nomad.Core.Configuration;

namespace Nomad.Chat.Gpu;

/// <summary>Тексти NOMAD GPU ENGINE для CLI/WEB/API (uk/ru/en). Лише факти: без вигаданих характеристик.</summary>
public static class GpuTexts
{
    private static string L(string? lang) => ChatLanguages.IsSupported(lang) ? lang! : ChatLanguages.Ukrainian;

    public static string Memory(ulong bytes) =>
        (bytes / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB (" + bytes.ToString(CultureInfo.InvariantCulture) + " B)";

    public static string TypeName(string type, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => type switch
        {
            GpuDeviceTypes.Integrated => "интегрированный",
            GpuDeviceTypes.Discrete => "дискретный",
            _ => "неизвестно"
        },
        ChatLanguages.English => type switch
        {
            GpuDeviceTypes.Integrated => "integrated",
            GpuDeviceTypes.Discrete => "discrete",
            _ => "unknown"
        },
        _ => type switch
        {
            GpuDeviceTypes.Integrated => "інтегрований",
            GpuDeviceTypes.Discrete => "дискретний",
            _ => "невідомо"
        }
    };

    /// <summary>Короткий підсумок для журналу та компонента /status (українською).</summary>
    public static string Summary(GpuHardwareReport report)
    {
        if (report.Devices.Count == 0) return report.DetectionStatus;
        var names = string.Join("; ", report.Devices.Select(d => d.Name));
        return $"{report.DetectionStatus}: {report.Devices.Count} — {names}";
    }

    public static string Info(GpuHardwareReport report, GpuEngineConfig config, string lang)
    {
        var l = L(lang);
        var sb = new System.Text.StringBuilder();
        sb.Append(l switch
        {
            ChatLanguages.Russian => "NOMAD GPU ENGINE — информация об оборудовании (GPU-01)",
            ChatLanguages.English => "NOMAD GPU ENGINE — hardware information (GPU-01)",
            _ => "NOMAD GPU ENGINE — інформація про обладнання (GPU-01)"
        });
        sb.Append('\n').Append('\n');
        sb.Append(l switch { ChatLanguages.Russian => "Платформа", ChatLanguages.English => "Platform", _ => "Платформа" }).Append(": ").Append(report.Platform).Append('\n');
        sb.Append(l switch { ChatLanguages.Russian => "Обнаружение", ChatLanguages.English => "Detection", _ => "Виявлення" })
            .Append(": ").Append(report.DetectionStatus).Append(" — ").Append(DetailText(report, l)).Append('\n');
        sb.Append(l switch { ChatLanguages.Russian => "Источник", ChatLanguages.English => "Source", _ => "Джерело" }).Append(": ").Append(report.Source).Append('\n');
        sb.Append(l switch { ChatLanguages.Russian => "Длительность обнаружения", ChatLanguages.English => "Detection duration", _ => "Тривалість виявлення" })
            .Append(": ").Append(report.DetectionDurationMs.ToString(CultureInfo.InvariantCulture)).Append(l switch { ChatLanguages.English => " ms", _ => " мс" }).Append('\n');

        foreach (var d in report.Devices)
        {
            sb.Append('\n');
            sb.Append('[').Append(d.Index.ToString(CultureInfo.InvariantCulture)).Append("] ").Append(d.Name).Append('\n');
            sb.Append("  ").Append(l switch { ChatLanguages.Russian => "Производитель", ChatLanguages.English => "Vendor", _ => "Виробник" }).Append(": ").Append(d.Vendor).Append('\n');
            sb.Append("  PCI: ").Append(d.PciId).Append(" (").Append(l switch { ChatLanguages.Russian => "вендор", ChatLanguages.English => "vendor", _ => "вендор" })
                .Append(' ').Append(d.VendorId).Append(", ").Append(l switch { ChatLanguages.Russian => "устройство", ChatLanguages.English => "device", _ => "пристрій" })
                .Append(' ').Append(d.DeviceId).Append(")\n");
            sb.Append("  ").Append(l switch { ChatLanguages.Russian => "Тип", ChatLanguages.English => "Type", _ => "Тип" }).Append(": ")
                .Append(d.Type).Append(" (").Append(TypeName(d.Type, l)).Append("; ").Append(l switch { ChatLanguages.Russian => "эвристика", ChatLanguages.English => "heuristic", _ => "евристика" })
                .Append(": ").Append(d.TypeSource).Append(")\n");
            sb.Append("  ").Append(l switch { ChatLanguages.Russian => "Архитектура", ChatLanguages.English => "Architecture", _ => "Архітектура" }).Append(": ")
                .Append(d.Architecture).Append(" (").Append(l switch { ChatLanguages.Russian => "источник", ChatLanguages.English => "source", _ => "джерело" })
                .Append(": ").Append(d.ArchitectureSource).Append(")\n");
            sb.Append("  ").Append(l switch { ChatLanguages.Russian => "Драйвер", ChatLanguages.English => "Driver", _ => "Драйвер" }).Append(": ")
                .Append(d.DriverVersion).Append("; ").Append(l switch { ChatLanguages.Russian => "дата драйвера", ChatLanguages.English => "driver date", _ => "дата драйвера" })
                .Append(": ").Append(d.DriverDate).Append('\n');
            sb.Append("  ").Append(l switch { ChatLanguages.Russian => "Память (заявлено драйвером)", ChatLanguages.English => "Memory (reported by driver)", _ => "Пам'ять (заявлена драйвером)" })
                .Append(": ");
            if (d.ReportedMemoryBytes is ulong mem)
                sb.Append(Memory(mem)).Append(" (").Append(l switch { ChatLanguages.Russian => "источник", ChatLanguages.English => "source", _ => "джерело" }).Append(": ").Append(d.MemorySource).Append(")\n");
            else
                sb.Append("UNKNOWN\n");
            sb.Append("  ").Append(l switch { ChatLanguages.Russian => "Вычислительные возможности", ChatLanguages.English => "Compute capability", _ => "Обчислювальні можливості" })
                .Append(": ").Append(d.ComputeStatus).Append(l switch
                {
                    ChatLanguages.Russian => " (не проверяются; статус поддержки — /gpu backends)",
                    ChatLanguages.English => " (not verified; support status — /gpu backends)",
                    _ => " (не перевіряються; статус підтримки — /gpu backends)"
                }).Append('\n');
            if (!string.IsNullOrEmpty(d.Note))
                sb.Append("  ").Append(l switch { ChatLanguages.Russian => "Примечание", ChatLanguages.English => "Note", _ => "Примітка" }).Append(": ").Append(d.Note).Append('\n');
            sb.Append("  ").Append(l switch { ChatLanguages.Russian => "Запись", ChatLanguages.English => "Record", _ => "Запис" }).Append(": ").Append(d.Source).Append('\n');
        }

        if (report.ApiLibraries.Count > 0)
        {
            sb.Append('\n').Append(l switch
            {
                ChatLanguages.Russian => "API-библиотеки (только наличие файла; не проверка совместимости):",
                ChatLanguages.English => "API libraries (file presence only; not a compatibility check):",
                _ => "API-бібліотеки (лише наявність файлу; не перевірка сумісності):"
            }).Append('\n');
            foreach (var lib in report.ApiLibraries)
                sb.Append("  ").Append(lib.Api).Append(" — ").Append(lib.Library).Append(": ").Append(lib.Status).Append('\n');
        }

        sb.Append('\n');
        sb.Append(l switch { ChatLanguages.Russian => "Режим", ChatLanguages.English => "Mode", _ => "Режим" }).Append(": ")
            .Append(l switch { ChatLanguages.Russian => "настроено", ChatLanguages.English => "configured", _ => "налаштовано" }).Append(' ').Append(config.Mode)
            .Append("; ").Append(l switch { ChatLanguages.Russian => "фактически", ChatLanguages.English => "effective", _ => "фактично" }).Append(' ').Append(GpuModes.Cpu).Append('\n');
        sb.Append(l switch { ChatLanguages.Russian => "Ускорение GPU", ChatLanguages.English => "GPU acceleration", _ => "Прискорення GPU" })
            .Append(": ").Append(GpuAccelerationStatuses.NotImplemented).Append(l switch
            {
                ChatLanguages.Russian => " — в GPU-01–GPU-03 реализованы обнаружение оборудования, проверка backend и режимы выполнения (план, выбор backend, fallback); GPU-04: LLM GPU offload через совместимый GPU-runtime llama.cpp (если он найден и включён gpuEngine.enabled=true); вычисления на GPU недоступны — вычисления выполняются на CPU (CPU-only).",
                ChatLanguages.English => " — GPU-01–GPU-03 implement hardware detection, backend discovery and execution modes (plan, backend selection, fallback); GPU-04: LLM GPU offload via a compatible GPU runtime of llama.cpp (when present and gpuEngine.enabled=true); GPU computation unavailable — computation runs on CPU (CPU-only).",
                _ => " — у GPU-01–GPU-03 реалізовано виявлення обладнання, перевірку backend і режими виконання (план, вибір backend, fallback); GPU-04: LLM GPU offload через сумісний GPU-runtime llama.cpp (якщо його знайдено й gpuEngine.enabled=true); обчислення на GPU недоступні — обчислення виконуються на CPU (CPU-only)."
            }).Append('\n');
        sb.Append(l switch
        {
            ChatLanguages.Russian => "NOMAD продолжает работу в режиме CPU-only; GPU не используется для вычислений.",
            ChatLanguages.English => "NOMAD continues in CPU-only mode; the GPU is not used for computation.",
            _ => "NOMAD працює у CPU-only режимі; GPU не використовується для обчислень."
        });
        return sb.ToString();
    }

    public static string DetailText(GpuHardwareReport report, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => report.DetectionStatus switch
        {
            GpuDetectionStatuses.Detected => $"обнаружено графических адаптеров: {report.Devices.Count}",
            GpuDetectionStatuses.NoGpu => "графические адаптеры не обнаружены; NOMAD работает в CPU-only режиме",
            GpuDetectionStatuses.NotSupported => "платформа не поддерживается реализацией GPU-01 (только Windows)",
            GpuDetectionStatuses.Failed => report.DetectionDetail,
            _ => report.DetectionDetail
        },
        ChatLanguages.English => report.DetectionStatus switch
        {
            GpuDetectionStatuses.Detected => $"graphics adapters detected: {report.Devices.Count}",
            GpuDetectionStatuses.NoGpu => "no graphics adapters detected; NOMAD continues in CPU-only mode",
            GpuDetectionStatuses.NotSupported => "platform is not supported by GPU-01 (Windows only)",
            GpuDetectionStatuses.Failed => report.DetectionDetail,
            _ => report.DetectionDetail
        },
        _ => report.DetectionStatus switch
        {
            GpuDetectionStatuses.Detected => $"виявлено графічних адаптерів: {report.Devices.Count}",
            GpuDetectionStatuses.NoGpu => "графічних адаптерів не виявлено; NOMAD працює у CPU-only режимі",
            GpuDetectionStatuses.NotSupported => "платформа не підтримується реалізацією GPU-01 (лише Windows)",
            GpuDetectionStatuses.Failed => report.DetectionDetail,
            _ => report.DetectionDetail
        }
    };

    public static string Status(GpuEngineStatus status, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new System.Text.StringBuilder();
        sb.Append(T("NOMAD GPU ENGINE — стан (GPU-01–03)", "NOMAD GPU ENGINE — состояние (GPU-01–03)", "NOMAD GPU ENGINE — status (GPU-01–03)")).Append('\n');
        sb.Append("  ").Append(T("Увімкнено", "Включено", "Enabled"))
            .Append(": ").Append(status.Enabled ? "true" : "false").Append('\n');
        sb.Append("  ").Append(T("Режим (конфігурація)", "Режим (конфигурация)", "Mode (configured)"))
            .Append(": ").Append(status.ConfiguredMode).Append('\n');
        sb.Append("  ").Append(T("Фактичний режим", "Фактический режим", "Effective mode"))
            .Append(": ").Append(status.EffectiveMode).Append('\n');
        sb.Append("  ").Append(T("Прискорення GPU", "Ускорение GPU", "GPU acceleration"))
            .Append(": ").Append(status.AccelerationStatus).Append(l switch
            {
                ChatLanguages.Russian when status.AccelerationImplemented => " — GPU-04: LLM GPU offload через совместимый GPU-runtime llama.cpp доступен (детали ниже); остальные GPU-вычисления не реализованы (GPU-08/09).",
                ChatLanguages.English when status.AccelerationImplemented => " — GPU-04: LLM GPU offload via a compatible GPU runtime of llama.cpp is available (details below); other GPU computation is not implemented (GPU-08/09).",
                _ when status.AccelerationImplemented => " — GPU-04: LLM GPU offload через сумісний GPU-runtime llama.cpp доступний (деталі нижче); інші GPU-обчислення не реалізовано (GPU-08/09).",
                _ => ""
            }).Append('\n');
        if (!string.IsNullOrEmpty(status.LlmOffloadSummary))
        {
            sb.Append("  ");
            if (status.LlmOffloadSummary.StartsWith("LLM GPU offload", StringComparison.OrdinalIgnoreCase))
                sb.Append(status.LlmOffloadSummary);
            else
                sb.Append(T("LLM GPU offload", "LLM GPU offload", "LLM GPU offload")).Append(": ").Append(status.LlmOffloadSummary);
            sb.Append('\n');
        }
        sb.Append("  ").Append(T("Обробники виконання", "Обработчики выполнения", "Execution handlers")).Append(": ")
            .Append(string.IsNullOrEmpty(status.GpuHandlers) ? T("не зареєстровано", "не зарегистрировано", "none registered") : status.GpuHandlers).Append('\n');
        sb.Append("  CPU fallback: ").Append(status.CpuFallback ? "true" : "false").Append('\n');
        sb.Append("  ").Append(T("Обладнання", "Оборудование", "Hardware"))
            .Append(": ").Append(Summary(status.Hardware)).Append('\n');
        sb.Append("  ").Append(T("Бібліотеки API", "Библиотеки API", "API libraries")).Append(": ")
            .Append(string.Join(", ", status.Hardware.ApiLibraries.Select(x => $"{x.Api}={x.Status}"))).Append('\n');
        sb.Append("  Backend (").Append(T("запит", "запрос", "requested")).Append("): ")
            .Append(status.PreferredBackend).Append('\n');
        sb.Append("  Backend (").Append(T("вибрано", "выбран", "selected")).Append("): ")
            .Append(status.SelectedBackend).Append('\n');
        if (!string.IsNullOrEmpty(status.BackendSummary))
            sb.Append("  Backend: ").Append(status.BackendSummary).Append('\n');
        if (!string.Equals(status.ConfiguredMode, status.EffectiveMode, StringComparison.OrdinalIgnoreCase))
        {
            sb.Append("  ");
            if (status.EffectiveMode == GpuModes.None)
                sb.Append(T(
                    $"Запитаний режим {status.ConfiguredMode} не застосовано: виконання відхилено ({status.EffectiveModeReasonCode}) — {status.EffectiveModeReason}",
                    $"Запрошенный режим {status.ConfiguredMode} не применён: выполнение отклонено ({status.EffectiveModeReasonCode}) — {status.EffectiveModeReason}",
                    $"Requested mode {status.ConfiguredMode} is not applied: execution rejected ({status.EffectiveModeReasonCode}) — {status.EffectiveModeReason}")).Append('\n');
            else
                sb.Append(T(
                    $"Запитаний режим {status.ConfiguredMode} не застосовано (код {status.EffectiveModeReasonCode}): {status.EffectiveModeReason}",
                    $"Запрошенный режим {status.ConfiguredMode} не применён (код {status.EffectiveModeReasonCode}): {status.EffectiveModeReason}",
                    $"Requested mode {status.ConfiguredMode} is not applied (code {status.EffectiveModeReasonCode}): {status.EffectiveModeReason}")).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    public static string Help(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => """
            NOMAD GPU ENGINE (GPU-01–04 — обнаружение оборудования, проверка backend, режимы выполнения, LLM GPU offload через совместимый GPU-runtime llama.cpp; остальные вычисления на GPU не реализованы):
              /gpu info      отчёт об оборудовании (обнаруженные GPU, драйвер, память)
              /gpu status    состояние модуля: режим, конфигурация, backend, фактический режим
              /gpu detect    повторить обнаружение оборудования и проверку backend
              /gpu backends  доступные backend, проверка API, матрица совместимости
              /gpu mode [cpu|cpu-gpu|gpu|auto]  показать или изменить режим (сохраняется в config/nomad.local.json)
              /gpu exec [операция]  диагностическое выполнение через единый интерфейс (CPU-обработчик; LLM не запускается)
              /gpu report    сохранить отчёт об оборудовании в GPU/Reports/
              /gpu help      эта справка

            По умолчанию режим CPU (CPU-only); GPU — опциональный ускоритель и не влияет на работу NOMAD.
            """,
        ChatLanguages.English => """
            NOMAD GPU ENGINE (GPU-01–04 — hardware detection, backend discovery, execution modes, LLM GPU offload via a compatible GPU runtime of llama.cpp; other GPU computation is not implemented):
              /gpu info      hardware report (detected GPUs, driver, memory)
              /gpu status    module status: mode, configuration, backend, effective mode
              /gpu detect    re-run hardware detection and backend check
              /gpu backends  available backends, API check, compatibility matrix
              /gpu mode [cpu|cpu-gpu|gpu|auto]  show or change the mode (saved to config/nomad.local.json)
              /gpu exec [operation]  diagnostic execution through the unified interface (CPU handler; no LLM is started)
              /gpu report    save the hardware report to GPU/Reports/
              /gpu help      this help

            Default mode is CPU (CPU-only); the GPU is an optional accelerator and does not affect NOMAD operation.
            """,
        _ => """
            NOMAD GPU ENGINE (GPU-01–04 — виявлення обладнання, перевірка backend, режими виконання, LLM GPU offload через сумісний GPU-runtime llama.cpp; інші обчислення на GPU не реалізовано):
              /gpu info      звіт про обладнання (виявлені GPU, драйвер, пам'ять)
              /gpu status    стан модуля: режим, конфігурація, backend, фактичний режим
              /gpu detect    повторити виявлення обладнання та перевірку backend
              /gpu backends  доступні backend, перевірка API, матриця сумісності
              /gpu mode [cpu|cpu-gpu|gpu|auto]  показати або змінити режим (зберігається в config/nomad.local.json)
              /gpu exec [операція]  діагностичне виконання через єдиний інтерфейс (CPU-обробник; LLM не запускається)
              /gpu report    зберегти звіт про обладнання у GPU/Reports/
              /gpu help      ця довідка

            Типово режим CPU (CPU-only); GPU є опціональним прискорювачем і не впливає на роботу NOMAD.
            """
    };

    /// <summary>Стислий підсумок статусів backend (для журналу, /status і рядка підсумку).</summary>
    public static string BackendSummary(GpuBackendDiscoveryReport report) =>
        string.Join(", ", report.Backends.Select(b => b.Backend + "=" + b.SupportStatus));

    public static string BackendsLine(GpuBackendDiscoveryReport report, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Backend: {BackendSummary(report)}; выбран {report.SelectedBackend}.",
        ChatLanguages.English => $"Backend: {BackendSummary(report)}; selected {report.SelectedBackend}.",
        _ => $"Backend: {BackendSummary(report)}; вибрано {report.SelectedBackend}."
    };

    /// <summary>Текст GPU-02: Backend Discovery — backend, перевірка API, матриця сумісності, вибір backend.</summary>
    public static string Backends(GpuBackendDiscoveryReport report, GpuEngineConfig config, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };

        var sb = new System.Text.StringBuilder();
        sb.Append(T("NOMAD GPU ENGINE — backend (GPU-02: Backend Discovery)",
                    "NOMAD GPU ENGINE — backend (GPU-02: Backend Discovery)",
                    "NOMAD GPU ENGINE — backends (GPU-02: Backend Discovery)")).Append("\n\n");
        sb.Append(T("Платформа", "Платформа", "Platform")).Append(": ").Append(report.Platform).Append('\n');
        sb.Append(T("Обладнання", "Оборудование", "Hardware")).Append(": ").Append(report.HardwareSummary).Append('\n');
        sb.Append(T("Тривалість перевірки", "Длительность проверки", "Check duration")).Append(": ")
            .Append(report.DurationMs.ToString(CultureInfo.InvariantCulture)).Append(T(" мс", " мс", " ms")).Append('\n');

        foreach (var b in report.Backends)
        {
            sb.Append('\n');
            sb.Append('[').Append(b.Backend).Append("] ").Append(b.DisplayName).Append(" — ").Append(b.SupportStatus).Append('\n');
            sb.Append("  API: ").Append(b.ApiStatus).Append(T("; бібліотека: ", "; библиотека: ", "; library: "))
                .Append(b.LibraryName).Append(" — ").Append(b.LibraryStatus)
                .Append(b.LibraryVersion is null ? "" : " (" + b.LibraryVersion + ")").Append('\n');
            sb.Append("  ").Append(T("Причина", "Причина", "Reason")).Append(": ").Append(b.Reason).Append('\n');
            if (b.Devices.Count > 0)
            {
                sb.Append("  ").Append(T("Пристрої API", "Устройства API", "API devices")).Append(": ")
                    .Append(b.Devices.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
                foreach (var d in b.Devices)
                {
                    sb.Append("    - ").Append(d.Name).Append(" (").Append(d.DeviceType).Append("); ").Append(d.ApiVersion)
                        .Append("; ").Append(T("драйвер", "драйвер", "driver")).Append(": ").Append(d.DriverVersion)
                        .Append("; ").Append(T("пам'ять", "память", "memory")).Append(": ")
                        .Append(d.MemoryBytes is ulong mem ? Memory(mem) : "UNKNOWN").Append('\n');
                    if (!string.IsNullOrEmpty(d.Note))
                        sb.Append("      ").Append(T("Примітка", "Примечание", "Note")).Append(": ").Append(d.Note).Append('\n');
                }
            }
            if (b.Extensions.Count > 0)
            {
                var shown = b.Extensions.Take(12).ToList();
                sb.Append("  ").Append(T("Розширення API", "Расширения API", "API extensions")).Append(": ")
                    .Append(b.Extensions.Count.ToString(CultureInfo.InvariantCulture)).Append(" — ")
                    .Append(string.Join(", ", shown))
                    .Append(b.Extensions.Count > shown.Count ? " …" : "").Append('\n');
            }
            if (b.Evidence.Count > 0)
            {
                sb.Append("  ").Append(T("Факти", "Факты", "Facts")).Append(":\n");
                foreach (var e in b.Evidence) sb.Append("    - ").Append(e).Append('\n');
            }
            sb.Append("  ").Append(T("Тривалість", "Длительность", "Duration")).Append(": ")
                .Append(b.DurationMs.ToString(CultureInfo.InvariantCulture)).Append(T(" мс", " мс", " ms")).Append('\n');
        }

        sb.Append('\n').Append(T("Матриця сумісності (backend × операція):", "Матрица совместимости (backend × операция):",
            "Compatibility matrix (backend × operation):")).Append('\n');
        foreach (var b in report.Backends)
        {
            var cells = report.Matrix.Entries.Where(e => e.Backend == b.Backend).Select(e => $"{e.Operation}={e.Status}");
            sb.Append("  ").Append(b.Backend.PadRight(6)).Append(": ").Append(string.Join("; ", cells)).Append('\n');
        }

        sb.Append('\n');
        sb.Append("Backend (").Append(T("запит", "запрос", "requested")).Append("): ").Append(report.PreferredBackend).Append('\n');
        sb.Append("Backend (").Append(T("вибрано", "выбран", "selected")).Append("): ").Append(report.SelectedBackend)
            .Append(" — ").Append(report.SelectionReason).Append('\n');
        sb.Append(T("Прискорення GPU", "Ускорение GPU", "GPU acceleration")).Append(": ").Append(report.AccelerationStatus).Append(T(
            " — у GPU-01–GPU-04 реалізовано виявлення обладнання, перевірку backend, режими виконання (план, вибір backend, fallback) і LLM GPU offload через сумісний GPU-runtime llama.cpp (див. /gpu status); інші обчислення на GPU не реалізовано (GPU-08/09).",
            " — в GPU-01–GPU-04 реализованы обнаружение оборудования, проверка backend, режимы выполнения (план, выбор backend, fallback) и LLM GPU offload через совместимый GPU-runtime llama.cpp (см. /gpu status); остальные вычисления на GPU не реализованы (GPU-08/09).",
            " — GPU-01–GPU-04 implement hardware detection, backend discovery, execution modes (plan, backend selection, fallback) and LLM GPU offload via a compatible GPU runtime of llama.cpp (see /gpu status); other GPU computation is not implemented (GPU-08/09).")).Append('\n');
        sb.Append(T("NOMAD працює у CPU-only режимі; GPU не використовується для обчислень.",
                    "NOMAD работает в режиме CPU-only; GPU не используется для вычислений.",
                    "NOMAD continues in CPU-only mode; the GPU is not used for computation."));
        return sb.ToString();
    }

    /// <summary>Текст GPU-03: поточний режим обчислення (команда /gpu mode без аргументу).</summary>
    public static string Mode(GpuEngineStatus status, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new System.Text.StringBuilder();
        sb.Append(T("NOMAD GPU ENGINE — режим обчислення (GPU-03)", "NOMAD GPU ENGINE — режим вычислений (GPU-03)", "NOMAD GPU ENGINE — execution mode (GPU-03)")).Append('\n');
        sb.Append("  ").Append(T("Увімкнено (gpuEngine.enabled)", "Включено (gpuEngine.enabled)", "Enabled (gpuEngine.enabled)"))
            .Append(": ").Append(status.Enabled ? "true" : "false").Append('\n');
        sb.Append("  ").Append(T("Режим (конфігурація)", "Режим (конфигурация)", "Mode (configured)")).Append(": ").Append(status.ConfiguredMode).Append('\n');
        sb.Append("  ").Append(T("Фактичний режим", "Фактический режим", "Effective mode")).Append(": ").Append(status.EffectiveMode).Append('\n');
        if (status.EffectiveModeReasonCode != GpuFallbackCodes.None && !string.IsNullOrEmpty(status.EffectiveModeReason))
            sb.Append("  ").Append(T("Причина", "Причина", "Reason")).Append(": ").Append(status.EffectiveModeReasonCode).Append(" — ").Append(status.EffectiveModeReason).Append('\n');
        sb.Append("  CPU fallback: ").Append(status.CpuFallback ? "true" : "false").Append('\n');
        sb.Append("  Backend (").Append(T("запит", "запрос", "requested")).Append("): ").Append(status.PreferredBackend)
            .Append("; Backend (").Append(T("вибрано", "выбран", "selected")).Append("): ").Append(status.SelectedBackend).Append('\n');
        sb.Append("  ").Append(T("Обробники виконання", "Обработчики выполнения", "Execution handlers")).Append(": ")
            .Append(string.IsNullOrEmpty(status.GpuHandlers) ? T("не зареєстровано", "не зарегистрировано", "none registered") : status.GpuHandlers).Append('\n');
        sb.Append(T("Режими: CPU | CPU-GPU | GPU | AUTO.", "Режимы: CPU | CPU-GPU | GPU | AUTO.", "Modes: CPU | CPU-GPU | GPU | AUTO.")).Append('\n');
        sb.Append(T("Змінити: /gpu mode cpu | cpu-gpu | gpu | auto — зберігається в config/nomad.local.json (gpuEngine.mode).",
                    "Изменить: /gpu mode cpu | cpu-gpu | gpu | auto — сохраняется в config/nomad.local.json (gpuEngine.mode).",
                    "Change: /gpu mode cpu | cpu-gpu | gpu | auto — saved to config/nomad.local.json (gpuEngine.mode).")).Append('\n');
        sb.Append(T("GPU-04: LLM GPU offload виконується через сумісний GPU-runtime llama.cpp (див. /gpu status); інші GPU-операції не реалізовано (GPU-08/09). Режими CPU-GPU/GPU/AUTO повертаються на CPU (fallback) або відхиляються, якщо cpuFallback=false.",
                    "GPU-04: LLM GPU offload выполняется через совместимый GPU-runtime llama.cpp (см. /gpu status); другие GPU-операции не реализованы (GPU-08/09). Режимы CPU-GPU/GPU/AUTO возвращаются на CPU (fallback) или отклоняются, если cpuFallback=false.",
                    "GPU-04: LLM GPU offload runs via a compatible GPU runtime of llama.cpp (see /gpu status); other GPU operations are not implemented (GPU-08/09). CPU-GPU/GPU/AUTO fall back to CPU or are rejected when cpuFallback=false."));
        return sb.ToString();
    }

    /// <summary>Текст GPU-03: результат явної зміни режиму (/gpu mode ...).</summary>
    public static string ModeChanged(GpuModeChangeResult result, GpuEngineStatus status, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new System.Text.StringBuilder();
        sb.Append(T($"Режим GPU ENGINE змінено: {result.PreviousMode} → {result.Mode}.",
                    $"Режим GPU ENGINE изменён: {result.PreviousMode} → {result.Mode}.",
                    $"GPU ENGINE mode changed: {result.PreviousMode} → {result.Mode}.")).Append('\n');
        if (result.Persisted)
            sb.Append(T($"Збережено: {result.PersistPath} (gpuEngine.mode).",
                        $"Сохранено: {result.PersistPath} (gpuEngine.mode).",
                        $"Saved: {result.PersistPath} (gpuEngine.mode).")).Append('\n');
        else
            sb.Append(T($"Не збережено: {result.PersistError}",
                        $"Не сохранено: {result.PersistError}",
                        $"Not saved: {result.PersistError}")).Append('\n');
        sb.Append(T("Фактичний режим", "Фактический режим", "Effective mode")).Append(": ").Append(status.EffectiveMode);
        if (status.EffectiveModeReasonCode != GpuFallbackCodes.None && !string.IsNullOrEmpty(status.EffectiveModeReason))
            sb.Append(" — ").Append(status.EffectiveModeReasonCode).Append(": ").Append(status.EffectiveModeReason);
        sb.Append('\n');
        if (!status.Enabled && !string.Equals(result.Mode, GpuModes.Cpu, StringComparison.OrdinalIgnoreCase))
            sb.Append(T("Увага: gpuEngine.enabled=false — GPU ENGINE вимкнено; режим не застосовується. Щоб увімкнути GPU ENGINE, встановіть gpuEngine.enabled=true у config/nomad.local.json (вручну; NOMAD не змінює цей параметр самостійно).",
                        "Внимание: gpuEngine.enabled=false — GPU ENGINE отключён; режим не применяется. Чтобы включить GPU ENGINE, установите gpuEngine.enabled=true в config/nomad.local.json (вручную; NOMAD не меняет этот параметр самостоятельно).",
                        "Note: gpuEngine.enabled=false — GPU ENGINE is disabled; the mode is not applied. To enable GPU ENGINE, set gpuEngine.enabled=true in config/nomad.local.json manually (NOMAD never changes this parameter itself).")).Append('\n');
        if (status.EffectiveMode == GpuModes.None)
            sb.Append(T("Виконання відхилятиметься планом; щоб дозволити повернення на CPU, встановіть gpuEngine.cpuFallback=true.",
                        "Выполнение будет отклоняться планом; чтобы разрешить возврат на CPU, установите gpuEngine.cpuFallback=true.",
                        "Execution will be rejected by the plan; set gpuEngine.cpuFallback=true to allow returning to CPU.")).Append('\n');
        else if (result.Mode is GpuModes.CpuGpu or GpuModes.Gpu && status.EffectiveMode == GpuModes.Cpu)
            sb.Append(T("GPU-шлях недоступний — обчислення виконуються на CPU (fallback); деталі: /gpu backends.",
                        "GPU-путь недоступен — вычисления выполняются на CPU (fallback); детали: /gpu backends.",
                        "The GPU path is unavailable — computation runs on CPU (fallback); details: /gpu backends.")).Append('\n');
        return sb.ToString().TrimEnd('\n');
    }

    public static string ModeUsage(string? value, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Неизвестный режим: '{value}'. Допустимо: CPU, CPU-GPU, GPU, AUTO.\nПример: /gpu mode cpu-gpu",
        ChatLanguages.English => $"Unknown mode: '{value}'. Allowed: CPU, CPU-GPU, GPU, AUTO.\nExample: /gpu mode cpu-gpu",
        _ => $"Невідомий режим: '{value}'. Дозволено: CPU, CPU-GPU, GPU, AUTO.\nПриклад: /gpu mode cpu-gpu"
    };

    public static string ExecUsage(string? value, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Неизвестная операция: '{value}'. Допустимо: LLM_INFERENCE, EMBEDDINGS, VECTOR_SEARCH, IMAGE_PROCESSING, AUDIO_PROCESSING, MATH.\nПример: /gpu exec llm",
        ChatLanguages.English => $"Unknown operation: '{value}'. Allowed: LLM_INFERENCE, EMBEDDINGS, VECTOR_SEARCH, IMAGE_PROCESSING, AUDIO_PROCESSING, MATH.\nExample: /gpu exec llm",
        _ => $"Невідома операція: '{value}'. Дозволено: LLM_INFERENCE, EMBEDDINGS, VECTOR_SEARCH, IMAGE_PROCESSING, AUDIO_PROCESSING, MATH.\nПриклад: /gpu exec llm"
    };

    /// <summary>Текст GPU-03: результат виконання операції через єдиний інтерфейс (/gpu exec).</summary>
    public static string Execution(GpuExecutionResult result, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var p = result.Plan;
        var sb = new System.Text.StringBuilder();
        sb.Append(T("NOMAD GPU ENGINE — виконання операції (GPU-03)", "NOMAD GPU ENGINE — выполнение операции (GPU-03)", "NOMAD GPU ENGINE — operation execution (GPU-03)")).Append('\n');
        sb.Append("  ").Append(T("Статус", "Статус", "Status")).Append(": ").Append(result.Status).Append('\n');
        sb.Append("  ").Append(T("Операція", "Операция", "Operation")).Append(": ").Append(p.Operation).Append('\n');
        sb.Append("  ").Append(T("Режим (запит)", "Режим (запрос)", "Mode (requested)")).Append(": ").Append(p.RequestedMode)
            .Append("; ").Append(T("режим (фактичний)", "режим (фактический)", "mode (effective)")).Append(": ").Append(p.EffectiveMode).Append('\n');
        sb.Append("  Backend (").Append(T("вибрано", "выбран", "selected")).Append("): ").Append(p.SelectedBackend)
            .Append("; Backend (").Append(T("використано", "использован", "used")).Append("): ").Append(result.BackendUsed).Append('\n');
        sb.Append("  ").Append(T("Пристрій", "Устройство", "Device")).Append(": ").Append(p.SelectedDevice).Append('\n');
        sb.Append("  ").Append(T("Параметри запуску", "Параметры запуска", "Launch parameters")).Append(": ")
            .Append(string.Join("; ", p.Launch.Parameters.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"))).Append('\n');
        sb.Append("  Fallback: ").Append(result.FallbackUsed ? T("так", "да", "yes") : T("ні", "нет", "no"))
            .Append(" (").Append(T("код", "код", "code")).Append(": ").Append(p.FallbackReasonCode).Append(')').Append('\n');
        if (!string.IsNullOrEmpty(result.FallbackReason))
            sb.Append("  ").Append(T("Причина fallback", "Причина fallback", "Fallback reason")).Append(": ").Append(result.FallbackReason).Append('\n');
        sb.Append("  ").Append(T("Спроби", "Попытки", "Attempts")).Append(": ").Append(result.Attempts.ToString(CultureInfo.InvariantCulture))
            .Append("; ").Append(T("тривалість", "длительность", "duration")).Append(": ").Append(result.DurationMs.ToString(CultureInfo.InvariantCulture))
            .Append(T(" мс", " мс", " ms")).Append('\n');
        if (!string.IsNullOrEmpty(result.Error))
            sb.Append("  ").Append(T("Помилка", "Ошибка", "Error")).Append(": ").Append(result.Error).Append('\n');
        if (!string.IsNullOrEmpty(result.Output))
            sb.Append("  ").Append(T("Результат", "Результат", "Output")).Append(": ").Append(result.Output).Append('\n');
        if (p.Diagnostics.Count > 0)
        {
            sb.Append("  ").Append(T("Діагностика", "Диагностика", "Diagnostics")).Append(":\n");
            foreach (var d in p.Diagnostics) sb.Append("    - ").Append(d).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    public static string ReportSaved(string? relativePath, string lang) => relativePath is null
        ? L(lang) switch
        {
            ChatLanguages.Russian => "Не удалось определить корень NOMAD для сохранения отчёта.",
            ChatLanguages.English => "Could not determine the NOMAD root to save the report.",
            _ => "Не вдалося визначити корінь NOMAD для збереження звіту."
        }
        : L(lang) switch
        {
            ChatLanguages.Russian => $"Отчёт об оборудовании сохранён: {relativePath}",
            ChatLanguages.English => $"Hardware report saved: {relativePath}",
            _ => $"Звіт про обладнання збережено: {relativePath}"
        };

    public static string Error(string lang, string detail) => L(lang) switch
    {
        ChatLanguages.Russian => $"Не удалось выполнить команду GPU ENGINE ({detail}). NOMAD продолжает работу в CPU-only режиме.",
        ChatLanguages.English => $"GPU ENGINE command failed ({detail}). NOMAD continues in CPU-only mode.",
        _ => $"Не вдалося виконати команду GPU ENGINE ({detail}). NOMAD продовжує роботу у CPU-only режимі."
    };
}
