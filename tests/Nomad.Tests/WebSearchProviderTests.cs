using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Nomad.Chat.Tools;
using Nomad.Chat.Web;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;
using WebException = Nomad.Chat.Web.WebException;

namespace Nomad.Tests;

/// <summary>
/// ADVANCED-01G.3: реальний пошуковий провайдер (Brave Search API) через наявний захищений транспорт.
/// Перевіряє: без ключа — контрольована відмова без DNS/мережі; без дозволу політики — відмова без запиту;
/// фіксований endpoint, кодування запиту, ліміт count, заголовки (Accept/X-Subscription-Token) і pinned IP;
/// нормалізацію успішної відповіді (title/url/snippet/position/source), відсутні поля, порожні результати,
/// пропуск некоректних URL; контрольовані помилки 401/403/429/5xx/3xx/мережа/JSON/розмір/тайм-аут/скасування
/// без автоматичних повторів; журналювання без ключа й тексту запиту; відсутність автоматичного завантаження
/// сторінок результатів. Уся мережа — fake-транспорт і fake-DNS; зовнішні API не викликаються.
/// </summary>
public sealed class WebSearchProviderTests
{
    private static readonly IPAddress PublicIp = IPAddress.Parse("93.184.216.34");
    private const string Key = "brv-test-secret-key-123";

    // ==================== допоміжні засоби ====================

    private sealed class CaptureLog : INomadLog
    {
        private readonly object _sync = new();
        public List<string> Lines { get; } = new();

        public void Debug(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Add("DEBUG", source, message, context);
        public void Info(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Add("INFO", source, message, context);
        public void Warn(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Add("WARN", source, message, context);
        public void Error(string source, string message, IReadOnlyDictionary<string, string>? context = null, Exception? exception = null) => Add("ERROR", source, message, context);
        public void LogError(Nomad.Core.Errors.NomadError error, Exception? exception = null) => Add("ERROR", "error", error.Code + ": " + error.Message, null);
        public void Flush() { }
        public void Dispose() { }

        private void Add(string level, string source, string message, IReadOnlyDictionary<string, string>? context)
        {
            var ctx = context is null || context.Count == 0
                ? ""
                : " | " + string.Join(" ", context.Select(kv => $"{kv.Key}={kv.Value}"));
            lock (_sync) Lines.Add($"{level} [{source}] {message}{ctx}");
        }

        public string Joined
        {
            get { lock (_sync) return string.Join("\n", Lines); }
        }
    }

    private sealed class FakeDnsResolver : IWebDnsResolver
    {
        private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _handler;
        private int _calls;
        private string? _lastHost;

        public int Calls => Volatile.Read(ref _calls);
        public string? LastHost => _lastHost;

        public FakeDnsResolver(params IPAddress[] addresses)
            : this((_, _) => Task.FromResult<IReadOnlyList<IPAddress>>(
                addresses.Length > 0 ? addresses : new[] { PublicIp })) { }

        public FakeDnsResolver(Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> handler) => _handler = handler;

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            _lastHost = host;
            return _handler(host, cancellationToken);
        }
    }

    private sealed class FakeTransport : IWebTransport
    {
        private readonly Func<WebTransportRequest, CancellationToken, Task<WebTransportResponse>> _handler;
        public List<WebTransportRequest> Requests { get; } = new();
        public int Calls => Requests.Count;

        public FakeTransport(WebTransportResponse response) : this((_, _) => Task.FromResult(response)) { }
        public FakeTransport(Func<WebTransportRequest, CancellationToken, Task<WebTransportResponse>> handler) => _handler = handler;

        public Task<WebTransportResponse> SendAsync(WebTransportRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return _handler(request, cancellationToken);
        }
    }

    private static WebTransportResponse JsonResponse(string json, int status = 200, string contentType = "application/json; charset=utf-8", bool truncated = false) => new()
    {
        StatusCode = status,
        ContentType = contentType,
        Body = Encoding.UTF8.GetBytes(json),
        Truncated = truncated
    };

    private static WebTransportResponse StatusResponse(int status, string? location = null) => new()
    {
        StatusCode = status,
        Location = location
    };

    private static BraveWebSearchProvider Provider(IWebTransport transport, IWebDnsResolver resolver, string? key,
        int maxBytes = 65536, string userAgent = "NOMAD-Test/1.0") =>
        new(transport, resolver, () => key, maxBytes, userAgent);

    private static NomadConfig HttpCfg(bool allowNetwork = true, Action<WebConfig>? mutate = null)
    {
        var cfg = new NomadConfig();
        cfg.Web.Provider = WebProviders.Http;
        cfg.Web.UserAgent = "NOMAD-Test/1.0";
        cfg.ToolBroker.AllowNetwork = allowNetwork;
        mutate?.Invoke(cfg.Web);
        return cfg;
    }

    private static async Task<string> ErrorCode(Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<WebException>(action);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        return ex.Code;
    }

    private static string ResultsJson(int count, int start = 1)
    {
        var items = new List<string>();
        for (var i = start; i < start + count; i++)
            items.Add($"{{\"title\":\"Результат {i}\",\"url\":\"https://nomad.example/r{i}\",\"description\":\"Опис {i}\"}}");
        return "{\"web\":{\"results\":[" + string.Join(",", items) + "]}}";
    }

    private const string NormalizationJson = """
    {
      "type": "search",
      "web": {
        "results": [
          { "title": "  NOMAD   BI \n 2.1  ", "url": "https://nomad.example/a", "description": "Перший\tрезультат\n  опис", "extra": "ignored" },
          { "title": "Другий", "url": "https://nomad.example/b", "description": "Другий опис" },
          { "title": "Без URL", "description": "без url" },
          { "title": "Небезпечна схема", "url": "ftp://nomad.example/c", "description": "x" },
          { "title": "Відносний", "url": "/relative", "description": "x" },
          { "title": 123, "url": "https://nomad.example/d", "description": null }
        ]
      }
    }
    """;

    // ==================== 1. ключ і дозвіл ====================

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BraveSearch_WithoutKey_ReturnsKeyMissing_WithoutDnsOrNetwork(string? key)
    {
        var transport = new FakeTransport(JsonResponse(ResultsJson(1)));
        var resolver = new FakeDnsResolver();
        var provider = Provider(transport, resolver, key);

        Assert.False(provider.IsAvailable);
        Assert.False(provider.IsMock);
        Assert.Equal(WebSearchProviderIds.Brave, provider.ProviderId);

        Assert.Equal(WebErrorCodes.ProviderKeyMissing,
            await ErrorCode(() => provider.SearchAsync(new WebSearchRequest { Query = "NOMAD", Limit = 3 }, default)));
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task BraveSearch_ValidatesQueryAndLimit_BeforeDnsOrNetwork()
    {
        var transport = new FakeTransport(JsonResponse(ResultsJson(1)));
        var resolver = new FakeDnsResolver();
        var provider = Provider(transport, resolver, Key);

        Assert.Equal(WebErrorCodes.InvalidQuery, await ErrorCode(() => provider.SearchAsync(new WebSearchRequest { Query = "  ", Limit = 3 }, default)));
        Assert.Equal(WebErrorCodes.InvalidQuery, await ErrorCode(() => provider.SearchAsync(new WebSearchRequest { Query = "x", Limit = 0 }, default)));
        Assert.Equal(WebErrorCodes.InvalidQuery, await ErrorCode(() => provider.SearchAsync(new WebSearchRequest { Query = new string('a', 601), Limit = 3 }, default)));
        // 600 кириличних символів після percent-кодування перевищують ліміт довжини URL пошукового API.
        Assert.Equal(WebErrorCodes.InvalidQuery, await ErrorCode(() => provider.SearchAsync(new WebSearchRequest { Query = new string('я', 600), Limit = 3 }, default)));
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, transport.Calls);
    }

    // ==================== 2. запит: endpoint, кодування, заголовки, pinning ====================

    [Fact]
    public async Task BraveSearch_Request_UsesFixedEndpoint_PinnedIp_JsonFlag_AndAllowedHeaders()
    {
        var transport = new FakeTransport(JsonResponse("""
        {
          "web": {
            "results": [
              { "title": "  NOMAD   BI \n 2.1 ", "url": "https://nomad.example/a", "description": "Перший\tрезультат\n  опис" },
              { "title": "Другий", "url": "https://nomad.example/b", "description": "Другий опис" }
            ]
          }
        }
        """));
        var resolver = new FakeDnsResolver(PublicIp);
        var provider = Provider(transport, resolver, Key);

        const string query = "NOMAD & тест/пошук";
        var r = await provider.SearchAsync(new WebSearchRequest { Query = "  " + query + "  ", Limit = 3 }, default);

        // Рівно один мережевий запит (сторінки результатів автоматично не завантажуються).
        Assert.Equal(1, resolver.Calls);
        Assert.Equal(WebSearchApi.BraveHost, resolver.LastHost);
        var req = Assert.Single(transport.Requests);
        Assert.Equal("GET", req.Method);
        Assert.Equal("api.search.brave.com", req.Url.Host);
        Assert.Equal("https", req.Url.Scheme);
        Assert.Equal(443, req.Url.Port);
        Assert.Equal("/res/v1/web/search", req.Url.AbsolutePath);
        Assert.Equal("q=" + Uri.EscapeDataString(query) + "&count=3&text_decorations=false", req.Url.Query.TrimStart('?'));
        Assert.True(req.AllowJsonResponse);
        Assert.Equal(new[] { PublicIp }, req.ResolvedAddresses);
        Assert.Equal("application/json", req.Headers["Accept"]);
        Assert.Equal(Key, req.Headers["X-Subscription-Token"]);
        Assert.Equal("NOMAD-Test/1.0", req.Headers["User-Agent"]);
        Assert.DoesNotContain(req.Headers.Keys, k => k.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || k.Equals("Cookie", StringComparison.OrdinalIgnoreCase));

        // Нормалізований результат: лише title/url/snippet/position/source, без вигаданих даних.
        Assert.Equal(WebSearchProviderIds.Brave, r.ProviderId);
        Assert.False(string.IsNullOrWhiteSpace(r.ProviderName));
        Assert.False(r.IsMock);
        Assert.True(r.RealSearch);
        Assert.Equal(query, r.Query);
        Assert.Equal(2, r.Results.Count);
        Assert.Equal(2, r.TotalAvailable);
        Assert.False(r.Truncated);
        Assert.Empty(r.Warnings);

        Assert.Equal("NOMAD BI 2.1", r.Results[0].Title);
        Assert.Equal("https://nomad.example/a", r.Results[0].Url);
        Assert.Equal("Перший результат опис", r.Results[0].Snippet);
        Assert.Equal(WebSearchProviderIds.Brave, r.Results[0].Source);
        Assert.Equal(1, r.Results[0].Position);

        Assert.Equal("Другий", r.Results[1].Title);
        Assert.Equal("https://nomad.example/b", r.Results[1].Url);
        Assert.Equal("Другий опис", r.Results[1].Snippet);
        Assert.Equal(WebSearchProviderIds.Brave, r.Results[1].Source);
        Assert.Equal(2, r.Results[1].Position);
    }

    // ==================== 3. нормалізація та стійкість до відсутніх полів ====================

    [Fact]
    public async Task BraveSearch_NormalizesMissingFields_SkipsInvalidUrls_AndAcceptsEmptyResults()
    {
        var transport = new FakeTransport(JsonResponse(NormalizationJson));
        var provider = Provider(transport, new FakeDnsResolver(), Key);

        var r = await provider.SearchAsync(new WebSearchRequest { Query = "NOMAD", Limit = 5 }, default);

        Assert.Equal(3, r.Results.Count);
        Assert.Equal(new[] { "https://nomad.example/a", "https://nomad.example/b", "https://nomad.example/d" }, r.Results.Select(h => h.Url));
        Assert.Equal(new[] { 1, 2, 3 }, r.Results.Select(h => h.Position));
        Assert.All(r.Results, h => Assert.Equal(WebSearchProviderIds.Brave, h.Source));
        // Відсутні/нестрокові поля -> порожні рядки, без падіння й без вигаданих значень.
        Assert.Equal("", r.Results[2].Title);
        Assert.Equal("", r.Results[2].Snippet);
        // Пропущені некоректні записи враховані як обрізання видачі (rawCount > прийнятих).
        Assert.True(r.Truncated);
        Assert.Contains(WebWarnings.ResultsTruncated, r.Warnings);

        // Порожні результати — валідний результат, а не помилка.
        foreach (var json in new[] { """{"web":{"results":[]}}""", """{}""", """{"web":{}}""", """{"web":{"results":null}}""", """{"web":null}""" })
        {
            var empty = Provider(new FakeTransport(JsonResponse(json)), new FakeDnsResolver(), Key);
            var er = await empty.SearchAsync(new WebSearchRequest { Query = "NOMAD", Limit = 5 }, default);
            Assert.Empty(er.Results);
            Assert.Equal(0, er.TotalAvailable);
            Assert.False(er.Truncated);
            Assert.False(er.IsMock);
            Assert.True(er.RealSearch);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{"web":[]}""")]
    [InlineData("""{"web":{"results":{}}}""")]
    public async Task BraveSearch_BadJsonOrUnexpectedStructure_ReturnsProviderBadResponse(string body)
    {
        var transport = new FakeTransport(new WebTransportResponse
        {
            StatusCode = 200,
            ContentType = "application/json",
            Body = Encoding.UTF8.GetBytes(body)
        });
        var provider = Provider(transport, new FakeDnsResolver(), Key);

        Assert.Equal(WebErrorCodes.ProviderBadResponse,
            await ErrorCode(() => provider.SearchAsync(new WebSearchRequest { Query = "NOMAD", Limit = 3 }, default)));
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task BraveSearch_LimitIsClampedToApiMaximum_AndTruncationIsReported()
    {
        // 50 результатів запитується, але API приймає максимум 20 на запит.
        var transport = new FakeTransport(JsonResponse(ResultsJson(20)));
        var provider = Provider(transport, new FakeDnsResolver(), Key);

        var r = await provider.SearchAsync(new WebSearchRequest { Query = "NOMAD", Limit = 50 }, default);

        Assert.Equal(20, r.Results.Count);
        Assert.Equal(20, r.Results[19].Position);
        Assert.True(r.Truncated);
        Assert.Contains(WebWarnings.ResultsTruncated, r.Warnings);
        Assert.Contains("count=20", transport.Requests[0].Url.Query);
        Assert.DoesNotContain("count=50", transport.Requests[0].Url.Query);

        // Ліміт 3 при 5 результатах у відповіді -> рівно 3, без вигаданих позицій.
        var transport2 = new FakeTransport(JsonResponse(ResultsJson(5)));
        var r2 = await Provider(transport2, new FakeDnsResolver(), Key).SearchAsync(new WebSearchRequest { Query = "NOMAD", Limit = 3 }, default);
        Assert.Equal(3, r2.Results.Count);
        Assert.Equal(new[] { 1, 2, 3 }, r2.Results.Select(h => h.Position));
        Assert.True(r2.Truncated);
    }

    // ==================== 4. контрольовані помилки ====================

    [Theory]
    [InlineData(401, WebErrorCodes.ProviderAuthFailed)]
    [InlineData(403, WebErrorCodes.ProviderAuthFailed)]
    [InlineData(429, WebErrorCodes.ProviderRateLimited)]
    [InlineData(500, WebErrorCodes.ProviderError)]
    [InlineData(503, WebErrorCodes.ProviderError)]
    [InlineData(302, WebErrorCodes.ProviderError)]
    [InlineData(400, WebErrorCodes.ProviderError)]
    [InlineData(404, WebErrorCodes.ProviderError)]
    public async Task BraveSearch_MapsHttpStatuses_WithoutAutomaticRetry(int status, string expectedCode)
    {
        var transport = new FakeTransport(StatusResponse(status, status is >= 300 and < 400 ? "https://evil.example/next" : null));
        var provider = Provider(transport, new FakeDnsResolver(), Key);

        Assert.Equal(expectedCode, await ErrorCode(() => provider.SearchAsync(new WebSearchRequest { Query = "NOMAD", Limit = 3 }, default)));
        // Рівно один запит: жодних автоматичних повторів (401/403/429/5xx) і жодного переходу за Location.
        Assert.Equal(1, transport.Calls);
        Assert.Equal(WebSearchApi.BraveHost, transport.Requests[0].Url.Host);
    }

    [Fact]
    public async Task BraveSearch_MapsTransportFailures_OversizeTimeoutAndCancellation()
    {
        var query = new WebSearchRequest { Query = "NOMAD", Limit = 3 };

        // Мережева/з'єднувальна помилка транспорту -> WEB_PROVIDER_ERROR.
        var netFail = new FakeTransport((_, _) => throw new WebException(WebErrorCodes.FetchFailed, "network down"));
        Assert.Equal(WebErrorCodes.ProviderError, await ErrorCode(() => Provider(netFail, new FakeDnsResolver(), Key).SearchAsync(query, default)));
        Assert.Equal(1, netFail.Calls);

        // Непідтримуваний тип вмісту (не JSON) -> WEB_PROVIDER_BAD_RESPONSE.
        var badType = new FakeTransport((_, _) => throw new WebException(WebErrorCodes.ContentTypeNotAllowed, "text/html"));
        Assert.Equal(WebErrorCodes.ProviderBadResponse, await ErrorCode(() => Provider(badType, new FakeDnsResolver(), Key).SearchAsync(query, default)));

        // Перевищення ліміту розміру відповіді -> WEB_RESPONSE_TOO_LARGE.
        var big = new FakeTransport(JsonResponse(ResultsJson(1), truncated: true));
        Assert.Equal(WebErrorCodes.ResponseTooLarge, await ErrorCode(() => Provider(big, new FakeDnsResolver(), Key, maxBytes: 16).SearchAsync(query, default)));

        // Транспорт не повернув відповіді -> WEB_PROVIDER_ERROR (без NRE).
        var nullResp = new FakeTransport((_, _) => Task.FromResult<WebTransportResponse>(null!));
        Assert.Equal(WebErrorCodes.ProviderError, await ErrorCode(() => Provider(nullResp, new FakeDnsResolver(), Key).SearchAsync(query, default)));

        // Інші коди WebException транспорту (наприклад, AddressBlocked) не маскуються.
        var blocked = new FakeTransport((_, _) => throw new WebException(WebErrorCodes.AddressBlocked, "blocked"));
        Assert.Equal(WebErrorCodes.AddressBlocked, await ErrorCode(() => Provider(blocked, new FakeDnsResolver(), Key).SearchAsync(query, default)));

        // Тайм-аут/скасування: OperationCanceledException пробрається нагору (модуль мапить у WEB_TIMEOUT/WEB_CANCELLED).
        var slow = new FakeTransport(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return JsonResponse(ResultsJson(1));
        });
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Provider(slow, new FakeDnsResolver(), Key).SearchAsync(query, cts.Token));
        Assert.Equal(1, slow.Calls);

        // Попередньо скасований токен: жодного DNS/мережевого запиту.
        var resolver = new FakeDnsResolver();
        var transport = new FakeTransport(JsonResponse(ResultsJson(1)));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Provider(transport, resolver, Key).SearchAsync(query, cancelled.Token));
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task BraveSearch_GoesThroughWebUrlGuard_BlocksPrivateAddressesAndDnsFailures()
    {
        var query = new WebSearchRequest { Query = "NOMAD", Limit = 3 };

        // Резолв фіксованого хоста в приватну/loopback-адресу -> WEB_ADDRESS_BLOCKED, транспорт не викликається.
        foreach (var address in new[] { IPAddress.Loopback, IPAddress.Parse("10.0.0.5"), IPAddress.Parse("169.254.169.254"), IPAddress.IPv6Loopback })
        {
            var transport = new FakeTransport(JsonResponse(ResultsJson(1)));
            var resolver = new FakeDnsResolver(address);
            Assert.Equal(WebErrorCodes.AddressBlocked, await ErrorCode(() => Provider(transport, resolver, Key).SearchAsync(query, default)));
            Assert.Equal(1, resolver.Calls);
            Assert.Equal(0, transport.Calls);
        }

        // DNS-помилка або порожній результат резолву -> WEB_DNS_RESOLUTION_FAILED, без мережі.
        var failing = new FakeTransport(JsonResponse(ResultsJson(1)));
        var dnsError = new FakeDnsResolver((_, _) => throw new IOException("dns failure"));
        Assert.Equal(WebErrorCodes.DnsResolutionFailed, await ErrorCode(() => Provider(failing, dnsError, Key).SearchAsync(query, default)));
        Assert.Equal(0, failing.Calls);

        var emptyDns = new FakeDnsResolver((_, _) => Task.FromResult<IReadOnlyList<IPAddress>>(Array.Empty<IPAddress>()));
        Assert.Equal(WebErrorCodes.DnsResolutionFailed, await ErrorCode(() => Provider(failing, emptyDns, Key).SearchAsync(query, default)));
        Assert.Equal(0, failing.Calls);
    }

    // ==================== 5. модуль: дозвіл, статус, журнал ====================

    [Fact]
    public async Task WebModule_RealSearch_WorksWithExplicitPermissionAndKey_AndLogsWithoutSecrets()
    {
        var cfg = HttpCfg(allowNetwork: true, w => w.MaxResults = 2);
        var transport = new FakeTransport(JsonResponse(ResultsJson(5)));
        var resolver = new FakeDnsResolver(PublicIp);
        var log = new CaptureLog();
        var module = new WebModule(cfg, log, null, null, resolver, null, null, transport, () => Key);

        var status = module.GetStatus();
        Assert.Equal(WebProviders.Http, status.ProviderId);
        Assert.False(status.IsMock);
        Assert.True(status.RealTransportImplemented);
        Assert.Equal(WebTransportStates.Available, status.TransportStatus);
        Assert.True(status.TransportAvailable);
        Assert.True(status.NetworkAllowed);
        Assert.True(status.SearchApiKeyConfigured);
        Assert.True(status.SearchProviderAvailable);
        Assert.True(status.RealSearchAvailable);
        Assert.False(string.IsNullOrWhiteSpace(status.SearchProviderName));
        Assert.DoesNotContain(WebWarnings.MockProvider, status.Warnings);
        Assert.DoesNotContain(WebWarnings.SearchApiKeyMissing, status.Warnings);
        Assert.DoesNotContain(WebWarnings.NetworkNotAllowed, status.Warnings);
        Assert.DoesNotContain(WebWarnings.RealSearchNotImplemented, status.Warnings);

        const string query = "секретний запит & тест";
        var r = await module.SearchAsync(query, 5);

        Assert.Equal(query, r.Query);
        Assert.Equal(WebSearchProviderIds.Brave, r.ProviderId);
        Assert.False(r.IsMock);
        Assert.True(r.RealSearch);
        Assert.Equal(2, r.Results.Count); // обрізано до web.maxResults=2
        Assert.Equal(new[] { 1, 2 }, r.Results.Select(h => h.Position));
        Assert.All(r.Results, h => Assert.Equal(WebSearchProviderIds.Brave, h.Source));
        Assert.Contains(WebWarnings.LimitClamped, r.Warnings);
        Assert.Equal(1, transport.Calls);
        Assert.Equal(1, resolver.Calls);
        Assert.Contains("count=2", transport.Requests[0].Url.Query);
        Assert.Contains("q=" + Uri.EscapeDataString(query), transport.Requests[0].Url.Query);

        // Журнал: лише статус/тривалість/кількість результатів; без тексту запиту, ключа й заголовків авторизації.
        var logText = log.Joined;
        Assert.Contains("search_start", logText);
        Assert.Contains("search_done", logText);
        Assert.Contains("провайдер=brave", logText);
        Assert.Contains("mock=no", logText);
        Assert.Contains("результатів=2", logText);
        Assert.Contains("тривалість=", logText);
        Assert.DoesNotContain(query, logText);
        Assert.DoesNotContain("секретний", logText);
        Assert.DoesNotContain(Uri.EscapeDataString(query), logText);
        Assert.DoesNotContain(Key, logText);
        Assert.DoesNotContain("x-subscription-token", logText.ToLowerInvariant());
    }

    [Fact]
    public async Task WebModule_RealSearch_BlockedWithoutPermissionOrKey_WithoutAnyNetworkRequest()
    {
        // provider=http + allowNetwork=false (ключ є): відмова політики, жодного DNS/мережевого запиту.
        var blockedCfg = HttpCfg(allowNetwork: false);
        var blockedTransport = new FakeTransport(JsonResponse(ResultsJson(1)));
        var blockedResolver = new FakeDnsResolver();
        var blockedLog = new CaptureLog();
        var blocked = new WebModule(blockedCfg, blockedLog, null, null, blockedResolver, null, null, blockedTransport, () => Key);
        Assert.Equal(WebErrorCodes.NetworkNotAllowed, await ErrorCode(() => blocked.SearchAsync("секретний запит")));
        Assert.Equal(0, blockedResolver.Calls);
        Assert.Equal(0, blockedTransport.Calls);
        Assert.Contains("search_blocked", blockedLog.Joined);
        Assert.Contains(WebErrorCodes.NetworkNotAllowed, blockedLog.Joined);
        Assert.DoesNotContain("секретний", blockedLog.Joined);
        Assert.DoesNotContain(Key, blockedLog.Joined);

        // provider=http + allowNetwork=true, але ключа немає: WEB_PROVIDER_KEY_MISSING, без DNS/мережі.
        var noKeyCfg = HttpCfg(allowNetwork: true);
        var noKeyTransport = new FakeTransport(JsonResponse(ResultsJson(1)));
        var noKeyResolver = new FakeDnsResolver();
        var noKey = new WebModule(noKeyCfg, new CaptureLog(), null, null, noKeyResolver, null, null, noKeyTransport, () => null);
        var ns = noKey.GetStatus();
        Assert.False(ns.SearchApiKeyConfigured);
        Assert.False(ns.SearchProviderAvailable);
        Assert.False(ns.RealSearchAvailable);
        Assert.True(ns.TransportAvailable);
        Assert.Contains(WebWarnings.SearchApiKeyMissing, ns.Warnings);
        Assert.Equal(WebErrorCodes.ProviderKeyMissing, await ErrorCode(() => noKey.SearchAsync("запит")));
        Assert.Equal(0, noKeyResolver.Calls);
        Assert.Equal(0, noKeyTransport.Calls);

        // provider=http + enabled=false: WEB_DISABLED до будь-яких перевірок.
        var offCfg = HttpCfg(allowNetwork: true, w => w.Enabled = false);
        var offTransport = new FakeTransport(JsonResponse(ResultsJson(1)));
        var offResolver = new FakeDnsResolver();
        var off = new WebModule(offCfg, new CaptureLog(), null, null, offResolver, null, null, offTransport, () => Key);
        var os = off.GetStatus();
        Assert.False(os.RealSearchAvailable);
        Assert.False(os.SearchProviderAvailable);
        Assert.Equal(WebErrorCodes.Disabled, await ErrorCode(() => off.SearchAsync("запит")));
        Assert.Equal(0, offResolver.Calls);
        Assert.Equal(0, offTransport.Calls);

        // Типовий mock: працює без ключа й без мережі, явно позначений, з позиціями 1..n.
        var mock = new WebModule(new NomadConfig(), new CaptureLog(), null, null, null, null, null, null, () => null);
        var mr = await mock.SearchAsync("NOMAD", 3);
        Assert.True(mr.IsMock);
        Assert.False(mr.RealSearch);
        Assert.Equal(WebProviders.Mock, mr.ProviderId);
        Assert.Equal(new[] { 1, 2, 3 }, mr.Results.Select(h => h.Position));
        Assert.All(mr.Results, h => Assert.Equal(WebProviders.Mock, h.Source));
        var ms = mock.GetStatus();
        Assert.True(ms.IsMock);
        Assert.False(ms.RealSearchAvailable);
        Assert.False(ms.SearchApiKeyConfigured);
    }

    [Fact]
    public async Task WebModule_RealSearch_ProviderErrors_PropagateAsStableCodes_AndAreLoggedWithoutSecrets()
    {
        // 429 -> WEB_PROVIDER_RATE_LIMITED, рівно один запит (без повторів).
        var rateCfg = HttpCfg(allowNetwork: true);
        var rateTransport = new FakeTransport(StatusResponse(429));
        var rateLog = new CaptureLog();
        var rate = new WebModule(rateCfg, rateLog, null, null, new FakeDnsResolver(), null, null, rateTransport, () => Key);
        Assert.Equal(WebErrorCodes.ProviderRateLimited, await ErrorCode(() => rate.SearchAsync("таємний запит")));
        Assert.Equal(1, rateTransport.Calls);
        var logText = rateLog.Joined;
        Assert.Contains("search_failed", logText);
        Assert.Contains("errorCode=" + WebErrorCodes.ProviderRateLimited, logText);
        Assert.Contains("провайдер=brave", logText);
        Assert.DoesNotContain("таємний", logText);
        Assert.DoesNotContain(Key, logText);

        // 401 -> WEB_PROVIDER_AUTH_FAILED, рівно один запит.
        var authTransport = new FakeTransport(StatusResponse(401));
        var auth = new WebModule(HttpCfg(allowNetwork: true), new CaptureLog(), null, null, new FakeDnsResolver(), null, null, authTransport, () => Key);
        Assert.Equal(WebErrorCodes.ProviderAuthFailed, await ErrorCode(() => auth.SearchAsync("запит")));
        Assert.Equal(1, authTransport.Calls);

        // 500 -> WEB_PROVIDER_ERROR.
        var errTransport = new FakeTransport(StatusResponse(500));
        var err = new WebModule(HttpCfg(allowNetwork: true), new CaptureLog(), null, null, new FakeDnsResolver(), null, null, errTransport, () => Key);
        Assert.Equal(WebErrorCodes.ProviderError, await ErrorCode(() => err.SearchAsync("запит")));
        Assert.Equal(1, errTransport.Calls);

        // Тайм-аут модуля (web.timeoutSeconds=1) -> WEB_TIMEOUT, без зависання.
        var slowCfg = HttpCfg(allowNetwork: true, w => w.TimeoutSeconds = 1);
        var slowTransport = new FakeTransport(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return JsonResponse(ResultsJson(1));
        });
        var slow = new WebModule(slowCfg, new CaptureLog(), null, null, new FakeDnsResolver(), null, null, slowTransport, () => Key);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(WebErrorCodes.Timeout, await ErrorCode(() => slow.SearchAsync("повільно")));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"тайм-аут застосовано занадто пізно: {sw.Elapsed}");

        // Скасування викликачем -> WEB_CANCELLED.
        var cancelTransport = new FakeTransport(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return JsonResponse(ResultsJson(1));
        });
        var cancel = new WebModule(HttpCfg(allowNetwork: true), new CaptureLog(), null, null, new FakeDnsResolver(), null, null, cancelTransport, () => Key);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        Assert.Equal(WebErrorCodes.Cancelled, await ErrorCode(() => cancel.SearchAsync("скасовано", null, cts.Token)));
    }

    // ==================== 6. інструменти Tool Broker: вихідний формат ====================

    [Fact]
    public async Task WebSearchAndStatusTools_RealResult_IsNormalizedWithPosition_AndNotLabelledMock()
    {
        using var ws = new TestWorkspace("web-search-tool-real");
        using var app = FsTest.NewApp(ws);
        var cfg = HttpCfg(allowNetwork: true);
        var transport = new FakeTransport(JsonResponse("""
        {
          "web": {
            "results": [
              { "title": "Перший", "url": "https://nomad.example/1", "description": "Опис перший" },
              { "title": "Другий", "url": "https://nomad.example/2", "description": "Опис другий" }
            ]
          }
        }
        """));
        var module = new WebModule(cfg, app.Logger, null, null, new FakeDnsResolver(), null, null, transport, () => Key);
        var context = new ToolExecutionContext
        {
            Paths = app.Paths,
            Config = app.Config,
            Log = app.Logger,
            Database = app.Database,
            Registry = app.ToolBroker!.Registry,
            Web = module
        };

        var outcome = await new WebSearchTool().ExecuteAsync(
            new ToolRequest { ToolId = "web.search", Parameters = new JsonObject { ["query"] = "NOMAD", ["limit"] = 2 } },
            context, default);

        Assert.True(outcome.Success, outcome.Message);
        Assert.DoesNotContain("MOCK", outcome.Message);
        Assert.Contains("реальний", outcome.Message);
        var data = outcome.Data!.AsObject();
        Assert.False(data["isMock"]!.GetValue<bool>());
        Assert.True(data["realSearch"]!.GetValue<bool>());
        Assert.Equal(WebSearchProviderIds.Brave, data["providerId"]!.GetValue<string>());
        Assert.Equal(2, data["count"]!.GetValue<int>());
        var results = data["results"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.Equal("Перший", results[0]!["title"]!.GetValue<string>());
        Assert.Equal("https://nomad.example/1", results[0]!["url"]!.GetValue<string>());
        Assert.Equal("Опис перший", results[0]!["snippet"]!.GetValue<string>());
        Assert.Equal(1, results[0]!["position"]!.GetValue<int>());
        Assert.Equal("brave", results[0]!["source"]!.GetValue<string>());
        Assert.Equal(2, results[1]!["position"]!.GetValue<int>());
        Assert.Equal("brave", results[1]!["source"]!.GetValue<string>());
        Assert.Single(transport.Requests); // сторінки результатів не завантажувалися

        var statusOutcome = await new WebStatusTool().ExecuteAsync(
            new ToolRequest { ToolId = "web.status", Parameters = new JsonObject() }, context, default);
        Assert.True(statusOutcome.Success, statusOutcome.Message);
        var sdata = statusOutcome.Data!.AsObject();
        Assert.True(sdata["searchApiKeyConfigured"]!.GetValue<bool>());
        Assert.True(sdata["searchProviderAvailable"]!.GetValue<bool>());
        Assert.True(sdata["realSearchAvailable"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace(sdata["searchProviderName"]!.GetValue<string>()));
        Assert.Contains("Brave", statusOutcome.Message);
        Assert.DoesNotContain("недоступний", statusOutcome.Message);

        // Без ключа інструмент повертає контрольовану помилку WEB_PROVIDER_KEY_MISSING і жодних даних.
        var noKeyModule = new WebModule(HttpCfg(allowNetwork: true), app.Logger, null, null, new FakeDnsResolver(), null, null,
            new FakeTransport(JsonResponse(ResultsJson(1))), () => null);
        var noKeyContext = new ToolExecutionContext
        {
            Paths = app.Paths,
            Config = app.Config,
            Log = app.Logger,
            Database = app.Database,
            Registry = app.ToolBroker.Registry,
            Web = noKeyModule
        };
        var failOutcome = await new WebSearchTool().ExecuteAsync(
            new ToolRequest { ToolId = "web.search", Parameters = new JsonObject { ["query"] = "NOMAD" } },
            noKeyContext, default);
        Assert.False(failOutcome.Success);
        Assert.Equal(WebErrorCodes.ProviderKeyMissing, failOutcome.ErrorCode);
        Assert.Null(failOutcome.Data);
    }
}
