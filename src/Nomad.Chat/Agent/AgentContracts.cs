using Nomad.Chat.Tools;

namespace Nomad.Chat.Agent;

// ==================== NOMAD AI AGENT ENGINE — WAVE 1 (AGENT FOUNDATION) ====================
// Базові контракти та стани (NOMAD AI — AGENT ENGINE SPECIFICATION v0.3, §3–§5).
// Без важкої логіки виконання: автономний цикл plan → act → observe → replan — Wave 2.
// Agent Engine не створює другий Orchestrator / ToolBroker / LLM Runtime / RBAC:
// планування — наявний TaskPlannerService, виконання дій — наявний ToolBrokerService.

/// <summary>
/// Стани життєвого циклу агентного запуску <see cref="AgentRun"/> (специфікація v0.3 §4).
/// <para>
/// <c>WAITING_RESOURCE</c> — запуск тимчасово очікує доступності ресурсу (RAM, вільний слот виконання)
/// без аварійного обриву. <c>RECONCILIATION_REQUIRED</c> — після збою/рестарту виявлено незавершений
/// або неоднозначний стан спроби, який вимагає звірки перед продовженням.
/// </para>
/// <para>
/// <c>UNKNOWN_OUTCOME</c> НЕ входить до цього переліку: це стан спроби <see cref="AgentStepAttempt"/>
/// (<see cref="AgentStepAttemptStatuses.UnknownOutcome"/>), а не стан AgentRun.
/// </para>
/// </summary>
public static class AgentRunStatuses
{
    public const string Created = "CREATED";
    public const string Planning = "PLANNING";
    public const string Ready = "READY";
    public const string Running = "RUNNING";
    public const string WaitingApproval = "WAITING_APPROVAL";
    public const string WaitingResource = "WAITING_RESOURCE";
    public const string Paused = "PAUSED";
    public const string Verifying = "VERIFYING";
    public const string ReconciliationRequired = "RECONCILIATION_REQUIRED";

    // Термінальні стани AgentRun.
    public const string Completed = "COMPLETED";
    public const string Failed = "FAILED";
    public const string Cancelled = "CANCELLED";
    public const string BudgetExceeded = "BUDGET_EXCEEDED";
    public const string Blocked = "BLOCKED";

    /// <summary>Нетермінальні стани.</summary>
    public static readonly string[] Active =
    {
        Created, Planning, Ready, Running, WaitingApproval, WaitingResource, Paused, Verifying, ReconciliationRequired
    };

    public static readonly string[] Terminal = { Completed, Failed, Cancelled, BudgetExceeded, Blocked };

    public static readonly string[] All =
    {
        Created, Planning, Ready, Running, WaitingApproval, WaitingResource, Paused, Verifying, ReconciliationRequired,
        Completed, Failed, Cancelled, BudgetExceeded, Blocked
    };

    public static bool IsKnown(string? status) =>
        status is not null && All.Contains(status, StringComparer.Ordinal);

    public static bool IsTerminal(string? status) =>
        status is not null && Terminal.Contains(status, StringComparer.Ordinal);

    /// <summary>
    /// Перевірка валідності переходу стану AgentRun (v0.3 §4):
    /// CREATED → PLANNING → READY → RUNNING → (WAITING_APPROVAL | WAITING_RESOURCE | PAUSED | VERIFYING |
    /// RECONCILIATION_REQUIRED) → термінальні стани. Термінальні стани не мають вихідних переходів;
    /// перехід у той самий стан є допустимим (оновлення полів без зміни стану).
    /// </summary>
    public static bool CanTransition(string? from, string? to)
    {
        if (!IsKnown(from) || !IsKnown(to)) return false;
        if (string.Equals(from, to, StringComparison.Ordinal)) return true;
        if (IsTerminal(from)) return false;
        return from switch
        {
            Created => to is Planning or Ready or Running or Cancelled or Failed or Blocked,
            Planning => to is Ready or Paused or Failed or Cancelled or Blocked or BudgetExceeded,
            Ready => to is Running or Paused or Cancelled or Failed or Blocked or BudgetExceeded,
            Running => to is WaitingApproval or WaitingResource or Paused or Verifying or ReconciliationRequired
                or Completed or Failed or Cancelled or BudgetExceeded or Blocked,
            WaitingApproval => to is Running or Paused or ReconciliationRequired or Failed or Cancelled or Blocked,
            WaitingResource => to is Ready or Running or Paused or Failed or Cancelled or Blocked or BudgetExceeded,
            Paused => to is Ready or Running or Cancelled or Failed or Blocked,
            Verifying => to is Completed or Running or ReconciliationRequired or Failed or Cancelled,
            ReconciliationRequired => to is Running or Ready or Failed or Cancelled or Blocked,
            _ => false
        };
    }
}

/// <summary>
/// Стани спроби виконання кроку <see cref="AgentStepAttempt"/> — окремий перелік, не пов'язаний
/// з <see cref="AgentRunStatuses"/> (специфікація v0.3 §4).
/// <para>
/// <b><c>UNKNOWN_OUTCOME</c> — це стан СПРОБИ (AgentStepAttempt), а НЕ термінальний стан AgentRun.</b>
/// Він означає, що після аварійного завершення або обриву зв'язку система не може достовірно
/// підтвердити, чи відбулася операція. Запуск у такому разі переходить у
/// <see cref="AgentRunStatuses.ReconciliationRequired"/>; автоматичний повтор неідемпотентної операції
/// заборонено до звірки (правило реалізується в Wave 2 — Managed Execution Loop).
/// </para>
/// </summary>
public static class AgentStepAttemptStatuses
{
    /// <summary>Спроба зафіксована, але ще не виконується (у черзі).</summary>
    public const string Pending = "PENDING";
    public const string Running = "RUNNING";
    public const string Succeeded = "SUCCEEDED";
    public const string Failed = "FAILED";
    /// <summary>Дію відхилено політикою дозволів / підтвердженням.</summary>
    public const string Denied = "DENIED";
    public const string Cancelled = "CANCELLED";
    public const string TimedOut = "TIMED_OUT";
    /// <summary>
    /// Неоднозначний результат спроби: аварія/обрив до збереження результату.
    /// Стан спроби AgentStepAttempt (не є станом AgentRun і не входить до AgentRunStatuses).
    /// </summary>
    public const string UnknownOutcome = "UNKNOWN_OUTCOME";

    /// <summary>Нетермінальні стани спроби.</summary>
    public static readonly string[] Active = { Pending, Running };

    /// <summary>
    /// Стани, у яких спроба більше не виконується. UNKNOWN_OUTCOME входить сюди як стан спроби,
    /// який знімається лише явною звіркою (reconciliation): SUCCEEDED / FAILED / CANCELLED.
    /// </summary>
    public static readonly string[] Terminal = { Succeeded, Failed, Denied, Cancelled, TimedOut, UnknownOutcome };

    public static readonly string[] All =
    {
        Pending, Running, Succeeded, Failed, Denied, Cancelled, TimedOut, UnknownOutcome
    };

    /// <summary>
    /// Спроби, стан яких після рестарту обов'язково перевіряється перед продовженням
    /// (v0.3 §4: RUNNING / QUEUED / UNKNOWN_OUTCOME; QUEUED відповідає PENDING).
    /// </summary>
    public static readonly string[] Unresolved = { Pending, Running, UnknownOutcome };

    public static bool IsKnown(string? status) =>
        status is not null && All.Contains(status, StringComparer.Ordinal);

    public static bool IsTerminal(string? status) =>
        status is not null && Terminal.Contains(status, StringComparer.Ordinal);

    public static bool RequiresReconciliationCheck(string? status) =>
        status is not null && Unresolved.Contains(status, StringComparer.Ordinal);

    /// <summary>
    /// Перевірка валідності переходу стану спроби. Із UNKNOWN_OUTCOME вихід можливий лише
    /// через явну звірку (SUCCEEDED / FAILED / CANCELLED); повторний запуск тієї самої спроби не передбачено.
    /// </summary>
    public static bool CanTransition(string? from, string? to)
    {
        if (!IsKnown(from) || !IsKnown(to)) return false;
        if (string.Equals(from, to, StringComparison.Ordinal)) return true;
        return from switch
        {
            Pending => to is Running or Succeeded or Failed or Denied or Cancelled or TimedOut or UnknownOutcome,
            Running => to is Succeeded or Failed or Denied or Cancelled or TimedOut or UnknownOutcome,
            UnknownOutcome => to is Succeeded or Failed or Cancelled,
            _ => false
        };
    }
}

/// <summary>Ініціатор спроби кроку (v0.3 §5.2): користувач / правило / шаблон / LLM.</summary>
public static class AgentInitiatedBy
{
    public const string User = "user";
    public const string Rule = "rule";
    public const string Template = "template";
    public const string Llm = "llm";

    public static readonly string[] All = { User, Rule, Template, Llm };

    public static bool IsKnown(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);

    /// <summary>Нормалізує значення (trim + нижній регістр); null/порожнє → user; невідоме → null.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return User;
        var clean = value.Trim().ToLowerInvariant();
        return IsKnown(clean) ? clean : null;
    }
}

/// <summary>Ідентифікатори ролей агента (v0.3 §5.1). Мультиагентність (рівень C) у Wave 1 не вмикається.</summary>
public static class AgentRoles
{
    /// <summary>Роль кореневого запуску за замовчуванням.</summary>
    public const string Default = "assistant";
    public const int MaxLength = 64;
}

/// <summary>
/// Бюджети агентного запуску (v0.3 §5.7). Anti-Loop ліміти розділені й зберігаються незалежно:
/// <list type="bullet">
/// <item><description><see cref="MaxToolRetries"/> — окремий ліміт повторів виконання інструмента (tool retry);</description></item>
/// <item><description><see cref="MaxLlmReplans"/> — окремий жорсткий ліміт перепланувань LLM (LLM replan);</description></item>
/// <item><description><see cref="MaxStepsPerRun"/> і <see cref="MaxDurationSeconds"/> — загальні бюджети запуску.</description></item>
/// </list>
/// </summary>
public sealed class AgentBudget
{
    public const int DefaultMaxToolRetries = 2;
    public const int DefaultMaxLlmReplans = 2;
    public const int DefaultMaxStepsPerRun = 20;
    public const int DefaultMaxDurationSeconds = 600;

    /// <summary>Окремий ліміт повторів інструмента (не впливає на ліміт перепланувань LLM).</summary>
    public int MaxToolRetries { get; init; } = DefaultMaxToolRetries;

    /// <summary>Окремий ліміт перепланувань LLM (не впливає на ліміт повторів інструмента).</summary>
    public int MaxLlmReplans { get; init; } = DefaultMaxLlmReplans;

    /// <summary>Загальний бюджет кількості кроків (зафіксованих спроб) на запуск.</summary>
    public int MaxStepsPerRun { get; init; } = DefaultMaxStepsPerRun;

    /// <summary>Загальний ліміт тривалості запуску в секундах.</summary>
    public int MaxDurationSeconds { get; init; } = DefaultMaxDurationSeconds;

    public static AgentBudget Default => new();
}

/// <summary>Виміри бюджету, що перевіряються окремо (розділені Anti-Loop ліміти не змішуються).</summary>
public static class AgentBudgetDimensions
{
    public const string ToolRetry = "TOOL_RETRY";
    public const string LlmReplan = "LLM_REPLAN";
    public const string Steps = "STEPS";
    public const string Duration = "DURATION";
    /// <summary>Загальна перевірка запуску в межах (бюджет не вичерпано).</summary>
    public const string Run = "RUN";
}

/// <summary>Коди вичерпання бюджету в результаті <see cref="AgentBudgetCheck"/>.</summary>
public static class AgentBudgetCodes
{
    public const string ToolRetriesExceeded = "AGENT_BUDGET_TOOL_RETRIES_EXCEEDED";
    public const string LlmReplansExceeded = "AGENT_BUDGET_LLM_REPLANS_EXCEEDED";
    public const string StepsExceeded = "AGENT_BUDGET_STEPS_EXCEEDED";
    public const string DurationExceeded = "AGENT_BUDGET_DURATION_EXCEEDED";
}

/// <summary>Результат перевірки одного бюджету (окремо для tool retry, LLM replan, кроків і тривалості).</summary>
public sealed class AgentBudgetCheck
{
    public bool Allowed { get; init; }
    /// <summary>Вимір бюджету: <see cref="AgentBudgetDimensions"/>.</summary>
    public string Dimension { get; init; } = "";
    public int Used { get; init; }
    public int Limit { get; init; }
    /// <summary>Код вичерпання бюджету (<see cref="AgentBudgetCodes"/>); null, якщо в межах ліміту.</summary>
    public string? Code { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>
/// Запуск агента (v0.3 §4–§5). Зберігається в таблиці <c>agent_runs</c> (міграція v10).
/// </summary>
public sealed class AgentRun
{
    public string RunId { get; init; } = "";
    /// <summary>Батьківський запуск (архітектурний заділ під рівень C); null — кореневий запуск.</summary>
    public string? ParentRunId { get; init; }
    public string AgentRole { get; init; } = AgentRoles.Default;
    /// <summary>Активний план Task Planner (<c>task_plans.id</c>); у межах запуску можлива зміна планів.</summary>
    public string? ActivePlanId { get; init; }
    public string Status { get; init; } = AgentRunStatuses.Created;
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public string? StartedAt { get; init; }
    public string? CompletedAt { get; init; }
    /// <summary>Причина зупинки (для термінальних станів, зокрема CANCELLED).</summary>
    public string? StopReason { get; init; }
    /// <summary>Бюджети запуску (збережені в agent_runs).</summary>
    public AgentBudget Budget { get; init; } = new();
    /// <summary>Скільки повторів інструмента вже використано (окремий лічильник MaxToolRetries).</summary>
    public int ToolRetriesUsed { get; init; }
    /// <summary>Скільки перепланувань LLM уже використано (окремий лічильник MaxLlmReplans).</summary>
    public int LlmReplansUsed { get; init; }
    /// <summary>Скільки спроб кроків зафіксовано в межах запуску (лічильник MaxStepsPerRun).</summary>
    public int StepsUsed { get; init; }
}

/// <summary>Вхідні дані для створення AgentRun. Новий запуск завжди починається зі стану CREATED.</summary>
public sealed class AgentRunCreateInput
{
    /// <summary>Батьківський запуск (заділ під рівень C); якщо вказано — має існувати.</summary>
    public string? ParentRunId { get; init; }
    /// <summary>Роль агента; типово <see cref="AgentRoles.Default"/>.</summary>
    public string? AgentRole { get; init; }
    /// <summary>Активний план Task Planner (task_plans.id), необов'язково.</summary>
    public string? ActivePlanId { get; init; }
    /// <summary>Бюджети запуску; null — <see cref="AgentBudget.Default"/>.</summary>
    public AgentBudget? Budget { get; init; }
}

/// <summary>
/// Спроба виконання кроку плану (v0.3 §4–§5). Зберігається в таблиці <c>agent_step_attempts</c> (міграція v10).
/// План — що система збирається зробити; спроба — фактичний виклик інструмента; результат — підсумок після VERIFY.
/// </summary>
public sealed class AgentStepAttempt
{
    public string AttemptId { get; init; } = "";
    public string RunId { get; init; } = "";
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    public int AttemptNumber { get; init; } = 1;
    /// <summary>Ключ ідемпотентності (виявляє дублікати спроб; не гарантує exactly-once зовнішньої операції).</summary>
    public string IdempotencyKey { get; init; } = "";
    /// <summary>Ініціатор: user / rule / template / llm (<see cref="AgentInitiatedBy"/>).</summary>
    public string InitiatedBy { get; init; } = AgentInitiatedBy.User;
    public string Status { get; init; } = AgentStepAttemptStatuses.Pending;
    public string? ErrorCode { get; init; }
    public string StartedAt { get; init; } = "";
    public string? CompletedAt { get; init; }
    public string? ResultReference { get; init; }
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
}

/// <summary>Вхідні дані для фіксації нової спроби кроку.</summary>
public sealed class AgentStepAttemptInput
{
    public string RunId { get; init; } = "";
    public string? PlanId { get; init; }
    public string? StepId { get; init; }
    /// <summary>Номер спроби; null — автоматично наступний для (run, plan, step).</summary>
    public int? AttemptNumber { get; init; }
    /// <summary>Ключ ідемпотентності; повторна фіксація з тим самим ключем у межах запуску повертає наявну спробу.</summary>
    public string? IdempotencyKey { get; init; }
    /// <summary>Ініціатор: user / rule / template / llm; типово user.</summary>
    public string? InitiatedBy { get; init; }
    /// <summary>Початковий статус: PENDING (типово) або RUNNING.</summary>
    public string? Status { get; init; }
    public string? ErrorCode { get; init; }
    public string? ResultReference { get; init; }
}

/// <summary>
/// Вузький контракт керування життєвим циклом агентного запуску (специфікація v0.3 §3).
/// <para>
/// Це НЕ другий Orchestrator: інтерфейс не маршрутизує чат, не будує контекст і не виконує інструменти.
/// Відповідальність обмежена: життєвий цикл <see cref="AgentRun"/> (створення, читання, переходи станів,
/// зупинка), фіксація спроб <see cref="AgentStepAttempt"/> та розділені перевірки бюджетів.
/// Планування — наявний TaskPlannerService, виконання дозволених дій — наявний ToolBrokerService.
/// Автономний цикл виконання (plan → act → observe → replan) — Wave 2.
/// </para>
/// </summary>
public interface IAgentOrchestrator
{
    // ==================== AgentRun: життєвий цикл ====================

    /// <summary>Створює новий запуск у стані CREATED (з бюджетами; батьківський запуск перевіряється, якщо вказаний).</summary>
    AgentRun CreateRun(AgentRunCreateInput? input = null);

    /// <summary>Повертає запуск за id або null, якщо не знайдено.</summary>
    AgentRun? GetRun(string runId);

    /// <summary>Список запусків (новіші першими); status — необов'язковий фільтр, limit — 1..500.</summary>
    IReadOnlyList<AgentRun> ListRuns(string? status = null, int limit = 50);

    /// <summary>
    /// Базовий перехід стану AgentRun із перевіркою валідності (<see cref="AgentRunStatuses.CanTransition"/>).
    /// Невідомий статус або недопустимий перехід — NomadException (NOMAD_AGENT_INVALID_STATUS / NOMAD_AGENT_INVALID_TRANSITION).
    /// </summary>
    AgentRun TransitionRun(string runId, string toStatus, string? reason = null, string? activePlanId = null);

    /// <summary>
    /// Явна зупинка запуску: переводить нетермінальний запуск у CANCELLED із StopReason.
    /// Для вже термінального запуску нічого не змінює й повертає його як є (ідемпотентно).
    /// </summary>
    AgentRun RequestStop(string runId, string reason = "user_request");

    // ==================== AgentStepAttempt ====================

    /// <summary>
    /// Фіксує нову спробу кроку (PENDING або RUNNING). Для непорожнього IdempotencyKey у межах запуску
    /// повторний виклик повертає вже наявну спробу без створення дубліката.
    /// </summary>
    AgentStepAttempt RecordAttempt(AgentStepAttemptInput input);

    /// <summary>Повертає спробу за id або null, якщо не знайдено.</summary>
    AgentStepAttempt? GetAttempt(string attemptId);

    /// <summary>Усі спроби запуску (у хронологічному порядку).</summary>
    IReadOnlyList<AgentStepAttempt> ListAttempts(string runId);

    /// <summary>
    /// Змінює статус спроби з перевіркою валідності (<see cref="AgentStepAttemptStatuses.CanTransition"/>).
    /// errorCode / resultReference: null — залишити наявне значення.
    /// </summary>
    AgentStepAttempt UpdateAttemptStatus(string attemptId, string status, string? errorCode = null, string? resultReference = null);

    // ==================== перевірка станів ====================

    bool CanTransitionRun(string fromStatus, string toStatus);

    bool CanTransitionAttempt(string fromStatus, string toStatus);

    // ==================== розділені перевірки бюджетів (Anti-Loop) ====================

    /// <summary>Перевіряє ЛИШЕ ліміт повторів інструмента (MaxToolRetries); перепланування LLM не враховуються.</summary>
    AgentBudgetCheck CheckToolRetryBudget(string runId);

    /// <summary>Перевіряє ЛИШЕ ліміт перепланувань LLM (MaxLlmReplans); повтори інструмента не враховуються.</summary>
    AgentBudgetCheck CheckLlmReplanBudget(string runId);

    /// <summary>Перевіряє загальні бюджети запуску: кількість кроків (MaxStepsPerRun) і тривалість (MaxDurationSeconds).</summary>
    AgentBudgetCheck CheckRunBudget(string runId);

    /// <summary>
    /// Перевіряє ліміт повторів інструмента й, якщо в межах, збільшує лічильник ToolRetriesUsed на 1.
    /// Лічильник LlmReplansUsed не змінюється. Автоматичного переходу в BUDGET_EXCEEDED немає (рішення — за циклом Wave 2).
    /// </summary>
    AgentBudgetCheck TryConsumeToolRetry(string runId);

    /// <summary>
    /// Перевіряє ліміт перепланувань LLM і, якщо в межах, збільшує лічильник LlmReplansUsed на 1.
    /// Лічильник ToolRetriesUsed не змінюється. Автоматичного переходу в BUDGET_EXCEEDED немає (рішення — за циклом Wave 2).
    /// </summary>
    AgentBudgetCheck TryConsumeLlmReplan(string runId);

    // ==================== Wave 2: керований послідовний цикл виконання ====================

    /// <summary>
    /// Виконує наступний готовий крок активного плану запуску (послідовно, з повагою до графа залежностей).
    /// Перед виконанням перевіряє IdempotencyKey і наявність завислих спроб; після — оновлює спробу та стан запуску
    /// (WAITING_APPROVAL / WAITING_RESOURCE / RECONCILIATION_REQUIRED / COMPLETED / FAILED / BUDGET_EXCEEDED / BLOCKED / CANCELLED).
    /// </summary>
    Task<AgentLoopResult> RunNextStepAsync(string runId, string? idempotencyKey = null, string? stepId = null,
        string actor = "agent", CancellationToken cancellationToken = default);

    /// <summary>
    /// Послідовно виконує готові кроки плану в межах бюджетів AgentBudget до завершення плану,
    /// зупинки (CancellationToken / RequestStop), очікування підтвердження/ресурсу або звірки.
    /// </summary>
    Task<AgentLoopResult> ExecuteLoopAsync(string runId, string actor = "agent", CancellationToken cancellationToken = default);

    /// <summary>
    /// Звірка після рестарту: незавершені запуски RUNNING → RECONCILIATION_REQUIRED,
    /// їхні активні спроби (PENDING/RUNNING) → UNKNOWN_OUTCOME. Автопоновлення виконання не виконується.
    /// </summary>
    AgentReconciliationSummary ReconcileAfterRestart();

    /// <summary>Явна звірка: підтвердити виконання кроку (спроба → SUCCEEDED, крок плану → COMPLETED).</summary>
    AgentReconciliationResult ReconcileConfirmStep(string runId, string attemptId, string? result = null,
        string actor = "user", string? resultReference = null);

    /// <summary>Явна звірка: відхилити стару спробу (→ FAILED) і дозволити повтор кроку з новим AttemptId.</summary>
    AgentReconciliationResult ReconcileRetryStep(string runId, string attemptId, string? reason = null, string actor = "user");

    /// <summary>Явна звірка: скасувати запуск (незавершені спроби → CANCELLED, запуск → CANCELLED).</summary>
    AgentReconciliationResult ReconcileCancelRun(string runId, string? reason = null, string actor = "user");

    /// <summary>
    /// Синхронізує запуск у WAITING_APPROVAL із рішенням Tool Broker (approve/reject/expire/cancel).
    /// Повертає актуальний стан запуску; якщо рішення ще немає — стан не змінюється.
    /// </summary>
    AgentRun? SynchronizeWaitingApproval(string runId);

    /// <summary>
    /// Синхронізація стану запуску після завершення запиту Tool Broker (підключається до ToolBrokerService.ExecutionCompleted).
    /// Помилки не впливають на Tool Broker.
    /// </summary>
    void OnToolExecutionCompleted(ToolResult? result);

    // ==================== Wave 3: VERIFY, контрольні точки, відновлення, відкат ====================

    /// <summary>Вердикти перевірки запуску в хронологічному порядку (VERIFIED / UNVERIFIED / VERIFICATION_FAILED).</summary>
    IReadOnlyList<AgentStepVerification> ListVerifications(string runId);

    /// <summary>Повертає збережений вердикт перевірки за id або null.</summary>
    AgentStepVerification? GetVerification(string verificationId);

    /// <summary>Створює компактну контрольну точку стану запуску (з CheckpointHash) і журналює її.</summary>
    AgentCheckpoint CreateCheckpoint(string runId, string? note = null);

    /// <summary>Усі контрольні точки запуску в хронологічному порядку (включно з пошкодженими для діагностики).</summary>
    IReadOnlyList<AgentCheckpoint> ListCheckpoints(string runId);

    /// <summary>Остання валідна (за CheckpointHash) контрольна точка запуску або null.</summary>
    AgentCheckpoint? GetLatestCheckpoint(string runId);

    /// <summary>
    /// Контрольоване відновлення з останньої валідної контрольної точки: PAUSED → READY; для READY повертає
    /// підтвердження валідності. Для RECONCILIATION_REQUIRED автопоновлення заборонено (повертає відмову без змін стану).
    /// </summary>
    AgentRecoveryResult ResumeFromCheckpoint(string runId, string actor = "user");

    /// <summary>Оцінює підтримку відкату спроби (ROLLBACK_SUPPORTED / NOT_SUPPORTED) без виконання змін.</summary>
    AgentRollbackResult AssessRollback(string attemptId);

    /// <summary>
    /// Виконує безпечний відкат підтримуваної спроби наявними механізмами NOMAD (кошик NOMAD / filesystem.restore).
    /// Незворотні або зовнішні дії чесно повертають NOT_SUPPORTED; результат зберігається в agent_rollbacks.
    /// </summary>
    AgentRollbackResult RollbackAttempt(string attemptId, string actor = "user", string? reason = null);

    /// <summary>Журнал оцінок/виконань відкатів запуску в хронологічному порядку.</summary>
    IReadOnlyList<AgentRollbackResult> ListRollbacks(string runId);
}
