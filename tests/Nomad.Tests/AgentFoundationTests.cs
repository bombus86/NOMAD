using Microsoft.Data.Sqlite;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Agent;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Tests;

/// <summary>
/// NOMAD AI AGENT ENGINE — WAVE 1 (AGENT FOUNDATION).
/// Перевірки: контракти та стани (AgentRun / AgentStepAttempt / AgentBudget / IAgentOrchestrator),
/// адитивна міграція SQLite v9 → v10 (лише нові таблиці agent_runs / agent_step_attempts),
/// персистентність після повторного відкриття БД, валідність переходів станів,
/// UNKNOWN_OUTCOME як стан спроби (не AgentRun), RECONCILIATION_REQUIRED / WAITING_RESOURCE як стани AgentRun,
/// розділені Anti-Loop ліміти MaxToolRetries і MaxLlmReplans, зв'язка в NomadApplication без зміни наявних сервісів.
/// </summary>
public sealed class AgentFoundationTests
{
    private sealed class FakeClock
    {
        private DateTimeOffset _now;
        public FakeClock(DateTimeOffset start) => _now = start;
        public DateTimeOffset Now() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private static (NomadPaths Paths, NomadLogger Logger) Prepare(TestWorkspace ws)
    {
        var paths = NomadPaths.Discover(ws.Root);
        paths.EnsureLayout();
        return (paths, new NomadLogger(paths, new LoggingConfig()));
    }

    private static string DbPath(TestWorkspace ws) => Path.Combine(ws.Root, "data", "nomad.db");

    private static bool TableExists(string dbPath, string table) =>
        Scalar(dbPath, $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{table}';") == 1;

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

    private static string ScalarText(string dbPath, string sql)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }

    /// <summary>Знімок усіх об'єктів схеми (таблиці, індекси, тригери, view) з їхнім SQL для перевірки адитивності.</summary>
    private static Dictionary<string, string> SchemaSnapshot(string dbPath)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT type || ':' || name, COALESCE(sql, '') FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' ORDER BY type, name;";
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetString(0)] = r.GetString(1);
        return map;
    }

    // ==================== 1. контракти та стани ====================

    [Fact]
    public void Contracts_MatchSpecV03_AndStatusesAreSeparate()
    {
        Assert.Equal(new[]
        {
            "CREATED", "PLANNING", "READY", "RUNNING", "WAITING_APPROVAL", "WAITING_RESOURCE", "PAUSED",
            "VERIFYING", "RECONCILIATION_REQUIRED", "COMPLETED", "FAILED", "CANCELLED", "BUDGET_EXCEEDED", "BLOCKED"
        }, AgentRunStatuses.All);
        Assert.Equal(new[] { "COMPLETED", "FAILED", "CANCELLED", "BUDGET_EXCEEDED", "BLOCKED" }, AgentRunStatuses.Terminal);

        // UNKNOWN_OUTCOME — стан спроби, а не стан AgentRun.
        Assert.Contains("UNKNOWN_OUTCOME", AgentStepAttemptStatuses.All);
        Assert.DoesNotContain("UNKNOWN_OUTCOME", AgentRunStatuses.All);
        Assert.False(AgentRunStatuses.IsKnown(AgentStepAttemptStatuses.UnknownOutcome));
        Assert.True(AgentStepAttemptStatuses.IsKnown(AgentStepAttemptStatuses.UnknownOutcome));
        Assert.True(AgentStepAttemptStatuses.IsTerminal(AgentStepAttemptStatuses.UnknownOutcome));
        Assert.False(AgentStepAttemptStatuses.IsKnown(AgentRunStatuses.ReconciliationRequired));
        Assert.False(AgentStepAttemptStatuses.IsKnown(AgentRunStatuses.WaitingResource));

        // RECONCILIATION_REQUIRED і WAITING_RESOURCE — нетермінальні стани AgentRun.
        Assert.Contains("RECONCILIATION_REQUIRED", AgentRunStatuses.All);
        Assert.Contains("WAITING_RESOURCE", AgentRunStatuses.All);
        Assert.False(AgentRunStatuses.IsTerminal(AgentRunStatuses.ReconciliationRequired));
        Assert.False(AgentRunStatuses.IsTerminal(AgentRunStatuses.WaitingResource));

        // Ініціатор спроби: користувач / правило / шаблон / LLM.
        Assert.Equal(new[] { "user", "rule", "template", "llm" }, AgentInitiatedBy.All);
        Assert.Equal("llm", AgentInitiatedBy.Normalize(" LLM "));
        Assert.Equal("user", AgentInitiatedBy.Normalize(null));
        Assert.Null(AgentInitiatedBy.Normalize("robot"));

        // Бюджети Anti-Loop: розділені ліміти з типовими значеннями.
        var budget = AgentBudget.Default;
        Assert.Equal(AgentBudget.DefaultMaxToolRetries, budget.MaxToolRetries);
        Assert.Equal(AgentBudget.DefaultMaxLlmReplans, budget.MaxLlmReplans);
        Assert.Equal(AgentBudget.DefaultMaxStepsPerRun, budget.MaxStepsPerRun);
        Assert.Equal(AgentBudget.DefaultMaxDurationSeconds, budget.MaxDurationSeconds);

        // Валідність переходів AgentRun.
        Assert.True(AgentRunStatuses.CanTransition("CREATED", "PLANNING"));
        Assert.True(AgentRunStatuses.CanTransition("PLANNING", "READY"));
        Assert.True(AgentRunStatuses.CanTransition("READY", "RUNNING"));
        Assert.True(AgentRunStatuses.CanTransition("RUNNING", "WAITING_APPROVAL"));
        Assert.True(AgentRunStatuses.CanTransition("RUNNING", "WAITING_RESOURCE"));
        Assert.True(AgentRunStatuses.CanTransition("RUNNING", "VERIFYING"));
        Assert.True(AgentRunStatuses.CanTransition("RUNNING", "RECONCILIATION_REQUIRED"));
        Assert.True(AgentRunStatuses.CanTransition("VERIFYING", "COMPLETED"));
        Assert.False(AgentRunStatuses.CanTransition("COMPLETED", "RUNNING"));
        Assert.False(AgentRunStatuses.CanTransition("CANCELLED", "READY"));
        Assert.False(AgentRunStatuses.CanTransition("FAILED", "COMPLETED"));
        Assert.False(AgentRunStatuses.CanTransition("CREATED", "UNKNOWN_OUTCOME"));
        Assert.False(AgentRunStatuses.CanTransition("CREATED", "VERIFYING"));

        // Валідність переходів спроби.
        Assert.True(AgentStepAttemptStatuses.CanTransition("PENDING", "RUNNING"));
        Assert.True(AgentStepAttemptStatuses.CanTransition("RUNNING", "UNKNOWN_OUTCOME"));
        Assert.True(AgentStepAttemptStatuses.CanTransition("UNKNOWN_OUTCOME", "SUCCEEDED"));
        Assert.False(AgentStepAttemptStatuses.CanTransition("UNKNOWN_OUTCOME", "RUNNING"));
        Assert.False(AgentStepAttemptStatuses.CanTransition("SUCCEEDED", "RUNNING"));
        Assert.False(AgentStepAttemptStatuses.CanTransition("CANCELLED", "RUNNING"));
        Assert.True(AgentStepAttemptStatuses.RequiresReconciliationCheck("RUNNING"));
        Assert.True(AgentStepAttemptStatuses.RequiresReconciliationCheck("PENDING"));
        Assert.True(AgentStepAttemptStatuses.RequiresReconciliationCheck("UNKNOWN_OUTCOME"));
        Assert.False(AgentStepAttemptStatuses.RequiresReconciliationCheck("SUCCEEDED"));
    }

    // ==================== 2. адитивна міграція v9 → v10 ====================

    [Fact]
    public void Migration_V10_FromV9_IsAdditive_CreatesAgentTables_AndPreservesV9Data()
    {
        using var ws = new TestWorkspace("agent-migr");
        var (paths, logger) = Prepare(ws);
        using var log = logger;
        var dbPath = DbPath(ws);

        // Створюємо справжню БД схеми v9 (міграції v1..v9).
        var v9Migrations = DatabaseMigrations.All.Where(m => m.Version <= 9).ToList();
        using (var db9 = new NomadDatabase(paths, log, backupBeforeMigration: true, migrations: v9Migrations))
        {
            db9.Initialize();
            Assert.Equal(9, db9.SchemaVersion);
            Assert.Equal(9, ReadUserVersion(dbPath));
            Assert.False(TableExists(dbPath, "agent_runs"));
            Assert.False(TableExists(dbPath, "agent_step_attempts"));
        }

        // Наповнюємо таблиці v9 даними, які мають залишитися незмінними.
        using (var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO task_plans(id, name, description, original_request, goal, status, language, source, version, created_at, updated_at)
                VALUES ('plan_v9', 'План v9', '', 'запит', 'ціль', 'READY', 'uk', 'manual', 1,
                        '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00');
                INSERT INTO task_plan_steps(id, plan_id, number, name, description, expected_result, status, depends_on,
                        required_capabilities, permission_level, actual_result, notes, created_at, updated_at)
                VALUES ('step_v9', 'plan_v9', 1, 'Крок v9', '', '', 'PENDING', '[]', '[]', 'A', '', '',
                        '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00');
                INSERT INTO conversations(id, title, language, created_at, updated_at)
                VALUES ('conv_v9', 'Розмова v9', 'uk', '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00');
                INSERT INTO messages(id, conversation_id, role, content, created_at)
                VALUES ('msg_v9', 'conv_v9', 'user', 'привіт v9', '2026-01-01T00:00:00.0000000+00:00');
                INSERT INTO memory_drafts(id, category, content, created_at, updated_at, source, confidence, status, meta)
                VALUES ('mem_v9', 'USER', 'Факт v9', '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00', 'test', 0.9, 'APPROVED', '{}');
                """;
            cmd.ExecuteNonQuery();
        }
        var before = SchemaSnapshot(dbPath);

        // Штатна міграція v9 → v10 із автоматичним бекапом.
        using (var db10 = new NomadDatabase(paths, log, backupBeforeMigration: true))
        {
            db10.Initialize();
            Assert.Equal(10, db10.SchemaVersion);
            Assert.Equal(10, db10.LatestSchemaVersion);
            Assert.NotNull(db10.LastBackupPath);
            Assert.True(File.Exists(db10.LastBackupPath));
            Assert.Contains("nomad-pre-migration-v9-", Path.GetFileName(db10.LastBackupPath));
            Assert.Equal(9, ReadUserVersion(db10.LastBackupPath!));
        }

        Assert.Equal(10, ReadUserVersion(dbPath));
        Assert.True(TableExists(dbPath, "agent_runs"));
        Assert.True(TableExists(dbPath, "agent_step_attempts"));

        // Усі об'єкти схеми v9 залишилися незмінними (той самий SQL, жоден не видалено).
        var after = SchemaSnapshot(dbPath);
        foreach (var (key, sql) in before)
            Assert.True(after.TryGetValue(key, out var afterSql) && afterSql == sql, $"Об'єкт схеми v9 змінено або видалено: {key}");

        // Дані v9 збережені.
        Assert.Equal("План v9", ScalarText(dbPath, "SELECT name FROM task_plans WHERE id='plan_v9';"));
        Assert.Equal(1, Scalar(dbPath, "SELECT COUNT(*) FROM task_plan_steps WHERE plan_id='plan_v9';"));
        Assert.Equal("привіт v9", ScalarText(dbPath, "SELECT content FROM messages WHERE id='msg_v9';"));
        Assert.Equal("Факт v9", ScalarText(dbPath, "SELECT content FROM memory_drafts WHERE id='mem_v9';"));
        Assert.Equal(1, Scalar(dbPath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='tool_trash';"));

        // Нові таблиці v10 мають очікувані ключові стовпці.
        foreach (var col in new[] { "id", "parent_run_id", "agent_role", "active_plan_id", "status", "stop_reason",
                     "max_tool_retries", "max_llm_replans", "max_steps_per_run", "max_duration_seconds",
                     "tool_retries_used", "llm_replans_used", "steps_used", "created_at", "updated_at", "started_at", "completed_at" })
            Assert.Equal(1, ColumnCount(dbPath, "agent_runs", col));
        foreach (var col in new[] { "id", "run_id", "plan_id", "step_id", "attempt_number", "idempotency_key", "initiated_by",
                     "status", "error_code", "started_at", "completed_at", "result_reference", "created_at", "updated_at" })
            Assert.Equal(1, ColumnCount(dbPath, "agent_step_attempts", col));

        // Повторний Initialize на v10 — без помилок і без повторної міграції.
        using (var db10Again = new NomadDatabase(paths, log))
        {
            db10Again.Initialize();
            Assert.Equal(10, db10Again.SchemaVersion);
        }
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

    // ==================== 3. персистентність після повторного відкриття БД ====================

    [Fact]
    public void CreateRun_And_RecordAttempt_PersistAcrossDatabaseReopen()
    {
        using var ws = new TestWorkspace("agent-persist");
        var (paths, logger) = Prepare(ws);
        using var log = logger;

        string runId, attemptId;
        using (var db = new NomadDatabase(paths, log))
        {
            db.Initialize();
            var agent = new AgentFoundationService(db, log);
            var run = agent.CreateRun(new AgentRunCreateInput
            {
                AgentRole = "assistant",
                ActivePlanId = "plan_1",
                Budget = new AgentBudget { MaxToolRetries = 1, MaxLlmReplans = 3, MaxStepsPerRun = 10, MaxDurationSeconds = 120 }
            });
            runId = run.RunId;
            Assert.StartsWith("run_", runId);
            Assert.Equal(AgentRunStatuses.Created, run.Status);
            Assert.Equal(AgentRunStatuses.Created, agent.GetRun(runId)!.Status);
            Assert.Null(run.ParentRunId);

            var attempt = agent.RecordAttempt(new AgentStepAttemptInput
            {
                RunId = runId,
                PlanId = "plan_1",
                StepId = "step_1",
                IdempotencyKey = "idem-1",
                InitiatedBy = AgentInitiatedBy.Llm,
                Status = AgentStepAttemptStatuses.Running
            });
            attemptId = attempt.AttemptId;
            Assert.StartsWith("att_", attemptId);
            Assert.Equal(1, attempt.AttemptNumber);
            Assert.Equal("llm", attempt.InitiatedBy);
            Assert.False(string.IsNullOrWhiteSpace(attempt.StartedAt));
            Assert.Null(attempt.CompletedAt);
        }

        // Повторне відкриття БД: створені AgentRun та AgentStepAttempt збережені.
        using (var db2 = new NomadDatabase(paths, log))
        {
            db2.Initialize();
            var agent2 = new AgentFoundationService(db2, log);
            var run = agent2.GetRun(runId);
            Assert.NotNull(run);
            Assert.Equal("assistant", run!.AgentRole);
            Assert.Equal("plan_1", run.ActivePlanId);
            Assert.Equal(AgentRunStatuses.Created, run.Status);
            Assert.Equal(1, run.Budget.MaxToolRetries);
            Assert.Equal(3, run.Budget.MaxLlmReplans);
            Assert.Equal(10, run.Budget.MaxStepsPerRun);
            Assert.Equal(120, run.Budget.MaxDurationSeconds);
            Assert.Equal(1, run.StepsUsed);
            Assert.Equal(0, run.ToolRetriesUsed);
            Assert.Equal(0, run.LlmReplansUsed);

            var attempt = agent2.GetAttempt(attemptId);
            Assert.NotNull(attempt);
            Assert.Equal(runId, attempt!.RunId);
            Assert.Equal("plan_1", attempt.PlanId);
            Assert.Equal("step_1", attempt.StepId);
            Assert.Equal("idem-1", attempt.IdempotencyKey);
            Assert.Equal("llm", attempt.InitiatedBy);
            Assert.Equal(AgentStepAttemptStatuses.Running, attempt.Status);
            Assert.Single(agent2.ListAttempts(runId));
            Assert.Single(agent2.ListRuns());
            Assert.Single(agent2.ListRuns(AgentRunStatuses.Created));
            Assert.Empty(agent2.ListRuns(AgentRunStatuses.Completed));
            Assert.Null(agent2.GetRun("run_missing"));
            Assert.Null(agent2.GetAttempt("att_missing"));
        }
    }

    // ==================== 4. життєвий цикл AgentRun ====================

    [Fact]
    public void RunLifecycle_ValidTransitions_SetTimestamps_AndInvalidTransitionsRejected()
    {
        using var ws = new TestWorkspace("agent-life");
        var (paths, logger) = Prepare(ws);
        using var log = logger;
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));

        using var db = new NomadDatabase(paths, log);
        db.Initialize();
        var agent = new AgentFoundationService(db, log, clock: clock.Now);

        var run = agent.CreateRun();
        Assert.Equal(AgentRunStatuses.Created, run.Status);
        Assert.Null(run.StartedAt);
        Assert.Null(run.CompletedAt);

        clock.Advance(TimeSpan.FromSeconds(5));
        var planning = agent.TransitionRun(run.RunId, AgentRunStatuses.Planning);
        Assert.Equal(AgentRunStatuses.Planning, planning.Status);
        Assert.NotNull(planning.StartedAt);
        Assert.Null(planning.CompletedAt);

        clock.Advance(TimeSpan.FromSeconds(5));
        agent.TransitionRun(run.RunId, AgentRunStatuses.Ready);
        clock.Advance(TimeSpan.FromSeconds(5));
        var running = agent.TransitionRun(run.RunId, AgentRunStatuses.Running);
        Assert.Equal(AgentRunStatuses.Running, running.Status);
        Assert.Equal(planning.StartedAt, running.StartedAt);
        Assert.Null(running.CompletedAt);

        // WAITING_RESOURCE — нетермінальний стан AgentRun (очікування ресурсу без обриву).
        clock.Advance(TimeSpan.FromSeconds(5));
        var waiting = agent.TransitionRun(run.RunId, AgentRunStatuses.WaitingResource, "очікування вільної RAM");
        Assert.Equal(AgentRunStatuses.WaitingResource, waiting.Status);
        Assert.False(AgentRunStatuses.IsTerminal(waiting.Status));
        Assert.Null(waiting.CompletedAt);

        agent.TransitionRun(run.RunId, AgentRunStatuses.Running);
        agent.TransitionRun(run.RunId, AgentRunStatuses.Verifying);
        clock.Advance(TimeSpan.FromSeconds(5));
        var completed = agent.TransitionRun(run.RunId, AgentRunStatuses.Completed, "мету досягнуто");
        Assert.Equal(AgentRunStatuses.Completed, completed.Status);
        Assert.NotNull(completed.CompletedAt);
        Assert.Equal("мету досягнуто", completed.StopReason);
        Assert.True(AgentRunStatuses.IsTerminal(completed.Status));
        Assert.Equal(completed.StartedAt, planning.StartedAt);

        // Термінальний стан не має вихідних переходів; стан у БД не змінився.
        var ex = Assert.Throws<NomadException>(() => agent.TransitionRun(run.RunId, AgentRunStatuses.Running));
        Assert.Equal(NomadErrorCodes.AgentInvalidTransition, ex.Error.Code);
        Assert.Equal(AgentRunStatuses.Completed, agent.GetRun(run.RunId)!.Status);

        // Невідомий статус відхиляється.
        var exStatus = Assert.Throws<NomadException>(() => agent.TransitionRun(run.RunId, "DONE"));
        Assert.Equal(NomadErrorCodes.AgentInvalidStatus, exStatus.Error.Code);

        // Невідомий запуск.
        var exRun = Assert.Throws<NomadException>(() => agent.TransitionRun("run_missing", AgentRunStatuses.Planning));
        Assert.Equal(NomadErrorCodes.AgentRunNotFound, exRun.Error.Code);
    }

    [Fact]
    public void RequestStop_CancelsRun_WithReason_AndIsIdempotent()
    {
        using var ws = new TestWorkspace("agent-stop");
        var (paths, logger) = Prepare(ws);
        using var log = logger;

        using var db = new NomadDatabase(paths, log);
        db.Initialize();
        var agent = new AgentFoundationService(db, log);

        var run = agent.CreateRun();
        agent.TransitionRun(run.RunId, AgentRunStatuses.Planning);
        agent.TransitionRun(run.RunId, AgentRunStatuses.Ready);
        agent.TransitionRun(run.RunId, AgentRunStatuses.Running);

        var stopped = agent.RequestStop(run.RunId, "користувач скасував");
        Assert.Equal(AgentRunStatuses.Cancelled, stopped.Status);
        Assert.Equal("користувач скасував", stopped.StopReason);
        Assert.NotNull(stopped.CompletedAt);
        Assert.True(AgentRunStatuses.IsTerminal(stopped.Status));

        // Повторна зупинка ідемпотентна: стан і причина не перезаписуються.
        var again = agent.RequestStop(run.RunId, "інша причина");
        Assert.Equal(AgentRunStatuses.Cancelled, again.Status);
        Assert.Equal("користувач скасував", again.StopReason);
        Assert.Equal(stopped.CompletedAt, again.CompletedAt);

        // Після скасування переходи заборонені, а нові спроби не фіксуються.
        var ex = Assert.Throws<NomadException>(() => agent.TransitionRun(run.RunId, AgentRunStatuses.Running));
        Assert.Equal(NomadErrorCodes.AgentInvalidTransition, ex.Error.Code);
        var exAttempt = Assert.Throws<NomadException>(() => agent.RecordAttempt(new AgentStepAttemptInput { RunId = run.RunId }));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, exAttempt.Error.Code);

        // Зупинка запуску вже в термінальному стані COMPLETED не змінює його.
        var run2 = agent.CreateRun();
        agent.TransitionRun(run2.RunId, AgentRunStatuses.Running);
        var completed = agent.TransitionRun(run2.RunId, AgentRunStatuses.Completed, "готово");
        var notCancelled = agent.RequestStop(run2.RunId, "пізній запит");
        Assert.Equal(AgentRunStatuses.Completed, notCancelled.Status);
        Assert.Equal("готово", notCancelled.StopReason);
        Assert.Equal(completed.CompletedAt, notCancelled.CompletedAt);

        var exMissing = Assert.Throws<NomadException>(() => agent.RequestStop("run_missing"));
        Assert.Equal(NomadErrorCodes.AgentRunNotFound, exMissing.Error.Code);
    }

    // ==================== 5. UNKNOWN_OUTCOME і RECONCILIATION_REQUIRED ====================

    [Fact]
    public void UnknownOutcome_IsAttemptState_NotRunState_RunEntersReconciliationRequired()
    {
        using var ws = new TestWorkspace("agent-unknown");
        var (paths, logger) = Prepare(ws);
        using var log = logger;

        using var db = new NomadDatabase(paths, log);
        db.Initialize();
        var agent = new AgentFoundationService(db, log);

        var run = agent.CreateRun();
        agent.TransitionRun(run.RunId, AgentRunStatuses.Planning);
        agent.TransitionRun(run.RunId, AgentRunStatuses.Ready);
        agent.TransitionRun(run.RunId, AgentRunStatuses.Running);

        // UNKNOWN_OUTCOME — стан спроби, а не AgentRun.
        Assert.True(AgentStepAttemptStatuses.IsKnown(AgentStepAttemptStatuses.UnknownOutcome));
        Assert.False(AgentRunStatuses.IsKnown(AgentStepAttemptStatuses.UnknownOutcome));
        Assert.DoesNotContain(AgentStepAttemptStatuses.UnknownOutcome, AgentRunStatuses.All);

        var attempt = agent.RecordAttempt(new AgentStepAttemptInput
        {
            RunId = run.RunId,
            StepId = "step_1",
            InitiatedBy = "rule",
            Status = AgentStepAttemptStatuses.Running
        });
        var unknown = agent.UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.UnknownOutcome, errorCode: "PROCESS_LOST");
        Assert.Equal(AgentStepAttemptStatuses.UnknownOutcome, unknown.Status);
        Assert.Equal("PROCESS_LOST", unknown.ErrorCode);
        Assert.NotNull(unknown.CompletedAt);

        // Після неоднозначної спроби запуск переходить у RECONCILIATION_REQUIRED (стан AgentRun).
        var reconciliation = agent.TransitionRun(run.RunId, AgentRunStatuses.ReconciliationRequired, "спроба з UNKNOWN_OUTCOME");
        Assert.Equal(AgentRunStatuses.ReconciliationRequired, reconciliation.Status);
        Assert.False(AgentRunStatuses.IsTerminal(reconciliation.Status));
        Assert.Null(reconciliation.CompletedAt);

        // Спроба з UNKNOWN_OUTCOME не перезапускається: лише явна звірка змінює її стан.
        var ex = Assert.Throws<NomadException>(() => agent.UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Running));
        Assert.Equal(NomadErrorCodes.AgentInvalidTransition, ex.Error.Code);

        // Явна звірка: підтверджено невдачу → FAILED із кодом помилки.
        var resolved = agent.UpdateAttemptStatus(attempt.AttemptId, AgentStepAttemptStatuses.Failed, errorCode: "TOOL_TIMEOUT");
        Assert.Equal(AgentStepAttemptStatuses.Failed, resolved.Status);
        Assert.Equal("TOOL_TIMEOUT", resolved.ErrorCode);
        Assert.Equal(unknown.CompletedAt, resolved.CompletedAt);

        // Запуск із RECONCILIATION_REQUIRED може бути явно завершений або скасований.
        var cancelled = agent.RequestStop(run.RunId, "звірка: операція не відбулася");
        Assert.Equal(AgentRunStatuses.Cancelled, cancelled.Status);
        Assert.Equal("звірка: операція не відбулася", cancelled.StopReason);

        // Термінальний FAILED/COMPLETED не є єдиними термінальними станами.
        Assert.True(AgentRunStatuses.IsTerminal(AgentRunStatuses.BudgetExceeded));
        Assert.True(AgentRunStatuses.IsTerminal(AgentRunStatuses.Blocked));
        Assert.True(AgentRunStatuses.IsTerminal(AgentRunStatuses.Failed));
    }

    // ==================== 6. ідемпотентність і нумерація спроб ====================

    [Fact]
    public void RecordAttempt_IdempotencyKey_PreventsDuplicates_AndNumbersAttempts()
    {
        using var ws = new TestWorkspace("agent-attempt");
        var (paths, logger) = Prepare(ws);
        using var log = logger;

        using var db = new NomadDatabase(paths, log);
        db.Initialize();
        var agent = new AgentFoundationService(db, log);
        var run = agent.CreateRun();

        var a1 = agent.RecordAttempt(new AgentStepAttemptInput
        {
            RunId = run.RunId, PlanId = "p1", StepId = "s1", IdempotencyKey = "key-1",
            InitiatedBy = "llm", Status = AgentStepAttemptStatuses.Running
        });
        var duplicate = agent.RecordAttempt(new AgentStepAttemptInput
        {
            RunId = run.RunId, PlanId = "p1", StepId = "s1", IdempotencyKey = "key-1",
            InitiatedBy = "llm", Status = AgentStepAttemptStatuses.Running
        });
        Assert.Equal(a1.AttemptId, duplicate.AttemptId);
        Assert.Single(agent.ListAttempts(run.RunId));
        Assert.Equal(1, agent.GetRun(run.RunId)!.StepsUsed);

        // Автонумерація в межах (run, plan, step); типовий статус PENDING, ініціатор user.
        var a2 = agent.RecordAttempt(new AgentStepAttemptInput { RunId = run.RunId, PlanId = "p1", StepId = "s1" });
        Assert.Equal(2, a2.AttemptNumber);
        Assert.Equal(AgentStepAttemptStatuses.Pending, a2.Status);
        Assert.Equal(AgentInitiatedBy.User, a2.InitiatedBy);
        Assert.Equal("", a2.IdempotencyKey);

        var otherStep = agent.RecordAttempt(new AgentStepAttemptInput { RunId = run.RunId, PlanId = "p1", StepId = "s2" });
        Assert.Equal(1, otherStep.AttemptNumber);
        Assert.Equal(3, agent.GetRun(run.RunId)!.StepsUsed);

        // Порядок спроб у списку — хронологічний.
        var all = agent.ListAttempts(run.RunId);
        Assert.Equal(3, all.Count);
        Assert.Contains(all, a => a.AttemptId == a1.AttemptId);
        Assert.Contains(all, a => a.AttemptId == a2.AttemptId);
        Assert.Contains(all, a => a.AttemptId == otherStep.AttemptId);
        Assert.Empty(agent.ListAttempts("run_missing"));

        // Оновлення статусу спроби: CompletedAt для термінального, невідомий статус і невалідний перехід відхиляються.
        var succeeded = agent.UpdateAttemptStatus(a1.AttemptId, AgentStepAttemptStatuses.Succeeded, resultReference: "tool_request:req_1");
        Assert.Equal(AgentStepAttemptStatuses.Succeeded, succeeded.Status);
        Assert.Equal("tool_request:req_1", succeeded.ResultReference);
        Assert.NotNull(succeeded.CompletedAt);

        var exStatus = Assert.Throws<NomadException>(() => agent.UpdateAttemptStatus(a1.AttemptId, "DONE"));
        Assert.Equal(NomadErrorCodes.AgentInvalidStatus, exStatus.Error.Code);
        var exTransition = Assert.Throws<NomadException>(() => agent.UpdateAttemptStatus(a1.AttemptId, AgentStepAttemptStatuses.Running));
        Assert.Equal(NomadErrorCodes.AgentInvalidTransition, exTransition.Error.Code);
        var exMissing = Assert.Throws<NomadException>(() => agent.UpdateAttemptStatus("att_missing", AgentStepAttemptStatuses.Running));
        Assert.Equal(NomadErrorCodes.AgentAttemptNotFound, exMissing.Error.Code);

        // Невалідні вхідні дані.
        var exInit = Assert.Throws<NomadException>(() => agent.RecordAttempt(new AgentStepAttemptInput { RunId = run.RunId, InitiatedBy = "robot" }));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, exInit.Error.Code);
        var exInitialStatus = Assert.Throws<NomadException>(() => agent.RecordAttempt(new AgentStepAttemptInput { RunId = run.RunId, Status = AgentStepAttemptStatuses.Succeeded }));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, exInitialStatus.Error.Code);
        var exNoRun = Assert.Throws<NomadException>(() => agent.RecordAttempt(new AgentStepAttemptInput { RunId = "" }));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, exNoRun.Error.Code);
        var exMissingRun = Assert.Throws<NomadException>(() => agent.RecordAttempt(new AgentStepAttemptInput { RunId = "run_missing" }));
        Assert.Equal(NomadErrorCodes.AgentRunNotFound, exMissingRun.Error.Code);
    }

    // ==================== 7. розділені ліміти Anti-Loop ====================

    [Fact]
    public void Budgets_ToolRetries_And_LlmReplans_AreCheckedSeparately()
    {
        using var ws = new TestWorkspace("agent-budget");
        var (paths, logger) = Prepare(ws);
        using var log = logger;

        using var db = new NomadDatabase(paths, log);
        db.Initialize();
        var agent = new AgentFoundationService(db, log);

        var run = agent.CreateRun(new AgentRunCreateInput
        {
            Budget = new AgentBudget { MaxToolRetries = 1, MaxLlmReplans = 2, MaxStepsPerRun = 10, MaxDurationSeconds = 300 }
        });

        var tool = agent.CheckToolRetryBudget(run.RunId);
        Assert.True(tool.Allowed);
        Assert.Equal(AgentBudgetDimensions.ToolRetry, tool.Dimension);
        Assert.Equal(0, tool.Used);
        Assert.Equal(1, tool.Limit);
        Assert.Null(tool.Code);

        var llm = agent.CheckLlmReplanBudget(run.RunId);
        Assert.True(llm.Allowed);
        Assert.Equal(AgentBudgetDimensions.LlmReplan, llm.Dimension);
        Assert.Equal(0, llm.Used);
        Assert.Equal(2, llm.Limit);
        Assert.Null(llm.Code);

        // Вичерпуємо ЛИШЕ ліміт повторів інструмента (1 із 1).
        var consumeTool1 = agent.TryConsumeToolRetry(run.RunId);
        Assert.True(consumeTool1.Allowed);
        Assert.Equal(1, consumeTool1.Used);
        Assert.Equal(AgentBudgetDimensions.ToolRetry, consumeTool1.Dimension);
        Assert.Null(consumeTool1.Code);

        var consumeTool2 = agent.TryConsumeToolRetry(run.RunId);
        Assert.False(consumeTool2.Allowed);
        Assert.Equal(1, consumeTool2.Used);
        Assert.Equal(AgentBudgetCodes.ToolRetriesExceeded, consumeTool2.Code);
        Assert.Equal(AgentBudgetDimensions.ToolRetry, consumeTool2.Dimension);

        // Ліміт LLM-перепланувань не змінився: він перевіряється окремо.
        var llmAfterTool = agent.CheckLlmReplanBudget(run.RunId);
        Assert.True(llmAfterTool.Allowed);
        Assert.Equal(0, llmAfterTool.Used);
        Assert.Equal(0, agent.GetRun(run.RunId)!.LlmReplansUsed);

        var replan1 = agent.TryConsumeLlmReplan(run.RunId);
        Assert.True(replan1.Allowed);
        Assert.Equal(1, replan1.Used);
        var replan2 = agent.TryConsumeLlmReplan(run.RunId);
        Assert.True(replan2.Allowed);
        Assert.Equal(2, replan2.Used);
        var replan3 = agent.TryConsumeLlmReplan(run.RunId);
        Assert.False(replan3.Allowed);
        Assert.Equal(2, replan3.Used);
        Assert.Equal(AgentBudgetCodes.LlmReplansExceeded, replan3.Code);
        Assert.Equal(AgentBudgetDimensions.LlmReplan, replan3.Dimension);

        // Лічильники незалежні й збережені в agent_runs.
        var stored = agent.GetRun(run.RunId)!;
        Assert.Equal(1, stored.ToolRetriesUsed);
        Assert.Equal(2, stored.LlmReplansUsed);
        Assert.Equal(1, stored.Budget.MaxToolRetries);
        Assert.Equal(2, stored.Budget.MaxLlmReplans);

        // Тепер вичерпано обидва ліміти; кожен вимір повертає власний код.
        Assert.Equal(AgentBudgetCodes.ToolRetriesExceeded, agent.CheckToolRetryBudget(run.RunId).Code);
        Assert.Equal(AgentBudgetCodes.LlmReplansExceeded, agent.CheckLlmReplanBudget(run.RunId).Code);
        Assert.NotEqual(AgentBudgetCodes.ToolRetriesExceeded, AgentBudgetCodes.LlmReplansExceeded);

        // Симетрична перевірка: вичерпаний ліміт LLM-перепланувань НЕ блокує повтори інструмента.
        var run2 = agent.CreateRun(new AgentRunCreateInput
        {
            Budget = new AgentBudget { MaxToolRetries = 1, MaxLlmReplans = 0 }
        });
        var llmZero = agent.CheckLlmReplanBudget(run2.RunId);
        Assert.False(llmZero.Allowed);
        Assert.Equal(AgentBudgetCodes.LlmReplansExceeded, llmZero.Code);
        Assert.True(agent.CheckToolRetryBudget(run2.RunId).Allowed);
        Assert.True(agent.TryConsumeToolRetry(run2.RunId).Allowed);
        Assert.False(agent.CheckToolRetryBudget(run2.RunId).Allowed);
        Assert.Equal(0, agent.GetRun(run2.RunId)!.LlmReplansUsed);

        // Лічильники зберігаються після повторного відкриття БД.
        using var db2 = new NomadDatabase(paths, log);
        db2.Initialize();
        var agent2 = new AgentFoundationService(db2, log);
        Assert.Equal(1, agent2.GetRun(run.RunId)!.ToolRetriesUsed);
        Assert.Equal(2, agent2.GetRun(run.RunId)!.LlmReplansUsed);
        Assert.Equal(AgentBudgetCodes.ToolRetriesExceeded, agent2.CheckToolRetryBudget(run.RunId).Code);
    }

    [Fact]
    public void RunBudget_ChecksSteps_AndDuration()
    {
        using var ws = new TestWorkspace("agent-runbudget");
        var (paths, logger) = Prepare(ws);
        using var log = logger;
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));

        using var db = new NomadDatabase(paths, log);
        db.Initialize();
        var agent = new AgentFoundationService(db, log, clock: clock.Now);

        var run = agent.CreateRun(new AgentRunCreateInput
        {
            Budget = new AgentBudget { MaxStepsPerRun = 2, MaxDurationSeconds = 60 }
        });
        var initial = agent.CheckRunBudget(run.RunId);
        Assert.True(initial.Allowed);
        Assert.Equal(AgentBudgetDimensions.Run, initial.Dimension);

        agent.TransitionRun(run.RunId, AgentRunStatuses.Planning);
        agent.RecordAttempt(new AgentStepAttemptInput { RunId = run.RunId, StepId = "s1" });
        Assert.True(agent.CheckRunBudget(run.RunId).Allowed);
        agent.RecordAttempt(new AgentStepAttemptInput { RunId = run.RunId, StepId = "s2" });

        var steps = agent.CheckRunBudget(run.RunId);
        Assert.False(steps.Allowed);
        Assert.Equal(AgentBudgetDimensions.Steps, steps.Dimension);
        Assert.Equal(2, steps.Used);
        Assert.Equal(2, steps.Limit);
        Assert.Equal(AgentBudgetCodes.StepsExceeded, steps.Code);

        // Окремий запуск: перевірка бюджету тривалості (без витрачених кроків).
        var run2 = agent.CreateRun(new AgentRunCreateInput
        {
            Budget = new AgentBudget { MaxStepsPerRun = 10, MaxDurationSeconds = 60 }
        });
        agent.TransitionRun(run2.RunId, AgentRunStatuses.Planning);
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True(agent.CheckRunBudget(run2.RunId).Allowed);
        clock.Advance(TimeSpan.FromSeconds(2));
        var duration = agent.CheckRunBudget(run2.RunId);
        Assert.False(duration.Allowed);
        Assert.Equal(AgentBudgetDimensions.Duration, duration.Dimension);
        Assert.Equal(61, duration.Used);
        Assert.Equal(60, duration.Limit);
        Assert.Equal(AgentBudgetCodes.DurationExceeded, duration.Code);

        // Перевірка бюджету невідомого запуску.
        var ex = Assert.Throws<NomadException>(() => agent.CheckToolRetryBudget("run_missing"));
        Assert.Equal(NomadErrorCodes.AgentRunNotFound, ex.Error.Code);
        Assert.Equal(NomadErrorCodes.AgentRunNotFound,
            Assert.Throws<NomadException>(() => agent.CheckLlmReplanBudget("run_missing")).Error.Code);
        Assert.Equal(NomadErrorCodes.AgentRunNotFound,
            Assert.Throws<NomadException>(() => agent.CheckRunBudget("run_missing")).Error.Code);
        Assert.Equal(NomadErrorCodes.AgentRunNotFound,
            Assert.Throws<NomadException>(() => agent.TryConsumeToolRetry("run_missing")).Error.Code);
        Assert.Equal(NomadErrorCodes.AgentRunNotFound,
            Assert.Throws<NomadException>(() => agent.TryConsumeLlmReplan("run_missing")).Error.Code);
    }

    [Fact]
    public void CreateRun_Validation_RejectsInvalidBudget_AndMissingParent()
    {
        using var ws = new TestWorkspace("agent-valid");
        var (paths, logger) = Prepare(ws);
        using var log = logger;

        using var db = new NomadDatabase(paths, log);
        db.Initialize();
        var agent = new AgentFoundationService(db, log);

        var negativeRetries = Assert.Throws<NomadException>(() =>
            agent.CreateRun(new AgentRunCreateInput { Budget = new AgentBudget { MaxToolRetries = -1 } }));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, negativeRetries.Error.Code);

        var negativeReplans = Assert.Throws<NomadException>(() =>
            agent.CreateRun(new AgentRunCreateInput { Budget = new AgentBudget { MaxLlmReplans = -1 } }));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, negativeReplans.Error.Code);

        var zeroSteps = Assert.Throws<NomadException>(() =>
            agent.CreateRun(new AgentRunCreateInput { Budget = new AgentBudget { MaxStepsPerRun = 0 } }));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, zeroSteps.Error.Code);

        var zeroDuration = Assert.Throws<NomadException>(() =>
            agent.CreateRun(new AgentRunCreateInput { Budget = new AgentBudget { MaxDurationSeconds = 0 } }));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, zeroDuration.Error.Code);

        var missingParent = Assert.Throws<NomadException>(() =>
            agent.CreateRun(new AgentRunCreateInput { ParentRunId = "run_missing" }));
        Assert.Equal(NomadErrorCodes.AgentRunNotFound, missingParent.Error.Code);

        // Жоден невалідний виклик не створив запис у agent_runs.
        Assert.Empty(agent.ListRuns());

        // Заділ під рівень C: дочірній запуск із наявним ParentRunId зберігається.
        var parent = agent.CreateRun();
        var child = agent.CreateRun(new AgentRunCreateInput { ParentRunId = parent.RunId, AgentRole = "worker" });
        Assert.Equal(parent.RunId, child.ParentRunId);
        Assert.Equal("worker", child.AgentRole);
        Assert.Equal(2, agent.ListRuns().Count);
        Assert.Equal(child.RunId, agent.ListRuns(limit: 1)[0].RunId);

        // Невідомий фільтр статусу в ListRuns відхиляється.
        var exFilter = Assert.Throws<NomadException>(() => agent.ListRuns("DONE"));
        Assert.Equal(NomadErrorCodes.AgentInvalidStatus, exFilter.Error.Code);
    }

    // ==================== 8. інтеграція в NomadApplication ====================

    [Fact]
    public async Task NomadApplication_WiresAgentFoundation_WithExistingServices_AndRunPersistsAcrossRestart()
    {
        using var ws = new TestWorkspace("agent-app");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());

        string runId, attemptId, planId;
        using (var app = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            Assert.Equal(10, app.Database.SchemaVersion);
            Assert.NotNull(app.AgentFoundation);
            Assert.Same(app.TaskPlanner, app.AgentFoundation!.TaskPlanner);
            Assert.Same(app.ToolBroker, app.AgentFoundation.ToolBroker);
            Assert.NotNull(app.ToolBroker);
            Assert.True(app.ToolBroker!.Registry.Exists("system.info"));

            // Політики безпеки не змінені.
            Assert.False(app.Config.ToolBroker.AllowShell);
            Assert.False(app.Config.ToolBroker.AllowExternalExecutables);
            Assert.False(app.Config.ToolBroker.AllowPerception);
            Assert.True(app.Config.ToolBroker.RequireApprovalForWrites);

            // Наявний Task Planner працює як раніше (ручний план без LLM).
            var plan = app.TaskPlanner!.CreatePlan(new TaskPlanCreateInput
            {
                Name = "План перевірки Agent Foundation",
                Steps = new[] { new TaskPlanStepInput { Name = "Крок 1" } }
            });
            planId = plan.Id;
            Assert.Single(plan.Steps);
            Assert.Equal(PlanSources.Manual, plan.Source);
            var stepStatusBefore = plan.Steps[0].Status;

            // Agent Foundation створює запуск, прив'язаний до наявного плану, і фіксує спробу.
            var run = app.AgentFoundation.CreateRun(new AgentRunCreateInput { ActivePlanId = planId });
            runId = run.RunId;
            Assert.Equal(planId, run.ActivePlanId);
            app.AgentFoundation.TransitionRun(runId, AgentRunStatuses.Planning);
            app.AgentFoundation.TransitionRun(runId, AgentRunStatuses.Ready);
            app.AgentFoundation.TransitionRun(runId, AgentRunStatuses.Running);
            var attempt = app.AgentFoundation.RecordAttempt(new AgentStepAttemptInput
            {
                RunId = runId, PlanId = planId, StepId = plan.Steps[0].Id, InitiatedBy = AgentInitiatedBy.Template
            });
            attemptId = attempt.AttemptId;

            // Створення запуску/спроби не виконує кроків плану: статус кроку не змінився, інструмент не виконувався.
            var planAfter = app.TaskPlanner.GetPlan(planId);
            Assert.Equal(stepStatusBefore, planAfter.Steps[0].Status);
            Assert.Null(planAfter.Steps[0].ExecutionStatus);
            Assert.Null(planAfter.Steps[0].ToolId);
        }

        // Повторний запуск застосунку: схема v10, планер працює.
        // Wave 2 (Startup Reconciliation): незавершений AgentRun у RUNNING переводиться в RECONCILIATION_REQUIRED,
        // а його незавершена спроба (PENDING) — в UNKNOWN_OUTCOME; автопоновлення виконання не відбувається.
        using (var app2 = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            Assert.Equal(10, app2.Database.SchemaVersion);
            Assert.NotNull(app2.AgentFoundation);
            var run = app2.AgentFoundation!.GetRun(runId);
            Assert.NotNull(run);
            Assert.Equal(AgentRunStatuses.ReconciliationRequired, run!.Status);
            Assert.Equal(AgentStopReasons.StaleOperationAfterRestart, run.StopReason);
            Assert.Equal(planId, run.ActivePlanId);
            Assert.NotNull(run.StartedAt);
            var attempt = app2.AgentFoundation.GetAttempt(attemptId);
            Assert.NotNull(attempt);
            Assert.Equal(planId, attempt!.PlanId);
            Assert.Equal("template", attempt.InitiatedBy);
            Assert.Equal(AgentStepAttemptStatuses.UnknownOutcome, attempt.Status);
            Assert.Equal(AgentAttemptErrorCodes.StaleOperationAfterRestart, attempt.ErrorCode);
            Assert.NotNull(attempt.CompletedAt);
            Assert.Equal(planId, app2.TaskPlanner!.GetPlan(planId).Id);
            Assert.Empty(app2.AgentFoundation.ListRuns(AgentRunStatuses.Completed));
            // Без явної звірки цикл не виконує кроків і не змінює стан.
            var blocked = await app2.AgentFoundation.ExecuteLoopAsync(runId);
            Assert.Equal(AgentLoopOutcomes.ReconciliationRequired, blocked.Outcome);
            Assert.Equal(AgentRunStatuses.ReconciliationRequired, blocked.RunStatus);
        }
    }
}
