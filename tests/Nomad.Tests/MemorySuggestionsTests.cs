using System.Net;
using System.Text;
using System.Text.Json;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Nomad.Tests;

/// <summary>
/// ADVANCED-01C: Memory Suggestions. Перевірки: детектор uk/ru/en і категорії, негативні приклади, конфіденційність,
/// відмови, дублікати, конфлікти (keep_old/replace/keep_both, без автоматичного перезапису), життєвий цикл DRAFT →
/// APPROVED/REJECTED/EDIT, збереження після перезапуску, API/CLI/WEB, інтеграція з MEMORY-01 та Orchestrator,
/// міграція v7 на копії БД, робота без LLM і без embeddings.
/// </summary>
public sealed class MemorySuggestionsTests
{
    // ==================== helpers ====================

    private sealed class Host : IAsyncDisposable
    {
        public TestWorkspace Ws { get; }
        public NomadApplication App { get; }
        public NomadApiHost Api { get; }
        public HttpClient Http { get; }
        public MemorySuggestionService Suggestions => App.MemorySuggestions!;

        private Host(TestWorkspace ws, NomadApplication app, NomadApiHost api)
        {
            Ws = ws;
            App = app;
            Api = api;
            Http = new HttpClient { BaseAddress = new Uri(api.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(20) };
            Http.DefaultRequestHeaders.Add("X-Nomad-Token", app.Config.Api.AuthToken);
        }

        public static async Task<Host> StartAsync(string label, Func<int, string>? localConfig = null)
        {
            var ws = new TestWorkspace(label);
            var port = TestWorkspace.FreePort();
            ws.WriteBaseConfig(port: port);
            ws.CopyWebUi();
            if (localConfig is not null) ws.WriteLocalConfig(localConfig(port));
            var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
            var api = await NomadApiHost.StartAsync(app);
            return new Host(ws, app, api);
        }

        public async Task<JsonDocument> SendOkAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            var response = await Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{method} {path} -> {(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text);
        }

        public sealed class AnyResult : IDisposable
        {
            public HttpStatusCode Status { get; }
            public JsonDocument Body { get; }
            public AnyResult(HttpStatusCode status, JsonDocument body) { Status = status; Body = body; }
            public void Dispose() => Body.Dispose();
        }

        public async Task<AnyResult> SendAnyAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            var response = await Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return new AnyResult(response.StatusCode, JsonDocument.Parse(text));
        }

        public Task<JsonDocument> GetOkAsync(string path) => SendOkAsync(HttpMethod.Get, path);

        public Task<JsonDocument> PostOkAsync(string path, object body) => SendOkAsync(HttpMethod.Post, path, body);

        public Task<JsonDocument> PostMessageAsync(string text, string lang = "uk", string? conversationId = null) =>
            SendOkAsync(HttpMethod.Post, "/api/messages",
                conversationId is null ? new { text, language = lang } : new { text, language = lang, conversationId });

        public async Task<JsonElement> ListSuggestionsAsync(string? query = null)
        {
            using var doc = await GetOkAsync("/api/memory/suggestions" + (string.IsNullOrEmpty(query) ? "" : "?" + query));
            return doc.RootElement.GetProperty("suggestions").Clone();
        }

        public async Task<int> MemoryCountAsync()
        {
            using var doc = await GetOkAsync("/api/memory");
            return doc.RootElement.GetProperty("count").GetInt32();
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Api.DisposeAsync();
            App.Dispose();
            Ws.Dispose();
        }
    }

    private static string ErrorCode(JsonDocument doc) =>
        doc.RootElement.GetProperty("error").GetProperty("code").GetString() ?? "";

    private static JsonElement Meta(JsonDocument chatResponse) =>
        chatResponse.RootElement.GetProperty("assistantMessage").GetProperty("meta");

    private static string Content(JsonElement suggestion) => suggestion.GetProperty("content").GetString() ?? "";

    private static List<string> LogTexts(string root)
    {
        var dir = Path.Combine(root, "data", "logs");
        if (!Directory.Exists(dir)) return new List<string>();
        return Directory.GetFiles(dir, "*.log").Select(ReadSharedLog).ToList();
    }

    // Журнал NOMAD пише через постійно відкритий потік із FileShare.ReadWrite, тому читач відкриває файл із сумісним режимом.
    private static string ReadSharedLog(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // ==================== 1. детектор ====================

    [Fact]
    public void Detector_Detects_Facts_In_Uk_Ru_En_All_Categories_And_Rejects_Noise()
    {
        var positive = new (string Text, string Category, string Contains)[]
        {
            // uk
            ("Я використовую Athlon 3000G і 8 ГБ RAM", MemorySuggestionCategories.Hardware, "Athlon 3000G"),
            ("Мій комп'ютер має 16 ГБ RAM", MemorySuggestionCategories.Hardware, "16 ГБ RAM"),
            ("Я працюю над проєктом NOMAD на .NET 10", MemorySuggestionCategories.Project, "NOMAD"),
            ("Я розробляю застосунок для обліку витрат", MemorySuggestionCategories.Project, "застосунок"),
            ("Я віддаю перевагу коротким відповідям", MemorySuggestionCategories.Preference, "коротким відповідям"),
            ("Мені подобається темна тема", MemorySuggestionCategories.Preference, "темна тема"),
            ("Завжди відповідай українською", MemorySuggestionCategories.Language, "українською"),
            ("Завжди формуй відповіді одним рядком", MemorySuggestionCategories.Workflow, "одним рядком"),
            ("Ніколи не використовуй PowerShell", MemorySuggestionCategories.Workflow, "PowerShell"),
            ("Мій проєкт повинен працювати офлайн", MemorySuggestionCategories.Constraint, "офлайн"),
            ("Я хочу навчитися писати тести", MemorySuggestionCategories.Goal, "писати тести"),
            ("Я планую створити власний локальний асистент", MemorySuggestionCategories.Goal, "асистент"),
            ("Я вирішив перейти на Linux", MemorySuggestionCategories.Decision, "Linux"),
            ("Я вмію програмувати на Python", MemorySuggestionCategories.Skill, "Python"),
            ("Мене звати Олександр", MemorySuggestionCategories.Profile, "Олександр"),
            ("Я працюю вчителем", MemorySuggestionCategories.Profile, "вчителем"),
            ("Я цікавлюся астрономією", MemorySuggestionCategories.Interest, "астрономією"),
            ("Я встановив Docker на Windows", MemorySuggestionCategories.Software, "Docker"),
            ("Я використовую Windows 11 та Visual Studio", MemorySuggestionCategories.Software, "Visual Studio"),
            ("Запам'ятай, що я люблю каву", MemorySuggestionCategories.Preference, "каву"),
            // ru
            ("Я использую Python и Docker", MemorySuggestionCategories.Software, "Python"),
            ("Я предпочитаю краткие ответы", MemorySuggestionCategories.Preference, "краткие ответы"),
            ("Мой компьютер: 16 ГБ RAM", MemorySuggestionCategories.Hardware, "16 ГБ RAM"),
            ("Я хочу выучить Rust", MemorySuggestionCategories.Goal, "Rust"),
            ("Всегда отвечай по-русски", MemorySuggestionCategories.Language, "русском"),
            // en
            ("I use Python and Docker", MemorySuggestionCategories.Software, "Python"),
            ("I prefer short answers", MemorySuggestionCategories.Preference, "short answers"),
            ("My computer has 16 GB RAM", MemorySuggestionCategories.Hardware, "16 GB RAM"),
            ("I'm working on a project called NOMAD", MemorySuggestionCategories.Project, "NOMAD"),
            ("Always use one-line commands", MemorySuggestionCategories.Workflow, "one-line"),
            ("I want to learn Rust", MemorySuggestionCategories.Goal, "Rust"),
            ("My goal is to build a local AI assistant", MemorySuggestionCategories.Goal, "local AI assistant"),
            ("I'm a .NET developer", MemorySuggestionCategories.Skill, ".NET developer"),
            ("My name is Alex", MemorySuggestionCategories.Profile, "Alex"),
            ("I prefer answers in English", MemorySuggestionCategories.Language, "English"),
            ("I decided to move to Linux", MemorySuggestionCategories.Decision, "Linux"),
            ("I'm interested in astronomy", MemorySuggestionCategories.Interest, "astronomy")
        };

        foreach (var (text, category, contains) in positive)
        {
            var result = MemoryFactDetector.Detect(text);
            Assert.False(result.PrivacyBlocked, text);
            var fact = Assert.Single(result.Facts, f => f.Content.Contains(contains, StringComparison.OrdinalIgnoreCase));
            Assert.True(fact.Category == category, $"'{text}': очікувалась категорія {category}, отримано {fact.Category} ({fact.Content})");
            Assert.Contains(fact.Confidence, MemoryConfidenceLevels.All);
            Assert.NotEqual(MemoryConfidenceLevels.Low, fact.Confidence);
            Assert.InRange(fact.Score, 0.5, 1.0);
            Assert.False(string.IsNullOrWhiteSpace(fact.SourceSentence));
            Assert.False(string.IsNullOrWhiteSpace(fact.Language));
            // Нормалізація: факт не зберігає текст повідомлення дослівно як «Я …».
            Assert.DoesNotContain("Я використовую Athlon 3000G і 8 ГБ RAM", fact.Content);
            Assert.False(fact.Content.StartsWith("Я ", StringComparison.OrdinalIgnoreCase), fact.Content);
            Assert.False(fact.Content.StartsWith("I ", StringComparison.OrdinalIgnoreCase), fact.Content);
            Assert.False(fact.Content.StartsWith("Мій ", StringComparison.OrdinalIgnoreCase), fact.Content);
            Assert.False(fact.Content.StartsWith("Мой ", StringComparison.OrdinalIgnoreCase), fact.Content);
        }

        // Негативні приклади: маркера недостатньо / службові повідомлення / питання / треті особи / припущення.
        var negatives = new[]
        {
            "Привіт", "Дякую", "Продовжуємо", "Що означає ця помилка?", "Ось результат виконання команди",
            "Поясни, що таке SQLite", "Мій друг використовує Python", "Можливо, я використовую Linux",
            "У мене є 2 кішки", "Так, добре", "Hello", "Thanks", "Continue", "What does this error mean?",
            "Explain what SQLite is", "My friend uses Python", "Maybe I use Linux", "> цитата: я використовую Linux",
            "Він сказав, що я використовую Linux", "I think I prefer Linux", "Щойно я використовував Python",
            "Я не запам'ятовуй мою пошту", "Don't remember that I use Linux", "Як мені налаштувати Docker?",
            "Скільки RAM у мого комп'ютера?", "Створи план підготовки домашнього сервера до роботи"
        };
        foreach (var text in negatives)
        {
            var result = MemoryFactDetector.Detect(text);
            Assert.True(result.Facts.Count == 0, $"'{text}' не має давати фактів, отримано: {string.Join(" | ", result.Facts.Select(f => f.Content))}");
        }

        // Дуже довге повідомлення не валить детектор і обробляється за обмежений час.
        var longText = "Я використовую Python. " + string.Join(" ", Enumerable.Repeat("текст", 3000));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var longResult = MemoryFactDetector.Detect(longText);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Детектор задовгий: {sw.ElapsedMilliseconds} мс");
        Assert.True(longResult.Facts.Count <= MemoryFactDetector.MaxFactsPerMessage);

        // Порожній/пробільний текст.
        Assert.Empty(MemoryFactDetector.Detect(null).Facts);
        Assert.Empty(MemoryFactDetector.Detect("   ").Facts);
    }

    // ==================== 2. конфіденційність (детектор) ====================

    [Fact]
    public void Detector_Privacy_Blocks_Secrets_Pins_Tokens_Keys_Cards_And_Banking()
    {
        var secrets = new[]
        {
            "Мій пароль: qwerty123",
            "Я використовую Python. Мій пароль: qwerty123",
            "Мій API ключ sk-abcdef1234567890abcdef",
            "Мій токен: abcdef1234567890",
            "Моя PIN-код 1234",
            "Мій 2FA код 123456",
            "Номер картки 4111 2222 3333 4444",
            "Мій IBAN UA123456789012345678901234567",
            "-----BEGIN PRIVATE KEY----- MIIEvQIBADANBgkqhkiG9w0BAQEFAASC",
            "Мій password = SuperSecret1",
            "Мій seed phrase: apple banana cherry delta echo foxtrot",
            "Мій CVV 123"
        };
        foreach (var text in secrets)
        {
            var result = MemoryFactDetector.Detect(text);
            Assert.True(result.PrivacyBlocked, $"Секрет не заблоковано: {text}");
            Assert.Empty(result.Facts);
            Assert.False(string.IsNullOrWhiteSpace(result.PrivacyReason));
        }
    }

    // ==================== 3. конфігурація ====================

    [Fact]
    public void Config_MemorySuggestions_Defaults_And_RequireUserApproval_CannotBeDisabled()
    {
        using var ws = new TestWorkspace("sug-cfg");
        ws.WriteBaseConfig();
        var paths = NomadPaths.Discover(ws.Root);
        var loaded = NomadConfigLoader.Load(paths);
        var cfg = loaded.Config.MemorySuggestions;
        Assert.True(cfg.Enabled);
        Assert.False(cfg.UseLocalLlm);
        Assert.False(cfg.UseEmbeddings);
        Assert.True(cfg.RequireUserApproval);
        Assert.True(cfg.DetectDuplicates);
        Assert.True(cfg.DetectConflicts);
        Assert.True(cfg.RespectMemoryRefusals);

        using var ws2 = new TestWorkspace("sug-cfg-bad");
        ws2.WriteBaseConfig();
        ws2.WriteLocalConfig("{ \"memorySuggestions\": { \"requireUserApproval\": false } }");
        var ex = Assert.Throws<NomadException>(() => NomadConfigLoader.Load(NomadPaths.Discover(ws2.Root)));
        Assert.Equal(NomadErrorCodes.ConfigValidationFailed, ex.Error.Code);
        Assert.Contains("requireUserApproval", ex.Error.Message);

        // Вимкнення детектора дозволене і не впливає на обов'язкове підтвердження.
        using var ws3 = new TestWorkspace("sug-cfg-off");
        ws3.WriteBaseConfig();
        ws3.WriteLocalConfig("{ \"memorySuggestions\": { \"enabled\": false } }");
        var off = NomadConfigLoader.Load(NomadPaths.Discover(ws3.Root)).Config.MemorySuggestions;
        Assert.False(off.Enabled);
        Assert.True(off.RequireUserApproval);
    }

    // ==================== 4. чат → DRAFT → підтвердження → MEMORY-01 ====================

    [Fact]
    public async Task Chat_CreatesDraftSuggestion_WithNotice_NoAutoApproval_ApproveCreatesApprovedMemory()
    {
        await using var h = await Host.StartAsync("sug-chat");
        Assert.Equal(0, await h.MemoryCountAsync());

        // Сценарій 1: новий факт із повідомлення користувача.
        using var chat = await h.PostMessageAsync("Я використовую Athlon 3000G і 8 ГБ RAM");
        var am = chat.RootElement.GetProperty("assistantMessage");
        var meta = am.GetProperty("meta");
        Assert.False(string.IsNullOrWhiteSpace(am.GetProperty("content").GetString()));
        Assert.Equal("base", meta.GetProperty("mode").GetString());
        Assert.Contains("пам'ят", meta.GetProperty("memorySuggestionNotice").GetString(), StringComparison.OrdinalIgnoreCase);
        var ids = meta.GetProperty("memorySuggestionIds").EnumerateArray().Select(e => e.GetString()!).ToList();
        var sugId = Assert.Single(ids);
        Assert.StartsWith("sug_", sugId);

        // Пропозиція — DRAFT; підтвердженої пам'яті немає; у контекст LLM нічого не потрапило.
        var list = await h.ListSuggestionsAsync();
        var sug = Assert.Single(list.EnumerateArray());
        Assert.Equal(sugId, sug.GetProperty("id").GetString());
        Assert.Equal("DRAFT", sug.GetProperty("status").GetString());
        Assert.Equal("HARDWARE", sug.GetProperty("category").GetString());
        Assert.Equal("HIGH", sug.GetProperty("confidence").GetString());
        Assert.Equal("user_message", sug.GetProperty("sourceType").GetString());
        Assert.Equal(chat.RootElement.GetProperty("userMessage").GetProperty("id").GetString(), sug.GetProperty("sourceMessageId").GetString());
        Assert.Equal("Я використовую Athlon 3000G і 8 ГБ RAM", sug.GetProperty("sourceText").GetString());
        Assert.Equal("USER", sug.GetProperty("targetMemoryCategory").GetString());
        Assert.Equal(0, await h.MemoryCountAsync());
        using (var ctx = await h.GetOkAsync("/api/memory/context?q=Athlon"))
        {
            Assert.Equal(0, ctx.RootElement.GetProperty("items").GetArrayLength());
            Assert.DoesNotContain("Athlon", ctx.RootElement.GetRawText());
        }
        using (var full = await h.GetOkAsync("/api/memory/suggestions/" + sugId))
        {
            Assert.Equal("DRAFT", full.RootElement.GetProperty("status").GetString());
            Assert.Contains("Athlon 3000G", full.RootElement.GetProperty("content").GetString());
        }

        // Повторне надсилання того самого повідомлення не створює другу DRAFT-пропозицію.
        using (var again = await h.PostMessageAsync("Я використовую Athlon 3000G і 8 ГБ RAM"))
        {
            var againMeta = Meta(again);
            Assert.False(againMeta.TryGetProperty("memorySuggestionIds", out _));
        }
        Assert.Single((await h.ListSuggestionsAsync()).EnumerateArray());

        // Редагування не є затвердженням.
        using (var edited = await h.SendOkAsync(HttpMethod.Patch, "/api/memory/suggestions/" + sugId,
                   new { content = "Користувач використовує Athlon 3000G і 8 ГБ RAM (домашній ПК)", category = "HARDWARE" }))
        {
            Assert.Equal("DRAFT", edited.RootElement.GetProperty("status").GetString());
            Assert.Contains("домашній ПК", edited.RootElement.GetProperty("content").GetString());
        }
        Assert.Equal(0, await h.MemoryCountAsync());

        // Підтвердження користувачем → APPROVED + запис MEMORY-01 APPROVED + CONFIRMED.
        using (var approved = await h.PostOkAsync("/api/memory/suggestions/" + sugId + "/approve", new { }))
        {
            Assert.Equal("APPROVED", approved.RootElement.GetProperty("status").GetString());
            Assert.False(string.IsNullOrWhiteSpace(approved.RootElement.GetProperty("decisionAt").GetString()));
            var memId = approved.RootElement.GetProperty("memoryId").GetString()!;
            Assert.StartsWith("mem_", memId);
            using var mem = await h.GetOkAsync("/api/memory/" + memId);
            Assert.Equal("APPROVED", mem.RootElement.GetProperty("status").GetString());
            Assert.Equal("CONFIRMED", mem.RootElement.GetProperty("reliability").GetString());
            Assert.Equal("USER", mem.RootElement.GetProperty("category").GetString());
            Assert.Equal("memory_suggestion", mem.RootElement.GetProperty("source").GetString());
            Assert.Equal(sugId, mem.RootElement.GetProperty("sourceRef").GetString());
            Assert.Contains("Athlon 3000G", mem.RootElement.GetProperty("content").GetString());
            Assert.Equal(chat.RootElement.GetProperty("userMessage").GetProperty("id").GetString(), mem.RootElement.GetProperty("messageId").GetString());
        }
        Assert.Equal(1, await h.MemoryCountAsync());

        // Тепер факт доступний у контексті пам'яті (лише APPROVED).
        using (var ctx = await h.GetOkAsync("/api/memory/context?q=Athlon"))
        {
            Assert.True(ctx.RootElement.GetProperty("items").GetArrayLength() >= 1);
            Assert.Contains("Athlon 3000G", ctx.RootElement.GetRawText());
        }

        // Повторне підтвердження захищене: 409, дублікат запису пам'яті не створюється.
        using (var second = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/" + sugId + "/approve", new { }))
        {
            Assert.Equal(HttpStatusCode.Conflict, second.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionAlreadyDecided, ErrorCode(second.Body));
        }
        using (var rejectAfter = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/" + sugId + "/reject", new { }))
        {
            Assert.Equal(HttpStatusCode.Conflict, rejectAfter.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionAlreadyDecided, ErrorCode(rejectAfter.Body));
        }
        Assert.Equal(1, await h.MemoryCountAsync());

        // Orchestrator і компонент системи честно показують READY та лічильники (без приватного вмісту).
        using (var orch = await h.GetOkAsync("/api/orchestrator/status"))
        {
            Assert.Equal("READY", orch.RootElement.GetProperty("memorySuggestions").GetString());
            Assert.Contains("Memory Suggestions — READY", orch.RootElement.GetProperty("memorySuggestionsDetail").GetString());
            Assert.Contains("APPROVED 1", orch.RootElement.GetProperty("memorySuggestionsDetail").GetString());
            Assert.DoesNotContain("Athlon", orch.RootElement.GetRawText());
        }
        using (var status = await h.GetOkAsync("/status"))
        {
            var comp = status.RootElement.GetProperty("components").EnumerateArray()
                .First(c => c.GetProperty("name").GetString() == "memory-suggestions");
            Assert.Equal("READY", comp.GetProperty("status").GetString());
            Assert.Contains("ADVANCED-01C", comp.GetProperty("detail").GetString());
            Assert.DoesNotContain("Athlon", status.RootElement.GetRawText());
        }
    }

    // ==================== 5. API життєвий цикл, помилки, валідація ====================

    [Fact]
    public async Task Api_Suggestions_Lifecycle_Reject_Allow_Validation_And_Errors()
    {
        await using var h = await Host.StartAsync("sug-api");

        // Порожнє повідомлення не ламає систему і не створює пропозицій.
        using (var empty = await h.SendAnyAsync(HttpMethod.Post, "/api/messages", new { text = "   " }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, empty.Status);
            Assert.Equal(NomadErrorCodes.MessageEmpty, ErrorCode(empty.Body));
        }
        Assert.Empty((await h.ListSuggestionsAsync()).EnumerateArray());

        // Невідомий id → 404.
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, "/api/memory/suggestions/sug_missing", null),
                     (HttpMethod.Patch, "/api/memory/suggestions/sug_missing", new { content = "x" }),
                     (HttpMethod.Post, "/api/memory/suggestions/sug_missing/approve", new { }),
                     (HttpMethod.Post, "/api/memory/suggestions/sug_missing/reject", new { })
                 })
        {
            var res = await h.SendAnyAsync(method, path, body);
            Assert.Equal(HttpStatusCode.NotFound, res.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionNotFound, ErrorCode(res.Body));
        }

        // Некоректний статус у фільтрі → 400.
        using (var bad = await h.SendAnyAsync(HttpMethod.Get, "/api/memory/suggestions?status=BOGUS"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionInvalidStatus, ErrorCode(bad.Body));
        }

        // Створюємо дві пропозиції.
        using (await h.PostMessageAsync("Я встановив Docker на Windows"))
        using (await h.PostMessageAsync("Я віддаю перевагу коротким відповідям"))
        { }
        var all = await h.ListSuggestionsAsync();
        Assert.Equal(2, all.GetArrayLength());
        var software = all.EnumerateArray().First(s => s.GetProperty("category").GetString() == "SOFTWARE");
        var pref = all.EnumerateArray().First(s => s.GetProperty("category").GetString() == "PREFERENCE");
        var softId = software.GetProperty("id").GetString()!;
        var prefId = pref.GetProperty("id").GetString()!;

        // Фільтр за статусом.
        Assert.Equal(2, (await h.ListSuggestionsAsync("status=DRAFT")).GetArrayLength());
        Assert.Empty((await h.ListSuggestionsAsync("status=APPROVED")).EnumerateArray());
        Assert.Empty((await h.ListSuggestionsAsync("conflicts=true")).EnumerateArray());

        // Редагування: некоректна категорія → 400; порожній текст → 400; секрет → 400 MemorySecretRejected; тіло без полів → 400.
        using (var badCat = await h.SendAnyAsync(HttpMethod.Patch, "/api/memory/suggestions/" + softId, new { category = "BOGUS" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badCat.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionInvalid, ErrorCode(badCat.Body));
        }
        using (var emptyText = await h.SendAnyAsync(HttpMethod.Patch, "/api/memory/suggestions/" + softId, new { content = "  " }))
            Assert.Equal(HttpStatusCode.BadRequest, emptyText.Status);
        using (var secret = await h.SendAnyAsync(HttpMethod.Patch, "/api/memory/suggestions/" + softId, new { content = "Мій пароль: qwerty123" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, secret.Status);
            Assert.Equal(NomadErrorCodes.MemorySecretRejected, ErrorCode(secret.Body));
        }
        using (var noFields = await h.SendAnyAsync(HttpMethod.Patch, "/api/memory/suggestions/" + softId, new { }))
            Assert.Equal(HttpStatusCode.BadRequest, noFields.Status);
        using (var notJson = await h.SendAnyAsync(HttpMethod.Patch, "/api/memory/suggestions/" + softId, "not-an-object"))
            Assert.Equal(HttpStatusCode.BadRequest, notJson.Status);

        // Відхилення: статус REJECTED, пам'ять не створено; повторне відхилення ідемпотентне.
        using (var rejected = await h.PostOkAsync("/api/memory/suggestions/" + prefId + "/reject", new { reason = "test" }))
        {
            Assert.Equal("REJECTED", rejected.RootElement.GetProperty("status").GetString());
            Assert.Equal("test", rejected.RootElement.GetProperty("decisionReason").GetString());
        }
        using (var again = await h.PostOkAsync("/api/memory/suggestions/" + prefId + "/reject", new { }))
            Assert.Equal("REJECTED", again.RootElement.GetProperty("status").GetString());
        using (var approveRejected = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/" + prefId + "/approve", new { }))
        {
            Assert.Equal(HttpStatusCode.Conflict, approveRejected.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionAlreadyDecided, ErrorCode(approveRejected.Body));
        }
        using (var editRejected = await h.SendAnyAsync(HttpMethod.Patch, "/api/memory/suggestions/" + prefId, new { content = "інший текст" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, editRejected.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionAlreadyDecided, ErrorCode(editRejected.Body));
        }
        Assert.Equal(0, await h.MemoryCountAsync());

        // Дозволити знову (лише для REJECTED); для DRAFT — 400.
        using (var allowDraft = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/" + softId + "/allow", new { }))
            Assert.Equal(HttpStatusCode.BadRequest, allowDraft.Status);
        using (var allowed = await h.PostOkAsync("/api/memory/suggestions/" + prefId + "/allow", new { }))
            Assert.Equal("REJECTED", allowed.RootElement.GetProperty("status").GetString());

        // Повторне надсилання після allow створює нову DRAFT (відмову знято).
        using (await h.PostMessageAsync("Я віддаю перевагу коротким відповідям")) { }
        var afterAllow = await h.ListSuggestionsAsync("status=DRAFT");
        Assert.Equal(2, afterAllow.GetArrayLength());
        Assert.Contains(afterAllow.EnumerateArray(), s => s.GetProperty("category").GetString() == "PREFERENCE");

        // Підтвердження software-пропозиції через approve без тіла (порожнє тіло допустиме).
        using (var approved = await h.PostOkAsync("/api/memory/suggestions/" + softId + "/approve", new { }))
            Assert.Equal("APPROVED", approved.RootElement.GetProperty("status").GetString());

        // Конфліктний approve без дії → 409 із чітким кодом (перевіряється у тесті конфліктів).
        // Список конфліктів доступний окремим маршрутом.
        using (var conflicts = await h.GetOkAsync("/api/memory/conflicts"))
            Assert.True(conflicts.RootElement.TryGetProperty("count", out _));
        using (var conflicts2 = await h.GetOkAsync("/api/memory/suggestions/conflicts"))
            Assert.True(conflicts2.RootElement.TryGetProperty("count", out _));

        // Некоректний conflictAction для пропозиції без конфлікту → 400.
        var newPrefId = afterAllow.EnumerateArray().First(s => s.GetProperty("category").GetString() == "PREFERENCE").GetProperty("id").GetString()!;
        using (var badAction = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/" + newPrefId + "/approve", new { conflictAction = "replace" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badAction.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionInvalid, ErrorCode(badAction.Body));
        }

        // Відмова категорії через API.
        using (var refuse = await h.PostOkAsync("/api/memory/suggestions/categories/refuse", new { category = "INTEREST" }))
            Assert.True(refuse.RootElement.GetProperty("refused").GetBoolean());
        using (var sum = await h.GetOkAsync("/api/memory/suggestions/summary"))
            Assert.Contains("INTEREST", sum.RootElement.GetProperty("refusedCategories").EnumerateArray().Select(e => e.GetString()));
        using (await h.PostMessageAsync("Я цікавлюся астрономією")) { }
        Assert.DoesNotContain((await h.ListSuggestionsAsync()).EnumerateArray(), s => s.GetProperty("category").GetString() == "INTEREST");
        using (var allowCat = await h.PostOkAsync("/api/memory/suggestions/categories/allow", new { category = "INTEREST" }))
            Assert.True(allowCat.RootElement.GetProperty("removed").GetBoolean());
        using (await h.PostMessageAsync("Я цікавлюся астрономією")) { }
        Assert.Contains((await h.ListSuggestionsAsync()).EnumerateArray(), s => s.GetProperty("category").GetString() == "INTEREST");

        // Некоректні вхідні дані категорії.
        using (var badCatRefuse = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/categories/refuse", new { category = "NOPE" }))
            Assert.Equal(HttpStatusCode.BadRequest, badCatRefuse.Status);
        using (var noCat = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/categories/refuse", new { }))
            Assert.Equal(HttpStatusCode.BadRequest, noCat.Status);
    }

    // ==================== 6. відмови ====================

    [Fact]
    public async Task Refusals_RejectedFact_NotReproposed_UntilAllowed_AndCategoryRefusal_Persists()
    {
        await using var h = await Host.StartAsync("sug-refusal");

        // Відхилений факт не пропонується повторно на кожне повідомлення.
        using (await h.PostMessageAsync("Я люблю каву")) { }
        var first = Assert.Single((await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray());
        var id = first.GetProperty("id").GetString()!;
        using (await h.PostOkAsync("/api/memory/suggestions/" + id + "/reject", new { })) { }

        foreach (var repeat in new[] { "Я люблю каву", "Я люблю каву", "Дякую" })
        {
            using var chat = await h.PostMessageAsync(repeat);
            Assert.False(Meta(chat).TryGetProperty("memorySuggestionIds", out _));
        }
        Assert.Single((await h.ListSuggestionsAsync()).EnumerateArray());
        Assert.Equal("REJECTED", (await h.ListSuggestionsAsync()).EnumerateArray().Single().GetProperty("status").GetString());
        Assert.Equal(0, await h.MemoryCountAsync());

        // Явний дозвіл знімає відмову: факт знову пропонується.
        using (await h.PostOkAsync("/api/memory/suggestions/" + id + "/allow", new { })) { }
        using (var again = await h.PostMessageAsync("Я люблю каву"))
            Assert.True(Meta(again).TryGetProperty("memorySuggestionIds", out _));
        Assert.Equal(2, (await h.ListSuggestionsAsync()).GetArrayLength());
        // Відхиляємо нову DRAFT-пропозицію, щоб перевірити збереження відмови після перезапуску.
        var secondId = (await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray().Single().GetProperty("id").GetString()!;
        using (await h.PostOkAsync("/api/memory/suggestions/" + secondId + "/reject", new { })) { }

        // Заборона категорії: нові факти категорії не пропонуються; інші категорії працюють.
        using (await h.PostMessageAsync("/memory refuse-category HARDWARE")) { }
        using (var blocked = await h.PostMessageAsync("У мене є 16 ГБ RAM"))
            Assert.False(Meta(blocked).TryGetProperty("memorySuggestionIds", out _));
        using (var allowed = await h.PostMessageAsync("Я цікавлюся астрономією"))
            Assert.True(Meta(allowed).TryGetProperty("memorySuggestionIds", out _));

        // Відмова користувача в повідомленні («не запам'ятовуй …») — пропозиція не створюється.
        using (var refuseMsg = await h.PostMessageAsync("Не запам'ятовуй, що я люблю чай"))
            Assert.False(Meta(refuseMsg).TryGetProperty("memorySuggestionIds", out _));

        // Після перезапуску заборона категорії та відмови зберігаються.
        var root = h.Ws.Root;
        await h.Api.StopAsync();
        using var app2 = NomadApplication.Create(root, applyCpuLimit: false);
        Assert.True(app2.MemorySuggestions!.IsCategoryRefused("HARDWARE"));
        Assert.Contains("HARDWARE", app2.MemorySuggestions.ListRefusedCategories());
        Assert.True(app2.Memory.IsRefused("Користувач любить каву"));
        var outcome = app2.MemorySuggestions.DetectAndPropose("У мене є 16 ГБ RAM", null, null);
        Assert.False(outcome.CreatedAny);
        Assert.Equal("category_refused", outcome.SkipReason);
        var refusedOutcome = app2.MemorySuggestions.DetectAndPropose("Я люблю каву", null, null);
        Assert.False(refusedOutcome.CreatedAny);
        Assert.Equal("refused", refusedOutcome.SkipReason);
    }

    // ==================== 7. дублікати ====================

    [Fact]
    public async Task Duplicates_Exact_Normalized_ApprovedMemory_And_Rejected_AreNotDuplicated()
    {
        await using var h = await Host.StartAsync("sug-dup");

        // Перший факт → DRAFT.
        using (await h.PostMessageAsync("Я використовую Athlon 3000G і 8 ГБ RAM")) { }
        var draft = Assert.Single((await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray());
        var draftId = draft.GetProperty("id").GetString()!;

        // Точний повтор і нормалізований варіант (інший сполучник) не створюють нову DRAFT.
        using (var exact = await h.PostMessageAsync("Я використовую Athlon 3000G і 8 ГБ RAM"))
            Assert.False(Meta(exact).TryGetProperty("memorySuggestionIds", out _));
        using (var variant = await h.PostMessageAsync("Я використовую Athlon 3000G та 8 ГБ RAM"))
            Assert.False(Meta(variant).TryGetProperty("memorySuggestionIds", out _));
        Assert.Single((await h.ListSuggestionsAsync()).EnumerateArray());
        var dupOutcome = h.Suggestions.DetectAndPropose("Я використовую Athlon 3000G та 8 ГБ RAM", null, null);
        Assert.False(dupOutcome.CreatedAny);
        Assert.NotNull(dupOutcome.DuplicateOfExisting);
        Assert.Equal(draftId, dupOutcome.DuplicateOfExisting!.Id);
        Assert.StartsWith("duplicate:suggestion:", dupOutcome.SkipReason);

        // Підтверджений факт: та сама інформація більше не пропонується.
        using (await h.PostOkAsync("/api/memory/suggestions/" + draftId + "/approve", new { })) { }
        using (var afterApprove = await h.PostMessageAsync("Я використовую Athlon 3000G і 8 ГБ RAM"))
            Assert.False(Meta(afterApprove).TryGetProperty("memorySuggestionIds", out _));
        var memDup = h.Suggestions.DetectAndPropose("Я використовую Athlon 3000G та 8 ГБ RAM", null, null);
        Assert.False(memDup.CreatedAny);
        Assert.StartsWith("duplicate:memory:", memDup.SkipReason);
        Assert.Equal(1, await h.MemoryCountAsync());

        // Новий факт, відредагований до тексту підтвердженої пам'яті: позначається як дублікат і не затверджується.
        using (await h.PostMessageAsync("Я віддаю перевагу коротким відповідям")) { }
        var pref = (await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray().Single();
        var prefId = pref.GetProperty("id").GetString()!;
        using (var edited = await h.SendOkAsync(HttpMethod.Patch, "/api/memory/suggestions/" + prefId,
                   new { content = "Користувач використовує Athlon 3000G і 8 ГБ RAM" }))
        {
            Assert.Equal("DRAFT", edited.RootElement.GetProperty("status").GetString());
            Assert.False(edited.RootElement.TryGetProperty("duplicateOf", out var dupProp) && dupProp.ValueKind == JsonValueKind.Null);
            Assert.NotNull(edited.RootElement.GetProperty("duplicateOf").GetString());
            Assert.Contains("memory", edited.RootElement.GetProperty("duplicateKind").GetString());
        }
        using (var approveDup = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/" + prefId + "/approve", new { }))
        {
            Assert.Equal(HttpStatusCode.Conflict, approveDup.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionDuplicate, ErrorCode(approveDup.Body));
        }
        Assert.Equal(1, await h.MemoryCountAsync());

        // Відхилена пропозиція не створюється повторно (поки відмову не знято явно).
        using (await h.PostMessageAsync("Я цікавлюся астрономією")) { }
        var interest = (await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray()
            .First(s => s.GetProperty("category").GetString() == "INTEREST");
        using (await h.PostOkAsync("/api/memory/suggestions/" + interest.GetProperty("id").GetString() + "/reject", new { })) { }
        // Відмова має пріоритет над детектором і дублікатами: факт не пропонується повторно (поки відмову не знято явно).
        var afterReject = h.Suggestions.DetectAndPropose("Я цікавлюся астрономією", null, null);
        Assert.False(afterReject.CreatedAny);
        Assert.Equal("refused", afterReject.SkipReason);
        Assert.Single((await h.ListSuggestionsAsync("status=REJECTED")).EnumerateArray());

        // Відредагована DRAFT з текстом іншої DRAFT → 409 MemorySuggestionDuplicate (UNIQUE активних DRAFT).
        using (await h.PostMessageAsync("Я хочу навчитися писати тести")) { }
        using (await h.PostMessageAsync("Я вирішив перейти на Linux")) { }
        var drafts = (await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray().ToList();
        var goal = drafts.First(s => s.GetProperty("category").GetString() == "GOAL");
        var decision = drafts.First(s => s.GetProperty("category").GetString() == "DECISION");
        using (var conflictEdit = await h.SendAnyAsync(HttpMethod.Patch, "/api/memory/suggestions/" + decision.GetProperty("id").GetString(),
                   new { content = goal.GetProperty("content").GetString() }))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflictEdit.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionDuplicate, ErrorCode(conflictEdit.Body));
        }
    }

    // ==================== 8. конфлікти: дії ====================

    [Fact]
    public async Task Conflicts_Detected_NoAutoOverwrite_KeepOld_Replace_KeepBoth()
    {
        await using var h = await Host.StartAsync("sug-conflict");

        // Старий підтверджений факт: 8 ГБ RAM.
        using (await h.PostMessageAsync("Я використовую Athlon 3000G і 8 ГБ RAM")) { }
        var oldSug = Assert.Single((await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray());
        using var oldApproved = await h.PostOkAsync("/api/memory/suggestions/" + oldSug.GetProperty("id").GetString() + "/approve", new { });
        var oldMemId = oldApproved.RootElement.GetProperty("memoryId").GetString()!;

        // Новий факт із іншим значенням RAM → DRAFT із позначкою конфлікту, старий запис не змінюється.
        using (var conflictChat = await h.PostMessageAsync("У мене є 24 ГБ RAM"))
        {
            Assert.True(Meta(conflictChat).TryGetProperty("memorySuggestionIds", out _));
        }
        var conflict = (await h.ListSuggestionsAsync("conflicts=true")).EnumerateArray().Single();
        var conflictId = conflict.GetProperty("id").GetString()!;
        Assert.Equal("DRAFT", conflict.GetProperty("status").GetString());
        Assert.Equal(oldMemId, conflict.GetProperty("conflictWith").GetString());
        Assert.Contains("24", conflict.GetProperty("conflictReason").GetString());
        Assert.Contains("8", conflict.GetProperty("conflictReason").GetString());
        Assert.Contains("Athlon 3000G", conflict.GetProperty("conflictOldFact").GetString());
        using (var oldMem = await h.GetOkAsync("/api/memory/" + oldMemId))
            Assert.Equal("APPROVED", oldMem.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, await h.MemoryCountAsync());

        // Підтвердження без дії заборонене: 409, пам'ять не змінена.
        using (var noAction = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/" + conflictId + "/approve", new { }))
        {
            Assert.Equal(HttpStatusCode.Conflict, noAction.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionConflictActionRequired, ErrorCode(noAction.Body));
            Assert.Contains("keep_old", noAction.Body.RootElement.GetProperty("error").GetProperty("message").GetString());
        }
        // Некоректна дія → 400.
        using (var badAction = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/" + conflictId + "/approve", new { conflictAction = "overwrite_all" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badAction.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionInvalid, ErrorCode(badAction.Body));
        }
        Assert.Equal(1, await h.MemoryCountAsync());

        // keep_old: пропозиція REJECTED, старий факт лишається APPROVED, новий запис не створено.
        using (var keepOld = await h.PostOkAsync("/api/memory/suggestions/" + conflictId + "/approve", new { conflictAction = "keep_old" }))
        {
            Assert.Equal("REJECTED", keepOld.RootElement.GetProperty("status").GetString());
            Assert.Equal("keep_old", keepOld.RootElement.GetProperty("decisionReason").GetString());
        }
        using (var oldMem = await h.GetOkAsync("/api/memory/" + oldMemId))
            Assert.Equal("APPROVED", oldMem.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, await h.MemoryCountAsync());

        // replace: новий факт замінює старий лише за явним підтвердженням (атомарно).
        using (await h.PostMessageAsync("У мене є 32 ГБ RAM")) { }
        var replaceSug = (await h.ListSuggestionsAsync("conflicts=true")).EnumerateArray().Single();
        var replaceId = replaceSug.GetProperty("id").GetString()!;
        using (var replaced = await h.PostOkAsync("/api/memory/suggestions/" + replaceId + "/approve", new { conflictAction = "replace" }))
        {
            Assert.Equal("APPROVED", replaced.RootElement.GetProperty("status").GetString());
            var newMemId = replaced.RootElement.GetProperty("memoryId").GetString()!;
            Assert.NotEqual(oldMemId, newMemId);
            using var newMem = await h.GetOkAsync("/api/memory/" + newMemId);
            Assert.Equal("APPROVED", newMem.RootElement.GetProperty("status").GetString());
            Assert.Contains("32", newMem.RootElement.GetProperty("content").GetString());
        }
        using (var oldMem = await h.GetOkAsync("/api/memory/" + oldMemId))
            Assert.Equal("REJECTED", oldMem.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, await h.MemoryCountAsync()); // старий лишився в історії як REJECTED, новий APPROVED

        // keep_both: обидва факти APPROVED.
        using (await h.PostMessageAsync("У мене є 16 ГБ RAM")) { }
        var bothSug = (await h.ListSuggestionsAsync("conflicts=true")).EnumerateArray().Single();
        var bothId = bothSug.GetProperty("id").GetString()!;
        using (var both = await h.PostOkAsync("/api/memory/suggestions/" + bothId + "/approve", new { conflictAction = "keep_both" }))
        {
            Assert.Equal("APPROVED", both.RootElement.GetProperty("status").GetString());
            var bothMemId = both.RootElement.GetProperty("memoryId").GetString()!;
            using var mem = await h.GetOkAsync("/api/memory/" + bothMemId);
            Assert.Equal("APPROVED", mem.RootElement.GetProperty("status").GetString());
        }
        using (var list = await h.GetOkAsync("/api/memory?status=APPROVED"))
            Assert.Equal(2, list.RootElement.GetProperty("count").GetInt32());

        // Заміна, коли старий запис уже не APPROVED: 409 ConflictTargetMissing, новий запис не створюється.
        using (await h.PostMessageAsync("У мене є 64 ГБ RAM")) { }
        var stale = (await h.ListSuggestionsAsync("conflicts=true")).EnumerateArray().First();
        var staleId = stale.GetProperty("id").GetString()!;
        var oldTarget = stale.GetProperty("conflictWith").GetString()!;
        // Змінюємо статус цілі в обхід сервісу (імітація паралельної зміни) і перевіряємо атомарність.
        using (var cn = new SqliteConnection($"Data Source={h.App.Paths.DatabasePath};Pooling=False"))
        {
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "UPDATE memory_drafts SET status='REJECTED' WHERE id=$id;";
            cmd.Parameters.AddWithValue("$id", oldTarget);
            cmd.ExecuteNonQuery();
        }
        var beforeCount = await h.MemoryCountAsync();
        using (var missing = await h.SendAnyAsync(HttpMethod.Post, "/api/memory/suggestions/" + staleId + "/approve", new { conflictAction = "replace" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, missing.Status);
            Assert.Equal(NomadErrorCodes.MemorySuggestionConflictTargetMissing, ErrorCode(missing.Body));
        }
        Assert.Equal(beforeCount, await h.MemoryCountAsync());
        using (var stillDraft = await h.GetOkAsync("/api/memory/suggestions/" + staleId))
            Assert.Equal("DRAFT", stillDraft.RootElement.GetProperty("status").GetString());
    }

    // ==================== 9. конфлікти: мова, вимоги проєкту, інший пристрій ====================

    [Fact]
    public async Task Conflicts_LanguageChange_ProjectRequirement_And_OtherDevice_AskForClarification()
    {
        await using var h = await Host.StartAsync("sug-conflict2");

        // Мовне вподобання: українська → англійська.
        using (await h.PostMessageAsync("Завжди відповідай українською", "uk")) { }
        var langSug = (await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray()
            .Single(s => s.GetProperty("category").GetString() == "LANGUAGE");
        using (await h.PostOkAsync("/api/memory/suggestions/" + langSug.GetProperty("id").GetString() + "/approve", new { })) { }

        using (await h.PostMessageAsync("I prefer answers in English", "en")) { }
        var langConflict = (await h.ListSuggestionsAsync("conflicts=true")).EnumerateArray()
            .Single(s => s.GetProperty("category").GetString() == "LANGUAGE");
        Assert.Contains("Зміна мовного вподобання", langConflict.GetProperty("conflictReason").GetString());
        Assert.Contains("українська", langConflict.GetProperty("conflictReason").GetString());
        Assert.Contains("англійська", langConflict.GetProperty("conflictReason").GetString());

        // Вимога проєкту: .NET 10 → .NET 9.
        using (await h.PostMessageAsync("Я працюю над проєктом NOMAD на .NET 10", "uk")) { }
        var projSug = (await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray()
            .Single(s => s.GetProperty("category").GetString() == "PROJECT");
        using (await h.PostOkAsync("/api/memory/suggestions/" + projSug.GetProperty("id").GetString() + "/approve", new { })) { }

        using (await h.PostMessageAsync("Мій проєкт NOMAD потрібно перевести на .NET 9", "uk")) { }
        var projConflict = (await h.ListSuggestionsAsync("conflicts=true")).EnumerateArray()
            .Single(s => s.GetProperty("category").GetString() == "PROJECT");
        Assert.Contains(".NET 10", projConflict.GetProperty("conflictReason").GetString());
        Assert.Contains(".NET 9", projConflict.GetProperty("conflictReason").GetString());

        // Інший пристрій: не автоматичний конфлікт-перезапис, а уточнення.
        using (await h.PostMessageAsync("Я використовую Athlon 3000G і 8 ГБ RAM", "uk")) { }
        var hwSug = (await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray()
            .Single(s => s.GetProperty("category").GetString() == "HARDWARE");
        using (await h.PostOkAsync("/api/memory/suggestions/" + hwSug.GetProperty("id").GetString() + "/approve", new { })) { }

        using (await h.PostMessageAsync("Мій другий комп'ютер має 16 ГБ RAM", "uk")) { }
        var deviceConflict = (await h.ListSuggestionsAsync("conflicts=true")).EnumerateArray()
            .Single(s => s.GetProperty("category").GetString() == "HARDWARE");
        Assert.Contains("інший пристрій", deviceConflict.GetProperty("conflictReason").GetString());
        Assert.Contains("уточнення", deviceConflict.GetProperty("conflictReason").GetString());
        // Старий факт не перезаписано.
        using (var ctx = await h.GetOkAsync("/api/memory/context?q=Athlon"))
            Assert.Contains("Athlon 3000G", ctx.RootElement.GetRawText());
    }

    // ==================== 10. CLI ====================

    [Fact]
    public async Task Cli_MemorySuggestionCommands_And_LegacyMemoryCommands_StayCompatible()
    {
        await using var h = await Host.StartAsync("sug-cli");

        // Команда /memory suggestions без пропозицій.
        using (var empty = await h.PostMessageAsync("/memory suggestions"))
        {
            var c = empty.RootElement.GetProperty("command");
            Assert.Equal("memory_suggestions", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            Assert.Contains("DRAFT", c.GetProperty("text").GetString());
        }

        // Повідомлення створює пропозицію; /memory suggestions її показує.
        using (await h.PostMessageAsync("Я використовую Athlon 3000G і 8 ГБ RAM")) { }
        using (var list = await h.PostMessageAsync("/memory suggestions"))
        {
            var c = list.RootElement.GetProperty("command");
            Assert.Equal("memory_suggestions", c.GetProperty("action").GetString());
            var text = c.GetProperty("text").GetString()!;
            Assert.Contains("DRAFT", text);
            Assert.Contains("HARDWARE", text);
            Assert.Contains("Athlon", text);
            Assert.Equal(1, c.GetProperty("suggestions").GetArrayLength());
        }
        var id = (await h.ListSuggestionsAsync()).EnumerateArray().Single().GetProperty("id").GetString()!;

        // /memory suggestion <id> — деталі + джерело.
        using (var show = await h.PostMessageAsync("/memory suggestion " + id))
        {
            var c = show.RootElement.GetProperty("command");
            Assert.Equal("memory_suggestion", c.GetProperty("action").GetString());
            Assert.Contains("Я використовую Athlon 3000G", c.GetProperty("text").GetString());
            Assert.Equal(id, c.GetProperty("suggestion").GetProperty("id").GetString());
        }

        // /memory edit <id> <текст> — редагування, статус лишається DRAFT.
        using (var edit = await h.PostMessageAsync("/memory edit " + id + " Користувач використовує Athlon 3000G і 8 ГБ RAM"))
        {
            var c = edit.RootElement.GetProperty("command");
            Assert.Equal("memory_suggestion_edit", c.GetProperty("action").GetString());
            Assert.Equal("DRAFT", c.GetProperty("suggestion").GetProperty("status").GetString());
            Assert.Equal(0, await h.MemoryCountAsync());
        }

        // /memory approve <id> — створює запис пам'яті.
        using (var approve = await h.PostMessageAsync("/memory approve " + id))
        {
            var c = approve.RootElement.GetProperty("command");
            Assert.Equal("memory_suggestion_approve", c.GetProperty("action").GetString());
            Assert.Equal("APPROVED", c.GetProperty("suggestion").GetProperty("status").GetString());
            Assert.Contains("APPROVED", c.GetProperty("text").GetString());
        }
        var memId = (await h.ListSuggestionsAsync()).EnumerateArray().Single().GetProperty("memoryId").GetString()!;
        Assert.Equal(1, await h.MemoryCountAsync());

        // Сумісність із наявними командами пам'яті: /memory list, show, add, approve, reject, delete.
        using (var listMem = await h.PostMessageAsync("/memory list"))
            Assert.Contains(memId, listMem.RootElement.GetProperty("command").GetProperty("text").GetString());
        string manualId;
        using (var add = await h.PostMessageAsync("/memory add USER Користувач любить музику"))
        {
            Assert.Equal("memory_add", add.RootElement.GetProperty("command").GetProperty("action").GetString());
            manualId = add.RootElement.GetProperty("command").GetProperty("memory").GetProperty("id").GetString()!;
        }
        using (var approveManual = await h.PostMessageAsync("/memory approve " + manualId))
            Assert.Equal("APPROVED", approveManual.RootElement.GetProperty("command").GetProperty("memory").GetProperty("status").GetString());
        using (var showMem = await h.PostMessageAsync("/memory show " + memId))
            Assert.Contains("Athlon 3000G", showMem.RootElement.GetProperty("command").GetProperty("text").GetString());
        using (var del = await h.PostMessageAsync("/memory delete " + manualId))
            Assert.Equal("memory_delete", del.RootElement.GetProperty("command").GetProperty("action").GetString());

        // /memory reject для нової пропозиції та /memory allow.
        using (await h.PostMessageAsync("Я цікавлюся астрономією")) { }
        var interestId = (await h.ListSuggestionsAsync("status=DRAFT")).EnumerateArray().Single().GetProperty("id").GetString()!;
        using (var reject = await h.PostMessageAsync("/memory reject " + interestId))
        {
            var c = reject.RootElement.GetProperty("command");
            Assert.Equal("memory_suggestion_reject", c.GetProperty("action").GetString());
            Assert.Equal("REJECTED", c.GetProperty("suggestion").GetProperty("status").GetString());
        }
        using (var allow = await h.PostMessageAsync("/memory allow " + interestId))
            Assert.Equal("memory_allow", allow.RootElement.GetProperty("command").GetProperty("action").GetString());

        // /memory conflicts і /memory refuse-category / allow-category.
        using (var conflicts = await h.PostMessageAsync("/memory conflicts"))
        {
            var c = conflicts.RootElement.GetProperty("command");
            Assert.Equal("memory_conflicts", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
        }
        using (var refuse = await h.PostMessageAsync("/memory refuse-category SOFTWARE"))
            Assert.Equal("memory_refuse_category", refuse.RootElement.GetProperty("command").GetProperty("action").GetString());
        using (var suggestionsText = await h.PostMessageAsync("/memory suggestions"))
            Assert.Contains("SOFTWARE", suggestionsText.RootElement.GetProperty("command").GetProperty("text").GetString());
        using (var allowCat = await h.PostMessageAsync("/memory allow-category SOFTWARE"))
            Assert.Equal("memory_allow_category", allowCat.RootElement.GetProperty("command").GetProperty("action").GetString());

        // /memory help, /orchestrator, /capabilities.
        using (var help = await h.PostMessageAsync("/memory help"))
            Assert.Contains("/memory suggestions", help.RootElement.GetProperty("command").GetProperty("text").GetString());
        using (var orch = await h.PostMessageAsync("/orchestrator"))
        {
            var text = orch.RootElement.GetProperty("command").GetProperty("text").GetString()!;
            Assert.Contains("Memory Suggestions: READY", text);
            Assert.Contains("Memory Suggestions (деталі)", text);
        }
        using (var caps = await h.PostMessageAsync("/capabilities"))
        {
            var text = caps.RootElement.GetProperty("command").GetProperty("text").GetString()!;
            Assert.Contains("Memory Suggestions", text);
        }
        using (var info = await h.PostMessageAsync("/info"))
            Assert.Contains("Memory Suggestions", info.RootElement.GetProperty("command").GetProperty("text").GetString());

        // Невідома пропозиція.
        using (var missing = await h.PostMessageAsync("/memory suggestion sug_missing"))
        {
            var c = missing.RootElement.GetProperty("command");
            Assert.True(c.GetProperty("isError").GetBoolean());
            Assert.Equal(NomadErrorCodes.MemorySuggestionNotFound, c.GetProperty("errorCode").GetString());
        }
        // Конфліктна пропозиція без дії через CLI → підказка з діями.
        using (await h.PostMessageAsync("У мене є 24 ГБ RAM")) { }
        var conflictId = (await h.ListSuggestionsAsync("conflicts=true")).EnumerateArray().Single().GetProperty("id").GetString()!;
        using (var noAction = await h.PostMessageAsync("/memory approve " + conflictId))
        {
            var c = noAction.RootElement.GetProperty("command");
            Assert.True(c.GetProperty("isError").GetBoolean());
            Assert.Equal(NomadErrorCodes.MemorySuggestionConflictActionRequired, c.GetProperty("errorCode").GetString());
            Assert.Contains("keep_old", c.GetProperty("text").GetString());
        }
        using (var replace = await h.PostMessageAsync("/memory approve " + conflictId + " replace"))
        {
            var c = replace.RootElement.GetProperty("command");
            Assert.Equal("memory_suggestion_approve", c.GetProperty("action").GetString());
            Assert.Equal("APPROVED", c.GetProperty("suggestion").GetProperty("status").GetString());
        }
    }

    // ==================== 11. WEB ====================

    [Fact]
    public void Web_Ui_HasSuggestionsSection_I18n_And_NoUnsafeHtml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "nomad.root"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var html = File.ReadAllText(Path.Combine(dir!.FullName, "web", "index.html"));

        // Підрозділ у розділі пам'яті.
        Assert.Contains("id=\"memSugSection\"", html);
        Assert.Contains("data-i18n=\"sugTitle\"", html);
        Assert.Contains("id=\"sugList\"", html);
        Assert.Contains("id=\"sugFilter\"", html);
        Assert.Contains("id=\"sugSummary\"", html);
        Assert.Contains("id=\"sugRefreshBtn\"", html);
        Assert.Contains("id=\"sugCatRefuse\"", html);

        // Функції та дії.
        foreach (var fn in new[] { "loadSuggestions", "renderSuggestions", "suggestionCard", "sugAction", "sugEditForm", "statusBadge" })
            Assert.Contains("function " + fn, html);
        Assert.Contains("/api/memory/suggestions", html);
        Assert.Contains("conflictAction: \"keep_old\"", html);
        Assert.Contains("conflictAction: \"replace\"", html);
        Assert.Contains("conflictAction: \"keep_both\"", html);
        Assert.Contains("memorySuggestionNotice", html);
        Assert.Contains("loadSuggestions();", html);

        // i18n ключі в усіх трьох мовах.
        foreach (var key in new[]
                 {
                     "sugTitle", "sugNote", "sugFilterAll", "sugFilterDraft", "sugFilterConflicts", "sugFilterApproved", "sugFilterRejected",
                     "sugEmpty", "sugSource", "sugSourceMessage", "sugConfidence", "sugDuplicateWarn", "sugConflictWarn", "sugConflictOld",
                     "sugConflictNew", "sugConflictReason", "sugConflictPrompt", "sugKeepOld", "sugReplace", "sugKeepBoth", "sugConfirm",
                     "sugReject", "sugEdit", "sugViewSource", "sugAllow", "sugRefuseCat", "sugAllowCat", "sugRefusedCats", "sugMemoryRecord"
                 })
        {
            var occurrences = CountOccurrences(html, key + ":");
            Assert.True(occurrences >= 3, $"Ключ {key} має бути в uk/ru/en (знайдено {occurrences})");
        }

        // Безпека WEB: без innerHTML, без CDN і зовнішніх скриптів.
        Assert.DoesNotContain("innerHTML", html);
        Assert.DoesNotContain("https://cdn", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://cdn", html, StringComparison.OrdinalIgnoreCase);
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var idx = 0;
        while ((idx = text.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0) { count++; idx += needle.Length; }
        return count;
    }

    // ==================== 12. перезапуск ====================

    [Fact]
    public async Task Restart_Persists_Draft_Approved_Memory_And_Rejections()
    {
        using var ws = new TestWorkspace("sug-restart");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        ws.CopyWebUi();

        string approvedSugId, approvedMemId, rejectedSugId, draftSugId;
        using (var app = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            var chat = app.ChatService;
            await chat.SendAsync(null, "Я використовую Athlon 3000G і 8 ГБ RAM", null, "uk");
            await chat.SendAsync(null, "Я цікавлюся астрономією", null, "uk");
            await chat.SendAsync(null, "Я хочу навчитися писати тести", null, "uk");
            var list = app.MemorySuggestions!.List("DRAFT");
            Assert.Equal(3, list.Count);
            approvedSugId = list.Suggestions.First(s => s.Category == MemorySuggestionCategories.Hardware).Id;
            rejectedSugId = list.Suggestions.First(s => s.Category == MemorySuggestionCategories.Interest).Id;
            draftSugId = list.Suggestions.First(s => s.Category == MemorySuggestionCategories.Goal).Id;
            var approved = app.MemorySuggestions.Approve(approvedSugId);
            approvedMemId = approved.MemoryId!;
            app.MemorySuggestions.Reject(rejectedSugId);
        }

        // Після перезапуску: статуси, зв'язок із MEMORY-01 і відмова збережені.
        using (var app2 = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            var svc = app2.MemorySuggestions!;
            var list = svc.List();
            Assert.Equal(3, list.Count);
            var approved = svc.Get(approvedSugId);
            Assert.Equal("APPROVED", approved.Status);
            Assert.Equal(approvedMemId, approved.MemoryId);
            Assert.Equal("REJECTED", svc.Get(rejectedSugId).Status);
            Assert.Equal("DRAFT", svc.Get(draftSugId).Status);

            var mem = app2.Memory.Get(approvedMemId);
            Assert.Equal("APPROVED", mem.Status);
            Assert.Equal("CONFIRMED", mem.Reliability);
            Assert.Contains("Athlon 3000G", mem.Content);
            Assert.Equal("memory_suggestion", mem.Source);

            // Відхилений факт не пропонується знову після перезапуску.
            var again = svc.DetectAndPropose("Я цікавлюся астрономією", null, null);
            Assert.False(again.CreatedAny);
            // Підтверджений факт не пропонується знову.
            Assert.False(svc.DetectAndPropose("Я використовую Athlon 3000G і 8 ГБ RAM", null, null).CreatedAny);
            // DRAFT залишається DRAFT і не потрапляє в контекст.
            var ctx = app2.Memory.BuildContext("писати тести", 400);
            Assert.DoesNotContain(ctx.Items, i => i.Id == draftSugId);
            Assert.DoesNotContain(ctx.Items, i => i.Content.Contains("тести", StringComparison.OrdinalIgnoreCase));
            // Повторне затвердження вже вирішеної пропозиції заборонене.
            var ex = Assert.Throws<NomadException>(() => svc.Approve(approvedSugId));
            Assert.Equal(NomadErrorCodes.MemorySuggestionAlreadyDecided, ex.Error.Code);
        }
    }

    // ==================== 13. міграція v7 на копії БД ====================

    [Fact]
    public async Task Migration_V7_OnV6Database_BacksUp_AndKeepsExistingData()
    {
        using var ws = new TestWorkspace("sug-migr");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        ws.CopyWebUi();

        string memId, convId;
        using (var app = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            Assert.Equal(10, app.Database.SchemaVersion);
            var chat = app.ChatService;
            var res = await chat.SendAsync(null, "Привіт", null, "uk");
            convId = res.Conversation.Id;
            var mem = app.Memory.Create("USER", "Користувач любить музику", approve: true);
            memId = mem.Id;
        }

        // Імітуємо БД попередньої версії v6: прибираємо об'єкти v7 і повертаємо user_version=6.
        var dbPath = ws.Root + "/data/nomad.db";
        using (var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = """
                DROP TABLE IF EXISTS memory_suggestions;
                DROP TABLE IF EXISTS memory_category_refusals;
                PRAGMA user_version = 6;
                """;
            cmd.ExecuteNonQuery();
        }
        Assert.False(TableExists(dbPath, "memory_suggestions"));

        using (var app2 = NomadApplication.Create(ws.Root, applyCpuLimit: false))
        {
            Assert.Equal(10, app2.Database.SchemaVersion);
            Assert.Equal(10, app2.Database.LatestSchemaVersion);
            Assert.True(TableExists(dbPath, "memory_suggestions"));
            Assert.True(TableExists(dbPath, "memory_category_refusals"));
            // Резервна копія перед міграцією створена.
            var backups = Directory.GetFiles(Path.Combine(ws.Root, "data", "backups"), "nomad-pre-migration-v6-*.db");
            Assert.NotEmpty(backups);
            // Існуючі дані збережені.
            var mem = app2.Memory.Get(memId);
            Assert.Equal("APPROVED", mem.Status);
            Assert.Equal("Користувач любить музику", mem.Content);
            Assert.NotNull(app2.ChatStore.GetConversation(convId));
            // Нова функціональність працює на мігрованій БД.
            var outcome = app2.MemorySuggestions!.DetectAndPropose("Я цікавлюся астрономією", convId, null);
            Assert.True(outcome.CreatedAny);
            var approved = app2.MemorySuggestions.Approve(outcome.Created[0].Id);
            Assert.Equal("APPROVED", approved.Status);
            Assert.Equal(2, app2.Memory.List(Nomad.Chat.MemoryStatuses.Approved, null, null, includeIdentity: false).Count);
        }
    }

    private static bool TableExists(string dbPath, string table)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$n;";
        cmd.Parameters.AddWithValue("$n", table);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    // ==================== 14. Orchestrator SubmitAsync ====================

    [Fact]
    public async Task Orchestrator_Submit_Validation_Privacy_Duplicate_And_CategoryMapping()
    {
        await using var h = await Host.StartAsync("sug-orch");
        var chat = h.App.ChatService;
        var orch = chat.Orchestrator;
        Assert.IsType<MemorySuggestionService>(orch.MemorySuggestions);

        var invalidNull = await chat.SuggestMemoryAsync(null);
        Assert.False(invalidNull.Accepted);
        Assert.Equal("VALIDATION_FAILED", invalidNull.Status);
        var invalidEmpty = await chat.SuggestMemoryAsync(new MemorySuggestion { Title = " ", Content = "" });
        Assert.Equal("VALIDATION_FAILED", invalidEmpty.Status);

        var secret = await chat.SuggestMemoryAsync(new MemorySuggestion { Title = "t", Content = "Мій пароль: qwerty123" });
        Assert.False(secret.Accepted);
        Assert.Equal("PRIVACY_REFUSED", secret.Status);
        Assert.Empty(h.Suggestions.List().Suggestions);

        // Категорія MEMORY-01 (PROJECT) відображається у категорію пропозиції (PROJECT); PREFERENCE → PREFERENCE.
        var project = await chat.SuggestMemoryAsync(new MemorySuggestion { Title = "Проєкт", Content = "Користувач розробляє локальний застосунок", Category = MemoryCategories.Project });
        Assert.True(project.Accepted);
        Assert.Equal("DRAFT", project.Status);
        var stored = Assert.Single(h.Suggestions.List().Suggestions);
        Assert.Equal("PROJECT", stored.Category);
        Assert.Equal("orchestrator", stored.SourceType);
        Assert.Equal("DRAFT", stored.Status);
        Assert.Equal(0, await h.MemoryCountAsync());

        // Дублікат не створюється.
        var dup = await chat.SuggestMemoryAsync(new MemorySuggestion { Title = "Проєкт", Content = "Користувач розробляє локальний застосунок", Category = MemoryCategories.Project });
        Assert.False(dup.Accepted);
        Assert.Equal("DUPLICATE", dup.Status);
        Assert.Single(h.Suggestions.List().Suggestions);

        // Довільна категорія поза списком не приймається як є: використовується USER/PROFILE.
        var fallback = await chat.SuggestMemoryAsync(new MemorySuggestion { Title = "Факт", Content = "Користувач колекціонує марки", Category = "SOMETHING" });
        Assert.True(fallback.Accepted);
        Assert.Contains(h.Suggestions.List().Suggestions, s => s.Content == "Користувач колекціонує марки" && s.Category == MemorySuggestionCategories.Profile);

        // Довге повідомлення/контент обрізається без помилки.
        var longContent = new string('a', 2000);
        var longRes = await chat.SuggestMemoryAsync(new MemorySuggestion { Title = "Довге", Content = longContent });
        Assert.True(longRes.Accepted);
        Assert.All(h.Suggestions.List().Suggestions, s => Assert.True(s.Content.Length <= MemorySuggestionService.MaxContentChars));

        // Статус Orchestrator: READY і лічильники.
        var status = orch.GetStatus();
        Assert.Equal("READY", status.MemorySuggestions);
        Assert.Contains("Memory Suggestions — READY", status.Detail);
        Assert.Contains("Memory Suggestions — READY", status.MemorySuggestionsDetail);
    }

    // ==================== 15. без LLM, embeddings опційно ====================

    [Fact]
    public async Task Works_WithoutLlm_And_WithEmbeddingsEnabledButUnavailable()
    {
        // За замовчуванням LLM і embeddings не налаштовані; useEmbeddings=true не повинен ламати детектор.
        const string token = "0123456789abcdef0123456789abcdef0123456789abcdef";
        await using var h = await Host.StartAsync("sug-nollm", port => $$"""
        {
          "api": { "port": {{port}}, "authToken": "{{token}}" },
          "memorySuggestions": { "enabled": true, "useLocalLlm": false, "useEmbeddings": true, "detectDuplicates": true, "detectConflicts": true, "respectMemoryRefusals": true }
        }
        """);
        Assert.True(h.App.Config.MemorySuggestions.UseEmbeddings);
        Assert.Equal("NOT CONFIGURED", h.App.Ai.LlmProvider.Status);

        using (var chat = await h.PostMessageAsync("Я використовую Athlon 3000G і 8 ГБ RAM"))
        {
            var meta = Meta(chat);
            Assert.Equal("base", meta.GetProperty("mode").GetString());
            Assert.True(meta.TryGetProperty("memorySuggestionIds", out _));
            Assert.False(string.IsNullOrWhiteSpace(chat.RootElement.GetProperty("assistantMessage").GetProperty("content").GetString()));
        }
        var list = await h.ListSuggestionsAsync();
        Assert.Single(list.EnumerateArray());
        // Дублікат виявляється детерміновано навіть без доступного embedding-рушія.
        var dup = h.Suggestions.DetectAndPropose("Я використовую Athlon 3000G та 8 ГБ RAM", null, null);
        Assert.False(dup.CreatedAny);
        Assert.NotNull(dup.DuplicateOfExisting);

        // Детектор не викликає LLM (лічильник запитів Orchestrator не зростає від самого детектора).
        var analyzedBefore = h.App.ChatService.Orchestrator.GetStatus().RequestsAnalyzed;
        h.Suggestions.DetectAndPropose("Я цікавлюся астрономією", null, null);
        Assert.Equal(analyzedBefore, h.App.ChatService.Orchestrator.GetStatus().RequestsAnalyzed);
    }

    // ==================== 16. секрети не зберігаються й не журналюються ====================

    [Fact]
    public async Task Privacy_Secrets_NotProposed_NotStoredInSuggestions_NotLogged()
    {
        await using var h = await Host.StartAsync("sug-privacy");

        var secretMessages = new[]
        {
            "Мій пароль: qwerty123",
            "Мій API ключ sk-test1234567890abcdef",
            "Номер картки 4111 2222 3333 4444",
            "Мій PIN-код 9876"
        };
        foreach (var msg in secretMessages)
        {
            using var chat = await h.PostMessageAsync(msg);
            Assert.False(Meta(chat).TryGetProperty("memorySuggestionIds", out _));
        }
        Assert.Empty((await h.ListSuggestionsAsync()).EnumerateArray());
        Assert.Equal(0, await h.MemoryCountAsync());

        // Перевіряємо журнали: секретні значення й текст секретних повідомлень не записані.
        var logs = string.Join("\n", LogTexts(h.Ws.Root));
        Assert.False(string.IsNullOrWhiteSpace(logs));
        foreach (var secret in new[] { "qwerty123", "sk-test1234567890abcdef", "4111 2222 3333 4444", "9876" })
            Assert.DoesNotContain(secret, logs);
        Assert.DoesNotContain("Мій пароль", logs);
        // Але факт відмови за конфіденційністю зафіксований без вмісту.
        Assert.Contains("privacy_refusal", logs);
        Assert.Contains("memory_suggestions", logs);

        // Прямий виклик сервісу з секретом теж не створює пропозицію і не пише секрет у журнал.
        var outcome = h.Suggestions.DetectAndPropose("Мій пароль: SuperSecret42", null, null);
        Assert.False(outcome.CreatedAny);
        Assert.True(outcome.PrivacyBlocked);
        Assert.Empty(h.Suggestions.List().Suggestions);
        var logs2 = string.Join("\n", LogTexts(h.Ws.Root));
        Assert.DoesNotContain("SuperSecret42", logs2);
    }
}
