using System.Net;
using System.Net.Sockets;

namespace Nomad.Chat.Web;

/// <summary>Результат повної перевірки URL: нормалізований URI та перевірений набір IP-адрес (для pinning у транспорті).</summary>
public sealed record WebUrlValidationResult(Uri Url, IReadOnlyList<IPAddress> Addresses);

/// <summary>
/// Базова політика безпеки URL веб-модуля (ADVANCED-01G.1 §5 ТЗ; ADVANCED-01G.2 §4).
/// Дозволено лише http/https. Блокуються localhost, loopback, приватні, link-local, CGNAT, multicast,
/// зарезервовані та ULA-адреси (IPv4, IPv6, IPv4-mapped, NAT64, 6to4), а також альтернативні числові
/// записи IP (ціле число, hex, octal, скорочений dotted). Адреси перевіряються після DNS-резолву і
/// повторно на кожному перенаправленні (див. GuardedWebFetcher). Вміст сторінок — недовірливі дані.
/// </summary>
public static class WebUrlGuard
{
    public const int MaxUrlLength = 2048;

    /// <summary>Діапазони, які ніколи не є публічними адресами (для web.status і повідомлень).</summary>
    public static readonly string[] BlockedAddressRanges =
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12",
        "192.0.0.0/24", "192.168.0.0/16", "198.18.0.0/15", "224.0.0.0/4", "240.0.0.0/4",
        "::/128", "::1/128", "fc00::/7", "fe80::/10", "fec0::/10", "ff00::/8", "64:ff9b::/96", "2002::/16 (вбудований IPv4)", "100::/64",
        "192.0.2.0/24", "198.51.100.0/24", "203.0.113.0/24", "192.88.99.0/24",
        "2001::/23", "2001:db8::/32", "3fff::/20"
    };

    private static readonly string[] BlockedHosts = { "localhost", "localhost.localdomain", "ip6-localhost", "ip6-loopback", "metadata.google.internal" };
    private static readonly string[] BlockedHostSuffixes = { ".localhost", ".local", ".internal", ".home.arpa" };

    /// <summary>
    /// Синтаксична перевірка URL без звернення до DNS: схема, облікові дані, неоднозначний числовий запис IP,
    /// localhost/приватні імена, IP-літерали з блокованих діапазонів. Кидає WebException з кодом WebErrorCodes.
    /// </summary>
    public static Uri ParseAndCheckStatic(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            throw new WebException(WebErrorCodes.InvalidUrl, "URL не вказано.");
        var raw = rawUrl.Trim();
        if (raw.Length > MaxUrlLength)
            throw new WebException(WebErrorCodes.InvalidUrl, $"URL перевищує максимальну довжину {MaxUrlLength} символів.");
        foreach (var ch in raw)
        {
            // Пробіли, керуючі символи та зворотні слеші недопустимі: різні парсери трактують їх по-різному.
            if (ch <= ' ' || ch == '\u007f' || ch == '\\')
                throw new WebException(WebErrorCodes.InvalidUrl, "URL містить недопустимі символи (пробіли, керуючі символи або зворотні слеші).");
        }
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            throw new WebException(WebErrorCodes.InvalidUrl, "Некоректний абсолютний URL.");
        var isHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        if (!isHttp && !isHttps)
            throw new WebException(WebErrorCodes.SchemeNotAllowed, $"Дозволено лише схеми http/https (отримано '{uri.Scheme}').");
        // ADVANCED-01G.2 §4: для цього етапу дозволено лише HTTP:80 та HTTPS:443 (включно з неявними портами).
        if ((isHttp && uri.Port != 80) || (isHttps && uri.Port != 443))
            throw new WebException(WebErrorCodes.PortNotAllowed,
                $"Дозволено лише HTTP:80 та HTTPS:443 (отримано порт {uri.Port} для схеми '{uri.Scheme}').");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new WebException(WebErrorCodes.InvalidUrl, "URL із вбудованими обліковими даними (user:pass@) заборонено.");

        var rawHost = ExtractRawHost(raw);
        if (string.IsNullOrWhiteSpace(rawHost))
            throw new WebException(WebErrorCodes.InvalidUrl, "URL не містить хоста.");

        // Зона IPv6 (%eth0, %25) та percent-кодування в хості — обхід перевірок.
        if (rawHost.Contains('%'))
            throw new WebException(WebErrorCodes.HostBlocked, "Хост із zone id або percent-кодуванням заборонено.");

        if (rawHost.StartsWith('['))
        {
            var inner = rawHost.Trim('[', ']');
            if (!IPAddress.TryParse(inner, out var v6) || v6.AddressFamily != AddressFamily.InterNetworkV6)
                throw new WebException(WebErrorCodes.InvalidUrl, $"Некоректна IPv6-адреса в URL: {rawHost}");
            EnsureAddressAllowed(v6, rawHost);
            return uri;
        }

        var host = rawHost.TrimEnd('.');
        if (host.Length == 0 || host.Contains("..", StringComparison.Ordinal))
            throw new WebException(WebErrorCodes.InvalidUrl, $"Некоректний хост '{rawHost}'.");
        var labels = host.Split('.');
        if (labels.Any(l => l.Length == 0))
            throw new WebException(WebErrorCodes.InvalidUrl, $"Некоректний хост '{rawHost}'.");

        var last = labels[^1];
        if (IsAllDigits(last))
        {
            // Числовий хост: дозволено лише канонічний dotted-quad (4 десяткові октети без ведучих нулів).
            if (labels.Length != 4 || !labels.All(IsCanonicalOctet))
                throw new WebException(WebErrorCodes.HostBlocked,
                    $"Хост '{rawHost}' використовує альтернативний числовий запис IP (ціле число, hex, octal або скорочена форма) — заборонено.");
            if (!IPAddress.TryParse(host, out var v4) || v4.AddressFamily != AddressFamily.InterNetwork)
                throw new WebException(WebErrorCodes.InvalidUrl, $"Некоректна IP-адреса в URL: {rawHost}");
            EnsureAddressAllowed(v4, rawHost);
            return uri;
        }
        foreach (var l in labels)
        {
            if (IsHexLabel(l) || (l.Length > 1 && l[0] == '0' && IsAllDigits(l)))
                throw new WebException(WebErrorCodes.HostBlocked,
                    $"Хост '{rawHost}' містить числову мітку в альтернативному записі (hex/octal) — заборонено.");
        }

        var lower = host.ToLowerInvariant();
        if (BlockedHosts.Contains(lower, StringComparer.Ordinal) || BlockedHostSuffixes.Any(s => lower.EndsWith(s, StringComparison.Ordinal)))
            throw new WebException(WebErrorCodes.HostBlocked, $"Хост '{host}' належить до локальних/внутрішніх імен — заборонено.");

        // Додаткова перевірка канонічного хоста Uri: .NET може нормалізувати частину числових форм.
        var uriHost = uri.Host.Trim('[', ']');
        if (IPAddress.TryParse(uriHost, out var canonical))
            EnsureAddressAllowed(canonical, rawHost);
        return uri;
    }

    /// <summary>
    /// Повна перевірка URL: синтаксис + IP-літерал або DNS-резолв (усі отримані адреси мають бути публічними).
    /// Повертає перевірений набір IP-адрес, який GuardedWebFetcher передає транспорту для pinning (BL-83).
    /// </summary>
    public static async Task<WebUrlValidationResult> ValidateAndResolveAsync(string? rawUrl, IWebDnsResolver resolver, CancellationToken cancellationToken = default)
    {
        var uri = ParseAndCheckStatic(rawUrl);
        var rawHost = ExtractRawHost(rawUrl!.Trim()) ?? "";
        if (rawHost.StartsWith('['))
        {
            // IPv6-літерал уже перевірено в ParseAndCheckStatic; транспорт підключатиметься саме до нього.
            var inner = rawHost.Trim('[', ']');
            if (!IPAddress.TryParse(inner, out var v6)
                || v6.AddressFamily != AddressFamily.InterNetworkV6)
                throw new WebException(WebErrorCodes.InvalidUrl, $"Некоректна IPv6-адреса в URL: {rawHost}");
            return new WebUrlValidationResult(uri, new[] { v6 });
        }
        var host = rawHost.TrimEnd('.');
        if (IPAddress.TryParse(host, out var v4) && v4.AddressFamily == AddressFamily.InterNetwork)
        {
            // dotted-quad уже перевірено в ParseAndCheckStatic.
            return new WebUrlValidationResult(uri, new[] { v4 });
        }

        if (resolver is null)
            throw new WebException(WebErrorCodes.DnsResolutionFailed, $"Неможливо перевірити адресу хоста '{host}': DNS-резолвер недоступний.");
        IReadOnlyList<IPAddress> addresses;
        try
        {
            addresses = await resolver.ResolveAsync(host, cancellationToken).ConfigureAwait(false) ?? Array.Empty<IPAddress>();
        }
        catch (OperationCanceledException) { throw; }
        catch (WebException) { throw; }
        catch (Exception ex)
        {
            throw new WebException(WebErrorCodes.DnsResolutionFailed, $"Не вдалося визначити IP-адресу хоста '{host}': {ex.Message}", ex);
        }
        if (addresses.Count == 0)
            throw new WebException(WebErrorCodes.DnsResolutionFailed, $"Хост '{host}' не має жодної IP-адреси.");
        foreach (var address in addresses)
            EnsureAddressAllowed(address, host);
        return new WebUrlValidationResult(uri, addresses.ToArray());
    }

    /// <summary>Сумісна обгортка: повна перевірка URL без повернення набору адрес.</summary>
    public static async Task<Uri> ValidateAsync(string? rawUrl, IWebDnsResolver resolver, CancellationToken cancellationToken = default) =>
        (await ValidateAndResolveAsync(rawUrl, resolver, cancellationToken).ConfigureAwait(false)).Url;

    /// <summary>Чи належить адреса до заблокованих (непублічних) діапазонів.</summary>
    public static bool IsBlockedAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 0                                  // 0.0.0.0/8 (unspecified / "this network")
                || b[0] == 10                                 // 10.0.0.0/8 (private)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) // 100.64.0.0/10 (CGNAT)
                || b[0] == 127                                // 127.0.0.0/8 (loopback)
                || (b[0] == 169 && b[1] == 254)               // 169.254.0.0/16 (link-local, cloud metadata)
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)  // 172.16.0.0/12 (private)
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)    // 192.0.0.0/24 (IETF protocol assignments)
                || (b[0] == 192 && b[1] == 0 && b[2] == 2)
                || (b[0] == 192 && b[1] == 88 && b[2] == 99)
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)
                || (b[0] == 203 && b[1] == 0 && b[2] == 113)
                || (b[0] == 192 && b[1] == 168)               // 192.168.0.0/16 (private)
                || (b[0] == 198 && (b[1] == 18 || b[1] == 19))// 198.18.0.0/15 (benchmark)
                || b[0] >= 224;                               // 224.0.0.0/4 multicast, 240.0.0.0/4 reserved, broadcast
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            // Fail closed для IPv6 поза глобальним unicast 2000::/3.
            if ((b[0] & 0xE0) != 0x20) return true;
            if (b[0] == 0x20 && b[1] == 0x01 &&
                ((b[2] & 0xFE) == 0 || (b[2] == 0x0D && b[3] == 0xB8))) return true;
            if (b[0] == 0x20 && b[1] == 0x02) return true; // 6to4
            if (b[0] == 0x3F && b[1] == 0xFF && (b[2] & 0xF0) == 0) return true; // documentation
            return false;
        }
        return true; // невідоме сімейство адрес — блокуємо
    }

    /// <summary>Витягує хост із вихідного рядка URL без нормалізації (щоб виявити альтернативні числові записи).</summary>
    private static string? ExtractRawHost(string raw)
    {
        var schemeEnd = raw.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return null;
        var start = schemeEnd + 3;
        var end = raw.IndexOfAny(new[] { '/', '?', '#' }, start);
        var authority = end < 0 ? raw[start..] : raw[start..end];
        var at = authority.LastIndexOf('@');
        if (at >= 0) authority = authority[(at + 1)..];
        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']');
            return close > 0 ? authority[..(close + 1)] : authority;
        }
        var colon = authority.LastIndexOf(':');
        return colon >= 0 ? authority[..colon] : authority;
    }

    private static void EnsureAddressAllowed(IPAddress address, string host)
    {
        if (IsBlockedAddress(address))
            throw new WebException(WebErrorCodes.AddressBlocked,
                $"Хост '{host}' вказує на заблоковану адресу {address}: localhost, приватні, loopback, link-local та зарезервовані мережі заборонено.");
    }

    private static bool IsAllDigits(string s) => s.Length > 0 && s.All(char.IsAsciiDigit);

    private static bool IsCanonicalOctet(string s) =>
        s.Length is >= 1 and <= 3 && IsAllDigits(s) && (s.Length == 1 || s[0] != '0') && int.Parse(s) <= 255;

    private static bool IsHexLabel(string s) =>
        s.Length >= 3 && s[0] == '0' && (s[1] == 'x' || s[1] == 'X') && s[2..].All(Uri.IsHexDigit);
}
