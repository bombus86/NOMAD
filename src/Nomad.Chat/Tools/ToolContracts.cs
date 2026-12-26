using System.Text.Json;
using System.Text.Json.Nodes;
using Nomad.Chat.Web;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Chat.Tools;

// ==================== довідники (ADVANCED-01E) ====================

/// <summary>Рівні ризику інструментів: та сама модель BALANCED ASSISTANT A/B/C.</summary>
public static class ToolRiskLevels
{
    public const string A = "A";
    public const string B = "B";
    public const string C = "C";
    public static readonly string[] All = { A, B, C };
    public static bool IsKnown(string? level) => level is A or B or C;
}

/// <summary>
/// Категорії інструментів (§7 ТЗ + доповнення Perception Readiness). Категорія не надає автоматичного дозволу.
/// Базовий набір незмінний; додаткові категорії реєструються через <see cref="ToolCategoryCatalog"/> без зміни коду брокера.
/// </summary>
public static class ToolCategories
{
    public const string System = "System";
    public const string Filesystem = "Filesystem";
    public const string Archive = "Archive";
    public const string Network = "Network";
    public const string Browser = "Browser";
    public const string Download = "Download";
    public const string Software = "Software";
    public const string Process = "Process";
    public const string Shell = "Shell";
    public const string GUI = "GUI";
    public const string Graphics = "Graphics";
    public const string Document = "Document";
    public const string IoT = "IoT";
    public const string Knowledge = "Knowledge";
    public const string Utility = "Utility";
    /// <summary>ADVANCED-01G.1/01G.3: веб-модуль (типово mock; реальний транспорт і пошук — лише за provider=http + allowNetwork=true).</summary>
    public const string Web = "Web";

    // Доповнення Perception Readiness: майбутні медіа-, мовленнєві та ML-інструменти.
    public const string Audio = "Audio";
    public const string Speech = "Speech";
    public const string Camera = "Camera";
    public const string Vision = "Vision";
    public const string Video = "Video";
    public const string Perception = "Perception";
    public const string Media = "Media";
    public const string MachineLearning = "MachineLearning";
    public const string Device = "Device";

    /// <summary>Категорії сприйняття/медіа: на етапі ADVANCED-01E не реалізовані (лише контракти й точки розширення).</summary>
    public static readonly string[] PerceptionCategories =
    {
        Audio, Speech, Camera, Vision, Video, Perception, Media, MachineLearning, Device
    };

    public static readonly string[] BuiltIn =
    {
        System, Filesystem, Archive, Network, Browser, Download, Software, Process, Shell, GUI,
        Graphics, Document, IoT, Knowledge, Utility, Web,
        Audio, Speech, Camera, Vision, Video, Perception, Media, MachineLearning, Device
    };

    public static readonly string[] All = BuiltIn;

    /// <summary>Базова перевірка (без урахування категорій, зареєстрованих у каталозі екземпляра).</summary>
    public static bool IsKnown(string? category) =>
        category is not null && BuiltIn.Contains(category, StringComparer.OrdinalIgnoreCase);

    public static bool IsPerceptionCategory(string? category) =>
        category is not null && PerceptionCategories.Contains(category, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Опис категорії інструментів у каталозі.</summary>
public sealed class ToolCategoryDefinition
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public bool BuiltIn { get; init; }
}

/// <summary>
/// Розширюваний каталог категорій Tool Registry (доповнення §3).
/// Додавання нової категорії (наприклад, майбутнім провайдером) не потребує зміни логіки Tool Broker.
/// Повторна реєстрація наявної категорії не замінює її (повертає false).
/// </summary>
public sealed class ToolCategoryCatalog
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ToolCategoryDefinition> _categories = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = new();

    public ToolCategoryCatalog()
    {
        foreach (var name in ToolCategories.BuiltIn)
            AddInternal(name, BuiltInDescription(name), builtIn: true);
    }

    /// <summary>Реєструє додаткову категорію. Ім'я: латиниця, цифри, '_', до 40 символів, починається з літери.</summary>
    public bool Register(string? name, string? description = null)
    {
        var clean = (name ?? "").Trim();
        if (!IsValidName(clean)) return false;
        lock (_sync)
        {
            if (_categories.ContainsKey(clean)) return false;
            AddInternal(clean, (description ?? "").Trim(), builtIn: false);
            return true;
        }
    }

    public bool IsKnown(string? name) =>
        !string.IsNullOrWhiteSpace(name) && _categories.ContainsKey(name.Trim());

    public ToolCategoryDefinition? Get(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (_sync) return _categories.TryGetValue(name.Trim(), out var def) ? def : null;
    }

    public IReadOnlyList<ToolCategoryDefinition> All
    {
        get { lock (_sync) return _order.Select(n => _categories[n]).ToList(); }
    }

    public IReadOnlyList<string> Names
    {
        get { lock (_sync) return _order.ToList(); }
    }

    public int Count
    {
        get { lock (_sync) return _categories.Count; }
    }

    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 40 && char.IsAsciiLetter(name[0]) &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private void AddInternal(string name, string description, bool builtIn)
    {
        _categories[name] = new ToolCategoryDefinition { Name = name, Description = description, BuiltIn = builtIn };
        _order.Add(name);
    }

    private static string BuiltInDescription(string name) => name switch
    {
        ToolCategories.System => "Системна інформація та ресурси",
        ToolCategories.Filesystem => "Файли й папки в дозволеній робочій області",
        ToolCategories.Audio => "Аудіопристрої, запис і відтворення (майбутній Audio Engine)",
        ToolCategories.Speech => "Розпізнавання та синтез мовлення (майбутній Speech Engine)",
        ToolCategories.Camera => "Вебкамери та захоплення кадрів (майбутній Camera Engine)",
        ToolCategories.Vision => "Комп'ютерний зір (майбутній Vision Engine)",
        ToolCategories.Video => "Відеофайли та відеопотоки (майбутній Video Engine)",
        ToolCategories.Perception => "Події та сесії сприйняття (майбутній Perception Event Engine)",
        ToolCategories.Media => "Медіафайли й конвертація",
        ToolCategories.MachineLearning => "Локальні ML-моделі та інференс",
        ToolCategories.Device => "Фізичні пристрої (COM/USB/BLE тощо)",
        ToolCategories.Web => "Веб-модуль (типово mock; реальний транспорт і пошук — за явного provider=http, allowNetwork=true і ключа)",
        _ => ""
    };
}

/// <summary>Можливості інструментів (§8 ТЗ).</summary>
public static class ToolCapabilities
{
    public const string SystemRead = "system.read";
    public const string SystemModify = "system.modify";
    public const string FilesystemRead = "filesystem.read";
    public const string FilesystemWrite = "filesystem.write";
    public const string FilesystemDelete = "filesystem.delete";
    public const string ArchiveRead = "archive.read";
    public const string ArchiveExtract = "archive.extract";
    public const string ArchiveCreate = "archive.create";
    public const string NetworkRead = "network.read";
    public const string NetworkDownload = "network.download";
    public const string NetworkModify = "network.modify";
    public const string SoftwareInstall = "software.install";
    public const string SoftwareUninstall = "software.uninstall";
    public const string ProcessStart = "process.start";
    public const string ProcessStop = "process.stop";
    public const string GUIRead = "gui.read";
    public const string GUIInteract = "gui.interact";
    public const string IoTRead = "iot.read";
    public const string IoTWrite = "iot.write";
    public const string ToolsRead = "tools.read";
    /// <summary>ADVANCED-01G.1/01G.3: веб-модуль — стан, пошук (mock типово; реальний — Brave Search API), читання сторінки.</summary>
    public const string WebStatus = "web.status";
    public const string WebSearch = "web.search";
    public const string WebFetch = "web.fetch";
    /// <summary>Реальний мережевий доступ веб-модуля (ADVANCED-01G.2+): блокується політикою, доки allowNetwork=false.</summary>
    public const string WebNetwork = "web.network";
}

/// <summary>Стани виконання запиту (§13 ТЗ). Переходи контролюються Tool Broker.</summary>
public static class ToolExecutionStatuses
{
    public const string Created = "CREATED";
    public const string Validating = "VALIDATING";
    public const string Validated = "VALIDATED";
    public const string WaitingApproval = "WAITING_APPROVAL";
    public const string Approved = "APPROVED";
    public const string Queued = "QUEUED";
    public const string Running = "RUNNING";
    public const string Succeeded = "SUCCEEDED";
    public const string Failed = "FAILED";
    public const string Denied = "DENIED";
    public const string Cancelled = "CANCELLED";
    public const string TimedOut = "TIMED_OUT";
    /// <summary>Користувач відхилив запит рівня B (кінцевий стан, §32 сценарій 4).</summary>
    public const string Rejected = "REJECTED";

    public static readonly string[] All =
    {
        Created, Validating, Validated, WaitingApproval, Approved, Queued, Running,
        Succeeded, Failed, Denied, Cancelled, TimedOut, Rejected
    };

    public static readonly string[] Terminal = { Succeeded, Failed, Denied, Cancelled, TimedOut, Rejected };

    public static bool IsKnown(string? status) => status is not null && All.Contains(status, StringComparer.Ordinal);
    public static bool IsTerminal(string? status) => status is not null && Terminal.Contains(status, StringComparer.Ordinal);
}

/// <summary>Стани підтвердження (§10.3 ТЗ).</summary>
public static class ToolApprovalStatuses
{
    public const string NotRequired = "NOT_REQUIRED";
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Expired = "EXPIRED";
    public const string Cancelled = "CANCELLED";

    public static readonly string[] All = { NotRequired, Pending, Approved, Rejected, Expired, Cancelled };
}

/// <summary>Джерела запитів (§11.1 ТЗ).</summary>
public static class ToolRequestSources
{
    public const string Web = "WEB";
    public const string Cli = "CLI";
    public const string Api = "API";
    public const string Orchestrator = "ORCHESTRATOR";
    public const string TaskPlanner = "TASK_PLANNER";
    public const string Internal = "INTERNAL";

    public static readonly string[] All = { Web, Cli, Api, Orchestrator, TaskPlanner, Internal };

    public static string Normalize(string? source)
    {
        var s = (source ?? "").Trim().ToUpperInvariant();
        return All.Contains(s) ? s : Api;
    }
}

/// <summary>Рішення політики дозволів (детерміноване, без LLM).</summary>
public static class ToolPermissionDecisions
{
    public const string Allow = "ALLOW";
    public const string RequireApproval = "REQUIRE_APPROVAL";
    public const string RequireStrongApproval = "REQUIRE_STRONG_APPROVAL";
    public const string Deny = "DENY";
}

/// <summary>Стандартизовані коди помилок Tool Broker (§24 ТЗ).</summary>
public static class ToolErrorCodes
{
    public const string ToolNotFound = "TOOL_NOT_FOUND";
    public const string ToolDisabled = "TOOL_DISABLED";
    public const string ToolUnavailable = "TOOL_UNAVAILABLE";
    public const string InvalidParameters = "INVALID_PARAMETERS";
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string PermissionDenied = "PERMISSION_DENIED";
    public const string ApprovalRequired = "APPROVAL_REQUIRED";
    public const string ApprovalRejected = "APPROVAL_REJECTED";
    public const string ApprovalExpired = "APPROVAL_EXPIRED";
    public const string ApprovalInvalid = "APPROVAL_INVALID";
    public const string PathNotAllowed = "PATH_NOT_ALLOWED";
    public const string FileNotFound = "FILE_NOT_FOUND";
    public const string FileAlreadyExists = "FILE_ALREADY_EXISTS";
    public const string ResourceLimitExceeded = "RESOURCE_LIMIT_EXCEEDED";
    public const string ExecutionFailed = "EXECUTION_FAILED";
    public const string ExecutionTimeout = "EXECUTION_TIMEOUT";
    public const string ExecutionCancelled = "EXECUTION_CANCELLED";
    public const string InternalError = "INTERNAL_ERROR";

    // ADVANCED-01F: Filesystem & Archives Engine (§25 ТЗ)
    public const string DirectoryNotFound = "DIRECTORY_NOT_FOUND";
    public const string DirectoryAlreadyExists = "DIRECTORY_ALREADY_EXISTS";
    public const string AccessDenied = "ACCESS_DENIED";
    public const string InvalidPath = "INVALID_PATH";
    public const string InvalidArgument = "INVALID_ARGUMENT";
    public const string UnsupportedFormat = "UNSUPPORTED_FORMAT";
    public const string ArchiveInvalid = "ARCHIVE_INVALID";
    public const string ArchiveCorrupted = "ARCHIVE_CORRUPTED";
    public const string ArchiveEncrypted = "ARCHIVE_ENCRYPTED";
    public const string ArchiveUnsafe = "ARCHIVE_UNSAFE";
    public const string ArchiveLimitExceeded = "ARCHIVE_LIMIT_EXCEEDED";
    public const string InsufficientDiskSpace = "INSUFFICIENT_DISK_SPACE";
    public const string OperationCancelled = "OPERATION_CANCELLED";
    public const string OperationTimeout = "OPERATION_TIMEOUT";
    public const string ConflictDetected = "CONFLICT_DETECTED";
    public const string ProviderUnavailable = "PROVIDER_UNAVAILABLE";

    public static readonly string[] All =
    {
        ToolNotFound, ToolDisabled, ToolUnavailable, InvalidParameters, ValidationFailed, PermissionDenied,
        ApprovalRequired, ApprovalRejected, ApprovalExpired, ApprovalInvalid, PathNotAllowed, FileNotFound,
        FileAlreadyExists, ResourceLimitExceeded, ExecutionFailed, ExecutionTimeout, ExecutionCancelled, InternalError,
        DirectoryNotFound, DirectoryAlreadyExists, AccessDenied, InvalidPath, InvalidArgument, UnsupportedFormat,
        ArchiveInvalid, ArchiveCorrupted, ArchiveEncrypted, ArchiveUnsafe, ArchiveLimitExceeded, InsufficientDiskSpace,
        OperationCancelled, OperationTimeout, ConflictDetected, ProviderUnavailable
    };

    public static string ToNomadCode(string? toolCode) => toolCode switch
    {
        ToolNotFound => NomadErrorCodes.ToolNotFound,
        ToolDisabled => NomadErrorCodes.ToolDisabled,
        ToolUnavailable => NomadErrorCodes.ToolUnavailable,
        InvalidParameters => NomadErrorCodes.ToolInvalidParameters,
        ValidationFailed => NomadErrorCodes.ToolValidationFailed,
        PermissionDenied => NomadErrorCodes.ToolPermissionDenied,
        ApprovalRequired => NomadErrorCodes.ToolApprovalRequired,
        ApprovalRejected => NomadErrorCodes.ToolApprovalRejected,
        ApprovalExpired => NomadErrorCodes.ToolApprovalExpired,
        ApprovalInvalid => NomadErrorCodes.ToolApprovalInvalid,
        PathNotAllowed => NomadErrorCodes.ToolPathNotAllowed,
        FileNotFound => NomadErrorCodes.ToolFileNotFound,
        FileAlreadyExists => NomadErrorCodes.ToolFileAlreadyExists,
        ResourceLimitExceeded => NomadErrorCodes.ToolResourceLimitExceeded,
        ExecutionFailed => NomadErrorCodes.ToolExecutionFailed,
        ExecutionTimeout => NomadErrorCodes.ToolExecutionTimeout,
        ExecutionCancelled => NomadErrorCodes.ToolExecutionCancelled,
        DirectoryNotFound => NomadErrorCodes.ToolDirectoryNotFound,
        DirectoryAlreadyExists => NomadErrorCodes.ToolDirectoryAlreadyExists,
        AccessDenied => NomadErrorCodes.ToolAccessDenied,
        InvalidPath => NomadErrorCodes.ToolInvalidPath,
        InvalidArgument => NomadErrorCodes.ToolInvalidArgument,
        UnsupportedFormat => NomadErrorCodes.ToolUnsupportedFormat,
        ArchiveInvalid => NomadErrorCodes.ToolArchiveInvalid,
        ArchiveCorrupted => NomadErrorCodes.ToolArchiveCorrupted,
        ArchiveEncrypted => NomadErrorCodes.ToolArchiveEncrypted,
        ArchiveUnsafe => NomadErrorCodes.ToolArchiveUnsafe,
        ArchiveLimitExceeded => NomadErrorCodes.ToolArchiveLimitExceeded,
        InsufficientDiskSpace => NomadErrorCodes.ToolInsufficientDiskSpace,
        OperationCancelled => NomadErrorCodes.ToolOperationCancelled,
        OperationTimeout => NomadErrorCodes.ToolOperationTimeout,
        ConflictDetected => NomadErrorCodes.ToolConflictDetected,
        ProviderUnavailable => NomadErrorCodes.ToolProviderUnavailable,
        // ADVANCED-01G.1: коди веб-модуля (WebErrorCodes) -> стабільні коди NOMAD.
        "WEB_DISABLED" => NomadErrorCodes.ToolDisabled,
        "WEB_INVALID_URL" => NomadErrorCodes.ToolInvalidArgument,
        "WEB_INVALID_QUERY" => NomadErrorCodes.ToolInvalidArgument,
        "WEB_SCHEME_NOT_ALLOWED" => NomadErrorCodes.ToolPathNotAllowed,
        "WEB_HOST_BLOCKED" => NomadErrorCodes.ToolPathNotAllowed,
        "WEB_ADDRESS_BLOCKED" => NomadErrorCodes.ToolPathNotAllowed,
        "WEB_DNS_RESOLUTION_FAILED" => NomadErrorCodes.ToolExecutionFailed,
        "WEB_FETCH_FAILED" => NomadErrorCodes.ToolExecutionFailed,
        "WEB_TLS_FAILED" => NomadErrorCodes.ToolExecutionFailed,
        "WEB_CACHE_MISS" => NomadErrorCodes.ToolExecutionFailed,
        "WEB_TOO_MANY_REDIRECTS" => NomadErrorCodes.ToolExecutionFailed,
        "WEB_TIMEOUT" => NomadErrorCodes.ToolOperationTimeout,
        "WEB_CANCELLED" => NomadErrorCodes.ToolOperationCancelled,
        "WEB_RESPONSE_TOO_LARGE" => NomadErrorCodes.ToolResourceLimitExceeded,
        "WEB_PROVIDER_UNAVAILABLE" => NomadErrorCodes.ToolProviderUnavailable,
        "WEB_TRANSPORT_NOT_IMPLEMENTED" => NomadErrorCodes.ToolProviderUnavailable,
        // ADVANCED-01G.2: нові коди реального HTTP-транспорту.
        "WEB_PORT_NOT_ALLOWED" => NomadErrorCodes.ToolPathNotAllowed,
        "WEB_CONTENT_TYPE_NOT_ALLOWED" => NomadErrorCodes.ToolExecutionFailed,
        "WEB_NETWORK_NOT_ALLOWED" => NomadErrorCodes.ToolPermissionDenied,
        // ADVANCED-01G.3: коди реального пошукового провайдера.
        "WEB_PROVIDER_KEY_MISSING" => NomadErrorCodes.ToolProviderUnavailable,
        "WEB_PROVIDER_AUTH_FAILED" => NomadErrorCodes.ToolProviderUnavailable,
        "WEB_PROVIDER_RATE_LIMITED" => NomadErrorCodes.ToolResourceLimitExceeded,
        "WEB_PROVIDER_ERROR" => NomadErrorCodes.ToolExecutionFailed,
        "WEB_PROVIDER_BAD_RESPONSE" => NomadErrorCodes.ToolExecutionFailed,
        _ => NomadErrorCodes.ToolInternalError
    };
}

/// <summary>Події журналу Tool Broker (§23.1 ТЗ).</summary>
public static class ToolEvents
{
    public const string Registered = "TOOL_REGISTERED";
    public const string ProviderRegistered = "TOOL_PROVIDER_REGISTERED";
    public const string CategoryRegistered = "TOOL_CATEGORY_REGISTERED";
    public const string Enabled = "TOOL_ENABLED";
    public const string Disabled = "TOOL_DISABLED";
    public const string RequestCreated = "TOOL_REQUEST_CREATED";
    public const string ValidationStarted = "TOOL_VALIDATION_STARTED";
    public const string ValidationFailed = "TOOL_VALIDATION_FAILED";
    public const string ApprovalRequested = "TOOL_APPROVAL_REQUESTED";
    public const string Approved = "TOOL_APPROVED";
    public const string Rejected = "TOOL_REJECTED";
    public const string ApprovalExpired = "TOOL_APPROVAL_EXPIRED";
    public const string Cancelled = "TOOL_CANCELLED";
    public const string ExecutionStarted = "TOOL_EXECUTION_STARTED";
    public const string ExecutionSucceeded = "TOOL_EXECUTION_SUCCEEDED";
    public const string ExecutionFailed = "TOOL_EXECUTION_FAILED";
    public const string ExecutionCancelled = "TOOL_EXECUTION_CANCELLED";
    public const string ExecutionTimeout = "TOOL_EXECUTION_TIMEOUT";
}

// ==================== моделі ====================

/// <summary>Опис одного параметра інструмента (InputSchema).</summary>
public sealed class ToolParameterDescriptor
{
    public string Name { get; init; } = "";
    /// <summary>string | integer | boolean</summary>
    public string Type { get; init; } = "string";
    public bool Required { get; init; }
    public string Description { get; init; } = "";
    public string? Default { get; init; }
    public IReadOnlyList<string>? AllowedValues { get; init; }
    public int? MaxLength { get; init; }
    public int? Min { get; init; }
    public int? Max { get; init; }
}

/// <summary>Стандартизований опис інструмента (§6 ТЗ). Не містить секретів.</summary>
public sealed class ToolDescriptor
{
    public string ToolId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string Category { get; init; } = ToolCategories.Utility;
    public IReadOnlyList<string> Capabilities { get; init; } = Array.Empty<string>();
    public string RiskLevel { get; init; } = ToolRiskLevels.A;
    /// <summary>Потрібний дозвіл: NONE (A) / USER_CONFIRMATION (B) / SEPARATE_PERMISSION (C).</summary>
    public string Permission { get; init; } = PermissionScopes.None;
    public IReadOnlyList<ToolParameterDescriptor> InputSchema { get; init; } = Array.Empty<ToolParameterDescriptor>();
    public IReadOnlyList<string> OutputSchema { get; init; } = Array.Empty<string>();
    public bool Enabled { get; init; } = true;
    public int TimeoutMs { get; init; } = 5000;
    public bool RequiresApproval { get; init; }
    public string Platform { get; init; } = "Any";
    public string Availability { get; init; } = ToolAvailability.Available;
    /// <summary>Людиночитна назва дії для запиту підтвердження.</summary>
    public string ActionDescription { get; init; } = "";
    public string ExpectedResult { get; init; } = "";
    public string Consequences { get; init; } = "";
    /// <summary>Обмеження/ліміти (для WEB-деталі та документації).</summary>
    public IReadOnlyList<string> Limits { get; init; } = Array.Empty<string>();

    // ---- Доповнення Perception Readiness (§6): метадані провайдера, даних, ресурсів і чутливих пристроїв.
    // Необов'язкові поля мають безпечні значення за замовчуванням і не надають додаткових дозволів.
    /// <summary>Ідентифікатор провайдера; вбудовані інструменти — "nomad.builtin".</summary>
    public string ProviderId { get; init; } = ToolProviders.BuiltIn;
    public string ProviderVersion { get; init; } = "1.0.0";
    /// <summary>Типи вхідних даних (ToolDataTypes). Типово — JSON-параметри.</summary>
    public IReadOnlyList<string> InputDataTypes { get; init; } = new[] { ToolDataTypes.Json };
    /// <summary>Типи вихідних даних (ToolDataTypes).</summary>
    public IReadOnlyList<string> OutputDataTypes { get; init; } = new[] { ToolDataTypes.Json };
    /// <summary>Підтримувані формати файлів/медіа (наприклад, wav, png, mp4).</summary>
    public IReadOnlyList<string> SupportedFormats { get; init; } = Array.Empty<string>();
    /// <summary>Необхідні локальні моделі (ідентифікатори/формати); жодна не завантажується автоматично.</summary>
    public IReadOnlyList<string> RequiredModels { get; init; } = Array.Empty<string>();
    /// <summary>Інструмент працює на CPU; GPU-залежні інструменти на етапі ADVANCED-01E блокуються політикою.</summary>
    public bool SupportsCpu { get; init; } = true;
    /// <summary>Орієнтовні вимоги до RAM (МБ) для запуску; 0 — не оцінюється.</summary>
    public int EstimatedRamMb { get; init; }
    /// <summary>Підтримує потоковий режим (майбутні етапи; контракт).</summary>
    public bool SupportsStreaming { get; init; }
    public bool SupportsCancellation { get; init; } = true;
    public bool SupportsTimeout { get; init; } = true;
    /// <summary>Потрібен фізичний пристрій (мікрофон, камера, COM-порт тощо).</summary>
    public bool RequiresPhysicalDevice { get; init; }
    /// <summary>Режим виконання (ToolExecutionModes). На етапі ADVANCED-01E виконується лише ONESHOT.</summary>
    public string ExecutionMode { get; init; } = ToolExecutionModes.OneShot;
    /// <summary>Окремі дозволи (ToolSensitiveResources), потрібні для чутливих ресурсів.</summary>
    public IReadOnlyList<string> RequiredPermissions { get; init; } = Array.Empty<string>();
    /// <summary>Чутливі ресурси (мікрофон, камера, біометрія, збереження записів, передача зовні): окремі дозволи.</summary>
    public IReadOnlyList<string> SensitiveResources { get; init; } = Array.Empty<string>();

    public ToolDescriptor WithState(bool enabled, string availability) => new()
    {
        ToolId = ToolId, Name = Name, Description = Description, Version = Version, Category = Category,
        Capabilities = Capabilities, RiskLevel = RiskLevel, Permission = Permission, InputSchema = InputSchema,
        OutputSchema = OutputSchema, Enabled = enabled, TimeoutMs = TimeoutMs, RequiresApproval = RequiresApproval,
        Platform = Platform, Availability = availability, ActionDescription = ActionDescription,
        ExpectedResult = ExpectedResult, Consequences = Consequences, Limits = Limits,
        ProviderId = ProviderId, ProviderVersion = ProviderVersion, InputDataTypes = InputDataTypes,
        OutputDataTypes = OutputDataTypes, SupportedFormats = SupportedFormats, RequiredModels = RequiredModels,
        SupportsCpu = SupportsCpu, EstimatedRamMb = EstimatedRamMb, SupportsStreaming = SupportsStreaming,
        SupportsCancellation = SupportsCancellation, SupportsTimeout = SupportsTimeout,
        RequiresPhysicalDevice = RequiresPhysicalDevice, ExecutionMode = ExecutionMode,
        RequiredPermissions = RequiredPermissions, SensitiveResources = SensitiveResources
    };
}

public static class ToolAvailability
{
    public const string Available = "AVAILABLE";
    public const string Unavailable = "UNAVAILABLE";
    public const string Disabled = "DISABLED";
    /// <summary>Інструмент зареєстровано й увімкнено, але політика забороняє його виконання на цьому етапі.</summary>
    public const string Blocked = "BLOCKED";

    public static readonly string[] All = { Available, Unavailable, Disabled, Blocked };
}

/// <summary>Результат перевірки параметрів (схема + додаткові перевірки інструмента).</summary>
public sealed record ToolValidationResult(bool Ok, string? ErrorCode, string Message, IReadOnlyList<string>? Errors = null)
{
    public static ToolValidationResult Success { get; } = new(true, null, "", Array.Empty<string>());
    public static ToolValidationResult Fail(string code, string message, params string[] errors) =>
        new(false, code, message, errors);
}

/// <summary>Попередня перевірка ресурсів (шлях, існування файла, розмір) до запиту підтвердження.</summary>
public sealed record ToolPrecheckResult(bool Ok, string? ErrorCode, string Message, bool Denied = false, string Target = "")
{
    public static ToolPrecheckResult Success(string target = "") => new(true, null, "", false, target);
    public static ToolPrecheckResult Fail(string code, string message, bool denied = true, string target = "") =>
        new(false, code, message, denied, target);
}

/// <summary>Результат виконання інструмента (те, що повертає сам інструмент).</summary>
public sealed record ToolExecutionOutcome(bool Success, JsonNode? Data, string Message, string? ErrorCode = null,
    string? ErrorDetails = null, bool PartialChanges = false)
{
    public static ToolExecutionOutcome Ok(JsonNode? data, string message) => new(true, data, message);
    public static ToolExecutionOutcome Fail(string code, string message, string? details = null) =>
        new(false, null, message, code, details);
}

/// <summary>Запит, що передається інструменту та перевіркам.</summary>
public sealed class ToolRequest
{
    public string RequestId { get; init; } = "";
    public string ToolId { get; init; } = "";
    public JsonObject Parameters { get; init; } = new();
    public string Source { get; init; } = ToolRequestSources.Api;
    public string? ConversationId { get; init; }
    public string? SessionId { get; init; }
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public string? UserContext { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
}

/// <summary>Контекст виконання: шляхи, конфігурація, журнал, реєстр, знімок стану.</summary>
public sealed class ToolExecutionContext
{
    public required NomadPaths Paths { get; init; }
    public required NomadConfig Config { get; init; }
    public required INomadLog Log { get; init; }
    public required NomadDatabase Database { get; init; }
    public required IToolRegistry Registry { get; init; }
    public Func<SystemSnapshot>? Snapshot { get; init; }
    public string WorkspaceDir { get; init; } = "";
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.Now;
    /// <summary>Доповнення Perception Readiness: поточний стан можливостей (заплановані/зареєстровані/доступні/заблоковані).</summary>
    public Func<IReadOnlyList<ToolCapabilityStatusInfo>>? Capabilities { get; init; }
    /// <summary>ADVANCED-01G.1: веб-модуль (каркас) для інструментів web.*; null — модуль не підключено.</summary>
    public WebModule? Web { get; init; }
    public Nomad.Chat.Web.Browser.BrowserEngine? Browser { get; init; }
    public ToolBrokerConfig Settings => Config.ToolBroker;
}

/// <summary>Опис інструмента для запиту підтвердження (§10.2 ТЗ): без секретів.</summary>
public sealed class ToolApprovalInfo
{
    public string RequestId { get; init; } = "";
    public string ApprovalId { get; init; } = "";
    public string ToolId { get; init; } = "";
    public string ToolName { get; init; } = "";
    public string ActionDescription { get; init; } = "";
    public string Target { get; init; } = "";
    public JsonObject Parameters { get; init; } = new();
    public string RiskLevel { get; init; } = ToolRiskLevels.B;
    public string RequiredPermission { get; init; } = PermissionScopes.UserConfirmation;
    public string ExpectedResult { get; init; } = "";
    public string Consequences { get; init; } = "";
    public DateTimeOffset ExpiresAt { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>Стандартизований результат операції Tool Broker (§12 ТЗ).</summary>
public sealed class ToolResult
{
    public string RequestId { get; init; } = "";
    public string ToolId { get; init; } = "";
    public string Status { get; init; } = ToolExecutionStatuses.Created;
    public bool Success { get; init; }
    public JsonNode? Data { get; init; }
    public string Message { get; init; } = "";
    public string? ErrorCode { get; init; }
    public string? ErrorDetails { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public long DurationMs { get; init; }
    public string RiskLevel { get; init; } = ToolRiskLevels.A;
    public string Source { get; init; } = ToolRequestSources.Api;
    public bool ApprovalRequired { get; init; }
    public string? ApprovalId { get; init; }
    public string ApprovalStatus { get; init; } = ToolApprovalStatuses.NotRequired;
    public DateTimeOffset? ApprovalExpiresAt { get; init; }
    public ToolApprovalInfo? Approval { get; init; }
    public bool PartialChanges { get; init; }
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public string? ConversationId { get; init; }
    public string? Warning { get; init; }
}

/// <summary>Підтвердження, збережене в SQLite (tool_approvals).</summary>
public sealed class ToolApproval
{
    public string Id { get; init; } = "";
    public string RequestId { get; init; } = "";
    public string ToolId { get; init; } = "";
    public string ParametersHash { get; init; } = "";
    public string RiskLevel { get; init; } = ToolRiskLevels.B;
    public string RequiredPermission { get; init; } = PermissionScopes.UserConfirmation;
    public string Status { get; init; } = ToolApprovalStatuses.Pending;
    public DateTimeOffset RequestedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }
    public string? DecidedBy { get; init; }
    public string Note { get; init; } = "";
}

/// <summary>Збережений запит Tool Broker (tool_requests) для історії, API, CLI, WEB.</summary>
public sealed class ToolRequestRecord
{
    public string RequestId { get; set; } = "";
    public string ToolId { get; set; } = "";
    public JsonObject Parameters { get; set; } = new();
    public string ParametersHash { get; set; } = "";
    public string Source { get; set; } = ToolRequestSources.Api;
    public string Status { get; set; } = ToolExecutionStatuses.Created;
    public string RiskLevel { get; set; } = ToolRiskLevels.A;
    public string PermissionLevel { get; set; } = ToolRiskLevels.A;
    public string RequiredPermission { get; set; } = PermissionScopes.None;
    public string? ApprovalId { get; set; }
    public string ApprovalStatus { get; set; } = ToolApprovalStatuses.NotRequired;
    public DateTimeOffset? ApprovalExpiresAt { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string DecisionNote { get; set; } = "";
    public string? PlanId { get; set; }
    public string? StepId { get; set; }
    public string? ConversationId { get; set; }
    public string? SessionId { get; set; }
    public string UserContext { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public long DurationMs { get; set; }
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string? ErrorCode { get; set; }
    public string? ErrorDetails { get; set; }
    public JsonNode? Data { get; set; }
    public bool PartialChanges { get; set; }
    public bool IsTerminal => ToolExecutionStatuses.IsTerminal(Status);
}

/// <summary>Запис журналу виконань (tool_execution_log).</summary>
public sealed class ToolExecutionLogEntry
{
    public long Id { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public string Event { get; init; } = "";
    public string? RequestId { get; init; }
    public string? ToolId { get; init; }
    public string? Source { get; init; }
    public string? RiskLevel { get; init; }
    public string? Status { get; init; }
    public long DurationMs { get; init; }
    public string? ErrorCode { get; init; }
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public string? ApprovalId { get; init; }
    public string? PermissionDecision { get; init; }
    public string Details { get; init; } = "";
}

/// <summary>Фільтр списку інструментів.</summary>
public sealed class ToolFilter
{
    public string? Category { get; init; }
    public string? RiskLevel { get; init; }
    public string? Availability { get; init; }
    public bool? Enabled { get; init; }
}

/// <summary>Стан модуля Tool Broker (для /status, /api/tools/status, /tools status).</summary>
public sealed class ToolBrokerStatus
{
    public string Component { get; init; } = "tools";
    /// <summary>READY | DISABLED | ERROR</summary>
    public string Status { get; init; } = "READY";
    public string Detail { get; init; } = "";
    public bool Enabled { get; init; }
    public int ToolsRegistered { get; init; }
    public int ToolsEnabled { get; init; }
    public int PendingApprovals { get; init; }
    public int RequestsTotal { get; init; }
    public int RequestsSucceeded { get; init; }
    public int RequestsFailed { get; init; }
    public int RequestsDenied { get; init; }
    public int HistoryEntries { get; init; }
    public int DefaultTimeoutMs { get; init; }
    public int MaxConcurrentExecutions { get; init; }
    public int MaxTextFileSizeBytes { get; init; }
    public int MaxResultItems { get; init; }
    public string WorkspaceDir { get; init; } = "";
    public bool RequireApprovalForWrites { get; init; }
    public bool AllowShell { get; init; }
    public bool AllowExternalExecutables { get; init; }
    public bool AllowNetwork { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = ToolCategories.All;
    // Доповнення Perception Readiness: провайдери, можливості, політика чутливих пристроїв.
    public int ProvidersRegistered { get; init; }
    public int CapabilitiesTotal { get; init; }
    public int CapabilitiesAvailable { get; init; }
    public int CapabilitiesBlocked { get; init; }
    public int CapabilitiesPlanned { get; init; }
    public bool AllowPerception { get; init; }
}

/// <summary>Вхідні дані запиту до Tool Broker (від WEB/CLI/API/Orchestrator/Task Planner).</summary>
public sealed class ToolRequestInput
{
    public string ToolId { get; init; } = "";
    public JsonObject? Parameters { get; init; }
    public string Source { get; init; } = ToolRequestSources.Api;
    public string? ConversationId { get; init; }
    public string? SessionId { get; init; }
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public string? UserContext { get; init; }
}

// ==================== контракти (§28 ТЗ) ====================

/// <summary>Інструмент Tool Broker: опис + перевірка + виконання. Виконується лише через pipeline брокера.</summary>
public interface ITool
{
    ToolDescriptor Descriptor { get; }
    /// <summary>Чи доступний інструмент на цьому хості (наприклад, залежності/платформа).</summary>
    bool IsAvailable => true;
    /// <summary>Додаткова перевірка параметрів поза схемою (типово — успіх).</summary>
    ToolValidationResult Validate(ToolRequest request, ToolExecutionContext context) => ToolValidationResult.Success;
    /// <summary>Перевірка дозволених ресурсів (шлях, існування, розмір) ДО запиту підтвердження.</summary>
    ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context) => ToolPrecheckResult.Success();
    Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken);
}

public interface IToolRegistry
{
    void Register(ITool tool);
    ITool? Get(string? toolId);
    bool Exists(string? toolId);
    IReadOnlyList<ToolDescriptor> List(ToolFilter? filter = null);
    IReadOnlyList<ToolDescriptor> Search(string? query, ToolFilter? filter = null);
    IReadOnlyList<string> GetCapabilities(string toolId);
    string GetAvailability(string toolId);
    bool Enable(string toolId);
    bool Disable(string toolId);
    bool IsEnabled(string toolId);
    int Count { get; }
    /// <summary>Розширюваний каталог категорій (доповнення §3).</summary>
    ToolCategoryCatalog Categories { get; }
}

public interface IToolValidator
{
    ToolValidationResult Validate(ToolDescriptor descriptor, JsonObject? parameters);
}

public sealed record ToolPermissionDecision(bool Allowed, string Decision, string RequiredPermission, string? ReasonCode, string Message);

public interface IToolPermissionPolicy
{
    ToolPermissionDecision Evaluate(ToolDescriptor descriptor, ToolRequest request);
}

public interface IToolApprovalService
{
    ToolApproval CreatePending(ToolRequestRecord request, DateTimeOffset now, TimeSpan ttl);
    ToolApproval? Get(string? approvalId);
    ToolApproval? FindByRequest(string requestId);
    bool MarkApproved(string approvalId, string decidedBy, string? note, DateTimeOffset now);
    bool MarkRejected(string approvalId, string decidedBy, string? note, DateTimeOffset now);
    bool MarkCancelled(string approvalId, string decidedBy, string? note, DateTimeOffset now);
    bool MarkExpired(string approvalId, DateTimeOffset now);
    IReadOnlyList<ToolApproval> ListPending();
}

public interface IToolAuditService
{
    void Record(string eventName, ToolRequestRecord? request = null, string? status = null, string? errorCode = null,
        long durationMs = 0, string? approvalId = null, string? permissionDecision = null, string details = "",
        string? toolId = null, string? source = null, string? riskLevel = null);
    IReadOnlyList<ToolExecutionLogEntry> History(string? toolId = null, string? status = null, string? source = null,
        string? riskLevel = null, string? date = null, int limit = 50);
    int Count();
}

/// <summary>Єдина точка виконання інструментів (ADVANCED-01E §28 ТЗ).</summary>
public interface IToolBroker
{
    Task<ToolResult> ExecuteAsync(ToolRequestInput input, CancellationToken cancellationToken = default);
    Task<ToolResult> ApproveAsync(string requestId, string? note = null, JsonObject? changedParameters = null, CancellationToken cancellationToken = default);
    Task<ToolResult> RejectAsync(string requestId, string? note = null);
    Task<ToolResult> CancelAsync(string requestId);
    ToolRequestRecord? GetRequest(string requestId);
    IReadOnlyList<ToolRequestRecord> ListRequests(string? status = null, string? toolId = null, string? source = null,
        string? riskLevel = null, string? date = null, int limit = 100);
    IReadOnlyList<ToolRequestRecord> ListPendingApprovals(string? conversationId = null);
    ToolRequestRecord? FindPendingApprovalForConversation(string? conversationId);
    IReadOnlyList<ToolExecutionLogEntry> GetHistory(string? toolId = null, string? status = null, string? source = null,
        string? riskLevel = null, string? date = null, int limit = 50);
    ToolBrokerStatus GetStatus();
    /// <summary>Доповнення Perception Readiness: статус можливостей (заплановані/зареєстровані/доступні/заблоковані).</summary>
    IReadOnlyList<ToolCapabilityStatusInfo> GetCapabilities();
    /// <summary>Доповнення Perception Readiness: зареєстровані провайдери (вбудовані + підключені).</summary>
    IReadOnlyList<ToolProviderDescriptor> ListProviders();
    /// <summary>Доповнення Perception Readiness: реєстрація провайдера та його інструментів (лише програмно, з composition root).</summary>
    void RegisterProvider(IToolProvider provider);
}

// ==================== допоміжні утиліти параметрів ====================

public static class ToolParameters
{
    private static readonly string[] SecretMarkers = { "password", "passwd", "secret", "token", "apikey", "api_key", "privatekey" };

    public static JsonObject Clone(JsonObject? source) =>
        source is null ? new JsonObject() : (JsonObject)source.DeepClone();

    public static JsonObject FromJsonElement(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return new JsonObject();
        if (element.ValueKind != JsonValueKind.Object) throw new JsonException("Параметри мають бути JSON-об'єктом.");
        return JsonNode.Parse(element.GetRawText()) as JsonObject ?? new JsonObject();
    }

    public static JsonObject? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var node = JsonNode.Parse(json);
            return node as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? GetString(JsonObject? parameters, string name)
    {
        if (parameters is null || !parameters.TryGetPropertyValue(name, out var node) || node is null) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var s)) return s;
            if (value.TryGetValue<bool>(out var b)) return b ? "true" : "false";
            if (value.TryGetValue<long>(out var l)) return l.ToString();
            if (value.TryGetValue<double>(out var d)) return d.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return null;
    }

    public static bool? GetBool(JsonObject? parameters, string name)
    {
        if (parameters is null || !parameters.TryGetPropertyValue(name, out var node) || node is not JsonValue value) return null;
        if (value.TryGetValue<bool>(out var b)) return b;
        if (value.TryGetValue<string>(out var s) && bool.TryParse(s, out var parsed)) return parsed;
        return null;
    }

    public static long? GetInt(JsonObject? parameters, string name)
    {
        if (parameters is null || !parameters.TryGetPropertyValue(name, out var node) || node is not JsonValue value) return null;
        if (value.TryGetValue<long>(out var l)) return l;
        if (value.TryGetValue<double>(out var d) && Math.Abs(d - Math.Round(d)) < 0.0001) return (long)d;
        if (value.TryGetValue<string>(out var s) && long.TryParse(s, out var parsed)) return parsed;
        return null;
    }

    /// <summary>Канонічний JSON (ключі відсортовані) для хешу прив'язки підтвердження до параметрів.</summary>
    public static string CanonicalJson(JsonObject? parameters)
    {
        var sorted = new JsonObject();
        if (parameters is not null)
        {
            foreach (var kv in parameters.OrderBy(k => k.Key, StringComparer.Ordinal))
                sorted[kv.Key] = kv.Value?.DeepClone();
        }
        return sorted.ToJsonString();
    }

    public static string Hash(JsonObject? parameters)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(CanonicalJson(parameters)));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Копія параметрів для показу користувачу: значення секретних ключів маскуються.</summary>
    public static JsonObject MaskSecrets(JsonObject? parameters)
    {
        var result = new JsonObject();
        if (parameters is null) return result;
        foreach (var kv in parameters)
        {
            var key = kv.Key.ToLowerInvariant();
            if (SecretMarkers.Any(m => key.Contains(m, StringComparison.Ordinal)))
                result[kv.Key] = "***";
            else
                result[kv.Key] = kv.Value?.DeepClone();
        }
        return result;
    }
}
