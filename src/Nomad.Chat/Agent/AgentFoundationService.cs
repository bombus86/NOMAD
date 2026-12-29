using System.Globalization;
using Microsoft.Data.Sqlite;
using Nomad.Chat.Tools;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Chat.Agent;

/// <summary>
/// NOMAD AI AGENT ENGINE — WAVE 1 (AGENT FOUNDATION): базова реалізація <see cref="IAgentOrchestrator"/>.
/// <para>
/// Персистентність <see cref="AgentRun"/> і <see cref="AgentStepAttempt"/> у спільній SQLite
/// (таблиці <c>agent_runs</c>, <c>agent_step_attempts</c>; адитивна міграція v10),
/// перевірка валідності переходів станів, розділені перевірки бюджетів Anti-Loop
/// (MaxToolRetries і MaxLlmReplans незалежні) та журналювання життєвого циклу через <see cref="INomadLog"/>.
/// </para>
/// <para>
/// Wave 1 НЕ реалізує автономний цикл виконання (plan → act → observe → replan) і не виконує інструменти:
/// планування належить наявному <see cref="TaskPlannerService"/>, виконання дій — наявному
/// <see cref="ToolBrokerService"/> (посилання зберігаються для Wave 2, без зміни їхньої поведінки).
/// </para>
/// </summary>
public sealed partial class AgentFoundationService : IAgentOrchestrator
{
    public const string LogSource = "agent";
    public const string DefaultStopReason = "user_request";
    public const int MaxListLimit = 500;
    public const int MaxToolRetriesLimit = 100;
    public const int MaxLlmReplansLimit = 100;
    public const int MaxStepsPerRunLimit = 1000;
    public const int MaxDurationSecondsLimit = 86400;

    private const string RunColumns =
        "id, parent_run_id, agent_role, active_plan_id, status, stop_reason, " +
        "max_tool_retries, max_llm_replans, max_steps_per_run, max_duration_seconds, " +
        "tool_retries_used, llm_replans_used, steps_used, created_at, updated_at, started_at, completed_at";

    private const string AttemptColumns =
        "id, run_id, plan_id, step_id, attempt_number, idempotency_key, initiated_by, status, " +
        "error_code, started_at, completed_at, result_reference, created_at, updated_at";

    private readonly NomadDatabase _database;
    private readonly INomadLog _log;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _writeLock = new();

    /// <summary>Наявний Task Planner (спільна SQLite, task_plans); використовується в Wave 2, не дублюється.</summary>
    public TaskPlannerService? TaskPlanner { get; }

    /// <summary>Наявний Tool Broker (єдина точка виконання дозволених дій); використовується в Wave 2, не дублюється.</summary>
    public ToolBrokerService? ToolBroker { get; }

    /// <summary>Wave 3: вузький сервіс перевірки результатів, контрольних точок і безпечних відкатів (не Orchestrator).</summary>
    public AgentVerificationService Verification { get; }

    public AgentFoundationService(NomadDatabase database, INomadLog log,
        TaskPlannerService? taskPlanner = null, ToolBrokerService? toolBroker = null,
        Func<DateTimeOffset>? clock = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        TaskPlanner = taskPlanner;
        ToolBroker = toolBroker;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Verification = new AgentVerificationService(database, log, taskPlanner, toolBroker, _clock, _writeLock);
    }

    // ==================== AgentRun: життєвий цикл ====================

    public AgentRun CreateRun(AgentRunCreateInput? input = null)
    {
        input ??= new AgentRunCreateInput();
        var budget = input.Budget ?? new AgentBudget();
        ValidateBudget(budget);

        var parentRunId = Clean(input.ParentRunId);
        var agentRole = Clean(input.AgentRole) ?? AgentRoles.Default;
        if (agentRole.Length > AgentRoles.MaxLength)
            throw InvalidInput($"AgentRole перевищує {AgentRoles.MaxLength} символів.");
        var activePlanId = Clean(input.ActivePlanId);

        var now = Now();
        var run = new AgentRun
        {
            RunId = NewId("run_"),
            ParentRunId = parentRunId,
            AgentRole = agentRole,
            ActivePlanId = activePlanId,
            Status = AgentRunStatuses.Created,
            CreatedAt = now,
            UpdatedAt = now,
            Budget = budget
        };

        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            if (parentRunId is not null && LoadRun(cn, tx, parentRunId) is null)
                throw RunNotFound(parentRunId);
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText =
                    "INSERT INTO agent_runs(id, parent_run_id, agent_role, active_plan_id, status, stop_reason, " +
                    "max_tool_retries, max_llm_replans, max_steps_per_run, max_duration_seconds, " +
                    "tool_retries_used, llm_replans_used, steps_used, created_at, updated_at, started_at, completed_at) VALUES " +
                    "($id, $parent, $role, $plan, $status, NULL, $maxToolRetries, $maxLlmReplans, $maxSteps, $maxDuration, " +
                    "0, 0, 0, $created, $updated, NULL, NULL);";
                cmd.Parameters.AddWithValue("$id", run.RunId);
                cmd.Parameters.AddWithValue("$parent", (object?)parentRunId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$role", run.AgentRole);
                cmd.Parameters.AddWithValue("$plan", (object?)activePlanId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$status", run.Status);
                cmd.Parameters.AddWithValue("$maxToolRetries", budget.MaxToolRetries);
                cmd.Parameters.AddWithValue("$maxLlmReplans", budget.MaxLlmReplans);
                cmd.Parameters.AddWithValue("$maxSteps", budget.MaxStepsPerRun);
                cmd.Parameters.AddWithValue("$maxDuration", budget.MaxDurationSeconds);
                cmd.Parameters.AddWithValue("$created", now);
                cmd.Parameters.AddWithValue("$updated", now);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        _log.Info(LogSource, $"AgentRun створено: {run.RunId} (роль {run.AgentRole}, статус {run.Status}, " +
                             $"бюджети: tool retries {budget.MaxToolRetries}, LLM replans {budget.MaxLlmReplans}, " +
                             $"кроків {budget.MaxStepsPerRun}, час {budget.MaxDurationSeconds} с).");
        return run;
    }

    public AgentRun? GetRun(string runId)
    {
        var id = Clean(runId);
        if (id is null) return null;
        using var cn = _database.OpenConnection();
        return LoadRun(cn, null, id);
    }

    public IReadOnlyList<AgentRun> ListRuns(string? status = null, int limit = 50)
    {
        string? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            statusFilter = status.Trim().ToUpperInvariant();
            if (!AgentRunStatuses.IsKnown(statusFilter))
                throw InvalidStatus(status, "AgentRun");
        }
        var take = Math.Clamp(limit, 1, MaxListLimit);
        var result = new List<AgentRun>();
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {RunColumns} FROM agent_runs" +
                          (statusFilter is null ? "" : " WHERE status = $status") +
                          " ORDER BY created_at DESC, rowid DESC LIMIT $limit;";
        if (statusFilter is not null) cmd.Parameters.AddWithValue("$status", statusFilter);
        cmd.Parameters.AddWithValue("$limit", take);
        using var r = cmd.ExecuteReader();
        while (r.Read()) result.Add(ReadRun(r));
        return result;
    }

    public AgentRun TransitionRun(string runId, string toStatus, string? reason = null, string? activePlanId = null)
    {
        var id = Clean(runId);
        if (id is null) throw RunNotFound(runId);
        var target = NormalizeRunStatus(toStatus) ?? throw InvalidStatus(toStatus, "AgentRun");
        var updated = ApplyRunTransition(id, target, reason, activePlanId, stopRequest: false);
        if (target == AgentRunStatuses.Paused)
        {
            // Wave 3: явна пауза фіксує контрольну точку для контрольованого відновлення.
            try { Verification.CreateCheckpoint(id, "run_paused"); }
            catch (Exception ex) { _log.Warn(LogSource, $"Не вдалося створити контрольну точку паузи для AgentRun {id}: {ex.Message}"); }
        }
        return updated;
    }

    public AgentRun RequestStop(string runId, string reason = DefaultStopReason)
    {
        var id = Clean(runId);
        if (id is null) throw RunNotFound(runId);
        return ApplyRunTransition(id, AgentRunStatuses.Cancelled, Clean(reason) ?? DefaultStopReason, null, stopRequest: true);
    }

    private AgentRun ApplyRunTransition(string runId, string target, string? reason, string? activePlanId, bool stopRequest)
    {
        var cleanReason = Clean(reason);
        var cleanPlan = Clean(activePlanId);
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var run = LoadRun(cn, tx, runId) ?? throw RunNotFound(runId);

            if (stopRequest && AgentRunStatuses.IsTerminal(run.Status))
            {
                _log.Info(LogSource, $"AgentRun {run.RunId}: запит на зупинку проігноровано — запуск уже в термінальному стані {run.Status}.");
                return run;
            }
            if (!AgentRunStatuses.CanTransition(run.Status, target))
                throw InvalidTransition("AgentRun", run.RunId, run.Status, target);

            var now = Now();
            var startedAt = run.StartedAt;
            if (startedAt is null && target is AgentRunStatuses.Planning or AgentRunStatuses.Ready or AgentRunStatuses.Running)
                startedAt = now;
            var completedAt = run.CompletedAt;
            if (AgentRunStatuses.IsTerminal(target) && completedAt is null)
                completedAt = now;
            var stopReason = run.StopReason;
            if (AgentRunStatuses.IsTerminal(target))
                stopReason = stopRequest ? (cleanReason ?? DefaultStopReason) : (cleanReason ?? stopReason);
            else if (cleanReason is not null && target is AgentRunStatuses.WaitingApproval or AgentRunStatuses.WaitingResource
                     or AgentRunStatuses.ReconciliationRequired or AgentRunStatuses.Paused)
                // Wave 2: причина очікування/звірки зберігається в stop_reason (не лише для термінальних станів).
                stopReason = cleanReason;
            else if (cleanReason is null && target is AgentRunStatuses.Running or AgentRunStatuses.Ready)
                // Wave 2: під час поновлення виконання причина попередньої зупинки очищується.
                stopReason = null;
            var planId = cleanPlan ?? run.ActivePlanId;

            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE agent_runs SET status = $status, active_plan_id = $plan, stop_reason = $stop, " +
                    "started_at = $started, completed_at = $completed, updated_at = $updated WHERE id = $id;";
                cmd.Parameters.AddWithValue("$status", target);
                cmd.Parameters.AddWithValue("$plan", (object?)planId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$stop", (object?)stopReason ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$started", (object?)startedAt ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$completed", (object?)completedAt ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$updated", now);
                cmd.Parameters.AddWithValue("$id", run.RunId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();

            var updated = new AgentRun
            {
                RunId = run.RunId,
                ParentRunId = run.ParentRunId,
                AgentRole = run.AgentRole,
                ActivePlanId = planId,
                Status = target,
                CreatedAt = run.CreatedAt,
                UpdatedAt = now,
                StartedAt = startedAt,
                CompletedAt = completedAt,
                StopReason = stopReason,
                Budget = run.Budget,
                ToolRetriesUsed = run.ToolRetriesUsed,
                LlmReplansUsed = run.LlmReplansUsed,
                StepsUsed = run.StepsUsed
            };
            _log.Info(LogSource, $"AgentRun {run.RunId}: {run.Status} → {target}" +
                                 (cleanReason is null ? "." : $" (причина: {cleanReason})."));
            return updated;
        }
    }

    // ==================== AgentStepAttempt ====================

    public AgentStepAttempt RecordAttempt(AgentStepAttemptInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var runId = Clean(input.RunId) ?? throw InvalidInput("RunId є обов'язковим для фіксації спроби.");
        var initiatedBy = AgentInitiatedBy.Normalize(input.InitiatedBy)
                          ?? throw InvalidInput($"Невідомий ініціатор спроби: '{input.InitiatedBy}' (допустимо: user, rule, template, llm).");
        var status = string.IsNullOrWhiteSpace(input.Status)
            ? AgentStepAttemptStatuses.Pending
            : input.Status.Trim().ToUpperInvariant();
        if (status is not (AgentStepAttemptStatuses.Pending or AgentStepAttemptStatuses.Running))
            throw InvalidInput($"Початковий статус спроби має бути PENDING або RUNNING (отримано '{input.Status}').");
        if (input.AttemptNumber is < 1)
            throw InvalidInput("AttemptNumber має бути >= 1.");
        var idempotencyKey = Clean(input.IdempotencyKey) ?? "";
        var planId = Clean(input.PlanId);
        var stepId = Clean(input.StepId);
        var errorCode = Clean(input.ErrorCode);
        var resultReference = Clean(input.ResultReference);

        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var run = LoadRun(cn, tx, runId) ?? throw RunNotFound(runId);
            if (AgentRunStatuses.IsTerminal(run.Status))
                throw InvalidInput($"Неможливо зафіксувати спробу для завершеного AgentRun {run.RunId} (статус {run.Status}).");

            if (idempotencyKey.Length > 0)
            {
                var existing = LoadAttemptByIdempotencyKey(cn, tx, runId, idempotencyKey);
                if (existing is not null)
                {
                    _log.Info(LogSource, $"AgentRun {runId}: спроба з IdempotencyKey '{idempotencyKey}' уже існує " +
                                         $"({existing.AttemptId}, статус {existing.Status}) — повернуто наявну, дублікат не створено.");
                    return existing;
                }
            }

            var number = input.AttemptNumber ?? NextAttemptNumber(cn, tx, runId, planId, stepId);
            var now = Now();
            var attempt = new AgentStepAttempt
            {
                AttemptId = NewId("att_"),
                RunId = runId,
                PlanId = planId,
                StepId = stepId,
                AttemptNumber = number,
                IdempotencyKey = idempotencyKey,
                InitiatedBy = initiatedBy,
                Status = status,
                ErrorCode = errorCode,
                StartedAt = now,
                CompletedAt = null,
                ResultReference = resultReference,
                CreatedAt = now,
                UpdatedAt = now
            };
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText =
                    "INSERT INTO agent_step_attempts(id, run_id, plan_id, step_id, attempt_number, idempotency_key, " +
                    "initiated_by, status, error_code, started_at, completed_at, result_reference, created_at, updated_at) VALUES " +
                    "($id, $run, $plan, $step, $number, $key, $initiated, $status, $error, $started, NULL, $resultRef, $created, $updated);";
                cmd.Parameters.AddWithValue("$id", attempt.AttemptId);
                cmd.Parameters.AddWithValue("$run", attempt.RunId);
                cmd.Parameters.AddWithValue("$plan", (object?)planId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$step", (object?)stepId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$number", attempt.AttemptNumber);
                cmd.Parameters.AddWithValue("$key", attempt.IdempotencyKey);
                cmd.Parameters.AddWithValue("$initiated", attempt.InitiatedBy);
                cmd.Parameters.AddWithValue("$status", attempt.Status);
                cmd.Parameters.AddWithValue("$error", (object?)errorCode ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$started", attempt.StartedAt);
                cmd.Parameters.AddWithValue("$resultRef", (object?)resultReference ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$created", attempt.CreatedAt);
                cmd.Parameters.AddWithValue("$updated", attempt.UpdatedAt);
                cmd.ExecuteNonQuery();
            }
            using (var upd = cn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = "UPDATE agent_runs SET steps_used = steps_used + 1, updated_at = $updated WHERE id = $id;";
                upd.Parameters.AddWithValue("$updated", now);
                upd.Parameters.AddWithValue("$id", runId);
                upd.ExecuteNonQuery();
            }
            tx.Commit();

            _log.Info(LogSource, $"AgentRun {runId}: зафіксовано спробу {attempt.AttemptId} " +
                                 $"(крок {stepId ?? "-"}, №{attempt.AttemptNumber}, статус {attempt.Status}, ініціатор {attempt.InitiatedBy}).");
            return attempt;
        }
    }

    public AgentStepAttempt? GetAttempt(string attemptId)
    {
        var id = Clean(attemptId);
        if (id is null) return null;
        using var cn = _database.OpenConnection();
        return LoadAttempt(cn, null, id);
    }

    public IReadOnlyList<AgentStepAttempt> ListAttempts(string runId)
    {
        var id = Clean(runId);
        if (id is null) return Array.Empty<AgentStepAttempt>();
        var result = new List<AgentStepAttempt>();
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {AttemptColumns} FROM agent_step_attempts WHERE run_id = $run " +
                          "ORDER BY started_at ASC, rowid ASC;";
        cmd.Parameters.AddWithValue("$run", id);
        using var r = cmd.ExecuteReader();
        while (r.Read()) result.Add(ReadAttempt(r));
        return result;
    }

    public AgentStepAttempt UpdateAttemptStatus(string attemptId, string status, string? errorCode = null, string? resultReference = null)
    {
        var id = Clean(attemptId) ?? throw AttemptNotFound(attemptId);
        var target = NormalizeAttemptStatus(status) ?? throw InvalidStatus(status, "AgentStepAttempt");
        var cleanError = Clean(errorCode);
        var cleanResult = Clean(resultReference);
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var attempt = LoadAttempt(cn, tx, id) ?? throw AttemptNotFound(attemptId);
            if (!AgentStepAttemptStatuses.CanTransition(attempt.Status, target))
                throw InvalidTransition("AgentStepAttempt", attempt.AttemptId, attempt.Status, target);

            var now = Now();
            var completedAt = attempt.CompletedAt;
            if (AgentStepAttemptStatuses.IsTerminal(target) && completedAt is null)
                completedAt = now;
            var error = cleanError ?? attempt.ErrorCode;
            var resultRef = cleanResult ?? attempt.ResultReference;

            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE agent_step_attempts SET status = $status, error_code = $error, result_reference = $resultRef, " +
                    "completed_at = $completed, updated_at = $updated WHERE id = $id;";
                cmd.Parameters.AddWithValue("$status", target);
                cmd.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$resultRef", (object?)resultRef ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$completed", (object?)completedAt ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$updated", now);
                cmd.Parameters.AddWithValue("$id", attempt.AttemptId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();

            var updated = new AgentStepAttempt
            {
                AttemptId = attempt.AttemptId,
                RunId = attempt.RunId,
                PlanId = attempt.PlanId,
                StepId = attempt.StepId,
                AttemptNumber = attempt.AttemptNumber,
                IdempotencyKey = attempt.IdempotencyKey,
                InitiatedBy = attempt.InitiatedBy,
                Status = target,
                ErrorCode = error,
                StartedAt = attempt.StartedAt,
                CompletedAt = completedAt,
                ResultReference = resultRef,
                CreatedAt = attempt.CreatedAt,
                UpdatedAt = now
            };
            _log.Info(LogSource, $"AgentRun {attempt.RunId}: спроба {attempt.AttemptId}: {attempt.Status} → {target}" +
                                 (error is null ? "." : $" (код помилки: {error})."));
            return updated;
        }
    }

    // ==================== перевірка станів ====================

    public bool CanTransitionRun(string fromStatus, string toStatus) =>
        AgentRunStatuses.CanTransition(fromStatus, toStatus);

    public bool CanTransitionAttempt(string fromStatus, string toStatus) =>
        AgentStepAttemptStatuses.CanTransition(fromStatus, toStatus);

    // ==================== розділені перевірки бюджетів (Anti-Loop) ====================

    public AgentBudgetCheck CheckToolRetryBudget(string runId)
    {
        var run = GetRun(runId) ?? throw RunNotFound(runId);
        return ToolRetryCheck(run.ToolRetriesUsed, run.Budget.MaxToolRetries);
    }

    public AgentBudgetCheck CheckLlmReplanBudget(string runId)
    {
        var run = GetRun(runId) ?? throw RunNotFound(runId);
        return LlmReplanCheck(run.LlmReplansUsed, run.Budget.MaxLlmReplans);
    }

    public AgentBudgetCheck CheckRunBudget(string runId)
    {
        var run = GetRun(runId) ?? throw RunNotFound(runId);
        if (run.StepsUsed >= run.Budget.MaxStepsPerRun)
        {
            return new AgentBudgetCheck
            {
                Allowed = false,
                Dimension = AgentBudgetDimensions.Steps,
                Used = run.StepsUsed,
                Limit = run.Budget.MaxStepsPerRun,
                Code = AgentBudgetCodes.StepsExceeded,
                Message = $"Бюджет кроків запуску вичерпано: зафіксовано {run.StepsUsed} із {run.Budget.MaxStepsPerRun}."
            };
        }

        var elapsed = ElapsedSeconds(run);
        if (elapsed >= run.Budget.MaxDurationSeconds)
        {
            return new AgentBudgetCheck
            {
                Allowed = false,
                Dimension = AgentBudgetDimensions.Duration,
                Used = elapsed,
                Limit = run.Budget.MaxDurationSeconds,
                Code = AgentBudgetCodes.DurationExceeded,
                Message = $"Бюджет тривалості запуску вичерпано: {elapsed} с із {run.Budget.MaxDurationSeconds} с."
            };
        }

        return new AgentBudgetCheck
        {
            Allowed = true,
            Dimension = AgentBudgetDimensions.Run,
            Used = run.StepsUsed,
            Limit = run.Budget.MaxStepsPerRun,
            Message = $"Бюджет запуску в межах: кроків {run.StepsUsed}/{run.Budget.MaxStepsPerRun}, " +
                      $"тривалість {elapsed}/{run.Budget.MaxDurationSeconds} с."
        };
    }

    public AgentBudgetCheck TryConsumeToolRetry(string runId)
    {
        var id = Clean(runId) ?? throw RunNotFound(runId);
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var run = LoadRun(cn, tx, id) ?? throw RunNotFound(runId);
            var limit = run.Budget.MaxToolRetries;
            if (run.ToolRetriesUsed >= limit)
                return ToolRetryCheck(run.ToolRetriesUsed, limit);

            var now = Now();
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE agent_runs SET tool_retries_used = tool_retries_used + 1, updated_at = $updated WHERE id = $id;";
                cmd.Parameters.AddWithValue("$updated", now);
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            var used = run.ToolRetriesUsed + 1;
            _log.Info(LogSource, $"AgentRun {id}: використано повтор інструмента {used}/{limit}.");
            // Споживання дозволено (перевірка виконана ДО збільшення лічильника): Allowed = true навіть коли used == limit.
            return new AgentBudgetCheck
            {
                Allowed = true,
                Dimension = AgentBudgetDimensions.ToolRetry,
                Used = used,
                Limit = limit,
                Code = null,
                Message = $"Повтор інструмента використано: {used} із {limit}."
            };
        }
    }

    public AgentBudgetCheck TryConsumeLlmReplan(string runId)
    {
        var id = Clean(runId) ?? throw RunNotFound(runId);
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var run = LoadRun(cn, tx, id) ?? throw RunNotFound(runId);
            var limit = run.Budget.MaxLlmReplans;
            if (run.LlmReplansUsed >= limit)
                return LlmReplanCheck(run.LlmReplansUsed, limit);

            var now = Now();
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE agent_runs SET llm_replans_used = llm_replans_used + 1, updated_at = $updated WHERE id = $id;";
                cmd.Parameters.AddWithValue("$updated", now);
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            var used = run.LlmReplansUsed + 1;
            _log.Info(LogSource, $"AgentRun {id}: використано перепланування LLM {used}/{limit}.");
            // Споживання дозволено (перевірка виконана ДО збільшення лічильника): Allowed = true навіть коли used == limit.
            return new AgentBudgetCheck
            {
                Allowed = true,
                Dimension = AgentBudgetDimensions.LlmReplan,
                Used = used,
                Limit = limit,
                Code = null,
                Message = $"Перепланування LLM використано: {used} із {limit}."
            };
        }
    }

    private static AgentBudgetCheck ToolRetryCheck(int used, int limit)
    {
        var allowed = used < limit;
        return new AgentBudgetCheck
        {
            Allowed = allowed,
            Dimension = AgentBudgetDimensions.ToolRetry,
            Used = used,
            Limit = limit,
            Code = allowed ? null : AgentBudgetCodes.ToolRetriesExceeded,
            Message = allowed
                ? $"Ліміт повторів інструмента: використано {used} із {limit}."
                : $"Ліміт повторів інструмента вичерпано: використано {used} із {limit} (перепланування LLM не враховуються)."
        };
    }

    private static AgentBudgetCheck LlmReplanCheck(int used, int limit)
    {
        var allowed = used < limit;
        return new AgentBudgetCheck
        {
            Allowed = allowed,
            Dimension = AgentBudgetDimensions.LlmReplan,
            Used = used,
            Limit = limit,
            Code = allowed ? null : AgentBudgetCodes.LlmReplansExceeded,
            Message = allowed
                ? $"Ліміт перепланувань LLM: використано {used} із {limit}."
                : $"Ліміт перепланувань LLM вичерпано: використано {used} із {limit} (повтори інструмента не враховуються)."
        };
    }

    private int ElapsedSeconds(AgentRun run)
    {
        var start = ParseTime(run.StartedAt) ?? ParseTime(run.CreatedAt);
        if (start is null) return 0;
        var elapsed = (_clock().ToUniversalTime() - start.Value.ToUniversalTime()).TotalSeconds;
        return elapsed <= 0 ? 0 : (int)elapsed;
    }

    // ==================== читання з SQLite ====================

    private static AgentRun? LoadRun(SqliteConnection cn, SqliteTransaction? tx, string id)
    {
        using var cmd = cn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText = $"SELECT {RunColumns} FROM agent_runs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadRun(r) : null;
    }

    private static AgentRun ReadRun(SqliteDataReader r) => new()
    {
        RunId = r.GetString(0),
        ParentRunId = r.IsDBNull(1) ? null : r.GetString(1),
        AgentRole = r.GetString(2),
        ActivePlanId = r.IsDBNull(3) ? null : r.GetString(3),
        Status = r.GetString(4),
        StopReason = r.IsDBNull(5) ? null : r.GetString(5),
        Budget = new AgentBudget
        {
            MaxToolRetries = r.GetInt32(6),
            MaxLlmReplans = r.GetInt32(7),
            MaxStepsPerRun = r.GetInt32(8),
            MaxDurationSeconds = r.GetInt32(9)
        },
        ToolRetriesUsed = r.GetInt32(10),
        LlmReplansUsed = r.GetInt32(11),
        StepsUsed = r.GetInt32(12),
        CreatedAt = r.GetString(13),
        UpdatedAt = r.GetString(14),
        StartedAt = r.IsDBNull(15) ? null : r.GetString(15),
        CompletedAt = r.IsDBNull(16) ? null : r.GetString(16)
    };

    private static AgentStepAttempt? LoadAttempt(SqliteConnection cn, SqliteTransaction? tx, string id)
    {
        using var cmd = cn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText = $"SELECT {AttemptColumns} FROM agent_step_attempts WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadAttempt(r) : null;
    }

    private static AgentStepAttempt? LoadAttemptByIdempotencyKey(SqliteConnection cn, SqliteTransaction tx, string runId, string key)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT {AttemptColumns} FROM agent_step_attempts WHERE run_id = $run AND idempotency_key = $key LIMIT 1;";
        cmd.Parameters.AddWithValue("$run", runId);
        cmd.Parameters.AddWithValue("$key", key);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadAttempt(r) : null;
    }

    private static AgentStepAttempt ReadAttempt(SqliteDataReader r) => new()
    {
        AttemptId = r.GetString(0),
        RunId = r.GetString(1),
        PlanId = r.IsDBNull(2) ? null : r.GetString(2),
        StepId = r.IsDBNull(3) ? null : r.GetString(3),
        AttemptNumber = r.GetInt32(4),
        IdempotencyKey = r.GetString(5),
        InitiatedBy = r.GetString(6),
        Status = r.GetString(7),
        ErrorCode = r.IsDBNull(8) ? null : r.GetString(8),
        StartedAt = r.GetString(9),
        CompletedAt = r.IsDBNull(10) ? null : r.GetString(10),
        ResultReference = r.IsDBNull(11) ? null : r.GetString(11),
        CreatedAt = r.GetString(12),
        UpdatedAt = r.GetString(13)
    };

    private static int NextAttemptNumber(SqliteConnection cn, SqliteTransaction tx, string runId, string? planId, string? stepId)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT COALESCE(MAX(attempt_number), 0) + 1 FROM agent_step_attempts " +
            "WHERE run_id = $run AND COALESCE(plan_id, '') = $plan AND COALESCE(step_id, '') = $step;";
        cmd.Parameters.AddWithValue("$run", runId);
        cmd.Parameters.AddWithValue("$plan", planId ?? "");
        cmd.Parameters.AddWithValue("$step", stepId ?? "");
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    // ==================== валідація та допоміжні методи ====================

    private static void ValidateBudget(AgentBudget budget)
    {
        if (budget.MaxToolRetries < 0 || budget.MaxToolRetries > MaxToolRetriesLimit)
            throw InvalidInput($"MaxToolRetries має бути в межах 0..{MaxToolRetriesLimit} (отримано {budget.MaxToolRetries}).");
        if (budget.MaxLlmReplans < 0 || budget.MaxLlmReplans > MaxLlmReplansLimit)
            throw InvalidInput($"MaxLlmReplans має бути в межах 0..{MaxLlmReplansLimit} (отримано {budget.MaxLlmReplans}).");
        if (budget.MaxStepsPerRun < 1 || budget.MaxStepsPerRun > MaxStepsPerRunLimit)
            throw InvalidInput($"MaxStepsPerRun має бути в межах 1..{MaxStepsPerRunLimit} (отримано {budget.MaxStepsPerRun}).");
        if (budget.MaxDurationSeconds < 1 || budget.MaxDurationSeconds > MaxDurationSecondsLimit)
            throw InvalidInput($"MaxDurationSeconds має бути в межах 1..{MaxDurationSecondsLimit} (отримано {budget.MaxDurationSeconds}).");
    }

    private static string? NormalizeRunStatus(string? status)
    {
        var clean = Clean(status)?.ToUpperInvariant();
        return clean is not null && AgentRunStatuses.IsKnown(clean) ? clean : null;
    }

    private static string? NormalizeAttemptStatus(string? status)
    {
        var clean = Clean(status)?.ToUpperInvariant();
        return clean is not null && AgentStepAttemptStatuses.IsKnown(clean) ? clean : null;
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N")[..12];

    private string Now() => _clock().ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }

    private static NomadException RunNotFound(string? runId) =>
        NomadException.Create(NomadErrorCodes.AgentRunNotFound, ErrorCategory.Agent,
            $"AgentRun не знайдено: '{runId}'.", ErrorSeverity.Medium, false,
            new Dictionary<string, string> { ["runId"] = runId ?? "" });

    private static NomadException AttemptNotFound(string? attemptId) =>
        NomadException.Create(NomadErrorCodes.AgentAttemptNotFound, ErrorCategory.Agent,
            $"Спробу кроку AgentStepAttempt не знайдено: '{attemptId}'.", ErrorSeverity.Medium, false,
            new Dictionary<string, string> { ["attemptId"] = attemptId ?? "" });

    private static NomadException InvalidInput(string message) =>
        NomadException.Create(NomadErrorCodes.AgentInvalidInput, ErrorCategory.Agent,
            message, ErrorSeverity.Low, true);

    private static NomadException InvalidStatus(string? status, string entity) =>
        NomadException.Create(NomadErrorCodes.AgentInvalidStatus, ErrorCategory.Agent,
            $"Невідомий статус {entity}: '{status}'.", ErrorSeverity.Low, true,
            new Dictionary<string, string> { ["status"] = status ?? "" });

    private static NomadException InvalidTransition(string entity, string id, string from, string to) =>
        NomadException.Create(NomadErrorCodes.AgentInvalidTransition, ErrorCategory.Agent,
            $"Недопустимий перехід стану {entity} {id}: {from} → {to}.", ErrorSeverity.Low, true,
            new Dictionary<string, string> { ["id"] = id, ["from"] = from, ["to"] = to });
}
