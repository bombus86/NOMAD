using System.Text.Json.Nodes;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Agent;
using Nomad.Chat.Tools;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Tests;

/// <summary>
/// NOMAD AI AGENT ENGINE — WAVE 2 (MANAGED EXECUTION LOOP).
/// Перевірки: послідовне виконання кроків плану в межах AgentBudget поверх наявних
/// TaskPlannerService і ToolBrokerService; ідемпотентність за IdempotencyKey (підтверджений крок
/// не виконується повторно); контрольовані повтори інструмента (MaxToolRetries); завислі спроби
/// після рестарту → UNKNOWN_OUTCOME + AgentRun RECONCILIATION_REQUIRED без автопоновлення;
/// явні рішення звірки (confirm / retry з новим AttemptId / cancel); WAITING_APPROVAL
/// (approve / reject / cancel / expire) і WAITING_RESOURCE без зациклення; блокування та скасування.
/// Усі тести працюють лише в ізольованих тимчасових коренях TestWorkspace (BL-95).
/// </summary>
public sealed class AgentExecutionLoopTests
{
    private sealed class FakeClock
    {
        private DateTimeOffset _now;
        public FakeClock(DateTimeOffset start) => _now = start;
        public DateTimeOffset Now() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    /// <summary>Ізольований тестовий інструмент (не реєструється в production).</summary>
    private sealed class FakeTool : ITool
    {
        public ToolDescriptor Descriptor { get; init; } = new()
        {
            ToolId = "test.echo",
            Name = "Test echo",
            Description = "Тестовий інструмент",
            Category = ToolCategories.Utility,
            Capabilities = new[] { ToolCapabilities.ToolsRead },
            RiskLevel = ToolRiskLevels.A,
            Permission = PermissionScopes.None,
            TimeoutMs = 2000
        };
        public bool Available { get; init; } = true;
        public bool IsAvailable => Available;
        public Func<ToolRequest, ToolExecutionContext, CancellationToken, Task<ToolExecutionOutcome>>? Handler { get; init; }
        public int Calls { get; private set; }

        public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Handler is not null
                ? Handler(request, context, cancellationToken)
                : Task.FromResult(ToolExecutionOutcome.Ok(new JsonObject { ["echo"] = "ok" }, "fake ok"));
        }
    }

    /// <summary>Ізольований стек Wave 2 (БД, планер, брокер, агент) із власним годинником/знімком ресурсів.</summary>
    private sealed class LoopHost : IDisposable
    {
        public TestWorkspace Ws { get; }
        public NomadPaths Paths { get; }
        public NomadLogger Logger { get; }
        public NomadDatabase Db { get; }
        public NomadConfig Config { get; }
        public TaskPlannerService Planner { get; }
        public ToolBrokerService Broker { get; }
        public AgentFoundationService Agent { get; }

        public LoopHost(string label, FakeClock? clock = null, Func<SystemSnapshot>? snapshot = null)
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
            Broker = new ToolBrokerService(Db, Paths, Config, Logger, snapshot, now, registerBuiltIns: true);
            Planner.ToolBroker = Broker;
            Broker.ExecutionCompleted += r => Planner.OnToolExecutionCompleted(r);
            Agent = new AgentFoundationService(Db, Logger, Planner, Broker, now);
            Broker.ExecutionCompleted += r => Agent.OnToolExecutionCompleted(r);
        }

        public void Dispose()
        {
            try { Broker.Dispose(); } catch { /* прибирання тестового стеку */ }
            try { Db.Dispose(); } catch { /* прибирання тестового стеку */ }
            try { Logger.Dispose(); } catch { /* прибирання тестового стеку */ }
            Ws.Dispose();
        }
    }

    private static NomadApplication NewApp(TestWorkspace ws)
    {
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        return NomadApplication.Create(ws.Root, applyCpuLimit: false);
    }

    private static TaskPlan TwoStepPlan(TaskPlannerService planner, string toolId = "system.time") =>
        planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "План виконання",
            Activate = true,
            Steps = new[]
            {
                new TaskPlanStepInput { Name = "Крок 1", ToolId = toolId },
                new TaskPlanStepInput { Name = "Крок 2", ToolId = toolId, DependsOn = new[] { "1" } }
            }
        });

    // ==================== 1. послідовний цикл у межах бюджету ====================

    [Fact]
    public async Task ExecuteLoop_RunsReadyStepsSequentially_AndCompletesWithinBudget()
    {
        using var ws = new TestWorkspace("loop-seq");
        using var app = NewApp(ws);
        var planner = app.TaskPlanner!;
        var agent = app.AgentFoundation!;

        var plan = planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "Три кроки",
            Activate = true,
            Steps = new[]
            {
                new TaskPlanStepInput { Name = "Крок 1", ToolId = "system.time" },
                new TaskPlanStepInput { Name = "Крок 2", ToolId = "system.time", DependsOn = new[] { "1" } },
                new TaskPlanStepInput { Name = "Крок 3", ToolId = "system.time", DependsOn = new[] { "2" } }
            }
        });
        var run = agent.CreateRun(new AgentRunCreateInput
        {
            ActivePlanId = plan.Id,
            Budget = new AgentBudget { MaxStepsPerRun = 10, MaxDurationSeconds = 300, MaxToolRetries = 1, MaxLlmReplans = 1 }
        });

        var result = await agent.ExecuteLoopAsync(run.RunId);

        Assert.Equal(AgentLoopOutcomes.Completed, result.Outcome);
        Assert.Equal(AgentRunStatuses.Completed, result.RunStatus);
        Assert.Equal(AgentStopReasons.PlanCompleted, result.Reason);
        Assert.Equal(3, result.StepsExecuted);
        Assert.Equal(3, result.Steps.Count);
        Assert.Equal(new[] { "STEP_COMPLETED", "STEP_COMPLETED", "COMPLETED" }, result.Steps.Select(s => s.Outcome).ToArray());

        var stored = agent.GetRun(run.RunId)!;
        Assert.Equal(AgentRunStatuses.Completed, stored.Status);
        Assert.Equal(AgentStopReasons.PlanCompleted, stored.StopReason);
        Assert.Equal(3, stored.StepsUsed);
        Assert.NotNull(stored.StartedAt);
        Assert.NotNull(stored.CompletedAt);

        // Кроки виконано послідовно через наявний Task Planner + Tool Broker; план завершено.
        var after = planner.GetPlan(plan.Id);
        Assert.Equal(PlanStatuses.Completed, after.Status);
        Assert.All(after.Steps, s =>
        {
            Assert.Equal(PlanStepStatuses.Completed, s.Status);
            Assert.Equal(ToolExecutionStatuses.Succeeded, s.ExecutionStatus);
            Assert.False(string.IsNullOrWhiteSpace(s.ActualResult));
            Assert.False(string.IsNullOrWhiteSpace(s.ResultReference));
        });

        var attempts = agent.ListAttempts(run.RunId);
        Assert.Equal(3, attempts.Count);
        Assert.All(attempts, a =>
        {
            Assert.Equal(AgentStepAttemptStatuses.Succeeded, a.Status);
            Assert.Equal(AgentInitiatedBy.User, a.InitiatedBy);
            Assert.NotNull(a.ResultReference);
            Assert.Equal(1, a.AttemptNumber);
            Assert.NotNull(a.CompletedAt);
        });
        Assert.Equal(3, attempts.Select(a => a.IdempotencyKey).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(plan.Steps.Select(s => s.Id).ToArray(), attempts.Select(a => a.StepId!).ToArray());

        // Повторний виклик для завершеного запуску не створює нових спроб і не виконує кроків.
        var again = await agent.ExecuteLoopAsync(run.RunId);
        Assert.Equal(AgentLoopOutcomes.Completed, again.Outcome);
        Assert.Equal(AgentRunStatuses.Completed, again.RunStatus);
        Assert.Equal(3, agent.ListAttempts(run.RunId).Count);
    }

    // ==================== 2. бюджети запуску (кроки / тривалість) ====================

    [Fact]
    public async Task Budget_MaxStepsPerRun_And_Duration_StopRun_WithoutOverrun()
    {
        using (var ws = new TestWorkspace("loop-budget-steps"))
        using (var app = NewApp(ws))
        {
            var planner = app.TaskPlanner!;
            var agent = app.AgentFoundation!;
            var plan = TwoStepPlan(planner);
            var run = agent.CreateRun(new AgentRunCreateInput
            {
                ActivePlanId = plan.Id,
                Budget = new AgentBudget { MaxStepsPerRun = 1, MaxDurationSeconds = 300 }
            });

            var result = await agent.ExecuteLoopAsync(run.RunId);

            Assert.Equal(AgentLoopOutcomes.BudgetExceeded, result.Outcome);
            Assert.Equal(AgentRunStatuses.BudgetExceeded, result.RunStatus);
            Assert.Equal(AgentBudgetCodes.StepsExceeded, result.Reason);

            var stored = agent.GetRun(run.RunId)!;
            Assert.Equal(AgentRunStatuses.BudgetExceeded, stored.Status);
            Assert.Equal(AgentBudgetCodes.StepsExceeded, stored.StopReason);
            Assert.Equal(1, stored.StepsUsed);
            Assert.NotNull(stored.CompletedAt);
            Assert.Single(agent.ListAttempts(run.RunId));

            var after = planner.GetPlan(plan.Id);
            Assert.Equal(PlanStepStatuses.Completed, after.Steps[0].Status);
            Assert.NotEqual(PlanStepStatuses.Completed, after.Steps[1].Status);
            Assert.Null(after.Steps[1].ExecutionStatus);
        }

        // Бюджет тривалості: після перевищення MaxDurationSeconds наступний крок не виконується.
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        using var host = new LoopHost("loop-budget-dur", clock);
        var planDur = TwoStepPlan(host.Planner);
        var runDur = host.Agent.CreateRun(new AgentRunCreateInput
        {
            ActivePlanId = planDur.Id,
            Budget = new AgentBudget { MaxStepsPerRun = 10, MaxDurationSeconds = 60 }
        });

        var first = await host.Agent.RunNextStepAsync(runDur.RunId);
        Assert.Equal(AgentLoopOutcomes.StepCompleted, first.Outcome);
        Assert.Equal(1, first.StepsExecuted);
        Assert.Equal(1, host.Agent.GetRun(runDur.RunId)!.StepsUsed);

        clock.Advance(TimeSpan.FromSeconds(61));
        var second = await host.Agent.ExecuteLoopAsync(runDur.RunId);

        Assert.Equal(AgentLoopOutcomes.BudgetExceeded, second.Outcome);
        Assert.Equal(AgentRunStatuses.BudgetExceeded, second.RunStatus);
        Assert.Equal(AgentBudgetCodes.DurationExceeded, second.Reason);
        var storedDur = host.Agent.GetRun(runDur.RunId)!;
        Assert.Equal(AgentRunStatuses.BudgetExceeded, storedDur.Status);
        Assert.Equal(AgentBudgetCodes.DurationExceeded, storedDur.StopReason);
        Assert.Equal(1, storedDur.StepsUsed);
        Assert.Single(host.Agent.ListAttempts(runDur.RunId));
        Assert.NotEqual(PlanStepStatuses.Completed, host.Planner.GetPlan(planDur.Id).Steps[1].Status);
    }

    // ==================== 3. ідемпотентність ====================

    [Fact]
    public async Task Idempotency_SameKey_DoesNotDuplicateConfirmedStep()
    {
        using var ws = new TestWorkspace("loop-idem");
        using var app = NewApp(ws);
        var counter = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.counter", Name = "Counter", Description = "Лічильник викликів",
                Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead },
                RiskLevel = ToolRiskLevels.A, Permission = PermissionScopes.None, TimeoutMs = 2000
            }
        };
        app.ToolBroker!.Registry.Register(counter);
        var planner = app.TaskPlanner!;
        var agent = app.AgentFoundation!;
        var plan = TwoStepPlan(planner, "test.counter");
        var run = agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan.Id });

        var first = await agent.RunNextStepAsync(run.RunId, "step-key-1");
        Assert.Equal(AgentLoopOutcomes.StepCompleted, first.Outcome);
        Assert.Equal(1, first.StepsExecuted);
        Assert.Equal(1, counter.Calls);

        // Повторний виклик із тим самим IdempotencyKey для вже підтвердженого кроку не дублює виконання.
        var dup = await agent.RunNextStepAsync(run.RunId, "step-key-1");
        Assert.Equal(AgentLoopOutcomes.DuplicateSkipped, dup.Outcome);
        Assert.Equal(1, dup.StepsSkipped);
        var dupItem = Assert.Single(dup.Steps);
        Assert.True(dupItem.DuplicateSkipped);
        Assert.False(dupItem.Executed);
        Assert.Equal(1, counter.Calls);
        Assert.Single(agent.ListAttempts(run.RunId));
        Assert.Equal(PlanStepStatuses.Completed, planner.GetPlan(plan.Id).Steps[0].Status);

        // Явний виклик для вже виконаного кроку з іншим ключем також не виконує його повторно.
        var byStep = await agent.RunNextStepAsync(run.RunId, "step-key-other", plan.Steps[0].Id);
        Assert.Equal(AgentLoopOutcomes.DuplicateSkipped, byStep.Outcome);
        Assert.Equal(1, byStep.StepsSkipped);
        Assert.Equal(1, counter.Calls);
        Assert.Single(agent.ListAttempts(run.RunId));

        // Наступний крок виконується один раз і завершує план.
        var second = await agent.RunNextStepAsync(run.RunId, "step-key-2");
        Assert.Equal(AgentLoopOutcomes.Completed, second.Outcome);
        Assert.Equal(2, counter.Calls);
        Assert.Equal(2, agent.ListAttempts(run.RunId).Count);
        Assert.Equal(AgentRunStatuses.Completed, agent.GetRun(run.RunId)!.Status);
        Assert.Equal(PlanStatuses.Completed, planner.GetPlan(plan.Id).Status);
    }

    // ==================== 4. контрольовані повтори інструмента (MaxToolRetries) ====================

    [Fact]
    public async Task ToolRetries_AreBoundedByMaxToolRetries_ThenRunFails()
    {
        using var host = new LoopHost("loop-retries");
        var failing = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.fail", Name = "Fail", Description = "Завжди падає",
                Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead },
                RiskLevel = ToolRiskLevels.A, Permission = PermissionScopes.None, TimeoutMs = 2000
            },
            Handler = (_, _, _) => Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "boom"))
        };
        host.Broker.Registry.Register(failing);
        var plan = host.Planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "Падіння інструмента",
            Activate = true,
            Steps = new[] { new TaskPlanStepInput { Name = "Крок 1", ToolId = "test.fail" } }
        });
        var run = host.Agent.CreateRun(new AgentRunCreateInput
        {
            ActivePlanId = plan.Id,
            Budget = new AgentBudget { MaxToolRetries = 2, MaxLlmReplans = 1, MaxStepsPerRun = 10, MaxDurationSeconds = 300 }
        });

        var result = await host.Agent.RunNextStepAsync(run.RunId);

        // 1 початкова спроба + 2 дозволені повтори = 3 виклики інструмента; далі — FAILED без нового повтору.
        Assert.Equal(AgentLoopOutcomes.Failed, result.Outcome);
        Assert.Equal(AgentRunStatuses.Failed, result.RunStatus);
        Assert.Equal(AgentStopReasons.ToolRetriesExhausted, result.Reason);
        Assert.Equal(3, failing.Calls);
        var stored = host.Agent.GetRun(run.RunId)!;
        Assert.Equal(AgentRunStatuses.Failed, stored.Status);
        Assert.Equal(AgentStopReasons.ToolRetriesExhausted, stored.StopReason);
        Assert.Equal(2, stored.ToolRetriesUsed);
        Assert.Equal(0, stored.LlmReplansUsed);
        Assert.Equal(3, stored.StepsUsed);
        var attempts = host.Agent.ListAttempts(run.RunId);
        Assert.Equal(3, attempts.Count);
        Assert.All(attempts, a =>
        {
            Assert.Equal(AgentStepAttemptStatuses.Failed, a.Status);
            Assert.Equal(ToolErrorCodes.ExecutionFailed, a.ErrorCode);
        });
        Assert.Equal(new[] { 1, 2, 3 }, attempts.Select(a => a.AttemptNumber).ToArray());
        Assert.Equal(PlanStepStatuses.Failed, host.Planner.GetPlan(plan.Id).Steps[0].Status);

        // Нуль дозволених повторів: перша ж підтверджена невдача завершує запуск.
        var plan2 = host.Planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "Без повторів",
            Activate = true,
            Steps = new[] { new TaskPlanStepInput { Name = "Крок 1", ToolId = "test.fail" } }
        });
        var run2 = host.Agent.CreateRun(new AgentRunCreateInput
        {
            ActivePlanId = plan2.Id,
            Budget = new AgentBudget { MaxToolRetries = 0 }
        });
        var callsBefore = failing.Calls;
        var result2 = await host.Agent.RunNextStepAsync(run2.RunId);
        Assert.Equal(AgentLoopOutcomes.Failed, result2.Outcome);
        Assert.Equal(AgentRunStatuses.Failed, result2.RunStatus);
        Assert.Equal(AgentStopReasons.ToolRetriesExhausted, result2.Reason);
        Assert.Equal(callsBefore + 1, failing.Calls);
        Assert.Equal(0, host.Agent.GetRun(run2.RunId)!.ToolRetriesUsed);
    }

    // ==================== 5. рестарт: зависла спроба → звірка без автопоновлення ====================

    [Fact]
    public async Task Restart_WithStaleAttempt_MarksUnknownOutcome_AndReconciliationRequired_NoAutoResume()
    {
        using var ws = new TestWorkspace("loop-restart");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        string runId, attemptId, planId, stepId;
        using (var app = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            var plan = TwoStepPlan(app.TaskPlanner!);
            planId = plan.Id;
            stepId = plan.Steps[0].Id;
            var run = app.AgentFoundation!.CreateRun(new AgentRunCreateInput { ActivePlanId = planId });
            runId = run.RunId;
            app.AgentFoundation.TransitionRun(runId, AgentRunStatuses.Planning);
            app.AgentFoundation.TransitionRun(runId, AgentRunStatuses.Ready);
            app.AgentFoundation.TransitionRun(runId, AgentRunStatuses.Running);
            var attempt = app.AgentFoundation.RecordAttempt(new AgentStepAttemptInput
            {
                RunId = runId, PlanId = planId, StepId = stepId,
                IdempotencyKey = "stale-key", Status = AgentStepAttemptStatuses.Running
            });
            attemptId = attempt.AttemptId;
        }

        // Симуляція рестарту: NomadApplication.Create виконує startup reconciliation.
        using (var app2 = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            var agent = app2.AgentFoundation!;
            var run = agent.GetRun(runId)!;
            Assert.Equal(AgentRunStatuses.ReconciliationRequired, run.Status);
            Assert.Equal(AgentStopReasons.StaleOperationAfterRestart, run.StopReason);
            Assert.Equal(AgentRunStatuses.ReconciliationRequired, agent.ListRuns(AgentRunStatuses.ReconciliationRequired).Single().Status);

            var attempt = agent.GetAttempt(attemptId)!;
            Assert.Equal(AgentStepAttemptStatuses.UnknownOutcome, attempt.Status);
            Assert.Equal(AgentAttemptErrorCodes.StaleOperationAfterRestart, attempt.ErrorCode);
            Assert.NotNull(attempt.CompletedAt);

            // Без явної звірки — жодного автопоновлення й жодного виконання кроку.
            var loop = await agent.ExecuteLoopAsync(runId);
            Assert.Equal(AgentLoopOutcomes.ReconciliationRequired, loop.Outcome);
            Assert.Equal(AgentRunStatuses.ReconciliationRequired, loop.RunStatus);
            Assert.Equal(AgentStopReasons.StaleOperationAfterRestart, loop.Reason);
            Assert.Equal(AgentRunStatuses.ReconciliationRequired, agent.GetRun(runId)!.Status);

            var byKey = await agent.RunNextStepAsync(runId, "stale-key");
            Assert.Equal(AgentLoopOutcomes.ReconciliationRequired, byKey.Outcome);
            Assert.Equal(AgentRunStatuses.ReconciliationRequired, byKey.RunStatus);
            Assert.Single(agent.ListAttempts(runId));

            var planAfter = app2.TaskPlanner!.GetPlan(planId);
            Assert.NotEqual(PlanStepStatuses.Completed, planAfter.Steps[0].Status);
            Assert.Null(planAfter.Steps[0].ExecutionStatus);

            // Явне рішення: retry — стара спроба відхилена, крок виконується з новим AttemptId.
            var retry = agent.ReconcileRetryStep(runId, attemptId, "рестарт: результат невідомий, потрібен повтор");
            Assert.Equal(AgentReconciliationDecisions.Retry, retry.Decision);
            Assert.Equal(AgentRunStatuses.Ready, retry.RunStatus);
            var rejectedAttempt = agent.GetAttempt(attemptId)!;
            Assert.Equal(AgentStepAttemptStatuses.Failed, rejectedAttempt.Status);
            Assert.Equal(AgentAttemptErrorCodes.ReconciledRetry, rejectedAttempt.ErrorCode);

            var resumed = await agent.ExecuteLoopAsync(runId);
            Assert.Equal(AgentLoopOutcomes.Completed, resumed.Outcome);
            Assert.Equal(AgentRunStatuses.Completed, resumed.RunStatus);
            var attempts = agent.ListAttempts(runId);
            Assert.Equal(3, attempts.Count);
            var newAttempt = attempts.Single(a => a.StepId == stepId && a.AttemptId != attemptId);
            Assert.NotEqual(attemptId, newAttempt.AttemptId);
            Assert.Equal(AgentStepAttemptStatuses.Succeeded, newAttempt.Status);
            Assert.Equal(2, newAttempt.AttemptNumber);
            Assert.Equal(PlanStatuses.Completed, app2.TaskPlanner!.GetPlan(planId).Status);
        }
    }

    // ==================== 6. явні рішення звірки: confirm / cancel ====================

    [Fact]
    public async Task Reconciliation_Confirm_CompletesStep_And_Cancel_CancelsRun_WithExplicitDecisions()
    {
        using var ws = new TestWorkspace("loop-recon");
        using var app = NewApp(ws);
        var planner = app.TaskPlanner!;
        var agent = app.AgentFoundation!;

        // --- confirm: зависла спроба виявляється без рестарту наступним викликом циклу ---
        var plan1 = planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "Один крок",
            Activate = true,
            Steps = new[] { new TaskPlanStepInput { Name = "Крок 1", ToolId = "system.time" } }
        });
        var run1 = agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan1.Id });
        agent.TransitionRun(run1.RunId, AgentRunStatuses.Planning);
        agent.TransitionRun(run1.RunId, AgentRunStatuses.Ready);
        agent.TransitionRun(run1.RunId, AgentRunStatuses.Running);
        var stale1 = agent.RecordAttempt(new AgentStepAttemptInput
        {
            RunId = run1.RunId, PlanId = plan1.Id, StepId = plan1.Steps[0].Id,
            Status = AgentStepAttemptStatuses.Running
        });

        var detected = await agent.RunNextStepAsync(run1.RunId);
        Assert.Equal(AgentLoopOutcomes.ReconciliationRequired, detected.Outcome);
        Assert.Equal(AgentRunStatuses.ReconciliationRequired, detected.RunStatus);
        var run1Stale = agent.GetRun(run1.RunId)!;
        Assert.Equal(AgentRunStatuses.ReconciliationRequired, run1Stale.Status);
        Assert.Equal(AgentStopReasons.StaleAttemptDetected, run1Stale.StopReason);
        var stale1After = agent.GetAttempt(stale1.AttemptId)!;
        Assert.Equal(AgentStepAttemptStatuses.UnknownOutcome, stale1After.Status);
        Assert.Equal(AgentAttemptErrorCodes.StaleAttemptDetected, stale1After.ErrorCode);
        Assert.NotEqual(PlanStepStatuses.Completed, planner.GetPlan(plan1.Id).Steps[0].Status);

        var confirm = agent.ReconcileConfirmStep(run1.RunId, stale1.AttemptId, "Крок виконано вручну (підтверджено).");
        Assert.Equal(AgentReconciliationDecisions.Confirmed, confirm.Decision);
        Assert.Equal(AgentRunStatuses.Completed, confirm.RunStatus);
        Assert.Equal(AgentStepAttemptStatuses.Succeeded, agent.GetAttempt(stale1.AttemptId)!.Status);
        var run1Done = agent.GetRun(run1.RunId)!;
        Assert.Equal(AgentRunStatuses.Completed, run1Done.Status);
        Assert.Equal(AgentStopReasons.PlanCompleted, run1Done.StopReason);
        var plan1After = planner.GetPlan(plan1.Id);
        Assert.Equal(PlanStepStatuses.Completed, plan1After.Steps[0].Status);
        Assert.Equal(PlanStatuses.Completed, plan1After.Status);
        Assert.Contains("підтверджено", plan1After.Steps[0].ActualResult, StringComparison.OrdinalIgnoreCase);

        // Повторна звірка для вже не-RECONCILIATION_REQUIRED запуску відхиляється.
        var exAfter = Assert.Throws<NomadException>(() => agent.ReconcileConfirmStep(run1.RunId, stale1.AttemptId));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, exAfter.Error.Code);

        // --- cancel: запуск у RUNNING із незавершеною спробою → ReconcileAfterRestart → cancel ---
        var plan2 = TwoStepPlan(planner);
        var run2 = agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan2.Id });
        agent.TransitionRun(run2.RunId, AgentRunStatuses.Planning);
        agent.TransitionRun(run2.RunId, AgentRunStatuses.Ready);
        agent.TransitionRun(run2.RunId, AgentRunStatuses.Running);
        var stale2 = agent.RecordAttempt(new AgentStepAttemptInput
        {
            RunId = run2.RunId, PlanId = plan2.Id, StepId = plan2.Steps[0].Id,
            Status = AgentStepAttemptStatuses.Running
        });

        var summary = agent.ReconcileAfterRestart();
        Assert.Equal(1, summary.RunsMarked);
        Assert.Equal(1, summary.AttemptsMarked);
        Assert.Equal(new[] { run2.RunId }, summary.RunIds.ToArray());
        Assert.Equal(AgentRunStatuses.ReconciliationRequired, agent.GetRun(run2.RunId)!.Status);
        Assert.Equal(AgentStepAttemptStatuses.UnknownOutcome, agent.GetAttempt(stale2.AttemptId)!.Status);

        var cancel = agent.ReconcileCancelRun(run2.RunId, "скасовано користувачем");
        Assert.Equal(AgentReconciliationDecisions.Cancelled, cancel.Decision);
        Assert.Equal(AgentRunStatuses.Cancelled, cancel.RunStatus);
        Assert.Equal(AgentRunStatuses.Cancelled, agent.GetRun(run2.RunId)!.Status);
        var stale2After = agent.GetAttempt(stale2.AttemptId)!;
        Assert.Equal(AgentStepAttemptStatuses.Cancelled, stale2After.Status);
        Assert.Equal(AgentAttemptErrorCodes.ReconciledCancelled, stale2After.ErrorCode);

        // Повторна звірка скасованого запуску відхиляється.
        var exCancel = Assert.Throws<NomadException>(() => agent.ReconcileCancelRun(run2.RunId));
        Assert.Equal(NomadErrorCodes.AgentInvalidInput, exCancel.Error.Code);
    }

    // ==================== 7. WAITING_APPROVAL: approve / reject / cancel ====================

    [Fact]
    public async Task WaitingApproval_RecordsStateWithoutLooping_AndSyncsAfterDecision()
    {
        using var ws = new TestWorkspace("loop-approval");
        using var app = NewApp(ws);
        var planner = app.TaskPlanner!;
        var broker = app.ToolBroker!;
        var agent = app.AgentFoundation!;

        TaskPlan PlanFor(string file) => planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = $"Запис {file}",
            Activate = true,
            Steps = new[]
            {
                new TaskPlanStepInput
                {
                    Name = "Записати файл",
                    ToolId = "filesystem.write_text",
                    Parameters = new JsonObject { ["path"] = file, ["content"] = "hello", ["overwrite"] = true }
                }
            }
        });

        // --- approve ---
        var plan1 = PlanFor("approve-test.txt");
        var run1 = agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan1.Id });
        var wait1 = await agent.RunNextStepAsync(run1.RunId, "approve-key");

        Assert.Equal(AgentLoopOutcomes.WaitingApproval, wait1.Outcome);
        Assert.Equal(AgentRunStatuses.WaitingApproval, wait1.RunStatus);
        Assert.StartsWith(AgentStopReasons.ApprovalRequiredPrefix, wait1.Reason);
        var item1 = Assert.Single(wait1.Steps);
        Assert.False(item1.Executed);
        Assert.False(string.IsNullOrWhiteSpace(item1.ToolRequestId));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, item1.ToolStatus);

        var run1Waiting = agent.GetRun(run1.RunId)!;
        Assert.Equal(AgentRunStatuses.WaitingApproval, run1Waiting.Status);
        Assert.Equal(AgentStopReasons.ApprovalRequiredPrefix + item1.ToolRequestId, run1Waiting.StopReason);
        var att1 = Assert.Single(agent.ListAttempts(run1.RunId));
        Assert.Equal(AgentStepAttemptStatuses.Running, att1.Status);
        Assert.Equal(item1.ToolRequestId, att1.ResultReference);
        Assert.Equal(PlanStepStatuses.Waiting, planner.GetPlan(plan1.Id).Steps[0].Status);

        // Цикл не крутиться: повторний виклик не створює нових спроб і не змінює стан очікування.
        var again = await agent.ExecuteLoopAsync(run1.RunId);
        Assert.Equal(AgentLoopOutcomes.WaitingApproval, again.Outcome);
        Assert.Equal(AgentRunStatuses.WaitingApproval, again.RunStatus);
        Assert.Single(agent.ListAttempts(run1.RunId));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, broker.GetRequest(item1.ToolRequestId!)!.Status);

        // Рішення користувача (approve) синхронізує AgentRun через наявний Tool Broker.
        var pending1 = Assert.Single(broker.ListPendingApprovals());
        Assert.Equal(item1.ToolRequestId, pending1.RequestId);
        var approved = await broker.ApproveAsync(pending1.RequestId, "user");
        Assert.True(approved.Success, approved.Message);
        Assert.Equal(ToolExecutionStatuses.Succeeded, approved.Status);

        var run1Done = agent.GetRun(run1.RunId)!;
        Assert.Equal(AgentRunStatuses.Completed, run1Done.Status);
        Assert.Equal(AgentStopReasons.PlanCompleted, run1Done.StopReason);
        var att1Done = agent.GetAttempt(att1.AttemptId)!;
        Assert.Equal(AgentStepAttemptStatuses.Succeeded, att1Done.Status);
        Assert.Equal(item1.ToolRequestId, att1Done.ResultReference);
        var plan1Done = planner.GetPlan(plan1.Id);
        Assert.Equal(PlanStatuses.Completed, plan1Done.Status);
        Assert.Equal(PlanStepStatuses.Completed, plan1Done.Steps[0].Status);

        // --- reject ---
        var plan2 = PlanFor("reject-test.txt");
        var run2 = agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan2.Id });
        var wait2 = await agent.RunNextStepAsync(run2.RunId);
        Assert.Equal(AgentLoopOutcomes.WaitingApproval, wait2.Outcome);
        var req2 = Assert.Single(wait2.Steps).ToolRequestId!;

        var rejected = await broker.RejectAsync(req2, "не потрібно");
        Assert.Equal(ToolExecutionStatuses.Rejected, rejected.Status);
        var run2After = agent.GetRun(run2.RunId)!;
        Assert.Equal(AgentRunStatuses.Failed, run2After.Status);
        Assert.Equal(AgentStopReasons.StepDeniedPrefix + ToolErrorCodes.ApprovalRejected, run2After.StopReason);
        var att2 = Assert.Single(agent.ListAttempts(run2.RunId));
        Assert.Equal(AgentStepAttemptStatuses.Denied, att2.Status);
        Assert.Equal(ToolErrorCodes.ApprovalRejected, att2.ErrorCode);
        Assert.Equal(PlanStepStatuses.Failed, planner.GetPlan(plan2.Id).Steps[0].Status);

        // --- cancel ---
        var plan3 = PlanFor("cancel-test.txt");
        var run3 = agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan3.Id });
        var wait3 = await agent.RunNextStepAsync(run3.RunId);
        Assert.Equal(AgentLoopOutcomes.WaitingApproval, wait3.Outcome);
        var req3 = Assert.Single(wait3.Steps).ToolRequestId!;

        var cancelled = await broker.CancelAsync(req3);
        Assert.Equal(ToolExecutionStatuses.Cancelled, cancelled.Status);
        var run3After = agent.GetRun(run3.RunId)!;
        Assert.Equal(AgentRunStatuses.Cancelled, run3After.Status);
        Assert.Equal(AgentStopReasons.Cancelled, run3After.StopReason);
        var att3 = Assert.Single(agent.ListAttempts(run3.RunId));
        Assert.Equal(AgentStepAttemptStatuses.Cancelled, att3.Status);
        Assert.Empty(broker.ListPendingApprovals());
    }

    // ==================== 8. WAITING_APPROVAL: прострочення підтвердження ====================

    [Fact]
    public async Task WaitingApproval_Expired_IsSynchronizedToFailed_WithApprovalExpired()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        using var host = new LoopHost("loop-approval-expire", clock);

        TaskPlan PlanFor(string file) => host.Planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = $"Прострочення {file}",
            Activate = true,
            Steps = new[]
            {
                new TaskPlanStepInput
                {
                    Name = "Записати файл",
                    ToolId = "filesystem.write_text",
                    Parameters = new JsonObject { ["path"] = file, ["content"] = "hello", ["overwrite"] = true }
                }
            }
        });

        // Явна синхронізація через SynchronizeWaitingApproval.
        var plan1 = PlanFor("expire-test.txt");
        var run1 = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan1.Id });
        var waiting = await host.Agent.RunNextStepAsync(run1.RunId);
        Assert.Equal(AgentLoopOutcomes.WaitingApproval, waiting.Outcome);
        var requestId = Assert.Single(waiting.Steps).ToolRequestId!;

        clock.Advance(TimeSpan.FromSeconds(host.Config.ToolBroker.ApprovalTimeoutSeconds + 5));
        var synced = host.Agent.SynchronizeWaitingApproval(run1.RunId);
        Assert.NotNull(synced);
        Assert.Equal(AgentRunStatuses.Failed, synced!.Status);
        Assert.Equal(AgentStopReasons.StepDeniedPrefix + ToolErrorCodes.ApprovalExpired, synced.StopReason);
        var att1 = Assert.Single(host.Agent.ListAttempts(run1.RunId));
        Assert.Equal(AgentStepAttemptStatuses.Denied, att1.Status);
        Assert.Equal(ToolErrorCodes.ApprovalExpired, att1.ErrorCode);
        var record = host.Broker.GetRequest(requestId)!;
        Assert.Equal(ToolExecutionStatuses.Denied, record.Status);
        Assert.Equal(ToolErrorCodes.ApprovalExpired, record.ErrorCode);
        Assert.Empty(host.Broker.ListPendingApprovals());

        // Лінива синхронізація через наступний виклик циклу (без окремого SynchronizeWaitingApproval).
        var plan2 = PlanFor("expire-test-2.txt");
        var run2 = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan2.Id });
        var waiting2 = await host.Agent.RunNextStepAsync(run2.RunId);
        Assert.Equal(AgentLoopOutcomes.WaitingApproval, waiting2.Outcome);
        clock.Advance(TimeSpan.FromSeconds(host.Config.ToolBroker.ApprovalTimeoutSeconds + 5));

        var afterExpiry = await host.Agent.RunNextStepAsync(run2.RunId);
        Assert.Equal(AgentLoopOutcomes.Failed, afterExpiry.Outcome);
        Assert.Equal(AgentRunStatuses.Failed, afterExpiry.RunStatus);
        Assert.Equal(AgentStopReasons.StepDeniedPrefix + ToolErrorCodes.ApprovalExpired, afterExpiry.Reason);
        Assert.Single(host.Agent.ListAttempts(run2.RunId));
        Assert.Equal(AgentStepAttemptStatuses.Denied, host.Agent.ListAttempts(run2.RunId)[0].Status);
        Assert.Equal(AgentRunStatuses.Failed, host.Agent.GetRun(run2.RunId)!.Status);
    }

    // ==================== 9. WAITING_RESOURCE: фіксація причини й поновлення ====================

    [Fact]
    public async Task WaitingResource_RecordsReason_AndResumesWhenResourcesAvailable()
    {
        var availableGb = 2;
        using var host = new LoopHost("loop-resource", snapshot: () => new SystemSnapshot { TotalRamGb = 8, AvailableRamGb = availableGb });
        var heavy = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.heavy", Name = "Heavy", Description = "Важкий тестовий інструмент",
                Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead },
                RiskLevel = ToolRiskLevels.A, Permission = PermissionScopes.None, TimeoutMs = 2000,
                EstimatedRamMb = 5000
            }
        };
        host.Broker.Registry.Register(heavy);
        var plan = host.Planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "Важкий крок",
            Activate = true,
            Steps = new[] { new TaskPlanStepInput { Name = "Важкий крок", ToolId = "test.heavy" } }
        });
        var run = host.Agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan.Id });

        // Недостатньо RAM: Tool Broker відхиляє запуск до виконання → WAITING_RESOURCE із причиною.
        var first = await host.Agent.RunNextStepAsync(run.RunId);
        Assert.Equal(AgentLoopOutcomes.WaitingResource, first.Outcome);
        Assert.Equal(AgentRunStatuses.WaitingResource, first.RunStatus);
        Assert.StartsWith(AgentStopReasons.ResourceLimitExceededPrefix, first.Reason);
        var runWaiting = host.Agent.GetRun(run.RunId)!;
        Assert.Equal(AgentRunStatuses.WaitingResource, runWaiting.Status);
        Assert.StartsWith(AgentStopReasons.ResourceLimitExceededPrefix, runWaiting.StopReason);
        Assert.Equal(0, heavy.Calls);
        var att1 = Assert.Single(host.Agent.ListAttempts(run.RunId));
        Assert.Equal(AgentStepAttemptStatuses.Failed, att1.Status);
        Assert.Equal(ToolErrorCodes.ResourceLimitExceeded, att1.ErrorCode);
        var stepAfterFail = host.Planner.GetPlan(plan.Id).Steps[0];
        Assert.Contains(stepAfterFail.Status, new[] { PlanStepStatuses.Pending, PlanStepStatuses.Ready });

        // Повторний виклик за нестачі ресурсів не зациклюється: одна спроба на виклик, без аварії.
        var second = await host.Agent.RunNextStepAsync(run.RunId);
        Assert.Equal(AgentLoopOutcomes.WaitingResource, second.Outcome);
        Assert.Equal(AgentRunStatuses.WaitingResource, host.Agent.GetRun(run.RunId)!.Status);
        Assert.Equal(2, host.Agent.ListAttempts(run.RunId).Count);
        Assert.Equal(0, heavy.Calls);

        // Ресурси звільнилися — наступний виклик поновлює виконання й завершує план.
        availableGb = 8;
        var resumed = await host.Agent.ExecuteLoopAsync(run.RunId);
        Assert.Equal(AgentLoopOutcomes.Completed, resumed.Outcome);
        Assert.Equal(AgentRunStatuses.Completed, resumed.RunStatus);
        Assert.Equal(1, heavy.Calls);
        var attempts = host.Agent.ListAttempts(run.RunId);
        Assert.Equal(3, attempts.Count);
        Assert.Equal(AgentStepAttemptStatuses.Succeeded, attempts[^1].Status);
        Assert.Equal(PlanStatuses.Completed, host.Planner.GetPlan(plan.Id).Status);
        Assert.Equal(AgentRunStatuses.Completed, host.Agent.GetRun(run.RunId)!.Status);
    }

    // ==================== 10. блокування та скасування ====================

    [Fact]
    public async Task BlockedAndCancelled_RunsStopWithRecordedReasons_WithoutAttempts()
    {
        using var ws = new TestWorkspace("loop-block-cancel");
        using var app = NewApp(ws);
        var planner = app.TaskPlanner!;
        var agent = app.AgentFoundation!;

        // Крок без ToolId → BLOCKED без виконання й без спроб.
        var noTool = planner.CreatePlan(new TaskPlanCreateInput
        {
            Name = "Без інструмента",
            Activate = true,
            Steps = new[] { new TaskPlanStepInput { Name = "Ручний крок" } }
        });
        var runBlocked = agent.CreateRun(new AgentRunCreateInput { ActivePlanId = noTool.Id });
        var blocked = await agent.RunNextStepAsync(runBlocked.RunId);
        Assert.Equal(AgentLoopOutcomes.Blocked, blocked.Outcome);
        Assert.Equal(AgentRunStatuses.Blocked, blocked.RunStatus);
        Assert.Equal(AgentStopReasons.StepWithoutToolPrefix + "1", blocked.Reason);
        Assert.Equal(AgentRunStatuses.Blocked, agent.GetRun(runBlocked.RunId)!.Status);
        Assert.Empty(agent.ListAttempts(runBlocked.RunId));
        Assert.NotEqual(PlanStepStatuses.Completed, planner.GetPlan(noTool.Id).Steps[0].Status);

        // CancellationToken → CANCELLED без створення спроб і без виконання кроків.
        var plan = TwoStepPlan(planner);
        var run = agent.CreateRun(new AgentRunCreateInput { ActivePlanId = plan.Id });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = await agent.ExecuteLoopAsync(run.RunId, cancellationToken: cts.Token);
        Assert.Equal(AgentLoopOutcomes.Cancelled, cancelled.Outcome);
        Assert.Equal(AgentRunStatuses.Cancelled, cancelled.RunStatus);
        Assert.Equal(AgentStopReasons.Cancelled, cancelled.Reason);
        Assert.Equal(AgentRunStatuses.Cancelled, agent.GetRun(run.RunId)!.Status);
        Assert.Empty(agent.ListAttempts(run.RunId));
        Assert.NotEqual(PlanStepStatuses.Completed, planner.GetPlan(plan.Id).Steps[0].Status);
        Assert.Null(planner.GetPlan(plan.Id).Steps[0].ExecutionStatus);

        // Повторний виклик після скасування не змінює термінальний стан і не виконує кроків.
        var again = await agent.ExecuteLoopAsync(run.RunId);
        Assert.Equal(AgentLoopOutcomes.Cancelled, again.Outcome);
        Assert.Equal(AgentRunStatuses.Cancelled, again.RunStatus);
        Assert.Empty(agent.ListAttempts(run.RunId));
    }
}
