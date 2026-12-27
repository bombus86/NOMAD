using System.Text;
using System.Text.Json;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Core;
using Nomad.Core.Errors;
using Nomad.Core.Security;

namespace Nomad.Cli;

/// <summary>
/// Тонкий CLI NOMAD 2.1 (CORE-01). Не містить бізнес-логіки ядра:
/// NOMAD CHAT працює через локальний HTTP API (той самий, що й WEB CHAT),
/// стан системи — через GET /status. Невідомі команди ніколи не передаються в системний shell.
/// </summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitError = 1;
    private const int ExitUsage = 2;

    public static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch
        {
            // Перенаправлений потік може не підтримувати зміну кодування — не критично.
        }

        try
        {
            if (Console.IsInputRedirected)
            {
                // Перенаправлений stdin (скрипти, конвеєри, автоматичні перевірки) читаємо як UTF-8.
                Console.InputEncoding = new UTF8Encoding(false);
            }
            else if (OperatingSystem.IsWindows())
            {
                // Windows conhost + кодова сторінка вводу 65001 (chcp 65001) у .NET повертає U+0000
                // для кожного не-ASCII символу, а CP866 не містить українських літер (і, ї, є, ґ).
                // Для інтерактивного вводу примусово використовуємо CP1251: вона зберігає uk/ru повністю.
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                Console.InputEncoding = Encoding.GetEncoding(1251);
            }
        }
        catch
        {
            // Якщо змінити кодування вводу неможливо — працюємо з поточним.
        }

        ParsedArgs parsed;
        try
        {
            parsed = ParsedArgs.Parse(args);
        }
        catch (NomadException ex)
        {
            CliRenderer.PrintError(ex.Error);
            return ExitUsage;
        }

        if (parsed.ShowHelp || parsed.Command == "help")
        {
            CliRenderer.PrintHelp();
            return ExitOk;
        }

        if (parsed.Command == "exit" || parsed.Command == "quit")
            return ExitOk;

        if (parsed.Command.Length > 0 && parsed.Command is not ("serve" or "status" or "info" or "chat"))
            return UnknownCommand(parsed.Command);

        try
        {
            return parsed.Command switch
            {
                "serve" => await RunServeAsync(parsed.Root),
                "status" => await RunOneShotAsync(parsed.Root, CliRenderer.PrintStatus),
                "info" => await RunOneShotAsync(parsed.Root, CliRenderer.PrintInfo),
                _ => await RunChatAsync(parsed.Root)
            };
        }
        catch (NomadException ex)
        {
            CliRenderer.PrintError(ex.Error);
            return ExitError;
        }
        catch (Exception ex)
        {
            CliRenderer.PrintError(new NomadError
            {
                Code = NomadErrorCodes.InternalError,
                Category = ErrorCategory.Internal,
                Message = $"Непередбачена помилка CLI: {ex.Message}",
                Severity = ErrorSeverity.Critical,
                Recoverable = false
            });
            return ExitError;
        }
    }

    /// <summary>Режим serve: лише локальний API та WEB CHAT, очікування Ctrl+C і коректна зупинка.</summary>
    private static async Task<int> RunServeAsync(string? root)
    {
        using var app = NomadApplication.Create(root);
        await using var host = await NomadApiHost.StartAsync(app);

        Console.WriteLine($"NOMAD ВІ {NomadInfo.Version} ({NomadInfo.Revision}) — локальний API працює: {host.Runtime.BaseUrl}");
        Console.WriteLine($"Корінь: {app.Paths.Root} (джерело: {app.Paths.Source})");
        Console.WriteLine($"WEB CHAT: {host.Runtime.BaseUrl}/");
        Console.WriteLine("Endpoints: /health (відкритий), /status і /api/* (захищені токеном або сесією). Лише 127.0.0.1.");
        Console.WriteLine("Відкрийте цю адресу в браузері вручну (браузер не запускається автоматично).");
        Console.WriteLine("Закриття сторінки браузера не зупиняє сервер. Натисніть Ctrl+C для коректної зупинки.");

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Очікувана зупинка за Ctrl+C.
        }

        Console.WriteLine("Зупинка NOMAD...");
        await host.StopAsync();
        return ExitOk;
    }

    /// <summary>
    /// Одноразові команди status/info: піднімає локальний API, читає GET /status і зупиняє його.
    /// Якщо порт зайнятий уже запущеним NOMAD — використовує його стан.
    /// </summary>
    private static async Task<int> RunOneShotAsync(string? root, Action<SystemStatusResponse> render)
    {
        using var app = NomadApplication.Create(root);
        NomadApiHost? host = null;
        try
        {
            try
            {
                host = await NomadApiHost.StartAsync(app);
            }
            catch (NomadException ex) when (ex.Error.Code == NomadErrorCodes.ApiPortInUse)
            {
                var running = await TryFetchStatusAsync(app.Config.Api.Port, app.Config.Api.AuthToken);
                if (running is null) throw;
                Console.WriteLine($"(Стан отримано від уже запущеного NOMAD на 127.0.0.1:{app.Config.Api.Port})");
                render(running);
                return ExitOk;
            }

            using var api = new CliApiClient(host.Runtime.BaseUrl, app.Config.Api.AuthToken);
            var status = await api.GetStatusAsync();
            render(status);
            return ExitOk;
        }
        finally
        {
            if (host is not null)
                await host.DisposeAsync();
        }
    }

    /// <summary>
    /// Інтерактивний CLI CHAT: локальний API + спільна з WEB CHAT логіка.
    /// Звичайний текст надсилається як повідомлення, команди (/help, /new, /search, ...) — на сервер.
    /// </summary>
    private static async Task<int> RunChatAsync(string? root)
    {
        using var app = NomadApplication.Create(root);
        await using var host = await NomadApiHost.StartAsync(app);
        using var api = new CliApiClient(host.Runtime.BaseUrl, app.Config.Api.AuthToken);

        var settings = await api.GetSettingsAsync();
        var currentLang = settings.ResponseLanguage == ChatLanguages.Auto ? settings.UiLanguage : settings.ResponseLanguage;
        if (!ChatLanguages.IsSupported(currentLang)) currentLang = ChatLanguages.Ukrainian;

        CliRenderer.PrintChatHeader(currentLang, NomadInfo.Version, NomadInfo.Revision, app.Paths.Root,
            app.Paths.Source.ToString(), host.Runtime.BaseUrl, app.Paths.Display(app.Paths.DatabasePath),
            app.Database.SchemaVersion, app.Ai.LlmProvider.Status, app.Ai.Translator.Status);

        string? conversationId = null;
        var guard = new PathGuard(app.Paths, app.Config);

        while (true)
        {
            Console.Write(CliRenderer.UserPrompt);
            string? line;
            try
            {
                line = Console.ReadLine();
            }
            catch
            {
                line = null;
            }

            if (line is null)
            {
                Console.WriteLine();
                break;
            }

            // BOM на початку перенаправленого UTF-8 потоку не є частиною повідомлення.
            line = line.TrimStart('\uFEFF');
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;

            try
            {
                // /import — єдина команда, яку CLI виконує локально (читання файлу в межах кореня NOMAD),
                // а обробку й збереження виконує API (перевірка формату, розміру, кодування, PromptGuard).
                if (trimmed.Equals("/import", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("/import ", StringComparison.OrdinalIgnoreCase))
                {
                    await HandleImportAsync(app, api, guard, conversationId, trimmed, currentLang);
                    continue;
                }

                SendMessageResult result;
                if (trimmed.Equals("/web", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("/web ", StringComparison.OrdinalIgnoreCase))
                {
                    if (conversationId is null)
                        conversationId = (await api.SendMessageAsync(null, "/new")).Conversation.Id;
                    using var cancel = new CancellationTokenSource();
                    ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancel.Cancel(); };
                    Console.CancelKeyPress += handler;
                    try { result = await api.SendMessageAsync(conversationId, trimmed, ct: cancel.Token); }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                    {
                        Console.WriteLine("Вебоперацію скасовано.");
                        continue;
                    }
                    finally { Console.CancelKeyPress -= handler; }
                }
                else result = await api.SendMessageAsync(conversationId, trimmed);
                if (result.Conversation is { Id.Length: > 0 } convState)
                {
                    conversationId = convState.Id;
                    if (ChatLanguages.IsSupported(convState.Language)) currentLang = convState.Language;
                }

                if (result.Command is { } cmd)
                {
                    if (cmd.Action == "exit")
                        break;

                    if (cmd.Action is "new_conversation" or "open_conversation" && cmd.Conversation is { } conv)
                    {
                        conversationId = conv.Id;
                        if (ChatLanguages.IsSupported(conv.Language)) currentLang = conv.Language;
                        if (cmd.Action == "open_conversation")
                        {
                            CliRenderer.PrintConversation(conv, currentLang);
                        }
                        else
                        {
                            Console.WriteLine(cmd.Text);
                            Console.WriteLine($"ID: {conv.Id}");
                        }
                        continue;
                    }

                    if (cmd.Text.Length > 0)
                        Console.WriteLine(cmd.Text);
                    continue;
                }

                CliRenderer.PrintAssistantReply(result, currentLang);
            }
            catch (NomadException ex)
            {
                CliRenderer.PrintError(ex.Error);
            }
            catch (Exception ex)
            {
                CliRenderer.PrintError(new NomadError
                {
                    Code = NomadErrorCodes.InternalError,
                    Category = ErrorCategory.Internal,
                    Message = $"Непередбачена помилка CLI: {ex.Message}",
                    Severity = ErrorSeverity.High,
                    Recoverable = true
                });
            }
        }

        return ExitOk;
    }

    private static async Task HandleImportAsync(NomadApplication app, CliApiClient api, PathGuard guard,
        string? conversationId, string trimmed, string lang)
    {
        var arg = trimmed.Length > "/import".Length ? trimmed["/import".Length..].Trim() : "";
        var paths = SplitArguments(arg);
        if (paths.Count == 0)
        {
            // Локалізована підказка використання від сервера.
            var usage = await api.SendMessageAsync(conversationId, "/import");
            if (!string.IsNullOrEmpty(usage.Command?.Text)) Console.WriteLine(usage.Command!.Text);
            return;
        }

        var imported = 0;
        var duplicates = 0;
        var failed = 0;
        foreach (var path in paths)
        {
            try
            {
                var fullPath = guard.ResolveExistingFile(path, app.Config.Chat.MaxUploadBytes);
                var bytes = await File.ReadAllBytesAsync(fullPath);
                var result = await api.UploadAsync(Path.GetFileName(fullPath), bytes);
                if (result.Success && result.Document is not null)
                {
                    if (result.Duplicate)
                    {
                        duplicates++;
                        Console.WriteLine(ChatTexts.ImportDuplicate(result.Document, lang));
                    }
                    else
                    {
                        imported++;
                        Console.WriteLine(ChatTexts.ImportSuccess(result.Document, lang));
                    }
                }
                else
                {
                    failed++;
                    Console.WriteLine(result.Message);
                }
            }
            catch (NomadException ex)
            {
                failed++;
                CliRenderer.PrintError(ex.Error);
            }
            catch (IOException ex)
            {
                failed++;
                Console.WriteLine($"Не вдалося прочитати файл '{path}': {ex.Message}");
            }
        }

        if (paths.Count > 1)
            Console.WriteLine(ChatTexts.ImportBatchSummary(new BatchImportResult
            {
                Total = paths.Count, Imported = imported, Duplicates = duplicates, Failed = failed
            }, lang));
    }

    /// <summary>Розбір аргументів /import: шляхи через пробіл, лапки підтримуються для шляхів із пробілами.</summary>
    private static List<string> SplitArguments(string args)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        foreach (var ch in args)
        {
            if (quote is not null)
            {
                if (ch == quote) quote = null;
                else current.Append(ch);
                continue;
            }
            if (ch is '"' or '\'')
            {
                quote = ch;
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }

    private static async Task<SystemStatusResponse?> TryFetchStatusAsync(int port, string? token)
    {
        try
        {
            using var api = new CliApiClient($"http://127.0.0.1:{port}", token);
            return await api.GetStatusAsync();
        }
        catch
        {
            return null;
        }
    }

    private static int UnknownCommand(string command)
    {
        PrintUnknown(command);
        return ExitUsage;
    }

    private static void PrintUnknown(string command)
    {
        CliRenderer.PrintError(new NomadError
        {
            Code = NomadErrorCodes.CliUnknownCommand,
            Category = ErrorCategory.Cli,
            Message = $"Невідома команда: '{command}'. Команда не передана в системний shell. " +
                      "Доступні команди: chat, serve, status, info, help, exit (див. nomad help).",
            Severity = ErrorSeverity.Low,
            Recoverable = true,
            Context = new Dictionary<string, string> { ["command"] = command }
        });
    }

    /// <summary>Розбір аргументів командного рядка без звернення до shell.</summary>
    private sealed class ParsedArgs
    {
        public string Command { get; private set; } = "";
        public string? Root { get; private set; }
        public bool ShowHelp { get; private set; }

        public static ParsedArgs Parse(string[] args)
        {
            var result = new ParsedArgs();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i] ?? "";
                if (arg is "--help" or "-h" or "/?")
                {
                    result.ShowHelp = true;
                    continue;
                }

                if (arg == "--root")
                {
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                        throw InvalidArgument("Опція --root потребує шляху до кореня NOMAD.");
                    result.Root = args[++i];
                    continue;
                }

                if (arg.StartsWith("--root=", StringComparison.OrdinalIgnoreCase))
                {
                    var value = arg["--root=".Length..];
                    if (string.IsNullOrWhiteSpace(value))
                        throw InvalidArgument("Опція --root потребує шляху до кореня NOMAD.");
                    result.Root = value;
                    continue;
                }

                if (arg.StartsWith("-", StringComparison.Ordinal))
                    throw InvalidArgument($"Невідома опція: '{arg}'. Див. nomad help.");

                if (result.Command.Length == 0)
                {
                    result.Command = arg.Trim().ToLowerInvariant();
                    continue;
                }

                throw InvalidArgument($"Зайвий аргумент: '{arg}'. Див. nomad help.");
            }
            return result;
        }

        private static NomadException InvalidArgument(string message) =>
            NomadException.Create(
                NomadErrorCodes.CliInvalidArgument, ErrorCategory.Cli, message,
                ErrorSeverity.Low, true);
    }
}
