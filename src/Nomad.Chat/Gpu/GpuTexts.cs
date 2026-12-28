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

    public static string Info(GpuHardwareReport report, GpuEngineConfig config, string lang, GpuEngineStatus? status = null)
    {
        var l = L(lang);
        var effectiveMode = status?.EffectiveMode ?? GpuModes.Cpu;
        var accelerationStatus = status?.AccelerationStatus ?? GpuAccelerationStatuses.NotImplemented;
        var accelerationImplemented = status?.AccelerationImplemented ?? false;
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
            .Append("; ").Append(l switch { ChatLanguages.Russian => "фактически", ChatLanguages.English => "effective", _ => "фактично" }).Append(' ').Append(effectiveMode).Append('\n');
        sb.Append(l switch { ChatLanguages.Russian => "Ускорение GPU", ChatLanguages.English => "GPU acceleration", _ => "Прискорення GPU" })
            .Append(": ").Append(accelerationStatus).Append(l switch
            {
                ChatLanguages.Russian when accelerationImplemented => " — GPU-04: LLM GPU offload через совместимый GPU-runtime llama.cpp доступен (детали: /gpu status); GPU-05: benchmark (запуск вручную: /gpu benchmark run); GPU-06: адаптивный планировщик AUTO (/gpu scheduler); GPU-07: справочник legacy-поддержки (/gpu legacy); GPU-08: Knowledge & Vector Computing — embeddings/индексация через GPU-runtime llama.cpp, векторный поиск/сравнение на CPU (/gpu knowledge); GPU-09: Image & Audio Computing — оценка готовности (изображения/OCR/аудио/ASR/видео не реализованы; /gpu media); GPU-10: финальная стабилизация (совместимость, переносимость, контроль ошибок, CPU-only, fallback; новых GPU-вычислений нет); другие GPU-вычисления не реализованы.",
                ChatLanguages.English when accelerationImplemented => " — GPU-04: LLM GPU offload via a compatible GPU runtime of llama.cpp is available (details: /gpu status); GPU-05: benchmark (manual run: /gpu benchmark run); GPU-06: adaptive AUTO scheduler (/gpu scheduler); GPU-07: legacy support reference (/gpu legacy); GPU-08: Knowledge & Vector Computing — embeddings/indexing via a GPU runtime of llama.cpp, vector search/comparison on CPU (/gpu knowledge); GPU-09: Image & Audio Computing — readiness assessment (images/OCR/audio/ASR/video are not implemented; /gpu media); GPU-10: final stabilization (compatibility, portability, error control, CPU-only, fallback; no new GPU computation); other GPU computation is not implemented.",
                ChatLanguages.Russian => " — в GPU-01–GPU-10 реализованы обнаружение оборудования, проверка backend, режимы выполнения (план, выбор backend, fallback), LLM GPU offload через совместимый GPU-runtime llama.cpp (если он найден и включён gpuEngine.enabled=true), benchmark (только вручную: /gpu benchmark run), адаптивный планировщик AUTO (/gpu scheduler), справочник legacy-поддержки (/gpu legacy), Knowledge & Vector Computing (embeddings/индексация через GPU-runtime llama.cpp, векторный поиск/сравнение на CPU; /gpu knowledge), оценка Image & Audio Computing (медиа-операции не реализованы; /gpu media) и финальная стабилизация GPU-10 (совместимость, переносимость, контроль ошибок, CPU-only, fallback; новых GPU-вычислений нет); вычисления на GPU недоступны — вычисления выполняются на CPU (CPU-only).",
                ChatLanguages.English => " — GPU-01–GPU-10 implement hardware detection, backend discovery, execution modes (plan, backend selection, fallback), LLM GPU offload via a compatible GPU runtime of llama.cpp (when present and gpuEngine.enabled=true), benchmark (manual only: /gpu benchmark run), an adaptive AUTO scheduler (/gpu scheduler), a legacy support reference (/gpu legacy), Knowledge & Vector Computing (embeddings/indexing via a GPU runtime of llama.cpp, vector search/comparison on CPU; /gpu knowledge), an Image & Audio Computing assessment (media operations are not implemented; /gpu media) and GPU-10 final stabilization (compatibility, portability, error control, CPU-only, fallback; no new GPU computation); GPU computation unavailable — computation runs on CPU (CPU-only).",
                _ => " — у GPU-01–GPU-10 реалізовано виявлення обладнання, перевірку backend і режими виконання (план, вибір backend, fallback), LLM GPU offload через сумісний GPU-runtime llama.cpp (якщо його знайдено й gpuEngine.enabled=true), benchmark (лише вручну: /gpu benchmark run), адаптивний планувальник AUTO (/gpu scheduler), довідник legacy-підтримки (/gpu legacy), Knowledge & Vector Computing (embeddings/індексація через GPU-runtime llama.cpp, векторний пошук/порівняння на CPU; /gpu knowledge), оцінку Image & Audio Computing (медіа-операції не реалізовано; /gpu media) та фінальну стабілізацію GPU-10 (сумісність, переносимість, контроль помилок, CPU-only, fallback; нових GPU-обчислень немає); обчислення на GPU недоступні — обчислення виконуються на CPU (CPU-only)."
            }).Append('\n');
        if (string.Equals(effectiveMode, GpuModes.Cpu, StringComparison.OrdinalIgnoreCase))
            sb.Append(l switch
            {
                ChatLanguages.Russian => "NOMAD продолжает работу в режиме CPU-only; GPU не используется для вычислений.",
                ChatLanguages.English => "NOMAD continues in CPU-only mode; the GPU is not used for computation.",
                _ => "NOMAD працює у CPU-only режимі; GPU не використовується для обчислень."
            });
        else
            sb.Append(l switch
            {
                ChatLanguages.Russian => "Фактический режим: " + effectiveMode + " (детали: /gpu status).",
                ChatLanguages.English => "Effective mode: " + effectiveMode + " (details: /gpu status).",
                _ => "Фактичний режим: " + effectiveMode + " (деталі: /gpu status)."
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
        sb.Append(T("NOMAD GPU ENGINE — стан (GPU-01–10)", "NOMAD GPU ENGINE — состояние (GPU-01–10)", "NOMAD GPU ENGINE — status (GPU-01–10)")).Append('\n');
        sb.Append("  ").Append(T("Увімкнено", "Включено", "Enabled"))
            .Append(": ").Append(status.Enabled ? "true" : "false").Append('\n');
        sb.Append("  ").Append(T("Режим (конфігурація)", "Режим (конфигурация)", "Mode (configured)"))
            .Append(": ").Append(status.ConfiguredMode).Append('\n');
        sb.Append("  ").Append(T("Фактичний режим", "Фактический режим", "Effective mode"))
            .Append(": ").Append(status.EffectiveMode).Append('\n');
        if (!string.IsNullOrEmpty(status.RecommendedMode))
            sb.Append("  ").Append(T("Рекомендований режим (benchmark)", "Рекомендуемый режим (benchmark)", "Recommended mode (benchmark)"))
                .Append(": ").Append(status.RecommendedMode).Append('\n');
        sb.Append("  ").Append(T("Прискорення GPU", "Ускорение GPU", "GPU acceleration"))
            .Append(": ").Append(status.AccelerationStatus).Append(l switch
            {
                ChatLanguages.Russian when status.AccelerationImplemented => " — GPU-04: LLM GPU offload через совместимый GPU-runtime llama.cpp доступен; GPU-08: embeddings и индексация — через тот же runtime (детали ниже); GPU-09: медиа-операции (изображения, OCR, аудио, ASR, видео) не реализованы (оценка: /gpu media); GPU-10: финальная стабилизация (совместимость, переносимость, контроль ошибок, CPU-only, fallback; новых GPU-вычислений нет); другие GPU-вычисления не реализованы.",
                ChatLanguages.English when status.AccelerationImplemented => " — GPU-04: LLM GPU offload via a compatible GPU runtime of llama.cpp is available; GPU-08: embeddings and indexing use the same runtime (details below); GPU-09: media operations (images, OCR, audio, ASR, video) are not implemented (assessment: /gpu media); GPU-10: final stabilization (compatibility, portability, error control, CPU-only, fallback; no new GPU computation); other GPU computation is not implemented.",
                _ when status.AccelerationImplemented => " — GPU-04: LLM GPU offload через сумісний GPU-runtime llama.cpp доступний; GPU-08: embeddings та індексація — через той самий runtime (деталі нижче); GPU-09: медіа-операції (зображення, OCR, аудіо, ASR, відео) не реалізовано (оцінка: /gpu media); GPU-10: фінальна стабілізація (сумісність, переносимість, контроль помилок, CPU-only, fallback; нових GPU-обчислень немає); інші GPU-обчислення не реалізовано.",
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
        if (!string.IsNullOrEmpty(status.BenchmarkSummary))
            sb.Append("  ").Append(status.BenchmarkSummary).Append('\n');
        if (!string.IsNullOrEmpty(status.SchedulerSummary))
            sb.Append("  ").Append(status.SchedulerSummary).Append('\n');
        if (!string.IsNullOrEmpty(status.KnowledgeSummary))
            sb.Append("  ").Append(status.KnowledgeSummary).Append('\n');
        if (!string.IsNullOrEmpty(status.MediaSummary))
            sb.Append("  ").Append(status.MediaSummary).Append('\n');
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
            NOMAD GPU ENGINE (GPU-01–10 — обнаружение оборудования, проверка backend, режимы выполнения, LLM GPU offload через совместимый GPU-runtime llama.cpp, benchmark, адаптивный планировщик AUTO, справочник legacy-поддержки, Knowledge & Vector Computing: embeddings и индексация; векторный поиск/сравнение — на CPU; Image & Audio Computing: оценка готовности медиа-операций; вычисления на GPU для медиа не реализованы):
              /gpu info      отчёт об оборудовании (обнаруженные GPU, драйвер, память)
              /gpu status    состояние модуля: режим, конфигурация, backend, фактический режим, benchmark, планировщик
              /gpu detect    повторить обнаружение оборудования и проверку backend
              /gpu backends  доступные backend, проверка API, матрица совместимости
              /gpu legacy [report]  оценка legacy-поддержки (GPU-07): каталог целевых поколений и вердикт для обнаруженных GPU; report — сохранить JSON в GPU/Reports/
              /gpu knowledge [report]  Knowledge & Vector Computing (GPU-08): план GPU для embeddings/индексации и состояние векторного поиска; report — сохранить JSON в GPU/Reports/
              /gpu media [report]  Image & Audio Computing (GPU-09): оценка готовности обработки изображений, OCR, аудио, ASR и видео (медиа-движки не подключены); report — сохранить JSON в GPU/Reports/
              /gpu mode [cpu|cpu-gpu|gpu|auto]  показать или изменить режим (сохраняется в config/nomad.local.json)
              /gpu exec [операция]  диагностическое выполнение через единый интерфейс (CPU-обработчик; LLM не запускается)
              /gpu benchmark [run] [модель]  последний benchmark или запуск сравнения CPU/CPU-GPU (вручную; отчёт GPU/Benchmarks/, профиль GPU/Profiles/)
              /gpu scheduler [модель]  решение адаптивного планировщика AUTO для модели (режим, причина, профиль, план GPU-04) без запуска
              /gpu report    сохранить отчёт об оборудовании в GPU/Reports/
              /gpu help      эта справка

            По умолчанию режим CPU (CPU-only); GPU — опциональный ускоритель и не влияет на работу NOMAD. Benchmark не запускается автоматически при старте.
            AUTO выбирает CPU-GPU только при актуальном профиле benchmark этой модели и выигрыше не ниже gpuEngine.autoMinGainPercent; иначе — CPU.
            Legacy-поддержка (GPU-07): вердикт CONFIRMED выставляется только по реальному измерению; иначе POSSIBLE / NEEDS_RUNTIME / UNSUPPORTED / UNVERIFIED.
            GPU-08: embeddings и индексация базы знаний используют GPU только в режиме CPU-GPU/GPU и при совместимом GPU-runtime llama.cpp; иначе — CPU. Векторный поиск и сравнение векторов — всегда на CPU.
            GPU-09: медиа-операции (изображения, OCR, аудио, ASR, видео) в NOMAD не реализованы: медиа-движки не подключены (ADVANCED-01E — PLANNED), GPU-обработчики не зарегистрированы; вердикт NOT_IMPLEMENTED. Оценка не выполняет вычислений и не устанавливает движки; NOMAD работает в CPU-only без этих операций.
            GPU-10: финальная стабилизация GPU ENGINE — проверка совместимости, переносимости, контроля ошибок, CPU-only и fallback; новых GPU-вычислений не добавляет, конфигурацию владельца не меняет.
            """,
        ChatLanguages.English => """
            NOMAD GPU ENGINE (GPU-01–10 — hardware detection, backend discovery, execution modes, LLM GPU offload via a compatible GPU runtime of llama.cpp, benchmark, adaptive AUTO scheduler, legacy support reference, Knowledge & Vector Computing: embeddings and indexing; vector search/comparison run on CPU; Image & Audio Computing: media operation readiness assessment; GPU media computation is not implemented):
              /gpu info      hardware report (detected GPUs, driver, memory)
              /gpu status    module status: mode, configuration, backend, effective mode, benchmark, scheduler
              /gpu detect    re-run hardware detection and backend check
              /gpu backends  available backends, API check, compatibility matrix
              /gpu legacy [report]  legacy support assessment (GPU-07): target generation catalog and verdict for detected GPUs; report — save JSON to GPU/Reports/
              /gpu knowledge [report]  Knowledge & Vector Computing (GPU-08): GPU plan for embeddings/indexing and vector search state; report — save JSON to GPU/Reports/
              /gpu media [report]  Image & Audio Computing (GPU-09): readiness assessment for image processing, OCR, audio, ASR and video (no media engines are connected); report — save JSON to GPU/Reports/
              /gpu mode [cpu|cpu-gpu|gpu|auto]  show or change the mode (saved to config/nomad.local.json)
              /gpu exec [operation]  diagnostic execution through the unified interface (CPU handler; no LLM is started)
              /gpu benchmark [run] [model]  last benchmark or run CPU/CPU-GPU comparison (manual; report GPU/Benchmarks/, profile GPU/Profiles/)
              /gpu scheduler [model]  adaptive AUTO scheduler decision for a model (mode, reason, profile, GPU-04 plan) without launching
              /gpu report    save the hardware report to GPU/Reports/
              /gpu help      this help

            Default mode is CPU (CPU-only); the GPU is an optional accelerator and does not affect NOMAD operation. Benchmark never runs automatically at startup.
            AUTO selects CPU-GPU only with an up-to-date benchmark profile of the same model and a gain of at least gpuEngine.autoMinGainPercent; otherwise CPU.
            Legacy support (GPU-07): CONFIRMED is given only from a real measurement; otherwise POSSIBLE / NEEDS_RUNTIME / UNSUPPORTED / UNVERIFIED.
            GPU-08: embeddings and knowledge base indexing use the GPU only in CPU-GPU/GPU mode with a compatible GPU runtime of llama.cpp; otherwise CPU. Vector search and vector comparison always run on CPU.
            GPU-09: media operations (images, OCR, audio, ASR, video) are not implemented in NOMAD: no media engines are connected (ADVANCED-01E — PLANNED), no GPU handlers are registered; verdict NOT_IMPLEMENTED. The assessment performs no computation and installs nothing; NOMAD runs CPU-only without these operations.
            GPU-10: final GPU ENGINE stabilization — verification of compatibility, portability, error control, CPU-only and fallback; adds no new GPU computation and never changes the owner's configuration.
            """,
        _ => """
            NOMAD GPU ENGINE (GPU-01–10 — виявлення обладнання, перевірка backend, режими виконання, LLM GPU offload через сумісний GPU-runtime llama.cpp, benchmark, адаптивний планувальник AUTO, довідник legacy-підтримки, Knowledge & Vector Computing: embeddings та індексація; векторний пошук/порівняння — на CPU; Image & Audio Computing: оцінка готовності медіа-операцій; обчислення на GPU для медіа не реалізовано):
              /gpu info      звіт про обладнання (виявлені GPU, драйвер, пам'ять)
              /gpu status    стан модуля: режим, конфігурація, backend, фактичний режим, benchmark, планувальник
              /gpu detect    повторити виявлення обладнання та перевірку backend
              /gpu backends  доступні backend, перевірка API, матриця сумісності
              /gpu legacy [report]  оцінка legacy-підтримки (GPU-07): каталог цільових поколінь і вердикт для виявлених GPU; report — зберегти JSON у GPU/Reports/
              /gpu knowledge [report]  Knowledge & Vector Computing (GPU-08): план GPU для embeddings/індексації та стан векторного пошуку; report — зберегти JSON у GPU/Reports/
              /gpu media [report]  Image & Audio Computing (GPU-09): оцінка готовності обробки зображень, OCR, аудіо, ASR і відео (медіа-рушії не підключено); report — зберегти JSON у GPU/Reports/
              /gpu mode [cpu|cpu-gpu|gpu|auto]  показати або змінити режим (зберігається в config/nomad.local.json)
              /gpu exec [операція]  діагностичне виконання через єдиний інтерфейс (CPU-обробник; LLM не запускається)
              /gpu benchmark [run] [модель]  останній benchmark або запуск порівняння CPU/CPU-GPU (вручну; звіт GPU/Benchmarks/, профіль GPU/Profiles/)
              /gpu scheduler [модель]  рішення адаптивного планувальника AUTO для моделі (режим, причина, профіль, план GPU-04) без запуску
              /gpu report    зберегти звіт про обладнання у GPU/Reports/
              /gpu help      ця довідка

            Типово режим CPU (CPU-only); GPU є опціональним прискорювачем і не впливає на роботу NOMAD. Benchmark ніколи не запускається автоматично при старті.
            AUTO обирає CPU-GPU лише за актуального профілю benchmark цієї моделі та виграшу не нижче gpuEngine.autoMinGainPercent; інакше — CPU.
            Legacy-підтримка (GPU-07): вердикт CONFIRMED виставляється лише за реальним виміром; інакше POSSIBLE / NEEDS_RUNTIME / UNSUPPORTED / UNVERIFIED.
            GPU-08: embeddings та індексація бази знань використовують GPU лише в режимі CPU-GPU/GPU і за наявності сумісного GPU-runtime llama.cpp; інакше — CPU. Векторний пошук і порівняння векторів — завжди на CPU.
            GPU-09: медіа-операції (зображення, OCR, аудіо, ASR, відео) у NOMAD не реалізовано: медіа-рушії не підключено (ADVANCED-01E — PLANNED), GPU-обробники не зареєстровано; вердикт NOT_IMPLEMENTED. Оцінка не виконує обчислень і нічого не встановлює; NOMAD працює у CPU-only без цих операцій.
            GPU-10: фінальна стабілізація GPU ENGINE — перевірка сумісності, переносимості, контролю помилок, CPU-only і fallback; нових GPU-обчислень не додає, конфігурацію власника не змінює.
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
            " — у GPU-01–GPU-10 реалізовано виявлення обладнання, перевірку backend, режими виконання (план, вибір backend, fallback), LLM GPU offload через сумісний GPU-runtime llama.cpp, benchmark, адаптивний планувальник AUTO, довідник legacy-підтримки, Knowledge & Vector Computing (embeddings/індексація через GPU-runtime llama.cpp, векторний пошук/порівняння на CPU; /gpu knowledge), оцінку Image & Audio Computing (медіа-операції не реалізовано; /gpu media) та фінальну стабілізацію GPU-10 (перевірка сумісності, переносимості, контролю помилок, CPU-only, fallback; нових GPU-обчислень немає); інші обчислення на GPU не реалізовано (див. /gpu status, /gpu benchmark, /gpu scheduler, /gpu legacy, /gpu knowledge, /gpu media).",
            " — в GPU-01–GPU-10 реализованы обнаружение оборудования, проверка backend, режимы выполнения (план, выбор backend, fallback), LLM GPU offload через совместимый GPU-runtime llama.cpp, benchmark, адаптивный планировщик AUTO, справочник legacy-поддержки, Knowledge & Vector Computing (embeddings/индексация через GPU-runtime llama.cpp, векторный поиск/сравнение на CPU; /gpu knowledge), оценка Image & Audio Computing (медиа-операции не реализованы; /gpu media) и финальная стабилизация GPU-10 (совместимость, переносимость, контроль ошибок, CPU-only, fallback; новых GPU-вычислений нет); остальные вычисления на GPU не реализованы (см. /gpu status, /gpu benchmark, /gpu scheduler, /gpu legacy, /gpu knowledge, /gpu media).",
            " — GPU-01–GPU-10 implement hardware detection, backend discovery, execution modes (plan, backend selection, fallback), LLM GPU offload via a compatible GPU runtime of llama.cpp, benchmark, an adaptive AUTO scheduler, a legacy support reference, Knowledge & Vector Computing (embeddings/indexing via a GPU runtime of llama.cpp, vector search/comparison on CPU; /gpu knowledge), an Image & Audio Computing assessment (media operations are not implemented; /gpu media) and GPU-10 final stabilization (compatibility, portability, error control, CPU-only, fallback; no new GPU computation); other GPU computation is not implemented (see /gpu status, /gpu benchmark, /gpu scheduler, /gpu legacy, /gpu knowledge, /gpu media).")).Append('\n');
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
        sb.Append(T("GPU-04: LLM GPU offload виконується через сумісний GPU-runtime llama.cpp (див. /gpu status); GPU-08: Knowledge & Vector Computing — embeddings/індексація через GPU-runtime llama.cpp, векторний пошук/порівняння на CPU (/gpu knowledge); GPU-09: Image & Audio Computing — медіа-операції (зображення/OCR/аудіо/ASR/відео) не реалізовано, лише оцінка готовності (/gpu media); GPU-10: фінальна стабілізація (сумісність, переносимість, контроль помилок, CPU-only, fallback; нових GPU-обчислень немає); інші GPU-операції не реалізовано. Режими CPU-GPU/GPU повертаються на CPU (fallback) або відхиляються, якщо cpuFallback=false.",
                    "GPU-04: LLM GPU offload выполняется через совместимый GPU-runtime llama.cpp (см. /gpu status); GPU-08: Knowledge & Vector Computing — embeddings/индексация через GPU-runtime llama.cpp, векторный поиск/сравнение на CPU (/gpu knowledge); GPU-09: Image & Audio Computing — медиа-операции (изображения/OCR/аудио/ASR/видео) не реализованы, только оценка готовности (/gpu media); GPU-10: финальная стабилизация (совместимость, переносимость, контроль ошибок, CPU-only, fallback; новых GPU-вычислений нет); другие GPU-операции не реализованы. Режимы CPU-GPU/GPU возвращаются на CPU (fallback) или отклоняются, если cpuFallback=false.",
                    "GPU-04: LLM GPU offload runs via a compatible GPU runtime of llama.cpp (see /gpu status); GPU-08: Knowledge & Vector Computing — embeddings/indexing via a GPU runtime of llama.cpp, vector search/comparison on CPU (/gpu knowledge); GPU-09: Image & Audio Computing — media operations (images/OCR/audio/ASR/video) are not implemented, readiness assessment only (/gpu media); GPU-10: final stabilization (compatibility, portability, error control, CPU-only, fallback; no new GPU computation); other GPU operations are not implemented. CPU-GPU/GPU fall back to CPU or are rejected when cpuFallback=false.")).Append('\n');
        sb.Append(T("GPU-06: режим AUTO обирає режим автоматично за профілем benchmark конкретної моделі (рекомендація, виграш не нижче gpuEngine.autoMinGainPercent, актуальність) і доступністю GPU-шляху; перегляд рішення: /gpu scheduler [модель].",
                    "GPU-06: режим AUTO выбирает режим автоматически по профилю benchmark конкретной модели (рекомендация, выигрыш не ниже gpuEngine.autoMinGainPercent, актуальность) и доступности GPU-пути; просмотр решения: /gpu scheduler [модель].",
                    "GPU-06: AUTO selects the mode automatically from the benchmark profile of the specific model (recommendation, gain at least gpuEngine.autoMinGainPercent, freshness) and GPU path availability; inspect the decision: /gpu scheduler [model]."));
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

    // ==================== GPU-05: Hardware Benchmark ====================

    private static string Num(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private static string TokPerSecond(double value) => Num(value, "0.0") + " tok/s";

    private static string BytesText(long bytes) =>
        bytes <= 0 ? "UNKNOWN" : Num(bytes / 1048576d, "0.0") + " MB (" + bytes.ToString(CultureInfo.InvariantCulture) + " B)";

    private static string VramText(GpuBenchmarkMeasurement m, string lang, string t) => m.VramStatus switch
    {
        "NOT_APPLICABLE" => t,
        "MEASURED" when m.VramBytes is ulong v => BytesText((long)Math.Min(v, long.MaxValue)),
        _ => "UNKNOWN"
    };

    /// <summary>Текст GPU-05: стан збереженого профілю benchmark (/gpu benchmark без аргументів).</summary>
    public static string BenchmarkView(GpuBenchmarkView view, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new System.Text.StringBuilder();
        sb.Append(T("NOMAD GPU ENGINE — benchmark (GPU-05)", "NOMAD GPU ENGINE — benchmark (GPU-05)", "NOMAD GPU ENGINE — benchmark (GPU-05)")).Append('\n');
        if (!view.HasProfile || view.Profile is null)
        {
            sb.Append("  ").Append(T("Стан", "Статус", "Status")).Append(": ")
                .Append(T("benchmark ще не виконувався.", "benchmark ещё не выполнялся.", "benchmark has not been run yet.")).Append('\n');
            sb.Append("  ").Append(T("Запуск", "Запуск", "Run")).Append(": /gpu benchmark run [")
                .Append(T("модель", "модель", "model")).Append("]\n");
            return sb.ToString().TrimEnd('\n');
        }
        var p = view.Profile;
        sb.Append("  ").Append(T("Останній benchmark", "Последний benchmark", "Last benchmark")).Append(": ").Append(p.CreatedAt).Append('\n');
        sb.Append("  ").Append(T("Модель", "Модель", "Model")).Append(": ").Append(p.ModelName)
            .Append(" (").Append(p.Quantization).Append(", ").Append(T("контекст", "контекст", "context")).Append(' ')
            .Append(p.ContextSize.ToString(CultureInfo.InvariantCulture)).Append(", ").Append(T("потоки", "потоки", "threads")).Append(' ')
            .Append(p.Threads.ToString(CultureInfo.InvariantCulture)).Append(")\n");
        sb.Append("  CPU: ").Append(p.CpuName).Append('\n');
        sb.Append("  GPU: ").Append(p.GpuName).Append(" (").Append(T("драйвер", "драйвер", "driver")).Append(": ").Append(p.GpuDriver).Append(")\n");
        sb.Append("  Backend: ").Append(p.Backend).Append("; llama.cpp: ").Append(p.EngineVersion).Append('\n');
        sb.Append("  ").Append(T("Рекомендований режим", "Рекомендуемый режим", "Recommended mode")).Append(": ").Append(p.RecommendedMode)
            .Append(" — ").Append(p.RecommendationReason).Append('\n');
        sb.Append("  CPU: ").Append(p.CpuGenerationTokensPerSecond is double c ? TokPerSecond(c) : "н/д").Append("; CPU-GPU: ")
            .Append(p.CpuGpuStatus == GpuBenchmarkStatuses.Pass && p.CpuGpuGenerationTokensPerSecond is double g
                ? TokPerSecond(g)
                : (string.IsNullOrEmpty(p.CpuGpuStatus) ? "н/д" : p.CpuGpuStatus)).Append('\n');
        if (view.Stale)
            sb.Append("  ").Append(T("Профіль", "Профиль", "Profile")).Append(": ")
                .Append(T("ЗАСТАРІЛИЙ", "УСТАРЕЛ", "STALE")).Append(" (").Append(T("змінено", "изменено", "changed")).Append(": ")
                .Append(string.Join(", ", view.ChangedComponents)).Append(") — ").Append(T("повторіть", "повторите", "re-run")).Append(" /gpu benchmark run\n");
        else
            sb.Append("  ").Append(T("Профіль", "Профиль", "Profile")).Append(": ").Append(T("актуальний", "актуален", "up to date")).Append('\n');
        sb.Append("  ").Append(T("Ключ профілю", "Ключ профиля", "Profile key")).Append(": ")
            .Append(p.Key.Length > 16 ? p.Key[..16] : p.Key).Append('\n');
        if (!string.IsNullOrEmpty(p.ReportFile))
            sb.Append("  ").Append(T("Звіт", "Отчёт", "Report")).Append(": ").Append(p.ReportFile).Append('\n');
        sb.Append("  ").Append(T("Повторити", "Повторить", "Re-run")).Append(": /gpu benchmark run [")
            .Append(T("модель", "модель", "model")).Append("]\n");
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>Текст GPU-05: детальний звіт виконаного benchmark (формат ТЗ §9.3 + усі виміряні метрики).</summary>
    public static string BenchmarkReport(GpuBenchmarkReport report, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new System.Text.StringBuilder();
        sb.Append("NOMAD GPU BENCHMARK").Append("\n\n");
        if (!string.IsNullOrEmpty(report.ModelName))
            sb.Append(T("Модель", "Модель", "Model")).Append(": ").Append(report.ModelName).Append(" (").Append(report.Quantization).Append(")\n");
        if (!string.IsNullOrEmpty(report.ModelFile))
            sb.Append(T("Файл", "Файл", "File")).Append(": ").Append(report.ModelFile).Append('\n');
        sb.Append("CPU: ").Append(report.CpuName).Append('\n');
        sb.Append("GPU: ").Append(report.GpuName).Append(" (").Append(T("драйвер", "драйвер", "driver")).Append(": ").Append(report.GpuDriver).Append(")\n");
        sb.Append(T("Рушій", "Движок", "Runtime")).Append(": llama.cpp ").Append(report.EngineVersion).Append('\n');
        if (report.ContextSize > 0)
            sb.Append(T("Параметри", "Параметры", "Parameters")).Append(": ").Append(T("контекст", "контекст", "context")).Append(' ')
                .Append(report.ContextSize.ToString(CultureInfo.InvariantCulture)).Append("; ").Append(T("потоки", "потоки", "threads")).Append(' ')
                .Append(report.Threads.ToString(CultureInfo.InvariantCulture)).Append("; backend ").Append(report.Backend).Append('\n');
        sb.Append(T("Статус", "Статус", "Status")).Append(": ").Append(report.Status)
            .Append("; ").Append(T("тривалість", "длительность", "duration")).Append(' ').Append(Num(report.DurationMs, "0")).Append(" ms\n");

        foreach (var m in report.Measurements)
        {
            sb.Append('\n').Append(m.Mode).Append(":\n");
            sb.Append("  ").Append(T("Статус", "Статус", "Status")).Append(": ").Append(m.Status);
            if (!string.IsNullOrEmpty(m.ReasonCode) && m.ReasonCode != "NONE") sb.Append(" (").Append(m.ReasonCode).Append(')');
            sb.Append('\n');
            if (!string.IsNullOrEmpty(m.Reason))
                sb.Append("  ").Append(T("Причина", "Причина", "Reason")).Append(": ").Append(m.Reason).Append('\n');
            if (m.Status == GpuBenchmarkStatuses.Pass)
            {
                sb.Append("  Backend: ").Append(m.Backend).Append("; ").Append(T("пристрій", "устройство", "device")).Append(": ").Append(m.Device)
                    .Append("; gpuLayers: ").Append(m.GpuLayers.ToString(CultureInfo.InvariantCulture));
                if (m.TotalLayers is int total) sb.Append('/').Append(total.ToString(CultureInfo.InvariantCulture));
                sb.Append("; kvCache: ").Append(m.KvCacheType).Append('\n');
                sb.Append("  ").Append(T("Завантаження", "Загрузка", "Load")).Append(": ").Append(Num(m.LoadTimeMs, "0")).Append(" ms\n");
                sb.Append("  ").Append(T("Час до першого токена", "Время до первого токена", "Time to first token")).Append(": ")
                    .Append(Num(m.TimeToFirstTokenMs, "0")).Append(" ms\n");
                sb.Append("  ").Append(T("Обробка промпту", "Обработка промпта", "Prompt processing")).Append(": ")
                    .Append(m.PromptTokens.ToString(CultureInfo.InvariantCulture)).Append(" tok, ").Append(TokPerSecond(m.PromptTokensPerSecond)).Append('\n');
                sb.Append("  ").Append(T("Генерація", "Генерация", "Generation")).Append(": ")
                    .Append(TokPerSecond(m.GenerationTokensPerSecond)).Append(" (").Append(m.GeneratedTokens.ToString(CultureInfo.InvariantCulture))
                    .Append(" tok)\n");
                sb.Append("  RAM: ").Append(T("робочий набір", "рабочий набор", "working set")).Append(' ').Append(BytesText(m.WorkingSetBytes))
                    .Append("; ").Append(T("пік", "пик", "peak")).Append(' ').Append(BytesText(m.PeakWorkingSetBytes)).Append('\n');
                sb.Append("  VRAM: ").Append(VramText(m, l, T("не застосовується (CPU-only)", "не применяется (CPU-only)", "not applicable (CPU-only)"))).Append('\n');
                sb.Append("  ").Append(T("Стабільність", "Стабильность", "Stability")).Append(": ").Append(m.Stability)
                    .Append(" (").Append(m.RunsCompleted.ToString(CultureInfo.InvariantCulture)).Append('/')
                    .Append(m.RunsRequested.ToString(CultureInfo.InvariantCulture)).Append(" ").Append(T("прогонів", "прогонов", "runs")).Append(")\n");
            }
            foreach (var n in m.Notes.Take(3))
                sb.Append("  - ").Append(n).Append('\n');
        }

        sb.Append('\n').Append(T("Результат", "Результат", "Result")).Append(":\n");
        sb.Append("  ").Append(T("Рекомендований режим", "Рекомендуемый режим", "Recommended mode")).Append(": ").Append(report.RecommendedMode).Append('\n');
        if (!string.IsNullOrEmpty(report.RecommendationReason))
            sb.Append("  ").Append(T("Причина", "Причина", "Reason")).Append(": ").Append(report.RecommendationReason).Append('\n');
        if (!string.IsNullOrEmpty(report.ProfileKey))
        {
            var keyShort = report.ProfileKey.Length > 16 ? report.ProfileKey[..16] : report.ProfileKey;
            sb.Append("  ").Append(T("Профіль", "Профиль", "Profile")).Append(": ").Append(keyShort)
                .Append(report.Status is GpuBenchmarkStatuses.Pass or GpuBenchmarkStatuses.Partial ? " (GPU/Profiles/benchmark-" + report.ProfileKey + ".json)" : "")
                .Append('\n');
        }
        if (!string.IsNullOrEmpty(report.ReportFile))
            sb.Append("  ").Append(T("Звіт", "Отчёт", "Report")).Append(": ").Append(report.ReportFile).Append('\n');
        foreach (var n in report.Notes)
            sb.Append("  - ").Append(n).Append('\n');
        return sb.ToString().TrimEnd('\n');
    }

    public static string BenchmarkUsage(string? value, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Неизвестная подкоманда benchmark: '{value}'. Используйте: /gpu benchmark | /gpu benchmark run [модель]",
        ChatLanguages.English => $"Unknown benchmark subcommand: '{value}'. Use: /gpu benchmark | /gpu benchmark run [model]",
        _ => $"Невідома підкоманда benchmark: '{value}'. Використовуйте: /gpu benchmark | /gpu benchmark run [модель]"
    };

    // ==================== GPU-06: Adaptive GPU Scheduler ====================

    /// <summary>Текст GPU-06: рішення адаптивного планувальника для конкретної моделі (/gpu scheduler [модель]).</summary>
    public static string Scheduler(GpuSchedulerReport report, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var d = report.Decision;
        var p = report.Plan;
        var sb = new System.Text.StringBuilder();
        sb.Append(T("NOMAD GPU ENGINE — планувальник (GPU-06: Adaptive GPU Scheduler)",
                    "NOMAD GPU ENGINE — планировщик (GPU-06: Adaptive GPU Scheduler)",
                    "NOMAD GPU ENGINE — scheduler (GPU-06: Adaptive GPU Scheduler)")).Append('\n');
        sb.Append("  ").Append(T("Режим (конфігурація)", "Режим (конфигурация)", "Mode (configured)")).Append(": ").Append(report.RequestedMode).Append('\n');
        sb.Append("  GPU ENGINE: ").Append(report.Enabled ? T("увімкнено", "включён", "enabled") : T("вимкнено (gpuEngine.enabled=false)", "отключён (gpuEngine.enabled=false)", "disabled (gpuEngine.enabled=false)")).Append('\n');
        sb.Append("  ").Append(T("Поріг вигоди (gpuEngine.autoMinGainPercent)", "Порог выигрыша (gpuEngine.autoMinGainPercent)", "Gain threshold (gpuEngine.autoMinGainPercent)"))
            .Append(": ").Append(Num(report.MinGainPercent, "0.#")).Append("%\n");
        if (string.IsNullOrEmpty(report.ModelName) && string.IsNullOrEmpty(report.ModelFile))
            sb.Append("  ").Append(T("Модель", "Модель", "Model")).Append(": ").Append(T("не визначено (див. примітки)", "не определена (см. примечания)", "not determined (see notes)")).Append('\n');
        else
            sb.Append("  ").Append(T("Модель", "Модель", "Model")).Append(": ").Append(report.ModelName)
                .Append(" (").Append(string.IsNullOrEmpty(report.ModelFile) ? "UNKNOWN" : report.ModelFile)
                .Append("; ").Append(string.IsNullOrEmpty(report.Quantization) ? "UNKNOWN" : report.Quantization)
                .Append("; ").Append(T("контекст", "контекст", "context")).Append(' ').Append(report.ContextSize.ToString(CultureInfo.InvariantCulture))
                .Append("; ").Append(T("потоки", "потоки", "threads")).Append(' ').Append(report.Threads.ToString(CultureInfo.InvariantCulture)).Append(")\n");
        sb.Append("  ").Append(T("Рішення", "Решение", "Decision")).Append(": ")
            .Append(d.Adaptive
                ? $"{d.RequestedMode} → {d.SelectedMode} ({d.ReasonCode})"
                : $"{d.SelectedMode} ({d.ReasonCode})").Append('\n');
        sb.Append("  ").Append(T("Причина", "Причина", "Reason")).Append(": ").Append(d.Reason).Append('\n');
        if (!string.IsNullOrEmpty(d.ProfileKey))
        {
            var keyShort = d.ProfileKey.Length > 16 ? d.ProfileKey[..16] : d.ProfileKey;
            sb.Append("  ").Append(T("Профіль", "Профиль", "Profile")).Append(": ").Append(keyShort)
                .Append(" — ").Append(d.ProfileModel)
                .Append(" (").Append(string.IsNullOrEmpty(d.ProfileQuantization) ? "UNKNOWN" : d.ProfileQuantization)
                .Append(d.ProfileContextSize is int pc ? $", {T("контекст", "контекст", "context")} {pc}" : "")
                .Append("); ").Append(T("рекомендація", "рекомендация", "recommendation")).Append(": ").Append(string.IsNullOrEmpty(d.RecommendedMode) ? "UNKNOWN" : d.RecommendedMode).Append('\n');
            sb.Append("  ").Append(T("Виміряно", "Измерено", "Measured")).Append(": CPU ")
                .Append(d.CpuTokensPerSecond is > 0 ? TokPerSecond(d.CpuTokensPerSecond.Value) : "н/д")
                .Append("; CPU-GPU ").Append(d.CpuGpuTokensPerSecond is > 0 ? TokPerSecond(d.CpuGpuTokensPerSecond.Value) : "н/д")
                .Append("; ").Append(T("виграш", "выигрыш", "gain")).Append(": ")
                .Append(d.GainPercent is double g ? "+" + Num(g, "0.0") + "%" : "н/д").Append('\n');
        }
        sb.Append("  ").Append(T("План GPU-04", "План GPU-04", "GPU-04 plan")).Append(": ")
            .Append(T("режим", "режим", "mode")).Append(' ').Append(p.Mode)
            .Append(" (").Append(T("запит", "запрос", "requested")).Append(' ').Append(p.RequestedMode).Append("); backend ").Append(p.Backend)
            .Append("; ").Append(T("пристрій", "устройство", "device")).Append(' ').Append(p.Device)
            .Append("; gpuLayers ").Append(p.GpuLayers.ToString(CultureInfo.InvariantCulture))
            .Append(p.TotalLayers is int tl ? "/" + tl.ToString(CultureInfo.InvariantCulture) : "")
            .Append("; kvCache ").Append(p.KvCacheType)
            .Append("; ").Append(T("запуск", "запуск", "runnable")).Append(": ").Append(p.Runnable ? "true" : "false")
            .Append("; fallback: ").Append(p.FallbackUsed ? T("так", "да", "yes") : T("ні", "нет", "no"))
            .Append(" (").Append(p.FallbackReasonCode).Append(")\n");
        if (p.FallbackUsed && !string.IsNullOrEmpty(p.FallbackReason))
            sb.Append("  ").Append(T("Причина fallback", "Причина fallback", "Fallback reason")).Append(": ").Append(p.FallbackReason).Append('\n');
        if (report.Notes.Count > 0 || d.Notes.Count > 0)
        {
            sb.Append("  ").Append(T("Примітки", "Примечания", "Notes")).Append(":\n");
            foreach (var n in report.Notes) sb.Append("    - ").Append(n).Append('\n');
            foreach (var n in d.Notes) sb.Append("    - ").Append(n).Append('\n');
        }
        sb.Append("  ").Append(T("Запуск benchmark", "Запуск benchmark", "Run benchmark")).Append(": /gpu benchmark run [")
            .Append(T("модель", "модель", "model")).Append("]\n");
        return sb.ToString().TrimEnd('\n');
    }

    public static string SchedulerUsage(string? value, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Не удалось определить модель для планировщика: '{value}'. Используйте: /gpu scheduler [модель]",
        ChatLanguages.English => $"Could not resolve the model for the scheduler: '{value}'. Use: /gpu scheduler [model]",
        _ => $"Не вдалося визначити модель для планувальника: '{value}'. Використовуйте: /gpu scheduler [модель]"
    };

    // ==================== GPU-07: Legacy GPU Support ====================

    /// <summary>Стислий підсумок GPU-07 для журналу й system_events (українською).</summary>
    public static string LegacySummary(GpuLegacyReport report)
    {
        if (report.Devices.Count == 0) return "пристроїв не виявлено; CPU-only";
        var parts = report.Devices.Select(d =>
            $"{d.Name} → {d.Verdict}" + (string.IsNullOrEmpty(d.ReasonCode) ? "" : $" ({d.ReasonCode})"));
        var runtimes = report.RuntimeBackends.Count == 0 ? "немає" : string.Join("/", report.RuntimeBackends);
        return $"{string.Join("; ", parts)}; GPU-runtime llama.cpp: {runtimes}";
    }

    /// <summary>Текст GPU-07: legacy-підтримка виявлених пристроїв і довідник цільових поколінь (/gpu legacy).</summary>
    public static string Legacy(GpuLegacyReport report, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new System.Text.StringBuilder();
        sb.Append(T("NOMAD GPU ENGINE — legacy GPU support (GPU-07)",
                    "NOMAD GPU ENGINE — legacy GPU support (GPU-07)",
                    "NOMAD GPU ENGINE — legacy GPU support (GPU-07)")).Append('\n');
        sb.Append(T("Платформа", "Платформа", "Platform")).Append(": ").Append(report.Platform).Append('\n');
        sb.Append(T("Обладнання", "Оборудование", "Hardware")).Append(": ").Append(report.HardwareSummary).Append('\n');
        sb.Append(T("Перевірка backend", "Проверка backend", "Backend check")).Append(": ")
            .Append(report.BackendsChecked ? T("виконано", "выполнена", "done") : T("не виконувалася (див. /gpu backends)", "не выполнялась (см. /gpu backends)", "not performed (see /gpu backends)")).Append('\n');
        sb.Append(T("GPU-runtime llama.cpp", "GPU-runtime llama.cpp", "GPU runtime of llama.cpp")).Append(": ")
            .Append(report.RuntimeBackends.Count == 0
                ? T("сумісний runtime не знайдено", "совместимый runtime не найден", "no compatible runtime found")
                : string.Join(", ", report.RuntimeBackends)).Append('\n');

        if (report.Devices.Count == 0)
        {
            sb.Append('\n').Append(T("Виявлених графічних пристроїв немає — NOMAD працює у CPU-only режимі.",
                                     "Обнаруженных графических устройств нет — NOMAD работает в режиме CPU-only.",
                                     "No graphics devices detected — NOMAD runs in CPU-only mode.")).Append('\n');
        }

        foreach (var d in report.Devices)
        {
            sb.Append('\n');
            sb.Append('[').Append(d.Index.ToString(CultureInfo.InvariantCulture)).Append("] ").Append(d.Name)
                .Append(" (").Append(d.PciId).Append(")\n");
            if (string.IsNullOrEmpty(d.FamilyName))
                sb.Append("  ").Append(T("Сімейство", "Семейство", "Family")).Append(": ")
                    .Append(T("немає в каталозі GPU-07", "нет в каталоге GPU-07", "not in the GPU-07 catalog")).Append('\n');
            else
                sb.Append("  ").Append(T("Сімейство (каталог GPU-07)", "Семейство (каталог GPU-07)", "Family (GPU-07 catalog)")).Append(": ")
                    .Append(d.FamilyName).Append(" — ").Append(T("збіг", "совпадение", "matched by")).Append(": ").Append(d.MatchedBy).Append('\n');
            sb.Append("  ").Append(T("API за каталогом", "API по каталогу", "Catalog APIs")).Append(": OpenCL ").Append(d.CatalogOpenCl)
                .Append("; Vulkan ").Append(d.CatalogVulkan).Append("; CUDA ").Append(d.CatalogCuda).Append('\n');
            if (d.ApiFacts.Count > 0)
            {
                sb.Append("  ").Append(T("Перевірка API", "Проверка API", "API check")).Append(": ")
                    .Append(string.Join("; ", d.ApiFacts.Select(f =>
                        $"{f.Backend}={f.ApiStatus}" + (f.DeviceEnumerated ? $" ({f.ApiVersion})" : "")))).Append('\n');
            }
            sb.Append("  ").Append(T("Шлях LLM", "Путь LLM", "LLM path")).Append(": ").Append(d.LlmPath)
                .Append("; Vulkan ≥ 1.2: ").Append(d.VulkanMeetsLlama ? T("так", "да", "yes") : T("ні", "нет", "no"))
                .Append("; CUDA ≥ 5.0: ").Append(d.CudaMeetsLlama ? T("так", "да", "yes") : T("ні", "нет", "no")).Append('\n');
            sb.Append("  ").Append(T("Вердикт", "Вердикт", "Verdict")).Append(": ").Append(d.Verdict)
                .Append(" (").Append(d.ReasonCode).Append(") — ").Append(d.Reason).Append('\n');
            sb.Append("  ").Append(T("Рекомендація", "Рекомендация", "Recommendation")).Append(": ")
                .Append(d.Verdict is GpuLegacyVerdicts.Confirmed or GpuLegacyVerdicts.Possible
                    ? T("GPU-шлях можливий; перевірте /gpu scheduler [модель] і /gpu benchmark run — рішення ухвалює benchmark.",
                        "GPU-путь возможен; проверьте /gpu scheduler [модель] и /gpu benchmark run — решение принимает benchmark.",
                        "GPU path is possible; check /gpu scheduler [model] and /gpu benchmark run — the benchmark decides.")
                    : T("CPU-only; GPU не дає підтвердженої користі для LLM.", "CPU-only; GPU не даёт подтверждённой пользы для LLM.",
                        "CPU-only; the GPU provides no confirmed benefit for LLM.")).Append('\n');
        }

        sb.Append('\n').Append(T("Цільові покоління GPU-07 (ТЗ §17):", "Целевые поколения GPU-07 (ТЗ §17):", "GPU-07 target generations (spec §17):")).Append('\n');
        foreach (var f in report.Families)
        {
            sb.Append("  ").Append(f.Name).Append(" — ").Append(f.Architecture).Append('\n');
            sb.Append("    API: OpenCL ").Append(f.OpenCl).Append("; Vulkan ").Append(f.Vulkan).Append("; CUDA ").Append(f.Cuda)
                .Append("; ").Append(T("шлях LLM", "путь LLM", "LLM path")).Append(": ").Append(f.LlmPath)
                .Append("; ").Append(T("вердикт", "вердикт", "verdict")).Append(": ").Append(f.Verdict).Append('\n');
            sb.Append("    ").Append(f.Reason).Append('\n');
        }

        if (report.Notes.Count > 0)
        {
            sb.Append('\n').Append(T("Примітки", "Примечания", "Notes")).Append(":\n");
            foreach (var n in report.Notes) sb.Append("  - ").Append(n).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    public static string LegacyUsage(string? value, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Неизвестный аргумент legacy: '{value}'. Используйте: /gpu legacy | /gpu legacy report",
        ChatLanguages.English => $"Unknown legacy argument: '{value}'. Use: /gpu legacy | /gpu legacy report",
        _ => $"Невідомий аргумент legacy: '{value}'. Використовуйте: /gpu legacy | /gpu legacy report"
    };

    public static string LegacyReportSaved(string relativePath, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Отчёт legacy-поддержки сохранён: {relativePath}",
        ChatLanguages.English => $"Legacy support report saved: {relativePath}",
        _ => $"Звіт legacy-підтримки збережено: {relativePath}"
    };

    // ==================== GPU-08: Knowledge & Vector Computing ====================

    /// <summary>Стислий підсумок GPU-08 для журналу й system_events (українською).</summary>
    public static string KnowledgeSummary(GpuKnowledgeReport report)
    {
        var plan = report.EmbeddingPlan;
        var planText = plan is null
            ? "немає embedding-моделі"
            : plan.Mode + (plan.GpuLayers > 0 ? $" ({plan.Backend}, {plan.GpuLayers} шарів)" : "") +
              (plan.FallbackUsed ? $" [fallback {plan.FallbackReasonCode}]" : "");
        var vector = report.Operations.FirstOrDefault(o => o.Operation == GpuOperations.VectorSearch);
        var vectorText = vector is null
            ? "CPU"
            : vector.PlannedMode + (string.Equals(vector.FallbackReasonCode, "NONE", StringComparison.OrdinalIgnoreCase) ? "" : $" [{vector.FallbackReasonCode}]");
        var runtimes = report.RuntimeBackends.Count == 0 ? "немає" : string.Join("/", report.RuntimeBackends);
        return $"EMBEDDINGS: {planText}; фактично {report.EmbeddingActualMode}; VECTOR_SEARCH: {vectorText}; GPU-runtime llama.cpp: {runtimes}";
    }

    /// <summary>Текст GPU-08: Knowledge &amp; Vector Computing (/gpu knowledge).</summary>
    public static string Knowledge(GpuKnowledgeReport report, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new System.Text.StringBuilder();
        sb.Append(T("NOMAD GPU ENGINE — Knowledge & Vector Computing (GPU-08)",
                    "NOMAD GPU ENGINE — Knowledge & Vector Computing (GPU-08)",
                    "NOMAD GPU ENGINE — Knowledge & Vector Computing (GPU-08)")).Append('\n');
        sb.Append(T("Обладнання", "Оборудование", "Hardware")).Append(": ").Append(report.HardwareSummary).Append('\n');
        sb.Append(T("Перевірка backend", "Проверка backend", "Backend check")).Append(": ")
            .Append(report.BackendsChecked
                ? T("виконано", "выполнена", "done")
                : T("не виконувалася (див. /gpu backends)", "не выполнялась (см. /gpu backends)", "not performed (see /gpu backends)")).Append('\n');
        if (!string.IsNullOrEmpty(report.BackendSummary))
            sb.Append("Backend: ").Append(report.BackendSummary).Append('\n');
        sb.Append(T("GPU-runtime llama.cpp", "GPU-runtime llama.cpp", "GPU runtime of llama.cpp")).Append(": ")
            .Append(report.RuntimeBackends.Count == 0
                ? T("сумісний runtime не знайдено", "совместимый runtime не найден", "no compatible runtime found")
                : string.Join(", ", report.RuntimeBackends)).Append('\n');

        sb.Append('\n').Append("EMBEDDING ENGINE: ").Append(report.EmbeddingStatus)
            .Append("; ").Append(T("модель", "модель", "model")).Append(": ")
            .Append(string.IsNullOrEmpty(report.EmbeddingModel) ? T("немає", "нет", "none") : report.EmbeddingModel)
            .Append("; ").Append(T("фактичний режим", "фактический режим", "actual mode")).Append(": ")
            .Append(report.EmbeddingActualMode).Append(" (").Append(report.EmbeddingActualBackend);
        if (report.EmbeddingGpu.GpuLayers > 0)
            sb.Append(", gpuLayers ").Append(report.EmbeddingGpu.GpuLayers.ToString(CultureInfo.InvariantCulture))
                .Append(report.EmbeddingGpu.TotalLayers is int total ? "/" + total.ToString(CultureInfo.InvariantCulture) : "")
                .Append(", ").Append(T("пристрій", "устройство", "device")).Append(": ").Append(report.EmbeddingGpu.Device);
        sb.Append(')');
        if (report.EmbeddingGpu.FallbackUsed)
            sb.Append("; fallback ").Append(report.EmbeddingGpu.FallbackReasonCode)
                .Append(" — ").Append(report.EmbeddingGpu.FallbackReason);
        sb.Append('\n');

        sb.Append('\n').Append(T("План запуску embedding-рушія (GPU-08):", "План запуска embedding-движка (GPU-08):", "Embedding runtime launch plan (GPU-08):")).Append('\n');
        var plan = report.EmbeddingPlan;
        if (plan is null)
        {
            sb.Append("  ").Append(T("embedding-модель не визначена — план не побудовано (див. /embedding status).",
                                     "embedding-модель не определена — план не построен (см. /embedding status).",
                                     "no embedding model is defined — no plan (see /embedding status).")).Append('\n');
        }
        else
        {
            sb.Append("  ").Append(T("режим", "режим", "mode")).Append(": ").Append(plan.Mode)
                .Append(" (").Append(T("запит", "запрос", "requested")).Append(": ").Append(plan.RequestedMode).Append("); backend: ").Append(plan.Backend)
                .Append("; ").Append(T("пристрій", "устройство", "device")).Append(": ").Append(plan.Device)
                .Append("; gpuLayers: ").Append(plan.GpuLayers.ToString(CultureInfo.InvariantCulture))
                .Append(plan.TotalLayers is int tl ? "/" + tl.ToString(CultureInfo.InvariantCulture) : "")
                .Append("; kvCache: ").Append(plan.KvCacheType)
                .Append("; runtime: ").Append(string.IsNullOrEmpty(plan.RuntimePath) ? "—" : Path.GetFileName(plan.RuntimePath)).Append('\n');
            sb.Append("  ").Append(T("причина fallback", "причина fallback", "fallback reason")).Append(": ")
                .Append(plan.FallbackUsed ? plan.FallbackReasonCode + " — " + plan.FallbackReason
                    : T("немає (GPU-шлях не запитано або обрано CPU у режимі CPU)", "нет (GPU-путь не запрошен или выбран CPU в режиме CPU)",
                        "none (GPU path not requested or CPU selected in CPU mode)")).Append('\n');
            if (plan.Diagnostics.Count > 0)
            {
                sb.Append("  ").Append(T("діагностика", "диагностика", "diagnostics")).Append(":\n");
                foreach (var d in plan.Diagnostics) sb.Append("    - ").Append(d).Append('\n');
            }
        }

        sb.Append('\n').Append(T("Операції:", "Операции:", "Operations:")).Append('\n');
        foreach (var op in report.Operations)
        {
            sb.Append("  ").Append(op.Operation).Append(" — ").Append(op.Title).Append('\n');
            sb.Append("    CPU: ").Append(op.CpuPath).Append('\n');
            sb.Append("    GPU: ").Append(op.GpuPath).Append('\n');
            sb.Append("    ").Append(T("План", "План", "Plan")).Append(": ").Append(op.PlannedMode)
                .Append("; backend ").Append(op.PlannedBackend).Append("; ").Append(T("пристрій", "устройство", "device")).Append(" ").Append(op.PlannedDevice)
                .Append("; gpuLayers ").Append(op.GpuLayers.ToString(CultureInfo.InvariantCulture))
                .Append("; ").Append(T("причина", "причина", "reason")).Append(" ").Append(op.FallbackReasonCode)
                .Append(string.IsNullOrEmpty(op.FallbackReason) ? "" : " — " + op.FallbackReason).Append('\n');
            sb.Append("    ").Append(T("Фактично", "Фактически", "Actual")).Append(": ").Append(op.ActualMode)
                .Append(" (").Append(op.ActualBackend).Append("); ").Append(T("статус", "статус", "status")).Append(": ").Append(op.Status).Append('\n');
        }

        if (report.Notes.Count > 0)
        {
            sb.Append('\n').Append(T("Примітки", "Примечания", "Notes")).Append(":\n");
            foreach (var n in report.Notes) sb.Append("  - ").Append(n).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    public static string KnowledgeUsage(string? value, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Неизвестный аргумент knowledge: '{value}'. Используйте: /gpu knowledge | /gpu knowledge report",
        ChatLanguages.English => $"Unknown knowledge argument: '{value}'. Use: /gpu knowledge | /gpu knowledge report",
        _ => $"Невідомий аргумент knowledge: '{value}'. Використовуйте: /gpu knowledge | /gpu knowledge report"
    };

    public static string KnowledgeReportSaved(string relativePath, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Отчёт Knowledge & Vector Computing сохранён: {relativePath}",
        ChatLanguages.English => $"Knowledge & Vector Computing report saved: {relativePath}",
        _ => $"Звіт Knowledge & Vector Computing збережено: {relativePath}"
    };

    // ==================== GPU-09: Image & Audio Computing ====================

    /// <summary>Стислий підсумок GPU-09 для журналу й system_events (українською).</summary>
    public static string MediaSummary(GpuMediaReport report)
    {
        var total = report.Operations.Count;
        var implemented = report.Operations.Count(o => o.GpuAccelerationAvailable);
        var backends = report.BackendsChecked ? "перевірка backend виконано" : "перевірка backend не виконувалася";
        var runtimes = report.RuntimeBackends.Count == 0 ? "немає" : string.Join("/", report.RuntimeBackends);
        return $"медіа-рушії не підключено; медіа-операцій: {total.ToString(CultureInfo.InvariantCulture)}, " +
               $"реалізовано на GPU: {implemented.ToString(CultureInfo.InvariantCulture)} (вердикт {GpuMediaVerdicts.NotImplemented}); " +
               $"{backends}; GPU-runtime llama.cpp: {runtimes}";
    }

    /// <summary>Текст GPU-09: Image &amp; Audio Computing (/gpu media).</summary>
    public static string Media(GpuMediaReport report, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new System.Text.StringBuilder();
        sb.Append(T("NOMAD GPU ENGINE — Image & Audio Computing (GPU-09)",
                    "NOMAD GPU ENGINE — Image & Audio Computing (GPU-09)",
                    "NOMAD GPU ENGINE — Image & Audio Computing (GPU-09)")).Append('\n');
        sb.Append(T("Платформа", "Платформа", "Platform")).Append(": ").Append(report.Platform).Append('\n');
        sb.Append(T("Обладнання", "Оборудование", "Hardware")).Append(": ").Append(report.HardwareSummary).Append('\n');
        sb.Append(T("Перевірка backend", "Проверка backend", "Backend check")).Append(": ")
            .Append(report.BackendsChecked
                ? T("виконано", "выполнена", "done")
                : T("не виконувалася (див. /gpu backends)", "не выполнялась (см. /gpu backends)", "not performed (see /gpu backends)")).Append('\n');
        if (!string.IsNullOrEmpty(report.BackendSummary))
            sb.Append("Backend: ").Append(report.BackendSummary).Append('\n');
        sb.Append(T("GPU-runtime llama.cpp", "GPU-runtime llama.cpp", "GPU runtime of llama.cpp")).Append(": ")
            .Append(report.RuntimeBackends.Count == 0
                ? T("сумісний runtime не знайдено", "совместимый runtime не найден", "no compatible runtime found")
                : string.Join(", ", report.RuntimeBackends)).Append('\n');
        sb.Append(T("Медіа-модулі NOMAD", "Медиа-модули NOMAD", "NOMAD media modules")).Append(": ").Append(report.MediaModulesSummary).Append('\n');
        sb.Append(T("Можливості NOMAD (ADVANCED-01E)", "Возможности NOMAD (ADVANCED-01E)", "NOMAD capabilities (ADVANCED-01E)")).Append(": ")
            .Append(report.CapabilitiesSummary).Append('\n');
        sb.Append(T("GPU-прискорення медіа", "GPU-ускорение медиа", "GPU media acceleration")).Append(": ")
            .Append(report.GpuAccelerationAvailable ? T("доступне", "доступно", "available") : T("не реалізовано", "не реализовано", "not implemented"))
            .Append(" — ").Append(report.GpuAccelerationSummary).Append('\n');

        sb.Append('\n').Append(T("Операції (ТЗ §8.3, §8.4, §17 GPU-09):", "Операции (ТЗ §8.3, §8.4, §17 GPU-09):", "Operations (spec §8.3, §8.4, §17 GPU-09):")).Append('\n');
        foreach (var op in report.Operations)
        {
            sb.Append("  ").Append(op.SubOperation).Append(" — ").Append(op.Title)
                .Append(" [").Append(op.SpecSection).Append("; ").Append(T("операція матриці", "операция матрицы", "matrix operation")).Append(": ").Append(op.Operation)
                .Append("; ").Append(T("можливість", "возможность", "capability")).Append(": ").Append(op.NomadCapability)
                .Append(" — ").Append(op.NomadCapabilityStatus).Append("]\n");
            sb.Append("    CPU: ").Append(op.CpuPath).Append('\n');
            sb.Append("    GPU: ").Append(op.GpuPath).Append('\n');
            sb.Append("    ").Append(T("Матриця", "Матрица", "Matrix")).Append(": CPU=").Append(op.MatrixCpuStatus);
            foreach (var b in op.BackendSupport)
                sb.Append("; ").Append(b.Backend).Append('=').Append(b.MatrixStatus);
            sb.Append('\n');
            sb.Append("    ").Append(T("Вердикт", "Вердикт", "Verdict")).Append(": ").Append(op.Verdict)
                .Append(" (").Append(op.VerdictCode).Append(") — ").Append(op.VerdictReason).Append('\n');
            if (op.CandidateEngines.Count > 0)
                sb.Append("    ").Append(T("Кандидатні рушії (документально, не інтегровано)", "Кандидатные движки (документально, не интегрировано)", "Candidate engines (documented, not integrated)"))
                    .Append(": ").Append(string.Join("; ", op.CandidateEngines)).Append('\n');
            if (!string.IsNullOrEmpty(op.CandidateGpuPath))
            {
                var path = op.CandidateGpuPath.TrimEnd();
                var alreadyMarked = path.EndsWith("не реалізовано", StringComparison.OrdinalIgnoreCase)
                                    || path.EndsWith("не реализовано", StringComparison.OrdinalIgnoreCase)
                                    || path.EndsWith("not implemented", StringComparison.OrdinalIgnoreCase);
                sb.Append("    ").Append(T("Майбутній GPU-шлях", "Будущий GPU-путь", "Future GPU path")).Append(": ")
                    .Append(path).Append(alreadyMarked ? "" : T(" (не реалізовано)", " (не реализовано)", " (not implemented)")).Append('\n');
            }
        }

        if (report.Notes.Count > 0)
        {
            sb.Append('\n').Append(T("Примітки", "Примечания", "Notes")).Append(":\n");
            foreach (var n in report.Notes) sb.Append("  - ").Append(n).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    public static string MediaUsage(string? value, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Неизвестный аргумент media: '{value}'. Используйте: /gpu media | /gpu media report",
        ChatLanguages.English => $"Unknown media argument: '{value}'. Use: /gpu media | /gpu media report",
        _ => $"Невідомий аргумент media: '{value}'. Використовуйте: /gpu media | /gpu media report"
    };

    public static string MediaReportSaved(string relativePath, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Отчёт Image & Audio Computing сохранён: {relativePath}",
        ChatLanguages.English => $"Image & Audio Computing report saved: {relativePath}",
        _ => $"Звіт Image & Audio Computing збережено: {relativePath}"
    };

    public static string Error(string lang, string detail) => L(lang) switch
    {
        ChatLanguages.Russian => $"Не удалось выполнить команду GPU ENGINE ({detail}). NOMAD продолжает работу в CPU-only режиме.",
        ChatLanguages.English => $"GPU ENGINE command failed ({detail}). NOMAD continues in CPU-only mode.",
        _ => $"Не вдалося виконати команду GPU ENGINE ({detail}). NOMAD продовжує роботу у CPU-only режимі."
    };
}
