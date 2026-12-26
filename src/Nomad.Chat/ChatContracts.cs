using System.Text.Json.Serialization;
using Nomad.Ai;

namespace Nomad.Chat;

public static class ChatRoles
{
    public const string User = "user";
    public const string Assistant = "assistant";
    public const string System = "system";
}

public static class KnowledgeOrigins
{
    public const string System = "SYSTEM";
    public const string User = "USER";
    public const string Unverified = "UNVERIFIED";
    public static readonly string[] All = { System, User, Unverified };
}

public static class KnowledgeSourceTypes
{
    public const string Builtin = "builtin";
    public const string Txt = "txt";
    public const string Md = "md";
    public const string Pdf = "pdf";
    public const string Docx = "docx";
    public const string Rtf = "rtf";
    public const string Text = "text";
    public static readonly string[] All = { Builtin, Txt, Md, Pdf, Docx, Rtf, Text };
    /// <summary>Формати, які можна імпортувати з файлів (STANDARD-01 §1).</summary>
    public static readonly string[] Importable = { Txt, Md, Pdf, Docx, Rtf };
}

public static class MemoryCategories
{
    public const string User = "USER";
    public const string Project = "PROJECT";
    public const string Preference = "PREFERENCE";
    public const string Event = "EVENT";
    public const string System = "SYSTEM";
    public static readonly string[] All = { User, Project, Preference, Event, System };
    /// <summary>Категорії, доступні користувачу для створення/редагування звичайних записів (SYSTEM — лише ідентичність NOMAD).</summary>
    public static readonly string[] UserAssignable = { User, Project, Preference, Event };
}

public static class MemoryStatuses
{
    public const string Draft = "DRAFT";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public static readonly string[] All = { Draft, Approved, Rejected };
}

/// <summary>Рівень достовірності запису пам'яті (MEMORY-01 §5).</summary>
public static class MemoryReliabilities
{
    public const string Confirmed = "CONFIRMED";
    public const string Inferred = "INFERRED";
    public const string Unverified = "UNVERIFIED";
    public static readonly string[] All = { Confirmed, Inferred, Unverified };
}

/// <summary>Єдина система статусів каталогу можливостей (ТЗ CORE-01 §9).</summary>
public static class CapabilityStatuses
{
    public const string Implemented = "IMPLEMENTED";
    public const string Tested = "TESTED";
    public const string Pass = "PASS";
    public const string Partial = "PARTIAL";
    public const string FoundationOnly = "FOUNDATION ONLY";
    public const string Planned = "PLANNED";
    public const string Deferred = "DEFERRED";
    public const string Blocked = "BLOCKED";
    public const string NotImplemented = "NOT IMPLEMENTED";
    public const string NotConfigured = "NOT CONFIGURED";
}

public sealed class ChatMessageMeta
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<WebEvidence>? WebEvidence { get; set; }
    public string Mode { get; set; } = "";
    public string? Intent { get; set; }
    public string? Query { get; set; }
    public string? LlmStatus { get; set; }
    public List<string> PromptSignals { get; set; } = new();
    public List<SourceRef> Sources { get; set; } = new();
    public List<MemoryRef> MemoryUsed { get; set; } = new();
    public int? ContextEstimatedTokens { get; set; }
    public int? ContextMessages { get; set; }
    public string? Warning { get; set; }
    /// <summary>Повідомлення про недоступність локальної LLM (українською), якщо відповідь базового режиму.</summary>
    public string? LlmNotice { get; set; }

    // ----- ADVANCED-01A: метадані Assistant Orchestrator (лише коли задано; старі meta не змінюються) -----
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OrchestratorCategory { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OrchestratorRoute { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BehaviorLevel { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RequiresConfirmation { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RequiresSeparatePermission { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProposedAction { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ContextPartial { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ContextSources { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? UnifiedContextTokens { get; set; }

    // ----- ADVANCED-01C: стисле сповіщення про пропозиції пам'яті (лише коли створено DRAFT; не блокує чат) -----
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MemorySuggestionNotice { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? MemorySuggestionIds { get; set; }
}

/// <summary>Запис пам'яті, використаний у відповіді (для meta та майбутньої AI-підсистеми).</summary>
public sealed class MemoryRef
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string Reliability { get; set; } = "";
    public string Source { get; set; } = "";
}

public sealed class SourceRef
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RetrievedAt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RetrievalStatus { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsMock { get; set; }
    public string DocumentId { get; set; } = "";
    public string Title { get; set; } = "";
    public string SourceType { get; set; } = "";
    public string Origin { get; set; } = "";
    /// <summary>Початкова назва файлу або позначення джерела (напр., "notes.txt", "builtin").</summary>
    public string SourceName { get; set; } = "";
    public double Score { get; set; }
    public string? Snippet { get; set; }
}

public sealed record WebEvidence(string Title, string Url, string RetrievedAt, string Status,
    string Text, bool IsMock, int Position);

public sealed class ChatMessage
{
    public string Id { get; init; } = "";
    public string ConversationId { get; init; } = "";
    public string Role { get; init; } = ChatRoles.User;
    public string Content { get; init; } = "";
    public string? Language { get; init; }
    public string CreatedAt { get; init; } = "";
    public string? ClientMessageId { get; init; }
    public string? ReplyTo { get; init; }
    public ChatMessageMeta Meta { get; init; } = new();
}

public sealed class ChatConversation
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Language { get; init; } = "uk";
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public string? ContextClearedAt { get; init; }
    public int MessageCount { get; init; }
    public string? Preview { get; init; }
    public IReadOnlyList<ChatMessage>? Messages { get; init; }
}

public sealed class ChatSettings
{
    public string UiLanguage { get; init; } = "uk";
    public string ResponseLanguage { get; init; } = "auto";
    public int MaxHistoryTokens { get; init; } = 2048;
    public string ContextUnitNote { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
}

public sealed class KnowledgeDocument
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string SourceType { get; init; } = "";
    public string Origin { get; init; } = "";
    public string? Language { get; init; }
    public string ImportedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    /// <summary>Розмір вилученого тексту в байтах UTF-8.</summary>
    public long SizeBytes { get; init; }
    /// <summary>Розмір початкового файлу в байтах (0 для текстів, введених без файлу).</summary>
    public long OriginalSizeBytes { get; init; }
    /// <summary>Початкова назва файлу або інше позначення джерела (напр., "text input", "builtin").</summary>
    public string SourceName { get; init; } = "";
    public int CharCount { get; init; }
    public int ChunkCount { get; init; }
    public string Checksum { get; init; } = "";
    public string Status { get; init; } = "READY";
    public int? PageCount { get; init; }
    public bool PromptSuspicious { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public string? Content { get; init; }
}

public sealed class SearchHit
{
    public string DocumentId { get; init; } = "";
    public string Title { get; init; } = "";
    public string SourceType { get; init; } = "";
    public string Origin { get; init; } = "";
    public string? Language { get; init; }
    public string ImportedAt { get; init; } = "";
    public string SourceName { get; init; } = "";
    public string Snippet { get; init; } = "";
    public double Score { get; init; }
    public int ChunkIndex { get; init; }
    public string? Heading { get; init; }
    /// <summary>Який пошук знайшов результат: fts (FTS5), semantic (embedding), hybrid (обидва канали).</summary>
    public string SearchType { get; init; } = "fts";
    /// <summary>Косинусна подібність семантичного каналу (0..1), якщо результат знайдено семантично.</summary>
    public double? SemanticScore { get; init; }
}

/// <summary>Фільтри пошуку в базі знань (STANDARD-01 §2): походження, тип документа, лише назва; режим пошуку (EMBEDDING-01 §7).</summary>
public sealed class SearchOptions
{
    public string? Origin { get; init; }
    public string? SourceType { get; init; }
    public bool TitleOnly { get; init; }
    /// <summary>FTS_ONLY | SEMANTIC_ONLY | HYBRID | AUTO; null = поточний налаштований режим.</summary>
    public string? Mode { get; init; }

    public static SearchOptions Default { get; } = new();
}

public sealed class SearchResponse
{
    public string Query { get; init; } = "";
    public int Count { get; init; }
    public IReadOnlyList<SearchHit> Results { get; init; } = Array.Empty<SearchHit>();
    public string Message { get; init; } = "";
    public string MessageLanguage { get; init; } = "uk";
    public string? OriginFilter { get; init; }
    public string? TypeFilter { get; init; }
    public bool TitleOnly { get; init; }
    /// <summary>Фактичний режим пошуку: FTS_ONLY, SEMANTIC_ONLY або HYBRID.</summary>
    public string SearchMode { get; init; } = "FTS_ONLY";
    /// <summary>Пояснення відкату на FTS5 або причини відсутності семантичних результатів.</summary>
    public string? Notice { get; init; }
}

public sealed class ImportDocumentResult
{
    public bool Success { get; init; }
    /// <summary>true, якщо документ із таким самим вмістом уже є в базі знань (дублікат не створено).</summary>
    public bool Duplicate { get; init; }
    public KnowledgeDocument? Document { get; init; }
    public string Message { get; init; } = "";
    public string? ErrorCode { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

public sealed class BatchImportItem
{
    public string Filename { get; init; } = "";
    public bool Success { get; init; }
    public bool Duplicate { get; init; }
    public string? DocumentId { get; init; }
    public string? Title { get; init; }
    public string? Format { get; init; }
    public string Message { get; init; } = "";
    public string? ErrorCode { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

public sealed class BatchImportResult
{
    public int Total { get; init; }
    public int Imported { get; init; }
    public int Duplicates { get; init; }
    public int Failed { get; init; }
    public IReadOnlyList<BatchImportItem> Results { get; init; } = Array.Empty<BatchImportItem>();
    public string Message { get; init; } = "";
}

public sealed record MemoryDraft
{
    public string Id { get; init; } = "";
    public string Category { get; init; } = MemoryCategories.User;
    public string Title { get; init; } = "";
    public string Content { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public string Source { get; init; } = "";
    public string? SourceRef { get; init; }
    public double Confidence { get; init; } = 0.5;
    public string Reliability { get; init; } = MemoryReliabilities.Unverified;
    public string Status { get; init; } = MemoryStatuses.Draft;
    public string? ConversationId { get; init; }
    public string? MessageId { get; init; }
    public string? DecidedAt { get; init; }
    public string? ConfirmedAt { get; init; }
    public string? ProjectRef { get; init; }
    /// <summary>Системна ідентичність NOMAD (SYSTEM): захищена від редагування й видалення користувачем.</summary>
    public bool Protected { get; init; }
    public double? Score { get; init; }
}

public sealed class MemorySearchResponse
{
    public string Query { get; init; } = "";
    public int Count { get; init; }
    public IReadOnlyList<MemoryDraft> Results { get; init; } = Array.Empty<MemoryDraft>();
    public string Message { get; init; } = "";
    public string MessageLanguage { get; init; } = "uk";
}

/// <summary>Елемент контексту пам'яті для CHAT і майбутньої AI-підсистеми.</summary>
public sealed class MemoryContextItem
{
    public string Id { get; init; } = "";
    public string Category { get; init; } = "";
    public string Title { get; init; } = "";
    public string Content { get; init; } = "";
    public string Reliability { get; init; } = "";
    public string Source { get; init; } = "";
    public string? SourceRef { get; init; }
    public double Score { get; init; }
    public int EstimatedTokens { get; init; }
}

public sealed class MemoryContextResult
{
    public IReadOnlyList<MemoryContextItem> Items { get; init; } = Array.Empty<MemoryContextItem>();
    public int EstimatedTokens { get; init; }
    public int MaxTokens { get; init; }
    public int Candidates { get; init; }
    public bool Truncated { get; init; }
    public string UnitNote { get; init; } = "";
}

/// <summary>Інтерфейс формування релевантного контексту пам'яті (MEMORY-01 §7).</summary>
public interface IMemoryContextProvider
{
    MemoryContextResult BuildContext(string? query, int? maxTokens = null, string[]? categories = null);
}

public sealed class MemoryExport
{
    public string ExportedAt { get; init; } = "";
    public string Product { get; init; } = "NOMAD ВІ";
    public string Version { get; init; } = "";
    public string Revision { get; init; } = "";
    public int Count { get; init; }
    public IReadOnlyList<MemoryDraft> Records { get; init; } = Array.Empty<MemoryDraft>();
}

public sealed class MemoryStats
{
    public int Total { get; init; }
    public int Drafts { get; init; }
    public int Approved { get; init; }
    public int Rejected { get; init; }
    public int Confirmed { get; init; }
    public int Inferred { get; init; }
    public int Unverified { get; init; }
    public int Identity { get; init; }
    public int Refusals { get; init; }
}

public sealed class CapabilityInfo
{
    public string Id { get; init; } = "";
    public string Group { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Status { get; init; } = CapabilityStatuses.Planned;
    public IReadOnlyList<string> Dependencies { get; init; } = Array.Empty<string>();
    public string Usage { get; init; } = "";
}

public sealed class ComponentInfo
{
    public string Name { get; init; } = "";
    public string Title { get; init; } = "";
    public string Status { get; init; } = "";
    public string Detail { get; init; } = "";
    public IReadOnlyList<string> Dependencies { get; init; } = Array.Empty<string>();
}

/// <summary>Знімок реального стану системи для текстів /info, /status та каталогу можливостей.</summary>
public sealed class SystemSnapshot
{
    public string Product { get; init; } = "NOMAD ВІ";
    public string Version { get; init; } = "";
    public string Edition { get; init; } = "2.1";
    public string Revision { get; init; } = "";
    public string Stage { get; init; } = "STANDARD";
    public string Timestamp { get; init; } = "";
    public string PlatformOs { get; init; } = "";
    public string PlatformVersion { get; init; } = "";
    public string Architecture { get; init; } = "";
    public string Framework { get; init; } = "";
    public string Profile { get; init; } = "";
    public string ProfileStatus { get; init; } = "";
    public string RootPath { get; init; } = "";
    public string RootSource { get; init; } = "";
    public string ConfigPath { get; init; } = "";
    public string ConfigStatus { get; init; } = "ok";
    public string DatabasePath { get; init; } = "";
    public string DatabaseStatus { get; init; } = "ok";
    public int SchemaVersion { get; init; }
    public long DatabaseSizeBytes { get; init; }
    public int SystemEvents { get; init; }
    public string ApiBaseUrl { get; init; } = "";
    public string ApiHost { get; init; } = "127.0.0.1";
    public int ApiPort { get; init; }
    public bool ApiRunning { get; init; }
    public string EffectiveProfile { get; init; } = "";
    public bool CpuLimitEnforced { get; init; }
    public string CpuLimitMechanism { get; init; } = "";
    public int CpuLimitPercent { get; init; }
    public double TotalRamGb { get; init; }
    public double AvailableRamGb { get; init; }
    public double UsedRamGb { get; init; }
    public double CpuLoadPercent { get; init; }
    public int LogicalCores { get; init; }
    public string DefaultAiMode { get; init; } = "AUTO";
    public string LlmStatus { get; init; } = "NOT CONFIGURED";
    public string LlmDetail { get; init; } = "";
    public string TranslationStatus { get; init; } = "NOT CONFIGURED";
    public string TranslationDetail { get; init; } = "";
    /// <summary>Стан NOMAD EMBEDDING ENGINE: NOT CONFIGURED / READY / LIMITED / DISABLED.</summary>
    public string EmbeddingStatus { get; init; } = "NOT CONFIGURED";
    public string EmbeddingDetail { get; init; } = "";
    public string EmbeddingMode { get; init; } = "AUTO";
    /// <summary>Стан NOMAD Assistant Orchestrator (ADVANCED-01A): READY / ERROR / NOT CONFIGURED.</summary>
    public string OrchestratorStatus { get; init; } = "NOT CONFIGURED";
    /// <summary>Стан Task Planner (ADVANCED-01B): READY / ERROR / NOT IMPLEMENTED.</summary>
    public string TaskPlannerStatus { get; init; } = "NOT CONFIGURED";
    public string TaskPlannerDetail { get; init; } = "";
    public string TaskPlannerLlmGeneration { get; init; } = "NOT CONFIGURED";
    public int PlansTotal { get; init; }
    public int PlansActive { get; init; }
    public int PlansCompleted { get; init; }
    public int PlansBlocked { get; init; }
    /// <summary>Стан Memory Suggestions (ADVANCED-01C): READY / DISABLED / NOT CONFIGURED.</summary>
    public string MemorySuggestionsStatus { get; init; } = "NOT CONFIGURED";
    /// <summary>Стан Tool Broker (ADVANCED-01E): READY / DISABLED / NOT CONFIGURED.</summary>
    public string ToolBrokerStatus { get; init; } = "NOT CONFIGURED";
    public string ToolBrokerDetail { get; init; } = "";
    public IReadOnlyList<ComponentInfo> Components { get; init; } = Array.Empty<ComponentInfo>();
}

public sealed record CommandOutcome
{
    public bool Handled { get; init; }
    public string Command { get; init; } = "";
    public string Action { get; init; } = "";
    public string Text { get; init; } = "";
    public string Language { get; init; } = "uk";
    public bool IsError { get; init; }
    public string? ErrorCode { get; init; }
    public ChatConversation? Conversation { get; init; }
    public IReadOnlyList<ChatConversation>? Conversations { get; init; }
    public SearchResponse? Search { get; init; }
    public MemoryDraft? Memory { get; init; }
    public IReadOnlyList<MemoryDraft>? Memories { get; init; }
    public IReadOnlyList<KnowledgeDocument>? Documents { get; init; }
    public KnowledgeDocument? Document { get; init; }
    public TranslationResult? Translation { get; init; }
    // ADVANCED-01B: Task Planner
    public TaskPlan? Plan { get; init; }
    public IReadOnlyList<TaskPlanSummary>? Plans { get; init; }
    public TaskPlanProposal? PlanProposal { get; init; }
    public IReadOnlyList<TaskPlanProposal>? PlanProposals { get; init; }
    // ADVANCED-01C: Memory Suggestions
    public MemorySuggestionRecord? Suggestion { get; init; }
    public IReadOnlyList<MemorySuggestionRecord>? Suggestions { get; init; }
    public MemorySuggestionSummary? SuggestionSummary { get; init; }
    // ADVANCED-01E: Tool Broker
    public Tools.ToolResult? Tool { get; init; }
    public IReadOnlyList<Tools.ToolDescriptor>? Tools { get; init; }
    public Tools.ToolDescriptor? ToolInfo { get; init; }
    public Tools.ToolRequestRecord? ToolRequest { get; init; }
    public IReadOnlyList<Tools.ToolRequestRecord>? ToolRequests { get; init; }
    public IReadOnlyList<Tools.ToolExecutionLogEntry>? ToolHistory { get; init; }
    public Tools.ToolBrokerStatus? ToolStatus { get; init; }
    // Доповнення Perception Readiness: каталог можливостей і провайдери.
    public IReadOnlyList<Tools.ToolCapabilityStatusInfo>? ToolCapabilities { get; init; }
    public IReadOnlyList<Tools.ToolProviderDescriptor>? ToolProviders { get; init; }
}

public sealed class ContextInfo
{
    public int MaxHistoryTokens { get; init; }
    public int EstimatedTokens { get; init; }
    public int IncludedMessages { get; init; }
    public int TotalActiveMessages { get; init; }
    public string UnitNote { get; init; } = "";
}

public sealed class SendMessageResult
{
    public ChatConversation Conversation { get; init; } = new();
    public ChatMessage? UserMessage { get; init; }
    public ChatMessage? AssistantMessage { get; init; }
    public CommandOutcome? Command { get; init; }
    public string Mode { get; init; } = "base";
    public string LlmStatus { get; init; } = "NOT CONFIGURED";
    public IReadOnlyList<SourceRef> Sources { get; init; } = Array.Empty<SourceRef>();
    public ContextInfo? Context { get; init; }
    public bool Duplicate { get; init; }
}
