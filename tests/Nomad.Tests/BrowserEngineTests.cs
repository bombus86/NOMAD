using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Net.Http.Json;
using Nomad.Api;
using Nomad.Chat.Web;
using Nomad.Chat.Web.Browser;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using WebException = Nomad.Chat.Web.WebException;

namespace Nomad.Tests;

public sealed class BrowserEngineTests
{
    private sealed class Log : INomadLog
    {
        public readonly List<string> Lines = new();
        public void Debug(string s, string m, IReadOnlyDictionary<string, string>? c = null) => Lines.Add(m);
        public void Info(string s, string m, IReadOnlyDictionary<string, string>? c = null) => Lines.Add(m);
        public void Warn(string s, string m, IReadOnlyDictionary<string, string>? c = null) => Lines.Add(m);
        public void Error(string s, string m, IReadOnlyDictionary<string, string>? c = null, Exception? e = null) => Lines.Add(m);
        public void LogError(NomadError e, Exception? exception = null) => Lines.Add(e.Message);
        public void Flush() { }
        public void Dispose() { }
    }
    private sealed class Dns : IWebDnsResolver
    {
        public int Calls;
        public bool Rebind;
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Calls++;
            return Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse(Rebind && Calls > 2 ? "127.0.0.1" : "8.8.8.8")]);
        }
    }
    private sealed class Transport : IWebTransport
    {
        public readonly List<WebTransportRequest> Requests = new();
        public Func<WebTransportRequest, CancellationToken, Task<WebTransportResponse>>? Handler;
        public Task<WebTransportResponse> SendAsync(WebTransportRequest r, CancellationToken token)
        {
            Requests.Add(r);
            if (Handler is not null) return Handler(r, token);
            return Task.FromResult(new WebTransportResponse
            {
                StatusCode = 200, ContentType = "text/html",
                SetCookies = r.Url.AbsolutePath == "/start" ? ["sid=secret; Path=/; Secure; HttpOnly; SameSite=Strict"] : [],
                Body = Encoding.UTF8.GetBytes("<html><head><title>Test</title></head><body><h1 id='top'>Hello</h1><a href='/next'>Next</a><input name='field' value='secret'></body></html>")
            });
        }
    }
    private static (BrowserEngine Engine, Transport Transport, Dns Dns, Log Log, NomadConfig Config) Create()
    {
        var cfg = new NomadConfig(); cfg.Web.Provider = WebProviders.Http; cfg.ToolBroker.AllowNetwork = true;
        var transport = new Transport(); var dns = new Dns(); var log = new Log();
        return (new BrowserEngine(new WebModule(cfg, log, resolver: dns, transport: transport)), transport, dns, log, cfg);
    }

    [Fact]
    public async Task SessionsTabsNavigationAndElementsAreIndependent()
    {
        var f = Create(); using var engine = f.Engine;
        var s = engine.CreateSession(new(true)); var other = engine.CreateSession(new(true));
        Assert.NotEqual(s.Id, other.Id); Assert.Equal(BrowserSessionState.Created, s.State);
        var t = engine.OpenTab(s.Id); var t2 = engine.OpenTab(s.Id); var o = engine.OpenTab(other.Id);
        Assert.Equal("OK", (await engine.Navigate(s.Id, t.Id, "https://example.com/start")).Status);
        var initial = engine.GoCurrent(s.Id, t.Id).Page!;
        Assert.Contains(initial.Dom, n => n.Tag == "h1" && n.Id == "top" && n.Text == "Hello");
        Assert.Contains(initial.Dom, n => n.Tag == "a" && n.ParentIndex is not null);
        Assert.DoesNotContain(initial.Dom, n => n.Tag == "script");
        Assert.Single(engine.GetCookies(s.Id)); Assert.Empty(engine.GetCookies(other.Id));
        Assert.Equal("OK", (await engine.ActivateElement(s.Id, t.Id, 2)).Status);
        Assert.Equal("sid=secret", f.Transport.Requests[^1].SessionCookieHeader);
        Assert.Equal("OK", engine.GoBack(s.Id, t.Id).Status);
        Assert.Equal("OK", engine.GoForward(s.Id, t.Id).Status);
        Assert.Equal("OK", (await engine.Reload(s.Id, t.Id)).Status);
        Assert.Equal("OK", (await engine.Navigate(other.Id, o.Id, "https://example.com/next")).Status);
        Assert.Null(f.Transport.Requests[^1].SessionCookieHeader);
        Assert.Equal("OK", engine.WaitForElement(s.Id, t.Id, "h1", "top").Status);
        Assert.Equal("UNSUPPORTED_CAPABILITY", engine.ExecuteJavaScript(s.Id, t.Id, "anything").Status);
        engine.SetActiveTab(s.Id, t.Id); Assert.Equal(t.Id, engine.GetActiveTab(s.Id)!.Id);
        Assert.True(engine.CloseTab(s.Id, t2.Id)); Assert.True(engine.CloseSession(s.Id));
        Assert.Equal(BrowserSessionState.Closed, engine.GetSession(s.Id).State);
        Assert.Empty(engine.GetSession(s.Id).Tabs); Assert.NotEmpty(engine.GetSession(other.Id).Tabs);
        Assert.DoesNotContain("secret", string.Join("\n", f.Log.Lines));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(engine.GetSession(other.Id)));
    }

    [Fact]
    public void CookiesRespectScopeExpiryAndDoNotExposeValues()
    {
        var jar = new BrowserCookieStore(); var origin = new Uri("https://example.com/dir/page");
        jar.Receive(origin, ["a=value; Path=/dir; Secure; HttpOnly; SameSite=Strict",
            "bad=x; Domain=com", "b=value; Path=/; Secure; SameSite=None", "bad2=x; SameSite=None"]);
        Assert.Equal(2, jar.GetCookies().Count);
        Assert.DoesNotContain("value", JsonSerializer.Serialize(jar.GetCookies()));
        Assert.Contains("a=value", jar.HeaderFor(new("https://example.com/dir/x"), origin));
        Assert.DoesNotContain("a=value", jar.HeaderFor(new("https://example.com/other"), origin));
        Assert.DoesNotContain("a=value", jar.HeaderFor(new("https://example.com/dir/x"), new("https://other.com/")));
        Assert.Null(jar.HeaderFor(new("http://example.com/dir/x"), origin));
        Assert.Null(jar.HeaderFor(new("https://sub.example.com/dir/x"), origin));
        jar.Receive(origin, ["a=; Path=/dir; Max-Age=0"]);
        Assert.Single(jar.GetCookies()); jar.ClearCookies(); Assert.Empty(jar.GetCookies());
    }

    [Fact]
    public async Task RedirectsRecheckDnsAndNeverLeakCookiesToOtherHosts()
    {
        var f = Create(); using var engine = f.Engine;
        var s = engine.CreateSession(new(true)); var t = engine.OpenTab(s.Id);
        f.Transport.Handler = (r, _) => Task.FromResult(r.Url.Host == "example.com"
            ? new WebTransportResponse { StatusCode = 302, Location = "https://other.com/end",
                SetCookies = ["sid=secret; Path=/; Secure; SameSite=None"] }
            : new WebTransportResponse { StatusCode = 200, ContentType = "text/plain", Body = "done"u8.ToArray() });
        var result = await engine.Navigate(s.Id, t.Id, "https://example.com/start");
        Assert.Equal("OK", result.Status); Assert.Equal("https://other.com/end", result.Page!.FinalUrl);
        Assert.Null(f.Transport.Requests[^1].SessionCookieHeader); Assert.Equal(3, f.Dns.Calls);
        var g = Create(); using var second = g.Engine; g.Dns.Rebind = true;
        g.Transport.Handler = (_, _) => Task.FromResult(new WebTransportResponse { StatusCode = 302, Location = "/next" });
        var s2 = second.CreateSession(new(true)); var t2 = second.OpenTab(s2.Id);
        Assert.Equal(WebErrorCodes.AddressBlocked, (await second.Navigate(s2.Id, t2.Id, "https://example.com/")).Status);
        Assert.Single(g.Transport.Requests);
    }

    [Fact]
    public async Task NetworkPolicyStopAndClosePreventFurtherWork()
    {
        var f = Create(); using var engine = f.Engine;
        var offline = engine.CreateSession(); var tab = engine.OpenTab(offline.Id);
        Assert.Equal(WebErrorCodes.CacheMiss, (await engine.Navigate(offline.Id, tab.Id, "https://example.com/")).Status);
        Assert.Empty(f.Transport.Requests); Assert.Equal(0, f.Dns.Calls);
        f.Config.ToolBroker.AllowNetwork = false;
        var s = engine.CreateSession(new(true)); var t = engine.OpenTab(s.Id);
        Assert.Equal(WebErrorCodes.NetworkNotAllowed, (await engine.Navigate(s.Id, t.Id, "https://example.com/")).Status);
        f.Config.ToolBroker.AllowNetwork = true;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Transport.Handler = async (_, ct) => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return new(); };
        var loading = engine.Navigate(s.Id, t.Id, "https://example.com/slow");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); engine.Stop(s.Id, t.Id);
        Assert.NotEqual("OK", (await loading).Status);
        engine.CloseAllSessions(); Assert.All(engine.ListSessions(), x => Assert.Equal(BrowserSessionState.Closed, x.State));
    }

    [Fact]
    public async Task UnsafeUrlsAndRedirectsAreBlocked()
    {
        var f = Create(); using var engine = f.Engine;
        var s = engine.CreateSession(new(true)); var t = engine.OpenTab(s.Id);
        await Assert.ThrowsAsync<WebException>(() => engine.Navigate(s.Id, t.Id, "http://127.0.0.1/"));
        f.Transport.Handler = (_, _) => Task.FromResult(new WebTransportResponse { StatusCode = 302, Location = "http://10.0.0.1/" });
        Assert.NotEqual("OK", (await engine.Navigate(s.Id, t.Id, "https://example.com/")).Status);
        Assert.Single(f.Transport.Requests);
    }

    [Fact]
    public async Task CommandsExposeSessionWithoutAnLlm()
    {
        var f = Create(); using var engine = f.Engine;
        var session = Assert.IsType<BrowserSessionInfo>(await BrowserCommands.ExecuteAsync(engine, new("create-session", AllowNetwork: true)));
        var tab = Assert.IsType<BrowserTabInfo>(await BrowserCommands.ExecuteAsync(engine, new("open-tab", session.Id)));
        var result = Assert.IsType<BrowserResult>(await BrowserCommands.ExecuteAsync(engine, new("navigate", session.Id, tab.Id, "https://example.com/")));
        Assert.Equal("OK", result.Status);
        Assert.False(engine.Capabilities.JavaScript);
    }

    [Fact]
    public async Task ApiCliAndWebUseTheSameBrowserWithoutAnLlm()
    {
        using var ws = new TestWorkspace("browser-api");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort()); ws.CopyWebUi();
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
        await using var host = await NomadApiHost.StartAsync(app);
        using var http = new HttpClient { BaseAddress = new Uri(host.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(15) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/browser/status")).StatusCode);
        var ui = await http.GetStringAsync("/");
        Assert.Contains("beForm", ui);
        http.DefaultRequestHeaders.Add("X-Nomad-Token", app.Config.Api.AuthToken);
        async Task<JsonElement> Post(object body)
        {
            using var response = await http.PostAsJsonAsync("/api/browser", body);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).Clone();
        }
        var session = await Post(new { action = "create-session", allowNetwork = false });
        var sid = session.GetProperty("id").GetGuid();
        Assert.Equal("Created", session.GetProperty("state").GetString());
        var tab = await Post(new { action = "open-tab", sessionId = sid });
        var tid = tab.GetProperty("id").GetGuid();
        var miss = await Post(new { action = "navigate", sessionId = sid, tabId = tid, url = "https://example.com/" });
        Assert.Equal(WebErrorCodes.CacheMiss, miss.GetProperty("status").GetString());
        var closed = await Post(new { action = "close-session", sessionId = sid });
        Assert.True(closed.GetProperty("closed").GetBoolean());
        using var cli = await http.PostAsJsonAsync("/api/messages", new { text = "/browser status", language = "uk" });
        cli.EnsureSuccessStatusCode();
        var command = await cli.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("browser", command.GetProperty("command").GetProperty("action").GetString());
    }

    [Fact]
    public async Task RealBclTransportSendsSessionCookieOnlyWhenEnabled()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var requests = new List<string>();
        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var client = await listener.AcceptTcpClientAsync(deadline.Token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var lines = new List<string>();
                while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } line) lines.Add(line);
                requests.Add(string.Join("\n", lines));
                var response = "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 2\r\nConnection: close\r\n" +
                    (i == 0 ? "Set-Cookie: sid=secret; Path=/; HttpOnly\r\n" : "") + "\r\nOK";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), deadline.Token);
            }
        }, deadline.Token);
        var transport = new BclHttpWebTransport(async (_, _, ct) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback, port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        });
        var cfg = new NomadConfig(); cfg.Web.Provider = WebProviders.Http; cfg.ToolBroker.AllowNetwork = true;
        using var engine = new BrowserEngine(new WebModule(cfg, new Log(), resolver: new Dns(), transport: transport));
        var s = engine.CreateSession(new(true)); var tab = engine.OpenTab(s.Id);
        Assert.Equal("OK", (await engine.Navigate(s.Id, tab.Id, "http://example.com/one", deadline.Token)).Status);
        Assert.Equal("OK", (await engine.Navigate(s.Id, tab.Id, "http://example.com/two", deadline.Token)).Status);
        await server;
        Assert.DoesNotContain("Cookie:", requests[0]); Assert.Contains("Cookie: sid=secret", requests[1]);
    }
}
