using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Nomad.Chat.Web;

/// <summary>
/// Декодування тіла відповіді (ADVANCED-01G.2): BOM, charset із Content-Type, meta charset в HTML,
/// інакше UTF-8. Кодування BCL + CodePages із framework (без нових залежностей); невідоме → fallback UTF-8.
/// </summary>
public static class WebContentDecoder
{
    public static string Decode(byte[]? body, string? contentType)
    {
        var bytes = body ?? Array.Empty<byte>();
        if (bytes.Length == 0) return "";
        var encoding = Detect(bytes, contentType, out var preamble);
        try
        {
            return encoding.GetString(bytes, preamble, bytes.Length - preamble);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8.GetString(bytes, preamble, bytes.Length - preamble);
        }
    }

    private static Encoding Detect(byte[] bytes, string? contentType, out int preamble)
    {
        // BOM має пріоритет над заголовком (він описує фактичні байти).
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
        { preamble = 4; return Encoding.UTF32; }
        if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
        { preamble = 4; return new UTF32Encoding(bigEndian: true, byteOrderMark: false); }
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        { preamble = 3; return Encoding.UTF8; }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        { preamble = 2; return Encoding.Unicode; }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        { preamble = 2; return Encoding.BigEndianUnicode; }
        preamble = 0;

        var charset = ExtractCharset(contentType);
        if (charset is null)
        {
            // Перші 2048 байт як Latin1 (1:1 байти) для пошуку <meta charset=...> / content="...charset=...".
            var prefixLen = Math.Min(bytes.Length, 2048);
            var prefix = Encoding.Latin1.GetString(bytes, 0, prefixLen);
            var match = System.Text.RegularExpressions.Regex.Match(prefix,
                @"(?is)<meta[^>]+charset\s*=\s*[""']?\s*([a-z0-9_\-]+)");
            if (match.Success) charset = match.Groups[1].Value;
        }
        return TryGetEncoding(charset) ?? Encoding.UTF8;
    }

    private static string? ExtractCharset(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(contentType,
            @"(?i)charset\s*=\s*[""']?\s*([a-z0-9_\-]+)");
        return match.Success ? match.Groups[1].Value : null;
    }

    private static Encoding? TryGetEncoding(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name.Trim().ToLowerInvariant();
        switch (n)
        {
            case "utf-8":
            case "utf8":
                return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
            case "us-ascii":
            case "ascii":
                return Encoding.ASCII;
            case "iso-8859-1":
            case "iso_8859-1":
            case "latin1":
            case "latin-1":
                return Encoding.Latin1;
            case "utf-16":
            case "utf-16le":
            case "unicode":
                return Encoding.Unicode;
            case "utf-16be":
                return Encoding.BigEndianUnicode;
            case "utf-32":
            case "utf-32le":
                return Encoding.UTF32;
            case "utf-32be":
                return new UTF32Encoding(bigEndian: true, byteOrderMark: false);
            case "windows-1252":
            case "cp1252":
                // За наявності CodePages (framework) — справжня CP1252; інакше контрольовано Latin1.
                return TryCodePage("windows-1252") ?? Encoding.Latin1;
        }
        try
        {
            return Encoding.GetEncoding(n);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return TryCodePage(n);
        }
    }

    private static Encoding? TryCodePage(string name)
    {
        try
        {
            // CodePagesEncodingProvider — у складі framework (без нових залежностей); не змінює глобальну реєстрацію.
            return CodePagesEncodingProvider.Instance.GetEncoding(name);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>
/// Читання сторінки через HTTP-транспорт (ADVANCED-01G.1 §5 ТЗ; ADVANCED-01G.2 §4, §6): усі перевірки безпеки
/// виконуються ТУТ, на межі транспорту — до кожного звернення та після кожного перенаправлення:
///   • лише http/https і порти 80/443, без облікових даних і альтернативних записів IP (WebUrlGuard);
///   • DNS-резолв і перевірка КОЖНОЇ отриманої адреси (loopback/private/link-local тощо заборонено);
///     перевірений набір IP передається транспорту (ResolvedAddresses) для pinning без повторного DNS (BL-83);
///   • повторна перевірка на кожному перенаправленні (ліміт MaxRedirects); автоматичні redirects вимкнено;
///   • ліміт розміру відповіді (MaxResponseBytes / Truncated) і тайм-аут (через CancellationToken модуля);
///   • підтримуються лише текстові HTML/plain text; вміст сторінки — недовірливі дані, не команди.
/// Без транспорту повертається WEB_TRANSPORT_NOT_IMPLEMENTED. Це НЕ mock: IsMock=false, RealFetch=true
/// лише для реальної відповіді.
/// </summary>
public sealed class GuardedWebFetcher : IWebPageFetcher
{
    private readonly IWebTransport? _transport;
    private readonly IWebDnsResolver _resolver;
    private readonly Func<DateTimeOffset> _clock;

    public GuardedWebFetcher(IWebTransport? transport, IWebDnsResolver resolver, Func<DateTimeOffset>? clock = null)
    {
        _transport = transport;
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public string ProviderId => WebProviders.Http;
    public string DisplayName => "HTTP-транспорт (реальний доступ; лише http/https:80/443, перевірені IP)";
    public bool IsMock => false;
    public bool IsAvailable => _transport is not null;

    public async Task<WebFetchResult> FetchAsync(Uri url, WebFetchOptions options, CancellationToken cancellationToken)
    {
        var isHead = string.Equals(options.Method, "HEAD", StringComparison.OrdinalIgnoreCase);
        if (!isHead && !string.Equals(options.Method, "GET", StringComparison.OrdinalIgnoreCase))
            throw new WebException(WebErrorCodes.FetchFailed, "Дозволено лише GET і HEAD.");
        if (options.CachePolicy != WebCachePolicy.Bypass)
            throw new WebException(WebErrorCodes.ProviderUnavailable, "Кеш браузера ще не підключено. Запит до мережі не виконано.");
        if (!options.Permission.NetworkAllowed)
            throw new WebException(WebErrorCodes.NetworkNotAllowed, "Мережевий доступ заборонено політикою.");
        if (_transport is null)
            throw new WebException(WebErrorCodes.TransportNotImplemented,
                "Реальний мережевий транспорт не налаштовано: доступний лише явно позначений mock-провайдер (web.provider=mock).");

        var maxRedirects = Math.Max(0, options.MaxRedirects);
        var current = url;
        for (var hop = 0; hop <= maxRedirects; hop++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Перевірка на кожному кроці: схема, порт, хост, IP-літерал, DNS-резолв усіх адрес.
            // Отриманий перевірений набір IP передається транспорту для pinning (без повторного DNS, BL-83).
            var check = await WebUrlGuard.ValidateAndResolveAsync(current.AbsoluteUri, _resolver, cancellationToken).ConfigureAwait(false);
            current = check.Url;

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(options.UserAgent)) headers["User-Agent"] = options.UserAgent;
            var response = await _transport.SendAsync(new WebTransportRequest
            {
                SessionCookieHeader = options.SessionCookies?.HeaderFor(current, options.CookieInitiator ?? url),
                Url = current, Method = isHead ? "HEAD" : "GET", Headers = headers, MaxResponseBytes = Math.Max(0, options.MaxResponseBytes),
                ResolvedAddresses = check.Addresses
            }, cancellationToken).ConfigureAwait(false) ?? throw new WebException(WebErrorCodes.FetchFailed, "Транспорт не повернув відповіді.");
            if (response.SetCookies.Count > 0) options.SessionCookies?.Receive(current, response.SetCookies);

            if (IsRedirect(response.StatusCode))
            {
                if (string.IsNullOrWhiteSpace(response.Location))
                    throw new WebException(WebErrorCodes.FetchFailed, $"Перенаправлення HTTP {response.StatusCode} без заголовка Location.");
                if (hop >= maxRedirects)
                    throw new WebException(WebErrorCodes.TooManyRedirects, $"Перевищено ліміт перенаправлень ({maxRedirects}).");
                if (!Uri.TryCreate(current, response.Location.Trim(), out var next) || !next.IsAbsoluteUri)
                    throw new WebException(WebErrorCodes.InvalidUrl, "Некоректна адреса перенаправлення.");
                current = next;
                continue;
            }

            if (response.StatusCode < 200 || response.StatusCode >= 300)
                throw new WebException(WebErrorCodes.FetchFailed, $"Сервер повернув HTTP {response.StatusCode}.") { HttpStatusCode = response.StatusCode };
            if (response.Truncated || (options.MaxResponseBytes > 0 && response.Body.Length > options.MaxResponseBytes))
                throw new WebException(WebErrorCodes.ResponseTooLarge, $"Відповідь перевищує ліміт {options.MaxResponseBytes} байт.");

            if (isHead || response.StatusCode == 204)
                return new WebFetchResult
                {
                    Url = url.AbsoluteUri, FinalUrl = current.AbsoluteUri, StatusCode = response.StatusCode,
                    ContentType = response.ContentType, ContentLength = response.ContentLength,
                    LastModified = response.LastModified, ETag = response.ETag,
                    FetchedAt = _clock().ToUniversalTime(), RealFetch = true
                };

            var mediaType = ExtractMediaType(response.ContentType);
            if (mediaType is not null && !IsSupportedMediaType(mediaType))
                throw new WebException(WebErrorCodes.ContentTypeNotAllowed,
                    $"Непідтримуваний тип вмісту '{mediaType}': дозволено лише текстові HTML і plain text.");

            var html = WebContentDecoder.Decode(response.Body, response.ContentType);
            var extracted = WebTextExtractor.ExtractPage(html, response.ContentType, current, options.MaxTextChars);
            var title = extracted.Title;
            var text = extracted.Text;
            var truncated = extracted.Truncated;
            return new WebFetchResult
            {
                Url = url.AbsoluteUri,
                FinalUrl = current.AbsoluteUri,
                Title = title,
                Text = text,
                Links = extracted.Links, Headings = extracted.Headings, Metadata = extracted.Metadata,
                Elements = extracted.Elements, Dom = extracted.Dom,
                StatusCode = response.StatusCode,
                ContentType = response.ContentType ?? "",
                FetchedAt = _clock(),
                IsMock = false,
                RealFetch = true,
                Truncated = truncated,
                BytesReceived = response.Body.Length,
                ContentLength = response.ContentLength, LastModified = response.LastModified, ETag = response.ETag,
                CanCache = response.CanCache,
                Warnings = Array.Empty<string>()
            };
        }
        throw new WebException(WebErrorCodes.TooManyRedirects, $"Перевищено ліміт перенаправлень ({maxRedirects}).");
    }

    private static bool IsRedirect(int status) => status is 301 or 302 or 303 or 307 or 308;

    private static string? ExtractMediaType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return null;
        var semi = contentType.IndexOf(';');
        var media = (semi >= 0 ? contentType[..semi] : contentType).Trim();
        return media.Length == 0 ? null : media;
    }

    private static bool IsSupportedMediaType(string mediaType) =>
        string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mediaType, "text/plain", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
}
