namespace Nomad.Chat.Web.Browser;

/// <summary>In-memory sessions over the existing guarded web transport. No background browser process.</summary>
public sealed class BrowserEngine : IDisposable
{
    private sealed class Session(BrowserOptions options)
    {
        public readonly Guid Id = Guid.NewGuid();
        public readonly DateTimeOffset Created = DateTimeOffset.UtcNow;
        public DateTimeOffset Activity = DateTimeOffset.UtcNow;
        public BrowserSessionState State = BrowserSessionState.Created;
        public readonly BrowserOptions Options = options;
        public BrowserCookieStore Cookies = new();
        public readonly Dictionary<Guid, Tab> Tabs = new();
        public readonly List<BrowserVisit> History = new();
        public Guid? Active;
    }
    private sealed class Tab
    {
        public readonly Guid Id = Guid.NewGuid();
        public BrowserTabState State;
        public readonly List<(WebFetchResult Page, BrowserVisit Visit)> Pages = new();
        public int Position = -1;
        public string? Error;
        public string? LastResult;
        public CancellationTokenSource? Operation;
        public WebFetchResult? Current => Position < 0 ? null : Pages[Position].Page;
    }

    private readonly object _sync = new();
    private readonly Dictionary<Guid, Session> _sessions = new();
    private readonly IBrowserBackend _backend;
    private bool _disposed;
    public BrowserEngine(WebModule web) : this(new StaticBrowserBackend(web)) { }
    public BrowserEngine(IBrowserBackend backend) => _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    public BrowserCapabilities Capabilities => _backend.Capabilities;

    public BrowserSessionInfo CreateSession(BrowserOptions? options = null)
    {
        options ??= new();
        if (options.TimeoutSeconds is < 1 or > 300) throw new ArgumentOutOfRangeException(nameof(options));
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var session = new Session(options);
            _sessions.Add(session.Id, session);
            return Snapshot(session);
        }
    }
    public BrowserSessionInfo GetSession(Guid id) { lock (_sync) return Snapshot(Find(id)); }
    public IReadOnlyList<BrowserSessionInfo> ListSessions() { lock (_sync) return _sessions.Values.Select(Snapshot).ToArray(); }
    public bool CloseSession(Guid id)
    {
        lock (_sync)
        {
            if (!_sessions.TryGetValue(id, out var s) || s.State == BrowserSessionState.Closed) return false;
            s.State = BrowserSessionState.Closing;
            foreach (var tab in s.Tabs.Values) Cancel(tab);
            s.Tabs.Clear(); s.History.Clear(); s.Cookies.Close(); s.Active = null;
            s.State = BrowserSessionState.Closed; Touch(s);
            return true;
        }
    }
    public void CloseAllSessions()
    {
        lock (_sync) foreach (var id in _sessions.Keys.ToArray()) CloseSession(id);
    }
    public BrowserTabInfo OpenTab(Guid sessionId)
    {
        lock (_sync)
        {
            var s = FindOpen(sessionId); var tab = new Tab(); s.Tabs.Add(tab.Id, tab);
            s.Active = tab.Id; s.State = BrowserSessionState.Active; Touch(s); return TabSnapshot(s, tab);
        }
    }
    public bool CloseTab(Guid sessionId, Guid tabId)
    {
        lock (_sync)
        {
            var s = FindOpen(sessionId);
            if (!s.Tabs.Remove(tabId, out var tab)) return false;
            Cancel(tab);
            if (s.Active == tabId) s.Active = s.Tabs.Keys.Select(x => (Guid?)x).LastOrDefault();
            s.State = s.Tabs.Count == 0 ? BrowserSessionState.Idle : BrowserSessionState.Active;
            Touch(s); return true;
        }
    }
    public IReadOnlyList<BrowserTabInfo> ListTabs(Guid id) { lock (_sync) return Find(id).Tabs.Values.Select(t => TabSnapshot(Find(id), t)).ToArray(); }
    public BrowserTabInfo? GetActiveTab(Guid id)
    {
        lock (_sync) { var s = Find(id); return s.Active is Guid t && s.Tabs.TryGetValue(t, out var tab) ? TabSnapshot(s, tab) : null; }
    }
    public void SetActiveTab(Guid id, Guid tabId)
    {
        lock (_sync) { var s = FindOpen(id); _ = FindTab(s, tabId); s.Active = tabId; Touch(s); }
    }
    public Task<BrowserResult> Navigate(Guid sessionId, Guid tabId, string url, CancellationToken token = default) =>
        Load(sessionId, tabId, url, false, token);
    public Task<BrowserResult> Follow(Guid sessionId, Guid tabId, int index, CancellationToken token = default)
    {
        string url;
        lock (_sync)
        {
            var tab = FindTab(FindOpen(sessionId), tabId);
            if (tab.Current is not { } page || index < 1 || index > page.Links.Count)
                return Task.FromResult(new BrowserResult("INVALID_LINK"));
            url = page.Links[index - 1].Url;
        }
        return Navigate(sessionId, tabId, url, token);
    }
    public Task<BrowserResult> Reload(Guid sessionId, Guid tabId, CancellationToken token = default)
    {
        string? url;
        lock (_sync) url = FindTab(FindOpen(sessionId), tabId).Current?.FinalUrl;
        return url is null ? Task.FromResult(new BrowserResult("EMPTY_TAB")) : Load(sessionId, tabId, url, true, token);
    }
    public void Stop(Guid sessionId, Guid tabId)
    {
        lock (_sync) { var s = FindOpen(sessionId); var t = FindTab(s, tabId); Cancel(t); Touch(s); }
    }
    public BrowserResult GoBack(Guid sessionId, Guid tabId) => Move(sessionId, tabId, -1);
    public BrowserResult GoForward(Guid sessionId, Guid tabId) => Move(sessionId, tabId, 1);
    public BrowserResult GoCurrent(Guid sessionId, Guid tabId)
    {
        lock (_sync)
        {
            var page = FindTab(FindOpen(sessionId), tabId).Current;
            return page is null ? new("EMPTY_TAB") : new("OK", page);
        }
    }
    private BrowserResult Move(Guid sessionId, Guid tabId, int delta)
    {
        lock (_sync)
        {
            var s = FindOpen(sessionId); var t = FindTab(s, tabId);
            var next = t.Position + delta;
            if (t.Operation is not null || next < 0 || next >= t.Pages.Count) return new("HISTORY_BOUNDARY");
            t.Position = next; t.State = BrowserTabState.Ready; t.Error = null; t.LastResult = "OK";
            s.History.Add(t.Pages[next].Visit with { At = DateTimeOffset.UtcNow }); Touch(s);
            return new("OK", t.Current);
        }
    }
    public IReadOnlyList<BrowserCookieInfo> GetCookies(Guid id) { lock (_sync) return FindOpen(id).Cookies.GetCookies(); }
    public void ClearCookies(Guid id) { lock (_sync) { var s = FindOpen(id); s.Cookies.Close(); s.Cookies = new(); Touch(s); } }
    public Task<BrowserResult> ActivateElement(Guid sessionId, Guid tabId, int index, CancellationToken token = default)
    {
        string? href;
        lock (_sync)
        {
            var page = FindTab(FindOpen(sessionId), tabId).Current;
            href = page is not null && index >= 1 && index <= page.Elements.Count ? page.Elements[index - 1].Href : null;
        }
        return href is null ? Task.FromResult(new BrowserResult("UNSUPPORTED_CAPABILITY")) : Navigate(sessionId, tabId, href, token);
    }
    public void ClearSessionData(Guid id)
    {
        lock (_sync)
        {
            var s = FindOpen(id);
            foreach (var t in s.Tabs.Values) { Cancel(t); t.Pages.Clear(); t.Position = -1; t.Error = null; t.State = BrowserTabState.Empty; }
            s.Cookies.Close(); s.Cookies = new(); s.History.Clear(); Touch(s);
        }
    }
    public BrowserResult WaitForElement(Guid sessionId, Guid tabId, string tag, string? id = null)
    {
        lock (_sync)
        {
            var p = FindTab(FindOpen(sessionId), tabId).Current;
            return p?.Elements.Any(e => e.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase) && (id is null || e.Id == id)) == true
                ? new("OK", p) : new("ELEMENT_NOT_FOUND");
        }
    }
    public BrowserResult ExecuteJavaScript(Guid sessionId, Guid tabId, string script) => new("UNSUPPORTED_CAPABILITY");
    public async Task<BrowserResult> WaitForElementAsync(Guid sessionId, Guid tabId, string tag, string? id,
        TimeSpan timeout, CancellationToken token = default)
    {
        if (timeout < TimeSpan.Zero || timeout > TimeSpan.FromSeconds(300)) throw new ArgumentOutOfRangeException(nameof(timeout));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        while (true)
        {
            var result = WaitForElement(sessionId, tabId, tag, id);
            if (result.Status == "OK") return result;
            lock (_sync)
                if (FindTab(FindOpen(sessionId), tabId).Operation is null) return result;
            try { await Task.Delay(50, deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return new(token.IsCancellationRequested ? "CANCELLED" : "ELEMENT_NOT_FOUND"); }
        }
    }

    private async Task<BrowserResult> Load(Guid sessionId, Guid tabId, string input, bool reload, CancellationToken token)
    {
        Session s; Tab t; Uri target; Uri initiator; CancellationTokenSource cts; BrowserCookieStore cookies;
        lock (_sync)
        {
            s = FindOpen(sessionId); t = FindTab(s, tabId);
            if (t.Operation is not null) return new("TAB_BUSY");
            if (Uri.TryCreate(input, UriKind.Absolute, out _)) WebUrlGuard.ParseAndCheckStatic(input);
            var basis = t.Current is null ? null : new Uri(t.Current.FinalUrl);
            if (!Uri.TryCreate(basis, input, out var resolved) || !resolved.IsAbsoluteUri)
                return new("INVALID_URL");
            target = WebUrlGuard.ParseAndCheckStatic(resolved.AbsoluteUri);
            if (!reload && basis is not null && target.Fragment.Length > 0 &&
                new UriBuilder(target) { Fragment = "" }.Uri == new UriBuilder(basis) { Fragment = "" }.Uri)
            {
                var page = t.Current! with { Url = target.AbsoluteUri, FinalUrl = target.AbsoluteUri };
                var visit = new BrowserVisit(target.AbsoluteUri, page.Title, page.StatusCode, DateTimeOffset.UtcNow, "OK");
                if (t.Position + 1 < t.Pages.Count) t.Pages.RemoveRange(t.Position + 1, t.Pages.Count - t.Position - 1);
                t.Pages.Add((page, visit)); t.Position++; t.State = BrowserTabState.Ready; t.LastResult = "OK";
                s.History.Add(visit); Touch(s); return new("OK", page);
            }
            initiator = basis ?? target;
            cookies = s.Cookies;
            cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(s.Options.TimeoutSeconds));
            t.Operation = cts; t.State = BrowserTabState.Loading; t.Error = null; Touch(s);
        }
        try
        {
            var page = await _backend.LoadAsync(target, s.Options.AllowNetwork, cookies, initiator, reload, cts.Token).ConfigureAwait(false);
            lock (_sync)
            {
                if (t.Operation != cts) return new("STOPPED");
                if (cts.IsCancellationRequested)
                {
                    t.State = BrowserTabState.Stopped;
                    t.Error = t.LastResult = token.IsCancellationRequested ? "CANCELLED" : "TIMEOUT";
                    return new(t.LastResult);
                }
                var visit = new BrowserVisit(page.FinalUrl, page.Title, page.StatusCode, DateTimeOffset.UtcNow, "OK");
                if (reload && t.Position >= 0) t.Pages[t.Position] = (page, visit);
                else
                {
                    if (t.Position + 1 < t.Pages.Count) t.Pages.RemoveRange(t.Position + 1, t.Pages.Count - t.Position - 1);
                    t.Pages.Add((page, visit)); t.Position = t.Pages.Count - 1;
                }
                s.History.Add(visit); t.State = BrowserTabState.Ready; t.LastResult = "OK"; Touch(s);
                return new("OK", page);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebException)
        {
            var code = cts.IsCancellationRequested ? (token.IsCancellationRequested ? "CANCELLED" : t.Operation != cts ? "STOPPED" : "TIMEOUT")
                : ex is WebException w ? w.Code : "CANCELLED";
            lock (_sync)
            {
                if (t.Operation == cts)
                {
                    t.State = cts.IsCancellationRequested ? BrowserTabState.Stopped : BrowserTabState.Error;
                    t.Error = code; t.LastResult = code; Touch(s);
                    s.History.Add(new BrowserVisit(target.AbsoluteUri, "", null, DateTimeOffset.UtcNow, code));
                }
            }
            return new(code);
        }
        catch (Exception)
        {
            lock (_sync)
            {
                if (t.Operation == cts) { t.State = BrowserTabState.Error; t.Error = t.LastResult = "BROWSER_FAILED"; Touch(s); }
            }
            return new("BROWSER_FAILED");
        }
        finally
        {
            lock (_sync) { if (t.Operation == cts) t.Operation = null; cts.Dispose(); }
        }
    }
    private static void Cancel(Tab t)
    {
        var op = t.Operation; t.Operation = null;
        if (op is not null) { t.State = BrowserTabState.Stopped; t.LastResult = "STOPPED"; op.Cancel(); }
    }
    private Session Find(Guid id) => _sessions.TryGetValue(id, out var s) ? s : throw new KeyNotFoundException("Session not found.");
    private Session FindOpen(Guid id)
    {
        var s = Find(id);
        if (s.State is BrowserSessionState.Closing or BrowserSessionState.Closed) throw new InvalidOperationException("Session closed.");
        return s;
    }
    private static Tab FindTab(Session s, Guid id) => s.Tabs.TryGetValue(id, out var t) ? t : throw new KeyNotFoundException("Tab not found.");
    private static void Touch(Session s) => s.Activity = DateTimeOffset.UtcNow;
    private static BrowserTabInfo TabSnapshot(Session s, Tab t) => new(t.Id, s.Id, t.Current?.FinalUrl, t.Current?.Title,
        t.State, t.Current?.StatusCode, t.Position < 0 ? null : t.Pages[t.Position].Visit.At, t.Error, t.Pages.Select(p => p.Visit).ToArray(), t.LastResult);
    private static BrowserSessionInfo Snapshot(Session s) => new(s.Id, s.Created, s.Activity, s.State, s.Options, s.Active,
        s.Tabs.Values.Select(t => TabSnapshot(s, t)).ToArray(), s.History.ToArray());
    public void Dispose() { lock (_sync) { if (_disposed) return; _disposed = true; CloseAllSessions(); _sessions.Clear(); } }
}
