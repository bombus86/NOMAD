using System.Text;
using System.Text.RegularExpressions;

namespace Nomad.Chat.Translation;

/// <summary>
/// Контрольоване розділення великих текстів на логічні фрагменти (§18).
/// Пріоритет: розділи/абзаци → речення → слова. Склеювання фрагментів без роздільників
/// точно відтворює оригінал; захищені фрагменти (маркери [[NOMAD_PH_n]]) не розриваються,
/// бо не містять пробілів і переносів рядків.
/// </summary>
public static class TranslationTextChunker
{
    private static readonly Regex ParagraphSeparator = new(@"\r?\n[ \t]*\r?\n", RegexOptions.Compiled);
    private static readonly Regex SentenceSeparator = new(@"(?<=[.!?…;:])\s+", RegexOptions.Compiled);
    private static readonly Regex WordSeparator = new(@"\s+", RegexOptions.Compiled);

    public static IReadOnlyList<string> Split(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
        if (maxChars < 16) maxChars = 16;
        if (text.Length <= maxChars) return new[] { text };

        var units = SplitKeeping(text, ParagraphSeparator);
        units = ExpandOversized(units, maxChars, SentenceSeparator);
        units = ExpandOversized(units, maxChars, WordSeparator);

        var chunks = new List<string>();
        var sb = new StringBuilder();
        foreach (var unit in units)
        {
            if (sb.Length > 0 && sb.Length + unit.Length > maxChars)
            {
                chunks.Add(sb.ToString());
                sb.Clear();
            }
            sb.Append(unit);
            if (sb.Length >= maxChars)
            {
                chunks.Add(sb.ToString());
                sb.Clear();
            }
        }
        if (sb.Length > 0) chunks.Add(sb.ToString());
        return chunks;
    }

    private static List<string> ExpandOversized(List<string> units, int maxChars, Regex separator)
    {
        var result = new List<string>(units.Count);
        foreach (var unit in units)
        {
            if (unit.Length <= maxChars)
            {
                result.Add(unit);
                continue;
            }
            var parts = SplitKeeping(unit, separator);
            if (parts.Count <= 1)
            {
                result.Add(unit);
                continue;
            }
            result.AddRange(parts);
        }
        return result;
    }

    /// <summary>Розбиває текст на одиниці, приєднуючи роздільник до попередньої одиниці; конкатенація = оригінал.</summary>
    private static List<string> SplitKeeping(string text, Regex separator)
    {
        var parts = new List<string>();
        var last = 0;
        foreach (Match m in separator.Matches(text))
        {
            if (m.Index < last || m.Length == 0) continue;
            var end = m.Index + m.Length;
            parts.Add(text[last..end]);
            last = end;
        }
        if (last < text.Length) parts.Add(text[last..]);
        return parts;
    }
}
