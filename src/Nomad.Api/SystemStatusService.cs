using Nomad.Ai;
using Nomad.Chat;
using Nomad.Chat.Gpu;
using Nomad.Core;
using Nomad.Chat.Tools;
using Nomad.Core.Resources;
using Nomad.Core.Storage;

namespace Nomad.Api;

public sealed record ApiRuntimeInfo(int Port, string BaseUrl, bool Running, DateTimeOffset StartedAt);

/// <summary>Формує /health і /status з фактичного стану компонентів. Не завищує готовність функцій.</summary>
/// <summary>Одноразово зібрані стани сервісів для компонентів і SystemSnapshot (без повторних запитів).</summary>
internal sealed record ComponentInputs(
    ResourceSnapshot Resources,
    DatabaseStatus DbStatus,
    ChatComponentInfo Chat,
    AiComponentInfo Ai,
    EmbeddingState EmbeddingState,
    OrchestratorStatus Orchestrator,
    TaskPlannerSummary? Planner,
    ToolBrokerStatus? ToolStatus,
    IReadOnlyList<KnowledgeDocument> Docs,
    MemoryStats Memory,
    MemorySuggestionSummary SuggestionSummary,
    IReadOnlyList<string> SuggestionRefused)
{
    public static ComponentInputs Collect(NomadApplication app) => new(
        app.Resources.Snapshot(),
        app.Database.GetStatus(),
        app.Chat.GetStatus(),
        app.Ai.GetStatus(),
        app.Embedding.GetState(),
        app.ChatService.GetOrchestratorStatus(),
        app.TaskPlanner?.GetSummary(),
        app.ToolBroker?.GetStatus(),
        app.Knowledge.ListDocuments(),
        app.Memory.Stats(),
        app.ChatService.GetMemorySuggestionSummary(),
        app.ChatService.ListRefusedMemorySuggestionCategories());
}


public sealed class SystemStatusService
{
    private readonly NomadApplication _app;

    public SystemStatusService(NomadApplication app) => _app = app;

    public HealthResponse BuildHealth(ApiRuntimeInfo api) => new()
    {
        Status = api.Running ? "ok" : "stopped",
        Service = NomadInfo.ShortName,
        Version = NomadInfo.Version,
        Revision = NomadInfo.Revision,
        UptimeSeconds = (long)Math.Max(0, (DateTimeOffset.Now - api.StartedAt).TotalSeconds),
        Timestamp = DateTimeOffset.Now.ToString("O")
    };

    /// <summary>Таблиця стану компонентів NOMAD (назва, статус, коротке пояснення, залежності).</summary>
    public static List<ComponentStatusDto> BuildComponents(NomadApplication app, ApiRuntimeInfo api) =>
        BuildComponents(app, api, ComponentInputs.Collect(app));

    internal static List<ComponentStatusDto> BuildComponents(NomadApplication app, ApiRuntimeInfo api, ComponentInputs inp)
    {
        var paths = app.Paths;
        var config = app.Config;
        var snapshot = inp.Resources;
        var dbStatus = inp.DbStatus;
        var chat = inp.Chat;
        var ai = inp.Ai;
        var embeddingState = inp.EmbeddingState;
        var orchestrator = inp.Orchestrator;
        var planner = inp.Planner;
        var toolStatus = inp.ToolStatus;
        var docs = inp.Docs;
        var mem = inp.Memory;
        var suggestionSummary = inp.SuggestionSummary;
        var suggestionRefused = inp.SuggestionRefused;
        // Адаптивна політика: повне використання CPU (без штучного ліміту) — нормальний стан;
        // явний ліміт власника теж приймається, якщо фактично застосований.
        var cpuOk = snapshot.CpuLimit.Enforced || snapshot.CpuLimit.RequestedPercent >= 100;
        var resourceOk = cpuOk && snapshot.RamReserveOk && snapshot.RootVolumeReserveOk != false;
        var cpuDetail = snapshot.CpuLimit.RequestedPercent >= 100 && !snapshot.CpuLimit.Enforced
            ? $"CPU: навантаження {snapshot.CpuLoadPercent:0.#}% (адаптивний режим — повне використання без штучного обмеження)"
            : $"CPU: навантаження {snapshot.CpuLoadPercent:0.#}%, ліміт {(snapshot.CpuLimit.Enforced ? "активний" : "не активний")} ({snapshot.CpuLimit.EffectivePercent}% через {snapshot.CpuLimit.Mechanism})";
        var resourceDetail = $"{cpuDetail}, " +
                             $"RAM {snapshot.TotalRamGb} GB (зайнято {snapshot.UsedRamGb}, вільно {snapshot.AvailableRamGb}; мінімальний адаптивний запас {snapshot.RamReservePercent}%), " +
                             $"том кореня {snapshot.RootVolumePath}: {snapshot.RootVolumeFreeGb?.ToString("0.##") ?? "н/д"} GB вільно; " +
                             $"профіль {snapshot.EffectiveProfile}.";

        var plannerDetail = planner is null
            ? "Task Planner не ініціалізовано."
            : $"Планів: {planner.Total} (активних {planner.Active}, чернеток {planner.Draft}, завершених {planner.Completed}, " +
              $"заблокованих {planner.Blocked}, призупинених {planner.Paused}, скасованих {planner.Cancelled}, помилкових {planner.Failed}); " +
              $"очікуваних пропозицій змін: {planner.PendingProposals}; LLM-генерація планів: {planner.LlmGeneration}; " +
              $"ліміти: кроків ≤ {planner.MaxSteps}, планів ≤ {planner.MaxPlans}; " +
              "кроки не виконуються автоматично; окремий крок із ToolId — лише вручну через Tool Broker (/plan exec).";
        var toolDetail = toolStatus is null
            ? "Tool Broker не ініціалізовано."
            : $"Tool Broker (ADVANCED-01E): {toolStatus.Status}; інструментів {toolStatus.ToolsRegistered} (увімкнено {toolStatus.ToolsEnabled}); " +
              $"запитів {toolStatus.RequestsTotal} (успішних {toolStatus.RequestsSucceeded}, помилок {toolStatus.RequestsFailed}, " +
              $"відмовлено {toolStatus.RequestsDenied}); очікують підтвердження: {toolStatus.PendingApprovals}; " +
              $"записів журналу: {toolStatus.HistoryEntries}; робоча область: {toolStatus.WorkspaceDir}; " +
              $"shell: {(toolStatus.AllowShell ? "дозволено" : "заборонено")}, мережа: {(toolStatus.AllowNetwork ? "дозволено" : "заборонено")}, " +
              "зовнішні програми: заборонено; рівень C не виконується.";
        var sys = docs.Count(d => d.Origin == KnowledgeOrigins.System);
        var usr = docs.Count(d => d.Origin == KnowledgeOrigins.User);
        var unv = docs.Count(d => d.Origin == KnowledgeOrigins.Unverified);
        var knowledgeDetail =
            $"Локальна база знань (SQLite FTS5): документів {docs.Count} (SYSTEM {sys}, USER {usr}, UNVERIFIED {unv}); " +
            $"формати TXT/MD/PDF/DOCX/RTF; ліміт тексту {config.Chat.MaxDocumentBytes} байт, файлу {config.Chat.MaxUploadBytes} байт, " +
            $"вилученого тексту {config.Chat.MaxExtractedChars} симв.";

        var memoryDetail =
            $"Довготривала пам'ять (MEMORY-01): записів {mem.Total} (DRAFT {mem.Drafts}, APPROVED {mem.Approved}, REJECTED {mem.Rejected}); " +
            $"достовірність: CONFIRMED {mem.Confirmed}, INFERRED {mem.Inferred}, UNVERIFIED {mem.Unverified}; " +
            $"системна ідентичність: {mem.Identity} захищених записів; заборон запам'ятовувати: {mem.Refusals}. " +
            "DRAFT/REJECTED не потрапляють у Memory Context; автоматичне затвердження вимкнено.";

        var suggestionDetail =
            $"Memory Suggestions (ADVANCED-01C): {suggestionSummary.Status}; пропозицій {suggestionSummary.Total} " +
            $"(DRAFT {suggestionSummary.Draft}, APPROVED {suggestionSummary.Approved}, REJECTED {suggestionSummary.Rejected}, " +
            $"конфліктів {suggestionSummary.Conflicts}); детектор детермінований (uk/ru/en), без LLM; " +
            $"автоматичне затвердження вимкнено, запис пам'яті створюється лише після явного підтвердження користувачем; " +
            $"секрети не пропонуються; заборонених категорій: {suggestionRefused.Count}.";

        var webIndex = Path.Combine(paths.WebDir, "index.html");
        var webReady = File.Exists(webIndex);
        var webDetail = webReady
            ? $"WEB CHAT: {api.BaseUrl}/ — інтерфейс у web/index.html; захист HttpOnly-сесією, токен не публікується у статичних файлах."
            : "WEB CHAT: інтерфейс web/index.html відсутній.";

        // GPU-01–10: NOMAD GPU ENGINE — виявлення обладнання, перевірка backend, режими виконання (план/fallback),
        // LLM GPU offload через сумісний GPU-runtime llama.cpp, benchmark (вручну), адаптивний планувальник AUTO,
        // legacy-підтримка, Knowledge & Vector Computing (embeddings/індексація; векторний пошук — CPU),
        // Image & Audio Computing (оцінка готовності: медіа-операції не реалізовано) і фінальна стабілізація GPU-10.
        // Інші GPU-обчислення не реалізовано. Помилка GPU-стану не блокує /status і NOMAD (CPU-only).
        GpuEngineStatus? gpuStatus = null;
        string? gpuStatusError = null;
        try { gpuStatus = app.Gpu?.GetStatus(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { gpuStatusError = ex.GetType().Name; }
        var gpuReport = gpuStatus?.Hardware;
        var gpuComponentStatus = gpuStatusError is not null ? "LIMITED"
            : gpuStatus is null ? "NOT CONFIGURED"
            : (!gpuStatus.Enabled ? "DISABLED" : "LIMITED");
        var gpuBackendNote = string.IsNullOrEmpty(gpuStatus?.BackendSummary)
            ? "backend: перевірка не виконувалася в цій сесії (див. /gpu backends)"
            : $"backend: {gpuStatus!.BackendSummary}; вибрано {gpuStatus.SelectedBackend}";
        var gpuModeReason = gpuStatus is not null && gpuStatus.EffectiveModeReasonCode != GpuFallbackCodes.None && !string.IsNullOrEmpty(gpuStatus.EffectiveModeReason)
            ? $" (причина {gpuStatus.EffectiveModeReasonCode}: {gpuStatus.EffectiveModeReason})"
            : "";
        var gpuHandlersNote = string.IsNullOrEmpty(gpuStatus?.GpuHandlers)
            ? "обробники виконання: не зареєстровано"
            : $"обробники виконання: {gpuStatus!.GpuHandlers}";
        var gpuDetail = gpuStatusError is not null
            ? $"NOMAD GPU ENGINE: помилка отримання стану ({gpuStatusError}); NOMAD продовжує роботу у CPU-only режимі."
            : gpuStatus is null || gpuReport is null
            ? "NOMAD GPU ENGINE не ініціалізовано."
            : $"NOMAD GPU ENGINE (GPU-01–10): виявлення обладнання, перевірка backend, режими виконання (план, вибір backend, fallback), LLM GPU offload через сумісний GPU-runtime llama.cpp, benchmark (лише вручну: /gpu benchmark run), адаптивний планувальник AUTO (/gpu scheduler), довідник legacy-підтримки (/gpu legacy), Knowledge & Vector Computing — embeddings/індексація через GPU-runtime llama.cpp, векторний пошук/порівняння на CPU (/gpu knowledge), Image & Audio Computing — оцінка готовності медіа-операцій (зображення/OCR/аудіо/ASR/відео не реалізовано; /gpu media; див. /gpu status) і фінальна стабілізація GPU-10 (сумісність, переносимість, контроль помилок, CPU-only, fallback; нових GPU-обчислень немає); інші GPU-обчислення не реалізовано — типово обчислення на CPU (CPU-only). " +
              $"Режим: налаштовано {gpuStatus.ConfiguredMode}, фактично {gpuStatus.EffectiveMode}{gpuModeReason}; " +
              (string.IsNullOrEmpty(gpuStatus.ExecutionMode) ? "" : $"Wave 1: режим виконання {gpuStatus.ExecutionMode} ({gpuStatus.SelectionSource}; {gpuStatus.ExecutionModeReasonCode}); ") +
              $"{gpuHandlersNote}; " +
              $"виявлення: {GpuTexts.Summary(gpuReport)}; " +
              $"бібліотеки API: {string.Join(", ", gpuReport.ApiLibraries.Select(x => $"{x.Api}={x.Status}"))}; " +
              gpuBackendNote +
              (string.IsNullOrEmpty(gpuStatus.LlmOffloadSummary) ? "" : $"; {gpuStatus.LlmOffloadSummary}") +
              (string.IsNullOrEmpty(gpuStatus.BenchmarkSummary) ? "" : $"; {gpuStatus.BenchmarkSummary}") +
              (string.IsNullOrEmpty(gpuStatus.SchedulerSummary) ? "" : $"; {gpuStatus.SchedulerSummary}") +
              (string.IsNullOrEmpty(gpuStatus.KnowledgeSummary) ? "" : $"; {gpuStatus.KnowledgeSummary}") +
              (string.IsNullOrEmpty(gpuStatus.MediaSummary) ? "" : $"; {gpuStatus.MediaSummary}") + ".";

        return new List<ComponentStatusDto>
        {
            new()
            {
                Name = "core", Title = "NOMAD CORE", Status = "READY",
                Detail = "Ядро NOMAD: визначення кореня, конфігурація, журналювання, політика ресурсів, SQLite-сховище.",
                Dependencies = Array.Empty<string>()
            },
            new()
            {
                Name = "config", Title = "Конфігурація", Status = "READY",
                Detail = $"{paths.Display(app.ConfigLoad.BaseConfigPath)} (v{config.Version}); " +
                         $"локальний overlay: {(app.ConfigLoad.LocalConfigPresent ? "наявний" : "відсутній")}" +
                         (app.ConfigLoad.LocalConfigCreated ? ", створено під час цього запуску" : "") + ".",
                Dependencies = new[] { "core" }
            },
            new()
            {
                Name = "logging", Title = "Журналювання", Status = "READY",
                Detail = $"Runtime-журнал: {paths.Display(paths.LogsDir)} (щоденна та розмірна ротація, маскування секретів).",
                Dependencies = new[] { "core" }
            },
            new()
            {
                Name = "sqlite", Title = "SQLite", Status = dbStatus.Exists ? "READY" : "ERROR",
                Detail = $"SQLite {dbStatus.Path}, схема v{dbStatus.SchemaVersion}/{dbStatus.LatestSchemaVersion}, " +
                         $"{dbStatus.SizeBytes} байт, системних подій: {dbStatus.SystemEvents}; " +
                         "резервні копії перед міграціями: data/backups.",
                Dependencies = new[] { "core" }
            },
            new()
            {
                Name = "resources", Title = "Моніторинг ресурсів", Status = resourceOk ? "READY" : "LIMITED",
                Detail = resourceDetail,
                Dependencies = new[] { "core" }
            },
            new()
            {
                Name = "gpu", Title = "NOMAD GPU ENGINE", Status = gpuComponentStatus,
                Detail = gpuDetail,
                Dependencies = new[] { "core" }
            },
            new()
            {
                Name = "api", Title = "API", Status = api.Running ? "READY" : "STOPPED",
                Detail = $"{api.BaseUrl} (лише loopback 127.0.0.1, LAN вимкнено); /health відкритий, /status і /api/* захищені токеном або HttpOnly-сесією.",
                Dependencies = new[] { "core", "sqlite" }
            },
            new()
            {
                Name = chat.Name, Title = "NOMAD CHAT", Status = chat.Status, Detail = chat.Detail,
                Dependencies = new[] { "core", "sqlite", "knowledge", "ai" }
            },
            new()
            {
                Name = ai.Name, Title = "NOMAD AI", Status = ai.Status, Detail = ai.Detail,
                Dependencies = new[] { "core" }
            },
            new()
            {
                Name = "web", Title = "WEB CHAT", Status = webReady ? "READY" : "NOT IMPLEMENTED", Detail = webDetail,
                Dependencies = new[] { "api", "chat" }
            },
            new()
            {
                Name = "cli", Title = "CLI CHAT", Status = "READY",
                Detail = "CLI CHAT: інтерактивний режим nomad — ті самі розмови, історія й команди через локальний API.",
                Dependencies = new[] { "api", "chat" }
            },
            new()
            {
                Name = "knowledge", Title = "База знань", Status = "READY", Detail = knowledgeDetail,
                Dependencies = new[] { "sqlite" }
            },
            new()
            {
                Name = "memory", Title = "Пам'ять", Status = "READY", Detail = memoryDetail,
                Dependencies = new[] { "sqlite" }
            },
            new()
            {
                Name = "translation", Title = "Переклад", Status = app.Ai.Translator.Status,
                Detail = app.Ai.Translator.StatusDetail,
                Dependencies = new[] { "ai" }
            },
            new()
            {
                Name = "llm", Title = "LLM Provider", Status = ai.LlmStatus, Detail = ai.LlmDetail,
                Dependencies = new[] { "ai" }
            },
            new()
            {
                Name = "embedding", Title = "NOMAD EMBEDDING ENGINE", Status = embeddingState.ModuleStatus,
                Detail = embeddingState.ModuleDetail,
                Dependencies = new[] { "core", "sqlite", "knowledge", "memory" }
            },
            new()
            {
                Name = orchestrator.Component,
                Title = ChatTexts.ComponentTitle(orchestrator.Component, config.General.UiLanguage),
                Status = orchestrator.Status,
                Detail = orchestrator.Detail,
                Dependencies = new[] { "core", "chat", "ai", "knowledge", "memory" }
            },
            new()
            {
                Name = "memory-suggestions",
                Title = ChatTexts.ComponentTitle("memory-suggestions", config.General.UiLanguage),
                Status = suggestionSummary.Status,
                Detail = suggestionDetail,
                Dependencies = new[] { "core", "sqlite", "memory", "chat" }
            },
            new()
            {
                Name = "task-planner",
                Title = ChatTexts.ComponentTitle("task-planner", config.General.UiLanguage),
                Status = planner?.Status ?? "NOT CONFIGURED",
                Detail = plannerDetail,
                Dependencies = new[] { "core", "sqlite", "chat", "llm" }
            },
            new()
            {
                Name = "tools",
                Title = ChatTexts.ComponentTitle("tools", config.General.UiLanguage),
                Status = toolStatus?.Status ?? "NOT CONFIGURED",
                Detail = toolDetail,
                Dependencies = new[] { "core", "sqlite", "chat" }
            }
        };
    }

    public SystemStatusResponse Build(ApiRuntimeInfo api)
    {
        var paths = _app.Paths;
        var config = _app.Config;
        var inputs = ComponentInputs.Collect(_app);
        var snapshot = inputs.Resources;
        var dbStatus = inputs.DbStatus;
        var ai = inputs.Ai;
        var settings = _app.ChatService.GetSettings();

        return new SystemStatusResponse
        {
            Status = "ok",
            Product = NomadInfo.ProductName,
            Version = NomadInfo.Version,
            Edition = NomadInfo.Edition,
            Revision = NomadInfo.Revision,
            Stage = NomadInfo.Stage,
            SchemaVersion = dbStatus.SchemaVersion,
            Timestamp = DateTimeOffset.Now.ToString("O"),
            UptimeSeconds = (long)Math.Max(0, (DateTimeOffset.Now - _app.StartedAt).TotalSeconds),
            Platform = PlatformProfile.Describe(),
            Root = new RootInfoDto
            {
                Path = paths.Root,
                Source = paths.Source.ToString(),
                MarkerPresent = File.Exists(Path.Combine(paths.Root, NomadPaths.MarkerFileName)),
                DataDir = paths.Display(paths.DataDir)
            },
            Config = new ConfigInfoDto
            {
                Status = "ok",
                Path = paths.Display(_app.ConfigLoad.BaseConfigPath),
                LocalPath = paths.Display(_app.ConfigLoad.LocalConfigPath),
                LocalPresent = _app.ConfigLoad.LocalConfigPresent,
                LocalCreatedThisRun = _app.ConfigLoad.LocalConfigCreated,
                Version = config.Version,
                InstanceName = config.General.InstanceName,
                UiLanguage = settings.UiLanguage,
                ResponseLanguage = settings.ResponseLanguage,
                DefaultAiMode = config.Ai.DefaultMode
            },
            Database = new DatabaseInfoDto
            {
                Status = dbStatus.Exists ? "ok" : "error",
                Path = dbStatus.Path,
                Exists = dbStatus.Exists,
                SchemaVersion = dbStatus.SchemaVersion,
                LatestSchemaVersion = dbStatus.LatestSchemaVersion,
                SizeBytes = dbStatus.SizeBytes,
                SystemEvents = dbStatus.SystemEvents
            },
            Components = BuildComponents(_app, api, inputs),
            Resources = new ResourcesInfoDto
            {
                ConfiguredProfile = snapshot.ConfiguredProfile,
                EffectiveProfile = snapshot.EffectiveProfile,
                LowResource = snapshot.EffectiveProfile == "LOW_RESOURCE",
                CpuLimitPercent = snapshot.CpuLimitPercent,
                RamReservePercent = snapshot.RamReservePercent,
                DiskReserveGb = snapshot.DiskReserveGb,
                TotalRamGb = snapshot.TotalRamGb,
                AvailableRamGb = snapshot.AvailableRamGb,
                UsedRamGb = snapshot.UsedRamGb,
                CpuLoadPercent = snapshot.CpuLoadPercent,
                RamReserveOk = snapshot.RamReserveOk,
                LogicalCores = snapshot.LogicalCores,
                RootVolumeFreeGb = snapshot.RootVolumeFreeGb,
                RootVolumeReserveOk = snapshot.RootVolumeReserveOk,
                RootVolumePath = snapshot.RootVolumePath,
                ProcessCpuPercent = snapshot.ProcessCpuPercent,
                CpuLimit = new CpuLimitDto
                {
                    Enforced = snapshot.CpuLimit.Enforced,
                    Mechanism = snapshot.CpuLimit.Mechanism.ToString(),
                    RequestedPercent = snapshot.CpuLimit.RequestedPercent,
                    EffectivePercent = snapshot.CpuLimit.EffectivePercent,
                    Detail = snapshot.CpuLimit.Detail
                }
            },
            Ai = new AiInfoDto
            {
                DefaultMode = ai.DefaultMode,
                Status = ai.Status,
                Detail = ai.Detail,
                LlmStatus = ai.LlmStatus,
                LlmDetail = ai.LlmDetail,
                TranslationStatus = _app.Ai.Translator.Status,
                TranslationDetail = _app.Ai.Translator.StatusDetail
            },
            Api = new ApiInfoDto
            {
                Host = config.Api.Host,
                Port = api.Port,
                BaseUrl = api.BaseUrl,
                AllowLan = config.Api.AllowLan,
                Running = api.Running,
                StartedAt = api.StartedAt.ToString("O")
            }
        };
    }
}

/// <summary>Формує SystemSnapshot із фактичного стану застосунку для /info, /status і каталогу можливостей.</summary>
public static class SystemSnapshotFactory
{
    public static SystemSnapshot Build(NomadApplication app, ApiRuntimeInfo api)
    {
        var paths = app.Paths;
        var config = app.Config;
        var platform = PlatformProfile.Describe();
        // Один прохід по сервісах: ті самі значення використовуються і для компонентів, і для полів знімка.
        var inputs = ComponentInputs.Collect(app);
        var resources = inputs.Resources;
        var db = inputs.DbStatus;
        var ai = inputs.Ai;

        var components = SystemStatusService.BuildComponents(app, api, inputs)
            .Select(c => new ComponentInfo
            {
                Name = c.Name,
                Title = c.Title,
                Status = c.Status,
                Detail = c.Detail,
                Dependencies = c.Dependencies
            })
            .ToList();

        return new SystemSnapshot
        {
            Product = NomadInfo.ProductName,
            Version = NomadInfo.Version,
            Edition = NomadInfo.Edition,
            Revision = NomadInfo.Revision,
            Stage = NomadInfo.Stage,
            Timestamp = DateTimeOffset.Now.ToString("O"),
            PlatformOs = platform.Os,
            PlatformVersion = platform.OsVersion,
            Architecture = platform.Architecture,
            Framework = platform.Framework,
            Profile = platform.Profile,
            ProfileStatus = platform.ProfileStatus,
            RootPath = paths.Root,
            RootSource = paths.Source.ToString(),
            ConfigPath = paths.Display(app.ConfigLoad.BaseConfigPath),
            ConfigStatus = "ok",
            DatabasePath = db.Path,
            DatabaseStatus = db.Exists ? "ok" : "error",
            SchemaVersion = db.SchemaVersion,
            DatabaseSizeBytes = db.SizeBytes,
            SystemEvents = db.SystemEvents,
            ApiBaseUrl = api.BaseUrl,
            ApiHost = config.Api.Host,
            ApiPort = api.Port,
            ApiRunning = api.Running,
            EffectiveProfile = resources.EffectiveProfile,
            CpuLimitEnforced = resources.CpuLimit.Enforced,
            CpuLimitMechanism = resources.CpuLimit.Mechanism.ToString(),
            CpuLimitPercent = resources.CpuLimit.EffectivePercent,
            TotalRamGb = resources.TotalRamGb,
            AvailableRamGb = resources.AvailableRamGb,
            UsedRamGb = resources.UsedRamGb,
            CpuLoadPercent = resources.CpuLoadPercent,
            LogicalCores = resources.LogicalCores,
            DefaultAiMode = ai.DefaultMode,
            LlmStatus = ai.LlmStatus,
            LlmDetail = ai.LlmDetail,
            TranslationStatus = app.Ai.Translator.Status,
            TranslationDetail = app.Ai.Translator.StatusDetail,
            EmbeddingStatus = inputs.EmbeddingState.ModuleStatus,
            EmbeddingDetail = inputs.EmbeddingState.ModuleDetail,
            EmbeddingMode = app.Embedding.GetMode(),
            OrchestratorStatus = inputs.Orchestrator.Status,
            TaskPlannerStatus = inputs.Planner?.Status ?? "NOT CONFIGURED",
            TaskPlannerDetail = inputs.Planner is { } planSum
                ? $"Планів: {planSum.Total} (активних {planSum.Active}, завершених {planSum.Completed}, заблокованих {planSum.Blocked}); " +
                  $"LLM-генерація планів: {planSum.LlmGeneration}; виконання кроків: {planSum.Execution}."
                : "",
            TaskPlannerLlmGeneration = inputs.Planner?.LlmGeneration ?? "NOT CONFIGURED",
            MemorySuggestionsStatus = inputs.SuggestionSummary.Status,
            ToolBrokerStatus = inputs.ToolStatus?.Status ?? "NOT CONFIGURED",
            ToolBrokerDetail = inputs.ToolStatus?.Detail ?? "",
            PlansTotal = inputs.Planner?.Total ?? 0,
            PlansActive = inputs.Planner?.Active ?? 0,
            PlansCompleted = inputs.Planner?.Completed ?? 0,
            PlansBlocked = inputs.Planner?.Blocked ?? 0,
            Components = components
        };
    }
}
