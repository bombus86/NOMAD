using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nomad.Chat.Translation;

/// <summary>
/// Детермінований легкий Language Detector для TRANSLATION ENGINE (ADVANCED-01D §5).
/// Працює без LLM і без моделей: характерні літери, словникові маркери, частотність слів,
/// нормалізація тексту. Розрізняє uk/ru/en, повертає "und" для неоднозначних/коротких/технічних
/// повідомлень, виявляє змішаний текст і не намагається визначати мову коду, JSON, XML, YAML,
/// команд PowerShell, шляхів, URL, IP-адрес і журналів виконання команд.
/// Це евристика, а не статистична ймовірність: Confidence — якісний рівень (LOW/MEDIUM/HIGH).
/// </summary>
public static class TranslationLanguageDetector
{
    public const string Undetermined = "und";

    private static readonly Regex TokenRegex = new(@"[\p{L}]+(?:['’][\p{L}]+)?", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FenceRegex = new(@"```[\s\S]*?```", RegexOptions.Compiled);
    private static readonly Regex InlineCodeRegex = new(@"`[^`\r\n]+`", RegexOptions.Compiled);
    private static readonly Regex UrlRegex = new(@"\b(?:https?://|www\.)[^\s<>""']+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex EmailRegex = new(@"\b[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled);
    private static readonly Regex WindowsPathRegex = new(@"(?:[A-Za-z]:\\|\\\\[A-Za-z0-9_.-]+\\)[^\s""'<>|]*", RegexOptions.Compiled);
    private static readonly Regex UnixPathRegex = new(@"(?<![\p{L}\d])/(?:[\w.-]+/)+[\w.-]+", RegexOptions.Compiled);
    private static readonly Regex IpRegex = new(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled);
    private static readonly Regex VersionRegex = new(@"\bv?\d+(?:\.\d+){1,3}(?:[-+][\w.-]+)?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CommandStartRegex = new(
        @"^(?:dotnet|git|npm|npx|node|python3?|pip3?|java|javac|docker|kubectl|helm|terraform|ansible|curl|wget|ping|ipconfig|ifconfig|tracert|traceroute|nslookup|netstat|tasklist|taskkill|sc|net|reg|regedit|diskpart|chkdsk|sfc|dism|powershell|pwsh|cmd|bash|sh|ls|dir|cd|copy|move|del|rm|mkdir|rmdir|cat|type|echo|set|export|ssh|scp|rsync|apt|apt-get|yum|dnf|pacman|winget|choco|scoop|msbuild|nuget|mvn|gradle|cargo|go|rustc|gcc|make|cmake|sqlite3|psql|mysql|mongosh)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PowerShellPromptRegex = new(@"^(?:PS\s*(?:[A-Za-z]:\\[^>]*)?>|PS\s+[A-Za-z]:\\|[A-Za-z]:\\[^>]*>)", RegexOptions.Compiled);
    private static readonly Regex CodeLineRegex = new(
        @"^\s*(?:def|class|function|func|fn|public|private|protected|internal|static|void|var|let|const|import|from|using|namespace|package|#include|SELECT|INSERT|UPDATE|DELETE\s+FROM|CREATE\s+TABLE|print|return|elif|else|except|raise|yield|async|await|switch|case|struct|enum|interface|record|module|try|catch|throw|foreach|while|for|if)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex LogLineRegex = new(
        @"^(?:\[?\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2})?|\[?(?:INFO|WARN|WARNING|ERROR|DEBUG|TRACE|FATAL)\]?[\s:\[]|\d{2}:\d{2}:\d{2}\s)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex YamlLineRegex = new(@"^\s*(?:-\s+)?[A-Za-z0-9_.-]+\s*:\s*(?:\S.*)?$", RegexOptions.Compiled);

    private static readonly HashSet<char> UkSpecificChars = new() { 'і', 'ї', 'є', 'ґ' };
    private static readonly HashSet<char> RuSpecificChars = new() { 'ы', 'э', 'ъ', 'ё' };

    private static readonly HashSet<string> UkMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "що", "це", "цей", "ця", "ці", "як", "яка", "який", "яке", "які", "та", "і", "й", "чи", "але", "або",
        "дякую", "привіт", "бувай", "прощавай", "будь", "ласка", "мій", "моя", "моє", "мої", "твій", "твоя", "твоє", "твої",
        "є", "немає", "дуже", "ще", "вже", "зараз", "тут", "також", "щоб", "якщо", "коли", "чому", "де", "хто", "скільки",
        "так", "добре", "гаразд", "згоден", "згодна", "допоможи", "допоможіть", "справи", "добрий", "доброго", "доброї",
        "вечір", "ранок", "день", "під", "над", "між", "через", "після", "перед", "без", "для", "про", "цей", "цю", "цього",
        "цьому", "цією", "якою", "яких", "якими", "перевір", "перевірте", "поясни", "поясніть", "покажи", "покажіть",
        "зроби", "зробіть", "напиши", "напишіть", "скажи", "скажіть", "дай", "дайте", "знайди", "знайдіть", "відкрий",
        "відкрийте", "створи", "створіть", "видали", "видаліть", "зміни", "змініть", "додай", "додайте", "працює",
        "працюють", "комп'ютер", "комп’ютер", "керуванням", "налаштування", "налаштувати", "переклад", "переклади",
        "перекладіть", "перекласти", "мова", "мовою", "користувач", "відповідай", "відповідати", "надалі", "перевагу",
        "файл", "файли", "система", "системи", "пам'ять", "пам’ять", "мережа", "мережі", "база", "даних", "операційна",
        "адміністратор", "виконати", "виконай", "каталог", "каталозі", "проєкт", "проєкту", "сервер", "сервера", "запит",
        "пошук", "знання", "знань", "документ", "документа", "безпека", "повідомлення", "відповідь", "відповіді",
        "можна", "потрібно", "треба", "має", "мають", "буде", "були", "був", "була", "тільки", "тому", "свій", "своя",
        "своє", "свої", "весь", "вся", "все", "всі", "один", "одна", "одне", "новий", "нова", "нове", "локальний",
        "локальна", "локальне", "українська", "українською", "українську", "російська", "російською", "англійська",
        "англійською", "текст", "тексту", "перекласти", "вміст", "результат", "помилка", "помилки", "запитання", "питання"
    };

    private static readonly HashSet<string> RuMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "что", "это", "этот", "эта", "эти", "как", "какая", "какой", "какое", "какие", "ты", "вы", "или", "но",
        "спасибо", "привет", "пока", "пожалуйста", "мой", "моя", "моё", "мои", "твой", "твоя", "твоё", "твои",
        "есть", "нет", "очень", "ещё", "уже", "сейчас", "тут", "также", "чтобы", "если", "когда", "почему", "где",
        "кто", "сколько", "добрый", "доброе", "вечер", "утро", "день", "меня", "мне", "тебя", "тебе", "его", "она",
        "они", "оно", "мы", "нас", "вас", "вам", "да", "хорошо", "ладно", "согласен", "согласна", "помоги", "помогите",
        "здравствуйте", "здравствуй", "дела", "умеешь", "можешь", "благодарю", "под", "над", "между", "через", "после",
        "перед", "без", "для", "про", "этого", "этому", "этой", "эту", "который", "которые", "которых", "проверь",
        "проверьте", "объясни", "объясните", "покажи", "покажите", "сделай", "сделайте", "напиши", "напишите", "скажи",
        "скажите", "дай", "дайте", "найди", "найдите", "открой", "откройте", "создай", "создайте", "удали", "удалите",
        "измени", "измените", "добавь", "добавьте", "работает", "работают", "компьютер", "управлением", "настройки",
        "настроить", "перевод", "переведи", "переведите", "перевести", "язык", "языком", "пользователь", "отвечай",
        "отвечать", "впредь", "предпочитаю", "предпочитает", "файл", "файлы", "система", "системы", "память", "сеть",
        "сети", "база", "данных", "операционная", "администратор", "выполнить", "выполни", "каталог", "каталоге",
        "проект", "проекта", "сервер", "сервера", "запрос", "поиск", "знания", "знаний", "документ", "документа",
        "безопасность", "сообщение", "сообщения", "ответ", "ответы", "можно", "нужно", "надо", "имеет", "имеют",
        "будет", "были", "был", "была", "только", "поэтому", "свой", "своя", "своё", "свои", "весь", "вся", "всё",
        "все", "один", "одна", "одно", "новый", "новая", "новое", "локальный", "локальная", "локальное", "украинский",
        "русский", "английский", "текст", "текста", "содержимое", "результат", "ошибка", "ошибки", "вопрос", "вопросы"
    };

    private static readonly HashSet<string> EnStop = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "is", "are", "was", "were", "be", "been", "being", "am", "this", "that", "these", "those",
        "and", "or", "but", "not", "no", "yes", "with", "for", "from", "to", "of", "in", "on", "at", "by", "as",
        "it", "its", "you", "your", "we", "our", "they", "their", "he", "she", "his", "her", "i", "me", "my",
        "have", "has", "had", "do", "does", "did", "can", "could", "will", "would", "should", "may", "might", "must",
        "please", "thank", "thanks", "hello", "hi", "hey", "good", "morning", "evening", "day", "what", "how", "why",
        "where", "when", "who", "which", "translate", "run", "open", "close", "show", "tell", "explain", "check",
        "view", "create", "delete", "change", "add", "remove", "find", "search", "help", "write", "read", "use",
        "using", "make", "set", "get", "start", "stop", "works", "working", "running", "need", "want", "like", "know",
        "think", "see", "look", "give", "take", "install", "update", "please", "into", "about", "after", "before",
        "between", "under", "over", "again", "then", "than", "also", "only", "very", "just", "now", "here", "there",
        "computer", "computers", "settings", "setting", "message", "messages", "text", "language", "languages"
    };

    /// <summary>Одне латинське слово або акронім, який не дає права впевнено визначити мову.</summary>
    private static readonly HashSet<string> AmbiguousSingleLatin = new(StringComparer.OrdinalIgnoreCase)
    {
        "ok", "okay", "cpu", "gpu", "ram", "ssd", "hdd", "api", "json", "xml", "yaml", "yml", "http", "https", "url",
        "uri", "ip", "dns", "tcp", "udp", "tls", "ssl", "ssh", "vpn", "test", "tests", "testing", "python", "nomad",
        "windows", "linux", "macos", "ubuntu", "android", "server", "client", "file", "files", "code", "app", "web",
        "ai", "llm", "sql", "git", "docker", "cli", "dotnet", "powershell", "bash", "cmd", "config", "settings",
        "status", "memory", "network", "database", "system", "operating", "group", "policy", "microsoft", "google",
        "apple", "intel", "amd", "nvidia", "router", "switch", "port", "host", "localhost", "admin", "root", "user",
        "users", "error", "warning", "info", "debug", "true", "false", "null", "none", "name", "value", "data",
        "text", "word", "log", "logs", "build", "run", "start", "stop", "help", "readme", "todo", "fix", "bug"
    };

    private static readonly HashSet<string> TechnicalLatin = new(StringComparer.OrdinalIgnoreCase)
    {
        "windows", "server", "group", "policy", "active", "directory", "python", "nomad", "cpu", "gpu", "ram", "ssd",
        "hdd", "api", "json", "xml", "yaml", "yml", "http", "https", "url", "uri", "dns", "tcp", "udp", "tls", "ssl",
        "ssh", "vpn", "linux", "ubuntu", "macos", "android", "docker", "kubernetes", "kubectl", "git", "github",
        "gitlab", "sql", "mysql", "postgres", "postgresql", "sqlite", "redis", "nginx", "apache", "iis", "powershell",
        "bash", "cmd", "dotnet", "java", "javascript", "typescript", "react", "node", "npm", "pip", "llm", "ai", "gpt",
        "openai", "microsoft", "google", "apple", "intel", "amd", "nvidia", "llama", "gguf", "embedding", "embeddings",
        "tls", "smtp", "imap", "pop3", "ftp", "sftp", "html", "css", "php", "ruby", "rust", "golang", "swift", "kotlin",
        "wmi", "bios", "uefi", "raid", "sata", "nvme", "usb", "hdmi", "rdp", "smb", "ldap", "kerberos", "cli", "sdk",
        "runtime", "config", "jsonrpc", "rest", "grpc", "oauth", "jwt", "sha", "sha256", "md5", "utf", "unicode",
        "powerShell", "server", "client", "localhost", "loopback", "sqlite3", "mariadb", "oracle", "mongodb"
    };

    public static LanguageDetectionResult Detect(string? text)
    {
        var raw = text ?? "";
        if (string.IsNullOrWhiteSpace(raw))
            return LanguageDetectionResult.Undetermined("empty", ambiguous: false);

        var trimmed = raw.Trim();

        if (LooksLikeStructuredCode(trimmed))
            return LanguageDetectionResult.Undetermined("code_like", codeLike: true, ambiguous: false);

        // Прибираємо технічні фрагменти, щоб вони не впливали на природну мову.
        var cleaned = FenceRegex.Replace(trimmed, " ");
        cleaned = InlineCodeRegex.Replace(cleaned, " ");
        cleaned = UrlRegex.Replace(cleaned, " ");
        cleaned = EmailRegex.Replace(cleaned, " ");
        cleaned = WindowsPathRegex.Replace(cleaned, " ");
        cleaned = UnixPathRegex.Replace(cleaned, " ");
        cleaned = IpRegex.Replace(cleaned, " ");
        cleaned = VersionRegex.Replace(cleaned, " ");

        double uk = 0, ru = 0, en = 0;
        int cyrWords = 0, enNatural = 0, latinTech = 0, latinTokens = 0, stopHits = 0;
        int totalTokens = 0;
        bool ukSpecific = false, ruSpecific = false;

        foreach (Match m in TokenRegex.Matches(cleaned))
        {
            var token = m.Value;
            bool hasCyr = false, hasLat = false;
            foreach (var c in token)
            {
                if (c is >= 'а' and <= 'я' or 'ё' or 'і' or 'ї' or 'є' or 'ґ' or >= 'А' and <= 'Я' or 'Ё' or 'І' or 'Ї' or 'Є' or 'Ґ')
                    hasCyr = true;
                else if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
                    hasLat = true;
            }

            if (hasCyr && !hasLat)
            {
                totalTokens++;
                cyrWords++;
                var lower = token.ToLowerInvariant();
                var hasUkChar = false;
                var hasRuChar = false;
                foreach (var c in lower)
                {
                    if (UkSpecificChars.Contains(c)) { hasUkChar = true; ukSpecific = true; }
                    if (RuSpecificChars.Contains(c)) { hasRuChar = true; ruSpecific = true; }
                }

                var ukMarker = UkMarkers.Contains(lower);
                var ruMarker = RuMarkers.Contains(lower);
                var hasApostrophe = lower.Contains('\'') || lower.Contains('’');

                if (hasUkChar) uk += 3.0;
                if (hasRuChar) ru += 3.0;
                if (hasApostrophe && !hasRuChar) uk += 0.8;
                if (ukMarker) uk += 2.5;
                if (ruMarker) ru += 2.5;
                if (!hasUkChar && !hasRuChar && !ukMarker && !ruMarker)
                {
                    // Спільна кирилиця без виразних ознак: нейтральний внесок в обидві мови.
                    uk += 0.6;
                    ru += 0.6;
                }
                else if (hasUkChar && hasRuChar)
                {
                    uk += 0.5;
                    ru += 0.5;
                }
                else if (ukMarker && !hasUkChar) uk += 0.5;
                else if (ruMarker && !hasRuChar) ru += 0.5;
                continue;
            }

            if (hasLat && !hasCyr)
            {
                totalTokens++;
                latinTokens++;
                var lower = token.ToLowerInvariant();
                var isAcronym = token.Length <= 6 && token.All(c => !char.IsLetter(c) || char.IsUpper(c));
                var hasDigit = token.Any(char.IsDigit);
                var technical = TechnicalLatin.Contains(lower) || hasDigit || isAcronym ||
                                (token.Length <= 2 && !EnStop.Contains(lower)) ||
                                token.Contains('_') || token.Contains('.') || token.Contains('-');

                if (technical && !EnStop.Contains(lower))
                {
                    latinTech++;
                    continue;
                }

                enNatural++;
                en += token.Length >= 3 ? 1.2 : 0.6;
                if (EnStop.Contains(lower))
                {
                    stopHits++;
                    en += 1.3;
                }
                continue;
            }

            // Змішане слово (латиниця + кирилиця): невелика вага обом.
            if (hasCyr) { cyrWords++; uk += 0.4; ru += 0.4; }
            if (hasLat) { enNatural++; en += 0.4; }
        }

        if (cyrWords == 0 && enNatural == 0)
        {
            if (latinTech > 0)
                return LanguageDetectionResult.Undetermined("technical_only", alternatives: new[] { ChatLanguages.English });
            return LanguageDetectionResult.Undetermined("no_letters", ambiguous: false);
        }

        // Лише латиниця.
        if (cyrWords == 0)
        {
            if (enNatural == 0)
                return LanguageDetectionResult.Undetermined("technical_only", alternatives: new[] { ChatLanguages.English });

            if (totalTokens == 1)
            {
                var only = TokenRegex.Match(cleaned).Value.ToLowerInvariant();
                if (AmbiguousSingleLatin.Contains(only) || latinTokens > 0 && !EnStop.Contains(only))
                    return LanguageDetectionResult.Undetermined("ambiguous_single_token", alternatives: new[] { ChatLanguages.English });
                // Одне поширене англійське слово (hello/thanks/please) — LOW, неоднозначно.
                return new LanguageDetectionResult
                {
                    Language = ChatLanguages.English,
                    Confidence = DetectionConfidence.Low,
                    Ambiguous = true,
                    Mixed = false,
                    Reason = "single_word",
                    Alternatives = Array.Empty<string>(),
                    Score = Math.Round(en, 2)
                };
            }

            var confidence = enNatural >= 3 && stopHits >= 2
                ? DetectionConfidence.High
                : enNatural >= 2 || stopHits >= 1 ? DetectionConfidence.Medium : DetectionConfidence.Low;
            return new LanguageDetectionResult
            {
                Language = ChatLanguages.English,
                Confidence = confidence,
                Ambiguous = confidence == DetectionConfidence.Low,
                Mixed = latinTech > 0,
                Reason = latinTech > 0 ? "latin_with_technical_terms" : "latin",
                Alternatives = Array.Empty<string>(),
                Score = Math.Round(en, 2)
            };
        }

        // Лише кирилиця (можливо, з технічною латиницею, яка не є природною мовою).
        if (enNatural == 0)
        {
            if (Math.Abs(uk - ru) < 0.01)
            {
                return new LanguageDetectionResult
                {
                    Language = Undetermined,
                    Confidence = DetectionConfidence.Low,
                    Ambiguous = true,
                    Mixed = latinTech > 0,
                    Reason = "ambiguous_cyrillic",
                    Alternatives = new[] { ChatLanguages.Ukrainian, ChatLanguages.Russian },
                    Score = Math.Round(Math.Max(uk, ru), 2)
                };
            }

            var isUk = uk > ru;
            var best = Math.Max(uk, ru);
            var other = Math.Min(uk, ru);
            var margin = best - other;
            var ratio = best / (best + other);

            DetectionConfidence conf;
            if (margin >= 3.0 && ratio >= 0.72 && (cyrWords >= 2 || (isUk ? ukSpecific : ruSpecific)))
                conf = DetectionConfidence.High;
            else if (margin >= 1.5 && ratio >= 0.62)
                conf = DetectionConfidence.Medium;
            else
                conf = DetectionConfidence.Low;

            var ambiguous = conf == DetectionConfidence.Low || ratio < 0.62;
            var alternatives = new List<string>();
            if (ambiguous || other > 0.5) alternatives.Add(isUk ? ChatLanguages.Russian : ChatLanguages.Ukrainian);

            return new LanguageDetectionResult
            {
                Language = isUk ? ChatLanguages.Ukrainian : ChatLanguages.Russian,
                Confidence = conf,
                Ambiguous = ambiguous,
                Mixed = latinTech > 0,
                Reason = ambiguous ? "cyrillic_close_scores" : (latinTech > 0 ? "cyrillic_with_technical_terms" : "cyrillic"),
                Alternatives = alternatives,
                Score = Math.Round(best, 2)
            };
        }

        // Змішаний текст: природна кирилиця + природна латиниця.
        {
            var cyrBest = Math.Max(uk, ru);
            var cyrLang = uk >= ru ? ChatLanguages.Ukrainian : ChatLanguages.Russian;
            var altCyr = cyrLang == ChatLanguages.Ukrainian ? ChatLanguages.Russian : ChatLanguages.Ukrainian;
            if (cyrBest >= en * 1.25)
            {
                var conf = cyrBest >= en * 1.6 && cyrWords >= 2 ? DetectionConfidence.Medium : DetectionConfidence.Low;
                var alternatives = new List<string> { ChatLanguages.English };
                if (cyrBest - Math.Min(uk, ru) < 2.0) alternatives.Add(altCyr);
                return new LanguageDetectionResult
                {
                    Language = cyrLang,
                    Confidence = conf,
                    Ambiguous = conf == DetectionConfidence.Low,
                    Mixed = true,
                    Reason = "mixed_dominant_cyrillic",
                    Alternatives = alternatives,
                    Score = Math.Round(cyrBest, 2)
                };
            }

            if (en >= cyrBest * 1.25)
            {
                var conf = enNatural >= 2 && stopHits >= 1 ? DetectionConfidence.Medium : DetectionConfidence.Low;
                return new LanguageDetectionResult
                {
                    Language = ChatLanguages.English,
                    Confidence = conf,
                    Ambiguous = conf == DetectionConfidence.Low,
                    Mixed = true,
                    Reason = "mixed_dominant_latin",
                    Alternatives = new[] { cyrLang },
                    Score = Math.Round(en, 2)
                };
            }

            var dominant = en >= cyrBest ? ChatLanguages.English : cyrLang;
            var alt = dominant == ChatLanguages.English ? cyrLang : ChatLanguages.English;
            return new LanguageDetectionResult
            {
                Language = dominant,
                Confidence = DetectionConfidence.Low,
                Ambiguous = true,
                Mixed = true,
                Reason = "mixed_close_scores",
                Alternatives = new[] { alt },
                Score = Math.Round(Math.Max(en, cyrBest), 2)
            };
        }
    }

    /// <summary>
    /// Перевіряє, чи текст є кодом/структурованими даними/командами/шляхом/URL/IP/журналом,
    /// для яких визначення природної мови не виконується (§5.5).
    /// </summary>
    private static bool LooksLikeStructuredCode(string trimmed)
    {
        var lines = trimmed.Replace("\r\n", "\n").Split('\n');
        var nonEmpty = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();

        // JSON-об'єкт або масив.
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            try
            {
                using var _ = JsonDocument.Parse(trimmed);
                return true;
            }
            catch (JsonException) { }
        }

        // XML / HTML.
        if (trimmed.StartsWith('<') && Regex.IsMatch(trimmed, @"^<(?:[A-Za-z!?/]|!--)[\s\S]*>$"))
            return true;

        // PowerShell / cmd prompt.
        if (PowerShellPromptRegex.IsMatch(trimmed)) return true;

        // YAML: кілька рядків ключ: значення без звичайних речень.
        if (nonEmpty.Length >= 2)
        {
            var yaml = nonEmpty.Count(l => YamlLineRegex.IsMatch(l));
            var hasSentencePunct = Regex.IsMatch(trimmed, @"[.!?]\s+[A-ZА-ЯІЇЄҐ]");
            if (yaml >= Math.Max(2, (int)Math.Ceiling(nonEmpty.Length * 0.7)) && !hasSentencePunct)
                return true;
        }

        // Журнали виконання команд.
        if (nonEmpty.Length >= 1)
        {
            var logLines = nonEmpty.Count(l => LogLineRegex.IsMatch(l));
            if (logLines >= Math.Max(1, (int)Math.Ceiling(nonEmpty.Length * 0.6)) && logLines == nonEmpty.Length)
                return true;
        }

        // Рядки коду.
        if (nonEmpty.Length >= 1)
        {
            var codeLines = nonEmpty.Count(l =>
                CodeLineRegex.IsMatch(l) ||
                l.TrimEnd().EndsWith(';') ||
                l.Contains("=>") || l.Contains("::") ||
                Regex.IsMatch(l, @"^\s*[{}()\[\]]+\s*$"));
            if (codeLines >= Math.Max(1, (int)Math.Ceiling(nonEmpty.Length * 0.6)))
            {
                // Просте речення з двокрапкою не має вважатися кодом: потрібні ознаки синтаксису.
                if (codeLines > 0 && (trimmed.Contains('{') || trimmed.Contains('}') || trimmed.Contains(';') ||
                                      trimmed.Contains("=>") || trimmed.Contains("::") || trimmed.Contains("()")))
                    return true;
            }
        }

        // Одна команда без природного речення.
        if (nonEmpty.Length == 1 && CommandStartRegex.IsMatch(trimmed))
        {
            // «dotnet build», «ipconfig /all», «git status» — команда; «Python is ...» не починається з малої.
            if (!Regex.IsMatch(trimmed, @"[.!?]$") && !Regex.IsMatch(trimmed, @"\b(?:is|are|the|to|in|on|for|with|and|or|that|this)\b", RegexOptions.IgnoreCase))
                return true;
        }

        // Лише URL / шлях / IP / MAC / e-mail / версія / технічний ідентифікатор.
        var tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 0 && tokens.Length <= 4)
        {
            var technical = tokens.Count(t =>
                UrlRegex.IsMatch(t) || EmailRegex.IsMatch(t) || WindowsPathRegex.IsMatch(t) ||
                UnixPathRegex.IsMatch(t) || IpRegex.IsMatch(t) || VersionRegex.IsMatch(t) ||
                Regex.IsMatch(t, @"^(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$"));
            if (technical == tokens.Length) return true;
        }

        // Багаторядковий вивід команд із відступами/таблицями без природних речень.
        if (nonEmpty.Length >= 2)
        {
            var withIndentOrSymbols = nonEmpty.Count(l =>
                l.StartsWith("  ") || l.StartsWith("\t") || l.Contains('|') || l.Contains('=') ||
                Regex.IsMatch(l, @"^[A-Za-z_][\w.-]*\s*[:=]\s*\S+$"));
            var letters = trimmed.Count(char.IsLetter);
            var punctuation = trimmed.Count(c => c is '{' or '}' or ';' or '=' or '(' or ')' or '[' or ']' or '<' or '>' or '|' or '\\' or '/');
            if (withIndentOrSymbols >= Math.Ceiling(nonEmpty.Length * 0.7) && punctuation > letters * 0.25)
                return true;
        }

        return false;
    }
}
