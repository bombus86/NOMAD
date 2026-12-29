using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nomad.Chat.Tools;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Chat.Agent;

// ==================== NOMAD AI AGENT ENGINE — WAVE 3 (VERIFICATION & RECOVERY) ====================
// Вузький сервіс перевірки результатів (VERIFY), контрольних точок (checkpoints) і безпечних відкатів.
// Не створює другий Orchestrator / ToolBroker / LLM Runtime / RBAC: використовує наявні TaskPlannerService,
// ToolBrokerService, ToolWorkspace, кошик NOMAD (tool_trash / filesystem.restore) і спільну SQLite (v11, адитивно).
// «Інструмент повернув успіх» ≠ «критерій підтверджено»: VERIFIED виставляється лише за конкретною перевіркою,
// інакше чесно фіксується UNVERIFIED із причиною або VERIFICATION_FAILED.

public sealed class AgentVerificationService
{
    public const string LogSource = "agent";
    public const string SystemEventVerification = "agent_verification";
    public const string SystemEventCheckpoint = "agent_checkpoint";
    public const string SystemEventRollback = "agent_rollback";

    private const string VerificationColumns =
        "id, run_id, plan_id, step_id, attempt_id, tool_id, tool_request_id, outcome, reason_code, details, evidence, verified_at, created_at";

    private const string CheckpointColumns =
        "id, run_id, plan_id, step_id, attempt_id, run_status, plan_status, steps_used, tool_retries_used, llm_replans_used, " +
        "max_tool_retries, max_llm_replans, max_steps_per_run, max_duration_seconds, last_verified_step_id, checkpoint_hash, note, created_at";

    private const string RollbackColumns =
        "id, run_id, attempt_id, plan_id, step_id, tool_id, status, reason, details, restore_reference, created_at";

    private readonly NomadDatabase _database;
    private readonly INomadLog _log;
    private readonly ToolBrokerService? _broker;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _writeLock;

    public AgentVerificationService(NomadDatabase database, INomadLog log, TaskPlannerService? taskPlanner = null,
        ToolBrokerService? toolBroker = null, Func<DateTimeOffset>? clock = null, object? writeLock = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _broker = toolBroker;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _writeLock = writeLock ?? new object();
    }

    // ==================== 3.1. Перевірка результатів (VERIFY) ====================

    /// <summary>
    /// Перевіряє критерій кроку за фактичним результатом інструмента й зберігає вердикт:
    /// VERIFIED (артефакт/вміст підтверджено), UNVERIFIED (перевірити машинно неможливо — причина фіксується),
    /// VERIFICATION_FAILED (перевірка виконана й критерій не виконано). Ніколи не вигадує VERIFIED.
    /// </summary>
    public AgentStepVerification VerifyStep(AgentStepAttempt attempt, TaskPlanStep step, ToolResult toolResult)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(toolResult);

        var check = Evaluate(attempt, step, toolResult);
        var now = Now();
        var verification = new AgentStepVerification
        {
            VerificationId = NewId("ver_"),
            RunId = attempt.RunId,
            PlanId = attempt.PlanId,
            StepId = attempt.StepId,
            AttemptId = attempt.AttemptId,
            ToolId = toolResult.ToolId,
            ToolRequestId = Clean(toolResult.RequestId),
            Outcome = check.Outcome,
            ReasonCode = check.ReasonCode,
            Details = Truncate(check.Details, 1000),
            Evidence = Truncate(check.Evidence, 4000),
            VerifiedAt = now,
            CreatedAt = now
        };

        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using (var cmd = cn.CreateCommand())
            {
                cmd.CommandText =
                    "INSERT INTO agent_verifications(id, run_id, plan_id, step_id, attempt_id, tool_id, tool_request_id, " +
                    "outcome, reason_code, details, evidence, verified_at, created_at) VALUES " +
                    "($id, $run, $plan, $step, $attempt, $tool, $request, $outcome, $reason, $details, $evidence, $verified, $created);";
                cmd.Parameters.AddWithValue("$id", verification.VerificationId);
                cmd.Parameters.AddWithValue("$run", verification.RunId);
                cmd.Parameters.AddWithValue("$plan", (object?)verification.PlanId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$step", (object?)verification.StepId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$attempt", verification.AttemptId);
                cmd.Parameters.AddWithValue("$tool", (object?)verification.ToolId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$request", (object?)verification.ToolRequestId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$outcome", verification.Outcome);
                cmd.Parameters.AddWithValue("$reason", verification.ReasonCode);
                cmd.Parameters.AddWithValue("$details", verification.Details);
                cmd.Parameters.AddWithValue("$evidence", verification.Evidence);
                cmd.Parameters.AddWithValue("$verified", verification.VerifiedAt);
                cmd.Parameters.AddWithValue("$created", verification.CreatedAt);
                cmd.ExecuteNonQuery();
            }
        }

        var message = $"VERIFY AgentRun {attempt.RunId}, спроба {attempt.AttemptId}, інструмент {toolResult.ToolId ?? "-"}: " +
                      $"{verification.Outcome} ({verification.ReasonCode}). {verification.Details}";
        _log.Info(LogSource, message);
        RecordEvent(SystemEventVerification, message, new Dictionary<string, string>
        {
            ["runId"] = attempt.RunId,
            ["attemptId"] = attempt.AttemptId,
            ["stepId"] = attempt.StepId ?? "",
            ["toolId"] = toolResult.ToolId ?? "",
            ["outcome"] = verification.Outcome,
            ["reason"] = verification.ReasonCode,
            ["verificationId"] = verification.VerificationId
        });
        return verification;
    }

    /// <summary>true — стан неоднозначний (часткові зміни або помилка перевірки): потрібна звірка, а не продовження.</summary>
    public static bool IsIndeterminate(AgentStepVerification verification) =>
        verification.Outcome == AgentVerificationOutcomes.Unverified &&
        verification.ReasonCode is AgentVerificationReasons.PartialChangesIndeterminate or AgentVerificationReasons.CheckError;

    public AgentStepVerification? GetVerification(string verificationId)
    {
        var id = Clean(verificationId);
        if (id is null) return null;
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {VerificationColumns} FROM agent_verifications WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadVerification(r) : null;
    }

    public IReadOnlyList<AgentStepVerification> ListVerifications(string runId)
    {
        var id = Clean(runId);
        var list = new List<AgentStepVerification>();
        if (id is null) return list;
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {VerificationColumns} FROM agent_verifications WHERE run_id = $run ORDER BY verified_at ASC, rowid ASC;";
        cmd.Parameters.AddWithValue("$run", id);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadVerification(r));
        return list;
    }

    private sealed record CheckResult(string Outcome, string ReasonCode, string Details, string Evidence);

    private CheckResult Evaluate(AgentStepAttempt attempt, TaskPlanStep step, ToolResult tool)
    {
        var toolId = (tool.ToolId ?? "").Trim().ToLowerInvariant();
        if (tool.PartialChanges)
            return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.PartialChangesIndeterminate,
                "Інструмент повідомив про часткові зміни: стан побічних ефектів неоднозначний.",
                new JsonObject { ["partialChanges"] = true }.ToJsonString());

        if (toolId is not ("filesystem.write_text" or "filesystem.mkdir" or "filesystem.copy" or "filesystem.trash" or "filesystem.restore"))
            return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.NoCheckAvailable,
                $"Для інструмента '{toolId}' немає машинно перевіряємого контракту артефакту: успіх інструмента не є підтвердженням критерію.",
                new JsonObject { ["toolId"] = toolId }.ToJsonString());

        var ws = _broker?.Workspace;
        if (ws is null)
            return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.NoCheckAvailable,
                "Tool Broker не підключено: перевірка артефакту в робочій області неможлива.",
                new JsonObject { ["toolId"] = toolId }.ToJsonString());

        try
        {
            var data = tool.Data as JsonObject;
            if (data is null)
                return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.ArtifactReferenceMissing,
                    "Результат інструмента не містить даних для перевірки.", "{}");
            if (Bool(data, "dryRun") == true)
                return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.DryRunNoEffect,
                    "Результат є попереднім переглядом (dryRun) без змін стану.",
                    new JsonObject { ["dryRun"] = true }.ToJsonString());
            return toolId switch
            {
                "filesystem.write_text" => CheckWriteText(ws, step, data),
                "filesystem.mkdir" => CheckMkdir(ws, data),
                "filesystem.copy" => CheckCopy(ws, data),
                "filesystem.trash" => CheckTrash(ws, data),
                "filesystem.restore" => CheckRestore(ws, data),
                _ => new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.NoCheckAvailable, "", "{}")
            };
        }
        catch (Exception ex)
        {
            return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.CheckError,
                $"Помилка під час перевірки: {ex.GetType().Name}: {ex.Message}",
                new JsonObject { ["error"] = ex.GetType().Name }.ToJsonString());
        }
    }

    private static CheckResult CheckWriteText(ToolWorkspace ws, TaskPlanStep step, JsonObject data)
    {
        var rel = Str(data, "path");
        if (string.IsNullOrWhiteSpace(rel))
            return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.ArtifactReferenceMissing,
                "Результат не містить шляху створеного файла.", "{}");
        if (!ws.TryResolve(rel, out var full, out var error))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactPathNotAllowed,
                error, new JsonObject { ["path"] = rel }.ToJsonString());
        if (!File.Exists(full))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactMissing,
                $"Очікуваний файл відсутній: {rel}.", new JsonObject { ["path"] = rel, ["exists"] = false }.ToJsonString());

        var length = new FileInfo(full).Length;
        var expectedBytes = Long(data, "bytes");
        if (expectedBytes.HasValue && length != expectedBytes.Value)
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactSizeMismatch,
                $"Розмір файла {rel}: {length} байт, очікувалося {expectedBytes.Value} байт.",
                new JsonObject { ["path"] = rel, ["bytes"] = length, ["expectedBytes"] = expectedBytes.Value }.ToJsonString());

        var content = step.Parameters is JsonObject parameters ? Str(parameters, "content") : null;
        if (content is not null)
        {
            var expected = Encoding.UTF8.GetBytes(content);
            var actual = File.ReadAllBytes(full);
            if (!actual.AsSpan().SequenceEqual(expected))
                return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactContentMismatch,
                    $"Вміст файла {rel} не збігається з очікуваним.",
                    new JsonObject { ["path"] = rel, ["actualBytes"] = actual.Length, ["expectedBytes"] = expected.Length }.ToJsonString());
            return new CheckResult(AgentVerificationOutcomes.Verified, AgentVerificationReasons.ContentVerified,
                $"Файл {rel} існує ({length} байт), вміст збігається з очікуваним.",
                new JsonObject { ["path"] = rel, ["bytes"] = length, ["sha256"] = Sha256Hex(actual) }.ToJsonString());
        }
        return new CheckResult(AgentVerificationOutcomes.Verified, AgentVerificationReasons.ArtifactVerified,
            $"Файл {rel} існує ({length} байт).",
            new JsonObject { ["path"] = rel, ["bytes"] = length }.ToJsonString());
    }

    private static CheckResult CheckMkdir(ToolWorkspace ws, JsonObject data)
    {
        var rel = Str(data, "path");
        if (string.IsNullOrWhiteSpace(rel))
            return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.ArtifactReferenceMissing,
                "Результат не містить шляху створеної папки.", "{}");
        if (!ws.TryResolve(rel, out var full, out var error))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactPathNotAllowed,
                error, new JsonObject { ["path"] = rel }.ToJsonString());
        if (!Directory.Exists(full))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactMissing,
                $"Очікувана папка відсутня: {rel}.", new JsonObject { ["path"] = rel, ["exists"] = false }.ToJsonString());
        return new CheckResult(AgentVerificationOutcomes.Verified, AgentVerificationReasons.ArtifactVerified,
            $"Папка {rel} існує.", new JsonObject { ["path"] = rel, ["exists"] = true }.ToJsonString());
    }

    private static CheckResult CheckCopy(ToolWorkspace ws, JsonObject data)
    {
        var rel = Str(data, "destination");
        if (string.IsNullOrWhiteSpace(rel))
            return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.ArtifactReferenceMissing,
                "Результат не містить шляху призначення копії.", "{}");
        if (!ws.TryResolve(rel, out var full, out var error))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactPathNotAllowed,
                error, new JsonObject { ["path"] = rel }.ToJsonString());
        var isDirectory = string.Equals(Str(data, "type"), "directory", StringComparison.OrdinalIgnoreCase);
        var exists = isDirectory ? Directory.Exists(full) : File.Exists(full);
        if (!exists)
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactMissing,
                $"Копія відсутня: {rel}.", new JsonObject { ["path"] = rel, ["exists"] = false }.ToJsonString());
        var copiedBytes = Long(data, "copiedBytes");
        if (!isDirectory && copiedBytes.HasValue)
        {
            var length = new FileInfo(full).Length;
            if (length != copiedBytes.Value)
                return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactSizeMismatch,
                    $"Розмір копії {rel}: {length} байт, очікувалося {copiedBytes.Value} байт.",
                    new JsonObject { ["path"] = rel, ["bytes"] = length, ["expectedBytes"] = copiedBytes.Value }.ToJsonString());
            return new CheckResult(AgentVerificationOutcomes.Verified, AgentVerificationReasons.ArtifactVerified,
                $"Копія {rel} існує ({length} байт).",
                new JsonObject { ["path"] = rel, ["bytes"] = length }.ToJsonString());
        }
        return new CheckResult(AgentVerificationOutcomes.Verified, AgentVerificationReasons.ArtifactVerified,
            $"Копія {rel} існує.", new JsonObject { ["path"] = rel, ["exists"] = true }.ToJsonString());
    }

    private CheckResult CheckTrash(ToolWorkspace ws, JsonObject data)
    {
        var rel = Str(data, "originalPath");
        var trashId = Str(data, "trashId");
        if (string.IsNullOrWhiteSpace(rel) || string.IsNullOrWhiteSpace(trashId))
            return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.ArtifactReferenceMissing,
                "Результат не містить originalPath/trashId.", "{}");
        if (ws.TryResolve(rel, out var full, out _) && (File.Exists(full) || Directory.Exists(full)))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.OriginalStillPresent,
                $"Об'єкт усе ще на оригінальному шляху: {rel}.", new JsonObject { ["path"] = rel, ["trashId"] = trashId }.ToJsonString());
        var record = FindTrashRecord(trashId);
        if (record is null || !string.Equals(record.Value.State, "TRASHED", StringComparison.OrdinalIgnoreCase))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.TrashRecordMissing,
                $"Запис кошика відсутній або не в стані TRASHED: {trashId}.",
                new JsonObject { ["trashId"] = trashId, ["state"] = record?.State ?? "" }.ToJsonString());
        var stored = StoredTrashPath(ws, record.Value.StoredPath);
        if (!File.Exists(stored) && !Directory.Exists(stored))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.TrashObjectMissing,
                $"Об'єкт у кошику відсутній: {record.Value.StoredPath}.", new JsonObject { ["trashId"] = trashId }.ToJsonString());
        return new CheckResult(AgentVerificationOutcomes.Verified, AgentVerificationReasons.ArtifactVerified,
            $"Об'єкт {rel} переміщено в кошик NOMAD (trashId {trashId}).",
            new JsonObject { ["trashId"] = trashId, ["originalPath"] = rel, ["state"] = "TRASHED" }.ToJsonString());
    }

    private CheckResult CheckRestore(ToolWorkspace ws, JsonObject data)
    {
        var rel = Str(data, "restoredPath") ?? Str(data, "originalPath");
        var trashId = Str(data, "trashId");
        if (string.IsNullOrWhiteSpace(rel))
            return new CheckResult(AgentVerificationOutcomes.Unverified, AgentVerificationReasons.ArtifactReferenceMissing,
                "Результат не містить restoredPath.", "{}");
        if (!ws.TryResolve(rel, out var full, out var error))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.ArtifactPathNotAllowed,
                error, new JsonObject { ["path"] = rel }.ToJsonString());
        if (!File.Exists(full) && !Directory.Exists(full))
            return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.RestoreMissing,
                $"Відновлений об'єкт відсутній: {rel}.", new JsonObject { ["path"] = rel }.ToJsonString());
        if (!string.IsNullOrWhiteSpace(trashId))
        {
            var record = FindTrashRecord(trashId!);
            if (record is not null && string.Equals(record.Value.State, "TRASHED", StringComparison.OrdinalIgnoreCase))
                return new CheckResult(AgentVerificationOutcomes.VerificationFailed, AgentVerificationReasons.TrashNotRestored,
                    $"Запис кошика {trashId} досі в стані TRASHED: відновлення не підтверджено.",
                    new JsonObject { ["path"] = rel, ["trashId"] = trashId, ["state"] = "TRASHED" }.ToJsonString());
        }
        return new CheckResult(AgentVerificationOutcomes.Verified, AgentVerificationReasons.ArtifactVerified,
            $"Об'єкт {rel} відновлено з кошика NOMAD.",
            new JsonObject { ["path"] = rel, ["restored"] = true, ["trashId"] = trashId ?? "" }.ToJsonString());
    }

    // ==================== 3.2. Контрольні точки (checkpoints) ====================

    /// <summary>
    /// Створює компактну контрольну точку стану запуску (план, крок, спроба, стан, бюджети, LastVerifiedStepId),
    /// зберігає її в agent_checkpoints і журналює в INomadLog та system_events.
    /// </summary>
    public AgentCheckpoint CreateCheckpoint(string runId, string? note = null, string? stepId = null, string? attemptId = null)
    {
        var id = Clean(runId) ?? throw InvalidInput("RunId є обов'язковим для контрольної точки.");
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            RunSnapshot snapshot;
            using (var cmd = cn.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT status, active_plan_id, steps_used, tool_retries_used, llm_replans_used, " +
                    "max_tool_retries, max_llm_replans, max_steps_per_run, max_duration_seconds FROM agent_runs WHERE id = $id LIMIT 1;";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) throw RunNotFound(id);
                snapshot = new RunSnapshot(
                    r.GetString(0),
                    r.IsDBNull(1) ? null : r.GetString(1),
                    r.GetInt32(2), r.GetInt32(3), r.GetInt32(4),
                    r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt32(8));
            }

            string? planStatus = null;
            if (snapshot.PlanId is not null)
            {
                using var cmd = cn.CreateCommand();
                cmd.CommandText = "SELECT status FROM task_plans WHERE id = $plan LIMIT 1;";
                cmd.Parameters.AddWithValue("$plan", snapshot.PlanId);
                var value = cmd.ExecuteScalar();
                planStatus = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            var step = Clean(stepId);
            var attempt = Clean(attemptId);
            if (step is null || attempt is null)
            {
                using var cmd = cn.CreateCommand();
                cmd.CommandText = "SELECT id, step_id FROM agent_step_attempts WHERE run_id = $run ORDER BY started_at DESC, rowid DESC LIMIT 1;";
                cmd.Parameters.AddWithValue("$run", id);
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    attempt ??= r.IsDBNull(0) ? null : r.GetString(0);
                    step ??= r.IsDBNull(1) ? null : r.GetString(1);
                }
            }

            string? lastVerified = null;
            using (var cmd = cn.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT step_id FROM agent_verifications WHERE run_id = $run AND outcome = $verified AND step_id IS NOT NULL " +
                    "ORDER BY verified_at DESC, rowid DESC LIMIT 1;";
                cmd.Parameters.AddWithValue("$run", id);
                cmd.Parameters.AddWithValue("$verified", AgentVerificationOutcomes.Verified);
                var value = cmd.ExecuteScalar();
                lastVerified = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            var checkpointId = NewId("chk_");
            var createdAt = Now();
            var hash = ComputeCheckpointHash(checkpointId, id, snapshot.PlanId, step, attempt, snapshot.Status, planStatus,
                snapshot.StepsUsed, snapshot.ToolRetriesUsed, snapshot.LlmReplansUsed, snapshot.MaxToolRetries, snapshot.MaxLlmReplans,
                snapshot.MaxStepsPerRun, snapshot.MaxDurationSeconds, lastVerified, createdAt);
            var checkpoint = new AgentCheckpoint
            {
                CheckpointId = checkpointId,
                RunId = id,
                PlanId = snapshot.PlanId,
                StepId = step,
                AttemptId = attempt,
                RunStatus = snapshot.Status,
                PlanStatus = planStatus,
                StepsUsed = snapshot.StepsUsed,
                ToolRetriesUsed = snapshot.ToolRetriesUsed,
                LlmReplansUsed = snapshot.LlmReplansUsed,
                MaxToolRetries = snapshot.MaxToolRetries,
                MaxLlmReplans = snapshot.MaxLlmReplans,
                MaxStepsPerRun = snapshot.MaxStepsPerRun,
                MaxDurationSeconds = snapshot.MaxDurationSeconds,
                LastVerifiedStepId = lastVerified,
                CheckpointHash = hash,
                Note = Truncate(Clean(note) ?? "", 200),
                CreatedAt = createdAt
            };

            using (var cmd = cn.CreateCommand())
            {
                cmd.CommandText =
                    "INSERT INTO agent_checkpoints(id, run_id, plan_id, step_id, attempt_id, run_status, plan_status, steps_used, " +
                    "tool_retries_used, llm_replans_used, max_tool_retries, max_llm_replans, max_steps_per_run, max_duration_seconds, " +
                    "last_verified_step_id, checkpoint_hash, note, created_at) VALUES " +
                    "($id, $run, $plan, $step, $attempt, $runStatus, $planStatus, $steps, $retries, $replans, $maxRetries, $maxReplans, " +
                    "$maxSteps, $maxDuration, $lastVerified, $hash, $note, $created);";
                cmd.Parameters.AddWithValue("$id", checkpoint.CheckpointId);
                cmd.Parameters.AddWithValue("$run", checkpoint.RunId);
                cmd.Parameters.AddWithValue("$plan", (object?)checkpoint.PlanId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$step", (object?)checkpoint.StepId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$attempt", (object?)checkpoint.AttemptId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$runStatus", checkpoint.RunStatus);
                cmd.Parameters.AddWithValue("$planStatus", (object?)checkpoint.PlanStatus ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$steps", checkpoint.StepsUsed);
                cmd.Parameters.AddWithValue("$retries", checkpoint.ToolRetriesUsed);
                cmd.Parameters.AddWithValue("$replans", checkpoint.LlmReplansUsed);
                cmd.Parameters.AddWithValue("$maxRetries", checkpoint.MaxToolRetries);
                cmd.Parameters.AddWithValue("$maxReplans", checkpoint.MaxLlmReplans);
                cmd.Parameters.AddWithValue("$maxSteps", checkpoint.MaxStepsPerRun);
                cmd.Parameters.AddWithValue("$maxDuration", checkpoint.MaxDurationSeconds);
                cmd.Parameters.AddWithValue("$lastVerified", (object?)checkpoint.LastVerifiedStepId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$hash", checkpoint.CheckpointHash);
                cmd.Parameters.AddWithValue("$note", checkpoint.Note);
                cmd.Parameters.AddWithValue("$created", checkpoint.CreatedAt);
                cmd.ExecuteNonQuery();
            }

            var message = $"Checkpoint {checkpoint.CheckpointId}: AgentRun {checkpoint.RunId} → {checkpoint.RunStatus}" +
                          (checkpoint.PlanStatus is null ? "" : $", план {checkpoint.PlanStatus}") +
                          $", кроків {checkpoint.StepsUsed}/{checkpoint.MaxStepsPerRun}, lastVerified={checkpoint.LastVerifiedStepId ?? "-"}" +
                          (checkpoint.Note.Length == 0 ? "." : $" ({checkpoint.Note}).");
            _log.Info(LogSource, message);
            RecordEvent(SystemEventCheckpoint, message, new Dictionary<string, string>
            {
                ["runId"] = checkpoint.RunId,
                ["checkpointId"] = checkpoint.CheckpointId,
                ["runStatus"] = checkpoint.RunStatus,
                ["planStatus"] = checkpoint.PlanStatus ?? "",
                ["lastVerifiedStepId"] = checkpoint.LastVerifiedStepId ?? "",
                ["hash"] = checkpoint.CheckpointHash
            });
            return checkpoint;
        }
    }

    private sealed record RunSnapshot(string Status, string? PlanId, int StepsUsed, int ToolRetriesUsed, int LlmReplansUsed,
        int MaxToolRetries, int MaxLlmReplans, int MaxStepsPerRun, int MaxDurationSeconds);

    /// <summary>
    /// Повертає останню валідну контрольну точку запуску (новіші першими). Запис із незбіжним CheckpointHash
    /// вважається пошкодженим і пропускається; якщо валідних немає — null.
    /// </summary>
    public AgentCheckpoint? GetLatestValidCheckpoint(string runId)
    {
        var id = Clean(runId);
        if (id is null) return null;
        foreach (var checkpoint in ListCheckpoints(id).Reverse())
        {
            if (IsCheckpointValid(checkpoint)) return checkpoint;
            _log.Warn(LogSource, $"Checkpoint {checkpoint.CheckpointId} (AgentRun {id}) не пройшов перевірку цілісності: " +
                                 "хеш не збігається — запис пропущено.");
        }
        return null;
    }

    public IReadOnlyList<AgentCheckpoint> ListCheckpoints(string runId)
    {
        var id = Clean(runId);
        var list = new List<AgentCheckpoint>();
        if (id is null) return list;
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {CheckpointColumns} FROM agent_checkpoints WHERE run_id = $run ORDER BY created_at ASC, rowid ASC;";
        cmd.Parameters.AddWithValue("$run", id);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadCheckpoint(r));
        return list;
    }

    /// <summary>Перевіряє цілісність контрольної точки: повторно обчислює SHA-256 і порівнює зі збереженим хешем.</summary>
    public static bool IsCheckpointValid(AgentCheckpoint checkpoint) =>
        string.Equals(checkpoint.CheckpointHash,
            ComputeCheckpointHash(checkpoint.CheckpointId, checkpoint.RunId, checkpoint.PlanId, checkpoint.StepId,
                checkpoint.AttemptId, checkpoint.RunStatus, checkpoint.PlanStatus, checkpoint.StepsUsed,
                checkpoint.ToolRetriesUsed, checkpoint.LlmReplansUsed, checkpoint.MaxToolRetries, checkpoint.MaxLlmReplans,
                checkpoint.MaxStepsPerRun, checkpoint.MaxDurationSeconds, checkpoint.LastVerifiedStepId, checkpoint.CreatedAt),
            StringComparison.Ordinal);

    internal static string ComputeCheckpointHash(string checkpointId, string runId, string? planId, string? stepId,
        string? attemptId, string runStatus, string? planStatus, int stepsUsed, int toolRetriesUsed, int llmReplansUsed,
        int maxToolRetries, int maxLlmReplans, int maxStepsPerRun, int maxDurationSeconds, string? lastVerifiedStepId,
        string createdAt)
    {
        var canonical = string.Join("|",
            checkpointId, runId, planId ?? "", stepId ?? "", attemptId ?? "", runStatus, planStatus ?? "",
            stepsUsed.ToString(CultureInfo.InvariantCulture),
            toolRetriesUsed.ToString(CultureInfo.InvariantCulture),
            llmReplansUsed.ToString(CultureInfo.InvariantCulture),
            maxToolRetries.ToString(CultureInfo.InvariantCulture),
            maxLlmReplans.ToString(CultureInfo.InvariantCulture),
            maxStepsPerRun.ToString(CultureInfo.InvariantCulture),
            maxDurationSeconds.ToString(CultureInfo.InvariantCulture),
            lastVerifiedStepId ?? "", createdAt);
        return Sha256Hex(Encoding.UTF8.GetBytes(canonical));
    }

    // ==================== 3.3. Безпечні відкати (rollback) ====================

    /// <summary>
    /// Оцінює, чи підтримується відкат спроби наявним безпечним механізмом, без виконання змін.
    /// Повертає ROLLBACK_SUPPORTED або NOT_SUPPORTED із причиною.
    /// </summary>
    public AgentRollbackResult AssessRollback(string attemptId)
    {
        var id = Clean(attemptId) ?? throw AttemptNotFound(attemptId);
        lock (_writeLock)
        {
            var attempt = LoadAttemptRow(id) ?? throw AttemptNotFound(attemptId);
            var existing = LoadLatestTerminalRollback(attempt.AttemptId);
            if (existing is not null) return existing;
            var plan = BuildRollbackPlan(attempt, out var toolId, out var reason, out var details);
            return new AgentRollbackResult
            {
                RollbackId = "",
                RunId = attempt.RunId,
                AttemptId = attempt.AttemptId,
                PlanId = attempt.PlanId,
                StepId = attempt.StepId,
                ToolId = toolId,
                Status = plan is null ? AgentRollbackStatuses.NotSupported : AgentRollbackStatuses.RollbackSupported,
                Reason = reason,
                Details = details,
                Message = plan is null
                    ? $"Відкат не підтримується: {details}"
                    : "Відкат підтримується наявним безпечним механізмом NOMAD (кошик NOMAD / filesystem.restore)."
            };
        }
    }

    /// <summary>
    /// Виконує безпечний відкат підтримуваної спроби (переміщення створеного артефакту в кошик NOMAD або
    /// відновлення переміщеного в кошик об'єкта). Для незворотних/зовнішніх дій чесно повертає NOT_SUPPORTED
    /// без імітації відкату. Результат зберігається в agent_rollbacks і журналюється.
    /// </summary>
    public AgentRollbackResult RollbackAttempt(string attemptId, string actor = "user", string? reason = null)
    {
        var id = Clean(attemptId) ?? throw AttemptNotFound(attemptId);
        lock (_writeLock)
        {
            var attempt = LoadAttemptRow(id) ?? throw AttemptNotFound(attemptId);
            // Anti-Loop: повторний виклик для тієї самої спроби повертає вже зафіксований результат.
            var existing = LoadLatestRollback(attempt.AttemptId, terminalOnly: true);
            if (existing is not null) return existing;

            var ws = _broker?.Workspace;
            var plan = BuildRollbackPlan(attempt, out var toolId, out var notSupportedReason, out var notSupportedDetails);
            string status;
            string rollbackReason;
            string details;
            string? restoreReference = null;

            if (plan is null || ws is null)
            {
                status = AgentRollbackStatuses.NotSupported;
                rollbackReason = ws is null ? "tool_broker_not_connected" : notSupportedReason;
                details = ws is null ? "Tool Broker не підключено: безпечний відкат неможливий." : notSupportedDetails;
            }
            else
            {
                try
                {
                    (status, rollbackReason, details, restoreReference) = ExecuteRollbackPlan(ws, attempt, plan);
                }
                catch (Exception ex)
                {
                    status = AgentRollbackStatuses.RollbackFailed;
                    rollbackReason = "rollback_exception";
                    details = $"{ex.GetType().Name}: {ex.Message}";
                }
            }

            var now = Now();
            var result = new AgentRollbackResult
            {
                RollbackId = NewId("rbk_"),
                RunId = attempt.RunId,
                AttemptId = attempt.AttemptId,
                PlanId = attempt.PlanId,
                StepId = attempt.StepId,
                ToolId = toolId,
                Status = status,
                Reason = rollbackReason,
                Details = Truncate(details, 1000),
                RestoreReference = restoreReference,
                CreatedAt = now,
                Message = BuildRollbackMessage(status, details, restoreReference)
            };

            using (var cn = _database.OpenConnection())
            using (var cmd = cn.CreateCommand())
            {
                cmd.CommandText =
                    "INSERT INTO agent_rollbacks(id, run_id, attempt_id, plan_id, step_id, tool_id, status, reason, details, restore_reference, created_at) " +
                    "VALUES ($id, $run, $attempt, $plan, $step, $tool, $status, $reason, $details, $restore, $created);";
                cmd.Parameters.AddWithValue("$id", result.RollbackId);
                cmd.Parameters.AddWithValue("$run", result.RunId);
                cmd.Parameters.AddWithValue("$attempt", result.AttemptId);
                cmd.Parameters.AddWithValue("$plan", (object?)result.PlanId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$step", (object?)result.StepId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$tool", (object?)result.ToolId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$status", result.Status);
                cmd.Parameters.AddWithValue("$reason", result.Reason);
                cmd.Parameters.AddWithValue("$details", result.Details);
                cmd.Parameters.AddWithValue("$restore", (object?)result.RestoreReference ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$created", result.CreatedAt);
                cmd.ExecuteNonQuery();
            }

            var message = $"Rollback {result.RollbackId}: AgentRun {result.RunId}, спроба {result.AttemptId}, інструмент {result.ToolId ?? "-"} → " +
                          $"{result.Status} ({result.Reason}, актор {Clean(actor) ?? "user"}{(Clean(reason) is null ? "" : $", причина: {Clean(reason)}")}). {result.Details}";
            _log.Info(LogSource, message);
            RecordEvent(SystemEventRollback, message, new Dictionary<string, string>
            {
                ["runId"] = result.RunId,
                ["attemptId"] = result.AttemptId,
                ["rollbackId"] = result.RollbackId,
                ["toolId"] = result.ToolId ?? "",
                ["status"] = result.Status,
                ["reason"] = result.Reason,
                ["restoreReference"] = result.RestoreReference ?? ""
            });
            return result;
        }
    }

    public IReadOnlyList<AgentRollbackResult> ListRollbacks(string runId)
    {
        var id = Clean(runId);
        var list = new List<AgentRollbackResult>();
        if (id is null) return list;
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {RollbackColumns} FROM agent_rollbacks WHERE run_id = $run ORDER BY created_at ASC, rowid ASC;";
        cmd.Parameters.AddWithValue("$run", id);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadRollback(r));
        return list;
    }

    private sealed record RollbackPlan(RollbackKind Kind, string FullPath, string RelativePath, long? ExpectedBytes,
        string? TrashId, string? OriginalPath, string? OriginalRoot, string? StoredPath);

    private enum RollbackKind { TrashArtifact, RestoreFromTrash }

    private AgentRollbackResult? LoadLatestTerminalRollback(string attemptId) =>
        LoadLatestRollback(attemptId, terminalOnly: false);

    private AgentRollbackResult? LoadLatestRollback(string attemptId, bool terminalOnly)
    {
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {RollbackColumns} FROM agent_rollbacks WHERE attempt_id = $attempt " +
                          "ORDER BY created_at DESC, rowid DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$attempt", attemptId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var result = ReadRollback(r);
        if (!terminalOnly) return result;
        return result.Status is AgentRollbackStatuses.RolledBack or AgentRollbackStatuses.Partial
            or AgentRollbackStatuses.RollbackFailed or AgentRollbackStatuses.NotSupported ? result : null;
    }

    private RollbackPlan? BuildRollbackPlan(AgentStepAttempt attempt, out string toolId, out string reason, out string details)
    {
        toolId = "";
        reason = "";
        details = "";
        if (attempt.Status != AgentStepAttemptStatuses.Succeeded)
        {
            reason = "attempt_not_succeeded";
            details = $"Відкат підтримується лише для успішно завершеної спроби (поточний статус: {attempt.Status}).";
            return null;
        }
        var request = LoadRequestForAttempt(attempt);
        if (request is null)
        {
            reason = "tool_request_not_found";
            details = "Не знайдено запис tool_requests для спроби: відкат неможливий.";
            return null;
        }
        toolId = request.Value.ToolId;
        JsonObject? data = null;
        try { data = string.IsNullOrWhiteSpace(request.Value.ResultData) ? null : JsonNode.Parse(request.Value.ResultData!) as JsonObject; }
        catch { data = null; }
        if (data is null)
        {
            reason = "tool_result_unavailable";
            details = "Результат інструмента відсутній або не читається: безпечний відкат неможливий.";
            return null;
        }
        if (Bool(data, "dryRun") == true)
        {
            reason = "dry_run_no_effect";
            details = "Крок був попереднім переглядом (dryRun) без змін стану: відкочувати нічого.";
            return null;
        }
        var ws = _broker?.Workspace;
        if (ws is null)
        {
            reason = "tool_broker_not_connected";
            details = "Tool Broker не підключено: робоча область для безпечного відкату недоступна.";
            return null;
        }

        switch (toolId)
        {
            case "filesystem.write_text":
            {
                if (Bool(data, "overwritten") == true)
                {
                    reason = "overwrite_irreversible";
                    details = "Файл було перезаписано: попередній вміст інструментом не зберігався, безпечний відкат не підтримується.";
                    return null;
                }
                if (Bool(data, "created") != true)
                {
                    reason = "artifact_not_created";
                    details = "Результат не підтверджує створення нового файла: відкат не підтримується.";
                    return null;
                }
                var rel = Str(data, "path");
                if (string.IsNullOrWhiteSpace(rel))
                {
                    reason = "path_not_allowed";
                    details = "Результат не містить шляху створеного файла.";
                    return null;
                }
                if (!ws.TryResolve(rel, out var full, out var error))
                {
                    reason = "path_not_allowed";
                    details = $"Шлях створеного файла не належить робочій області: {error}";
                    return null;
                }
                return new RollbackPlan(RollbackKind.TrashArtifact, full, ws.DisplayRelative(full), Long(data, "bytes"),
                    null, null, null, null);
            }
            case "filesystem.mkdir":
            {
                if (Bool(data, "created") != true || Bool(data, "existsBefore") == true)
                {
                    reason = "directory_already_existed";
                    details = "Папка існувала до кроку: відкат не підтримується.";
                    return null;
                }
                var rel = Str(data, "path");
                if (string.IsNullOrWhiteSpace(rel))
                {
                    reason = "path_not_allowed";
                    details = "Результат не містить шляху створеної папки.";
                    return null;
                }
                if (!ws.TryResolve(rel, out var full, out var error))
                {
                    reason = "path_not_allowed";
                    details = $"Шлях створеної папки не належить робочій області: {error}";
                    return null;
                }
                if (ws.IsWorkspaceRoot(full))
                {
                    reason = "workspace_root_protected";
                    details = "Корінь робочої області не можна переміщувати в кошик.";
                    return null;
                }
                return new RollbackPlan(RollbackKind.TrashArtifact, full, ws.DisplayRelative(full), null, null, null, null, null);
            }
            case "filesystem.copy":
            {
                if (Bool(data, "overwritten") == true)
                {
                    reason = "overwrite_irreversible";
                    details = "Копіювання перезаписало наявний об'єкт: безпечний відкат не підтримується.";
                    return null;
                }
                var rel = Str(data, "destination");
                if (string.IsNullOrWhiteSpace(rel))
                {
                    reason = "path_not_allowed";
                    details = "Результат не містить шляху призначення копії.";
                    return null;
                }
                if (!ws.TryResolve(rel, out var full, out var error))
                {
                    reason = "path_not_allowed";
                    details = $"Шлях призначення копії не належить робочій області: {error}";
                    return null;
                }
                if (ws.IsWorkspaceRoot(full))
                {
                    reason = "workspace_root_protected";
                    details = "Корінь робочої області не можна переміщувати в кошик.";
                    return null;
                }
                return new RollbackPlan(RollbackKind.TrashArtifact, full, ws.DisplayRelative(full), null, null, null, null, null);
            }
            case "filesystem.trash":
            {
                var trashId = Str(data, "trashId");
                if (string.IsNullOrWhiteSpace(trashId))
                {
                    reason = "trash_record_unavailable";
                    details = "Результат не містить trashId: відновлення з кошика неможливе.";
                    return null;
                }
                var record = FindTrashRecord(trashId!);
                if (record is null || !string.Equals(record.Value.State, "TRASHED", StringComparison.OrdinalIgnoreCase))
                {
                    reason = "trash_record_unavailable";
                    details = $"Запис кошика {trashId} відсутній або вже не в стані TRASHED: відкат не підтримується.";
                    return null;
                }
                return new RollbackPlan(RollbackKind.RestoreFromTrash, "", "", null, trashId, record.Value.OriginalPath,
                    record.Value.OriginalRoot, record.Value.StoredPath);
            }
            default:
                reason = "no_rollback_mechanism";
                details = $"Для інструмента '{toolId}' немає безпечного механізму відкату (незворотна або зовнішня дія).";
                return null;
        }
    }

    private (string Status, string Reason, string Details, string? RestoreReference) ExecuteRollbackPlan(
        ToolWorkspace ws, AgentStepAttempt attempt, RollbackPlan plan)
    {
        if (plan.Kind == RollbackKind.RestoreFromTrash) return ExecuteRestoreFromTrash(ws, plan);

        var full = plan.FullPath;
        var isDirectory = Directory.Exists(full);
        var isFile = File.Exists(full);
        if (!isDirectory && !isFile)
            return (AgentRollbackStatuses.RollbackFailed, AgentVerificationReasons.ArtifactMissing,
                $"Артефакт для відкату відсутній: {plan.RelativePath}.", null);

        var partialReason = "";
        if (plan.ExpectedBytes.HasValue && isFile)
        {
            var current = new FileInfo(full).Length;
            if (current != plan.ExpectedBytes.Value)
                partialReason = "artifact_modified_after_step";
        }

        if (!TryTrashArtifact(ws, full, "agent-rollback:" + attempt.AttemptId, out var trashId, out var error))
            return (AgentRollbackStatuses.RollbackFailed, "trash_failed", error, null);

        if (partialReason.Length > 0)
            return (AgentRollbackStatuses.Partial, partialReason,
                $"Артефакт {plan.RelativePath} змінено після кроку (розмір не збігається з результатом інструмента); " +
                $"його переміщено в кошик NOMAD (trashId {trashId}), але точне відновлення стану кроку неможливе.", trashId);
        return (AgentRollbackStatuses.RolledBack, "artifact_moved_to_trash",
            $"Артефакт {plan.RelativePath} переміщено в кошик NOMAD (trashId {trashId}); відновлення можливе через filesystem.restore.", trashId);
    }

    private (string Status, string Reason, string Details, string? RestoreReference) ExecuteRestoreFromTrash(ToolWorkspace ws, RollbackPlan plan)
    {
        var trashId = plan.TrashId!;
        var record = FindTrashRecord(trashId);
        if (record is null || !string.Equals(record.Value.State, "TRASHED", StringComparison.OrdinalIgnoreCase))
            return (AgentRollbackStatuses.RollbackFailed, AgentVerificationReasons.TrashRecordMissing,
                $"Запис кошика {trashId} відсутній або вже відновлений.", null);
        var stored = StoredTrashPath(ws, record.Value.StoredPath);
        var isDirectory = Directory.Exists(stored);
        if (!isDirectory && !File.Exists(stored))
            return (AgentRollbackStatuses.RollbackFailed, AgentVerificationReasons.TrashObjectMissing,
                $"Об'єкт у кошику відсутній: {record.Value.StoredPath}.", null);

        var root = string.IsNullOrWhiteSpace(record.Value.OriginalRoot) ? "." : record.Value.OriginalRoot!;
        var combined = Path.Combine(_broker!.Paths.Root, root.Replace('/', Path.DirectorySeparatorChar),
            record.Value.OriginalPath.Replace('/', Path.DirectorySeparatorChar));
        if (!ws.TryResolve(combined, out var target, out var error))
            return (AgentRollbackStatuses.RollbackFailed, "restore_target_not_allowed", error, null);
        if (File.Exists(target) || Directory.Exists(target))
            return (AgentRollbackStatuses.RollbackFailed, "restore_target_occupied",
                $"Оригінальний шлях уже зайнятий: {ws.DisplayRelative(target)}.", null);

        try
        {
            var parent = Path.GetDirectoryName(target) ?? ws.Root;
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            if (isDirectory) Directory.Move(stored, target);
            else File.Move(stored, target, overwrite: false);
            var context = BuildToolContext();
            if (context is not null)
            {
                try { ToolTrashStore.MarkRestored(context, trashId, Now()); }
                catch (Exception ex) { _log.Warn(LogSource, $"Не вдалося оновити стан кошика {trashId}: {ex.Message}"); }
            }
            return (AgentRollbackStatuses.RolledBack, "restored_from_trash",
                $"Об'єкт відновлено з кошика NOMAD: {record.Value.OriginalPath} (trashId {trashId}).", trashId);
        }
        catch (UnauthorizedAccessException ex)
        {
            return (AgentRollbackStatuses.RollbackFailed, "access_denied", ex.GetType().Name, null);
        }
        catch (IOException ex)
        {
            return (AgentRollbackStatuses.RollbackFailed, "restore_failed", $"{ex.GetType().Name}: {ex.Message}", null);
        }
    }

    private bool TryTrashArtifact(ToolWorkspace ws, string full, string operationId, out string trashId, out string error)
    {
        trashId = "";
        error = "";
        var broker = _broker;
        if (broker is null) { error = "Tool Broker не підключено."; return false; }
        var wasDirectory = Directory.Exists(full);
        if (!wasDirectory && !File.Exists(full)) { error = "Артефакт відсутній."; return false; }
        if (ws.IsWorkspaceRoot(full)) { error = "Корінь робочої області не можна переміщувати в кошик."; return false; }
        if (ws.HasReparsePoint(full)) { error = "Шлях проходить через symlink/junction."; return false; }
        if (!ws.TryResolve(full, out _, out var matchedRoot, out var resolveError))
        {
            error = resolveError;
            return false;
        }

        var now = _clock();
        var id = "trash-" + now.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];
        var storedRel = $"items/{id}/{Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}";
        string storedFull;
        try
        {
            ws.EnsureTrashRoot();
            var itemsDir = Path.Combine(ws.TrashRoot, "items", id);
            if (ws.HasReparsePoint(ws.TrashRoot) || ws.HasReparsePoint(itemsDir))
            {
                error = "Кошик NOMAD проходить через symlink/junction.";
                return false;
            }
            Directory.CreateDirectory(itemsDir);
            storedFull = Path.Combine(itemsDir, Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            if (wasDirectory) Directory.Move(full, storedFull);
            else File.Move(full, storedFull, overwrite: false);
        }
        catch (UnauthorizedAccessException ex)
        {
            error = "Немає доступу для переміщення в кошик NOMAD: " + ex.GetType().Name;
            return false;
        }
        catch (IOException ex)
        {
            error = "Не вдалося перемістити об'єкт у кошик NOMAD: " + ex.GetType().Name + ": " + ex.Message;
            return false;
        }

        long sizeBytes;
        long itemCount;
        try
        {
            if (wasDirectory)
            {
                var measure = FsWalk.MeasureDirectory(storedFull, 64, 50000, 3000, CancellationToken.None);
                sizeBytes = measure.Bytes;
                itemCount = measure.Files + measure.Directories + 1;
            }
            else
            {
                sizeBytes = new FileInfo(storedFull).Length;
                itemCount = 1;
            }
        }
        catch
        {
            sizeBytes = 0;
            itemCount = 1;
        }

        var record = new TrashRecord
        {
            Id = id,
            OriginalPath = ws.DisplayRelative(full),
            OriginalRoot = Path.GetRelativePath(broker.Paths.Root, matchedRoot).Replace('\\', '/'),
            StoredPath = storedRel,
            ItemType = wasDirectory ? "directory" : "file",
            SizeBytes = sizeBytes,
            ItemCount = itemCount,
            State = "TRASHED",
            OperationId = operationId,
            TrashedAt = now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
        };
        var context = BuildToolContext();
        if (context is null)
        {
            RestoreMovedBack(wasDirectory, storedFull, full);
            TryDeleteEmptyParent(storedFull);
            error = "Tool Broker не підключено.";
            return false;
        }
        try
        {
            ToolTrashStore.Insert(context, record);
        }
        catch (Exception ex)
        {
            RestoreMovedBack(wasDirectory, storedFull, full);
            TryDeleteEmptyParent(storedFull);
            error = "Не вдалося записати метадані кошика; об'єкт повернуто на місце: " + ex.Message;
            return false;
        }
        trashId = id;
        return true;

        static void RestoreMovedBack(bool directory, string from, string to)
        {
            try
            {
                if (directory) { if (Directory.Exists(from) && !Directory.Exists(to)) Directory.Move(from, to); }
                else if (File.Exists(from) && !File.Exists(to)) File.Move(from, to, overwrite: false);
            }
            catch { /* найкраще зусилля */ }
        }

        static void TryDeleteEmptyParent(string stored)
        {
            try
            {
                var dir = Path.GetDirectoryName(stored);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
            catch { /* найкраще зусилля */ }
        }
    }

    private ToolExecutionContext? BuildToolContext()
    {
        var broker = _broker;
        if (broker is null) return null;
        return new ToolExecutionContext
        {
            Paths = broker.Paths,
            Config = broker.Config,
            Log = _log,
            Database = _database,
            Registry = broker.Registry,
            Clock = _clock,
            WorkspaceDir = broker.Workspace.Root
        };
    }

    private static string BuildRollbackMessage(string status, string details, string? restoreReference)
    {
        var tail = restoreReference is null ? "" : $" (запис кошика: {restoreReference})";
        return $"{status}: {details}{tail}";
    }

    // ==================== SQLite-допоміжники ====================

    private AgentStepAttempt? LoadAttemptRow(string attemptId)
    {
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText =
            "SELECT id, run_id, plan_id, step_id, attempt_number, idempotency_key, initiated_by, status, error_code, " +
            "started_at, completed_at, result_reference, created_at, updated_at FROM agent_step_attempts WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", attemptId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new AgentStepAttempt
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
    }

    private (string RequestId, string ToolId, string ResultData)? LoadRequestForAttempt(AgentStepAttempt attempt)
    {
        using var cn = _database.OpenConnection();
        using (var cmd = cn.CreateCommand())
        {
            if (!string.IsNullOrWhiteSpace(attempt.ResultReference))
            {
                cmd.CommandText = "SELECT id, tool_id, result_data FROM tool_requests WHERE id = $id LIMIT 1;";
                cmd.Parameters.AddWithValue("$id", attempt.ResultReference);
            }
            else if (!string.IsNullOrWhiteSpace(attempt.StepId))
            {
                cmd.CommandText =
                    "SELECT id, tool_id, result_data FROM tool_requests WHERE plan_id = $plan AND step_id = $step AND status = 'SUCCEEDED' " +
                    "ORDER BY completed_at DESC, rowid DESC LIMIT 1;";
                cmd.Parameters.AddWithValue("$plan", (object?)attempt.PlanId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$step", attempt.StepId);
            }
            else return null;
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2));
        }
    }

    private (string State, string StoredPath, string OriginalPath, string OriginalRoot)? FindTrashRecord(string trashId)
    {
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT state, stored_path, original_path, original_root FROM tool_trash WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", trashId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3));
    }

    private static string StoredTrashPath(ToolWorkspace ws, string storedPath) =>
        Path.Combine(ws.TrashRoot, storedPath.Replace('/', Path.DirectorySeparatorChar));

    private static AgentStepVerification ReadVerification(SqliteDataReader r) => new()
    {
        VerificationId = r.GetString(0),
        RunId = r.GetString(1),
        PlanId = r.IsDBNull(2) ? null : r.GetString(2),
        StepId = r.IsDBNull(3) ? null : r.GetString(3),
        AttemptId = r.GetString(4),
        ToolId = r.IsDBNull(5) ? null : r.GetString(5),
        ToolRequestId = r.IsDBNull(6) ? null : r.GetString(6),
        Outcome = r.GetString(7),
        ReasonCode = r.GetString(8),
        Details = r.GetString(9),
        Evidence = r.GetString(10),
        VerifiedAt = r.GetString(11),
        CreatedAt = r.GetString(12)
    };

    private static AgentCheckpoint ReadCheckpoint(SqliteDataReader r) => new()
    {
        CheckpointId = r.GetString(0),
        RunId = r.GetString(1),
        PlanId = r.IsDBNull(2) ? null : r.GetString(2),
        StepId = r.IsDBNull(3) ? null : r.GetString(3),
        AttemptId = r.IsDBNull(4) ? null : r.GetString(4),
        RunStatus = r.GetString(5),
        PlanStatus = r.IsDBNull(6) ? null : r.GetString(6),
        StepsUsed = r.GetInt32(7),
        ToolRetriesUsed = r.GetInt32(8),
        LlmReplansUsed = r.GetInt32(9),
        MaxToolRetries = r.GetInt32(10),
        MaxLlmReplans = r.GetInt32(11),
        MaxStepsPerRun = r.GetInt32(12),
        MaxDurationSeconds = r.GetInt32(13),
        LastVerifiedStepId = r.IsDBNull(14) ? null : r.GetString(14),
        CheckpointHash = r.GetString(15),
        Note = r.GetString(16),
        CreatedAt = r.GetString(17)
    };

    private static AgentRollbackResult ReadRollback(SqliteDataReader r) => new()
    {
        RollbackId = r.GetString(0),
        RunId = r.GetString(1),
        AttemptId = r.GetString(2),
        PlanId = r.IsDBNull(3) ? null : r.GetString(3),
        StepId = r.IsDBNull(4) ? null : r.GetString(4),
        ToolId = r.IsDBNull(5) ? null : r.GetString(5),
        Status = r.GetString(6),
        Reason = r.GetString(7),
        Details = r.GetString(8),
        RestoreReference = r.IsDBNull(9) ? null : r.GetString(9),
        CreatedAt = r.GetString(10),
        Message = r.GetString(6) + ": " + r.GetString(8)
    };

    // ==================== дрібні помічники ====================

    private void RecordEvent(string kind, string message, Dictionary<string, string> meta)
    {
        try { _database.RecordSystemEvent(kind, LogSource, message, meta); }
        catch (Exception ex) { _log.Warn(LogSource, $"Не вдалося записати подію {kind} у system_events: {ex.Message}"); }
    }

    private string Now() => _clock().ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N")[..12];

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static string? Str(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return null;
        if (node is JsonValue value && value.TryGetValue<string>(out var text)) return text;
        return node.ToString();
    }

    private static long? Long(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<long>(out var number)) return number;
            if (value.TryGetValue<int>(out var intNumber)) return intNumber;
            if (value.TryGetValue<double>(out var dbl) && !double.IsNaN(dbl) && !double.IsInfinity(dbl)) return (long)dbl;
        }
        return null;
    }

    private static bool? Bool(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return null;
        return node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
    }

    private static NomadException RunNotFound(string? runId) =>
        NomadException.Create(NomadErrorCodes.AgentRunNotFound, ErrorCategory.Agent,
            $"AgentRun не знайдено: '{runId}'.", ErrorSeverity.Medium, false,
            new Dictionary<string, string> { ["runId"] = runId ?? "" });

    private static NomadException AttemptNotFound(string? attemptId) =>
        NomadException.Create(NomadErrorCodes.AgentAttemptNotFound, ErrorCategory.Agent,
            $"Спроба кроку AgentStepAttempt не знайдена: '{attemptId}'.", ErrorSeverity.Medium, false,
            new Dictionary<string, string> { ["attemptId"] = attemptId ?? "" });

    private static NomadException InvalidInput(string message) =>
        NomadException.Create(NomadErrorCodes.AgentInvalidInput, ErrorCategory.Agent, message, ErrorSeverity.Low, true);
}
