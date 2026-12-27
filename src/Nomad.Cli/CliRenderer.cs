using System.Text;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Core;
using Nomad.Core.Errors;

namespace Nomad.Cli;

internal static class CliRenderer
{
    // CLI-CHAT-01: єдині префікси ролей діалогу незалежно від мови інтерфейсу та режиму відповіді.
    public const string UserPrompt = "Ви> ";
    public const string AssistantPrefix = "NOMAD> ";

    private static string L(string lang, string uk, string ru, string en) => lang switch
    {
        ChatLanguages.Russian => ru,
        ChatLanguages.English => en,
        _ => uk
    };

    public static void PrintHelp()
    {
        Console.WriteLine($"""
            NOMAD ВІ {NomadInfo.Version} ({NomadInfo.Revision}) — локальний офлайн-чат і база знань

            Використання:
              nomad                 запустити NOMAD CHAT: локальний API + CLI-чат + WEB CHAT
              nomad chat            те саме, що nomad (інтерактивний CLI CHAT)
              nomad serve           запустити лише локальний API та WEB CHAT (127.0.0.1:8420)
              nomad status          показати стан системи
              nomad info            показати відомості про продукт і середовище
              nomad help            ця довідка
              nomad exit            вийти

            Опції:
              --root <шлях>         явно задати корінь NOMAD (інакше NOMAD_ROOT або маркер nomad.root)
              --help                довідка

            Команди CLI CHAT (ті самі, що й у WEB CHAT):
              /help, /info, /status, /capabilities, /new, /history, /open <номер|id>,
              /search <текст>, /lang ua|ru|en|auto, /clear,
              /translate <текст> | /translate to <uk|ru|en> <текст> | /translate from <auto|uk|ru|en> to <uk|ru|en> <текст> |
                         /translate detect <текст> | /translate status | /translate languages | /translate engines,
              /memory [list|search <запит>|show <id>|add <категорія> <текст>|edit <id> <текст>|
                       approve <id>|reject <id>|delete <id>|identity|export|
                       suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS]|suggestion <id>|conflicts|
                       allow <id>|refuse-category <категорія>|allow-category <категорія>],
              /docs [list|show|delete|search], /import <шлях> [<шлях> ...],
              /ai [status|models|mode AUTO|BASIC|MANUAL|select <id|назва>|start [id]|stop],
              /embedding [status|model|search <запит> [режим]|index [rebuild]|stop|delete|mode AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID],
              /orchestrator [status|help] — NOMAD Assistant Orchestrator (BALANCED ASSISTANT),
              /plan [list|show|create|status|ready|start|pause|resume|cancel|delete|addstep|editstep|delstep|move|depend|done|fail|skip|reopen|proposals|apply|reject|help] — Task Planner,
              /tools [list|info <tool-id>|run <tool-id> [key=value ...]|status|pending|approve <request-id>|reject <request-id>|
                      cancel <request-id>|history|enable|disable <tool-id>|capabilities|providers] — Tool Broker,
              /exit

            Звичайний текст — це запитання до NOMAD: з локальною LLM (якщо runtime і модель доступні)
            або в базовому режимі без LLM.
            Невідомі команди не передаються в системний shell.
            WEB CHAT: http://127.0.0.1:8420/ (адресу показано в терміналі; відкрийте її в браузері вручну — браузер не запускається автоматично).
            """);
    }

    public static void PrintError(NomadError error)
    {
        Console.Error.WriteLine($"Помилка [{error.Code}]: {error.Message}");
        foreach (var (key, value) in error.Context)
            Console.Error.WriteLine($"  {key}: {value}");
    }

    public static void PrintChatHeader(string lang, string version, string revision, string root, string rootSource,
        string baseUrl, string dbDisplay, int schema, string llmStatus, string translationStatus)
    {
        var llmLabel = llmStatus == "NOT CONFIGURED"
            ? L(lang, "базовий режим, без LLM", "базовый режим, без LLM", "basic mode, no LLM")
            : $"LLM: {llmStatus}";
        Console.WriteLine($"NOMAD ВІ {version} ({revision}) — NOMAD CHAT ({llmLabel})");
        Console.WriteLine($"{L(lang, "Корінь", "Корень", "Root")}: {root} ({rootSource})");
        Console.WriteLine($"{L(lang, "Локальний API", "Локальный API", "Local API")}: {baseUrl} ({L(lang, "лише 127.0.0.1", "только 127.0.0.1", "127.0.0.1 only")})");
        Console.WriteLine($"WEB CHAT: {baseUrl}/");
        Console.WriteLine($"{L(lang, "База даних", "База данных", "Database")}: {dbDisplay} · {L(lang, "схема", "схема", "schema")} v{schema}");
        Console.WriteLine($"LLM: {llmStatus} · {L(lang, "Переклад", "Перевод", "Translation")}: {translationStatus}");
        Console.WriteLine(L(lang,
            "Введіть повідомлення або /help. /exit — вихід.",
            "Введите сообщение или /help. /exit — выход.",
            "Type a message or /help. /exit — quit."));
        Console.WriteLine();
    }

    public static void PrintConversation(ChatConversation conv, string lang)
    {
        var titleLabel = L(lang, "Розмова", "Разговор", "Conversation");
        var msgWord = L(lang, "повідомлень", "сообщений", "messages");
        Console.WriteLine($"{titleLabel}: {conv.Title} ({conv.Id}) · {conv.MessageCount} {msgWord}");
        foreach (var m in conv.Messages ?? Array.Empty<ChatMessage>())
        {
            var role = m.Role switch
            {
                ChatRoles.User => L(lang, "Ви", "Вы", "You"),
                ChatRoles.Assistant => "NOMAD",
                _ => L(lang, "Система", "Система", "System")
            };
            Console.WriteLine();
            Console.WriteLine($"── {role} · {m.CreatedAt}:");
            Console.WriteLine(m.Content);
        }
        Console.WriteLine();
    }

    public static void PrintAssistantReply(SendMessageResult result, string lang)
    {
        var msg = result.AssistantMessage;
        if (msg is null) return;
        Console.WriteLine();
        Console.WriteLine($"{AssistantPrefix}{msg.Content}");
        if (!string.IsNullOrWhiteSpace(msg.Meta.LlmNotice))
            Console.WriteLine($"  [{msg.Meta.LlmNotice}]");
        if (msg.Meta.Sources.Count > 0)
        {
            Console.WriteLine($"  {L(lang, "Джерела", "Источники", "Sources")}:");
            foreach (var s in msg.Meta.Sources)
                Console.WriteLine($"   - {s.Title} [{s.Origin}] ({s.SourceType})");
        }
    }

    public static void PrintStatus(SystemStatusResponse s)
    {
        Console.WriteLine($"NOMAD ВІ {s.Version} ({s.Revision}) — статус: {s.Status.ToUpperInvariant()}");
        Console.WriteLine($"  Час:            {s.Timestamp}");
        Console.WriteLine($"  Продукт:        {s.Product} {s.Edition} · етап {s.Stage}");
        Console.WriteLine($"  Платформа:      {s.Platform.Os} {s.Platform.OsVersion} · {s.Platform.Architecture} · {s.Platform.Framework}");
        Console.WriteLine($"  Профіль ОС:     {s.Platform.Profile} [{s.Platform.ProfileStatus}]");
        Console.WriteLine($"  Корінь:         {s.Root.Path} (джерело: {s.Root.Source}, маркер: {(s.Root.MarkerPresent ? "є" : "немає")})");
        Console.WriteLine($"  Дані:           {s.Root.DataDir}");
        Console.WriteLine($"  Конфігурація:   {s.Config.Status} · {s.Config.Path} (v{s.Config.Version}), overlay: {(s.Config.LocalPresent ? "є" : "немає")}{(s.Config.LocalCreatedThisRun ? " (створено)" : "")}");
        Console.WriteLine($"  Мови:           UI {s.Config.UiLanguage}, відповідь {s.Config.ResponseLanguage}; режим AI: {s.Config.DefaultAiMode}");
        Console.WriteLine($"  База даних:     {s.Database.Status} · {s.Database.Path} · схема v{s.Database.SchemaVersion}/{s.Database.LatestSchemaVersion} · {s.Database.SizeBytes} байт · подій: {s.Database.SystemEvents}");
        Console.WriteLine($"  API:            {(s.Api.Running ? "працює" : "не запущено")} · {s.Api.BaseUrl} · LAN: {(s.Api.AllowLan ? "дозволено" : "заборонено")}");
        Console.WriteLine("  Компоненти:");
        foreach (var c in s.Components)
        {
            var title = string.IsNullOrWhiteSpace(c.Title) ? c.Name : c.Title;
            var deps = c.Dependencies.Count > 0 ? $" [залежності: {string.Join(", ", c.Dependencies)}]" : "";
            Console.WriteLine($"    - {title,-22} {c.Status,-16} {c.Detail}{deps}");
        }
        Console.WriteLine($"  Ресурси:        навантаження CPU {s.Resources.CpuLoadPercent:0.#}% · ядер: {s.Resources.LogicalCores} · профіль {s.Resources.EffectiveProfile}");
        Console.WriteLine($"                  RAM {s.Resources.TotalRamGb} GB (зайнято {s.Resources.UsedRamGb}, вільно {s.Resources.AvailableRamGb}; мінімальний адаптивний запас {s.Resources.RamReservePercent}%)");
        Console.WriteLine($"                  Том кореня {s.Resources.RootVolumePath}: {s.Resources.RootVolumeFreeGb?.ToString() ?? "н/д"} GB вільно (резерв {s.Resources.DiskReserveGb} GiB: {ReserveLabel(s.Resources.RootVolumeReserveOk)})");
        Console.WriteLine($"  NOMAD AI:       {s.Ai.Status} · режим за замовчуванням {s.Ai.DefaultMode}");
        Console.WriteLine($"  LLM:            {s.Ai.LlmStatus} — {s.Ai.LlmDetail}");
        Console.WriteLine($"  Переклад:       {s.Ai.TranslationStatus} — {s.Ai.TranslationDetail}");
    }

    private static string ReserveLabel(bool? ok) => ok switch
    {
        true => "ок",
        false => "порушено",
        _ => "н/д"
    };

    public static void PrintInfo(SystemStatusResponse s)
    {
        Console.WriteLine($"Продукт:        {s.Product} {s.Version} ({s.Edition})");
        Console.WriteLine($"Ревізія:        {s.Revision} · етап {s.Stage}");
        Console.WriteLine("Призначення:    локальний офлайн-чат NOMAD CHAT і база знань; працює без LLM та інтернету");
        Console.WriteLine($"Платформа:      {s.Platform.Os} {s.Platform.OsVersion} · {s.Platform.Architecture} · {s.Platform.Framework}");
        Console.WriteLine($"Профіль ОС:     {s.Platform.Profile} [{s.Platform.ProfileStatus}] — {s.Platform.ProfileDetail}");
        Console.WriteLine($"Корінь NOMAD:   {s.Root.Path} (джерело: {s.Root.Source})");
        Console.WriteLine($"Конфігурація:   {s.Config.Path} (v{s.Config.Version}); локальний overlay: {s.Config.LocalPath}");
        Console.WriteLine($"База даних:     {s.Database.Path} (схема v{s.Database.SchemaVersion})");
        Console.WriteLine($"API:            {s.Api.BaseUrl} (лише 127.0.0.1)");
        Console.WriteLine($"WEB CHAT:       {s.Api.BaseUrl}/");
        Console.WriteLine($"LLM:            {s.Ai.LlmStatus} — {s.Ai.LlmDetail}");
        Console.WriteLine($"Переклад:       {s.Ai.TranslationStatus} — {s.Ai.TranslationDetail}");
        Console.WriteLine("Компоненти:     " + string.Join(", ", s.Components.Select(c => $"{c.Name}={c.Status}")));
        Console.WriteLine();
        Console.WriteLine("Команди CLI CHAT: /help, /info, /status, /new, /history, /open, /search, /lang, /clear, /translate, /memory, /docs, /import, /ai, /embedding, /orchestrator, /plan, /tools, /exit.");
    }
}
