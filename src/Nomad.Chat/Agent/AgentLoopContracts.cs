using Nomad.Chat.Tools;

namespace Nomad.Chat.Agent;

// ==================== NOMAD AI AGENT ENGINE — WAVE 2 (MANAGED EXECUTION LOOP) ====================
// Контракти керованого послідовного циклу виконання кроків плану (специфікація v0.3 §4–§5.7).
// Цикл НЕ створює другий Orchestrator / ToolBroker / LLM Runtime: планування та оновлення кроків —
// наявний TaskPlannerService, виконання дозволених дій — наявний ToolBrokerService.

/// <summary>Результати (outcome) кроку/циклу керованого виконання.</summary>
public static class AgentLoopOutcomes
{
    /// <summary>Крок плану успішно виконано; запуск залишається активним (є наступні кроки).</summary>
    public const string StepCompleted = "STEP_COMPLETED";
    /// <summary>Усі обов'язкові кроки плану завершено — запуск переведено в COMPLETED.</summary>
    public const string Completed = "COMPLETED";
    /// <summary>Крок очікує підтвердження користувача (рівень B) — запуск у WAITING_APPROVAL.</summary>
    public const string WaitingApproval = "WAITING_APPROVAL";
    /// <summary>Недостатньо ресурсів (RAM/слот) — запуск у WAITING_RESOURCE, без аварії й без зациклення.</summary>
    public const string WaitingResource = "WAITING_RESOURCE";
    /// <summary>Виявлено завислу/неоднозначну спробу — запуск у RECONCILIATION_REQUIRED, автопоновлення заборонено.</summary>
    public const string ReconciliationRequired = "RECONCILIATION_REQUIRED";
    /// <summary>Крок або запуск завершився невдачею (підтверджена помилка).</summary>
    public const string Failed = "FAILED";
    /// <summary>Вичерпано бюджет запуску (кроки / тривалість) — запуск у BUDGET_EXCEEDED.</summary>
    public const string BudgetExceeded = "BUDGET_EXCEEDED";
    /// <summary>Виконання заблоковано (залежності, відсутній ToolId, блокатори плану) — запуск у BLOCKED.</summary>
    public const string Blocked = "BLOCKED";
    /// <summary>Виконання скасовано (CancellationToken / RequestStop) — запуск у CANCELLED.</summary>
    public const string Cancelled = "CANCELLED";
    /// <summary>Повторний виклик з тим самим IdempotencyKey: виконання не дублювалося.</summary>
    public const string DuplicateSkipped = "DUPLICATE_SKIPPED";
    /// <summary>Запуск на паузі (PAUSED): керований цикл не виконує кроків до контрольованого відновлення.</summary>
    public const string Paused = "PAUSED";
}

/// <summary>Явні рішення ручної звірки (reconciliation) після RECONCILIATION_REQUIRED.</summary>
public static class AgentReconciliationDecisions
{
    /// <summary>Підтвердити, що крок фактично виконано (спроба → SUCCEEDED, крок → COMPLETED).</summary>
    public const string Confirmed = "CONFIRMED";
    /// <summary>Відхилити результат старої спроби й дозволити повтор із новим AttemptId.</summary>
    public const string Retry = "RETRY";
    /// <summary>Скасувати запуск (спроби → CANCELLED, запуск → CANCELLED).</summary>
    public const string Cancelled = "CANCELLED";
}

/// <summary>Причини зупинки/очікування AgentRun, що фіксуються в stop_reason (і журналі).</summary>
public static class AgentStopReasons
{
    public const string PlanCompleted = "plan_completed";
    public const string Cancelled = "cancelled";
    public const string StaleOperationAfterRestart = "stale_operation_after_restart";
    public const string StaleAttemptDetected = "stale_attempt_detected";
    public const string ApprovalRequiredPrefix = "approval_required:";
    public const string ResourceLimitExceededPrefix = "resource_limit_exceeded:";
    public const string ToolRetriesExhausted = "tool_retries_exhausted";
    public const string StepFailedPrefix = "step_failed:";
    public const string StepDeniedPrefix = "step_denied:";
    public const string StepWithoutToolPrefix = "step_without_tool:";
    public const string PlanBlockedPrefix = "plan_blocked:";
    public const string DependencyNotCompletedPrefix = "dependency_not_completed:";
    public const string StepAlreadyFailed = "step_failed";
    public const string StepWaitingApproval = "step_waiting_approval";
    public const string StepBlocked = "step_blocked";
    public const string StepSkippedOrCancelled = "step_skipped_or_cancelled";
    public const string NoReadySteps = "no_ready_steps";
    public const string ReconciledConfirmed = "reconciled_confirmed";
    public const string ReconciledRetry = "reconciled_retry";
    public const string ReconciledCancelled = "reconciled_cancelled";
    // Wave 3: причини зупинки/звірки під час явної перевірки результатів (VERIFY).
    public const string VerificationFailedPrefix = "verification_failed:";
    public const string VerificationIndeterminatePrefix = "verification_indeterminate:";
    public const string RecoveredFromCheckpoint = "recovered_from_checkpoint";
}

/// <summary>Коди помилок, що записуються в agent_step_attempts.error_code циклом Wave 2.</summary>
public static class AgentAttemptErrorCodes
{
    public const string StaleOperationAfterRestart = "AGENT_STALE_OPERATION_AFTER_RESTART";
    public const string StaleAttemptDetected = "AGENT_STALE_ATTEMPT_DETECTED";
    public const string ReconciledRetry = "AGENT_RECONCILED_RETRY";
    public const string ReconciledCancelled = "AGENT_RECONCILED_CANCELLED";
    public const string StepExecutionError = "AGENT_STEP_EXECUTION_ERROR";
    public const string Cancelled = "AGENT_CANCELLED";
}

/// <summary>Результат виконання одного кроку в межах керованого циклу.</summary>
public sealed class AgentStepLoopResult
{
    public string? StepId { get; init; }
    public int? StepNumber { get; init; }
    public string? StepName { get; init; }
    /// <summary>Outcome кроку (<see cref="AgentLoopOutcomes"/>).</summary>
    public string Outcome { get; init; } = "";
    public string? AttemptId { get; init; }
    public string? IdempotencyKey { get; init; }
    public string? ToolRequestId { get; init; }
    /// <summary>Статус запиту Tool Broker (<see cref="ToolExecutionStatuses"/>), якщо виконання відбулося.</summary>
    public string? ToolStatus { get; init; }
    public string? ErrorCode { get; init; }
    /// <summary>true — цей виклик створив нову спробу й провів її через Tool Broker.</summary>
    public bool Executed { get; init; }
    /// <summary>true — виконання не дублювалося через наявний IdempotencyKey / уже завершений крок.</summary>
    public bool DuplicateSkipped { get; init; }
    // Wave 3: явний вердикт перевірки результатів (VERIFIED / UNVERIFIED / VERIFICATION_FAILED).
    public string? VerificationOutcome { get; init; }
    public string? VerificationReason { get; init; }
    public string? VerificationId { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>Результат керованого виконання кроку/циклу (RunNextStepAsync / ExecuteLoopAsync).</summary>
public sealed class AgentLoopResult
{
    public string RunId { get; init; } = "";
    /// <summary>Стан AgentRun після виклику.</summary>
    public string RunStatus { get; init; } = "";
    /// <summary>Outcome (<see cref="AgentLoopOutcomes"/>).</summary>
    public string Outcome { get; init; } = "";
    /// <summary>Причина зупинки/очікування (stop_reason або код бюджету).</summary>
    public string? Reason { get; init; }
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public int StepsExecuted { get; init; }
    public int StepsSkipped { get; init; }
    public IReadOnlyList<AgentStepLoopResult> Steps { get; init; } = Array.Empty<AgentStepLoopResult>();
    // Wave 3: вердикт перевірки останнього виконаного кроку (якщо перевірка відбувалася).
    public string? VerificationOutcome { get; init; }
    public string? VerificationReason { get; init; }
    public string? VerificationId { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>Підсумок звірки після рестарту (Startup Reconciliation, ТЗ §3.4).</summary>
public sealed class AgentReconciliationSummary
{
    /// <summary>Скільки запусків переведено з RUNNING у RECONCILIATION_REQUIRED.</summary>
    public int RunsMarked { get; init; }
    /// <summary>Скільки незавершених спроб переведено в UNKNOWN_OUTCOME.</summary>
    public int AttemptsMarked { get; init; }
    /// <summary>Усі торкнуті запуски (переведені в RECONCILIATION_REQUIRED або зі спробами, що стали UNKNOWN_OUTCOME).</summary>
    public IReadOnlyList<string> RunIds { get; init; } = Array.Empty<string>();
}

/// <summary>Результат явного рішення ручної звірки (confirm / retry / cancel).</summary>
public sealed class AgentReconciliationResult
{
    public string RunId { get; init; } = "";
    public string RunStatus { get; init; } = "";
    public string AttemptId { get; init; } = "";
    public string AttemptStatus { get; init; } = "";
    /// <summary>Рішення звірки (<see cref="AgentReconciliationDecisions"/>).</summary>
    public string Decision { get; init; } = "";
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public string Message { get; init; } = "";
}
