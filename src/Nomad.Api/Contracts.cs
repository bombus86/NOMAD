using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Nomad.Chat;
using Nomad.Chat.Tools;

namespace Nomad.Api;

public sealed class HealthResponse
{
    public string Status { get; init; } = "ok";
    public string Service { get; init; } = "NOMAD";
    public string Version { get; init; } = "";
    public string Revision { get; init; } = "";
    public long UptimeSeconds { get; init; }
    public string Timestamp { get; init; } = "";
}

public sealed class PlatformInfoDto
{
    public string Os { get; init; } = "";
    public string OsVersion { get; init; } = "";
    public string Architecture { get; init; } = "";
    public string Framework { get; init; } = "";
    public string Profile { get; init; } = "";
    public string ProfileStatus { get; init; } = "";
    public string ProfileDetail { get; init; } = "";
    public bool CpuOnly { get; init; } = true;
}

public sealed class RootInfoDto
{
    public string Path { get; init; } = "";
    public string Source { get; init; } = "";
    public bool MarkerPresent { get; init; }
    public string DataDir { get; init; } = "";
}

public sealed class ConfigInfoDto
{
    public string Status { get; init; } = "ok";
    public string Path { get; init; } = "config/nomad.json";
    public string LocalPath { get; init; } = "config/nomad.local.json";
    public bool LocalPresent { get; init; }
    public bool LocalCreatedThisRun { get; init; }
    public int Version { get; init; }
    public string InstanceName { get; init; } = "";
    public string UiLanguage { get; init; } = "";
    public string ResponseLanguage { get; init; } = "";
    public string DefaultAiMode { get; init; } = "";
}

public sealed class DatabaseInfoDto
{
    public string Status { get; init; } = "ok";
    public string Path { get; init; } = "";
    public bool Exists { get; init; }
    public int SchemaVersion { get; init; }
    public int LatestSchemaVersion { get; init; }
    public long SizeBytes { get; init; }
    public int SystemEvents { get; init; }
    public string MigrationMode { get; init; } = "PRAGMA user_version, transactional";
}

public sealed class ComponentStatusDto
{
    public string Name { get; init; } = "";
    public string Title { get; init; } = "";
    public string Status { get; init; } = "";
    public string Detail { get; init; } = "";
    public IReadOnlyList<string> Dependencies { get; init; } = Array.Empty<string>();
}

public sealed class CpuLimitDto
{
    public bool Enforced { get; init; }
    public string Mechanism { get; init; } = "";
    public int RequestedPercent { get; init; }
    public int EffectivePercent { get; init; }
    public string Detail { get; init; } = "";
}

public sealed class ResourcesInfoDto
{
    public string ConfiguredProfile { get; init; } = "";
    public string EffectiveProfile { get; init; } = "";
    public bool LowResource { get; init; }
    public int CpuLimitPercent { get; init; }
    public int RamReservePercent { get; init; }
    public int DiskReserveGb { get; init; }
    public double TotalRamGb { get; init; }
    public double AvailableRamGb { get; init; }
    public double UsedRamGb { get; init; }
    /// <summary>Фактичне поточне навантаження CPU всієї системи, % (не ліміт).</summary>
    public double CpuLoadPercent { get; init; }
    public bool RamReserveOk { get; init; }
    public int LogicalCores { get; init; }
    public double? RootVolumeFreeGb { get; init; }
    public bool? RootVolumeReserveOk { get; init; }
    public string RootVolumePath { get; init; } = "";
    public double ProcessCpuPercent { get; init; }
    public CpuLimitDto CpuLimit { get; init; } = new();
    public string DiskRule { get; init; } = "Adaptive overflow protection: 0.5% of the volume, clamped to 1–2 GiB, applies only to the volume that contains the NOMAD root; explicit resources.diskReserveGb overrides it";
}

public sealed class AiInfoDto
{
    public string DefaultMode { get; init; } = "AUTO";
    public IReadOnlyList<string> ConfigurableModes { get; init; } = new[] { "AUTO", "BASIC", "MANUAL" };
    public string Status { get; init; } = "READY";
    public string Detail { get; init; } = "";
    public string LlmStatus { get; init; } = "NOT CONFIGURED";
    public string LlmDetail { get; init; } = "";
    public string TranslationStatus { get; init; } = "NOT CONFIGURED";
    public string TranslationDetail { get; init; } = "";
}

public sealed class ApiInfoDto
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; }
    public string BaseUrl { get; init; } = "";
    public bool AllowLan { get; init; }
    public bool Running { get; init; }
    public string StartedAt { get; init; } = "";
}

public sealed class SystemStatusResponse
{
    public string Status { get; init; } = "ok";
    public string Product { get; init; } = "";
    public string Version { get; init; } = "";
    public string Edition { get; init; } = "";
    public string Revision { get; init; } = "";
    public string Stage { get; init; } = "MEMORY";
    public int SchemaVersion { get; init; }
    public string Timestamp { get; init; } = "";
    public long UptimeSeconds { get; init; }
    public PlatformInfoDto Platform { get; init; } = new();
    public RootInfoDto Root { get; init; } = new();
    public ConfigInfoDto Config { get; init; } = new();
    public DatabaseInfoDto Database { get; init; } = new();
    public IReadOnlyList<ComponentStatusDto> Components { get; init; } = Array.Empty<ComponentStatusDto>();
    public ResourcesInfoDto Resources { get; init; } = new();
    public AiInfoDto Ai { get; init; } = new();
    public ApiInfoDto Api { get; init; } = new();
}

// ==================== CORE-01: chat, knowledge, memory, settings ====================

public sealed class InfoResponse
{
    public SystemStatusResponse Status { get; init; } = new();
    public IReadOnlyList<CapabilityInfo> Capabilities { get; init; } = Array.Empty<CapabilityInfo>();
    public ChatSettings Settings { get; init; } = new();
    public IReadOnlyList<string> Commands { get; init; } = Array.Empty<string>();
}

public sealed class CapabilitiesResponse
{
    public string Language { get; init; } = "uk";
    public IReadOnlyList<CapabilityInfo> Capabilities { get; init; } = Array.Empty<CapabilityInfo>();
}

public sealed class UpdateSettingsRequest
{
    public string? UiLanguage { get; set; }
    public string? ResponseLanguage { get; set; }
}

public sealed class CreateConversationRequest
{
    public string? Title { get; set; }
    public string? Language { get; set; }
}

public sealed class UpdateConversationRequest
{
    public string? Title { get; set; }
}

public sealed class SendMessageRequest
{
    public string? ConversationId { get; set; }
    public string? Text { get; set; }
    public string? ClientMessageId { get; set; }
    public string? Language { get; set; }
}

public sealed class ConversationsResponse
{
    public IReadOnlyList<ChatConversation> Conversations { get; init; } = Array.Empty<ChatConversation>();
}

public sealed class ClearContextResponse
{
    public bool Cleared { get; init; } = true;
    public string ConversationId { get; init; } = "";
    public string? ContextClearedAt { get; init; }
}

public sealed class DeletedResponse
{
    public bool Deleted { get; init; } = true;
    public string Id { get; init; } = "";
}

public sealed class SearchRequest
{
    public string? Query { get; set; }
    public int? Limit { get; set; }
    public string? Language { get; set; }
    public string? Origin { get; set; }
    public string? Type { get; set; }
    public bool? TitleOnly { get; set; }
    /// <summary>FTS_ONLY | SEMANTIC_ONLY | HYBRID | AUTO (EMBEDDING-01 §7); null = поточний режим.</summary>
    public string? Mode { get; set; }
}

public sealed class UpdateDocumentRequest
{
    public string? Title { get; set; }
    public string? Content { get; set; }
    public string? Language { get; set; }
}

public sealed class ImportDocumentRequest
{
    public string? Filename { get; set; }
    public string? Title { get; set; }
    public string? Content { get; set; }
    public string? Language { get; set; }
    public string? Origin { get; set; }
}

public sealed class DocumentsResponse
{
    public IReadOnlyList<KnowledgeDocument> Documents { get; init; } = Array.Empty<KnowledgeDocument>();
}

public sealed class MemoryListResponse
{
    /// <summary>Записи пам'яті (назва drafts збережена для сумісності API CORE-01/MINIMAL-01).</summary>
    public IReadOnlyList<MemoryDraft> Drafts { get; init; } = Array.Empty<MemoryDraft>();
    public int Count { get; init; }
}

public sealed class CreateMemoryRequest
{
    public string? Category { get; set; }
    public string? Content { get; set; }
    public string? Title { get; set; }
    public string? Source { get; set; }
    public string? Reliability { get; set; }
    public double? Confidence { get; set; }
    public string? SourceRef { get; set; }
    public string? ProjectRef { get; set; }
    public string? ConversationId { get; set; }
    public string? MessageId { get; set; }
    public bool? Approve { get; set; }
}

public sealed class UpdateMemoryRequest
{
    public string? Title { get; set; }
    public string? Content { get; set; }
    public string? Category { get; set; }
    public string? Reliability { get; set; }
    public string? SourceRef { get; set; }
    public string? ProjectRef { get; set; }
}

public sealed class SetMemoryStatusRequest
{
    public string? Status { get; set; }
}

// ---------- ADVANCED-01C: Memory Suggestions ----------

public sealed class UpdateMemorySuggestionRequest
{
    public string? Content { get; set; }
    public string? Category { get; set; }
    public string? Title { get; set; }
}

public sealed class MemorySuggestionDecisionRequest
{
    public string? ConflictAction { get; set; }
    public string? Reason { get; set; }
}

public sealed class MemorySuggestionCategoryRequest
{
    public string? Category { get; set; }
}

public sealed class MemorySuggestionCategoryResponse
{
    public string Category { get; init; } = "";
    public bool Refused { get; init; }
    public bool Removed { get; init; }
}

public sealed class TranslateRequest
{
    public string? Text { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
}

// ==================== ADVANCED-01D: NOMAD TRANSLATION ENGINE ====================

public sealed class TranslationDetectRequest
{
    public string? Text { get; set; }
}

public sealed class TranslationTranslateRequest
{
    public string? Text { get; set; }
    public string? SourceLanguage { get; set; }
    public string? TargetLanguage { get; set; }
    public string? Engine { get; set; }
    public string? ConversationId { get; set; }
}

public sealed class TranslationDetectionDto
{
    public string Language { get; init; } = "und";
    public string Confidence { get; init; } = "LOW";
    public bool Ambiguous { get; init; }
    public bool Mixed { get; init; }
    public bool IsCodeLike { get; init; }
    public IReadOnlyList<string> Alternatives { get; init; } = Array.Empty<string>();
    public string Reason { get; init; } = "";
    public double? Score { get; init; }

    public static TranslationDetectionDto From(Nomad.Chat.Translation.LanguageDetectionResult r) => new()
    {
        Language = r.Language,
        Confidence = r.ConfidenceName,
        Ambiguous = r.Ambiguous,
        Mixed = r.Mixed,
        IsCodeLike = r.IsCodeLike,
        Alternatives = r.Alternatives,
        Reason = r.Reason,
        Score = r.Score
    };
}

public sealed class TranslationFragmentFailureDto
{
    public int Index { get; init; }
    public int Total { get; init; }
    public string Reason { get; init; } = "";
}

public sealed class TranslationResponseDto
{
    public bool Success { get; init; }
    public string Status { get; init; } = "";
    public string SourceLanguage { get; init; } = "und";
    public string TargetLanguage { get; init; } = "";
    public string? TranslatedText { get; init; }
    public string Engine { get; init; } = "none";
    public string Message { get; init; } = "";
    public bool SameLanguage { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public IReadOnlyList<TranslationFragmentFailureDto> FailedFragments { get; init; } = Array.Empty<TranslationFragmentFailureDto>();
    public TranslationDetectionDto? Detection { get; init; }
    public string? ResolvedBy { get; init; }
    public int Chunks { get; init; }
    public long DurationMs { get; init; }

    public static TranslationResponseDto From(Nomad.Chat.Translation.TranslationOutcome o) => new()
    {
        Success = o.Success,
        Status = o.Status,
        SourceLanguage = o.SourceLanguage,
        TargetLanguage = o.TargetLanguage,
        TranslatedText = o.TranslatedText,
        Engine = o.Engine,
        Message = o.Message,
        SameLanguage = o.SameLanguage,
        Warnings = o.Warnings,
        FailedFragments = o.FailedFragments.Select(f => new TranslationFragmentFailureDto { Index = f.Index, Total = f.Total, Reason = f.Reason }).ToList(),
        Detection = o.Detection is null ? null : TranslationDetectionDto.From(o.Detection),
        ResolvedBy = o.ResolvedBy,
        Chunks = o.Chunks,
        DurationMs = o.DurationMs
    };
}

public sealed class TranslationLanguagesResponse
{
    public IReadOnlyList<Nomad.Chat.Translation.TranslationLanguageInfo> Languages { get; init; } = Array.Empty<Nomad.Chat.Translation.TranslationLanguageInfo>();
    public IReadOnlyList<Nomad.Chat.Translation.TranslationDirectionInfo> Directions { get; init; } = Array.Empty<Nomad.Chat.Translation.TranslationDirectionInfo>();
    public string DefaultSourceLanguage { get; init; } = "auto";
    public string DefaultTargetLanguage { get; init; } = "uk";
    public string DefaultEngine { get; init; } = "auto";
    public bool AllowCloud { get; init; }
}

public sealed class TranslationEnginesResponse
{
    public IReadOnlyList<Nomad.Chat.Translation.TranslationEngineInfo> Engines { get; init; } = Array.Empty<Nomad.Chat.Translation.TranslationEngineInfo>();
    public string DefaultEngine { get; init; } = "auto";
    public bool AllowCloud { get; init; }
}

public sealed class SetAiModeRequest
{
    public string? Mode { get; set; }
}

/// <summary>Wave 1: запит на зміну режиму виконання BASIC / AUTO / MANUAL (POST /api/gpu/mode).</summary>
public sealed class SetGpuModeRequest
{
    public string? Mode { get; set; }
}

public sealed class SelectAiModelRequest
{
    public string? Id { get; set; }
}

public sealed class StartAiRequest
{
    public string? Id { get; set; }
}

// ==================== EMBEDDING-01: NOMAD EMBEDDING ENGINE ====================

public sealed class EmbeddingTextRequest
{
    /// <summary>Текст для створення embedding.</summary>
    public string? Text { get; set; }
    /// <summary>query (типово) або document.</summary>
    public string? Kind { get; set; }
    /// <summary>Повертати сам вектор (типово false — лише розмірність і метадані).</summary>
    public bool? IncludeVector { get; set; }
}

public sealed class EmbeddingIndexRequest
{
    /// <summary>false — інкрементальна індексація (лише нові/змінені джерела); true — повна перебудова.</summary>
    public bool? Rebuild { get; set; }
}

public sealed class SetEmbeddingModeRequest
{
    public string? Mode { get; set; }
}

// ==================== ADVANCED-01B: Task Planner ====================

public sealed class PlanStepInputRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? ExpectedResult { get; set; }
    public IReadOnlyList<string>? DependsOn { get; set; }
    public IReadOnlyList<string>? RequiredCapabilities { get; set; }
    public string? PermissionLevel { get; set; }
    public string? ActualResult { get; set; }
    public string? Notes { get; set; }
}

public sealed class CreatePlanRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Goal { get; set; }
    public string? OriginalRequest { get; set; }
    public string? Language { get; set; }
    public string? ConversationId { get; set; }
    public string? MessageId { get; set; }
    public bool? Activate { get; set; }
    public IReadOnlyList<PlanStepInputRequest>? Steps { get; set; }
}

public sealed class UpdatePlanRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Goal { get; set; }
}

public sealed class MoveStepRequest
{
    public int? NewNumber { get; set; }
}

public sealed class SetDependenciesRequest
{
    public IReadOnlyList<string>? DependsOn { get; set; }
}

public sealed class CompleteStepRequest
{
    public string? Result { get; set; }
    public bool? ConfirmWithoutResult { get; set; }
}

public sealed class FailStepRequest
{
    public string? Reason { get; set; }
}

public sealed class ChangeStepStatusRequest
{
    public string? Status { get; set; }
    public string? Note { get; set; }
    public string? ActualResult { get; set; }
    public bool? ConfirmWithoutResult { get; set; }
}

public sealed class SetPlanStatusRequest
{
    public string? Status { get; set; }
}

public sealed class ProposeChangeRequest
{
    public string? Request { get; set; }
    public string? Language { get; set; }
}

public sealed class ApplyProposalRequest
{
    public bool? Confirm { get; set; }
}

public sealed class PlansResponse
{
    public IReadOnlyList<TaskPlanSummary> Plans { get; init; } = Array.Empty<TaskPlanSummary>();
    public int Count { get; init; }
}

public sealed class PlanProposalsResponse
{
    public IReadOnlyList<TaskPlanProposal> Proposals { get; init; } = Array.Empty<TaskPlanProposal>();
    public int Count { get; init; }
}

public sealed class PlanProgressResponse
{
    public string PlanId { get; init; } = "";
    public TaskPlanProgress Progress { get; init; } = new();
}

public sealed class PlanBlockersResponse
{
    public string PlanId { get; init; } = "";
    public IReadOnlyList<TaskPlanBlocker> Blockers { get; init; } = Array.Empty<TaskPlanBlocker>();
    public int Count { get; init; }
}

// ==================== Tool Broker (ADVANCED-01E) ====================

public sealed class ToolsResponse
{
    public IReadOnlyList<ToolDescriptor> Tools { get; init; } = Array.Empty<ToolDescriptor>();
    public int Count { get; init; }
}

public sealed class ToolExecuteRequest
{
    public JsonObject? Parameters { get; set; }
    public string? Source { get; set; }
    public string? ConversationId { get; set; }
    public string? SessionId { get; set; }
    public string? UserContext { get; set; }
}

public sealed class ToolApproveRequest
{
    public string? Note { get; set; }
    public JsonObject? Parameters { get; set; }
}

public sealed class ToolRejectRequest
{
    public string? Note { get; set; }
}

public sealed class ToolRequestsResponse
{
    public IReadOnlyList<ToolRequestRecord> Requests { get; init; } = Array.Empty<ToolRequestRecord>();
    public int Count { get; init; }
}

public sealed class ToolHistoryResponse
{
    public IReadOnlyList<ToolExecutionLogEntry> Entries { get; init; } = Array.Empty<ToolExecutionLogEntry>();
    public int Count { get; init; }
}

public sealed class ToolStatusResponse
{
    public string ToolId { get; init; } = "";
    public ToolDescriptor? Tool { get; init; }
    public ToolBrokerStatus Broker { get; init; } = new();
    public IReadOnlyList<ToolRequestRecord> RecentRequests { get; init; } = Array.Empty<ToolRequestRecord>();
    public int RecentCount { get; init; }
}

// Доповнення Perception Readiness: каталог можливостей і провайдери.
public sealed class ToolCapabilitiesResponse
{
    public IReadOnlyList<ToolCapabilityStatusInfo> Capabilities { get; init; } = Array.Empty<ToolCapabilityStatusInfo>();
    public int Count { get; init; }
    public int Available { get; init; }
    public int Blocked { get; init; }
    public int Planned { get; init; }
}

public sealed class ToolProvidersResponse
{
    public IReadOnlyList<ToolProviderDescriptor> Providers { get; init; } = Array.Empty<ToolProviderDescriptor>();
    public int Count { get; init; }
}
