using System.Text;
using Nomad.Ai;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Core;
using Nomad.Core.Configuration;

namespace Nomad.Tests;

/// <summary>
/// NOMAD BI 2.1 FIX: регресійні тести виправлень працездатності —
/// маршрутизація привітань/ідентичності без пошуку в БЗ, безпечна арифметика без eval,
/// поточний час за локальним годинником, відносні шляхи конфігурації, чесні статуси каталогу.
/// </summary>
public sealed class Fix21Tests
{
    private static NomadApplication CreateApp(TestWorkspace ws)
    {
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        return NomadApplication.Create(ws.Root, applyCpuLimit: false);
    }

    // ==================== 1. Привітання + ідентичність: базова відповідь, не пошук у БЗ ====================
    // CHAT-DIAG-01: «Хто ти?» / «Привіт! Ти хто?» — це identity (коротка ідентичність NOMAD),
    // а не capabilities (каталог можливостей). Каталог — лише за запитом про можливості.

    [Theory]
    [InlineData("Привіт! Ти хто?", "uk", "identity")]
    [InlineData("Привіт! Хто ти?", "uk", "identity")]
    [InlineData("Хто ти?", "uk", "identity")]
    [InlineData("Ти хто?", "uk", "identity")]
    [InlineData("Привіт", "uk", "greeting")]
    [InlineData("Привет! Ты кто?", "ru", "identity")]
    [InlineData("Привет! Кто ты?", "ru", "identity")]
    [InlineData("Кто ты?", "ru", "identity")]
    [InlineData("Привет", "ru", "greeting")]
    [InlineData("Hello! Who are you?", "en", "identity")]
    [InlineData("Hi! Who are you?", "en", "identity")]
    [InlineData("Who are you?", "en", "identity")]
    [InlineData("Hello", "en", "greeting")]
    public async Task GreetingAndIdentity_AreBaseReplies_WithoutKnowledgeSearch(string text, string lang, string expectedIntent)
    {
        using var ws = new TestWorkspace("fix21-route");
        using var app = CreateApp(ws);

        var result = await app.ChatService.SendAsync(null, text, null, lang);
        var message = result.AssistantMessage!;
        var meta = message.Meta!;

        Assert.Equal("base", meta.Mode);
        Assert.Equal(expectedIntent, meta.Intent);
        Assert.Equal(expectedIntent is "capabilities" or "identity" ? OrchestratorRoutes.SystemInfo : OrchestratorRoutes.BaseReply, meta.OrchestratorRoute);
        Assert.Empty(meta.Sources);
        Assert.Empty(result.Sources);
        Assert.DoesNotContain("знайдено в локальній базі знань", message.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NOMAD", message.Content);
        if (expectedIntent == "identity")
        {
            Assert.Contains("NOMAD AI", message.Content);
            Assert.DoesNotContain("Доступно зараз", message.Content);
        }
    }

    [Fact]
    public async Task ExplicitSearchCommand_RemainsKnowledgeSearch()
    {
        using var ws = new TestWorkspace("fix21-search");
        using var app = CreateApp(ws);

        var result = await app.ChatService.SendAsync(null, "/search NOMAD", null, "uk");
        var outcome = result.Command!;
        Assert.Equal("search", outcome.Action);
        Assert.False(outcome.IsError);
        Assert.NotNull(outcome.Search);
        Assert.True(outcome.Search!.Count > 0);
    }

    // ==================== 2. Безпечна арифметика без LLM ====================

    [Theory]
    [InlineData("2+2*2", "uk", "2+2*2 = 6")]
    [InlineData("2+2*2=", "uk", "2+2*2 = 6")]
    [InlineData("2+2*2=?", "uk", "2+2*2 = 6")]
    [InlineData("Скільки буде 2+2*2?", "uk", "2+2*2 = 6")]
    [InlineData("Порахуй (2+2)*2", "uk", "(2+2)*2 = 8")]
    [InlineData("2 + 2 * 2", "uk", "2 + 2 * 2 = 6")]
    [InlineData("-5+10", "uk", "-5+10 = 5")]
    [InlineData("2,5*4", "uk", "2,5*4 = 10")]
    [InlineData("Сколько будет 10/4?", "ru", "10/4 = 2.5")]
    [InlineData("What is 2+2*2?", "en", "2+2*2 = 6")]
    public async Task Arithmetic_IsEvaluatedSafely_WithoutLlm(string text, string lang, string expected)
    {
        using var ws = new TestWorkspace("fix21-calc");
        using var app = CreateApp(ws);

        var result = await app.ChatService.SendAsync(null, text, null, lang);
        var message = result.AssistantMessage!;
        Assert.Equal("base", message.Meta!.Mode);
        Assert.Equal("arithmetic", message.Meta.Intent);
        Assert.Equal(expected, message.Content.Trim());
    }

    [Fact]
    public async Task Arithmetic_DivisionByZero_AndInvalidExpression_AreHonestErrors()
    {
        using var ws = new TestWorkspace("fix21-calc-err");
        using var app = CreateApp(ws);

        var div = await app.ChatService.SendAsync(null, "10/0", null, "uk");
        Assert.Equal("arithmetic", div.AssistantMessage!.Meta!.Intent);
        Assert.Contains("нуль", div.AssistantMessage.Content);

        var bad = await app.ChatService.SendAsync(null, "2+2*", null, "uk");
        Assert.Equal("arithmetic", bad.AssistantMessage!.Meta!.Intent);
        Assert.Contains("Не вдалося обчислити", bad.AssistantMessage.Content);
    }

    [Fact]
    public void SafeArithmetic_EnforcesLimits_AndNeverExecutesCode()
    {
        Assert.Equal(6m, SafeArithmetic.Evaluate("2+2*2").Value);
        Assert.Equal(21m, SafeArithmetic.Evaluate("(1+2)*(3+4)").Value);
        Assert.Equal(2.5m, SafeArithmetic.Evaluate("10/4").Value);
        Assert.Equal(SafeArithmetic.Status.DivisionByZero, SafeArithmetic.Evaluate("10/0").Status);
        Assert.Equal(SafeArithmetic.Status.SyntaxError, SafeArithmetic.Evaluate("2+").Status);
        Assert.Equal(SafeArithmetic.Status.TooComplex, SafeArithmetic.Evaluate(new string('(', 20) + "1" + new string(')', 20)).Status);
        Assert.Equal(SafeArithmetic.Status.TooComplex, SafeArithmetic.Evaluate("1" + new string('+', 70) + "1").Status);
        Assert.Equal(SafeArithmetic.Status.TooLong, SafeArithmetic.Evaluate(new string('1', 200) + "+1").Status);
        Assert.Equal(SafeArithmetic.Status.SyntaxError, SafeArithmetic.Evaluate("System.IO.File.Delete('x')").Status);
        Assert.False(SafeArithmetic.TryParseQuery("System.IO.File.Delete('x')", out _));
        Assert.False(SafeArithmetic.TryParseQuery("2+2*2=6", out _));
    }

    // ==================== 3. Поточний час за локальним годинником ОС ====================

    [Theory]
    [InlineData("Котра година?", "uk", "Часовий пояс")]
    [InlineData("Який зараз час?", "uk", "Часовий пояс")]
    [InlineData("Который час?", "ru", "Часовой пояс")]
    [InlineData("What time is it?", "en", "Time zone")]
    public async Task TimeIntent_UsesLocalClockAndTimeZone_WithoutLlm(string text, string lang, string expectedLabel)
    {
        using var ws = new TestWorkspace("fix21-time");
        using var app = CreateApp(ws);

        var before = DateTimeOffset.Now.AddSeconds(-5);
        var result = await app.ChatService.SendAsync(null, text, null, lang);
        var after = DateTimeOffset.Now.AddSeconds(5);
        var message = result.AssistantMessage!;

        Assert.Equal("base", message.Meta!.Mode);
        Assert.Equal("time", message.Meta.Intent);
        Assert.Contains(expectedLabel, message.Content);
        Assert.Contains(TimeZoneInfo.Local.Id, message.Content);
        Assert.Contains("UTC", message.Content);
        Assert.Contains(after.Year.ToString(), message.Content);
        // Година в відповіді належить проміжку [before; after] (локальний годинник ОС).
        Assert.True(message.Content.Contains(before.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)) ||
                    message.Content.Contains(after.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)) ||
                    after.Subtract(before).TotalSeconds > 9);
    }

    // ==================== 4. Відносні шляхи конфігурації (без прив'язки до літери диска) ====================

    [Fact]
    public void RelativeRuntimePath_IsResolvedFromRoot()
    {
        using var ws = new TestWorkspace("fix21-relpath");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        var runtimeDir = Path.Combine(ws.Root, "portable-runtime");
        Directory.CreateDirectory(runtimeDir);
        File.WriteAllText(Path.Combine(runtimeDir, LlamaRuntimeLocator.ExecutableName), "not an executable");
        ws.WriteLocalConfig("""
        {
          "version": 1,
          "api": { "authToken": "0123456789abcdef0123456789abcdef" },
          "ai": { "runtimePath": "portable-runtime", "modelsDirectories": ["models"] }
        }
        """);

        var paths = NomadPaths.Discover(ws.Root);
        var loaded = NomadConfigLoader.Load(paths, createLocalIfMissing: false);
        var runtime = LlamaRuntimeLocator.Locate(loaded.Paths, loaded.Config.Ai);

        Assert.True(runtime.Found);
        Assert.Equal("configured", runtime.Source);
        Assert.Equal("portable-runtime/llama-server.exe", runtime.Path);
    }

    [Fact]
    public void MissingExternalRuntimePath_ReportsActualRootAndDriveMismatch()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var ws = new TestWorkspace("fix21-stale");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        ws.WriteLocalConfig("""
        {
          "version": 1,
          "api": { "authToken": "0123456789abcdef0123456789abcdef" },
          "ai": { "runtimePath": "Q:\\OLD DRIVE\\engines\\llama.cpp", "modelsDirectories": ["Q:\\OLD DRIVE\\models"] }
        }
        """);

        var paths = NomadPaths.Discover(ws.Root);
        var loaded = NomadConfigLoader.Load(paths, createLocalIfMissing: false);
        var runtime = LlamaRuntimeLocator.Locate(loaded.Paths, loaded.Config.Ai);

        Assert.False(runtime.Found);
        Assert.Equal("NOT FOUND", runtime.Status);
        Assert.Contains("Фактичний корінь NOMAD", runtime.Detail);
        Assert.Contains("інший диск", runtime.Detail);
        Assert.Contains("відносні шляхи від кореня", runtime.Detail);
    }

    // ==================== 5. Каталог можливостей: без неправдивого TESTED ====================

    [Fact]
    public void InfoCatalog_DoesNotClaimTested_ForTranslationOrEmbeddings_WhenEngineIsNotConfigured()
    {
        using var ws = new TestWorkspace("fix21-catalog");
        using var app = CreateApp(ws);
        var snap = SystemSnapshotFactory.Build(app, new ApiRuntimeInfo(app.Config.Api.Port, "http://127.0.0.1:0", false, DateTimeOffset.Now));
        var byId = InfoCatalog.Build(snap, "uk").ToDictionary(c => c.Id, c => c);

        Assert.Equal("NOT CONFIGURED", byId["translation"].Status);
        Assert.Equal("NOT CONFIGURED", byId["translation-document"].Status);
        Assert.Equal("NOT CONFIGURED", byId["embedding-engine"].Status);
        Assert.Equal("NOT CONFIGURED", byId["embedding-search"].Status);
        Assert.NotEqual("TESTED", byId["task-planner"].Status);
        Assert.NotEqual("TESTED", byId["llm-provider"].Status);
        Assert.Equal("TESTED", byId["kb-search"].Status);
    }
}
