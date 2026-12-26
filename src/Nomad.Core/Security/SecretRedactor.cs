using System.Text.RegularExpressions;

namespace Nomad.Core.Security;

/// <summary>
/// Маскування облікових даних у журналах, помилках API та діагностиці.
/// Origin: NOMAD legacy v2.4.0 / src/Nomad.Core/Security/PromptGuard.cs (клас SecretRedactor) / FOUNDATION-01.
/// </summary>
public sealed class SecretRedactor
{
    private static readonly Regex Assignment = new(
        @"(?i)(?<key>\b(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|admin[_-]?token|authorization|password|passwd|secret|client[_-]?secret)\b\s*[""']?\s*[:=]\s*[""']?)(?<value>[^\s""',;]{4,})",
        RegexOptions.Compiled);

    private static readonly Regex Bearer = new(@"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.Compiled);
    private static readonly Regex SkKey = new(@"\bsk-[A-Za-z0-9_\-]{12,}\b", RegexOptions.Compiled);
    private static readonly Regex LongHex = new(@"\b[0-9a-fA-F]{40,}\b", RegexOptions.Compiled);
    private static readonly Regex PrivateKey = new(
        "-----BEGIN [A-Z ]*PRIVATE KEY-----[\\s\\S]+?-----END [A-Z ]*PRIVATE KEY-----",
        RegexOptions.Compiled);

    private readonly bool _enabled;

    public SecretRedactor(bool enabled = true) => _enabled = enabled;

    public string Redact(string? text)
    {
        if (!_enabled || string.IsNullOrEmpty(text)) return text ?? "";
        var value = text;
        value = PrivateKey.Replace(value, "[PRIVATE KEY REDACTED]");
        // Bearer-заголовок маскується ДО Assignment: інакше «Authorization: Bearer <токен>» перетворюється
        // на «Authorization: *** <токен>» і токен залишається відкритим.
        value = Bearer.Replace(value, "Bearer ***");
        value = Assignment.Replace(value, m => m.Groups["key"].Value + "***");
        value = SkKey.Replace(value, "sk-***");
        value = LongHex.Replace(value, "***");
        return value;
    }
}
