using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Nomad.Ai;
using Nomad.Chat.Tools;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Chat;

/// <summary>Результат кроку плану для Unified Context (джерело TASK_STEP_RESULTS).</summary>
public sealed record PlanStepResultItem(int Number, string Name, string Result);

/// <summary>
/// ADVANCED-01B Task Planner: робоча система керування планами завдань.
/// Плани, кроки, залежності, статуси, результати й пропозиції змін зберігаються в спільній SQLite.
/// Без LLM працюють ручне керування, шаблони й розбір послідовності кроків; з локальною LLM —
/// генерація та пропозиції змін із перевіркою структури (одна спроба виправлення формату).
/// Кроки ніколи не виконуються автоматично: автономне виконання й Tool Broker не реалізовано.
/// </summary>
public sealed class TaskPlannerService : ITaskPlanner
{
    public const int MaxSteps = 20;
    public const int MaxPlans = 500;
    public const int MaxNameChars = 120;
    public const int MaxDescriptionChars = 2000;
    public const int MaxResultChars = 4000;
    public const int MaxCapabilities = 10;
    public const string LogSource = "task-planner";
    private const int LlmTimeoutMs = 45000;
    private const int MaxLlmRawChars = 4000;

    private static readonly string[] TerminalStepStatuses =
    {
        PlanStepStatuses.Completed, PlanStepStatuses.Failed, PlanStepStatuses.Skipped, PlanStepStatuses.Cancelled
    };

    private static readonly Regex NumberedListRegex = new(@"(?im)^\s*\d+\s*[.)\-–—]\s*", RegexOptions.Compiled);
    private static readonly Regex StepMarkerRegex = new(@"(?i)\b(?:крок|шаг|step)\s*\d+\s*[:.)\-–—]?\s*", RegexOptions.Compiled);
    private static readonly Regex ConnectorRegex = new(
        @"(?i)\s*[,;.]?\s*\b(?:потім|потом|далі|далее|then|нарешті|наконец|finally|після\s+цього|после\s+этого|по-друге|во-вторых|secondly|по-третє|в-третьих|thirdly|по-четверте|в-четвертых|fourthly|по-п'яте|в-пятых|fifthly)\b[\s,:;\-–—]*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LeadConnectorRegex = new(
        @"^\s*(?:спочатку|сначала|first(?:ly)?|по-перше|во-первых|потім|потом|then|далі|далее|нарешті|наконец|finally|по-друге|во-вторых|secondly|по-третє|в-третьих|thirdly|після\s+цього|после\s+этого)\b[\s,:;\-–—]*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly NomadDatabase _database;
    private readonly INomadLog _log;
    private readonly object _writeLock = new();

    public TaskPlannerService(NomadDatabase database, INomadLog log, ILlmProvider? llmProvider = null)
    {
        _database = database;
        _log = log;
        LlmProvider = llmProvider ?? new NullLlmProvider();
    }

    /// <summary>Постачальник локальної LLM (композиційний корінь передає AiModule.LlmProvider; тести можуть підмінити).</summary>
    public ILlmProvider LlmProvider { get; set; }

    /// <summary>ADVANCED-01E: Tool Broker для виконання окремих кроків із ToolId (встановлюється composition root).</summary>
    public Tools.ToolBrokerService? ToolBroker { get; set; }

    // ==================== внутрішні рядки ====================

    private sealed class PlanRow
    {
        public string Id = "";
        public string Name = "";
        public string Description = "";
        public string OriginalRequest = "";
        public string Goal = "";
        public string Status = PlanStatuses.Draft;
        public string Language = ChatLanguages.Ukrainian;
        public string Source = PlanSources.Manual;
        public string? ConversationId;
        public string? MessageId;
        public int Version = 1;
        public string CreatedAt = "";
        public string UpdatedAt = "";
    }

    private sealed class StepRow
    {
        public string Id = "";
        public string PlanId = "";
        public int Number;
        public string Name = "";
        public string Description = "";
        public string ExpectedResult = "";
        public string Status = PlanStepStatuses.Pending;
        public List<string> DependsOn = new();
        public List<string> RequiredCapabilities = new();
        public string PermissionLevel = PlanPermissionLevels.A;
        public string ActualResult = "";
        public string Notes = "";
        public string CreatedAt = "";
        public string UpdatedAt = "";
        public string? CompletedAt;
        // ADVANCED-01E
        public string ToolId = "";
        public string ToolParameters = "{}";
        public string RequiredPermission = "";
        public string ApprovalStatus = "";
        public string ExecutionStatus = "";
        public string ResultReference = "";
    }

    private sealed class StepDraft
    {
        public string Name = "";
        public string Description = "";
        public string ExpectedResult = "";
        public string PermissionLevel = PlanPermissionLevels.A;
        public List<string> RequiredCapabilities = new();
        public List<int> DependsOnNumbers = new();
        // ADVANCED-01F §14: крок плану може посилатися на Tool ID (виконується лише вручну через Tool Broker).
        public string ToolId = "";
        public JsonObject? Parameters;
    }

    private sealed class PlanDraft
    {
        public string Name = "";
        public string Description = "";
        public string Goal = "";
        public List<StepDraft> Steps = new();
    }

    // ==================== публічні читання ====================

    public TaskPlannerSummary GetSummary()
    {
        var (llmAvailable, llmStatus) = LlmState();
        try
        {
            using var cn = _database.OpenConnection();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            using (var cmd = cn.CreateCommand())
            {
                cmd.CommandText = "SELECT status, COUNT(*) FROM task_plans GROUP BY status;";
                using var r = cmd.ExecuteReader();
                while (r.Read()) counts[r.GetString(0)] = r.GetInt32(1);
            }
            int pending;
            using (var cmd = cn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM task_plan_proposals WHERE status = 'PENDING';";
                pending = Convert.ToInt32(cmd.ExecuteScalar());
            }
            int Get(string s) => counts.TryGetValue(s, out var v) ? v : 0;
            var active = Get(PlanStatuses.Ready) + Get(PlanStatuses.InProgress) + Get(PlanStatuses.Waiting) +
                         Get(PlanStatuses.Blocked) + Get(PlanStatuses.Paused);
            return new TaskPlannerSummary
            {
                Status = "READY",
                Total = counts.Values.Sum(),
                Active = active,
                Draft = Get(PlanStatuses.Draft),
                Completed = Get(PlanStatuses.Completed),
                Blocked = Get(PlanStatuses.Blocked),
                Paused = Get(PlanStatuses.Paused),
                Cancelled = Get(PlanStatuses.Cancelled),
                Failed = Get(PlanStatuses.Failed),
                PendingProposals = pending,
                LlmGeneration = llmAvailable ? "AVAILABLE" : (llmStatus == "ERROR" ? "UNAVAILABLE" : "NOT CONFIGURED"),
                LlmStatus = llmStatus
            };
        }
        catch
        {
            return new TaskPlannerSummary
            {
                Status = "ERROR",
                LlmGeneration = llmAvailable ? "AVAILABLE" : "NOT CONFIGURED",
                LlmStatus = llmStatus
            };
        }
    }

    public IReadOnlyList<TaskPlanSummary> ListPlans(string? status = null, string? conversationId = null)
    {
        using var cn = _database.OpenConnection();
        var plans = LoadPlanRows(cn, null, status, conversationId);
        var result = new List<TaskPlanSummary>(plans.Count);
        foreach (var p in plans)
        {
            var steps = LoadSteps(cn, null, p.Id);
            var progress = ComputeProgress(steps);
            var pending = FindPendingProposalId(cn, p.Id);
            result.Add(new TaskPlanSummary
            {
                Id = p.Id, Name = p.Name, Status = p.Status, Language = p.Language, Source = p.Source,
                ConversationId = p.ConversationId, Version = p.Version, CreatedAt = p.CreatedAt, UpdatedAt = p.UpdatedAt,
                StepsTotal = steps.Count,
                StepsCompleted = steps.Count(s => s.Status == PlanStepStatuses.Completed),
                StepsBlocked = steps.Count(s => s.Status == PlanStepStatuses.Blocked),
                ProgressPercent = progress.Percent,
                PendingProposalId = pending
            });
        }
        return result;
    }

    public TaskPlan GetPlan(string idOrPrefix)
    {
        using var cn = _database.OpenConnection();
        var plan = ResolvePlan(cn, null, idOrPrefix);
        return Decorate(cn, null, plan);
    }

    public bool PlanExists(string id)
    {
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM task_plans WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    /// <summary>Останній план для розмови (перевага — незавершений), або останній активний план взагалі.</summary>
    public TaskPlan? FindPlanForConversation(string? conversationId)
    {
        using var cn = _database.OpenConnection();
        PlanRow? row = null;
        if (!string.IsNullOrWhiteSpace(conversationId))
        {
            var all = LoadPlanRows(cn, null, null, conversationId);
            row = all.FirstOrDefault(p => !PlanStatuses.IsTerminal(p.Status)) ?? all.FirstOrDefault();
        }
        if (row is null)
        {
            var all = LoadPlanRows(cn, null, null, null);
            row = all.FirstOrDefault(p => !PlanStatuses.IsTerminal(p.Status));
        }
        return row is null ? null : Decorate(cn, null, row);
    }

    public IReadOnlyList<PlanStepResultItem> GetStepResults(string? conversationId, int maxItems = 8, int maxChars = 600)
    {
        using var cn = _database.OpenConnection();
        PlanRow? row = null;
        if (!string.IsNullOrWhiteSpace(conversationId))
        {
            var all = LoadPlanRows(cn, null, null, conversationId);
            row = all.FirstOrDefault(p => !PlanStatuses.IsTerminal(p.Status)) ?? all.FirstOrDefault();
        }
        if (row is null)
        {
            var all = LoadPlanRows(cn, null, null, null);
            row = all.FirstOrDefault(p => !PlanStatuses.IsTerminal(p.Status)) ?? all.FirstOrDefault();
        }
        if (row is null) return Array.Empty<PlanStepResultItem>();
        var steps = LoadSteps(cn, null, row.Id)
            .Where(s => s.Status == PlanStepStatuses.Completed && !string.IsNullOrWhiteSpace(s.ActualResult))
            .OrderByDescending(s => s.CompletedAt ?? s.UpdatedAt)
            .Take(maxItems)
            .OrderBy(s => s.Number)
            .ToList();
        return steps.Select(s => new PlanStepResultItem(s.Number, s.Name, Truncate(s.ActualResult, maxChars))).ToList();
    }

    // ==================== план: створення й редагування ====================

    public TaskPlan CreatePlan(TaskPlanCreateInput input, string actor = "user")
    {
        lock (_writeLock)
        {
            var name = RequireName(input.Name, "name");
            var language = ChatLanguages.IsSupported(input.Language) ? input.Language! : ChatLanguages.Ukrainian;
            var source = input.Source is not null && PlanSources.All.Contains(input.Source) ? input.Source : PlanSources.Manual;
            var status = input.Activate == true ? PlanStatuses.Ready : PlanStatuses.Draft;
            var now = Now();
            var plan = new PlanRow
            {
                Id = NewId("plan_"),
                Name = name,
                Description = CleanText(input.Description, MaxDescriptionChars, "description"),
                Goal = CleanText(input.Goal, MaxDescriptionChars, "goal"),
                OriginalRequest = CleanText(input.OriginalRequest, MaxDescriptionChars, "originalRequest"),
                Status = status,
                Language = language,
                Source = source,
                ConversationId = string.IsNullOrWhiteSpace(input.ConversationId) ? null : input.ConversationId!.Trim(),
                MessageId = string.IsNullOrWhiteSpace(input.MessageId) ? null : input.MessageId!.Trim(),
                Version = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            var inputs = input.Steps ?? Array.Empty<TaskPlanStepInput>();
            if (inputs.Count > MaxSteps) throw LimitSteps();
            var steps = new List<StepRow>(inputs.Count);
            for (var i = 0; i < inputs.Count; i++)
            {
                var si = inputs[i];
                steps.Add(new StepRow
                {
                    Id = NewId("step_"),
                    PlanId = plan.Id,
                    Number = i + 1,
                    Name = RequireName(si.Name, $"steps[{i}].name"),
                    Description = CleanText(si.Description, MaxDescriptionChars, $"steps[{i}].description"),
                    ExpectedResult = CleanText(si.ExpectedResult, MaxDescriptionChars, $"steps[{i}].expectedResult"),
                    Status = PlanStepStatuses.Pending,
                    PermissionLevel = NormalizePermission(si.PermissionLevel, $"steps[{i}].permissionLevel"),
                    RequiredCapabilities = NormalizeCapabilities(si.RequiredCapabilities, $"steps[{i}].requiredCapabilities"),
                    ActualResult = CleanText(si.ActualResult, MaxResultChars, $"steps[{i}].actualResult"),
                    Notes = CleanText(si.Notes, MaxDescriptionChars, $"steps[{i}].notes"),
                    CreatedAt = now,
                    UpdatedAt = now
                });
                ApplyToolInput(steps[^1], si);
            }
            // Залежності під час створення: номери 1..N (або id/префікс).
            for (var i = 0; i < inputs.Count; i++)
            {
                var deps = inputs[i].DependsOn;
                if (deps is null || deps.Count == 0) continue;
                var resolved = new List<string>();
                foreach (var token in deps)
                {
                    var t = (token ?? "").Trim();
                    if (t.Length == 0 || t.Equals("none", StringComparison.OrdinalIgnoreCase)) continue;
                    StepRow? target = null;
                    if (int.TryParse(t, out var n) && n >= 1 && n <= steps.Count)
                        target = steps[n - 1];
                    else
                        target = steps.FirstOrDefault(s => s.Id == t) ??
                                 steps.FirstOrDefault(s => s.Id.StartsWith(t, StringComparison.OrdinalIgnoreCase));
                    if (target is null)
                        throw PlanError(NomadErrorCodes.PlanDependencyMissing,
                            $"Крок {i + 1}: залежність '{t}' не знайдено серед кроків плану.");
                    if (target.Number == i + 1)
                        throw PlanError(NomadErrorCodes.PlanDependencyCycle, $"Крок {i + 1} не може залежати від самого себе.");
                    if (!resolved.Contains(target.Id)) resolved.Add(target.Id);
                }
                steps[i].DependsOn = resolved;
            }
            ValidateGraph(steps);

            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var count = CountPlans(cn, tx);
            if (count >= MaxPlans) throw PlanError(NomadErrorCodes.PlanLimitReached,
                $"Досягнуто ліміт кількості планів ({MaxPlans}). Видаліть непотрібні плани.");
            RefreshReadiness(steps, language, now);
            RecomputePlanStatus(plan, steps);
            InsertPlan(cn, tx, plan, steps);
            tx.Commit();
            Log("plan_created", "План створено.", new()
            {
                ["planId"] = plan.Id, ["source"] = plan.Source, ["status"] = plan.Status,
                ["steps"] = steps.Count.ToString(), ["actor"] = actor
            });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan UpdatePlan(string idOrPrefix, string? name, string? description, string? goal, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, idOrPrefix);
            if (name is not null) plan.Name = RequireName(name, "name");
            if (description is not null) plan.Description = CleanText(description, MaxDescriptionChars, "description");
            if (goal is not null) plan.Goal = CleanText(goal, MaxDescriptionChars, "goal");
            plan.UpdatedAt = Now();
            plan.Version++;
            SavePlan(cn, tx, plan, LoadSteps(cn, tx, plan.Id));
            tx.Commit();
            Log("plan_changed", "План змінено.", new() { ["planId"] = plan.Id, ["actor"] = actor });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan SetPlanStatus(string idOrPrefix, string status, string actor = "user")
    {
        lock (_writeLock)
        {
            var target = (status ?? "").Trim().ToUpperInvariant();
            if (!PlanStatuses.IsKnown(target)) throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"Невідомий статус плану: '{status}'.");
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, idOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (!CanTransition(plan.Status, target))
                throw PlanError(NomadErrorCodes.PlanInvalidStatus,
                    $"Перехід статусу плану {plan.Status} → {target} недозволений.", ("planId", plan.Id), ("from", plan.Status), ("to", target));
            if (target == PlanStatuses.Completed)
            {
                var mandatory = steps.Where(s => !PlanStepStatuses.ExcludedFromProgress.Contains(s.Status)).ToList();
                if (steps.Count == 0 || mandatory.Count == 0 || mandatory.Any(s => s.Status != PlanStepStatuses.Completed))
                    throw PlanError(NomadErrorCodes.PlanInvalidStatus,
                        "План не можна позначити COMPLETED, поки не завершено всі обов'язкові кроки.");
            }
            var from = plan.Status;
            plan.Status = target;
            plan.UpdatedAt = Now();
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("plan_status_changed", "Статус плану змінено.", new()
            {
                ["planId"] = plan.Id, ["from"] = from, ["to"] = target, ["actor"] = actor
            });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan PausePlan(string idOrPrefix, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, idOrPrefix);
            if (plan.Status == PlanStatuses.Paused) return Decorate(cn, null, plan);
            if (plan.Status is not (PlanStatuses.Ready or PlanStatuses.InProgress or PlanStatuses.Waiting or PlanStatuses.Blocked))
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status} не можна призупинити.");
            var from = plan.Status;
            plan.Status = PlanStatuses.Paused;
            plan.UpdatedAt = Now();
            plan.Version++;
            SavePlan(cn, tx, plan, LoadSteps(cn, tx, plan.Id));
            tx.Commit();
            Log("plan_paused", "План призупинено.", new() { ["planId"] = plan.Id, ["from"] = from, ["actor"] = actor });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan ResumePlan(string idOrPrefix, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, idOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (plan.Status == PlanStatuses.Paused)
            {
                plan.Status = steps.Any(s => s.Status is PlanStepStatuses.InProgress or PlanStepStatuses.Completed)
                    ? PlanStatuses.InProgress
                    : PlanStatuses.Ready;
                plan.UpdatedAt = Now();
                plan.Version++;
                SavePlan(cn, tx, plan, steps);
                tx.Commit();
                Log("plan_resumed", "План відновлено.", new() { ["planId"] = plan.Id, ["to"] = plan.Status, ["actor"] = actor });
            }
            else if (plan.Status is not (PlanStatuses.Ready or PlanStatuses.InProgress or PlanStatuses.Waiting or PlanStatuses.Blocked))
            {
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status} не призупинено.");
            }
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan CancelPlan(string idOrPrefix, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, idOrPrefix);
            if (plan.Status == PlanStatuses.Cancelled) return Decorate(cn, null, plan);
            if (plan.Status == PlanStatuses.Completed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, "Завершений план не можна скасувати.");
            var from = plan.Status;
            plan.Status = PlanStatuses.Cancelled;
            plan.UpdatedAt = Now();
            plan.Version++;
            SavePlan(cn, tx, plan, LoadSteps(cn, tx, plan.Id));
            tx.Commit();
            Log("plan_cancelled", "План скасовано.", new() { ["planId"] = plan.Id, ["from"] = from, ["actor"] = actor });
            return Decorate(cn, null, plan);
        }
    }

    public void DeletePlan(string idOrPrefix, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, idOrPrefix);
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM task_plans WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", plan.Id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            Log("plan_deleted", "План видалено.", new() { ["planId"] = plan.Id, ["actor"] = actor });
        }
    }

    // ==================== кроки ====================

    public TaskPlan AddStep(string planIdOrPrefix, TaskPlanStepInput input, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (PlanStatuses.IsTerminal(plan.Status))
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status} не можна змінювати.");
            if (steps.Count >= MaxSteps) throw LimitSteps();
            var now = Now();
            var step = new StepRow
            {
                Id = NewId("step_"),
                PlanId = plan.Id,
                Number = steps.Count + 1,
                Name = RequireName(input.Name, "name"),
                Description = CleanText(input.Description, MaxDescriptionChars, "description"),
                ExpectedResult = CleanText(input.ExpectedResult, MaxDescriptionChars, "expectedResult"),
                Status = PlanStepStatuses.Pending,
                PermissionLevel = NormalizePermission(input.PermissionLevel, "permissionLevel"),
                RequiredCapabilities = NormalizeCapabilities(input.RequiredCapabilities, "requiredCapabilities"),
                ActualResult = CleanText(input.ActualResult, MaxResultChars, "actualResult"),
                Notes = CleanText(input.Notes, MaxDescriptionChars, "notes"),
                CreatedAt = now,
                UpdatedAt = now
            };
            ApplyToolInput(step, input);
            if (input.DependsOn is { Count: > 0 })
                step.DependsOn = ResolveDependencies(steps, input.DependsOn, step.Id);
            steps.Add(step);
            ValidateGraph(steps);
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_added", "Крок додано.", new()
            {
                ["planId"] = plan.Id, ["stepId"] = step.Id, ["number"] = step.Number.ToString(), ["actor"] = actor
            });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan UpdateStep(string planIdOrPrefix, string stepRef, TaskPlanStepInput input, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (PlanStatuses.IsTerminal(plan.Status))
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status} не можна змінювати.");
            var step = ResolveStep(steps, stepRef);
            var now = Now();
            if (input.Name is not null) step.Name = RequireName(input.Name, "name");
            if (input.Description is not null) step.Description = CleanText(input.Description, MaxDescriptionChars, "description");
            if (input.ExpectedResult is not null) step.ExpectedResult = CleanText(input.ExpectedResult, MaxDescriptionChars, "expectedResult");
            if (input.PermissionLevel is not null) step.PermissionLevel = NormalizePermission(input.PermissionLevel, "permissionLevel");
            if (input.RequiredCapabilities is not null)
                step.RequiredCapabilities = NormalizeCapabilities(input.RequiredCapabilities, "requiredCapabilities");
            if (input.ActualResult is not null) step.ActualResult = CleanText(input.ActualResult, MaxResultChars, "actualResult");
            if (input.Notes is not null) step.Notes = CleanText(input.Notes, MaxDescriptionChars, "notes");
            ApplyToolInput(step, input);
            if (input.DependsOn is not null)
            {
                step.DependsOn = ResolveDependencies(steps, input.DependsOn, step.Id);
                ValidateGraph(steps);
            }
            step.UpdatedAt = now;
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_changed", "Крок змінено.", new() { ["planId"] = plan.Id, ["stepId"] = step.Id, ["actor"] = actor });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan DeleteStep(string planIdOrPrefix, string stepRef, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (PlanStatuses.IsTerminal(plan.Status))
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status} не можна змінювати.");
            var step = ResolveStep(steps, stepRef);
            if (step.Status == PlanStepStatuses.Completed && !string.IsNullOrWhiteSpace(step.ActualResult))
                throw PlanError(NomadErrorCodes.PlanStepCompletedProtected,
                    "Крок виконано й має результат: видалення заборонено, щоб не втратити результати. " +
                    "Позначте крок SKIPPED або скасуйте план.", ("planId", plan.Id), ("stepId", step.Id));
            steps.Remove(step);
            foreach (var s in steps) s.DependsOn.Remove(step.Id);
            Renumber(steps);
            var now = Now();
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_deleted", "Крок видалено.", new() { ["planId"] = plan.Id, ["stepId"] = step.Id, ["actor"] = actor });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan MoveStep(string planIdOrPrefix, string stepRef, int newNumber, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (PlanStatuses.IsTerminal(plan.Status))
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status} не можна змінювати.");
            var step = ResolveStep(steps, stepRef);
            steps.Remove(step);
            var index = Math.Clamp(newNumber - 1, 0, steps.Count);
            steps.Insert(index, step);
            Renumber(steps);
            var now = Now();
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_moved", "Крок переміщено.", new()
            {
                ["planId"] = plan.Id, ["stepId"] = step.Id, ["to"] = step.Number.ToString(), ["actor"] = actor
            });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan SetStepDependencies(string planIdOrPrefix, string stepRef, IReadOnlyList<string> dependsOn, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (PlanStatuses.IsTerminal(plan.Status))
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status} не можна змінювати.");
            var step = ResolveStep(steps, stepRef);
            step.DependsOn = ResolveDependencies(steps, dependsOn, step.Id);
            ValidateGraph(steps);
            var now = Now();
            step.UpdatedAt = now;
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_dependencies_changed", "Залежності кроку змінено.", new()
            {
                ["planId"] = plan.Id, ["stepId"] = step.Id, ["dependencies"] = step.DependsOn.Count.ToString(), ["actor"] = actor
            });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan StartStep(string planIdOrPrefix, string stepRef, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (plan.Status is PlanStatuses.Paused or PlanStatuses.Cancelled or PlanStatuses.Completed or PlanStatuses.Failed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status}: запуск кроку неможливий.");
            var step = ResolveStep(steps, stepRef);
            if (step.Status == PlanStepStatuses.Completed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, "Крок уже виконано.");
            if (step.Status == PlanStepStatuses.InProgress)
                return Decorate(cn, null, plan);
            var now = Now();
            var notCompleted = UnmetDependencies(steps, step);
            if (notCompleted.Count > 0)
            {
                step.Status = PlanStepStatuses.Blocked;
                step.Notes = WithMarker(step.Notes, "dependency_not_completed",
                    T(plan.Language,
                        $"не завершено залежні кроки: {string.Join(", ", notCompleted.Select(s => s.Number))}",
                        $"не завершены зависимые шаги: {string.Join(", ", notCompleted.Select(s => s.Number))}",
                        $"dependency steps are not completed: {string.Join(", ", notCompleted.Select(s => s.Number))}"));
                step.UpdatedAt = now;
                RefreshReadiness(steps, plan.Language, now);
                RecomputePlanStatus(plan, steps);
                plan.UpdatedAt = now;
                plan.Version++;
                SavePlan(cn, tx, plan, steps);
                tx.Commit();
                Log("step_blocked", "Крок заблоковано: попередній крок не виконано.", new()
                {
                    ["planId"] = plan.Id, ["stepId"] = step.Id, ["reason"] = "dependency_not_completed", ["actor"] = actor
                });
                return Decorate(cn, null, plan);
            }
            var missing = MissingCapabilitiesFor(step);
            if (missing.Count > 0)
            {
                step.Status = PlanStepStatuses.Blocked;
                step.Notes = WithMarker(step.Notes, "capability_missing", CapabilityNote(missing, plan.Language));
                step.UpdatedAt = now;
                RefreshReadiness(steps, plan.Language, now);
                RecomputePlanStatus(plan, steps);
                plan.UpdatedAt = now;
                plan.Version++;
                SavePlan(cn, tx, plan, steps);
                tx.Commit();
                Log("step_blocked", "Крок заблоковано: відсутній інструмент.", new()
                {
                    ["planId"] = plan.Id, ["stepId"] = step.Id, ["reason"] = "capability_missing",
                    ["missing"] = string.Join(",", missing), ["actor"] = actor
                });
                return Decorate(cn, null, plan);
            }
            step.Status = PlanStepStatuses.InProgress;
            step.Notes = WithoutMarker(step.Notes, "dependency_not_completed");
            step.Notes = WithoutMarker(step.Notes, "capability_missing");
            step.UpdatedAt = now;
            if (plan.Status is PlanStatuses.Draft or PlanStatuses.Ready or PlanStatuses.Waiting or PlanStatuses.Blocked)
                plan.Status = PlanStatuses.InProgress;
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_started", "Крок розпочато.", new() { ["planId"] = plan.Id, ["stepId"] = step.Id, ["actor"] = actor });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan CompleteStep(string planIdOrPrefix, string stepRef, string? result, bool confirmWithoutResult = false,
        string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (plan.Status is PlanStatuses.Paused or PlanStatuses.Cancelled or PlanStatuses.Completed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status}: позначення кроку виконаним неможливе.");
            var step = ResolveStep(steps, stepRef);
            if (step.Status == PlanStepStatuses.Completed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, "Крок уже позначено виконаним.");
            var actual = (result ?? "").Trim();
            if (actual.Length == 0)
            {
                if (!confirmWithoutResult)
                    throw PlanError(NomadErrorCodes.PlanStepResultRequired,
                        "Щоб позначити крок виконаним, потрібен фактичний результат (або явне підтвердження користувача).",
                        ("planId", plan.Id), ("stepId", step.Id));
                actual = T(plan.Language, "Підтверджено користувачем без деталей.", "Подтверждено пользователем без деталей.",
                    "Confirmed by the user without details.");
            }
            var notCompleted = UnmetDependencies(steps, step);
            if (notCompleted.Count > 0)
                throw PlanError(NomadErrorCodes.PlanDependencyNotCompleted,
                    T(plan.Language,
                        $"Крок неможливо завершити: спочатку завершіть кроки {string.Join(", ", notCompleted.Select(s => s.Number))}.",
                        $"Шаг нельзя завершить: сначала завершите шаги {string.Join(", ", notCompleted.Select(s => s.Number))}.",
                        $"The step cannot be completed: finish steps {string.Join(", ", notCompleted.Select(s => s.Number))} first."),
                    ("planId", plan.Id), ("stepId", step.Id));
            var now = Now();
            step.Status = PlanStepStatuses.Completed;
            step.ActualResult = Truncate(actual, MaxResultChars);
            step.CompletedAt = now;
            step.UpdatedAt = now;
            step.Notes = WithoutMarker(step.Notes, "dependency_not_completed");
            step.Notes = WithoutMarker(step.Notes, "capability_missing");
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_completed", "Крок позначено виконаним.", new()
            {
                ["planId"] = plan.Id, ["stepId"] = step.Id, ["actor"] = actor,
                ["planStatus"] = plan.Status
            });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan FailStep(string planIdOrPrefix, string stepRef, string? reason, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (plan.Status is PlanStatuses.Paused or PlanStatuses.Cancelled or PlanStatuses.Completed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status}: зміна кроку неможлива.");
            var step = ResolveStep(steps, stepRef);
            var why = (reason ?? "").Trim();
            if (why.Length == 0)
                why = T(plan.Language, "Причину не вказано.", "Причина не указана.", "No reason provided.");
            var now = Now();
            step.Status = PlanStepStatuses.Failed;
            step.Notes = WithMarker(step.Notes, "failed", Truncate(why, MaxDescriptionChars));
            step.UpdatedAt = now;
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_failed", "Крок позначено невдалим.", new()
            {
                ["planId"] = plan.Id, ["stepId"] = step.Id, ["actor"] = actor
            });
            return Decorate(cn, null, plan);
        }
    }

    /// <summary>
    /// ADVANCED-01E §18: виконання ОКРЕМОГО кроку плану через Tool Broker (лише явний виклик, не автоматично).
    /// Крок із ToolId виконується з урахуванням залежностей і рівня дозволу; рівень C на етапі 01E не виконується.
    /// Якщо інструмент потребує підтвердження, крок переходить у WAITING і чекає рішення користувача.
    /// </summary>
    public async Task<TaskPlanStepExecutionResult> ExecuteStepAsync(string planIdOrPrefix, string stepRef,
        string actor = "user", CancellationToken cancellationToken = default)
    {
        var broker = ToolBroker;
        if (broker is null)
            throw PlanError(NomadErrorCodes.ToolModuleDisabled,
                "Tool Broker не підключено: виконання кроку через інструменти неможливе.");

        string planId, stepId, language, toolId, toolParameters;
        string? conversationId;
        using (var cn = _database.OpenConnection())
        {
            var plan = ResolvePlan(cn, null, planIdOrPrefix);
            var steps = LoadSteps(cn, null, plan.Id);
            language = plan.Language;
            if (PlanStatuses.IsTerminal(plan.Status) || plan.Status == PlanStatuses.Paused)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus,
                    T(language, $"План у статусі {plan.Status}: виконання кроку неможливе.",
                        $"План в статусе {plan.Status}: выполнение шага невозможно.",
                        $"Plan is in status {plan.Status}: the step cannot be executed."));
            var step = ResolveStep(steps, stepRef);
            if (step.Status == PlanStepStatuses.Completed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus,
                    T(language, "Крок уже виконано.", "Шаг уже выполнен.", "The step has already been completed."));
            var notCompleted = UnmetDependencies(steps, step);
            if (notCompleted.Count > 0)
                throw PlanError(NomadErrorCodes.PlanDependencyNotCompleted,
                    T(language,
                        $"Крок неможливо виконати: спочатку завершіть кроки {string.Join(", ", notCompleted.Select(s => s.Number))}.",
                        $"Шаг нельзя выполнить: сначала завершите шаги {string.Join(", ", notCompleted.Select(s => s.Number))}.",
                        $"The step cannot be executed: finish steps {string.Join(", ", notCompleted.Select(s => s.Number))} first."),
                    ("planId", plan.Id), ("stepId", step.Id));
            if (string.IsNullOrWhiteSpace(step.ToolId))
                throw PlanError(NomadErrorCodes.PlanInvalid,
                    T(language, "Крок не має ToolId: вкажіть toolId під час створення або редагування кроку.",
                        "Шаг не имеет ToolId: укажите toolId при создании или редактировании шага.",
                        "The step has no ToolId: set toolId when creating or editing the step."),
                    ("planId", plan.Id), ("stepId", step.Id));
            if (string.Equals(step.RequiredPermission, PermissionScopes.SeparatePermission, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(step.PermissionLevel, PlanPermissionLevels.C, StringComparison.OrdinalIgnoreCase))
                throw PlanError(NomadErrorCodes.ToolPermissionDenied,
                    T(language, "Крок рівня C (окремий дозвіл) не виконується на етапі ADVANCED-01E.",
                        "Шаг уровня C (отдельное разрешение) не выполняется на этапе ADVANCED-01E.",
                        "A level C step (separate permission) is not executed in stage ADVANCED-01E."),
                    ("planId", plan.Id), ("stepId", step.Id));
            planId = plan.Id;
            stepId = step.Id;
            conversationId = plan.ConversationId;
            toolId = step.ToolId;
            toolParameters = step.ToolParameters;
        }

        var parameters = ToolParameters.TryParse(toolParameters) ?? new JsonObject();
        var result = await broker.ExecuteAsync(new Tools.ToolRequestInput
        {
            ToolId = toolId,
            Parameters = parameters,
            Source = Tools.ToolRequestSources.TaskPlanner,
            PlanId = planId,
            StepId = stepId,
            ConversationId = conversationId,
            UserContext = actor
        }, cancellationToken);

        TaskPlan updated;
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planId);
            var steps = LoadSteps(cn, tx, plan.Id);
            var step = steps.FirstOrDefault(s => s.Id == stepId) ?? ResolveStep(steps, stepId);
            var now = Now();
            step.ToolId = toolId;
            step.ResultReference = result.RequestId;
            step.ExecutionStatus = result.Status;
            ApplyToolResultToStep(step, result, language, now);
            step.UpdatedAt = now;
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_tool_executed", "Крок виконано через Tool Broker.", new()
            {
                ["planId"] = plan.Id, ["stepId"] = step.Id, ["actor"] = actor,
                ["toolId"] = toolId, ["requestId"] = result.RequestId, ["status"] = result.Status
            });
            updated = Decorate(cn, null, plan);
        }

        var updatedStep = updated.Steps.FirstOrDefault(s => s.Id == stepId);
        return new TaskPlanStepExecutionResult
        {
            Plan = updated,
            Step = updatedStep,
            Tool = result,
            Executed = result.Success,
            WaitingApproval = result.Status == Tools.ToolExecutionStatuses.WaitingApproval,
            Message = result.Success
                ? T(language, $"Крок виконано через Tool Broker (запит {result.RequestId}).",
                    $"Шаг выполнен через Tool Broker (запрос {result.RequestId}).",
                    $"The step was executed through the Tool Broker (request {result.RequestId}).")
                : result.Message
        };
    }

    /// <summary>Застосувати результат Tool Broker до кроку плану (спільна логіка ручного та зовнішнього завершення).</summary>
    private void ApplyToolResultToStep(StepRow step, Tools.ToolResult result, string language, string now)
    {
        if (result.Status == Tools.ToolExecutionStatuses.WaitingApproval)
        {
            step.Status = PlanStepStatuses.Waiting;
            step.ApprovalStatus = Tools.ToolApprovalStatuses.Pending;
            step.Notes = WithMarker(step.Notes, "tool_waiting_approval",
                T(language, $"Очікує підтвердження (запит {result.RequestId}).",
                    $"Ожидает подтверждения (запрос {result.RequestId}).",
                    $"Waiting for approval (request {result.RequestId})."));
        }
        else if (result.Success)
        {
            step.Status = PlanStepStatuses.Completed;
            step.ApprovalStatus = result.ApprovalStatus == Tools.ToolApprovalStatuses.Approved || result.ApprovalRequired
                ? Tools.ToolApprovalStatuses.Approved
                : Tools.ToolApprovalStatuses.NotRequired;
            var dataSummary = Tools.ToolTexts.DataSummary(result.Data, language);
            step.ActualResult = Truncate(string.IsNullOrWhiteSpace(dataSummary) ? result.Message : dataSummary, MaxResultChars);
            step.CompletedAt = now;
            step.Notes = WithoutMarker(step.Notes, "tool_waiting_approval");
            step.Notes = WithoutMarker(step.Notes, "dependency_not_completed");
            step.Notes = WithoutMarker(step.Notes, "capability_missing");
        }
        else
        {
            step.Status = PlanStepStatuses.Failed;
            step.ApprovalStatus = result.Status == Tools.ToolExecutionStatuses.Rejected
                ? Tools.ToolApprovalStatuses.Rejected
                : result.Status == Tools.ToolExecutionStatuses.Cancelled
                    ? Tools.ToolApprovalStatuses.Cancelled
                    : result.ErrorCode == Tools.ToolErrorCodes.ApprovalExpired
                        ? Tools.ToolApprovalStatuses.Expired
                        : result.Status == Tools.ToolExecutionStatuses.Denied ? Tools.ToolApprovalStatuses.NotRequired : step.ApprovalStatus;
            step.Notes = WithMarker(step.Notes, "failed",
                Truncate($"{result.Message}{(string.IsNullOrWhiteSpace(result.ErrorCode) ? "" : " [" + result.ErrorCode + "]")}", MaxDescriptionChars));
            step.Notes = WithoutMarker(step.Notes, "tool_waiting_approval");
        }
    }

    /// <summary>
    /// ADVANCED-01G.1 (BL-80): зовнішнє завершення запиту Tool Broker (підтвердження, відхилення або скасування
    /// поза ExecuteStepAsync) синхронізує крок плану, що очікував підтвердження (WAITING → COMPLETED/FAILED).
    /// Підключається до ToolBrokerService.ExecutionCompleted у композиційному корені; помилки не впливають на брокер.
    /// </summary>
    public void OnToolExecutionCompleted(Tools.ToolResult? result)
    {
        if (result is null || string.IsNullOrWhiteSpace(result.PlanId) || string.IsNullOrWhiteSpace(result.StepId)) return;
        if (result.Status == Tools.ToolExecutionStatuses.WaitingApproval) return;
        lock (_writeLock)
        {
            try
            {
                using var cn = _database.OpenConnection();
                using var tx = cn.BeginTransaction();
                var plan = ResolvePlan(cn, tx, result.PlanId!);
                var steps = LoadSteps(cn, tx, plan.Id);
                var step = steps.FirstOrDefault(s => s.Id == result.StepId);
                if (step is null || step.Status != PlanStepStatuses.Waiting) return;
                var now = Now();
                step.ResultReference = result.RequestId;
                step.ExecutionStatus = result.Status;
                ApplyToolResultToStep(step, result, plan.Language, now);
                step.UpdatedAt = now;
                RefreshReadiness(steps, plan.Language, now);
                RecomputePlanStatus(plan, steps);
                plan.UpdatedAt = now;
                plan.Version++;
                SavePlan(cn, tx, plan, steps);
                tx.Commit();
                Log("step_tool_completed_externally", "Крок плану синхронізовано після зовнішнього рішення Tool Broker.", new()
                {
                    ["planId"] = plan.Id, ["stepId"] = step.Id, ["requestId"] = result.RequestId, ["status"] = result.Status
                });
            }
            catch (NomadException)
            {
                // План або крок уже недоступний — синхронізація не впливає на результат Tool Broker.
            }
        }
    }

    public TaskPlan SkipStep(string planIdOrPrefix, string stepRef, string? note, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (plan.Status is PlanStatuses.Paused or PlanStatuses.Cancelled or PlanStatuses.Completed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status}: зміна кроку неможлива.");
            var step = ResolveStep(steps, stepRef);
            var now = Now();
            step.Status = PlanStepStatuses.Skipped;
            if (!string.IsNullOrWhiteSpace(note)) step.Notes = AppendNote(step.Notes, note!.Trim());
            step.UpdatedAt = now;
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_skipped", "Крок пропущено.", new() { ["planId"] = plan.Id, ["stepId"] = step.Id, ["actor"] = actor });
            return Decorate(cn, null, plan);
        }
    }

    public TaskPlan ReopenStep(string planIdOrPrefix, string stepRef, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (plan.Status is PlanStatuses.Cancelled or PlanStatuses.Completed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status}: зміна кроку неможлива.");
            var step = ResolveStep(steps, stepRef);
            var now = Now();
            step.Status = PlanStepStatuses.Pending;
            step.ActualResult = "";
            step.CompletedAt = null;
            step.Notes = WithoutMarker(step.Notes, "failed");
            step.UpdatedAt = now;
            if (plan.Status is PlanStatuses.Failed or PlanStatuses.Completed) plan.Status = PlanStatuses.Ready;
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_reopened", "Крок повернено до виконання.", new() { ["planId"] = plan.Id, ["stepId"] = step.Id, ["actor"] = actor });
            return Decorate(cn, null, plan);
        }
    }

    /// <summary>Універсальна зміна статусу кроку (API PATCH): COMPLETED потребує результату або підтвердження.</summary>
    public TaskPlan ChangeStepStatus(string planIdOrPrefix, string stepRef, string status, string? note, string? actualResult,
        bool confirmWithoutResult, string actor = "user")
    {
        var target = (status ?? "").Trim().ToUpperInvariant();
        if (!PlanStepStatuses.IsKnown(target))
            throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"Невідомий статус кроку: '{status}'.");
        switch (target)
        {
            case PlanStepStatuses.Completed:
                return CompleteStep(planIdOrPrefix, stepRef, actualResult ?? note, confirmWithoutResult, actor);
            case PlanStepStatuses.Failed:
                return FailStep(planIdOrPrefix, stepRef, note ?? actualResult, actor);
            case PlanStepStatuses.Skipped:
                return SkipStep(planIdOrPrefix, stepRef, note, actor);
            case PlanStepStatuses.InProgress:
                return StartStep(planIdOrPrefix, stepRef, actor);
            case PlanStepStatuses.Pending:
                return ReopenStep(planIdOrPrefix, stepRef, actor);
        }
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var plan = ResolvePlan(cn, tx, planIdOrPrefix);
            var steps = LoadSteps(cn, tx, plan.Id);
            if (plan.Status is PlanStatuses.Paused or PlanStatuses.Cancelled or PlanStatuses.Completed)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status}: зміна кроку неможлива.");
            var step = ResolveStep(steps, stepRef);
            var now = Now();
            step.Status = target;
            if (!string.IsNullOrWhiteSpace(note)) step.Notes = AppendNote(step.Notes, note!.Trim());
            step.UpdatedAt = now;
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            tx.Commit();
            Log("step_status_changed", "Статус кроку змінено.", new()
            {
                ["planId"] = plan.Id, ["stepId"] = step.Id, ["to"] = target, ["actor"] = actor
            });
            return Decorate(cn, null, plan);
        }
    }

    // ==================== прогрес і блокатори ====================

    public TaskPlanProgress GetProgress(string idOrPrefix)
    {
        using var cn = _database.OpenConnection();
        var plan = ResolvePlan(cn, null, idOrPrefix);
        return ComputeProgress(LoadSteps(cn, null, plan.Id));
    }

    public IReadOnlyList<TaskPlanBlocker> GetBlockers(string idOrPrefix)
    {
        using var cn = _database.OpenConnection();
        var plan = ResolvePlan(cn, null, idOrPrefix);
        return BuildBlockers(plan, LoadSteps(cn, null, plan.Id));
    }

    // ==================== пропозиції змін (replanning) ====================

    public IReadOnlyList<TaskPlanProposal> ListProposals(string? status = null, string? planId = null)
    {
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        var where = new List<string>();
        if (!string.IsNullOrWhiteSpace(status)) { where.Add("status = $status"); cmd.Parameters.AddWithValue("$status", status!.Trim().ToUpperInvariant()); }
        if (!string.IsNullOrWhiteSpace(planId)) { where.Add("plan_id = $plan"); cmd.Parameters.AddWithValue("$plan", planId!.Trim()); }
        cmd.CommandText = "SELECT id, plan_id, conversation_id, summary, changes, status, source, created_at, updated_at FROM task_plan_proposals" +
                          (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
                          " ORDER BY created_at DESC;";
        var list = new List<TaskPlanProposal>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadProposal(r));
        return list;
    }

    public TaskPlanProposal? GetPendingProposal(string planId)
    {
        using var cn = _database.OpenConnection();
        var id = FindPendingProposalId(cn, planId);
        return id is null ? null : LoadProposal(cn, null, id);
    }

    public TaskPlanProposal? GetPendingProposalForConversation(string? conversationId)
    {
        using var cn = _database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = conversationId is null
            ? "SELECT id FROM task_plan_proposals WHERE status = 'PENDING' ORDER BY created_at DESC LIMIT 1;"
            : "SELECT id FROM task_plan_proposals WHERE status = 'PENDING' AND conversation_id = $c ORDER BY created_at DESC LIMIT 1;";
        if (conversationId is not null) cmd.Parameters.AddWithValue("$c", conversationId);
        var id = cmd.ExecuteScalar() as string;
        return id is null ? null : LoadProposal(cn, null, id);
    }

    public TaskPlanProposal GetProposal(string idOrPrefix)
    {
        using var cn = _database.OpenConnection();
        return ResolveProposal(cn, null, idOrPrefix);
    }

    /// <summary>Формує пропозицію змін до плану (не змінює план; застосовується лише після підтвердження).</summary>
    public async Task<TaskPlanProposal> ProposeChangeAsync(string planIdOrPrefix, string requestText, string? lang = null,
        string? conversationId = null, CancellationToken cancellationToken = default)
    {
        var text = (requestText ?? "").Trim();
        if (text.Length == 0) throw PlanError(NomadErrorCodes.PlanInvalid, "Порожній запит на зміну плану.");
        TaskPlan plan;
        using (var cn = _database.OpenConnection())
            plan = Decorate(cn, null, ResolvePlan(cn, null, planIdOrPrefix));
        if (PlanStatuses.IsTerminal(plan.Status))
            throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status} не можна змінювати.");
        var l = ChatLanguages.IsSupported(lang) ? lang! : plan.Language;

        var deterministic = BuildDeterministicChanges(plan, text, l, out var deterministicSummary);
        if (deterministic is not null)
            return CreateProposal(plan.Id, deterministicSummary, deterministic, PlanSources.Manual, conversationId ?? plan.ConversationId);

        var (llmAvailable, _) = LlmState();
        if (!llmAvailable)
        {
            if (IsRebuildRequest(text))
                throw PlanError(NomadErrorCodes.PlanInvalid,
                    T(l, "Без локальної LLM перегенерувати план неможливо. Вкажіть конкретні зміни: «додай крок …», «прибери крок N» або відредагуйте план вручну.",
                        "Без локальной LLM перегенерировать план невозможно. Укажите конкретные изменения: «добавь шаг …», «убери шаг N» или отредактируйте план вручную.",
                        "Without a local LLM the plan cannot be regenerated. Specify concrete changes: \"add step …\", \"remove step N\", or edit the plan manually."));
            throw PlanError(NomadErrorCodes.PlanInvalid,
                T(l, "Не вдалося визначити зміну плану. Приклади: «додай перевірку резервної копії», «прибери третій крок», «що робити, якщо другий крок не вдасться?».",
                    "Не удалось определить изменение плана. Примеры: «добавь проверку резервной копии», «убери третий шаг», «что делать, если второй шаг не удастся?».",
                    "Could not determine the plan change. Examples: \"add a backup verification step\", \"remove the third step\", \"what if the second step fails?\"."));
        }

        // LLM: пропозиція переробленого плану (виконані кроки не змінюються).
        var draftResult = await TryGenerateWithLlmAsync(text, l, plan, cancellationToken);
        if (!draftResult.Ok)
        {
            if (draftResult.Status == "INVALID_LLM_OUTPUT")
                throw PlanError(NomadErrorCodes.PlanLlmInvalid,
                    T(l, "Локальна LLM повернула некоректну пропозицію плану; зміни не застосовано. Спробуйте ще раз або відредагуйте план вручну.",
                        "Локальная LLM вернула некорректное предложение плана; изменения не применены. Попробуйте ещё раз или отредактируйте план вручную.",
                        "The local LLM returned an invalid plan proposal; no changes were applied. Try again or edit the plan manually."),
                    ("reason", draftResult.Error));
            throw PlanError(NomadErrorCodes.PlanInvalid,
                T(l, "Локальна LLM зараз недоступна; пропозицію не створено.", "Локальная LLM сейчас недоступна; предложение не создано.",
                    "The local LLM is unavailable; no proposal was created."));
        }
        var draft = draftResult.Draft!;
        var changes = BuildLlmChanges(plan, draft);
        var summary = changes.Count == 0
            ? T(l, "LLM не запропонувала змін: план уже відповідає запиту.", "LLM не предложила изменений: план уже соответствует запросу.",
                "The LLM proposed no changes: the plan already matches the request.")
            : T(l, $"Запропоновано змін: {changes.Count} (виконані кроки та їхні результати не змінюються).",
                $"Предложено изменений: {changes.Count} (выполненные шаги и их результаты не меняются).",
                $"Proposed changes: {changes.Count} (completed steps and their results are preserved).");
        return CreateProposal(plan.Id, summary, changes, PlanSources.Llm, conversationId ?? plan.ConversationId);
    }

    /// <summary>Застосовує пропозицію лише за явного підтвердження (рівень B).</summary>
    public TaskPlanChangeResult ApplyProposal(string proposalIdOrPrefix, bool confirm, string actor = "user")
    {
        if (!confirm)
            throw PlanError(NomadErrorCodes.PlanConfirmationRequired,
                "Застосування змін до плану потребує явного підтвердження користувача (рівень B).",
                ("proposalId", proposalIdOrPrefix));
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var proposal = ResolveProposal(cn, tx, proposalIdOrPrefix);
            if (proposal.Status != PlanProposalStatuses.Pending)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"Пропозиція вже в статусі {proposal.Status}.");
            var plan = ResolvePlan(cn, tx, proposal.PlanId);
            if (PlanStatuses.IsTerminal(plan.Status))
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"План у статусі {plan.Status} не можна змінювати.");
            var steps = LoadSteps(cn, tx, plan.Id);
            var now = Now();
            foreach (var change in proposal.Changes)
            {
                switch (change.Kind)
                {
                    case "add_step":
                    {
                        if (steps.Count >= MaxSteps) throw LimitSteps();
                        var name = (change.Name ?? "").Trim();
                        if (name.Length == 0) throw PlanError(NomadErrorCodes.PlanInvalid, "Пропозиція додавання кроку без назви.");
                        var after = Math.Clamp(change.AfterStepNumber ?? steps.Count, 0, steps.Count);
                        var anchor = after >= 1 ? steps[after - 1] : null;
                        var row = new StepRow
                        {
                            Id = NewId("step_"), PlanId = plan.Id,
                            Name = Truncate(name, MaxNameChars),
                            Description = Truncate((change.Description ?? "").Trim(), MaxDescriptionChars),
                            ExpectedResult = Truncate((change.ExpectedResult ?? "").Trim(), MaxDescriptionChars),
                            Status = PlanStepStatuses.Pending,
                            PermissionLevel = NormalizePermission(change.PermissionLevel, "permissionLevel"),
                            DependsOn = anchor is null ? new() : new() { anchor.Id },
                            CreatedAt = now, UpdatedAt = now
                        };
                        steps.Insert(after, row);
                        if (anchor is not null && after + 1 < steps.Count)
                        {
                            var next = steps[after + 1];
                            if (next.DependsOn.Contains(anchor.Id) && !next.DependsOn.Contains(row.Id)) next.DependsOn.Add(row.Id);
                        }
                        break;
                    }
                    case "alternative_step":
                    {
                        if (steps.Count >= MaxSteps) throw LimitSteps();
                        var target = steps.FirstOrDefault(s => s.Number == change.StepNumber)
                                     ?? throw PlanError(NomadErrorCodes.PlanStepNotFound, $"Крок {change.StepNumber} не знайдено.");
                        var idx = steps.IndexOf(target);
                        var row = new StepRow
                        {
                            Id = NewId("step_"), PlanId = plan.Id,
                            Name = Truncate((change.Name ?? "").Trim().Length > 0 ? change.Name!.Trim() : "Alternative", MaxNameChars),
                            Description = Truncate((change.Description ?? "").Trim(), MaxDescriptionChars),
                            ExpectedResult = Truncate((change.ExpectedResult ?? target.ExpectedResult).Trim(), MaxDescriptionChars),
                            Status = PlanStepStatuses.Pending,
                            PermissionLevel = NormalizePermission(change.PermissionLevel ?? target.PermissionLevel, "permissionLevel"),
                            DependsOn = target.DependsOn.ToList(),
                            RequiredCapabilities = target.RequiredCapabilities.ToList(),
                            Notes = (change.Notes ?? "").Trim(),
                            CreatedAt = now, UpdatedAt = now
                        };
                        steps.Insert(idx + 1, row);
                        break;
                    }
                    case "remove_step":
                    {
                        var target = steps.FirstOrDefault(s => s.Number == change.StepNumber)
                                     ?? throw PlanError(NomadErrorCodes.PlanStepNotFound, $"Крок {change.StepNumber} не знайдено.");
                        if (target.Status == PlanStepStatuses.Completed)
                        {
                            // Результати виконаних кроків не видаляються: крок стає SKIPPED.
                            target.Status = PlanStepStatuses.Skipped;
                            target.Notes = AppendNote(target.Notes,
                                T(plan.Language, "Залишено як SKIPPED: результат виконаного кроку не видаляється.",
                                    "Оставлено как SKIPPED: результат выполненного шага не удаляется.",
                                    "Kept as SKIPPED: the completed step result is never deleted."));
                            target.UpdatedAt = now;
                        }
                        else
                        {
                            steps.Remove(target);
                            foreach (var s in steps) s.DependsOn.Remove(target.Id);
                        }
                        break;
                    }
                    case "skip_step":
                    {
                        var target = steps.FirstOrDefault(s => s.Number == change.StepNumber)
                                     ?? throw PlanError(NomadErrorCodes.PlanStepNotFound, $"Крок {change.StepNumber} не знайдено.");
                        target.Status = PlanStepStatuses.Skipped;
                        var note = (change.Reason ?? change.Notes ?? "").Trim();
                        if (note.Length > 0) target.Notes = AppendNote(target.Notes, note);
                        target.UpdatedAt = now;
                        break;
                    }
                    case "update_step":
                    case "note_step":
                    {
                        var target = steps.FirstOrDefault(s => s.Number == change.StepNumber)
                                     ?? throw PlanError(NomadErrorCodes.PlanStepNotFound, $"Крок {change.StepNumber} не знайдено.");
                        if (!string.IsNullOrWhiteSpace(change.Name)) target.Name = Truncate(change.Name!.Trim(), MaxNameChars);
                        if (change.Description is not null) target.Description = Truncate(change.Description.Trim(), MaxDescriptionChars);
                        if (change.ExpectedResult is not null) target.ExpectedResult = Truncate(change.ExpectedResult.Trim(), MaxDescriptionChars);
                        if (change.PermissionLevel is not null) target.PermissionLevel = NormalizePermission(change.PermissionLevel, "permissionLevel");
                        if (!string.IsNullOrWhiteSpace(change.Notes)) target.Notes = AppendNote(target.Notes, change.Notes!.Trim());
                        target.UpdatedAt = now;
                        break;
                    }
                    default:
                        throw PlanError(NomadErrorCodes.PlanInvalid, $"Невідомий тип зміни плану: '{change.Kind}'.");
                }
            }
            Renumber(steps);
            ValidateGraph(steps);
            RefreshReadiness(steps, plan.Language, now);
            RecomputePlanStatus(plan, steps);
            plan.UpdatedAt = now;
            plan.Version++;
            SavePlan(cn, tx, plan, steps);
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE task_plan_proposals SET status = 'APPLIED', updated_at = $now WHERE id = $id;";
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$id", proposal.Id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            Log("proposal_applied", "Пропозицію змін застосовано після підтвердження.", new()
            {
                ["planId"] = plan.Id, ["proposalId"] = proposal.Id, ["changes"] = proposal.Changes.Count.ToString(), ["actor"] = actor
            });
            var updated = Decorate(cn, null, plan);
            return new TaskPlanChangeResult
            {
                Plan = updated, Proposal = proposal with { Status = PlanProposalStatuses.Applied }, Applied = true,
                Message = "proposal_applied"
            };
        }
    }

    public TaskPlanProposal RejectProposal(string proposalIdOrPrefix, string actor = "user")
    {
        lock (_writeLock)
        {
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            var proposal = ResolveProposal(cn, tx, proposalIdOrPrefix);
            if (proposal.Status != PlanProposalStatuses.Pending)
                throw PlanError(NomadErrorCodes.PlanInvalidStatus, $"Пропозиція вже в статусі {proposal.Status}.");
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE task_plan_proposals SET status = 'REJECTED', updated_at = $now WHERE id = $id;";
                cmd.Parameters.AddWithValue("$now", Now());
                cmd.Parameters.AddWithValue("$id", proposal.Id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            Log("proposal_rejected", "Пропозицію змін відхилено.", new() { ["planId"] = proposal.PlanId, ["proposalId"] = proposal.Id, ["actor"] = actor });
            return proposal with { Status = PlanProposalStatuses.Rejected };
        }
    }

    // ==================== ITaskPlanner: генерація плану ====================

    public async Task<TaskPlanningResult> PlanAsync(TaskPlanningRequest request, CancellationToken cancellationToken = default)
    {
        var lang = ChatLanguages.IsSupported(request.Language) ? request.Language! : ChatLanguages.Ukrainian;
        var goal = (request.GoalSummary ?? "").Trim();
        if (goal.Length == 0)
            return new TaskPlanningResult(true, "NEEDS_CLARIFICATION", "empty_goal", Array.Empty<TaskStep>());

        var (llmAvailable, _) = LlmState();
        PlanDraft? draft = null;
        var source = PlanSources.Template; // генератор: template | llm (для повідомлення й журналу)
        var usedFallback = false;
        if (llmAvailable)
        {
            var llm = await TryGenerateWithLlmAsync(goal, lang, null, cancellationToken);
            if (llm.Ok)
            {
                draft = llm.Draft;
                source = PlanSources.Llm;
            }
            else if (llm.Status == "INVALID_LLM_OUTPUT")
            {
                return new TaskPlanningResult(true, "INVALID_LLM_OUTPUT", llm.Error, Array.Empty<TaskStep>());
            }
            else
            {
                usedFallback = true;
            }
        }
        if (draft is null)
        {
            draft = BuildDeterministicDraft(goal, lang);
            source = PlanSources.Template;
        }
        if (draft is null)
        {
            return new TaskPlanningResult(true, "NEEDS_CLARIFICATION", usedFallback ? "llm_unavailable_no_template" : "no_template",
                Array.Empty<TaskStep>());
        }

        var input = new TaskPlanCreateInput
        {
            Name = draft.Name,
            Description = draft.Description,
            Goal = draft.Goal,
            OriginalRequest = goal,
            Language = lang,
            // Джерело створення — Orchestrator (план сформовано в діалозі); спосіб генерації
            // (локальна LLM чи детермінований шаблон) фіксується в повідомленні результату й журналі.
            Source = PlanSources.Orchestrator,
            ConversationId = request.ConversationId,
            MessageId = request.MessageId,
            // План, сформований на запит користувача (Orchestrator), одразу READY: готовий до початку,
            // але кроки не виконуються автоматично (кожен крок запускає користувач).
            Activate = true,
            Steps = draft.Steps.Select(s => new TaskPlanStepInput
            {
                Name = s.Name,
                Description = s.Description,
                ExpectedResult = s.ExpectedResult,
                PermissionLevel = s.PermissionLevel,
                RequiredCapabilities = s.RequiredCapabilities.ToList(),
                DependsOn = s.DependsOnNumbers.Select(n => n.ToString(CultureInfo.InvariantCulture)).ToList(),
                ToolId = s.ToolId.Length == 0 ? null : s.ToolId,
                Parameters = s.Parameters
            }).ToList()
        };
        var plan = CreatePlan(input, actor: "orchestrator");
        var steps = plan.Steps.Select(s => new TaskStep(s.Number, s.Name, s.Status)).ToList();
        var message = source == PlanSources.Llm
            ? "plan_generated_llm"
            : usedFallback ? "plan_generated_template_fallback" : "plan_generated_template";
        return new TaskPlanningResult(true, plan.Status, message, steps, plan);
    }

    // ==================== LLM ====================

    private (bool Available, string Status) LlmState()
    {
        try
        {
            var llm = LlmProvider;
            if (llm is null) return (false, "NOT CONFIGURED");
            var status = string.IsNullOrWhiteSpace(llm.Status) ? "NOT CONFIGURED" : llm.Status;
            if (status == "ERROR") return (false, status);
            return llm.IsConfigured ? (true, status) : (false, status);
        }
        catch
        {
            return (false, "ERROR");
        }
    }

    private sealed record LlmDraftResult(bool Ok, PlanDraft? Draft, string Status, string Error);

    private async Task<LlmDraftResult> TryGenerateWithLlmAsync(string goal, string lang, TaskPlan? existing,
        CancellationToken cancellationToken)
    {
        var llm = LlmProvider;
        var systemPrompt = BuildLlmSystemPrompt(lang);
        var userPrompt = BuildLlmUserPrompt(goal, lang, existing);
        var messages = new List<LlmMessage> { new("user", userPrompt) };
        string? lastError = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            string? raw;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(LlmTimeoutMs);
                var response = await llm.CompleteAsync(new LlmRequest(messages, systemPrompt, 1400, 0.1), timeout.Token);
                raw = response?.Text;
                if (raw is null)
                {
                    LogWarn("llm_generation_failed", "Локальна LLM не повернула відповідь.", new() { ["attempt"] = (attempt + 1).ToString() });
                    return new LlmDraftResult(false, null, "LLM_UNAVAILABLE", "no_response");
                }
                Log("llm_generation_used", "Локальну LLM використано для плану.", new()
                {
                    ["attempt"] = (attempt + 1).ToString(),
                    ["model"] = response?.Model ?? "",
                    ["promptTokens"] = response?.PromptTokens?.ToString() ?? "",
                    ["completionTokens"] = response?.CompletionTokens?.ToString() ?? ""
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                LogWarn("llm_generation_failed", "Тайм-аут локальної LLM.", new() { ["reason"] = "timeout" });
                return new LlmDraftResult(false, null, "LLM_UNAVAILABLE", "timeout");
            }
            catch (Exception ex)
            {
                LogWarn("llm_generation_failed", "Помилка локальної LLM.", new() { ["errorType"] = ex.GetType().Name });
                return new LlmDraftResult(false, null, "LLM_UNAVAILABLE", ex.GetType().Name);
            }

            if (TryParseLlmDraft(raw!, out var draft, out var error))
                return new LlmDraftResult(true, draft, "OK", "");
            lastError = error;
            LogWarn("llm_output_rejected", "Некоректний вивід LLM відхилено.", new()
            {
                ["attempt"] = (attempt + 1).ToString(), ["reason"] = error
            });
            if (attempt == 0)
            {
                // Одна спроба виправлення формату; без нескінченних циклів.
                messages.Add(new LlmMessage("assistant", Truncate(raw!, 2000)));
                messages.Add(new LlmMessage("user",
                    $"The previous JSON is invalid ({error}). Return ONLY corrected valid JSON matching the schema. No markdown, no comments."));
            }
        }
        return new LlmDraftResult(false, null, "INVALID_LLM_OUTPUT", lastError ?? "invalid_json");
    }

    private static string BuildLlmSystemPrompt(string lang) =>
        "You are the NOMAD Task Planner (local offline assistant). Build a step-by-step PLAN ONLY — never execute or claim to execute steps.\n" +
        "Return ONLY valid JSON (no markdown fences, no comments) with this exact shape:\n" +
        "{\"name\":\"...\",\"description\":\"...\",\"goal\":\"...\",\"steps\":[{\"name\":\"...\",\"description\":\"...\",\"expectedResult\":\"...\",\"permissionLevel\":\"A\",\"requiredCapabilities\":[\"nomad-info\"],\"dependsOn\":[1]}]}\n" +
        "Rules:\n" +
        "- Language of all text: " + LangCode(lang) + ".\n" +
        $"- 1 to {MaxSteps} steps; each step needs a short unique name (max {MaxNameChars} chars).\n" +
        "- dependsOn is a list of 1-based step numbers; no cycles; first step usually has [].\n" +
        "- permissionLevel: A = analysis/viewing/recommendations; B = changes to data/files/settings needing user confirmation; " +
        "C = running programs, system commands, installing software, network, device/IoT control (not available in this revision).\n" +
        "- requiredCapabilities values: nomad-info, orchestrator, system-status, task-planner, knowledge-base, memory, local-llm, embedding, " +
        "windows-control, system-command, file-write, network, install-program.\n" +
        "- Never invent tools; if a step needs OS control, set permissionLevel C and the matching capability.";

    private static string BuildLlmUserPrompt(string goal, string lang, TaskPlan? existing)
    {
        if (existing is null)
            return "User request:\n" + goal + "\n\nCreate the plan in " + LangCode(lang) + ".";
        var sb = new StringBuilder();
        sb.AppendLine("Existing plan:");
        sb.AppendLine("Name: " + existing.Name);
        sb.AppendLine("Status: " + existing.Status);
        foreach (var s in existing.Steps)
        {
            sb.AppendLine($"{s.Number}. [{s.Status}] {s.Name} (dependsOn: {string.Join(",", s.DependsOnNumbers)}; permission: {s.PermissionLevel})");
            if (!string.IsNullOrWhiteSpace(s.ActualResult))
                sb.AppendLine("   actual result: " + Truncate(s.ActualResult, 300));
        }
        sb.AppendLine();
        sb.AppendLine("User request for changing the plan:");
        sb.AppendLine(goal);
        sb.AppendLine();
        sb.AppendLine("Propose the revised plan in " + LangCode(lang) + ". Completed steps and their results MUST stay unchanged.");
        return sb.ToString();
    }

    private static string LangCode(string lang) => lang switch
    {
        ChatLanguages.Russian => "Russian (ru)",
        ChatLanguages.English => "English (en)",
        _ => "Ukrainian (uk)"
    };

    private static bool TryParseLlmDraft(string raw, out PlanDraft? draft, out string error)
    {
        draft = null;
        error = "";
        var text = (raw ?? "").Trim();
        if (text.Length == 0) { error = "empty_output"; return false; }
        // Прибираємо markdown-огорожі, якщо модель їх додала.
        text = Regex.Replace(text, @"^```(?:json)?\s*", "", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\s*```\s*$", "");
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) { error = "no_json_object"; return false; }
        var json = text[start..(end + 1)];
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { error = "invalid_json"; return false; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "root_not_object"; return false; }
            var name = GetString(root, "name", "title");
            if (name.Length == 0) { error = "missing_name"; return false; }
            if (name.Length > MaxNameChars) { error = "name_too_long"; return false; }
            if (!TryGetArray(root, out var stepsEl, "steps", "plan", "items")) { error = "missing_steps"; return false; }
            var count = stepsEl.GetArrayLength();
            if (count == 0) { error = "no_steps"; return false; }
            if (count > MaxSteps) { error = "too_many_steps"; return false; }
            var result = new PlanDraft
            {
                Name = name,
                Description = Truncate(GetString(root, "description", "summary").Trim(), MaxDescriptionChars),
                Goal = Truncate(GetString(root, "goal").Trim(), MaxDescriptionChars)
            };
            var index = 0;
            foreach (var stepEl in stepsEl.EnumerateArray())
            {
                index++;
                if (stepEl.ValueKind != JsonValueKind.Object) { error = $"step_{index}_not_object"; return false; }
                var sname = GetString(stepEl, "name", "title");
                if (sname.Length == 0) { error = $"step_{index}_missing_name"; return false; }
                if (sname.Length > MaxNameChars) { error = $"step_{index}_name_too_long"; return false; }
                var desc = GetString(stepEl, "description", "details");
                if (desc.Length > MaxDescriptionChars) { error = $"step_{index}_description_too_long"; return false; }
                var expected = GetString(stepEl, "expectedResult", "expected_result", "expected");
                if (expected.Length > MaxDescriptionChars) { error = $"step_{index}_expected_too_long"; return false; }
                var perm = GetString(stepEl, "permissionLevel", "permission_level", "level").Trim().ToUpperInvariant();
                if (perm.Length == 0) perm = PlanPermissionLevels.A;
                if (!PlanPermissionLevels.IsKnown(perm)) { error = $"step_{index}_invalid_permission"; return false; }
                var caps = new List<string>();
                if (TryGetProperty(stepEl, out var capsEl, "requiredCapabilities", "required_capabilities", "capabilities") &&
                    capsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in capsEl.EnumerateArray())
                    {
                        if (c.ValueKind != JsonValueKind.String) { error = $"step_{index}_invalid_capability"; return false; }
                        var cv = (c.GetString() ?? "").Trim().ToLowerInvariant();
                        if (cv.Length == 0) continue;
                        if (cv.Length > 40) { error = $"step_{index}_capability_too_long"; return false; }
                        if (!caps.Contains(cv)) caps.Add(cv);
                    }
                    if (caps.Count > MaxCapabilities) { error = $"step_{index}_too_many_capabilities"; return false; }
                }
                var deps = new List<int>();
                if (TryGetProperty(stepEl, out var depsEl, "dependsOn", "depends_on", "dependencies") &&
                    depsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in depsEl.EnumerateArray())
                    {
                        int dn;
                        if (d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out var ni)) dn = ni;
                        else if (d.ValueKind == JsonValueKind.String && int.TryParse(d.GetString(), out var ns)) dn = ns;
                        else { error = $"step_{index}_invalid_dependency"; return false; }
                        if (dn < 1 || dn > count) { error = $"step_{index}_dependency_out_of_range"; return false; }
                        if (dn == index) { error = $"step_{index}_self_dependency"; return false; }
                        if (!deps.Contains(dn)) deps.Add(dn);
                    }
                }
                result.Steps.Add(new StepDraft
                {
                    Name = sname.Trim(),
                    Description = desc.Trim(),
                    ExpectedResult = expected.Trim(),
                    PermissionLevel = perm,
                    RequiredCapabilities = caps,
                    DependsOnNumbers = deps
                });
            }
            // Цикл залежностей за номерами.
            var color = new int[count + 1];
            bool Visit(int n)
            {
                if (color[n] == 1) return false;
                if (color[n] == 2) return true;
                color[n] = 1;
                foreach (var d in result.Steps[n - 1].DependsOnNumbers)
                    if (!Visit(d)) return false;
                color[n] = 2;
                return true;
            }
            for (var i = 1; i <= count; i++)
                if (!Visit(i)) { error = "dependency_cycle"; return false; }
            draft = result;
            return true;
        }
    }

    private static bool TryGetProperty(JsonElement el, out JsonElement value, params string[] names)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in el.EnumerateObject())
            {
                foreach (var n in names)
                {
                    if (string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase))
                    {
                        value = p.Value;
                        return true;
                    }
                }
            }
        }
        value = default;
        return false;
    }

    private static string GetString(JsonElement el, params string[] names) =>
        TryGetProperty(el, out var v, names) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool TryGetArray(JsonElement el, out JsonElement value, params string[] names)
    {
        if (TryGetProperty(el, out var v, names) && v.ValueKind == JsonValueKind.Array)
        {
            value = v;
            return true;
        }
        value = default;
        return false;
    }

    // ==================== детермінована генерація без LLM ====================

    private static PlanDraft? BuildDeterministicDraft(string text, string lang)
    {
        var parts = ExtractSequenceParts(text);
        if (parts.Count >= 2)
        {
            var draft = new PlanDraft
            {
                Name = MakePlanName(text, lang),
                Description = T(lang, "План складено без LLM із послідовності кроків запиту.",
                    "План составлен без LLM из последовательности шагов запроса.",
                    "Plan built without an LLM from the step sequence in the request."),
                Goal = Truncate(text, MaxDescriptionChars)
            };
            var limit = Math.Min(parts.Count, MaxSteps);
            for (var i = 0; i < limit; i++)
            {
                var part = parts[i];
                var risk = DetectStepRisk(part);
                var step = new StepDraft
                {
                    Name = Truncate(MakeStepName(part), MaxNameChars),
                    Description = Truncate(part, MaxDescriptionChars),
                    ExpectedResult = T(lang, "Результат кроку зафіксовано.", "Результат шага зафиксирован.", "Step result recorded."),
                    PermissionLevel = risk.Level,
                    RequiredCapabilities = risk.Capabilities
                };
                if (i > 0) step.DependsOnNumbers.Add(i);
                draft.Steps.Add(step);
            }
            return draft;
        }

        var lower = text.ToLowerInvariant();
        if (Regex.IsMatch(lower, @"сервер|server"))
            return BuildTemplateDraft(text, lang, "server");
        // ADVANCED-01F §14: файлово-архівний шаблон (кроки посилаються на Tool ID; виконуються лише вручну).
        if (Regex.IsMatch(lower, @"(zip|архів|архив|archive|compress)"))
            return BuildTemplateDraft(text, lang, "files");
        if (Regex.IsMatch(lower, @"резервн|копіюван|копі|backup"))
            return BuildTemplateDraft(text, lang, "backup");
        if (Regex.IsMatch(lower, @"документ|звіт|інструкц|report|document"))
            return BuildTemplateDraft(text, lang, "document");
        return null;
    }

    private static List<string> ExtractSequenceParts(string text)
    {
        var s = text.Trim();
        s = StepMarkerRegex.Replace(s, "\n");
        s = NumberedListRegex.Replace(s, "\n");
        s = ConnectorRegex.Replace(s, "\n");
        var parts = new List<string>();
        foreach (var rawPart in Regex.Split(s, @"(?:\r?\n|;|(?<=[.!?])\s+)"))
        {
            var part = rawPart.Trim();
            part = LeadConnectorRegex.Replace(part, "");
            part = part.Trim().Trim('-', '–', '—', '•', '*', ':', ',', '.', ';').Trim();
            if (part.Length < 3) continue;
            if (part.Length > 300) part = part[..300];
            if (!parts.Contains(part, StringComparer.OrdinalIgnoreCase)) parts.Add(part);
            if (parts.Count >= MaxSteps) break;
        }
        return parts;
    }

    private static string MakePlanName(string text, string lang)
    {
        var clean = Regex.Replace(text, @"\s+", " ").Trim();
        if (clean.Length == 0) return T(lang, "Новий план", "Новый план", "New plan");
        if (clean.Length > 80) clean = clean[..80].TrimEnd() + "…";
        return char.ToUpperInvariant(clean[0]) + clean[1..];
    }

    private static string MakeStepName(string part)
    {
        var clean = Regex.Replace(part, @"\s+", " ").Trim();
        if (clean.Length == 0) return "Step";
        if (clean.Length <= 80) return char.ToUpperInvariant(clean[0]) + clean[1..];
        return char.ToUpperInvariant(clean[0]) + clean[1..80].TrimEnd() + "…";
    }

    private static (string Level, List<string> Capabilities) DetectStepRisk(string text)
    {
        var caps = new List<string>();
        var level = PlanPermissionLevels.A;
        if (Regex.IsMatch(text, @"(?i)(запуст|запустіть|виконай\s+команду|виконати\s+команду|командн|powershell|cmd\b|термінал|run\s+|execute)"))
        {
            level = PlanPermissionLevels.C;
            caps.Add(PlanCapabilities.SystemCommand);
        }
        if (Regex.IsMatch(text, @"(?i)(встанов|установ|install)"))
        {
            level = PlanPermissionLevels.C;
            if (!caps.Contains(PlanCapabilities.InstallProgram)) caps.Add(PlanCapabilities.InstallProgram);
        }
        if (Regex.IsMatch(text, @"(?i)(видал|удал|створити\s+файл|змінити\s+файл|запис\w*\s+у\s+файл|delete\s+file|create\s+file|modify\s+file)"))
        {
            if (level == PlanPermissionLevels.A) level = PlanPermissionLevels.B;
            if (!caps.Contains(PlanCapabilities.FileWrite)) caps.Add(PlanCapabilities.FileWrite);
        }
        if (Regex.IsMatch(text, @"(?i)(завантаж|скача|download|відправ\w*\s+дані|переда\w*\s+дані|network|мереж[аіу]\s+інтернет)"))
        {
            level = PlanPermissionLevels.C;
            if (!caps.Contains(PlanCapabilities.Network)) caps.Add(PlanCapabilities.Network);
        }
        if (Regex.IsMatch(text, @"(?i)(windows|мишк|клавіатур|екран|керуй\w*\s+пристро|пристрій|device|iot)"))
        {
            level = PlanPermissionLevels.C;
            if (!caps.Contains(PlanCapabilities.WindowsControl)) caps.Add(PlanCapabilities.WindowsControl);
        }
        return (level, caps);
    }

    private static PlanDraft BuildTemplateDraft(string text, string lang, string template)
    {
        var draft = new PlanDraft
        {
            Name = MakePlanName(text, lang),
            Description = T(lang, "Шаблон плану без LLM; кроки не виконуються автоматично.",
                "Шаблон плана без LLM; шаги не выполняются автоматически.",
                "Plan template built without an LLM; steps are never executed automatically."),
            Goal = Truncate(text, MaxDescriptionChars)
        };
        void Add(string name, string desc, string expected, string level, params string[] caps)
        {
            var step = new StepDraft
            {
                Name = name, Description = desc, ExpectedResult = expected, PermissionLevel = level,
                RequiredCapabilities = caps.ToList()
            };
            if (draft.Steps.Count > 0) step.DependsOnNumbers.Add(draft.Steps.Count);
            draft.Steps.Add(step);
        }
        void AddTool(string name, string desc, string expected, string level, string toolId, JsonObject? parameters = null, params string[] caps)
        {
            var step = new StepDraft
            {
                Name = name, Description = desc, ExpectedResult = expected, PermissionLevel = level,
                RequiredCapabilities = caps.ToList(), ToolId = toolId, Parameters = parameters
            };
            if (draft.Steps.Count > 0) step.DependsOnNumbers.Add(draft.Steps.Count);
            draft.Steps.Add(step);
        }

        if (template == "files")
        {
            // ADVANCED-01F §14: приклад файлово-архівного плану. Кожен крок посилається на Tool ID;
            // шляхи/назви не вигадуються — параметри рівня B користувач задає сам перед виконанням кроку.
            AddTool(T(lang, "Перевірити каталог", "Проверить каталог", "Check the directory"),
                T(lang, "Переглянути структуру робочої області (filesystem.tree, path=.).",
                    "Просмотреть структуру рабочей области (filesystem.tree, path=.).",
                    "Inspect the workspace tree (filesystem.tree, path=.)."),
                T(lang, "Структуру каталогу отримано", "Структура каталога получена", "Directory structure obtained"),
                PlanPermissionLevels.A, "filesystem.tree", new JsonObject { ["path"] = "." });
            AddTool(T(lang, "Знайти документи", "Найти документы", "Find documents"),
                T(lang, "Знайти файли в робочій області (filesystem.search); уточніть фільтри (напр., extension=pdf).",
                    "Найти файлы в рабочей области (filesystem.search); уточните фильтры (напр., extension=pdf).",
                    "Find files in the workspace (filesystem.search); adjust filters (e.g. extension=pdf)."),
                T(lang, "Список знайдених документів отримано", "Список найденных документов получен", "List of found documents obtained"),
                PlanPermissionLevels.A, "filesystem.search", new JsonObject { ["path"] = ".", ["recursive"] = true });
            AddTool(T(lang, "Сформувати список файлів", "Сформировать список файлов", "Build the file list"),
                T(lang, "Переглянути вміст робочої області (filesystem.list, path=.).",
                    "Просмотреть содержимое рабочей области (filesystem.list, path=.).",
                    "List the workspace contents (filesystem.list, path=.)."),
                T(lang, "Список файлів сформовано", "Список файлов сформирован", "File list built"),
                PlanPermissionLevels.A, "filesystem.list", new JsonObject { ["path"] = "." });
            AddTool(T(lang, "Створити ZIP-архів", "Создать ZIP-архив", "Create the ZIP archive"),
                T(lang, "Створити архів (archive.create, рівень B). Перед виконанням задайте параметри source і destination у кроці.",
                    "Создать архив (archive.create, уровень B). Перед выполнением задайте параметры source и destination в шаге.",
                    "Create an archive (archive.create, level B). Set the source and destination parameters on the step before running it."),
                T(lang, "Архів створено й перевірено", "Архив создан и проверен", "Archive created and verified"),
                PlanPermissionLevels.B, "archive.create");
            AddTool(T(lang, "Перевірити архів", "Проверить архив", "Verify the archive"),
                T(lang, "Перевірити цілісність створеного архіву (archive.test). Вкажіть source у параметрах кроку.",
                    "Проверить целостность созданного архива (archive.test). Укажите source в параметрах шага.",
                    "Verify the created archive integrity (archive.test). Set source in the step parameters."),
                T(lang, "Цілісність архіву підтверджено", "Целостность архива подтверждена", "Archive integrity confirmed"),
                PlanPermissionLevels.A, "archive.test");
            AddTool(T(lang, "Зберегти звіт", "Сохранить отчёт", "Save the report"),
                T(lang, "Зберегти текстовий звіт у робочій області (filesystem.write_text, рівень B). Задайте path і content у кроці.",
                    "Сохранить текстовый отчёт в рабочей области (filesystem.write_text, уровень B). Задайте path и content в шаге.",
                    "Save a text report in the workspace (filesystem.write_text, level B). Set path and content on the step."),
                T(lang, "Звіт збережено", "Отчёт сохранён", "Report saved"),
                PlanPermissionLevels.B, "filesystem.write_text");
            return draft;
        }

        if (template == "server")
        {
            Add(T(lang, "Визначити вимоги й перелік сервісів", "Определить требования и перечень сервисов", "Define requirements and the list of services"),
                T(lang, "Скласти перелік сервісів, які мають працювати на сервері, і вимоги до них.",
                    "Составить перечень сервисов, которые должны работать на сервере, и требования к ним.",
                    "List the services that must run on the server and their requirements."),
                T(lang, "Перелік вимог і сервісів зафіксовано", "Перечень требований и сервисов зафиксирован", "Requirements and services recorded"),
                PlanPermissionLevels.A, PlanCapabilities.NomadInfo);
            Add(T(lang, "Підготувати резервну копію даних", "Подготовить резервную копию данных", "Prepare a data backup"),
                T(lang, "Зробити резервну копію наявних даних і конфігурацій перед змінами.",
                    "Сделать резервную копию имеющихся данных и конфигураций перед изменениями.",
                    "Back up existing data and configurations before changes."),
                T(lang, "Резервна копія створена й перевірена", "Резервная копия создана и проверена", "Backup created and verified"),
                PlanPermissionLevels.C, PlanCapabilities.FileWrite);
            Add(T(lang, "Оновити систему та встановити оновлення", "Обновить систему и установить обновления", "Update the system and install updates"),
                T(lang, "Перевірити й установити доступні оновлення операційної системи та сервісів.",
                    "Проверить и установить доступные обновления операционной системы и сервисов.",
                    "Check and install available OS and service updates."),
                T(lang, "Оновлення встановлено", "Обновления установлены", "Updates installed"),
                PlanPermissionLevels.C, PlanCapabilities.SystemCommand, PlanCapabilities.InstallProgram);
            Add(T(lang, "Налаштувати мережу й віддалений доступ", "Настроить сеть и удалённый доступ", "Configure the network and remote access"),
                T(lang, "Налаштувати мережеві параметри, firewall і безпечний віддалений доступ.",
                    "Настроить сетевые параметры, firewall и безопасный удалённый доступ.",
                    "Configure network settings, firewall and secure remote access."),
                T(lang, "Мережа й віддалений доступ налаштовані", "Сеть и удалённый доступ настроены", "Network and remote access configured"),
                PlanPermissionLevels.C, PlanCapabilities.Network, PlanCapabilities.WindowsControl);
            Add(T(lang, "Перевірити запуск сервісів", "Проверить запуск сервисов", "Verify that services are running"),
                T(lang, "Перевірити стан сервісів і журналів після змін.",
                    "Проверить состояние сервисов и журналов после изменений.",
                    "Check service and log status after the changes."),
                T(lang, "Сервіси працюють, перевірку пройдено", "Сервисы работают, проверка пройдена", "Services are running and verified"),
                PlanPermissionLevels.A, PlanCapabilities.SystemStatus);
            Add(T(lang, "Задокументувати конфігурацію", "Задокументировать конфигурацию", "Document the configuration"),
                T(lang, "Записати конфігурацію, зміни й результати перевірки.",
                    "Записать конфигурацию, изменения и результаты проверки.",
                    "Record the configuration, changes and verification results."),
                T(lang, "Конфігурацію описано", "Конфигурация описана", "Configuration documented"),
                PlanPermissionLevels.A, PlanCapabilities.NomadInfo);
            return draft;
        }
        if (template == "backup")
        {
            Add(T(lang, "Визначити перелік даних для копіювання", "Определить перечень данных для копирования", "Identify what data to back up"),
                T(lang, "Скласти перелік файлів, баз і налаштувань, які потрібно зберегти.",
                    "Составить перечень файлов, баз и настроек, которые нужно сохранить.",
                    "List files, databases and settings to preserve."),
                T(lang, "Перелік даних зафіксовано", "Перечень данных зафиксирован", "Data list recorded"),
                PlanPermissionLevels.A, PlanCapabilities.NomadInfo);
            Add(T(lang, "Перевірити вільне місце на носії", "Проверить свободное место на носителе", "Check free space on the target drive"),
                T(lang, "Переконатися, що місця достатньо для повної копії.",
                    "Убедиться, что места достаточно для полной копии.",
                    "Make sure there is enough free space for the full backup."),
                T(lang, "Місця достатньо", "Места достаточно", "Enough space confirmed"),
                PlanPermissionLevels.A, PlanCapabilities.SystemStatus);
            Add(T(lang, "Створити резервну копію", "Создать резервную копию", "Create the backup"),
                T(lang, "Скопіювати дані в окреме місце збереження.",
                    "Скопировать данные в отдельное место хранения.",
                    "Copy the data to a separate storage location."),
                T(lang, "Резервна копія створена", "Резервная копия создана", "Backup created"),
                PlanPermissionLevels.C, PlanCapabilities.FileWrite);
            Add(T(lang, "Перевірити цілісність копії", "Проверить целостность копии", "Verify backup integrity"),
                T(lang, "Порівняти розмір/контрольні суми й переконатися, що копія читається.",
                    "Сравнить размер/контрольные суммы и убедиться, что копия читается.",
                    "Compare size/checksums and make sure the copy is readable."),
                T(lang, "Цілісність підтверджено", "Целостность подтверждена", "Integrity verified"),
                PlanPermissionLevels.A, PlanCapabilities.SystemStatus);
            Add(T(lang, "Зафіксувати дату, місце й результат", "Зафиксировать дату, место и результат", "Record date, location and result"),
                T(lang, "Записати дату копіювання, шлях і результат перевірки.",
                    "Записать дату копирования, путь и результат проверки.",
                    "Record the backup date, path and verification result."),
                T(lang, "Запис про копію зроблено", "Запись о копии сделана", "Backup record written"),
                PlanPermissionLevels.A, PlanCapabilities.NomadInfo);
            return draft;
        }
        // document
        Add(T(lang, "Зібрати вихідні матеріали", "Собрать исходные материалы", "Collect source materials"),
            T(lang, "Визначити джерела й дані, потрібні для документа.",
                "Определить источники и данные, нужные для документа.",
                "Identify sources and data needed for the document."),
            T(lang, "Матеріали зібрано", "Материалы собраны", "Materials collected"),
            PlanPermissionLevels.A, PlanCapabilities.KnowledgeBase);
        Add(T(lang, "Скласти структуру документа", "Составить структуру документа", "Draft the document outline"),
            T(lang, "Визначити розділи, обсяг і очікуваний результат.",
                "Определить разделы, объём и ожидаемый результат.",
                "Define sections, scope and the expected result."),
            T(lang, "Структуру затверджено", "Структура утверждена", "Outline approved"),
            PlanPermissionLevels.A, PlanCapabilities.NomadInfo);
        Add(T(lang, "Написати чернетку", "Написать черновик", "Write the draft"),
            T(lang, "Викласти зміст за структурою.",
                "Изложить содержание по структуре.",
                "Write the content following the outline."),
            T(lang, "Чернетку готово", "Черновик готов", "Draft ready"),
            PlanPermissionLevels.A, PlanCapabilities.NomadInfo);
        Add(T(lang, "Перевірити факти й оформити фінальну версію", "Проверить факты и оформить финальную версию", "Verify facts and finalise the document"),
            T(lang, "Звірити факти з джерелами й підготувати остаточний варіант.",
                "Сверить факты с источниками и подготовить окончательный вариант.",
                "Cross-check facts against sources and prepare the final version."),
            T(lang, "Фінальну версію готово", "Финальная версия готова", "Final version ready"),
            PlanPermissionLevels.A, PlanCapabilities.KnowledgeBase);
        return draft;
    }

    // ==================== детерміновані пропозиції змін ====================

    private static bool IsRebuildRequest(string text) =>
        Regex.IsMatch(text, @"(?i)(перероби|перебудуй|переделай|перестрой|redo|rebuild|revise)\s+(?:весь\s+|весь\s+|the\s+)?(?:план|plan)") ||
        Regex.IsMatch(text, @"(?i)(зміни|онови|измени|обнови|change|update)\s+(?:план|plan)");

    private List<PlanChange>? BuildDeterministicChanges(TaskPlan plan, string text, string lang, out string summary)
    {
        summary = "";
        var steps = plan.Steps;
        if (steps.Count == 0 && !IsAddRequest(text))
            return null;

        // 1. Прибрати крок: «прибери третій крок», «видали крок 3», «remove step 3».
        var removeMatch = Regex.Match(text,
            @"(?i)(?:прибери|убери|видали|удали|remove|delete)\s+(?:(?:крок|шаг|step)\s*)?(?:номер\s*)?(\d+|[\p{L}']+)");
        if (removeMatch.Success && TryParseStepNumber(removeMatch.Groups[1].Value, out var removeNumber))
        {
            var target = steps.FirstOrDefault(s => s.Number == removeNumber);
            if (target is null)
                throw PlanError(NomadErrorCodes.PlanStepNotFound, $"Крок {removeNumber} не знайдено.");
            var keepResult = target.Status == PlanStepStatuses.Completed && !string.IsNullOrWhiteSpace(target.ActualResult);
            var change = new PlanChange
            {
                Kind = keepResult ? "skip_step" : "remove_step",
                StepNumber = target.Number,
                Name = target.Name,
                Reason = keepResult
                    ? T(lang, "Крок уже виконано: результат збережено, крок буде позначено SKIPPED.",
                        "Шаг уже выполнен: результат сохранён, шаг будет помечен SKIPPED.",
                        "The step is already completed: its result is kept and the step will be marked SKIPPED.")
                    : T(lang, "Прибрати крок за запитом користувача.", "Убрать шаг по запросу пользователя.",
                        "Remove the step at the user's request.")
            };
            summary = keepResult
                ? T(lang, $"Пропозиція: позначити крок {target.Number} («{target.Name}») як SKIPPED, зберігши результат.",
                    $"Предложение: пометить шаг {target.Number} («{target.Name}») как SKIPPED, сохранив результат.",
                    $"Proposal: mark step {target.Number} (\"{target.Name}\") as SKIPPED while keeping its result.")
                : T(lang, $"Пропозиція: прибрати крок {target.Number} («{target.Name}»).",
                    $"Предложение: убрать шаг {target.Number} («{target.Name}»).",
                    $"Proposal: remove step {target.Number} (\"{target.Name}\").");
            return new List<PlanChange> { change };
        }

        // 2. Додати крок: «додай перевірку резервної копії», «add step ...».
        var addMatch = Regex.Match(text,
            @"(?i)(?:додай|добавь|додати|добавить|add)\s+(?:(?:крок|шаг|step)\s*)?[:\-–—]?\s*(.+)");
        if (addMatch.Success)
        {
            var rest = addMatch.Groups[1].Value.Trim().Trim('"', '\'', '«', '»', '.', '!');
            rest = Regex.Replace(rest, @"^(?:крок|шаг|step)\s*", "", RegexOptions.IgnoreCase).Trim();
            if (rest.Length == 0)
                throw PlanError(NomadErrorCodes.PlanInvalid, "Вкажіть назву кроку, який потрібно додати.");
            var name = MakeStepName(rest);
            var anchor = FindAnchorStep(steps, rest) ?? steps.LastOrDefault();
            var risk = DetectStepRisk(rest);
            var change = new PlanChange
            {
                Kind = "add_step",
                AfterStepNumber = anchor?.Number ?? steps.Count,
                Name = name,
                Description = T(lang, $"Додано за запитом користувача: {rest}", $"Добавлено по запросу пользователя: {rest}",
                    $"Added at the user's request: {rest}"),
                ExpectedResult = T(lang, "Результат кроку зафіксовано.", "Результат шага зафиксирован.", "Step result recorded."),
                PermissionLevel = risk.Level,
                Reason = rest
            };
            summary = anchor is null
                ? T(lang, $"Пропозиція: додати крок «{name}» на початок плану.",
                    $"Предложение: добавить шаг «{name}» в начало плана.", $"Proposal: add step \"{name}\" at the start.")
                : T(lang, $"Пропозиція: додати крок «{name}» після кроку {anchor.Number}.",
                    $"Предложение: добавить шаг «{name}» после шага {anchor.Number}.",
                    $"Proposal: add step \"{name}\" after step {anchor.Number}.");
            return new List<PlanChange> { change };
        }

        // 3. Що робити, якщо крок N не вдасться? / альтернативний варіант.
        var whatIf = Regex.Match(text,
            @"(?i)(?:що\s+робити,\s*якщо|что\s+делать,\s*если|what\s+if)\s+(.+?)\s+(?:не\s+вдасться|не\s+получится|не\s+спрацює|не\s+удастся|fails?)");
        var alternative = Regex.IsMatch(text, @"(?i)(альтернативн\w*\s+(?:варіант|план|підхід|способ)|alternative\s+(?:option|plan|approach)|запропонуй\s+альтернатив|предложи\s+альтернатив)");
        if (whatIf.Success || alternative)
        {
            var captured = whatIf.Success ? whatIf.Groups[1].Value : text;
            TaskPlanStep? target = null;
            foreach (Match m in Regex.Matches(captured, @"[\p{L}']+|\d+"))
            {
                if (TryParseStepNumber(m.Value, out var n))
                {
                    target = steps.FirstOrDefault(s => s.Number == n);
                    if (target is not null) break;
                }
            }
            target ??= steps.FirstOrDefault(s => s.Status is not (PlanStepStatuses.Completed or PlanStepStatuses.Skipped or PlanStepStatuses.Cancelled))
                       ?? steps.LastOrDefault();
            if (target is null)
                throw PlanError(NomadErrorCodes.PlanInvalid, "У плані немає кроків для альтернативи.");
            var detail = whatIf.Success ? captured.Trim() : text.Trim();
            var change = new PlanChange
            {
                Kind = "alternative_step",
                StepNumber = target.Number,
                Name = T(lang, $"Альтернативний варіант для кроку {target.Number}", $"Альтернативный вариант для шага {target.Number}",
                    $"Alternative for step {target.Number}"),
                Description = T(lang,
                    $"Якщо крок {target.Number} («{target.Name}») не вдасться: {detail}. Альтернативний шлях виконується замість кроку {target.Number}.",
                    $"Если шаг {target.Number} («{target.Name}») не удастся: {detail}. Альтернативный путь выполняется вместо шага {target.Number}.",
                    $"If step {target.Number} (\"{target.Name}\") fails: {detail}. The alternative path replaces step {target.Number}."),
                ExpectedResult = string.IsNullOrWhiteSpace(target.ExpectedResult)
                    ? T(lang, "Альтернативний результат досягнуто.", "Альтернативный результат достигнут.", "Alternative outcome achieved.")
                    : target.ExpectedResult,
                PermissionLevel = target.PermissionLevel,
                Reason = detail
            };
            summary = T(lang, $"Пропозиція: додати альтернативний крок після кроку {target.Number} («{target.Name}»).",
                $"Предложение: добавить альтернативный шаг после шага {target.Number} («{target.Name}»).",
                $"Proposal: add an alternative step after step {target.Number} (\"{target.Name}\").");
            return new List<PlanChange> { change };
        }

        return null;
    }

    private static bool IsAddRequest(string text) =>
        Regex.IsMatch(text, @"(?i)(?:додай|добавь|додати|добавить|add)\s+");

    private static TaskPlanStep? FindAnchorStep(IReadOnlyList<TaskPlanStep> steps, string request)
    {
        var words = Regex.Matches(request.ToLowerInvariant(), @"[\p{L}\d]{4,}").Select(m => m.Value).Distinct().ToList();
        TaskPlanStep? best = null;
        var bestScore = 0;
        foreach (var s in steps)
        {
            var hay = (s.Name + " " + s.Description).ToLowerInvariant();
            var score = words.Count(w => hay.Contains(w, StringComparison.Ordinal));
            if (score > bestScore) { bestScore = score; best = s; }
        }
        return bestScore > 0 ? best : null;
    }

    private static bool TryParseStepNumber(string token, out int number)
    {
        number = 0;
        var t = (token ?? "").Trim().Trim(',', '.', ':', ';', '?', '!').ToLowerInvariant();
        if (t.Length == 0) return false;
        if (int.TryParse(t, out var n) && n >= 1 && n <= 100) { number = n; return true; }
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["перший"] = 1, ["первый"] = 1, ["first"] = 1, ["перша"] = 1, ["перше"] = 1,
            ["другий"] = 2, ["второй"] = 2, ["second"] = 2, ["друга"] = 2, ["друге"] = 2,
            ["третій"] = 3, ["третий"] = 3, ["third"] = 3, ["третя"] = 3, ["третє"] = 3,
            ["четвертий"] = 4, ["четвертый"] = 4, ["fourth"] = 4,
            ["п'ятий"] = 5, ["пятый"] = 5, ["fifth"] = 5,
            ["шостой"] = 6, ["шестой"] = 6, ["sixth"] = 6,
            ["сьомий"] = 7, ["седьмой"] = 7, ["seventh"] = 7,
            ["восьмий"] = 8, ["восьмой"] = 8, ["eighth"] = 8,
            ["дев'ятий"] = 9, ["девятый"] = 9, ["ninth"] = 9,
            ["десятий"] = 10, ["десятый"] = 10, ["tenth"] = 10
        };
        if (map.TryGetValue(t, out var v)) { number = v; return true; }
        return false;
    }

    private List<PlanChange> BuildLlmChanges(TaskPlan plan, PlanDraft draft)
    {
        var changes = new List<PlanChange>();
        var existingNames = new HashSet<string>(
            plan.Steps.Select(s => NormalizeForCompare(s.Name)), StringComparer.OrdinalIgnoreCase);
        var after = plan.Steps.Count;
        foreach (var step in draft.Steps)
        {
            var key = NormalizeForCompare(step.Name);
            if (existingNames.Contains(key)) continue;
            changes.Add(new PlanChange
            {
                Kind = "add_step",
                AfterStepNumber = after,
                Name = Truncate(step.Name, MaxNameChars),
                Description = Truncate(step.Description, MaxDescriptionChars),
                ExpectedResult = Truncate(step.ExpectedResult, MaxDescriptionChars),
                PermissionLevel = step.PermissionLevel,
                Reason = "llm"
            });
            after++;
            existingNames.Add(key);
        }
        return changes;
    }

    private static string NormalizeForCompare(string value) =>
        Regex.Replace((value ?? "").ToLowerInvariant(), @"\s+", " ").Trim();

    // ==================== робота з БД ====================

    private TaskPlanProposal CreateProposal(string planId, string summary, IReadOnlyList<PlanChange> changes, string source,
        string? conversationId)
    {
        lock (_writeLock)
        {
            var now = Now();
            var proposal = new TaskPlanProposal
            {
                Id = NewId("prop_"),
                PlanId = planId,
                ConversationId = conversationId,
                Summary = Truncate(summary, 500),
                Status = PlanProposalStatuses.Pending,
                Source = source,
                CreatedAt = now,
                UpdatedAt = now,
                Changes = changes
            };
            using var cn = _database.OpenConnection();
            using var tx = cn.BeginTransaction();
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO task_plan_proposals(id, plan_id, conversation_id, summary, changes, status, source, created_at, updated_at) " +
                                  "VALUES ($id, $plan, $conv, $summary, $changes, $status, $source, $now, $now);";
                cmd.Parameters.AddWithValue("$id", proposal.Id);
                cmd.Parameters.AddWithValue("$plan", proposal.PlanId);
                cmd.Parameters.AddWithValue("$conv", (object?)proposal.ConversationId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$summary", proposal.Summary);
                cmd.Parameters.AddWithValue("$changes", JsonSerializer.Serialize(proposal.Changes));
                cmd.Parameters.AddWithValue("$status", proposal.Status);
                cmd.Parameters.AddWithValue("$source", proposal.Source);
                cmd.Parameters.AddWithValue("$now", now);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            Log("proposal_created", "Пропозицію змін створено (очікує підтвердження).", new()
            {
                ["planId"] = planId, ["proposalId"] = proposal.Id, ["changes"] = changes.Count.ToString(), ["source"] = source
            });
            return proposal;
        }
    }

    private List<PlanRow> LoadPlanRows(SqliteConnection cn, SqliteTransaction? tx, string? status, string? conversationId)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        var where = new List<string>();
        if (!string.IsNullOrWhiteSpace(status)) { where.Add("status = $status"); cmd.Parameters.AddWithValue("$status", status!.Trim().ToUpperInvariant()); }
        if (!string.IsNullOrWhiteSpace(conversationId)) { where.Add("conversation_id = $conv"); cmd.Parameters.AddWithValue("$conv", conversationId!.Trim()); }
        cmd.CommandText = "SELECT id, name, description, original_request, goal, status, language, source, conversation_id, message_id, version, created_at, updated_at " +
                          "FROM task_plans" + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
                          " ORDER BY updated_at DESC, created_at DESC;";
        var list = new List<PlanRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new PlanRow
            {
                Id = r.GetString(0), Name = r.GetString(1), Description = r.GetString(2), OriginalRequest = r.GetString(3),
                Goal = r.GetString(4), Status = r.GetString(5), Language = r.GetString(6), Source = r.GetString(7),
                ConversationId = r.IsDBNull(8) ? null : r.GetString(8), MessageId = r.IsDBNull(9) ? null : r.GetString(9),
                Version = r.GetInt32(10), CreatedAt = r.GetString(11), UpdatedAt = r.GetString(12)
            });
        }
        return list;
    }

    private PlanRow? FindPlanRow(SqliteConnection cn, SqliteTransaction? tx, string id)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, name, description, original_request, goal, status, language, source, conversation_id, message_id, version, created_at, updated_at " +
                          "FROM task_plans WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new PlanRow
        {
            Id = r.GetString(0), Name = r.GetString(1), Description = r.GetString(2), OriginalRequest = r.GetString(3),
            Goal = r.GetString(4), Status = r.GetString(5), Language = r.GetString(6), Source = r.GetString(7),
            ConversationId = r.IsDBNull(8) ? null : r.GetString(8), MessageId = r.IsDBNull(9) ? null : r.GetString(9),
            Version = r.GetInt32(10), CreatedAt = r.GetString(11), UpdatedAt = r.GetString(12)
        };
    }

    private PlanRow ResolvePlan(SqliteConnection cn, SqliteTransaction? tx, string idOrPrefix)
    {
        var key = (idOrPrefix ?? "").Trim();
        if (key.Length == 0) throw PlanError(NomadErrorCodes.PlanNotFound, "Не вказано ідентифікатор плану.");
        var exact = FindPlanRow(cn, tx, key);
        if (exact is not null) return exact;
        var all = LoadPlanRows(cn, tx, null, null);
        var matches = all.Where(p => p.Id.StartsWith(key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 1) return matches[0];
        if (int.TryParse(key, out var index) && index >= 1 && index <= all.Count)
            return all[index - 1];
        throw PlanError(NomadErrorCodes.PlanNotFound, $"План '{key}' не знайдено.", ("plan", key));
    }

    private List<StepRow> LoadSteps(SqliteConnection cn, SqliteTransaction? tx, string planId)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, plan_id, number, name, description, expected_result, status, depends_on, required_capabilities, " +
                          "permission_level, actual_result, notes, created_at, updated_at, completed_at, " +
                          "tool_id, tool_parameters, required_permission, approval_status, execution_status, result_reference " +
                          "FROM task_plan_steps WHERE plan_id = $p ORDER BY number, id;";
        cmd.Parameters.AddWithValue("$p", planId);
        var list = new List<StepRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new StepRow
            {
                Id = r.GetString(0), PlanId = r.GetString(1), Number = r.GetInt32(2), Name = r.GetString(3),
                Description = r.GetString(4), ExpectedResult = r.GetString(5), Status = r.GetString(6),
                DependsOn = ParseJsonList(r.GetString(7)), RequiredCapabilities = ParseJsonList(r.GetString(8)),
                PermissionLevel = r.GetString(9), ActualResult = r.GetString(10), Notes = r.GetString(11),
                CreatedAt = r.GetString(12), UpdatedAt = r.GetString(13),
                CompletedAt = r.IsDBNull(14) ? null : r.GetString(14),
                ToolId = r.IsDBNull(15) ? "" : r.GetString(15),
                ToolParameters = r.IsDBNull(16) ? "{}" : r.GetString(16),
                RequiredPermission = r.IsDBNull(17) ? "" : r.GetString(17),
                ApprovalStatus = r.IsDBNull(18) ? "" : r.GetString(18),
                ExecutionStatus = r.IsDBNull(19) ? "" : r.GetString(19),
                ResultReference = r.IsDBNull(20) ? "" : r.GetString(20)
            });
        }
        return list;
    }

    private static void ApplyToolInput(StepRow step, TaskPlanStepInput input)
    {
        if (input.ToolId is not null) step.ToolId = input.ToolId.Trim();
        if (input.Parameters is not null) step.ToolParameters = input.Parameters.ToJsonString();
        if (input.RequiredPermission is not null) step.RequiredPermission = input.RequiredPermission.Trim();
        if (input.ApprovalStatus is not null) step.ApprovalStatus = input.ApprovalStatus.Trim();
        if (input.ExecutionStatus is not null) step.ExecutionStatus = input.ExecutionStatus.Trim();
        if (input.ResultReference is not null) step.ResultReference = input.ResultReference.Trim();
    }

    private static List<string> ParseJsonList(string json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); }
        catch { return new(); }
    }

    private void InsertPlan(SqliteConnection cn, SqliteTransaction tx, PlanRow plan, List<StepRow> steps)
    {
        using (var cmd = cn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO task_plans(id, name, description, original_request, goal, status, language, source, " +
                              "conversation_id, message_id, version, created_at, updated_at) VALUES " +
                              "($id, $name, $desc, $orig, $goal, $status, $lang, $source, $conv, $msg, $ver, $created, $updated);";
            cmd.Parameters.AddWithValue("$id", plan.Id);
            cmd.Parameters.AddWithValue("$name", plan.Name);
            cmd.Parameters.AddWithValue("$desc", plan.Description);
            cmd.Parameters.AddWithValue("$orig", plan.OriginalRequest);
            cmd.Parameters.AddWithValue("$goal", plan.Goal);
            cmd.Parameters.AddWithValue("$status", plan.Status);
            cmd.Parameters.AddWithValue("$lang", plan.Language);
            cmd.Parameters.AddWithValue("$source", plan.Source);
            cmd.Parameters.AddWithValue("$conv", (object?)plan.ConversationId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$msg", (object?)plan.MessageId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ver", plan.Version);
            cmd.Parameters.AddWithValue("$created", plan.CreatedAt);
            cmd.Parameters.AddWithValue("$updated", plan.UpdatedAt);
            cmd.ExecuteNonQuery();
        }
        InsertSteps(cn, tx, steps);
    }

    private void SavePlan(SqliteConnection cn, SqliteTransaction tx, PlanRow plan, List<StepRow> steps)
    {
        using (var cmd = cn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE task_plans SET name = $name, description = $desc, original_request = $orig, goal = $goal, " +
                              "status = $status, language = $lang, source = $source, conversation_id = $conv, message_id = $msg, " +
                              "version = $ver, updated_at = $updated WHERE id = $id;";
            cmd.Parameters.AddWithValue("$name", plan.Name);
            cmd.Parameters.AddWithValue("$desc", plan.Description);
            cmd.Parameters.AddWithValue("$orig", plan.OriginalRequest);
            cmd.Parameters.AddWithValue("$goal", plan.Goal);
            cmd.Parameters.AddWithValue("$status", plan.Status);
            cmd.Parameters.AddWithValue("$lang", plan.Language);
            cmd.Parameters.AddWithValue("$source", plan.Source);
            cmd.Parameters.AddWithValue("$conv", (object?)plan.ConversationId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$msg", (object?)plan.MessageId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ver", plan.Version);
            cmd.Parameters.AddWithValue("$updated", plan.UpdatedAt);
            cmd.Parameters.AddWithValue("$id", plan.Id);
            cmd.ExecuteNonQuery();
        }
        using (var del = cn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM task_plan_steps WHERE plan_id = $p;";
            del.Parameters.AddWithValue("$p", plan.Id);
            del.ExecuteNonQuery();
        }
        InsertSteps(cn, tx, steps);
    }

    private static void InsertSteps(SqliteConnection cn, SqliteTransaction tx, List<StepRow> steps)
    {
        foreach (var s in steps)
        {
            using var cmd = cn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO task_plan_steps(id, plan_id, number, name, description, expected_result, status, " +
                              "depends_on, required_capabilities, permission_level, actual_result, notes, created_at, updated_at, completed_at, " +
                              "tool_id, tool_parameters, required_permission, approval_status, execution_status, result_reference) VALUES " +
                              "($id, $plan, $num, $name, $desc, $expected, $status, $deps, $caps, $perm, $result, $notes, $created, $updated, $completed, " +
                              "$tool, $toolParams, $toolPerm, $approval, $execution, $resultRef);";
            cmd.Parameters.AddWithValue("$id", s.Id);
            cmd.Parameters.AddWithValue("$plan", s.PlanId);
            cmd.Parameters.AddWithValue("$num", s.Number);
            cmd.Parameters.AddWithValue("$name", s.Name);
            cmd.Parameters.AddWithValue("$desc", s.Description);
            cmd.Parameters.AddWithValue("$expected", s.ExpectedResult);
            cmd.Parameters.AddWithValue("$status", s.Status);
            cmd.Parameters.AddWithValue("$deps", JsonSerializer.Serialize(s.DependsOn));
            cmd.Parameters.AddWithValue("$caps", JsonSerializer.Serialize(s.RequiredCapabilities));
            cmd.Parameters.AddWithValue("$perm", s.PermissionLevel);
            cmd.Parameters.AddWithValue("$result", s.ActualResult);
            cmd.Parameters.AddWithValue("$notes", s.Notes);
            cmd.Parameters.AddWithValue("$created", s.CreatedAt);
            cmd.Parameters.AddWithValue("$updated", s.UpdatedAt);
            cmd.Parameters.AddWithValue("$completed", (object?)s.CompletedAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tool", string.IsNullOrWhiteSpace(s.ToolId) ? DBNull.Value : s.ToolId);
            cmd.Parameters.AddWithValue("$toolParams", string.IsNullOrWhiteSpace(s.ToolParameters) ? "{}" : s.ToolParameters);
            cmd.Parameters.AddWithValue("$toolPerm", string.IsNullOrWhiteSpace(s.RequiredPermission) ? DBNull.Value : s.RequiredPermission);
            cmd.Parameters.AddWithValue("$approval", string.IsNullOrWhiteSpace(s.ApprovalStatus) ? DBNull.Value : s.ApprovalStatus);
            cmd.Parameters.AddWithValue("$execution", string.IsNullOrWhiteSpace(s.ExecutionStatus) ? DBNull.Value : s.ExecutionStatus);
            cmd.Parameters.AddWithValue("$resultRef", string.IsNullOrWhiteSpace(s.ResultReference) ? DBNull.Value : s.ResultReference);
            cmd.ExecuteNonQuery();
        }
    }

    private static int CountPlans(SqliteConnection cn, SqliteTransaction? tx)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM task_plans;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static string? FindPendingProposalId(SqliteConnection cn, string planId)
    {
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT id FROM task_plan_proposals WHERE plan_id = $p AND status = 'PENDING' ORDER BY created_at DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$p", planId);
        return cmd.ExecuteScalar() as string;
    }

    private TaskPlanProposal? LoadProposal(SqliteConnection cn, SqliteTransaction? tx, string id)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, plan_id, conversation_id, summary, changes, status, source, created_at, updated_at " +
                          "FROM task_plan_proposals WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadProposal(r) : null;
    }

    private TaskPlanProposal ResolveProposal(SqliteConnection cn, SqliteTransaction? tx, string idOrPrefix)
    {
        var key = (idOrPrefix ?? "").Trim();
        if (key.Length == 0) throw PlanError(NomadErrorCodes.PlanProposalNotFound, "Не вказано ідентифікатор пропозиції.");
        var exact = LoadProposal(cn, tx, key);
        if (exact is not null) return exact;
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id FROM task_plan_proposals ORDER BY created_at DESC;";
        var ids = new List<string>();
        using (var r = cmd.ExecuteReader())
            while (r.Read()) ids.Add(r.GetString(0));
        var matches = ids.Where(i => i.StartsWith(key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 1) return LoadProposal(cn, tx, matches[0])!;
        throw PlanError(NomadErrorCodes.PlanProposalNotFound, $"Пропозицію '{key}' не знайдено.", ("proposal", key));
    }

    private TaskPlanProposal ReadProposal(SqliteDataReader r)
    {
        List<PlanChange> changes;
        try { changes = JsonSerializer.Deserialize<List<PlanChange>>(r.GetString(4)) ?? new(); }
        catch { changes = new(); }
        return new TaskPlanProposal
        {
            Id = r.GetString(0), PlanId = r.GetString(1), ConversationId = r.IsDBNull(2) ? null : r.GetString(2),
            Summary = r.GetString(3), Changes = changes, Status = r.GetString(5), Source = r.GetString(6),
            CreatedAt = r.GetString(7), UpdatedAt = r.GetString(8)
        };
    }

    // ==================== обчислення ====================

    private TaskPlan Decorate(SqliteConnection cn, SqliteTransaction? tx, PlanRow plan)
    {
        var steps = LoadSteps(cn, tx, plan.Id);
        var byId = steps.ToDictionary(s => s.Id, s => s.Number, StringComparer.Ordinal);
        var pendingId = FindPendingProposalId(cn, plan.Id);
        var stepModels = steps.Select(s =>
        {
            var missing = MissingCapabilitiesFor(s);
            return new TaskPlanStep
            {
                Id = s.Id, PlanId = s.PlanId, Number = s.Number, Name = s.Name, Description = s.Description,
                ExpectedResult = s.ExpectedResult, Status = s.Status,
                DependsOn = s.DependsOn.ToList(),
                DependsOnNumbers = s.DependsOn.Where(byId.ContainsKey).Select(id => byId[id]).OrderBy(n => n).ToList(),
                RequiredCapabilities = s.RequiredCapabilities.ToList(),
                MissingCapabilities = missing,
                PermissionLevel = s.PermissionLevel, ActualResult = s.ActualResult, Notes = s.Notes,
                CreatedAt = s.CreatedAt, UpdatedAt = s.UpdatedAt, CompletedAt = s.CompletedAt,
                ToolId = string.IsNullOrWhiteSpace(s.ToolId) ? null : s.ToolId,
                Parameters = ToolParameters.TryParse(s.ToolParameters),
                RequiredPermission = string.IsNullOrWhiteSpace(s.RequiredPermission) ? null : s.RequiredPermission,
                ApprovalStatus = string.IsNullOrWhiteSpace(s.ApprovalStatus) ? null : s.ApprovalStatus,
                ExecutionStatus = string.IsNullOrWhiteSpace(s.ExecutionStatus) ? null : s.ExecutionStatus,
                ResultReference = string.IsNullOrWhiteSpace(s.ResultReference) ? null : s.ResultReference
            };
        }).ToList();
        return new TaskPlan
        {
            Id = plan.Id, Name = plan.Name, Description = plan.Description, OriginalRequest = plan.OriginalRequest,
            Goal = plan.Goal, Status = plan.Status, Language = plan.Language, Source = plan.Source,
            ConversationId = plan.ConversationId, MessageId = plan.MessageId, Version = plan.Version,
            CreatedAt = plan.CreatedAt, UpdatedAt = plan.UpdatedAt,
            Steps = stepModels,
            Progress = ComputeProgress(steps),
            Blockers = BuildBlockers(plan, steps),
            PendingProposalId = pendingId
        };
    }

    private static TaskPlanProgress ComputeProgress(IReadOnlyList<StepRow> steps)
    {
        int Count(string s) => steps.Count(x => x.Status == s);
        var mandatory = steps.Count(s => !PlanStepStatuses.ExcludedFromProgress.Contains(s.Status));
        var completed = steps.Count(s => s.Status == PlanStepStatuses.Completed);
        var mandatoryCompleted = steps.Count(s => s.Status == PlanStepStatuses.Completed && !PlanStepStatuses.ExcludedFromProgress.Contains(s.Status));
        var percent = mandatory <= 0 ? 0 : (int)Math.Floor(mandatoryCompleted * 100.0 / mandatory);
        if (percent >= 100 && mandatoryCompleted < mandatory) percent = 99;
        return new TaskPlanProgress
        {
            Total = steps.Count,
            Completed = completed,
            Active = Count(PlanStepStatuses.InProgress),
            Ready = Count(PlanStepStatuses.Ready),
            Pending = Count(PlanStepStatuses.Pending),
            Waiting = Count(PlanStepStatuses.Waiting),
            Blocked = Count(PlanStepStatuses.Blocked),
            Failed = Count(PlanStepStatuses.Failed),
            Skipped = Count(PlanStepStatuses.Skipped),
            Cancelled = Count(PlanStepStatuses.Cancelled),
            Mandatory = mandatory,
            Percent = percent
        };
    }

    private List<TaskPlanBlocker> BuildBlockers(PlanRow plan, IReadOnlyList<StepRow> steps)
    {
        var lang = plan.Language;
        var list = new List<TaskPlanBlocker>();
        foreach (var s in steps)
        {
            if (s.Status == PlanStepStatuses.Blocked)
            {
                var missing = MissingCapabilitiesFor(s);
                if (missing.Count > 0 || HasMarker(s.Notes, "capability_missing"))
                {
                    list.Add(new TaskPlanBlocker
                    {
                        StepId = s.Id, StepNumber = s.Number, StepName = s.Name, Code = "capability_missing",
                        Reason = CapabilityNote(missing, lang),
                        Needed = T(lang, $"Доступ до інструментів: {string.Join(", ", missing)} (Tool Broker не виконує цей інструмент).",
                            $"Доступ к инструментам: {string.Join(", ", missing)} (Tool Broker не выполняет этот инструмент).",
                            $"Access to tools: {string.Join(", ", missing)} (Tool Broker does not execute this tool)."),
                        UserCanDoManually = true
                    });
                }
                else
                {
                    var unmet = UnmetDependencies(steps, s);
                    list.Add(new TaskPlanBlocker
                    {
                        StepId = s.Id, StepNumber = s.Number, StepName = s.Name, Code = "dependency_not_completed",
                        Reason = T(lang, $"Не завершено залежні кроки: {string.Join(", ", unmet.Select(x => x.Number))}.",
                            $"Не завершены зависимые шаги: {string.Join(", ", unmet.Select(x => x.Number))}.",
                            $"Dependency steps are not completed: {string.Join(", ", unmet.Select(x => x.Number))}."),
                        Needed = T(lang, "Завершити попередні кроки або змінити залежності.",
                            "Завершить предыдущие шаги или изменить зависимости.",
                            "Complete the preceding steps or change the dependencies."),
                        UserCanDoManually = true
                    });
                }
            }
            else if (s.Status == PlanStepStatuses.Failed)
            {
                var reason = MarkerValue(s.Notes, "failed");
                list.Add(new TaskPlanBlocker
                {
                    StepId = s.Id, StepNumber = s.Number, StepName = s.Name, Code = "step_failed",
                    Reason = string.IsNullOrWhiteSpace(reason)
                        ? T(lang, "Крок позначено невдалим.", "Шаг помечен как неудачный.", "The step is marked as failed.")
                        : reason,
                    Needed = T(lang, "Виправити причину й повторити крок (reopen) або пропустити його.",
                        "Исправить причину и повторить шаг (reopen) или пропустить его.",
                        "Fix the cause and reopen the step, or skip it."),
                    UserCanDoManually = true
                });
            }
        }
        return list;
    }

    private void RefreshReadiness(List<StepRow> steps, string lang, string now)
    {
        var completedIds = steps.Where(s => s.Status == PlanStepStatuses.Completed).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var s in steps)
        {
            var depsReady = s.DependsOn.All(completedIds.Contains);
            var missing = MissingCapabilitiesFor(s);
            if (s.Status == PlanStepStatuses.Pending)
            {
                if (!depsReady) continue;
                if (missing.Count > 0)
                {
                    s.Status = PlanStepStatuses.Blocked;
                    s.Notes = WithMarker(s.Notes, "capability_missing", CapabilityNote(missing, lang));
                }
                else
                {
                    s.Status = PlanStepStatuses.Ready;
                }
                s.UpdatedAt = now;
            }
            else if (s.Status == PlanStepStatuses.Ready)
            {
                if (!depsReady)
                {
                    // Залежності змінилися (наприклад, додано нову залежність): крок знову очікує на попередні.
                    s.Status = PlanStepStatuses.Pending;
                    s.UpdatedAt = now;
                }
                else if (missing.Count > 0)
                {
                    s.Status = PlanStepStatuses.Blocked;
                    s.Notes = WithMarker(s.Notes, "capability_missing", CapabilityNote(missing, lang));
                    s.UpdatedAt = now;
                }
            }
            else if (s.Status == PlanStepStatuses.Blocked && HasMarker(s.Notes, "dependency_not_completed") && depsReady)
            {
                s.Notes = WithoutMarker(s.Notes, "dependency_not_completed");
                if (missing.Count > 0)
                {
                    s.Notes = WithMarker(s.Notes, "capability_missing", CapabilityNote(missing, lang));
                }
                else
                {
                    s.Status = PlanStepStatuses.Ready;
                    s.Notes = WithoutMarker(s.Notes, "capability_missing");
                }
                s.UpdatedAt = now;
            }
        }
    }

    private static void RecomputePlanStatus(PlanRow plan, List<StepRow> steps)
    {
        if (plan.Status is PlanStatuses.Cancelled or PlanStatuses.Paused or PlanStatuses.Completed) return;
        var mandatory = steps.Where(s => !PlanStepStatuses.ExcludedFromProgress.Contains(s.Status)).ToList();
        if (mandatory.Count > 0 && mandatory.All(s => s.Status == PlanStepStatuses.Completed))
        {
            plan.Status = PlanStatuses.Completed;
            return;
        }
        if (steps.Any(s => s.Status == PlanStepStatuses.Failed)) { plan.Status = PlanStatuses.Failed; return; }
        if (steps.Any(s => s.Status == PlanStepStatuses.Waiting)) { plan.Status = PlanStatuses.Waiting; return; }
        if (steps.Any(s => s.Status == PlanStepStatuses.Blocked)) { plan.Status = PlanStatuses.Blocked; return; }
        if (steps.Any(s => s.Status == PlanStepStatuses.InProgress)) { plan.Status = PlanStatuses.InProgress; return; }
        if (plan.Status is PlanStatuses.Ready or PlanStatuses.InProgress or PlanStatuses.Blocked or PlanStatuses.Failed or PlanStatuses.Waiting)
            plan.Status = steps.Any(s => s.Status == PlanStepStatuses.Completed) ? PlanStatuses.InProgress : PlanStatuses.Ready;
    }

    private static bool CanTransition(string from, string to)
    {
        if (from == to) return true;
        return from switch
        {
            PlanStatuses.Draft => to is PlanStatuses.Ready or PlanStatuses.InProgress or PlanStatuses.Cancelled or PlanStatuses.Failed,
            PlanStatuses.Ready => to is PlanStatuses.InProgress or PlanStatuses.Paused or PlanStatuses.Blocked or PlanStatuses.Waiting or PlanStatuses.Cancelled or PlanStatuses.Failed,
            PlanStatuses.InProgress => to is PlanStatuses.Ready or PlanStatuses.Paused or PlanStatuses.Waiting or PlanStatuses.Blocked or PlanStatuses.Completed or PlanStatuses.Failed or PlanStatuses.Cancelled,
            PlanStatuses.Waiting => to is PlanStatuses.InProgress or PlanStatuses.Paused or PlanStatuses.Blocked or PlanStatuses.Cancelled or PlanStatuses.Failed,
            PlanStatuses.Paused => to is PlanStatuses.InProgress or PlanStatuses.Ready or PlanStatuses.Cancelled or PlanStatuses.Failed,
            PlanStatuses.Blocked => to is PlanStatuses.InProgress or PlanStatuses.Ready or PlanStatuses.Paused or PlanStatuses.Cancelled or PlanStatuses.Failed,
            PlanStatuses.Failed => to is PlanStatuses.InProgress or PlanStatuses.Ready,
            _ => false
        };
    }

    private List<string> MissingCapabilitiesFor(StepRow step)
    {
        // ADVANCED-01E: якщо крок прив'язаний до зареєстрованого інструмента Tool Broker, тип дії визначає ToolId,
        // а не таблиця можливостей 01B (сам Tool Broker перевіряє дозвіл, параметри й доступність).
        if (!string.IsNullOrWhiteSpace(step.ToolId) && ToolBroker is not null && ToolBroker.Registry.Exists(step.ToolId))
            return new();
        var required = step.RequiredCapabilities;
        if (required.Count == 0) return new();
        var missing = new List<string>();
        foreach (var cap in required)
        {
            if (PlanCapabilities.AvailableIn01B.Contains(cap, StringComparer.OrdinalIgnoreCase)) continue;
            if (cap == PlanCapabilities.LocalLlm) continue; // оцінюється окремо як доступна можливість планування
            if (!missing.Contains(cap)) missing.Add(cap);
        }
        return missing;
    }

    private static List<StepRow> UnmetDependencies(IReadOnlyList<StepRow> steps, StepRow step)
    {
        var byId = steps.ToDictionary(s => s.Id, StringComparer.Ordinal);
        return step.DependsOn
            .Where(byId.ContainsKey)
            .Select(id => byId[id])
            .Where(d => d.Status != PlanStepStatuses.Completed)
            .OrderBy(d => d.Number)
            .ToList();
    }

    private List<string> ResolveDependencies(IReadOnlyList<StepRow> steps, IReadOnlyList<string> tokens, string selfId)
    {
        var result = new List<string>();
        foreach (var token in tokens)
        {
            var t = (token ?? "").Trim();
            if (t.Length == 0 || t.Equals("none", StringComparison.OrdinalIgnoreCase)) continue;
            StepRow? target = null;
            if (int.TryParse(t, out var n))
                target = steps.FirstOrDefault(s => s.Number == n);
            if (target is null)
                target = steps.FirstOrDefault(s => s.Id == t) ??
                         steps.FirstOrDefault(s => s.Id.StartsWith(t, StringComparison.OrdinalIgnoreCase));
            if (target is null)
                throw PlanError(NomadErrorCodes.PlanDependencyMissing, $"Залежність '{t}' не знайдено серед кроків плану.", ("dependency", t));
            if (target.Id == selfId)
                throw PlanError(NomadErrorCodes.PlanDependencyCycle, "Крок не може залежати від самого себе.");
            if (!result.Contains(target.Id)) result.Add(target.Id);
        }
        return result;
    }

    private static void ValidateGraph(IReadOnlyList<StepRow> steps)
    {
        var ids = steps.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var s in steps)
        {
            foreach (var d in s.DependsOn)
            {
                if (d == s.Id)
                    throw PlanError(NomadErrorCodes.PlanDependencyCycle, $"Крок {s.Number} не може залежати від самого себе.");
                if (!ids.Contains(d))
                    throw PlanError(NomadErrorCodes.PlanDependencyMissing, $"Крок {s.Number}: залежність не існує в плані.");
            }
        }
        var map = steps.ToDictionary(s => s.Id, s => s.DependsOn, StringComparer.Ordinal);
        var color = new Dictionary<string, int>(StringComparer.Ordinal);
        bool Visit(string id)
        {
            if (color.TryGetValue(id, out var c))
            {
                if (c == 1) return false;
                if (c == 2) return true;
            }
            color[id] = 1;
            foreach (var d in map[id])
                if (!Visit(d)) return false;
            color[id] = 2;
            return true;
        }
        foreach (var s in steps)
            if (!Visit(s.Id))
                throw PlanError(NomadErrorCodes.PlanDependencyCycle, "Виявлено циклічну залежність між кроками плану.");
    }

    private static void Renumber(List<StepRow> steps)
    {
        for (var i = 0; i < steps.Count; i++) steps[i].Number = i + 1;
    }

    private static StepRow ResolveStep(IReadOnlyList<StepRow> steps, string stepRef)
    {
        var key = (stepRef ?? "").Trim();
        if (key.Length == 0) throw PlanError(NomadErrorCodes.PlanStepNotFound, "Не вказано номер або id кроку.");
        var exact = steps.FirstOrDefault(s => s.Id == key);
        if (exact is not null) return exact;
        if (int.TryParse(key, out var number))
        {
            var byNumber = steps.FirstOrDefault(s => s.Number == number);
            if (byNumber is not null) return byNumber;
        }
        var prefix = steps.Where(s => s.Id.StartsWith(key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (prefix.Count == 1) return prefix[0];
        throw PlanError(NomadErrorCodes.PlanStepNotFound, $"Крок '{key}' не знайдено.", ("step", key));
    }

    // ==================== валідація/допоміжні ====================

    private static string RequireName(string? raw, string field)
    {
        var name = (raw ?? "").Trim();
        if (name.Length == 0)
            throw PlanError(NomadErrorCodes.PlanInvalid, $"Поле {field} не може бути порожнім.");
        if (name.Length > MaxNameChars)
            throw PlanError(NomadErrorCodes.PlanInvalid, $"Поле {field}: максимум {MaxNameChars} символів.");
        return name;
    }

    private static string CleanText(string? raw, int max, string field)
    {
        var text = (raw ?? "").Trim();
        if (text.Length > max)
            throw PlanError(NomadErrorCodes.PlanInvalid, $"Поле {field}: максимум {max} символів.");
        return text;
    }

    private static string NormalizePermission(string? raw, string field)
    {
        var level = (raw ?? "").Trim().ToUpperInvariant();
        if (level.Length == 0) return PlanPermissionLevels.A;
        if (!PlanPermissionLevels.IsKnown(level))
            throw PlanError(NomadErrorCodes.PlanInvalid, $"Поле {field}: дозволено A/B/C (отримано '{raw}').");
        return level;
    }

    private static List<string> NormalizeCapabilities(IReadOnlyList<string>? raw, string field)
    {
        var list = new List<string>();
        if (raw is null) return list;
        foreach (var item in raw)
        {
            var cap = (item ?? "").Trim().ToLowerInvariant();
            if (cap.Length == 0) continue;
            if (cap.Length > 40)
                throw PlanError(NomadErrorCodes.PlanInvalid, $"Поле {field}: назва можливості задовга.");
            if (!list.Contains(cap)) list.Add(cap);
        }
        if (list.Count > MaxCapabilities)
            throw PlanError(NomadErrorCodes.PlanInvalid, $"Поле {field}: максимум {MaxCapabilities} можливостей.");
        return list;
    }

    private static NomadException LimitSteps() =>
        PlanError(NomadErrorCodes.PlanLimitReached, $"Досягнуто ліміт кількості кроків плану ({MaxSteps}).");

    private static NomadException PlanError(string code, string message, params (string Key, string Value)[] context)
    {
        var dict = new Dictionary<string, string>();
        foreach (var (k, v) in context) dict[k] = v;
        var category = code switch
        {
            NomadErrorCodes.PlanNotFound or NomadErrorCodes.PlanStepNotFound or NomadErrorCodes.PlanProposalNotFound => ErrorCategory.NotFound,
            NomadErrorCodes.PlanConfirmationRequired => ErrorCategory.Security,
            NomadErrorCodes.PlanStepCompletedProtected or NomadErrorCodes.PlanInvalidStatus or NomadErrorCodes.PlanDependencyNotCompleted => ErrorCategory.Plan,
            NomadErrorCodes.PlanLlmInvalid => ErrorCategory.Ai,
            _ => ErrorCategory.Validation
        };
        return NomadException.Create(code, category, message, ErrorSeverity.Low, true, dict);
    }

    private static string CapabilityNote(IReadOnlyList<string> missing, string lang) =>
        T(lang,
            $"Потрібні інструменти, яких немає в цій версії (не зареєстровані в Tool Broker): {string.Join(", ", missing)}. Крок можна виконати вручну й позначити виконаним із результатом.",
            $"Нужны инструменты, которых нет в этой версии (не зарегистрированы в Tool Broker): {string.Join(", ", missing)}. Шаг можно выполнить вручную и отметить выполненным с результатом.",
            $"Requires tools not available in this revision (not registered in Tool Broker): {string.Join(", ", missing)}. You can perform the step manually and mark it completed with a result.");

    private static bool HasMarker(string notes, string marker) =>
        notes.Split('\n', StringSplitOptions.RemoveEmptyEntries).Any(l => l.StartsWith(marker + ":", StringComparison.Ordinal));

    private static string MarkerValue(string notes, string marker)
    {
        var line = notes.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(l => l.StartsWith(marker + ":", StringComparison.Ordinal));
        return line is null ? "" : line[(marker.Length + 1)..].Trim();
    }

    private static string WithMarker(string notes, string marker, string text)
    {
        var lines = notes.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith(marker + ":", StringComparison.Ordinal)).ToList();
        lines.Insert(0, marker + ": " + text);
        return string.Join("\n", lines);
    }

    private static string WithoutMarker(string notes, string marker) =>
        string.Join("\n", notes.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith(marker + ":", StringComparison.Ordinal)));

    private static string AppendNote(string notes, string note)
    {
        var n = (note ?? "").Trim();
        if (n.Length == 0) return notes;
        return string.IsNullOrWhiteSpace(notes) ? n : notes + "\n" + n;
    }

    private static string T(string lang, string uk, string ru, string en) => lang switch
    {
        ChatLanguages.Russian => ru,
        ChatLanguages.English => en,
        _ => uk
    };

    private static string Truncate(string? value, int max)
    {
        var s = (value ?? "").Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }

    private static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N")[..12];

    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    private void Log(string kind, string message, Dictionary<string, string> fields)
    {
        try
        {
            fields["event"] = kind;
            _log.Info(LogSource, message, fields);
        }
        catch { /* журнал не має ламати планування */ }
    }

    private void LogWarn(string kind, string message, Dictionary<string, string> fields)
    {
        try
        {
            fields["event"] = kind;
            _log.Warn(LogSource, message, fields);
        }
        catch { /* журнал не має ламати планування */ }
    }
}
