using Nomad.Chat.Web;

namespace Nomad.Chat.Web.Browser;

public sealed record BrowserElement(string Tag, string Id, string Name, string Type, string? Href = null);
public sealed record BrowserDomNode(int Index, int? ParentIndex, string Tag, string Id, string Text);
public enum BrowserSessionState { Created, Active, Idle, Closing, Closed, Error }
public enum BrowserTabState { Empty, Loading, Ready, Stopped, Error }
public sealed record BrowserOptions(bool AllowNetwork = false, int TimeoutSeconds = 15);
public sealed record BrowserCapabilities(bool StaticHtml, bool DynamicHtml, bool JavaScript,
    bool Dom, bool Cookies, bool Navigation, string DomScope);
public sealed record BrowserVisit(string Url, string Title, int? StatusCode, DateTimeOffset At, string Outcome);
public sealed record BrowserTabInfo(Guid Id, Guid SessionId, string? Url, string? Title, BrowserTabState State,
    int? StatusCode, DateTimeOffset? LastNavigation, string? Error, IReadOnlyList<BrowserVisit> History, string? LastResult);
public sealed record BrowserSessionInfo(Guid Id, DateTimeOffset CreatedAt, DateTimeOffset LastActivity,
    BrowserSessionState State, BrowserOptions Options, Guid? ActiveTabId, IReadOnlyList<BrowserTabInfo> Tabs,
    IReadOnlyList<BrowserVisit> History);
public sealed record BrowserResult(string Status, WebFetchResult? Page = null, string? Error = null);

// Alternative backends must enforce the same network and URL policies.
public interface IBrowserBackend
{
    BrowserCapabilities Capabilities { get; }
    Task<WebFetchResult> LoadAsync(Uri url, bool allowNetwork, BrowserCookieStore cookies, Uri initiator,
        bool reload, CancellationToken cancellationToken);
}

internal sealed class StaticBrowserBackend(WebModule web) : IBrowserBackend
{
    public BrowserCapabilities Capabilities => new(true, false, false, true, true, true, "Static HTML elements");
    public Task<WebFetchResult> LoadAsync(Uri url, bool allowNetwork, BrowserCookieStore cookies, Uri initiator,
        bool reload, CancellationToken cancellationToken) =>
        allowNetwork
            ? web.FetchCoreAsync(url.AbsoluteUri, false, cancellationToken, cookies, initiator)
            : web.FetchWithCacheAsync(url.AbsoluteUri, WebCachePolicy.OfflineOnly, cancellationToken);
}
