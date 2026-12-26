namespace Nomad.Chat.Web;

public sealed partial class WebModule
{
    private readonly SemaphoreSlim _browserGate = new(1, 1);

    /// <summary>Читає сторінку з вибраною політикою. OfflineOnly не викликає DNS або транспорт.</summary>
    public async Task<WebFetchResult> FetchWithCacheAsync(string? url, WebCachePolicy policy = WebCachePolicy.PreferCache,
        CancellationToken cancellationToken = default)
    {
        EnsureEnabled(_config.Web);
        var uri = CheckBrowserUrl(url);
        if (policy is not (WebCachePolicy.Bypass or WebCachePolicy.PreferCache or WebCachePolicy.OfflineOnly or WebCachePolicy.Refresh))
            throw new WebException(WebErrorCodes.InvalidUrl, "Невідома політика кешу.");
        try { await _browserGate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { throw new WebException(WebErrorCodes.Cancelled, "Читання сторінки скасовано."); }
        try
        {
            if (cancellationToken.IsCancellationRequested) throw new WebException(WebErrorCodes.Cancelled, "Читання сторінки скасовано.");
            if (policy == WebCachePolicy.OfflineOnly ||
                (policy == WebCachePolicy.PreferCache && string.Equals(_config.Web.Provider, WebProviders.Http, StringComparison.OrdinalIgnoreCase)))
            {
                var cached = _cache?.Read(uri, policy == WebCachePolicy.OfflineOnly);
                if (cached is not null)
                {
                    var final = new UriBuilder(cached.FinalUrl) { Fragment = uri.Fragment.TrimStart('#') }.Uri.AbsoluteUri;
                    return cached with { Url = uri.AbsoluteUri, FinalUrl = final };
                }
                if (policy == WebCachePolicy.OfflineOnly)
                    throw new WebException(WebErrorCodes.CacheMiss, "cache_miss — сторінки немає в локальному кеші.");
            }
            var result = await FetchCoreAsync(uri.AbsoluteUri, false, cancellationToken).ConfigureAwait(false);
            if (policy != WebCachePolicy.Bypass && _cache is not null && result.RealFetch)
            {
                if (!result.CanCache) _cache.Remove(uri);
                else _cache.Write(uri, result);
            }
            return result;
        }
        finally { _browserGate.Release(); }
    }

    /// <summary>Відкриває абсолютний або відносний URL та додає результат до історії сесії.</summary>
    public async Task<WebFetchResult> NavigateAsync(string url, WebCachePolicy policy = WebCachePolicy.PreferCache,
        CancellationToken cancellationToken = default)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out _))
            CheckBrowserUrl(url); // Перевіряємо початковий запис до нормалізації Uri.
        var current = _history.Current;
        Uri? basis = current is not null && Uri.TryCreate(current.FinalUrl, UriKind.Absolute, out var b) ? b : null;
        if (!Uri.TryCreate(basis, url, out var target) || !target.IsAbsoluteUri)
            throw new WebException(WebErrorCodes.InvalidUrl, "Некоректний URL навігації.");
        var safe = WebUrlGuard.ParseAndCheckStatic(target.AbsoluteUri);
        try
        {
            // Перехід до фрагмента поточної сторінки використовує вже отриманий текст.
            if (current is not null && safe.Fragment.Length > 0 &&
                new UriBuilder(safe) { Fragment = "" }.Uri == new UriBuilder(basis!) { Fragment = "" }.Uri)
            {
                var fragmentPage = current with { Url = safe.AbsoluteUri, FinalUrl = safe.AbsoluteUri };
                _history.Record(fragmentPage, _clock().ToUniversalTime());
                return fragmentPage;
            }
            var page = await FetchWithCacheAsync(safe.AbsoluteUri, policy, cancellationToken).ConfigureAwait(false);
            _history.Record(page, _clock().ToUniversalTime());
            return page;
        }
        catch (WebException ex)
        {
            _history.Failed(new UriBuilder(safe) { Query = "", Fragment = "" }.Uri.AbsoluteUri, ex.Code, _clock().ToUniversalTime());
            throw;
        }
    }

    public Task<WebFetchResult> FollowAsync(int index, WebCachePolicy policy = WebCachePolicy.PreferCache,
        CancellationToken cancellationToken = default)
    {
        var page = _history.Current;
        if (page is null || index < 1 || index > page.Links.Count)
            throw new WebException(WebErrorCodes.InvalidUrl, "Немає посилання з таким індексом (нумерація від 1).");
        return NavigateAsync(page.Links[index - 1].Url, policy, cancellationToken);
    }

    public IReadOnlyList<WebNavigationEntry> NavigationHistory => _history.Entries;
    public WebFetchResult? CurrentPage => _history.Current;
    public WebFetchResult Back() => _history.Move(-1);
    public WebFetchResult Forward() => _history.Move(1);
    public void ClearHistory() => _history.Clear();
    public int ClearBrowserCache(bool confirmed) =>
        _cache?.Clear(confirmed) ?? (confirmed ? 0 : throw new InvalidOperationException("Потрібне підтвердження очищення кешу."));

    private Uri CheckBrowserUrl(string? url)
    {
        try { return WebUrlGuard.ParseAndCheckStatic(url); }
        catch (WebException ex)
        {
            var host = TryHost(url);
            LogEvent("fetch_blocked", $"Веб-запит заблоковано перевіркою безпеки: код={ex.Code}, хост={host}.",
                new() { ["phase"] = "blocked", ["provider"] = _fetch?.ProviderId ?? "", ["errorCode"] = ex.Code, ["host"] = host });
            throw;
        }
    }
}
