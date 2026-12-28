using Nomad.Ai;
using Nomad.Chat;
using Nomad.Chat.Agent;
using Nomad.Chat.Gpu;
using Nomad.Chat.Resources;
using Nomad.Chat.Tools;
using Nomad.Chat.Translation;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;
using Nomad.Core.Resources;
using Nomad.Core.Security;
using Nomad.Core.Storage;

namespace Nomad.Api;

/// <summary>
/// Composition root NOMAD 2.1 (CORE-01): визначає корінь, читає й перевіряє
/// конфігурацію, створює runtime-каталоги, журнал, політику ресурсів, SQLite-сховище
/// з міграціями, NOMAD CHAT (сховище чату, база знань, спільний ChatService) і NOMAD AI.
/// Керує життєвим циклом спільних сервісів.
/// </summary>
public sealed class NomadApplication : IDisposable
{
    public required NomadPaths Paths { get; init; }
    public required NomadConfig Config { get; init; }
    public required ConfigLoadResult ConfigLoad { get; init; }
    public required SecretRedactor Redactor { get; init; }
    public required INomadLog Logger { get; init; }
    public required ResourcePolicy Resources { get; init; }
    public required NomadDatabase Database { get; init; }
    public required ChatModule Chat { get; init; }
    public required AiModule Ai { get; init; }
    public required ChatStore ChatStore { get; init; }
    public required KnowledgeBaseService Knowledge { get; init; }
    public required MemoryService Memory { get; init; }
    public required IEmbeddingProvider EmbeddingProvider { get; init; }
    public required EmbeddingService Embedding { get; init; }
    /// <summary>RESOURCE-01: адаптивне керування ресурсами (паралельний/послідовний режим, контрольована відмова).</summary>
    public required AdaptiveResourceManager AdaptiveResources { get; init; }
    public required TranslationService Translation { get; init; }
    public TaskPlannerService? TaskPlanner { get; private set; }
    public MemorySuggestionService? MemorySuggestions { get; private set; }
    /// <summary>ADVANCED-01E: Tool Broker (реєстр інструментів, дозволи, підтвердження, журнал виконань).</summary>
    public ToolBrokerService? ToolBroker { get; private set; }
    /// <summary>
    /// NOMAD AI AGENT ENGINE — WAVE 1 (AGENT FOUNDATION): базовий сервіс життєвого циклу AgentRun / AgentStepAttempt.
    /// Не є другим Orchestrator: планування — наявний TaskPlannerService, дії — наявний ToolBrokerService.
    /// Автономний цикл виконання — Wave 2 (у Wave 1 не реалізовано).
    /// </summary>
    public AgentFoundationService? AgentFoundation { get; private set; }
    /// <summary>GPU-01: NOMAD GPU ENGINE — виявлення обладнання, режими/план, LLM GPU offload, benchmark, Knowledge &amp; Vector (GPU-08).</summary>
    public GpuModule Gpu { get; private set; } = null!;
    public ChatService ChatService { get; private set; } = null!;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    /// <summary>Постачальник знімка стану для текстів /info, /status і каталогу (встановлює API-хост).</summary>
    public Func<SystemSnapshot>? SnapshotProvider { get; set; }

    private bool _disposed;

    /// <summary>
    /// Створює застосунок. resourceSimulation (RESOURCE-01 §8) — контрольована імітація доступних ресурсів
    /// для тестів/діагностики; null — реальні дані ОС (або змінні середовища NOMAD_RESOURCE_SIM_TOTAL_MB / NOMAD_RESOURCE_SIM_AVAIL_MB).
    /// </summary>
    public static NomadApplication Create(string? explicitRoot = null, bool applyCpuLimit = true, ResourceSimulation? resourceSimulation = null)
    {
        var discovered = NomadPaths.Discover(explicitRoot);
        var configLoad = NomadConfigLoader.Load(discovered);
        var paths = configLoad.Paths;
        var config = configLoad.Config;
        paths.EnsureLayout();

        INomadLog? logger = null;
        ResourcePolicy? resources = null;
        NomadDatabase? database = null;
        LocalAiService? localAi = null;
        EmbeddingService? embedding = null;
        IEmbeddingProvider? embeddingProvider = null;
        LocalEmbeddingProvider? localEmbedding = null;
        try
        {
            var redactor = new SecretRedactor();
            logger = new NomadLogger(paths, config.Logging, redactor);
            resources = new ResourcePolicy(paths, config.Resources, logger, applyCpuLimit, resourceSimulation);
            database = new NomadDatabase(paths, logger, config.Storage.BackupBeforeMigration);
            database.Initialize();

            var snapshot = resources.Snapshot();
            if (!snapshot.RamReserveOk)
                logger.Warn("resources", $"RAM нижче мінімального адаптивного запасу: вільно {snapshot.AvailableRamGb} GB із {snapshot.TotalRamGb} GB " +
                                         $"(зайнято {snapshot.UsedRamGb} GB, запас {snapshot.RamReservePercent}%).");
            if (snapshot.RootVolumeReserveOk == false)
                logger.Warn("resources", $"На томі кореня {snapshot.RootVolumePath} вільно {snapshot.RootVolumeFreeGb} GB " +
                                         $"(цільовий резерв {snapshot.DiskReserveGb} GiB). Записи можуть бути обмежені.");

            var chatStore = new ChatStore(database);
            localAi = new LocalAiService(paths, config, resources, logger, chatStore);
            var ai = new AiModule(config.Ai, localAi);
            var knowledge = new KnowledgeBaseService(database, paths, logger, config.Chat);
            knowledge.SeedBuiltIn();
            var memory = new MemoryService(database, paths, logger, redactor, config);
            memory.SeedIdentity();

            // NOMAD EMBEDDING ENGINE (EMBEDDING-01): окремий модуль; без моделі/рушія чат і FTS5 працюють.
            localEmbedding = new LocalEmbeddingProvider(paths, config, resources, logger);
            embeddingProvider = localEmbedding;
            embedding = new EmbeddingService(database, paths, config, logger, embeddingProvider, resources, chatStore, knowledge, memory);

            // RESOURCE-01: адаптивне керування ресурсами — рішення за фактичними ресурсами (PARALLEL / SEQUENTIAL / REFUSED),
            // керування життєвим циклом LLM та embedding-моделі, журналювання в наявний журнал подій.
            var adaptive = new AdaptiveResourceManager(resources, logger, database, localAi, embedding);

            // ADVANCED-01D: NOMAD TRANSLATION ENGINE — локальний переклад і визначення мови (uk/ru/en).
            // Language Detector і Router працюють без LLM; локальна LLM (AI-LOCAL-01) — перший рушій перекладу.
            var translation = new TranslationService(paths, config, ai.LlmProvider, logger, memory, chatStore);
            ai.Translator = translation;

            // GPU-01: NOMAD GPU ENGINE — виявлення обладнання (лише читання даних ОС; без обчислень на GPU).
            var gpu = new GpuModule(config, logger, database, paths.Root, resourcesOverride: () => resources.Snapshot());
            // GPU-04: LLM Engine передає GPU ENGINE запит на план запуску моделі (backend, пристрій, gpuLayers, KV-cache).
            localAi.GpuPlanner = gpu;
            // GPU-08: EMBEDDING ENGINE передає GPU ENGINE запит на план запуску embedding-рушія (embeddings/індексація);
            // стан EMBEDDING ENGINE використовується звітом /gpu knowledge.
            localEmbedding.GpuPlanner = gpu;
            gpu.EmbeddingStateProvider = () => embedding.GetState();
            // Wave 1: GpuMemoryResidency — облік резидентної пам'яті LLM/EMBEDDINGS і безпечне вивантаження
            // (ресурси моделі не звільняються, поки вона виконує операцію або має активні запити).
            localAi.Residency = gpu;
            localEmbedding.Residency = gpu;
            gpu.RegisterResidencyUnloadHandler(GpuResidencyTaskTypes.Llm, (key, reason) => localAi.ReleaseResident(key, reason));
            gpu.RegisterResidencyUnloadHandler(GpuResidencyTaskTypes.Embeddings, (key, reason) => localEmbedding.ReleaseResident(key, reason));

            var app = new NomadApplication
            {
                Paths = paths,
                Config = config,
                ConfigLoad = configLoad,
                Redactor = redactor,
                Logger = logger,
                Resources = resources,
                Database = database,
                Chat = new ChatModule(),
                Ai = ai,
                ChatStore = chatStore,
                Knowledge = knowledge,
                Memory = memory,
                EmbeddingProvider = embeddingProvider,
                Embedding = embedding,
                AdaptiveResources = adaptive,
                Translation = translation,
                Gpu = gpu
            };

            var fallbackRuntime = new ApiRuntimeInfo(config.Api.Port, $"http://127.0.0.1:{config.Api.Port}", false, app.StartedAt);
            app.ChatService = new ChatService(
                config, chatStore, knowledge, memory, ai, logger,
                () => app.SnapshotProvider?.Invoke() ?? SystemSnapshotFactory.Build(app, fallbackRuntime));
            app.ChatService.Embedding = embedding;
            app.ChatService.AdaptiveResources = adaptive;
            app.ChatService.Translation = translation;

            // ADVANCED-01B: робочий Task Planner (спільна SQLite, локальна LLM для генерації планів).
            var taskPlanner = new TaskPlannerService(database, logger, ai.LlmProvider);
            app.TaskPlanner = taskPlanner;
            app.ChatService.TaskPlanner = taskPlanner;

            // ADVANCED-01C: Memory Suggestions — детектор фактів із повідомлень користувача (uk/ru/en, без LLM).
            // Створює лише DRAFT-пропозиції; затвердження — виключно явним рішенням користувача.
            var memorySuggestions = new MemorySuggestionService(database, logger, redactor, config, memory) { Embedding = embedding };
            app.MemorySuggestions = memorySuggestions;
            app.ChatService.MemorySuggestions = memorySuggestions;

            // ADVANCED-01E: Tool Broker — єдина точка виконання інструментів (реєстр, валідація, дозволи A/B/C,
            // підтвердження користувача, журнал). Рівень C і shell/мережа/зовнішні програми не виконуються.
            var toolBroker = new ToolBrokerService(database, paths, config, logger,
                () => app.SnapshotProvider?.Invoke() ?? SystemSnapshotFactory.Build(app, fallbackRuntime));
            app.ToolBroker = toolBroker;
            app.ChatService.ToolBroker = toolBroker;
            app.ChatService.GpuModule = gpu;
            // GPU-01: автовизначення GPU на старті (Adaptive Environment Policy); лише читання даних,
            // результат кешується, помилка не блокує запуск NOMAD — робота продовжується у CPU-only режимі.
            gpu.GetReport();
            // Wave 1: стан режиму виконання на старті. Без явного вибору (AUTO_DETECT) — AUTO за наявності
            // сумісного GPU і підтримуваного сценарію, інакше BASIC; явний вибір власника не перезаписується.
            try
            {
                var modeState = gpu.GetExecutionModeState();
                logger.Info("gpu", $"Wave 1: режим виконання на старті: {modeState.RequestedMode} ({modeState.SelectionSource}; {modeState.ReasonCode}) — {modeState.Reason}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.Warn("gpu", $"Wave 1: не вдалося визначити режим виконання на старті: {ex.GetType().Name}; NOMAD продовжує роботу у CPU-only.");
            }
            // ADVANCED-01G.1 (BL-80): зовнішнє підтвердження/відхилення/скасування заявки (CLI, API, WEB, чат)
            // синхронізує крок Task Planner, що очікував підтвердження (WAITING → COMPLETED/FAILED).
            toolBroker.ExecutionCompleted += result =>
            {
                try { taskPlanner.OnToolExecutionCompleted(result); }
                catch (Exception ex) { logger.Warn("task-planner", $"Не вдалося синхронізувати крок плану після завершення інструмента: {ex.GetType().Name}."); }
            };

            // NOMAD AI AGENT ENGINE — WAVE 1 (AGENT FOUNDATION): життєвий цикл AgentRun / AgentStepAttempt
            // поверх наявних NomadDatabase, TaskPlannerService, ToolBrokerService та INomadLog.
            // Не змінює поведінку /plan, /tools, чату й політики безпеки; автономний цикл не запускається.
            app.AgentFoundation = new AgentFoundationService(database, logger, taskPlanner, toolBroker);
            // NOMAD AI AGENT ENGINE — WAVE 2 (MANAGED EXECUTION LOOP):
            // синхронізація AgentRun у WAITING_APPROVAL із рішеннями Tool Broker (approve/reject/cancel)
            // та звірка після рестарту: RUNNING → RECONCILIATION_REQUIRED, активні спроби → UNKNOWN_OUTCOME.
            // Автономний фоновий цикл не запускається: виконання — лише явним викликом ExecuteLoopAsync / RunNextStepAsync.
            toolBroker.ExecutionCompleted += result =>
            {
                try { app.AgentFoundation.OnToolExecutionCompleted(result); }
                catch (Exception ex) { logger.Warn("agent", $"Не вдалося синхронізувати AgentRun після завершення інструмента: {ex.GetType().Name}."); }
            };
            try
            {
                var reconciliation = app.AgentFoundation.ReconcileAfterRestart();
                if (reconciliation.RunsMarked > 0 || reconciliation.AttemptsMarked > 0)
                    logger.Warn("agent", $"Agent Engine Wave 2: звірка після рестарту: запусків → RECONCILIATION_REQUIRED: {reconciliation.RunsMarked}, " +
                                         $"спроб → UNKNOWN_OUTCOME: {reconciliation.AttemptsMarked}.");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.Warn("agent", $"Agent Engine Wave 2: помилка звірки після рестарту: {ex.GetType().Name}: {ex.Message}");
            }
            logger.Info("agent", $"Agent Engine Wave 2: керований цикл виконання підключено (схема v{database.SchemaVersion}; " +
                                 "запуск лише явним викликом, без фонового автозапуску).");

            if (configLoad.LocalConfigCreated)
                logger.Info("config", $"Створено локальну конфігурацію {paths.Display(paths.LocalConfigPath)} (поза Git і portable-архівом).");
            logger.Info("config", $"Конфігурацію завантажено: {paths.Display(configLoad.BaseConfigPath)} (v{config.Version}).");
            logger.Info("resources", $"Профіль ресурсів: {snapshot.EffectiveProfile} (конфігурація: {snapshot.ConfiguredProfile}).");
            logger.Info("app", $"NOMAD {NomadInfo.Version} ({NomadInfo.Revision}) стартував: root={paths.Root} source={paths.Source} schema=v{database.SchemaVersion}.");

            database.RecordSystemEvent("startup", "app", "NOMAD запущено", new Dictionary<string, string>
            {
                ["version"] = NomadInfo.Version,
                ["revision"] = NomadInfo.Revision,
                ["rootSource"] = paths.Source.ToString(),
                ["profile"] = snapshot.EffectiveProfile
            });
            // RESOURCE-01 §7: визначені доступні ресурси на старті — в наявний журнал подій.
            database.RecordSystemEvent("resources", "adaptive",
                $"Ресурси на старті: RAM {snapshot.TotalRamGb} GB (зайнято {snapshot.UsedRamGb}, вільно {snapshot.AvailableRamGb}), " +
                $"мінімальний адаптивний запас {snapshot.RamReservePercent}%, профіль {snapshot.EffectiveProfile}" +
                (snapshot.RamSimulated ? " (контрольована імітація ресурсів)" : "") + ".",
                new Dictionary<string, string>
                {
                    ["phase"] = "startup",
                    ["totalRamGb"] = snapshot.TotalRamGb.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["availableRamGb"] = snapshot.AvailableRamGb.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["usedRamGb"] = snapshot.UsedRamGb.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["ramReservePercent"] = snapshot.RamReservePercent.ToString(),
                    ["logicalCores"] = snapshot.LogicalCores.ToString(),
                    ["profile"] = snapshot.EffectiveProfile,
                    ["simulated"] = snapshot.RamSimulated ? "yes" : "no"
                });
            return app;
        }
        catch
        {
            try { embedding?.Dispose(); } catch { }
            try { (embeddingProvider as IDisposable)?.Dispose(); } catch { }
            try { localAi?.Dispose(); } catch { }
            database?.Dispose();
            resources?.Dispose();
            logger?.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Logger.Info("app", "NOMAD зупиняється."); } catch { /* журнал не має блокувати завершення */ }
        try
        {
            Embedding.Dispose();
            (EmbeddingProvider as IDisposable)?.Dispose();
            Logger.Info("app", "NOMAD EMBEDDING ENGINE зупинено.");
        }
        catch (Exception ex) { try { Logger.Warn("embedding", $"Помилка зупинки NOMAD EMBEDDING ENGINE: {ex.Message}"); } catch { } }
        try { ToolBroker?.Dispose(); Logger.Info("app", "Tool Broker зупинено."); } catch (Exception ex) { try { Logger.Warn("tools", $"Помилка зупинки Tool Broker: {ex.Message}"); } catch { } }
        try { Ai.Shutdown(); Logger.Info("app", "Локальний AI зупинено."); } catch (Exception ex) { try { Logger.Warn("ai", $"Помилка зупинки локального AI: {ex.Message}"); } catch { } }
        Database.Dispose();
        Resources.Dispose();
        Logger.Dispose();
    }
}
