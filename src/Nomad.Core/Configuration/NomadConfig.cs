using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nomad.Core.Errors;

namespace Nomad.Core.Configuration;

public sealed class NomadConfig
{
    public int Version { get; set; } = 1;
    public GeneralConfig General { get; set; } = new();
    public ApiConfig Api { get; set; } = new();
    public ResourcesConfig Resources { get; set; } = new();
    public AiConfig Ai { get; set; } = new();
    public StorageConfig Storage { get; set; } = new();
    public SecurityConfig Security { get; set; } = new();
    public LoggingConfig Logging { get; set; } = new();
    public ChatConfig Chat { get; set; } = new();
    public EmbeddingConfig Embedding { get; set; } = new();
    public MemorySuggestionsConfig MemorySuggestions { get; set; } = new();
    public TranslationConfig Translation { get; set; } = new();
    public ToolBrokerConfig ToolBroker { get; set; } = new();
    /// <summary>ADVANCED-01G.1: веб-модуль (каркас; типово — явно позначений mock-провайдер, мережевий транспорт не реалізовано).</summary>
    public WebConfig Web { get; set; } = new();
    /// <summary>GPU-01: NOMAD GPU ENGINE — опціональний прискорювач (типово вимкнений, режим CPU; GPU-01 — лише виявлення обладнання).</summary>
    public GpuEngineConfig GpuEngine { get; set; } = new();
}

public sealed class GeneralConfig
{
    public string InstanceName { get; set; } = "NOMAD";
    public string UiLanguage { get; set; } = "uk";
    public string ResponseLanguage { get; set; } = "auto";
}

public sealed class ApiConfig
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8420;
    public bool AllowLan { get; set; }
    public string AuthToken { get; set; } = "";
}

public sealed class ResourcesConfig
{
    public string Profile { get; set; } = "AUTO";
    /// <summary>Адаптивна політика: 100 = повне використання CPU без штучного обмеження (типово); 5–99 = явний ліміт власника (Job Object).</summary>
    public int CpuLimitPercent { get; set; } = 100;
    /// <summary>0 = адаптивний резерв RAM (мінімальний безпечний залишок 3% фізичної RAM); 1–60 = явний резерв власника, %.</summary>
    public int RamReservePercent { get; set; } = 0;
    /// <summary>0 = адаптивний захист диска від переповнення (1–2 GiB залежно від обсягу тому); &gt;0 = явний резерв власника, GiB.</summary>
    public int DiskReserveGb { get; set; } = 0;
}

public sealed class AiConfig
{
    public string DefaultMode { get; set; } = "AUTO";
    /// <summary>Каталоги GGUF-моделей. Відносні шляхи — від кореня NOMAD; абсолютні зовнішні шляхи — лише в config/nomad.local.json.</summary>
    public List<string> ModelsDirectories { get; set; } = new() { "models" };
    /// <summary>Необов'язковий шлях до llama-server.exe або каталогу runtime (порожньо = portable runtime у корені NOMAD).</summary>
    public string RuntimePath { get; set; } = "";
    /// <summary>Максимальний розмір контексту (умовні токени) для локальної моделі.</summary>
    public int ContextSize { get; set; } = 4096;
}

public sealed class StorageConfig
{
    public string DataDir { get; set; } = "data";
    public bool BackupBeforeMigration { get; set; } = true;
}

public sealed class SecurityConfig
{
    public List<string> AllowedRoots { get; set; } = new() { "data" };
}

public sealed class LoggingConfig
{
    public string Level { get; set; } = "info";
    public int RetentionDays { get; set; } = 30;
    public int MaxFileSizeMb { get; set; } = 5;
    public int DedupeSeconds { get; set; } = 30;
}

public sealed class ChatConfig
{
    /// <summary>Затверджений ліміт активного контексту розмови (умовні токени, див. ContextBuilder).</summary>
    public int MaxHistoryTokens { get; set; } = 2048;
    /// <summary>Максимальний розмір текстового документа (TXT/MD) у байтах.</summary>
    public int MaxDocumentBytes { get; set; } = 1048576;
    /// <summary>Максимальний розмір завантаженого файлу для бінарних форматів (PDF/DOCX/RTF), байт.</summary>
    public int MaxUploadBytes { get; set; } = 26214400;
    /// <summary>Максимальний обсяг вилученого з документа тексту (символів).</summary>
    public int MaxExtractedChars { get; set; } = 2000000;
    public int MaxMessageChars { get; set; } = 8000;
}

/// <summary>
/// Налаштування NOMAD EMBEDDING ENGINE (EMBEDDING-01). Шляхи до рушія та моделі —
/// відносні від кореня NOMAD або явно задані в config/nomad.local.json; диски не скануються.
/// </summary>
public sealed class EmbeddingConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>AUTO | FTS_ONLY | SEMANTIC_ONLY | HYBRID (початковий режим; зміна зберігається в SQLite).</summary>
    public string Mode { get; set; } = "AUTO";
    /// <summary>Явний шлях до GGUF-моделі embeddings (порожньо = пошук у modelsDirectories).</summary>
    public string ModelPath { get; set; } = "";
    public List<string> ModelsDirectories { get; set; } = new() { "models" };
    /// <summary>Необов'язковий шлях до llama-server.exe або каталогу runtime (порожньо = portable runtime у корені).</summary>
    public string RuntimePath { get; set; } = "";
    public int ContextSize { get; set; } = 2048;
    /// <summary>Скільки фрагментів надсилати в одному запиті /v1/embeddings.</summary>
    public int BatchSize { get; set; } = 8;
    /// <summary>Цільовий розмір фрагмента для embeddings пам'яті (символи).</summary>
    public int ChunkChars { get; set; } = 1200;
    public int ChunkOverlap { get; set; } = 150;
    public int MaxChunksPerSource { get; set; } = 1000;
    public int MaxQueueSize { get; set; } = 2000;
    public bool AutoIndex { get; set; } = true;
    /// <summary>RRF: score = w_fts/(k+rank_fts) + w_sem/(k+rank_sem). Початкові параметри калібруються на реальних запитах.</summary>
    public int RrfK { get; set; } = 60;
    public double FtsWeight { get; set; } = 1.0;
    public double SemanticWeight { get; set; } = 1.0;
    /// <summary>Мінімальна косинусна подібність для семантичного кандидата (0 = без відсікання).</summary>
    public double MinSemanticSimilarity { get; set; } = 0.55;
}

/// <summary>
/// Налаштування NOMAD MEMORY SUGGESTIONS (ADVANCED-01C): автоматичне виявлення потенційно важливих фактів
/// у повідомленнях користувача та формування пропозицій DRAFT. Підтвердження користувача обов'язкове:
/// RequireUserApproval не можна вимкнути (валідація вимагає true).
/// </summary>
public sealed class MemorySuggestionsConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>Резерв для необов'язкового локального LLM-аналізу; у цьому етапі детектор детермінований і LLM не потребує.</summary>
    public bool UseLocalLlm { get; set; } = false;
    /// <summary>Необов'язкова семантична перевірка дублікатів/суперечностей через EMBEDDING-01; без моделі працює детермінована перевірка.</summary>
    public bool UseEmbeddings { get; set; } = false;
    /// <summary>Обов'язкове явне підтвердження користувача; вимкнути не можна.</summary>
    public bool RequireUserApproval { get; set; } = true;
    public bool DetectDuplicates { get; set; } = true;
    public bool DetectConflicts { get; set; } = true;
    public bool RespectMemoryRefusals { get; set; } = true;
}

/// <summary>
/// Налаштування NOMAD TRANSLATION ENGINE (ADVANCED-01D). Усі операції перекладу локальні:
/// хмарний переклад заборонено (AllowCloud завжди false), автоматичне завантаження моделей відсутнє,
/// а за відсутності локального рушія NOMAD повідомляє про недоступність і не вигадує переклад.
/// </summary>
public sealed class TranslationConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>auto | uk | ru | en — вихідна мова за замовчуванням.</summary>
    public string DefaultSourceLanguage { get; set; } = "auto";
    /// <summary>uk | ru | en — цільова мова за замовчуванням (якщо не задана явно й немає вподобання MEMORY-01).</summary>
    public string DefaultTargetLanguage { get; set; } = "uk";
    /// <summary>auto | local-llm | none — політика вибору рушія перекладу.</summary>
    public string DefaultEngine { get; set; } = "auto";
    /// <summary>Дозволити адаптер локальної LLM (AI-LOCAL-01) як рушій машинного перекладу.</summary>
    public bool UseLocalLlm { get; set; } = true;
    /// <summary>Хмарний переклад заборонено на цьому етапі; валідація вимагає false.</summary>
    public bool AllowCloud { get; set; } = false;
    public bool PreserveCode { get; set; } = true;
    public bool PreserveFormatting { get; set; } = true;
    public int MaxInputCharacters { get; set; } = 16000;
    public int MaxConcurrentRequests { get; set; } = 1;
    /// <summary>Тайм-аут однієї операції перекладу (секунди).</summary>
    public int TimeoutSeconds { get; set; } = 30;
    /// <summary>Цільовий розмір фрагмента для контрольованого перекладу великих текстів (символи).</summary>
    public int ChunkCharacters { get; set; } = 3000;
    /// <summary>Максимальний обсяг тексту документа для перекладу (символи).</summary>
    public int MaxDocumentCharacters { get; set; } = 200000;
    /// <summary>Відносний шлях до локального термінологічного словника (JSON) у корені NOMAD.</summary>
    public string GlossaryPath { get; set; } = "config/translation-glossary.json";
}

/// <summary>
/// Налаштування TOOL BROKER (ADVANCED-01E). Значення безпечні за замовчуванням:
/// shell, зовнішні виконувані файли та мережа вимкнені (їх не можна увімкнути конфігурацією на цьому етапі),
/// підтвердження для операцій запису обов'язкове, робоча область файлових інструментів — відносний каталог у корені NOMAD.
/// </summary>
public sealed class ToolBrokerConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>Типовий максимальний час виконання інструмента (мс), якщо в описі не задано інший.</summary>
    public int DefaultTimeoutMs { get; set; } = 10000;
    /// <summary>Максимальна кількість одночасних виконань інструментів (read-рівень).</summary>
    public int MaxConcurrentExecutions { get; set; } = 2;
    /// <summary>Максимальний розмір текстового файла для читання/запису (байт).</summary>
    public int MaxTextFileSizeBytes { get; set; } = 1048576;
    /// <summary>Максимальна кількість елементів у результаті (списки файлів, інструментів).</summary>
    public int MaxResultItems { get; set; } = 200;
    /// <summary>Підтвердження для операцій запису (рівень B) обов'язкове; вимкнути не можна.</summary>
    public bool RequireApprovalForWrites { get; set; } = true;
    /// <summary>Shell-інструменти не реалізовано в ADVANCED-01E; має бути false.</summary>
    public bool AllowShell { get; set; } = false;
    /// <summary>Запуск зовнішніх програм не реалізовано в ADVANCED-01E; має бути false.</summary>
    public bool AllowExternalExecutables { get; set; } = false;
    /// <summary>Мережеві інструменти не реалізовано в ADVANCED-01E; має бути false.</summary>
    public bool AllowNetwork { get; set; } = false;
    /// <summary>
    /// Доповнення Perception Readiness: інструменти сприйняття (аудіо/мовлення/камера/відео/vision/ML/пристрої)
    /// не активуються на етапі ADVANCED-01E; має бути false. Доступ до пристроїв не вмикається конфігурацією.
    /// </summary>
    public bool AllowPerception { get; set; } = false;
    /// <summary>Термін дії запиту підтвердження (секунди).</summary>
    public int ApprovalTimeoutSeconds { get; set; } = 120;
    /// <summary>Робоча область файлових інструментів: відносний шлях усередині кореня NOMAD.</summary>
    public string WorkspaceDir { get; set; } = "workspace/tools";
    /// <summary>Максимальна довжина текстового результату інструмента (символи).</summary>
    public int MaxResultChars { get; set; } = 20000;

    // ---- ADVANCED-01F: Filesystem &amp; Archives Engine (§12, §16, §22 ТЗ) ----
    /// <summary>Кошик NOMAD: відносний каталог усередині кореня NOMAD (недоступний для прямих файлових інструментів).</summary>
    public string TrashDir { get; set; } = "workspace/trash";
    /// <summary>Додаткові дозволені корені (відносні шляхи в межах кореня NOMAD); типово порожньо.</summary>
    public List<string> AdditionalAllowedRoots { get; set; } = new();
    /// <summary>Максимум записів архіву (захист від zip-бомб і надмірної кількості файлів).</summary>
    public int ArchiveMaxEntries { get; set; } = 10000;
    /// <summary>Максимальний сумарний розпакований розмір архіву (байт).</summary>
    public long ArchiveMaxTotalBytes { get; set; } = 268435456;
    /// <summary>Максимальний розмір одного запису архіву (байт).</summary>
    public long ArchiveMaxEntryBytes { get; set; } = 134217728;
    /// <summary>Максимальний коефіцієнт стиснення запису (захист від zip-бомб).</summary>
    public int ArchiveMaxCompressionRatio { get; set; } = 100;
    /// <summary>Максимальна глибина вкладеності шляху запису архіву.</summary>
    public int ArchiveMaxDepth { get; set; } = 16;
}

/// <summary>
/// Налаштування веб-модуля (ADVANCED-01G.1 — каркас WEB SEARCH &amp; BROWSER FOUNDATION).
/// Типово увімкнено лише явно позначений mock-провайдер (демонстраційні дані, не реальний пошук);
/// реальний мережевий транспорт не реалізовано. Усі шляхи/ліміти — без абсолютних шляхів поза коренем NOMAD.
/// </summary>
public sealed class WebConfig
{
    /// <summary>Чи увімкнено веб-модуль (каркас). Вимкнення → інструменти повертають WEB_DISABLED.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Провайдер пошуку/читання: "mock" (типово; явно позначені демонстраційні дані), "none" (без провайдера), "http" (реальний транспорт; у 01G.1 не реалізовано).</summary>
    public string Provider { get; set; } = "mock";
    /// <summary>Максимальна кількість результатів пошуку за замовчуванням.</summary>
    public int MaxResults { get; set; } = 5;
    /// <summary>Максимальна довжина пошукового запиту (символи).</summary>
    public int MaxQueryChars { get; set; } = 400;
    /// <summary>Тайм-аут однієї операції пошуку/читання (секунди).</summary>
    public int TimeoutSeconds { get; set; } = 15;
    /// <summary>Максимальний розмір відповіді (байт) для майбутнього транспорту.</summary>
    public int MaxResponseBytes { get; set; } = 2097152;
    /// <summary>Максимальна кількість перенаправлень (кожне перевіряється повторно).</summary>
    public int MaxRedirects { get; set; } = 5;
    /// <summary>Максимальна довжина тексту сторінки в результаті (символи).</summary>
    public int MaxTextChars { get; set; } = 20000;
    /// <summary>User-Agent для майбутнього HTTP-транспорту.</summary>
    public string UserAgent { get; set; } = "NOMAD-BI/2.1 (web-foundation; local)";
    public int BrowserCacheTtlMinutes { get; set; } = 1440;
    public int BrowserCacheMaxEntryBytes { get; set; } = 2 * 1024 * 1024;
    public int BrowserCacheMaxBytes { get; set; } = 100 * 1024 * 1024;
}

/// <summary>
/// GPU-01: конфігурація NOMAD GPU ENGINE (ТЗ §12). Типово вимкнений і режим CPU;
/// GPU є опціональним прискорювачем і не впливає на роботу NOMAD у CPU-only режимі.
/// </summary>
public sealed class GpuEngineConfig
{
    /// <summary>Чи увімкнено GPU ENGINE як прискорювач (типово false). Виявлення обладнання (/gpu info) доступне завжди.</summary>
    public bool Enabled { get; set; } = false;
    /// <summary>Режим обчислення: CPU (типово) / CPU-GPU / GPU / AUTO (ТЗ §4).</summary>
    public string Mode { get; set; } = "CPU";
    /// <summary>Бажаний backend: AUTO (типово) / CPU / OPENCL / VULKAN / CUDA / SYCL (ТЗ §6).</summary>
    public string PreferredBackend { get; set; } = "AUTO";
    /// <summary>Бажаний пристрій: AUTO (типово) або ідентифікатор пристрою.</summary>
    public string PreferredDevice { get; set; } = "AUTO";
    /// <summary>Повернення до CPU у разі помилки/несумісності GPU (типово true).</summary>
    public bool CpuFallback { get; set; } = true;
    /// <summary>Дозволити benchmark (запуск — лише вручну або за запитом; ніколи не автоматично).</summary>
    public bool BenchmarkEnabled { get; set; } = true;
    /// <summary>Запускати benchmark під час старту (типово false; ТЗ §9.5 — не запускати при кожному старті).</summary>
    public bool BenchmarkOnStartup { get; set; } = false;
    /// <summary>Дозволити експериментальні/legacy backend (типово false).</summary>
    public bool AllowExperimental { get; set; } = false;
    /// <summary>Кількість шарів моделі на GPU: "AUTO" (типово) або ціле число (ТЗ §7.3).</summary>
    public string GpuLayers { get; set; } = "AUTO";
    /// <summary>Тип KV-cache (GPU-04, ТЗ §7.3): AUTO (типово, f16 llama.cpp) або f32/f16/bf16/f8_e4m3/q8_0/q4_0/q4_1/iq4_nl/q5_0/q5_1.</summary>
    public string KvCacheType { get; set; } = "AUTO";
    /// <summary>Максимум одночасних GPU-операцій (ТЗ §10.5: початково 1).</summary>
    public int MaxConcurrentOperations { get; set; } = 1;
    /// <summary>Тайм-аут виявлення обладнання, мс (ТЗ §15.2).</summary>
    public int DetectTimeoutMs { get; set; } = 5000;
    /// <summary>Тайм-аут ініціалізації backend, мс (ТЗ §15.2).</summary>
    public int InitTimeoutMs { get; set; } = 30000;
    /// <summary>Тайм-аут benchmark, мс (ТЗ §15.2; NEQCS — не більше 300 000 мс на запуск).</summary>
    public int BenchmarkTimeoutMs { get; set; } = 300000;
    /// <summary>GPU-05: розмір контексту для benchmark-запуску (0 — AUTO: типовий 512, обмежений context_length моделі).</summary>
    public int BenchmarkContextSize { get; set; } = 512;
    /// <summary>GPU-05: кількість вимірюваних прогонів на кандидата (1–5; для оцінки стабільності).</summary>
    public int BenchmarkRuns { get; set; } = 2;
    /// <summary>GPU-05: максимум токенів генерації в одному прогоні benchmark (4–512).</summary>
    public int BenchmarkMaxTokens { get; set; } = 32;
    /// <summary>GPU-06: мінімальна вигода CPU-GPU над CPU у відсотках для вибору CPU-GPU в режимі AUTO (0–100; типово 5).</summary>
    public double AutoMinGainPercent { get; set; } = 5;
    /// <summary>Тайм-аут однієї GPU-операції, мс (ТЗ §15.2).</summary>
    public int OperationTimeoutMs { get; set; } = 300000;
    /// <summary>Тайм-аут коректного завершення GPU-процесу, мс (ТЗ §15.2).</summary>
    public int ProcessStopTimeoutMs { get; set; } = 5000;
    /// <summary>
    /// Wave 1: режим виконання BASIC / AUTO / MANUAL. Порожньо — явний вибір не зроблено (стан AUTO_DETECT:
    /// AUTO за наявності сумісного GPU і підтримуваного сценарію, інакше BASIC). Зберігається лише в
    /// config/nomad.local.json (overlay), базовий config/nomad.json не змінюється.
    /// </summary>
    public string ExecutionMode { get; set; } = "";
    /// <summary>
    /// Wave 1: джерело вибору режиму — AUTO_DETECT (автовизначення) або USER_SELECTED (явний вибір власника).
    /// </summary>
    public string SelectionSource { get; set; } = "";
    /// <summary>Wave 1: GPU Opportunity Detection у режимі AUTO (пошук корисної роботи для GPU, напр. embeddings).</summary>
    public bool OpportunityDetection { get; set; } = true;
    /// <summary>Wave 1: GpuMemoryResidency — облік резидентності моделей і безпечне вивантаження при тиску пам'яті.</summary>
    public bool ResidencyEnabled { get; set; } = true;
    /// <summary>Wave 1: допустиме відхилення p95 інтерактивного запиту з фоновим GPU-навантаженням, % (фіксується у звіті).</summary>
    public double InteractiveP95LimitPercent { get; set; } = 25;
    /// <summary>Wave 1: кількість прогрівних інтерактивних запитів у парному порівнянні p95 (0–20).</summary>
    public int PairedWarmupRequests { get; set; } = 1;
    /// <summary>Wave 1: кількість вимірюваних інтерактивних запитів на фазу парного порівняння p95 (1–50).</summary>
    public int PairedMeasuredRequests { get; set; } = 5;
    /// <summary>Wave 1: максимум токенів генерації на інтерактивний запит у парному порівнянні p95 (4–256).</summary>
    public int PairedMaxTokens { get; set; } = 16;
    /// <summary>Wave 1: тайм-аут одного інтерактивного запиту парного порівняння p95, мс (1000–300000).</summary>
    public int PairedTimeoutMs { get; set; } = 60000;
}

public sealed class ConfigLoadResult
{
    public required NomadConfig Config { get; init; }
    public required string BaseConfigPath { get; init; }
    public required string LocalConfigPath { get; init; }
    public required bool LocalConfigCreated { get; init; }
    public required bool LocalConfigPresent { get; init; }
    public required NomadPaths Paths { get; init; }
}

/// <summary>
/// Завантаження та перевірка портативної конфігурації NOMAD 2.1.
/// База: config/nomad.json (без секретів). Локальний overlay: config/nomad.local.json
/// (створюється під час першого запуску, не комітиться, не входить у portable-архів).
/// </summary>
public static class NomadConfigLoader
{
    private static readonly string[] SupportedLanguages = { "uk", "ru", "en" };
    private static readonly string[] SupportedResponseLanguages = { "auto", "uk", "ru", "en" };
    private static readonly string[] LoopbackHosts = { "127.0.0.1", "localhost", "::1" };
    private static readonly string[] ResourceProfiles = { "AUTO", "LOW_RESOURCE" };
    private static readonly string[] AiModes = { "AUTO", "BASIC", "MANUAL" };
    private static readonly string[] LogLevels = { "debug", "info", "warn", "error" };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static ConfigLoadResult Load(NomadPaths paths, bool createLocalIfMissing = true)
    {
        if (!File.Exists(paths.BaseConfigPath))
        {
            throw NomadException.Create(
                NomadErrorCodes.ConfigNotFound, ErrorCategory.Configuration,
                $"Не знайдено конфігурацію NOMAD: {paths.Display(paths.BaseConfigPath)}. " +
                "Відновіть файл config/nomad.json або розпакуйте portable-пакет повторно.",
                ErrorSeverity.Critical, true,
                new Dictionary<string, string> { ["path"] = paths.Display(paths.BaseConfigPath) });
        }

        var baseNode = ParseObject(paths.BaseConfigPath, paths);

        bool localCreated = false;
        var localPresent = File.Exists(paths.LocalConfigPath);
        if (!localPresent && createLocalIfMissing)
        {
            CreateDefaultLocalConfig(paths);
            localCreated = true;
            localPresent = true;
        }

        JsonObject? localNode = null;
        if (localPresent)
            localNode = ParseObject(paths.LocalConfigPath, paths);

        var merged = Merge(baseNode, localNode);

        NomadConfig? config;
        try
        {
            config = merged.Deserialize<NomadConfig>(ReadOptions);
        }
        catch (JsonException ex)
        {
            throw NomadException.Create(
                NomadErrorCodes.ConfigValidationFailed, ErrorCategory.Configuration,
                $"Не вдалося прочитати конфігурацію NOMAD: {ex.Message}",
                ErrorSeverity.Critical, true,
                new Dictionary<string, string> { ["config"] = paths.Display(paths.BaseConfigPath) }, ex);
        }

        if (config is null)
        {
            throw NomadException.Create(
                NomadErrorCodes.ConfigValidationFailed, ErrorCategory.Configuration,
                "Конфігурація NOMAD порожня або має некоректний формат.",
                ErrorSeverity.Critical, true);
        }

        Normalize(config);
        var errors = Validate(config);
        if (errors.Count > 0)
        {
            throw NomadException.Create(
                NomadErrorCodes.ConfigValidationFailed, ErrorCategory.Configuration,
                "Конфігурація NOMAD містить помилки: " + string.Join("; ", errors),
                ErrorSeverity.Critical, true,
                new Dictionary<string, string>
                {
                    ["config"] = paths.Display(paths.BaseConfigPath),
                    ["errors"] = errors.Count.ToString()
                });
        }

        var effectivePaths = paths.WithDataDir(config.Storage.DataDir);
        return new ConfigLoadResult
        {
            Config = config,
            BaseConfigPath = paths.BaseConfigPath,
            LocalConfigPath = paths.LocalConfigPath,
            LocalConfigCreated = localCreated,
            LocalConfigPresent = localPresent,
            Paths = effectivePaths
        };
    }

    private static JsonObject ParseObject(string path, NomadPaths paths)
    {
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (node is JsonObject obj) return obj;
            throw new JsonException("Очікувався JSON-об'єкт.");
        }
        catch (JsonException ex)
        {
            throw NomadException.Create(
                NomadErrorCodes.ConfigInvalidJson, ErrorCategory.Configuration,
                $"Файл конфігурації {paths.Display(path)} має некоректний JSON: {ex.Message}",
                ErrorSeverity.Critical, true,
                new Dictionary<string, string> { ["path"] = paths.Display(path) }, ex);
        }
        catch (IOException ex)
        {
            throw NomadException.Create(
                NomadErrorCodes.ConfigNotFound, ErrorCategory.Configuration,
                $"Не вдалося прочитати конфігурацію {paths.Display(path)}: {ex.Message}",
                ErrorSeverity.Critical, true,
                new Dictionary<string, string> { ["path"] = paths.Display(path) }, ex);
        }
    }

    private static JsonObject Merge(JsonObject baseNode, JsonObject? overlay)
    {
        if (overlay is null) return (JsonObject)baseNode.DeepClone();
        var result = (JsonObject)baseNode.DeepClone();
        foreach (var (key, value) in overlay)
        {
            if (value is JsonObject overlayChild &&
                result.TryGetPropertyValue(key, out var baseChild) && baseChild is JsonObject baseChildObj)
            {
                result[key] = Merge(baseChildObj, overlayChild);
            }
            else
            {
                result[key] = value?.DeepClone();
            }
        }
        return result;
    }

    private static void CreateDefaultLocalConfig(NomadPaths paths)
    {
        try
        {
            Directory.CreateDirectory(paths.ConfigDir);
            var tokenBytes = new byte[24]; // 48 hex-символів
            RandomNumberGenerator.Fill(tokenBytes);
            var token = Convert.ToHexString(tokenBytes).ToLowerInvariant();

            var local = new JsonObject
            {
                ["version"] = 1,
                ["api"] = new JsonObject { ["authToken"] = token }
            };

            var tempPath = paths.LocalConfigPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(tempPath, local.ToJsonString(WriteOptions) + Environment.NewLine, new UTF8Encoding(false));
            File.Move(tempPath, paths.LocalConfigPath, overwrite: false);
        }
        catch (Exception ex) when (ex is not NomadException)
        {
            throw NomadException.Create(
                NomadErrorCodes.ConfigWriteFailed, ErrorCategory.Configuration,
                $"Не вдалося створити локальну конфігурацію {paths.Display(paths.LocalConfigPath)}: {ex.Message}",
                ErrorSeverity.High, true,
                new Dictionary<string, string> { ["path"] = paths.Display(paths.LocalConfigPath) }, ex);
        }
    }

    /// <summary>
    /// GPU-03: зберігає явно змінений власником режим GPU ENGINE (gpuEngine.mode) у локальний overlay
    /// config/nomad.local.json, не змінюючи інших ключів. Базова конфігурація config/nomad.json не змінюється.
    /// </summary>
    public static void SaveGpuEngineMode(string localConfigPath, string mode)
    {
        var normalized = (mode ?? "").Trim().ToUpperInvariant();
        if (!GpuModesAllowed.Contains(normalized))
            throw new ArgumentException($"Недозволений режим GPU ENGINE: '{mode}'.", nameof(mode));

        JsonObject root;
        if (File.Exists(localConfigPath))
        {
            var text = File.ReadAllText(localConfigPath, Encoding.UTF8);
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            root = node as JsonObject ?? new JsonObject();
        }
        else
        {
            root = new JsonObject { ["version"] = 1 };
        }

        if (root["gpuEngine"] is not JsonObject gpu)
        {
            gpu = new JsonObject();
            root["gpuEngine"] = gpu;
        }
        gpu["mode"] = normalized;
        // Legacy-режим знімає явний вибір Wave 1, щоб після перезапуску діяв саме він.
        gpu.Remove("executionMode");
        gpu.Remove("selectionSource");

        var dir = Path.GetDirectoryName(localConfigPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tempPath = localConfigPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tempPath, root.ToJsonString(WriteOptions) + Environment.NewLine, new UTF8Encoding(false));
        File.Move(tempPath, localConfigPath, overwrite: true);
    }

    /// <summary>
    /// Wave 1: зберігає явно вибраний власником режим виконання (BASIC / AUTO / MANUAL) у локальний overlay
    /// config/nomad.local.json: gpuEngine.executionMode, gpuEngine.selectionSource=USER_SELECTED і сумісний
    /// legacy-режим gpuEngine.mode (BASIC→CPU, AUTO→AUTO, MANUAL→GPU). Базовий config/nomad.json не змінюється;
    /// інші ключі overlay зберігаються.
    /// </summary>
    public static void SaveGpuExecutionMode(string localConfigPath, string executionMode)
    {
        var normalized = (executionMode ?? "").Trim().ToUpperInvariant();
        if (normalized is not ("BASIC" or "AUTO" or "MANUAL"))
            throw new ArgumentException($"Недозволений режим виконання: '{executionMode}'.", nameof(executionMode));
        var legacy = normalized switch { "BASIC" => "CPU", "MANUAL" => "GPU", _ => "AUTO" };

        JsonObject root;
        if (File.Exists(localConfigPath))
        {
            var text = File.ReadAllText(localConfigPath, Encoding.UTF8);
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            root = node as JsonObject ?? new JsonObject();
        }
        else
        {
            root = new JsonObject { ["version"] = 1 };
        }

        if (root["gpuEngine"] is not JsonObject gpu)
        {
            gpu = new JsonObject();
            root["gpuEngine"] = gpu;
        }
        gpu["executionMode"] = normalized;
        gpu["selectionSource"] = "USER_SELECTED";
        gpu["mode"] = legacy;

        var dir = Path.GetDirectoryName(localConfigPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tempPath = localConfigPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tempPath, root.ToJsonString(WriteOptions) + Environment.NewLine, new UTF8Encoding(false));
        File.Move(tempPath, localConfigPath, overwrite: true);
    }

    private static void Normalize(NomadConfig config)
    {
        config.General ??= new GeneralConfig();
        config.Api ??= new ApiConfig();
        config.Resources ??= new ResourcesConfig();
        config.Ai ??= new AiConfig();
        config.Storage ??= new StorageConfig();
        config.Security ??= new SecurityConfig();
        config.Logging ??= new LoggingConfig();
        config.Chat ??= new ChatConfig();
        config.Embedding ??= new EmbeddingConfig();
        config.MemorySuggestions ??= new MemorySuggestionsConfig();
        config.Translation ??= new TranslationConfig();
        config.ToolBroker ??= new ToolBrokerConfig();
        config.Web ??= new WebConfig();
        config.GpuEngine ??= new GpuEngineConfig();

        config.General.InstanceName = (config.General.InstanceName ?? "NOMAD").Trim();
        config.General.UiLanguage = (config.General.UiLanguage ?? "uk").Trim().ToLowerInvariant();
        config.General.ResponseLanguage = (config.General.ResponseLanguage ?? "auto").Trim().ToLowerInvariant();
        config.Api.Host = (config.Api.Host ?? "127.0.0.1").Trim();
        config.Api.AuthToken = (config.Api.AuthToken ?? "").Trim();
        config.Resources.Profile = (config.Resources.Profile ?? "AUTO").Trim().ToUpperInvariant();
        config.Ai.DefaultMode = (config.Ai.DefaultMode ?? "AUTO").Trim().ToUpperInvariant();
        config.Ai.ModelsDirectories ??= new List<string>();
        config.Ai.RuntimePath = (config.Ai.RuntimePath ?? "").Trim();
        config.Security.AllowedRoots ??= new List<string>();
        config.Storage.DataDir = (config.Storage.DataDir ?? "data").Trim();
        config.Logging.Level = (config.Logging.Level ?? "info").Trim().ToLowerInvariant();
        config.Embedding.Mode = (config.Embedding.Mode ?? "AUTO").Trim().ToUpperInvariant();
        config.Embedding.ModelPath = (config.Embedding.ModelPath ?? "").Trim();
        config.Embedding.RuntimePath = (config.Embedding.RuntimePath ?? "").Trim();
        config.Embedding.ModelsDirectories ??= new List<string>();
        config.Translation.DefaultSourceLanguage = (config.Translation.DefaultSourceLanguage ?? "auto").Trim().ToLowerInvariant();
        config.Translation.DefaultTargetLanguage = (config.Translation.DefaultTargetLanguage ?? "uk").Trim().ToLowerInvariant();
        config.Translation.DefaultEngine = (config.Translation.DefaultEngine ?? "auto").Trim().ToLowerInvariant();
        config.Translation.GlossaryPath = (config.Translation.GlossaryPath ?? "").Trim();
        config.ToolBroker.WorkspaceDir = (config.ToolBroker.WorkspaceDir ?? "").Trim();
        config.Web.Provider = (config.Web.Provider ?? "").Trim().ToLowerInvariant();
        config.Web.UserAgent = (config.Web.UserAgent ?? "").Trim();
        config.GpuEngine.Mode = (config.GpuEngine.Mode ?? "CPU").Trim().ToUpperInvariant();
        config.GpuEngine.PreferredBackend = (config.GpuEngine.PreferredBackend ?? "AUTO").Trim().ToUpperInvariant();
        config.GpuEngine.PreferredDevice = (config.GpuEngine.PreferredDevice ?? "AUTO").Trim();
        config.GpuEngine.GpuLayers = (config.GpuEngine.GpuLayers ?? "AUTO").Trim().ToUpperInvariant();
        config.GpuEngine.ExecutionMode = (config.GpuEngine.ExecutionMode ?? "").Trim().ToUpperInvariant();
        config.GpuEngine.SelectionSource = (config.GpuEngine.SelectionSource ?? "").Trim().ToUpperInvariant();
        // Wave 1: заданий executionMode без джерела (або зі старим AUTO_DETECT) означає явний вибір власника;
        // без executionMode стан завжди AUTO_DETECT.
        config.GpuEngine.SelectionSource = config.GpuEngine.ExecutionMode.Length == 0
            ? "AUTO_DETECT"
            : "USER_SELECTED";
    }

    private static List<string> Validate(NomadConfig config)
    {
        var errors = new List<string>();

        if (config.Version != 1)
            errors.Add($"version: підтримується лише версія 1 (отримано {config.Version})");

        if (config.General.InstanceName.Length is 0 or > 64)
            errors.Add("general.instanceName: має містити від 1 до 64 символів");

        if (!SupportedLanguages.Contains(config.General.UiLanguage))
            errors.Add($"general.uiLanguage: дозволено {string.Join("/", SupportedLanguages)} (отримано '{config.General.UiLanguage}')");

        if (!SupportedResponseLanguages.Contains(config.General.ResponseLanguage))
            errors.Add($"general.responseLanguage: дозволено {string.Join("/", SupportedResponseLanguages)} (отримано '{config.General.ResponseLanguage}')");

        if (!LoopbackHosts.Contains(config.Api.Host, StringComparer.OrdinalIgnoreCase))
            errors.Add($"api.host: дозволено лише loopback ({string.Join(", ", LoopbackHosts)}); отримано '{config.Api.Host}'");

        if (config.Api.AllowLan)
            errors.Add("api.allowLan: доступ із локальної мережі заборонено у FOUNDATION (має бути false)");

        if (config.Api.Port is < 1024 or > 65535)
            errors.Add($"api.port: має бути в діапазоні 1024–65535 (отримано {config.Api.Port})");

        if (config.Api.AuthToken.Length is > 0 and < 16)
            errors.Add("api.authToken: якщо задано, має містити щонайменше 16 символів");

        if (!ResourceProfiles.Contains(config.Resources.Profile))
            errors.Add($"resources.profile: дозволено {string.Join("/", ResourceProfiles)} (отримано '{config.Resources.Profile}')");

        if (config.Resources.CpuLimitPercent is < 5 or > 100)
            errors.Add($"resources.cpuLimitPercent: має бути в діапазоні 5–100 (100 = без штучного обмеження; отримано {config.Resources.CpuLimitPercent})");

        if (config.Resources.RamReservePercent is < 0 or > 60)
            errors.Add($"resources.ramReservePercent: має бути в діапазоні 0–60 (0 = адаптивний резерв; отримано {config.Resources.RamReservePercent})");

        if (config.Resources.DiskReserveGb is < 0 or > 100000)
            errors.Add($"resources.diskReserveGb: має бути в діапазоні 0–100000 (0 = адаптивний захист від переповнення; отримано {config.Resources.DiskReserveGb})");

        if (!AiModes.Contains(config.Ai.DefaultMode))
            errors.Add($"ai.defaultMode: дозволено {string.Join("/", AiModes)} (отримано '{config.Ai.DefaultMode}')");

        if (config.Ai.ModelsDirectories.Count > 16)
            errors.Add("ai.modelsDirectories: максимум 16 каталогів");
        foreach (var dir in config.Ai.ModelsDirectories)
        {
            if (string.IsNullOrWhiteSpace(dir))
                errors.Add("ai.modelsDirectories: порожній шлях каталогу");
            else if (dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                errors.Add($"ai.modelsDirectories: некоректний шлях '{dir}'");
        }

        if (config.Ai.RuntimePath.Length > 0 &&
            (config.Ai.RuntimePath.Length > 400 || config.Ai.RuntimePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0))
            errors.Add($"ai.runtimePath: некоректний шлях '{config.Ai.RuntimePath}'");

        if (config.Ai.ContextSize is < 512 or > 32768)
            errors.Add($"ai.contextSize: має бути в діапазоні 512–32768 (отримано {config.Ai.ContextSize})");

        if (string.IsNullOrWhiteSpace(config.Storage.DataDir))
            errors.Add("storage.dataDir: не може бути порожнім");
        else if (Path.IsPathRooted(config.Storage.DataDir) ||
                 config.Storage.DataDir.Split('/', '\\').Any(p => p.Trim() == ".."))
            errors.Add($"storage.dataDir: має бути відносним шляхом усередині кореня NOMAD (отримано '{config.Storage.DataDir}')");

        foreach (var allowed in config.Security.AllowedRoots)
        {
            if (string.IsNullOrWhiteSpace(allowed))
                errors.Add("security.allowedRoots: порожній шлях");
            else if (Path.IsPathRooted(allowed) || allowed.Split('/', '\\').Any(p => p.Trim() == ".."))
                errors.Add($"security.allowedRoots: дозволено лише відносні шляхи всередині кореня NOMAD (отримано '{allowed}')");
        }

        if (!LogLevels.Contains(config.Logging.Level))
            errors.Add($"logging.level: дозволено {string.Join("/", LogLevels)} (отримано '{config.Logging.Level}')");

        if (config.Logging.RetentionDays is < 1 or > 365)
            errors.Add($"logging.retentionDays: має бути в діапазоні 1–365 (отримано {config.Logging.RetentionDays})");

        if (config.Logging.MaxFileSizeMb is < 1 or > 100)
            errors.Add($"logging.maxFileSizeMb: має бути в діапазоні 1–100 (отримано {config.Logging.MaxFileSizeMb})");

        if (config.Logging.DedupeSeconds is < 0 or > 3600)
            errors.Add($"logging.dedupeSeconds: має бути в діапазоні 0–3600 (отримано {config.Logging.DedupeSeconds})");

        if (config.Chat.MaxHistoryTokens is < 256 or > 8192)
            errors.Add($"chat.maxHistoryTokens: має бути в діапазоні 256–8192 (отримано {config.Chat.MaxHistoryTokens})");

        if (config.Chat.MaxDocumentBytes is < 1024 or > 5242880)
            errors.Add($"chat.maxDocumentBytes: має бути в діапазоні 1024–5242880 (отримано {config.Chat.MaxDocumentBytes})");

        if (config.Chat.MaxUploadBytes is < 1048576 or > 67108864)
            errors.Add($"chat.maxUploadBytes: має бути в діапазоні 1048576–67108864 (отримано {config.Chat.MaxUploadBytes})");

        if (config.Chat.MaxExtractedChars is < 10000 or > 20000000)
            errors.Add($"chat.maxExtractedChars: має бути в діапазоні 10000–20000000 (отримано {config.Chat.MaxExtractedChars})");

        if (config.Chat.MaxMessageChars is < 100 or > 20000)
            errors.Add($"chat.maxMessageChars: має бути в діапазоні 100–20000 (отримано {config.Chat.MaxMessageChars})");

        ValidateEmbedding(config.Embedding, errors);
        ValidateTranslation(config.Translation, errors);
        ValidateToolBroker(config.ToolBroker, errors, config.Web.Provider == "http");
        ValidateWeb(config.Web, errors);
        ValidateGpuEngine(config.GpuEngine, errors);
        if (!config.MemorySuggestions.RequireUserApproval)
            errors.Add("memorySuggestions.requireUserApproval: обов'язкове підтвердження користувача не можна вимкнути (має бути true)");
        return errors;
    }

    private static readonly string[] TranslationSourceLanguages = { "auto", "uk", "ru", "en" };
    private static readonly string[] TranslationTargetLanguages = { "uk", "ru", "en" };
    private static readonly string[] TranslationEngines = { "auto", "local-llm", "none" };

    private static void ValidateTranslation(TranslationConfig t, List<string> errors)
    {
        if (t.AllowCloud)
            errors.Add("translation.allowCloud: хмарний переклад заборонено (має бути false)");
        if (!TranslationSourceLanguages.Contains(t.DefaultSourceLanguage))
            errors.Add($"translation.defaultSourceLanguage: дозволено {string.Join("/", TranslationSourceLanguages)} (отримано '{t.DefaultSourceLanguage}')");
        if (!TranslationTargetLanguages.Contains(t.DefaultTargetLanguage))
            errors.Add($"translation.defaultTargetLanguage: дозволено {string.Join("/", TranslationTargetLanguages)} (отримано '{t.DefaultTargetLanguage}')");
        if (!TranslationEngines.Contains(t.DefaultEngine))
            errors.Add($"translation.defaultEngine: дозволено {string.Join("/", TranslationEngines)} (отримано '{t.DefaultEngine}')");
        if (t.MaxInputCharacters is < 100 or > 200000)
            errors.Add($"translation.maxInputCharacters: має бути в діапазоні 100–200000 (отримано {t.MaxInputCharacters})");
        if (t.MaxConcurrentRequests is < 1 or > 8)
            errors.Add($"translation.maxConcurrentRequests: має бути в діапазоні 1–8 (отримано {t.MaxConcurrentRequests})");
        if (t.TimeoutSeconds is < 5 or > 120)
            errors.Add($"translation.timeoutSeconds: має бути в діапазоні 5–120 (отримано {t.TimeoutSeconds})");
        if (t.ChunkCharacters is < 200 or > 8000)
            errors.Add($"translation.chunkCharacters: має бути в діапазоні 200–8000 (отримано {t.ChunkCharacters})");
        if (t.MaxDocumentCharacters is < 1000 or > 2000000)
            errors.Add($"translation.maxDocumentCharacters: має бути в діапазоні 1000–2000000 (отримано {t.MaxDocumentCharacters})");
        if (t.GlossaryPath.Length > 400 || t.GlossaryPath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            errors.Add($"translation.glossaryPath: некоректний шлях '{t.GlossaryPath}'");
        else if (t.GlossaryPath.Length > 0 && (Path.IsPathRooted(t.GlossaryPath) || t.GlossaryPath.Split('/', '\\').Any(p => p.Trim() == "..")))
            errors.Add($"translation.glossaryPath: дозволено лише відносний шлях усередині кореня NOMAD (отримано '{t.GlossaryPath}')");
    }

    private static void ValidateToolBroker(ToolBrokerConfig t, List<string> errors, bool webHttpProvider)
    {
        if (t.DefaultTimeoutMs is < 500 or > 120000)
            errors.Add($"toolBroker.defaultTimeoutMs: має бути в діапазоні 500–120000 (отримано {t.DefaultTimeoutMs})");
        if (t.MaxConcurrentExecutions is < 1 or > 8)
            errors.Add($"toolBroker.maxConcurrentExecutions: має бути в діапазоні 1–8 (отримано {t.MaxConcurrentExecutions})");
        if (t.MaxTextFileSizeBytes is < 1024 or > 16777216)
            errors.Add($"toolBroker.maxTextFileSizeBytes: має бути в діапазоні 1024–16777216 (отримано {t.MaxTextFileSizeBytes})");
        if (t.MaxResultItems is < 1 or > 2000)
            errors.Add($"toolBroker.maxResultItems: має бути в діапазоні 1–2000 (отримано {t.MaxResultItems})");
        if (!t.RequireApprovalForWrites)
            errors.Add("toolBroker.requireApprovalForWrites: підтвердження для операцій запису не можна вимкнути (має бути true)");
        if (t.AllowShell)
            errors.Add("toolBroker.allowShell: shell-інструменти заборонено на етапі ADVANCED-01E (має бути false)");
        if (t.AllowExternalExecutables)
            errors.Add("toolBroker.allowExternalExecutables: запуск зовнішніх програм заборонено на етапі ADVANCED-01E (має бути false)");
        // ADVANCED-01G.2: allowNetwork=true дозволено лише для явного реального веб-транспорту (web.provider=http);
        // типово provider=mock і allowNetwork=false; за інших провайдерів мережевий дозвіл, як і раніше, заборонено.
        if (t.AllowNetwork && !webHttpProvider)
            errors.Add("toolBroker.allowNetwork: мережевий доступ дозволено лише за явного web.provider=http (інакше має бути false)");
        if (t.AllowPerception)
            errors.Add("toolBroker.allowPerception: інструменти сприйняття (аудіо/камера/відео/vision/ML/пристрої) не активуються на етапі ADVANCED-01E (має бути false)");
        if (t.ApprovalTimeoutSeconds is < 10 or > 3600)
            errors.Add($"toolBroker.approvalTimeoutSeconds: має бути в діапазоні 10–3600 (отримано {t.ApprovalTimeoutSeconds})");
        if (t.MaxResultChars is < 500 or > 200000)
            errors.Add($"toolBroker.maxResultChars: має бути в діапазоні 500–200000 (отримано {t.MaxResultChars})");
        if (string.IsNullOrWhiteSpace(t.WorkspaceDir))
            errors.Add("toolBroker.workspaceDir: не може бути порожнім");
        else if (Path.IsPathRooted(t.WorkspaceDir) || t.WorkspaceDir.Split('/', '\\').Any(p => p.Trim() == ".."))
            errors.Add($"toolBroker.workspaceDir: дозволено лише відносний шлях усередині кореня NOMAD (отримано '{t.WorkspaceDir}')");

        // ADVANCED-01F: кошик, додаткові дозволені корені та ліміти архівів.
        if (string.IsNullOrWhiteSpace(t.TrashDir))
            errors.Add("toolBroker.trashDir: не може бути порожнім");
        else if (Path.IsPathRooted(t.TrashDir) || t.TrashDir.Split('/', '\\').Any(p => p.Trim() is ".." or "."))
            errors.Add($"toolBroker.trashDir: дозволено лише відносний шлях усередині кореня NOMAD (отримано '{t.TrashDir}')");
        if (t.TrashDir == t.WorkspaceDir)
            errors.Add("toolBroker.trashDir: не може збігатися з workspaceDir");
        if (t.AdditionalAllowedRoots is not null)
        {
            foreach (var root in t.AdditionalAllowedRoots)
            {
                if (string.IsNullOrWhiteSpace(root))
                {
                    errors.Add("toolBroker.additionalAllowedRoots: порожній елемент заборонено");
                    continue;
                }
                if (Path.IsPathRooted(root) || root.Split('/', '\\').Any(p => p.Trim() is ".." or ".") || root.Contains(':'))
                    errors.Add($"toolBroker.additionalAllowedRoots: дозволено лише відносний шлях усередині кореня NOMAD (отримано '{root}')");
                else if (IsProtectedNomadTopLevel(root))
                    errors.Add($"toolBroker.additionalAllowedRoots: '{root}' є системним каталогом NOMAD і не може бути дозволеним коренем");
            }
        }
        if (t.ArchiveMaxEntries is < 1 or > 100000)
            errors.Add($"toolBroker.archiveMaxEntries: має бути в діапазоні 1–100000 (отримано {t.ArchiveMaxEntries})");
        if (t.ArchiveMaxTotalBytes is < 1048576 or > 10737418240)
            errors.Add($"toolBroker.archiveMaxTotalBytes: має бути в діапазоні 1 МБ–10 ГБ (отримано {t.ArchiveMaxTotalBytes})");
        if (t.ArchiveMaxEntryBytes is < 1048576 or > 10737418240)
            errors.Add($"toolBroker.archiveMaxEntryBytes: має бути в діапазоні 1 МБ–10 ГБ (отримано {t.ArchiveMaxEntryBytes})");
        if (t.ArchiveMaxCompressionRatio is < 2 or > 10000)
            errors.Add($"toolBroker.archiveMaxCompressionRatio: має бути в діапазоні 2–10000 (отримано {t.ArchiveMaxCompressionRatio})");
        if (t.ArchiveMaxDepth is < 1 or > 64)
            errors.Add($"toolBroker.archiveMaxDepth: має бути в діапазоні 1–64 (отримано {t.ArchiveMaxDepth})");
    }

    private static readonly string[] WebProviders = { "mock", "none", "http" };

    private static void ValidateWeb(WebConfig w, List<string> errors)
    {
        var provider = (w.Provider ?? "").Trim().ToLowerInvariant();
        if (!WebProviders.Contains(provider))
            errors.Add($"web.provider: дозволено {string.Join("/", WebProviders)} (отримано '{w.Provider}')");
        if (w.MaxResults is < 1 or > 50)
            errors.Add($"web.maxResults: має бути в діапазоні 1–50 (отримано {w.MaxResults})");
        if (w.MaxQueryChars is < 10 or > 2000)
            errors.Add($"web.maxQueryChars: має бути в діапазоні 10–2000 (отримано {w.MaxQueryChars})");
        if (w.TimeoutSeconds is < 1 or > 60)
            errors.Add($"web.timeoutSeconds: має бути в діапазоні 1–60 (отримано {w.TimeoutSeconds})");
        if (w.MaxResponseBytes is < 65536 or > 16777216)
            errors.Add($"web.maxResponseBytes: має бути в діапазоні 65536–16777216 (отримано {w.MaxResponseBytes})");
        if (w.MaxRedirects is < 0 or > 10)
            errors.Add($"web.maxRedirects: має бути в діапазоні 0–10 (отримано {w.MaxRedirects})");
        if (w.MaxTextChars is < 100 or > 200000)
            errors.Add($"web.maxTextChars: має бути в діапазоні 100–200000 (отримано {w.MaxTextChars})");
        if (w.BrowserCacheTtlMinutes is < 1 or > 43200 ||
            w.BrowserCacheMaxEntryBytes is < 4096 or > 16777216 ||
            w.BrowserCacheMaxBytes < w.BrowserCacheMaxEntryBytes || w.BrowserCacheMaxBytes > 1073741824)
            errors.Add("web.browserCache: TTL 1–43200 хв, запис 4 KiB–16 MiB, загальний ліміт від розміру запису до 1 GiB.");
        if (string.IsNullOrWhiteSpace(w.UserAgent) || w.UserAgent.Length > 200 || w.UserAgent.IndexOfAny(new[] { '\r', '\n' }) >= 0)
            errors.Add("web.userAgent: має бути непорожній однорядковий рядок до 200 символів");
    }

    private static readonly string[] GpuModesAllowed = { "CPU", "CPU-GPU", "GPU", "AUTO" };
    private static readonly string[] GpuBackendsAllowed = { "AUTO", "CPU", "OPENCL", "VULKAN", "CUDA", "SYCL" };
    private static readonly string[] GpuKvCacheAllowed = { "AUTO", "f32", "f16", "bf16", "f8_e4m3", "q8_0", "q4_0", "q4_1", "iq4_nl", "q5_0", "q5_1" };

    private static void ValidateGpuEngine(GpuEngineConfig g, List<string> errors)
    {
        if (!GpuModesAllowed.Contains(g.Mode))
            errors.Add($"gpuEngine.mode: дозволено {string.Join("/", GpuModesAllowed)} (отримано '{g.Mode}')");
        if (!GpuBackendsAllowed.Contains(g.PreferredBackend))
            errors.Add($"gpuEngine.preferredBackend: дозволено {string.Join("/", GpuBackendsAllowed)} (отримано '{g.PreferredBackend}')");
        if (string.IsNullOrWhiteSpace(g.PreferredDevice) || g.PreferredDevice.Length > 100)
            errors.Add("gpuEngine.preferredDevice: має бути непорожній рядок до 100 символів (типово AUTO)");
        if (!string.Equals(g.GpuLayers, "AUTO", StringComparison.Ordinal) &&
            !(int.TryParse(g.GpuLayers, out var layers) && layers is >= 0 and <= 999))
            errors.Add($"gpuEngine.gpuLayers: дозволено AUTO або ціле число 0–999 (отримано '{g.GpuLayers}')");
        if (string.IsNullOrWhiteSpace(g.KvCacheType) ||
            !GpuKvCacheAllowed.Contains(g.KvCacheType.Trim(), StringComparer.OrdinalIgnoreCase))
            errors.Add($"gpuEngine.kvCacheType: дозволено {string.Join("/", GpuKvCacheAllowed)} (отримано '{g.KvCacheType}')");
        if (g.MaxConcurrentOperations is < 1 or > 8)
            errors.Add($"gpuEngine.maxConcurrentOperations: має бути в діапазоні 1–8 (отримано {g.MaxConcurrentOperations})");
        if (g.DetectTimeoutMs is < 100 or > 60000)
            errors.Add($"gpuEngine.detectTimeoutMs: має бути в діапазоні 100–60000 (отримано {g.DetectTimeoutMs})");
        if (g.InitTimeoutMs is < 1000 or > 600000)
            errors.Add($"gpuEngine.initTimeoutMs: має бути в діапазоні 1000–600000 (отримано {g.InitTimeoutMs})");
        if (g.BenchmarkTimeoutMs is < 1000 or > 600000)
            errors.Add($"gpuEngine.benchmarkTimeoutMs: має бути в діапазоні 1000–600000 (отримано {g.BenchmarkTimeoutMs})");
        if (g.BenchmarkContextSize is < 0 or > 32768)
            errors.Add($"gpuEngine.benchmarkContextSize: має бути в діапазоні 0–32768 (0 — AUTO; отримано {g.BenchmarkContextSize})");
        if (g.BenchmarkRuns is < 1 or > 5)
            errors.Add($"gpuEngine.benchmarkRuns: має бути в діапазоні 1–5 (отримано {g.BenchmarkRuns})");
        if (g.BenchmarkMaxTokens is < 4 or > 512)
            errors.Add($"gpuEngine.benchmarkMaxTokens: має бути в діапазоні 4–512 (отримано {g.BenchmarkMaxTokens})");
        if (double.IsNaN(g.AutoMinGainPercent) || double.IsInfinity(g.AutoMinGainPercent) || g.AutoMinGainPercent is < 0 or > 100)
            errors.Add($"gpuEngine.autoMinGainPercent: має бути в діапазоні 0–100 (отримано {g.AutoMinGainPercent.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
        if (g.OperationTimeoutMs is < 1000 or > 600000)
            errors.Add($"gpuEngine.operationTimeoutMs: має бути в діапазоні 1000–600000 (отримано {g.OperationTimeoutMs})");
        if (g.ProcessStopTimeoutMs is < 500 or > 60000)
            errors.Add($"gpuEngine.processStopTimeoutMs: має бути в діапазоні 500–60000 (отримано {g.ProcessStopTimeoutMs})");
        if (g.ExecutionMode.Length > 0 && g.ExecutionMode is not ("BASIC" or "AUTO" or "MANUAL"))
            errors.Add($"gpuEngine.executionMode: дозволено BASIC/AUTO/MANUAL або порожньо (отримано '{g.ExecutionMode}')");
        if (g.SelectionSource is not ("AUTO_DETECT" or "USER_SELECTED"))
            errors.Add($"gpuEngine.selectionSource: дозволено AUTO_DETECT/USER_SELECTED (отримано '{g.SelectionSource}')");
        if (g.SelectionSource == "USER_SELECTED" && g.ExecutionMode.Length == 0)
            errors.Add("gpuEngine.selectionSource=USER_SELECTED вимагає gpuEngine.executionMode (BASIC/AUTO/MANUAL)");
        if (double.IsNaN(g.InteractiveP95LimitPercent) || double.IsInfinity(g.InteractiveP95LimitPercent) ||
            g.InteractiveP95LimitPercent is < 0 or > 1000)
            errors.Add($"gpuEngine.interactiveP95LimitPercent: має бути в діапазоні 0–1000 (отримано {g.InteractiveP95LimitPercent.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
        if (g.PairedWarmupRequests is < 0 or > 20)
            errors.Add($"gpuEngine.pairedWarmupRequests: має бути в діапазоні 0–20 (отримано {g.PairedWarmupRequests})");
        if (g.PairedMeasuredRequests is < 1 or > 50)
            errors.Add($"gpuEngine.pairedMeasuredRequests: має бути в діапазоні 1–50 (отримано {g.PairedMeasuredRequests})");
        if (g.PairedMaxTokens is < 4 or > 256)
            errors.Add($"gpuEngine.pairedMaxTokens: має бути в діапазоні 4–256 (отримано {g.PairedMaxTokens})");
        if (g.PairedTimeoutMs is < 1000 or > 300000)
            errors.Add($"gpuEngine.pairedTimeoutMs: має бути в діапазоні 1000–300000 (отримано {g.PairedTimeoutMs})");
    }

    private static readonly string[] ProtectedNomadTopLevel =
    {
        "data", "config", "logs", "backups", "tools", "src", "tests", "web", "docs", "app", ".git", ".workbuddy-ai"
    };

    private static bool IsProtectedNomadTopLevel(string relativePath)
    {
        var first = relativePath.Replace('\\', '/').Trim('/').Split('/')[0];
        return ProtectedNomadTopLevel.Contains(first, StringComparer.OrdinalIgnoreCase);
    }

    private static readonly string[] EmbeddingModes = { "AUTO", "FTS_ONLY", "SEMANTIC_ONLY", "HYBRID" };

    private static void ValidateEmbedding(EmbeddingConfig e, List<string> errors)
    {
        if (!EmbeddingModes.Contains(e.Mode))
            errors.Add($"embedding.mode: дозволено {string.Join("/", EmbeddingModes)} (отримано '{e.Mode}')");
        if (e.ModelsDirectories.Count > 16)
            errors.Add("embedding.modelsDirectories: максимум 16 каталогів");
        foreach (var dir in e.ModelsDirectories)
        {
            if (string.IsNullOrWhiteSpace(dir)) errors.Add("embedding.modelsDirectories: порожній шлях каталогу");
            else if (dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0) errors.Add($"embedding.modelsDirectories: некоректний шлях '{dir}'");
        }
        if (e.ModelPath.Length > 0 && (e.ModelPath.Length > 400 || e.ModelPath.IndexOfAny(Path.GetInvalidPathChars()) >= 0))
            errors.Add($"embedding.modelPath: некоректний шлях '{e.ModelPath}'");
        if (e.RuntimePath.Length > 0 && (e.RuntimePath.Length > 400 || e.RuntimePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0))
            errors.Add($"embedding.runtimePath: некоректний шлях '{e.RuntimePath}'");
        if (e.ContextSize is < 512 or > 8192)
            errors.Add($"embedding.contextSize: має бути в діапазоні 512–8192 (отримано {e.ContextSize})");
        if (e.BatchSize is < 1 or > 32)
            errors.Add($"embedding.batchSize: має бути в діапазоні 1–32 (отримано {e.BatchSize})");
        if (e.ChunkChars is < 200 or > 4000)
            errors.Add($"embedding.chunkChars: має бути в діапазоні 200–4000 (отримано {e.ChunkChars})");
        if (e.ChunkOverlap < 0 || e.ChunkOverlap >= e.ChunkChars)
            errors.Add($"embedding.chunkOverlap: має бути від 0 до chunkChars (отримано {e.ChunkOverlap})");
        if (e.MaxChunksPerSource is < 1 or > 5000)
            errors.Add($"embedding.maxChunksPerSource: має бути в діапазоні 1–5000 (отримано {e.MaxChunksPerSource})");
        if (e.MaxQueueSize is < 16 or > 100000)
            errors.Add($"embedding.maxQueueSize: має бути в діапазоні 16–100000 (отримано {e.MaxQueueSize})");
        if (e.RrfK is < 1 or > 1000)
            errors.Add($"embedding.rrfK: має бути в діапазоні 1–1000 (отримано {e.RrfK})");
        if (e.FtsWeight is < 0 or > 10 || double.IsNaN(e.FtsWeight))
            errors.Add($"embedding.ftsWeight: має бути в діапазоні 0–10 (отримано {e.FtsWeight})");
        if (e.SemanticWeight is < 0 or > 10 || double.IsNaN(e.SemanticWeight))
            errors.Add($"embedding.semanticWeight: має бути в діапазоні 0–10 (отримано {e.SemanticWeight})");
        if (e.MinSemanticSimilarity is < -1 or > 1 || double.IsNaN(e.MinSemanticSimilarity))
            errors.Add($"embedding.minSemanticSimilarity: має бути в діапазоні -1–1 (отримано {e.MinSemanticSimilarity})");
    }
}
