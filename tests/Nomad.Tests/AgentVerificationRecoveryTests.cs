using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Agent;
using Nomad.Chat.Tools;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Tests;

/// <summary>
/// NOMAD AI AGENT ENGINE — WAVE 3 (VERIFICATION & RECOVERY).
/// Перевірки: явний VERIFY (VERIFIED / UNVERIFIED / VERIFICATION_FAILED) із чесним розмежуванням
/// «інструмент повернув успіх» ≠ «критерій підтверджено»; адитивна міграція v11; контрольні точки
/// з CheckpointHash, журналюванням і читанням останньої валідної; контрольоване відновлення після паузи
/// та заборона автопоновлення при RECONCILIATION_REQUIRED; безпечні відкати через кошик NOMAD
/// (ROLLBACK_SUPPORTED / NOT_SUPPORTED / PARTIAL / ROLLED_BACK / ROLLBACK_FAILED).
/// Усі тести працюють лише в ізольованих тимчасових коренях TestWorkspace (BL-95).
/// </summary>
public sealed class AgentVerificationRecoveryTests
{
    private sealed class FakeClock
    {
        private DateTimeOffset _now;
        public FakeClock(DateTimeOffset start) => _now = start;
        public DateTimeOffset Now() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class StubTool : ITool
    {
        public ToolDescriptor Descriptor { get; init; } = new()
        {
            ToolId = "test.stub",
            Name = "Stub",
            Description = "Ізольований тестовий інструмент",
            Category = ToolCategories.Utility,
            Capabilities = new[] { ToolCapabilities.ToolsRead },
            RiskLevel = ToolRiskLevels.A,
            Permission = PermissionScopes.None,
            TimeoutMs = 2000
        };
        public bool IsAvailable => true;
        public Func<ToolRequest, ToolExecutionContext, CancellationToken, Task<ToolExecutionOutcome>>? Handler { get; init; }

        public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken) =>
            Handler is not null
                ? Handler(request, context, cancellationToken)
                : Task.FromResult(ToolExecutionOutcome.Ok(new JsonObject { ["ok"] = true }, "stub ok"));
    }

    private sealed class Wave3Host : IDisposable
    {
        public TestWorkspace Ws { get; }
        public NomadPaths Paths { get; }
        public NomadLogger Logger { get; }
        public NomadDatabase Db { get; }
        public NomadConfig Config { get; }
        public TaskPlannerService Planner { get; }
        public ToolBrokerService Broker { get; }
        public AgentFoundationService Agent { get; }

        public Wave3Host(string label, FakeClock? clock = null, IEnumerable<ITool>? customTools = null,
            bool registerBuiltIns = true)
        {
            Ws = new TestWorkspace(label);
            Ws.WriteBaseConfig(port: TestWorkspace.FreePort());
            var load = NomadConfigLoader.Load(NomadPaths.Discover(Ws.Root));
            Paths = load.Paths;
            Config = load.Config;
            Paths.EnsureLayout();
            Logger = new NomadLogger(Paths, Config.Logging);
            Db = new NomadDatabase(Paths, Logger, Config.Storage.BackupBeforeMigration);
            Db.Initialize();
            Planner = new TaskPlannerService(Db, Logger);
            Func<DateTimeOffset>? now = clock is null ? null : clock.Now;
            Broker = new ToolBrokerService(Db, Paths, Config, Logger, null, now, registerBuiltIns: registerBuiltIns);
            foreach (var tool in customTools ?? Array.Empty<ITool>())
                Broker.Registry.Register(tool);
            Planner.ToolBroker = Broker;
            Broker.ExecutionCompleted += r => Planner.OnToolExecutionCompleted(r);
            Agent = new AgentFoundationService(Db, Logger, Planner, Broker, now);
            Broker.ExecutionCompleted += r => Agent.OnToolExecutionCompleted(r);
        }

        public string WorkspaceFile(string relative) =>
            Path.Combine(Ws.Root, "workspace", "tools", relative.Replace('/', Path.DirectorySeparatorChar));

        public long Scalar(string sql)
        {
            using var cn = new SqliteConnection($"Data Source={Paths.DatabasePath};Pooling=False");
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        public string? ScalarText(string sql)
        {
            using var cn = new SqliteConnection($"Data Source={Paths.DatabasePath};Pooling=False");
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = sql;
            return cmd.ExecuteScalar()?.ToString();
        }

        public void Exec(string sql)
        {
            using var cn = new SqliteConnection($"Data Source={Paths.DatabasePath};Pooling=False");
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        public void Dispose()
        {
            try { Broker.Dispose(); } catch { /* прибирання тестового стеку */ }
            try { Db.Dispose(); } catch { /* прибирання тестового стеку */ }
            try { Logger.Dispose(); } catch { /* прибирання тестового стеку */ }
            Ws.Dispose();
        }
    }

    private static TaskPlan WritePlan(TaskPlannerService planner, string path, string content, bool overwrite = false) =>
        planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = $"Запис {path}",
            Activate = true,
            Steps = new[]
            {
                new TaskPlanStepInput
                {
                    Name = "Записати файл",
                    ToolId = "filesystem.write_text",
                    Parameters = new JsonObject { ["path"] = path, ["content"] = content, ["overwrite"] = overwrite }
                }
            }
        });

    private static TaskPlan TwoStepTimePlan(TaskPlannerService planner) =>
        planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "Два кроки system.time",
            Activate = true,
            Steps = new[]
            {
                new TaskPlanStepInput { Name = "Крок 1", ToolId = "system.time" },
                new TaskPlanStepInput { Name = "Крок 2", ToolId = "system.time", DependsOn = new[] { "1" } }
            }
        });

    /// <summary>Запускає write_text-план через цикл, підтверджує запит рівня B (approve) і повертає запуск.</summary>
    private static async Task<AgentRun> RunWriteApprovedAsync(Wave3Host host, TaskPlan plan, string? key = null)
    {
        var run = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan.Id });
        var wait = await host.Agent.RunNextStepAsync(run.RunId, key);
        Assert.Equal(AgentLoopOutcomes.WaitingApproval, wait.Outcome);
        var pending = host.Broker.ListPendingApprovals().Single(p => p.RequestId == Assert.Single(wait.Steps).ToolRequestId);
        var approved = await host.Broker.ApproveAsync(pending.RequestId, "user");
        Assert.True(approved.Success, approved.Message);
        return run;
    }

    // ==================== 1. адитивна міграція v10 → v11 ====================

    [Fact]
    public void Migration_V11_FromV10_IsAdditive_CreatesVerificationTables_AndPreservesV10Data()
    {
        using var ws = new TestWorkspace("wave3-migr");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        var load = NomadConfigLoader.Load(NomadPaths.Discover(ws.Root));
        var paths = load.Paths;
        paths.EnsureLayout();
        using var logger = new NomadLogger(paths, load.Config.Logging);
        var dbPath = paths.DatabasePath;

        // Справжня БД схеми v10 (міграції v1..v10).
        var v10Migrations = DatabaseMigrations.All.Where(m => m.Version <= 10).ToList();
        using (var db10 = new NomadDatabase(paths, logger, backupBeforeMigration: true, migrations: v10Migrations))
        {
            db10.Initialize();
            Assert.Equal(10, db10.SchemaVersion);
            Assert.Equal(10, ReadUserVersion(dbPath));
            Assert.Equal(0, Scalar(dbPath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='agent_verifications';"));
            Assert.Equal(0, Scalar(dbPath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='agent_checkpoints';"));
            Assert.Equal(0, Scalar(dbPath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='agent_rollbacks';"));
        }

        // Дані v10, які мають залишитися незмінними.
        using (var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO agent_runs(id, parent_run_id, agent_role, active_plan_id, status, stop_reason,
                    max_tool_retries, max_llm_replans, max_steps_per_run, max_duration_seconds,
                    tool_retries_used, llm_replans_used, steps_used, created_at, updated_at, started_at, completed_at)
                VALUES ('run_v10', NULL, 'assistant', NULL, 'RUNNING', NULL, 2, 2, 20, 600, 0, 0, 1,
                        '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00', NULL, NULL);
                INSERT INTO agent_step_attempts(id, run_id, plan_id, step_id, attempt_number, idempotency_key, initiated_by,
                    status, error_code, started_at, completed_at, result_reference, created_at, updated_at)
                VALUES ('att_v10', 'run_v10', NULL, NULL, 1, 'k1', 'user', 'SUCCEEDED', NULL,
                        '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:01.0000000+00:00', NULL,
                        '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:01.0000000+00:00');
                """;
            cmd.ExecuteNonQuery();
        }
        var before = SchemaSnapshot(dbPath);

        // Штатна міграція v10 → v11 із автоматичним бекапом.
        using (var db11 = new NomadDatabase(paths, logger, backupBeforeMigration: true))
        {
            db11.Initialize();
            Assert.Equal(11, db11.SchemaVersion);
            Assert.Equal(11, db11.LatestSchemaVersion);
            Assert.NotNull(db11.LastBackupPath);
            Assert.True(File.Exists(db11.LastBackupPath));
            Assert.Contains("nomad-pre-migration-v10-", Path.GetFileName(db11.LastBackupPath));
            Assert.Equal(10, ReadUserVersion(db11.LastBackupPath!));
        }

        Assert.Equal(11, ReadUserVersion(dbPath));

        // Усі об'єкти схеми v10 залишилися незмінними (той самий SQL, жоден не видалено й не перебудовано).
        var after = SchemaSnapshot(dbPath);
        foreach (var (key, sql) in before)
            Assert.True(after.TryGetValue(key, out var afterSql) && afterSql == sql, $"Об'єкт схеми v10 змінено або видалено: {key}");

        // Дані v10 збережені.
        Assert.Equal("run_v10", ScalarText(dbPath, "SELECT id FROM agent_runs WHERE id='run_v10';"));
        Assert.Equal("att_v10", ScalarText(dbPath, "SELECT id FROM agent_step_attempts WHERE id='att_v10';"));

        // Нові таблиці v11 мають очікувані ключові стовпці.
        foreach (var col in new[] { "id", "run_id", "plan_id", "step_id", "attempt_id", "tool_id", "tool_request_id",
                     "outcome", "reason_code", "details", "evidence", "verified_at", "created_at" })
            Assert.Equal(1, ColumnCount(dbPath, "agent_verifications", col));
        foreach (var col in new[] { "id", "run_id", "plan_id", "step_id", "attempt_id", "run_status", "plan_status",
                     "steps_used", "tool_retries_used", "llm_replans_used", "max_tool_retries", "max_llm_replans",
                     "max_steps_per_run", "max_duration_seconds", "last_verified_step_id", "checkpoint_hash", "note", "created_at" })
            Assert.Equal(1, ColumnCount(dbPath, "agent_checkpoints", col));
        foreach (var col in new[] { "id", "run_id", "attempt_id", "plan_id", "step_id", "tool_id", "status",
                     "reason", "details", "restore_reference", "created_at" })
            Assert.Equal(1, ColumnCount(dbPath, "agent_rollbacks", col));

        // Повторний Initialize на v11 — без помилок і без повторної міграції.
        using (var db11Again = new NomadDatabase(paths, logger))
        {
            db11Again.Initialize();
            Assert.Equal(11, db11Again.SchemaVersion);
        }
    }

    // ==================== 2. VERIFY: VERIFIED через реальний write_text ====================

    [Fact]
    public async Task Verify_WriteText_AfterApproval_IsVerified_WithContentEvidence_AndCheckpoint()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));
        using var host = new Wave3Host("wave3-verified", clock);
        var plan = WritePlan(host.Planner, "hello-wave3.txt", "привіт wave 3");
        var run = await RunWriteApprovedAsync(host, plan, "verify-write-key");

        var stored = host.Agent.GetRun(run.RunId)!;
        Assert.Equal(AgentRunStatuses.Completed, stored.Status);
        Assert.Equal(AgentStopReasons.PlanCompleted, stored.StopReason);

        var attempt = Assert.Single(host.Agent.ListAttempts(run.RunId));
        Assert.Equal(AgentStepAttemptStatuses.Succeeded, attempt.Status);

        // Артефакт реально створено в workspace/tools, вміст збігається.
        var file = host.WorkspaceFile("hello-wave3.txt");
        Assert.True(File.Exists(file));
        Assert.Equal("привіт wave 3", await File.ReadAllTextAsync(file, Encoding.UTF8));

        // Вердикт VERIFY: VERIFIED + докази (розмір, SHA-256).
        var verification = Assert.Single(host.Agent.ListVerifications(run.RunId));
        Assert.Equal(AgentVerificationOutcomes.Verified, verification.Outcome);
        Assert.Equal(AgentVerificationReasons.ContentVerified, verification.ReasonCode);
        Assert.Equal("filesystem.write_text", verification.ToolId);
        Assert.Equal(attempt.AttemptId, verification.AttemptId);
        Assert.Equal(plan.Steps[0].Id, verification.StepId);
        Assert.Contains("\"sha256\"", verification.Evidence);
        Assert.NotNull(host.Agent.GetVerification(verification.VerificationId));

        // Контрольна точка з валідним CheckpointHash і LastVerifiedStepId.
        var checkpoint = host.Agent.GetLatestCheckpoint(run.RunId);
        Assert.NotNull(checkpoint);
        Assert.True(AgentVerificationService.IsCheckpointValid(checkpoint!));
        Assert.Equal(run.RunId, checkpoint!.RunId);
        Assert.Equal(plan.Id, checkpoint.PlanId);
        Assert.Equal(AgentRunStatuses.Completed, checkpoint.RunStatus);
        Assert.Equal(PlanStatuses.Completed, checkpoint.PlanStatus);
        Assert.Equal(plan.Steps[0].Id, checkpoint.LastVerifiedStepId);
        Assert.Equal(1, checkpoint.StepsUsed);
        Assert.Equal(64, checkpoint.CheckpointHash.Length);
        Assert.Equal(AgentRunStatuses.Completed, host.Agent.GetRun(run.RunId)!.Status);

        // Журналювання в INomadLog та system_events (kind agent_verification / agent_checkpoint).
        Assert.True(host.Scalar("SELECT COUNT(*) FROM system_events WHERE kind='agent_verification' AND source='agent';") >= 1);
        Assert.True(host.Scalar("SELECT COUNT(*) FROM system_events WHERE kind='agent_checkpoint' AND source='agent';") >= 1);
        var logText = string.Join('\n', Directory.GetFiles(host.Paths.LogsDir, "nomad-*.log").Select(path =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }));
        Assert.Contains("VERIFY", logText);
        Assert.Contains("Checkpoint", logText);
    }

    // ==================== 3. VERIFY: UNVERIFIED не вигадує VERIFIED, цикл продовжується ====================

    [Fact]
    public async Task Verify_UntestableSystemTime_IsUnverified_WithReason_AndLoopContinues()
    {
        using var host = new Wave3Host("wave3-unverified");
        var plan = TwoStepTimePlan(host.Planner);
        var run = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan.Id });

        var result = await host.Agent.ExecuteLoopAsync(run.RunId);

        Assert.Equal(AgentLoopOutcomes.Completed, result.Outcome);
        Assert.Equal(AgentRunStatuses.Completed, result.RunStatus);
        Assert.Equal(2, result.StepsExecuted);
        Assert.Equal(new[] { AgentLoopOutcomes.StepCompleted, AgentLoopOutcomes.Completed }, result.Steps.Select(s => s.Outcome).ToArray());
        Assert.All(result.Steps, s =>
        {
            Assert.Equal(AgentVerificationOutcomes.Unverified, s.VerificationOutcome);
            Assert.Equal(AgentVerificationReasons.NoCheckAvailable, s.VerificationReason);
        });

        var verifications = host.Agent.ListVerifications(run.RunId);
        Assert.Equal(2, verifications.Count);
        Assert.All(verifications, v =>
        {
            Assert.Equal(AgentVerificationOutcomes.Unverified, v.Outcome);
            Assert.Equal(AgentVerificationReasons.NoCheckAvailable, v.ReasonCode);
            Assert.Equal("system.time", v.ToolId);
        });
        Assert.All(host.Agent.ListAttempts(run.RunId), a => Assert.Equal(AgentStepAttemptStatuses.Succeeded, a.Status));

        // Жоден крок не VERIFIED → LastVerifiedStepId порожній, але контрольні точки створені.
        var latest = host.Agent.GetLatestCheckpoint(run.RunId);
        Assert.NotNull(latest);
        Assert.Null(latest!.LastVerifiedStepId);
        Assert.True(AgentVerificationService.IsCheckpointValid(latest));
        Assert.True(host.Agent.ListCheckpoints(run.RunId).Count >= 2);
    }

    // ==================== 4. VERIFY: VERIFICATION_FAILED інтегровано → FAILED + reopen кроку ====================

    [Fact]
    public async Task Verify_ToolReportsSuccessButArtifactMissing_FailsRun_AndReopensStep()
    {
        var ghostTool = new StubTool
        {
            Descriptor = new ToolDescriptor
            {
                ToolId = "filesystem.write_text",
                Name = "Stub write_text без створення файла",
                Description = "Імітує успіх без артефакту для перевірки VERIFICATION_FAILED",
                Category = ToolCategories.Filesystem,
                Capabilities = new[] { ToolCapabilities.FilesystemWrite },
                RiskLevel = ToolRiskLevels.A,
                Permission = PermissionScopes.None,
                TimeoutMs = 2000,
                InputSchema = new[]
                {
                    new ToolParameterDescriptor { Name = "path", Type = "string", Required = true, MaxLength = 400 },
                    new ToolParameterDescriptor { Name = "content", Type = "string", MaxLength = 100000 }
                }
            },
            Handler = (_, _, _) => Task.FromResult(ToolExecutionOutcome.Ok(new JsonObject
            {
                ["path"] = "ghost.txt", ["bytes"] = 5, ["created"] = true, ["overwritten"] = false
            }, "stub повернув успіх, але файл не створено"))
        };
        using var host = new Wave3Host("wave3-verfail", customTools: new ITool[] { ghostTool }, registerBuiltIns: false);
        var plan = host.Planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "План із фантомним артефактом",
            Activate = true,
            Steps = new[]
            {
                new TaskPlanStepInput
                {
                    Name = "Фантомний запис", ToolId = "filesystem.write_text",
                    Parameters = new JsonObject { ["path"] = "ghost.txt", ["content"] = "hello" }
                },
                new TaskPlanStepInput { Name = "Наступний крок", ToolId = "filesystem.write_text", Parameters = new JsonObject { ["path"] = "next.txt", ["content"] = "x" } }
            }
        });
        var run = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan.Id });

        var result = await host.Agent.RunNextStepAsync(run.RunId);

        Assert.Equal(AgentLoopOutcomes.Failed, result.Outcome);
        Assert.Equal(AgentRunStatuses.Failed, result.RunStatus);
        Assert.Equal(AgentStopReasons.VerificationFailedPrefix + AgentVerificationReasons.ArtifactMissing, result.Reason);
        var item = Assert.Single(result.Steps);
        Assert.Equal(AgentVerificationOutcomes.VerificationFailed, item.VerificationOutcome);
        Assert.Equal(AgentVerificationReasons.ArtifactMissing, item.VerificationReason);
        Assert.Equal(AgentVerificationCodes.VerificationFailed, item.ErrorCode);

        var stored = host.Agent.GetRun(run.RunId)!;
        Assert.Equal(AgentRunStatuses.Failed, stored.Status);
        Assert.Equal("verification_failed:artifact_missing", stored.StopReason);

        var attempt = Assert.Single(host.Agent.ListAttempts(run.RunId));
        Assert.Equal(AgentStepAttemptStatuses.Failed, attempt.Status);
        Assert.Equal(AgentVerificationCodes.VerificationFailed, attempt.ErrorCode);

        var verification = Assert.Single(host.Agent.ListVerifications(run.RunId));
        Assert.Equal(AgentVerificationOutcomes.VerificationFailed, verification.Outcome);
        Assert.Equal(AgentVerificationReasons.ArtifactMissing, verification.ReasonCode);

        // Крок плану повторно відкрито (план не Completed), другий крок не виконувався.
        var after = host.Planner.GetPlan(plan.Id);
        Assert.NotEqual(PlanStatuses.Completed, after.Status);
        Assert.NotEqual(PlanStepStatuses.Completed, after.Steps[0].Status);
        Assert.NotEqual(PlanStepStatuses.Completed, after.Steps[1].Status);
        Assert.False(File.Exists(host.WorkspaceFile("ghost.txt")));

        // Контрольна точка зафіксована навіть для FAILED.
        var cp = host.Agent.GetLatestCheckpoint(run.RunId);
        Assert.NotNull(cp);
        Assert.Equal(AgentRunStatuses.Failed, cp!.RunStatus);
        Assert.True(AgentVerificationService.IsCheckpointValid(cp));
    }

    // ==================== 5. VERIFY: прямі перевірки сервісу (розбіжність вмісту, dryRun, часткові зміни) ====================

    [Fact]
    public void Verify_DirectCases_ContentMismatch_DryRun_PartialChanges_AndIndeterminate()
    {
        using var host = new Wave3Host("wave3-direct");
        var dir = Path.GetDirectoryName(host.WorkspaceFile("wrong.txt"))!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(host.WorkspaceFile("wrong.txt"), "фактичний вміст", new UTF8Encoding(false));

        var step = new TaskPlanStep
        {
            Id = "step_wrong", PlanId = "plan_wrong",
            Parameters = new JsonObject { ["path"] = "wrong.txt", ["content"] = "очікуваний вміст" }
        };
        var attempt = new AgentStepAttempt
        {
            AttemptId = "att_wrong", RunId = "run_wrong", PlanId = "plan_wrong", StepId = "step_wrong"
        };
        var mismatch = host.Agent.Verification.VerifyStep(attempt, step, new ToolResult
        {
            RequestId = "req_wrong", ToolId = "filesystem.write_text", Status = ToolExecutionStatuses.Succeeded, Success = true,
            Data = new JsonObject { ["path"] = "wrong.txt", ["bytes"] = Encoding.UTF8.GetByteCount("фактичний вміст"), ["created"] = true }
        });
        Assert.Equal(AgentVerificationOutcomes.VerificationFailed, mismatch.Outcome);
        Assert.Equal(AgentVerificationReasons.ArtifactContentMismatch, mismatch.ReasonCode);
        Assert.False(AgentVerificationService.IsIndeterminate(mismatch));

        // dryRun — не змінює стан, тому VERIFIED не вигадується.
        var dryRun = host.Agent.Verification.VerifyStep(attempt, step, new ToolResult
        {
            RequestId = "req_dry", ToolId = "filesystem.mkdir", Status = ToolExecutionStatuses.Succeeded, Success = true,
            Data = new JsonObject { ["path"] = "newdir", ["dryRun"] = true, ["created"] = false, ["existsBefore"] = false }
        });
        Assert.Equal(AgentVerificationOutcomes.Unverified, dryRun.Outcome);
        Assert.Equal(AgentVerificationReasons.DryRunNoEffect, dryRun.ReasonCode);
        Assert.False(AgentVerificationService.IsIndeterminate(dryRun));

        // Часткові зміни — неоднозначний стан → UNVERIFIED + indeterminate (веде до RECONCILIATION_REQUIRED).
        var partial = host.Agent.Verification.VerifyStep(attempt, step, new ToolResult
        {
            RequestId = "req_partial", ToolId = "filesystem.write_text", Status = ToolExecutionStatuses.Succeeded, Success = true,
            PartialChanges = true, Data = new JsonObject { ["path"] = "wrong.txt" }
        });
        Assert.Equal(AgentVerificationOutcomes.Unverified, partial.Outcome);
        Assert.Equal(AgentVerificationReasons.PartialChangesIndeterminate, partial.ReasonCode);
        Assert.True(AgentVerificationService.IsIndeterminate(partial));

        // Невідомий інструмент без контракту артефакту — UNVERIFIED, не VERIFIED.
        var unknown = host.Agent.Verification.VerifyStep(attempt, step, new ToolResult
        {
            RequestId = "req_unknown", ToolId = "system.info", Status = ToolExecutionStatuses.Succeeded, Success = true,
            Data = new JsonObject { ["ok"] = true }
        });
        Assert.Equal(AgentVerificationOutcomes.Unverified, unknown.Outcome);
        Assert.Equal(AgentVerificationReasons.NoCheckAvailable, unknown.ReasonCode);

        // Усі вердикти збережені й доступні для читання.
        Assert.Equal(4, host.Agent.ListVerifications("run_wrong").Count);
        Assert.NotNull(host.Agent.GetVerification(partial.VerificationId));
    }

    // ==================== 6. Контрольні точки: персистентність після перевідкриття та виявлення пошкодження ====================

    [Fact]
    public async Task Checkpoints_PersistAcrossReopen_DetectTampering_AndSkipCorruptedLatest()
    {
        using var ws = new TestWorkspace("wave3-checkpoint-reopen");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        string runId, planId, step1Id, cp1Id, cp2Id;
        using (var app = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            Assert.Equal(11, app.Database.SchemaVersion);
            var planner = app.TaskPlanner!;
            var agent = app.AgentFoundation!;
            Assert.NotNull(agent.Verification);
            var plan = TwoStepTimePlan(planner);
            planId = plan.Id;
            step1Id = plan.Steps[0].Id;
            var run = agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan.Id });
            runId = run.RunId;

            var first = await agent.RunNextStepAsync(run.RunId);
            Assert.Equal(AgentLoopOutcomes.StepCompleted, first.Outcome);
            var cp1 = agent.GetLatestCheckpoint(run.RunId)!;
            Assert.Equal(AgentRunStatuses.Running, cp1.RunStatus);
            Assert.Null(cp1.LastVerifiedStepId); // system.time → UNVERIFIED, не VERIFIED
            cp1Id = cp1.CheckpointId;

            var done = await agent.RunNextStepAsync(run.RunId);
            Assert.Equal(AgentLoopOutcomes.Completed, done.Outcome);
            var cp2 = agent.GetLatestCheckpoint(run.RunId)!;
            Assert.Equal(AgentRunStatuses.Completed, cp2.RunStatus);
            Assert.Equal(2, cp2.StepsUsed);
            cp2Id = cp2.CheckpointId;
            Assert.NotEqual(cp1Id, cp2Id);
        }

        // Перевідкриття сховища: контрольні точки збережені, хеші валідні.
        using (var app2 = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            Assert.Equal(11, app2.Database.SchemaVersion);
            var agent2 = app2.AgentFoundation!;
            var list = agent2.ListCheckpoints(runId);
            Assert.Equal(2, list.Count);
            Assert.All(list, cp => Assert.True(AgentVerificationService.IsCheckpointValid(cp)));
            var latest = agent2.GetLatestCheckpoint(runId);
            Assert.NotNull(latest);
            Assert.Equal(cp2Id, latest!.CheckpointId);
            Assert.Equal(planId, latest.PlanId);
            Assert.Equal(AgentRunStatuses.Completed, latest.RunStatus);

            // Пошкоджуємо останню контрольну точку (хеш не збігається з канонічним поданням полів).
            using (var cn = new SqliteConnection($"Data Source={app2.Paths.DatabasePath};Pooling=False"))
            {
                cn.Open();
                using var cmd = cn.CreateCommand();
                cmd.CommandText = "UPDATE agent_checkpoints SET checkpoint_hash = 'tampered', last_verified_step_id = 'fake_step' WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", cp2Id);
                Assert.Equal(1, cmd.ExecuteNonQuery());
            }

            var tampered = agent2.ListCheckpoints(runId).Single(c => c.CheckpointId == cp2Id);
            Assert.False(AgentVerificationService.IsCheckpointValid(tampered));

            // Читання останньої валідної пропускає пошкоджений запис і повертає попередню валідну точку.
            var fallback = agent2.GetLatestCheckpoint(runId);
            Assert.NotNull(fallback);
            Assert.Equal(cp1Id, fallback!.CheckpointId);
            Assert.True(AgentVerificationService.IsCheckpointValid(fallback));

            // Пошкодження всіх точок → null (відновлення неможливе, CHECKPOINT_MISSING).
            using (var cn = new SqliteConnection($"Data Source={app2.Paths.DatabasePath};Pooling=False"))
            {
                cn.Open();
                using var cmd = cn.CreateCommand();
                cmd.CommandText = "UPDATE agent_checkpoints SET checkpoint_hash = 'tampered' WHERE run_id = $run;";
                cmd.Parameters.AddWithValue("$run", runId);
                Assert.Equal(2, cmd.ExecuteNonQuery());
            }
            Assert.Null(agent2.GetLatestCheckpoint(runId));
            var missing = agent2.ResumeFromCheckpoint(runId);
            Assert.Equal(AgentRecoveryOutcomes.CheckpointMissing, missing.Outcome);
        }
    }

    // ==================== 7. Відновлення: PAUSED → READY, заборона автопоновлення при RECONCILIATION_REQUIRED ====================

    [Fact]
    public async Task Recovery_ResumesFromPause_ButNeverAutoResumes_ReconciliationRequired_UntilManualReconcile()
    {
        using var host = new Wave3Host("wave3-recovery");
        var plan = TwoStepTimePlan(host.Planner);
        var run = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan.Id });

        // --- 7.1. Пауза після першого кроку → контрольна точка → відновлення → продовження циклу ---
        var step1 = await host.Agent.RunNextStepAsync(run.RunId);
        Assert.Equal(AgentLoopOutcomes.StepCompleted, step1.Outcome);
        Assert.Equal(AgentRunStatuses.Running, host.Agent.GetRun(run.RunId)!.Status);

        var paused = host.Agent.TransitionRun(run.RunId, AgentRunStatuses.Paused, "пауза користувача");
        Assert.Equal(AgentRunStatuses.Paused, paused.Status);
        var pauseCheckpoint = host.Agent.GetLatestCheckpoint(run.RunId)!;
        Assert.Equal(AgentRunStatuses.Paused, pauseCheckpoint.RunStatus);
        Assert.Equal("run_paused", pauseCheckpoint.Note);
        Assert.True(AgentVerificationService.IsCheckpointValid(pauseCheckpoint));

        // Поки PAUSED, цикл не виконує кроків (немає автопоновлення).
        var stillPaused = await host.Agent.RunNextStepAsync(run.RunId);
        Assert.Single(host.Agent.ListAttempts(run.RunId));
        Assert.NotEqual(AgentLoopOutcomes.StepCompleted, stillPaused.Outcome);

        var resumed = host.Agent.ResumeFromCheckpoint(run.RunId, "user");
        Assert.Equal(AgentRecoveryOutcomes.Resumed, resumed.Outcome);
        Assert.Equal(AgentRunStatuses.Ready, resumed.RunStatus);
        Assert.Equal(pauseCheckpoint.CheckpointId, resumed.Checkpoint!.CheckpointId);
        Assert.Equal(AgentRunStatuses.Ready, host.Agent.GetRun(run.RunId)!.Status);

        // Продовження після відновлення: другий крок виконується, перший не дублюється.
        var done = await host.Agent.ExecuteLoopAsync(run.RunId);
        Assert.Equal(AgentLoopOutcomes.Completed, done.Outcome);
        Assert.Equal(AgentRunStatuses.Completed, host.Agent.GetRun(run.RunId)!.Status);
        Assert.Equal(2, host.Agent.ListAttempts(run.RunId).Count);
        Assert.Equal(PlanStatuses.Completed, host.Planner.GetPlan(plan.Id).Status);

        // --- 7.2. RECONCILIATION_REQUIRED: автопоновлення заборонено до явної звірки ---
        var plan2 = TwoStepTimePlan(host.Planner);
        var run2 = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan2.Id });
        var first2 = await host.Agent.RunNextStepAsync(run2.RunId);
        Assert.Equal(AgentLoopOutcomes.StepCompleted, first2.Outcome);
        Assert.NotNull(host.Agent.GetLatestCheckpoint(run2.RunId));

        // Симуляція рестарту: RUNNING → RECONCILIATION_REQUIRED + контрольна точка.
        var reconciled = host.Agent.ReconcileAfterRestart();
        Assert.Contains(run2.RunId, reconciled.RunIds);
        Assert.Equal(AgentRunStatuses.ReconciliationRequired, host.Agent.GetRun(run2.RunId)!.Status);
        var recCheckpoint = host.Agent.GetLatestCheckpoint(run2.RunId)!;
        Assert.Equal(AgentRunStatuses.ReconciliationRequired, recCheckpoint.RunStatus);
        Assert.Equal("startup_reconciliation", recCheckpoint.Note);

        // Спроба відновитися з контрольної точки відхиляється: жодних змін стану.
        var refused = host.Agent.ResumeFromCheckpoint(run2.RunId, "user");
        Assert.Equal(AgentRecoveryOutcomes.ReconciliationRequired, refused.Outcome);
        Assert.Equal(AgentRunStatuses.ReconciliationRequired, host.Agent.GetRun(run2.RunId)!.Status);
        Assert.Equal(AgentRunStatuses.ReconciliationRequired, refused.RunStatus);

        // Цикл також не виконує кроків і не створює нових спроб.
        var blocked = await host.Agent.ExecuteLoopAsync(run2.RunId);
        Assert.Equal(AgentLoopOutcomes.ReconciliationRequired, blocked.Outcome);
        Assert.Single(host.Agent.ListAttempts(run2.RunId));

        // Ручна звірка (confirm) → READY + нова контрольна точка; далі відновлення дозволене й цикл добігає кінця.
        var attempt2 = Assert.Single(host.Agent.ListAttempts(run2.RunId));
        var confirm = host.Agent.ReconcileConfirmStep(run2.RunId, attempt2.AttemptId, "підтверджено вручну");
        Assert.Equal(AgentReconciliationDecisions.Confirmed, confirm.Decision);
        Assert.Equal(AgentRunStatuses.Ready, confirm.RunStatus);

        var afterReconcile = host.Agent.ResumeFromCheckpoint(run2.RunId, "user");
        Assert.Equal(AgentRecoveryOutcomes.Ready, afterReconcile.Outcome);
        Assert.Equal(AgentRunStatuses.Ready, afterReconcile.RunStatus);
        Assert.Equal("reconciled_confirm", afterReconcile.Checkpoint!.Note);

        var finished = await host.Agent.ExecuteLoopAsync(run2.RunId);
        Assert.Equal(AgentLoopOutcomes.Completed, finished.Outcome);
        Assert.Equal(AgentRunStatuses.Completed, host.Agent.GetRun(run2.RunId)!.Status);

        // --- 7.3. Рестарт під час VERIFYING: VERIFYING → RECONCILIATION_REQUIRED (без автопоновлення) ---
        var plan3 = TwoStepTimePlan(host.Planner);
        var run3 = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan3.Id });
        var inVerify = host.Agent.TransitionRun(run3.RunId, AgentRunStatuses.Running);
        inVerify = host.Agent.TransitionRun(run3.RunId, AgentRunStatuses.Verifying);
        Assert.Equal(AgentRunStatuses.Verifying, inVerify.Status);
        var rec3 = host.Agent.ReconcileAfterRestart();
        Assert.Contains(run3.RunId, rec3.RunIds);
        Assert.Equal(AgentRunStatuses.ReconciliationRequired, host.Agent.GetRun(run3.RunId)!.Status);
        Assert.Equal(AgentRecoveryOutcomes.ReconciliationRequired, host.Agent.ResumeFromCheckpoint(run3.RunId).Outcome);
    }

    // ==================== 8. Відкат: ROLLED_BACK через кошик NOMAD + відновлення через filesystem.restore ====================

    [Fact]
    public async Task Rollback_WriteText_CreatedFile_MovesToNomadTrash_AndCanBeRestored()
    {
        using var host = new Wave3Host("wave3-rollback-ok");
        var plan = WritePlan(host.Planner, "rollback-me.txt", "дані для відкату");
        var run = await RunWriteApprovedAsync(host, plan);
        var attempt = Assert.Single(host.Agent.ListAttempts(run.RunId));
        var file = host.WorkspaceFile("rollback-me.txt");
        Assert.True(File.Exists(file));

        // Оцінка без змін стану.
        var assessment = host.Agent.AssessRollback(attempt.AttemptId);
        Assert.Equal(AgentRollbackStatuses.RollbackSupported, assessment.Status);
        Assert.Equal("filesystem.write_text", assessment.ToolId);
        Assert.Equal(attempt.AttemptId, assessment.AttemptId);
        Assert.True(File.Exists(file));
        Assert.Empty(host.Agent.ListRollbacks(run.RunId));

        // Виконання відкату: створений файл → кошик NOMAD.
        var rollback = host.Agent.RollbackAttempt(attempt.AttemptId, "user", "тест відкату");
        Assert.Equal(AgentRollbackStatuses.RolledBack, rollback.Status);
        Assert.Equal("artifact_moved_to_trash", rollback.Reason);
        Assert.False(string.IsNullOrWhiteSpace(rollback.RestoreReference));
        Assert.False(File.Exists(file));

        // Запис у кошику NOMAD (tool_trash) у стані TRASHED, файл фізично в кошику.
        var trashId = rollback.RestoreReference!;
        Assert.Equal("TRASHED", host.ScalarText($"SELECT state FROM tool_trash WHERE id='{trashId}';"));
        var stored = host.ScalarText($"SELECT stored_path FROM tool_trash WHERE id='{trashId}';")!;
        Assert.True(File.Exists(Path.Combine(host.Broker.Workspace.TrashRoot, stored.Replace('/', Path.DirectorySeparatorChar))));

        // Повторний виклик ідемпотентний (Anti-Loop): та сама спроба не створює другий відкат.
        var again = host.Agent.RollbackAttempt(attempt.AttemptId);
        Assert.Equal(rollback.RollbackId, again.RollbackId);
        Assert.Equal(AgentRollbackStatuses.RolledBack, again.Status);
        Assert.Single(host.Agent.ListRollbacks(run.RunId));

        // Відновлення виконується наявним інструментом filesystem.restore (рівень B, через підтвердження).
        var restoreReq = await host.Broker.ExecuteAsync(new ToolRequestInput
        {
            ToolId = "filesystem.restore",
            Parameters = new JsonObject { ["trashId"] = trashId }
        });
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, restoreReq.Status);
        var pending = Assert.Single(host.Broker.ListPendingApprovals());
        var restored = await host.Broker.ApproveAsync(pending.RequestId, "user");
        Assert.True(restored.Success, restored.Message);

        Assert.True(File.Exists(file));
        Assert.Equal("дані для відкату", await File.ReadAllTextAsync(file, Encoding.UTF8));
        Assert.Equal("RESTORED", host.ScalarText($"SELECT state FROM tool_trash WHERE id='{trashId}';"));
        Assert.True(host.Scalar("SELECT COUNT(*) FROM system_events WHERE kind='agent_rollback' AND source='agent';") >= 1);

        // Повторний відкат після відновлення не виконується повторно — повертається збережений результат.
        var afterRestore = host.Agent.RollbackAttempt(attempt.AttemptId);
        Assert.Equal(rollback.RollbackId, afterRestore.RollbackId);
        Assert.Single(host.Agent.ListRollbacks(run.RunId));
    }

    // ==================== 9. Відкат: filesystem.trash → ROLLED_BACK повертає об'єкт з кошика ====================

    [Fact]
    public async Task Rollback_TrashedFile_RestoresOriginalPath_ViaNomadTrashRecord()
    {
        using var host = new Wave3Host("wave3-rollback-trash");
        var file = host.WorkspaceFile("to-trash.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "потрібно зберегти", new UTF8Encoding(false));

        var plan = host.Planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "Переміщення в кошик",
            Activate = true,
            Steps = new[]
            {
                new TaskPlanStepInput { Name = "У кошик", ToolId = "filesystem.trash", Parameters = new JsonObject { ["path"] = "to-trash.txt" } }
            }
        });
        var run = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan.Id });
        var wait = await host.Agent.RunNextStepAsync(run.RunId);
        Assert.Equal(AgentLoopOutcomes.WaitingApproval, wait.Outcome);
        var pending = host.Broker.ListPendingApprovals().Single();
        var approved = await host.Broker.ApproveAsync(pending.RequestId, "user");
        Assert.True(approved.Success, approved.Message);

        Assert.Equal(AgentRunStatuses.Completed, host.Agent.GetRun(run.RunId)!.Status);
        Assert.False(File.Exists(file));
        var verification = Assert.Single(host.Agent.ListVerifications(run.RunId));
        Assert.Equal(AgentVerificationOutcomes.Verified, verification.Outcome);

        var attempt = Assert.Single(host.Agent.ListAttempts(run.RunId));
        Assert.Equal(AgentRollbackStatuses.RollbackSupported, host.Agent.AssessRollback(attempt.AttemptId).Status);

        var rollback = host.Agent.RollbackAttempt(attempt.AttemptId, "user", "повернути файл");
        Assert.Equal(AgentRollbackStatuses.RolledBack, rollback.Status);
        Assert.Equal("restored_from_trash", rollback.Reason);
        Assert.True(File.Exists(file));
        Assert.Equal("потрібно зберегти", await File.ReadAllTextAsync(file, Encoding.UTF8));
        Assert.Equal("RESTORED", host.ScalarText($"SELECT state FROM tool_trash WHERE id='{rollback.RestoreReference}';"));
    }

    // ==================== 10. Відкат: чесні NOT_SUPPORTED / PARTIAL / ROLLBACK_FAILED ====================

    [Fact]
    public async Task Rollback_NotSupported_Partial_AndFailed_AreReportedHonestly()
    {
        using var host = new Wave3Host("wave3-rollback-cases");

        // --- NOT_SUPPORTED для незворотної/зовнішньої дії (system.time) ---
        var timePlan = host.Planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "Час", Activate = true,
            Steps = new[] { new TaskPlanStepInput { Name = "Час", ToolId = "system.time" } }
        });
        var timeRun = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = timePlan.Id });
        Assert.Equal(AgentLoopOutcomes.Completed, (await host.Agent.RunNextStepAsync(timeRun.RunId)).Outcome);
        var timeAttempt = Assert.Single(host.Agent.ListAttempts(timeRun.RunId));

        var assessed = host.Agent.AssessRollback(timeAttempt.AttemptId);
        Assert.Equal(AgentRollbackStatuses.NotSupported, assessed.Status);
        Assert.Equal("no_rollback_mechanism", assessed.Reason);
        var timeRollback = host.Agent.RollbackAttempt(timeAttempt.AttemptId, "user");
        Assert.Equal(AgentRollbackStatuses.NotSupported, timeRollback.Status);
        Assert.Equal(timeRollback.RollbackId, host.Agent.RollbackAttempt(timeAttempt.AttemptId).RollbackId);
        Assert.Single(host.Agent.ListRollbacks(timeRun.RunId));

        // --- NOT_SUPPORTED для перезапису наявного файла (попередній вміст не зберігався) ---
        var file = host.WorkspaceFile("overwrite-me.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "старий вміст", new UTF8Encoding(false));
        var overwritePlan = WritePlan(host.Planner, "overwrite-me.txt", "новий вміст", overwrite: true);
        var overwriteRun = await RunWriteApprovedAsync(host, overwritePlan);
        var overwriteAttempt = Assert.Single(host.Agent.ListAttempts(overwriteRun.RunId));
        var overwriteAssess = host.Agent.AssessRollback(overwriteAttempt.AttemptId);
        Assert.Equal(AgentRollbackStatuses.NotSupported, overwriteAssess.Status);
        Assert.Equal("overwrite_irreversible", overwriteAssess.Reason);
        var overwriteRollback = host.Agent.RollbackAttempt(overwriteAttempt.AttemptId, "user");
        Assert.Equal(AgentRollbackStatuses.NotSupported, overwriteRollback.Status);
        Assert.Equal("новий вміст", await File.ReadAllTextAsync(file, Encoding.UTF8)); // стан не змінено

        // --- PARTIAL: артефакт змінено після кроку (переміщено в кошик, але точний стан кроку не відновлено) ---
        var partialPlan = WritePlan(host.Planner, "modified-after.txt", "12345");
        var partialRun = await RunWriteApprovedAsync(host, partialPlan);
        var partialAttempt = Assert.Single(host.Agent.ListAttempts(partialRun.RunId));
        var partialFile = host.WorkspaceFile("modified-after.txt");
        File.WriteAllText(partialFile, "вміст змінено після кроку", new UTF8Encoding(false));
        Assert.Equal(AgentRollbackStatuses.RollbackSupported, host.Agent.AssessRollback(partialAttempt.AttemptId).Status);
        var partialRollback = host.Agent.RollbackAttempt(partialAttempt.AttemptId, "user");
        Assert.Equal(AgentRollbackStatuses.Partial, partialRollback.Status);
        Assert.Equal("artifact_modified_after_step", partialRollback.Reason);
        Assert.False(string.IsNullOrWhiteSpace(partialRollback.RestoreReference));
        Assert.False(File.Exists(partialFile));
        Assert.Equal("TRASHED", host.ScalarText($"SELECT state FROM tool_trash WHERE id='{partialRollback.RestoreReference}';"));

        // --- ROLLBACK_FAILED: артефакт зник до відкату ---
        var failedPlan = WritePlan(host.Planner, "vanished.txt", "зникне");
        var failedRun = await RunWriteApprovedAsync(host, failedPlan);
        var failedAttempt = Assert.Single(host.Agent.ListAttempts(failedRun.RunId));
        File.Delete(host.WorkspaceFile("vanished.txt"));
        var failedRollback = host.Agent.RollbackAttempt(failedAttempt.AttemptId, "user");
        Assert.Equal(AgentRollbackStatuses.RollbackFailed, failedRollback.Status);
        Assert.Equal(AgentVerificationReasons.ArtifactMissing, failedRollback.Reason);

        // --- NOT_SUPPORTED для невдалої/відхиленої спроби (відкат лише для успішних) ---
        var rejectPlan = WritePlan(host.Planner, "rejected.txt", "не буде створено");
        var rejectRun = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = rejectPlan.Id });
        var wait = await host.Agent.RunNextStepAsync(rejectRun.RunId);
        Assert.Equal(AgentLoopOutcomes.WaitingApproval, wait.Outcome);
        var rejectedReq = host.Broker.ListPendingApprovals().Single();
        Assert.Equal(ToolExecutionStatuses.Rejected, (await host.Broker.RejectAsync(rejectedReq.RequestId, "не потрібно")).Status);
        var rejectedAttempt = Assert.Single(host.Agent.ListAttempts(rejectRun.RunId));
        Assert.Equal(AgentStepAttemptStatuses.Denied, rejectedAttempt.Status);
        var rejectedRollback = host.Agent.RollbackAttempt(rejectedAttempt.AttemptId, "user");
        Assert.Equal(AgentRollbackStatuses.NotSupported, rejectedRollback.Status);
        Assert.Equal("attempt_not_succeeded", rejectedRollback.Reason);
    }

    // ==================== допоміжники для перевірки схеми ====================

    private static int ReadUserVersion(string dbPath)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static long Scalar(string dbPath, string sql)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static string? ScalarText(string dbPath, string sql)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar()?.ToString();
    }

    private static Dictionary<string, string> SchemaSnapshot(string dbPath)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT type, name, COALESCE(sql, '') FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' AND sql IS NOT NULL;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            map[$"{r.GetString(0)}:{r.GetString(1)}"] = r.GetString(2);
        return map;
    }

    private static long ColumnCount(string dbPath, string table, string column)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\");";
        using var r = cmd.ExecuteReader();
        var count = 0;
        while (r.Read())
            if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase)) count++;
        return count;
    }
}
