using System.Globalization;
using Nomad.Chat.Tools;
using Nomad.Core.Errors;

namespace Nomad.Chat.Agent;

// ==================== NOMAD AI AGENT ENGINE — WAVE 2 (MANAGED EXECUTION LOOP) ====================
// Керований послідовний цикл виконання кроків плану поверх наявних TaskPlannerService і ToolBrokerService.
// Другий Orchestrator / ToolBroker / LLM Runtime не створюються; політики безпеки не змінюються;
// схема SQLite залишається v10 (без нових міграцій).

public sealed partial class AgentFoundationService
{
    private const string LoopActor = "agent";
    private const string ApprovalReasonPrefix = AgentStopReasons.ApprovalRequiredPrefix;

    // ==================== 3.1. Керований послідовний запуск кроків ====================

    public async Task<AgentLoopResult> RunNextStepAsync(string runId, string? idempotencyKey = null, string? stepId = null,
        string actor = LoopActor, CancellationToken cancellationToken = default)
    {
        var id = Clean(runId) ?? throw RunNotFound(runId);
        var run = GetRun(id) ?? throw RunNotFound(runId);
        var key = Clean(idempotencyKey);
        var stepRef = Clean(stepId);
        var actorClean = Clean(actor) ?? LoopActor;

        // 3.2. Перевірка IdempotencyKey ДО виклику Tool Broker: підтверджений успіх не повторюється.
        if (key is not null)
        {
            var existing = FindAttemptByKey(id, key);
            if (existing is not null)
                return HandleExistingKeyAttempt(run, existing, key);
        }

        var collected = new List<AgentStepLoopResult>();
        var result = await ExecuteSingleAttemptAsync(id, key, stepRef, actorClean, cancellationToken);
        collected.AddRange(result.Steps);

        // Контрольовані повтори інструмента в межах MaxToolRetries (лише для підтверджених FAILED/TIMED_OUT;
        // після UNKNOWN_OUTCOME повтор заборонено — запуск переходить у RECONCILIATION_REQUIRED).
        var retry = 0;
        while (result.Outcome == AgentLoopOutcomes.Failed && IsRetryableToolFailure(result) &&
               !cancellationToken.IsCancellationRequested)
        {
            var current = GetRun(id);
            if (current is null || current.Status != AgentRunStatuses.Running) break;

            var check = CheckToolRetryBudget(id);
            if (!check.Allowed)
            {
                result = FailRunAfterRetries(id, result, check.Message);
                break;
            }
            var consumed = TryConsumeToolRetry(id);
            if (!consumed.Allowed)
            {
                result = FailRunAfterRetries(id, result, consumed.Message);
                break;
            }

            var planId = result.PlanId ?? current.ActivePlanId;
            var failedStepId = result.StepId;
            if (planId is null || failedStepId is null || TaskPlanner is null)
            {
                result = FailRunAfterRetries(id, result, check.Message);
                break;
            }
            try
            {
                TaskPlanner.ReopenStep(planId, failedStepId, actorClean);
            }
            catch (NomadException ex)
            {
                var failedRun = TransitionRun(id, AgentRunStatuses.Failed, AgentStopReasons.StepFailedPrefix + ex.Error.Code);
                result = new AgentLoopResult
                {
                    RunId = id, RunStatus = failedRun.Status, Outcome = AgentLoopOutcomes.Failed,
                    Reason = failedRun.StopReason, PlanId = planId, StepId = failedStepId,
                    StepsExecuted = result.StepsExecuted, StepsSkipped = result.StepsSkipped,
                    Steps = result.Steps, Message = ex.Error.Message
                };
                break;
            }

            retry++;
            var retryKey = key is not null ? $"{key}:retry:{retry}" : null;
            result = await ExecuteSingleAttemptAsync(id, retryKey, failedStepId, actorClean, cancellationToken);
            collected.AddRange(result.Steps);
        }

        return WithSteps(result, collected);
    }

    public async Task<AgentLoopResult> ExecuteLoopAsync(string runId, string actor = LoopActor, CancellationToken cancellationToken = default)
    {
        var id = Clean(runId) ?? throw RunNotFound(runId);
        var actorClean = Clean(actor) ?? LoopActor;
        if (GetRun(id) is null) throw RunNotFound(runId);

        var collected = new List<AgentStepLoopResult>();
        AgentLoopResult? last = null;

        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                var cancelledRun = GetRun(id) ?? throw RunNotFound(runId);
                if (AgentRunStatuses.IsTerminal(cancelledRun.Status))
                {
                    last = TerminalRunResult(cancelledRun);
                }
                else
                {
                    var stopped = RequestStop(id, AgentStopReasons.Cancelled);
                    last = new AgentLoopResult
                    {
                        RunId = id, RunStatus = stopped.Status, Outcome = AgentLoopOutcomes.Cancelled,
                        Reason = stopped.StopReason ?? AgentStopReasons.Cancelled, PlanId = stopped.ActivePlanId,
                        Message = "Виконання циклу скасовано через CancellationToken."
                    };
                }
                break;
            }

            var current = GetRun(id) ?? throw RunNotFound(runId);
            if (AgentRunStatuses.IsTerminal(current.Status))
            {
                last = TerminalRunResult(current);
                break;
            }

            var stepResult = await RunNextStepAsync(id, null, null, actorClean, cancellationToken);
            collected.AddRange(stepResult.Steps);
            last = stepResult;
            if (stepResult.Outcome != AgentLoopOutcomes.StepCompleted) break;
        }

        last ??= TerminalRunResult(GetRun(id)!);
        return WithSteps(last, collected);
    }

    // ==================== 3.2. Явна звірка (reconciliation) ====================

    public AgentReconciliationResult ReconcileConfirmStep(string runId, string attemptId, string? result = null,
        string actor = "user", string? resultReference = null)
    {
        var id = Clean(runId) ?? throw RunNotFound(runId);
        var aid = Clean(attemptId) ?? throw AttemptNotFound(attemptId);
        var run = GetRun(id) ?? throw RunNotFound(runId);
        if (run.Status != AgentRunStatuses.ReconciliationRequired)
            throw InvalidInput($"Звірка підтвердження доступна лише у стані RECONCILIATION_REQUIRED (поточний статус: {run.Status}).");
        var attempt = GetAttempt(aid) ?? throw AttemptNotFound(attemptId);
        if (!string.Equals(attempt.RunId, run.RunId, StringComparison.Ordinal))
            throw InvalidInput($"Спроба {aid} не належить AgentRun {run.RunId}.");
        if (attempt.Status is not (AgentStepAttemptStatuses.UnknownOutcome or AgentStepAttemptStatuses.Running
            or AgentStepAttemptStatuses.Pending or AgentStepAttemptStatuses.Succeeded))
            throw InvalidInput($"Спроба {aid} уже завершена зі статусом {attempt.Status}: підтвердження неможливе.");

        // Спочатку валідовуємо/оновлюємо крок плану (щоб не залишити частковий стан при помилці планувальника).
        var actorClean = Clean(actor) ?? "user";
        TaskPlan? planAfter = null;
        if (!string.IsNullOrWhiteSpace(attempt.PlanId) && !string.IsNullOrWhiteSpace(attempt.StepId))
        {
            var planner = TaskPlanner ?? throw InvalidInput("Task Planner не підключено: звірка кроку плану неможлива.");
            var plan = planner.GetPlan(attempt.PlanId!);
            var step = plan.Steps.FirstOrDefault(s => s.Id == attempt.StepId);
            if (step is not null && step.Status != PlanStepStatuses.Completed)
            {
                var actual = Clean(result) ?? "Підтверджено звіркою (reconciliation): крок виконано.";
                planner.CompleteStep(plan.Id, step.Id, actual, confirmWithoutResult: true, actor: actorClean);
            }
            planAfter = planner.GetPlan(plan.Id);
        }

        var updatedAttempt = UpdateAttemptStatus(aid, AgentStepAttemptStatuses.Succeeded, null, Clean(resultReference));
        AgentRun updatedRun;
        if (planAfter is not null && planAfter.Status == PlanStatuses.Completed)
        {
            TransitionRun(id, AgentRunStatuses.Running, AgentStopReasons.ReconciledConfirmed);
            updatedRun = TransitionRun(id, AgentRunStatuses.Completed, AgentStopReasons.PlanCompleted);
        }
        else
        {
            updatedRun = TransitionRun(id, AgentRunStatuses.Ready, AgentStopReasons.ReconciledConfirmed);
        }
        _log.Info(LogSource, $"Звірка (confirm): AgentRun {id}, спроба {aid} → {updatedAttempt.Status}, запуск → {updatedRun.Status} (актор {actorClean}).");
        return new AgentReconciliationResult
        {
            RunId = id, RunStatus = updatedRun.Status, AttemptId = aid, AttemptStatus = updatedAttempt.Status,
            Decision = AgentReconciliationDecisions.Confirmed, PlanId = attempt.PlanId, StepId = attempt.StepId,
            Message = "Крок підтверджено звіркою; запуск готовий до продовження."
        };
    }

    public AgentReconciliationResult ReconcileRetryStep(string runId, string attemptId, string? reason = null, string actor = "user")
    {
        var id = Clean(runId) ?? throw RunNotFound(runId);
        var aid = Clean(attemptId) ?? throw AttemptNotFound(attemptId);
        var run = GetRun(id) ?? throw RunNotFound(runId);
        if (run.Status != AgentRunStatuses.ReconciliationRequired)
            throw InvalidInput($"Звірка повтору доступна лише у стані RECONCILIATION_REQUIRED (поточний статус: {run.Status}).");
        var attempt = GetAttempt(aid) ?? throw AttemptNotFound(attemptId);
        if (!string.Equals(attempt.RunId, run.RunId, StringComparison.Ordinal))
            throw InvalidInput($"Спроба {aid} не належить AgentRun {run.RunId}.");
        if (attempt.Status is not (AgentStepAttemptStatuses.UnknownOutcome or AgentStepAttemptStatuses.Running or AgentStepAttemptStatuses.Pending))
            throw InvalidInput($"Спроба {aid} має статус {attempt.Status}: повтор можливий лише для незавершеної/неоднозначної спроби.");

        var actorClean = Clean(actor) ?? "user";
        if (!string.IsNullOrWhiteSpace(attempt.PlanId) && !string.IsNullOrWhiteSpace(attempt.StepId))
        {
            var planner = TaskPlanner ?? throw InvalidInput("Task Planner не підключено: звірка кроку плану неможлива.");
            var plan = planner.GetPlan(attempt.PlanId!);
            var step = plan.Steps.FirstOrDefault(s => s.Id == attempt.StepId);
            if (step is not null)
            {
                if (step.Status == PlanStepStatuses.Completed)
                    throw InvalidInput("Крок уже виконано: повтор неможливий; підтвердьте звірку (confirm) або скасуйте запуск.");
                if (step.Status is not (PlanStepStatuses.Pending or PlanStepStatuses.Ready))
                    planner.ReopenStep(plan.Id, step.Id, actorClean);
            }
        }

        var updatedAttempt = UpdateAttemptStatus(aid, AgentStepAttemptStatuses.Failed, AgentAttemptErrorCodes.ReconciledRetry);
        var updatedRun = TransitionRun(id, AgentRunStatuses.Ready, AgentStopReasons.ReconciledRetry);
        var why = Clean(reason);
        _log.Info(LogSource, $"Звірка (retry): AgentRun {id}, спроба {aid} → {updatedAttempt.Status}, запуск → {updatedRun.Status}" +
                             (why is null ? "." : $" (причина: {why}).") + " Наступний крок створить новий AttemptId.");
        return new AgentReconciliationResult
        {
            RunId = id, RunStatus = updatedRun.Status, AttemptId = aid, AttemptStatus = updatedAttempt.Status,
            Decision = AgentReconciliationDecisions.Retry, PlanId = attempt.PlanId, StepId = attempt.StepId,
            Message = "Стару спробу відхилено; крок готовий до повтору з новим AttemptId."
        };
    }

    public AgentReconciliationResult ReconcileCancelRun(string runId, string? reason = null, string actor = "user")
    {
        var id = Clean(runId) ?? throw RunNotFound(runId);
        var run = GetRun(id) ?? throw RunNotFound(runId);
        if (run.Status != AgentRunStatuses.ReconciliationRequired)
            throw InvalidInput($"Звірка скасування доступна лише у стані RECONCILIATION_REQUIRED (поточний статус: {run.Status}).");
        var why = Clean(reason) ?? AgentStopReasons.ReconciledCancelled;
        var actorClean = Clean(actor) ?? "user";
        var unresolved = ListAttempts(id)
            .Where(a => a.Status is AgentStepAttemptStatuses.UnknownOutcome or AgentStepAttemptStatuses.Running or AgentStepAttemptStatuses.Pending)
            .ToList();
        AgentStepAttempt? last = null;
        foreach (var a in unresolved)
            last = UpdateAttemptStatus(a.AttemptId, AgentStepAttemptStatuses.Cancelled, AgentAttemptErrorCodes.ReconciledCancelled);
        var updatedRun = TransitionRun(id, AgentRunStatuses.Cancelled, why);
        _log.Info(LogSource, $"Звірка (cancel): AgentRun {id} → {updatedRun.Status} (актор {actorClean}, причина: {why}); " +
                             $"скасовано незавершених спроб: {unresolved.Count}.");
        return new AgentReconciliationResult
        {
            RunId = id, RunStatus = updatedRun.Status, AttemptId = last?.AttemptId ?? "",
            AttemptStatus = last?.Status ?? "", Decision = AgentReconciliationDecisions.Cancelled,
            PlanId = last?.PlanId ?? updatedRun.ActivePlanId, StepId = last?.StepId,
            Message = "Запуск скасовано рішенням звірки."
        };
    }

    // ==================== 3.4. Звірка після рестарту ====================

    public AgentReconciliationSummary ReconcileAfterRestart()
    {
        var affected = new List<string>();
        var events = new List<(string Message, Dictionary<string, string> Meta)>();
        var runsMarked = 0;
        var attemptsMarked = 0;

        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var now = Now();
            var runs = new List<AgentRun>();
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"SELECT {RunColumns} FROM agent_runs WHERE status IN ('RUNNING','RECONCILIATION_REQUIRED') " +
                                  "ORDER BY created_at ASC, rowid ASC;";
                using var r = cmd.ExecuteReader();
                while (r.Read()) runs.Add(ReadRun(r));
            }

            foreach (var run in runs)
            {
                var activeAttempts = new List<AgentStepAttempt>();
                using (var cmd = cn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = $"SELECT {AttemptColumns} FROM agent_step_attempts WHERE run_id = $run " +
                                      "AND status IN ('PENDING','RUNNING') ORDER BY started_at ASC, rowid ASC;";
                    cmd.Parameters.AddWithValue("$run", run.RunId);
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) activeAttempts.Add(ReadAttempt(r));
                }

                var runTransitioned = false;
                if (run.Status == AgentRunStatuses.Running)
                {
                    using var cmd = cn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText =
                        "UPDATE agent_runs SET status = $status, stop_reason = $reason, updated_at = $updated " +
                        "WHERE id = $id AND status = 'RUNNING';";
                    cmd.Parameters.AddWithValue("$status", AgentRunStatuses.ReconciliationRequired);
                    cmd.Parameters.AddWithValue("$reason", AgentStopReasons.StaleOperationAfterRestart);
                    cmd.Parameters.AddWithValue("$updated", now);
                    cmd.Parameters.AddWithValue("$id", run.RunId);
                    runTransitioned = cmd.ExecuteNonQuery() > 0;
                    if (runTransitioned) runsMarked++;
                }

                var markedHere = 0;
                foreach (var a in activeAttempts)
                {
                    using var cmd = cn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText =
                        "UPDATE agent_step_attempts SET status = $status, error_code = $error, completed_at = $completed, " +
                        "updated_at = $updated WHERE id = $id AND status IN ('PENDING','RUNNING');";
                    cmd.Parameters.AddWithValue("$status", AgentStepAttemptStatuses.UnknownOutcome);
                    cmd.Parameters.AddWithValue("$error", AgentAttemptErrorCodes.StaleOperationAfterRestart);
                    cmd.Parameters.AddWithValue("$completed", now);
                    cmd.Parameters.AddWithValue("$updated", now);
                    cmd.Parameters.AddWithValue("$id", a.AttemptId);
                    if (cmd.ExecuteNonQuery() > 0) markedHere++;
                }
                attemptsMarked += markedHere;

                if (!runTransitioned && markedHere == 0) continue;
                affected.Add(run.RunId);
                var finalStatus = runTransitioned ? AgentRunStatuses.ReconciliationRequired : run.Status;
                var message = $"Startup reconciliation: AgentRun {run.RunId} → {finalStatus}; " +
                              $"незавершених спроб переведено в UNKNOWN_OUTCOME: {markedHere}. " +
                              "Автопоновлення виконання не виконується до явної звірки.";
                events.Add((message, new Dictionary<string, string>
                {
                    ["runId"] = run.RunId,
                    ["status"] = finalStatus,
                    ["attemptsUnknown"] = markedHere.ToString(CultureInfo.InvariantCulture),
                    ["reason"] = AgentStopReasons.StaleOperationAfterRestart
                }));
            }
            tx.Commit();
        }

        foreach (var ev in events)
        {
            _log.Warn(LogSource, ev.Message);
            try { _database.RecordSystemEvent("agent_reconciliation", LogSource, ev.Message, ev.Meta); }
            catch (Exception ex) { _log.Warn(LogSource, $"Не вдалося записати подію звірки в system_events: {ex.Message}"); }
        }
        if (affected.Count == 0)
            _log.Info(LogSource, "Startup reconciliation: незавершених AgentRun (RUNNING) не виявлено.");
        return new AgentReconciliationSummary { RunsMarked = runsMarked, AttemptsMarked = attemptsMarked, RunIds = affected };
    }

    // ==================== 3.3. Синхронізація WAITING_APPROVAL ====================

    public AgentRun? SynchronizeWaitingApproval(string runId)
    {
        var id = Clean(runId);
        if (id is null) return null;
        var run = GetRun(id);
        if (run is null) return null;
        if (run.Status != AgentRunStatuses.WaitingApproval) return run;
        lock (_writeLock)
        {
            return SynchronizeWaitingApprovalInternal(run);
        }
    }

    public void OnToolExecutionCompleted(ToolResult? result)
    {
        try
        {
            ApplyToolCompletion(result);
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Не вдалося синхронізувати AgentRun після завершення інструмента: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private AgentRun SynchronizeWaitingApprovalInternal(AgentRun run)
    {
        var broker = ToolBroker;
        if (broker is null) return run;
        var requestId = RequestIdFromStopReason(run.StopReason);
        if (string.IsNullOrWhiteSpace(requestId))
        {
            var attempt = ListAttempts(run.RunId)
                .LastOrDefault(a => a.Status == AgentStepAttemptStatuses.Running && !string.IsNullOrWhiteSpace(a.ResultReference));
            requestId = attempt?.ResultReference;
        }
        if (string.IsNullOrWhiteSpace(requestId)) return run;

        try { _ = broker.GetStatus(); } // ініціює ExpireOverdue для прострочених підтверджень
        catch (Exception ex) { _log.Warn(LogSource, $"Не вдалося оновити стан прострочених підтверджень: {ex.Message}"); }
        var record = broker.GetRequest(requestId!);
        if (record is null || record.Status == ToolExecutionStatuses.WaitingApproval) return GetRun(run.RunId) ?? run;
        ApplyToolCompletion(ResultFromRecord(record));
        return GetRun(run.RunId) ?? run;
    }

    private void ApplyToolCompletion(ToolResult? result)
    {
        if (result is null || string.IsNullOrWhiteSpace(result.RequestId)) return;
        var requestId = result.RequestId.Trim();
        var attempt = FindRunningAttemptByResultReference(requestId);
        if (attempt is null) return;
        var run = GetRun(attempt.RunId);
        if (run is null || run.Status != AgentRunStatuses.WaitingApproval) return;

        // Синхронізація кроку Task Planner (ідемпотентно: вже не-WAITING крок ігнорується).
        try { TaskPlanner?.OnToolExecutionCompleted(result); }
        catch (Exception ex) { _log.Warn(LogSource, $"Task Planner sync після завершення інструмента: {ex.GetType().Name}."); }

        var status = result.Status;
        if (status == ToolExecutionStatuses.Succeeded || result.Success)
        {
            UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Succeeded, null, requestId);
            TransitionRun(run.RunId, AgentRunStatuses.Running);
            TaskPlan? plan = null;
            if (!string.IsNullOrWhiteSpace(attempt.PlanId) && TaskPlanner is not null)
            {
                try { plan = TaskPlanner.GetPlan(attempt.PlanId!); } catch (NomadException) { plan = null; }
            }
            if (plan is not null && plan.Status == PlanStatuses.Completed)
                TransitionRun(run.RunId, AgentRunStatuses.Completed, AgentStopReasons.PlanCompleted);
            return;
        }
        if (status == ToolExecutionStatuses.Failed && result.ErrorCode == ToolErrorCodes.ResourceLimitExceeded)
        {
            UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Failed, ToolErrorCodes.ResourceLimitExceeded, requestId);
            TryReopenFailedStep(attempt, LoopActor);
            TransitionRun(run.RunId, AgentRunStatuses.Running);
            TransitionRun(run.RunId, AgentRunStatuses.WaitingResource,
                AgentStopReasons.ResourceLimitExceededPrefix + (result.Message ?? ""));
            return;
        }
        if (status == ToolExecutionStatuses.Cancelled)
        {
            UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Cancelled,
                result.ErrorCode ?? ToolErrorCodes.ExecutionCancelled, requestId);
            if (!AgentRunStatuses.IsTerminal(run.Status)) RequestStop(run.RunId, AgentStopReasons.Cancelled);
            return;
        }
        if (status == ToolExecutionStatuses.Denied || status == ToolExecutionStatuses.Rejected)
        {
            var deniedCode = result.ErrorCode ?? (status == ToolExecutionStatuses.Rejected
                ? ToolErrorCodes.ApprovalRejected : ToolErrorCodes.PermissionDenied);
            UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Denied, deniedCode, requestId);
            if (!AgentRunStatuses.IsTerminal(run.Status))
                TransitionRun(run.RunId, AgentRunStatuses.Failed, AgentStopReasons.StepDeniedPrefix + deniedCode);
            return;
        }

        var attemptStatus = status == ToolExecutionStatuses.TimedOut
            ? AgentStepAttemptStatuses.TimedOut : AgentStepAttemptStatuses.Failed;
        var code = result.ErrorCode ?? ToolErrorCodes.ExecutionFailed;
        UpdateAttemptStatus(attempt.AttemptId, attemptStatus, code, requestId);
        if (!AgentRunStatuses.IsTerminal(run.Status))
            TransitionRun(run.RunId, AgentRunStatuses.Failed, AgentStopReasons.StepFailedPrefix + code);
    }

    private void TryReopenFailedStep(AgentStepAttempt attempt, string actor)
    {
        if (string.IsNullOrWhiteSpace(attempt.PlanId) || string.IsNullOrWhiteSpace(attempt.StepId) || TaskPlanner is null) return;
        try
        {
            var plan = TaskPlanner.GetPlan(attempt.PlanId!);
            var step = plan.Steps.FirstOrDefault(s => s.Id == attempt.StepId);
            if (step is not null && step.Status == PlanStepStatuses.Failed)
                TaskPlanner.ReopenStep(plan.Id, step.Id, actor);
        }
        catch (NomadException ex)
        {
            _log.Warn(LogSource, $"AgentRun {attempt.RunId}: не вдалося повторно відкрити крок {attempt.StepId}: {ex.Error.Message}");
        }
    }

    private static string? RequestIdFromStopReason(string? stopReason)
    {
        if (string.IsNullOrWhiteSpace(stopReason)) return null;
        if (!stopReason.StartsWith(ApprovalReasonPrefix, StringComparison.Ordinal)) return null;
        var id = stopReason[ApprovalReasonPrefix.Length..].Trim();
        return id.Length == 0 ? null : id;
    }

    private static ToolResult ResultFromRecord(ToolRequestRecord r) => new()
    {
        RequestId = r.RequestId,
        ToolId = r.ToolId,
        Status = r.Status,
        Success = r.Success,
        Data = r.Data,
        Message = r.Message,
        ErrorCode = r.ErrorCode,
        ErrorDetails = r.ErrorDetails,
        StartedAt = r.StartedAt,
        CompletedAt = r.CompletedAt,
        DurationMs = r.DurationMs,
        RiskLevel = r.RiskLevel,
        Source = r.Source,
        ApprovalRequired = r.Status == ToolExecutionStatuses.WaitingApproval,
        ApprovalId = r.ApprovalId,
        ApprovalStatus = r.ApprovalStatus,
        ApprovalExpiresAt = r.ApprovalExpiresAt,
        PartialChanges = r.PartialChanges,
        PlanId = r.PlanId,
        StepId = r.StepId,
        ConversationId = r.ConversationId
    };

    // ==================== виконання одного кроку ====================

    private async Task<AgentLoopResult> ExecuteSingleAttemptAsync(string runId, string? key, string? stepRef,
        string actor, CancellationToken cancellationToken)
    {
        var planner = TaskPlanner ?? throw InvalidInput("Task Planner не підключено: керований цикл виконання недоступний.");
        if (ToolBroker is null)
            throw InvalidInput("Tool Broker не підключено: керований цикл виконання недоступний.");
        var run = GetRun(runId) ?? throw RunNotFound(runId);

        if (AgentRunStatuses.IsTerminal(run.Status))
            return TerminalRunResult(run);

        if (run.Status == AgentRunStatuses.WaitingApproval)
        {
            run = SynchronizeWaitingApprovalInternal(run);
            if (AgentRunStatuses.IsTerminal(run.Status))
                return TerminalRunResult(run);
            if (run.Status == AgentRunStatuses.WaitingApproval)
            {
                return new AgentLoopResult
                {
                    RunId = runId, RunStatus = run.Status, Outcome = AgentLoopOutcomes.WaitingApproval,
                    Reason = run.StopReason, PlanId = run.ActivePlanId,
                    Message = "Запуск очікує підтвердження користувача: рішення ще не прийнято (цикл не виконується)."
                };
            }
        }

        if (run.Status == AgentRunStatuses.ReconciliationRequired)
        {
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = run.Status, Outcome = AgentLoopOutcomes.ReconciliationRequired,
                Reason = run.StopReason, PlanId = run.ActivePlanId,
                Message = "Запуск у RECONCILIATION_REQUIRED: потрібна явна звірка (confirm / retry / cancel); автопоновлення заборонено."
            };
        }

        // Завислі/неоднозначні спроби (PENDING/RUNNING/UNKNOWN_OUTCOME) → звірка, без виконання.
        var attempts = ListAttempts(runId);
        var unresolved = attempts.Where(a => AgentStepAttemptStatuses.RequiresReconciliationCheck(a.Status)).ToList();
        if (unresolved.Count > 0)
        {
            return MarkStaleAndRequireReconciliation(run, unresolved, AgentStopReasons.StaleAttemptDetected,
                AgentAttemptErrorCodes.StaleAttemptDetected,
                "Виявлено незавершену або неоднозначну спробу: автоматичне продовження заборонено до звірки.");
        }

        if (cancellationToken.IsCancellationRequested)
            return CancelRun(run, "Виконання скасовано до початку кроку.");

        run = EnsureRunRunning(run);

        if (string.IsNullOrWhiteSpace(run.ActivePlanId))
            throw InvalidInput("AgentRun не має ActivePlanId: керований цикл не може визначити план.");
        var plan = planner.GetPlan(run.ActivePlanId!);

        if (plan.Status == PlanStatuses.Completed)
        {
            var completedRun = TransitionRun(runId, AgentRunStatuses.Completed, AgentStopReasons.PlanCompleted);
            return TerminalRunResult(completedRun);
        }
        if (plan.Status == PlanStatuses.Cancelled)
        {
            var cancelledRun = RequestStop(runId, "plan_cancelled");
            return TerminalRunResult(cancelledRun);
        }
        if (plan.Status == PlanStatuses.Failed)
        {
            var failedRun = TransitionRun(runId, AgentRunStatuses.Failed, AgentStopReasons.StepFailedPrefix + "plan_failed");
            return TerminalRunResult(failedRun);
        }

        var selection = SelectStep(plan, stepRef);
        if (selection.Step is null)
        {
            if (selection.Outcome == AgentLoopOutcomes.Completed)
            {
                var completedRun = TransitionRun(runId, AgentRunStatuses.Completed, AgentStopReasons.PlanCompleted);
                return TerminalRunResult(completedRun);
            }
            if (selection.Outcome == AgentLoopOutcomes.Blocked && selection.ApplyToRun)
            {
                var blockedRun = TransitionRun(runId, AgentRunStatuses.Blocked, selection.Reason);
                return new AgentLoopResult
                {
                    RunId = runId, RunStatus = blockedRun.Status, Outcome = AgentLoopOutcomes.Blocked,
                    Reason = selection.Reason, PlanId = plan.Id, StepId = selection.StepId,
                    Message = selection.Message
                };
            }
            var items = selection.Duplicate
                ? new[]
                {
                    new AgentStepLoopResult
                    {
                        StepId = selection.StepId, StepNumber = selection.StepNumber, StepName = selection.StepName,
                        Outcome = selection.Outcome, DuplicateSkipped = true, Message = selection.Message
                    }
                }
                : Array.Empty<AgentStepLoopResult>();
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = GetRun(runId)?.Status ?? run.Status, Outcome = selection.Outcome,
                Reason = selection.Reason, PlanId = plan.Id, StepId = selection.StepId,
                StepsSkipped = selection.Duplicate ? 1 : 0, Steps = items, Message = selection.Message
            };
        }

        var step = selection.Step;
        if (string.IsNullOrWhiteSpace(step.ToolId))
        {
            var reason = AgentStopReasons.StepWithoutToolPrefix + step.Number.ToString(CultureInfo.InvariantCulture);
            var blockedRun = TransitionRun(runId, AgentRunStatuses.Blocked, reason);
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = blockedRun.Status, Outcome = AgentLoopOutcomes.Blocked, Reason = reason,
                PlanId = plan.Id, StepId = step.Id,
                Message = $"Крок {step.Number} не має ToolId: автоматичне виконання через Tool Broker неможливе."
            };
        }

        var budget = CheckRunBudget(runId);
        if (!budget.Allowed)
        {
            var exceeded = TransitionRun(runId, AgentRunStatuses.BudgetExceeded, budget.Code);
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = exceeded.Status, Outcome = AgentLoopOutcomes.BudgetExceeded,
                Reason = budget.Code, PlanId = plan.Id, StepId = step.Id, Message = budget.Message
            };
        }

        var attemptNumber = NextAttemptNumberFor(runId, plan.Id, step.Id);
        var effectiveKey = key ?? $"plan:{plan.Id}:step:{step.Id}:attempt:{attemptNumber}";
        var existingByKey = attempts.FirstOrDefault(a => a.IdempotencyKey == effectiveKey);
        if (existingByKey is not null)
            return HandleExistingKeyAttempt(run, existingByKey, effectiveKey);

        var attempt = RecordAttempt(new AgentStepAttemptInput
        {
            RunId = runId, PlanId = plan.Id, StepId = step.Id, AttemptNumber = attemptNumber,
            IdempotencyKey = effectiveKey, InitiatedBy = InitiatedByForPlan(plan.Source),
            Status = AgentStepAttemptStatuses.Running
        });

        if (cancellationToken.IsCancellationRequested)
        {
            UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Cancelled, AgentAttemptErrorCodes.Cancelled);
            return CancelRun(runId, "Виконання скасовано до виклику Tool Broker.");
        }

        TaskPlanStepExecutionResult? execution;
        try
        {
            execution = await planner.ExecuteStepAsync(plan.Id, step.Id, actor, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Cancelled, AgentAttemptErrorCodes.Cancelled);
            return CancelRun(runId, "Виконання скасовано під час очікування кроку.");
        }
        catch (NomadException ex)
        {
            var failedAttempt = UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Failed, ex.Error.Code);
            var reason = AgentStopReasons.StepFailedPrefix + ex.Error.Code;
            var failedRun = TransitionRun(runId, AgentRunStatuses.Failed, reason);
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name, Outcome = AgentLoopOutcomes.Failed,
                AttemptId = failedAttempt.AttemptId, IdempotencyKey = effectiveKey, ErrorCode = ex.Error.Code,
                Executed = true, Message = ex.Error.Message
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = failedRun.Status, Outcome = AgentLoopOutcomes.Failed, Reason = reason,
                PlanId = plan.Id, StepId = step.Id, StepsExecuted = 1, Steps = new[] { item }, Message = ex.Error.Message
            };
        }

        var tool = execution?.Tool;
        if (execution is null || tool is null)
        {
            UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Failed, AgentAttemptErrorCodes.StepExecutionError);
            var reason = AgentStopReasons.StepFailedPrefix + AgentAttemptErrorCodes.StepExecutionError;
            var failedRun = TransitionRun(runId, AgentRunStatuses.Failed, reason);
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name, Outcome = AgentLoopOutcomes.Failed,
                AttemptId = attempt.AttemptId, IdempotencyKey = effectiveKey,
                ErrorCode = AgentAttemptErrorCodes.StepExecutionError, Executed = true,
                Message = "Tool Broker не повернув результат виконання кроку."
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = failedRun.Status, Outcome = AgentLoopOutcomes.Failed, Reason = reason,
                PlanId = plan.Id, StepId = step.Id, StepsExecuted = 1, Steps = new[] { item },
                Message = item.Message
            };
        }

        return ApplyStepToolResult(runId, plan, step, attempt, effectiveKey, tool);
    }

    private AgentLoopResult ApplyStepToolResult(string runId, TaskPlan plan, TaskPlanStep step,
        AgentStepAttempt attempt, string key, ToolResult tool)
    {
        var status = tool.Status;

        if (status == ToolExecutionStatuses.WaitingApproval)
        {
            var waitingAttempt = UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Running, null, tool.RequestId);
            var reason = AgentStopReasons.ApprovalRequiredPrefix + tool.RequestId;
            var waitingRun = TransitionRun(runId, AgentRunStatuses.WaitingApproval, reason);
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name,
                Outcome = AgentLoopOutcomes.WaitingApproval, AttemptId = waitingAttempt.AttemptId,
                IdempotencyKey = key, ToolRequestId = tool.RequestId, ToolStatus = status,
                Executed = false, Message = tool.Message
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = waitingRun.Status, Outcome = AgentLoopOutcomes.WaitingApproval,
                Reason = reason, PlanId = plan.Id, StepId = step.Id, Steps = new[] { item }, Message = tool.Message
            };
        }

        if (tool.Success || status == ToolExecutionStatuses.Succeeded)
        {
            var okAttempt = UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Succeeded, null, tool.RequestId);
            var after = TaskPlanner!.GetPlan(plan.Id);
            var completedPlan = after.Status == PlanStatuses.Completed;
            var updatedRun = completedPlan
                ? TransitionRun(runId, AgentRunStatuses.Completed, AgentStopReasons.PlanCompleted)
                : GetRun(runId) ?? throw RunNotFound(runId);
            var outcome = completedPlan ? AgentLoopOutcomes.Completed : AgentLoopOutcomes.StepCompleted;
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name, Outcome = outcome,
                AttemptId = okAttempt.AttemptId, IdempotencyKey = key, ToolRequestId = tool.RequestId,
                ToolStatus = status, Executed = true, Message = tool.Message
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = updatedRun.Status, Outcome = outcome,
                Reason = completedPlan ? AgentStopReasons.PlanCompleted : null, PlanId = plan.Id, StepId = step.Id,
                StepsExecuted = 1, Steps = new[] { item }, Message = tool.Message
            };
        }

        if (status == ToolExecutionStatuses.Failed && tool.ErrorCode == ToolErrorCodes.ResourceLimitExceeded)
        {
            var failedAttempt = UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Failed,
                ToolErrorCodes.ResourceLimitExceeded, tool.RequestId);
            TryReopenFailedStep(attempt, LoopActor);
            var reason = AgentStopReasons.ResourceLimitExceededPrefix + (tool.Message ?? "");
            var waitingRun = TransitionRun(runId, AgentRunStatuses.WaitingResource, reason);
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name,
                Outcome = AgentLoopOutcomes.WaitingResource, AttemptId = failedAttempt.AttemptId,
                IdempotencyKey = key, ToolRequestId = tool.RequestId, ToolStatus = status,
                ErrorCode = ToolErrorCodes.ResourceLimitExceeded, Executed = true, Message = tool.Message ?? ""
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = waitingRun.Status, Outcome = AgentLoopOutcomes.WaitingResource,
                Reason = reason, PlanId = plan.Id, StepId = step.Id, StepsExecuted = 1,
                Steps = new[] { item }, Message = tool.Message ?? ""
            };
        }

        if (status == ToolExecutionStatuses.Failed || status == ToolExecutionStatuses.TimedOut)
        {
            var attemptStatus = status == ToolExecutionStatuses.TimedOut
                ? AgentStepAttemptStatuses.TimedOut : AgentStepAttemptStatuses.Failed;
            var errorCode = tool.ErrorCode ?? ToolErrorCodes.ExecutionFailed;
            var failedAttempt = UpdateAttemptStatus(attempt.AttemptId, attemptStatus, errorCode, tool.RequestId);
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name, Outcome = AgentLoopOutcomes.Failed,
                AttemptId = failedAttempt.AttemptId, IdempotencyKey = key, ToolRequestId = tool.RequestId,
                ToolStatus = status, ErrorCode = errorCode, Executed = true, Message = tool.Message
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = GetRun(runId)?.Status ?? AgentRunStatuses.Running,
                Outcome = AgentLoopOutcomes.Failed, Reason = AgentStopReasons.StepFailedPrefix + errorCode,
                PlanId = plan.Id, StepId = step.Id, StepsExecuted = 1, Steps = new[] { item }, Message = tool.Message
            };
        }

        if (status == ToolExecutionStatuses.Denied || status == ToolExecutionStatuses.Rejected)
        {
            var errorCode = tool.ErrorCode ?? (status == ToolExecutionStatuses.Rejected
                ? ToolErrorCodes.ApprovalRejected : ToolErrorCodes.PermissionDenied);
            var deniedAttempt = UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Denied, errorCode, tool.RequestId);
            var reason = AgentStopReasons.StepDeniedPrefix + errorCode;
            var failedRun = TransitionRun(runId, AgentRunStatuses.Failed, reason);
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name, Outcome = AgentLoopOutcomes.Failed,
                AttemptId = deniedAttempt.AttemptId, IdempotencyKey = key, ToolRequestId = tool.RequestId,
                ToolStatus = status, ErrorCode = errorCode, Executed = true, Message = tool.Message
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = failedRun.Status, Outcome = AgentLoopOutcomes.Failed, Reason = reason,
                PlanId = plan.Id, StepId = step.Id, StepsExecuted = 1, Steps = new[] { item }, Message = tool.Message
            };
        }

        if (status == ToolExecutionStatuses.Cancelled)
        {
            var errorCode = tool.ErrorCode ?? ToolErrorCodes.ExecutionCancelled;
            var cancelledAttempt = UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Cancelled, errorCode, tool.RequestId);
            var cancelledRun = CancelRun(runId, "Виконання кроку скасовано Tool Broker.");
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name, Outcome = AgentLoopOutcomes.Cancelled,
                AttemptId = cancelledAttempt.AttemptId, IdempotencyKey = key, ToolRequestId = tool.RequestId,
                ToolStatus = status, ErrorCode = errorCode, Executed = true, Message = tool.Message
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = cancelledRun.RunStatus, Outcome = AgentLoopOutcomes.Cancelled,
                Reason = cancelledRun.Reason ?? AgentStopReasons.Cancelled, PlanId = plan.Id, StepId = step.Id,
                StepsExecuted = 1, Steps = new[] { item }, Message = tool.Message
            };
        }

        // Невідомий статус Tool Broker — консервативно FAILED.
        UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Failed,
            AgentAttemptErrorCodes.StepExecutionError, tool.RequestId);
        var unknownReason = AgentStopReasons.StepFailedPrefix + AgentAttemptErrorCodes.StepExecutionError;
        var unknownRun = TransitionRun(runId, AgentRunStatuses.Failed, unknownReason);
        var unknownItem = new AgentStepLoopResult
        {
            StepId = step.Id, StepNumber = step.Number, StepName = step.Name, Outcome = AgentLoopOutcomes.Failed,
            AttemptId = attempt.AttemptId, IdempotencyKey = key, ToolRequestId = tool.RequestId,
            ToolStatus = status, ErrorCode = AgentAttemptErrorCodes.StepExecutionError, Executed = true,
            Message = $"Невідомий статус Tool Broker: {status}."
        };
        return new AgentLoopResult
        {
            RunId = runId, RunStatus = unknownRun.Status, Outcome = AgentLoopOutcomes.Failed, Reason = unknownReason,
            PlanId = plan.Id, StepId = step.Id, StepsExecuted = 1, Steps = new[] { unknownItem },
            Message = unknownItem.Message
        };
    }

    // ==================== вибір кроку та стан запуску ====================

    private sealed class StepSelectionResult
    {
        public TaskPlanStep? Step { get; init; }
        public string Outcome { get; init; } = "";
        public string? Reason { get; init; }
        public string Message { get; init; } = "";
        public string? StepId { get; init; }
        public int? StepNumber { get; init; }
        public string? StepName { get; init; }
        public bool Duplicate { get; init; }
        public bool ApplyToRun { get; init; }
    }

    private static StepSelectionResult SelectStep(TaskPlan plan, string? stepRef)
    {
        var steps = plan.Steps;
        var byId = steps.ToDictionary(s => s.Id, StringComparer.Ordinal);
        bool DepsMet(TaskPlanStep s) => s.DependsOn.All(id => byId.TryGetValue(id, out var d) && d.Status == PlanStepStatuses.Completed);
        List<int> Unmet(TaskPlanStep s) => s.DependsOn
            .Where(id => byId.TryGetValue(id, out var d) && d.Status != PlanStepStatuses.Completed)
            .Select(id => byId[id].Number).OrderBy(n => n).ToList();

        if (stepRef is not null)
        {
            TaskPlanStep? step = steps.FirstOrDefault(s => s.Id == stepRef);
            if (step is null && int.TryParse(stepRef, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                step = steps.FirstOrDefault(s => s.Number == number);
            if (step is null)
            {
                var matches = steps.Where(s => s.Id.StartsWith(stepRef, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count == 1) step = matches[0];
            }
            if (step is null)
                throw InvalidInput($"Крок '{stepRef}' не знайдено в плані {plan.Id}.");

            if (step.Status == PlanStepStatuses.Completed)
                return new StepSelectionResult
                {
                    Outcome = AgentLoopOutcomes.DuplicateSkipped, Duplicate = true, StepId = step.Id,
                    StepNumber = step.Number, StepName = step.Name,
                    Message = $"Крок {step.Number} уже виконано в плані: повторне виконання не потрібне."
                };
            if (step.Status == PlanStepStatuses.Failed)
                return new StepSelectionResult
                {
                    Outcome = AgentLoopOutcomes.Failed, Reason = AgentStopReasons.StepAlreadyFailed,
                    StepId = step.Id, StepNumber = step.Number, StepName = step.Name,
                    Message = $"Крок {step.Number} у статусі FAILED: спочатку відкрийте його повторно (reopen)."
                };
            if (step.Status == PlanStepStatuses.Waiting)
                return new StepSelectionResult
                {
                    Outcome = AgentLoopOutcomes.WaitingApproval, Reason = AgentStopReasons.StepWaitingApproval,
                    StepId = step.Id, StepNumber = step.Number, StepName = step.Name,
                    Message = $"Крок {step.Number} очікує підтвердження користувача."
                };
            if (step.Status == PlanStepStatuses.Blocked)
                return new StepSelectionResult
                {
                    Outcome = AgentLoopOutcomes.Blocked, Reason = AgentStopReasons.StepBlocked,
                    StepId = step.Id, StepNumber = step.Number, StepName = step.Name,
                    Message = $"Крок {step.Number} заблоковано."
                };
            if (step.Status is PlanStepStatuses.Skipped or PlanStepStatuses.Cancelled)
                return new StepSelectionResult
                {
                    Outcome = AgentLoopOutcomes.Blocked, Reason = AgentStopReasons.StepSkippedOrCancelled,
                    StepId = step.Id, StepNumber = step.Number, StepName = step.Name,
                    Message = $"Крок {step.Number} пропущено або скасовано."
                };
            if (!DepsMet(step))
            {
                var unmet = Unmet(step);
                return new StepSelectionResult
                {
                    Outcome = AgentLoopOutcomes.Blocked,
                    Reason = AgentStopReasons.DependencyNotCompletedPrefix + string.Join(",", unmet),
                    StepId = step.Id, StepNumber = step.Number, StepName = step.Name,
                    Message = $"Крок {step.Number}: не завершено залежні кроки {string.Join(", ", unmet)}."
                };
            }
            return new StepSelectionResult { Step = step };
        }

        var mandatory = steps.Where(s => !PlanStepStatuses.ExcludedFromProgress.Contains(s.Status)).ToList();
        if (mandatory.Count > 0 && mandatory.All(s => s.Status == PlanStepStatuses.Completed))
            return new StepSelectionResult
            {
                Outcome = AgentLoopOutcomes.Completed, Reason = AgentStopReasons.PlanCompleted,
                Message = "Усі обов'язкові кроки плану завершено."
            };

        var ready = steps
            .Where(s => s.Status is PlanStepStatuses.Ready or PlanStepStatuses.InProgress ||
                        (s.Status == PlanStepStatuses.Pending && DepsMet(s)))
            .Where(DepsMet)
            .OrderBy(s => s.Number)
            .ToList();
        if (ready.Count == 0)
        {
            var blocker = plan.Blockers.FirstOrDefault();
            if (blocker is not null)
                return new StepSelectionResult
                {
                    Outcome = AgentLoopOutcomes.Blocked, ApplyToRun = true,
                    Reason = $"{AgentStopReasons.PlanBlockedPrefix}{blocker.Code}:{blocker.StepNumber}",
                    StepId = blocker.StepId, StepNumber = blocker.StepNumber, StepName = blocker.StepName,
                    Message = string.IsNullOrWhiteSpace(blocker.Reason)
                        ? $"План заблоковано ({blocker.Code})." : blocker.Reason
                };
            return new StepSelectionResult
            {
                Outcome = AgentLoopOutcomes.Blocked, ApplyToRun = true, Reason = AgentStopReasons.NoReadySteps,
                Message = "Немає готових до виконання кроків плану."
            };
        }
        return new StepSelectionResult { Step = ready[0] };
    }

    private AgentRun EnsureRunRunning(AgentRun run)
    {
        var current = GetRun(run.RunId) ?? run;
        if (current.Status == AgentRunStatuses.Running) return current;
        if (current.Status == AgentRunStatuses.Planning)
            current = TransitionRun(run.RunId, AgentRunStatuses.Ready);
        if (current.Status is AgentRunStatuses.Created or AgentRunStatuses.Ready
            or AgentRunStatuses.Paused or AgentRunStatuses.WaitingResource)
            current = TransitionRun(run.RunId, AgentRunStatuses.Running);
        return current;
    }

    private AgentRun MoveRunToReconciliation(AgentRun run, string reason)
    {
        var current = GetRun(run.RunId) ?? run;
        if (AgentRunStatuses.IsTerminal(current.Status) || current.Status == AgentRunStatuses.ReconciliationRequired)
            return current;
        if (AgentRunStatuses.CanTransition(current.Status, AgentRunStatuses.ReconciliationRequired))
            return TransitionRun(run.RunId, AgentRunStatuses.ReconciliationRequired, reason);
        if (current.Status == AgentRunStatuses.Planning)
            current = TransitionRun(run.RunId, AgentRunStatuses.Ready);
        if (current.Status is AgentRunStatuses.Created or AgentRunStatuses.Ready
            or AgentRunStatuses.Paused or AgentRunStatuses.WaitingResource)
            current = TransitionRun(run.RunId, AgentRunStatuses.Running);
        if (AgentRunStatuses.CanTransition(current.Status, AgentRunStatuses.ReconciliationRequired))
            return TransitionRun(run.RunId, AgentRunStatuses.ReconciliationRequired, reason);
        return current;
    }

    private AgentLoopResult MarkStaleAndRequireReconciliation(AgentRun run, List<AgentStepAttempt> unresolved,
        string runReason, string attemptErrorCode, string message)
    {
        foreach (var a in unresolved)
        {
            if (a.Status is AgentStepAttemptStatuses.Pending or AgentStepAttemptStatuses.Running)
                UpdateAttemptStatus(a.AttemptId, AgentStepAttemptStatuses.UnknownOutcome, attemptErrorCode);
            else if (a.Status == AgentStepAttemptStatuses.UnknownOutcome && string.IsNullOrEmpty(a.ErrorCode))
                UpdateAttemptStatus(a.AttemptId, AgentStepAttemptStatuses.UnknownOutcome, attemptErrorCode);
        }
        var updatedRun = MoveRunToReconciliation(run, runReason);
        var last = unresolved[^1];
        var item = new AgentStepLoopResult
        {
            StepId = last.StepId, Outcome = AgentLoopOutcomes.ReconciliationRequired, AttemptId = last.AttemptId,
            IdempotencyKey = last.IdempotencyKey, ErrorCode = attemptErrorCode, Executed = false, Message = message
        };
        return new AgentLoopResult
        {
            RunId = run.RunId, RunStatus = updatedRun.Status, Outcome = AgentLoopOutcomes.ReconciliationRequired,
            Reason = updatedRun.StopReason ?? runReason, PlanId = last.PlanId ?? updatedRun.ActivePlanId,
            StepId = last.StepId, Steps = new[] { item }, Message = message
        };
    }

    private AgentLoopResult HandleExistingKeyAttempt(AgentRun run, AgentStepAttempt existing, string key)
    {
        if (existing.Status == AgentStepAttemptStatuses.Succeeded)
        {
            var message = $"Спроба {existing.AttemptId} з IdempotencyKey '{key}' уже успішно завершена: повторне виконання не виконується.";
            var item = new AgentStepLoopResult
            {
                StepId = existing.StepId, Outcome = AgentLoopOutcomes.DuplicateSkipped, AttemptId = existing.AttemptId,
                IdempotencyKey = key, ToolRequestId = existing.ResultReference, Executed = false,
                DuplicateSkipped = true, Message = message
            };
            return new AgentLoopResult
            {
                RunId = run.RunId, RunStatus = run.Status, Outcome = AgentLoopOutcomes.DuplicateSkipped,
                Reason = "idempotent_duplicate", PlanId = existing.PlanId, StepId = existing.StepId,
                StepsSkipped = 1, Steps = new[] { item }, Message = message
            };
        }
        if (AgentStepAttemptStatuses.RequiresReconciliationCheck(existing.Status))
        {
            var current = GetRun(run.RunId) ?? run;
            if (!AgentRunStatuses.IsTerminal(current.Status))
            {
                if (existing.Status is AgentStepAttemptStatuses.Pending or AgentStepAttemptStatuses.Running)
                    existing = UpdateAttemptStatus(existing.AttemptId, AgentStepAttemptStatuses.UnknownOutcome,
                        AgentAttemptErrorCodes.StaleAttemptDetected);
                current = MoveRunToReconciliation(current, AgentStopReasons.StaleAttemptDetected);
            }
            var message = $"Спроба {existing.AttemptId} з IdempotencyKey '{key}' незавершена/неоднозначна: " +
                          "потрібна явна звірка; автоповтор заборонено.";
            var item = new AgentStepLoopResult
            {
                StepId = existing.StepId, Outcome = AgentLoopOutcomes.ReconciliationRequired,
                AttemptId = existing.AttemptId, IdempotencyKey = key, ToolRequestId = existing.ResultReference,
                ErrorCode = existing.ErrorCode, Executed = false, Message = message
            };
            return new AgentLoopResult
            {
                RunId = run.RunId, RunStatus = current.Status, Outcome = AgentLoopOutcomes.ReconciliationRequired,
                Reason = current.StopReason ?? AgentStopReasons.StaleAttemptDetected,
                PlanId = existing.PlanId, StepId = existing.StepId, Steps = new[] { item }, Message = message
            };
        }

        var outcome = existing.Status == AgentStepAttemptStatuses.Cancelled
            ? AgentLoopOutcomes.Cancelled : AgentLoopOutcomes.Failed;
        var text = $"Спроба {existing.AttemptId} з IdempotencyKey '{key}' уже завершена зі статусом {existing.Status}: " +
                   "повторне виконання з тим самим ключем не виконується.";
        var failedItem = new AgentStepLoopResult
        {
            StepId = existing.StepId, Outcome = outcome, AttemptId = existing.AttemptId, IdempotencyKey = key,
            ToolRequestId = existing.ResultReference, ErrorCode = existing.ErrorCode, Executed = false,
            DuplicateSkipped = true, Message = text
        };
        return new AgentLoopResult
        {
            RunId = run.RunId, RunStatus = run.Status, Outcome = outcome, Reason = existing.ErrorCode,
            PlanId = existing.PlanId, StepId = existing.StepId, StepsSkipped = 1, Steps = new[] { failedItem },
            Message = text
        };
    }

    private AgentLoopResult TerminalRunResult(AgentRun run)
    {
        var outcome = run.Status switch
        {
            AgentRunStatuses.Completed => AgentLoopOutcomes.Completed,
            AgentRunStatuses.Cancelled => AgentLoopOutcomes.Cancelled,
            AgentRunStatuses.BudgetExceeded => AgentLoopOutcomes.BudgetExceeded,
            AgentRunStatuses.Blocked => AgentLoopOutcomes.Blocked,
            _ => AgentLoopOutcomes.Failed
        };
        return new AgentLoopResult
        {
            RunId = run.RunId, RunStatus = run.Status, Outcome = outcome, Reason = run.StopReason,
            PlanId = run.ActivePlanId, Message = $"AgentRun {run.RunId} уже в термінальному стані {run.Status}."
        };
    }

    private AgentLoopResult CancelRun(AgentRun run, string message) => CancelRun(run.RunId, message);

    private AgentLoopResult CancelRun(string runId, string message)
    {
        var current = GetRun(runId) ?? throw RunNotFound(runId);
        if (AgentRunStatuses.IsTerminal(current.Status)) return TerminalRunResult(current);
        var stopped = RequestStop(runId, AgentStopReasons.Cancelled);
        return new AgentLoopResult
        {
            RunId = runId, RunStatus = stopped.Status, Outcome = AgentLoopOutcomes.Cancelled,
            Reason = stopped.StopReason ?? AgentStopReasons.Cancelled, PlanId = stopped.ActivePlanId,
            Message = message
        };
    }

    private AgentLoopResult FailRunAfterRetries(string runId, AgentLoopResult previous, string budgetMessage)
    {
        var run = GetRun(runId);
        if (run is not null && !AgentRunStatuses.IsTerminal(run.Status) && run.Status != AgentRunStatuses.ReconciliationRequired)
            run = TransitionRun(runId, AgentRunStatuses.Failed, AgentStopReasons.ToolRetriesExhausted);
        return new AgentLoopResult
        {
            RunId = runId, RunStatus = run?.Status ?? AgentRunStatuses.Failed, Outcome = AgentLoopOutcomes.Failed,
            Reason = AgentStopReasons.ToolRetriesExhausted, PlanId = previous.PlanId, StepId = previous.StepId,
            StepsExecuted = previous.StepsExecuted, StepsSkipped = previous.StepsSkipped, Steps = previous.Steps,
            Message = $"Ліміт повторів інструмента вичерпано. {budgetMessage}"
        };
    }

    private static bool IsRetryableToolFailure(AgentLoopResult result)
    {
        if (result.Outcome != AgentLoopOutcomes.Failed || result.Steps.Count != 1) return false;
        var toolStatus = result.Steps[0].ToolStatus;
        return toolStatus is ToolExecutionStatuses.Failed or ToolExecutionStatuses.TimedOut;
    }

    private static AgentLoopResult WithSteps(AgentLoopResult result, List<AgentStepLoopResult> collected)
    {
        if (collected.Count == 0) return result;
        return new AgentLoopResult
        {
            RunId = result.RunId, RunStatus = result.RunStatus, Outcome = result.Outcome, Reason = result.Reason,
            PlanId = result.PlanId, StepId = result.StepId,
            StepsExecuted = collected.Count(s => s.Executed),
            StepsSkipped = collected.Count(s => s.DuplicateSkipped),
            Steps = collected, Message = result.Message
        };
    }

    private static string InitiatedByForPlan(string? source) => source switch
    {
        PlanSources.Llm => AgentInitiatedBy.Llm,
        PlanSources.Template => AgentInitiatedBy.Template,
        _ => AgentInitiatedBy.User
    };

    // ==================== SQLite-допоміжники ====================

    private AgentStepAttempt? FindAttemptByKey(string runId, string key)
    {
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {AttemptColumns} FROM agent_step_attempts WHERE run_id = $run AND idempotency_key = $key LIMIT 1;";
        cmd.Parameters.AddWithValue("$run", runId);
        cmd.Parameters.AddWithValue("$key", key);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadAttempt(r) : null;
    }

    private AgentStepAttempt? FindRunningAttemptByResultReference(string requestId)
    {
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {AttemptColumns} FROM agent_step_attempts WHERE result_reference = $ref AND status = 'RUNNING' LIMIT 1;";
        cmd.Parameters.AddWithValue("$ref", requestId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadAttempt(r) : null;
    }

    private int NextAttemptNumberFor(string runId, string planId, string stepId)
    {
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText =
            "SELECT COALESCE(MAX(attempt_number), 0) + 1 FROM agent_step_attempts " +
            "WHERE run_id = $run AND COALESCE(plan_id, '') = $plan AND COALESCE(step_id, '') = $step;";
        cmd.Parameters.AddWithValue("$run", runId);
        cmd.Parameters.AddWithValue("$plan", planId);
        cmd.Parameters.AddWithValue("$step", stepId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
