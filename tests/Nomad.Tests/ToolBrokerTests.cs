using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Tools;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;

namespace Nomad.Tests;

/// <summary>
/// ADVANCED-01E: Tool Broker Foundation.
/// Перевірки: реєстр і каталог категорій, валідація параметрів, детермінована політика A/B/C/DENY,
/// підтвердження рівня B (прив'язка до ToolId+RequestId+параметрів, TTL, відхилення, скасування),
/// робоча область файлових інструментів, тайм-аут/скасування, журналювання, API/CLI/WEB,
/// міграція схеми v8 і відсутність обов'язкових зовнішніх залежностей.
/// </summary>
public sealed class ToolBrokerTests
{
    private sealed class Host : IAsyncDisposable
    {
        public TestWorkspace Ws { get; }
        public NomadApplication App { get; }
        public NomadApiHost Api { get; }
        public HttpClient Http { get; }

        private Host(TestWorkspace ws, NomadApplication app, NomadApiHost api)
        {
            Ws = ws;
            App = app;
            Api = api;
            Http = new HttpClient { BaseAddress = new Uri(api.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(20) };
            Http.DefaultRequestHeaders.Add("X-Nomad-Token", app.Config.Api.AuthToken);
        }

        public static async Task<Host> StartAsync(string label)
        {
            var ws = new TestWorkspace(label);
            ws.WriteBaseConfig(port: TestWorkspace.FreePort());
            ws.CopyWebUi();
            var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
            var api = await NomadApiHost.StartAsync(app);
            return new Host(ws, app, api);
        }

        public async Task<JsonDocument> GetOkAsync(string path)
        {
            var response = await Http.GetAsync(path);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"GET {path} -> {(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text);
        }

        public async Task<JsonDocument> PostOkAsync(string path, object body)
        {
            var response = await Http.PostAsync(path, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"POST {path} -> {(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text);
        }

        public async Task<(HttpStatusCode Status, JsonDocument Body)> SendAnyAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            var response = await Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, JsonDocument.Parse(text));
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Api.DisposeAsync();
            App.Dispose();
            Ws.Dispose();
        }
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
        public ToolRequest? LastRequest { get; private set; }

        public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            return Handler is not null
                ? Handler(request, context, cancellationToken)
                : Task.FromResult(ToolExecutionOutcome.Ok(new JsonObject { ["echo"] = "ok" }, "fake ok"));
        }
    }

    private static NomadApplication NewApp(TestWorkspace ws)
    {
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        return NomadApplication.Create(ws.Root, applyCpuLimit: false);
    }

    private static ToolRequestInput Input(string toolId, JsonObject? parameters = null, string source = ToolRequestSources.Api) =>
        new() { ToolId = toolId, Parameters = parameters, Source = source, UserContext = "test" };

    // ==================== 1. реєстр, категорії, провайдери, статус ====================

    [Fact]
    public void Registry_BuiltInTools_CategoriesAndStatus_AreComplete_AndSafeByDefault()
    {
        using var ws = new TestWorkspace("tb-reg");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;

        // ADVANCED-01F: 11 інструментів 01E + 14 файлових + 7 архівних = 32 вбудованих.
        Assert.Equal(37, broker.Registry.Count);
        var ids = broker.Registry.RegisteredIds;
        foreach (var id in new[]
                 {
                     "system.info", "system.resources", "system.time", "nomad.info", "tools.list", "tools.describe",
                     "tools.capabilities", "filesystem.info", "filesystem.list", "filesystem.read_text", "filesystem.write_text",
                     "filesystem.exists", "filesystem.stat", "filesystem.tree", "filesystem.search", "filesystem.hash",
                     "filesystem.mkdir", "filesystem.copy", "filesystem.move", "filesystem.rename", "filesystem.trash",
                     "filesystem.restore", "filesystem.compare", "filesystem.duplicates",
                     "archive.capabilities", "archive.info", "archive.list", "archive.test", "archive.create",
                     "archive.extract", "archive.extract_selected"
                 })
            Assert.Contains(id, ids);

        // Кожен опис містить обов'язкові поля та безпечні значення за замовчуванням.
        foreach (var d in broker.Registry.List())
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Name));
            Assert.False(string.IsNullOrWhiteSpace(d.Description));
            Assert.Equal(ToolProviders.BuiltIn, d.ProviderId);
            Assert.True(ToolRiskLevels.IsKnown(d.RiskLevel));
            Assert.Contains(d.RiskLevel, new[] { ToolRiskLevels.A, ToolRiskLevels.B }); // рівень C у вбудованих відсутній
            Assert.True(d.SupportsCpu);
            Assert.Equal(ToolExecutionModes.OneShot, d.ExecutionMode);
            Assert.Empty(d.SensitiveResources);
            Assert.Empty(d.RequiredModels);
            Assert.False(d.RequiresPhysicalDevice);
            Assert.Contains(ToolDataTypes.Json, d.InputDataTypes);
            Assert.Contains(ToolDataTypes.Json, d.OutputDataTypes);
        }
        Assert.Equal(ToolRiskLevels.A, broker.Registry.Get("system.info")!.Descriptor.RiskLevel);
        Assert.Equal(ToolRiskLevels.B, broker.Registry.Get("filesystem.write_text")!.Descriptor.RiskLevel);
        Assert.Equal(PermissionScopes.UserConfirmation, broker.Registry.Get("filesystem.write_text")!.Descriptor.Permission);
        Assert.True(broker.Registry.Get("filesystem.write_text")!.Descriptor.RequiresApproval);

        // Каталог категорій: базові + майбутні категорії сприйняття.
        var cats = broker.Registry.Categories;
        Assert.Equal(ToolCategories.BuiltIn.Length, cats.Count);
        foreach (var c in new[]
                 {
                     ToolCategories.System, ToolCategories.Filesystem, ToolCategories.Audio, ToolCategories.Speech,
                     ToolCategories.Camera, ToolCategories.Vision, ToolCategories.Video, ToolCategories.Perception,
                     ToolCategories.Media, ToolCategories.MachineLearning, ToolCategories.Device
                 })
        {
            Assert.True(cats.IsKnown(c), $"категорія {c} має бути в каталозі");
            Assert.NotNull(cats.Get(c));
            Assert.True(cats.Get(c)!.BuiltIn);
        }
        // Реєстрація нової категорії розширює каталог без зміни коду брокера; повторна/некоректна — відхиляється.
        Assert.True(broker.Registry.RegisterCategory("TestCategory", "Тестова категорія"));
        Assert.True(cats.IsKnown("testcategory"));
        Assert.False(broker.Registry.RegisterCategory("TestCategory", "дубль"));
        Assert.False(broker.Registry.RegisterCategory("1bad name", "некоректна"));
        Assert.False(broker.Registry.RegisterCategory("", "порожня"));
        Assert.False(broker.Registry.RegisterCategory(new string('a', 41), "задовга"));

        // Провайдери: вбудований завжди присутній і доступний; зовнішніх залежностей не оголошено.
        var providers = broker.ListProviders();
        Assert.Single(providers);
        Assert.Equal(ToolProviders.BuiltIn, providers[0].ProviderId);
        Assert.Equal(ToolProviderStatuses.Available, providers[0].Status);
        Assert.True(providers[0].IsBuiltIn);
        Assert.True(providers[0].CpuOnly);
        Assert.Empty(providers[0].ExternalDependencies);

        // Статус: жодних небезпечних режимів; можливості обчислені з фактичного стану.
        var status = broker.GetStatus();
        Assert.Equal("READY", status.Status);
        Assert.True(status.Enabled);
        Assert.Equal(37, status.ToolsRegistered);
        Assert.Equal(37, status.ToolsEnabled);
        Assert.False(status.AllowShell);
        Assert.False(status.AllowExternalExecutables);
        Assert.False(status.AllowNetwork);
        Assert.False(status.AllowPerception);
        Assert.True(status.RequireApprovalForWrites);
        Assert.Equal(1, status.ProvidersRegistered);
        Assert.Equal(ToolCapabilityCatalog.All.Count, status.CapabilitiesTotal);
        Assert.True(status.CapabilitiesAvailable >= 4); // tools.read, system.read, filesystem.read, filesystem.write
        // Статус PLANNED отримують усі оголошені, але не реалізовані можливості (зокрема прапорці Planned).
        Assert.True(status.CapabilitiesPlanned >= ToolCapabilityCatalog.PlannedCount);
        Assert.Equal(status.CapabilitiesTotal - status.CapabilitiesAvailable - status.CapabilitiesBlocked, status.CapabilitiesPlanned);
        Assert.Equal(cats.Names, status.Categories);
    }

    // ==================== 2. рівень A: автоматичне виконання, журнал, історія ====================

    [Fact]
    public async Task RiskA_BuiltInTools_ExecuteAutomatically_AndAreAudited()
    {
        using var ws = new TestWorkspace("tb-a");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;
        Directory.CreateDirectory(broker.Workspace.Root); // порожня робоча область створюється за потреби

        var info = await broker.ExecuteAsync(Input("system.info"));
        Assert.Equal(ToolExecutionStatuses.Succeeded, info.Status);
        Assert.True(info.Success);
        Assert.Equal(ToolRiskLevels.A, info.RiskLevel);
        Assert.False(info.ApprovalRequired);
        Assert.Equal(ToolApprovalStatuses.NotRequired, info.ApprovalStatus);
        Assert.NotNull(info.Data);

        foreach (var (toolId, parameters) in new (string, JsonObject?)[]
                 {
                     ("system.time", null),
                     ("system.resources", null),
                     ("nomad.info", null),
                     ("tools.list", new JsonObject { ["category"] = ToolCategories.System }),
                     ("tools.describe", new JsonObject { ["toolId"] = "filesystem.write_text" }),
                     ("tools.capabilities", new JsonObject { ["namespace"] = "audio" }),
                     ("filesystem.info", new JsonObject { ["path"] = "." }),
                     ("filesystem.list", new JsonObject())
                 })
        {
            var r = await broker.ExecuteAsync(Input(toolId, parameters));
            Assert.True(r.Success, $"{toolId}: {r.Message} [{r.ErrorCode}]");
            Assert.Equal(ToolExecutionStatuses.Succeeded, r.Status);
            Assert.Equal(ToolRiskLevels.A, r.RiskLevel);
        }

        // tools.describe повертає розширені поля опису (доповнення Perception Readiness).
        var describe = await broker.ExecuteAsync(Input("tools.describe", new JsonObject { ["toolId"] = "filesystem.write_text" }));
        var described = describe.Data as JsonObject;
        Assert.NotNull(described);
        Assert.Equal(ToolProviders.BuiltIn, described!["providerId"]!.GetValue<string>());
        Assert.Equal(ToolExecutionModes.OneShot, described["executionMode"]!.GetValue<string>());
        Assert.True(described["supportsCpu"]!.GetValue<bool>());
        Assert.Equal(ToolRiskLevels.B, described["riskLevel"]!.GetValue<string>());

        // tools.capabilities: заплановані можливості ніколи не AVAILABLE.
        var caps = await broker.ExecuteAsync(Input("tools.capabilities", new JsonObject { ["namespace"] = "audio" }));
        Assert.True(caps.Success);
        var capArray = caps.Data?["capabilities"] as JsonArray;
        Assert.NotNull(capArray);
        Assert.NotEmpty(capArray!);
        foreach (var node in capArray!)
        {
            var c = (JsonObject)node!;
            Assert.Equal("audio", c["namespace"]!.GetValue<string>());
            Assert.Equal(ToolCapabilityStatuses.Planned, c["status"]!.GetValue<string>());
            Assert.False(c["available"]!.GetValue<bool>());
            Assert.False(c["blocked"]!.GetValue<bool>());
        }

        // Записи збережено в SQLite, журнал містить події створення й успішного виконання.
        var record = broker.GetRequest(info.RequestId);
        Assert.NotNull(record);
        Assert.Equal("system.info", record!.ToolId);
        Assert.Equal(ToolExecutionStatuses.Succeeded, record.Status);
        Assert.True(record.Success);
        Assert.Equal(0, record.PartialChanges ? 1 : 0);
        Assert.Contains(record.Status, new[] { ToolExecutionStatuses.Succeeded });

        var history = broker.GetHistory(toolId: "system.info");
        Assert.Contains(history, e => e.Event == ToolEvents.RequestCreated && e.RequestId == info.RequestId);
        Assert.Contains(history, e => e.Event == ToolEvents.ExecutionSucceeded && e.RequestId == info.RequestId);
        Assert.Contains(history, e => e.Event == ToolEvents.ExecutionStarted && e.RequestId == info.RequestId);

        var all = broker.ListRequests(toolId: "system.info");
        Assert.Contains(all, r => r.RequestId == info.RequestId);
        Assert.True(broker.GetStatus().RequestsSucceeded >= 1);
        Assert.True(broker.GetStatus().HistoryEntries >= 2);
    }

    // ==================== 3. невідомий інструмент, схема параметрів, вимкнення ====================

    [Fact]
    public async Task UnknownTool_InvalidParameters_DisabledTool_AreRejected_WithStandardCodes()
    {
        using var ws = new TestWorkspace("tb-val");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;

        var unknown = await broker.ExecuteAsync(Input("no.such.tool"));
        Assert.Equal(ToolExecutionStatuses.Failed, unknown.Status);
        Assert.False(unknown.Success);
        Assert.Equal(ToolErrorCodes.ToolNotFound, unknown.ErrorCode);
        Assert.Equal(NomadErrorCodes.ToolNotFound, ToolErrorCodes.ToNomadCode(unknown.ErrorCode));

        // Відсутній обов'язковий параметр.
        var missing = await broker.ExecuteAsync(Input("filesystem.read_text", new JsonObject()));
        Assert.Equal(ToolExecutionStatuses.Failed, missing.Status);
        Assert.Equal(ToolErrorCodes.InvalidParameters, missing.ErrorCode);

        // Тип/межі параметрів.
        var badType = await broker.ExecuteAsync(Input("filesystem.list", new JsonObject { ["limit"] = "багато" }));
        Assert.Equal(ToolExecutionStatuses.Failed, badType.Status);
        Assert.Equal(ToolErrorCodes.InvalidParameters, badType.ErrorCode);
        var outOfRange = await broker.ExecuteAsync(Input("filesystem.list", new JsonObject { ["limit"] = 99999 }));
        Assert.Equal(ToolExecutionStatuses.Failed, outOfRange.Status);
        Assert.Equal(ToolErrorCodes.InvalidParameters, outOfRange.ErrorCode);

        // Невідомий інструмент у tools.describe — помилка валідації інструмента, не виняток.
        var badDescribe = await broker.ExecuteAsync(Input("tools.describe", new JsonObject { ["toolId"] = "no.such.tool" }));
        Assert.Equal(ToolExecutionStatuses.Failed, badDescribe.Status);
        Assert.False(badDescribe.Success);

        // Вимкнений інструмент → DENIED TOOL_DISABLED, повторне ввімкнення повертає доступність.
        Assert.True(broker.Registry.Disable("system.time"));
        Assert.False(broker.Registry.IsEnabled("system.time"));
        Assert.Equal(ToolAvailability.Disabled, broker.Registry.GetAvailability("system.time"));
        var disabled = await broker.ExecuteAsync(Input("system.time"));
        Assert.Equal(ToolExecutionStatuses.Denied, disabled.Status);
        Assert.Equal(ToolErrorCodes.ToolDisabled, disabled.ErrorCode);

        Assert.True(broker.Registry.Enable("system.time"));
        Assert.Equal(ToolAvailability.Available, broker.Registry.GetAvailability("system.time"));
        var enabled = await broker.ExecuteAsync(Input("system.time"));
        Assert.True(enabled.Success);

        // Вибірка за фільтром враховує вимкнення; журнал фіксує події валідації/відмови.
        broker.Registry.Disable("system.resources");
        Assert.DoesNotContain(broker.Registry.List(new ToolFilter { Enabled = true }), d => d.ToolId == "system.resources");
        Assert.Contains(broker.Registry.List(new ToolFilter { Availability = ToolAvailability.Disabled }), d => d.ToolId == "system.resources");
        Assert.Contains(broker.GetHistory(), e => e.Event == ToolEvents.ValidationFailed && e.ErrorCode == ToolErrorCodes.InvalidParameters);
        Assert.Contains(broker.GetHistory(), e => e.Event == ToolEvents.ExecutionSucceeded && e.ToolId == "system.time");
    }

    [Fact]
    public async Task DisabledTool_State_PersistsAcrossRestart()
    {
        using var ws = new TestWorkspace("tb-persist");
        string toolId;
        using (var app = NewApp(ws))
        {
            app.ToolBroker!.Registry.Disable("nomad.info");
            toolId = app.ToolBroker.Registry.RegisteredIds.First();
        }
        Assert.False(string.IsNullOrEmpty(toolId));

        using (var app2 = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            var broker = app2.ToolBroker!;
            Assert.False(broker.Registry.IsEnabled("nomad.info"));
            Assert.Equal(ToolAvailability.Disabled, broker.Registry.GetAvailability("nomad.info"));
            var r = await broker.ExecuteAsync(Input("nomad.info"));
            Assert.Equal(ToolExecutionStatuses.Denied, r.Status);
            Assert.Equal(ToolErrorCodes.ToolDisabled, r.ErrorCode);
            // Інші інструменти не зачеплені.
            Assert.True((await broker.ExecuteAsync(Input("system.info"))).Success);
        }
    }

    // ==================== 4. рівень B: підтвердження, файли, робоча область ====================

    [Fact]
    public async Task LevelB_WriteFile_RequiresApproval_ThenExecutes_OnlyInsideWorkspace()
    {
        using var ws = new TestWorkspace("tb-write");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;
        var workspace = broker.Workspace.Root;
        var target = Path.Combine(workspace, "notes", "hello.txt");

        var waiting = await broker.ExecuteAsync(Input("filesystem.write_text", new JsonObject
        {
            ["path"] = "notes/hello.txt", ["content"] = "Привіт, NOMAD!"
        }));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, waiting.Status);
        Assert.False(waiting.Success);
        Assert.True(waiting.ApprovalRequired);
        Assert.Equal(ToolApprovalStatuses.Pending, waiting.ApprovalStatus);
        Assert.NotNull(waiting.Approval);
        Assert.Equal("filesystem.write_text", waiting.Approval!.ToolId);
        Assert.Equal(ToolRiskLevels.B, waiting.Approval.RiskLevel);
        Assert.Equal(PermissionScopes.UserConfirmation, waiting.Approval.RequiredPermission);
        Assert.Equal("notes/hello.txt", waiting.Approval.Target);
        Assert.True(waiting.Approval.ExpiresAt > DateTimeOffset.Now);
        Assert.False(File.Exists(target)); // до підтвердження файл не створюється
        Assert.Contains(broker.ListPendingApprovals(), r => r.RequestId == waiting.RequestId);

        // Повторне очікування: статус запису — WAITING_APPROVAL.
        var pendingRecord = broker.GetRequest(waiting.RequestId)!;
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, pendingRecord.Status);
        Assert.Equal(ToolApprovalStatuses.Pending, pendingRecord.ApprovalStatus);
        Assert.NotNull(pendingRecord.ApprovalId);

        // Підтвердження виконує рівно один раз; файл створюється з точним вмістом.
        var approved = await broker.ApproveAsync(waiting.RequestId, "підтверджено тестом");
        Assert.Equal(ToolExecutionStatuses.Succeeded, approved.Status);
        Assert.True(approved.Success);
        Assert.Equal(ToolApprovalStatuses.Approved, approved.ApprovalStatus);
        Assert.True(File.Exists(target));
        Assert.Equal("Привіт, NOMAD!", File.ReadAllText(target, Encoding.UTF8));
        Assert.DoesNotContain(broker.ListPendingApprovals(), r => r.RequestId == waiting.RequestId);

        // Повторне підтвердження/виконання того самого запиту заборонене.
        var again = await broker.ApproveAsync(waiting.RequestId, "ще раз");
        Assert.False(again.Success);
        Assert.Equal(ToolErrorCodes.ApprovalInvalid, again.ErrorCode);
        Assert.Equal(ToolExecutionStatuses.Succeeded, broker.GetRequest(waiting.RequestId)!.Status);

        // Рівень A: читання створеного файла, список і інформація про нього.
        var read = await broker.ExecuteAsync(Input("filesystem.read_text", new JsonObject { ["path"] = "notes/hello.txt" }));
        Assert.True(read.Success);
        Assert.Equal("Привіт, NOMAD!", read.Data!["content"]!.GetValue<string>());
        Assert.Equal("notes/hello.txt", read.Data!["path"]!.GetValue<string>());
        var list = await broker.ExecuteAsync(Input("filesystem.list", new JsonObject { ["path"] = "notes" }));
        Assert.True(list.Success);
        Assert.Contains("hello.txt", list.Data!.ToJsonString());
        var finfo = await broker.ExecuteAsync(Input("filesystem.info", new JsonObject { ["path"] = "notes/hello.txt" }));
        Assert.True(finfo.Success);
        Assert.Equal("file", finfo.Data!["type"]!.GetValue<string>());

        // Існуючий файл без overwrite=true → відмова до підтвердження.
        var exists = await broker.ExecuteAsync(Input("filesystem.write_text", new JsonObject
        {
            ["path"] = "notes/hello.txt", ["content"] = "інший вміст"
        }));
        Assert.Equal(ToolExecutionStatuses.Denied, exists.Status);
        Assert.Equal(ToolErrorCodes.FileAlreadyExists, exists.ErrorCode);
        Assert.Equal("Привіт, NOMAD!", File.ReadAllText(target, Encoding.UTF8));

        // overwrite=true → нове підтвердження і перезапис.
        var overwriteReq = await broker.ExecuteAsync(Input("filesystem.write_text", new JsonObject
        {
            ["path"] = "notes/hello.txt", ["content"] = "Оновлено", ["overwrite"] = true
        }));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, overwriteReq.Status);
        var overwritten = await broker.ApproveAsync(overwriteReq.RequestId);
        Assert.True(overwritten.Success);
        Assert.Equal("Оновлено", File.ReadAllText(target, Encoding.UTF8));

        // Жодного файлу поза workspace/tools не створено.
        var outside = Path.Combine(ws.Root, "notes", "hello.txt");
        Assert.False(File.Exists(outside));
    }

    [Fact]
    public async Task Filesystem_Traversal_AndAbsoluteOutsidePath_AreDenied_BeforeApproval()
    {
        using var ws = new TestWorkspace("tb-path");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;
        var secret = Path.Combine(ws.Root, "secret.txt");
        File.WriteAllText(secret, "TOP SECRET");
        var workspace = broker.Workspace.Root;
        Directory.CreateDirectory(workspace);

        foreach (var path in new[] { "../secret.txt", "..\\secret.txt", "notes/../../secret.txt", secret, Path.Combine(workspace, "..", "secret.txt"), "/etc/passwd" })
        {
            var read = await broker.ExecuteAsync(Input("filesystem.read_text", new JsonObject { ["path"] = path }));
            Assert.False(read.Success, $"read_text '{path}' не має бути дозволеним");
            Assert.Equal(ToolExecutionStatuses.Denied, read.Status);
            Assert.Equal(ToolErrorCodes.PathNotAllowed, read.ErrorCode);
            Assert.DoesNotContain("TOP SECRET", read.Data?.ToJsonString() ?? "");
            Assert.DoesNotContain("TOP SECRET", read.Message);

            var write = await broker.ExecuteAsync(Input("filesystem.write_text", new JsonObject { ["path"] = path, ["content"] = "x" }));
            Assert.False(write.Success, $"write_text '{path}' не має бути дозволеним");
            Assert.Equal(ToolExecutionStatuses.Denied, write.Status);
            Assert.Equal(ToolErrorCodes.PathNotAllowed, write.ErrorCode);
            Assert.False(write.ApprovalRequired);
            Assert.Null(write.ApprovalId);
        }
        Assert.Empty(broker.ListPendingApprovals());
        Assert.Equal("TOP SECRET", File.ReadAllText(secret));
        Assert.False(File.Exists(Path.Combine(ws.Root, "..", "secret.txt")));

        // Порожній шлях, корінь робочої області, нетекстове розширення, відсутній файл.
        var emptyPath = await broker.ExecuteAsync(Input("filesystem.read_text", new JsonObject { ["path"] = "" }));
        Assert.Equal(ToolExecutionStatuses.Denied, emptyPath.Status);
        var rootWrite = await broker.ExecuteAsync(Input("filesystem.write_text", new JsonObject { ["path"] = ".", ["content"] = "x" }));
        Assert.Equal(ToolExecutionStatuses.Denied, rootWrite.Status);
        var missing = await broker.ExecuteAsync(Input("filesystem.read_text", new JsonObject { ["path"] = "nope.txt" }));
        Assert.Equal(ToolExecutionStatuses.Failed, missing.Status);
        Assert.Equal(ToolErrorCodes.FileNotFound, missing.ErrorCode);
        File.WriteAllText(Path.Combine(workspace, "binary.exe"), "MZ");
        var wrongExt = await broker.ExecuteAsync(Input("filesystem.read_text", new JsonObject { ["path"] = "binary.exe" }));
        Assert.Equal(ToolExecutionStatuses.Failed, wrongExt.Status);
        Assert.Equal(ToolErrorCodes.ValidationFailed, wrongExt.ErrorCode);
    }

    // ==================== 5. відхилення, скасування, зміна параметрів, TTL ====================

    [Fact]
    public async Task LevelB_Reject_Cancel_ChangedParameters_AndDoubleApprove_AreHandled()
    {
        using var ws = new TestWorkspace("tb-approval");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;
        var workspace = broker.Workspace.Root;

        // Відхилення: файл не створюється, статус REJECTED.
        var req1 = await broker.ExecuteAsync(Input("filesystem.write_text", new JsonObject { ["path"] = "reject.txt", ["content"] = "1" }));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, req1.Status);
        var rejected = await broker.RejectAsync(req1.RequestId, "не потрібно");
        Assert.Equal(ToolExecutionStatuses.Rejected, rejected.Status);
        Assert.False(rejected.Success);
        Assert.Equal(ToolErrorCodes.ApprovalRejected, rejected.ErrorCode);
        Assert.Equal(ToolApprovalStatuses.Rejected, rejected.ApprovalStatus);
        Assert.False(File.Exists(Path.Combine(workspace, "reject.txt")));
        var approveAfterReject = await broker.ApproveAsync(req1.RequestId);
        Assert.False(approveAfterReject.Success);
        Assert.Equal(ToolErrorCodes.ApprovalInvalid, approveAfterReject.ErrorCode);

        // Скасування очікуваного запиту: статус CANCELLED.
        var req2 = await broker.ExecuteAsync(Input("filesystem.write_text", new JsonObject { ["path"] = "cancel.txt", ["content"] = "2" }));
        var cancelled = await broker.CancelAsync(req2.RequestId);
        Assert.Equal(ToolExecutionStatuses.Cancelled, cancelled.Status);
        Assert.Equal(ToolErrorCodes.ExecutionCancelled, cancelled.ErrorCode);
        Assert.Equal(ToolApprovalStatuses.Cancelled, cancelled.ApprovalStatus);
        Assert.False(File.Exists(Path.Combine(workspace, "cancel.txt")));
        Assert.False((await broker.ApproveAsync(req2.RequestId)).Success);

        // Зміна параметрів після підтвердження → підтвердження недійсне, нічого не виконується.
        var req3 = await broker.ExecuteAsync(Input("filesystem.write_text", new JsonObject { ["path"] = "changed.txt", ["content"] = "original" }));
        var tampered = await broker.ApproveAsync(req3.RequestId, "спроба змінити", new JsonObject
        {
            ["path"] = "changed.txt", ["content"] = "tampered"
        });
        Assert.False(tampered.Success);
        Assert.Equal(ToolErrorCodes.ApprovalInvalid, tampered.ErrorCode);
        Assert.False(File.Exists(Path.Combine(workspace, "changed.txt")));
        Assert.NotEqual(ToolExecutionStatuses.WaitingApproval, broker.GetRequest(req3.RequestId)!.Status);

        // Невідомий requestId → NOMAD_TOOL_REQUEST_NOT_FOUND (виняток із кодом).
        var ex = await Assert.ThrowsAsync<NomadException>(() => broker.ApproveAsync("no-such-request"));
        Assert.Equal(NomadErrorCodes.ToolRequestNotFound, ex.Error.Code);
        Assert.Null(broker.GetRequest("no-such-request"));

        // Журнал: події підтвердження/відхилення/скасування зафіксовані.
        var history = broker.GetHistory();
        Assert.Contains(history, e => e.Event == ToolEvents.Rejected && e.RequestId == req1.RequestId);
        Assert.Contains(history, e => e.Event == ToolEvents.Cancelled && e.RequestId == req2.RequestId);
        Assert.Contains(history, e => e.Event == ToolEvents.ApprovalRequested && e.RequestId == req3.RequestId);
    }

    [Fact]
    public async Task Approval_Expires_AfterTtl_AndExpiredApproval_CannotExecute()
    {
        using var ws = new TestWorkspace("tb-expire");
        using var app = NewApp(ws);
        var now = DateTimeOffset.Now;
        using var broker = new ToolBrokerService(app.Database, app.Paths, app.Config, app.Logger,
            snapshot: null, clock: () => now);
        var workspace = broker.Workspace.Root;

        var waiting = await broker.ExecuteAsync(Input("filesystem.write_text", new JsonObject { ["path"] = "late.txt", ["content"] = "late" }));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, waiting.Status);
        Assert.NotNull(waiting.ApprovalExpiresAt);

        // Час вийшов: підтвердження прострочене, файл не створюється.
        now = now.AddSeconds(app.Config.ToolBroker.ApprovalTimeoutSeconds + 5);
        var expired = await broker.ApproveAsync(waiting.RequestId, "запізно");
        Assert.False(expired.Success);
        Assert.Equal(ToolErrorCodes.ApprovalExpired, expired.ErrorCode);
        Assert.False(File.Exists(Path.Combine(workspace, "late.txt")));
        Assert.Equal(ToolApprovalStatuses.Expired, broker.GetRequest(waiting.RequestId)!.ApprovalStatus);
        Assert.Contains(broker.GetHistory(), e => e.Event == ToolEvents.ApprovalExpired && e.RequestId == waiting.RequestId);
        Assert.Empty(broker.ListPendingApprovals());
    }

    // ==================== 6. політика: рівень C, категорії, фізичні пристрої, GPU, RAM ====================

    [Fact]
    public async Task Policy_Denies_LevelC_Shell_Network_Unavailable_Sensitive_AndNonOneShot_Tools()
    {
        using var ws = new TestWorkspace("tb-policy");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;

        // Рівень C: зареєстрований, але ніколи не виконується.
        var c = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.levelc", Name = "Level C", Category = ToolCategories.Utility,
                Capabilities = new[] { ToolCapabilities.ToolsRead }, RiskLevel = ToolRiskLevels.C,
                Permission = PermissionScopes.SeparatePermission
            }
        };
        broker.Registry.Register(c);
        Assert.Equal(ToolAvailability.Blocked, broker.Registry.GetAvailability("test.levelc"));
        var rc = await broker.ExecuteAsync(Input("test.levelc"));
        Assert.Equal(ToolExecutionStatuses.Denied, rc.Status);
        Assert.Equal(ToolErrorCodes.PermissionDenied, rc.ErrorCode);
        Assert.Equal(0, c.Calls);

        // Заборонені категорії/можливості: Shell, Network, Software/Process, GUI/IoT.
        var shell = new FakeTool
        {
            Descriptor = new() { ToolId = "test.shell", Name = "Shell", Category = ToolCategories.Shell, Capabilities = new[] { ToolCapabilities.ToolsRead } }
        };
        broker.Registry.Register(shell);
        var rshell = await broker.ExecuteAsync(Input("test.shell"));
        Assert.Equal(ToolExecutionStatuses.Denied, rshell.Status);
        Assert.Equal(ToolErrorCodes.PermissionDenied, rshell.ErrorCode);
        Assert.Equal(0, shell.Calls);

        var net = new FakeTool
        {
            Descriptor = new() { ToolId = "test.net", Name = "Net", Category = ToolCategories.Utility, Capabilities = new[] { "network.read" } }
        };
        broker.Registry.Register(net);
        var rnet = await broker.ExecuteAsync(Input("test.net"));
        Assert.Equal(ToolExecutionStatuses.Denied, rnet.Status);
        Assert.Equal(ToolErrorCodes.PermissionDenied, rnet.ErrorCode);
        Assert.Equal(0, net.Calls);

        var gui = new FakeTool
        {
            Descriptor = new() { ToolId = "test.gui", Name = "GUI", Category = ToolCategories.GUI, Capabilities = new[] { "gui.read" } }
        };
        broker.Registry.Register(gui);
        Assert.Equal(ToolExecutionStatuses.Denied, (await broker.ExecuteAsync(Input("test.gui"))).Status);
        Assert.Equal(0, gui.Calls);

        // Недоступний на хості інструмент → TOOL_UNAVAILABLE, виконання не викликається.
        var unavailable = new FakeTool
        {
            Available = false,
            Descriptor = new() { ToolId = "test.unavail", Name = "Unavailable", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead } }
        };
        broker.Registry.Register(unavailable);
        Assert.Equal(ToolAvailability.Unavailable, broker.Registry.GetAvailability("test.unavail"));
        var runavail = await broker.ExecuteAsync(Input("test.unavail"));
        Assert.Equal(ToolExecutionStatuses.Failed, runavail.Status);
        Assert.Equal(ToolErrorCodes.ToolUnavailable, runavail.ErrorCode);
        Assert.Equal(0, unavailable.Calls);

        // Чутливі ресурси, фізичний пристрій, GPU та не-ONESHOT режими блокуються політикою.
        var sensitive = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.mic", Name = "Mic", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead },
                SensitiveResources = new[] { ToolSensitiveResources.Microphone }
            }
        };
        broker.Registry.Register(sensitive);
        var rsens = await broker.ExecuteAsync(Input("test.mic"));
        Assert.Equal(ToolExecutionStatuses.Denied, rsens.Status);
        Assert.Equal(ToolErrorCodes.PermissionDenied, rsens.ErrorCode);
        Assert.Contains("microphone", rsens.Message);
        Assert.Equal(0, sensitive.Calls);

        var physical = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.device", Name = "Device", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead },
                RequiresPhysicalDevice = true
            }
        };
        broker.Registry.Register(physical);
        Assert.Equal(ToolExecutionStatuses.Denied, (await broker.ExecuteAsync(Input("test.device"))).Status);
        Assert.Equal(0, physical.Calls);

        var gpu = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.gpu", Name = "GPU", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead },
                SupportsCpu = false
            }
        };
        broker.Registry.Register(gpu);
        var rgpu = await broker.ExecuteAsync(Input("test.gpu"));
        Assert.Equal(ToolExecutionStatuses.Denied, rgpu.Status);
        Assert.Contains("CPU", rgpu.Message);
        Assert.Equal(0, gpu.Calls);

        var streaming = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.stream", Name = "Stream", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead },
                ExecutionMode = ToolExecutionModes.Streaming
            }
        };
        broker.Registry.Register(streaming);
        Assert.Equal(ToolExecutionStatuses.Denied, (await broker.ExecuteAsync(Input("test.stream"))).Status);
        Assert.Equal(0, streaming.Calls);

        // Власний дозволений інструмент (без чутливих ресурсів, ONESHOT, CPU) виконується.
        var ok = new FakeTool();
        broker.Registry.Register(ok);
        Assert.Equal(ToolAvailability.Available, broker.Registry.GetAvailability("test.echo"));
        var rok = await broker.ExecuteAsync(Input("test.echo"));
        Assert.True(rok.Success);
        Assert.Equal(1, ok.Calls);

        // Дубль і невідома категорія — помилки реєстрації.
        var dup = Assert.Throws<NomadException>(() => broker.Registry.Register(new FakeTool()));
        Assert.Equal(NomadErrorCodes.ToolDuplicate, dup.Error.Code);
        var badCat = Assert.Throws<NomadException>(() => broker.Registry.Register(new FakeTool
        {
            Descriptor = new() { ToolId = "test.badcat", Name = "Bad", Category = "NoSuchCategory", Capabilities = new[] { ToolCapabilities.ToolsRead } }
        }));
        Assert.Equal(NomadErrorCodes.ToolValidationFailed, badCat.Error.Code);
    }

    [Fact]
    public async Task ResourceEstimate_ExceedingAvailableRam_IsRejected_BeforeExecution()
    {
        using var ws = new TestWorkspace("tb-ram");
        using var app = NewApp(ws);
        using var broker = new ToolBrokerService(app.Database, app.Paths, app.Config, app.Logger,
            snapshot: () => new SystemSnapshot { TotalRamGb = 8, AvailableRamGb = 2 });
        var heavy = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.heavy", Name = "Heavy", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead },
                EstimatedRamMb = 5000
            }
        };
        broker.Registry.Register(heavy);
        var r = await broker.ExecuteAsync(Input("test.heavy"));
        Assert.Equal(ToolExecutionStatuses.Failed, r.Status);
        Assert.Equal(ToolErrorCodes.ResourceLimitExceeded, r.ErrorCode);
        Assert.Equal(0, heavy.Calls);

        var light = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.light", Name = "Light", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead },
                EstimatedRamMb = 100
            }
        };
        broker.Registry.Register(light);
        Assert.True((await broker.ExecuteAsync(Input("test.light"))).Success);
        Assert.Equal(1, light.Calls);
    }

    // ==================== 7. тайм-аут, скасування, паралельність ====================

    [Fact]
    public async Task Execution_Timeout_And_Cancellation_AreControlled()
    {
        using var ws = new TestWorkspace("tb-time");
        using var app = NewApp(ws);
        using var broker = new ToolBrokerService(app.Database, app.Paths, app.Config, app.Logger, snapshot: null, clock: null);

        var slow = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.timeout", Name = "Timeout", Category = ToolCategories.Utility,
                Capabilities = new[] { ToolCapabilities.ToolsRead }, TimeoutMs = 200
            },
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(5000, ct);
                return ToolExecutionOutcome.Ok(null, "never");
            }
        };
        broker.Registry.Register(slow);
        var timedOut = await broker.ExecuteAsync(Input("test.timeout"));
        Assert.Equal(ToolExecutionStatuses.TimedOut, timedOut.Status);
        Assert.False(timedOut.Success);
        Assert.Equal(ToolErrorCodes.ExecutionTimeout, timedOut.ErrorCode);
        Assert.Contains(broker.GetHistory(), e => e.Event == ToolEvents.ExecutionTimeout && e.RequestId == timedOut.RequestId);

        var longRunning = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.cancel", Name = "Cancel", Category = ToolCategories.Utility,
                Capabilities = new[] { ToolCapabilities.ToolsRead }, TimeoutMs = 10000
            },
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(10000, ct);
                return ToolExecutionOutcome.Ok(null, "never");
            }
        };
        broker.Registry.Register(longRunning);
        using var cts = new CancellationTokenSource();
        var running = broker.ExecuteAsync(Input("test.cancel"), cts.Token);
        await Task.Delay(150);
        cts.Cancel();
        var cancelled = await running;
        Assert.Equal(ToolExecutionStatuses.Cancelled, cancelled.Status);
        Assert.Equal(ToolErrorCodes.ExecutionCancelled, cancelled.ErrorCode);
        Assert.Contains(broker.GetHistory(), e => e.Event == ToolEvents.ExecutionCancelled && e.RequestId == cancelled.RequestId);

        // Після тайм-ауту/скасування брокер працездатний (семафори звільнено).
        var ok = new FakeTool();
        broker.Registry.Register(ok);
        Assert.True((await broker.ExecuteAsync(Input("test.echo"))).Success);

        // Виняток інструмента не валить брокер: FAILED + EXECUTION_FAILED.
        var crashing = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.crash", Name = "Crash", Category = ToolCategories.Utility,
                Capabilities = new[] { ToolCapabilities.ToolsRead }, TimeoutMs = 2000
            },
            Handler = (_, _, _) => throw new InvalidOperationException("boom")
        };
        broker.Registry.Register(crashing);
        var failed = await broker.ExecuteAsync(Input("test.crash"));
        Assert.Equal(ToolExecutionStatuses.Failed, failed.Status);
        Assert.Equal(ToolErrorCodes.ExecutionFailed, failed.ErrorCode);
        Assert.DoesNotContain("boom", failed.Message);
        Assert.True((await broker.ExecuteAsync(Input("test.echo"))).Success);
    }

    // ==================== 8. API ====================

    [Fact]
    public async Task Api_ToolsEndpoints_StatusListCapabilitiesProvidersExecuteApproveRejectHistory()
    {
        await using var h = await Host.StartAsync("tb-api");

        using (var st = await h.GetOkAsync("/api/tools/status"))
        {
            var r = st.RootElement;
            Assert.Equal("tools", r.GetProperty("component").GetString());
            Assert.Equal("READY", r.GetProperty("status").GetString());
            Assert.True(r.GetProperty("enabled").GetBoolean());
            Assert.Equal(37, r.GetProperty("toolsRegistered").GetInt32());
            Assert.False(r.GetProperty("allowShell").GetBoolean());
            Assert.False(r.GetProperty("allowExternalExecutables").GetBoolean());
            Assert.False(r.GetProperty("allowNetwork").GetBoolean());
            Assert.False(r.GetProperty("allowPerception").GetBoolean());
            Assert.True(r.GetProperty("requireApprovalForWrites").GetBoolean());
            Assert.Equal(1, r.GetProperty("providersRegistered").GetInt32());
            Assert.Equal(ToolCapabilityCatalog.All.Count, r.GetProperty("capabilitiesTotal").GetInt32());
            var avail = r.GetProperty("capabilitiesAvailable").GetInt32();
            var blocked = r.GetProperty("capabilitiesBlocked").GetInt32();
            var planned = r.GetProperty("capabilitiesPlanned").GetInt32();
            Assert.True(avail >= 4);
            Assert.True(planned >= ToolCapabilityCatalog.PlannedCount);
            Assert.Equal(ToolCapabilityCatalog.All.Count, avail + blocked + planned);
            var cats = r.GetProperty("categories").EnumerateArray().Select(c => c.GetString()).ToList();
            Assert.Contains(ToolCategories.System, cats);
            Assert.Contains(ToolCategories.Audio, cats);
        }

        using (var list = await h.GetOkAsync("/api/tools"))
        {
            Assert.Equal(37, list.RootElement.GetProperty("count").GetInt32());
            var tools = list.RootElement.GetProperty("tools").EnumerateArray().ToList();
            var write = tools.First(t => t.GetProperty("toolId").GetString() == "filesystem.write_text");
            Assert.Equal("B", write.GetProperty("riskLevel").GetString());
            Assert.Equal(ToolProviders.BuiltIn, write.GetProperty("providerId").GetString());
            Assert.Equal(ToolExecutionModes.OneShot, write.GetProperty("executionMode").GetString());
            Assert.True(write.GetProperty("supportsCpu").GetBoolean());
            Assert.Equal("AVAILABLE", write.GetProperty("availability").GetString());
        }
        using (var filtered = await h.GetOkAsync("/api/tools?category=System"))
        {
            var tools = filtered.RootElement.GetProperty("tools").EnumerateArray().ToList();
            Assert.Equal(9, tools.Count);
            Assert.All(tools, t => Assert.Equal("System", t.GetProperty("category").GetString()));
        }
        using (var filtered = await h.GetOkAsync("/api/tools?riskLevel=B"))
        {
            // ADVANCED-01F: рівень B тепер містить 7 файлових (write_text, mkdir, copy, move, rename, trash, restore)
            // та 3 архівних (create, extract, extract_selected) інструменти — усі потребують підтвердження.
            var tools = filtered.RootElement.GetProperty("tools").EnumerateArray().ToList();
            Assert.Equal(10, tools.Count);
            Assert.All(tools, t => Assert.Equal("B", t.GetProperty("riskLevel").GetString()));
            var ids = tools.Select(t => t.GetProperty("toolId").GetString()).ToList();
            Assert.Contains("filesystem.write_text", ids);
            Assert.Contains("archive.extract", ids);
        }

        using (var desc = await h.GetOkAsync("/api/tools/system.info"))
            Assert.Equal("system.info", desc.RootElement.GetProperty("toolId").GetString());
        using (var one = await h.GetOkAsync("/api/tools/system.info/status"))
        {
            Assert.Equal("system.info", one.RootElement.GetProperty("toolId").GetString());
            Assert.Equal("READY", one.RootElement.GetProperty("broker").GetProperty("status").GetString());
        }

        var missing = await h.SendAnyAsync(HttpMethod.Get, "/api/tools/no.such.tool");
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        Assert.Equal(NomadErrorCodes.ToolNotFound, missing.Body.RootElement.GetProperty("error").GetProperty("code").GetString());

        // Рівень A через API.
        using (var run = await h.PostOkAsync("/api/tools/system.info/execute", new { parameters = new { } }))
        {
            var r = run.RootElement;
            Assert.Equal(ToolExecutionStatuses.Succeeded, r.GetProperty("status").GetString());
            Assert.True(r.GetProperty("success").GetBoolean());
            Assert.Equal("A", r.GetProperty("riskLevel").GetString());
            Assert.Equal(ToolRequestSources.Api, r.GetProperty("source").GetString());
        }

        // Рівень B через API: очікування → підтвердження.
        string requestId;
        using (var w = await h.PostOkAsync("/api/tools/filesystem.write_text/execute",
                   new { parameters = new { path = "api/hello.txt", content = "через API" } }))
        {
            var r = w.RootElement;
            Assert.Equal(ToolExecutionStatuses.WaitingApproval, r.GetProperty("status").GetString());
            Assert.True(r.GetProperty("approvalRequired").GetBoolean());
            requestId = r.GetProperty("requestId").GetString()!;
            Assert.Equal("filesystem.write_text", r.GetProperty("approval").GetProperty("toolId").GetString());
            Assert.Equal("B", r.GetProperty("approval").GetProperty("riskLevel").GetString());
        }
        var wsRoot = h.App.ToolBroker!.Workspace.Root;
        Assert.False(File.Exists(Path.Combine(wsRoot, "api", "hello.txt")));

        using (var pending = await h.GetOkAsync("/api/tool-requests/pending"))
            Assert.Contains(pending.RootElement.GetProperty("requests").EnumerateArray(), r => r.GetProperty("requestId").GetString() == requestId);

        using (var approve = await h.PostOkAsync($"/api/tool-requests/{requestId}/approve", new { note = "api ok" }))
        {
            Assert.Equal(ToolExecutionStatuses.Succeeded, approve.RootElement.GetProperty("status").GetString());
            Assert.True(approve.RootElement.GetProperty("success").GetBoolean());
        }
        Assert.Equal("через API", File.ReadAllText(Path.Combine(wsRoot, "api", "hello.txt"), Encoding.UTF8));

        // Рівень B: відхилення.
        string rejectId;
        using (var w2 = await h.PostOkAsync("/api/tools/filesystem.write_text/execute",
                   new { parameters = new { path = "api/rejected.txt", content = "ні" } }))
            rejectId = w2.RootElement.GetProperty("requestId").GetString()!;
        using (var reject = await h.PostOkAsync($"/api/tool-requests/{rejectId}/reject", new { note = "no" }))
        {
            Assert.Equal(ToolExecutionStatuses.Rejected, reject.RootElement.GetProperty("status").GetString());
            Assert.Equal(ToolErrorCodes.ApprovalRejected, reject.RootElement.GetProperty("errorCode").GetString());
        }
        Assert.False(File.Exists(Path.Combine(wsRoot, "api", "rejected.txt")));

        using (var req = await h.GetOkAsync($"/api/tool-requests/{requestId}"))
            Assert.Equal(ToolExecutionStatuses.Succeeded, req.RootElement.GetProperty("status").GetString());
        using (var reqs = await h.GetOkAsync("/api/tool-requests?status=SUCCEEDED"))
            Assert.True(reqs.RootElement.GetProperty("count").GetInt32() >= 2);
        using (var hist = await h.GetOkAsync("/api/tools/history?tool=filesystem.write_text"))
        {
            Assert.True(hist.RootElement.GetProperty("count").GetInt32() >= 2);
            var events = hist.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("event").GetString()).ToList();
            Assert.Contains(ToolEvents.ApprovalRequested, events);
            Assert.Contains(ToolEvents.Approved, events);
            Assert.Contains(ToolEvents.ExecutionSucceeded, events);
            Assert.Contains(ToolEvents.Rejected, events);
        }

        // Помилка виконання через API не є 500: повертається ToolResult із кодом.
        using (var nf = await h.PostOkAsync("/api/tools/no.such.tool/execute", new { parameters = new { } }))
        {
            Assert.Equal(ToolExecutionStatuses.Failed, nf.RootElement.GetProperty("status").GetString());
            Assert.Equal(ToolErrorCodes.ToolNotFound, nf.RootElement.GetProperty("errorCode").GetString());
        }
    }

    [Fact]
    public async Task Api_CapabilitiesAndProviders_ExposePlannedPerception_WithoutActivatingIt()
    {
        await using var h = await Host.StartAsync("tb-api-cap");

        using (var caps = await h.GetOkAsync("/api/tools/capabilities"))
        {
            var r = caps.RootElement;
            Assert.Equal(ToolCapabilityCatalog.All.Count, r.GetProperty("count").GetInt32());
            var avail = r.GetProperty("available").GetInt32();
            var blocked = r.GetProperty("blocked").GetInt32();
            var planned = r.GetProperty("planned").GetInt32();
            Assert.True(avail >= 4);
            Assert.True(planned >= ToolCapabilityCatalog.PlannedCount);
            Assert.Equal(ToolCapabilityCatalog.All.Count, avail + blocked + planned);
            var list = r.GetProperty("capabilities").EnumerateArray().ToList();
            var speech = list.First(c => c.GetProperty("capability").GetString() == "speech.recognize");
            Assert.Equal("PLANNED", speech.GetProperty("status").GetString());
            Assert.False(speech.GetProperty("available").GetBoolean());
            Assert.True(speech.GetProperty("planned").GetBoolean());
            Assert.Equal("speech", speech.GetProperty("namespace").GetString());

            var fsWrite = list.First(c => c.GetProperty("capability").GetString() == "filesystem.write");
            Assert.Equal("AVAILABLE", fsWrite.GetProperty("status").GetString());
            Assert.True(fsWrite.GetProperty("available").GetBoolean());
            Assert.False(fsWrite.GetProperty("blocked").GetBoolean());
            Assert.Contains("filesystem.write_text", fsWrite.GetProperty("tools").EnumerateArray().Select(t => t.GetString()).ToList());
            Assert.Contains(ToolProviders.BuiltIn, fsWrite.GetProperty("providers").EnumerateArray().Select(t => t.GetString()).ToList());

            var toolsRead = list.First(c => c.GetProperty("capability").GetString() == "tools.read");
            Assert.Equal("AVAILABLE", toolsRead.GetProperty("status").GetString());
        }
        using (var filtered = await h.GetOkAsync("/api/tools/capabilities?namespace=vision"))
        {
            var list = filtered.RootElement.GetProperty("capabilities").EnumerateArray().ToList();
            Assert.NotEmpty(list);
            Assert.All(list, c =>
            {
                Assert.Equal("vision", c.GetProperty("namespace").GetString());
                Assert.Equal("PLANNED", c.GetProperty("status").GetString());
                Assert.False(c.GetProperty("available").GetBoolean());
            });
        }
        using (var filtered = await h.GetOkAsync("/api/tools/capabilities?status=PLANNED"))
        {
            var list = filtered.RootElement.GetProperty("capabilities").EnumerateArray().ToList();
            Assert.True(list.Count >= ToolCapabilityCatalog.PlannedCount);
            Assert.All(list, c => Assert.False(c.GetProperty("available").GetBoolean()));
            // Усі оголошені заплановані можливості сприйняття мають статус PLANNED.
            foreach (var def in ToolCapabilityCatalog.All.Where(d => d.Planned))
                Assert.Contains(list, c => c.GetProperty("capability").GetString() == def.Name && c.GetProperty("status").GetString() == "PLANNED");
        }
        using (var filtered = await h.GetOkAsync("/api/tools/capabilities?namespace=audio&status=AVAILABLE"))
        {
            Assert.Equal(0, filtered.RootElement.GetProperty("count").GetInt32());
        }

        using (var providers = await h.GetOkAsync("/api/tools/providers"))
        {
            Assert.Equal(1, providers.RootElement.GetProperty("count").GetInt32());
            var p = providers.RootElement.GetProperty("providers")[0];
            Assert.Equal(ToolProviders.BuiltIn, p.GetProperty("providerId").GetString());
            Assert.Equal("AVAILABLE", p.GetProperty("status").GetString());
            Assert.True(p.GetProperty("isBuiltIn").GetBoolean());
            Assert.True(p.GetProperty("cpuOnly").GetBoolean());
            Assert.Empty(p.GetProperty("externalDependencies").EnumerateArray());
        }
    }

    // ==================== 9. спільна команда /tools для CLI/WEB/API ====================

    [Fact]
    public async Task ChatToolsCommand_ListInfoStatusCapabilitiesProvidersRun_ShareSingleService()
    {
        await using var h = await Host.StartAsync("tb-cmd");

        using (var list = await h.PostOkAsync("/api/messages", new { text = "/tools list", language = "uk" }))
        {
            var c = list.RootElement.GetProperty("command");
            Assert.True(c.GetProperty("handled").GetBoolean());
            Assert.Equal("/tools", c.GetProperty("command").GetString());
            Assert.Equal("tools_list", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            Assert.Equal(37, c.GetProperty("tools").GetArrayLength());
            Assert.Contains("system.info", c.GetProperty("text").GetString());
            Assert.Contains("filesystem.write_text", c.GetProperty("text").GetString());
        }
        using (var info = await h.PostOkAsync("/api/messages", new { text = "/tools info filesystem.write_text", language = "uk" }))
        {
            var c = info.RootElement.GetProperty("command");
            Assert.Equal("tool_info", c.GetProperty("action").GetString());
            var text = c.GetProperty("text").GetString()!;
            Assert.Contains("filesystem.write_text", text);
            Assert.Contains("nomad.builtin", text);
            Assert.Contains("ONESHOT", text);
            Assert.Equal("B", c.GetProperty("toolInfo").GetProperty("riskLevel").GetString());
        }
        using (var status = await h.PostOkAsync("/api/messages", new { text = "/tools status", language = "uk" }))
        {
            var c = status.RootElement.GetProperty("command");
            Assert.Equal("tools_status", c.GetProperty("action").GetString());
            var text = c.GetProperty("text").GetString()!;
            Assert.Contains("READY", text);
            Assert.Contains("37", text);
            Assert.Equal("READY", c.GetProperty("toolStatus").GetProperty("status").GetString());
            Assert.Equal(1, c.GetProperty("toolStatus").GetProperty("providersRegistered").GetInt32());
            Assert.False(c.GetProperty("toolStatus").GetProperty("allowPerception").GetBoolean());
        }
        using (var caps = await h.PostOkAsync("/api/messages", new { text = "/tools capabilities namespace=audio status=PLANNED", language = "uk" }))
        {
            var c = caps.RootElement.GetProperty("command");
            Assert.Equal("tools_capabilities", c.GetProperty("action").GetString());
            var arr = c.GetProperty("toolCapabilities").EnumerateArray().ToList();
            Assert.NotEmpty(arr);
            Assert.All(arr, x =>
            {
                Assert.Equal("audio", x.GetProperty("namespace").GetString());
                Assert.Equal("PLANNED", x.GetProperty("status").GetString());
                Assert.False(x.GetProperty("available").GetBoolean());
            });
            Assert.Contains("PLANNED", c.GetProperty("text").GetString());
        }
        using (var providers = await h.PostOkAsync("/api/messages", new { text = "/tools providers", language = "uk" }))
        {
            var c = providers.RootElement.GetProperty("command");
            Assert.Equal("tools_providers", c.GetProperty("action").GetString());
            var arr = c.GetProperty("toolProviders").EnumerateArray().ToList();
            Assert.Single(arr);
            Assert.Equal(ToolProviders.BuiltIn, arr[0].GetProperty("providerId").GetString());
            Assert.Equal("AVAILABLE", arr[0].GetProperty("status").GetString());
        }
        using (var run = await h.PostOkAsync("/api/messages", new { text = "/tools run system.info", language = "uk" }))
        {
            var c = run.RootElement.GetProperty("command");
            Assert.Equal("tool_run", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            Assert.True(c.GetProperty("tool").GetProperty("success").GetBoolean());
            Assert.Equal(ToolRequestSources.Cli, c.GetProperty("tool").GetProperty("source").GetString());
            Assert.Equal("SUCCEEDED", c.GetProperty("tool").GetProperty("status").GetString());
        }
        // Рівень B через /tools run: очікування підтвердження, потім /tools approve.
        string pendingId;
        using (var write = await h.PostOkAsync("/api/messages", new { text = "/tools run filesystem.write_text path=cmd/hello.txt content=test", language = "uk" }))
        {
            var c = write.RootElement.GetProperty("command");
            Assert.Equal("tool_approval_required", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            pendingId = c.GetProperty("tool").GetProperty("requestId").GetString()!;
            Assert.Contains("filesystem.write_text", c.GetProperty("text").GetString());
        }
        using (var pending = await h.PostOkAsync("/api/messages", new { text = "/tools pending", language = "uk" }))
            Assert.Contains(pending.RootElement.GetProperty("command").GetProperty("toolRequests").EnumerateArray(),
                r => r.GetProperty("requestId").GetString() == pendingId);
        using (var approve = await h.PostOkAsync("/api/messages", new { text = "/tools approve " + pendingId, language = "uk" }))
        {
            var c = approve.RootElement.GetProperty("command");
            Assert.Equal("tool_approve", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            Assert.True(c.GetProperty("tool").GetProperty("success").GetBoolean());
        }
        Assert.True(File.Exists(Path.Combine(h.App.ToolBroker!.Workspace.Root, "cmd", "hello.txt")));

        // Невідомий інструмент/підкоманда → isError із кодом NOMAD, без винятків.
        using (var bad = await h.PostOkAsync("/api/messages", new { text = "/tools run no.such.tool", language = "uk" }))
        {
            var c = bad.RootElement.GetProperty("command");
            Assert.True(c.GetProperty("isError").GetBoolean());
            Assert.Equal(NomadErrorCodes.ToolNotFound, c.GetProperty("errorCode").GetString());
        }
        using (var badInfo = await h.PostOkAsync("/api/messages", new { text = "/tools info no.such.tool", language = "uk" }))
        {
            var c = badInfo.RootElement.GetProperty("command");
            Assert.True(c.GetProperty("isError").GetBoolean());
            Assert.Equal(NomadErrorCodes.ToolNotFound, c.GetProperty("errorCode").GetString());
        }
        using (var badSub = await h.PostOkAsync("/api/messages", new { text = "/tools nonsense", language = "uk" }))
        {
            var c = badSub.RootElement.GetProperty("command");
            Assert.True(c.GetProperty("isError").GetBoolean());
            Assert.Equal("tools_usage", c.GetProperty("action").GetString());
        }
        // Текст підказки згадує нові підкоманди (uk/ru/en).
        using (var help = await h.PostOkAsync("/api/messages", new { text = "/tools help", language = "uk" }))
        {
            var text = help.RootElement.GetProperty("command").GetProperty("text").GetString()!;
            Assert.Contains("/tools capabilities", text);
            Assert.Contains("/tools providers", text);
            Assert.Contains("PLANNED", text);
        }
    }

    // ==================== 10. WEB UI: статичні перевірки без CDN/innerHTML ====================

    [Fact]
    public void WebUi_ToolsPanel_ContainsPerceptionReadinessSection_WithoutUnsafeApis()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "nomad.root")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var html = File.ReadAllText(Path.Combine(dir!.FullName, "web", "index.html"), Encoding.UTF8);

        // Розділ можливостей і провайдерів у вкладці «Інструменти».
        Assert.Contains("id=\"tlCapBox\"", html);
        Assert.Contains("/api/tools/capabilities", html);
        Assert.Contains("/api/tools/providers", html);
        Assert.Contains("renderToolCapabilities", html);
        foreach (var key in new[] { "tlCapTitle", "tlCapAvailable", "tlCapBlocked", "tlCapPlanned", "tlCapProviders", "tlCapNone", "tlCapShowAll" })
        {
            // Ключ присутній у всіх трьох словниках (uk/ru/en).
            var count = CountOccurrences(html, key + ":");
            Assert.True(count >= 3, $"ключ {key} має бути в uk/ru/en (знайдено {count})");
        }
        // Безпека WEB: без innerHTML, без зовнішніх CDN.
        Assert.DoesNotContain("innerHTML", html);
        Assert.DoesNotContain("https://cdn", html);
        Assert.DoesNotContain("http://cdn", html);
        Assert.DoesNotContain("unpkg.com", html);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var idx = 0;
        while ((idx = text.IndexOf(value, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += value.Length;
        }
        return count;
    }

    // ==================== 11. міграція v8 і відсутність обов'язкових зовнішніх залежностей ====================

    [Fact]
    public async Task Migration_V8_OnV7Database_BacksUp_AndCreatesToolTablesAndColumns()
    {
        using var ws = new TestWorkspace("tb-migr");
        string memoryId;
        using (var app = NewApp(ws))
        {
            // NOMAD AI AGENT ENGINE — WAVE 1: схема v10; міграція v7→v8→v9→v10 виконується транзакційно.
            Assert.Equal(11, app.Database.SchemaVersion);
            memoryId = app.Memory.Create("USER", "Факт для перевірки міграції", approve: true).Id;
            Assert.True((await app.ToolBroker!.ExecuteAsync(Input("system.info"))).Success);
        }

        // Імітуємо БД v7: прибираємо об'єкти v8 і повертаємо user_version=7.
        var dbPath = Path.Combine(ws.Root, "data", "nomad.db");
        using (var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = """
                DROP TABLE IF EXISTS tool_execution_log;
                DROP TABLE IF EXISTS tool_approvals;
                DROP TABLE IF EXISTS tool_requests;
                ALTER TABLE task_plan_steps DROP COLUMN tool_id;
                ALTER TABLE task_plan_steps DROP COLUMN tool_parameters;
                ALTER TABLE task_plan_steps DROP COLUMN required_permission;
                ALTER TABLE task_plan_steps DROP COLUMN approval_status;
                ALTER TABLE task_plan_steps DROP COLUMN execution_status;
                ALTER TABLE task_plan_steps DROP COLUMN result_reference;
                PRAGMA user_version = 7;
                """;
            cmd.ExecuteNonQuery();
        }
        Assert.False(TableExists(dbPath, "tool_requests"));
        Assert.False(ColumnExists(dbPath, "task_plan_steps", "tool_id"));

        using (var app2 = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            Assert.Equal(11, app2.Database.SchemaVersion);
            Assert.Equal(11, app2.Database.LatestSchemaVersion);
            Assert.True(TableExists(dbPath, "tool_requests"));
            Assert.True(TableExists(dbPath, "tool_approvals"));
            Assert.True(TableExists(dbPath, "tool_execution_log"));
            Assert.True(TableExists(dbPath, "tool_trash"));
            foreach (var col in new[] { "tool_id", "tool_parameters", "required_permission", "approval_status", "execution_status", "result_reference" })
                Assert.True(ColumnExists(dbPath, "task_plan_steps", col), $"стовпець {col} має існувати");
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(ws.Root, "data", "backups"), "nomad-pre-migration-v7-*.db"));
            // Існуючі дані збережені, Tool Broker працює на новій схемі.
            var mem = app2.Memory.Get(memoryId);
            Assert.Equal("APPROVED", mem.Status);
            Assert.Equal("Факт для перевірки міграції", mem.Content);
            var broker = app2.ToolBroker!;
            Assert.Equal(37, broker.Registry.Count);
            Assert.True((await broker.ExecuteAsync(Input("system.time"))).Success);
        }
    }

    private static bool TableExists(string dbPath, string table)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$n;";
        cmd.Parameters.AddWithValue("$n", table);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private static bool ColumnExists(string dbPath, string table, string column)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\");";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    [Fact]
    public void Config_DangerousToolBrokerFlags_AreRejected_AndDefaultsAreSafe()
    {
        using var ws = new TestWorkspace("tb-cfg");
        var basePath = ws.WriteBaseConfig();
        var paths = NomadPaths.Discover(ws.Root);
        var loaded = NomadConfigLoader.Load(paths);
        Assert.False(loaded.Config.ToolBroker.AllowShell);
        Assert.False(loaded.Config.ToolBroker.AllowExternalExecutables);
        Assert.False(loaded.Config.ToolBroker.AllowNetwork);
        Assert.False(loaded.Config.ToolBroker.AllowPerception);
        Assert.True(loaded.Config.ToolBroker.RequireApprovalForWrites);
        Assert.True(loaded.Config.ToolBroker.Enabled);
        Assert.Equal("workspace/tools", loaded.Config.ToolBroker.WorkspaceDir);

        foreach (var (key, value) in new[]
                 {
                     ("allowShell", "true"), ("allowExternalExecutables", "true"), ("allowNetwork", "true"),
                     ("allowPerception", "true"), ("requireApprovalForWrites", "false")
                 })
        {
            var path = Path.Combine(ws.Root, "config", "nomad.json");
            var original = File.ReadAllText(basePath);
            File.WriteAllText(path, original.Replace("\"logging\"", $"\"toolBroker\": {{ \"{key}\": {value} }},\n          \"logging\""));
            var ex = Assert.Throws<NomadException>(() => NomadConfigLoader.Load(NomadPaths.Discover(ws.Root)));
            Assert.Equal(NomadErrorCodes.ConfigValidationFailed, ex.Error.Code);
            Assert.Contains($"toolBroker.{key}", ex.Error.Message);
            File.WriteAllText(path, original);
        }
    }

    [Fact]
    public async Task NoMandatoryExternalDependencies_AllBuiltInToolsWork_InBareWorkspace()
    {
        using var ws = new TestWorkspace("tb-bare");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;
        Directory.CreateDirectory(broker.Workspace.Root);

        // У корені немає ні моделей, ні зовнішніх рушіїв; LLM не налаштовано.
        Assert.Equal("NOT CONFIGURED", app.Ai.LlmProvider.Status);
        Assert.False(Directory.Exists(Path.Combine(ws.Root, "models")));
        Assert.Empty(Directory.GetFiles(ws.Root, "*.exe", SearchOption.AllDirectories));

        // Усі вбудовані інструменти без обов'язкових параметрів працюють локально й офлайн.
        foreach (var toolId in new[]
                 {
                     "system.info", "system.resources", "system.time", "nomad.info",
                     "tools.list", "tools.capabilities", "filesystem.info", "filesystem.list"
                 })
        {
            var parameters = toolId == "filesystem.info" ? new JsonObject { ["path"] = "." } : null;
            var r = await broker.ExecuteAsync(Input(toolId, parameters));
            Assert.True(r.Success, $"{toolId}: {r.Message} [{r.ErrorCode}]");
            Assert.Equal(ToolExecutionStatuses.Succeeded, r.Status);
        }

        // Жодних зовнішніх залежностей не оголошено в описах і провайдерах.
        foreach (var d in broker.Registry.List())
        {
            Assert.Empty(d.RequiredModels);
            Assert.Equal(ToolProviders.BuiltIn, d.ProviderId);
        }
        Assert.All(broker.ListProviders(), p => Assert.Empty(p.ExternalDependencies));

        // Shell/зовнішні програми/мережа не активуються: відповідні прапорці вимкнені, а політика їх забороняє.
        var status = broker.GetStatus();
        Assert.False(status.AllowShell || status.AllowExternalExecutables || status.AllowNetwork || status.AllowPerception);
        var policy = new ToolPermissionPolicy(app.Config);
        foreach (var d in new[]
                 {
                     new ToolDescriptor { ToolId = "x.shell", Category = ToolCategories.Shell, RiskLevel = ToolRiskLevels.A },
                     new ToolDescriptor { ToolId = "x.net", Category = ToolCategories.Network, RiskLevel = ToolRiskLevels.A },
                     new ToolDescriptor { ToolId = "x.soft", Category = ToolCategories.Software, RiskLevel = ToolRiskLevels.A }
                 })
        {
            var decision = policy.Evaluate(d, new ToolRequest { ToolId = d.ToolId });
            Assert.False(decision.Allowed);
            Assert.Equal(ToolPermissionDecisions.Deny, decision.Decision);
        }
    }
}
