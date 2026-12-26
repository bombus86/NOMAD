using System.Net;
using System.Text;
using Nomad.Chat.Web;

namespace Nomad.Tests;

public sealed class WebHtmlExtractionTests
{
    [Fact]
    public void ExtractsStructureEntitiesAndMetadata()
    {
        const string html = """
            <html lang="uk"><head><title>Звіт &amp; дані</title>
            <meta name="description" content="Опис &amp; деталі">
            <meta name="author" content="Олена">
            <meta property="article:published_time" content="2026-01-02">
            <meta property="og:title" content="OG заголовок">
            <link rel="canonical" href="/canonical"></head>
            <body><!-- коментар --><h1>Розділ</h1><p>Привіт&nbsp;світе!</p>
            <h2>Details</h2><ul><li>One</li><li>Два</li></ul>
            <table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table>
            <script>bad('<p>secret</p>')</script><style>.x { color:red }</style>
            <noscript>fallback</noscript><template>template text</template>
            <div hidden>hidden text</div><div style="display: none">invisible</div>
            </body></html>
            """;
        var page = WebTextExtractor.ExtractPage(html, "text/html", new Uri("https://example.com/path/page"));
        Assert.Equal("Звіт & дані", page.Title);
        Assert.Contains("Привіт світе!", page.Text);
        Assert.Contains("• One", page.Text);
        Assert.Contains("A | B", page.Text);
        Assert.Contains("\n\n", page.Text);
        Assert.DoesNotContain("secret", page.Text);
        Assert.DoesNotContain("color:red", page.Text);
        Assert.DoesNotContain("коментар", page.Text);
        Assert.DoesNotContain("fallback", page.Text);
        Assert.DoesNotContain("template text", page.Text);
        Assert.DoesNotContain("hidden text", page.Text);
        Assert.DoesNotContain("invisible", page.Text);
        Assert.DoesNotContain("OG заголовок", page.Text);
        Assert.Equal(new[] { 1, 2 }, page.Headings.Select(h => h.Level));
        Assert.Equal("uk", page.Metadata.Language);
        Assert.Equal("Опис & деталі", page.Metadata.Description);
        Assert.Equal("Олена", page.Metadata.Author);
        Assert.Equal("2026-01-02", page.Metadata.Published);
        Assert.Equal("https://example.com/canonical", page.Metadata.CanonicalUrl);
        Assert.Equal("OG заголовок", page.Metadata.OpenGraph["og:title"]);
    }

    [Fact]
    public void ResolvesLinksDeduplicatesAndRejectsUnsafeSchemes()
    {
        const string html = """
            <a href="../next?q=1&amp;x=2">Next <b>page</b></a>
            <a href="https://example.com/next?q=1&amp;x=2">duplicate</a>
            <a href="//other.example/path">External</a>
            <a href="#section">Fragment</a><a href="javascript:alert(1)">JS</a>
            <a href="data:text/plain,abc">data</a><a href="file:///tmp/x">file</a>
            <a href="vbscript:bad">vb</a><a href="https://user:pass@example.com/">credentials</a>
            """;
        var page = WebTextExtractor.ExtractPage(html, "text/html", new Uri("https://example.com/path/page"));
        Assert.Equal(3, page.Links.Count);
        Assert.Equal("https://example.com/next?q=1&x=2", page.Links[0].Url);
        Assert.Equal("../next?q=1&x=2", page.Links[0].SourceUrl);
        Assert.Equal("Next page", page.Links[0].Text);
        Assert.True(page.Links[0].IsInternal);
        Assert.False(page.Links[1].IsInternal);
        Assert.Equal("https://example.com/path/page#section", page.Links[2].Url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<script>unclosed secret")]
    [InlineData("<!-- unfinished secret")]
    [InlineData("<head><title>Title</title><p>Текст")]
    [InlineData("<div><p>Привет &amp; hello")]
    public void MalformedHtmlTerminatesSafely(string html)
    {
        var page = WebTextExtractor.ExtractPage(html, "text/html", new Uri("https://example.com/"));
        Assert.DoesNotContain("secret", page.Text);
        if (html.Contains("Текст")) Assert.Contains("Текст", page.Text);
        if (html.Contains("Привет")) Assert.Contains("Привет & hello", page.Text);
    }

    [Fact]
    public void LimitsTextAndLinksAndMarksTruncation()
    {
        var html = "<p>" + new string('x', 120_000) + "</p>" +
            string.Concat(Enumerable.Range(0, 250).Select(n => $"<a href='/{n}'>link</a>"));
        var page = WebTextExtractor.ExtractPage(html, "text/html", new Uri("https://example.com/"), 100);
        Assert.Equal(100, page.Text.Length);
        Assert.Equal(200, page.Links.Count);
        Assert.True(page.Truncated);
    }

    [Fact]
    public void DetectsLikelyScriptOnlyWithoutExecutingIt()
    {
        var page = WebTextExtractor.ExtractPage("<html><body><script>document.write('secret')</script></body></html>",
            "text/html", new Uri("https://example.com/"));
        Assert.True(page.Metadata.RequiresJavaScript);
        Assert.Empty(page.Text);
    }

    [Fact]
    public async Task FetchUsesFinalUrlAndDoesNotRequestPageResources()
    {
        var transport = new FixtureTransport();
        var fetcher = new GuardedWebFetcher(transport, new FixtureDns());
        var result = await fetcher.FetchAsync(new Uri("https://example.com/start"),
            new WebFetchOptions { Permission = new(true) }, default);
        Assert.Equal("https://example.com/new/next", Assert.Single(result.Links).Url);
        Assert.Equal("https://example.com/canonical", result.Metadata.CanonicalUrl);
        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(new[] { "/start", "/new/page" }, transport.Requests.Select(r => r.Url.AbsolutePath));
        var head = await fetcher.FetchAsync(new Uri("https://example.com/new/page"),
            new WebFetchOptions { Method = "HEAD", Permission = new(true) }, default);
        Assert.Empty(head.Links);
        Assert.Empty(head.Text);
    }

    private sealed class FixtureDns : IWebDnsResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(new[] { IPAddress.Parse("8.8.8.8") });
    }
    private sealed class FixtureTransport : IWebTransport
    {
        public List<WebTransportRequest> Requests { get; } = new();
        public Task<WebTransportResponse> SendAsync(WebTransportRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (request.Method == "HEAD") return Task.FromResult(new WebTransportResponse { StatusCode = 200 });
            if (request.Url.AbsolutePath == "/start")
                return Task.FromResult(new WebTransportResponse { StatusCode = 302, Location = "/new/page" });
            const string html = "<head><link rel='canonical' href='/canonical'></head>" +
                "<body><img src='/image'><iframe src='/frame'></iframe><a href='next'>Next</a></body>";
            return Task.FromResult(new WebTransportResponse
            {
                StatusCode = 200, ContentType = "text/html; charset=utf-8", Body = Encoding.UTF8.GetBytes(html)
            });
        }
    }
}
