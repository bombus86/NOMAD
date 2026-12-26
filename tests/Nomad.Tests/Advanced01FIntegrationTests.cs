using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Tools;
using Nomad.Core.Errors;

namespace Nomad.Tests;

/// <summary>
/// ADVANCED-01F §13–§15: природномовні файлові/архівні наміри Orchestrator (uk/ru/en) → Tool Broker,
/// Task Planner із кроками Tool ID (ручне виконання, підтвердження), інтеграція CLI (/tools ...) та API.
/// Усі дії — лише в ізольованих тимчасових коренях.
/// </summary>
public sealed class Advanced01FIntegrationTests
{
    private static string WsDir(NomadApplication app) => app.ToolBroker!.Workspace.Root;

    private static async Task<SendMessageResult> Say(NomadApplication app, string? conversationId, string text, string lang) =>
        await app.ChatService.SendAsync(conversationId, text, null, lang);

    private static ChatMessageMeta Meta(SendMessageResult r)
    {
        Assert.NotNull(r.AssistantMessage);
        return r.AssistantMessage!.Meta;
    }

    // ==================== §13: Orchestrator — наміри читання (рівень A) ====================

    [Fact]
    public async Task Orchestrator_NaturalLanguage_ReadIntents_UkRuEn_GoThroughToolBroker_AndRecentFilesUseSevenDayWindow()
    {
        using var ws = new TestWorkspace("orch-fs-read");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        Directory.CreateDirectory(Path.Combine(root, "week"));
        Directory.CreateDirectory(Path.Combine(root, "dup"));
        Directory.CreateDirectory(Path.Combine(root, "cmpA"));
        Directory.CreateDirectory(Path.Combine(root, "cmpB"));
        File.WriteAllText(Path.Combine(root, "docs", "a.pdf"), "%PDF-1.4");
        File.WriteAllText(Path.Combine(root, "docs", "notes.txt"), "notes");
        var fresh = Path.Combine(root, "week", "new.txt");
        var old = Path.Combine(root, "week", "old.txt");
        File.WriteAllText(fresh, "fresh");
        File.WriteAllText(old, "old");
        File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow.AddDays(-1));
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-40));
        File.WriteAllText(Path.Combine(root, "dup", "d1.txt"), "same-payload");
        File.WriteAllText(Path.Combine(root, "dup", "d2.txt"), "same-payload");
        File.WriteAllText(Path.Combine(root, "cmpA", "same.txt"), "identical");
        File.WriteAllText(Path.Combine(root, "cmpB", "same.txt"), "identical");
        var sameTime = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(root, "cmpA", "same.txt"), sameTime);
        File.SetLastWriteTimeUtc(Path.Combine(root, "cmpB", "same.txt"), sameTime);

        // uk: показати файли
        var list = await Say(app, null, "Покажи файли в docs", "uk");
        Assert.Equal("tool_executed", Meta(list).Intent);
        Assert.Equal(OrchestratorRoutes.ToolBroker, Meta(list).OrchestratorRoute);
        Assert.Equal(BehaviorLevels.A, Meta(list).BehaviorLevel);
        Assert.Null(Meta(list).Warning);
        Assert.Contains("docs/a.pdf", list.AssistantMessage!.Content);
        Assert.Contains("docs/notes.txt", list.AssistantMessage!.Content);

        // uk: знайти PDF
        var pdf = await Say(app, null, "Знайди PDF у docs", "uk");
        Assert.Equal("tool_executed", Meta(pdf).Intent);
        Assert.Equal(BehaviorLevels.A, Meta(pdf).BehaviorLevel);
        Assert.Contains("docs/a.pdf", pdf.AssistantMessage!.Content);
        Assert.DoesNotContain("notes.txt", pdf.AssistantMessage!.Content);

        // uk: файли за тиждень (лише змінені за останні 7 днів; старі не потрапляють)
        var weekUk = await Say(app, null, "Покажи файли за тиждень у week", "uk");
        Assert.Equal("tool_executed", Meta(weekUk).Intent);
        Assert.Contains("week/new.txt", weekUk.AssistantMessage!.Content);
        Assert.DoesNotContain("old.txt", weekUk.AssistantMessage!.Content);

        // ru: файлы за неделю
        var weekRu = await Say(app, null, "Покажи файлы за неделю в папке week", "ru");
        Assert.Equal("tool_executed", Meta(weekRu).Intent);
        Assert.Contains("week/new.txt", weekRu.AssistantMessage!.Content);
        Assert.DoesNotContain("old.txt", weekRu.AssistantMessage!.Content);

        // en: files for the week
        var weekEn = await Say(app, null, "Show files for the week in folder week", "en");
        Assert.Equal("tool_executed", Meta(weekEn).Intent);
        Assert.Contains("week/new.txt", weekEn.AssistantMessage!.Content);
        Assert.DoesNotContain("old.txt", weekEn.AssistantMessage!.Content);

        // uk: дублікати (лише звіт, без видалення)
        var dup = await Say(app, null, "Знайди дублікати у dup", "uk");
        Assert.Equal("tool_executed", Meta(dup).Intent);
        Assert.Equal(BehaviorLevels.A, Meta(dup).BehaviorLevel);
        Assert.Contains("dup/d1.txt", dup.AssistantMessage!.Content);
        Assert.Contains("dup/d2.txt", dup.AssistantMessage!.Content);
        Assert.True(File.Exists(Path.Combine(root, "dup", "d1.txt")));
        Assert.True(File.Exists(Path.Combine(root, "dup", "d2.txt")));

        // uk: порівняння папок (лише звіт)
        var cmp = await Say(app, null, "Порівняй папки cmpA і cmpB", "uk");
        Assert.Equal("tool_executed", Meta(cmp).Intent);
        Assert.Equal(BehaviorLevels.A, Meta(cmp).BehaviorLevel);
        Assert.Contains("Однакові: 1", cmp.AssistantMessage!.Content);

        // Жодних підтверджень і жодних змін файлів.
        Assert.Empty(broker.ListPendingApprovals());
        Assert.Equal("fresh", File.ReadAllText(fresh));
        Assert.Equal("old", File.ReadAllText(old));
    }

    // ==================== §13: Orchestrator — зміни лише після підтвердження; шляхи не вигадуються ====================

    [Fact]
    public async Task Orchestrator_NaturalLanguage_ChangeIntents_RequireApproval_AndMissingArgumentsTriggerClarification()
    {
        using var ws = new TestWorkspace("orch-fs-write");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        File.WriteAllText(Path.Combine(root, "docs", "notes.txt"), "hello");

        // --- створення папки: рівень B → запит на підтвердження, папки ще немає ---
        var mk = await Say(app, null, "Створи папку Звіти", "uk");
        var mkMeta = Meta(mk);
        Assert.Equal("tool_approval_required", mkMeta.Intent);
        Assert.Equal("confirmation_required", mkMeta.Warning);
        Assert.Equal(BehaviorLevels.B, mkMeta.BehaviorLevel);
        Assert.Equal(OrchestratorRoutes.ToolBroker, mkMeta.OrchestratorRoute);
        Assert.Contains("filesystem.mkdir", mk.AssistantMessage!.Content);
        Assert.Contains("USER_CONFIRMATION", mk.AssistantMessage!.Content);
        Assert.False(Directory.Exists(Path.Combine(root, "Звіти")));
        var pending = broker.ListPendingApprovals();
        var req = Assert.Single(pending);
        Assert.Equal("filesystem.mkdir", req.ToolId);
        Assert.Equal(ToolRequestSources.Orchestrator, req.Source);
        Assert.Equal("Звіти", FsTest.Str(req.Parameters, "path"));
        Assert.Equal(mk.Conversation.Id, req.ConversationId);

        // підтвердження в чаті («Так») виконує саме цей запит
        var yes = await Say(app, mk.Conversation.Id, "Так", "uk");
        Assert.Equal("tool_approved", Meta(yes).Intent);
        Assert.True(Directory.Exists(Path.Combine(root, "Звіти")));
        Assert.Empty(broker.ListPendingApprovals());

        // --- відхилення в чаті («Ні»): нічого не створюється ---
        var mkNo = await Say(app, null, "Створи папку Відхилена", "uk");
        Assert.Equal("tool_approval_required", Meta(mkNo).Intent);
        var no = await Say(app, mkNo.Conversation.Id, "Ні", "uk");
        Assert.Equal("tool_rejected", Meta(no).Intent);
        Assert.False(Directory.Exists(Path.Combine(root, "Відхилена")));
        Assert.Empty(broker.ListPendingApprovals());

        // --- копіювання: підтвердження → файл з'являється ---
        var cp = await Say(app, null, "Скопіюй файл docs/notes.txt у docs/notes-copy.txt", "uk");
        Assert.Equal("tool_approval_required", Meta(cp).Intent);
        var cpReq = Assert.Single(broker.ListPendingApprovals());
        Assert.Equal("filesystem.copy", cpReq.ToolId);
        Assert.Equal("docs/notes.txt", FsTest.Str(cpReq.Parameters, "source"));
        Assert.Equal("docs/notes-copy.txt", FsTest.Str(cpReq.Parameters, "destination"));
        Assert.False(File.Exists(Path.Combine(root, "docs", "notes-copy.txt")));
        var cpYes = await Say(app, cp.Conversation.Id, "Так", "uk");
        Assert.Equal("tool_approved", Meta(cpYes).Intent);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(root, "docs", "notes-copy.txt")));

        // --- перейменування: підтвердження → нове ім'я ---
        var rn = await Say(app, null, "Перейменуй файл docs/notes-copy.txt на renamed.txt", "uk");
        Assert.Equal("tool_approval_required", Meta(rn).Intent);
        var rnReq = Assert.Single(broker.ListPendingApprovals());
        Assert.Equal("filesystem.rename", rnReq.ToolId);
        Assert.Equal("docs/notes-copy.txt", FsTest.Str(rnReq.Parameters, "path"));
        Assert.Equal("renamed.txt", FsTest.Str(rnReq.Parameters, "newName"));
        var rnYes = await Say(app, rn.Conversation.Id, "Так", "uk");
        Assert.Equal("tool_approved", Meta(rnYes).Intent);
        Assert.True(File.Exists(Path.Combine(root, "docs", "renamed.txt")));
        Assert.False(File.Exists(Path.Combine(root, "docs", "notes-copy.txt")));

        // --- бракує аргументів: уточнення, шляхи не вигадуються, запити не створюються ---
        foreach (var (text, lang) in new[]
                 {
                     ("Створи папку", "uk"),
                     ("Скопіюй файл", "uk"),
                     ("Запакуй папку docs в архів", "uk"),
                     ("Порівняй папки docs", "uk"),
                     ("Віднови файл з кошика", "uk"),
                     ("Создай папку", "ru"),
                     ("Create folder", "en")
                 })
        {
            var clarify = await Say(app, null, text, lang);
            Assert.Equal("clarify", Meta(clarify).Intent);
            Assert.Equal("missing_information", Meta(clarify).Warning);
            Assert.False(string.IsNullOrWhiteSpace(clarify.AssistantMessage!.Content));
        }
        Assert.Empty(broker.ListPendingApprovals());
        Assert.False(Directory.Exists(Path.Combine(root, "docs", "docs")));
    }

    // ==================== §13: Orchestrator — архіви та кошик ====================

    [Fact]
    public async Task Orchestrator_NaturalLanguage_ArchiveAndTrashIntents_PrepareParams_AndExecuteAfterChatApproval()
    {
        using var ws = new TestWorkspace("orch-fs-arch");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        File.WriteAllText(Path.Combine(root, "docs", "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(root, "docs", "b.txt"), "beta");

        // --- запакувати папку в архів ---
        var zip = await Say(app, null, "Запакуй папку docs в архів docs.zip", "uk");
        Assert.Equal("tool_approval_required", Meta(zip).Intent);
        var zipReq = Assert.Single(broker.ListPendingApprovals());
        Assert.Equal("archive.create", zipReq.ToolId);
        Assert.Equal("docs", FsTest.Str(zipReq.Parameters, "source"));
        Assert.Equal("docs.zip", FsTest.Str(zipReq.Parameters, "destination"));
        Assert.False(FsTest.Bool(zipReq.Parameters, "overwrite"));
        Assert.False(File.Exists(Path.Combine(root, "docs.zip")));
        var zipYes = await Say(app, zip.Conversation.Id, "Так", "uk");
        Assert.Equal("tool_approved", Meta(zipYes).Intent);
        Assert.True(File.Exists(Path.Combine(root, "docs.zip")));

        // --- розпакувати архів у папку ---
        var unzip = await Say(app, null, "Розпакуй архів docs.zip у restored", "uk");
        Assert.Equal("tool_approval_required", Meta(unzip).Intent);
        var unzipReq = Assert.Single(broker.ListPendingApprovals());
        Assert.Equal("archive.extract", unzipReq.ToolId);
        Assert.Equal("docs.zip", FsTest.Str(unzipReq.Parameters, "source"));
        Assert.Equal("restored", FsTest.Str(unzipReq.Parameters, "destination"));
        Assert.False(Directory.Exists(Path.Combine(root, "restored")));
        var unzipYes = await Say(app, unzip.Conversation.Id, "Так", "uk");
        Assert.Equal("tool_approved", Meta(unzipYes).Intent);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "restored", "docs", "a.txt")));
        Assert.Equal("beta", File.ReadAllText(Path.Combine(root, "restored", "docs", "b.txt")));

        // --- кошик: спочатку переміщуємо файл (через Tool Broker), потім відновлюємо наміром із чату ---
        var trashed = await FsTest.RunApprovedAsync(broker, "filesystem.trash", FsTest.Obj(("path", "docs/b.txt")));
        Assert.True(trashed.Success, trashed.Message);
        Assert.False(File.Exists(Path.Combine(root, "docs", "b.txt")));

        var restore = await Say(app, null, "Віднови файл з кошика docs/b.txt", "uk");
        Assert.Equal("tool_approval_required", Meta(restore).Intent);
        var restoreReq = Assert.Single(broker.ListPendingApprovals());
        Assert.Equal("filesystem.restore", restoreReq.ToolId);
        Assert.Equal("docs/b.txt", FsTest.Str(restoreReq.Parameters, "originalPath"));
        Assert.False(File.Exists(Path.Combine(root, "docs", "b.txt")));
        var restoreYes = await Say(app, restore.Conversation.Id, "Так", "uk");
        Assert.Equal("tool_approved", Meta(restoreYes).Intent);
        Assert.Equal("beta", File.ReadAllText(Path.Combine(root, "docs", "b.txt")));
        Assert.Empty(broker.ListPendingApprovals());
    }

    // ==================== §14: Task Planner — кроки з Tool ID і ручне виконання через Tool Broker ====================

    [Fact]
    public async Task TaskPlanner_FilesTemplate_StepsReferenceToolIds_AndAreExecutedOnlyManually_WithBrokerApproval()
    {
        using var ws = new TestWorkspace("planner-files");
        using var app = FsTest.NewApp(ws);
        var planner = app.TaskPlanner!;
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        File.WriteAllText(Path.Combine(root, "docs", "a.txt"), "hello");

        var planned = await planner.PlanAsync(new TaskPlanningRequest(
            "Створи ZIP-архів документів", "uk", new[] { OrchestratorRoutes.TaskPlanner }));
        Assert.True(planned.Available, planned.Message);
        Assert.NotNull(planned.Plan);
        var plan = planned.Plan!;
        Assert.Equal(PlanStatuses.Ready, plan.Status);
        Assert.Equal(6, plan.Steps.Count);

        // Кожен крок посилається на зареєстрований Tool ID; можливості не вважаються відсутніми.
        Assert.Equal(new[]
        {
            "filesystem.tree", "filesystem.search", "filesystem.list", "archive.create", "archive.test", "filesystem.write_text"
        }, plan.Steps.Select(s => s.ToolId).ToArray());
        Assert.All(plan.Steps, s => Assert.True(broker.Registry.Exists(s.ToolId!)));
        Assert.All(plan.Steps, s => Assert.Empty(s.MissingCapabilities));
        Assert.Equal(PlanPermissionLevels.B, plan.Steps[3].PermissionLevel);
        Assert.Equal(PlanPermissionLevels.B, plan.Steps[5].PermissionLevel);
        Assert.Equal(".", FsTest.Str(plan.Steps[0].Parameters, "path"));

        // Кроки не виконуються автоматично: після планування жодного запиту й жодного архіву.
        // Перший крок готовий до ручного запуску (READY), решта очікують на залежності (PENDING).
        Assert.Empty(broker.ListPendingApprovals());
        Assert.False(File.Exists(Path.Combine(root, "docs.zip")));
        Assert.Equal(PlanStepStatuses.Ready, plan.Steps[0].Status);
        Assert.All(plan.Steps.Skip(1), s => Assert.Equal(PlanStepStatuses.Pending, s.Status));

        // Залежності: крок 4 не можна виконати до кроків 1–3.
        var dep = await Assert.ThrowsAsync<NomadException>(() => planner.ExecuteStepAsync(plan.Id, "4"));
        Assert.Equal(NomadErrorCodes.PlanDependencyNotCompleted, dep.Error.Code);

        // Крок 1 (filesystem.tree, рівень A) виконується вручну й завершується фактичним результатом.
        var step1 = await planner.ExecuteStepAsync(plan.Id, "1");
        Assert.True(step1.Executed, step1.Message);
        Assert.False(step1.WaitingApproval);
        Assert.Equal(PlanStepStatuses.Completed, step1.Step!.Status);
        Assert.False(string.IsNullOrWhiteSpace(step1.Step.ActualResult));

        // Кроки 2–3 (рівень A) — також успішно.
        var step2 = await planner.ExecuteStepAsync(plan.Id, "2");
        Assert.Equal(PlanStepStatuses.Completed, step2.Step!.Status);
        var step3 = await planner.ExecuteStepAsync(plan.Id, "3");
        Assert.Equal(PlanStepStatuses.Completed, step3.Step!.Status);

        // Крок 4 (archive.create, рівень B): спершу задаємо параметри, потім виконання → WAITING_APPROVAL.
        planner.UpdateStep(plan.Id, "4", new TaskPlanStepInput
        {
            Parameters = new JsonObject { ["source"] = "docs", ["destination"] = "docs.zip" }
        });
        var step4 = await planner.ExecuteStepAsync(plan.Id, "4");
        Assert.False(step4.Executed);
        Assert.True(step4.WaitingApproval);
        Assert.Equal(PlanStepStatuses.Waiting, step4.Step!.Status);
        Assert.False(File.Exists(Path.Combine(root, "docs.zip")));
        var pending = Assert.Single(broker.ListPendingApprovals());
        Assert.Equal("archive.create", pending.ToolId);
        Assert.Equal(ToolRequestSources.TaskPlanner, pending.Source);
        Assert.Equal(plan.Id, pending.PlanId);
        Assert.Equal(step4.Step.Id, pending.StepId);

        // Підтвердження користувача виконує запит Tool Broker; архів створюється.
        var approved = await broker.ApproveAsync(pending.RequestId, "user");
        Assert.True(approved.Success, approved.Message);
        Assert.True(File.Exists(Path.Combine(root, "docs.zip")));
        Assert.Empty(broker.ListPendingApprovals());
    }

    // ==================== §15: інтеграція CLI (/tools ...) та API ====================

    private sealed class ApiHost : IAsyncDisposable
    {
        public TestWorkspace Ws { get; }
        public NomadApplication App { get; }
        public NomadApiHost Api { get; }
        public HttpClient Http { get; }

        private ApiHost(TestWorkspace ws, NomadApplication app, NomadApiHost api)
        {
            Ws = ws;
            App = app;
            Api = api;
            Http = new HttpClient { BaseAddress = new Uri(api.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(30) };
            Http.DefaultRequestHeaders.Add("X-Nomad-Token", app.Config.Api.AuthToken);
        }

        public static async Task<ApiHost> StartAsync(string label)
        {
            var ws = new TestWorkspace(label);
            ws.WriteBaseConfig(port: TestWorkspace.FreePort());
            ws.CopyWebUi();
            var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
            var api = await NomadApiHost.StartAsync(app);
            return new ApiHost(ws, app, api);
        }

        public async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{method} {path} -> {(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text);
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Api.DisposeAsync();
            App.Dispose();
            Ws.Dispose();
        }
    }

    [Fact]
    public async Task CliAndApi_ArchiveAndFilesystemTools_EndToEnd_WithApprovalRejectAndHistory()
    {
        await using var h = await ApiHost.StartAsync("adv01f-api");
        // Текст команд /tools локалізується за мовою відповіді; фіксуємо uk, щоб перевіряти українські підписи
        // (аргументи /tools run латиницею інакше визначаються як англійська).
        using (await h.SendAsync(HttpMethod.Put, "/api/settings", new { responseLanguage = "uk" })) { }
        var wsRoot = h.App.ToolBroker!.Workspace.Root;
        Directory.CreateDirectory(Path.Combine(wsRoot, "docs"));
        File.WriteAllText(Path.Combine(wsRoot, "docs", "a.pdf"), "%PDF-1.4 test");
        File.WriteAllText(Path.Combine(wsRoot, "docs", "b.txt"), "text");

        // API: рівень A — filesystem.search
        using (var search = await h.SendAsync(HttpMethod.Post, "/api/tools/filesystem.search/execute",
                   new { parameters = new { path = "docs", extension = "pdf" } }))
        {
            var r = search.RootElement;
            Assert.True(r.GetProperty("success").GetBoolean());
            Assert.Equal("A", r.GetProperty("riskLevel").GetString());
            Assert.Equal(ToolRequestSources.Api, r.GetProperty("source").GetString());
            var items = r.GetProperty("data").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("path").GetString()).ToList();
            Assert.Contains("docs/a.pdf", items);
            Assert.DoesNotContain("docs/b.txt", items);
        }

        // API: рівень B — archive.create → WAITING_APPROVAL → підтвердження через /api/tool-requests
        string createId;
        using (var create = await h.SendAsync(HttpMethod.Post, "/api/tools/archive.create/execute",
                   new { parameters = new { source = "docs", destination = "docs.zip" } }))
        {
            var r = create.RootElement;
            Assert.Equal(ToolExecutionStatuses.WaitingApproval, r.GetProperty("status").GetString());
            Assert.True(r.GetProperty("approvalRequired").GetBoolean());
            createId = r.GetProperty("requestId").GetString()!;
            Assert.Equal("archive.create", r.GetProperty("approval").GetProperty("toolId").GetString());
            Assert.Equal("B", r.GetProperty("approval").GetProperty("riskLevel").GetString());
        }
        Assert.False(File.Exists(Path.Combine(wsRoot, "docs.zip")));

        using (var approve = await h.SendAsync(HttpMethod.Post, $"/api/tool-requests/{createId}/approve", new { note = "api ok" }))
        {
            Assert.True(approve.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(ToolExecutionStatuses.Succeeded, approve.RootElement.GetProperty("status").GetString());
        }
        Assert.True(File.Exists(Path.Combine(wsRoot, "docs.zip")));

        // API: archive.list — рівень A
        using (var list = await h.SendAsync(HttpMethod.Post, "/api/tools/archive.list/execute",
                   new { parameters = new { source = "docs.zip" } }))
        {
            var r = list.RootElement;
            Assert.True(r.GetProperty("success").GetBoolean());
            Assert.Equal("A", r.GetProperty("riskLevel").GetString());
            var entries = r.GetProperty("data").GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("name").GetString()).ToList();
            Assert.Contains(entries, n => n is not null && n.EndsWith("a.pdf", StringComparison.Ordinal));
            Assert.Contains(entries, n => n is not null && n.EndsWith("b.txt", StringComparison.Ordinal));
        }

        // CLI: /tools run archive.list (рівень A) через спільний ChatService/API
        using (var run = await h.SendAsync(HttpMethod.Post, "/api/messages", new { text = "/tools run archive.list source=docs.zip", language = "uk" }))
        {
            var c = run.RootElement.GetProperty("command");
            Assert.Equal("tool_run", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            var tool = c.GetProperty("tool");
            Assert.True(tool.GetProperty("success").GetBoolean());
            Assert.Equal("archive.list", tool.GetProperty("toolId").GetString());
            Assert.Equal(ToolRequestSources.Cli, tool.GetProperty("source").GetString());
            Assert.Equal(ToolExecutionStatuses.Succeeded, tool.GetProperty("status").GetString());
        }

        // CLI: /tools run filesystem.search (рівень A)
        using (var run = await h.SendAsync(HttpMethod.Post, "/api/messages", new { text = "/tools run filesystem.search path=docs extension=pdf", language = "uk" }))
        {
            var c = run.RootElement.GetProperty("command");
            Assert.Equal("tool_run", c.GetProperty("action").GetString());
            Assert.True(c.GetProperty("tool").GetProperty("success").GetBoolean());
            var items = c.GetProperty("tool").GetProperty("data").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("path").GetString()).ToList();
            Assert.Contains("docs/a.pdf", items);
        }

        // CLI: /tools run archive.create (рівень B) → /tools pending → /tools approve
        string cliId;
        using (var run = await h.SendAsync(HttpMethod.Post, "/api/messages", new { text = "/tools run archive.create source=docs destination=cli.zip", language = "uk" }))
        {
            var c = run.RootElement.GetProperty("command");
            Assert.Equal("tool_approval_required", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            cliId = c.GetProperty("tool").GetProperty("requestId").GetString()!;
            Assert.Contains("archive.create", c.GetProperty("text").GetString());
        }
        Assert.False(File.Exists(Path.Combine(wsRoot, "cli.zip")));
        using (var pending = await h.SendAsync(HttpMethod.Post, "/api/messages", new { text = "/tools pending", language = "uk" }))
        {
            Assert.Contains(pending.RootElement.GetProperty("command").GetProperty("toolRequests").EnumerateArray(),
                r => r.GetProperty("requestId").GetString() == cliId);
        }
        using (var approve = await h.SendAsync(HttpMethod.Post, "/api/messages", new { text = "/tools approve " + cliId, language = "uk" }))
        {
            var c = approve.RootElement.GetProperty("command");
            Assert.Equal("tool_approve", c.GetProperty("action").GetString());
            Assert.True(c.GetProperty("tool").GetProperty("success").GetBoolean());
        }
        Assert.True(File.Exists(Path.Combine(wsRoot, "cli.zip")));

        // CLI: /tools reject — відхилений запит нічого не створює
        string rejId;
        using (var run = await h.SendAsync(HttpMethod.Post, "/api/messages", new { text = "/tools run filesystem.mkdir path=cli-rejected", language = "uk" }))
            rejId = run.RootElement.GetProperty("command").GetProperty("tool").GetProperty("requestId").GetString()!;
        using (var reject = await h.SendAsync(HttpMethod.Post, "/api/messages", new { text = "/tools reject " + rejId, language = "uk" }))
        {
            var c = reject.RootElement.GetProperty("command");
            Assert.Equal("tool_reject", c.GetProperty("action").GetString());
            Assert.Equal("REJECTED", c.GetProperty("tool").GetProperty("status").GetString());
        }
        Assert.False(Directory.Exists(Path.Combine(wsRoot, "cli-rejected")));

        // CLI: /tools info archive.extract — опис інструмента з рівнем ризику B
        using (var info = await h.SendAsync(HttpMethod.Post, "/api/messages", new { text = "/tools info archive.extract", language = "uk" }))
        {
            var c = info.RootElement.GetProperty("command");
            Assert.Equal("tool_info", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            Assert.Equal("archive.extract", c.GetProperty("toolInfo").GetProperty("toolId").GetString());
            var text = c.GetProperty("text").GetString()!;
            Assert.Contains("archive.extract", text);
            Assert.Contains("Рівень ризику: B", text);
        }

        // CLI: /tools history — журнал виконань містить archive.create
        using (var hist = await h.SendAsync(HttpMethod.Post, "/api/messages", new { text = "/tools history", language = "uk" }))
        {
            var c = hist.RootElement.GetProperty("command");
            Assert.Equal("tools_history", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            Assert.Contains("archive.create", c.GetProperty("text").GetString());
        }

        // API: історія Tool Broker містить події archive.create
        using (var hist = await h.SendAsync(HttpMethod.Get, "/api/tools/history?tool=archive.create"))
        {
            var events = hist.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("event").GetString()).ToList();
            Assert.Contains(ToolEvents.ApprovalRequested, events);
            Assert.Contains(ToolEvents.ExecutionSucceeded, events);
        }
    }
}
