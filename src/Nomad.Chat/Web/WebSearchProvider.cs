using System.Text.Json;

namespace Nomad.Chat.Web;

/// <summary>
/// Реальний пошуковий провайдер NOMAD (ADVANCED-01G.3): Brave Search API (документований API,
/// https://api.search.brave.com/res/v1/web/search, лише GET). Ключ API береться ЛИШЕ зі змінної середовища
/// NOMAD_SEARCH_API_KEY і ніколи не журналюється та не зберігається. Без ключа — контрольована помилка
/// WEB_PROVIDER_KEY_MISSING без жодного мережевого/DNS-запиту.
/// Усі мережеві запити проходять через наявний захищений транспорт IWebTransport (pinning, порти 80/443,
/// TLS, без redirects/cookies/proxy) і WebUrlGuard (перевірка фіксованого endpoint, DNS і адрес).
/// Результати пошуку — недовірливі дані (лише title/url/snippet/позиція), сторінки результатів автоматично
/// не завантажуються. Повторів для 401/403/429 немає; кількість запитів на один пошук — рівно один.
/// </summary>
public sealed class BraveWebSearchProvider : IWebSearchProvider
{
    private const int DefaultMaxResponseBytes = 2_097_152;
    // Залишаємо запас до WebUrlGuard.MaxUrlLength (2048) на endpoint і параметри.
    private const int MaxEncodedQueryChars = 1900;

    private readonly IWebTransport _transport;
    private readonly IWebDnsResolver _resolver;
    private readonly Func<string?> _apiKeyProvider;
    private readonly int _maxResponseBytes;
    private readonly string _userAgent;

    public BraveWebSearchProvider(IWebTransport transport, IWebDnsResolver resolver,
        Func<string?>? apiKeyProvider = null, int maxResponseBytes = DefaultMaxResponseBytes, string? userAgent = "")
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _apiKeyProvider = apiKeyProvider ?? (() => Environment.GetEnvironmentVariable(WebSearchApi.ApiKeyEnvironmentVariable));
        _maxResponseBytes = maxResponseBytes > 0 ? maxResponseBytes : DefaultMaxResponseBytes;
        _userAgent = (userAgent ?? "").Trim();
    }

    public string ProviderId => WebSearchProviderIds.Brave;
    public string DisplayName => "Brave Search API (реальний вебпошук; ключ із NOMAD_SEARCH_API_KEY)";
    public bool IsMock => false;
    /// <summary>Провайдер доступний лише за налаштованого ключа; без ключа — жодних мережевих запитів.</summary>
    public bool IsAvailable => !string.IsNullOrWhiteSpace(ReadApiKey());

    private string? ReadApiKey()
    {
        try { return _apiKeyProvider()?.Trim(); }
        catch { return null; }
    }

    public async Task<WebSearchResult> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = (request?.Query ?? "").Trim();
        if (query.Length == 0)
            throw new WebException(WebErrorCodes.InvalidQuery, "Пошуковий запит не може бути порожнім.");
        if (query.Length > WebSearchApi.BraveMaxQueryChars)
            throw new WebException(WebErrorCodes.InvalidQuery,
                $"Пошуковий запит перевищує ліміт пошукового API ({WebSearchApi.BraveMaxQueryChars} символів).");
        var limit = request!.Limit;
        if (limit < 1)
            throw new WebException(WebErrorCodes.InvalidQuery, "Ліміт результатів має бути не менше 1.");

        // Ключ перевіряється ДО DNS/мережі: без ключа — контрольована відмова без жодного запиту.
        var apiKey = ReadApiKey();
        if (string.IsNullOrEmpty(apiKey))
            throw new WebException(WebErrorCodes.ProviderKeyMissing,
                $"Ключ пошукового API не налаштовано: задайте змінну середовища {WebSearchApi.ApiKeyEnvironmentVariable} (без мережевого запиту).");

        var count = Math.Min(limit, WebSearchApi.BraveMaxResultsPerRequest);
        var encodedQuery = Uri.EscapeDataString(query);
        if (encodedQuery.Length > MaxEncodedQueryChars)
            throw new WebException(WebErrorCodes.InvalidQuery,
                "Пошуковий запит занадто довгий для пошукового API після кодування.");
        var url = $"{WebSearchApi.BraveWebSearchEndpoint}?q={encodedQuery}&count={count}&text_decorations=false";

        // Фіксований endpoint проходить ту саму перевірку URL/DNS/IP, що й web.fetch (без обходу WebUrlGuard).
        var check = await WebUrlGuard.ValidateAndResolveAsync(url, _resolver, cancellationToken).ConfigureAwait(false);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json",
            ["X-Subscription-Token"] = apiKey
        };
        if (_userAgent.Length > 0) headers["User-Agent"] = _userAgent;

        WebTransportResponse response;
        try
        {
            response = await _transport.SendAsync(new WebTransportRequest
            {
                Url = check.Url,
                Method = "GET",
                Headers = headers,
                ResolvedAddresses = check.Addresses,
                MaxResponseBytes = _maxResponseBytes,
                AllowJsonResponse = true
            }, cancellationToken).ConfigureAwait(false)
            ?? throw new WebException(WebErrorCodes.ProviderError, "Транспорт не повернув відповіді пошукового API.");
        }
        catch (OperationCanceledException) { throw; }
        catch (WebException ex) when (ex.Code == WebErrorCodes.FetchFailed)
        {
            throw new WebException(WebErrorCodes.ProviderError,
                "Не вдалося отримати відповідь від пошукового API (мережа, з'єднання або TLS).", ex);
        }
        catch (WebException ex) when (ex.Code == WebErrorCodes.ContentTypeNotAllowed)
        {
            throw new WebException(WebErrorCodes.ProviderBadResponse,
                "Пошуковий API повернув відповідь із непідтримуваним типом вмісту (очікується application/json).", ex);
        }
        catch (WebException) { throw; }

        var status = response.StatusCode;
        if (status == 401 || status == 403)
            throw new WebException(WebErrorCodes.ProviderAuthFailed,
                $"Пошуковий API відхилив ключ або доступ (HTTP {status}).");
        if (status == 429)
            throw new WebException(WebErrorCodes.ProviderRateLimited,
                "Перевищено ліміт запитів пошукового API (HTTP 429); повторів не виконується.");
        if (status >= 300 && status < 400)
            throw new WebException(WebErrorCodes.ProviderError,
                $"Пошуковий API повернув перенаправлення HTTP {status}; автоматичні перенаправлення заборонені.");
        if (status >= 500)
            throw new WebException(WebErrorCodes.ProviderError,
                $"Пошуковий API тимчасово недоступний (HTTP {status}).");
        if (status != 200)
            throw new WebException(WebErrorCodes.ProviderError,
                $"Пошуковий API відхилив запит (HTTP {status}).");
        if (response.Truncated)
            throw new WebException(WebErrorCodes.ResponseTooLarge,
                $"Відповідь пошукового API перевищує ліміт {_maxResponseBytes} байт.");

        var hits = ParseHits(response.Body, count, out var rawCount);
        var truncated = limit > count || rawCount > hits.Count;
        var warnings = truncated ? new[] { WebWarnings.ResultsTruncated } : Array.Empty<string>();
        return new WebSearchResult
        {
            Query = query,
            ProviderId = ProviderId,
            ProviderName = DisplayName,
            IsMock = false,
            RealSearch = true,
            Results = hits,
            TotalAvailable = hits.Count,
            Truncated = truncated,
            Warnings = warnings
        };
    }

    /// <summary>
    /// Нормалізація відповіді Brave: беремо лише title/url/description із web.results[]; відсутні поля — без аварії,
    /// записи без коректного http/https URL пропускаються (нічого не вигадуємо). Позиція — 1-based за порядком видачі.
    /// </summary>
    internal static IReadOnlyList<WebSearchHit> ParseHits(byte[]? body, int maxResults, out int rawCount)
    {
        rawCount = 0;
        if (body is null || body.Length == 0)
            throw new WebException(WebErrorCodes.ProviderBadResponse, "Пошуковий API повернув порожню відповідь (очікується JSON).");
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
        }
        catch (JsonException ex)
        {
            throw new WebException(WebErrorCodes.ProviderBadResponse, "Пошуковий API повернув некоректний JSON.", ex);
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new WebException(WebErrorCodes.ProviderBadResponse, "Пошуковий API повернув JSON неочікуваної структури (очікується об'єкт).");
            if (!root.TryGetProperty("web", out var web) || web.ValueKind == JsonValueKind.Null)
                return Array.Empty<WebSearchHit>();
            if (web.ValueKind != JsonValueKind.Object)
                throw new WebException(WebErrorCodes.ProviderBadResponse, "Пошуковий API повернув неочікувану структуру поля 'web'.");
            if (!web.TryGetProperty("results", out var results) || results.ValueKind == JsonValueKind.Null)
                return Array.Empty<WebSearchHit>();
            if (results.ValueKind != JsonValueKind.Array)
                throw new WebException(WebErrorCodes.ProviderBadResponse, "Пошуковий API повернув неочікувану структуру поля 'web.results'.");

            rawCount = results.GetArrayLength();
            var hits = new List<WebSearchHit>(Math.Min(rawCount, Math.Max(1, maxResults)));
            foreach (var item in results.EnumerateArray())
            {
                if (hits.Count >= maxResults) break;
                if (item.ValueKind != JsonValueKind.Object) continue;
                var url = NormalizeText(GetString(item, "url"));
                if (url.Length == 0 || !IsHttpUrl(url)) continue;
                hits.Add(new WebSearchHit
                {
                    Title = NormalizeText(GetString(item, "title")),
                    Url = url,
                    Snippet = NormalizeText(GetString(item, "description")),
                    Source = WebSearchProviderIds.Brave,
                    Position = hits.Count + 1
                });
            }
            return hits;
        }
    }

    private static string GetString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value)) return "";
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    }

    private static string NormalizeText(string? value)
    {
        var s = (value ?? "").Trim();
        if (s.Length == 0) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        var space = false;
        foreach (var ch in s)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        (string.Equals(u.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
}
