using System.Diagnostics;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;
using Nomad.Core.Resources;
using Nomad.Core.Storage;

namespace Nomad.Chat.Web;

/// <summary>
/// Веб-модуль NOMAD (ADVANCED-01G.1 — каркас; ADVANCED-01G.2 — реальний HTTP-транспорт; ADVANCED-01G.3 — реальний пошук).
/// Конфігурація (NomadConfig.Web), контракти search(query, limit) / fetch(url), політика безпеки URL,
/// явно позначений mock-провайдер (типово; демонстраційні дані, не реальний пошук), реальний HTTP-транспорт
/// BclHttpWebTransport і реальний пошуковий провайдер BraveWebSearchProvider — лише за явного provider=http,
/// enabled=true, toolBroker.allowNetwork=true та ключа NOMAD_SEARCH_API_KEY (без ключа — контрольована відмова
/// без мережевого запиту). Статична навігація та кеш доступні через WebModule; JS-рушій відсутній.
/// Журналювання — у кореневий журнал (INomadLog, джерело "web") і system_events (kind="web"); секрети не пишуться,
/// текст запиту, URL query-параметри й текст сторінок не журналюються.
/// </summary>
public sealed partial class WebModule
{
    public const string LogSource = "web";
    public const string EventKind = "web";

    private readonly NomadConfig _config;
    private readonly INomadLog _log;
    private readonly NomadDatabase? _db;
    private readonly Func<DateTimeOffset> _clock;
    private readonly IWebDnsResolver _resolver;
    private readonly IWebSearchProvider? _search;
    private readonly IWebPageFetcher? _fetch;
    private readonly IWebTransport? _transport;
    private readonly WebPageCache? _cache;
    private readonly WebNavigationHistory _history = new();

    public WebModule(NomadConfig config, INomadLog log, NomadDatabase? database = null, Func<DateTimeOffset>? clock = null,
        IWebDnsResolver? resolver = null, IWebSearchProvider? searchProvider = null, IWebPageFetcher? pageFetcher = null,
        IWebTransport? transport = null, Func<string?>? searchApiKeyProvider = null, string? root = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _db = database;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _transport = transport;
        if (root is not null)
            _cache = new WebPageCache(root, config.Web, ResourcePolicy.EffectiveDiskReserveGb(root, config.Resources.DiskReserveGb), _clock);
        var provider = (config.Web.Provider ?? "").Trim().ToLowerInvariant();
        if (provider == WebProviders.Mock)
        {
            // Mock-режим: жодних мережевих звернень і жодних реальних DNS-запитів.
            _resolver = resolver ?? new MockWebDnsResolver();
            _search = searchProvider ?? new MockWebSearchProvider();
            _fetch = pageFetcher ?? new MockWebPageFetcher(_clock);
        }
        else if (provider == WebProviders.Http)
        {
            // ADVANCED-01G.2: реальний HTTP-транспорт BCL (без нових залежностей). Усі перевірки безпеки —
            // у WebUrlGuard/GuardedWebFetcher; транспорт підключається лише до перевірених IP (BL-83).
            // ADVANCED-01G.3: реальний пошук — Brave Search API через той самий транспорт і WebUrlGuard;
            // ключ — лише зі змінної середовища NOMAD_SEARCH_API_KEY (без ключа — відмова без мережі).
            _resolver = resolver ?? new SystemWebDnsResolver();
            _transport = transport ?? new BclHttpWebTransport();
            _fetch = pageFetcher ?? new GuardedWebFetcher(_transport, _resolver, _clock);
            _search = searchProvider ?? new BraveWebSearchProvider(_transport, _resolver, searchApiKeyProvider,
                config.Web.MaxResponseBytes, config.Web.UserAgent);
        }
        else
        {
            // "none" або невідомий провайдер: провайдери відсутні (WEB_PROVIDER_UNAVAILABLE).
            _resolver = resolver ?? new MockWebDnsResolver();
            _search = searchProvider;
            _fetch = pageFetcher;
        }
    }

    public WebConfig Config => _config.Web;

    /// <summary>
    /// Стан веб-модуля: правдиво показує доступність реального транспорту й пошуку та причини блокування
    /// (provider, enabled, toolBroker.allowNetwork); mock ніколи не видається за реальний пошук.
    /// </summary>
    public WebModuleStatus GetStatus()
    {
        var cfg = _config.Web;
        var provider = (cfg.Provider ?? "").Trim().ToLowerInvariant();
        var isHttp = provider == WebProviders.Http;
        var networkAllowed = _config.ToolBroker.AllowNetwork;
        var searchIsReal = _search is not null && !_search.IsMock;
        var searchKeyConfigured = searchIsReal && _search!.IsAvailable;
        // Реальний пошук доступний лише за provider=http + enabled=true + allowNetwork=true + налаштованого ключа.
        var searchAllowed = !isHttp || (cfg.Enabled && networkAllowed);
        var realSearchAvailable = searchIsReal && searchKeyConfigured && searchAllowed;
        var isMock = _search?.IsMock ?? _fetch?.IsMock ?? false;
        var transportImplemented = isHttp && _transport is not null;
        string transportStatus;
        if (isHttp)
        {
            if (!transportImplemented) transportStatus = WebTransportStates.NotConfigured;
            else if (!cfg.Enabled) transportStatus = WebTransportStates.Disabled;
            else if (!networkAllowed) transportStatus = WebTransportStates.BlockedByPolicy;
            else transportStatus = WebTransportStates.Available;
        }
        else
        {
            transportStatus = WebTransportStates.NotSelected;
        }

        var warnings = new List<string>();
        if (!cfg.Enabled) warnings.Add(WebWarnings.WebDisabled);
        if (provider == WebProviders.Mock)
        {
            warnings.Add(WebWarnings.MockProvider);
            warnings.Add(WebWarnings.RealSearchNotImplemented);
            warnings.Add(WebWarnings.RealTransportNotSelected);
        }
        else if (isHttp)
        {
            if (!transportImplemented)
            {
                warnings.Add(WebWarnings.RealTransportNotImplemented);
                warnings.Add(WebWarnings.TransportNotConfigured);
            }
            else if (!networkAllowed)
            {
                warnings.Add(WebWarnings.NetworkNotAllowed);
            }
            if (!searchKeyConfigured) warnings.Add(WebWarnings.SearchApiKeyMissing);
        }
        else
        {
            warnings.Add(WebWarnings.ProviderNone);
            warnings.Add(WebWarnings.RealSearchNotImplemented);
            warnings.Add(WebWarnings.RealTransportNotSelected);
        }

        return new WebModuleStatus
        {
            State = cfg.Enabled ? WebModuleStates.Ready : WebModuleStates.Disabled,
            Enabled = cfg.Enabled,
            ProviderId = provider,
            ProviderName = provider == WebProviders.Mock
                ? _search?.DisplayName ?? _fetch?.DisplayName ?? ""
                : isHttp ? _fetch?.DisplayName ?? "" : "",
            IsMock = isMock,
            RealSearchAvailable = realSearchAvailable,
            RealTransportImplemented = transportImplemented,
            TransportStatus = transportStatus,
            TransportAvailable = transportStatus == WebTransportStates.Available,
            NetworkAllowed = networkAllowed,
            SearchProviderName = _search?.DisplayName ?? "",
            SearchApiKeyConfigured = searchKeyConfigured,
            SearchProviderAvailable = _search is not null && _search.IsAvailable && searchAllowed,
            FetchProviderAvailable = _fetch is not null && _fetch.IsAvailable &&
                                     (!isHttp || (cfg.Enabled && networkAllowed)),
            MaxResults = cfg.MaxResults,
            MaxQueryChars = cfg.MaxQueryChars,
            MaxTextChars = cfg.MaxTextChars,
            Safety = new WebSafetyPolicy
            {
                BlockedAddressRanges = WebUrlGuard.BlockedAddressRanges,
                TimeoutSeconds = cfg.TimeoutSeconds,
                MaxResponseBytes = cfg.MaxResponseBytes,
                MaxRedirects = cfg.MaxRedirects
            },
            Warnings = warnings
        };
    }

    /// <summary>Пошук: search(query, limit). Повертає результат із явним маркуванням mock/реального провайдера.</summary>
    public async Task<WebSearchResult> SearchAsync(string? query, int? limit = null, CancellationToken cancellationToken = default)
    {
        var cfg = _config.Web;
        EnsureEnabled(cfg);
        var q = (query ?? "").Trim();
        if (q.Length == 0)
            throw new WebException(WebErrorCodes.InvalidQuery, "Пошуковий запит не може бути порожнім.");
        if (q.Length > cfg.MaxQueryChars)
            throw new WebException(WebErrorCodes.InvalidQuery, $"Пошуковий запит перевищує ліміт {cfg.MaxQueryChars} символів.");
        var requested = limit ?? cfg.MaxResults;
        if (requested < 1)
            throw new WebException(WebErrorCodes.InvalidQuery, "Ліміт результатів має бути не менше 1.");
        var take = Math.Min(requested, cfg.MaxResults);
        var provider = _search;
        if (provider is null)
            throw new WebException(WebErrorCodes.ProviderUnavailable,
                $"Провайдер вебпошуку '{cfg.Provider}' недоступний: реальний вебпошук не налаштовано (доступний лише явно позначений mock або provider=http із ключем).");

        // ADVANCED-01G.3 §4: реальний пошук — лише за provider=http, enabled=true та toolBroker.allowNetwork=true.
        // Політика Tool Broker також повертає DENY; перевірка тут — захист у глибину для прямих викликів модуля.
        if (string.Equals((cfg.Provider ?? "").Trim(), WebProviders.Http, StringComparison.OrdinalIgnoreCase) &&
            !provider.IsMock && !_config.ToolBroker.AllowNetwork)
        {
            LogEvent("search_blocked", $"Реальний вебпошук заблоковано політикою: код={WebErrorCodes.NetworkNotAllowed}, провайдер={provider.ProviderId}, довжина запиту={q.Length}.",
                new() { ["phase"] = "blocked", ["provider"] = provider.ProviderId, ["errorCode"] = WebErrorCodes.NetworkNotAllowed, ["queryLength"] = q.Length.ToString() });
            throw new WebException(WebErrorCodes.NetworkNotAllowed,
                "Реальний вебпошук заборонено політикою (toolBroker.allowNetwork=false).");
        }

        // Без ключа реальний провайдер недоступний: контрольована відмова без жодного мережевого/DNS-запиту.
        if (!provider.IsAvailable)
        {
            if (!provider.IsMock)
            {
                LogEvent("search_blocked", $"Реальний вебпошук недоступний: код={WebErrorCodes.ProviderKeyMissing}, провайдер={provider.ProviderId}, довжина запиту={q.Length}.",
                    new() { ["phase"] = "blocked", ["provider"] = provider.ProviderId, ["errorCode"] = WebErrorCodes.ProviderKeyMissing, ["queryLength"] = q.Length.ToString() });
                throw new WebException(WebErrorCodes.ProviderKeyMissing,
                    $"Ключ пошукового API не налаштовано: задайте змінну середовища {WebSearchApi.ApiKeyEnvironmentVariable} (без мережевого запиту).");
            }
            throw new WebException(WebErrorCodes.ProviderUnavailable,
                $"Провайдер вебпошуку '{cfg.Provider}' недоступний (доступний лише явно позначений mock).");
        }

        var sw = Stopwatch.StartNew();
        LogEvent("search_start", $"Вебпошук розпочато: провайдер={provider.ProviderId}, mock={(provider.IsMock ? "yes" : "no")}, довжина запиту={q.Length}, ліміт={take}.",
            new() { ["phase"] = "start", ["provider"] = provider.ProviderId, ["isMock"] = provider.IsMock ? "yes" : "no", ["queryLength"] = q.Length.ToString(), ["limit"] = take.ToString() });
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, cfg.TimeoutSeconds)));
            WebSearchResult result;
            try
            {
                result = await provider.SearchAsync(new WebSearchRequest { Query = q, Limit = take }, timeoutCts.Token).ConfigureAwait(false)
                         ?? throw new WebException(WebErrorCodes.ProviderUnavailable, "Провайдер пошуку не повернув результату.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new WebException(WebErrorCodes.Timeout, $"Вебпошук перевищив тайм-аут {cfg.TimeoutSeconds} с.");
            }
            catch (OperationCanceledException)
            {
                throw new WebException(WebErrorCodes.Cancelled, "Вебпошук скасовано.");
            }

            var all = result.Results ?? Array.Empty<WebSearchHit>();
            var hits = all.Take(take).ToList();
            var warnings = (result.Warnings ?? Array.Empty<string>()).ToList();
            if (take < requested) warnings.Add(WebWarnings.LimitClamped);
            if (hits.Count < all.Count) warnings.Add(WebWarnings.ResultsTruncated);
            // Маркування mock не може бути знято провайдером: якщо провайдер mock — IsMock=true, RealSearch=false завжди.
            var final = result with
            {
                Query = q,
                ProviderId = provider.ProviderId,
                ProviderName = provider.DisplayName,
                IsMock = provider.IsMock || result.IsMock,
                RealSearch = !provider.IsMock && result.RealSearch,
                Results = hits,
                Warnings = warnings.Distinct(StringComparer.Ordinal).ToList()
            };
            LogEvent("search_done", $"Вебпошук завершено: провайдер={provider.ProviderId}, mock={(final.IsMock ? "yes" : "no")}, результатів={hits.Count}, тривалість={sw.ElapsedMilliseconds} мс.",
                new() { ["phase"] = "done", ["provider"] = provider.ProviderId, ["isMock"] = final.IsMock ? "yes" : "no", ["results"] = hits.Count.ToString(), ["durationMs"] = sw.ElapsedMilliseconds.ToString(), ["outcome"] = "ok" });
            return final;
        }
        catch (WebException ex)
        {
            LogEvent("search_failed", $"Вебпошук не виконано: код={ex.Code}, провайдер={provider.ProviderId}, тривалість={sw.ElapsedMilliseconds} мс.",
                new() { ["phase"] = "failed", ["provider"] = provider.ProviderId, ["errorCode"] = ex.Code, ["durationMs"] = sw.ElapsedMilliseconds.ToString() });
            throw;
        }
    }

    /// <summary>
    /// Читання сторінки: fetch(url). URL перевіряється політикою безпеки (схема, хост, IP, DNS) ДО звернення
    /// до провайдера; небезпечні адреси відхиляються з кодом WebErrorCodes. Вміст — недовірливі дані.
    /// </summary>
    public Task<WebFetchResult> FetchAsync(string? url, CancellationToken cancellationToken = default) =>
        FetchWithCacheAsync(url, WebCachePolicy.PreferCache, cancellationToken);

    public Task<WebFetchResult> HeadAsync(string? url, CancellationToken cancellationToken = default) =>
        FetchCoreAsync(url, true, cancellationToken);

    internal async Task<WebFetchResult> FetchCoreAsync(string? url, bool head, CancellationToken cancellationToken,
        Browser.BrowserCookieStore? cookies = null, Uri? initiator = null)
    {
        var cfg = _config.Web;
        EnsureEnabled(cfg);
        var fetcher = _fetch;
        if (fetcher is null)
            throw new WebException(WebErrorCodes.ProviderUnavailable,
                $"Провайдер читання сторінок '{cfg.Provider}' недоступний: реальний вебдоступ не налаштовано (доступний лише явно позначений mock).");

        // ADVANCED-01G.2 §5: реальний доступ — лише за явного provider=http, enabled=true та allowNetwork=true.
        // Політика Tool Broker також повертає DENY; перевірка тут — захист у глибину для прямих викликів модуля.
        if (string.Equals((cfg.Provider ?? "").Trim(), WebProviders.Http, StringComparison.OrdinalIgnoreCase) &&
            !fetcher.IsMock && !_config.ToolBroker.AllowNetwork)
        {
            LogEvent("fetch_blocked", $"Реальний веб-доступ заблоковано політикою: код={WebErrorCodes.NetworkNotAllowed}, провайдер={fetcher.ProviderId}, хост={TryHost(url)}.",
                new() { ["phase"] = "blocked", ["provider"] = fetcher.ProviderId, ["errorCode"] = WebErrorCodes.NetworkNotAllowed, ["host"] = TryHost(url) });
            throw new WebException(WebErrorCodes.NetworkNotAllowed,
                "Реальний веб-доступ заборонено політикою (toolBroker.allowNetwork=false).");
        }

        var sw = Stopwatch.StartNew();
        // Тайм-аут покриває і перевірку URL/DNS, і саме читання: DNS-резолв майбутнього транспорту не може зависати поза лімітом.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, cfg.TimeoutSeconds)));
        Uri uri;
        try
        {
            uri = await WebUrlGuard.ValidateAsync(url, _resolver, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (WebException ex)
        {
            LogEvent("fetch_blocked", $"Веб-запит заблоковано перевіркою безпеки: код={ex.Code}, хост={TryHost(url)}.",
                new() { ["phase"] = "blocked", ["provider"] = fetcher.ProviderId, ["errorCode"] = ex.Code, ["host"] = TryHost(url) });
            throw;
        }
        catch (OperationCanceledException)
        {
            var code = cancellationToken.IsCancellationRequested ? WebErrorCodes.Cancelled : WebErrorCodes.Timeout;
            LogEvent("fetch_failed", $"Читання вебсторінки не виконано під час перевірки URL: код={code}, провайдер={fetcher.ProviderId}, хост={TryHost(url)}, тривалість={sw.ElapsedMilliseconds} мс.",
                new() { ["phase"] = "failed", ["provider"] = fetcher.ProviderId, ["errorCode"] = code, ["host"] = TryHost(url), ["durationMs"] = sw.ElapsedMilliseconds.ToString() });
            throw new WebException(code, code == WebErrorCodes.Timeout
                ? $"Перевірка URL/читання сторінки перевищила тайм-аут {cfg.TimeoutSeconds} с."
                : "Читання сторінки скасовано.");
        }

        var options = new WebFetchOptions
        {
            SessionCookies = cookies, CookieInitiator = initiator,
            Method = head ? "HEAD" : "GET",
            MaxResponseBytes = cfg.MaxResponseBytes,
            MaxRedirects = cfg.MaxRedirects,
            TimeoutSeconds = cfg.TimeoutSeconds,
            MaxTextChars = cfg.MaxTextChars,
            UserAgent = cfg.UserAgent,
            Permission = new WebPermissionContext(_config.ToolBroker.AllowNetwork)
        };
        LogEvent("fetch_start", $"Читання вебсторінки розпочато: провайдер={fetcher.ProviderId}, mock={(fetcher.IsMock ? "yes" : "no")}, хост={uri.DnsSafeHost}.",
            new() { ["phase"] = "start", ["provider"] = fetcher.ProviderId, ["isMock"] = fetcher.IsMock ? "yes" : "no", ["host"] = uri.DnsSafeHost });
        try
        {
            WebFetchResult result;
            try
            {
                result = await fetcher.FetchAsync(uri, options, timeoutCts.Token).ConfigureAwait(false)
                         ?? throw new WebException(WebErrorCodes.FetchFailed, "Провайдер читання не повернув результату.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new WebException(WebErrorCodes.Timeout, $"Читання сторінки перевищило тайм-аут {cfg.TimeoutSeconds} с.");
            }
            catch (OperationCanceledException)
            {
                throw new WebException(WebErrorCodes.Cancelled, "Читання сторінки скасовано.");
            }

            var text = result.Text ?? "";
            var truncated = result.Truncated;
            if (cfg.MaxTextChars > 0 && text.Length > cfg.MaxTextChars)
            {
                text = text[..cfg.MaxTextChars];
                truncated = true;
            }
            var warnings = (result.Warnings ?? Array.Empty<string>()).ToList();
            if (truncated && !warnings.Contains(WebWarnings.TextTruncated, StringComparer.Ordinal)) warnings.Add(WebWarnings.TextTruncated);
            var final = result with
            {
                Url = uri.AbsoluteUri,
                FinalUrl = string.IsNullOrWhiteSpace(result.FinalUrl) ? uri.AbsoluteUri : result.FinalUrl,
                Text = text,
                Truncated = truncated,
                IsMock = fetcher.IsMock || result.IsMock,
                RealFetch = !fetcher.IsMock && result.RealFetch,
                Warnings = warnings.Distinct(StringComparer.Ordinal).ToList()
            };
            LogEvent("fetch_done", $"Читання вебсторінки завершено: провайдер={fetcher.ProviderId}, mock={(final.IsMock ? "yes" : "no")}, статус={final.StatusCode}, символів={text.Length}, тривалість={sw.ElapsedMilliseconds} мс.",
                new() { ["phase"] = "done", ["provider"] = fetcher.ProviderId, ["isMock"] = final.IsMock ? "yes" : "no", ["statusCode"] = final.StatusCode.ToString(), ["chars"] = text.Length.ToString(), ["durationMs"] = sw.ElapsedMilliseconds.ToString(), ["outcome"] = "ok" });
            return final;
        }
        catch (WebException ex)
        {
            LogEvent("fetch_failed", $"Читання вебсторінки не виконано: код={ex.Code}, провайдер={fetcher.ProviderId}, хост={uri.DnsSafeHost}, тривалість={sw.ElapsedMilliseconds} мс.",
                new() { ["phase"] = "failed", ["provider"] = fetcher.ProviderId, ["errorCode"] = ex.Code, ["host"] = uri.DnsSafeHost, ["durationMs"] = sw.ElapsedMilliseconds.ToString() });
            throw;
        }
    }

    private static void EnsureEnabled(WebConfig cfg)
    {
        if (!cfg.Enabled)
            throw new WebException(WebErrorCodes.Disabled, "Веб-модуль вимкнено конфігурацією (web.enabled=false).");
    }

    private void LogEvent(string kind, string message, Dictionary<string, string> fields)
    {
        try
        {
            fields["event"] = kind;
            _log.Info(LogSource, message, fields);
        }
        catch { /* журнал не має ламати операцію */ }
        try
        {
            _db?.RecordSystemEvent(EventKind, LogSource, message, fields);
        }
        catch { /* журнал подій не має ламати операцію */ }
    }

    private static string TryHost(string? url)
    {
        try
        {
            return Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) ? u.Host : "";
        }
        catch
        {
            return "";
        }
    }

    private static string Shorten(string? s, int max)
    {
        var v = s ?? "";
        return v.Length <= max ? v : v[..max] + "…";
    }
}
