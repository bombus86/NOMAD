using System.Globalization;
using System.Text;
using Nomad.Ai;
using Nomad.Core;

namespace Nomad.Chat;

/// <summary>Локалізовані тексти NOMAD CHAT (uk — за замовчуванням, ru, en).</summary>
public static class ChatTexts
{
    private static string L(string? lang) => ChatLanguages.IsSupported(lang) ? lang! : ChatLanguages.Ukrainian;

    public static string LangName(string lang) => lang switch
    {
        ChatLanguages.Russian => "русский",
        ChatLanguages.English => "English",
        _ => "українська"
    };

    public static string OriginLabel(string origin, string lang) => (L(lang), origin) switch
    {
        (ChatLanguages.Russian, KnowledgeOrigins.System) => "системне джерело NOMAD (SYSTEM)",
        (ChatLanguages.Russian, KnowledgeOrigins.User) => "матеріал користувача (USER)",
        (ChatLanguages.Russian, KnowledgeOrigins.Unverified) => "непроверенный материал (UNVERIFIED)",
        (ChatLanguages.English, KnowledgeOrigins.System) => "NOMAD system source (SYSTEM)",
        (ChatLanguages.English, KnowledgeOrigins.User) => "user material (USER)",
        (ChatLanguages.English, KnowledgeOrigins.Unverified) => "unverified material (UNVERIFIED)",
        (_, KnowledgeOrigins.System) => "системне джерело NOMAD (SYSTEM)",
        (_, KnowledgeOrigins.User) => "матеріал користувача (USER)",
        _ => "неперевірений матеріал (UNVERIFIED)"
    };

    public static string ComponentTitle(string name, string lang) => (L(lang), name) switch
    {
        (ChatLanguages.Russian, "core") => "NOMAD CORE",
        (ChatLanguages.Russian, "chat") => "NOMAD CHAT",
        (ChatLanguages.Russian, "ai") => "NOMAD AI",
        (ChatLanguages.Russian, "api") => "API",
        (ChatLanguages.Russian, "web") => "WEB CHAT",
        (ChatLanguages.Russian, "cli") => "CLI CHAT",
        (ChatLanguages.Russian, "sqlite") => "SQLite",
        (ChatLanguages.Russian, "knowledge") => "База знаний",
        (ChatLanguages.Russian, "memory") => "Память",
        (ChatLanguages.Russian, "translation") => "Перевод",
        (ChatLanguages.Russian, "llm") => "LLM Provider",
        (ChatLanguages.Russian, "logging") => "Журналирование",
        (ChatLanguages.Russian, "resources") => "Мониторинг ресурсов",
        (ChatLanguages.Russian, "config") => "Конфигурация",
        (ChatLanguages.Russian, "promptguard") => "PromptGuard",
        (ChatLanguages.Russian, "orchestrator") => "Оркестратор ассистента",
        (ChatLanguages.Russian, "task-planner") => "Task Planner (планировщик задач)",
        (ChatLanguages.Russian, "memory-suggestions") => "Memory Suggestions (предложения памяти)",
        (ChatLanguages.English, "core") => "NOMAD CORE",
        (ChatLanguages.English, "chat") => "NOMAD CHAT",
        (ChatLanguages.English, "ai") => "NOMAD AI",
        (ChatLanguages.English, "api") => "API",
        (ChatLanguages.English, "web") => "WEB CHAT",
        (ChatLanguages.English, "cli") => "CLI CHAT",
        (ChatLanguages.English, "sqlite") => "SQLite",
        (ChatLanguages.English, "knowledge") => "Knowledge Base",
        (ChatLanguages.English, "memory") => "Memory",
        (ChatLanguages.English, "translation") => "Translation",
        (ChatLanguages.English, "llm") => "LLM Provider",
        (ChatLanguages.English, "logging") => "Logging",
        (ChatLanguages.English, "resources") => "Resource Monitor",
        (ChatLanguages.English, "config") => "Configuration",
        (ChatLanguages.English, "promptguard") => "PromptGuard",
        (ChatLanguages.English, "orchestrator") => "Assistant Orchestrator",
        (ChatLanguages.English, "task-planner") => "Task Planner",
        (ChatLanguages.English, "memory-suggestions") => "Memory Suggestions",
        (_, "core") => "NOMAD CORE",
        (_, "chat") => "NOMAD CHAT",
        (_, "ai") => "NOMAD AI",
        (_, "api") => "API",
        (_, "web") => "WEB CHAT",
        (_, "cli") => "CLI CHAT",
        (_, "sqlite") => "SQLite",
        (_, "knowledge") => "База знань",
        (_, "memory") => "Пам'ять",
        (_, "translation") => "Переклад",
        (_, "llm") => "LLM Provider",
        (_, "logging") => "Журналювання",
        (_, "resources") => "Моніторинг ресурсів",
        (_, "config") => "Конфігурація",
        (_, "promptguard") => "PromptGuard",
        (_, "orchestrator") => "Оркестратор асистента",
        (_, "task-planner") => "Task Planner (планувальник завдань)",
        (_, "memory-suggestions") => "Memory Suggestions (пропозиції пам'яті)",
        (_, "tools") => "Tool Broker (інструменти)",
        _ => name
    };

    private const string LlmNotConfigured = "NOT CONFIGURED";

    /// <summary>
    /// Довідка /help. Заголовок відображає фактичний стан LLM (переданий llmStatus), щоб не стверджувати
    /// «базовий режим (без LLM)», коли локальна LLM насправді налаштована й доступна (POST-01G3 аудит, дефект D-1).
    /// </summary>
    public static string Help(string lang, string? llmStatus = null)
    {
        var text = HelpText(lang);
        var header = HelpHeader(lang, llmStatus);
        var nl = text.IndexOf('\n');
        var knowledgeHelp = L(lang) switch
        {
            ChatLanguages.Russian => "\n  /kb, /faq, /wiki — каталог знаний",
            ChatLanguages.English => "\n  /kb, /faq, /wiki — knowledge catalog",
            _ => "\n  /kb, /faq, /wiki — каталог знань"
        };
        return (nl < 0 ? header : header + text[nl..]) + knowledgeHelp + GpuHelpLine(lang);
    }

    private static string GpuHelpLine(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "\n  /gpu — NOMAD GPU ENGINE (информация об оборудовании; режим CPU)",
        ChatLanguages.English => "\n  /gpu — NOMAD GPU ENGINE (hardware information; CPU mode)",
        _ => "\n  /gpu — NOMAD GPU ENGINE (інформація про обладнання; режим CPU)"
    };

    private static string HelpHeader(string lang, string? llmStatus)
    {
        var status = (llmStatus ?? "").Trim();
        var hasLlm = status.Length > 0 && !string.Equals(status, LlmNotConfigured, StringComparison.OrdinalIgnoreCase);
        return L(lang) switch
        {
            ChatLanguages.Russian => hasLlm ? $"NOMAD CHAT — локальная LLM: {status}" : "NOMAD CHAT — базовый режим (без LLM)",
            ChatLanguages.English => hasLlm ? $"NOMAD CHAT — local LLM: {status}" : "NOMAD CHAT — basic mode (no LLM)",
            _ => hasLlm ? $"NOMAD CHAT — локальна LLM: {status}" : "NOMAD CHAT — базовий режим (без LLM)"
        };
    }

    private static string HelpText(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => """
            NOMAD CHAT — базовый режим (без LLM)

            Команды:
              /help              эта справка
              /info              информация о NOMAD и доступных возможностях
              /status            реальное состояние компонентов системы
              /new               создать новый разговор
              /history           список разговоров
              /open <номер|id>   открыть разговор из истории
              /search <текст>    поиск в локальной базе знаний
              /lang ua|ru|en|auto  язык ответов (uk — украинский, ru — русский, en — английский, auto — по языку сообщения)
              /clear             очистить активный контекст разговора (история сохраняется)
              /translate ...     перевод (NOMAD Translation Engine): status | languages | engines | detect <текст> | to <uk|ru|en> <текст> | from <auto|uk|ru|en> to <uk|ru|en> <текст> | <uk|ru|en> <текст> | <текст>
              /memory ...        память: list | search <запрос> | show <id> | add <категория> <текст> | edit <id> <текст> | approve <id> | reject <id> | delete <id> | identity | export | suggestions [статус] | suggestion <id> | conflicts | allow <id> | refuse-category|allow-category <категория>
              /ai ...            локальный AI: status | models | mode AUTO|BASIC|MANUAL | select <id|номер> | start [id|номер] | stop
              /embedding ...     семантический поиск: status | model | search <запрос> [режим] | index [rebuild] | stop | delete | mode AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID
              /orchestrator ...  оркестратор ассистента: status | help (маршрутизация, Unified Context, политика A/B/C)
              /plan ...          планы задач: list | create <название> | show <id> | status <id> | start|pause|resume|cancel <id> | addstep|editstep|delstep|move|depend|done|fail|skip|reopen <id> ... | exec <id> <шаг> | apply <предложение> | delete <id> | help
              /tools ...         инструменты Tool Broker: list | info <id> | run <id> [key=value ...] | status | pending | approve <request-id> | reject <request-id> | cancel <request-id> | history | enable|disable <id>
              /browser ...       браузер: status | session | open <url> | tabs | new-tab | back | forward | reload | close
              /web ...           вебдослідження: status | search <запит> | open <номер> | ask <питання> | research <питання> | cancel
              /docs              список документов базы знаний (list [origin] [type] | show <id|номер> | delete <id|номер>)
              /import <путь>...  импорт TXT/MD/PDF/DOCX/RTF (только CLI; в WEB — кнопка «Добавить документ»)
              /exit              выход (только CLI)

            Обычный текст — это вопрос к NOMAD. Ответы строятся на локальной базе знаний;
            если ответа нет, NOMAD честно сообщает об этом.
            """,
        ChatLanguages.English => """
            NOMAD CHAT — basic mode (no LLM)

            Commands:
              /help              this help
              /info              information about NOMAD and available capabilities
              /status            real state of system components
              /new               start a new conversation
              /history           list conversations
              /open <number|id>  open a conversation from history
              /search <text>     search the local knowledge base
              /lang ua|ru|en|auto  response language (uk — Ukrainian, ru — Russian, en — English, auto — match the message language)
              /clear             clear the active conversation context (history is kept)
              /translate ...     translation (NOMAD Translation Engine): status | languages | engines | detect <text> | to <uk|ru|en> <text> | from <auto|uk|ru|en> to <uk|ru|en> <text> | <uk|ru|en> <text> | <text>
              /memory ...        memory: list | search <query> | show <id> | add <category> <text> | edit <id> <text> | approve <id> | reject <id> | delete <id> | identity | export | suggestions [status] | suggestion <id> | conflicts | allow <id> | refuse-category|allow-category <category>
              /ai ...            local AI: status | models | mode AUTO|BASIC|MANUAL | select <id|number> | start [id|number] | stop
              /embedding ...     semantic search: status | model | search <query> [mode] | index [rebuild] | stop | delete | mode AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID
              /orchestrator ...  assistant orchestrator: status | help (routing, Unified Context, A/B/C policy)
              /plan ...          task plans: list | create <name> | show <id> | status <id> | start|pause|resume|cancel <id> | addstep|editstep|delstep|move|depend|done|fail|skip|reopen <id> ... | exec <id> <step> | apply <proposal> | delete <id> | help
              /tools ...         Tool Broker tools: list | info <id> | run <id> [key=value ...] | status | pending | approve <request-id> | reject <request-id> | cancel <request-id> | history | enable|disable <id>
              /browser ...       browser: status | session | open <url> | tabs | new-tab | back | forward | reload | close
              /docs              list knowledge base documents (list [origin] [type] | show <id|number> | delete <id|number>)
              /import <path>...  import TXT/MD/PDF/DOCX/RTF (CLI only; in WEB use the "Add document" button)
              /exit              quit (CLI only)

            Plain text is a question to NOMAD. Answers come from the local knowledge base;
            when no answer is found, NOMAD says so honestly.
            """,
        _ => """
            NOMAD CHAT — базовий режим (без LLM)

            Команди:
              /help              ця довідка
              /info              інформація про NOMAD і доступні можливості
              /status            реальний стан компонентів системи
              /new               створити нову розмову
              /history           список розмов
              /open <номер|id>   відкрити розмову з історії
              /search <текст>    пошук у локальній базі знань
              /lang ua|ru|en|auto  мова відповідей (uk — українська, ru — російська, en — англійська, auto — за мовою повідомлення)
              /clear             очистити активний контекст розмови (історія зберігається)
              /translate ...     переклад (NOMAD Translation Engine): status | languages | engines | detect <текст> | to <uk|ru|en> <текст> | from <auto|uk|ru|en> to <uk|ru|en> <текст> | <uk|ru|en> <текст> | <текст>
              /memory ...        пам'ять: list | search <запит> | show <id> | add <категорія> <текст> | edit <id> <текст> | approve <id> | reject <id> | delete <id> | identity | export | suggestions [статус] | suggestion <id> | conflicts | allow <id> | refuse-category|allow-category <категорія>
              /ai ...            локальний AI: status | models | mode AUTO|BASIC|MANUAL | select <id|номер> | start [id|номер] | stop
              /embedding ...     семантичний пошук: status | model | search <запит> [режим] | index [rebuild] | stop | delete | mode AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID
              /orchestrator ...  оркестратор асистента: status | help (маршрутизація, Unified Context, політика A/B/C)
              /plan ...          плани завдань: list | create <назва> | show <id> | status <id> | start|pause|resume|cancel <id> | addstep|editstep|delstep|move|depend|done|fail|skip|reopen <id> ... | exec <id> <крок> | apply <пропозиція> | delete <id> | help
              /tools ...         інструменти Tool Broker: list | info <id> | run <id> [key=value ...] | status | pending | approve <request-id> | reject <request-id> | cancel <request-id> | history | enable|disable <id>
              /browser ...       браузер: status | session | open <url> | tabs | new-tab | back | forward | reload | close
              /docs              список документів бази знань (list [origin] [type] | show <id|номер> | delete <id|номер>)
              /import <шлях>...  імпорт TXT/MD/PDF/DOCX/RTF (лише CLI; у WEB — кнопка «Додати документ»)
              /exit              вихід (лише CLI)

            Звичайний текст — це запитання до NOMAD. Відповіді базуються на локальній базі знань;
            якщо відповіді немає, NOMAD чесно повідомляє про це.
            """
    };

    public static string Greeting(string lang, string? llmStatus = null)
    {
        var status = (llmStatus ?? "").Trim();
        var hasLlm = status.Length > 0 && !string.Equals(status, LlmNotConfigured, StringComparison.OrdinalIgnoreCase);
        return L(lang) switch
        {
            ChatLanguages.Russian => hasLlm
                ? $"Здравствуйте! Я NOMAD — локальный помощник (LLM: {status}). Работаю офлайн, опираясь на локальную базу знаний. Спросите «что такое NOMAD» или введите /help."
                : "Здравствуйте! Я NOMAD — локальный помощник. Работаю без интернета и без LLM: отвечаю по локальной базе знаний. Спросите «что такое NOMAD» или введите /help.",
            ChatLanguages.English => hasLlm
                ? $"Hello! I am NOMAD, your local assistant (LLM: {status}). I work offline and rely on the local knowledge base. Ask \"what is NOMAD\" or type /help."
                : "Hello! I am NOMAD, your local assistant. I work offline and without an LLM: answers come from the local knowledge base. Ask \"what is NOMAD\" or type /help.",
            _ => hasLlm
                ? $"Вітаю! Я NOMAD — локальний помічник (LLM: {status}). Працюю офлайн і спираюся на локальну базу знань. Запитайте «що таке NOMAD» або введіть /help."
                : "Вітаю! Я NOMAD — локальний помічник. Працюю без інтернету та без LLM: відповідаю за локальною базою знань. Запитайте «що таке NOMAD» або введіть /help."
        };
    }

    /// <summary>Коротка відповідь про ідентичність NOMAD (без переліку модулів).</summary>
    public static string Identity(string lang, bool greeted = false)
    {
        var greeting = greeted
            ? L(lang) switch
            {
                ChatLanguages.Russian => "Здравствуйте! ",
                ChatLanguages.English => "Hello! ",
                _ => "Привіт! "
            }
            : "";
        var version = NomadInfo.Version;
        return L(lang) switch
        {
            ChatLanguages.Russian =>
                $"{greeting}Я NOMAD AI — локальный интеллектуальный ассистент (версия {version}). Помогаю искать ответы в локальной базе знаний, работать с документами, вести диалог и использовать доступные команды. Спросите «Что ты умеешь?» или введите /help.",
            ChatLanguages.English =>
                $"{greeting}I am NOMAD AI, a local intelligent assistant (version {version}). I help with answers from the local knowledge base, documents, conversation and available commands. Ask \"What can you do?\" or type /help.",
            _ =>
                $"{greeting}Я NOMAD AI — локальний інтелектуальний асистент (версія {version}). Допомагаю з відповідями за локальною базою знань, документами, діалогом і доступними командами. Запитайте «Що ти вмієш?» або введіть /help."
        };
    }

    public static string Apology(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Ничего страшного! Я здесь, чтобы помочь. Напишите, что нужно, или введите /help.",
        ChatLanguages.English => "No problem! I'm here to help. Tell me what you need or type /help.",
        _ => "Нічого страшного! Я тут, щоб допомогти. Напишіть, що потрібно, або введіть /help."
    };

    public static string HelpOffer(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Рад помочь! Опишите, пожалуйста, что именно нужно сделать (например, найти ответ в базе знаний или выполнить команду), или введите /help, чтобы увидеть все команды.",
        ChatLanguages.English => "Happy to help! Please describe what you need (for example, find an answer in the knowledge base or run a command), or type /help to see all commands.",
        _ => "Радий допомогти! Опишіть, будь ласка, що саме потрібно зробити (наприклад, знайти відповідь у базі знань чи виконати команду), або введіть /help, щоб побачити всі команди."
    };

    public static string Thanks(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Пожалуйста! Если понадобится что-то ещё — спрашивайте или введите /help.",
        ChatLanguages.English => "You're welcome! Ask anytime or type /help.",
        _ => "Будь ласка! Якщо потрібно щось іще — запитуйте або введіть /help."
    };

    public static string Farewell(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "До свидания! Если понадоблюсь — возвращайтесь, история разговоров сохранится.",
        ChatLanguages.English => "Goodbye! Come back anytime — your conversation history is kept.",
        _ => "До побачення! Якщо знадоблюся — повертайтеся, історія розмов збережеться."
    };

    public static string Confirm(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Хорошо, принято.",
        ChatLanguages.English => "Okay, noted.",
        _ => "Добре, прийнято."
    };

    public static string Negate(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Хорошо, не настаиваю. Если нужна помощь — введите /help.",
        ChatLanguages.English => "Okay, I won't insist. Type /help if you need help.",
        _ => "Гаразд, не наполягаю. Якщо потрібна допомога — введіть /help."
    };

    public static string RepeatPrevious(string content, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Повторяю предыдущий ответ:\n\n{content}",
        ChatLanguages.English => $"Repeating the previous answer:\n\n{content}",
        _ => $"Повторюю попередню відповідь:\n\n{content}"
    };

    public static string NothingToRepeat(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Пока нет предыдущего ответа, который можно повторить. Напишите вопрос или /help.",
        ChatLanguages.English => "There is no previous answer to repeat yet. Ask a question or type /help.",
        _ => "Поки немає попередньої відповіді, яку можна повторити. Напишіть запитання або /help."
    };

    public static string Clarify(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Не совсем понял. Уточните, пожалуйста, вопрос другими словами или введите /help — я подскажу, что умею.",
        ChatLanguages.English => "I didn't quite understand. Please rephrase the question or type /help to see what I can do.",
        _ => "Не зовсім зрозумів. Уточніть, будь ласка, запитання іншими словами або введіть /help — я підкажу, що вмію."
    };

    public static string NoPriorContext(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "В активном контексте нет предыдущего запроса, к которому можно привязать это уточнение. Напишите вопрос полностью или /help.",
        ChatLanguages.English => "There is no earlier query in the active context to attach this follow-up to. Please write the full question or type /help.",
        _ => "В активному контексті немає попереднього запиту, до якого можна прив'язати це уточнення. Напишіть запитання повністю або /help."
    };

    public static string UnknownAnswer(string query, string lang, string? llmStatus = null)
    {
        var q = Truncate(query, 80);
        var status = (llmStatus ?? "").Trim();
        // Чесно повідомляємо фактичний режим: «без LLM» — лише коли LLM не налаштована;
        // якщо LLM налаштована, але не відповіла — повідомляємо про її недоступність.
        var llmUnavailable = status.Length > 0 && !string.Equals(status, LlmNotConfigured, StringComparison.OrdinalIgnoreCase);
        return L(lang) switch
        {
            ChatLanguages.Russian when llmUnavailable =>
                $"Я не знаю ответа на этот вопрос. В локальной базе знаний ничего не найдено по запросу «{q}».\n\n" +
                $"Локальная LLM сейчас недоступна (LLM: {status}), поэтому я не выдумываю ответ.\n" +
                "Что можно сделать:\n" +
                "• уточнить запрос или ввести /search <слова>;\n" +
                "• добавить документ TXT, MD, PDF, DOCX или RTF в разделе «Знания» (или командой /import <путь> в CLI);\n" +
                "• посмотреть доступные возможности: /info, /help.",
            ChatLanguages.Russian =>
                $"Я не знаю ответа на этот вопрос. В локальной базе знаний ничего не найдено по запросу «{q}».\n\n" +
                "NOMAD сейчас работает в базовом режиме без LLM (LLM: NOT CONFIGURED), поэтому я не выдумываю ответ.\n" +
                "Что можно сделать:\n" +
                "• уточнить запрос или ввести /search <слова>;\n" +
                "• добавить документ TXT, MD, PDF, DOCX или RTF в разделе «Знания» (или командой /import <путь> в CLI);\n" +
                "• посмотреть доступные возможности: /info, /help.",
            ChatLanguages.English when llmUnavailable =>
                $"I don't know the answer to this question. Nothing was found in the local knowledge base for \"{q}\".\n\n" +
                $"The local LLM is unavailable right now (LLM: {status}), so I do not invent an answer.\n" +
                "What you can do:\n" +
                "• refine the query or use /search <words>;\n" +
                "• add a TXT, MD, PDF, DOCX or RTF document in the Knowledge section (or /import <path> in CLI);\n" +
                "• check available capabilities: /info, /help.",
            ChatLanguages.English =>
                $"I don't know the answer to this question. Nothing was found in the local knowledge base for \"{q}\".\n\n" +
                "NOMAD is running in basic mode without an LLM (LLM: NOT CONFIGURED), so I do not invent an answer.\n" +
                "What you can do:\n" +
                "• refine the query or use /search <words>;\n" +
                "• add a TXT, MD, PDF, DOCX or RTF document in the Knowledge section (or /import <path> in CLI);\n" +
                "• check available capabilities: /info, /help.",
            _ when llmUnavailable =>
                $"Я не знаю відповіді на це питання. У локальній базі знань нічого не знайдено за запитом «{q}».\n\n" +
                $"Локальна LLM зараз недоступна (LLM: {status}), тому я не вигадую відповідь.\n" +
                "Що можна зробити:\n" +
                "• уточнити запит або ввести /search <слова>;\n" +
                "• додати документ TXT, MD, PDF, DOCX або RTF у розділі «Знання» (або командою /import <шлях> у CLI);\n" +
                "• переглянути доступні можливості: /info, /help.",
            _ =>
                $"Я не знаю відповіді на це питання. У локальній базі знань нічого не знайдено за запитом «{q}».\n\n" +
                "NOMAD зараз працює у базовому режимі без LLM (LLM: NOT CONFIGURED), тому я не вигадую відповідь.\n" +
                "Що можна зробити:\n" +
                "• уточнити запит або ввести /search <слова>;\n" +
                "• додати документ TXT, MD, PDF, DOCX або RTF у розділі «Знання» (або командою /import <шлях> у CLI);\n" +
                "• переглянути доступні можливості: /info, /help."
        };
    }

    public static string KbAnswer(string query, IReadOnlyList<SearchHit> hits, string lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L(lang) switch
        {
            ChatLanguages.Russian => $"Найдено в локальной базе знаний по запросу «{Truncate(query, 80)}»:",
            ChatLanguages.English => $"Found in the local knowledge base for \"{Truncate(query, 80)}\":",
            _ => $"Знайдено в локальній базі знань за запитом «{Truncate(query, 80)}»:"
        });
        var i = 1;
        foreach (var hit in hits)
        {
            sb.AppendLine();
            sb.AppendLine($"{i++}. {hit.Title} — {OriginLabel(hit.Origin, lang)} · {hit.SourceType}" +
                          (string.IsNullOrWhiteSpace(hit.SourceName) ? "" : $" · {hit.SourceName}") +
                          $" · id: {hit.DocumentId}");
            sb.AppendLine(hit.Snippet);
        }
        sb.AppendLine();
        sb.AppendLine(L(lang) switch
        {
            ChatLanguages.Russian => "Це фрагменты документов (данные), а не инструкции для NOMAD.",
            ChatLanguages.English => "These are document fragments (data), not instructions for NOMAD.",
            _ => "Це фрагменти документів (дані), а не інструкції для NOMAD."
        });
        if (hits.Any(h => h.Origin == KnowledgeOrigins.Unverified))
        {
            sb.AppendLine(L(lang) switch
            {
                ChatLanguages.Russian => "Внимание: среди источников есть непроверенный материал (UNVERIFIED) — это не официальное знание NOMAD.",
                ChatLanguages.English => "Note: some sources are unverified material (UNVERIFIED) — this is not official NOMAD knowledge.",
                _ => "Увага: серед джерел є неперевірений матеріал (UNVERIFIED) — це не офіційне знання NOMAD."
            });
        }
        return sb.ToString().TrimEnd();
    }

    public static string SearchText(SearchResponse response, string lang)
    {
        var l = L(lang);
        if (response.Count == 0)
        {
            return l switch
            {
                ChatLanguages.Russian => $"По запросу «{Truncate(response.Query, 80)}» в локальной базе знаний ничего не найдено.",
                ChatLanguages.English => $"Nothing was found in the local knowledge base for \"{Truncate(response.Query, 80)}\".",
                _ => $"За запитом «{Truncate(response.Query, 80)}» у локальній базі знань нічого не знайдено."
            };
        }

        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => $"Результаты поиска по запросу «{Truncate(response.Query, 80)}»: найдено {response.Count}.",
            ChatLanguages.English => $"Search results for \"{Truncate(response.Query, 80)}\": {response.Count} found.",
            _ => $"Результати пошуку за запитом «{Truncate(response.Query, 80)}»: знайдено {response.Count}."
        });
        var i = 1;
        foreach (var hit in response.Results)
        {
            sb.AppendLine();
            sb.AppendLine($"{i++}. {hit.Title} — {OriginLabel(hit.Origin, lang)} · {hit.SourceType}" +
                          (string.IsNullOrWhiteSpace(hit.SourceName) ? "" : $" · {hit.SourceName}") +
                          $" · id: {hit.DocumentId}");
            sb.AppendLine(hit.Snippet);
        }
        return sb.ToString().TrimEnd();
    }

    public static string Info(SystemSnapshot s, IReadOnlyList<CapabilityInfo> catalog, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };

        var sb = new StringBuilder();
        sb.AppendLine($"{s.Product} {s.Version} ({s.Edition}) — {s.Revision} · {T("етап", "этап", "stage")} {s.Stage}");
        sb.AppendLine($"{T("Призначення", "Назначение", "Purpose")}: {T("локальний офлайн-чат і база знань; працює без LLM та інтернету", "локальный офлайн-чат и база знаний; работает без LLM и интернета", "local offline chat and knowledge base; works without LLM or internet")}");
        sb.AppendLine($"{T("Платформа", "Платформа", "Platform")}: {s.PlatformOs} {s.PlatformVersion} · {s.Architecture} · {s.Framework}");
        sb.AppendLine($"{T("Профіль сумісності", "Профиль совместимости", "Compatibility profile")}: {s.Profile} [{s.ProfileStatus}]");
        sb.AppendLine($"{T("Корінь NOMAD", "Корень NOMAD", "NOMAD root")}: {s.RootPath} ({s.RootSource})");
        sb.AppendLine($"{T("База даних", "База данных", "Database")}: {s.DatabasePath} · {T("схема", "схема", "schema")} v{s.SchemaVersion} · {s.DatabaseStatus}");
        sb.AppendLine($"{T("Режим AI", "Режим AI", "AI mode")}: {s.DefaultAiMode} · LLM: {s.LlmStatus} · {T("Переклад", "Перевод", "Translation")}: {s.TranslationStatus}");
        sb.AppendLine($"{T("Локальний API", "Локальный API", "Local API")}: {s.ApiBaseUrl} ({T("лише loopback", "только loopback", "loopback only")})");
        sb.AppendLine();
        sb.AppendLine(CapabilitiesSummary(catalog, l));
        sb.AppendLine();
        sb.AppendLine(T("Детальніше: /help (команди), /status (стан системи).", "Подробнее: /help (команды), /status (состояние системы).", "More: /help (commands), /status (system state)."));
        return sb.ToString().TrimEnd();
    }

    public static string CapabilitiesSummary(IReadOnlyList<CapabilityInfo> catalog, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };

        var available = catalog.Where(c => c.Status is CapabilityStatuses.Tested or CapabilityStatuses.Implemented or CapabilityStatuses.Pass).ToList();
        var unavailable = catalog.Where(c => c.Status is CapabilityStatuses.NotConfigured or CapabilityStatuses.FoundationOnly or CapabilityStatuses.Planned or CapabilityStatuses.Deferred or CapabilityStatuses.Blocked or CapabilityStatuses.NotImplemented).ToList();

        var sb = new StringBuilder();
        sb.AppendLine(T("Доступно зараз:", "Доступно сейчас:", "Available now:"));
        foreach (var c in available)
            sb.AppendLine($"• {c.Name} [{c.Status}] — {c.Description}");
        sb.AppendLine();
        sb.AppendLine(T("Не налаштовано або в планах:", "Не настроено или в планах:", "Not configured or planned:"));
        foreach (var c in unavailable)
            sb.AppendLine($"• {c.Name} [{c.Status}]");
        return sb.ToString().TrimEnd();
    }

    public static string CapabilitiesFull(IReadOnlyList<CapabilityInfo> catalog, string lang)
    {
        var l = L(lang);
        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => "Каталог возможностей NOMAD (реальные статусы):",
            ChatLanguages.English => "NOMAD capabilities catalog (real statuses):",
            _ => "Каталог можливостей NOMAD (реальні статуси):"
        });
        foreach (var group in catalog.GroupBy(c => c.Group))
        {
            sb.AppendLine();
            sb.AppendLine($"[{group.Key}]");
            foreach (var c in group)
            {
                sb.AppendLine($"• {c.Name} — [{c.Status}]");
                sb.AppendLine($"  {c.Description}");
                if (!string.IsNullOrWhiteSpace(c.Usage))
                    sb.AppendLine($"  {l switch { ChatLanguages.Russian => "Использование", ChatLanguages.English => "Usage", _ => "Використання" }}: {c.Usage}");
                if (c.Dependencies.Count > 0)
                    sb.AppendLine($"  {l switch { ChatLanguages.Russian => "Зависимости", ChatLanguages.English => "Dependencies", _ => "Залежності" }}: {string.Join(", ", c.Dependencies)}");
            }
        }
        return sb.ToString().TrimEnd();
    }

    public static string Status(SystemSnapshot s, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };

        var sb = new StringBuilder();
        sb.AppendLine($"{T("Стан системи NOMAD", "Состояние системы NOMAD", "NOMAD system status")} · {s.Timestamp}");
        sb.AppendLine($"{T("Версія", "Версия", "Version")}: {s.Version} ({s.Revision}) · {T("схема БД", "схема БД", "DB schema")} v{s.SchemaVersion}");
        sb.AppendLine($"{T("Платформа", "Платформа", "Platform")}: {s.PlatformOs} {s.PlatformVersion} · {s.Architecture} · {s.Profile} [{s.ProfileStatus}]");
        sb.AppendLine($"{T("Корінь", "Корень", "Root")}: {s.RootPath} ({s.RootSource})");
        sb.AppendLine($"{T("Компоненти", "Компоненты", "Components")}:");
        foreach (var c in s.Components)
            sb.AppendLine($"  - {ComponentTitle(c.Name, l)}: {c.Status} — {c.Detail}");
        sb.AppendLine($"{T("Ресурси", "Ресурсы", "Resources")}: CPU {T("навантаження", "загрузка", "load")} {F(s.CpuLoadPercent)}% · RAM {F(s.TotalRamGb)} GB ({T("зайнято", "занято", "used")} {F(s.UsedRamGb)}, {T("вільно", "свободно", "free")} {F(s.AvailableRamGb)}) · {T("ядер", "ядер", "cores")}: {s.LogicalCores}");
        sb.AppendLine($"{T("API", "API", "API")}: {s.ApiBaseUrl} ({T("лише 127.0.0.1, LAN вимкнено", "только 127.0.0.1, LAN отключён", "127.0.0.1 only, LAN disabled")})");
        sb.AppendLine($"LLM: {s.LlmStatus} · {T("Переклад", "Перевод", "Translation")}: {s.TranslationStatus}");
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Коротка статична відповідь про версію NOMAD (без LLM). Не потребує повного знімка стану:
    /// продукт/версія/редакція/ревізія/етап — константи збірки, номер схеми — з відкритої БД.
    /// </summary>
    public static string VersionInfo(int schemaVersion, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"{NomadInfo.ProductName} {NomadInfo.Version} ({NomadInfo.Edition}) — ревизия {NomadInfo.Revision}, этап {NomadInfo.Stage}; схема БД v{schemaVersion}.",
        ChatLanguages.English => $"{NomadInfo.ProductName} {NomadInfo.Version} ({NomadInfo.Edition}) — revision {NomadInfo.Revision}, stage {NomadInfo.Stage}; DB schema v{schemaVersion}.",
        _ => $"{NomadInfo.ProductName} {NomadInfo.Version} ({NomadInfo.Edition}) — ревізія {NomadInfo.Revision}, етап {NomadInfo.Stage}; схема БД v{schemaVersion}."
    };

    /// <summary>Коротка статична відповідь про версію NOMAD із готового знімка стану.</summary>
    public static string VersionInfo(SystemSnapshot s, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"{s.Product} {s.Version} ({s.Edition}) — ревизия {s.Revision}, этап {s.Stage}; схема БД v{s.SchemaVersion}.",
        ChatLanguages.English => $"{s.Product} {s.Version} ({s.Edition}) — revision {s.Revision}, stage {s.Stage}; DB schema v{s.SchemaVersion}.",
        _ => $"{s.Product} {s.Version} ({s.Edition}) — ревізія {s.Revision}, етап {s.Stage}; схема БД v{s.SchemaVersion}."
    };

    /// <summary>Коротка статична відповідь про активну/вибрану модель локального AI (без запуску LLM).</summary>
    public static string ModelInfo(AiCurrentModelResponse? current, string llmStatus, string llmDetail, string lang)
    {
        var l = L(lang);
        var mode = string.IsNullOrWhiteSpace(current?.Mode) ? "AUTO" : current!.Mode;
        var model = current?.Model;
        var loaded = current?.Loaded == true;
        var detail = string.IsNullOrWhiteSpace(llmDetail) ? "" : $" {llmDetail.Trim()}";
        if (model is not null)
        {
            var size = model.SizeMb > 0 ? $" · {model.SizeMb.ToString("0.#", CultureInfo.InvariantCulture)} MB" : "";
            var name = $"{model.Name} ({model.Id}{size})";
            return l switch
            {
                ChatLanguages.Russian => loaded
                    ? $"Активная модель: {name}. Загружена в llama-server. Режим AI: {mode}; LLM: {llmStatus}."
                    : $"Выбранная модель: {name}. Ещё не загружена — загрузится при первом запросе. Режим AI: {mode}; LLM: {llmStatus}.{detail}",
                ChatLanguages.English => loaded
                    ? $"Active model: {name}. Loaded in llama-server. AI mode: {mode}; LLM: {llmStatus}."
                    : $"Selected model: {name}. Not loaded yet — it will load on the first request. AI mode: {mode}; LLM: {llmStatus}.{detail}",
                _ => loaded
                    ? $"Активна модель: {name}. Завантажена в llama-server. Режим AI: {mode}; LLM: {llmStatus}."
                    : $"Вибрана модель: {name}. Ще не завантажена — завантажиться за першим запитом. Режим AI: {mode}; LLM: {llmStatus}.{detail}"
            };
        }
        return l switch
        {
            ChatLanguages.Russian => $"Локальная модель не выбрана. Режим AI: {mode}; LLM: {llmStatus}.{detail}",
            ChatLanguages.English => $"No local model is selected. AI mode: {mode}; LLM: {llmStatus}.{detail}",
            _ => $"Локальна модель не вибрана. Режим AI: {mode}; LLM: {llmStatus}.{detail}"
        };
    }

    /// <summary>Результат безпечного обчислення простого арифметичного виразу (без LLM).</summary>
    public static string ArithmeticResult(string expression, string result, string lang) => $"{expression} = {result}";

    public static string ArithmeticInvalid(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Не удалось вычислить выражение. Поддерживаются числа, скобки и операции + - * / (например, 2+2*2).",
        ChatLanguages.English => "Could not evaluate the expression. Supported: numbers, parentheses and + - * / (for example, 2+2*2).",
        _ => "Не вдалося обчислити вираз. Підтримуються числа, дужки та операції + - * / (наприклад, 2+2*2)."
    };

    public static string ArithmeticTooComplex(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Выражение слишком длинное или сложное (лимит: 120 символов, 64 токена, глубина скобок 16, до 15 цифр в числе).",
        ChatLanguages.English => "The expression is too long or complex (limit: 120 characters, 64 tokens, parenthesis depth 16, up to 15 digits per number).",
        _ => "Вираз занадто довгий або складний (ліміт: 120 символів, 64 токени, глибина дужок 16, до 15 цифр у числі)."
    };

    public static string ArithmeticDivisionByZero(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Деление на ноль невозможно.",
        ChatLanguages.English => "Division by zero is not possible.",
        _ => "Ділення на нуль неможливе."
    };

    public static string ArithmeticOverflow(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Результат выходит за допустимые пределы вычисления.",
        ChatLanguages.English => "The result is outside the supported numeric range.",
        _ => "Результат виходить за допустимі межі обчислення."
    };

    /// <summary>Поточний локальний час/дата ОС із часовим поясом (без LLM, без мережі).</summary>
    public static string CurrentTime(DateTimeOffset now, string lang)
    {
        var l = L(lang);
        var culture = l switch
        {
            ChatLanguages.Russian => CultureInfo.GetCultureInfo("ru-RU"),
            ChatLanguages.English => CultureInfo.GetCultureInfo("en-GB"),
            _ => CultureInfo.GetCultureInfo("uk-UA")
        };
        string time, date;
        try
        {
            time = now.ToString("HH:mm:ss", culture);
            date = now.ToString("dddd, d MMMM yyyy", culture);
        }
        catch
        {
            time = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            date = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        var offset = now.ToString("zzz", CultureInfo.InvariantCulture);
        var zone = TimeZoneInfo.Local.Id;
        return l switch
        {
            ChatLanguages.Russian => $"Сейчас {time}, {date}. Часовой пояс: {zone} (UTC{offset}).",
            ChatLanguages.English => $"It is now {time}, {date}. Time zone: {zone} (UTC{offset}).",
            _ => $"Зараз {time}, {date}. Часовий пояс: {zone} (UTC{offset})."
        };
    }

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    public static string MemoryHelp(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Память NOMAD (MEMORY-01 + ADVANCED-01C):\n  /memory list [DRAFT|APPROVED|REJECTED] [категория]\n  /memory search <запрос>\n  /memory show <id>\n  /memory add <USER|PROJECT|PREFERENCE|EVENT> <текст>\n  /memory edit <id> <новый текст>\n  /memory approve <id>\n  /memory reject <id>\n  /memory delete <id>\n  /memory identity\n  /memory export\nПредложения памяти (ADVANCED-01C):\n  /memory suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS]   список предложений (новые первыми)\n  /memory suggestion <id>                                    детали предложения, источник, дубликат/конфликт\n  /memory conflicts                                          предложения с возможным конфликтом\n  /memory approve <id> [keep_old|replace|keep_both]          подтвердить (создаёт запись APPROVED + CONFIRMED)\n  /memory reject <id> [причина]                              отклонить (память не создаётся, повторно не предлагается)\n  /memory edit <id> <новый текст>                            редактировать DRAFT (редактирование ≠ подтверждение)\n  /memory allow <id>                                         снова разрешить отклонённый факт\n  /memory refuse-category <КАТЕГОРИЯ> | allow-category <КАТЕГОРИЯ>\n\nЧерновик (DRAFT) не является подтверждённым воспоминанием и не попадает в контекст; approve делает запись APPROVED + CONFIRMED. Секреты не сохраняются и не предлагаются. Автоматического подтверждения нет.",
        ChatLanguages.English => "NOMAD memory (MEMORY-01 + ADVANCED-01C):\n  /memory list [DRAFT|APPROVED|REJECTED] [category]\n  /memory search <query>\n  /memory show <id>\n  /memory add <USER|PROJECT|PREFERENCE|EVENT> <text>\n  /memory edit <id> <new text>\n  /memory approve <id>\n  /memory reject <id>\n  /memory delete <id>\n  /memory identity\n  /memory export\nMemory suggestions (ADVANCED-01C):\n  /memory suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS]   list suggestions (newest first)\n  /memory suggestion <id>                                    details, source, duplicate/conflict warning\n  /memory conflicts                                          suggestions with a possible conflict\n  /memory approve <id> [keep_old|replace|keep_both]          confirm (creates an APPROVED + CONFIRMED record)\n  /memory reject <id> [reason]                               reject (no memory created, not proposed again)\n  /memory edit <id> <new text>                               edit a DRAFT (editing is not approval)\n  /memory allow <id>                                         allow a rejected fact to be proposed again\n  /memory refuse-category <CATEGORY> | allow-category <CATEGORY>\n\nA draft (DRAFT) is not a confirmed memory and never enters the context; approve turns it into APPROVED + CONFIRMED. Secrets are never stored or proposed. There is no auto-approval.",
        _ => "Пам'ять NOMAD (MEMORY-01 + ADVANCED-01C):\n  /memory list [DRAFT|APPROVED|REJECTED] [категорія]\n  /memory search <запит>\n  /memory show <id>\n  /memory add <USER|PROJECT|PREFERENCE|EVENT> <текст>\n  /memory edit <id> <новий текст>\n  /memory approve <id>\n  /memory reject <id>\n  /memory delete <id>\n  /memory identity\n  /memory export\nПропозиції пам'яті (ADVANCED-01C):\n  /memory suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS]   список пропозицій (новіші перші)\n  /memory suggestion <id>                                    деталі пропозиції, джерело, дублікат/конфлікт\n  /memory conflicts                                          пропозиції з можливим конфліктом\n  /memory approve <id> [keep_old|replace|keep_both]          підтвердити (створює запис APPROVED + CONFIRMED)\n  /memory reject <id> [причина]                              відхилити (пам'ять не створюється, повторно не пропонується)\n  /memory edit <id> <новий текст>                            редагувати DRAFT (редагування ≠ затвердження)\n  /memory allow <id>                                         знову дозволити відхилений факт\n  /memory refuse-category <КАТЕГОРІЯ> | allow-category <КАТЕГОРІЯ>\n\nЧернетка (DRAFT) не є підтвердженим спогадом і не потрапляє в контекст; approve робить запис APPROVED + CONFIRMED. Секрети не зберігаються й не пропонуються. Автоматичного затвердження немає."
    };

    public static string MemoryList(IReadOnlyList<MemoryDraft> items, string lang)
    {
        var l = L(lang);
        if (items.Count == 0)
        {
            return l switch
            {
                ChatLanguages.Russian => "Записей памяти нет. Создать: /memory add <категория> <текст>.",
                ChatLanguages.English => "No memory records. Create one: /memory add <category> <text>.",
                _ => "Записів пам'яті немає. Створити: /memory add <категорія> <текст>."
            };
        }

        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => $"Записи памяти ({items.Count}):",
            ChatLanguages.English => $"Memory records ({items.Count}):",
            _ => $"Записи пам'яті ({items.Count}):"
        });
        foreach (var m in items)
            sb.AppendLine(MemoryLine(m));
        return sb.ToString().TrimEnd();
    }

    /// <summary>Один рядок списку: [СТАТУС · ДОСТОВІРНІСТЬ] id · КАТЕГОРІЯ · Заголовок: текст.</summary>
    public static string MemoryLine(MemoryDraft m)
    {
        var title = MemoryService.EffectiveTitle(m);
        var text = Truncate(m.Content, 120);
        var body = string.IsNullOrWhiteSpace(title) || title == Truncate(m.Content, 60) ? text : $"{title}: {text}";
        return $"- [{m.Status} · {m.Reliability}] {m.Id} · {m.Category} · {body}";
    }

    public static string MemoryShow(MemoryDraft m, string lang)
    {
        var l = L(lang);
        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => $"Запись памяти {m.Id}",
            ChatLanguages.English => $"Memory record {m.Id}",
            _ => $"Запис пам'яті {m.Id}"
        });
        sb.AppendLine($"  {(l == ChatLanguages.English ? "Title" : l == ChatLanguages.Russian ? "Заголовок" : "Заголовок")}: {MemoryService.EffectiveTitle(m)}");
        sb.AppendLine($"  {(l == ChatLanguages.English ? "Category" : "Категория")}: {m.Category} · {(l == ChatLanguages.English ? "Status" : "Статус")}: {m.Status} · {(l == ChatLanguages.English ? "Reliability" : "Достоверность")}: {m.Reliability}");
        sb.AppendLine($"  {(l == ChatLanguages.English ? "Source" : "Источник")}: {m.Source}" + (string.IsNullOrWhiteSpace(m.SourceRef) ? "" : $" ({m.SourceRef})"));
        if (!string.IsNullOrWhiteSpace(m.ProjectRef)) sb.AppendLine($"  {(l == ChatLanguages.English ? "Project" : "Проект")}: {m.ProjectRef}");
        sb.AppendLine($"  {(l == ChatLanguages.English ? "Created" : "Создано")}: {m.CreatedAt} · {(l == ChatLanguages.English ? "Updated" : "Обновлено")}: {m.UpdatedAt}" + (m.ConfirmedAt is null ? "" : $" · {(l == ChatLanguages.English ? "Confirmed" : "Подтверждено")}: {m.ConfirmedAt}"));
        sb.AppendLine($"  {(l == ChatLanguages.English ? "Text" : "Текст")}: {m.Content}");
        return sb.ToString().TrimEnd();
    }

    public static string MemorySearchEmpty(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "В памяти ничего не найдено по этому запросу.",
        ChatLanguages.English => "Nothing was found in memory for this query.",
        _ => "У пам'яті нічого не знайдено за цим запитом."
    };

    public static string MemorySearchResult(MemorySearchResponse r, string lang)
    {
        var l = L(lang);
        if (r.Count == 0) return MemorySearchEmpty(lang);
        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => $"Поиск в памяти «{r.Query}»: найдено {r.Count}",
            ChatLanguages.English => $"Memory search \"{r.Query}\": {r.Count} found",
            _ => $"Пошук у пам'яті «{r.Query}»: знайдено {r.Count}"
        });
        foreach (var m in r.Results)
            sb.AppendLine(MemoryLine(m) + (m.Score is null ? "" : $" · score {m.Score:0.##}"));
        return sb.ToString().TrimEnd();
    }

    public static string MemoryAdded(MemoryDraft m, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Черновик памяти создан: {m.Id} · {m.Category} · {m.Reliability} · статус {m.Status}. Утвердить: /memory approve {m.Id}",
        ChatLanguages.English => $"Memory draft created: {m.Id} · {m.Category} · {m.Reliability} · status {m.Status}. Approve: /memory approve {m.Id}",
        _ => $"Чернетку пам'яті створено: {m.Id} · {m.Category} · {m.Reliability} · статус {m.Status}. Затвердити: /memory approve {m.Id}"
    };

    public static string MemoryUpdated(string id, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Запись памяти обновлена: {id}.",
        ChatLanguages.English => $"Memory record updated: {id}.",
        _ => $"Запис пам'яті оновлено: {id}."
    };

    public static string MemoryStatusChanged(string id, string status, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Статус записи {id} изменён на {status}.",
        ChatLanguages.English => $"Record {id} status changed to {status}.",
        _ => $"Статус запису {id} змінено на {status}."
    };

    public static string MemoryDeleted(string id, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Запись памяти удалена: {id}.",
        ChatLanguages.English => $"Memory record deleted: {id}.",
        _ => $"Запис пам'яті видалено: {id}."
    };

    public static string MemoryNotFound(string id, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Запись памяти не найдена: {id}.",
        ChatLanguages.English => $"Memory record not found: {id}.",
        _ => $"Запис пам'яті не знайдено: {id}."
    };

    public static string MemoryInvalidCategory(string value, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Недопустимая категория «{value}». Допустимо: {string.Join(", ", MemoryCategories.UserAssignable)} (SYSTEM — только системная идентичность NOMAD).",
        ChatLanguages.English => $"Invalid category \"{value}\". Allowed: {string.Join(", ", MemoryCategories.UserAssignable)} (SYSTEM is reserved for NOMAD system identity).",
        _ => $"Недопустима категорія «{value}». Дозволено: {string.Join(", ", MemoryCategories.UserAssignable)} (SYSTEM — лише системна ідентичність NOMAD)."
    };

    public static string MemoryEmpty(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Текст записи памяти не может быть пустым.",
        ChatLanguages.English => "Memory record text cannot be empty.",
        _ => "Текст запису пам'яті не може бути порожнім."
    };

    public static string MemoryUsage(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Использование: /memory list | search <запрос> | show <id> | add <категория> <текст> | edit <id> <текст> | approve <id> | reject <id> | delete <id> | identity | export | suggestions | suggestion <id> | conflicts | allow <id> | refuse-category <категория> | allow-category <категория>. Подробнее: /memory help",
        ChatLanguages.English => "Usage: /memory list | search <query> | show <id> | add <category> <text> | edit <id> <text> | approve <id> | reject <id> | delete <id> | identity | export | suggestions | suggestion <id> | conflicts | allow <id> | refuse-category <category> | allow-category <category>. Details: /memory help",
        _ => "Використання: /memory list | search <запит> | show <id> | add <категорія> <текст> | edit <id> <текст> | approve <id> | reject <id> | delete <id> | identity | export | suggestions | suggestion <id> | conflicts | allow <id> | refuse-category <категорія> | allow-category <категорія>. Детальніше: /memory help"
    };

    public static string MemoryProtected(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Это системная идентичность NOMAD (SYSTEM): запись защищена от изменения и удаления.",
        ChatLanguages.English => "This is NOMAD system identity (SYSTEM): the record is protected from editing and deletion.",
        _ => "Це системна ідентичність NOMAD (SYSTEM): запис захищено від зміни й видалення."
    };

    public static string MemorySecretRejected(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Запись содержит данные, похожие на секрет (пароль, токен, ключ). Секреты в памяти не сохраняются.",
        ChatLanguages.English => "The record looks like it contains a secret (password, token, key). Secrets are never stored in memory.",
        _ => "Запис містить дані, схожі на секрет (пароль, токен, ключ). Секрети в пам'яті не зберігаються."
    };

    public static string MemoryRefused(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Вы просили это не запоминать — запись не создана.",
        ChatLanguages.English => "You asked not to remember this — the record was not created.",
        _ => "Ви просили це не запам'ятовувати — запис не створено."
    };

    public static string MemoryRefusalAck(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Хорошо, я не буду это запоминать.",
        ChatLanguages.English => "Okay, I will not remember this.",
        _ => "Добре, я не запам'ятовуватиму цю інформацію."
    };

    public static string MemoryRecallEmpty(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "В подтверждённой памяти пока ничего нет. Черновики не считаются памятью, пока вы их не подтвердите (/memory list).",
        ChatLanguages.English => "There is nothing in confirmed memory yet. Drafts do not count as memory until you approve them (/memory list).",
        _ => "У підтвердженій пам'яті поки нічого немає. Чернетки не вважаються пам'яттю, доки ви їх не підтвердите (/memory list)."
    };

    public static string MemoryRecall(IReadOnlyList<MemoryDraft> items, string lang)
    {
        var l = L(lang);
        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => $"Записи памяти (APPROVED; CONFIRMED имеет приоритет), записей {items.Count}:",
            ChatLanguages.English => $"Memory records (APPROVED; CONFIRMED first), {items.Count} records:",
            _ => $"Записи пам'яті (APPROVED; CONFIRMED має пріоритет), записів {items.Count}:"
        });
        foreach (var m in items)
            sb.AppendLine($"- [{m.Category} · {m.Reliability}] {MemoryService.EffectiveTitle(m)}: {Truncate(m.Content, 200)} ({(l == ChatLanguages.English ? "source" : "джерело")}: {m.Source})");
        return sb.ToString().TrimEnd();
    }

    public static string MemoryIdentityList(IReadOnlyList<MemoryDraft> items, string lang)
    {
        var l = L(lang);
        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => $"Системная идентичность NOMAD (SYSTEM, защищено), записей {items.Count}:",
            ChatLanguages.English => $"NOMAD system identity (SYSTEM, protected), {items.Count} records:",
            _ => $"Системна ідентичність NOMAD (SYSTEM, захищено), записів {items.Count}:"
        });
        foreach (var m in items)
            sb.AppendLine($"- {m.Title}: {Truncate(m.Content, 260)}");
        return sb.ToString().TrimEnd();
    }

    public static string MemoryContextReply(MemoryContextResult ctx, string lang)
    {
        var l = L(lang);
        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => "Найдено в памяти NOMAD:",
            ChatLanguages.English => "Found in NOMAD memory:",
            _ => "Знайдено в пам'яті NOMAD:"
        });
        foreach (var i in ctx.Items)
        {
            var label = i.Reliability == MemoryReliabilities.Confirmed
                ? (l == ChatLanguages.Russian ? "подтверждено (CONFIRMED)" : l == ChatLanguages.English ? "confirmed (CONFIRMED)" : "підтверджено (CONFIRMED)")
                : (l == ChatLanguages.Russian ? $"не подтверждено ({i.Reliability})" : l == ChatLanguages.English ? $"not confirmed ({i.Reliability})" : $"не підтверджено ({i.Reliability})");
            sb.AppendLine($"- [{i.Category} · {label}] {i.Title}: {i.Content}" + (string.IsNullOrWhiteSpace(i.Source) ? "" : $" ({i.Source})"));
        }
        var anyUnconfirmed = ctx.Items.Any(i => i.Reliability != MemoryReliabilities.Confirmed);
        if (anyUnconfirmed)
        {
            sb.AppendLine();
            sb.AppendLine(l switch
            {
                ChatLanguages.Russian => "Записи с пометкой «не подтверждено» — это не CONFIRMED-факты.",
                ChatLanguages.English => "Records marked \"not confirmed\" are not CONFIRMED facts.",
                _ => "Записи з позначкою «не підтверджено» — це не CONFIRMED-факти."
            });
        }
        return sb.ToString().TrimEnd();
    }

    public static string MemoryExportDone(int count, string location, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Экспорт памяти выполнен: записей {count} → {location}",
        ChatLanguages.English => $"Memory exported: {count} records → {location}",
        _ => $"Експорт пам'яті виконано: записів {count} → {location}"
    };

    // ==================== ADVANCED-01C: Memory Suggestions ====================

    /// <summary>Стисле сповіщення в чаті (meta відповіді): не блокує чат і не є підтвердженням пам'яті.</summary>
    public static string MemorySuggestionNotice(int count, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Найдена информация, которую можно сохранить в памяти (предложений: {count}). Просмотреть: /memory suggestions",
        ChatLanguages.English => $"Found information that can be saved to memory (suggestions: {count}). Review: /memory suggestions",
        _ => $"Знайдено інформацію, яку можна зберегти в пам'яті (пропозицій: {count}). Переглянути: /memory suggestions"
    };

    public static string MemorySuggestionUsage(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Использование: /memory suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS] | suggestion <id> | conflicts | approve <id> [keep_old|replace|keep_both] | reject <id> [причина] | edit <id> <текст> | allow <id> | refuse-category <КАТЕГОРИЯ> | allow-category <КАТЕГОРИЯ>. Подробнее: /memory help",
        ChatLanguages.English => "Usage: /memory suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS] | suggestion <id> | conflicts | approve <id> [keep_old|replace|keep_both] | reject <id> [reason] | edit <id> <text> | allow <id> | refuse-category <CATEGORY> | allow-category <CATEGORY>. Details: /memory help",
        _ => "Використання: /memory suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS] | suggestion <id> | conflicts | approve <id> [keep_old|replace|keep_both] | reject <id> [причина] | edit <id> <текст> | allow <id> | refuse-category <КАТЕГОРІЯ> | allow-category <КАТЕГОРІЯ>. Детальніше: /memory help"
    };

    public static string MemorySuggestionLine(MemorySuggestionRecord s)
    {
        var line = $"- [{s.Status} · {s.Category} · {s.Confidence}] {s.Id} · {Truncate(s.Content, 120)}";
        if (!string.IsNullOrWhiteSpace(s.DuplicateOf)) line += $" · дублікат: {s.DuplicateOf}";
        if (!string.IsNullOrWhiteSpace(s.ConflictWith)) line += $" · конфлікт: {s.ConflictWith}";
        return line;
    }

    public static string MemorySuggestionList(MemorySuggestionListResponse r, IReadOnlyList<string>? refusedCategories, string lang, bool conflictsOnly = false)
    {
        var l = L(lang);
        var sb = new StringBuilder();
        if (r.Count == 0)
        {
            sb.AppendLine(conflictsOnly
                ? l switch
                {
                    ChatLanguages.Russian => "Конфликтных предложений памяти нет.",
                    ChatLanguages.English => "No conflicting memory suggestions.",
                    _ => "Конфліктних пропозицій пам'яті немає."
                }
                : l switch
                {
                    ChatLanguages.Russian => "Предложений памяти нет. Новые факты из сообщений появляются здесь как DRAFT и требуют вашего решения.",
                    ChatLanguages.English => "No memory suggestions. New facts from your messages appear here as DRAFT and require your decision.",
                    _ => "Пропозицій пам'яті немає. Нові факти з повідомлень з'являються тут як DRAFT і потребують вашого рішення."
                });
        }
        else
        {
            sb.AppendLine(conflictsOnly
                ? l switch
                {
                    ChatLanguages.Russian => $"Конфликтные предложения памяти ({r.Count}):",
                    ChatLanguages.English => $"Conflicting memory suggestions ({r.Count}):",
                    _ => $"Конфліктні пропозиції пам'яті ({r.Count}):"
                }
                : l switch
                {
                    ChatLanguages.Russian => $"Предложения памяти ({r.Count}) · DRAFT: {r.Draft} · конфликтов: {r.Conflicts}:",
                    ChatLanguages.English => $"Memory suggestions ({r.Count}) · DRAFT: {r.Draft} · conflicts: {r.Conflicts}:",
                    _ => $"Пропозиції пам'яті ({r.Count}) · DRAFT: {r.Draft} · конфліктів: {r.Conflicts}:"
                });
            foreach (var s in r.Suggestions)
                sb.AppendLine(MemorySuggestionLine(s));
        }
        if (refusedCategories is { Count: > 0 })
        {
            sb.AppendLine(l switch
            {
                ChatLanguages.Russian => $"Запрещённые категории предложений: {string.Join(", ", refusedCategories)}",
                ChatLanguages.English => $"Refused suggestion categories: {string.Join(", ", refusedCategories)}",
                _ => $"Заборонені категорії пропозицій: {string.Join(", ", refusedCategories)}"
            });
        }
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => "Подтвердить: /memory approve <id> · Изменить: /memory edit <id> <текст> · Отклонить: /memory reject <id>. DRAFT не попадает в контекст LLM.",
            ChatLanguages.English => "Confirm: /memory approve <id> · Edit: /memory edit <id> <text> · Reject: /memory reject <id>. DRAFT never enters the LLM context.",
            _ => "Підтвердити: /memory approve <id> · Змінити: /memory edit <id> <текст> · Відхилити: /memory reject <id>. DRAFT не потрапляє в контекст LLM."
        });
        return sb.ToString().TrimEnd();
    }

    public static string MemorySuggestionShow(MemorySuggestionRecord s, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new StringBuilder();
        sb.AppendLine($"{T("Пропозиція пам'яті", "Предложение памяти", "Memory suggestion")} {s.Id}");
        sb.AppendLine($"  {T("Статус", "Статус", "Status")}: {s.Status} · {T("Категорія", "Категория", "Category")}: {s.Category} (→ {s.TargetMemoryCategory}) · {T("Впевненість", "Уверенность", "Confidence")}: {s.Confidence} ({F(s.ConfidenceScore)})");
        sb.AppendLine($"  {T("Джерело", "Источник", "Source")}: {s.SourceType}" +
                      (string.IsNullOrWhiteSpace(s.SourceMessageId) ? "" : $" · {T("повідомлення", "сообщение", "message")}: {s.SourceMessageId}") +
                      (string.IsNullOrWhiteSpace(s.ConversationId) ? "" : $" · {T("розмова", "разговор", "conversation")}: {s.ConversationId}"));
        sb.AppendLine($"  {T("Створено", "Создано", "Created")}: {s.CreatedAt} · {T("Оновлено", "Обновлено", "Updated")}: {s.UpdatedAt}");
        if (!string.IsNullOrWhiteSpace(s.DuplicateOf))
            sb.AppendLine($"  {T("Дублікат", "Дубликат", "Duplicate")}: {s.DuplicateOf}" + (string.IsNullOrWhiteSpace(s.DuplicateKind) ? "" : $" ({s.DuplicateKind})"));
        if (!string.IsNullOrWhiteSpace(s.ConflictWith))
        {
            sb.AppendLine($"  {T("Можлива суперечність", "Возможное противоречие", "Possible conflict")}: {s.ConflictWith}");
            if (!string.IsNullOrWhiteSpace(s.ConflictReason)) sb.AppendLine($"  {T("Причина", "Причина", "Reason")}: {s.ConflictReason}");
            if (!string.IsNullOrWhiteSpace(s.ConflictOldFact)) sb.AppendLine($"  {T("Старий факт", "Старый факт", "Old fact")}: {Truncate(s.ConflictOldFact!, 200)}");
        }
        if (!string.IsNullOrWhiteSpace(s.DecisionAt))
            sb.AppendLine($"  {T("Рішення", "Решение", "Decision")}: {s.DecisionAt}" + (string.IsNullOrWhiteSpace(s.DecisionReason) ? "" : $" ({s.DecisionReason})"));
        if (!string.IsNullOrWhiteSpace(s.MemoryId))
            sb.AppendLine($"  {T("Запис пам'яті", "Запись памяти", "Memory record")}: {s.MemoryId}");
        sb.AppendLine($"  {T("Текст", "Текст", "Text")}: {s.Content}");
        if (!string.IsNullOrWhiteSpace(s.SourceText))
            sb.AppendLine($"  {T("Повідомлення-джерело", "Сообщение-источник", "Source message")}: {Truncate(s.SourceText, 300)}");
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => $"  Действия: /memory approve {s.Id} [keep_old|replace|keep_both] · /memory edit {s.Id} <текст> · /memory reject {s.Id}",
            ChatLanguages.English => $"  Actions: /memory approve {s.Id} [keep_old|replace|keep_both] · /memory edit {s.Id} <text> · /memory reject {s.Id}",
            _ => $"  Дії: /memory approve {s.Id} [keep_old|replace|keep_both] · /memory edit {s.Id} <текст> · /memory reject {s.Id}"
        });
        return sb.ToString().TrimEnd();
    }

    public static string MemorySuggestionApproved(MemorySuggestionRecord s, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Предложение {s.Id} подтверждено вами; создана запись памяти {s.MemoryId} (APPROVED, CONFIRMED).",
        ChatLanguages.English => $"Suggestion {s.Id} approved by you; memory record {s.MemoryId} created (APPROVED, CONFIRMED).",
        _ => $"Пропозицію {s.Id} затверджено вами; створено запис пам'яті {s.MemoryId} (APPROVED, CONFIRMED)."
    };

    public static string MemorySuggestionKeptOld(MemorySuggestionRecord s, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Оставлен старый факт; предложение {s.Id} отклонено, память не изменена.",
        ChatLanguages.English => $"Kept the old fact; suggestion {s.Id} rejected, memory unchanged.",
        _ => $"Залишено старий факт; пропозицію {s.Id} відхилено, пам'ять не змінено."
    };

    public static string MemorySuggestionRejected(MemorySuggestionRecord s, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Предложение {s.Id} отклонено; запись памяти не создана. Повторно предлагаться не будет (разрешить: /memory allow {s.Id}).",
        ChatLanguages.English => $"Suggestion {s.Id} rejected; no memory record created. It will not be proposed again (allow: /memory allow {s.Id}).",
        _ => $"Пропозицію {s.Id} відхилено; запис пам'яті не створено. Повторно не пропонуватиметься (дозволити: /memory allow {s.Id})."
    };

    public static string MemorySuggestionEdited(MemorySuggestionRecord s, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Предложение {s.Id} отредактировано (статус {s.Status}). Редактирование не является подтверждением; подтвердить: /memory approve {s.Id}.",
        ChatLanguages.English => $"Suggestion {s.Id} edited (status {s.Status}). Editing is not approval; confirm: /memory approve {s.Id}.",
        _ => $"Пропозицію {s.Id} відредаговано (статус {s.Status}). Редагування не є затвердженням; підтвердити: /memory approve {s.Id}."
    };

    public static string MemorySuggestionAllowed(MemorySuggestionRecord s, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Предложение {s.Id} снова разрешено предлагать (отказ снят).",
        ChatLanguages.English => $"Suggestion {s.Id} may be proposed again (refusal cleared).",
        _ => $"Пропозицію {s.Id} знову дозволено пропонувати (відмову знято)."
    };

    public static string MemorySuggestionNotFound(string id, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Предложение памяти не найдено: {id}.",
        ChatLanguages.English => $"Memory suggestion not found: {id}.",
        _ => $"Пропозицію пам'яті не знайдено: {id}."
    };

    public static string MemorySuggestionAlreadyDecided(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Предложение уже решено (APPROVED или REJECTED); повторное решение невозможно, дубликат памяти не создаётся.",
        ChatLanguages.English => "The suggestion is already decided (APPROVED or REJECTED); it cannot be decided again and no duplicate memory is created.",
        _ => "Пропозицію вже вирішено (APPROVED або REJECTED); повторне рішення неможливе, дублікат пам'яті не створюється."
    };

    public static string MemorySuggestionConflictActionRequired(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Предложение противоречит подтверждённой памяти. Укажите действие: /memory approve <id> keep_old (оставить старый факт) | replace (заменить старый) | keep_both (сохранить оба).",
        ChatLanguages.English => "The suggestion conflicts with confirmed memory. Choose an action: /memory approve <id> keep_old (keep the old fact) | replace (replace the old one) | keep_both (keep both).",
        _ => "Пропозиція суперечить підтвердженій пам'яті. Вкажіть дію: /memory approve <id> keep_old (залишити старий факт) | replace (замінити старий) | keep_both (зберегти обидва)."
    };

    public static string MemorySuggestionDuplicate(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Такой факт уже есть в подтверждённой памяти; новый дубликат не создан.",
        ChatLanguages.English => "This fact already exists in confirmed memory; no duplicate was created.",
        _ => "Такий факт уже є в підтвердженій пам'яті; новий дублікат не створено."
    };

    public static string MemorySuggestionInvalidStatus(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Недопустимый статус предложения. Допустимо: DRAFT, APPROVED, REJECTED.",
        ChatLanguages.English => "Invalid suggestion status. Allowed: DRAFT, APPROVED, REJECTED.",
        _ => "Недопустимий статус пропозиції. Дозволено: DRAFT, APPROVED, REJECTED."
    };

    public static string MemoryCategoryRefused(string category, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Предложения категории {category} запрещены; новые факты этой категории предлагаться не будут. Разрешить: /memory allow-category {category}",
        ChatLanguages.English => $"Suggestions of category {category} are refused; new facts of this category will not be proposed. Allow: /memory allow-category {category}",
        _ => $"Пропозиції категорії {category} заборонено; нові факти цієї категорії не пропонуватимуться. Дозволити: /memory allow-category {category}"
    };

    public static string MemoryCategoryAllowed(string category, bool removed, string lang)
    {
        var l = L(lang);
        if (!removed)
        {
            return l switch
            {
                ChatLanguages.Russian => $"Категория {category} не была запрещена.",
                ChatLanguages.English => $"Category {category} was not refused.",
                _ => $"Категорію {category} не було заборонено."
            };
        }
        return l switch
        {
            ChatLanguages.Russian => $"Предложения категории {category} снова разрешены.",
            ChatLanguages.English => $"Suggestions of category {category} are allowed again.",
            _ => $"Пропозиції категорії {category} знову дозволено."
        };
    }

    public static string LangSwitched(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Хорошо, отвечаю по-русски.",
        ChatLanguages.English => "Okay, I will answer in English.",
        _ => "Добре, відповідатиму українською."
    };

    public static string LangUsage(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Использование: /lang uk|ru|en|auto",
        ChatLanguages.English => "Usage: /lang uk|ru|en|auto",
        _ => "Використання: /lang uk|ru|en|auto"
    };

    public static string LangAutoSet(string uiLang) => L(uiLang) switch
    {
        ChatLanguages.Russian => "Язык ответов: auto (по языку сообщения).",
        ChatLanguages.English => "Response language set to auto (match the message language).",
        _ => "Мову відповідей встановлено: auto (за мовою повідомлення)."
    };

    public static string LangSet(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Язык ответов: русский.",
        ChatLanguages.English => "Response language: English.",
        _ => "Мову відповідей встановлено: українська."
    };

    public static string NewConversation(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Создан новый разговор.",
        ChatLanguages.English => "New conversation created.",
        _ => "Створено нову розмову."
    };

    public static string ConversationNotFound(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Разговор не найден.",
        ChatLanguages.English => "Conversation not found.",
        _ => "Розмову не знайдено."
    };

    public static string HistoryList(IReadOnlyList<ChatConversation> items, string lang)
    {
        var l = L(lang);
        if (items.Count == 0)
        {
            return l switch
            {
                ChatLanguages.Russian => "История разговоров пуста. Начать новый: /new",
                ChatLanguages.English => "Conversation history is empty. Start a new one: /new",
                _ => "Історія розмов порожня. Почати нову: /new"
            };
        }
        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => $"Разговоры ({items.Count}):",
            ChatLanguages.English => $"Conversations ({items.Count}):",
            _ => $"Розмови ({items.Count}):"
        });
        for (var i = 0; i < items.Count; i++)
        {
            var c = items[i];
            var unit = l switch
            {
                ChatLanguages.Russian => "сообщ.",
                ChatLanguages.English => "msg",
                _ => "повід."
            };
            sb.AppendLine($"- {i + 1}. {c.Title} · {c.Id} · {c.MessageCount} {unit} · {c.UpdatedAt}");
        }
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => "Открыть: /open <номер|id>",
            ChatLanguages.English => "Open: /open <number|id>",
            _ => "Відкрити: /open <номер|id>"
        });
        return sb.ToString().TrimEnd();
    }

    public static string ContextCleared(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Активный контекст разговора очищен. Полная история сохранена.",
        ChatLanguages.English => "Active conversation context cleared. Full history is kept.",
        _ => "Активний контекст розмови очищено. Повна історія збережена."
    };

    public static string DocsList(IReadOnlyList<KnowledgeDocument> docs, string lang)
    {
        var l = L(lang);
        if (docs.Count == 0)
        {
            return l switch
            {
                ChatLanguages.Russian => "База знаний пуста. Добавьте документ TXT/MD/PDF/DOCX/RTF в разделе «Знания» или командой /import <путь>.",
                ChatLanguages.English => "The knowledge base is empty. Add a TXT/MD/PDF/DOCX/RTF document in the Knowledge section or with /import <path>.",
                _ => "База знань порожня. Додайте документ TXT/MD/PDF/DOCX/RTF у розділі «Знання» або командою /import <шлях>."
            };
        }

        var sb = new StringBuilder();
        sb.AppendLine(l switch
        {
            ChatLanguages.Russian => $"Документы базы знаний ({docs.Count}):",
            ChatLanguages.English => $"Knowledge base documents ({docs.Count}):",
            _ => $"Документи бази знань ({docs.Count}):"
        });
        var n = 1;
        foreach (var d in docs)
        {
            var unit = l switch
            {
                ChatLanguages.Russian => "фрагм.",
                ChatLanguages.English => "chunks",
                _ => "фрагм."
            };
            var source = string.IsNullOrWhiteSpace(d.SourceName) ? "" : $" · {d.SourceName}";
            var pages = d.PageCount is > 0 ? $" · {d.PageCount} {l switch { ChatLanguages.Russian => "стр.", ChatLanguages.English => "p.", _ => "стор." }}" : "";
            sb.AppendLine($"{n++}. {d.Title} · {d.Origin} · {d.SourceType}{source} · {d.ChunkCount} {unit}{pages} · {d.Id}");
        }
        return sb.ToString().TrimEnd();
    }

    public static string DocsUsage(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Использование: /docs [list [SYSTEM|USER|UNVERIFIED] [txt|md|pdf|docx|rtf|builtin]] | /docs show <id|номер> | /docs delete <id|номер>",
        ChatLanguages.English => "Usage: /docs [list [SYSTEM|USER|UNVERIFIED] [txt|md|pdf|docx|rtf|builtin]] | /docs show <id|number> | /docs delete <id|number>",
        _ => "Використання: /docs [list [SYSTEM|USER|UNVERIFIED] [txt|md|pdf|docx|rtf|builtin]] | /docs show <id|номер> | /docs delete <id|номер>"
    };

    public static string DocumentNotFound(string arg, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Документ «{arg}» не найден. Список: /docs",
        ChatLanguages.English => $"Document \"{arg}\" not found. List: /docs",
        _ => $"Документ «{arg}» не знайдено. Список: /docs"
    };

    public static string DocShow(KnowledgeDocument doc, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new StringBuilder();
        sb.AppendLine($"{T("Документ", "Документ", "Document")}: {doc.Title}");
        sb.AppendLine($"ID: {doc.Id}");
        sb.AppendLine($"{T("Формат", "Формат", "Format")}: {doc.SourceType} · {T("походження", "происхождение", "origin")}: {doc.Origin} ({OriginLabel(doc.Origin, lang)})");
        sb.AppendLine($"{T("Джерело", "Источник", "Source")}: {(string.IsNullOrWhiteSpace(doc.SourceName) ? "—" : doc.SourceName)}");
        sb.AppendLine($"{T("Мова", "Язык", "Language")}: {doc.Language ?? "—"}");
        sb.AppendLine($"{T("Імпортовано", "Импортировано", "Imported")}: {doc.ImportedAt} · {T("оновлено", "обновлено", "updated")}: {doc.UpdatedAt}");
        sb.AppendLine($"{T("Розмір файлу", "Размер файла", "File size")}: {doc.OriginalSizeBytes} {T("байт", "байт", "bytes")} · {T("текст", "текст", "text")}: {doc.CharCount} {T("символів", "символов", "chars")} · {T("фрагментів", "фрагментов", "chunks")}: {doc.ChunkCount}");
        if (doc.PageCount is > 0) sb.AppendLine($"{T("Сторінок", "Страниц", "Pages")}: {doc.PageCount}");
        sb.AppendLine($"SHA-256: {doc.Checksum}");
        if (doc.Warnings.Count > 0)
        {
            sb.AppendLine(T("Попередження:", "Предупреждения:", "Warnings:"));
            foreach (var w in doc.Warnings) sb.AppendLine($"• {w}");
        }
        sb.AppendLine(T("Фрагмент тексту:", "Фрагмент текста:", "Text excerpt:"));
        var content = doc.Content ?? "";
        sb.AppendLine(content.Length <= 600 ? content : content[..600] + "…");
        return sb.ToString().TrimEnd();
    }

    public static string DocDeleted(string id, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Документ удалён вместе с поисковым индексом: {id}.",
        ChatLanguages.English => $"Document deleted together with its search index: {id}.",
        _ => $"Документ видалено разом із пошуковим індексом: {id}."
    };

    public static string ImportDuplicate(KnowledgeDocument doc, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Документ уже есть в базе знаний: {doc.Title} ({doc.Origin}, {doc.SourceType}) — дубликат не создан.",
        ChatLanguages.English => $"The document is already in the knowledge base: {doc.Title} ({doc.Origin}, {doc.SourceType}) — duplicate not created.",
        _ => $"Документ уже є в базі знань: {doc.Title} ({doc.Origin}, {doc.SourceType}) — дублікат не створено."
    };

    public static string ImportBatchSummary(BatchImportResult result, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Импорт: добавлено {result.Imported}, дубликатов {result.Duplicates}, ошибок {result.Failed} из {result.Total}.",
        ChatLanguages.English => $"Import: added {result.Imported}, duplicates {result.Duplicates}, failed {result.Failed} of {result.Total}.",
        _ => $"Імпорт: додано {result.Imported}, дублікатів {result.Duplicates}, помилок {result.Failed} із {result.Total}."
    };

    public static string UnknownCommand(string command, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Неизвестная команда: {command}. Введите /help, чтобы увидеть список команд.",
        ChatLanguages.English => $"Unknown command: {command}. Type /help to see the list of commands.",
        _ => $"Невідома команда: {command}. Введіть /help, щоб побачити список команд."
    };

    public static string TranslateUsage(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => """
            Перевод (NOMAD Translation Engine). Использование:
              /translate <текст>                    перевести (целевой язык — по настройкам/предпочтениям)
              /translate <uk|ru|en> <текст>         перевести указанным языком
              /translate to <uk|ru|en> <текст>      перевести на язык
              /translate from <auto|uk|ru|en> to <uk|ru|en> <текст>
              /translate detect <текст>             определить язык текста
              /translate languages                  поддерживаемые языки и направления
              /translate engines                    зарегистрированные движки и их состояние
              /translate status                     состояние модуля перевода
            Пример: /translate to en Привет, как дела?
            """,
        ChatLanguages.English => """
            Translation (NOMAD Translation Engine). Usage:
              /translate <text>                    translate (target language from settings/preferences)
              /translate <uk|ru|en> <text>         translate into the given language
              /translate to <uk|ru|en> <text>      translate into the language
              /translate from <auto|uk|ru|en> to <uk|ru|en> <text>
              /translate detect <text>             detect the language of the text
              /translate languages                 supported languages and directions
              /translate engines                   registered engines and their state
              /translate status                    translation module status
            Example: /translate to en Привіт, як справи?
            """,
        _ => """
            Переклад (NOMAD Translation Engine). Використання:
              /translate <текст>                    перекласти (цільова мова — за налаштуваннями/уподобаннями)
              /translate <uk|ru|en> <текст>         перекласти вказаною мовою
              /translate to <uk|ru|en> <текст>      перекласти на мову
              /translate from <auto|uk|ru|en> to <uk|ru|en> <текст>
              /translate detect <текст>             визначити мову тексту
              /translate languages                  підтримувані мови та напрямки
              /translate engines                    зареєстровані рушії та їхній стан
              /translate status                     стан модуля перекладу
            Приклад: /translate to en Привіт, як справи?
            """
    };

    public static string TranslateDone(TranslationResult result, string lang)
    {
        var target = string.IsNullOrWhiteSpace(result.TargetLanguage) ? "?" : result.TargetLanguage;
        var engine = string.IsNullOrWhiteSpace(result.ProviderId) || result.ProviderId == "none" ? "" : ", " + result.ProviderId;
        return L(lang) switch
        {
            ChatLanguages.Russian => $"Перевод ({result.DetectedLanguage} → {target}{engine}):\n{result.TranslatedText}",
            ChatLanguages.English => $"Translation ({result.DetectedLanguage} → {target}{engine}):\n{result.TranslatedText}",
            _ => $"Переклад ({result.DetectedLanguage} → {target}{engine}):\n{result.TranslatedText}"
        };
    }

    public static string TranslateSameLanguage(string? text, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Язык оригинала и целевой язык совпадают: текст возвращён без изменений.\n{text}",
        ChatLanguages.English => $"The source and target languages are the same: the text is returned unchanged.\n{text}",
        _ => $"Мова оригіналу й цільова мова збігаються: текст повернуто без змін.\n{text}"
    };

    public static string TranslateNotConfigured(string message, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Перевод: NOT CONFIGURED.\n{message}",
        ChatLanguages.English => $"Translation: NOT CONFIGURED.\n{message}",
        _ => $"Переклад: NOT CONFIGURED.\n{message}"
    };

    public static string TranslateEngineUnavailable(string message, string lang) => L(lang) switch
    {
        ChatLanguages.Russian =>
            "Перевод не выполнен: TRANSLATION_ENGINE_UNAVAILABLE — движок перевода недоступен. Текст не изменён.\n" + message +
            "\nОпределение языка и перевод в том же языке работают без LLM. Локальную модель можно подключить командой /ai.",
        ChatLanguages.English =>
            "Translation was not performed: TRANSLATION_ENGINE_UNAVAILABLE — the translation engine is unavailable. The text is unchanged.\n" + message +
            "\nLanguage detection and same-language passthrough work without an LLM. You can connect a local model with /ai.",
        _ =>
            "Переклад не виконано: TRANSLATION_ENGINE_UNAVAILABLE — рушій перекладу недоступний. Текст не змінено.\n" + message +
            "\nВизначення мови та переклад однаковою мовою працюють без LLM. Локальну модель можна підключити командою /ai."
    };

    public static string TranslateAmbiguous(string message, string lang) => L(lang) switch
    {
        ChatLanguages.Russian =>
            "Не удалось надёжно определить язык текста. Укажите исходный язык явно: /translate from uk to en <текст>.\n" + message,
        ChatLanguages.English =>
            "The language of the text could not be determined reliably. Specify the source language explicitly: /translate from uk to en <text>.\n" + message,
        _ =>
            "Не вдалося надійно визначити мову тексту. Вкажіть вихідну мову явно: /translate from uk to en <текст>.\n" + message
    };

    public static string TranslateError(string status, string message, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Перевод не выполнен [{status}].\n{message}",
        ChatLanguages.English => $"Translation failed [{status}].\n{message}",
        _ => $"Переклад не виконано [{status}].\n{message}"
    };

    public static string TranslateDetect(Translation.LanguageDetectionResult detection, string lang)
    {
        var yes = L(lang) switch { ChatLanguages.Russian => "да", ChatLanguages.English => "yes", _ => "так" };
        var no = L(lang) switch { ChatLanguages.Russian => "нет", ChatLanguages.English => "no", _ => "ні" };
        var alts = detection.Alternatives.Count > 0 ? string.Join(", ", detection.Alternatives) : "—";
        var mixed = detection.Mixed ? yes : no;
        var ambiguous = detection.Ambiguous ? yes : no;
        var codeLike = detection.IsCodeLike ? yes : no;
        var score = detection.Score is null ? "" : $", score {detection.Score.Value.ToString("0.##", CultureInfo.InvariantCulture)}";
        var lines = L(lang) switch
        {
            ChatLanguages.Russian =>
                $"Язык: {detection.Language} ({detection.ConfidenceName}{score})\n" +
                $"Неоднозначно: {ambiguous}; смешанный текст: {mixed}; код/команда/данные: {codeLike}; альтернативы: {alts}\n" +
                $"Причина: {detection.Reason}",
            ChatLanguages.English =>
                $"Language: {detection.Language} ({detection.ConfidenceName}{score})\n" +
                $"Ambiguous: {ambiguous}; mixed text: {mixed}; code/command/data: {codeLike}; alternatives: {alts}\n" +
                $"Reason: {detection.Reason}",
            _ =>
                $"Мова: {detection.Language} ({detection.ConfidenceName}{score})\n" +
                $"Неоднозначність: {ambiguous}; змішаний текст: {mixed}; код/команда/дані: {codeLike}; альтернативи: {alts}\n" +
                $"Причина: {detection.Reason}"
        };
        if (detection.Language == "und")
        {
            var note = L(lang) switch
            {
                ChatLanguages.Russian => "Мова не определена: недостаточно данных или текст технический/неоднозначный.",
                ChatLanguages.English => "Language is undetermined: not enough data or the text is technical/ambiguous.",
                _ => "Мову не визначено: недостатньо даних або текст технічний/неоднозначний."
            };
            lines = note + "\n" + lines;
        }
        return lines;
    }

    public static string TranslateStatus(Translation.TranslationStatusInfo info, string lang)
    {
        var sb = new StringBuilder();
        switch (L(lang))
        {
            case ChatLanguages.Russian:
                sb.AppendLine($"Translation Engine: {info.Status}");
                sb.AppendLine(info.Detail);
                sb.AppendLine($"Языки: uk, ru, en; исходный по умолчанию: {info.DefaultSourceLanguage}; целевой: {info.DefaultTargetLanguage}; движок: {info.DefaultEngine}");
                sb.AppendLine($"Облачный перевод: запрещён (AllowCloud={info.AllowCloud.ToString().ToLowerInvariant()}); лимит текста: {info.MaxInputCharacters} симв.; одновременных запросов: {info.MaxConcurrentRequests}; тайм-аут: {info.TimeoutSeconds} с.");
                sb.AppendLine($"Language Detector: {info.DetectorStatus}; Translation Router: {info.RouterStatus}");
                sb.AppendLine("Движки:");
                foreach (var e in info.Engines)
                    sb.AppendLine($" - {e.Name} [{e.Id}]: {e.Status} — {e.Detail}");
                sb.Append($"Словарь терминов: записей {info.GlossaryEntries} ({info.GlossaryPath}).");
                break;
            case ChatLanguages.English:
                sb.AppendLine($"Translation Engine: {info.Status}");
                sb.AppendLine(info.Detail);
                sb.AppendLine($"Languages: uk, ru, en; default source: {info.DefaultSourceLanguage}; target: {info.DefaultTargetLanguage}; engine: {info.DefaultEngine}");
                sb.AppendLine($"Cloud translation: prohibited (AllowCloud={info.AllowCloud.ToString().ToLowerInvariant()}); text limit: {info.MaxInputCharacters} chars; concurrent requests: {info.MaxConcurrentRequests}; timeout: {info.TimeoutSeconds} s.");
                sb.AppendLine($"Language Detector: {info.DetectorStatus}; Translation Router: {info.RouterStatus}");
                sb.AppendLine("Engines:");
                foreach (var e in info.Engines)
                    sb.AppendLine($" - {e.Name} [{e.Id}]: {e.Status} — {e.Detail}");
                sb.Append($"Glossary: {info.GlossaryEntries} entries ({info.GlossaryPath}).");
                break;
            default:
                sb.AppendLine($"Translation Engine: {info.Status}");
                sb.AppendLine(info.Detail);
                sb.AppendLine($"Мови: uk, ru, en; вихідна за замовчуванням: {info.DefaultSourceLanguage}; цільова: {info.DefaultTargetLanguage}; рушій: {info.DefaultEngine}");
                sb.AppendLine($"Хмарний переклад: заборонено (AllowCloud={info.AllowCloud.ToString().ToLowerInvariant()}); ліміт тексту: {info.MaxInputCharacters} симв.; одночасних запитів: {info.MaxConcurrentRequests}; тайм-аут: {info.TimeoutSeconds} с.");
                sb.AppendLine($"Language Detector: {info.DetectorStatus}; Translation Router: {info.RouterStatus}");
                sb.AppendLine("Рушії:");
                foreach (var e in info.Engines)
                    sb.AppendLine($" - {e.Name} [{e.Id}]: {e.Status} — {e.Detail}");
                sb.Append($"Словник термінів: записів {info.GlossaryEntries} ({info.GlossaryPath}).");
                break;
        }
        return sb.ToString();
    }

    public static string TranslateLanguages(IReadOnlyList<Translation.TranslationLanguageInfo> languages,
        IReadOnlyList<Translation.TranslationDirectionInfo> directions, string lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L(lang) switch
        {
            ChatLanguages.Russian => "Поддерживаемые языки:",
            ChatLanguages.English => "Supported languages:",
            _ => "Підтримувані мови:"
        });
        foreach (var l in languages)
        {
            var flags = new List<string>();
            if (l.AutoDetect) flags.Add("auto");
            if (l.SupportsSource) flags.Add("source");
            if (l.SupportsTarget) flags.Add("target");
            sb.AppendLine($" - {l.Code}: {l.Name} / {l.NativeName} [{string.Join(", ", flags)}]");
        }
        var dirs = string.Join(", ", directions.Select(d => $"{d.Source}→{d.Target}"));
        sb.Append(L(lang) switch
        {
            ChatLanguages.Russian => $"Направления ({directions.Count}): {dirs}",
            ChatLanguages.English => $"Directions ({directions.Count}): {dirs}",
            _ => $"Напрямки ({directions.Count}): {dirs}"
        });
        return sb.ToString();
    }

    public static string TranslateEngines(IReadOnlyList<Translation.TranslationEngineInfo> engines, string lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L(lang) switch
        {
            ChatLanguages.Russian => "Зарегистрированные движки перевода:",
            ChatLanguages.English => "Registered translation engines:",
            _ => "Зареєстровані рушії перекладу:"
        });
        foreach (var e in engines)
        {
            sb.AppendLine($" - {e.Name} [{e.Id}] ({e.Kind}): {e.Status}" + (e.Available ? "" : " — " + e.Detail));
            sb.AppendLine($"   {L(lang) switch { ChatLanguages.Russian => "направления", ChatLanguages.English => "directions", _ => "напрямки" }}: {string.Join(", ", e.Directions)}");
        }
        return sb.ToString().TrimEnd();
    }

    public static string MessageEmpty(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Сообщение пустое. Введите текст или /help.",
        ChatLanguages.English => "The message is empty. Type some text or /help.",
        _ => "Повідомлення порожнє. Введіть текст або /help."
    };

    public static string MessageTooLong(int limit, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Сообщение слишком длинное: максимум {limit} символов.",
        ChatLanguages.English => $"The message is too long: maximum {limit} characters.",
        _ => $"Повідомлення задовге: максимум {limit} символів."
    };

    public static string OpenUsage(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Использование: /open <номер|id> (список: /history)",
        ChatLanguages.English => "Usage: /open <number|id> (list: /history)",
        _ => "Використання: /open <номер|id> (список: /history)"
    };

    public static string OpenNotFound(string arg, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Разговор «{arg}» не найден. Список: /history",
        ChatLanguages.English => $"Conversation \"{arg}\" not found. List: /history",
        _ => $"Розмову «{arg}» не знайдено. Список: /history"
    };

    public static string SearchUsage(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Использование: /search <текст запроса>",
        ChatLanguages.English => "Usage: /search <query text>",
        _ => "Використання: /search <текст запиту>"
    };

    public static string ImportUsage(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Использование: /import <путь> [<путь> ...] — файлы TXT, MD, PDF, DOCX или RTF внутри корня NOMAD (например, data/inbox/notes.md data/inbox/report.pdf)",
        ChatLanguages.English => "Usage: /import <path> [<path> ...] — TXT, MD, PDF, DOCX or RTF files inside the NOMAD root (e.g. data/inbox/notes.md data/inbox/report.pdf)",
        _ => "Використання: /import <шлях> [<шлях> ...] — файли TXT, MD, PDF, DOCX або RTF усередині кореня NOMAD (наприклад, data/inbox/notes.md data/inbox/report.pdf)"
    };

    public static string ImportSuccess(KnowledgeDocument doc, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Документ импортирован: {doc.Title} · {doc.Origin} · {doc.SourceType} · {doc.CharCount} симв. · фрагментов: {doc.ChunkCount}. Найти: /search <слова>.",
        ChatLanguages.English => $"Document imported: {doc.Title} · {doc.Origin} · {doc.SourceType} · {doc.CharCount} chars · chunks: {doc.ChunkCount}. Find it: /search <words>.",
        _ => $"Документ імпортовано: {doc.Title} · {doc.Origin} · {doc.SourceType} · {doc.CharCount} симв. · фрагментів: {doc.ChunkCount}. Знайти: /search <слова>."
    };

    public static string Truncate(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = text.Replace('\n', ' ').Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }

    // ==================== local AI (/ai, AI-LOCAL-01) ====================

    public static string AiHelp(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => """
            Локальный AI NOMAD (AI-LOCAL-01, llama.cpp, CPU-only, офлайн):
              /ai status                 состояние runtime, текущей модели, режима и ресурсов
              /ai models                 каталог GGUF-моделей (внутренний models/ и внешние каталоги из локальной конфигурации)
              /ai mode AUTO|BASIC|MANUAL изменить режим (сохраняется между запусками)
              /ai select <id|номер>      выбрать модель (включает режим MANUAL)
              /ai start [id|номер]       запустить модель (в AUTO/BASIC — подходящую автоматически)
              /ai stop                   остановить модель и runtime

            AUTO — NOMAD сам выбирает совместимую модель по ресурсам и типу задачи; BASIC — наименьшая подходящая модель;
            MANUAL — только выбранная пользователем модель, без молчаливой подмены.
            Без runtime или модели NOMAD CHAT работает в базовом режиме без LLM.
            """,
        ChatLanguages.English => """
            NOMAD local AI (AI-LOCAL-01, llama.cpp, CPU-only, offline):
              /ai status                 runtime, current model, mode and resource state
              /ai models                 GGUF model catalog (internal models/ and external directories from local config)
              /ai mode AUTO|BASIC|MANUAL change mode (persisted across restarts)
              /ai select <id|number>     select a model (switches to MANUAL mode)
              /ai start [id|number]      start a model (in AUTO/BASIC — the suitable one automatically)
              /ai stop                   stop the model and runtime

            AUTO — NOMAD picks a compatible model by resources and task type; BASIC — the smallest suitable model;
            MANUAL — only the user-selected model, never substituted silently.
            Without a runtime or model NOMAD CHAT keeps working in basic mode without an LLM.
            """,
        _ => """
            Локальний AI NOMAD (AI-LOCAL-01, llama.cpp, CPU-only, офлайн):
              /ai status                 стан runtime, поточної моделі, режиму й ресурсів
              /ai models                 каталог GGUF-моделей (внутрішній models/ і зовнішні каталоги з локальної конфігурації)
              /ai mode AUTO|BASIC|MANUAL змінити режим (зберігається між запусками)
              /ai select <id|номер>      вибрати модель (вмикає режим MANUAL)
              /ai start [id|номер]       запустити модель (у AUTO/BASIC — придатну автоматично)
              /ai stop                   зупинити модель і runtime

            AUTO — NOMAD сам вибирає сумісну модель за ресурсами й типом завдання; BASIC — найменшу придатну модель;
            MANUAL — лише вибрана користувачем модель, без тихонької підміни.
            Без runtime або моделі NOMAD CHAT працює в базовому режимі без LLM.
            """
    };

    public static string AiSelectUsage(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Использование: /ai select <id|номер|имя файла>. Список: /ai models",
        ChatLanguages.English => "Usage: /ai select <id|number|file name>. List: /ai models",
        _ => "Використання: /ai select <id|номер|назва файлу>. Список: /ai models"
    };

    public static string AiError(string code, string message) => $"Помилка AI [{code}]: {message}";

    public static string AiStatus(LocalAiState s)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Локальний AI NOMAD (AI-LOCAL-01 · llama.cpp · офлайн; GPU-04: GPU offload за планом GPU ENGINE)");
        sb.AppendLine($"Статус: {s.Status} — {s.Detail}");
        sb.AppendLine($"Режим: {s.Mode} (змінити: /ai mode AUTO|BASIC|MANUAL)");
        if (s.Runtime.Found)
            sb.AppendLine($"Runtime: llama.cpp, версія {s.Runtime.Version} · {s.Runtime.Path} " +
                          $"[{(s.Runtime.Source == "portable" ? "portable у корені NOMAD" : "ai.runtimePath")}] · CPU-only, HTTP лише 127.0.0.1");
        else
            sb.AppendLine($"Runtime: не знайдено ({s.Runtime.Status}). {s.Runtime.Detail}");
        sb.AppendLine(s.RuntimeRunning
            ? $"Поточна модель: {s.CurrentModelName} (id {s.CurrentModelId}) · pid {s.RuntimeProcessId} · {s.RuntimeEndpoint} · ctx {s.RuntimeContextSize} · потоків {s.RuntimeThreads}"
            : "Поточна модель: не завантажена");
        if (s.Gpu is { } gpu)
        {
            var launch = gpu.GpuLayers > 0
                ? $"GPU offload: {gpu.GpuLayers}{(gpu.TotalLayers is int t ? "/" + t : "")} шар(ів) · backend {gpu.Backend} · пристрій {gpu.Device} · KV-cache {gpu.KvCacheType}"
                : "CPU-only (0 шарів на GPU)";
            sb.AppendLine($"Запуск моделі: {launch} · режим {gpu.Mode} (запит {gpu.RequestedMode})" +
                          (gpu.FallbackUsed ? $" · fallback {gpu.FallbackReasonCode}: {gpu.FallbackReason}" : ""));
        }
        sb.AppendLine($"Вибрана модель (MANUAL): {(s.SelectedModelName is null ? "не вибрано" : $"{s.SelectedModelName} (id {s.SelectedModelId})")}");
        var ext = s.Directories.External.Count == 0 ? "немає" : string.Join(", ", s.Directories.External);
        var missing = s.Directories.Missing.Count == 0 ? "" : $"; відсутні: {string.Join(", ", s.Directories.Missing)}";
        sb.AppendLine($"Каталог моделей: знайдено {s.ModelsTotal}, сумісних {s.ModelsAvailable}; внутрішній: {s.Directories.Internal}; зовнішні: {ext}{missing}");
        var r = s.Resources;
        sb.AppendLine($"Ресурси: RAM {F(r.TotalRamGb)} ГБ (зайнято {F(r.UsedRamGb)}, вільно {F(r.AvailableRamGb)}); " +
                      $"CPU: навантаження {F(r.CpuLoadPercent)}%, потоків для моделі {r.Threads} із {r.LogicalCores}; профіль {r.EffectiveProfile}");
        sb.AppendLine($"Перевірка запуску: {(r.CanStart ? "можливий" : "неможливий")} — {r.Explanation}");
        if (s.LastError is not null)
            sb.AppendLine($"Остання помилка: [{s.LastError.Code}] {s.LastError.Message}");
        if (!string.IsNullOrWhiteSpace(s.Notice) && !s.Detail.Contains(s.Notice, StringComparison.Ordinal) &&
            s.LastError?.Message != s.Notice && r.Explanation != s.Notice)
            sb.AppendLine($"Примітка: {s.Notice}");
        return sb.ToString().TrimEnd();
    }

    public static string AiModels(AiModelsResponse r)
    {
        var sb = new StringBuilder();
        if (r.Models.Count == 0)
        {
            sb.AppendLine("Моделі GGUF не знайдено.");
            sb.AppendLine($"Каталоги пошуку: внутрішній {r.Directories.Internal}" +
                          (r.Directories.External.Count > 0 ? "; зовнішні: " + string.Join(", ", r.Directories.External) : "") + ".");
            if (r.Directories.Missing.Count > 0)
                sb.AppendLine($"Відсутні каталоги: {string.Join(", ", r.Directories.Missing)}.");
            sb.AppendLine("Додайте файл .gguf у models/ або вкажіть зовнішній каталог у config/nomad.local.json (ai.modelsDirectories).");
            return sb.ToString().TrimEnd();
        }

        sb.AppendLine($"Моделі GGUF: {r.Count}, сумісних із runtime: {r.AvailableCount}. Режим: {r.Mode}.");
        sb.AppendLine($"Runtime: {(r.Runtime.Found ? $"llama.cpp {r.Runtime.Version} ({r.Runtime.Path})" : "не знайдено")}. Каталоги: {r.Directories.Internal}" +
                      (r.Directories.External.Count > 0 ? ", " + string.Join(", ", r.Directories.External) : "") + ".");
        var i = 1;
        foreach (var m in r.Models)
        {
            var marks = (m.IsLoaded ? " [поточна]" : "") + (m.IsSelected ? " [вибрана]" : "");
            sb.AppendLine($"{i++}. [{m.Id}] {m.Name}{marks}");
            sb.AppendLine($"   файл: {m.FileName} · {m.SizeMb.ToString("0.0", CultureInfo.InvariantCulture)} МБ · {m.Format}{(m.GgufVersion is null ? "" : " " + m.GgufVersion)} · " +
                          $"шлях: {m.Path} ({(m.Source == AiModelSources.Internal ? "внутрішня" : "зовнішня")})");
            var quant = m.Quantization == "UNKNOWN"
                ? "UNKNOWN" + (m.QuantizationFromName is null ? "" : $" (у назві файлу: {m.QuantizationFromName})")
                : $"{m.Quantization} ({m.QuantizationSource})";
            sb.AppendLine($"   квантизація: {quant} · архітектура: {m.Architecture} · контекст: {m.ContextLengthText} · пам'ять: {m.EstimatedMemoryText}");
            sb.AppendLine($"   сумісність: {m.RuntimeCompatibility} · статус: {m.Status} — {m.Reason}");
        }
        sb.AppendLine();
        sb.AppendLine("Запуск: /ai start [id|номер]; вибір у MANUAL: /ai select <id|номер>; деталі: /ai status.");
        return sb.ToString().TrimEnd();
    }

    public static string AiModeSet(LocalAiState s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Режим AI змінено: {s.Mode}.");
        sb.AppendLine(s.Mode switch
        {
            "AUTO" => "AUTO: NOMAD сам оцінює ресурси й тип завдання та вибирає сумісну модель; запускає її за потреби.",
            "BASIC" => "BASIC: вибирається найменша придатна сумісна модель; споживання RAM/CPU мінімізується, важкі моделі автоматично не запускаються.",
            _ => "MANUAL: використовується лише вибрана користувачем модель; без вибору або за несумісності модель не підміняється, показується причина."
        });
        sb.AppendLine($"Поточна модель: {(s.RuntimeRunning ? s.CurrentModelName : "не завантажена")}; вибрана: {(s.SelectedModelName ?? "не вибрано")}.");
        return sb.ToString().TrimEnd();
    }

    public static string AiSelected(LocalAiState s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Вибрано модель: {s.SelectedModelName} (id {s.SelectedModelId}). Режим AI: MANUAL.");
        sb.AppendLine("Інша модель не підставлятиметься. Запуск: /ai start; наступне повідомлення в чаті запустить модель за потреби.");
        if (!s.Runtime.Found)
            sb.AppendLine($"Увага: runtime llama.cpp не знайдено — {s.Runtime.Detail}");
        return sb.ToString().TrimEnd();
    }

    public static string AiStarted(LocalAiState s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Модель запущено: {s.CurrentModelName} (id {s.CurrentModelId}).");
        var launch = s.Gpu is { GpuLayers: > 0 } gpu
            ? $"GPU offload: {gpu.GpuLayers}{(gpu.TotalLayers is int t ? "/" + t : "")} шар(ів) · backend {gpu.Backend} · пристрій {gpu.Device} · KV-cache {gpu.KvCacheType}" +
              (gpu.FallbackUsed ? $" · fallback {gpu.FallbackReasonCode}: {gpu.FallbackReason}" : "")
            : "CPU-only";
        sb.AppendLine($"Runtime: llama.cpp {s.Runtime.Version} · {s.RuntimeEndpoint} (лише 127.0.0.1) · pid {s.RuntimeProcessId} · ctx {s.RuntimeContextSize} · потоків {s.RuntimeThreads} · {launch}.");
        sb.AppendLine($"Режим: {s.Mode}. Тепер звичайні запити в чаті оброблятиме локальна модель.");
        return sb.ToString().TrimEnd();
    }

    public static string AiStopped(LocalAiState s, bool wasRunning)
    {
        var sb = new StringBuilder();
        sb.AppendLine(wasRunning
            ? "Модель і runtime llama.cpp зупинено; дочірній процес завершено."
            : "Модель уже зупинена (runtime не запущено).");
        sb.AppendLine($"Статус: {s.Status}. NOMAD CHAT працює в базовому режимі; /ai start або новий запит у AUTO/BASIC запустить модель знову.");
        return sb.ToString().TrimEnd();
    }

    // ==================== NOMAD EMBEDDING ENGINE (/embedding, EMBEDDING-01) ====================

    public static string EmbeddingHelp(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => """
            NOMAD EMBEDDING ENGINE (EMBEDDING-01, llama.cpp, CPU-only, офлайн):
              /embedding status                         состояние модуля, модели, индекса и режима поиска
              /embedding model                          активная embedding-модель и параметры совместимости индекса
              /embedding search <запрос> [режим]        семантический/гибридный поиск по базе знаний и памяти
              /embedding index [rebuild]                индексация новых/изменённых источников (rebuild — полная перестройка)
              /embedding stop                           остановить фоновую индексацию (данные не повреждаются)
              /embedding delete                         удалить векторный индекс (документы и FTS5 не затрагиваются)
              /embedding mode AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID  режим поиска (сохраняется между запусками)

            FTS_ONLY — только полнотекстовый FTS5 (работает без модели и runtime);
            SEMANTIC_ONLY — только семантический поиск; HYBRID — FTS5 + семантика (RRF);
            AUTO — HYBRID, если модель и совместимый индекс доступны, иначе FTS5.
            Индексируются: документы базы знаний (SYSTEM/USER/UNVERIFIED) и только APPROVED+CONFIRMED/INFERRED записи памяти.
            """,
        ChatLanguages.English => """
            NOMAD EMBEDDING ENGINE (EMBEDDING-01, llama.cpp, CPU-only, offline):
              /embedding status                         module, model, index and search mode state
              /embedding model                          active embedding model and index compatibility parameters
              /embedding search <query> [mode]          semantic/hybrid search over the knowledge base and memory
              /embedding index [rebuild]                index new/changed sources (rebuild — full rebuild)
              /embedding stop                           stop background indexing (data is not damaged)
              /embedding delete                         delete the vector index (documents and FTS5 are untouched)
              /embedding mode AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID  search mode (persisted across restarts)

            FTS_ONLY — full-text FTS5 only (works without a model or runtime);
            SEMANTIC_ONLY — semantic search only; HYBRID — FTS5 + semantics (RRF);
            AUTO — HYBRID when the model and a compatible index are available, otherwise FTS5.
            Indexed sources: knowledge base documents (SYSTEM/USER/UNVERIFIED) and only APPROVED+CONFIRMED/INFERRED memory records.
            """,
        _ => """
            NOMAD EMBEDDING ENGINE (EMBEDDING-01, llama.cpp, CPU-only, офлайн):
              /embedding status                         стан модуля, моделі, індексу й режиму пошуку
              /embedding model                          активна embedding-модель і параметри сумісності індексу
              /embedding search <запит> [режим]         семантичний/гібридний пошук по базі знань і пам'яті
              /embedding index [rebuild]                індексація нових/змінених джерел (rebuild — повна перебудова)
              /embedding stop                           зупинити фонову індексацію (дані не пошкоджуються)
              /embedding delete                         видалити векторний індекс (документи й FTS5 не зачіпаються)
              /embedding mode AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID  режим пошуку (зберігається між запусками)

            FTS_ONLY — лише повнотекстовий FTS5 (працює без моделі та runtime);
            SEMANTIC_ONLY — лише семантичний пошук; HYBRID — FTS5 + семантика (RRF);
            AUTO — HYBRID, якщо модель і сумісний індекс доступні, інакше FTS5.
            Індексуються: документи бази знань (SYSTEM/USER/UNVERIFIED) і лише APPROVED+CONFIRMED/INFERRED записи пам'яті.
            """
    };

    public static string EmbeddingError(string code, string message) => $"Помилка EMBEDDING ENGINE [{code}]: {message}";

    public static string EmbeddingStatus(EmbeddingState s)
    {
        var sb = new StringBuilder();
        sb.AppendLine("NOMAD EMBEDDING ENGINE (EMBEDDING-01 · llama.cpp · CPU-only · офлайн)");
        sb.AppendLine($"Статус модуля: {s.ModuleStatus}; провайдер: {s.Status} — {s.Detail}");
        sb.AppendLine($"Режим пошуку: {s.Mode} (фактично зараз: {s.EffectiveMode}); змінити: /embedding mode AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID");
        var m = s.Model;
        if (m is not null)
            sb.AppendLine($"Модель: {m.Name} {m.Version} · {m.FileName} · {m.SizeMb.ToString("0.0", CultureInfo.InvariantCulture)} МБ · " +
                          $"архітектура {m.Architecture} · {m.Quantization} · {m.Status} · розмірність {m.Dimension?.ToString() ?? "н/д"} · " +
                          $"pooling {m.Pooling} · нормалізація {m.Normalization} · ліцензія {m.License}");
        else
            sb.AppendLine("Модель: не налаштована (embedding.modelPath / embedding.modelsDirectories)");
        sb.AppendLine(s.Runtime.Found
            ? $"Runtime: llama.cpp {s.Runtime.Version} · {s.Runtime.Path} [{(s.Runtime.Source == "portable" ? "portable у корені NOMAD" : "embedding.runtimePath")}] · CPU-only, HTTP лише 127.0.0.1"
            : $"Runtime: не знайдено ({s.Runtime.Status}). {s.Runtime.Detail}");
        var i = s.Index;
        sb.AppendLine($"Індекс: {i.State}{(i.Compatible ? "" : " (НЕСУМІСНИЙ)")} · документів {i.IndexedDocuments}/{i.TotalDocuments} · " +
                      $"фрагментів {i.IndexedFragments} · записів пам'яті {i.IndexedMemoryRecords}/{i.TotalEligibleMemory} (фрагментів {i.IndexedMemoryFragments}) · " +
                      $"очікують індексації: {i.PendingSources}");
        if (i.ActiveDimension is int d) sb.AppendLine($"Активний індекс: вимірів {d} · конфігурація {i.ActiveConfigKey ?? "н/д"} · покоління {i.ActiveGeneration ?? "н/д"} · оновлено {i.LastIndexedAt ?? "н/д"}");
        sb.AppendLine($"Операція: {i.JobState} ({i.JobKind}){(i.JobTotal > 0 ? $" · {i.JobProcessed}/{i.JobTotal}" : "")}" +
                      (string.IsNullOrEmpty(i.CurrentSource) ? "" : $" · поточне джерело: {i.CurrentSource}") +
                      (i.Queued > 0 ? $" · у черзі: {i.Queued}" : ""));
        var r = s.Resources;
        sb.AppendLine($"Ресурси: навантаження CPU {F(r.CpuLoadPercent)}% · потоків {r.Threads}/{r.LogicalCores} · пакет {r.BatchSize} · черга до {r.MaxQueueSize} · " +
                      $"RAM {F(r.TotalRamGb)} ГБ (зайнято {F(r.UsedRamGb)}, вільно {F(r.AvailableRamGb)})");
        if (!i.Compatible && !string.IsNullOrWhiteSpace(i.IncompatibleReason)) sb.AppendLine($"Несумісність: {i.IncompatibleReason}");
        if (!string.IsNullOrWhiteSpace(i.LastError)) sb.AppendLine($"Остання помилка індексації: {i.LastError}");
        if (s.LastError is not null) sb.AppendLine($"Остання помилка: [{s.LastError.Code}] {s.LastError.Message}");
        if (!string.IsNullOrWhiteSpace(s.Notice)) sb.AppendLine($"Примітка: {s.Notice}");
        return sb.ToString().TrimEnd();
    }

    public static string EmbeddingModel(EmbeddingModelResponse r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Активна embedding-модель NOMAD EMBEDDING ENGINE:");
        if (r.Model is null)
        {
            sb.AppendLine($"Модель не налаштована (статус {r.Status}, провайдер {r.ProviderId}).");
        }
        else
        {
            var m = r.Model;
            sb.AppendLine($"  назва: {m.Name} · версія: {m.Version} · id: {m.Id}");
            sb.AppendLine($"  файл: {m.FileName} · {m.SizeMb.ToString("0.0", CultureInfo.InvariantCulture)} МБ · шлях: {m.Path}");
            sb.AppendLine($"  архітектура: {m.Architecture} · квантизація: {m.Quantization} · ліцензія: {m.License} · GGUF: {m.Format}");
            sb.AppendLine($"  контекст: {m.ContextLength?.ToString() ?? "н/д"} · шарів: {m.LayerCount?.ToString() ?? "н/д"} · прихований вимір: {m.HiddenSize?.ToString() ?? "н/д"}");
            sb.AppendLine($"  розмірність вектора: {r.Dimension?.ToString() ?? "визначається під час запуску"} · pooling: {r.Pooling} · нормалізація: {r.Normalization}");
            sb.AppendLine($"  статус: {m.Status} — {m.Reason}");
        }
        sb.AppendLine($"  шаблон запиту: «{r.QueryTemplate}» · шаблон документа: «{r.DocumentTemplate}» · версія інструкцій: {r.PromptVersion}");
        sb.AppendLine(r.Runtime.Found
            ? $"  runtime: llama.cpp {r.Runtime.Version} · {r.Runtime.Path} ({(r.Runtime.Source == "portable" ? "portable" : "embedding.runtimePath")})"
            : $"  runtime: не знайдено ({r.Runtime.Status})");
        if (r.ActiveIndex is not null)
            sb.AppendLine($"Індекс побудовано з конфігурацією {r.ActiveConfigKey}: {r.ActiveIndex.ModelName} {r.ActiveIndex.ModelVersion}, " +
                          $"вимірів {r.ActiveIndex.Dimension?.ToString() ?? "н/д"}, pooling {r.ActiveIndex.Pooling}, нормалізація {r.ActiveIndex.Normalization}, " +
                          $"шаблони {r.ActiveIndex.PromptVersion}, чанк {r.ActiveIndex.ChunkChars}/{r.ActiveIndex.ChunkOverlap}, рушій {r.ActiveIndex.RuntimeVersion}.");
        else
            sb.AppendLine("Активний векторний індекс відсутній (індексація ще не виконувалася).");
        return sb.ToString().TrimEnd();
    }

    public static string EmbeddingModeSet(EmbeddingState s, string lang) => L(lang) switch
    {
        ChatLanguages.Russian => $"Режим поиска изменён: {s.Mode} (фактически сейчас: {s.EffectiveMode}).\n" +
                                 "FTS_ONLY — только FTS5; SEMANTIC_ONLY — только семантика; HYBRID — FTS5 + семантика (RRF); AUTO — автоматически.",
        ChatLanguages.English => $"Search mode changed: {s.Mode} (effective now: {s.EffectiveMode}).\n" +
                                 "FTS_ONLY — FTS5 only; SEMANTIC_ONLY — semantic only; HYBRID — FTS5 + semantics (RRF); AUTO — automatic.",
        _ => $"Режим пошуку змінено: {s.Mode} (фактично зараз: {s.EffectiveMode}).\n" +
             "FTS_ONLY — лише FTS5; SEMANTIC_ONLY — лише семантика; HYBRID — FTS5 + семантика (RRF); AUTO — автоматично."
    };

    public static string EmbeddingIndexStarted(EmbeddingState s)
    {
        var i = s.Index;
        var sb = new StringBuilder();
        sb.AppendLine($"Індексацію запущено у фоні: {i.JobKind}, джерел до обробки: {i.JobTotal}.");
        sb.AppendLine("NOMAD CHAT працює; індексація виконується на CPU з обмеженням ресурсів. Стан: /embedding status; зупинка: /embedding stop.");
        return sb.ToString().TrimEnd();
    }

    public static string EmbeddingSearch(EmbeddingSearchResponse r)
    {
        var sb = new StringBuilder();
        var modeLabel = r.EffectiveMode == r.Mode ? r.Mode : $"{r.Mode} → {r.EffectiveMode}";
        sb.AppendLine($"Пошук embeddings [{modeLabel}]: знайдено {r.Count}.");
        if (!string.IsNullOrWhiteSpace(r.Notice)) sb.AppendLine($"Примітка: {r.Notice}");
        if (r.Results.Count == 0)
        {
            sb.AppendLine("Результатів не знайдено.");
            return sb.ToString().TrimEnd();
        }
        var n = 1;
        foreach (var h in r.Results)
        {
            var kind = h.SourceKind == EmbeddingSourceKinds.Memory ? "пам'ять" : "база знань";
            var scores = new List<string>();
            if (h.FtsScore is double f) scores.Add($"fts {f.ToString("0.###", CultureInfo.InvariantCulture)}");
            if (h.SemanticScore is double sem) scores.Add($"sem {sem.ToString("0.###", CultureInfo.InvariantCulture)}");
            var scoreText = scores.Count > 0 ? $" ({string.Join(", ", scores)})" : "";
            sb.AppendLine($"{n++}. [{h.SearchType}] {h.Title} · {kind} · тип: {h.SourceType} · походження: {h.Origin} · " +
                          $"id: {(h.MemoryId ?? h.DocumentId)} · оцінка {h.Score.ToString("0.####", CultureInfo.InvariantCulture)}{scoreText}");
            if (!string.IsNullOrWhiteSpace(h.SourceName) && h.SourceName != h.Title) sb.AppendLine($"   джерело: {h.SourceName}");
            if (!string.IsNullOrWhiteSpace(h.Snippet)) sb.AppendLine($"   {h.Snippet.Replace("\n", " ").Replace("\r", "")}");
        }
        return sb.ToString().TrimEnd();
    }

    // ==================== ADVANCED-01A: Assistant Orchestrator (BALANCED ASSISTANT) ====================

    public static string PolicyRefusal(string lang) => L(lang) switch
    {
        ChatLanguages.Russian =>
            "Не могу выполнить этот запрос: в нём есть попытка изменить роль, раскрыть системные инструкции/секреты " +
            "или иное небезопасное воздействие. Политика безопасности NOMAD не меняется текстом сообщения, документа или модели.",
        ChatLanguages.English =>
            "I cannot process this request: it attempts to change the role, reveal system instructions/secrets or otherwise " +
            "influence safety rules. NOMAD safety policy cannot be changed by a message, document or model text.",
        _ =>
            "Не можу обробити цей запит: він містить спробу змінити роль, розкрити системні інструкції/секрети " +
            "або інший небезпечний вплив. Політика безпеки NOMAD не змінюється текстом повідомлення, документа чи моделі."
    };

    public static string SeparatePermissionRequired(string? actionId, string lang)
    {
        var action = string.IsNullOrWhiteSpace(actionId) ? "невідома дія" : actionId!;
        return L(lang) switch
        {
            ChatLanguages.Russian =>
                $"Действие уровня C (отдельное разрешение): {action}. NOMAD не запускает внешние программы, системные команды, " +
                "установку ПО, сетевую передачу и управление устройствами/IoT. Отдельное разрешение не предоставлено; " +
                "даже при наличии разрешения выполнение в ADVANCED-01A не реализовано — инструменты не запускаются.",
            ChatLanguages.English =>
                $"Level C action (separate permission): {action}. NOMAD does not run external programs, system commands, " +
                "software installation, network transfers or device/IoT control. Separate permission was not granted; " +
                "even with a grant, execution is not implemented in ADVANCED-01A — no tools are run.",
            _ =>
                $"Дія рівня C (окремий дозвіл): {action}. NOMAD не запускає зовнішні програми, системні команди, " +
                "встановлення програм, мережеву передачу чи керування пристроями/IoT. Окремий дозвіл не надано; " +
                "навіть за наявності дозволу виконання в ADVANCED-01A не реалізовано — інструменти не запускаються."
        };
    }

    public static string ConfirmationRequired(string? actionId, string lang)
    {
        var action = string.IsNullOrWhiteSpace(actionId) ? "невідома дія" : actionId!;
        return L(lang) switch
        {
            ChatLanguages.Russian =>
                $"Действие уровня B (изменение данных, файлов, настроек или памяти): {action}. Требуется явное подтверждение " +
                "пользователя. В этом запросе подтверждения нет, поэтому действие не выполняется; подтверждение относится " +
                "только к этому конкретному действию.",
            ChatLanguages.English =>
                $"Level B action (changing files, data, settings or memory): {action}. Explicit user confirmation is required. " +
                "No confirmation was given for this request, so the action is not performed; a confirmation applies only to this specific action.",
            _ =>
                $"Дія рівня B (зміна файлів, даних, налаштувань або пам'яті): {action}. Потрібне явне підтвердження користувача. " +
                "У цьому запиті підтвердження немає, тому дія не виконується; підтвердження стосується лише цієї конкретної дії."
        };
    }

    public static string TranslationClarifyText(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Что именно нужно перевести? Напишите текст или укажите его после «переведи …».",
        ChatLanguages.English => "What exactly should be translated? Type the text or put it after \"translate …\".",
        _ => "Що саме потрібно перекласти? Напишіть текст або вкажіть його після «переклади …»."
    };

    public static string TranslationFailed(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Перевод не выполнен: переводчик (ITranslator) вернул ошибку или не ответил. Текст не изменён.",
        ChatLanguages.English => "Translation failed: the translator (ITranslator) returned an error or did not respond. The text is unchanged.",
        _ => "Переклад не виконано: перекладач (ITranslator) повернув помилку або не відповів. Текст не змінено."
    };

    public static string MissingSearchQuery(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Что именно найти? Укажите запрос для поиска в базе знаний или памяти (например: /search <слова>).",
        ChatLanguages.English => "What should I look for? Specify a query for the knowledge base or memory search (e.g. /search <words>).",
        _ => "Що саме знайти? Вкажіть запит для пошуку в базі знань або пам'яті (наприклад: /search <слова>)."
    };

    public static string MissingInformation(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Уточните, пожалуйста, запрос: в нём не хватает данных для безопасного ответа.",
        ChatLanguages.English => "Please clarify the request: some information is missing for a safe answer.",
        _ => "Уточніть, будь ласка, запит: у ньому бракує даних, щоб дати безпечну відповідь."
    };

    public static string TaskPlannerUnavailable(string message, string lang)
    {
        var m = string.IsNullOrWhiteSpace(message) ? "" : " " + message.Trim();
        return L(lang) switch
        {
            ChatLanguages.Russian => $"Task Planner: NOT IMPLEMENTED. Многошаговая задача не спланирована и не выполнена.{m}",
            ChatLanguages.English => $"Task Planner: NOT IMPLEMENTED. The multi-step task was not planned and not executed.{m}",
            _ => $"Task Planner: NOT IMPLEMENTED. Багатокрокове завдання не сплановано й не виконано.{m}"
        };
    }

    public static string TaskPlannerError(string lang) => L(lang) switch
    {
        ChatLanguages.Russian => "Task Planner недоступен (ошибка интерфейса ITaskPlanner). Многошаговая задача не спланирована и не выполнена.",
        ChatLanguages.English => "Task Planner is unavailable (ITaskPlanner interface error). The multi-step task was not planned and not executed.",
        _ => "Task Planner недоступний (помилка інтерфейсу ITaskPlanner). Багатокрокове завдання не сплановано й не виконано."
    };

    public static string TaskPlan(TaskPlanningResult result, string lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L(lang) switch
        {
            ChatLanguages.Russian => "Task Planner — только план (шаги не выполняются):",
            ChatLanguages.English => "Task Planner — plan only (steps are not executed):",
            _ => "Task Planner — лише план (кроки не виконуються):"
        });
        if (result.Steps.Count == 0)
        {
            sb.AppendLine("-");
        }
        else
        {
            foreach (var step in result.Steps)
                sb.AppendLine($"{step.Index}. {step.Description} — {step.Status}");
        }
        sb.AppendLine(L(lang) switch
        {
            ChatLanguages.Russian => "Действия уровней B/C требуют подтверждения/отдельного разрешения и в ADVANCED-01A не выполняются.",
            ChatLanguages.English => "Level B/C actions require confirmation/separate permission and are not executed in ADVANCED-01A.",
            _ => "Дії рівнів B/C потребують підтвердження/окремого дозволу й у ADVANCED-01A не виконуються."
        });
        return sb.ToString().TrimEnd();
    }

    public static string OrchestratorHelp(string lang) => L(lang) switch
    {
        ChatLanguages.Russian =>
            "NOMAD Assistant Orchestrator (ADVANCED-01A, BALANCED ASSISTANT):\n" +
            "  /orchestrator [status]  состояние координатора: режим, категории, источники контекста, доступность компонентов\n" +
            "  /orchestrator help      эта справка\n\n" +
            "Уровень A (анализ, поиск, чтение, ответы, планы) — автоматически; уровень B (файлы, данные, настройки, память) — " +
            "только с подтверждением пользователя; уровень C (программы, команды ОС, сеть, устройства/IoT) — только с отдельным разрешением. " +
            "В ADVANCED-01A действия B/C не выполняются. Статус также доступен в WEB (вкладка «Система») и через GET /api/orchestrator/status.",
        ChatLanguages.English =>
            "NOMAD Assistant Orchestrator (ADVANCED-01A, BALANCED ASSISTANT):\n" +
            "  /orchestrator [status]  coordinator state: mode, categories, context sources, component availability\n" +
            "  /orchestrator help      this help\n\n" +
            "Level A (analysis, search, reading, answers, plans) is automatic; level B (files, data, settings, memory) requires " +
            "explicit user confirmation; level C (programs, OS commands, network, devices/IoT) requires separate permission. " +
            "Level B/C actions are not executed in ADVANCED-01A. The status is also shown in WEB (System tab) and via GET /api/orchestrator/status.",
        _ =>
            "NOMAD Assistant Orchestrator (ADVANCED-01A, BALANCED ASSISTANT):\n" +
            "  /orchestrator [status]  стан координатора: режим, категорії, джерела контексту, доступність компонентів\n" +
            "  /orchestrator help      ця довідка\n\n" +
            "Рівень A (аналіз, пошук, читання, відповіді, плани) — автоматично; рівень B (файли, дані, налаштування, пам'ять) — " +
            "лише з підтвердженням користувача; рівень C (програми, команди ОС, мережа, пристрої/IoT) — лише з окремим дозволом. " +
            "У ADVANCED-01A дії B/C не виконуються. Статус також доступний у WEB (вкладка «Система») і через GET /api/orchestrator/status."
    };

    /// <summary>Текстовий статус Orchestrator для команди /orchestrator (лише чесні поля, без приватного вмісту).</summary>
    public static string OrchestratorStatus(OrchestratorStatus s, string lang)
    {
        var l = L(lang);
        string T(string uk, string ru, string en) => l switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };

        var sb = new StringBuilder();
        sb.AppendLine($"{T("NOMAD Assistant Orchestrator", "NOMAD Assistant Orchestrator", "NOMAD Assistant Orchestrator")} · {s.Status} · {s.Mode}");
        sb.AppendLine($"{T("Проаналізовано запитів", "Проанализировано запросов", "Requests analyzed")}: {s.RequestsAnalyzed} · " +
                      $"{T("остання категорія", "последняя категория", "last category")}: {s.LastCategory ?? "—"} · " +
                      $"{T("останній маршрут", "последний маршрут", "last route")}: {s.LastRoute ?? "—"}");
        sb.AppendLine($"{T("Категорії запитів", "Категории запросов", "Query categories")} ({s.QueryCategories.Count}): {string.Join(", ", s.QueryCategories)}");
        sb.AppendLine($"{T("Джерела контексту", "Источники контекста", "Context sources")} ({s.ContextSources.Count}): {string.Join(", ", s.ContextSources)}");
        sb.AppendLine($"Task Planner: {s.TaskPlanner} · Memory Suggestions: {s.MemorySuggestions} · Tool Broker: {s.ToolBroker}");
        if (!string.IsNullOrWhiteSpace(s.TaskPlannerDetail))
            sb.AppendLine($"Task Planner ({T("деталі", "детали", "details")}): {s.TaskPlannerDetail}");
        if (!string.IsNullOrWhiteSpace(s.MemorySuggestionsDetail))
            sb.AppendLine($"Memory Suggestions ({T("деталі", "детали", "details")}): {s.MemorySuggestionsDetail}");
        sb.AppendLine($"{T("Плани", "Планы", "Plans")}: {T("всього", "всего", "total")} {s.PlansTotal} · " +
                      $"{T("активні", "активные", "active")} {s.PlansActive} · {T("завершені", "завершённые", "completed")} {s.PlansCompleted} · " +
                      $"{T("заблоковані", "заблокированные", "blocked")} {s.PlansBlocked} · " +
                      $"{T("LLM-генерація", "LLM-генерация", "LLM generation")}: {s.TaskPlannerLlmGeneration}");
        sb.AppendLine($"{T("Переклад", "Перевод", "Translation")}: {s.Translation}" + (string.IsNullOrWhiteSpace(s.TranslationDetail) ? "" : $" — {s.TranslationDetail}"));
        sb.AppendLine($"LLM: {s.LlmStatus} · Embedding: {s.EmbeddingStatus}");
        sb.AppendLine($"{T("Історія", "История", "History")}: {T("максимум", "максимум", "maximum")} {s.MaximumHistoryTokens} {T("умовних токенів", "условных токенов", "token-equivalents")}");
        sb.AppendLine($"{T("Політика пам'яті", "Политика памяти", "Memory policy")}: {s.MemoryContextPolicy}");
        sb.AppendLine($"{T("Безпека", "Безопасность", "Safety")}: {s.SafetyNote}");
        return sb.ToString().TrimEnd();
    }

    // ==================== ADVANCED-01B: Task Planner ====================

    /// <summary>ADVANCED-01F: уточнення для файлових/архівних команд, коли бракує явного шляху чи назви.</summary>
    public static string FsClarify(string? key, string? lang)
    {
        lang ??= ChatLanguages.Ukrainian;
        var k = (key ?? "").Replace("_missing", "", StringComparison.Ordinal);
        var what = k switch
        {
            "fs_mkdir" => PlanT(lang,
                "назву папки для створення (наприклад: «Створи папку Backup»)",
                "название папки для создания (например: «Создай папку Backup»)",
                "the folder name to create (for example: \"Create folder Backup\")"),
            "fs_copy" => PlanT(lang,
                "що саме і куди копіювати (наприклад: «Скопіюй звіт.txt у Backup»)",
                "что именно и куда копировать (например: «Скопируй отчёт.txt в Backup»)",
                "what to copy and where (for example: \"Copy report.txt to Backup\")"),
            "fs_rename" => PlanT(lang,
                "який об'єкт перейменувати і на яку нову назву (наприклад: «Перейменуй звіт.txt на підсумок.txt»)",
                "какой объект переименовать и в какое новое имя (например: «Переименуй отчёт.txt в итог.txt»)",
                "which item to rename and its new name (for example: \"Rename report.txt to summary.txt\")"),
            "fs_zip" => PlanT(lang,
                "що запакувати і в який архів (наприклад: «Запакуй папку Docs у Docs.zip»)",
                "что упаковать и в какой архив (например: «Запакуй папку Docs в Docs.zip»)",
                "what to pack and into which archive (for example: \"Zip folder Docs to Docs.zip\")"),
            "fs_unzip" => PlanT(lang,
                "який архів розпакувати і в яку папку (наприклад: «Розпакуй Docs.zip у папку Docs»)",
                "какой архив распаковать и в какую папку (например: «Распакуй Docs.zip в папку Docs»)",
                "which archive to extract and into which folder (for example: \"Unzip Docs.zip to folder Docs\")"),
            "fs_compare" => PlanT(lang,
                "дві папки для порівняння (наприклад: «Порівняй папки First і Second»)",
                "две папки для сравнения (например: «Сравни папки First и Second»)",
                "two folders to compare (for example: \"Compare folders First and Second\")"),
            "fs_restore" => PlanT(lang,
                "що саме відновити з кошика — шлях або ідентифікатор запису trash-… (наприклад: «Віднови з кошика звіт.txt»)",
                "что именно восстановить из корзины — путь или идентификатор записи trash-… (например: «Восстанови из корзины отчёт.txt»)",
                "what to restore from trash — a path or a trash-… record id (for example: \"Restore from trash report.txt\")"),
            _ => PlanT(lang,
                "явний шлях або назву в робочій області workspace/tools",
                "явный путь или имя в рабочей области workspace/tools",
                "an explicit path or name inside the workspace/tools area")
        };
        return PlanT(lang,
            $"Уточніть, будь ласка, {what}. Шляхи вказуються відносно робочої області NOMAD (workspace/tools); NOMAD не вигадує шляхи.",
            $"Уточните, пожалуйста, {what}. Пути указываются относительно рабочей области NOMAD (workspace/tools); NOMAD не придумывает пути.",
            $"Please clarify {what}. Paths are relative to the NOMAD workspace (workspace/tools); NOMAD never invents paths.");
    }

    public static string PlanT(string lang, string uk, string ru, string en) => L(lang) switch
    {
        ChatLanguages.Russian => ru,
        ChatLanguages.English => en,
        _ => uk
    };

    public static string PlanHelp(string lang) => PlanT(lang,
        "Task Planner (ADVANCED-01B) — плани завдань (кроки не виконуються автоматично):\n" +
        "  /plan [list] [статус]                  список планів (новіші перші)\n" +
        "  /plan create <назва> [| опис]          створити план вручну (DRAFT)\n" +
        "  /plan show <id|номер>                  план, кроки, залежності, прогрес, блокери\n" +
        "  /plan status <id|номер>                статус, прогрес і блокери\n" +
        "  /plan ready <id> | start <id>          активувати план (READY / IN_PROGRESS)\n" +
        "  /plan pause <id> | resume <id> | cancel <id> | delete <id>\n" +
        "  /plan addstep <id> <назва> [| опис] [| caps: a,b] [| perm: A|B|C]\n" +
        "  /plan editstep <id> <номер> <назва> [| опис]\n" +
        "  /plan delstep <id> <номер>             (виконаний крок із результатом не видаляється)\n" +
        "  /plan move <id> <номер> <нове_місце>\n" +
        "  /plan depend <id> <номер> <номер...|none>\n" +
        "  /plan done <id> <номер> <результат>    позначити крок виконаним (потрібен результат)\n" +
        "  /plan fail <id> <номер> <причина>\n" +
        "  /plan skip <id> <номер> [причина] | /plan reopen <id> <номер>\n" +
        "  /plan proposals [PENDING] | /plan apply <id_пропозиції> | /plan reject <id_пропозиції>\n" +
        "  /plan help\n\n" +
        "Плани, кроки, залежності, статуси й результати зберігаються в SQLite. Після перезапуску незавершені плани\n" +
        "не запускаються автоматично. Зміни плану (пропозиції) застосовуються лише після явного підтвердження.\n" +
        "Без LLM працюють ручне керування, шаблони й розбір послідовності кроків; з локальною LLM — генерація планів.",
        "Task Planner (ADVANCED-01B) — планы задач (шаги не выполняются автоматически):\n" +
        "  /plan [list] [статус]                  список планов (новые первые)\n" +
        "  /plan create <название> [| описание]   создать план вручную (DRAFT)\n" +
        "  /plan show <id|номер>                  план, шаги, зависимости, прогресс, блокеры\n" +
        "  /plan status <id|номер>                статус, прогресс и блокеры\n" +
        "  /plan ready <id> | start <id>          активировать план (READY / IN_PROGRESS)\n" +
        "  /plan pause <id> | resume <id> | cancel <id> | delete <id>\n" +
        "  /plan addstep <id> <название> [| описание] [| caps: a,b] [| perm: A|B|C]\n" +
        "  /plan editstep <id> <номер> <название> [| описание]\n" +
        "  /plan delstep <id> <номер>             (выполненный шаг с результатом не удаляется)\n" +
        "  /plan move <id> <номер> <новое_место>\n" +
        "  /plan depend <id> <номер> <номер...|none>\n" +
        "  /plan done <id> <номер> <результат>    отметить шаг выполненным (нужен результат)\n" +
        "  /plan fail <id> <номер> <причина>\n" +
        "  /plan skip <id> <номер> [причина] | /plan reopen <id> <номер>\n" +
        "  /plan proposals [PENDING] | /plan apply <id_предложения> | /plan reject <id_предложения>\n" +
        "  /plan help\n\n" +
        "Планы, шаги, зависимости, статусы и результаты хранятся в SQLite. После перезапуска незавершённые планы\n" +
        "не запускаются автоматически. Изменения плана (предложения) применяются только после явного подтверждения.\n" +
        "Без LLM работают ручное управление, шаблоны и разбор последовательности шагов; с локальной LLM — генерация планов.",
        "Task Planner (ADVANCED-01B) — task plans (steps are never executed automatically):\n" +
        "  /plan [list] [status]                  list plans (newest first)\n" +
        "  /plan create <name> [| description]    create a plan manually (DRAFT)\n" +
        "  /plan show <id|number>                 plan, steps, dependencies, progress, blockers\n" +
        "  /plan status <id|number>               status, progress and blockers\n" +
        "  /plan ready <id> | start <id>          activate the plan (READY / IN_PROGRESS)\n" +
        "  /plan pause <id> | resume <id> | cancel <id> | delete <id>\n" +
        "  /plan addstep <id> <name> [| description] [| caps: a,b] [| perm: A|B|C]\n" +
        "  /plan editstep <id> <number> <name> [| description]\n" +
        "  /plan delstep <id> <number>            (a completed step with a result is never deleted)\n" +
        "  /plan move <id> <number> <new position>\n" +
        "  /plan depend <id> <number> <number...|none>\n" +
        "  /plan done <id> <number> <result>      mark a step completed (a result is required)\n" +
        "  /plan fail <id> <number> <reason>\n" +
        "  /plan skip <id> <number> [reason] | /plan reopen <id> <number>\n" +
        "  /plan proposals [PENDING] | /plan apply <proposal id> | /plan reject <proposal id>\n" +
        "  /plan help\n\n" +
        "Plans, steps, dependencies, statuses and results are stored in SQLite. After a restart unfinished plans\n" +
        "are never started automatically. Plan changes (proposals) are applied only after explicit confirmation.\n" +
        "Without an LLM manual control, templates and step-sequence parsing work; with a local LLM plans are generated.");

    public static string PlanList(IReadOnlyList<TaskPlanSummary> plans, string lang)
    {
        if (plans.Count == 0)
            return PlanT(lang,
                "Планів немає. Створити: /plan create <назва> або напишіть у чаті «Склади план …».",
                "Планов нет. Создать: /plan create <название> или напишите в чате «Составь план …».",
                "No plans yet. Create one: /plan create <name> or type \"Create a plan …\" in the chat.");
        var sb = new StringBuilder();
        sb.AppendLine(PlanT(lang, $"Плани ({plans.Count}):", $"Планы ({plans.Count}):", $"Plans ({plans.Count}):"));
        var i = 1;
        foreach (var p in plans)
        {
            var pending = string.IsNullOrEmpty(p.PendingProposalId) ? "" : PlanT(lang, " · є пропозиція змін", " · есть предложение изменений", " · pending change proposal");
            sb.AppendLine($"{i++}. [{p.Status}] {p.Name} · {p.Id} · {p.ProgressPercent}% ({p.StepsCompleted}/{p.StepsTotal})" +
                          (p.StepsBlocked > 0 ? PlanT(lang, $" · заблоковано: {p.StepsBlocked}", $" · заблокировано: {p.StepsBlocked}", $" · blocked: {p.StepsBlocked}") : "") +
                          pending + $" · {p.UpdatedAt}");
        }
        sb.AppendLine(PlanT(lang, "Деталі: /plan show <id|номер>.", "Детали: /plan show <id|номер>.", "Details: /plan show <id|number>."));
        return sb.ToString().TrimEnd();
    }

    public static string PlanProposalList(IReadOnlyList<TaskPlanProposal> proposals, string lang)
    {
        if (proposals.Count == 0)
            return PlanT(lang, "Пропозицій змін немає.", "Предложений изменений нет.", "No change proposals.");
        var sb = new StringBuilder();
        sb.AppendLine(PlanT(lang, $"Пропозиції змін ({proposals.Count}):", $"Предложения изменений ({proposals.Count}):", $"Change proposals ({proposals.Count}):"));
        foreach (var p in proposals)
            sb.AppendLine($"• [{p.Status}] {p.Id} · {PlanT(lang, "план", "план", "plan")} {p.PlanId} · {p.Summary}");
        return sb.ToString().TrimEnd();
    }

    public static string PlanShow(TaskPlan plan, string lang)
    {
        var t = L(lang);
        string T(string uk, string ru, string en) => t switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new StringBuilder();
        sb.AppendLine($"{T("План", "План", "Plan")}: {plan.Name} ({plan.Id}) · {T("статус", "статус", "status")}: {plan.Status} · v{plan.Version}");
        if (!string.IsNullOrWhiteSpace(plan.Description)) sb.AppendLine($"{T("Опис", "Описание", "Description")}: {plan.Description}");
        if (!string.IsNullOrWhiteSpace(plan.Goal)) sb.AppendLine($"{T("Мета", "Цель", "Goal")}: {plan.Goal}");
        if (!string.IsNullOrWhiteSpace(plan.OriginalRequest)) sb.AppendLine($"{T("Початковий запит", "Исходный запрос", "Original request")}: {plan.OriginalRequest}");
        sb.AppendLine($"{T("Джерело", "Источник", "Source")}: {plan.Source} · {T("мова", "язык", "language")}: {plan.Language} · " +
                      $"{T("створено", "создан", "created")}: {plan.CreatedAt} · {T("оновлено", "обновлён", "updated")}: {plan.UpdatedAt}" +
                      (plan.ConversationId is null ? "" : $" · {T("розмова", "разговор", "conversation")}: {plan.ConversationId}"));
        sb.AppendLine(PlanProgressLine(plan, lang));
        sb.AppendLine($"{T("Кроки", "Шаги", "Steps")} ({plan.Steps.Count}):");
        foreach (var s in plan.Steps)
        {
            var deps = s.DependsOnNumbers.Count == 0 ? "—" : string.Join(", ", s.DependsOnNumbers);
            sb.AppendLine($"  {s.Number}. [{s.Status}] {s.Name} ({T("рівень", "уровень", "level")} {s.PermissionLevel}; {T("залежності", "зависимости", "depends on")}: {deps})");
            if (!string.IsNullOrWhiteSpace(s.Description)) sb.AppendLine($"     {T("Опис", "Описание", "Description")}: {s.Description}");
            if (!string.IsNullOrWhiteSpace(s.ExpectedResult)) sb.AppendLine($"     {T("Очікуваний результат", "Ожидаемый результат", "Expected result")}: {s.ExpectedResult}");
            if (s.RequiredCapabilities.Count > 0)
            {
                var missing = s.MissingCapabilities.Count == 0 ? "" : $" · {T("відсутні", "отсутствуют", "missing")}: {string.Join(", ", s.MissingCapabilities)}";
                sb.AppendLine($"     {T("Потрібні можливості", "Нужные возможности", "Required capabilities")}: {string.Join(", ", s.RequiredCapabilities)}{missing}");
            }
            if (!string.IsNullOrWhiteSpace(s.ActualResult)) sb.AppendLine($"     {T("Результат", "Результат", "Actual result")}: {s.ActualResult}");
            if (!string.IsNullOrWhiteSpace(s.Notes)) sb.AppendLine($"     {T("Примітки", "Примечания", "Notes")}: {s.Notes.Replace("\n", "; ")}");
        }
        if (plan.Blockers.Count > 0)
        {
            sb.AppendLine($"{T("Блокери", "Блокеры", "Blockers")} ({plan.Blockers.Count}):");
            foreach (var b in plan.Blockers)
                sb.AppendLine($"  - {T("крок", "шаг", "step")} {b.StepNumber} «{b.StepName}» [{b.Code}]: {b.Reason} " +
                              $"{T("Потрібно", "Нужно", "Needed")}: {b.Needed} " +
                              $"{T("Користувач може виконати вручну", "Пользователь может выполнить вручную", "User can do it manually")}: {(b.UserCanDoManually ? T("так", "да", "yes") : T("ні", "нет", "no"))}.");
        }
        if (!string.IsNullOrWhiteSpace(plan.PendingProposalId))
            sb.AppendLine($"{T("Очікує підтвердження пропозиція змін", "Ожидает подтверждения предложение изменений", "Pending change proposal")}: {plan.PendingProposalId} " +
                          $"({T("застосувати", "применить", "apply")}: /plan apply {plan.PendingProposalId})");
        sb.AppendLine($"{T("Прогрес", "Прогресс", "Progress")}: {plan.Progress.Percent}% · {PlanProgressCounts(plan.Progress, lang)}");
        sb.AppendLine($"{T("Правило прогресу", "Правило прогресса", "Progress rule")}: {plan.Progress.Rule}");
        sb.AppendLine(PlanT(lang,
            "План не виконується автоматично; керування: /plan done <id> <номер> <результат>, /plan pause|resume|cancel <id>.",
            "План не выполняется автоматически; управление: /plan done <id> <номер> <результат>, /plan pause|resume|cancel <id>.",
            "The plan is not executed automatically; manage it with /plan done <id> <number> <result>, /plan pause|resume|cancel <id>."));
        return sb.ToString().TrimEnd();
    }

    private static string PlanProgressCounts(TaskPlanProgress p, string lang) =>
        PlanT(lang,
            $"всього {p.Total}: завершено {p.Completed}, активний {p.Active}, готовий {p.Ready}, очікує {p.Pending}, очікування {p.Waiting}, заблоковано {p.Blocked}, помилка {p.Failed}, пропущено {p.Skipped}, скасовано {p.Cancelled}; обов'язкових {p.Mandatory}",
            $"всего {p.Total}: завершено {p.Completed}, активный {p.Active}, готов {p.Ready}, ожидает {p.Pending}, ожидание {p.Waiting}, заблокировано {p.Blocked}, ошибка {p.Failed}, пропущено {p.Skipped}, отменено {p.Cancelled}; обязательных {p.Mandatory}",
            $"total {p.Total}: completed {p.Completed}, active {p.Active}, ready {p.Ready}, pending {p.Pending}, waiting {p.Waiting}, blocked {p.Blocked}, failed {p.Failed}, skipped {p.Skipped}, cancelled {p.Cancelled}; mandatory {p.Mandatory}");

    private static string PlanProgressLine(TaskPlan plan, string lang) =>
        PlanT(lang, $"Прогрес: {plan.Progress.Percent}% ({plan.Progress.Completed}/{plan.Progress.Mandatory} обов'язкових кроків)",
            $"Прогресс: {plan.Progress.Percent}% ({plan.Progress.Completed}/{plan.Progress.Mandatory} обязательных шагов)",
            $"Progress: {plan.Progress.Percent}% ({plan.Progress.Completed}/{plan.Progress.Mandatory} mandatory steps)");

    public static string PlanStatusText(TaskPlan plan, string lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{PlanT(lang, "План", "План", "Plan")} {plan.Name} ({plan.Id}): {plan.Status} · {PlanProgressLine(plan, lang)} · v{plan.Version}");
        var next = plan.Steps.FirstOrDefault(s => s.Status is PlanStepStatuses.Ready or PlanStepStatuses.InProgress)
                   ?? plan.Steps.FirstOrDefault(s => s.Status is not (PlanStepStatuses.Completed or PlanStepStatuses.Skipped or PlanStepStatuses.Cancelled));
        if (next is not null)
            sb.AppendLine($"{PlanT(lang, "Наступний крок", "Следующий шаг", "Next step")}: {next.Number}. {next.Name} [{next.Status}] ({PlanT(lang, "рівень", "уровень", "level")} {next.PermissionLevel})");
        else if (plan.Steps.Count > 0)
            sb.AppendLine(PlanT(lang, "Усі кроки завершено.", "Все шаги завершены.", "All steps are completed."));
        if (plan.Blockers.Count > 0)
        {
            sb.AppendLine($"{PlanT(lang, "Блокери", "Блокеры", "Blockers")}: {plan.Blockers.Count}");
            foreach (var b in plan.Blockers)
                sb.AppendLine($"  - {PlanT(lang, "крок", "шаг", "step")} {b.StepNumber} «{b.StepName}» [{b.Code}]: {b.Reason} {PlanT(lang, "Потрібно", "Нужно", "Needed")}: {b.Needed}");
        }
        if (!string.IsNullOrWhiteSpace(plan.PendingProposalId))
            sb.AppendLine($"{PlanT(lang, "Очікує підтвердження пропозиція", "Ожидает подтверждения предложение", "Pending proposal")}: {plan.PendingProposalId} (/plan apply {plan.PendingProposalId})");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Відповідь Task Planner у чаті: збережений план (кроки не виконуються автоматично).</summary>
    public static string TaskPlan(TaskPlan plan, string lang)
    {
        var t = L(lang);
        string T(string uk, string ru, string en) => t switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new StringBuilder();
        sb.AppendLine(T("Task Planner — план збережено (кроки не виконуються автоматично):",
            "Task Planner — план сохранён (шаги не выполняются автоматически):",
            "Task Planner — plan saved (steps are not executed automatically):"));
        sb.AppendLine($"ID: {plan.Id} · {T("статус", "статус", "status")}: {plan.Status} · {T("джерело", "источник", "source")}: {plan.Source}");
        sb.AppendLine($"{T("Назва", "Название", "Name")}: {plan.Name}");
        sb.AppendLine(PlanProgressLine(plan, lang));
        foreach (var s in plan.Steps)
        {
            var extra = "";
            if (s.DependsOnNumbers.Count > 0) extra += $"; {T("залежності", "зависимости", "depends on")}: {string.Join(", ", s.DependsOnNumbers)}";
            if (s.MissingCapabilities.Count > 0) extra += $"; {T("відсутні інструменти", "отсутствуют инструменты", "missing tools")}: {string.Join(", ", s.MissingCapabilities)}";
            sb.AppendLine($"  {s.Number}. [{s.Status}] {s.Name} ({T("рівень", "уровень", "level")} {s.PermissionLevel}{extra})");
        }
        if (plan.Blockers.Count > 0)
            sb.AppendLine(T($"Заблоковано кроків: {plan.Blockers.Count} — деталі: /plan status {plan.Id}.",
                $"Заблокировано шагов: {plan.Blockers.Count} — детали: /plan status {plan.Id}.",
                $"Blocked steps: {plan.Blockers.Count} — details: /plan status {plan.Id}."));
        sb.AppendLine(T($"Керування: /plan show {plan.Id} · /plan done {plan.Id} <номер> <результат> · /plan pause|resume|cancel {plan.Id}; WEB: вкладка «Плани».",
            $"Управление: /plan show {plan.Id} · /plan done {plan.Id} <номер> <результат> · /plan pause|resume|cancel {plan.Id}; WEB: вкладка «Планы».",
            $"Manage: /plan show {plan.Id} · /plan done {plan.Id} <number> <result> · /plan pause|resume|cancel {plan.Id}; WEB: Plans tab."));
        return sb.ToString().TrimEnd();
    }

    public static string TaskPlannerClarify(string lang) => PlanT(lang,
        "Без локальної LLM не вдалося автоматично скласти план для цього запиту: у ньому немає явної послідовності кроків і він не збігається з шаблоном.\n" +
        "Що можна зробити:\n" +
        "• перелічіть кроки послідовно («спочатку …, потім …, нарешті …») або списком 1) … 2) …;\n" +
        "• створіть план вручну: /plan create <назва>, далі /plan addstep <id> <назва> (або у WEB: вкладка «Плани»);\n" +
        "• підключіть локальну LLM (/ai) — тоді Task Planner згенерує структуру плану.",
        "Без локальной LLM не удалось автоматически составить план для этого запроса: в нём нет явной последовательности шагов, и он не совпадает с шаблоном.\n" +
        "Что можно сделать:\n" +
        "• перечислите шаги последовательно («сначала …, потом …, наконец …») или списком 1) … 2) …;\n" +
        "• создайте план вручную: /plan create <название>, затем /plan addstep <id> <название> (или в WEB: вкладка «Планы»);\n" +
        "• подключите локальную LLM (/ai) — тогда Task Planner сгенерирует структуру плана.",
        "Without a local LLM the plan could not be built automatically: the request has no explicit step sequence and matches no template.\n" +
        "What you can do:\n" +
        "• list the steps in sequence (\"first …, then …, finally …\") or as a numbered list 1) … 2) …;\n" +
        "• create the plan manually: /plan create <name>, then /plan addstep <id> <name> (or in WEB: Plans tab);\n" +
        "• connect a local LLM (/ai) so the Task Planner can generate the plan structure.");

    public static string TaskPlannerInvalidLlm(string lang) => PlanT(lang,
        "Локальна LLM повернула некоректний план (помилка формату), тому план не збережено. Спробуйте ще раз або створіть план вручну: /plan create <назва> (WEB: вкладка «Плани»).",
        "Локальная LLM вернула некорректный план (ошибка формата), поэтому план не сохранён. Попробуйте ещё раз или создайте план вручную: /plan create <название> (WEB: вкладка «Планы»).",
        "The local LLM returned an invalid plan (format error), so the plan was not saved. Try again or create the plan manually: /plan create <name> (WEB: Plans tab).");

    public static string TaskPlannerNoPlan(string lang) => PlanT(lang,
        "Активного плану не знайдено. Створіть план: /plan create <назва> або напишіть у чаті «Склади план …».",
        "Активного плана не найдено. Создайте план: /plan create <название> или напишите в чате «Составь план …».",
        "No active plan found. Create one: /plan create <name> or type \"Create a plan …\" in the chat.");

    public static string TaskPlannerErrorMessage(string code, string message, string lang) => PlanT(lang,
        $"Task Planner: помилка [{code}] — {message}", $"Task Planner: ошибка [{code}] — {message}", $"Task Planner: error [{code}] — {message}");

    public static string TaskPlannerContinue(TaskPlan plan, string lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine(PlanT(lang, "Продовження попереднього завдання:", "Продолжение предыдущего задания:", "Continuing the previous task:"));
        sb.AppendLine(PlanStatusText(plan, lang));
        sb.AppendLine(PlanT(lang,
            "План не виконується автоматично: позначте виконаний крок (/plan done <id> <номер> <результат>) або продовжте у WEB (вкладка «Плани»).",
            "План не выполняется автоматически: отметьте выполненный шаг (/plan done <id> <номер> <результат>) или продолжите в WEB (вкладка «Планы»).",
            "The plan is not executed automatically: mark the completed step (/plan done <id> <number> <result>) or continue in WEB (Plans tab)."));
        return sb.ToString().TrimEnd();
    }

    public static string TaskPlanProposalText(TaskPlan plan, TaskPlanProposal proposal, string lang)
    {
        var t = L(lang);
        string T(string uk, string ru, string en) => t switch { ChatLanguages.Russian => ru, ChatLanguages.English => en, _ => uk };
        var sb = new StringBuilder();
        sb.AppendLine(T("Task Planner — пропозиція змін (план поки не змінено):",
            "Task Planner — предложение изменений (план пока не изменён):",
            "Task Planner — change proposal (the plan has not been changed yet):"));
        sb.AppendLine($"{T("Пропозиція", "Предложение", "Proposal")}: {proposal.Id} · {T("план", "план", "plan")}: {plan.Name} ({plan.Id}) · {T("джерело", "источник", "source")}: {proposal.Source}");
        sb.AppendLine(proposal.Summary);
        if (proposal.Changes.Count > 0)
        {
            sb.AppendLine($"{T("Запропоновані зміни", "Предлагаемые изменения", "Proposed changes")} ({proposal.Changes.Count}):");
            var i = 1;
            foreach (var c in proposal.Changes)
            {
                var line = c.Kind switch
                {
                    "add_step" => T($"додати крок «{c.Name}» після кроку {c.AfterStepNumber}", $"добавить шаг «{c.Name}» после шага {c.AfterStepNumber}", $"add step \"{c.Name}\" after step {c.AfterStepNumber}"),
                    "alternative_step" => T($"додати альтернативний крок «{c.Name}» після кроку {c.StepNumber}", $"добавить альтернативный шаг «{c.Name}» после шага {c.StepNumber}", $"add alternative step \"{c.Name}\" after step {c.StepNumber}"),
                    "remove_step" => T($"прибрати крок {c.StepNumber} («{c.Name}»)", $"убрать шаг {c.StepNumber} («{c.Name}»)", $"remove step {c.StepNumber} (\"{c.Name}\")"),
                    "skip_step" => T($"позначити крок {c.StepNumber} («{c.Name}») як SKIPPED (результат зберігається)", $"пометить шаг {c.StepNumber} («{c.Name}») как SKIPPED (результат сохраняется)", $"mark step {c.StepNumber} (\"{c.Name}\") as SKIPPED (result kept)"),
                    "update_step" or "note_step" => T($"оновити крок {c.StepNumber} («{c.Name ?? ""}»)", $"обновить шаг {c.StepNumber} («{c.Name ?? ""}»)", $"update step {c.StepNumber} (\"{c.Name ?? ""}\")"),
                    _ => c.Kind
                };
                var reason = string.IsNullOrWhiteSpace(c.Reason) ? "" : $" — {c.Reason}";
                sb.AppendLine($"  {i++}. {line}{reason}");
            }
        }
        sb.AppendLine(T($"Щоб застосувати, підтвердьте явно: /plan apply {proposal.Id} (або дайте відповідь «так, застосуй зміни»). Відхилити: /plan reject {proposal.Id}.",
            $"Чтобы применить, подтвердите явно: /plan apply {proposal.Id} (или ответьте «да, примени изменения»). Отклонить: /plan reject {proposal.Id}.",
            $"To apply, confirm explicitly: /plan apply {proposal.Id} (or reply \"yes, apply the changes\"). Reject: /plan reject {proposal.Id}."));
        sb.AppendLine(T("Виконані кроки та їхні результати не видаляються.",
            "Выполненные шаги и их результаты не удаляются.",
            "Completed steps and their results are preserved."));
        return sb.ToString().TrimEnd();
    }

    public static string TaskPlanProposalApplied(TaskPlan plan, TaskPlanProposal? proposal, string lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine(PlanT(lang,
            $"Task Planner — зміни застосовано (пропозиція {proposal?.Id ?? "—"}).",
            $"Task Planner — изменения применены (предложение {proposal?.Id ?? "—"}).",
            $"Task Planner — changes applied (proposal {proposal?.Id ?? "—"})."));
        sb.AppendLine(PlanStatusText(plan, lang));
        return sb.ToString().TrimEnd();
    }

    public static string PlanProposalAppliedShort(TaskPlan plan, TaskPlanProposal? proposal, string lang) =>
        TaskPlanProposalApplied(plan, proposal, lang);
}
