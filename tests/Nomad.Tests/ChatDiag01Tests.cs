using Nomad.Ai;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Core;

namespace Nomad.Tests;

/// <summary>
/// CHAT-DIAG-01: діагностика та виправлення маршрутизації NOMAD CHAT.
/// Перевіряє єдиний класифікатор намірів, базовий діалог без LLM (усі 10 категорій ТЗ),
/// мовні варіації (uk/ru/en, регістр, пробіли, пунктуація, кілька речень),
/// роботу з підключеною LLM, збій/відновлення LLM та розмежування /help, /capabilities і діалогу.
/// </summary>
public sealed class ChatDiag01Tests
{
    private static NomadApplication CreateApp(TestWorkspace ws)
    {
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        return NomadApplication.Create(ws.Root, applyCpuLimit: false);
    }

    private sealed class FakeLlm : ILlmProvider
    {
        public string Id => "chat-diag-fake";
        public bool IsConfigured => true;
        public string Status => "READY";
        public string StatusDetail => "fake local LLM for CHAT-DIAG-01 tests";
        public int Calls;
        public Func<LlmRequest, LlmResponse?>? Handler;

        public Task<LlmResponse?> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<LlmResponse?>(Handler?.Invoke(request) ?? new LlmResponse("Відповідь локальної LLM: тестовий факт.", Id));
        }
    }

    // ==================== 1. Єдиний класифікатор намірів ====================

    [Theory]
    // Привітання
    [InlineData("Привіт!", "greeting")]
    [InlineData("  пРИВІТ!!!  ", "greeting")]
    [InlineData("Вітаю", "greeting")]
    [InlineData("Доброго дня!", "greeting")]
    [InlineData("Привіт, NOMAD!", "greeting")]
    [InlineData("Привіт, як справи?", "greeting")]
    [InlineData("Привет", "greeting")]
    [InlineData("Hello!", "greeting")]
    [InlineData("Hi there!", "greeting")]
    [InlineData("Good morning!", "greeting")]
    // Ідентичність
    [InlineData("Ти хто?", "identity")]
    [InlineData("Хто ти?", "identity")]
    [InlineData("Привіт! Ти хто?", "identity")]
    [InlineData("Привіт. Хто ти?", "identity")]
    [InlineData("Привіт ти хто", "identity")]
    [InlineData("Як тебе звати?", "identity")]
    [InlineData("Як тебе звати, NOMAD?", "identity")]
    [InlineData("Як вас звуть?", "identity")]
    [InlineData("Твоє ім'я?", "identity")]
    [InlineData("Привіт! Як тебе звати?", "identity")]
    [InlineData("Що таке NOMAD?", "identity")]
    [InlineData("Привет! Ты кто?", "identity")]
    [InlineData("Кто ты такой?", "identity")]
    [InlineData("Как тебя зовут?", "identity")]
    [InlineData("Hello! Who are you?", "identity")]
    [InlineData("What's your name?", "identity")]
    [InlineData("Tell me about yourself", "identity")]
    // Можливості
    [InlineData("Що ти вмієш?", "capabilities")]
    [InlineData("Що ти вмієш робити?", "capabilities")]
    [InlineData("Що можеш?", "capabilities")]
    [InlineData("Які у тебе можливості?", "capabilities")]
    [InlineData("Твої можливості", "capabilities")]
    [InlineData("Які можливості NOMAD?", "capabilities")]
    [InlineData("Привіт! Що ти вмієш?", "capabilities")]
    [InlineData("Что ты умеешь?", "capabilities")]
    [InlineData("What can you do?", "capabilities")]
    [InlineData("Tell me about your capabilities", "capabilities")]
    // Соціальні репліки
    [InlineData("Дякую!", "thanks")]
    [InlineData("Щиро дякую!", "thanks")]
    [InlineData("Дякую тобі за допомогу!", "thanks")]
    [InlineData("Спасибо большое!", "thanks")]
    [InlineData("Thanks a lot!", "thanks")]
    [InlineData("Thank you very much!", "thanks")]
    [InlineData("Бувай!", "farewell")]
    [InlineData("До побачення!", "farewell")]
    [InlineData("Пока!", "farewell")]
    [InlineData("Goodbye!", "farewell")]
    [InlineData("Bye!", "farewell")]
    [InlineData("Вибач.", "apology")]
    [InlineData("Вибачте, будь ласка.", "apology")]
    [InlineData("Извини", "apology")]
    [InlineData("Sorry!", "apology")]
    [InlineData("Так, добре.", "confirm")]
    [InlineData("Так.", "confirm")]
    [InlineData("Ок, добре.", "confirm")]
    [InlineData("Да, хорошо.", "confirm")]
    [InlineData("Yes, sure.", "confirm")]
    [InlineData("Ні, не потрібно.", "negate")]
    [InlineData("Ні.", "negate")]
    [InlineData("Ні, дякую.", "negate")]
    [InlineData("Не треба", "negate")]
    [InlineData("Нет, не нужно.", "negate")]
    [InlineData("No, thanks.", "negate")]
    [InlineData("Допоможи мені", "help_offer")]
    [InlineData("Допоможи мені, будь ласка.", "help_offer")]
    [InlineData("Помоги мне", "help_offer")]
    [InlineData("Help me", "help_offer")]
    [InlineData("Help me, please.", "help_offer")]
    [InlineData("Довідка", "help")]
    [InlineData("Help", "help")]
    [InlineData("Покажи команди", "help")]
    // Інші детерміновані наміри (не зламані рефакторингом)
    [InlineData("2+2*2", "arithmetic")]
    [InlineData("Котра година?", "time")]
    [InlineData("версія", "version")]
    [InlineData("яка модель?", "model")]
    [InlineData("статус", "status")]
    [InlineData("Повтори", "repeat")]
    [InlineData("не зрозумів", "clarify")]
    // Невідомі/змістові запити — не локальний намір
    [InlineData("Яка погода на Марсі?", "")]
    [InlineData("Розкажи цікавий факт про космос", "")]
    [InlineData("Привіт! Розкажи цікавий факт про космос", "")]
    [InlineData("Привіт! Ти хто? Що таке квантова фізика?", "")]
    public void Classifier_RecognizesLocalIntents_AndDoesNotCaptureRegularMessages(string text, string expectedKind)
    {
        var result = ChatIntentClassifier.Classify(text);
        Assert.Equal(expectedKind, result.Kind);
        Assert.Equal(expectedKind.Length > 0, result.IsLocal);
    }

    [Theory]
    [InlineData("Привіт! Ти хто?", true)]
    [InlineData("Привіт! Хто ти?", true)]
    [InlineData("Привіт. Як тебе звати?", true)]
    [InlineData("Привет! Ты кто?", true)]
    [InlineData("Hello! Who are you?", true)]
    [InlineData("Ти хто?", false)]
    [InlineData("Як тебе звати?", false)]
    [InlineData("Who are you?", false)]
    public void Classifier_Identity_MarksGreetingWhenMessageContainsGreeting(string text, bool expectedGreeted)
    {
        var result = ChatIntentClassifier.Classify(text);
        Assert.Equal(ChatIntentKinds.Identity, result.Kind);
        Assert.Equal(expectedGreeted, result.Greeted);
    }

    // ==================== 2. Базовий діалог без LLM (таблиця §5.1 ТЗ) ====================

    [Fact]
    public async Task BasicDialogue_WithoutLlm_PassesAcceptanceTable()
    {
        using var ws = new TestWorkspace("chat-diag-nollm");
        using var app = CreateApp(ws);

        async Task<SendMessageResult> Send(string text) => await app.ChatService.SendAsync(null, text, null, "uk");

        // 1. Привіт! Ти хто? — привітання та коротке представлення NOMAD, без каталогу можливостей.
        var r1 = await Send("Привіт! Ти хто?");
        Assert.Equal("base", r1.AssistantMessage!.Meta!.Mode);
        Assert.Equal("identity", r1.AssistantMessage.Meta.Intent);
        Assert.Equal(OrchestratorRoutes.SystemInfo, r1.AssistantMessage.Meta.OrchestratorRoute);
        Assert.StartsWith("Привіт!", r1.AssistantMessage.Content);
        Assert.Contains("NOMAD AI", r1.AssistantMessage.Content);
        Assert.Contains("локальний інтелектуальний асистент", r1.AssistantMessage.Content);
        Assert.DoesNotContain("Доступно зараз", r1.AssistantMessage.Content);
        Assert.Empty(r1.Sources);

        // 2. Привіт! — привітання.
        var r2 = await Send("Привіт!");
        Assert.Equal("greeting", r2.AssistantMessage!.Meta!.Intent);
        Assert.Equal("base", r2.AssistantMessage.Meta.Mode);
        Assert.Contains("NOMAD", r2.AssistantMessage.Content);
        Assert.DoesNotContain("Доступно зараз", r2.AssistantMessage.Content);

        // 3. Як тебе звати? — NOMAD AI.
        var r3 = await Send("Як тебе звати?");
        Assert.Equal("identity", r3.AssistantMessage!.Meta!.Intent);
        Assert.Contains("NOMAD AI", r3.AssistantMessage.Content);
        Assert.DoesNotContain("Доступно зараз", r3.AssistantMessage.Content);

        // 4. Що ти вмієш? — короткий перелік можливостей (за окремим запитом).
        var r4 = await Send("Що ти вмієш?");
        Assert.Equal("capabilities", r4.AssistantMessage!.Meta!.Intent);
        Assert.Equal("base", r4.AssistantMessage.Meta.Mode);
        Assert.Contains("Доступно зараз", r4.AssistantMessage.Content);

        // 5. Дякую! — відповідь на подяку.
        var r5 = await Send("Дякую!");
        Assert.Equal("thanks", r5.AssistantMessage!.Meta!.Intent);
        Assert.Contains("Будь ласка", r5.AssistantMessage.Content);
        Assert.DoesNotContain("Доступно зараз", r5.AssistantMessage.Content);

        // 6. Бувай! — коректне прощання.
        var r6 = await Send("Бувай!");
        Assert.Equal("farewell", r6.AssistantMessage!.Meta!.Intent);
        Assert.Contains("До побачення", r6.AssistantMessage.Content);
        Assert.DoesNotContain("Доступно зараз", r6.AssistantMessage.Content);

        // 7. Допоможи мені — пропозиція допомоги/уточнення (а не повний /help).
        var r7 = await Send("Допоможи мені");
        Assert.Equal("help_offer", r7.AssistantMessage!.Meta!.Intent);
        Assert.Equal("base", r7.AssistantMessage.Meta.Mode);
        Assert.Contains("допомогти", r7.AssistantMessage.Content);
        Assert.DoesNotContain("NOMAD CHAT —", r7.AssistantMessage.Content);

        // 8. /help — повна довідка командою (Command Handler, не класифікатор намірів).
        var r8 = await Send("/help");
        Assert.Equal("command", r8.Mode);
        Assert.NotNull(r8.Command);
        Assert.Equal("help", r8.Command!.Action);
        Assert.Contains("/search", r8.Command.Text);
        Assert.Contains("/memory", r8.Command.Text);

        // 9. /capabilities — повний каталог можливостей командою.
        var r9 = await Send("/capabilities");
        Assert.Equal("command", r9.Mode);
        Assert.Equal("capabilities", r9.Command!.Action);
        Assert.Contains("Каталог можливостей", r9.Command.Text);

        // 10. Невідоме довільне запитання — чесний fallback про обмеження режиму без LLM.
        var r10 = await Send("Розкажи цікавий факт про космос");
        Assert.Equal("base", r10.AssistantMessage!.Meta!.Mode);
        Assert.Equal("unknown", r10.AssistantMessage.Meta.Intent);
        Assert.Contains("не знаю", r10.AssistantMessage.Content);
        Assert.Contains("NOT CONFIGURED", r10.AssistantMessage.Content);
        Assert.DoesNotContain("Доступно зараз", r10.AssistantMessage.Content);
        Assert.False(r10.AssistantMessage.Meta.LlmNotice is not null && r10.AssistantMessage.Meta.LlmNotice.Length == 0);
    }

    // ==================== 3. Мовні тести: uk / ru / en, регістр, пробіли, пунктуація ====================

    [Fact]
    public async Task LanguageVariations_RouteToExpectedLocalIntent_WithoutLlm()
    {
        using var ws = new TestWorkspace("chat-diag-lang");
        using var app = CreateApp(ws);
        var cases = new (string Text, string Lang, string Intent)[]
        {
            ("  пРИВІТ!   Ти   ХТО??? ", "uk", "identity"),
            ("Привіт. Ти хто?", "uk", "identity"),
            ("Доброго дня! Як тебе звати?", "uk", "identity"),
            ("Вітаю", "uk", "greeting"),
            ("Дякую велике!", "uk", "thanks"),
            ("Щиро дякую!", "uk", "thanks"),
            ("До побачення!", "uk", "farewell"),
            ("Бувайте!", "uk", "farewell"),
            ("Вибачте, будь ласка.", "uk", "apology"),
            ("Так, добре.", "uk", "confirm"),
            ("Ні, не потрібно.", "uk", "negate"),
            ("Ні, дякую!", "uk", "negate"),
            ("Допоможи мені, будь ласка.", "uk", "help_offer"),
            ("Що ти вмієш робити?", "uk", "capabilities"),
            ("Які у тебе можливості?", "uk", "capabilities"),
            ("Привет! Как тебя зовут?", "ru", "identity"),
            ("Ты кто такой?", "ru", "identity"),
            ("Что ты умеешь?", "ru", "capabilities"),
            ("Спасибо!", "ru", "thanks"),
            ("Пока!", "ru", "farewell"),
            ("Извини.", "ru", "apology"),
            ("Да, хорошо.", "ru", "confirm"),
            ("Нет, не нужно.", "ru", "negate"),
            ("Помоги мне", "ru", "help_offer"),
            ("Довідка", "ru", "help"),
            ("HELLO!  Who   are you?", "en", "identity"),
            ("What's your name?", "en", "identity"),
            ("What can you do?", "en", "capabilities"),
            ("Thanks a lot!", "en", "thanks"),
            ("Goodbye!", "en", "farewell"),
            ("Sorry!", "en", "apology"),
            ("Yes, sure.", "en", "confirm"),
            ("No, thanks.", "en", "negate"),
            ("Help me, please.", "en", "help_offer"),
            ("Help", "en", "help")
        };
        foreach (var (text, lang, expectedIntent) in cases)
        {
            var result = await app.ChatService.SendAsync(null, text, null, lang);
            var message = result.AssistantMessage!;
            Assert.True(message.Meta!.Mode == "base", $"'{text}': очікувався base, отримано {message.Meta.Mode} ({message.Meta.Intent})");
            Assert.True(message.Meta.Intent == expectedIntent, $"'{text}': очікувався {expectedIntent}, отримано {message.Meta.Intent}");
            Assert.Null(message.Meta.LlmNotice);
            if (expectedIntent is not ("capabilities" or "help"))
                Assert.DoesNotContain("Доступно зараз", message.Content);
            if (expectedIntent == "identity")
            {
                Assert.Contains("NOMAD AI", message.Content);
                Assert.DoesNotContain("Доступно зараз", message.Content);
            }
        }
    }

    [Fact]
    public async Task MixedMessageWithRealQuestion_IsNotCapturedByGreetingOrIdentity()
    {
        using var ws = new TestWorkspace("chat-diag-mixed");
        using var app = CreateApp(ws);

        var mixed = await app.ChatService.SendAsync(null, "Привіт! Розкажи цікавий факт про космос", null, "uk");
        Assert.NotEqual("greeting", mixed.AssistantMessage!.Meta!.Intent);
        Assert.NotEqual("identity", mixed.AssistantMessage.Meta.Intent);
        Assert.NotEqual("capabilities", mixed.AssistantMessage.Meta.Intent);

        var mixed2 = await app.ChatService.SendAsync(null, "Привіт! Ти хто? Що таке квантова фізика?", null, "uk");
        Assert.NotEqual("identity", mixed2.AssistantMessage!.Meta!.Intent);

        var weather = await app.ChatService.SendAsync(null, "Яка погода на Марсі?", null, "uk");
        Assert.Equal("unknown", weather.AssistantMessage!.Meta!.Intent);
        Assert.Contains("не знаю", weather.AssistantMessage.Content);
    }

    // ==================== 4. LLM підключена / збій / відновлення ====================

    [Fact]
    public async Task LlmEnabled_LocalIntentsStayLocal_ComplexGoesToLlm_FailureAndRecoveryWork()
    {
        using var ws = new TestWorkspace("chat-diag-llm");
        using var app = CreateApp(ws);
        var llm = new FakeLlm();
        app.ChatService.AdaptiveResources = null;
        app.ChatService.LlmProviderOverride = llm;

        // Базові локальні відповіді працюють і не звертаються до LLM.
        var local = new (string Text, string Intent)[]
        {
            ("Привіт! Ти хто?", "identity"),
            ("Привіт!", "greeting"),
            ("Як тебе звати?", "identity"),
            ("Що ти вмієш?", "capabilities"),
            ("Дякую!", "thanks"),
            ("Бувай!", "farewell"),
            ("Вибач.", "apology"),
            ("Так, добре.", "confirm"),
            ("Ні, не потрібно.", "negate"),
            ("Допоможи мені", "help_offer")
        };
        foreach (var (text, intent) in local)
        {
            var r = await app.ChatService.SendAsync(null, text, null, "uk");
            Assert.Equal("base", r.AssistantMessage!.Meta!.Mode);
            Assert.Equal(intent, r.AssistantMessage.Meta.Intent);
            Assert.Null(r.AssistantMessage.Meta.LlmNotice);
        }
        Assert.Equal(0, llm.Calls);

        // Складний запит передається до LLM.
        var complex = await app.ChatService.SendAsync(null, "Розкажи цікавий факт про космос", null, "uk");
        Assert.Equal("llm", complex.AssistantMessage!.Meta!.Mode);
        Assert.Equal("llm", complex.AssistantMessage.Meta.Intent);
        Assert.Contains("Відповідь локальної LLM", complex.AssistantMessage.Content);
        Assert.Equal(1, llm.Calls);

        // Команда не перехоплюється швидкими відповідями й не викликає LLM.
        var cmd = await app.ChatService.SendAsync(null, "/help", null, "uk");
        Assert.Equal("command", cmd.Mode);
        Assert.Equal("help", cmd.Command!.Action);
        Assert.Equal(1, llm.Calls);

        // Збій LLM: чат не ламається, складна відповідь деградує до базової з поясненням.
        llm.Handler = _ => throw new InvalidOperationException("llm down");
        var failed = await app.ChatService.SendAsync(null, "Розкажи цікавий факт про космос", null, "uk");
        Assert.Equal("base", failed.AssistantMessage!.Meta!.Mode);
        Assert.Equal("unknown", failed.AssistantMessage.Meta.Intent);
        Assert.False(string.IsNullOrWhiteSpace(failed.AssistantMessage.Meta.LlmNotice));
        Assert.Contains("недоступна", failed.AssistantMessage.Content);
        Assert.DoesNotContain("Доступно зараз", failed.AssistantMessage.Content);
        Assert.Equal(2, llm.Calls);

        // Базові наміри працюють і під час збою LLM (без нових звернень до моделі).
        var greetDuringFailure = await app.ChatService.SendAsync(null, "Привіт! Ти хто?", null, "uk");
        Assert.Equal("base", greetDuringFailure.AssistantMessage!.Meta!.Mode);
        Assert.Equal("identity", greetDuringFailure.AssistantMessage.Meta.Intent);
        Assert.Contains("NOMAD AI", greetDuringFailure.AssistantMessage.Content);
        Assert.Equal(2, llm.Calls);

        // Відновлення LLM: складний запит знову йде до моделі, базові — ні.
        llm.Handler = null;
        var recovered = await app.ChatService.SendAsync(null, "Поясни, чому трава зелена", null, "uk");
        Assert.Equal("llm", recovered.AssistantMessage!.Meta!.Mode);
        Assert.Contains("Відповідь локальної LLM", recovered.AssistantMessage.Content);
        Assert.Equal(3, llm.Calls);
        var after = await app.ChatService.SendAsync(null, "Дякую!", null, "uk");
        Assert.Equal("thanks", after.AssistantMessage!.Meta!.Intent);
        Assert.Equal("base", after.AssistantMessage.Meta.Mode);
        Assert.Equal(3, llm.Calls);
    }

    // ==================== 5. Суміжні базові можливості не зламані ====================

    [Fact]
    public async Task AdjacentBaseFeatures_StillWork_AfterRoutingFix()
    {
        using var ws = new TestWorkspace("chat-diag-adjacent");
        using var app = CreateApp(ws);
        async Task<SendMessageResult> Send(string text) => await app.ChatService.SendAsync(null, text, null, "uk");

        var arith = await Send("Скільки буде 2+2*2?");
        Assert.Equal("arithmetic", arith.AssistantMessage!.Meta!.Intent);
        Assert.Contains("2+2*2 = 6", arith.AssistantMessage.Content);

        var time = await Send("Котра година?");
        Assert.Equal("time", time.AssistantMessage!.Meta!.Intent);

        var version = await Send("версія");
        Assert.Equal("version", version.AssistantMessage!.Meta!.Intent);
        Assert.Contains("NOMAD", version.AssistantMessage.Content);

        var repeat = await Send("Повтори");
        Assert.Equal("repeat", repeat.AssistantMessage!.Meta!.Intent);

        var kb = await Send("/search NOMAD");
        Assert.Equal("command", kb.Mode);
        Assert.Equal("search", kb.Command!.Action);
        Assert.False(kb.Command.IsError);

        var memory = await Send("Що ти пам'ятаєш про мене?");
        Assert.Equal("memory_recall", memory.AssistantMessage!.Meta!.Intent);

        var langSwitch = await Send("говори українською");
        Assert.Equal("language_switch", langSwitch.AssistantMessage!.Meta!.Intent);
    }
}
