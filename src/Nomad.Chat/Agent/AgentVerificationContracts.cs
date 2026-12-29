namespace Nomad.Chat.Agent;

// ==================== NOMAD AI AGENT ENGINE — WAVE 3 (VERIFICATION & RECOVERY) ====================
// Контракти явної перевірки результатів (VERIFY), контрольних точок (checkpoints) і безпечних відкатів.
// Специфікація v0.3 §4 (VERIFY), §5.3 (розмежування план / спроба / підтверджений результат), §5.5 (побічні ефекти).
// Другий Orchestrator / ToolBroker / LLM Runtime / RBAC не створюються; політики безпеки не змінюються.

/// <summary>Результати перевірки кроку (VERIFY): інструмент повернув успіх ≠ критерій підтверджено.</summary>
public static class AgentVerificationOutcomes
{
    /// <summary>Критерій кроку підтверджено конкретною перевіркою (артефакт/вміст/стан кошика).</summary>
    public const string Verified = "VERIFIED";
    /// <summary>Інструмент повернув успіх, але машинно перевірити критерій неможливо — причина фіксується чесно.</summary>
    public const string Unverified = "UNVERIFIED";
    /// <summary>Перевірка виконана й показала, що очікуваний результат відсутній або не збігається.</summary>
    public const string VerificationFailed = "VERIFICATION_FAILED";

    public static readonly string[] All = { Verified, Unverified, VerificationFailed };

    public static bool IsKnown(string? outcome) =>
        outcome is not null && All.Contains(outcome, StringComparer.Ordinal);
}

/// <summary>Коди причин результатів перевірки (зберігаються в agent_verifications.reason_code).</summary>
public static class AgentVerificationReasons
{
    /// <summary>Артефакт існує (наявність/розмір збігаються).</summary>
    public const string ArtifactVerified = "artifact_verified";
    /// <summary>Артефакт існує, і його вміст (SHA-256) збігається з очікуваним.</summary>
    public const string ContentVerified = "content_verified";
    /// <summary>Інструмент не має машинно перевіряемого контракту артефакту — VERIFIED не вигадується.</summary>
    public const string NoCheckAvailable = "no_machine_check_available";
    /// <summary>Результат є лише попереднім переглядом (dry-run) без змін стану.</summary>
    public const string DryRunNoEffect = "dry_run_no_effect";
    /// <summary>Інструмент повідомив про часткові зміни — стан неоднозначний, потрібна звірка.</summary>
    public const string PartialChangesIndeterminate = "partial_changes_indeterminate";
    /// <summary>Під час перевірки сталася помилка читання стану — стан неоднозначний, потрібна звірка.</summary>
    public const string CheckError = "check_error";
    /// <summary>Результат інструмента не містить посилання на артефакт.</summary>
    public const string ArtifactReferenceMissing = "artifact_reference_missing";
    /// <summary>Шлях артефакту не належить дозволеній робочій області.</summary>
    public const string ArtifactPathNotAllowed = "artifact_path_not_allowed";
    /// <summary>Очікуваний артефакт відсутній.</summary>
    public const string ArtifactMissing = "artifact_missing";
    /// <summary>Розмір артефакту не збігається з очікуваним.</summary>
    public const string ArtifactSizeMismatch = "artifact_size_mismatch";
    /// <summary>Вміст артефакту не збігається з очікуваним.</summary>
    public const string ArtifactContentMismatch = "artifact_content_mismatch";
    /// <summary>Об'єкт, який мав бути переміщений у кошик, усе ще на оригінальному шляху.</summary>
    public const string OriginalStillPresent = "original_still_present";
    /// <summary>Запис кошика відсутній або не в стані TRASHED.</summary>
    public const string TrashRecordMissing = "trash_record_missing";
    /// <summary>Об'єкт у кошику відсутній на диску.</summary>
    public const string TrashObjectMissing = "trash_object_missing";
    /// <summary>Об'єкт, який мав бути відновлений, відсутній на оригінальному шляху.</summary>
    public const string RestoreMissing = "restore_target_missing";
    /// <summary>Запис кошика досі в стані TRASHED — відновлення не підтверджено.</summary>
    public const string TrashNotRestored = "trash_record_not_restored";
}

/// <summary>Збережений результат перевірки кроку (таблиця agent_verifications, міграція v11).</summary>
public sealed class AgentStepVerification
{
    public string VerificationId { get; init; } = "";
    public string RunId { get; init; } = "";
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public string AttemptId { get; init; } = "";
    public string? ToolId { get; init; }
    public string? ToolRequestId { get; init; }
    /// <summary>Результат: <see cref="AgentVerificationOutcomes"/>.</summary>
    public string Outcome { get; init; } = "";
    /// <summary>Код причини: <see cref="AgentVerificationReasons"/>.</summary>
    public string ReasonCode { get; init; } = "";
    public string Details { get; init; } = "";
    /// <summary>Компактні докази перевірки (JSON).</summary>
    public string Evidence { get; init; } = "{}";
    public string VerifiedAt { get; init; } = "";
    public string CreatedAt { get; init; } = "";
}

/// <summary>
/// Компактна контрольна точка стану запуску (таблиця agent_checkpoints, міграція v11).
/// Містить RunId, PlanId, StepId, AttemptId, стан плану/запуску, бюджети, LastVerifiedStepId,
/// CheckpointHash (SHA-256 канонічного подання полів) і мітку часу.
/// </summary>
public sealed class AgentCheckpoint
{
    public string CheckpointId { get; init; } = "";
    public string RunId { get; init; } = "";
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public string? AttemptId { get; init; }
    public string RunStatus { get; init; } = "";
    public string? PlanStatus { get; init; }
    public int StepsUsed { get; init; }
    public int ToolRetriesUsed { get; init; }
    public int LlmReplansUsed { get; init; }
    public int MaxToolRetries { get; init; }
    public int MaxLlmReplans { get; init; }
    public int MaxStepsPerRun { get; init; }
    public int MaxDurationSeconds { get; init; }
    /// <summary>Останній крок, підтверджений перевіркою VERIFIED (не просто виконаний інструментом).</summary>
    public string? LastVerifiedStepId { get; init; }
    public string CheckpointHash { get; init; } = "";
    public string Note { get; init; } = "";
    public string CreatedAt { get; init; } = "";
}

/// <summary>Результати контрольованого відновлення з останньої валідної контрольної точки.</summary>
public static class AgentRecoveryOutcomes
{
    /// <summary>Запуск із PAUSED контрольовано переведено в READY; можна продовжувати цикл.</summary>
    public const string Resumed = "RESUMED";
    /// <summary>Запуск уже в READY (наприклад, після ручної звірки) — контрольна точка валідна, можна продовжувати.</summary>
    public const string Ready = "READY";
    /// <summary>Запуск у RECONCILIATION_REQUIRED: автопоновлення заборонено до явної звірки.</summary>
    public const string ReconciliationRequired = "RECONCILIATION_REQUIRED";
    /// <summary>Валідної контрольної точки немає (відсутні або пошкоджені).</summary>
    public const string CheckpointMissing = "CHECKPOINT_MISSING";
    /// <summary>Стан запуску не підлягає відновленню з контрольної точки (термінальний, очікування, невідповідність плану).</summary>
    public const string NotResumable = "NOT_RESUMABLE";
}

/// <summary>Результат контрольованого відновлення з контрольної точки.</summary>
public sealed class AgentRecoveryResult
{
    public string RunId { get; init; } = "";
    /// <summary><see cref="AgentRecoveryOutcomes"/>.</summary>
    public string Outcome { get; init; } = "";
    public string RunStatus { get; init; } = "";
    public string? Reason { get; init; }
    public AgentCheckpoint? Checkpoint { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>Явний контракт відкату (rollback): підтримка, частковість і чесна відмова.</summary>
public static class AgentRollbackStatuses
{
    /// <summary>Відкат підтримується наявним безпечним механізмом (оцінка перед виконанням).</summary>
    public const string RollbackSupported = "ROLLBACK_SUPPORTED";
    /// <summary>Відкат не підтримується (незворотна/зовнішня дія або немає безпечного механізму).</summary>
    public const string NotSupported = "NOT_SUPPORTED";
    /// <summary>Відкат виконано частково: стан змінився після кроку, точне відновлення неможливе (напр., артефакт змінено).</summary>
    public const string Partial = "PARTIAL";
    /// <summary>Дію успішно скасовано (артефакт переміщено в кошик NOMAD або відновлено з кошика).</summary>
    public const string RolledBack = "ROLLED_BACK";
    /// <summary>Відкат не вдався (артефакт відсутній, конфлікт шляху, помилка ФС).</summary>
    public const string RollbackFailed = "ROLLBACK_FAILED";
}

/// <summary>Результат оцінки або виконання відкату спроби (таблиця agent_rollbacks, міграція v11).</summary>
public sealed class AgentRollbackResult
{
    public string RollbackId { get; init; } = "";
    public string RunId { get; init; } = "";
    public string AttemptId { get; init; } = "";
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public string? ToolId { get; init; }
    /// <summary><see cref="AgentRollbackStatuses"/>.</summary>
    public string Status { get; init; } = "";
    public string Reason { get; init; } = "";
    public string Details { get; init; } = "";
    /// <summary>Ідентифікатор запису кошика NOMAD, якщо відкат використано кошик (можна відновити через filesystem.restore).</summary>
    public string? RestoreReference { get; init; }
    public string CreatedAt { get; init; } = "";
    public string Message { get; init; } = "";
}

/// <summary>Коди помилок/причин Wave 3, що доповнюють журнал спроб і system_events.</summary>
public static class AgentVerificationCodes
{
    public const string VerificationFailed = "AGENT_VERIFICATION_FAILED";
    public const string VerificationIndeterminate = "AGENT_VERIFICATION_INDETERMINATE";
    public const string CheckpointCorrupted = "AGENT_CHECKPOINT_CORRUPTED";
    public const string CheckpointPlanMismatch = "AGENT_CHECKPOINT_PLAN_MISMATCH";
}
