namespace Nomad.Chat;

/// <summary>Підтримувані мови NOMAD 2.1: українська (за замовчуванням), російська, англійська.</summary>
public static class ChatLanguages
{
    public const string Ukrainian = "uk";
    public const string Russian = "ru";
    public const string English = "en";
    public const string Auto = "auto";

    public static readonly string[] All = { Ukrainian, Russian, English };
    public static readonly string[] ResponseAll = { Auto, Ukrainian, Russian, English };

    /// <summary>Нормалізує мову: ua/ukr/українська → uk, ru/rus/русский → ru, en/eng/english → en. Невідоме → "".</summary>
    public static string Normalize(string? value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        return v switch
        {
            "uk" or "ua" or "ukr" or "ukrainian" or "українська" or "українську" or "українською" or
                "українській" or "украинский" or "украинскую" or "по-украински" or "по-українськи" => Ukrainian,
            "ru" or "rus" or "russian" or "русский" or "рус" or "русскую" or "російська" or "російську" or
                "по-русски" or "по-русскі" => Russian,
            "en" or "eng" or "english" or "англійська" or "англійську" or "английский" or "английский язык" => English,
            _ => ""
        };
    }

    /// <summary>Нормалізує мову відповіді: дозволено auto/uk/ru/en. Невідоме → "".</summary>
    public static string NormalizeResponse(string? value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        if (v == Auto) return Auto;
        return Normalize(v);
    }

    public static bool IsSupported(string? lang) => lang is Ukrainian or Russian or English;

    public static string DisplayName(string lang) => lang switch
    {
        Ukrainian => "українська",
        Russian => "русский",
        English => "English",
        _ => lang
    };
}

/// <summary>
/// Просте евристичне визначення мови повідомлення (uk/ru/en) без моделі.
/// Оцінює слова (а не окремі літери), тому технічні латинські терміни в українському
/// чи російському реченні не перемикають мову; для змішаних текстів повертає переважну мову.
/// Це не повноцінний мовний детектор і не модель.
/// </summary>
public static class LanguageDetector
{
    private static readonly HashSet<string> UkMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "що", "це", "цей", "ця", "ці", "як", "яка", "який", "яке", "які", "та", "і", "й", "ти", "чи", "але",
        "або", "дякую", "привіт", "бувай", "прощавай", "будь", "ласка", "мій", "моя", "моє", "мої", "твій", "твоя",
        "твоє", "твої", "є", "немає", "дуже", "ще", "вже", "зараз", "тут", "також", "щоб", "якщо", "коли",
        "чому", "де", "хто", "скільки", "будь ласка", "добрий", "доброго", "доброї", "вечір", "ранок", "день",
        "так", "добре", "гаразд", "згоден", "згодна", "допоможи", "допоможіть", "справи"
    };

    private static readonly HashSet<string> RuMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "что", "это", "этот", "эта", "эти", "как", "какая", "какой", "какое", "какие", "ты", "вы", "или", "но",
        "спасибо", "привет", "пока", "пожалуйста", "мой", "моя", "моё", "мои", "твой", "твоя", "твоё", "твои",
        "есть", "нет", "очень", "ещё", "уже", "сейчас", "тут", "также", "чтобы", "если", "когда", "почему",
        "где", "кто", "сколько", "добрый", "доброе", "вечер", "утро", "день", "меня", "мне", "тебя", "тебе",
        "его", "она", "они", "оно", "мы", "нас", "вас", "вам",
        "да", "хорошо", "ладно", "согласен", "согласна", "помоги", "помогите", "здравствуйте", "здравствуй",
        "дела", "умеешь", "можешь", "благодарю"
    };

    /// <summary>
    /// Визначає мову тексту. Якщо кириличні слова не мають виразних ознак uk/ru (наприклад, «Статус», «Повтори»),
    /// перевага надається мові поточної розмови (ambiguousFallback), інакше — українській.
    /// </summary>
    public static string Detect(string? text, string? ambiguousFallback = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return ChatLanguages.Ukrainian;
        var fallback = ambiguousFallback is ChatLanguages.Russian or ChatLanguages.English
            ? ambiguousFallback
            : null;

        double uk = 0, ru = 0, en = 0;
        var latinWords = 0;
        var cyrillicWords = 0;

        foreach (var rawToken in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            // Розглядаємо лише літерні частини слова (розділові знаки та цифри не впливають на мову).
            var token = new string(rawToken.Where(char.IsLetter).ToArray()).ToLowerInvariant();
            if (token.Length == 0) continue;

            var hasLatin = false;
            var hasCyrillic = false;
            var ukSpecific = false;
            var ruSpecific = false;
            foreach (var c in token)
            {
                if (c is >= 'a' and <= 'z') hasLatin = true;
                else if (c is >= 'а' and <= 'я' or 'ё' or 'і' or 'ї' or 'є' or 'ґ' or 'ў')
                {
                    hasCyrillic = true;
                    if (c is 'і' or 'ї' or 'є' or 'ґ') ukSpecific = true;
                    if (c is 'ы' or 'э' or 'ъ' or 'ё') ruSpecific = true;
                }
            }

            if (hasLatin && !hasCyrillic)
            {
                latinWords++;
                en += token.Length >= 3 ? 1.5 : 1.0;
                continue;
            }
            if (hasCyrillic && !hasLatin)
            {
                cyrillicWords++;
                if (ukSpecific && !ruSpecific) { uk += 2.5; continue; }
                if (ruSpecific && !ukSpecific) { ru += 2.5; continue; }
                if (ukSpecific && ruSpecific) { uk += 1.25; ru += 1.25; continue; }
                if (UkMarkers.Contains(token)) { uk += 2.5; continue; }
                if (RuMarkers.Contains(token)) { ru += 2.5; continue; }
                // Спільна кирилиця без виразних маркерів: нейтральний внесок в обидві мови.
                uk += 1.0;
                ru += 1.0;
                continue;
            }
            // Змішане слово (латиниця + кирилиця, наприклад у назві чи одруківці): невелика вага обом.
            if (hasLatin) { en += 0.5; latinWords++; }
            if (hasCyrillic) { uk += 0.5; ru += 0.5; cyrillicWords++; }
        }

        var cyr = Math.Max(uk, ru);
        if (cyr == 0 && en == 0) return fallback ?? ChatLanguages.Ukrainian;
        if (cyr == 0) return ChatLanguages.English;
        if (en > cyr) return ChatLanguages.English;
        // За близької ваги кириличної та латинської частин перевагу має мова, якої більше серед слів.
        if (en == cyr && latinWords > cyrillicWords) return ChatLanguages.English;
        if (ru > uk) return ChatLanguages.Russian;
        if (uk == ru && fallback is not null) return fallback;
        return ChatLanguages.Ukrainian;
    }
}
