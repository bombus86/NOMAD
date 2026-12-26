using System.Net;

namespace Nomad.Chat.Web;

/// <summary>
/// Стабільні коди помилок веб-модуля (ADVANCED-01G.1). Не залежать від локалізації;
/// повертаються як ErrorCode інструментів web.search / web.fetch і як Code винятку WebException.
/// </summary>
public static class WebErrorCodes
{
    public const string Disabled = "WEB_DISABLED";
    public const string InvalidUrl = "WEB_INVALID_URL";
    public const string SchemeNotAllowed = "WEB_SCHEME_NOT_ALLOWED";
    public const string HostBlocked = "WEB_HOST_BLOCKED";
    public const string AddressBlocked = "WEB_ADDRESS_BLOCKED";
    public const string DnsResolutionFailed = "WEB_DNS_RESOLUTION_FAILED";
    public const string Timeout = "WEB_TIMEOUT";
    public const string Cancelled = "WEB_CANCELLED";
    public const string ResponseTooLarge = "WEB_RESPONSE_TOO_LARGE";
    public const string TooManyRedirects = "WEB_TOO_MANY_REDIRECTS";
    public const string InvalidQuery = "WEB_INVALID_QUERY";
    public const string ProviderUnavailable = "WEB_PROVIDER_UNAVAILABLE";
    public const string TransportNotImplemented = "WEB_TRANSPORT_NOT_IMPLEMENTED";
    public const string FetchFailed = "WEB_FETCH_FAILED";
    public const string TlsFailed = "WEB_TLS_FAILED";
    public const string CacheMiss = "WEB_CACHE_MISS";
    /// <summary>ADVANCED-01G.2: дозволено лише HTTP:80 та HTTPS:443 (включно з неявними портами).</summary>
    public const string PortNotAllowed = "WEB_PORT_NOT_ALLOWED";
    /// <summary>ADVANCED-01G.2: підтримуються лише текстові HTML і plain text.</summary>
    public const string ContentTypeNotAllowed = "WEB_CONTENT_TYPE_NOT_ALLOWED";
    /// <summary>ADVANCED-01G.2: реальний веб-доступ заблоковано політикою (toolBroker.allowNetwork=false).</summary>
    public const string NetworkNotAllowed = "WEB_NETWORK_NOT_ALLOWED";
    /// <summary>ADVANCED-01G.3: ключ пошукового API не налаштовано (змінна середовища NOMAD_SEARCH_API_KEY) — без мережевого запиту.</summary>
    public const string ProviderKeyMissing = "WEB_PROVIDER_KEY_MISSING";
    /// <summary>ADVANCED-01G.3: пошуковий API відхилив ключ/доступ (HTTP 401/403).</summary>
    public const string ProviderAuthFailed = "WEB_PROVIDER_AUTH_FAILED";
    /// <summary>ADVANCED-01G.3: перевищено ліміт запитів пошукового API (HTTP 429); повторів немає.</summary>
    public const string ProviderRateLimited = "WEB_PROVIDER_RATE_LIMITED";
    /// <summary>ADVANCED-01G.3: помилка пошукового API (5xx, інші не-200, перенаправлення, мережа).</summary>
    public const string ProviderError = "WEB_PROVIDER_ERROR";
    /// <summary>ADVANCED-01G.3: пошуковий API повернув некоректну/неочікувану відповідь (JSON).</summary>
    public const string ProviderBadResponse = "WEB_PROVIDER_BAD_RESPONSE";

    public static readonly string[] All =
    {
        Disabled, InvalidUrl, SchemeNotAllowed, HostBlocked, AddressBlocked, DnsResolutionFailed, Timeout, Cancelled,
        ResponseTooLarge, TooManyRedirects, InvalidQuery, ProviderUnavailable, TransportNotImplemented, FetchFailed,
        PortNotAllowed, ContentTypeNotAllowed, NetworkNotAllowed, TlsFailed, CacheMiss,
        ProviderKeyMissing, ProviderAuthFailed, ProviderRateLimited, ProviderError, ProviderBadResponse
    };
}

/// <summary>Ідентифікатори провайдерів веб-модуля.</summary>
public static class WebProviders
{
    /// <summary>Локальний mock-провайдер: демонстраційні дані, НЕ реальний пошук/читання.</summary>
    public const string Mock = "mock";
    /// <summary>Реальний HTTP-транспорт (ADVANCED-01G.2: BclHttpWebTransport; лише за явного provider=http).</summary>
    public const string Http = "http";
    /// <summary>Провайдер вимкнено конфігурацією (жодних запитів).</summary>
    public const string None = "none";
}

/// <summary>ADVANCED-01G.3: ідентифікатори реальних пошукових провайдерів (не значення web.provider).</summary>
public static class WebSearchProviderIds
{
    /// <summary>Brave Search API (документований API; ключ — змінна середовища NOMAD_SEARCH_API_KEY).</summary>
    public const string Brave = "brave";
}

/// <summary>ADVANCED-01G.3: фіксований endpoint і змінна середовища для реального пошукового провайдера.</summary>
public static class WebSearchApi
{
    /// <summary>Змінна середовища з ключем Brave Search API. Значення ніколи не журналюється і не зберігається.</summary>
    public const string ApiKeyEnvironmentVariable = "NOMAD_SEARCH_API_KEY";
    /// <summary>Фіксований хост пошукового API (єдиний, кому транспорт передає ключ пошуку).</summary>
    public const string BraveHost = "api.search.brave.com";
    /// <summary>Фіксований endpoint вебпошуку Brave (лише GET, HTTPS:443).</summary>
    public const string BraveWebSearchEndpoint = "https://api.search.brave.com/res/v1/web/search";
    /// <summary>Максимум результатів на один запит Brave Web Search API.</summary>
    public const int BraveMaxResultsPerRequest = 20;
    /// <summary>Максимальна довжина запиту, яку приймає Brave Web Search API (символів).</summary>
    public const int BraveMaxQueryChars = 600;
}

/// <summary>Стан веб-модуля для web.status.</summary>
public static class WebModuleStates
{
    public const string Ready = "READY";
    public const string Disabled = "DISABLED";
}

/// <summary>ADVANCED-01G.2: стан реального HTTP-транспорту для web.status.</summary>
public static class WebTransportStates
{
    /// <summary>provider=http, enabled=true, транспорт реалізовано, allowNetwork=true.</summary>
    public const string Available = "AVAILABLE";
    /// <summary>provider=http, транспорт є, але web.enabled=false.</summary>
    public const string Disabled = "DISABLED";
    /// <summary>provider=http, транспорт є, але toolBroker.allowNetwork=false.</summary>
    public const string BlockedByPolicy = "BLOCKED_BY_POLICY";
    /// <summary>provider=http, але транспорт не передано/не створено.</summary>
    public const string NotConfigured = "NOT_CONFIGURED";
    /// <summary>provider=mock/none — реальний транспорт не вибрано.</summary>
    public const string NotSelected = "NOT_SELECTED";
}

/// <summary>Попередження результатів веб-модуля (стабільні рядки).</summary>
public static class WebWarnings
{
    public const string MockProvider = "mock_provider";
    public const string RealSearchNotImplemented = "real_search_not_implemented";
    public const string RealTransportNotImplemented = "real_transport_not_implemented";
    /// <summary>ADVANCED-01G.2: транспорт реалізовано, але provider=mock/none його не використовує.</summary>
    public const string RealTransportNotSelected = "real_transport_not_selected";
    public const string TransportNotConfigured = "transport_not_configured";
    /// <summary>ADVANCED-01G.2: реальний доступ заблоковано toolBroker.allowNetwork=false.</summary>
    public const string NetworkNotAllowed = "network_not_allowed";
    /// <summary>ADVANCED-01G.3: реальний пошуковий провайдер вибрано, але ключ API (NOMAD_SEARCH_API_KEY) не налаштовано.</summary>
    public const string SearchApiKeyMissing = "search_api_key_missing";
    public const string ProviderNone = "provider_none";
    public const string WebDisabled = "web_disabled";
    public const string LimitClamped = "limit_clamped_to_config";
    public const string ResultsTruncated = "results_truncated";
    public const string TextTruncated = "text_truncated";
}

/// <summary>Помилка веб-модуля зі стабільним кодом (WebErrorCodes).</summary>
public sealed class WebException : Exception
{
    public string Code { get; }
    public int? HttpStatusCode { get; init; }

    public WebException(string code, string message, Exception? inner = null) : base(message, inner)
    {
        Code = code;
    }
}

/// <summary>Запит пошуку: search(query, limit).</summary>
public sealed record WebSearchRequest
{
    public string Query { get; init; } = "";
    public int Limit { get; init; } = 5;
}

/// <summary>Один результат пошуку: заголовок, URL, фрагмент, джерело, позиція (ТЗ 01G.1 §4; 01G.3 §3).</summary>
public sealed record WebSearchHit
{
    public string Title { get; init; } = "";
    public string Url { get; init; } = "";
    public string Snippet { get; init; } = "";
    /// <summary>Джерело результату: "mock" — демонстраційні дані; "brave" — реальний пошук Brave Search API.</summary>
    public string Source { get; init; } = "";
    /// <summary>ADVANCED-01G.3: позиція результату у видачі (1-based, за порядком прийнятих результатів).</summary>
    public int Position { get; init; }
}

/// <summary>Результат пошуку. IsMock=true означає демонстраційні дані (не реальний пошук).</summary>
public sealed record WebSearchResult
{
    public string Query { get; init; } = "";
    public string ProviderId { get; init; } = "";
    public string ProviderName { get; init; } = "";
    public bool IsMock { get; init; }
    /// <summary>true лише для реального пошуку; для mock завжди false.</summary>
    public bool RealSearch { get; init; }
    public IReadOnlyList<WebSearchHit> Results { get; init; } = Array.Empty<WebSearchHit>();
    public int TotalAvailable { get; init; }
    public bool Truncated { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>Посилання зі статичного тексту сторінки. URL абсолютний і потребує перевірки перед переходом.</summary>
public sealed record WebPageLink(string Text, string Url)
{
    public string SourceUrl { get; init; } = "";
    public bool IsInternal { get; init; }
}

public sealed record WebPageHeading(int Level, string Text);

/// <summary>Метадані сторінки. CanonicalUrl є довідковим значенням і не запускає перехід.</summary>
public sealed record WebPageMetadata
{
    public string Description { get; init; } = "";
    public string? CanonicalUrl { get; init; }
    public string? Language { get; init; }
    public string? Author { get; init; }
    public string? Published { get; init; }
    public IReadOnlyDictionary<string, string> OpenGraph { get; init; } = new Dictionary<string, string>();
    public bool RequiresJavaScript { get; init; }
}

/// <summary>Політика кешу навігації. Низькорівневий HTTP fetch виконується без кешу.</summary>
public enum WebCachePolicy { Bypass, PreferCache, OfflineOnly, Refresh }

/// <summary>Контекст дозволу, сформований застосунком. Мережева політика модуля залишається обов’язковою.</summary>
public sealed record WebPermissionContext(bool NetworkAllowed = false);

/// <summary>Результат читання сторінки: URL, заголовок, текст, статус, час отримання (ТЗ 01G.1 §4).</summary>
public sealed record WebFetchResult
{
    public IReadOnlyList<Browser.BrowserElement> Elements { get; init; } = Array.Empty<Browser.BrowserElement>();
    public IReadOnlyList<Browser.BrowserDomNode> Dom { get; init; } = Array.Empty<Browser.BrowserDomNode>();
    public string Url { get; init; } = "";
    public string FinalUrl { get; init; } = "";
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public int StatusCode { get; init; }
    public string ContentType { get; init; } = "";
    public DateTimeOffset FetchedAt { get; init; }
    public bool IsMock { get; init; }
    /// <summary>true лише для реального завантаження; для mock завжди false.</summary>
    public bool RealFetch { get; init; }
    public bool Truncated { get; init; }
    public long BytesReceived { get; init; }
    public long? ContentLength { get; init; }
    public DateTimeOffset? LastModified { get; init; }
    public string? ETag { get; init; }
    public IReadOnlyList<WebPageLink> Links { get; init; } = Array.Empty<WebPageLink>();
    public IReadOnlyList<WebPageHeading> Headings { get; init; } = Array.Empty<WebPageHeading>();
    public WebPageMetadata Metadata { get; init; } = new();
    public bool CacheHit { get; init; }
    public bool Stale { get; init; }
    public DateTimeOffset? CacheExpiresAt { get; init; }
    public bool CanCache { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>Обмеження однієї операції читання (передаються провайдеру/транспорту).</summary>
public sealed record WebFetchOptions
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Browser.BrowserCookieStore? SessionCookies { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Uri? CookieInitiator { get; init; }
    public string Method { get; init; } = "GET";
    public int MaxResponseBytes { get; init; } = 2097152;
    public int MaxRedirects { get; init; } = 5;
    public int TimeoutSeconds { get; init; } = 15;
    public int MaxTextChars { get; init; } = 20000;
    public string UserAgent { get; init; } = "";
    public WebCachePolicy CachePolicy { get; init; } = WebCachePolicy.Bypass;
    public WebPermissionContext Permission { get; init; } = new();
}

/// <summary>Політика безпеки URL (для web.status і документації).</summary>
public sealed record WebSafetyPolicy
{
    public IReadOnlyList<string> AllowedSchemes { get; init; } = new[] { "http", "https" };
    public IReadOnlyList<string> BlockedAddressRanges { get; init; } = Array.Empty<string>();
    public bool LocalhostBlocked { get; init; } = true;
    public bool PrivateNetworksBlocked { get; init; } = true;
    public bool DnsCheckedAfterResolution { get; init; } = true;
    public bool RecheckedOnEveryRedirect { get; init; } = true;
    public bool AlternativeIpNotationRejected { get; init; } = true;
    public bool CredentialsInUrlRejected { get; init; } = true;
    public bool UntrustedContent { get; init; } = true;
    public int TimeoutSeconds { get; init; }
    public int MaxResponseBytes { get; init; }
    public int MaxRedirects { get; init; }
}

/// <summary>Стан веб-модуля (контракт web.status; не видає mock за реальний пошук).</summary>
public sealed record WebModuleStatus
{
    public string Component { get; init; } = "web";
    public string State { get; init; } = WebModuleStates.Ready;
    public bool Enabled { get; init; }
    public string ProviderId { get; init; } = WebProviders.None;
    public string ProviderName { get; init; } = "";
    public bool IsMock { get; init; }
    /// <summary>ADVANCED-01G.3: true лише якщо реальний пошуковий провайдер реалізовано, ключ налаштовано й доступ дозволено політикою; mock завжди false.</summary>
    public bool RealSearchAvailable { get; init; }
    /// <summary>ADVANCED-01G.2: true, якщо для provider=http є реалізований реальний HTTP-транспорт.</summary>
    public bool RealTransportImplemented { get; init; }
    public string TransportStatus { get; init; } = WebTransportStates.NotSelected;
    /// <summary>ADVANCED-01G.2: реальний транспорт фактично дозволено (AVAILABLE).</summary>
    public bool TransportAvailable { get; init; }
    /// <summary>ADVANCED-01G.2: toolBroker.allowNetwork (мережевий дозвіл політики).</summary>
    public bool NetworkAllowed { get; init; }
    /// <summary>ADVANCED-01G.3: назва реального пошукового провайдера (напр., Brave Search API) або порожньо.</summary>
    public string SearchProviderName { get; init; } = "";
    /// <summary>ADVANCED-01G.3: ключ пошукового API (NOMAD_SEARCH_API_KEY) налаштовано; значення ключа не розкривається.</summary>
    public bool SearchApiKeyConfigured { get; init; }
    public bool SearchProviderAvailable { get; init; }
    public bool FetchProviderAvailable { get; init; }
    public int MaxResults { get; init; }
    public int MaxQueryChars { get; init; }
    public int MaxTextChars { get; init; }
    public WebSafetyPolicy Safety { get; init; } = new();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>DNS-резолвер (абстракція для перевірки адрес після резолву та для тестів без мережі).</summary>
public interface IWebDnsResolver
{
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken);
}

/// <summary>Контракт провайдера вебпошуку: search(query, limit).</summary>
public interface IWebSearchProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    /// <summary>true — демонстраційні дані; такі результати ніколи не подаються як реальний пошук.</summary>
    bool IsMock { get; }
    bool IsAvailable { get; }
    Task<WebSearchResult> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken);
}

/// <summary>Контракт читання сторінки: fetch(url). Реалізація зобов'язана не виходити за межі політики URL.</summary>
public interface IWebPageFetcher
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsMock { get; }
    bool IsAvailable { get; }
    Task<WebFetchResult> FetchAsync(Uri url, WebFetchOptions options, CancellationToken cancellationToken);
}

/// <summary>Запит до HTTP-транспорту (ADVANCED-01G.2).</summary>
public sealed record WebTransportRequest
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? SessionCookieHeader { get; init; }
    public Uri Url { get; init; } = new("https://example.invalid/");
    public string Method { get; init; } = "GET";
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
    /// <summary>
    /// ADVANCED-01G.2 (BL-83): перевірений WebUrlGuard набір IP-адрес. Транспорт зобов'язаний підключатися
    /// ЛИШЕ до адрес із цього набору без повторного DNS-резолву; порожній набір — відмова без мережевого запиту.
    /// Оригінальний hostname URL зберігається для HTTP Host, TLS/SNI та перевірки сертифіката.
    /// </summary>
    public IReadOnlyList<IPAddress> ResolvedAddresses { get; init; } = Array.Empty<IPAddress>();
    /// <summary>
    /// Ліміт тіла відповіді (байт): транспорт зобов'язаний читати потоково не більше за ліміт + 1 байт
    /// і виставляти Truncated=true замість повного завантаження відповіді в пам'ять.
    /// </summary>
    public int MaxResponseBytes { get; init; } = 2097152;
    /// <summary>
    /// ADVANCED-01G.3: дозволити відповідь application/json (для фіксованого пошукового API). Типово false;
    /// GuardedWebFetcher (web.fetch) ніколи не встановлює цей прапорець. Ключ пошуку передається лише
    /// на фіксований хост WebSearchApi.BraveHost і лише разом із цим прапорцем.
    /// </summary>
    public bool AllowJsonResponse { get; init; }
}

/// <summary>Відповідь HTTP-транспорту. Truncated=true означає, що тіло перевищило ліміт читання.</summary>
public sealed record WebTransportResponse
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<string> SetCookies { get; init; } = Array.Empty<string>();
    public int StatusCode { get; init; }
    public string? Location { get; init; }
    public string ContentType { get; init; } = "";
    public long? ContentLength { get; init; }
    public DateTimeOffset? LastModified { get; init; }
    public string? ETag { get; init; }
    public byte[] Body { get; init; } = Array.Empty<byte>();
    public bool Truncated { get; init; }
    public bool CanCache { get; init; }
}

/// <summary>
/// Контракт реального мережевого транспорту. У ADVANCED-01G.2 реалізовано BclHttpWebTransport:
/// політика схеми/хоста/порту/адрес і перенаправлень — у GuardedWebFetcher та WebUrlGuard; транспорт
/// підключається лише до переданого перевіреного набору IP (pinning), без cookies/облікових даних/proxy,
/// з потоковим лімітом байтів, тайм-аутом і CancellationToken; автоматичні перенаправлення вимкнено.
/// </summary>
public interface IWebTransport
{
    Task<WebTransportResponse> SendAsync(WebTransportRequest request, CancellationToken cancellationToken);
}
