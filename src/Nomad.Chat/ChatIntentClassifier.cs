using System.Text;
using System.Text.RegularExpressions;

namespace Nomad.Chat;

/// <summary>Коди локальних (детермінованих) намірів NOMAD CHAT. Використовуються як meta.intent.</summary>
public static class ChatIntentKinds
{
    public const string None = "";
    public const string Greeting = "greeting";
    public const string Identity = "identity";
    public const string Capabilities = "capabilities";
    public const string Help = "help";
    public const string HelpOffer = "help_offer";
    public const string Thanks = "thanks";
    public const string Farewell = "farewell";
    public const string Apology = "apology";
    public const string Confirm = "confirm";
    public const string Negate = "negate";
    public const string Repeat = "repeat";
    public const string Version = "version";
    public const string Model = "model";
    public const string Status = "status";
    public const string Arithmetic = "arithmetic";
    public const string Time = "time";
    public const string MemoryRefusal = "memory_refusal";
    public const string MemoryRecall = "memory_recall";
    public const string Clarify = "clarify";
}

/// <summary>Результат єдиної класифікації наміру повідомлення (без LLM, без мережі, без стану системи).</summary>
public sealed record ChatIntentResult(string Kind, bool Greeted, string Normalized, string[] Words)
{
    /// <summary>true — повідомлення має локальний детермінований намір і не потребує LLM.</summary>
    public bool IsLocal => Kind.Length > 0;

    public static ChatIntentResult None(string normalized, string[] words) =>
        new(ChatIntentKinds.None, false, normalized, words);
}

/// <summary>
/// Єдиний класифікатор намірів NOMAD CHAT (Intent Router базового механізму / Fast Response Engine).
/// Одна точка прийняття рішення: чи повідомлення належить до локального детермінованого наміру
/// (відповідь без LLM) і який саме обробник має відповідати. Використовується і для рішення
/// «LLM не потрібна», і для формування базової відповіді — правила не дублюються в різних місцях.
///
/// Повідомлення розбивається на складові (речення). Привітання + запит про ідентичність
/// («Привіт! Ти хто?») дають намір identity з ознакою Greeted. Якщо в повідомленні є змістова
/// складова без локального наміру («Привіт! Розкажи цікавий факт про космос»), локальний намір
/// не спрацьовує — запит іде далі (база знань / LLM / чесна відповідь «не знаю»).
///
/// Пріоритет обробників (від вищого до нижчого):
/// memory_refusal → identity → capabilities → help → help_offer → greeting → negate → thanks →
/// farewell → apology → confirm → repeat → version → model → status → arithmetic → time →
/// memory_recall → clarify. Команди («/…») обробляються до класифікатора (Command Handler).
/// </summary>
public static class ChatIntentClassifier
{
    // ==================== нормалізація та розбиття ====================

    /// <summary>Нижній регістр, розділові знаки → пробіли, апострофи уніфіковано; порожні токени прибрано.</summary>
    public static string NormalizePhrase(string? text)
    {
        var lower = (text ?? "").Trim().ToLowerInvariant();
        var sb = new StringBuilder(lower.Length);
        var pendingSpace = false;
        foreach (var ch in lower)
        {
            if (char.IsLetterOrDigit(ch) || ch is '\'' or '’')
            {
                if (pendingSpace && sb.Length > 0) sb.Append(' ');
                pendingSpace = false;
                sb.Append(ch == '’' ? '\'' : ch);
            }
            else
            {
                pendingSpace = true;
            }
        }
        return sb.ToString();
    }

    private static string[] SplitWords(string normalized) =>
        normalized.Length == 0 ? Array.Empty<string>() : normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Розбиває повідомлення на складові за розділовими знаками кінця речення.</summary>
    private static List<string> SplitClauses(string text)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            if (ch is '.' or '!' or '?' or ';' or '…' or '\n' or '\r' or ':')
            {
                if (sb.Length > 0)
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                }
            }
            else
            {
                sb.Append(ch);
            }
        }
        if (sb.Length > 0) result.Add(sb.ToString());
        if (result.Count == 0) result.Add(text);
        return result;
    }

    // ==================== публічна класифікація ====================

    /// <summary>
    /// Класифікує повідомлення користувача. Повертає Kind == "" (None), якщо це не локальний
    /// детермінований намір (звичайне запитання → база знань / LLM / fallback).
    /// </summary>
    public static ChatIntentResult Classify(string? text)
    {
        var raw = (text ?? "").Trim();
        var normalized = NormalizePhrase(raw);
        var words = SplitWords(normalized);
        if (raw.Length == 0) return ChatIntentResult.None(normalized, words);

        var clauses = SplitClauses(raw);
        if (clauses.Count == 1)
        {
            var single = ClassifyClause(clauses[0], allowArithmetic: true);
            if (single.Length > 0)
                return single == ChatIntentKinds.Greeting
                    ? new ChatIntentResult(ChatIntentKinds.Greeting, true, normalized, words)
                    : new ChatIntentResult(single, false, normalized, words);
            var (kind, greeted) = ClassifyWithGreetingPrefix(clauses[0], allowArithmetic: true);
            if (kind.Length > 0) return new ChatIntentResult(kind, greeted, normalized, words);
            return ChatIntentResult.None(normalized, words);
        }

        var anyGreeting = false;
        string? primary = null;
        foreach (var clause in clauses)
        {
            var kind = ClassifyClause(clause, allowArithmetic: false);
            var clauseGreeted = false;
            if (kind.Length == 0)
                (kind, clauseGreeted) = ClassifyWithGreetingPrefix(clause, allowArithmetic: false);
            if (kind.Length == 0)
            {
                // Складова без локального наміру: лише звертання/ввічливі слова ігноруємо,
                // будь-який змістовий текст означає, що повідомлення не є суто локальним.
                if (IsBenignClause(clause)) continue;
                return ChatIntentResult.None(normalized, words);
            }
            if (kind == ChatIntentKinds.Greeting)
            {
                anyGreeting = true;
                continue;
            }
            if (clauseGreeted) anyGreeting = true;
            primary = Combine(primary, kind);
        }
        if (primary is null)
            return anyGreeting
                ? new ChatIntentResult(ChatIntentKinds.Greeting, true, normalized, words)
                : ChatIntentResult.None(normalized, words);
        return new ChatIntentResult(primary, anyGreeting, normalized, words);
    }

    // ==================== класифікація однієї складової ====================

    private static string ClassifyClause(string clause, bool allowArithmetic)
    {
        var raw = clause.Trim();
        if (raw.Length == 0) return ChatIntentKinds.None;
        var norm = NormalizePhrase(raw);
        if (norm.Length == 0) return ChatIntentKinds.None;
        var words = SplitWords(norm);

        if (MemoryRefusalRegex.IsMatch(raw)) return ChatIntentKinds.MemoryRefusal;
        if (IdentityRegex.IsMatch(norm)) return ChatIntentKinds.Identity;
        if (CapabilitiesRegex.IsMatch(norm)) return ChatIntentKinds.Capabilities;
        if (IsHelpPhrase(norm)) return ChatIntentKinds.Help;
        if (HelpOfferRegex.IsMatch(norm)) return ChatIntentKinds.HelpOffer;
        if (IsGreeting(raw, norm, words)) return ChatIntentKinds.Greeting;
        if (IsNegate(norm, words)) return ChatIntentKinds.Negate;
        if (IsThanks(raw, norm, words)) return ChatIntentKinds.Thanks;
        if (IsFarewell(norm, words)) return ChatIntentKinds.Farewell;
        if (IsApology(raw, norm, words)) return ChatIntentKinds.Apology;
        if (IsConfirm(norm, words)) return ChatIntentKinds.Confirm;
        if (IsRepeatIntent(norm, words)) return ChatIntentKinds.Repeat;
        if (VersionIntentRegex.IsMatch(norm)) return ChatIntentKinds.Version;
        if (ModelIntentRegex.IsMatch(norm)) return ChatIntentKinds.Model;
        if (IsStatusIntent(norm)) return ChatIntentKinds.Status;
        if (allowArithmetic && SafeArithmetic.TryParseQuery(raw, out _)) return ChatIntentKinds.Arithmetic;
        if (TimeIntentRegex.IsMatch(norm)) return ChatIntentKinds.Time;
        if (MemoryRecallRegex.IsMatch(raw)) return ChatIntentKinds.MemoryRecall;
        if (IsClarify(norm)) return ChatIntentKinds.Clarify;
        return ChatIntentKinds.None;
    }

    /// <summary>
    /// «Привіт ти хто» без розділового знака: відокремлює провідне привітання й класифікує залишок.
    /// Повертає (намір, чи було привітання). Якщо залишок не є локальним наміром — None.
    /// </summary>
    private static (string Kind, bool Greeted) ClassifyWithGreetingPrefix(string clause, bool allowArithmetic)
    {
        var norm = NormalizePhrase(clause);
        foreach (var opener in GreetingOpeners)
        {
            if (norm.Length <= opener.Length || !norm.StartsWith(opener, StringComparison.Ordinal)) continue;
            if (norm[opener.Length] != ' ') continue;
            var rest = norm[(opener.Length + 1)..];
            if (rest.Length == 0) return (ChatIntentKinds.Greeting, true);
            var restKind = ClassifyClause(rest, allowArithmetic);
            if (restKind == ChatIntentKinds.Greeting) return (ChatIntentKinds.Greeting, true);
            if (restKind.Length > 0) return (restKind, true);
            if (IsBenignClause(rest)) return (ChatIntentKinds.Greeting, true);
            return (ChatIntentKinds.None, false);
        }
        return (ChatIntentKinds.None, false);
    }

    private static bool IsBenignClause(string clause)
    {
        var norm = NormalizePhrase(clause);
        if (norm.Length == 0) return true;
        foreach (var word in SplitWords(norm))
            if (!BenignClauseWords.Contains(word)) return false;
        return true;
    }

    /// <summary>Пріоритет обробників, коли в одному повідомленні кілька локальних намірів.</summary>
    private static string Combine(string? current, string next)
    {
        if (current is null) return next;
        if (current == next) return current;
        return Priority(next) < Priority(current) ? next : current;
    }

    private static int Priority(string kind) => kind switch
    {
        ChatIntentKinds.MemoryRefusal => 1,
        ChatIntentKinds.Capabilities => 2,
        ChatIntentKinds.Identity => 3,
        ChatIntentKinds.Help => 4,
        ChatIntentKinds.HelpOffer => 5,
        ChatIntentKinds.Apology => 6,
        ChatIntentKinds.Repeat => 7,
        ChatIntentKinds.Version => 8,
        ChatIntentKinds.Model => 9,
        ChatIntentKinds.Status => 10,
        ChatIntentKinds.Time => 11,
        ChatIntentKinds.MemoryRecall => 12,
        ChatIntentKinds.Negate => 13,
        ChatIntentKinds.Thanks => 14,
        ChatIntentKinds.Confirm => 15,
        ChatIntentKinds.Farewell => 16,
        ChatIntentKinds.Clarify => 17,
        ChatIntentKinds.Arithmetic => 18,
        ChatIntentKinds.Greeting => 19,
        _ => 99
    };

    // ==================== таблиці слів і фраз (uk / ru / en) ====================

    private static readonly HashSet<string> BenignClauseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "друже", "друг", "друзі", "друзья", "народ", "хлопці", "nomad", "номад", "friend", "buddy",
        "there", "everyone", "всім", "всем", "будь", "ласка", "please", "пожалуйста", "коротко",
        "коротше", "стисло", "дуже", "щиро"
    };

    private static readonly string[] GreetingOpeners =
    {
        "доброго времени суток", "доброго здоров'я", "доброго ранку", "доброго вечора", "доброго дня",
        "доброї ночі", "добрий вечір", "добрий день", "доброе утро", "добрый вечер", "добрый день",
        "good afternoon", "good evening", "good morning", "good day", "добридень", "здравствуйте",
        "здрастуйте", "здравствуй", "здрастуй", "привітик", "приветик", "greetings", "привіт",
        "вітаю", "привет", "салют", "hello", "хелло", "hey", "hi", "хай"
    };

    private static readonly HashSet<string> GreetingWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "привіт", "привітик", "вітаю", "вітання", "добрий", "доброго", "доброї", "доброе", "добрым",
        "добрый", "добридень", "здрастуй", "здрастуйте", "здравствуй", "здравствуйте", "хай", "привет",
        "приветик", "hello", "hi", "hey", "good", "greetings", "салют", "хелло"
    };

    private static readonly HashSet<string> GreetingFillers = new(StringComparer.OrdinalIgnoreCase)
    {
        "день", "дня", "ранок", "ранку", "утро", "утра", "вечір", "вечора", "вечер", "ночі", "всім", "всем",
        "тобі", "тебе", "тебя", "nomad", "номад", "як", "как", "справи", "дела", "життя", "воно", "there",
        "everyone", "morning", "afternoon", "evening", "day", "friend", "друже", "друг", "друзі", "друзья",
        "хлопці", "народ", "ласка", "будь", "please", "пожалуйста", "nice", "to", "see", "you", "радий",
        "рада", "видеть", "бачити", "ты", "ти", "у", "тебя", "тебе", "тобі", "знову", "снова", "і", "и",
        "and", "дуже", "щиро", "good", "welcome", "back", "здоров'я", "здоровья"
    };

    private static readonly HashSet<string> GreetingPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "як справи", "як ти", "як життя", "як воно", "як діла", "как дела", "как ты", "как жизнь",
        "how are you", "how are you doing", "how's it going", "how is it going", "what's up", "whats up",
        "добрий день", "доброго дня", "доброго ранку", "доброго вечора", "доброї ночі", "добрий вечір",
        "добридень", "доброго здоров'я", "доброго времени суток", "доброе утро", "добрый день",
        "добрый вечер", "good morning", "good afternoon", "good evening", "good day", "morning",
        "nice to meet you", "приємно познайомитися", "приятно познакомиться", "рад приветствовать"
    };

    private static readonly HashSet<string> ThanksWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "дякую", "дякуємо", "спасибі", "спасибічки", "вдячний", "вдячна", "спасибо", "благодарю",
        "thanks", "thank", "thx", "сенк", "сенкс", "дякс"
    };

    private static readonly HashSet<string> ThanksFillers = new(StringComparer.OrdinalIgnoreCase)
    {
        "велике", "велика", "вам", "тобі", "тебе", "за", "відповідь", "допомогу", "увагу", "a", "lot", "so",
        "much", "very", "big", "большое", "огромное", "ответ", "помощь", "внимание", "you", "nomad", "номад",
        "друзі", "друг", "друже", "ще", "еще", "раз", "дуже", "щиро", "сердечно", "это", "це", "все", "всё",
        "that", "for", "the", "help", "info", "інформацію", "информацию", "роботу", "работу", "час", "thanks",
        "thank", "дякую", "дякуємо", "спасибі", "спасибо", "благодарю", "вдячний", "вдячна"
    };

    private static readonly HashSet<string> FarewellPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "бувай", "бувайте", "бувай здоров", "бувайте здорові", "до побачення", "прощавай", "прощавайте",
        "на все добре", "побачимось", "побачимося", "до зустрічі", "до скорої зустрічі", "щасти", "щасливо",
        "до зв'язку", "пока", "пока пока", "до свидания", "прощай", "прощайте", "до встречи",
        "всего доброго", "всего хорошего", "увидимся", "счастливо", "до связи", "bye", "bye bye",
        "bye-bye", "goodbye", "good bye", "see you", "see ya", "see you later", "see you soon", "farewell",
        "take care", "cya", "have a nice day", "have a good day", "гарного дня", "хорошего дня",
        "на добраніч", "добраніч", "спокойной ночи", "good night", "goodnight"
    };

    private static readonly HashSet<string> StrongFarewellWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "бувай", "бувайте", "прощавай", "прощавайте", "пока", "прощай", "goodbye", "bye", "farewell",
        "cya", "побачимось", "побачимося"
    };

    private static readonly HashSet<string> FarewellFillers = new(StringComparer.OrdinalIgnoreCase)
    {
        "nomad", "номад", "друже", "друг", "друзі", "друзья", "хлопці", "народ", "there", "everyone",
        "всім", "всем", "і", "и", "and", "тобі", "вам", "ще", "раз", "soon", "later", "night", "здоров",
        "здорові", "здоровья"
    };

    private static readonly HashSet<string> ApologyPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "прошу вибачення", "прошу прощения", "приношу вибачення", "приношу извинения", "i'm sorry",
        "i am sorry", "my apologies", "sorry about that", "перепрошую", "даруйте"
    };

    private static readonly HashSet<string> ApologyWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "вибач", "вибачте", "вибачаюсь", "вибачайте", "пробач", "пробачте", "сорі", "сорян", "извини",
        "извините", "прости", "простите", "sorry", "apologies", "apologize", "pardon"
    };

    private static readonly HashSet<string> ApologyFillers = new(StringComparer.OrdinalIgnoreCase)
    {
        "мене", "за", "це", "это", "that", "it", "i'm", "i", "am", "my", "bad", "дуже", "щиро", "велике",
        "приношу", "прошу", "вибачення", "извинения", "please", "будь", "ласка", "пожалуйста", "sorry",
        "тебе", "тебя", "вас", "nomad", "номад", "вибач", "вибачте"
    };

    private static readonly HashSet<string> ConfirmPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "так", "ага", "угу", "ок", "окей", "оке", "добре", "гаразд", "згоден", "згодна", "звісно", "звичайно",
        "правильно", "точно", "вірно", "да", "хорошо", "ладно", "согласен", "согласна", "верно", "конечно",
        "yes", "yeah", "yep", "yup", "ok", "okay", "sure", "right", "correct", "exactly", "agreed", "true",
        "of course", "sure thing", "так добре", "так звісно", "так точно", "ок добре", "окей добре",
        "гаразд добре", "звісно добре", "да хорошо", "да ладно", "ну да", "ну хорошо", "ну добре",
        "так будь ласка", "так давай", "давай", "добре давай"
    };

    private static readonly HashSet<string> ConfirmWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "так", "ага", "угу", "ок", "окей", "оке", "добре", "гаразд", "згоден", "згодна", "звісно", "звичайно",
        "правильно", "точно", "вірно", "да", "хорошо", "ладно", "согласен", "согласна", "верно", "конечно",
        "yes", "yeah", "yep", "yup", "ok", "okay", "sure", "right", "correct", "exactly", "agreed", "true",
        "ну", "well", "давай", "будь", "ласка", "please", "пожалуйста", "так", "звісно", "ага", "угу"
    };

    private static readonly HashSet<string> ConfirmCoreWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "так", "ага", "угу", "ок", "окей", "оке", "добре", "гаразд", "згоден", "згодна", "звісно",
        "звичайно", "правильно", "точно", "вірно", "да", "хорошо", "ладно", "согласен", "согласна",
        "верно", "конечно", "yes", "yeah", "yep", "yup", "ok", "okay", "sure", "right", "correct",
        "exactly", "agreed", "true", "давай"
    };

    private static readonly HashSet<string> NegatePhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "ні", "не", "немає", "нет", "неа", "no", "nope", "nah", "not", "false", "ні дякую", "нет спасибо",
        "no thanks", "no thank you", "не треба", "не потрібно", "не нужно", "не надо", "не хочу", "не буду",
        "ні не потрібно", "не не потрібно", "not needed", "no need", "don't need", "dont need",
        "i don't need", "i dont need", "not now", "ні ні", "no no", "не актуально", "не цікаво"
    };

    private static readonly HashSet<string> NegateWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ні", "не", "немає", "нет", "неа", "no", "nope", "nah", "not", "false", "never"
    };

    private static readonly HashSet<string> NegateFillers = new(StringComparer.OrdinalIgnoreCase)
    {
        "дякую", "дякуємо", "спасибі", "спасибо", "thanks", "thank", "you", "треба", "потрібно", "нужно",
        "надо", "хочу", "need", "needed", "now", "зараз", "i", "don't", "dont", "do", "really", "зовсім",
        "совсем", "це", "это", "it", "that", "так", "дуже", "very", "буду", "буде", "будемо"
    };

    private static readonly HashSet<string> RepeatPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "повтори", "повтори будь ласка", "повтори ще раз", "повтори ще", "скажи ще раз", "що ти сказав",
        "що ти відповів", "repeat", "repeat that", "repeat please", "repeat again", "say that again",
        "say it again", "again", "one more time", "повтори пожалуйста", "повтори еще раз", "скажи еще раз",
        "что ты сказал", "что ты ответил"
    };

    private static readonly HashSet<string> ClarifyPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "не зрозумів", "не зрозуміла", "не розумію", "не зрозуміло", "що", "га", "що ти маєш на увазі",
        "не понял", "не поняла", "не понимаю", "что", "что ты имеешь в виду", "i don't understand",
        "i dont understand", "didn't understand", "did not understand", "what", "clarify", "huh",
        "не знаю", "я не знаю", "хз", "не впевнений", "не уверен", "не уверена", "не помню", "не пам'ятаю",
        "i don't know", "i dont know", "don't know", "dont know"
    };

    private static readonly HashSet<string> HelpPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "допомога", "довідка", "справка", "help", "help please", "команди", "commands", "список команд",
        "list commands", "show commands", "покажи команди", "покажіть команди", "які є команди",
        "які команди", "какие есть команды", "какие команды", "покажи довідку", "довідка по командах"
    };

    // ==================== розпізнавачі ====================

    /// <summary>Питання про особистість/ім'я NOMAD (окремо від можливостей).</summary>
    private static readonly Regex IdentityRegex = new(
        @"^(?:(?:а|ну|ой|слухай|скажи|скажіть|підкажи|підкажіть|розкажи|розкажіть|tell\s+me|say|hey)\s+)*" +
        @"(?:" +
        @"хто\s+(?:ти|ви)(?:\s+(?:такий|така|такі|таке|є|есть))?|" +
        @"ти\s+хто(?:\s+(?:такий|така|такі))?|" +
        @"ви\s+хто(?:\s+(?:такий|така|такі))?|" +
        @"що\s+ти\s+(?:таке|такий|така)|ти\s+що\s+таке|" +
        @"(?:хто|що)\s+(?:такий|така|таке)\s+(?:nomad|номад)|" +
        @"як\s+(?:тебе|вас)\s+(?:звати|звуть)|як\s+(?:ти|ви)\s+називаєшся|як\s+ви\s+називаєтесь|" +
        @"(?:твоє|ваше)\s+ім['’]?я|назви\s+(?:своє\s+)?ім['’]?я|представ(?:ся|тесь)|відрекомендуйся|" +
        @"розкажи\s+про\s+себе|розкажіть\s+про\s+себе|розкажи\s+(?:про\s+)?(?:nomad|номад)|про\s+(?:nomad|номад)|" +
        @"(?:хто|кто|что)\s+(?:ты|вы)(?:\s+(?:такой|такая|такие))?|" +
        @"ты\s+кто(?:\s+(?:такой|такая))?|вы\s+кто(?:\s+(?:такой|такая))?|" +
        @"кто\s+(?:такой|такая)\s+(?:nomad|номад)|что\s+такое\s+(?:nomad|номад)|" +
        @"как\s+(?:тебя|вас)\s+зовут|как\s+(?:ты|вы)\s+называешься|как\s+вы\s+называетесь|" +
        @"(?:твоё|твоя|ваше)\s+имя|назови\s+(?:своё\s+)?имя|представься|расскажи\s+о\s+себе|" +
        @"расскажи\s+(?:о\s+)?(?:nomad|номад)|" +
        @"who\s+are\s+you|what\s+are\s+you|who\s+is\s+(?:nomad|номад)|what\s+is\s+(?:nomad|номад)|" +
        @"what(?:'s|\s+is)\s+your\s+name|your\s+name|introduce\s+yourself|" +
        @"tell\s+me\s+about\s+(?:nomad|номад|yourself)|about\s+(?:nomad|номад)|" +
        @"ти\s+(?:робот|бот|людина|штучний\s+інтелект|ші)|" +
        @"ты\s+(?:робот|бот|человек|искусственный\s+интеллект|ии)|" +
        @"are\s+you\s+(?:a\s+)?(?:robot|bot|human|ai)" +
        @")(?:\s+(?:nomad|номад|будь\s+ласка|please))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Питання про можливості NOMAD (окремо від ідентичності).</summary>
    private static readonly Regex CapabilitiesRegex = new(
        @"^(?:(?:а|ну|скажи|скажіть|розкажи|розкажіть|покажи|покажіть|перелічи|перелічіть|назви|назвіть|tell\s+me|show|list|say)\s+)*" +
        @"(?:" +
        @"що\s+(?:ти\s+)?(?:вмієш|можеш|умеешь|можешь)(?:\s+(?:робити|делать))?|" +
        @"що\s+(?:вмієш|можеш)(?:\s+(?:робити|делать))?|" +
        @"(?:які|які\s+саме)\s+(?:у\s+тебе\s+|у\s+вас\s+|твої\s+|ваші\s+)?можливості|" +
        @"твої\s+можливості|ваші\s+можливості|можливості\s+(?:nomad|номад|системи|системы|твої|ваші)|" +
        @"перелік\s+можливостей|список\s+можливостей|" +
        @"(?:що|что)\s+(?:ты\s+)?(?:умеешь|можешь)(?:\s+делать)?|" +
        @"что\s+(?:умеешь|можешь)(?:\s+делать)?|" +
        @"какие\s+(?:у\s+тебя\s+|у\s+вас\s+|твои\s+|ваши\s+)?возможности|" +
        @"твои\s+возможности|ваши\s+возможности|возможности\s+(?:nomad|номад|системы|твои|ваши)|" +
        @"what\s+can\s+you\s+do|what\s+are\s+your\s+(?:capabilities|skills|abilities)|" +
        @"(?:tell\s+me\s+about\s+|list\s+|show\s+)?your\s+(?:capabilities|skills|abilities)|" +
        @"what\s+are\s+you\s+able\s+to\s+do|what\s+do\s+you\s+know\s+how\s+to\s+do" +
        @")(?:\s+(?:nomad|номад|будь\s+ласка|please))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex HelpOfferRegex = new(
        @"^(?:будь\s+ласка\s+|пожалуйста\s+|please\s+)?(?:допоможи|допоможіть|помоги|помогите|help)" +
        @"(?:\s+(?:мені|мене|мині|мне|me))?(?:\s+(?:будь\s+ласка|пожалуйста|please))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex HelpPhraseRegex = new(
        @"^(?:(?:покажи|покажіть|дай|виведи|show|list)\s+)?(?:довідку|справку|help|команди|commands|список\s+команд)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex ClarifyPattern = new(
        @"^(?:я\s+)?(?:не\s+зрозумів|не\s+зрозуміла|не\s+розумію|не\s+зрозуміло|не\s+понял|не\s+поняла|не\s+понимаю|" +
        @"не\s+знаю|не\s+помню|не\s+пам'?ятаю|i\s+don'?t\s+know|i\s+dont\s+know|don'?t\s+know|dont\s+know)" +
        @"(?:\s+(?:що|чого|це|это|ответа|відповіді|why|what))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // Короткі статичні системні запити (обробляються без LLM, з реального стану/реєстрів).
    internal static readonly Regex VersionIntentRegex = new(
        @"(?i)^\s*(?:(?:яка|який|яке|какая|какой|what|which)\s+)?(?:(?:is|є)\s+(?:the\s+|це\s+)?)?(?:версія|версия|version)\b(?:\s+(?:nomad|номад|у\s+тебе|у\s+вас|твоя|твоєї|системи|системы|застосунку|приложения|продукту))?(?:\s+(?:is|of|do|does)\b(?:\s+\S+){0,3})?\s*[?!.]*\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static readonly Regex ModelIntentRegex = new(
        @"(?i)^\s*(?:(?:яка|який|яке|какая|какой|what|which)\s+)?(?:зараз\s+|сейчас\s+)?(?:активн\w*\s+|текущ\w*\s+)?(?:модель|model)\b(?:\s+(?:активна|активна\s+зараз|зараз|сейчас|використовується|используется|active|loaded|завантажена|загружена|встановлена|установлена|обрана|выбрана|nomad|номад))?\s*[?!.]*\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Запити про поточний час/дату за локальним годинником ОС (uk/ru/en), без LLM.
    internal static readonly Regex TimeIntentRegex = new(
        @"(?i)(?:^|[\s,!.?;:])(?:" +
        @"котра(?:\s+зараз)?\s+година|яка(?:\s+зараз)?\s+(?:година|дата)|який(?:\s+зараз)?\s+(?:час|день|місяць|рік)|котрий\s+час|" +
        @"скільки\s+зараз\s+часу|скільки\s+часу\s+зараз|поточн\w*\s+(?:час|дата|день)|час\s+зараз|теперішній\s+час|" +
        @"яка\s+сьогодні\s+дата|яке\s+сьогодні\s+(?:число|день)|який\s+сьогодні\s+день|дата\s+[ій]\s+час|дата\s+та\s+час|" +
        @"который(?:\s+сейчас)?\s+час|сколько\s+(?:сейчас\s+)?времени|текущее\s+время|какое(?:\s+сейчас)?\s+время|" +
        @"какая\s+сегодня\s+(?:дата|число)|какое\s+сегодня\s+число|какой\s+сегодня\s+день|дата\s+и\s+время|" +
        @"what(?:'s|\s+is)?\s+the\s+(?:current\s+)?(?:time|date)|what\s+(?:time|date)\s+is\s+it|current\s+(?:time|date|day)|time\s+now|" +
        @"what(?:'s|\s+is)?\s+today(?:'s)?\s+date|what\s+is\s+the\s+date|what\s+day\s+is\s+it|date\s+and\s+time" +
        @")(?=$|[\s,!.?;:])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static readonly Regex MemoryRefusalRegex = new(
        @"(?i)\b(не\s+запам['’]?ятовуй|не\s+запам['’]?ятай|не\s+запам['’]?ятовувати|не\s+записуй\s+у\s+пам['’]?ять|не\s+зберігай\s+у\s+пам['’]?ять|забудь\s+(це|про\s+це)|не\s+запоминай|не\s+запомни|не\s+сохраняй\s+в\s+память|не\s+надо\s+запоминать|забудь\s+(это|об\s+этом)|don['’]?t\s+(remember|memorize|save|store)|do\s+not\s+(remember|memorize|save|store)|forget\s+(this|that|it))\b",
        RegexOptions.Compiled);

    internal static readonly Regex MemoryRecallRegex = new(
        @"(?i)(що\s+(ти\s+)?пам['’]?ятаєш|що\s+ти\s+знаєш\s+про\s+мене|що\s+пам['’]?ятаєш\s+про\s+мене|покажи\s+пам['’]?ять|моя\s+пам['’]?ять|что\s+(ты\s+)?помнишь|что\s+ты\s+знаешь\s+обо\s+мне|покажи\s+память|what\s+do\s+you\s+(remember|know\s+about\s+me)|show\s+(me\s+)?(your\s+)?memory)",
        RegexOptions.Compiled);

    // ==================== перевірки категорій ====================

    private static bool IsGreeting(string raw, string norm, string[] words)
    {
        if (raw.Length > 80 || norm.Length == 0) return false;
        if (GreetingPhrases.Contains(norm)) return true;
        if (words.Length == 0 || !GreetingWords.Contains(words[0])) return false;
        for (var i = 1; i < words.Length; i++)
            if (!GreetingFillers.Contains(words[i])) return false;
        return true;
    }

    private static bool IsThanks(string raw, string norm, string[] words)
    {
        if (raw.Length > 100 || norm.Length == 0 || words.Length == 0) return false;
        var hasCore = false;
        foreach (var word in words)
        {
            if (ThanksWords.Contains(word)) { hasCore = true; continue; }
            if (!ThanksFillers.Contains(word)) return false;
        }
        return hasCore;
    }

    private static bool IsFarewell(string norm, string[] words)
    {
        if (norm.Length == 0) return false;
        if (FarewellPhrases.Contains(norm)) return true;
        if (words.Length == 0 || words.Length > 4 || !StrongFarewellWords.Contains(words[0])) return false;
        for (var i = 1; i < words.Length; i++)
            if (!FarewellFillers.Contains(words[i])) return false;
        return true;
    }

    private static bool IsApology(string raw, string norm, string[] words)
    {
        if (raw.Length > 100 || norm.Length == 0 || words.Length == 0) return false;
        if (ApologyPhrases.Contains(norm)) return true;
        if (!ApologyWords.Contains(words[0])) return false;
        for (var i = 1; i < words.Length; i++)
            if (!ApologyFillers.Contains(words[i])) return false;
        return true;
    }

    private static bool IsConfirm(string norm, string[] words)
    {
        if (norm.Length == 0) return false;
        if (ConfirmPhrases.Contains(norm)) return true;
        if (words.Length == 0 || words.Length > 4) return false;
        var hasCore = false;
        foreach (var word in words)
        {
            if (ConfirmCoreWords.Contains(word)) { hasCore = true; continue; }
            if (!ConfirmWords.Contains(word)) return false;
        }
        return hasCore;
    }

    private static bool IsNegate(string norm, string[] words)
    {
        if (norm.Length == 0) return false;
        if (NegatePhrases.Contains(norm)) return true;
        if (words.Length == 0 || words.Length > 5) return false;
        var hasCore = false;
        foreach (var word in words)
        {
            if (NegateWords.Contains(word)) { hasCore = true; continue; }
            if (!NegateFillers.Contains(word)) return false;
        }
        return hasCore;
    }

    private static bool IsRepeatIntent(string norm, string[] words)
    {
        if (norm.Length == 0) return false;
        if (RepeatPhrases.Contains(norm)) return true;
        return words.Length is > 0 and <= 4 && (words[0] == "повтори" || words[0] == "повторіть" || words[0] == "repeat");
    }

    private static bool IsHelpPhrase(string norm) =>
        norm.Length > 0 && (HelpPhrases.Contains(norm) || HelpPhraseRegex.IsMatch(norm));

    private static bool IsStatusIntent(string norm)
    {
        if (norm.Length == 0) return false;
        if (norm is "статус" or "status" or "стан" or "стан системи" or "статус системи" or "статус системы" or
            "состояние системы" or "состояние" or "system status" or "check status" or "перевір статус" or
            "перевір стан" or "проверить статус" or "проверить состояние" or "як стан системи" or "как состояние системы")
            return true;
        return norm.Contains("статус системи") || norm.Contains("стан системи") ||
               norm.Contains("system status") || norm.Contains("статус системы") ||
               norm.Contains("состояние системы");
    }

    private static bool IsClarify(string norm) =>
        norm.Length > 0 && (ClarifyPhrases.Contains(norm) || ClarifyPattern.IsMatch(norm));
}
