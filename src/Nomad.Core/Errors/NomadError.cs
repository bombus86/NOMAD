using System.Text.Json.Serialization;

namespace Nomad.Core.Errors;

/// <summary>Рівень критичності помилки (2.1 §15 / 06_ERRORS_AND_LOGGING).</summary>
public enum ErrorSeverity
{
    Low,
    Medium,
    High,
    Critical
}

/// <summary>Категорія помилки для єдиного формату відповідей API, CLI та журналів.</summary>
public enum ErrorCategory
{
    Configuration,
    Storage,
    Security,
    Resource,
    Api,
    Cli,
    Runtime,
    NotFound,
    Validation,
    Chat,
    Knowledge,
    Memory,
    Plan,
    Ai,
    Translation,
    Tool,
    Agent,
    Internal
}

/// <summary>Стабільні коди помилок NOMAD 2.1. Код не змінюється при зміні тексту повідомлення.</summary>
public static class NomadErrorCodes
{
    public const string ConfigNotFound = "NOMAD_CONFIG_NOT_FOUND";
    public const string ConfigInvalidJson = "NOMAD_CONFIG_INVALID_JSON";
    public const string ConfigValidationFailed = "NOMAD_CONFIG_VALIDATION_FAILED";
    public const string ConfigWriteFailed = "NOMAD_CONFIG_WRITE_FAILED";

    public const string RootInvalid = "NOMAD_ROOT_INVALID";

    public const string DatabaseOpenFailed = "NOMAD_DB_OPEN_FAILED";
    public const string DatabaseMigrationFailed = "NOMAD_DB_MIGRATION_FAILED";
    public const string DatabaseSchemaNewer = "NOMAD_DB_SCHEMA_NEWER";
    public const string DatabaseBackupFailed = "NOMAD_DB_BACKUP_FAILED";

    public const string SecurityPathDenied = "NOMAD_SECURITY_PATH_DENIED";

    public const string ApiPortInUse = "NOMAD_API_PORT_IN_USE";
    public const string ApiStartFailed = "NOMAD_API_START_FAILED";
    public const string ApiNotFound = "NOMAD_API_NOT_FOUND";
    public const string ApiInternalError = "NOMAD_API_INTERNAL_ERROR";
    public const string ApiUnauthorized = "NOMAD_API_UNAUTHORIZED";
    public const string ApiForbidden = "NOMAD_API_FORBIDDEN";

    public const string ValidationFailed = "NOMAD_VALIDATION_FAILED";

    public const string ConversationNotFound = "NOMAD_CHAT_CONVERSATION_NOT_FOUND";
    public const string MessageEmpty = "NOMAD_CHAT_MESSAGE_EMPTY";
    public const string MessageTooLong = "NOMAD_CHAT_MESSAGE_TOO_LONG";
    public const string ChatUnknownCommand = "NOMAD_CHAT_UNKNOWN_COMMAND";

    public const string KbDocumentNotFound = "NOMAD_KB_DOCUMENT_NOT_FOUND";
    public const string KbDocumentTooLarge = "NOMAD_KB_DOCUMENT_TOO_LARGE";
    public const string KbUnsupportedFormat = "NOMAD_KB_UNSUPPORTED_FORMAT";
    public const string KbEmptyDocument = "NOMAD_KB_EMPTY_DOCUMENT";
    public const string KbInvalidEncoding = "NOMAD_KB_INVALID_ENCODING";
    public const string KbInvalidDocument = "NOMAD_KB_INVALID_DOCUMENT";
    public const string KbScannedPdf = "NOMAD_KB_SCANNED_PDF";

    public const string MemoryNotFound = "NOMAD_MEMORY_NOT_FOUND";
    public const string MemoryInvalidCategory = "NOMAD_MEMORY_INVALID_CATEGORY";
    public const string MemoryProtected = "NOMAD_MEMORY_PROTECTED";
    public const string MemorySecretRejected = "NOMAD_MEMORY_SECRET_REJECTED";
    public const string MemoryRefused = "NOMAD_MEMORY_REFUSED";
    public const string MemorySuggestionNotFound = "NOMAD_MEMORY_SUGGESTION_NOT_FOUND";
    public const string MemorySuggestionInvalid = "NOMAD_MEMORY_SUGGESTION_INVALID";
    public const string MemorySuggestionInvalidStatus = "NOMAD_MEMORY_SUGGESTION_INVALID_STATUS";
    public const string MemorySuggestionAlreadyDecided = "NOMAD_MEMORY_SUGGESTION_ALREADY_DECIDED";
    public const string MemorySuggestionConflictActionRequired = "NOMAD_MEMORY_SUGGESTION_CONFLICT_ACTION_REQUIRED";
    public const string MemorySuggestionDuplicate = "NOMAD_MEMORY_SUGGESTION_DUPLICATE";
    public const string MemorySuggestionConflictTargetMissing = "NOMAD_MEMORY_SUGGESTION_CONFLICT_TARGET_MISSING";

    public const string AiRuntimeNotFound = "NOMAD_AI_RUNTIME_NOT_FOUND";
    public const string AiModelNotFound = "NOMAD_AI_MODEL_NOT_FOUND";
    public const string AiModelIncompatible = "NOMAD_AI_MODEL_INCOMPATIBLE";
    public const string AiInsufficientRam = "NOMAD_AI_INSUFFICIENT_RAM";
    public const string AiRuntimeStartFailed = "NOMAD_AI_RUNTIME_START_FAILED";
    public const string AiModelLoadFailed = "NOMAD_AI_MODEL_LOAD_FAILED";
    public const string AiRequestFailed = "NOMAD_AI_REQUEST_FAILED";
    public const string AiRuntimeCrashed = "NOMAD_AI_RUNTIME_CRASHED";
    public const string AiModelStopped = "NOMAD_AI_MODEL_STOPPED";
    public const string AiUnavailable = "NOMAD_AI_UNAVAILABLE";
    public const string AiInvalidMode = "NOMAD_AI_INVALID_MODE";
    public const string AiNoModelSelected = "NOMAD_AI_NO_MODEL_SELECTED";
    public const string AiGpuUnavailable = "NOMAD_AI_GPU_UNAVAILABLE";

    // EMBEDDING-01: NOMAD EMBEDDING ENGINE
    public const string EmbeddingNotConfigured = "NOMAD_EMBEDDING_NOT_CONFIGURED";
    public const string EmbeddingRuntimeNotFound = "NOMAD_EMBEDDING_RUNTIME_NOT_FOUND";
    public const string EmbeddingModelNotFound = "NOMAD_EMBEDDING_MODEL_NOT_FOUND";
    public const string EmbeddingModelIncompatible = "NOMAD_EMBEDDING_MODEL_INCOMPATIBLE";
    public const string EmbeddingRuntimeStartFailed = "NOMAD_EMBEDDING_RUNTIME_START_FAILED";
    public const string EmbeddingModelLoadFailed = "NOMAD_EMBEDDING_MODEL_LOAD_FAILED";
    public const string EmbeddingRuntimeCrashed = "NOMAD_EMBEDDING_RUNTIME_CRASHED";
    public const string EmbeddingRequestFailed = "NOMAD_EMBEDDING_REQUEST_FAILED";
    public const string EmbeddingInsufficientRam = "NOMAD_EMBEDDING_INSUFFICIENT_RAM";
    public const string EmbeddingInvalidMode = "NOMAD_EMBEDDING_INVALID_MODE";
    public const string EmbeddingIndexIncompatible = "NOMAD_EMBEDDING_INDEX_INCOMPATIBLE";
    public const string EmbeddingIndexBusy = "NOMAD_EMBEDDING_INDEX_BUSY";
    public const string EmbeddingIndexEmpty = "NOMAD_EMBEDDING_INDEX_EMPTY";
    public const string EmbeddingUnavailable = "NOMAD_EMBEDDING_UNAVAILABLE";
    public const string EmbeddingInvalidText = "NOMAD_EMBEDDING_INVALID_TEXT";

    // ADVANCED-01B: Task Planner
    public const string PlanNotFound = "NOMAD_PLAN_NOT_FOUND";
    public const string PlanStepNotFound = "NOMAD_PLAN_STEP_NOT_FOUND";
    public const string PlanProposalNotFound = "NOMAD_PLAN_PROPOSAL_NOT_FOUND";
    public const string PlanInvalid = "NOMAD_PLAN_INVALID";
    public const string PlanInvalidStatus = "NOMAD_PLAN_INVALID_STATUS";
    public const string PlanDependencyCycle = "NOMAD_PLAN_DEPENDENCY_CYCLE";
    public const string PlanDependencyMissing = "NOMAD_PLAN_DEPENDENCY_MISSING";
    public const string PlanDependencyNotCompleted = "NOMAD_PLAN_DEPENDENCY_NOT_COMPLETED";
    public const string PlanConfirmationRequired = "NOMAD_PLAN_CONFIRMATION_REQUIRED";
    public const string PlanStepResultRequired = "NOMAD_PLAN_STEP_RESULT_REQUIRED";
    public const string PlanStepCompletedProtected = "NOMAD_PLAN_STEP_COMPLETED_PROTECTED";
    public const string PlanLimitReached = "NOMAD_PLAN_LIMIT_REACHED";
    public const string PlanLlmInvalid = "NOMAD_PLAN_LLM_INVALID";

    // ADVANCED-01D: NOMAD TRANSLATION ENGINE
    public const string TranslationDisabled = "NOMAD_TRANSLATION_DISABLED";
    public const string TranslationEmptyText = "NOMAD_TRANSLATION_EMPTY_TEXT";
    public const string TranslationTextTooLong = "NOMAD_TRANSLATION_TEXT_TOO_LONG";
    public const string TranslationUnsupportedLanguage = "NOMAD_TRANSLATION_UNSUPPORTED_LANGUAGE";
    public const string TranslationUnsupportedDirection = "NOMAD_TRANSLATION_UNSUPPORTED_DIRECTION";
    public const string TranslationAmbiguousLanguage = "NOMAD_TRANSLATION_AMBIGUOUS_LANGUAGE";
    public const string TranslationEngineUnavailable = "NOMAD_TRANSLATION_ENGINE_UNAVAILABLE";
    public const string TranslationFailed = "NOMAD_TRANSLATION_FAILED";
    public const string TranslationProtectedFragmentLost = "NOMAD_TRANSLATION_PROTECTED_FRAGMENT_LOST";
    public const string TranslationTimeout = "NOMAD_TRANSLATION_TIMEOUT";
    public const string TranslationCancelled = "NOMAD_TRANSLATION_CANCELLED";
    public const string TranslationBusy = "NOMAD_TRANSLATION_BUSY";
    public const string TranslationUnsupportedFormat = "NOMAD_TRANSLATION_UNSUPPORTED_FORMAT";
    public const string TranslationDocumentTooLarge = "NOMAD_TRANSLATION_DOCUMENT_TOO_LARGE";

    // ADVANCED-01E: Tool Broker
    public const string ToolDuplicate = "NOMAD_TOOL_DUPLICATE";
    public const string ToolNotFound = "NOMAD_TOOL_NOT_FOUND";
    public const string ToolDisabled = "NOMAD_TOOL_DISABLED";
    public const string ToolUnavailable = "NOMAD_TOOL_UNAVAILABLE";
    public const string ToolInvalidParameters = "NOMAD_TOOL_INVALID_PARAMETERS";
    public const string ToolValidationFailed = "NOMAD_TOOL_VALIDATION_FAILED";
    public const string ToolPermissionDenied = "NOMAD_TOOL_PERMISSION_DENIED";
    public const string ToolApprovalRequired = "NOMAD_TOOL_APPROVAL_REQUIRED";
    public const string ToolApprovalRejected = "NOMAD_TOOL_APPROVAL_REJECTED";
    public const string ToolApprovalExpired = "NOMAD_TOOL_APPROVAL_EXPIRED";
    public const string ToolApprovalInvalid = "NOMAD_TOOL_APPROVAL_INVALID";
    public const string ToolPathNotAllowed = "NOMAD_TOOL_PATH_NOT_ALLOWED";
    public const string ToolFileNotFound = "NOMAD_TOOL_FILE_NOT_FOUND";
    public const string ToolFileAlreadyExists = "NOMAD_TOOL_FILE_ALREADY_EXISTS";
    public const string ToolResourceLimitExceeded = "NOMAD_TOOL_RESOURCE_LIMIT_EXCEEDED";
    public const string ToolExecutionFailed = "NOMAD_TOOL_EXECUTION_FAILED";
    public const string ToolExecutionTimeout = "NOMAD_TOOL_EXECUTION_TIMEOUT";
    public const string ToolExecutionCancelled = "NOMAD_TOOL_EXECUTION_CANCELLED";
    public const string ToolInternalError = "NOMAD_TOOL_INTERNAL_ERROR";
    public const string ToolRequestNotFound = "NOMAD_TOOL_REQUEST_NOT_FOUND";
    public const string ToolModuleDisabled = "NOMAD_TOOL_BROKER_DISABLED";

    // ADVANCED-01F: Filesystem & Archives Engine
    public const string ToolDirectoryNotFound = "NOMAD_TOOL_DIRECTORY_NOT_FOUND";
    public const string ToolDirectoryAlreadyExists = "NOMAD_TOOL_DIRECTORY_ALREADY_EXISTS";
    public const string ToolAccessDenied = "NOMAD_TOOL_ACCESS_DENIED";
    public const string ToolInvalidPath = "NOMAD_TOOL_INVALID_PATH";
    public const string ToolInvalidArgument = "NOMAD_TOOL_INVALID_ARGUMENT";
    public const string ToolUnsupportedFormat = "NOMAD_TOOL_UNSUPPORTED_FORMAT";
    public const string ToolArchiveInvalid = "NOMAD_TOOL_ARCHIVE_INVALID";
    public const string ToolArchiveCorrupted = "NOMAD_TOOL_ARCHIVE_CORRUPTED";
    public const string ToolArchiveEncrypted = "NOMAD_TOOL_ARCHIVE_ENCRYPTED";
    public const string ToolArchiveUnsafe = "NOMAD_TOOL_ARCHIVE_UNSAFE";
    public const string ToolArchiveLimitExceeded = "NOMAD_TOOL_ARCHIVE_LIMIT_EXCEEDED";
    public const string ToolInsufficientDiskSpace = "NOMAD_TOOL_INSUFFICIENT_DISK_SPACE";
    public const string ToolOperationCancelled = "NOMAD_TOOL_OPERATION_CANCELLED";
    public const string ToolOperationTimeout = "NOMAD_TOOL_OPERATION_TIMEOUT";
    public const string ToolConflictDetected = "NOMAD_TOOL_CONFLICT_DETECTED";
    public const string ToolProviderUnavailable = "NOMAD_TOOL_PROVIDER_UNAVAILABLE";

    // NOMAD AI AGENT ENGINE — WAVE 1: Agent Foundation
    public const string AgentRunNotFound = "NOMAD_AGENT_RUN_NOT_FOUND";
    public const string AgentAttemptNotFound = "NOMAD_AGENT_ATTEMPT_NOT_FOUND";
    public const string AgentInvalidInput = "NOMAD_AGENT_INVALID_INPUT";
    public const string AgentInvalidStatus = "NOMAD_AGENT_INVALID_STATUS";
    public const string AgentInvalidTransition = "NOMAD_AGENT_INVALID_TRANSITION";
    public const string AgentBudgetExceeded = "NOMAD_AGENT_BUDGET_EXCEEDED";

    public const string CliUnknownCommand = "NOMAD_CLI_UNKNOWN_COMMAND";
    public const string CliInvalidArgument = "NOMAD_CLI_INVALID_ARGUMENT";

    public const string InternalError = "NOMAD_INTERNAL_ERROR";
}

/// <summary>
/// Єдина модель помилки NOMAD: стабільний код, категорія, коротке повідомлення,
/// технічний контекст, можливість відновлення та рівень критичності.
/// </summary>
public sealed class NomadError
{
    public string Code { get; init; } = NomadErrorCodes.InternalError;
    public ErrorCategory Category { get; init; } = ErrorCategory.Internal;
    public string Message { get; init; } = "Внутрішня помилка NOMAD.";
    public IReadOnlyDictionary<string, string> Context { get; init; } = new Dictionary<string, string>();
    public bool Recoverable { get; init; } = true;
    public ErrorSeverity Severity { get; init; } = ErrorSeverity.Medium;
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;

    public NomadErrorDto ToDto() => new()
    {
        Code = Code,
        Category = Category.ToString(),
        Message = Message,
        Context = Context.Count == 0 ? null : new Dictionary<string, string>(Context),
        Recoverable = Recoverable,
        Severity = Severity.ToString(),
        Timestamp = Timestamp.ToString("O")
    };
}

/// <summary>DTO для JSON-відповіді API та CLI (camelCase, однаковий для всіх клієнтів).</summary>
public sealed class NomadErrorDto
{
    [JsonPropertyName("code")] public string Code { get; init; } = "";
    [JsonPropertyName("category")] public string Category { get; init; } = "";
    [JsonPropertyName("message")] public string Message { get; init; } = "";
    [JsonPropertyName("context")] public Dictionary<string, string>? Context { get; init; }
    [JsonPropertyName("recoverable")] public bool Recoverable { get; init; }
    [JsonPropertyName("severity")] public string Severity { get; init; } = "";
    [JsonPropertyName("timestamp")] public string Timestamp { get; init; } = "";
}

public sealed class NomadErrorEnvelope
{
    [JsonPropertyName("error")] public NomadErrorDto Error { get; init; } = new();
}

/// <summary>Виняток, що несе структурований <see cref="NomadError"/>.</summary>
public class NomadException : Exception
{
    public NomadError Error { get; }

    public NomadException(NomadError error, Exception? inner = null)
        : base(error.Message, inner)
    {
        Error = error;
    }

    public static NomadException Create(
        string code,
        ErrorCategory category,
        string message,
        ErrorSeverity severity = ErrorSeverity.Medium,
        bool recoverable = true,
        IDictionary<string, string>? context = null,
        Exception? inner = null)
        => new(new NomadError
        {
            Code = code,
            Category = category,
            Message = message,
            Severity = severity,
            Recoverable = recoverable,
            Context = context is null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string>(context)
        }, inner);
}
