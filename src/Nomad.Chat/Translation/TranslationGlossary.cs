using System.Text;
using System.Text.Json;
using Nomad.Core.Logging;

namespace Nomad.Chat.Translation;

public sealed record GlossaryEntry(string Source, IReadOnlyDictionary<string, string> Translations);

/// <summary>
/// Локальний термінологічний словник TRANSLATION ENGINE (§10). Зберігається у звичайному JSON
/// (за замовчуванням config/translation-glossary.json), редагується користувачем без перекомпіляції.
/// Словник лише захищає терміни та підставляє узгоджений відповідник; це не база знань.
/// </summary>
public sealed class TranslationGlossary
{
    public const int MaxEntries = 2000;
    private const int MaxTermLength = 160;
    private static readonly string[] KnownLanguages = { ChatLanguages.Ukrainian, ChatLanguages.Russian, ChatLanguages.English };

    public static TranslationGlossary Empty { get; } = new(Array.Empty<GlossaryEntry>());

    public IReadOnlyList<GlossaryEntry> Entries { get; }
    public int Count => Entries.Count;

    public TranslationGlossary(IReadOnlyList<GlossaryEntry> entries) => Entries = entries;

    /// <summary>Завантажує словник із файлу. Пошкоджений або відсутній файл не аварійно зупиняє NOMAD.</summary>
    public static TranslationGlossary Load(string? fullPath, INomadLog? log = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath)) return Empty;
        try
        {
            var json = File.ReadAllText(fullPath, Encoding.UTF8);
            var glossary = Parse(json);
            log?.Info("translation", $"Термінологічний словник завантажено: записів {glossary.Count}.");
            return glossary;
        }
        catch (Exception ex)
        {
            log?.Warn("translation", $"Не вдалося завантажити термінологічний словник ({ex.GetType().Name}): {ex.Message}");
            return Empty;
        }
    }

    public static TranslationGlossary Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return Empty;
        if (!doc.RootElement.TryGetProperty("entries", out var entriesEl) || entriesEl.ValueKind != JsonValueKind.Array)
            return Empty;

        var list = new List<GlossaryEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in entriesEl.EnumerateArray())
        {
            if (list.Count >= MaxEntries) break;
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("source", out var srcEl) || srcEl.ValueKind != JsonValueKind.String) continue;
            var source = (srcEl.GetString() ?? "").Trim();
            if (source.Length == 0 || source.Length > MaxTermLength) continue;
            if (!seen.Add(source)) continue;
            if (!item.TryGetProperty("translations", out var trEl) || trEl.ValueKind != JsonValueKind.Object) continue;

            var translations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var lang in KnownLanguages)
            {
                if (!trEl.TryGetProperty(lang, out var val) || val.ValueKind != JsonValueKind.String) continue;
                var t = (val.GetString() ?? "").Trim();
                if (t.Length == 0 || t.Length > MaxTermLength) continue;
                translations[lang] = t;
            }
            if (translations.Count == 0) continue;
            list.Add(new GlossaryEntry(source, translations));
        }
        return new TranslationGlossary(list);
    }

    /// <summary>
    /// Повертає пари «вихідний термін → цільовий термін» для напрямку source → target.
    /// Підтримує прямий (en → uk/ru), зворотний (uk/ru → en) і міжслов'янський (uk ↔ ru) напрямки.
    /// </summary>
    public IReadOnlyDictionary<string, string> BuildTermMap(string sourceLanguage, string targetLanguage)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Entries.Count == 0 || sourceLanguage == targetLanguage) return map;
        if (!KnownLanguages.Contains(sourceLanguage) || !KnownLanguages.Contains(targetLanguage)) return map;

        foreach (var entry in Entries)
        {
            string? targetTerm;
            if (entry.Translations.TryGetValue(targetLanguage, out var tr)) targetTerm = tr;
            else if (targetLanguage == ChatLanguages.English) targetTerm = entry.Source;
            else continue;

            string? sourceTerm;
            if (sourceLanguage == ChatLanguages.English) sourceTerm = entry.Source;
            else if (entry.Translations.TryGetValue(sourceLanguage, out var sr)) sourceTerm = sr;
            else continue;

            if (string.IsNullOrWhiteSpace(sourceTerm) || string.IsNullOrWhiteSpace(targetTerm)) continue;
            if (string.Equals(sourceTerm.Trim(), targetTerm.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (!map.ContainsKey(sourceTerm.Trim())) map[sourceTerm.Trim()] = targetTerm.Trim();
        }
        return map;
    }
}
