using Nomad.Chat.Tools;
using Nomad.Core.Errors;

namespace Nomad.Chat.Agent;

// ==================== NOMAD AI AGENT ENGINE — WAVE 3 (VERIFICATION & RECOVERY) ====================
// Інтеграція явної перевірки (VERIFY) у керований цикл Wave 2, контрольні точки, контрольоване
// відновлення та безпечні відкати. Другий Orchestrator / ToolBroker / LLM Runtime / RBAC не створюються;
// політики безпеки не змінюються; схема SQLite v11 (лише адитивні таблиці).

public sealed partial class AgentFoundationService
{
    // ==================== Wave 3: публічні операції (IAgentOrchestrator) ====================

    public IReadOnlyList<AgentStepVerification> ListVerifications(string runId) => Verification.ListVerifications(runId);

    public AgentStepVerification? GetVerification(string verificationId) => Verification.GetVerification(verificationId);

    public AgentCheckpoint CreateCheckpoint(string runId, string? note = null) => Verification.CreateCheckpoint(runId, note);

    public IReadOnlyList<AgentCheckpoint> ListCheckpoints(string runId) => Verification.ListCheckpoints(runId);

    public AgentCheckpoint? GetLatestCheckpoint(string runId) => Verification.GetLatestValidCheckpoint(runId);

    public AgentRecoveryResult ResumeFromCheckpoint(string runId, string actor = "user")
    {
        var id = Clean(runId) ?? throw RunNotFound(runId);
        var run = GetRun(id) ?? throw RunNotFound(runId);
        var actorClean = Clean(actor) ?? "user";
        var checkpoint = Verification.GetLatestValidCheckpoint(id);

        // 1. Валідної контрольної точки немає (відсутня або всі хеші не збігаються) — відновлення неможливе.
        if (checkpoint is null)
        {
            var missing = $"AgentRun {id}: валідної контрольної точки немає — контрольоване відновлення неможливе.";
            _log.Warn(LogSource, missing);
            return new AgentRecoveryResult
            {
                RunId = id, Outcome = AgentRecoveryOutcomes.CheckpointMissing, RunStatus = run.Status,
                Reason = AgentVerificationCodes.CheckpointCorrupted, Message = missing
            };
        }

        // 2. RECONCILIATION_REQUIRED: автопоновлення заборонено (правило Wave 2 зберігається).
        if (run.Status == AgentRunStatuses.ReconciliationRequired)
        {
            var refused = $"AgentRun {id}: статус RECONCILIATION_REQUIRED — автопоновлення з контрольної точки " +
                          $"{checkpoint.CheckpointId} заборонено до явної звірки (confirm / retry / cancel).";
            _log.Warn(LogSource, refused);
            return new AgentRecoveryResult
            {
                RunId = id, Outcome = AgentRecoveryOutcomes.ReconciliationRequired, RunStatus = run.Status,
                Reason = run.StopReason ?? AgentStopReasons.StaleOperationAfterRestart, Checkpoint = checkpoint,
                Message = refused
            };
        }

        // 3. Контрольна точка має належати активному плану запуску (захист від відновлення з чужого плану).
        if (!string.Equals(checkpoint.PlanId ?? "", run.ActivePlanId ?? "", StringComparison.Ordinal))
        {
            var mismatch = $"AgentRun {id}: контрольна точка {checkpoint.CheckpointId} належить плану " +
                           $"'{checkpoint.PlanId ?? "-"}', а активний план запуску — '{run.ActivePlanId ?? "-"}'.";
            _log.Warn(LogSource, mismatch);
            return new AgentRecoveryResult
            {
                RunId = id, Outcome = AgentRecoveryOutcomes.NotResumable, RunStatus = run.Status,
                Reason = AgentVerificationCodes.CheckpointPlanMismatch, Checkpoint = checkpoint, Message = mismatch
            };
        }

        // 4. Контрольоване відновлення після паузи: PAUSED → READY.
        if (run.Status == AgentRunStatuses.Paused)
        {
            AgentRun resumed;
            try
            {
                resumed = TransitionRun(id, AgentRunStatuses.Ready, AgentStopReasons.RecoveredFromCheckpoint);
            }
            catch (NomadException ex)
            {
                var failedMsg = $"AgentRun {id}: не вдалося відновити з PAUSED у READY: {ex.Error.Message}";
                _log.Warn(LogSource, failedMsg);
                return new AgentRecoveryResult
                {
                    RunId = id, Outcome = AgentRecoveryOutcomes.NotResumable, RunStatus = run.Status,
                    Reason = ex.Error.Code, Checkpoint = checkpoint, Message = failedMsg
                };
            }
            var message = $"AgentRun {id}: контрольовано відновлено з контрольної точки {checkpoint.CheckpointId} " +
                          $"(PAUSED → READY, актор {actorClean}, lastVerified={checkpoint.LastVerifiedStepId ?? "-"}).";
            _log.Info(LogSource, message);
            RecordRecoveryEvent(id, checkpoint.CheckpointId, AgentRecoveryOutcomes.Resumed, message);
            return new AgentRecoveryResult
            {
                RunId = id, Outcome = AgentRecoveryOutcomes.Resumed, RunStatus = resumed.Status,
                Reason = AgentStopReasons.RecoveredFromCheckpoint, Checkpoint = checkpoint, Message = message
            };
        }

        // 5. READY (наприклад, після ручної звірки confirm/retry): точка валідна, можна продовжувати цикл.
        if (run.Status == AgentRunStatuses.Ready)
        {
            var message = $"AgentRun {id}: контрольна точка {checkpoint.CheckpointId} валідна; запуск READY — " +
                          $"можна продовжувати керований цикл (актор {actorClean}).";
            _log.Info(LogSource, message);
            RecordRecoveryEvent(id, checkpoint.CheckpointId, AgentRecoveryOutcomes.Ready, message);
            return new AgentRecoveryResult
            {
                RunId = id, Outcome = AgentRecoveryOutcomes.Ready, RunStatus = run.Status,
                Reason = null, Checkpoint = checkpoint, Message = message
            };
        }

        // 6. Інші стани (RUNNING/VERIFYING/очікування/термінальні) не відновлюються з контрольної точки.
        var notResumable = $"AgentRun {id}: стан {run.Status} не підлягає відновленню з контрольної точки " +
                           $"{checkpoint.CheckpointId} (для RUNNING/VERIFYING потрібна звірка після рестарту).";
        _log.Warn(LogSource, notResumable);
        return new AgentRecoveryResult
        {
            RunId = id, Outcome = AgentRecoveryOutcomes.NotResumable, RunStatus = run.Status,
            Reason = "run_status:" + run.Status, Checkpoint = checkpoint, Message = notResumable
        };
    }

    public AgentRollbackResult AssessRollback(string attemptId) => Verification.AssessRollback(attemptId);

    public AgentRollbackResult RollbackAttempt(string attemptId, string actor = "user", string? reason = null) =>
        Verification.RollbackAttempt(attemptId, actor, reason);

    public IReadOnlyList<AgentRollbackResult> ListRollbacks(string runId) => Verification.ListRollbacks(runId);

    // ==================== Wave 3: інтеграція VERIFY у цикл Wave 2 ====================

    /// <summary>
    /// Успішний результат інструмента в межах кроку: RUNNING → VERIFYING → (VERIFIED / UNVERIFIED → наступний крок
    /// або COMPLETED | VERIFICATION_FAILED → FAILED | неоднозначна перевірка → RECONCILIATION_REQUIRED).
    /// </summary>
    private AgentLoopResult ApplyVerifiedStepSuccess(string runId, TaskPlan plan, TaskPlanStep step,
        AgentStepAttempt attempt, string key, ToolResult tool)
    {
        var current = GetRun(runId) ?? throw RunNotFound(runId);
        if (current.Status == AgentRunStatuses.Running)
            TransitionRun(runId, AgentRunStatuses.Verifying);

        var verification = Verification.VerifyStep(attempt, step, tool);
        var status = tool.Status;

        // 1. Перевірка підтверджена або машинно неможлива (UNVERIFIED без неоднозначності): крок завершено.
        if (verification.Outcome == AgentVerificationOutcomes.Verified ||
            (verification.Outcome == AgentVerificationOutcomes.Unverified && !AgentVerificationService.IsIndeterminate(verification)))
        {
            var okAttempt = UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Succeeded, null, tool.RequestId);
            var after = TaskPlanner!.GetPlan(plan.Id);
            var completedPlan = after.Status == PlanStatuses.Completed;
            var updatedRun = completedPlan
                ? TransitionRun(runId, AgentRunStatuses.Completed, AgentStopReasons.PlanCompleted)
                : TransitionRun(runId, AgentRunStatuses.Running);
            SafeVerificationCheckpoint(runId, verification.Outcome == AgentVerificationOutcomes.Verified
                ? "step_verified:" + step.Id : "step_unverified:" + step.Id);
            var outcome = completedPlan ? AgentLoopOutcomes.Completed : AgentLoopOutcomes.StepCompleted;
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name, Outcome = outcome,
                AttemptId = okAttempt.AttemptId, IdempotencyKey = key, ToolRequestId = tool.RequestId,
                ToolStatus = status, Executed = true, VerificationOutcome = verification.Outcome,
                VerificationReason = verification.ReasonCode, VerificationId = verification.VerificationId,
                Message = tool.Message
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = updatedRun.Status, Outcome = outcome,
                Reason = completedPlan ? AgentStopReasons.PlanCompleted : null, PlanId = plan.Id, StepId = step.Id,
                StepsExecuted = 1, Steps = new[] { item }, VerificationOutcome = verification.Outcome,
                VerificationReason = verification.ReasonCode, VerificationId = verification.VerificationId,
                Message = tool.Message
            };
        }

        // 2. Неоднозначний стан (часткові зміни / помилка перевірки): звірка, без автопродовження.
        if (AgentVerificationService.IsIndeterminate(verification))
        {
            var unknownAttempt = UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.UnknownOutcome,
                AgentVerificationCodes.VerificationIndeterminate, tool.RequestId);
            var reason = AgentStopReasons.VerificationIndeterminatePrefix + verification.ReasonCode;
            var recRun = TransitionRun(runId, AgentRunStatuses.ReconciliationRequired, reason);
            SafeVerificationCheckpoint(runId, "verification_indeterminate:" + step.Id);
            var item = new AgentStepLoopResult
            {
                StepId = step.Id, StepNumber = step.Number, StepName = step.Name,
                Outcome = AgentLoopOutcomes.ReconciliationRequired, AttemptId = unknownAttempt.AttemptId,
                IdempotencyKey = key, ToolRequestId = tool.RequestId, ToolStatus = status,
                ErrorCode = AgentVerificationCodes.VerificationIndeterminate, Executed = true,
                VerificationOutcome = verification.Outcome, VerificationReason = verification.ReasonCode,
                VerificationId = verification.VerificationId, Message = verification.Details
            };
            return new AgentLoopResult
            {
                RunId = runId, RunStatus = recRun.Status, Outcome = AgentLoopOutcomes.ReconciliationRequired,
                Reason = recRun.StopReason ?? reason, PlanId = plan.Id, StepId = step.Id, StepsExecuted = 1,
                Steps = new[] { item }, VerificationOutcome = verification.Outcome,
                VerificationReason = verification.ReasonCode, VerificationId = verification.VerificationId,
                Message = verification.Details
            };
        }

        // 3. Перевірка виконана й показала, що очікуваний результат відсутній/не збігається: FAILED.
        var failedAttempt = UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Failed,
            AgentVerificationCodes.VerificationFailed, tool.RequestId);
        TryReopenAfterVerificationFailure(attempt, plan.Id, step.Id);
        var failedReason = AgentStopReasons.VerificationFailedPrefix + verification.ReasonCode;
        var failedRun = TransitionRun(runId, AgentRunStatuses.Failed, failedReason);
        SafeVerificationCheckpoint(runId, "verification_failed:" + step.Id);
        var failedItem = new AgentStepLoopResult
        {
            StepId = step.Id, StepNumber = step.Number, StepName = step.Name, Outcome = AgentLoopOutcomes.Failed,
            AttemptId = failedAttempt.AttemptId, IdempotencyKey = key, ToolRequestId = tool.RequestId,
            ToolStatus = status, ErrorCode = AgentVerificationCodes.VerificationFailed, Executed = true,
            VerificationOutcome = verification.Outcome, VerificationReason = verification.ReasonCode,
            VerificationId = verification.VerificationId, Message = verification.Details
        };
        return new AgentLoopResult
        {
            RunId = runId, RunStatus = failedRun.Status, Outcome = AgentLoopOutcomes.Failed,
            Reason = failedRun.StopReason ?? failedReason, PlanId = plan.Id, StepId = step.Id, StepsExecuted = 1,
            Steps = new[] { failedItem }, VerificationOutcome = verification.Outcome,
            VerificationReason = verification.ReasonCode, VerificationId = verification.VerificationId,
            Message = verification.Details
        };
    }

    /// <summary>
    /// Успішне завершення кроку після підтвердження рівня B (WAITING_APPROVAL → RUNNING → VERIFYING → ...):
    /// той самий контракт перевірки, що й для синхронного успіху, але без AgentLoopResult (подія Tool Broker).
    /// </summary>
    private void ApplyVerifiedApprovalSuccess(AgentRun run, AgentStepAttempt attempt, ToolResult result)
    {
        var runId = run.RunId;
        var current = GetRun(runId) ?? run;
        if (current.Status == AgentRunStatuses.WaitingApproval)
            current = TransitionRun(runId, AgentRunStatuses.Running);
        if (current.Status == AgentRunStatuses.Running)
            current = TransitionRun(runId, AgentRunStatuses.Verifying);

        TaskPlan? plan = null;
        if (!string.IsNullOrWhiteSpace(attempt.PlanId) && TaskPlanner is not null)
        {
            try { plan = TaskPlanner.GetPlan(attempt.PlanId!); } catch (NomadException) { plan = null; }
        }
        var step = plan?.Steps.FirstOrDefault(s => s.Id == attempt.StepId)
                   ?? new TaskPlanStep { Id = attempt.StepId ?? "", PlanId = attempt.PlanId ?? "" };

        var verification = Verification.VerifyStep(attempt, step, result);

        if (verification.Outcome == AgentVerificationOutcomes.Verified ||
            (verification.Outcome == AgentVerificationOutcomes.Unverified && !AgentVerificationService.IsIndeterminate(verification)))
        {
            UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Succeeded, null, result.RequestId);
            var after = plan is not null ? TaskPlanner!.GetPlan(plan.Id) : null;
            if (after is not null && after.Status == PlanStatuses.Completed)
                TransitionRun(runId, AgentRunStatuses.Completed, AgentStopReasons.PlanCompleted);
            else
                TransitionRun(runId, AgentRunStatuses.Running);
            SafeVerificationCheckpoint(runId, verification.Outcome == AgentVerificationOutcomes.Verified
                ? "step_verified:" + (attempt.StepId ?? "") : "step_unverified:" + (attempt.StepId ?? ""));
            return;
        }

        if (AgentVerificationService.IsIndeterminate(verification))
        {
            UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.UnknownOutcome,
                AgentVerificationCodes.VerificationIndeterminate, result.RequestId);
            TransitionRun(runId, AgentRunStatuses.ReconciliationRequired,
                AgentStopReasons.VerificationIndeterminatePrefix + verification.ReasonCode);
            SafeVerificationCheckpoint(runId, "verification_indeterminate:" + (attempt.StepId ?? ""));
            return;
        }

        UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Failed,
            AgentVerificationCodes.VerificationFailed, result.RequestId);
        TryReopenAfterVerificationFailure(attempt, attempt.PlanId ?? "", attempt.StepId ?? "");
        TransitionRun(runId, AgentRunStatuses.Failed,
            AgentStopReasons.VerificationFailedPrefix + verification.ReasonCode);
        SafeVerificationCheckpoint(runId, "verification_failed:" + (attempt.StepId ?? ""));
    }

    private void TryReopenAfterVerificationFailure(AgentStepAttempt attempt, string planId, string stepId)
    {
        if (TaskPlanner is null || string.IsNullOrWhiteSpace(planId) || string.IsNullOrWhiteSpace(stepId)) return;
        try
        {
            var plan = TaskPlanner.GetPlan(planId);
            var step = plan.Steps.FirstOrDefault(s => s.Id == stepId);
            if (step is null || step.Status != PlanStepStatuses.Completed) return;
            if (plan.Status == PlanStatuses.Completed)
            {
                _log.Warn(LogSource, $"AgentRun {attempt.RunId}: перевірка кроку {stepId} не пройдена, але план {planId} " +
                                     "уже в статусі COMPLETED — повторно відкрити крок неможливо без зміни контракту Task Planner.");
                return;
            }
            TaskPlanner.ReopenStep(planId, stepId, LoopActor);
        }
        catch (NomadException ex)
        {
            _log.Warn(LogSource, $"AgentRun {attempt.RunId}: не вдалося повторно відкрити крок {stepId} після " +
                                 $"VERIFICATION_FAILED: {ex.Error.Message}");
        }
    }

    private void SafeVerificationCheckpoint(string runId, string note)
    {
        try
        {
            Verification.CreateCheckpoint(runId, note);
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"AgentRun {runId}: не вдалося зберегти контрольну точку ({note}): {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void RecordRecoveryEvent(string runId, string checkpointId, string outcome, string message)
    {
        try
        {
            _database.RecordSystemEvent("agent_recovery", LogSource, message, new Dictionary<string, string>
            {
                ["runId"] = runId, ["checkpointId"] = checkpointId, ["outcome"] = outcome
            });
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Не вдалося записати подію відновлення в system_events: {ex.Message}");
        }
    }
}
