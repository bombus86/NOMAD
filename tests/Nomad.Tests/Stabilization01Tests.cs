using System.Text;
using System.Text.Json;
using Nomad.Ai;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Tools;
using Nomad.Core;

namespace Nomad.Tests;

/// <summary>
/// STABILIZATION-01: компактні регресійні тести для підтверджених дефектів:
/// WEB I18N-синтаксис, плейсхолдери каталогу можливостей, швидкі відповіді без LLM
/// (версія/модель/привітання) навіть із налаштованою LLM, діагностика запитів.
/// </summary>
public sealed class Stabilization01Tests
{
    private const string TestToken = "0123456789abcdef0123456789abcdef0123456789abcdef";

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

        public static async Task<Host> StartAsync(string label, Action<TestWorkspace>? configure = null)
        {
            var ws = new TestWorkspace(label);
            ws.WriteBaseConfig(port: TestWorkspace.FreePort());
            ws.CopyWebUi();
            configure?.Invoke(ws);
            var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
            var api = await NomadApiHost.StartAsync(app);
            return new Host(ws, app, api);
        }

        public async Task<JsonDocument> PostMessageAsync(string text, string? source = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/messages")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { text }), Encoding.UTF8, "application/json")
            };
            if (source is not null) request.Headers.TryAddWithoutValidation("X-Nomad-Source", source);
            using var response = await Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"POST /api/messages -> {(int)response.StatusCode}: {body}");
            return JsonDocument.Parse(body);
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Api.DisposeAsync();
            App.Dispose();
            Ws.Dispose();
        }
    }

    // ==================== synthetic GGUF / fake runtime (для перевірки «LLM налаштована») ====================

    private sealed record Kv(string Key, uint Type, object Value);

    private static void WriteGguf(string path, string arch, string name, uint fileType)
    {
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false);
        w.Write(0x46554747u); // "GGUF"
        w.Write(3u);
        w.Write(0UL); // tensor_count
        w.Write(6UL); // kv_count
        void Str(string key, string value)
        {
            WriteStr(w, key); w.Write(8u); WriteStr(w, value);
        }
        void U32(string key, uint value)
        {
            WriteStr(w, key); w.Write(4u); w.Write(value);
        }
        Str("general.architecture", arch);
        Str("general.name", name);
        U32("general.file_type", fileType);
        U32($"{arch}.context_length", 4096u);
        U32($"{arch}.block_count", 12u);
        U32($"{arch}.embedding_length", 512u);
    }

    private static void WriteStr(BinaryWriter w, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        w.Write((ulong)bytes.Length);
        w.Write(bytes);
    }

    private static void ConfigureFakeLlm(TestWorkspace ws)
    {
        var runtimeDir = Path.Combine(ws.Root, "fake-runtime");
        Directory.CreateDirectory(runtimeDir);
        // Runtime «знайдено», але він не виконуваний: будь-яка спроба запустити LLM гарантовано провалюється.
        File.WriteAllText(Path.Combine(runtimeDir, LlamaRuntimeLocator.ExecutableName), "not a real runtime executable");
        var modelsDir = Path.Combine(ws.Root, "fake-models");
        Directory.CreateDirectory(modelsDir);
        WriteGguf(Path.Combine(modelsDir, "test-mini.gguf"), "qwen35", "Qwen Test Mini", 15);
        var local = new Dictionary<string, object?>
        {
            ["api"] = new Dictionary<string, object?> { ["authToken"] = TestToken },
            ["ai"] = new Dictionary<string, object?>
            {
                ["runtimePath"] = runtimeDir,
                ["modelsDirectories"] = new[] { modelsDir }
            }
        };
        ws.WriteLocalConfig(JsonSerializer.Serialize(local));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "nomad.root"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("Не знайдено корінь репозиторію NOMAD.");
        return dir.FullName;
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // ==================== 1. каталог можливостей: без літеральних плейсхолдерів ====================

    [Fact]
    public void InfoCatalog_HasNoUnresolvedPlaceholders()
    {
        foreach (var lang in new[] { "uk", "ru", "en" })
        {
            var catalog = InfoCatalog.Build(new SystemSnapshot
            {
                ToolBrokerStatus = "READY",
                MemorySuggestionsStatus = "READY",
                TaskPlannerStatus = "READY"
            }, lang);
            Assert.NotEmpty(catalog);
            foreach (var c in catalog)
            {
                Assert.DoesNotContain("{s.", c.Description);
                Assert.DoesNotContain("{s.", c.Name);
                Assert.DoesNotContain("{s.", c.Usage);
            }
            var orchestrator = catalog.First(c => c.Id == "assistant-orchestrator");
            // Реальні статуси підставлено замість плейсхолдерів {s.ToolBrokerStatus}/{s.MemorySuggestionsStatus}.
            Assert.Contains("READY", orchestrator.Description);
            Assert.DoesNotContain("{", orchestrator.Description);
            Assert.DoesNotContain("}", orchestrator.Description);
        }
    }

    // ==================== 2. WEB: I18N без синтаксичної помилки (кома перед plActTool) ====================

    [Fact]
    public void WebUi_I18n_PlActToolEntries_AreSeparatedByComma()
    {
        var html = File.ReadAllText(Path.Combine(RepoRoot(), "web", "index.html"), Encoding.UTF8);
        var index = 0;
        var count = 0;
        while ((index = html.IndexOf("plActTool:", index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            var prev = index - 1;
            while (prev >= 0 && char.IsWhiteSpace(html[prev])) prev--;
            Assert.True(prev >= 0 && html[prev] is ',' or '{',
                $"plActTool: без коми перед попереднім полем (позиція {index}) — це ламає весь скрипт WEB.");
            index += "plActTool:".Length;
        }
        Assert.Equal(3, count); // uk / ru / en
    }

    // ==================== 3. базова модель: версія та модель — статичні відповіді без LLM ====================

    [Fact]
    public async Task BaseMode_VersionAndModel_AreStaticReplies()
    {
        await using var h = await Host.StartAsync("stab-static");

        using (var v = await h.PostMessageAsync("версія"))
        {
            var am = v.RootElement.GetProperty("assistantMessage");
            var meta = am.GetProperty("meta");
            Assert.Equal("version", meta.GetProperty("intent").GetString());
            Assert.Equal("base", meta.GetProperty("mode").GetString());
            Assert.Contains(NomadInfo.Version, am.GetProperty("content").GetString());
        }
        using (var m = await h.PostMessageAsync("яка модель?"))
        {
            var am = m.RootElement.GetProperty("assistantMessage");
            var meta = am.GetProperty("meta");
            Assert.Equal("model", meta.GetProperty("intent").GetString());
            Assert.Equal("base", meta.GetProperty("mode").GetString());
            Assert.Contains("AI", am.GetProperty("content").GetString());
        }
        using (var vru = await h.PostMessageAsync("Какая версия NOMAD?"))
        {
            var am = vru.RootElement.GetProperty("assistantMessage");
            Assert.Equal("version", am.GetProperty("meta").GetProperty("intent").GetString());
            Assert.Equal("ru", vru.RootElement.GetProperty("conversation").GetProperty("language").GetString());
            Assert.Contains("ревизия", am.GetProperty("content").GetString());
        }
        using (var ven = await h.PostMessageAsync("What version is NOMAD?"))
        {
            var am = ven.RootElement.GetProperty("assistantMessage");
            Assert.Equal("version", am.GetProperty("meta").GetProperty("intent").GetString());
            Assert.Equal("en", ven.RootElement.GetProperty("conversation").GetProperty("language").GetString());
            Assert.Contains("revision", am.GetProperty("content").GetString());
        }
    }

    // ==================== 4. налаштована LLM: швидкі відповіді не запускають LLM ====================

    [Fact]
    public async Task ConfiguredLlm_FastReplies_StayInBaseMode_AndComplexRequestFallsBackGracefully()
    {
        await using var h = await Host.StartAsync("stab-llm", ConfigureFakeLlm);
        Assert.True(h.App.Ai.LlmProvider.IsConfigured, "Очікувалось, що LLM вважається налаштованою (fake runtime + fake GGUF).");

        var fast = new (string Text, string Intent)[]
        {
            ("Привіт", "greeting"),
            ("Привіт", "greeting"),
            ("Дякую", "thanks"),
            ("версія", "version"),
            ("яка модель?", "model"),
            ("Що ти вмієш?", "capabilities"),
            ("/help", "")
        };
        foreach (var (text, intent) in fast)
        {
            using var doc = await h.PostMessageAsync(text);
            var root = doc.RootElement;
            if (text.StartsWith('/'))
            {
                Assert.Equal("command", root.GetProperty("mode").GetString());
                continue;
            }
            var am = root.GetProperty("assistantMessage");
            var meta = am.GetProperty("meta");
            Assert.Equal("base", meta.GetProperty("mode").GetString());
            Assert.Equal(intent, meta.GetProperty("intent").GetString());
            // Швидка відповідь не намагалася запускати LLM: немає LlmNotice про недоступність моделі.
            Assert.False(meta.TryGetProperty("llmNotice", out _), $"Швидкий намір '{text}' не має звертатися до LLM.");
        }

        // Складне питання справді йде в LLM (тут — несправний runtime) і м'яко відкатується в base із поясненням.
        using (var complex = await h.PostMessageAsync("Розкажи цікавий факт про космос"))
        {
            var am = complex.RootElement.GetProperty("assistantMessage");
            var meta = am.GetProperty("meta");
            Assert.Equal("base", meta.GetProperty("mode").GetString());
            Assert.Equal("unknown", meta.GetProperty("intent").GetString());
            Assert.True(meta.TryGetProperty("llmNotice", out var notice) && !string.IsNullOrWhiteSpace(notice.GetString()),
                "Складний запит має намагатися використати LLM і повертати пояснення відкату.");
        }
    }

    // ==================== 5. діагностика запиту: Request ID, джерело, маршрут, LLM, час, статус ====================

    [Fact]
    public async Task RequestDiagnostics_LogsRequestLine_WithoutMessageText()
    {
        await using var h = await Host.StartAsync("stab-diag");
        const string secret = "Мій секретний текст 12345";
        using (var r = await h.PostMessageAsync("Привіт", source: "web"))
        {
            Assert.Equal("greeting", r.RootElement.GetProperty("assistantMessage").GetProperty("meta").GetProperty("intent").GetString());
        }
        using (var s = await h.PostMessageAsync(secret, source: "cli"))
        {
            Assert.NotEqual("greeting", s.RootElement.GetProperty("assistantMessage").GetProperty("meta").GetProperty("intent").GetString());
        }
        var logDir = Path.Combine(h.Ws.Root, "data", "logs");
        var logs = Directory.GetFiles(logDir, "*.log").Select(ReadShared).ToList();
        var line = logs.SelectMany(t => t.Split('\n')).FirstOrDefault(l => l.Contains("[request]") && l.Contains("source=web"));
        Assert.NotNull(line);
        Assert.Contains("route=BASE_REPLY", line);
        Assert.Contains("reason=", line);
        Assert.Contains("llm=no", line);
        Assert.Contains("ms=", line);
        Assert.Contains("status=ok", line);
        Assert.Matches(@"Запит [0-9a-f]{8}:", line!);
        Assert.DoesNotContain(secret, string.Join("\n", logs));

        using var err = await h.Http.PostAsync("/api/messages", new StringContent("{\"text\":\"   \"}", Encoding.UTF8, "application/json"));
        Assert.False(err.IsSuccessStatusCode);
        logs = Directory.GetFiles(logDir, "*.log").Select(ReadShared).ToList();
        Assert.Contains(logs.SelectMany(t => t.Split('\n')), l => l.Contains("[request]") && l.Contains("status=error:"));
    }

    // ==================== 6. STABILIZATION-01 fix cycle 1: перше створення папки у ще не створеній workspace/tools ====================

    [Fact]
    public async Task FilesystemMkdir_FirstUseInFreshWorkspace_AsksApprovalAndCreatesFolder()
    {
        using var ws = new TestWorkspace("stab-mkdir");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = broker.Workspace.Root;
        Assert.False(Directory.Exists(root));

        var pending = await broker.ExecuteAsync(FsTest.Input("filesystem.mkdir", FsTest.Obj(("path", "Привіт"), ("parents", false))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, pending.Status);
        Assert.False(Directory.Exists(root)); // до підтвердження змін на диску немає

        var done = await broker.ApproveAsync(pending.RequestId, "test-approve");
        Assert.True(done.Success, done.Message);
        Assert.True(Directory.Exists(Path.Combine(root, "Привіт")));
    }
}
