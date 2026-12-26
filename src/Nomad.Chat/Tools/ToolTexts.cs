using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nomad.Chat.Tools;

/// <summary>
/// Локалізовані тексти Tool Broker (uk/ru/en) для CLI /tools, WEB, Orchestrator і Task Planner.
/// Формуються лише з фактичних даних Tool Result / запитів / журналу; без вигаданих можливостей.
/// </summary>
public static class ToolTexts
{
    private static string L(string? lang) => lang is ChatLanguages.Russian or ChatLanguages.English ? lang! : ChatLanguages.Ukrainian;

    private static string P(string? lang, string uk, string ru, string en) => L(lang) switch
    {
        ChatLanguages.Russian => ru,
        ChatLanguages.English => en,
        _ => uk
    };

    private static string Truncate(string? value, int max)
    {
        var s = value ?? "";
        return s.Length <= max ? s : s[..max] + "…";
    }

    private static string YesNo(bool value, string? lang) =>
        value ? P(lang, "так", "да", "yes") : P(lang, "ні", "нет", "no");

    private static string LocalTime(DateTimeOffset? value) =>
        value is null ? "—" : value.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private const int ReadableMaxArrayItems = 30;

    private static readonly Dictionary<string, (string Uk, string Ru, string En)> KeyLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["path"] = ("Шлях", "Путь", "Path"),
        ["fullPath"] = ("Повний шлях", "Полный путь", "Full path"),
        ["relativePath"] = ("Відносний шлях", "Относительный путь", "Relative path"),
        ["originalPath"] = ("Початковий шлях", "Исходный путь", "Original path"),
        ["restoredPath"] = ("Відновлено як", "Восстановлено как", "Restored path"),
        ["trashedPath"] = ("Переміщено до", "Перемещено в", "Trashed path"),
        ["source"] = ("Джерело", "Источник", "Source"),
        ["destination"] = ("Призначення", "Назначение", "Destination"),
        ["root"] = ("Корінь", "Корень", "Root"),
        ["name"] = ("Назва", "Название", "Name"),
        ["newName"] = ("Нова назва", "Новое имя", "New name"),
        ["title"] = ("Заголовок", "Заголовок", "Title"),
        ["description"] = ("Опис", "Описание", "Description"),
        ["type"] = ("Тип", "Тип", "Type"),
        ["mode"] = ("Режим", "Режим", "Mode"),
        ["status"] = ("Статус", "Статус", "Status"),
        ["state"] = ("Стан", "Состояние", "State"),
        ["operation"] = ("Операція", "Операция", "Operation"),
        ["operationId"] = ("Ідентифікатор операції", "Идентификатор операции", "Operation ID"),
        ["requestId"] = ("Запит", "Запрос", "Request"),
        ["toolId"] = ("Інструмент", "Инструмент", "Tool"),
        ["id"] = ("Ідентифікатор", "Идентификатор", "ID"),
        ["ok"] = ("Успішно", "Успешно", "OK"),
        ["success"] = ("Успіх", "Успех", "Success"),
        ["error"] = ("Помилка", "Ошибка", "Error"),
        ["errors"] = ("Помилки", "Ошибки", "Errors"),
        ["warnings"] = ("Попередження", "Предупреждения", "Warnings"),
        ["message"] = ("Повідомлення", "Сообщение", "Message"),
        ["reason"] = ("Причина", "Причина", "Reason"),
        ["note"] = ("Примітка", "Примечание", "Note"),
        ["details"] = ("Деталі", "Детали", "Details"),
        ["detail"] = ("Деталі", "Детали", "Detail"),
        ["summary"] = ("Підсумок", "Итог", "Summary"),
        ["count"] = ("Кількість", "Количество", "Count"),
        ["total"] = ("Усього", "Всего", "Total"),
        ["limit"] = ("Ліміт", "Лимит", "Limit"),
        ["truncated"] = ("Обрізано", "Обрезано", "Truncated"),
        ["partial"] = ("Частково", "Частично", "Partial"),
        ["items"] = ("Елементи", "Элементы", "Items"),
        ["itemCount"] = ("Кількість елементів", "Количество элементов", "Item count"),
        ["itemType"] = ("Тип елемента", "Тип элемента", "Item type"),
        ["entries"] = ("Записи", "Записи", "Entries"),
        ["entryCount"] = ("Кількість записів", "Количество записей", "Entry count"),
        ["totalEntries"] = ("Усього записів", "Всего записей", "Total entries"),
        ["files"] = ("Файли", "Файлы", "Files"),
        ["fileCount"] = ("Кількість файлів", "Количество файлов", "File count"),
        ["totalFiles"] = ("Усього файлів", "Всего файлов", "Total files"),
        ["directories"] = ("Папки", "Папки", "Folders"),
        ["directoryCount"] = ("Кількість папок", "Количество папок", "Directory count"),
        ["totalDirectories"] = ("Усього папок", "Всего папок", "Total directories"),
        ["groups"] = ("Групи", "Группы", "Groups"),
        ["duplicates"] = ("Дублікати", "Дубликаты", "Duplicates"),
        ["duplicateGroups"] = ("Групи дублікатів", "Группы дубликатов", "Duplicate groups"),
        ["conflicts"] = ("Конфлікти", "Конфликты", "Conflicts"),
        ["conflict"] = ("Конфлікт", "Конфликт", "Conflict"),
        ["compared"] = ("Порівняно", "Сравнено", "Compared"),
        ["first"] = ("Перша", "Первая", "First"),
        ["second"] = ("Друга", "Вторая", "Second"),
        ["identical"] = ("Однакові", "Одинаковые", "Identical"),
        ["differentSize"] = ("Інший розмір", "Другой размер", "Different size"),
        ["differentHash"] = ("Інший хеш", "Другой хеш", "Different hash"),
        ["differentModified"] = ("Інша дата", "Другая дата", "Different mtime"),
        ["onlyInFirst"] = ("Лише в першій", "Только в первой", "Only in first"),
        ["onlyInSecond"] = ("Лише в другій", "Только во второй", "Only in second"),
        ["hash"] = ("Хеш", "Хеш", "Hash"),
        ["algorithm"] = ("Алгоритм", "Алгоритм", "Algorithm"),
        ["content"] = ("Вміст", "Содержимое", "Content"),
        ["contentMatched"] = ("Вміст збігається", "Содержимое совпадает", "Content matched"),
        ["encoding"] = ("Кодування", "Кодировка", "Encoding"),
        ["bytes"] = ("Байтів", "Байтов", "Bytes"),
        ["sizeBytes"] = ("Розмір, байтів", "Размер, байтов", "Size, bytes"),
        ["totalBytes"] = ("Усього байтів", "Всего байтов", "Total bytes"),
        ["copiedBytes"] = ("Скопійовано, байтів", "Скопировано, байтов", "Copied bytes"),
        ["movedBytes"] = ("Переміщено, байтів", "Перемещено, байтов", "Moved bytes"),
        ["archiveBytes"] = ("Розмір архіву, байтів", "Размер архива, байтов", "Archive size, bytes"),
        ["compressedBytes"] = ("Стиснуто, байтів", "Сжато, байтов", "Compressed bytes"),
        ["totalCompressedBytes"] = ("Усього стиснуто, байтів", "Всего сжато, байтов", "Total compressed bytes"),
        ["totalUncompressedBytes"] = ("Усього розпаковано, байтів", "Всего распаковано, байтов", "Total uncompressed bytes"),
        ["ratio"] = ("Коефіцієнт стиснення", "Коэффициент сжатия", "Compression ratio"),
        ["maxCompressionRatio"] = ("Макс. коефіцієнт стиснення", "Макс. коэффициент сжатия", "Max compression ratio"),
        ["wastedBytes"] = ("Зайві байтів", "Лишних байтов", "Wasted bytes"),
        ["created"] = ("Створено", "Создано", "Created"),
        ["overwritten"] = ("Перезаписано", "Перезаписано", "Overwritten"),
        ["renamed"] = ("Перейменовано", "Переименовано", "Renamed"),
        ["copiedFiles"] = ("Скопійовано файлів", "Скопировано файлов", "Copied files"),
        ["copiedDirectories"] = ("Скопійовано папок", "Скопировано папок", "Copied directories"),
        ["createdFiles"] = ("Створено файлів", "Создано файлов", "Created files"),
        ["createdDirectories"] = ("Створено папок", "Создано папок", "Created directories"),
        ["movedFiles"] = ("Переміщено файлів", "Перемещено файлов", "Moved files"),
        ["movedDirectories"] = ("Переміщено папок", "Перемещено папок", "Moved directories"),
        ["skipped"] = ("Пропущено", "Пропущено", "Skipped"),
        ["skippedLinks"] = ("Пропущено посилань", "Пропущено ссылок", "Skipped links"),
        ["failed"] = ("Не вдалося", "Не удалось", "Failed"),
        ["scanned"] = ("Проскановано", "Просканировано", "Scanned"),
        ["scannedFiles"] = ("Проскановано файлів", "Просканировано файлов", "Scanned files"),
        ["exists"] = ("Існує", "Существует", "Exists"),
        ["existsBefore"] = ("Існувало до", "Существовало до", "Existed before"),
        ["wouldCreate"] = ("Буде створено", "Будет создано", "Would create"),
        ["overwrite"] = ("Перезаписати", "Перезаписать", "Overwrite"),
        ["parents"] = ("Батьківські папки", "Родительские папки", "Parent folders"),
        ["recursive"] = ("Рекурсивно", "Рекурсивно", "Recursive"),
        ["dryRun"] = ("Пробний запуск", "Пробный запуск", "Dry run"),
        ["extension"] = ("Розширення", "Расширение", "Extension"),
        ["pattern"] = ("Шаблон", "Шаблон", "Pattern"),
        ["query"] = ("Запит", "Запрос", "Query"),
        ["depth"] = ("Глибина", "Глубина", "Depth"),
        ["maxDepth"] = ("Макс. глибина", "Макс. глубина", "Max depth"),
        ["maxEntries"] = ("Макс. записів", "Макс. записей", "Max entries"),
        ["maxEntryBytes"] = ("Макс. розмір запису, байтів", "Макс. размер записи, байтов", "Max entry bytes"),
        ["maxTotalBytes"] = ("Макс. загальний розмір, байтів", "Макс. общий размер, байтов", "Max total bytes"),
        ["minSize"] = ("Мін. розмір", "Мин. размер", "Min size"),
        ["maxSize"] = ("Макс. розмір", "Макс. размер", "Max size"),
        ["modifiedBefore"] = ("Змінено до", "Изменено до", "Modified before"),
        ["modifiedAfter"] = ("Змінено після", "Изменено после", "Modified after"),
        ["createdAt"] = ("Створено", "Создано", "Created at"),
        ["modifiedAt"] = ("Змінено", "Изменено", "Modified at"),
        ["accessedAt"] = ("Доступ", "Доступ", "Accessed at"),
        ["trashedAt"] = ("Переміщено", "Перемещено", "Trashed at"),
        ["restoredAt"] = ("Відновлено", "Восстановлено", "Restored at"),
        ["trashId"] = ("Ідентифікатор кошика", "Идентификатор корзины", "Trash ID"),
        ["trashDir"] = ("Каталог кошика", "Каталог корзины", "Trash directory"),
        ["isSymlink"] = ("Символічне посилання", "Символическая ссылка", "Symlink"),
        ["isReparsePoint"] = ("Точка повторного розбору", "Точка повторного разбора", "Reparse point"),
        ["attributes"] = ("Атрибути", "Атрибуты", "Attributes"),
        ["format"] = ("Формат", "Формат", "Format"),
        ["formats"] = ("Формати", "Форматы", "Formats"),
        ["supportedFormats"] = ("Підтримувані формати", "Поддерживаемые форматы", "Supported formats"),
        ["available"] = ("Доступно", "Доступно", "Available"),
        ["unavailable"] = ("Недоступно", "Недоступно", "Unavailable"),
        ["encrypted"] = ("Зашифровано", "Зашифровано", "Encrypted"),
        ["verified"] = ("Перевірено", "Проверено", "Verified"),
        ["selectedEntries"] = ("Вибрані записи", "Выбранные записи", "Selected entries"),
        ["processedEntries"] = ("Оброблено записів", "Обработано записей", "Processed entries"),
        ["entriesTested"] = ("Перевірено записів", "Проверено записей", "Tested entries"),
        ["testedEntries"] = ("Перевірені записи", "Проверенные записи", "Tested entries"),
        ["nestedArchives"] = ("Вкладені архіви", "Вложенные архивы", "Nested archives"),
        ["quickCheck"] = ("Швидка перевірка", "Быстрая проверка", "Quick check"),
        ["compression"] = ("Стиснення", "Сжатие", "Compression"),
        ["readOnly"] = ("Лише читання", "Только чтение", "Read-only"),
        ["writable"] = ("Доступний для запису", "Доступен для записи", "Writable"),
        ["enabled"] = ("Увімкнено", "Включено", "Enabled"),
        ["active"] = ("Активний", "Активный", "Active"),
        ["from"] = ("З", "Из", "From"),
        ["to"] = ("До", "В", "To"),
        ["namespace"] = ("Простір назв", "Пространство имён", "Namespace"),
        ["category"] = ("Категорія", "Категория", "Category"),
        ["product"] = ("Продукт", "Продукт", "Product"),
        ["version"] = ("Версія", "Версия", "Version"),
        ["revision"] = ("Ревизія", "Ревизия", "Revision"),
        ["platform"] = ("Платформа", "Платформа", "Platform"),
        ["architecture"] = ("Архітектура", "Архитектура", "Architecture"),
        ["processArchitecture"] = ("Архітектура процесу", "Архитектура процесса", "Process architecture"),
        ["os"] = ("ОС", "ОС", "OS"),
        ["osDescription"] = ("Опис ОС", "Описание ОС", "OS description"),
        ["osVersion"] = ("Версія ОС", "Версия ОС", "OS version"),
        ["processors"] = ("Логічних процесорів", "Логических процессоров", "Logical processors"),
        ["logicalCores"] = ("Логічних ядер", "Логических ядер", "Logical cores"),
        ["totalRamMb"] = ("Усього RAM, МБ", "Всего RAM, МБ", "Total RAM, MB"),
        ["availableRamMb"] = ("Вільно RAM, МБ", "Свободно RAM, МБ", "Available RAM, MB"),
        ["processCpuPercent"] = ("CPU процесу, %", "CPU процесса, %", "Process CPU, %"),
        ["processMemoryMb"] = ("Пам'ять процесу, МБ", "Память процесса, МБ", "Process memory, MB"),
        ["cpuSampleMs"] = ("Замір CPU, мс", "Замер CPU, мс", "CPU sample, ms"),
        ["nomadDiskFreeGb"] = ("Вільно на диску NOMAD, ГБ", "Свободно на диске NOMAD, ГБ", "NOMAD disk free, GB"),
        ["nomadDiskTotalGb"] = ("Усього на диску NOMAD, ГБ", "Всего на диске NOMAD, ГБ", "NOMAD disk total, GB"),
        ["nomadVersion"] = ("Версія NOMAD", "Версия NOMAD", "NOMAD version"),
        ["nomadRevision"] = ("Ревизія NOMAD", "Ревизия NOMAD", "NOMAD revision"),
        ["runtimeVersion"] = ("Версія runtime", "Версия runtime", "Runtime version"),
        ["databaseSchemaVersion"] = ("Версія схеми БД", "Версия схемы БД", "Database schema version"),
        ["localDate"] = ("Локальна дата", "Локальная дата", "Local date"),
        ["localTime"] = ("Локальний час", "Локальное время", "Local time"),
        ["timeZone"] = ("Часовий пояс", "Часовой пояс", "Time zone"),
        ["timeZoneDisplay"] = ("Часовий пояс (відображення)", "Часовой пояс (отображение)", "Time zone display"),
        ["utc"] = ("UTC", "UTC", "UTC"),
        ["utcOffset"] = ("Зсув UTC", "Смещение UTC", "UTC offset"),
        ["durationMs"] = ("Тривалість, мс", "Длительность, мс", "Duration, ms"),
        ["timeoutMs"] = ("Тайм-аут, мс", "Тайм-аут, мс", "Timeout, ms"),
        ["maxLength"] = ("Макс. довжина", "Макс. длина", "Max length"),
        ["min"] = ("Мінімум", "Минимум", "Min"),
        ["max"] = ("Максимум", "Максимум", "Max"),
        ["default"] = ("За замовчуванням", "По умолчанию", "Default"),
        ["required"] = ("Обов'язково", "Обязательно", "Required"),
        ["permission"] = ("Дозвіл", "Разрешение", "Permission"),
        ["requiredPermissions"] = ("Потрібні дозволи", "Требуемые разрешения", "Required permissions"),
        ["cpuOnly"] = ("Лише CPU", "Только CPU", "CPU only"),
        ["add"] = ("Додати", "Добавить", "Add"),
        ["create"] = ("Створити", "Создать", "Create"),
        ["extract"] = ("Розпакувати", "Распаковать", "Extract"),
        ["extractSelected"] = ("Розпакувати вибране", "Распаковать выбранное", "Extract selected"),
        ["list"] = ("Список", "Список", "List"),
        ["test"] = ("Перевірка", "Проверка", "Test"),
        ["update"] = ("Оновити", "Обновить", "Update"),
        ["verify"] = ("Перевірити", "Проверить", "Verify"),
        ["expectedResult"] = ("Очікуваний результат", "Ожидаемый результат", "Expected result"),
        ["consequences"] = ("Наслідки", "Последствия", "Consequences"),
        ["actionDescription"] = ("Дія", "Действие", "Action")
    };

    private static string KeyLabel(string key, string? lang)
    {
        if (KeyLabels.TryGetValue(key, out var labels))
            return L(lang) switch { ChatLanguages.Russian => labels.Ru, ChatLanguages.English => labels.En, _ => labels.Uk };
        var sb = new StringBuilder();
        for (var i = 0; i < key.Length; i++)
        {
            var ch = key[i];
            if (ch == '_') { sb.Append(' '); continue; }
            if (i > 0 && char.IsUpper(ch) && char.IsLower(key[i - 1])) sb.Append(' ');
            sb.Append(ch);
        }
        return sb.Length == 0 ? key : sb.ToString();
    }

    public static string FormatData(JsonNode? data, int maxChars = 4000) => FormatData(data, null, maxChars);

    /// <summary>Читабельне текстове подання даних для людини (без JSON-синтаксису); структура даних не змінюється.</summary>
    public static string FormatData(JsonNode? data, string? lang, int maxChars = 4000)
    {
        if (data is null) return "";
        try
        {
            var sb = new StringBuilder();
            if (data is JsonObject obj) AppendReadableObject(sb, obj, lang, 0, 0);
            else if (data is JsonArray arr) AppendReadableArray(sb, arr, lang, 0, 0);
            else sb.Append(FormatScalar(data, lang));
            return Truncate(sb.ToString().TrimEnd(), maxChars);
        }
        catch
        {
            return Truncate(data.ToString(), maxChars);
        }
    }

    private static void AppendReadableObject(StringBuilder sb, JsonObject obj, string? lang, int indent, int depth)
    {
        var pad = new string(' ', indent);
        foreach (var kv in obj)
        {
            var label = KeyLabel(kv.Key, lang);
            var node = kv.Value;
            if (node is null)
            {
                sb.AppendLine($"{pad}{label}: —");
                continue;
            }
            if (node is JsonObject child)
            {
                if (child.Count == 0) { sb.AppendLine($"{pad}{label}: —"); continue; }
                sb.AppendLine($"{pad}{label}:");
                AppendReadableObject(sb, child, lang, indent + 2, depth + 1);
                continue;
            }
            if (node is JsonArray arr)
            {
                if (arr.Count == 0) { sb.AppendLine($"{pad}{label}: —"); continue; }
                sb.AppendLine($"{pad}{label}:");
                AppendReadableArray(sb, arr, lang, indent + 2, depth + 1);
                continue;
            }
            AppendScalarLine(sb, pad + label + ": ", node, lang, indent + label.Length + 2);
        }
    }

    private static void AppendReadableArray(StringBuilder sb, JsonArray arr, string? lang, int indent, int depth)
    {
        var pad = new string(' ', indent);
        var shown = 0;
        foreach (var item in arr)
        {
            if (shown >= ReadableMaxArrayItems) break;
            if (item is null)
            {
                sb.AppendLine(pad + "• —");
            }
            else if (item is JsonObject child)
            {
                if (child.Count == 0) sb.AppendLine(pad + "• —");
                else
                {
                    sb.AppendLine(pad + "•");
                    AppendReadableObject(sb, child, lang, indent + 2, depth + 1);
                }
            }
            else if (item is JsonArray nested)
            {
                if (nested.Count == 0) sb.AppendLine(pad + "• —");
                else
                {
                    sb.AppendLine(pad + "•");
                    AppendReadableArray(sb, nested, lang, indent + 2, depth + 1);
                }
            }
            else
            {
                AppendScalarLine(sb, pad + "• ", item, lang, indent + 2);
            }
            shown++;
        }
        if (arr.Count > shown)
            sb.AppendLine(pad + P(lang, $"… ще {arr.Count - shown} (показано {shown})", $"… ещё {arr.Count - shown} (показано {shown})", $"… {arr.Count - shown} more ({shown} shown)"));
    }

    private static void AppendScalarLine(StringBuilder sb, string prefix, JsonNode node, string? lang, int continuationIndent)
    {
        var text = FormatScalar(node, lang).Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = text.Split('\n');
        sb.Append(prefix).AppendLine(lines[0]);
        if (lines.Length <= 1) return;
        var pad = new string(' ', continuationIndent);
        for (var i = 1; i < lines.Length; i++) sb.Append(pad).AppendLine(lines[i]);
    }

    private static string FormatScalar(JsonNode node, string? lang)
    {
        if (node is not JsonValue value) return node.ToString();
        if (value.TryGetValue<string>(out var s)) return s;
        if (value.TryGetValue<bool>(out var b)) return YesNo(b, lang);
        if (value.TryGetValue<long>(out var l)) return l.ToString();
        if (value.TryGetValue<int>(out var i)) return i.ToString();
        if (value.TryGetValue<double>(out var d)) return d.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (value.TryGetValue<decimal>(out var m)) return m.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return value.ToString();
    }

    private static string? Str(JsonNode? data, string key)
    {
        if (data is not JsonObject obj || !obj.TryGetPropertyValue(key, out var node) || node is null) return null;
        if (node is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) return s;
            if (v.TryGetValue<long>(out var l)) return l.ToString();
            if (v.TryGetValue<int>(out var i)) return i.ToString();
            if (v.TryGetValue<double>(out var d)) return d.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (v.TryGetValue<bool>(out var b)) return b ? "true" : "false";
        }
        return node.ToJsonString();
    }

    public static string ToolsHelp(string? lang) => P(lang,
        """
        /tools — інструменти Tool Broker (ADVANCED-01E / 01F: файли та архіви)

        Використання:
          /tools                      стисла довідка
          /tools list [категорія|ризик|доступність]  перелік зареєстрованих інструментів (фільтри: category=, risk=, availability=, enabled=)
          /tools info <tool-id>       повний опис інструмента (можливості, параметри, обмеження)
          /tools run <tool-id> [key=value ...]  виконати інструмент через Tool Broker
          /tools status               стан Tool Broker (ліміти, черга підтверджень, статистика)
          /tools pending              запити, що очікують підтвердження
          /tools approve <request-id> [нотатка]  підтвердити виконання запиту рівня B
          /tools reject <request-id> [нотатка]   відхилити запит
          /tools cancel <request-id>  скасувати запит
          /tools history [tool=] [status=] [source=] [risk=] [date=yyyy-MM-dd] [limit=]
          /tools enable <tool-id>     увімкнути інструмент
          /tools disable <tool-id>    вимкнути інструмент
          /tools capabilities [namespace=] [status=]  каталог можливостей: заплановані/зареєстровані/доступні/заблоковані
          /tools providers            зареєстровані провайдери інструментів

        ADVANCED-01F — робоча область workspace/tools:
          filesystem.exists|stat|info|list|tree|search|hash  читання (рівень A, автоматично)
          filesystem.compare|duplicates                      порівняння/дублікати (рівень A, лише звіт)
          filesystem.mkdir|copy|move|rename|trash|restore|write_text  зміни (рівень B, після підтвердження)
          archive.info|list|test|capabilities               читання архівів (рівень A)
          archive.create|extract|extract_selected           зміни архівів (рівень B)
        Рівень A (читання) виконується автоматично; рівень B (запис у workspace/tools) — лише після підтвердження;
        рівень C (shell, мережа, зовнішні програми, пристрої) не виконується.
        Попередній перегляд без змін: додайте dryRun=true до змінного інструмента (рівень B).
        ZIP/TAR/GZIP/TAR.GZ працюють через .NET; 7z/RAR — лише за наявності провайдера (перевірте archive.capabilities).
        Можливості audio.*, speech.*, camera.*, vision.*, video.*, perception.*, ml.* лише заплановані (PLANNED).
        Приклади: /tools run system.info | /tools run filesystem.list path=. | /tools run filesystem.write_text path=test.txt content="Привіт"
                  /tools run filesystem.search extension=pdf | /tools run filesystem.copy source=a.txt destination=b.txt dryRun=true
                  /tools run archive.list source=docs.zip | /tools run archive.extract source=docs.zip destination=out dryRun=true
        """,
        """
        /tools — инструменты Tool Broker (ADVANCED-01E / 01F: файлы и архивы)

        Использование:
          /tools                      краткая справка
          /tools list [категория|риск|доступность]  список зарегистрированных инструментов (фильтры: category=, risk=, availability=, enabled=)
          /tools info <tool-id>       полное описание инструмента (возможности, параметры, ограничения)
          /tools run <tool-id> [key=value ...]  выполнить инструмент через Tool Broker
          /tools status               состояние Tool Broker (лимиты, очередь подтверждений, статистика)
          /tools pending              запросы, ожидающие подтверждения
          /tools approve <request-id> [заметка]  подтвердить выполнение запроса уровня B
          /tools reject <request-id> [заметка]   отклонить запрос
          /tools cancel <request-id>  отменить запрос
          /tools history [tool=] [status=] [source=] [risk=] [date=yyyy-MM-dd] [limit=]
          /tools enable <tool-id>     включить инструмент
          /tools disable <tool-id>    отключить инструмент
          /tools capabilities [namespace=] [status=]  каталог возможностей: запланированные/зарегистрированные/доступные/заблокированные
          /tools providers            зарегистрированные провайдеры инструментов

        ADVANCED-01F — рабочая область workspace/tools:
          filesystem.exists|stat|info|list|tree|search|hash  чтение (уровень A, автоматически)
          filesystem.compare|duplicates                      сравнение/дубликаты (уровень A, только отчёт)
          filesystem.mkdir|copy|move|rename|trash|restore|write_text  изменения (уровень B, после подтверждения)
          archive.info|list|test|capabilities               чтение архивов (уровень A)
          archive.create|extract|extract_selected           изменения архивов (уровень B)
        Уровень A (чтение) выполняется автоматически; уровень B (запись в workspace/tools) — только после подтверждения;
        уровень C (shell, сеть, внешние программы, устройства) не выполняется.
        Предпросмотр без изменений: добавьте dryRun=true к изменяющему инструменту (уровень B).
        ZIP/TAR/GZIP/TAR.GZ работают через .NET; 7z/RAR — только при наличии провайдера (проверьте archive.capabilities).
        Возможности audio.*, speech.*, camera.*, vision.*, video.*, perception.*, ml.* только запланированы (PLANNED).
        Примеры: /tools run system.info | /tools run filesystem.list path=. | /tools run filesystem.write_text path=test.txt content="Привет"
                 /tools run filesystem.search extension=pdf | /tools run filesystem.copy source=a.txt destination=b.txt dryRun=true
                 /tools run archive.list source=docs.zip | /tools run archive.extract source=docs.zip destination=out dryRun=true
        """,
        """
        /tools — Tool Broker tools (ADVANCED-01E / 01F: files and archives)

        Usage:
          /tools                      short help
          /tools list [category|risk|availability]  registered tools (filters: category=, risk=, availability=, enabled=)
          /tools info <tool-id>       full tool description (capabilities, parameters, limits)
          /tools run <tool-id> [key=value ...]  run a tool through the Tool Broker
          /tools status               Tool Broker state (limits, approval queue, statistics)
          /tools pending              requests waiting for approval
          /tools approve <request-id> [note]  approve a level B request
          /tools reject <request-id> [note]   reject a request
          /tools cancel <request-id>  cancel a request
          /tools history [tool=] [status=] [source=] [risk=] [date=yyyy-MM-dd] [limit=]
          /tools enable <tool-id>     enable a tool
          /tools disable <tool-id>    disable a tool
          /tools capabilities [namespace=] [status=]  capability catalog: planned/registered/available/blocked
          /tools providers            registered tool providers

        ADVANCED-01F — workspace/tools area:
          filesystem.exists|stat|info|list|tree|search|hash  read (level A, automatic)
          filesystem.compare|duplicates                      compare/duplicates (level A, report only)
          filesystem.mkdir|copy|move|rename|trash|restore|write_text  changes (level B, after approval)
          archive.info|list|test|capabilities               archive read (level A)
          archive.create|extract|extract_selected           archive changes (level B)
        Level A (read) runs automatically; level B (write to workspace/tools) requires approval;
        level C (shell, network, external programs, devices) is not executed.
        Preview without changes: add dryRun=true to a changing tool (level B).
        ZIP/TAR/GZIP/TAR.GZ are handled by .NET; 7z/RAR only with a provider (check archive.capabilities).
        Capabilities audio.*, speech.*, camera.*, vision.*, video.*, perception.*, ml.* are planned only (PLANNED).
        Examples: /tools run system.info | /tools run filesystem.list path=. | /tools run filesystem.write_text path=test.txt content="Hello"
                  /tools run filesystem.search extension=pdf | /tools run filesystem.copy source=a.txt destination=b.txt dryRun=true
                  /tools run archive.list source=docs.zip | /tools run archive.extract source=docs.zip destination=out dryRun=true
        """);

    public static string ApprovalPrompt(ToolResult result, string? lang)
    {
        var a = result.Approval;
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, "Потрібне підтвердження виконання інструмента.", "Требуется подтверждение выполнения инструмента.", "Tool execution requires your approval."));
        if (a is not null)
        {
            sb.AppendLine(P(lang, $"Інструмент: {a.ToolName} ({a.ToolId})", $"Инструмент: {a.ToolName} ({a.ToolId})", $"Tool: {a.ToolName} ({a.ToolId})"));
            if (!string.IsNullOrWhiteSpace(a.ActionDescription))
                sb.AppendLine(P(lang, $"Дія: {a.ActionDescription}", $"Действие: {a.ActionDescription}", $"Action: {a.ActionDescription}"));
            if (!string.IsNullOrWhiteSpace(a.Target))
                sb.AppendLine(P(lang, $"Об'єкт: {a.Target}", $"Объект: {a.Target}", $"Target: {a.Target}"));
            if (a.Parameters.Count > 0)
            {
                sb.AppendLine(P(lang, "Параметри:", "Параметры:", "Parameters:"));
                var parameters = FormatData(ToolParameters.MaskSecrets(a.Parameters), lang, 1200) ?? "";
                foreach (var line in parameters.Split('\n'))
                    sb.AppendLine("  " + line.TrimEnd('\r'));
            }
            sb.AppendLine(P(lang, $"Рівень ризику: {a.RiskLevel} (потрібен дозвіл: {a.RequiredPermission})",
                $"Уровень риска: {a.RiskLevel} (требуется разрешение: {a.RequiredPermission})",
                $"Risk level: {a.RiskLevel} (required permission: {a.RequiredPermission})"));
            if (!string.IsNullOrWhiteSpace(a.ExpectedResult))
                sb.AppendLine(P(lang, $"Очікуваний результат: {a.ExpectedResult}", $"Ожидаемый результат: {a.ExpectedResult}", $"Expected result: {a.ExpectedResult}"));
            if (!string.IsNullOrWhiteSpace(a.Consequences))
                sb.AppendLine(P(lang, $"Наслідки: {a.Consequences}", $"Последствия: {a.Consequences}", $"Consequences: {a.Consequences}"));
            sb.AppendLine(P(lang, $"Запит: {result.RequestId}", $"Запрос: {result.RequestId}", $"Request: {result.RequestId}"));
            sb.AppendLine(P(lang, $"Підтвердження діє до: {LocalTime(a.ExpiresAt)}", $"Подтверждение действует до: {LocalTime(a.ExpiresAt)}", $"Approval valid until: {LocalTime(a.ExpiresAt)}"));
        }
        else
        {
            sb.AppendLine(P(lang, $"Інструмент: {result.ToolId}", $"Инструмент: {result.ToolId}", $"Tool: {result.ToolId}"));
            sb.AppendLine(P(lang, $"Запит: {result.RequestId}", $"Запрос: {result.RequestId}", $"Request: {result.RequestId}"));
        }
        sb.AppendLine(P(lang,
            $"Напишіть «так» або «виконати», щоб підтвердити, або «ні» / «скасувати», щоб відхилити. Команди: /tools approve {result.RequestId} | /tools reject {result.RequestId}",
            $"Напишите «да» или «выполнить», чтобы подтвердить, или «нет» / «отменить», чтобы отклонить. Команды: /tools approve {result.RequestId} | /tools reject {result.RequestId}",
            $"Reply \"yes\" or \"run\" to approve, or \"no\" / \"cancel\" to reject. Commands: /tools approve {result.RequestId} | /tools reject {result.RequestId}"));
        return sb.ToString().TrimEnd();
    }

    public static string ResultText(ToolResult r, string? lang, bool includeData = true)
    {
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, "Результат виконання інструмента", "Результат выполнения инструмента", "Tool execution result"));
        sb.AppendLine(P(lang, $"Запит: {r.RequestId}", $"Запрос: {r.RequestId}", $"Request: {r.RequestId}"));
        sb.AppendLine(P(lang, $"Інструмент: {r.ToolId}", $"Инструмент: {r.ToolId}", $"Tool: {r.ToolId}"));
        sb.AppendLine(P(lang, $"Статус: {r.Status}", $"Статус: {r.Status}", $"Status: {r.Status}"));
        sb.AppendLine(P(lang, $"Успіх: {YesNo(r.Success, lang)}", $"Успех: {YesNo(r.Success, lang)}", $"Success: {YesNo(r.Success, lang)}"));
        if (!string.IsNullOrWhiteSpace(r.Message))
            sb.AppendLine(P(lang, $"Повідомлення: {r.Message}", $"Сообщение: {r.Message}", $"Message: {r.Message}"));
        if (!string.IsNullOrWhiteSpace(r.ErrorCode))
            sb.AppendLine(P(lang, $"Помилка: {r.ErrorCode}{(string.IsNullOrWhiteSpace(r.ErrorDetails) ? "" : " — " + r.ErrorDetails)}",
                $"Ошибка: {r.ErrorCode}{(string.IsNullOrWhiteSpace(r.ErrorDetails) ? "" : " — " + r.ErrorDetails)}",
                $"Error: {r.ErrorCode}{(string.IsNullOrWhiteSpace(r.ErrorDetails) ? "" : " — " + r.ErrorDetails)}"));
        if (r.DurationMs > 0)
            sb.AppendLine(P(lang, $"Тривалість: {r.DurationMs} мс", $"Длительность: {r.DurationMs} мс", $"Duration: {r.DurationMs} ms"));
        if (r.ApprovalRequired && r.Status == ToolExecutionStatuses.WaitingApproval)
            sb.AppendLine(P(lang, $"Очікує підтвердження (рівень {r.RiskLevel}); запит: {r.RequestId}",
                $"Ожидает подтверждения (уровень {r.RiskLevel}); запрос: {r.RequestId}",
                $"Waiting for approval (level {r.RiskLevel}); request: {r.RequestId}"));
        if (r.PartialChanges)
            sb.AppendLine(P(lang, "Увага: можливі часткові зміни (partial_changes).", "Внимание: возможны частичные изменения (partial_changes).", "Warning: partial changes are possible (partial_changes)."));
        if (includeData && r.Data is not null)
        {
            var formatted = FormatData(r.Data, lang);
            if (!string.IsNullOrWhiteSpace(formatted))
            {
                sb.AppendLine(P(lang, "Дані:", "Данные:", "Data:"));
                sb.AppendLine(formatted);
            }
        }
        return sb.ToString().TrimEnd();
    }

    public static string ApprovalOutcome(ToolResult r, string? lang)
    {
        if (r.Status == ToolExecutionStatuses.Succeeded)
        {
            var sb = new StringBuilder();
            sb.AppendLine(P(lang, $"Підтверджено. Інструмент {r.ToolId} виконано успішно (запит {r.RequestId}).",
                $"Подтверждено. Инструмент {r.ToolId} выполнен успешно (запрос {r.RequestId}).",
                $"Approved. Tool {r.ToolId} completed successfully (request {r.RequestId})."));
            if (!string.IsNullOrWhiteSpace(r.Message)) sb.AppendLine(r.Message);
            if (r.Data is not null)
            {
                var summary = DataSummary(r.Data, lang);
                if (!string.IsNullOrWhiteSpace(summary)) sb.AppendLine(summary);
                else
                {
                    var formatted = FormatData(r.Data, lang, 1500);
                    if (!string.IsNullOrWhiteSpace(formatted)) sb.AppendLine(formatted);
                }
            }
            return sb.ToString().TrimEnd();
        }
        if (r.Status == ToolExecutionStatuses.Rejected)
            return P(lang, $"Відхилено користувачем. Дію не виконано (запит {r.RequestId}, інструмент {r.ToolId}).",
                $"Отклонено пользователем. Действие не выполнено (запрос {r.RequestId}, инструмент {r.ToolId}).",
                $"Rejected by the user. The action was not performed (request {r.RequestId}, tool {r.ToolId}).");
        if (r.Status == ToolExecutionStatuses.Cancelled)
            return P(lang, $"Запит {r.RequestId} скасовано. {r.Message}",
                $"Запрос {r.RequestId} отменён. {r.Message}", $"Request {r.RequestId} cancelled. {r.Message}");
        if (r.ErrorCode == ToolErrorCodes.ApprovalExpired)
            return P(lang, $"Термін дії підтвердження минув. Дію не виконано (запит {r.RequestId}). Створіть новий запит.",
                $"Срок действия подтверждения истёк. Действие не выполнено (запрос {r.RequestId}). Создайте новый запрос.",
                $"The approval has expired. The action was not performed (request {r.RequestId}). Create a new request.");
        if (r.ErrorCode is ToolErrorCodes.ApprovalInvalid or ToolErrorCodes.ApprovalRejected)
            return P(lang, $"Підтвердження недійсне: {r.Message} (запит {r.RequestId})",
                $"Подтверждение недействительно: {r.Message} (запрос {r.RequestId})",
                $"Approval is not valid: {r.Message} (request {r.RequestId})");
        if (r.Status == ToolExecutionStatuses.TimedOut)
            return P(lang, $"Час виконання інструмента {r.ToolId} минув (запит {r.RequestId}). {r.Message}",
                $"Время выполнения инструмента {r.ToolId} истекло (запрос {r.RequestId}). {r.Message}",
                $"Tool {r.ToolId} timed out (request {r.RequestId}). {r.Message}");
        if (r.Status == ToolExecutionStatuses.Denied)
            return P(lang, $"Операцію заборонено політикою: {r.Message} ({r.ErrorCode ?? "DENIED"}, запит {r.RequestId})",
                $"Операция запрещена политикой: {r.Message} ({r.ErrorCode ?? "DENIED"}, запрос {r.RequestId})",
                $"The operation is denied by policy: {r.Message} ({r.ErrorCode ?? "DENIED"}, request {r.RequestId})");
        return P(lang, $"Інструмент {r.ToolId} не виконано (запит {r.RequestId}, статус {r.Status}): {r.Message}{(string.IsNullOrWhiteSpace(r.ErrorCode) ? "" : " [" + r.ErrorCode + "]")}",
            $"Инструмент {r.ToolId} не выполнен (запрос {r.RequestId}, статус {r.Status}): {r.Message}{(string.IsNullOrWhiteSpace(r.ErrorCode) ? "" : " [" + r.ErrorCode + "]")}",
            $"Tool {r.ToolId} was not executed (request {r.RequestId}, status {r.Status}): {r.Message}{(string.IsNullOrWhiteSpace(r.ErrorCode) ? "" : " [" + r.ErrorCode + "]")}");
    }

    /// <summary>Короткий фактичний підсумок даних (для чату після підтвердження).</summary>
    public static string DataSummary(JsonNode? data, string? lang)
    {
        if (data is not JsonObject obj) return "";
        if (obj.ContainsKey("fullPath") && obj.ContainsKey("bytes"))
            return P(lang,
                $"Файл: {Str(obj, "fullPath")}; розмір: {Str(obj, "bytes")} байт; створено: {YesNo(Str(obj, "created") == "true", lang)}; перезаписано: {YesNo(Str(obj, "overwritten") == "true", lang)}.",
                $"Файл: {Str(obj, "fullPath")}; размер: {Str(obj, "bytes")} байт; создан: {YesNo(Str(obj, "created") == "true", lang)}; перезаписан: {YesNo(Str(obj, "overwritten") == "true", lang)}.",
                $"File: {Str(obj, "fullPath")}; size: {Str(obj, "bytes")} bytes; created: {YesNo(Str(obj, "created") == "true", lang)}; overwritten: {YesNo(Str(obj, "overwritten") == "true", lang)}.");
        return "";
    }

    public static string ToolLine(ToolDescriptor d, string? lang)
    {
        var approval = d.RequiresApproval || d.RiskLevel == ToolRiskLevels.B ? P(lang, "так", "да", "yes") : P(lang, "ні", "нет", "no");
        return P(lang,
            $"• {d.ToolId} — {d.Name} [{d.Category}; ризик {d.RiskLevel}; {d.Availability}; підтвердження: {approval}]",
            $"• {d.ToolId} — {d.Name} [{d.Category}; риск {d.RiskLevel}; {d.Availability}; подтверждение: {approval}]",
            $"• {d.ToolId} — {d.Name} [{d.Category}; risk {d.RiskLevel}; {d.Availability}; approval: {approval}]");
    }

    public static string ListText(IReadOnlyList<ToolDescriptor> tools, string? lang)
    {
        if (tools.Count == 0)
            return P(lang, "Інструментів не знайдено.", "Инструменты не найдены.", "No tools found.");
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, $"Зареєстровані інструменти NOMAD ({tools.Count}):", $"Зарегистрированные инструменты NOMAD ({tools.Count}):", $"Registered NOMAD tools ({tools.Count}):"));
        foreach (var d in tools) sb.AppendLine(ToolLine(d, lang));
        sb.Append(P(lang, "Показано лише фактично зареєстровані інструменти; незареєстровані можливості не заявляються.",
            "Показаны только фактически зарегистрированные инструменты; незарегистрированные возможности не заявляются.",
            "Only actually registered tools are shown; unregistered capabilities are not claimed."));
        return sb.ToString().TrimEnd();
    }

    public static string InfoText(ToolDescriptor d, string? lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, $"Інструмент: {d.Name}", $"Инструмент: {d.Name}", $"Tool: {d.Name}"));
        sb.AppendLine($"Tool ID: {d.ToolId}");
        sb.AppendLine(P(lang, $"Версія: {d.Version}", $"Версия: {d.Version}", $"Version: {d.Version}"));
        sb.AppendLine(P(lang, $"Категорія: {d.Category}", $"Категория: {d.Category}", $"Category: {d.Category}"));
        sb.AppendLine(P(lang, $"Рівень ризику: {d.RiskLevel}; дозвіл: {d.Permission}; потребує підтвердження: {YesNo(d.RequiresApproval || d.RiskLevel == ToolRiskLevels.B, lang)}",
            $"Уровень риска: {d.RiskLevel}; разрешение: {d.Permission}; требует подтверждения: {YesNo(d.RequiresApproval || d.RiskLevel == ToolRiskLevels.B, lang)}",
            $"Risk level: {d.RiskLevel}; permission: {d.Permission}; requires approval: {YesNo(d.RequiresApproval || d.RiskLevel == ToolRiskLevels.B, lang)}"));
        sb.AppendLine(P(lang, $"Стан: {(d.Enabled ? "увімкнено" : "вимкнено")}; доступність: {d.Availability}; тайм-аут: {d.TimeoutMs} мс; платформа: {d.Platform}",
            $"Состояние: {(d.Enabled ? "включён" : "отключён")}; доступность: {d.Availability}; тайм-аут: {d.TimeoutMs} мс; платформа: {d.Platform}",
            $"State: {(d.Enabled ? "enabled" : "disabled")}; availability: {d.Availability}; timeout: {d.TimeoutMs} ms; platform: {d.Platform}"));
        sb.AppendLine(P(lang, $"Опис: {d.Description}", $"Описание: {d.Description}", $"Description: {d.Description}"));
        sb.AppendLine(P(lang, $"Можливості: {(d.Capabilities.Count == 0 ? "—" : string.Join(", ", d.Capabilities))}",
            $"Возможности: {(d.Capabilities.Count == 0 ? "—" : string.Join(", ", d.Capabilities))}",
            $"Capabilities: {(d.Capabilities.Count == 0 ? "—" : string.Join(", ", d.Capabilities))}"));
        sb.AppendLine(P(lang, "Параметри:", "Параметры:", "Parameters:"));
        if (d.InputSchema.Count == 0) sb.AppendLine("  —");
        foreach (var p in d.InputSchema)
        {
            var parts = new List<string> { $"{p.Name}: {p.Type}", p.Required ? P(lang, "обов'язковий", "обязательный", "required") : P(lang, "необов'язковий", "необязательный", "optional") };
            if (!string.IsNullOrWhiteSpace(p.Description)) parts.Add(p.Description!);
            if (p.Default is not null) parts.Add("default=" + p.Default);
            if (p.AllowedValues is { Count: > 0 }) parts.Add("allowed=" + string.Join("|", p.AllowedValues));
            if (p.MaxLength is int maxLength) parts.Add($"maxLength={maxLength}");
            if (p.Min is int min) parts.Add($"min={min}");
            if (p.Max is int max) parts.Add($"max={max}");
            sb.AppendLine("  • " + string.Join("; ", parts));
        }
        sb.AppendLine(P(lang, $"Формат результату: {(d.OutputSchema.Count == 0 ? "—" : string.Join(", ", d.OutputSchema))}",
            $"Формат результата: {(d.OutputSchema.Count == 0 ? "—" : string.Join(", ", d.OutputSchema))}",
            $"Output format: {(d.OutputSchema.Count == 0 ? "—" : string.Join(", ", d.OutputSchema))}"));
        if (d.Limits.Count > 0)
            sb.AppendLine(P(lang, $"Обмеження: {string.Join("; ", d.Limits)}", $"Ограничения: {string.Join("; ", d.Limits)}", $"Limits: {string.Join("; ", d.Limits)}"));
        sb.AppendLine(P(lang, $"Провайдер: {d.ProviderId} v{d.ProviderVersion}; дані: {string.Join(", ", d.InputDataTypes)} → {string.Join(", ", d.OutputDataTypes)}; режим: {d.ExecutionMode}; CPU: {YesNo(d.SupportsCpu, lang)}; RAM ~{d.EstimatedRamMb} МБ",
            $"Провайдер: {d.ProviderId} v{d.ProviderVersion}; данные: {string.Join(", ", d.InputDataTypes)} → {string.Join(", ", d.OutputDataTypes)}; режим: {d.ExecutionMode}; CPU: {YesNo(d.SupportsCpu, lang)}; RAM ~{d.EstimatedRamMb} МБ",
            $"Provider: {d.ProviderId} v{d.ProviderVersion}; data: {string.Join(", ", d.InputDataTypes)} → {string.Join(", ", d.OutputDataTypes)}; mode: {d.ExecutionMode}; CPU: {YesNo(d.SupportsCpu, lang)}; RAM ~{d.EstimatedRamMb} MB"));
        if (d.SensitiveResources.Count > 0 || d.RequiredPermissions.Count > 0 || d.RequiresPhysicalDevice)
            sb.AppendLine(P(lang, $"Чутливі ресурси: {(d.SensitiveResources.Count == 0 ? "—" : string.Join(", ", d.SensitiveResources))}; окремі дозволи: {(d.RequiredPermissions.Count == 0 ? "—" : string.Join(", ", d.RequiredPermissions))}; фізичний пристрій: {YesNo(d.RequiresPhysicalDevice, lang)}",
                $"Чувствительные ресурсы: {(d.SensitiveResources.Count == 0 ? "—" : string.Join(", ", d.SensitiveResources))}; отдельные разрешения: {(d.RequiredPermissions.Count == 0 ? "—" : string.Join(", ", d.RequiredPermissions))}; физическое устройство: {YesNo(d.RequiresPhysicalDevice, lang)}",
                $"Sensitive resources: {(d.SensitiveResources.Count == 0 ? "—" : string.Join(", ", d.SensitiveResources))}; separate permissions: {(d.RequiredPermissions.Count == 0 ? "—" : string.Join(", ", d.RequiredPermissions))}; physical device: {YesNo(d.RequiresPhysicalDevice, lang)}"));
        return sb.ToString().TrimEnd();
    }

    public static string StatusText(ToolBrokerStatus s, string? lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, "Tool Broker — стан модуля", "Tool Broker — состояние модуля", "Tool Broker — module state"));
        sb.AppendLine(P(lang, $"Статус: {s.Status}; увімкнено: {YesNo(s.Enabled, lang)}", $"Статус: {s.Status}; включён: {YesNo(s.Enabled, lang)}", $"Status: {s.Status}; enabled: {YesNo(s.Enabled, lang)}"));
        sb.AppendLine(P(lang, $"Інструментів зареєстровано: {s.ToolsRegistered}, увімкнено: {s.ToolsEnabled}",
            $"Инструментов зарегистрировано: {s.ToolsRegistered}, включено: {s.ToolsEnabled}",
            $"Tools registered: {s.ToolsRegistered}, enabled: {s.ToolsEnabled}"));
        sb.AppendLine(P(lang, $"Запитів усього: {s.RequestsTotal} (успішних {s.RequestsSucceeded}, помилок {s.RequestsFailed}, відмовлено {s.RequestsDenied}); очікують підтвердження: {s.PendingApprovals}; записів журналу: {s.HistoryEntries}",
            $"Запросов всего: {s.RequestsTotal} (успешных {s.RequestsSucceeded}, ошибок {s.RequestsFailed}, отклонено {s.RequestsDenied}); ожидают подтверждения: {s.PendingApprovals}; записей журнала: {s.HistoryEntries}",
            $"Requests total: {s.RequestsTotal} (succeeded {s.RequestsSucceeded}, failed {s.RequestsFailed}, denied {s.RequestsDenied}); pending approvals: {s.PendingApprovals}; journal entries: {s.HistoryEntries}"));
        sb.AppendLine(P(lang, $"Ліміти: тайм-аут {s.DefaultTimeoutMs} мс; паралельних виконань ≤ {s.MaxConcurrentExecutions}; текстовий файл ≤ {s.MaxTextFileSizeBytes} байт; елементів результату ≤ {s.MaxResultItems}",
            $"Лимиты: тайм-аут {s.DefaultTimeoutMs} мс; параллельных выполнений ≤ {s.MaxConcurrentExecutions}; текстовый файл ≤ {s.MaxTextFileSizeBytes} байт; элементов результата ≤ {s.MaxResultItems}",
            $"Limits: timeout {s.DefaultTimeoutMs} ms; concurrent executions ≤ {s.MaxConcurrentExecutions}; text file ≤ {s.MaxTextFileSizeBytes} bytes; result items ≤ {s.MaxResultItems}"));
        sb.AppendLine(P(lang, $"Робоча область файлів: {s.WorkspaceDir}; підтвердження для запису: {YesNo(s.RequireApprovalForWrites, lang)}; shell: {YesNo(s.AllowShell, lang)}; зовнішні програми: {YesNo(s.AllowExternalExecutables, lang)}; мережа: {YesNo(s.AllowNetwork, lang)}; сприйняття: {YesNo(s.AllowPerception, lang)}",
            $"Рабочая область файлов: {s.WorkspaceDir}; подтверждение для записи: {YesNo(s.RequireApprovalForWrites, lang)}; shell: {YesNo(s.AllowShell, lang)}; внешние программы: {YesNo(s.AllowExternalExecutables, lang)}; сеть: {YesNo(s.AllowNetwork, lang)}; восприятие: {YesNo(s.AllowPerception, lang)}",
            $"File workspace: {s.WorkspaceDir}; approval for writes: {YesNo(s.RequireApprovalForWrites, lang)}; shell: {YesNo(s.AllowShell, lang)}; external programs: {YesNo(s.AllowExternalExecutables, lang)}; network: {YesNo(s.AllowNetwork, lang)}; perception: {YesNo(s.AllowPerception, lang)}"));
        sb.AppendLine(P(lang, $"Провайдерів: {s.ProvidersRegistered}; можливостей: {s.CapabilitiesTotal} (доступно {s.CapabilitiesAvailable}, заблоковано {s.CapabilitiesBlocked}, заплановано {s.CapabilitiesPlanned})",
            $"Провайдеров: {s.ProvidersRegistered}; возможностей: {s.CapabilitiesTotal} (доступно {s.CapabilitiesAvailable}, заблокировано {s.CapabilitiesBlocked}, запланировано {s.CapabilitiesPlanned})",
            $"Providers: {s.ProvidersRegistered}; capabilities: {s.CapabilitiesTotal} (available {s.CapabilitiesAvailable}, blocked {s.CapabilitiesBlocked}, planned {s.CapabilitiesPlanned})"));
        if (!string.IsNullOrWhiteSpace(s.Detail)) sb.AppendLine(s.Detail);
        return sb.ToString().TrimEnd();
    }

    /// <summary>Доповнення Perception Readiness: текст /tools capabilities.</summary>
    public static string CapabilitiesText(IReadOnlyList<ToolCapabilityStatusInfo> list, string? lang)
    {
        if (list.Count == 0)
            return P(lang, "Можливостей не знайдено.", "Возможности не найдены.", "No capabilities found.");
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, $"Можливості NOMAD ({list.Count}): заплановано {list.Count(c => c.Status == ToolCapabilityStatuses.Planned)}, доступно {list.Count(c => c.Available)}, заблоковано {list.Count(c => c.Blocked)}",
            $"Возможности NOMAD ({list.Count}): запланировано {list.Count(c => c.Status == ToolCapabilityStatuses.Planned)}, доступно {list.Count(c => c.Available)}, заблокировано {list.Count(c => c.Blocked)}",
            $"NOMAD capabilities ({list.Count}): planned {list.Count(c => c.Status == ToolCapabilityStatuses.Planned)}, available {list.Count(c => c.Available)}, blocked {list.Count(c => c.Blocked)}"));
        foreach (var c in list)
        {
            var line = $"• {c.Capability} — {c.Status}";
            if (c.Planned) line += P(lang, " (заплановано)", " (запланировано)", " (planned)");
            if (c.Tools.Count > 0) line += $" · {P(lang, "інструменти", "инструменты", "tools")}: {string.Join(", ", c.Tools)}";
            if (c.Providers.Count > 0) line += $" · {P(lang, "провайдери", "провайдеры", "providers")}: {string.Join(", ", c.Providers)}";
            sb.AppendLine(line);
        }
        sb.Append(P(lang, "PLANNED означає, що можливість лише оголошена для майбутніх етапів і не реалізована; BLOCKED — інструмент зареєстровано, але політика його не дозволяє.",
            "PLANNED означает, что возможность только объявлена для будущих этапов и не реализована; BLOCKED — инструмент зарегистрирован, но политика его не разрешает.",
            "PLANNED means the capability is only announced for future stages and is not implemented; BLOCKED means a tool is registered but denied by policy."));
        return sb.ToString().TrimEnd();
    }

    /// <summary>Доповнення Perception Readiness: текст /tools providers.</summary>
    public static string ProvidersText(IReadOnlyList<ToolProviderDescriptor> list, string? lang)
    {
        if (list.Count == 0)
            return P(lang, "Провайдерів не зареєстровано.", "Провайдеры не зарегистрированы.", "No providers registered.");
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, $"Провайдери інструментів ({list.Count}):", $"Провайдеры инструментов ({list.Count}):", $"Tool providers ({list.Count}):"));
        foreach (var p in list)
        {
            var line = $"• {p.ProviderId} — {p.DisplayName} v{p.Version} [{p.Kind}; {p.Status}]";
            if (p.Capabilities.Count > 0) line += $" · {string.Join(", ", p.Capabilities)}";
            if (p.RequiresPhysicalDevice) line += P(lang, " · фізичний пристрій", " · физическое устройство", " · physical device");
            sb.AppendLine(line);
            if (!string.IsNullOrWhiteSpace(p.StatusDetail)) sb.AppendLine("  " + p.StatusDetail);
        }
        return sb.ToString().TrimEnd();
    }

    public static string RequestLine(ToolRequestRecord r, string? lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"• {r.RequestId} | {r.ToolId} | {r.Status} | {P(lang, "ризик", "риск", "risk")} {r.RiskLevel} | {r.Source} | {LocalTime(r.CreatedAt)}");
        if (!string.IsNullOrWhiteSpace(r.Message)) sb.AppendLine("  " + Truncate(r.Message, 300));
        if (!string.IsNullOrWhiteSpace(r.ErrorCode)) sb.AppendLine("  " + P(lang, "помилка", "ошибка", "error") + $": {r.ErrorCode}");
        if (r.Status == ToolExecutionStatuses.WaitingApproval && r.ApprovalExpiresAt is not null)
            sb.AppendLine("  " + P(lang, "підтвердити до", "подтвердить до", "approve before") + $": {LocalTime(r.ApprovalExpiresAt)}");
        if (r.Parameters.Count > 0)
        {
            sb.AppendLine("  " + P(lang, "параметри:", "параметры:", "parameters:"));
            var formatted = FormatData(ToolParameters.MaskSecrets(r.Parameters), lang, 300) ?? "";
            foreach (var line in formatted.Split('\n'))
                sb.AppendLine("    " + line.TrimEnd('\r'));
        }
        return sb.ToString().TrimEnd();
    }

    public static string RequestsText(IReadOnlyList<ToolRequestRecord> list, string? lang, string? title = null)
    {
        if (list.Count == 0)
            return title ?? P(lang, "Запитів не знайдено.", "Запросы не найдены.", "No requests found.");
        var sb = new StringBuilder();
        sb.AppendLine((title ?? P(lang, "Запити Tool Broker", "Запросы Tool Broker", "Tool Broker requests")) + $" ({list.Count}):");
        foreach (var r in list) sb.AppendLine(RequestLine(r, lang));
        return sb.ToString().TrimEnd();
    }

    public static string HistoryText(IReadOnlyList<ToolExecutionLogEntry> list, string? lang)
    {
        if (list.Count == 0)
            return P(lang, "Журнал виконань порожній.", "Журнал выполнений пуст.", "The execution journal is empty.");
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, $"Журнал Tool Broker ({list.Count}):", $"Журнал Tool Broker ({list.Count}):", $"Tool Broker journal ({list.Count}):"));
        foreach (var e in list)
        {
            var line = $"#{e.Id} | {LocalTime(e.OccurredAt)} | {e.Event} | {e.ToolId ?? "—"} | {e.RequestId ?? "—"}";
            if (!string.IsNullOrWhiteSpace(e.Status)) line += $" | {e.Status}";
            if (e.DurationMs > 0) line += $" | {e.DurationMs} мс";
            if (!string.IsNullOrWhiteSpace(e.ErrorCode)) line += $" | {e.ErrorCode}";
            if (!string.IsNullOrWhiteSpace(e.Source)) line += $" | {e.Source}";
            sb.AppendLine(line);
        }
        return sb.ToString().TrimEnd();
    }

    public static string SystemInfoText(ToolResult r, string? lang)
    {
        if (!r.Success || r.Data is not JsonObject d) return ApprovalOutcome(r, lang);
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, "Операційна система (фактичні дані з system.info):", "Операционная система (фактические данные из system.info):", "Operating system (actual data from system.info):"));
        sb.AppendLine($"  {P(lang, "ОС", "ОС", "OS")}: {Str(d, "osDescription")} ({Str(d, "os")}), {P(lang, "версія", "версия", "version")} {Str(d, "osVersion")}");
        sb.AppendLine($"  {P(lang, "Архітектура", "Архитектура", "Architecture")}: {Str(d, "architecture")} ({P(lang, "процес", "процесс", "process")} {Str(d, "processArchitecture")})");
        sb.AppendLine($"  {P(lang, "Логічних процесорів", "Логических процессоров", "Logical processors")}: {Str(d, "processors")}");
        sb.AppendLine($"  RAM: {Str(d, "totalRamMb")} {P(lang, "МБ", "МБ", "MB")}");
        sb.AppendLine($"  NOMAD: {Str(d, "nomadVersion")} ({Str(d, "nomadRevision")}); {Str(d, "runtimeVersion")}");
        sb.AppendLine(P(lang, $"Джерело: фактичний результат інструмента system.info (запит {r.RequestId}).",
            $"Источник: фактический результат инструмента system.info (запрос {r.RequestId}).",
            $"Source: actual result of tool system.info (request {r.RequestId})."));
        return sb.ToString().TrimEnd();
    }

    public static string SystemResourcesText(ToolResult r, string? lang)
    {
        if (!r.Success || r.Data is not JsonObject d) return ApprovalOutcome(r, lang);
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, "Ресурси системи (фактичні дані з system.resources):", "Ресурсы системы (фактические данные из system.resources):", "System resources (actual data from system.resources):"));
        sb.AppendLine(P(lang, $"  CPU процесу NOMAD: {Str(d, "processCpuPercent")}% (замір {Str(d, "cpuSampleMs")} мс, логічних ядер: {Str(d, "logicalCores")})",
            $"  CPU процесса NOMAD: {Str(d, "processCpuPercent")}% (замер {Str(d, "cpuSampleMs")} мс, логических ядер: {Str(d, "logicalCores")})",
            $"  NOMAD process CPU: {Str(d, "processCpuPercent")}% (sample {Str(d, "cpuSampleMs")} ms, logical cores: {Str(d, "logicalCores")})"));
        sb.AppendLine(P(lang, $"  RAM: вільно {Str(d, "availableRamMb")} МБ із {Str(d, "totalRamMb")} МБ; пам'ять процесу NOMAD: {Str(d, "processMemoryMb")} МБ",
            $"  RAM: свободно {Str(d, "availableRamMb")} МБ из {Str(d, "totalRamMb")} МБ; память процесса NOMAD: {Str(d, "processMemoryMb")} МБ",
            $"  RAM: available {Str(d, "availableRamMb")} MB of {Str(d, "totalRamMb")} MB; NOMAD process memory: {Str(d, "processMemoryMb")} MB"));
        var free = Str(d, "nomadDiskFreeGb") ?? "—";
        var total = Str(d, "nomadDiskTotalGb") ?? "—";
        sb.AppendLine(P(lang, $"  Диск кореня NOMAD: вільно {free} ГБ із {total} ГБ", $"  Диск корня NOMAD: свободно {free} ГБ из {total} ГБ", $"  NOMAD root volume: {free} GB free of {total} GB"));
        sb.AppendLine(P(lang, $"Джерело: фактичний результат інструмента system.resources (запит {r.RequestId}).",
            $"Источник: фактический результат инструмента system.resources (запрос {r.RequestId}).",
            $"Source: actual result of tool system.resources (request {r.RequestId})."));
        return sb.ToString().TrimEnd();
    }

    public static string SystemTimeText(ToolResult r, string? lang)
    {
        if (!r.Success || r.Data is not JsonObject d) return ApprovalOutcome(r, lang);
        return P(lang,
            $"Локальний час: {Str(d, "localDate")} {Str(d, "localTime")} ({Str(d, "timeZone")}, {Str(d, "utcOffset")}); UTC: {Str(d, "utc")}.\nДжерело: фактичний результат інструмента system.time (запит {r.RequestId}).",
            $"Локальное время: {Str(d, "localDate")} {Str(d, "localTime")} ({Str(d, "timeZone")}, {Str(d, "utcOffset")}); UTC: {Str(d, "utc")}.\nИсточник: фактический результат инструмента system.time (запрос {r.RequestId}).",
            $"Local time: {Str(d, "localDate")} {Str(d, "localTime")} ({Str(d, "timeZone")}, {Str(d, "utcOffset")}); UTC: {Str(d, "utc")}.\nSource: actual result of tool system.time (request {r.RequestId}).");
    }

    public static string ToolsListReply(ToolResult r, string? lang)
    {
        if (!r.Success || r.Data is not JsonObject d || d["tools"] is not JsonArray arr)
            return ApprovalOutcome(r, lang);
        var sb = new StringBuilder();
        sb.AppendLine(P(lang, $"Доступні інструменти NOMAD (зареєстровано {Str(d, "total")}, показано {arr.Count}):",
            $"Доступные инструменты NOMAD (зарегистрировано {Str(d, "total")}, показано {arr.Count}):",
            $"Available NOMAD tools ({Str(d, "total")} registered, {arr.Count} shown):"));
        foreach (var item in arr)
        {
            if (item is not JsonObject t) continue;
            var approval = Str(t, "requiresApproval") == "true" ? P(lang, "так", "да", "yes") : P(lang, "ні", "нет", "no");
            sb.AppendLine(P(lang,
                $"• {Str(t, "toolId")} — {Str(t, "name")} [{Str(t, "category")}; ризик {Str(t, "riskLevel")}; {Str(t, "availability")}; підтвердження: {approval}]",
                $"• {Str(t, "toolId")} — {Str(t, "name")} [{Str(t, "category")}; риск {Str(t, "riskLevel")}; {Str(t, "availability")}; подтверждение: {approval}]",
                $"• {Str(t, "toolId")} — {Str(t, "name")} [{Str(t, "category")}; risk {Str(t, "riskLevel")}; {Str(t, "availability")}; approval: {approval}]"));
        }
        sb.Append(P(lang, $"Показано лише фактично зареєстровані інструменти (запит {r.RequestId}); деталі: /tools info <tool-id>.",
            $"Показаны только фактически зарегистрированные инструменты (запрос {r.RequestId}); детали: /tools info <tool-id>.",
            $"Only actually registered tools are shown (request {r.RequestId}); details: /tools info <tool-id>."));
        return sb.ToString().TrimEnd();
    }

    // ==================== ADVANCED-01F: файлові та архівні результати для чату ====================

    public static string FsResultText(ToolResult r, string? lang)
    {
        if (!r.Success || r.Data is not JsonObject d) return ApprovalOutcome(r, lang);
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(r.Message)) sb.AppendLine(r.Message);
        switch (r.ToolId)
        {
            case "filesystem.list":
            case "filesystem.search":
                AppendFsItems(sb, d, lang);
                break;
            case "filesystem.duplicates":
                AppendDuplicateGroups(sb, d, lang);
                break;
            case "filesystem.compare":
                AppendCompare(sb, d, lang);
                break;
            case "archive.list":
                AppendArchiveEntries(sb, d, lang);
                break;
            case "archive.capabilities":
                AppendArchiveCapabilities(sb, d, lang);
                break;
        }
        sb.Append(P(lang, $"Джерело: фактичний результат інструмента {r.ToolId} (запит {r.RequestId}).",
            $"Источник: фактический результат инструмента {r.ToolId} (запрос {r.RequestId}).",
            $"Source: actual result of tool {r.ToolId} (request {r.RequestId})."));
        return sb.ToString().TrimEnd();
    }

    private static void AppendFsItems(StringBuilder sb, JsonObject d, string? lang)
    {
        if (d["items"] is not JsonArray items) return;
        if (items.Count == 0)
        {
            sb.AppendLine(P(lang, "Елементів не знайдено.", "Элементы не найдены.", "No items found."));
            return;
        }
        var shown = 0;
        foreach (var item in items)
        {
            if (item is not JsonObject o) continue;
            if (shown >= 50) break;
            var path = Str(o, "path") ?? Str(o, "name") ?? "—";
            var isDir = Str(o, "type") == "directory";
            var size = Str(o, "sizeBytes");
            var line = P(lang, "• ", "• ", "• ") + path + (isDir ? P(lang, " (папка)", " (папка)", " (folder)") : size is null ? "" : $" ({size} {P(lang, "байт", "байт", "bytes")})");
            sb.AppendLine(line);
            shown++;
        }
        if (items.Count > shown)
            sb.AppendLine(P(lang, $"… показано {shown} із {items.Count}.",
                $"… показано {shown} из {items.Count}.", $"… {shown} of {items.Count} shown."));
    }

    private static void AppendDuplicateGroups(StringBuilder sb, JsonObject d, string? lang)
    {
        if (d["groups"] is not JsonArray groups) return;
        if (groups.Count == 0)
        {
            sb.AppendLine(P(lang, "Груп дублікатів не знайдено. Файли не змінювалися.",
                "Групп дубликатов не найдено. Файлы не изменялись.",
                "No duplicate groups found. Files were not modified."));
            return;
        }
        var shown = 0;
        foreach (var g in groups)
        {
            if (g is not JsonObject o) continue;
            if (shown >= 20) break;
            var files = (o["files"] as JsonArray)?.Select(f => f?.GetValue<string>() ?? "").Where(f => f.Length > 0).ToList() ?? new List<string>();
            sb.AppendLine(P(lang,
                $"• група {shown + 1}: {Str(o, "count") ?? files.Count.ToString()} файл(ів), {Str(o, "sizeBytes") ?? "?"} байт, SHA-256 {Truncate(Str(o, "hash"), 16)}…",
                $"• группа {shown + 1}: {Str(o, "count") ?? files.Count.ToString()} файл(ов), {Str(o, "sizeBytes") ?? "?"} байт, SHA-256 {Truncate(Str(o, "hash"), 16)}…",
                $"• group {shown + 1}: {Str(o, "count") ?? files.Count.ToString()} file(s), {Str(o, "sizeBytes") ?? "?"} bytes, SHA-256 {Truncate(Str(o, "hash"), 16)}…"));
            foreach (var f in files.Take(10)) sb.AppendLine("  – " + f);
            shown++;
        }
        if (groups.Count > shown)
            sb.AppendLine(P(lang, $"… показано {shown} із {groups.Count} груп.", $"… показано {shown} из {groups.Count} групп.", $"… {shown} of {groups.Count} groups shown."));
        sb.AppendLine(P(lang, "Дублікати не видалялися автоматично.", "Дубликаты не удалялись автоматически.", "Duplicates were not deleted automatically."));
    }

    private static void AppendCompare(StringBuilder sb, JsonObject d, string? lang)
    {
        if (d["summary"] is JsonObject s)
        {
            sb.AppendLine(P(lang,
                $"Однакові: {Str(s, "identical")}; інший розмір: {Str(s, "differentSize")}; інший хеш: {Str(s, "differentHash")}; інша дата: {Str(s, "differentModified")}; лише в першій: {Str(s, "onlyInFirst")}; лише в другій: {Str(s, "onlyInSecond")}.",
                $"Одинаковые: {Str(s, "identical")}; другой размер: {Str(s, "differentSize")}; другой хеш: {Str(s, "differentHash")}; другая дата: {Str(s, "differentModified")}; только в первой: {Str(s, "onlyInFirst")}; только во второй: {Str(s, "onlyInSecond")}.",
                $"Identical: {Str(s, "identical")}; different size: {Str(s, "differentSize")}; different hash: {Str(s, "differentHash")}; different mtime: {Str(s, "differentModified")}; only in first: {Str(s, "onlyInFirst")}; only in second: {Str(s, "onlyInSecond")}."));
        }
        foreach (var (key, label) in new[]
                 {
                     ("onlyInFirst", P(lang, "Лише в першій", "Только в первой", "Only in first")),
                     ("onlyInSecond", P(lang, "Лише в другій", "Только во второй", "Only in second")),
                     ("differentHash", P(lang, "Інший хеш", "Другой хеш", "Different hash")),
                     ("differentSize", P(lang, "Інший розмір", "Другой размер", "Different size")),
                     ("differentModified", P(lang, "Інша дата", "Другая дата", "Different mtime"))
                 })
        {
            if (d[key] is not JsonArray arr || arr.Count == 0) continue;
            sb.AppendLine(label + ":");
            foreach (var item in arr.Take(20)) sb.AppendLine("  – " + item);
            if (arr.Count > 20) sb.AppendLine("  …");
        }
        sb.AppendLine(P(lang, "Порівняння лише звіт; синхронізація не виконувалася.",
            "Сравнение — только отчёт; синхронизация не выполнялась.",
            "Comparison is a report only; no synchronization was performed."));
    }

    private static void AppendArchiveEntries(StringBuilder sb, JsonObject d, string? lang)
    {
        if (d["entries"] is not JsonArray entries) return;
        var shown = 0;
        foreach (var item in entries)
        {
            if (item is not JsonObject o) continue;
            if (shown >= 50) break;
            var name = Str(o, "name") ?? "—";
            var isDir = Str(o, "type") == "directory";
            sb.AppendLine("• " + name + (isDir ? "/" : $" ({Str(o, "sizeBytes") ?? "0"} {P(lang, "байт", "байт", "bytes")})"));
            shown++;
        }
        if (entries.Count > shown || (int.TryParse(Str(d, "totalEntries"), out var total) && total > shown))
            sb.AppendLine(P(lang, "… список записів обрізано лімітом.", "… список записей обрезан лимитом.", "… entry list truncated by limit."));
        if (d["warnings"] is JsonArray warnings)
            foreach (var w in warnings)
                sb.AppendLine("⚠ " + w);
    }

    private static void AppendArchiveCapabilities(StringBuilder sb, JsonObject d, string? lang)
    {
        if (d["formats"] is not JsonArray formats) return;
        foreach (var item in formats)
        {
            if (item is not JsonObject o) continue;
            var available = Str(o, "available") == "true";
            var fmt = Str(o, "format") ?? "?";
            var note = Str(o, "note");
            sb.AppendLine($"• {fmt}: {Str(o, "status") ?? (available ? "AVAILABLE" : "UNAVAILABLE")}{(string.IsNullOrWhiteSpace(note) ? "" : " — " + note)}");
        }
    }
}
