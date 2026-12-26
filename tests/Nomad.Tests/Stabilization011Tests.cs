using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Tools;
using Nomad.Core;

namespace Nomad.Tests;

/// <summary>
/// STABILIZATION-01.1: компактні регресійні тести для BL-69 (читабельні тексти Tool Broker),
/// BL-70 (авто-назва явно створеної порожньої розмови) та BL-73 (порожній ввід WEB).
/// </summary>
public sealed class Stabilization011Tests
{
    private sealed class Host : IAsyncDisposable
    {
        public TestWorkspace Ws { get; }
        public NomadApplication App { get; }
        public NomadApiHost Api { get; }
        public HttpClient Http { get; }

        private Host(TestWorkspace ws, NomadApplication app, NomadApiHost api)
        {
            Ws = ws; App = app; Api = api;
            Http = new HttpClient { BaseAddress = new Uri(api.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(30) };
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

        public async Task<JsonDocument> SendJsonAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{method} {path} -> {(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text);
        }

        public Task<JsonDocument> PostJsonAsync(string path, object body) => SendJsonAsync(HttpMethod.Post, path, body);

        public Task<JsonDocument> GetJsonAsync(string path) => SendJsonAsync(HttpMethod.Get, path);

        public Task<JsonDocument> PostMessageAsync(string text) => PostJsonAsync("/api/messages", new { text });

        public Task<JsonDocument> PostMessageAsync(string conversationId, string text) =>
            PostJsonAsync($"/api/conversations/{Uri.EscapeDataString(conversationId)}/messages", new { text });

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Api.DisposeAsync();
            App.Dispose();
            Ws.Dispose();
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "nomad.root"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("Не знайдено корінь репозиторію NOMAD.");
        return dir.FullName;
    }

    // ==================== BL-69: читабельний локалізований текст Tool Broker ====================

    [Fact]
    public async Task ToolBroker_ApprovalResultReject_TextIsReadable_AndStructuredApiIsPreserved()
    {
        var parameters = new JsonObject { ["path"] = "Тека", ["parents"] = false, ["dryRun"] = true };
        var pending = new ToolResult
        {
            RequestId = "req-1",
            ToolId = "filesystem.mkdir",
            Status = ToolExecutionStatuses.WaitingApproval,
            RiskLevel = ToolRiskLevels.B,
            ApprovalRequired = true,
            Approval = new ToolApprovalInfo
            {
                RequestId = "req-1", ApprovalId = "ap-1", ToolId = "filesystem.mkdir", ToolName = "Створити папку",
                ActionDescription = "Створення папки", Target = "Тека", Parameters = parameters,
                RiskLevel = ToolRiskLevels.B, RequiredPermission = "USER_CONFIRMATION",
                ExpectedResult = "Папку створено", Consequences = "Зміна у workspace/tools",
                ExpiresAt = DateTimeOffset.Now.AddMinutes(5), Message = "Очікує підтвердження"
            }
        };

        var uk = ToolTexts.ApprovalPrompt(pending, "uk");
        Assert.Contains("Параметри:", uk);
        Assert.Contains("Шлях: Тека", uk);
        Assert.Contains("Батьківські папки: ні", uk);
        Assert.Contains("Пробний запуск: так", uk);
        Assert.DoesNotContain("{", uk);
        Assert.DoesNotContain("\"path\"", uk);
        Assert.DoesNotContain("\\u", uk);

        var ru = ToolTexts.ApprovalPrompt(pending, "ru");
        Assert.Contains("Параметры:", ru);
        Assert.Contains("Путь: Тека", ru);
        Assert.Contains("Родительские папки: нет", ru);
        Assert.DoesNotContain("{", ru);

        var en = ToolTexts.ApprovalPrompt(pending, "en");
        Assert.Contains("Parameters:", en);
        Assert.Contains("Path: Тека", en);
        Assert.Contains("Parent folders: no", en);
        Assert.Contains("Dry run: yes", en);
        Assert.DoesNotContain("{", en);

        // Структуровані дані для API/аудиту не змінюються текстовим форматуванням.
        Assert.Equal("Тека", pending.Approval!.Parameters["path"]!.GetValue<string>());
        Assert.False(pending.Approval.Parameters["parents"]!.GetValue<bool>());

        var data = new JsonObject
        {
            ["fullPath"] = "workspace/tools/Тека",
            ["bytes"] = 12,
            ["created"] = true,
            ["overwritten"] = false,
            ["warnings"] = new JsonArray("обережно")
        };
        var done = new ToolResult
        {
            RequestId = "req-2", ToolId = "filesystem.write_text", Status = ToolExecutionStatuses.Succeeded,
            Success = true, Data = data, Message = "Готово", DurationMs = 3
        };
        var resultText = ToolTexts.ResultText(done, "uk");
        Assert.Contains("Дані:", resultText);
        Assert.Contains("Повний шлях: workspace/tools/Тека", resultText);
        Assert.Contains("Байтів: 12", resultText);
        Assert.Contains("Створено: так", resultText);
        Assert.Contains("Перезаписано: ні", resultText);
        Assert.Contains("Попередження:", resultText);
        Assert.Contains("• обережно", resultText);
        Assert.DoesNotContain("{", resultText);
        Assert.DoesNotContain("\"fullPath\"", resultText);
        Assert.Equal(12, done.Data!["bytes"]!.GetValue<int>());
        Assert.True(done.Data["created"]!.GetValue<bool>());

        var mkdirData = new JsonObject { ["path"] = "Тека", ["created"] = true };
        var mkdirDone = new ToolResult
        {
            RequestId = "req-3", ToolId = "filesystem.mkdir", Status = ToolExecutionStatuses.Succeeded,
            Success = true, Data = mkdirData, Message = "Папку створено"
        };
        var outcome = ToolTexts.ApprovalOutcome(mkdirDone, "uk");
        Assert.Contains("Шлях: Тека", outcome);
        Assert.Contains("Створено: так", outcome);
        Assert.DoesNotContain("{", outcome);

        var record = new ToolRequestRecord
        {
            RequestId = "req-4", ToolId = "filesystem.mkdir", Status = ToolExecutionStatuses.WaitingApproval,
            RiskLevel = ToolRiskLevels.B, Parameters = new JsonObject { ["path"] = "Тека", ["parents"] = false }
        };
        var requestLine = ToolTexts.RequestLine(record, "uk");
        Assert.Contains("Шлях: Тека", requestLine);
        Assert.Contains("Батьківські папки: ні", requestLine);
        Assert.DoesNotContain("{", requestLine);
        Assert.Equal("Тека", record.Parameters["path"]!.GetValue<string>());

        // Наскрізний API/CLI-шлях: підтвердження, відхилення, результат і збереження структурованих полів.
        await using var h = await Host.StartAsync("stab011-tools");
        // Текст команд локалізується за мовою відповіді; фіксуємо uk, щоб перевіряти саме українські підписи
        // (аргументи /tools run латиницею інакше визначаються як англійська).
        using (await h.SendJsonAsync(HttpMethod.Put, "/api/settings", new { responseLanguage = "uk" })) { }
        using var ask = await h.PostMessageAsync("/tools run filesystem.mkdir path=stab011-dir parents=false");
        var askCmd = ask.RootElement.GetProperty("command");
        Assert.Equal("tool_approval_required", askCmd.GetProperty("action").GetString());
        var askText = askCmd.GetProperty("text").GetString()!;
        Assert.Contains("Параметри:", askText);
        Assert.Contains("Шлях: stab011-dir", askText);
        Assert.Contains("Батьківські папки: ні", askText);
        Assert.DoesNotContain("{", askText);
        Assert.DoesNotContain("\"path\"", askText);
        var askTool = askCmd.GetProperty("tool");
        var rejectId = askTool.GetProperty("requestId").GetString()!;
        Assert.Equal("stab011-dir", askTool.GetProperty("approval").GetProperty("parameters").GetProperty("path").GetString());

        using var rejected = await h.PostMessageAsync($"/tools reject {rejectId} test-reject");
        var rejectCmd = rejected.RootElement.GetProperty("command");
        Assert.Equal("tool_reject", rejectCmd.GetProperty("action").GetString());
        var rejectText = rejectCmd.GetProperty("text").GetString()!;
        Assert.Contains("Відхилено користувачем", rejectText);
        Assert.DoesNotContain("{", rejectText);
        Assert.Equal("REJECTED", rejectCmd.GetProperty("tool").GetProperty("status").GetString());
        var wsRoot = h.App.ToolBroker!.Workspace.Root;
        Assert.False(Directory.Exists(Path.Combine(wsRoot, "stab011-dir")));

        using var ask2 = await h.PostMessageAsync("/tools run filesystem.mkdir path=stab011-ok parents=false");
        var approveId = ask2.RootElement.GetProperty("command").GetProperty("tool").GetProperty("requestId").GetString()!;
        using var approved = await h.PostMessageAsync($"/tools approve {approveId} test-approve");
        var approveCmd = approved.RootElement.GetProperty("command");
        Assert.Equal("tool_approve", approveCmd.GetProperty("action").GetString());
        var approveText = approveCmd.GetProperty("text").GetString()!;
        Assert.Contains("Підтверджено", approveText);
        Assert.Contains("Шлях: stab011-ok", approveText);
        Assert.DoesNotContain("{", approveText);
        Assert.Equal("SUCCEEDED", approveCmd.GetProperty("tool").GetProperty("status").GetString());
        Assert.Equal("stab011-ok", approveCmd.GetProperty("tool").GetProperty("data").GetProperty("path").GetString());
        Assert.True(Directory.Exists(Path.Combine(wsRoot, "stab011-ok")));
    }

    // ==================== BL-70: авто-назва після першого повідомлення; ручні назви зберігаються ====================

    [Fact]
    public async Task ExplicitEmptyConversation_AutoTitleAfterFirstMessage_ManualTitlesNeverOverwritten()
    {
        await using var h = await Host.StartAsync("stab011-title");

        string autoId;
        using (var created = await h.PostJsonAsync("/api/conversations", new { }))
        {
            autoId = created.RootElement.GetProperty("id").GetString()!;
            Assert.Equal("Нова розмова", created.RootElement.GetProperty("title").GetString());
        }
        using (var sent = await h.PostMessageAsync(autoId, "Привіт, NOMAD"))
        {
            Assert.Equal("Привіт, NOMAD", sent.RootElement.GetProperty("conversation").GetProperty("title").GetString());
        }
        using (var reloaded = await h.GetJsonAsync($"/api/conversations/{autoId}"))
        {
            Assert.Equal("Привіт, NOMAD", reloaded.RootElement.GetProperty("title").GetString());
        }
        using (var list = await h.GetJsonAsync("/api/conversations"))
        {
            var found = list.RootElement.GetProperty("conversations").EnumerateArray().First(c => c.GetProperty("id").GetString() == autoId);
            Assert.Equal("Привіт, NOMAD", found.GetProperty("title").GetString());
        }

        // Ручне перейменування до першого повідомлення: назва не перезаписується ні першим, ні наступним повідомленням.
        string manualId;
        using (var created = await h.PostJsonAsync("/api/conversations", new { }))
            manualId = created.RootElement.GetProperty("id").GetString()!;
        using (var renamed = await h.SendJsonAsync(HttpMethod.Patch, $"/api/conversations/{manualId}", new { title = "Моя назва" }))
            Assert.Equal("Моя назва", renamed.RootElement.GetProperty("title").GetString());
        using (var first = await h.PostMessageAsync(manualId, "Привіт"))
            Assert.Equal("Моя назва", first.RootElement.GetProperty("conversation").GetProperty("title").GetString());
        using (var second = await h.PostMessageAsync(manualId, "Друге повідомлення"))
            Assert.Equal("Моя назва", second.RootElement.GetProperty("conversation").GetProperty("title").GetString());
        using (var reloaded = await h.GetJsonAsync($"/api/conversations/{manualId}"))
            Assert.Equal("Моя назва", reloaded.RootElement.GetProperty("title").GetString());

        // Ручна назва, що збігається з типовою, також захищена маркером manual.
        string manualDefaultId;
        using (var created = await h.PostJsonAsync("/api/conversations", new { }))
            manualDefaultId = created.RootElement.GetProperty("id").GetString()!;
        using (var renamed = await h.SendJsonAsync(HttpMethod.Patch, $"/api/conversations/{manualDefaultId}", new { title = "Нова розмова" }))
            Assert.Equal("Нова розмова", renamed.RootElement.GetProperty("title").GetString());
        using (var sent = await h.PostMessageAsync(manualDefaultId, "Привіт"))
            Assert.Equal("Нова розмова", sent.RootElement.GetProperty("conversation").GetProperty("title").GetString());

        // Явно задана назва при створенні не перезаписується.
        string explicitId;
        using (var created = await h.PostJsonAsync("/api/conversations", new { title = "Власна назва" }))
            explicitId = created.RootElement.GetProperty("id").GetString()!;
        using (var sent = await h.PostMessageAsync(explicitId, "Привіт"))
            Assert.Equal("Власна назва", sent.RootElement.GetProperty("conversation").GetProperty("title").GetString());

        // Шлях команди /new (CLI та WEB): створена порожня розмова отримує авто-назву після першого звичайного повідомлення.
        string newId;
        using (var cmd = await h.PostMessageAsync("/new"))
            newId = cmd.RootElement.GetProperty("command").GetProperty("conversation").GetProperty("id").GetString()!;
        using (var sent = await h.PostMessageAsync(newId, "Привіт"))
            Assert.Equal("Привіт", sent.RootElement.GetProperty("conversation").GetProperty("title").GetString());
    }

    // ==================== BL-73: порожній/пробільний ввід WEB — локалізована підказка без POST ====================

    [Fact]
    public void WebUi_EmptyInput_ShowsLocalizedFeedbackBeforeAnyNetworkOrMessageWork()
    {
        var html = File.ReadAllText(Path.Combine(RepoRoot(), "web", "index.html"), Encoding.UTF8);
        Assert.Equal(3, Regex.Matches(html, @"\berrEmptyMessage\s*:").Count);
        Assert.Contains("порожнє повідомлення не надсилається", html);
        Assert.Contains("пустое сообщение не отправляется", html);
        Assert.Contains("empty message is not sent", html);

        var sendStart = html.IndexOf("async function sendMessage()", StringComparison.Ordinal);
        Assert.True(sendStart > 0);
        var guardStart = html.IndexOf("if (!text) {", sendStart, StringComparison.Ordinal);
        var busyStart = html.IndexOf("state.busy = true;", sendStart, StringComparison.Ordinal);
        Assert.True(guardStart > sendStart && busyStart > guardStart, "Перевірка порожнього тексту має бути до state.busy і мережевих дій.");
        var guard = html.Substring(guardStart, busyStart - guardStart);
        Assert.Contains("showError", guard);
        Assert.Contains("errEmptyMessage", guard);
        Assert.Contains("return;", guard);
        Assert.DoesNotContain("api(", guard);
        Assert.DoesNotContain("appendNotice", guard);
        Assert.DoesNotContain("state.messages.push", guard);

        // Enter (без Shift) і кнопка «Надіслати» використовують ту саму перевірку sendMessage().
        Assert.Contains("$(\"btnSend\").addEventListener(\"click\", sendMessage)", html);
        Assert.Contains("e.key === \"Enter\" && !e.shiftKey", html);
        Assert.Contains("sendMessage();", html);
    }
}
