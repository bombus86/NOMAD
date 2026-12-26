using System.Net;
using System.Text;
using Nomad.Chat.Web;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using WebException = Nomad.Chat.Web.WebException;

namespace Nomad.Tests;

public sealed class WebNavigationCacheTests
{
    [Fact]
    public async Task NavigationResolvesLinksAndMovesWithoutNetwork()
    {
        using var root = new TestRoot();
        var fixture = new Fixture(root.Path);
        var first = await fixture.Module.NavigateAsync("https://example.com/dir/page");
        Assert.Single(first.Links);
        var next = await fixture.Module.FollowAsync(1);
        Assert.Equal("https://example.com/dir/next", next.FinalUrl);
        var calls = fixture.Transport.Calls;
        var dns = fixture.Dns.Calls;
        Assert.Equal(first.FinalUrl, fixture.Module.Back().FinalUrl);
        Assert.Equal(next.FinalUrl, fixture.Module.Forward().FinalUrl);
        Assert.Equal(calls, fixture.Transport.Calls);
        Assert.Equal(dns, fixture.Dns.Calls);
        Assert.Equal(2, fixture.Module.NavigationHistory.Count);
        await Assert.ThrowsAsync<WebException>(() => fixture.Module.FollowAsync(0));
        fixture.Module.ClearHistory();
        Assert.Empty(fixture.Module.NavigationHistory);
    }

    [Fact]
    public async Task CachePoliciesRespectTtlAndOfflineNeverResolves()
    {
        using var root = new TestRoot();
        var fixture = new Fixture(root.Path);
        const string url = "https://example.com/dir/page";
        await fixture.Module.FetchWithCacheAsync(url);
        var calls = fixture.Transport.Calls;
        var dns = fixture.Dns.Calls;
        Assert.True((await fixture.Module.FetchWithCacheAsync(url)).CacheHit);
        fixture.Now = fixture.Now.AddHours(25);
        fixture.Config.ToolBroker.AllowNetwork = false;
        var stale = await fixture.Module.FetchWithCacheAsync(url, WebCachePolicy.OfflineOnly);
        Assert.True(stale.CacheHit);
        Assert.True(stale.Stale);
        var miss = await Assert.ThrowsAsync<WebException>(() =>
            fixture.Module.FetchWithCacheAsync("https://example.com/missing", WebCachePolicy.OfflineOnly));
        Assert.Equal(WebErrorCodes.CacheMiss, miss.Code);
        Assert.Equal(calls, fixture.Transport.Calls);
        Assert.Equal(dns, fixture.Dns.Calls);
        fixture.Config.ToolBroker.AllowNetwork = true;
        Assert.False((await fixture.Module.FetchWithCacheAsync(url, WebCachePolicy.Refresh)).CacheHit);
        Assert.False((await fixture.Module.FetchWithCacheAsync(url, WebCachePolicy.Bypass)).CacheHit);
    }

    [Fact]
    public async Task NoStoreAndSensitiveUrlsNeverPersist()
    {
        using var root = new TestRoot();
        var fixture = new Fixture(root.Path);
        fixture.Transport.CanCache = false;
        await fixture.Module.FetchWithCacheAsync("https://example.com/private");
        var error = await Assert.ThrowsAsync<WebException>(() =>
            fixture.Module.FetchWithCacheAsync("https://example.com/private", WebCachePolicy.OfflineOnly));
        Assert.Equal(WebErrorCodes.CacheMiss, error.Code);
        fixture.Transport.CanCache = true;
        await fixture.Module.FetchWithCacheAsync("https://example.com/page?token=secret");
        Assert.False(Directory.Exists(Path.Combine(root.Path, "cache", "browser")));
        await Assert.ThrowsAsync<WebException>(() =>
            fixture.Module.FetchWithCacheAsync("http://127.0.0.1/", WebCachePolicy.OfflineOnly));
    }

    [Fact]
    public async Task FragmentNavigationAndCacheClearRequireNoNetwork()
    {
        using var root = new TestRoot();
        var fixture = new Fixture(root.Path);
        await fixture.Module.NavigateAsync("https://example.com/dir/page");
        var calls = fixture.Transport.Calls;
        var page = await fixture.Module.NavigateAsync("#section");
        Assert.EndsWith("#section", page.FinalUrl);
        Assert.Equal(calls, fixture.Transport.Calls);
        Assert.Throws<InvalidOperationException>(() => fixture.Module.ClearBrowserCache(false));
        Assert.Equal(1, fixture.Module.ClearBrowserCache(true));
        await Assert.ThrowsAsync<WebException>(() =>
            fixture.Module.FetchWithCacheAsync("https://example.com/dir/page", WebCachePolicy.OfflineOnly));
    }

    [Fact]
    public void CacheHonorsDiskReserveAndEvictsOldest()
    {
        using var root = new TestRoot();
        var config = new WebConfig { BrowserCacheMaxEntryBytes = 8192, BrowserCacheMaxBytes = 16384 };
        var now = DateTimeOffset.UtcNow;
        var low = new WebPageCache(root.Path, config, 10, () => now, _ => 0);
        var uri = new Uri("https://example.com/0");
        WebFetchResult Page(Uri u) => new() { Url = u.AbsoluteUri, FinalUrl = u.AbsoluteUri,
            Text = new string('x', 6000), StatusCode = 200, RealFetch = true, CanCache = true };
        Assert.False(low.Write(uri, Page(uri)));
        var cache = new WebPageCache(root.Path, config, 0, () => now, _ => long.MaxValue);
        for (var i = 0; i < 3; i++)
        {
            var u = new Uri($"https://example.com/{i}");
            Assert.True(cache.Write(u, Page(u)));
            now = now.AddMinutes(1);
        }
        Assert.Null(cache.Read(uri, true));
        Assert.NotNull(cache.Read(new Uri("https://example.com/2"), true));
    }

    private sealed class Fixture
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public NomadConfig Config { get; } = new();
        public FakeDns Dns { get; } = new();
        public FakeTransport Transport { get; } = new();
        public WebModule Module { get; }
        public Fixture(string root)
        {
            Config.Web.Provider = WebProviders.Http;
            Config.ToolBroker.AllowNetwork = true;
            Config.Resources.DiskReserveGb = 0;
            Module = new WebModule(Config, new SilentLog(), clock: () => Now, resolver: Dns, transport: Transport, root: root);
        }
    }
    private sealed class FakeDns : IWebDnsResolver
    {
        public int Calls;
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<IPAddress>>(new[] { IPAddress.Parse("8.8.8.8") });
        }
    }
    private sealed class FakeTransport : IWebTransport
    {
        public int Calls;
        public bool CanCache = true;
        public Task<WebTransportResponse> SendAsync(WebTransportRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new WebTransportResponse { StatusCode = 200, CanCache = CanCache,
                ContentType = "text/html", Body = Encoding.UTF8.GetBytes("<title>Page</title><p>Hello</p><a href='next'>Next</a>") });
        }
    }
    private sealed class SilentLog : INomadLog
    {
        public void Debug(string s, string m, IReadOnlyDictionary<string, string>? c = null) { }
        public void Info(string s, string m, IReadOnlyDictionary<string, string>? c = null) { }
        public void Warn(string s, string m, IReadOnlyDictionary<string, string>? c = null) { }
        public void Error(string s, string m, IReadOnlyDictionary<string, string>? c = null, Exception? e = null) { }
        public void LogError(NomadError error, Exception? exception = null) { }
        public void Flush() { }
        public void Dispose() { }
    }
    private sealed class TestRoot : IDisposable
    {
        public string Path { get; }
        public TestRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(System.IO.Path.Combine(dir.FullName, "nomad.root"))) dir = dir.Parent;
            if (dir is null) throw new InvalidOperationException("NOMAD root not found.");
            Path = System.IO.Path.Combine(dir.FullName, ".tmp-01g4-browser-4", "test-roots", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
