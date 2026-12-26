namespace Nomad.Chat;

/// <summary>Статуси плану Task Planner (ADVANCED-01B §4).</summary>
public static class PlanStatuses
{
    public const string Draft = "DRAFT";
    public const string Ready = "READY";
    public const string InProgress = "IN_PROGRESS";
    public const string Waiting = "WAITING";
    public const string Paused = "PAUSED";
    public const string Blocked = "BLOCKED";
    public const string Completed = "COMPLETED";
    public const string Cancelled = "CANCELLED";
    public const string Failed = "FAILED";

    public static readonly string[] All =
    {
        Draft, Ready, InProgress, Waiting, Paused, Blocked, Completed, Cancelled, Failed
    };

    public static readonly string[] Terminal = { Completed, Cancelled, Failed };

    public static bool IsKnown(string? status) =>
        status is not null && All.Contains(status, StringComparer.Ordinal);

    public static bool IsTerminal(string? status) =>
        status is not null && Terminal.Contains(status, StringComparer.Ordinal);
}

/// <summary>Статуси кроку плану (ADVANCED-01B §4).</summary>
public static class PlanStepStatuses
{
    public const string Pending = "PENDING";
    public const string Ready = "READY";
    public const string InProgress = "IN_PROGRESS";
    public const string Waiting = "WAITING";
    public const string Blocked = "BLOCKED";
    public const string Completed = "COMPLETED";
    public const string Failed = "FAILED";
    public const string Skipped = "SKIPPED";
    public const string Cancelled = "CANCELLED";

    public static readonly string[] All =
    {
        Pending, Ready, InProgress, Waiting, Blocked, Completed, Failed, Skipped, Cancelled
    };

    /// <summary>Кроки, які не входять у знаменник прогресу (скасовані/пропущені) — правило ADVANCED-01B §15.</summary>
    public static readonly string[] ExcludedFromProgress = { Skipped, Cancelled };

    public static bool IsKnown(string? status) =>
        status is not null && All.Contains(status, StringComparer.Ordinal);

    public static bool IsCompleted(string? status) => status == Completed;
}

/// <summary>Джерело плану: ручне створення, шаблон без LLM, локальна LLM, Orchestrator.</summary>
public static class PlanSources
{
    public const string Manual = "manual";
    public const string Template = "template";
    public const string Llm = "llm";
    public const string Orchestrator = "orchestrator";

    public static readonly string[] All = { Manual, Template, Llm, Orchestrator };
}

public static class PlanProposalStatuses
{
    public const string Pending = "PENDING";
    public const string Applied = "APPLIED";
    public const string Rejected = "REJECTED";
}

/// <summary>Рівні дозволу кроку (та сама модель BALANCED ASSISTANT A/B/C).</summary>
public static class PlanPermissionLevels
{
    public const string A = "A";
    public const string B = "B";
    public const string C = "C";
    public static readonly string[] All = { A, B, C };
    public static bool IsKnown(string? level) => level is A or B or C;
}

/// <summary>Ідентифікатори можливостей/інструментів, потрібних кроку плану.</summary>
public static class PlanCapabilities
{
    public const string NomadInfo = "nomad-info";
    public const string Orchestrator = "orchestrator";
    public const string SystemStatus = "system-status";
    public const string TaskPlanner = "task-planner";
    public const string KnowledgeBase = "knowledge-base";
    public const string Memory = "memory";
    public const string LocalLlm = "local-llm";
    public const string Embedding = "embedding";

    // Інструменти, яких у 01B немає (Tool Broker не реалізовано): кроки з ними блокуються.
    public const string WindowsControl = "windows-control";
    public const string SystemCommand = "system-command";
    public const string FileWrite = "file-write";
    public const string Network = "network";
    public const string InstallProgram = "install-program";

    public static readonly string[] All =
    {
        NomadInfo, Orchestrator, SystemStatus, TaskPlanner, KnowledgeBase, Memory, LocalLlm, Embedding,
        WindowsControl, SystemCommand, FileWrite, Network, InstallProgram
    };

    /// <summary>Можливості, які реально доступні в 01B (без Tool Broker).</summary>
    public static readonly string[] AvailableIn01B =
    {
        NomadInfo, Orchestrator, SystemStatus, TaskPlanner, KnowledgeBase, Memory
    };
}

/// <summary>Крок плану (збережений у SQLite).</summary>
public sealed class TaskPlanStep
{
    public string Id { get; init; } = "";
    public string PlanId { get; init; } = "";
    public int Number { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string ExpectedResult { get; init; } = "";
    public string Status { get; init; } = PlanStepStatuses.Pending;
    /// <summary>Ідентифікатори кроків-залежностей (у межах того самого плану).</summary>
    public IReadOnlyList<string> DependsOn { get; init; } = Array.Empty<string>();
    /// <summary>Номери кроків-залежностей (обчислюється сервісом для CLI/WEB/API).</summary>
    public IReadOnlyList<int> DependsOnNumbers { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> RequiredCapabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> MissingCapabilities { get; init; } = Array.Empty<string>();
    public string PermissionLevel { get; init; } = PlanPermissionLevels.A;
    public string ActualResult { get; init; } = "";
    public string Notes { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public string? CompletedAt { get; init; }
    // ADVANCED-01E: виконання кроку через Tool Broker (окремий контрольований запит, не автоматично).
    public string? ToolId { get; init; }
    public System.Text.Json.Nodes.JsonObject? Parameters { get; init; }
    public string? RequiredPermission { get; init; }
    public string? ApprovalStatus { get; init; }
    public string? ExecutionStatus { get; init; }
    public string? ResultReference { get; init; }
}

/// <summary>Прогрес плану за фактичними статусами кроків (ADVANCED-01B §15).</summary>
public sealed class TaskPlanProgress
{
    public int Total { get; init; }
    public int Completed { get; init; }
    public int Active { get; init; }
    public int Ready { get; init; }
    public int Pending { get; init; }
    public int Waiting { get; init; }
    public int Blocked { get; init; }
    public int Failed { get; init; }
    public int Skipped { get; init; }
    public int Cancelled { get; init; }
    /// <summary>Кроки, що враховуються у відсотку: усі, крім SKIPPED і CANCELLED.</summary>
    public int Mandatory { get; init; }
    public int Percent { get; init; }
    public string Rule { get; init; } =
        "Відсоток = завершені обов'язкові кроки / обов'язкові кроки; SKIPPED і CANCELLED не входять у знаменник; " +
        "100% можливо лише коли всі обов'язкові кроки COMPLETED.";
}

/// <summary>Заблокований/проблемний крок із поясненням (ADVANCED-01B §14).</summary>
public sealed class TaskPlanBlocker
{
    public string StepId { get; init; } = "";
    public int StepNumber { get; init; }
    public string StepName { get; init; } = "";
    public string Code { get; init; } = "";
    public string Reason { get; init; } = "";
    public string Needed { get; init; } = "";
    public bool UserCanDoManually { get; init; } = true;
}

/// <summary>План завдання Task Planner (ADVANCED-01B §4).</summary>
public sealed class TaskPlan
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string OriginalRequest { get; init; } = "";
    public string Goal { get; init; } = "";
    public string Status { get; init; } = PlanStatuses.Draft;
    public string Language { get; init; } = "uk";
    public string Source { get; init; } = PlanSources.Manual;
    public string? ConversationId { get; init; }
    public string? MessageId { get; init; }
    public int Version { get; init; } = 1;
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public IReadOnlyList<TaskPlanStep> Steps { get; init; } = Array.Empty<TaskPlanStep>();
    public TaskPlanProgress Progress { get; init; } = new();
    public IReadOnlyList<TaskPlanBlocker> Blockers { get; init; } = Array.Empty<TaskPlanBlocker>();
    public string? PendingProposalId { get; init; }
    public string ExecutionNote { get; init; } =
        "План не виконується автоматично: кроки позначає користувач; окремий крок із ToolId може бути виконано лише вручну через Tool Broker (/plan exec); автономне виконання всього плану не реалізовано.";
}

/// <summary>Короткий опис плану для списків CLI/WEB/API.</summary>
public sealed class TaskPlanSummary
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Status { get; init; } = PlanStatuses.Draft;
    public string Language { get; init; } = "uk";
    public string Source { get; init; } = PlanSources.Manual;
    public string? ConversationId { get; init; }
    public int Version { get; init; } = 1;
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public int StepsTotal { get; init; }
    public int StepsCompleted { get; init; }
    public int StepsBlocked { get; init; }
    public int ProgressPercent { get; init; }
    public string? PendingProposalId { get; init; }
}

/// <summary>Опис кроку для створення/редагування (залежності — номери або id кроків).</summary>
public sealed class TaskPlanStepInput
{
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string? ExpectedResult { get; init; }
    public IReadOnlyList<string>? DependsOn { get; init; }
    public IReadOnlyList<string>? RequiredCapabilities { get; init; }
    public string? PermissionLevel { get; init; }
    public string? ActualResult { get; init; }
    public string? Notes { get; init; }
    // ADVANCED-01E: інструмент Tool Broker для кроку (необов'язково).
    public string? ToolId { get; init; }
    public System.Text.Json.Nodes.JsonObject? Parameters { get; init; }
    public string? RequiredPermission { get; init; }
    public string? ApprovalStatus { get; init; }
    public string? ExecutionStatus { get; init; }
    public string? ResultReference { get; init; }
}

/// <summary>Результат виконання окремого кроку плану через Tool Broker (ADVANCED-01E §18).</summary>
public sealed class TaskPlanStepExecutionResult
{
    public TaskPlan Plan { get; init; } = new();
    public TaskPlanStep? Step { get; init; }
    public Tools.ToolResult? Tool { get; init; }
    public bool Executed { get; init; }
    public bool WaitingApproval { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>Опис плану для ручного створення (WEB/CLI/API).</summary>
public sealed class TaskPlanCreateInput
{
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string? Goal { get; init; }
    public string? OriginalRequest { get; init; }
    public string? Language { get; init; }
    public string? Source { get; init; }
    public string? ConversationId { get; init; }
    public string? MessageId { get; init; }
    public IReadOnlyList<TaskPlanStepInput>? Steps { get; init; }
    /// <summary>true — одразу перевести план у READY (явна дія користувача); типово DRAFT.</summary>
    public bool? Activate { get; init; }
}

/// <summary>Запланована зміна плану (пропозиція; застосовується лише після явного підтвердження).</summary>
public sealed class PlanChange
{
    /// <summary>add_step | remove_step | skip_step | update_step | note_step | alternative_step</summary>
    public string Kind { get; init; } = "";
    public int? StepNumber { get; init; }
    /// <summary>Для add_step: номер кроку, після якого вставити новий (null — у кінець).</summary>
    public int? AfterStepNumber { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string? ExpectedResult { get; init; }
    public string? Notes { get; init; }
    public string? PermissionLevel { get; init; }
    public string? Reason { get; init; }
}

/// <summary>Пропозиція змін до плану (LLM або детермінована), що чекає підтвердження користувача.</summary>
public sealed record TaskPlanProposal
{
    public string Id { get; init; } = "";
    public string PlanId { get; init; } = "";
    public string? ConversationId { get; init; }
    public string Summary { get; init; } = "";
    public string Status { get; init; } = PlanProposalStatuses.Pending;
    public string Source { get; init; } = PlanSources.Manual;
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public IReadOnlyList<PlanChange> Changes { get; init; } = Array.Empty<PlanChange>();
}

/// <summary>Стан Task Planner для статусу системи (без приватного вмісту планів).</summary>
public sealed class TaskPlannerSummary
{
    public string Status { get; init; } = "READY";
    public int Total { get; init; }
    public int Active { get; init; }
    public int Draft { get; init; }
    public int Completed { get; init; }
    public int Blocked { get; init; }
    public int Paused { get; init; }
    public int Cancelled { get; init; }
    public int Failed { get; init; }
    public int PendingProposals { get; init; }
    /// <summary>AVAILABLE | NOT CONFIGURED | UNAVAILABLE</summary>
    public string LlmGeneration { get; init; } = "NOT CONFIGURED";
    public string LlmStatus { get; init; } = "NOT CONFIGURED";
    public string Execution { get; init; } = "NOT IMPLEMENTED";
    public int MaxSteps { get; init; } = TaskPlannerService.MaxSteps;
    public int MaxPlans { get; init; } = TaskPlannerService.MaxPlans;
}

/// <summary>Результат застосування пропозиції/зміни (для CLI/API).</summary>
public sealed class TaskPlanChangeResult
{
    public TaskPlan Plan { get; init; } = new();
    public TaskPlanProposal? Proposal { get; init; }
    public bool Applied { get; init; }
    public string Message { get; init; } = "";
}
