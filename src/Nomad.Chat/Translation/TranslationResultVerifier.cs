using System.Text.RegularExpressions;

namespace Nomad.Chat.Translation;

/// <summary>
/// Результат перевірки відповіді рушія перекладу (§6 крок 8 «Перевірити результат», §9.2).
/// Ok=false означає, що результат не можна приймати без повторної спроби/коригування.
/// </summary>
public sealed record OutputVerification(bool Ok, string Status, string Reason, string? Correction);

/// <summary>
/// Перевірка результату рушія перекладу:
/// 1) усі захищені фрагменти (маркери [[NOMAD_PH_n]]) вихідного фрагмента присутні у відповіді;
/// 2) мова виводу відповідає цільовій (скрипт + детермінований Language Detector; для uk/ru — кирилиця,
///    для en — латиниця; впевнене визначення іншої підтримуваної мови — помилка).
/// Перевірка не є статистичною й не вигадує переклад: за невідповідності Router виконує одну повторну
/// спробу з коригуванням, а якщо і вона невдала — повертає контрольовану помилку.
/// </summary>
public static class TranslationResultVerifier
{
    public const string ReasonProtectedFragments = "protected_fragments";
    public const string ReasonOutputLanguage = "output_language";

    private static readonly Regex PlaceholderToken = new(@"\[\[\s*NOMAD_PH_(\d+)\s*\]\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static OutputVerification Verify(string sourceChunk, string output, string targetLanguage)
    {
        var source = sourceChunk ?? "";
        var text = output ?? "";
        var target = (targetLanguage ?? "").Trim().ToLowerInvariant();

        // 1. Захищені фрагменти: кожен маркер із вихідного фрагмента має бути у відповіді.
        var expected = new List<string>();
        foreach (Match m in PlaceholderToken.Matches(source))
        {
            var token = "[[NOMAD_PH_" + m.Groups[1].Value + "]]";
            if (!expected.Contains(token)) expected.Add(token);
        }
        if (expected.Count > 0)
        {
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in PlaceholderToken.Matches(text))
                present.Add("[[NOMAD_PH_" + m.Groups[1].Value + "]]");
            var missing = expected.Where(t => !present.Contains(t)).ToList();
            if (missing.Count > 0)
            {
                return new OutputVerification(false, TranslationOutcomeStatuses.ProtectedFragmentLost,
                    ReasonProtectedFragments,
                    $"the previous answer lost these placeholder tokens: {string.Join(", ", missing)}. " +
                    "Translate the whole text again and keep every placeholder token exactly unchanged, in the same order and without removing or translating it.");
            }
        }

        // 2. Мова виводу. Маркери не враховуються (містять латинські літери NOMAD_PH).
        var clean = PlaceholderToken.Replace(text, " ");
        var cyrillic = 0;
        var latin = 0;
        foreach (var ch in clean)
        {
            if (ch is >= '\u0400' and <= '\u04FF') cyrillic++;
            else if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z')) latin++;
        }
        if (cyrillic + latin == 0)
            return new OutputVerification(true, "", "", null);

        string? detected = null;
        if (target is ChatLanguages.Ukrainian or ChatLanguages.Russian)
        {
            if (cyrillic == 0) detected = latin > 0 ? "latin_script" : "other_language";
        }
        else if (target == ChatLanguages.English)
        {
            if (latin == 0 && cyrillic > 0) detected = "cyrillic_script";
        }

        if (detected is null)
        {
            var detection = TranslationLanguageDetector.Detect(clean);
            if (detection.Language is ChatLanguages.Ukrainian or ChatLanguages.Russian or ChatLanguages.English &&
                detection.Language != target &&
                detection.Confidence == DetectionConfidence.High &&
                !detection.Ambiguous)
            {
                detected = detection.Language;
            }
        }

        if (detected is not null)
        {
            var targetName = target switch
            {
                ChatLanguages.Ukrainian => "Ukrainian (uk)",
                ChatLanguages.Russian => "Russian (ru)",
                ChatLanguages.English => "English (en)",
                _ => target
            };
            return new OutputVerification(false, TranslationOutcomeStatuses.WrongOutputLanguage,
                ReasonOutputLanguage,
                $"the previous answer was not written in {targetName} (detected: {detected}). " +
                $"Translate the whole text into {targetName} only; every word of the output must be {targetName}.");
        }

        return new OutputVerification(true, "", "", null);
    }
}
