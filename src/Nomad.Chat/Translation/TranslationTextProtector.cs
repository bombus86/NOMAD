using System.Text;
using System.Text.RegularExpressions;

namespace Nomad.Chat.Translation;

public sealed record ProtectedFragment(int Index, string Original, string RestoreText, string Kind);

public sealed class ProtectedTranslationText
{
    private readonly IReadOnlyList<ProtectedFragment> _fragments;

    public string Text { get; }
    public IReadOnlyList<ProtectedFragment> Fragments => _fragments;
    public int FragmentCount => _fragments.Count;

    internal ProtectedTranslationText(string text, IReadOnlyList<ProtectedFragment> fragments)
    {
        Text = text;
        _fragments = fragments;
    }

    /// <summary>
    /// Відновлює захищені фрагменти у перекладі. Повертає індекси фрагментів, які були втрачені
    /// рушієм (після перекладу вони не знайдені) — це ознака неуспішного результату (§9.2).
    /// </summary>
    public string Restore(string? translated, out IReadOnlyList<int> lostIndices)
    {
        var input = translated ?? "";
        var seen = new HashSet<int>();
        var sb = new StringBuilder(input.Length + 32);
        var pos = 0;
        foreach (Match m in TranslationTextProtector.PlaceholderRegex.Matches(input))
        {
            sb.Append(input, pos, m.Index - pos);
            if (int.TryParse(m.Groups[1].Value, out var idx) && idx >= 0 && idx < _fragments.Count)
            {
                seen.Add(idx);
                sb.Append(_fragments[idx].RestoreText);
            }
            else
            {
                sb.Append(m.Value);
            }
            pos = m.Index + m.Length;
        }
        sb.Append(input, pos, input.Length - pos);
        var lost = new List<int>();
        for (var i = 0; i < _fragments.Count; i++)
            if (!seen.Contains(i)) lost.Add(i);
        lostIndices = lost;
        return sb.ToString();
    }
}

/// <summary>
/// Захист фрагментів під час перекладу (§9, §9.1, §10): код, команди, шляхи, URL, IP/MAC,
/// версії, числа з одиницями, технічні ідентифікатори, шаблонні плейсхолдери та терміни словника
/// замінюються службовими маркерами [[NOMAD_PH_n]], а після перекладу відновлюються без змін
/// (терміни словника — узгодженим цільовим відповідником).
/// </summary>
public sealed class TranslationTextProtector
{
    public const string PlaceholderPrefix = "[[NOMAD_PH_";

    public static readonly Regex PlaceholderRegex = new(@"\[\[\s*NOMAD_PH_(\d+)\s*\]\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex GlossarySplitRegex = new(@"\s+", RegexOptions.Compiled);

    private readonly TranslationGlossary _glossary;
    private readonly bool _preserveCode;
    private readonly bool _preserveFormatting;
    private readonly Regex? _spanRegex;

    public TranslationTextProtector(TranslationGlossary glossary, bool preserveCode = true, bool preserveFormatting = true)
    {
        _glossary = glossary;
        _preserveCode = preserveCode;
        _preserveFormatting = preserveFormatting;
        _spanRegex = BuildSpanRegex(preserveCode, preserveFormatting);
    }

    public ProtectedTranslationText Protect(string text, string sourceLanguage, string targetLanguage)
    {
        var fragments = new List<ProtectedFragment>();
        var next = 0;

        string withPlaceholders;
        if (_spanRegex is not null && text.Length > 0)
        {
            withPlaceholders = _spanRegex.Replace(text, m =>
            {
                var kind = KindOf(m);
                var idx = next++;
                fragments.Add(new ProtectedFragment(idx, m.Value, m.Value, kind));
                return PlaceholderPrefix + idx + "]]";
            });
        }
        else
        {
            withPlaceholders = text;
        }

        var termMap = _glossary.BuildTermMap(sourceLanguage, targetLanguage);
        if (termMap.Count > 0)
            withPlaceholders = ApplyGlossary(withPlaceholders, termMap, fragments, ref next);

        return new ProtectedTranslationText(withPlaceholders, fragments);
    }

    private static string ApplyGlossary(string text, IReadOnlyDictionary<string, string> termMap,
        List<ProtectedFragment> fragments, ref int next)
    {
        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (src, tgt) in termMap)
        {
            var key = NormalizeTerm(src);
            if (key.Length > 0 && !normalized.ContainsKey(key)) normalized[key] = tgt;
        }
        if (normalized.Count == 0) return text;

        var terms = normalized.Keys.OrderByDescending(k => k.Length).Select(EscapeTerm);
        var pattern = @"(?<![\p{L}])(?:" + string.Join("|", terms) + @")(?![\p{L}])";
        var regex = new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        var sb = new StringBuilder(text.Length);
        var pos = 0;
        var counter = next;
        foreach (Match ph in PlaceholderRegex.Matches(text))
        {
            sb.Append(ReplaceGap(text[pos..ph.Index]));
            sb.Append(ph.Value);
            pos = ph.Index + ph.Length;
        }
        sb.Append(ReplaceGap(text[pos..]));
        next = counter;
        return sb.ToString();

        string ReplaceGap(string gap)
        {
            if (gap.Length == 0) return gap;
            return regex.Replace(gap, m =>
            {
                if (!normalized.TryGetValue(NormalizeTerm(m.Value), out var target)) return m.Value;
                var idx = counter++;
                fragments.Add(new ProtectedFragment(idx, m.Value, target, "glossary"));
                return PlaceholderPrefix + idx + "]]";
            });
        }
    }

    private static string NormalizeTerm(string value) =>
        GlossarySplitRegex.Replace((value ?? "").Trim().ToLowerInvariant().Replace('’', '\''), " ");

    private static string EscapeTerm(string normalizedTerm)
    {
        var parts = normalizedTerm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(@"\s+", parts.Select(p => Regex.Escape(p).Replace("'", "['’]")));
    }

    private static string KindOf(Match m)
    {
        foreach (var name in new[]
                 {
                     "fence", "inline", "url", "email", "winpath", "unixpath", "ipv4", "mac", "ipv6",
                     "version", "template", "numberunit", "number", "dotted", "snake", "camel", "pascal",
                     "flag", "func", "htmltag"
                 })
        {
            if (m.Groups[name].Success) return name;
        }
        return "span";
    }

    private static Regex? BuildSpanRegex(bool preserveCode, bool preserveFormatting)
    {
        var groups = new List<string>();
        void Add(string name, string pattern) => groups.Add($"(?<{name}>{pattern})");

        // Завжди захищаємо URL, e-mail, IP/MAC, версії, числа, шаблони: це безпечно й потрібно за §9.
        Add("url", @"\b(?:https?://|www\.)[^\s<>""']+");
        Add("email", @"\b[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}\b");
        Add("winpath", @"(?:[A-Za-z]:\\|\\\\[A-Za-z0-9_.-]+\\)[^\s""'<>|]+");
        Add("unixpath", @"(?<![\p{L}\d])/(?:[\w.-]+/)+[\w.-]+");
        Add("ipv4", @"\b(?:\d{1,3}\.){3}\d{1,3}\b");
        Add("mac", @"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b");
        Add("ipv6", @"\b(?:[0-9A-Fa-f]{1,4}:){2,7}[0-9A-Fa-f]{0,4}\b");
        Add("version", @"\bv?\d+(?:\.\d+){1,3}(?:[-+][\w.-]+)?\b");
        Add("template", @"\{[A-Za-z0-9_]*\}|\$[A-Za-z_][A-Za-z0-9_]*|%[0-9]*\$?[sd]|@[A-Za-z_][A-Za-z0-9_]*");
        Add("numberunit", @"\b\d+(?:[.,]\d+)?\s?(?:GB/s|MB/s|GB|MB|KB|TB|GHz|MHz|ms|min|kg|km|cm|mm|°C|°F|%|V|W|A)\b");
        Add("number", @"(?<![\p{L}\d])\d+(?:[.,]\d+)*(?![\p{L}\d])");

        if (preserveCode || preserveFormatting)
            Add("fence", "```[\\s\\S]*?```");

        if (preserveCode)
        {
            Add("inline", "`[^`\\r\\n]+`");
            Add("dotted", @"\b[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)+\b");
            Add("snake", @"\b[a-z][a-z0-9]*(?:_[a-z0-9]+)+\b");
            Add("camel", @"\b[a-z]+[A-Z][A-Za-z0-9]*\b");
            Add("pascal", @"\b[A-Z][a-z0-9]+(?:[A-Z][a-z0-9]+)+\b");
            Add("flag", @"(?<![\p{L}\w])--?[A-Za-z][A-Za-z0-9-]*\b");
            Add("func", @"\b[A-Za-z_][A-Za-z0-9_]*\(\)");
        }

        if (preserveFormatting)
            Add("htmltag", @"</?[A-Za-z][^>\r\n]*>");

        if (groups.Count == 0) return null;
        return new Regex(string.Join("|", groups), RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }
}
