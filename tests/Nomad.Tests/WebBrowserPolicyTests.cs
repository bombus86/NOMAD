using System.Net;
using Nomad.Chat.Web;
using WebException = Nomad.Chat.Web.WebException;

namespace Nomad.Tests;

public sealed class WebBrowserPolicyTests
{
    [Theory]
    [InlineData("192.0.2.1")]
    [InlineData("198.51.100.42")]
    [InlineData("203.0.113.10")]
    [InlineData("192.88.99.1")]
    [InlineData("2001:db8::1")]
    [InlineData("3fff::1")]
    [InlineData("2001::1")]
    [InlineData("2002:0808:0808::1")]
    [InlineData("64:ff9b::808:808")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("4000::1")]
    public void SpecialAddressesAreBlocked(string address) =>
        Assert.True(WebUrlGuard.IsBlockedAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    public void GlobalAddressesAreAllowed(string address) =>
        Assert.False(WebUrlGuard.IsBlockedAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("example.com")]
    [InlineData("//example.com")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://user:pass@example.com/")]
    [InlineData("https://127.1/")]
    public void InvalidOrUnsafeUrlsAreRejected(string url) =>
        Assert.Throws<WebException>(() => WebUrlGuard.ParseAndCheckStatic(url));

    [Fact]
    public async Task MixedDnsResponseIsRejected()
    {
        var resolver = new TestResolver("8.8.8.8", "169.254.169.254");
        var error = await Assert.ThrowsAsync<WebException>(() =>
            WebUrlGuard.ValidateAndResolveAsync("https://example.com/", resolver));
        Assert.Equal(WebErrorCodes.AddressBlocked, error.Code);
    }

    [Theory]
    [InlineData(false, WebCachePolicy.Bypass, WebErrorCodes.NetworkNotAllowed)]
    [InlineData(true, WebCachePolicy.OfflineOnly, WebErrorCodes.ProviderUnavailable)]
    [InlineData(true, WebCachePolicy.PreferCache, WebErrorCodes.ProviderUnavailable)]
    public async Task UnavailablePoliciesFailBeforeDns(bool allowed, WebCachePolicy cache, string code)
    {
        var resolver = new TestResolver("8.8.8.8");
        var transport = new NeverTransport();
        var fetcher = new GuardedWebFetcher(transport, resolver);
        var options = new WebFetchOptions { Permission = new(allowed), CachePolicy = cache };
        var error = await Assert.ThrowsAsync<WebException>(() =>
            fetcher.FetchAsync(new Uri("https://example.com/"), options, default));
        Assert.Equal(code, error.Code);
        Assert.Equal(0, resolver.Calls);
    }

    private sealed class TestResolver(params string[] addresses) : IWebDnsResolver
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<IPAddress>>(addresses.Select(IPAddress.Parse).ToArray());
        }
    }

    private sealed class NeverTransport : IWebTransport
    {
        public Task<WebTransportResponse> SendAsync(WebTransportRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Transport must not be called.");
    }
}
