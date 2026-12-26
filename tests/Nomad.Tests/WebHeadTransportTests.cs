using System.Net;
using Nomad.Chat.Web;
using WebException = Nomad.Chat.Web.WebException;

namespace Nomad.Tests;

public sealed class WebHeadTransportTests
{
    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task HeadPreservesMethodAcrossRedirect(int status)
    {
        var transport = new FakeTransport(
            new() { StatusCode = status, Location = "/next" },
            new() { StatusCode = 200, ContentType = "image/png", ContentLength = 123, ETag = "\"v1\"" });
        var fetcher = new GuardedWebFetcher(transport, new FakeDns());
        var result = await fetcher.FetchAsync(new Uri("https://example.com/start"), Options("HEAD"), default);
        Assert.Equal("https://example.com/next", result.FinalUrl);
        Assert.Equal(123L, result.ContentLength);
        Assert.Equal("\"v1\"", result.ETag);
        Assert.Empty(result.Text);
        Assert.All(transport.Requests, request => Assert.Equal("HEAD", request.Method));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    public async Task HttpErrorsExposeStatusWithoutRetry(int status)
    {
        var transport = new FakeTransport(new WebTransportResponse { StatusCode = status });
        var fetcher = new GuardedWebFetcher(transport, new FakeDns());
        var error = await Assert.ThrowsAsync<WebException>(() =>
            fetcher.FetchAsync(new Uri("https://example.com/"), Options("HEAD"), default));
        Assert.Equal(WebErrorCodes.FetchFailed, error.Code);
        Assert.Equal(status, error.HttpStatusCode);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task NoContentDoesNotRequireContentType()
    {
        var fetcher = new GuardedWebFetcher(new FakeTransport(new WebTransportResponse { StatusCode = 204 }), new FakeDns());
        var result = await fetcher.FetchAsync(new Uri("https://example.com/"), Options("GET"), default);
        Assert.Equal(204, result.StatusCode);
        Assert.Empty(result.Text);
    }

    [Fact]
    public async Task UnsafeHeadRedirectIsBlockedBeforeSecondRequest()
    {
        var transport = new FakeTransport(new WebTransportResponse { StatusCode = 302, Location = "http://127.0.0.1/" });
        var fetcher = new GuardedWebFetcher(transport, new FakeDns());
        var error = await Assert.ThrowsAsync<WebException>(() =>
            fetcher.FetchAsync(new Uri("https://example.com/"), Options("HEAD"), default));
        Assert.Equal(WebErrorCodes.AddressBlocked, error.Code);
        Assert.Single(transport.Requests);
    }

    private static WebFetchOptions Options(string method) => new()
    {
        Method = method, Permission = new(true)
    };

    private sealed class FakeDns : IWebDnsResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(new[] { IPAddress.Parse("8.8.8.8") });
    }

    private sealed class FakeTransport(params WebTransportResponse[] responses) : IWebTransport
    {
        private readonly Queue<WebTransportResponse> _responses = new(responses);
        public List<WebTransportRequest> Requests { get; } = new();
        public Task<WebTransportResponse> SendAsync(WebTransportRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(_responses.Dequeue());
        }
    }
}
