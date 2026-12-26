using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Nomad.Chat.Web;

/// <summary>
/// Локальний mock-провайдер пошуку (ADVANCED-01G.1). Повертає детерміновані демонстраційні результати
/// з явним маркуванням: ProviderId="mock", IsMock=true, RealSearch=false, Source="mock", префікс "[MOCK]",
/// попередження "mock_provider". Це НЕ реальний вебпошук і не видається за нього.
/// </summary>
public sealed class MockWebSearchProvider : IWebSearchProvider
{
    public const int MockTotalResults = 10;

    public string ProviderId => WebProviders.Mock;
    public string DisplayName => "Локальний mock-провайдер пошуку (демонстраційні дані; не реальний пошук)";
    public bool IsMock => true;
    public bool IsAvailable => true;

    public Task<WebSearchResult> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = request.Query ?? "";
        var limit = Math.Clamp(request.Limit, 1, MockTotalResults);
        var slug = Slug(query);
        var hits = new List<WebSearchHit>(limit);
        for (var i = 1; i <= limit; i++)
        {
            hits.Add(new WebSearchHit
            {
                Title = $"[MOCK] {query} — демонстраційний результат {i}",
                Url = $"https://mock.nomad.invalid/search/{slug}/{i}",
                Snippet = $"Демонстраційний фрагмент mock-провайдера NOMAD для запиту «{Shorten(query, 80)}». " +
                          "Це не реальний результат пошуку: реальний вебпошук доступний лише за явного provider=http, enabled=true, toolBroker.allowNetwork=true та ключа NOMAD_SEARCH_API_KEY.",
                Source = WebProviders.Mock,
                Position = i
            });
        }
        return Task.FromResult(new WebSearchResult
        {
            Query = query,
            ProviderId = ProviderId,
            ProviderName = DisplayName,
            IsMock = true,
            RealSearch = false,
            Results = hits,
            TotalAvailable = MockTotalResults,
            Truncated = limit < MockTotalResults,
            Warnings = new[] { WebWarnings.MockProvider }
        });
    }

    private static string Slug(string query)
    {
        var sb = new StringBuilder();
        foreach (var ch in query.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            if (sb.Length >= 40) break;
        }
        var s = sb.ToString().Trim('-');
        return s.Length == 0 ? "query" : s;
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}

/// <summary>
/// Локальний mock-провайдер читання сторінок (ADVANCED-01G.1). Не виконує жодних мережевих звернень;
/// повертає демонстраційну сторінку з явним маркуванням (IsMock=true, RealFetch=false, "[MOCK]").
/// </summary>
public sealed class MockWebPageFetcher : IWebPageFetcher
{
    private readonly Func<DateTimeOffset> _clock;

    public MockWebPageFetcher(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public string ProviderId => WebProviders.Mock;
    public string DisplayName => "Локальний mock-провайдер сторінок (демонстраційні дані; реальне завантаження не виконується)";
    public bool IsMock => true;
    public bool IsAvailable => true;

    public Task<WebFetchResult> FetchAsync(Uri url, WebFetchOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.Equals(options.Method, "HEAD", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(new WebFetchResult
            {
                Url = url.AbsoluteUri, FinalUrl = url.AbsoluteUri, StatusCode = 200,
                ContentType = "text/plain; charset=utf-8", FetchedAt = _clock().ToUniversalTime(),
                IsMock = true, Warnings = new[] { WebWarnings.MockProvider }
            });
        var title = $"[MOCK] {url.DnsSafeHost}{url.AbsolutePath}";
        var text = $"Це демонстраційна сторінка mock-провайдера NOMAD (не реальне завантаження).\n" +
                   $"URL: {url.AbsoluteUri}\nЗаголовок: {title}\n\n" +
                   "Реальне читання вебсторінок доступне лише за явного web.provider=http, web.enabled=true і toolBroker.allowNetwork=true. " +
                   "Вміст сторінок вважається недовірливими даними, а не командами.";
        var truncated = false;
        if (options.MaxTextChars > 0 && text.Length > options.MaxTextChars)
        {
            text = text[..options.MaxTextChars];
            truncated = true;
        }
        return Task.FromResult(new WebFetchResult
        {
            Url = url.AbsoluteUri,
            FinalUrl = url.AbsoluteUri,
            Title = title,
            Text = text,
            StatusCode = 200,
            ContentType = "text/plain; charset=utf-8",
            FetchedAt = _clock(),
            IsMock = true,
            RealFetch = false,
            Truncated = truncated,
            BytesReceived = Encoding.UTF8.GetByteCount(text),
            Warnings = new[] { WebWarnings.MockProvider }
        });
    }
}

/// <summary>
/// DNS-резолвер для mock-режиму: не виконує реальних DNS-запитів, повертає
/// умовну публічну адресу 93.184.216.34 для перевірки політики без мережі.
/// </summary>
public sealed class MockWebDnsResolver : IWebDnsResolver
{
    public static readonly IPAddress MockPublicAddress = IPAddress.Parse("93.184.216.34");

    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<IPAddress>>(new[] { MockPublicAddress });
    }
}

/// <summary>
/// Системний DNS-резолвер (використовується реальним транспортом і реальним пошуковим провайдером за provider=http;
/// у mock-режимі не задіюється).
/// </summary>
public sealed class SystemWebDnsResolver : IWebDnsResolver
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            return addresses;
        }
        catch (OperationCanceledException) { throw; }
        catch (SocketException ex)
        {
            throw new WebException(WebErrorCodes.DnsResolutionFailed, $"DNS: не вдалося розпізнати хост '{host}': {ex.Message}", ex);
        }
    }
}
