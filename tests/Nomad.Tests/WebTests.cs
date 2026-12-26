using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Tools;
using Nomad.Chat.Web;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Storage;
using WebException = Nomad.Chat.Web.WebException;

namespace Nomad.Tests;

/// <summary>
/// ADVANCED-01G.1: Web Search &amp; Browser Foundation (каркас).
/// Перевіряє контракти search/fetch, явне маркування mock (ніколи не видається за реальний пошук),
/// конфігурацію web.*, політику безпеки URL (схеми, localhost/приватні/loopback/link-local,
/// альтернативні числові записи IP), DNS-перевірку після резолву та на кожному перенаправленні,
/// інтеграцію з Tool Broker, журналювання без тексту запиту/URL-токенів, CLI/API
/// та регресію BL-80 (синхронізація WAITING-кроку Task Planner після зовнішнього рішення).
/// Реальний мережевий транспорт/пошук не реалізовано і тут не перевіряється як готовий.
/// </summary>
public sealed class WebTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    // ==================== допоміжні засоби ====================

    private static NomadConfig Cfg(Action<WebConfig>? mutate = null)
    {
        var cfg = new NomadConfig();
        mutate?.Invoke(cfg.Web);
        return cfg;
    }

    private static WebModule NewModule(NomadConfig cfg, INomadLog? log = null, Func<DateTimeOffset>? clock = null,
        IWebDnsResolver? resolver = null, IWebSearchProvider? search = null, IWebPageFetcher? fetch = null,
        IWebTransport? transport = null, NomadDatabase? db = null, Func<string?>? searchKey = null) =>
        // Типово для тестів ключ пошукового API порожній (не залежимо від змінних середовища машини).
        new(cfg, log ?? new CaptureLog(), db, clock, resolver, search, fetch, transport, searchKey ?? (() => null));

    private static async Task<string> ErrorCode(Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<WebException>(action);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        return ex.Code;
    }

    private static string ErrorCodeSync(Action action)
    {
        var ex = Assert.Throws<WebException>(action);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        return ex.Code;
    }

    private static string WrapWebJson(string key, JsonNode? value) =>
        new JsonObject { ["web"] = new JsonObject { [key] = value } }.ToJsonString();

    private static WebFetchOptions Options() => new()
    {
        Permission = new WebPermissionContext(true),
        MaxResponseBytes = 4096,
        MaxRedirects = 5,
        TimeoutSeconds = 5,
        MaxTextChars = 1000,
        UserAgent = "NOMAD-Test/1.0"
    };

    private static WebTransportResponse Redirect(string? location, int status = 302) => new()
    {
        StatusCode = status,
        Location = location
    };

    private static WebTransportResponse Html(string html, int status = 200) => new()
    {
        StatusCode = status,
        ContentType = "text/html; charset=utf-8",
        Body = Encoding.UTF8.GetBytes(html)
    };

    private static string ReadShared(string path)
    {
        // Логер тримає файл відкритим на запис; читаємо з FileShare.ReadWrite, як зовнішній спостерігач.
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "nomad.root")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Не знайдено корінь репозиторію NOMAD (nomad.root).");
    }

    private sealed class CaptureLog : INomadLog
    {
        private readonly object _sync = new();
        public List<string> Lines { get; } = new();

        public void Debug(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Add("DEBUG", source, message, context);
        public void Info(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Add("INFO", source, message, context);
        public void Warn(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Add("WARN", source, message, context);
        public void Error(string source, string message, IReadOnlyDictionary<string, string>? context = null, Exception? exception = null) => Add("ERROR", source, message, context);
        public void LogError(NomadError error, Exception? exception = null) => Add("ERROR", "error", error.Code + ": " + error.Message, null);
        public void Flush() { }
        public void Dispose() { }

        private void Add(string level, string source, string message, IReadOnlyDictionary<string, string>? context)
        {
            var ctx = context is null || context.Count == 0
                ? ""
                : " | " + string.Join(" ", context.Select(kv => $"{kv.Key}={kv.Value}"));
            lock (_sync) Lines.Add($"{level} [{source}] {message}{ctx}");
        }

        public string Joined
        {
            get { lock (_sync) return string.Join("\n", Lines); }
        }
    }

    private sealed class FakeDnsResolver : IWebDnsResolver
    {
        private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _handler;

        public int Calls { get; private set; }
        public string? LastHost { get; private set; }

        public FakeDnsResolver(params IPAddress[] addresses)
            : this((_, _) => Task.FromResult<IReadOnlyList<IPAddress>>(
                addresses.Length > 0 ? addresses : new[] { IPAddress.Parse("93.184.216.34") })) { }

        public FakeDnsResolver(Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> handler) => _handler = handler;

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            Calls++;
            LastHost = host;
            return _handler(host, cancellationToken);
        }
    }

    private sealed class FakeSearchProvider : IWebSearchProvider
    {
        public string ProviderId { get; init; } = "mock";
        public string DisplayName { get; init; } = "Fake search provider (test)";
        public bool IsMock { get; init; } = true;
        public bool IsAvailable { get; init; } = true;
        public Func<WebSearchRequest, CancellationToken, Task<WebSearchResult>> Handler { get; init; } =
            (_, _) => Task.FromResult(new WebSearchResult());

        public Task<WebSearchResult> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken) =>
            Handler(request, cancellationToken);
    }

    private sealed class FakePageFetcher : IWebPageFetcher
    {
        public string ProviderId { get; init; } = "mock";
        public string DisplayName { get; init; } = "Fake page fetcher (test)";
        public bool IsMock { get; init; } = true;
        public bool IsAvailable { get; init; } = true;
        public Func<Uri, WebFetchOptions, CancellationToken, Task<WebFetchResult>> Handler { get; init; } =
            (_, _, _) => Task.FromResult(new WebFetchResult());

        public Task<WebFetchResult> FetchAsync(Uri url, WebFetchOptions options, CancellationToken cancellationToken) =>
            Handler(url, options, cancellationToken);
    }

    private sealed class FakeTransport : IWebTransport
    {
        private readonly Queue<WebTransportResponse> _responses;

        public List<WebTransportRequest> Requests { get; } = new();

        public FakeTransport(params WebTransportResponse[] responses)
        {
            _responses = new Queue<WebTransportResponse>(responses);
        }

        public Task<WebTransportResponse> SendAsync(WebTransportRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            if (_responses.Count == 0) throw new InvalidOperationException("FakeTransport: немає підготовленої відповіді.");
            var response = _responses.Count > 1 ? _responses.Dequeue() : _responses.Peek();
            return Task.FromResult(response);
        }
    }

    private sealed class FakeTool : ITool
    {
        public ToolDescriptor Descriptor { get; init; } = new()
        {
            ToolId = "test.web.network",
            Name = "Fake web network tool",
            Description = "Тестовий інструмент із мережевою можливістю web.network.",
            Category = ToolCategories.Web,
            Capabilities = new[] { ToolCapabilities.WebNetwork },
            RiskLevel = ToolRiskLevels.A,
            Permission = PermissionScopes.None,
            TimeoutMs = 2000
        };

        public bool IsAvailable => true;
        public int Calls { get; private set; }

        public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(ToolExecutionOutcome.Ok(new JsonObject { ["ok"] = true }, "fake web tool ok"));
        }
    }

    // ==================== 1. коди помилок і конфігурація ====================

    [Fact]
    public void ErrorCodes_AreUniqueComplete_AndMappedToStableNomadCodes()
    {
        Assert.Equal(24, WebErrorCodes.All.Length);
        Assert.Equal(WebErrorCodes.All.Length, WebErrorCodes.All.Distinct(StringComparer.Ordinal).Count());
        Assert.All(WebErrorCodes.All, code => Assert.StartsWith("WEB_", code));

        Assert.Equal(NomadErrorCodes.ToolDisabled, ToolErrorCodes.ToNomadCode(WebErrorCodes.Disabled));
        Assert.Equal(NomadErrorCodes.ToolInvalidArgument, ToolErrorCodes.ToNomadCode(WebErrorCodes.InvalidUrl));
        Assert.Equal(NomadErrorCodes.ToolInvalidArgument, ToolErrorCodes.ToNomadCode(WebErrorCodes.InvalidQuery));
        Assert.Equal(NomadErrorCodes.ToolPathNotAllowed, ToolErrorCodes.ToNomadCode(WebErrorCodes.SchemeNotAllowed));
        Assert.Equal(NomadErrorCodes.ToolPathNotAllowed, ToolErrorCodes.ToNomadCode(WebErrorCodes.HostBlocked));
        Assert.Equal(NomadErrorCodes.ToolPathNotAllowed, ToolErrorCodes.ToNomadCode(WebErrorCodes.AddressBlocked));
        Assert.Equal(NomadErrorCodes.ToolExecutionFailed, ToolErrorCodes.ToNomadCode(WebErrorCodes.DnsResolutionFailed));
        Assert.Equal(NomadErrorCodes.ToolExecutionFailed, ToolErrorCodes.ToNomadCode(WebErrorCodes.FetchFailed));
        Assert.Equal(NomadErrorCodes.ToolExecutionFailed, ToolErrorCodes.ToNomadCode(WebErrorCodes.TooManyRedirects));
        Assert.Equal(NomadErrorCodes.ToolOperationTimeout, ToolErrorCodes.ToNomadCode(WebErrorCodes.Timeout));
        Assert.Equal(NomadErrorCodes.ToolOperationCancelled, ToolErrorCodes.ToNomadCode(WebErrorCodes.Cancelled));
        Assert.Equal(NomadErrorCodes.ToolResourceLimitExceeded, ToolErrorCodes.ToNomadCode(WebErrorCodes.ResponseTooLarge));
        Assert.Equal(NomadErrorCodes.ToolProviderUnavailable, ToolErrorCodes.ToNomadCode(WebErrorCodes.ProviderUnavailable));
        Assert.Equal(NomadErrorCodes.ToolProviderUnavailable, ToolErrorCodes.ToNomadCode(WebErrorCodes.TransportNotImplemented));
        // ADVANCED-01G.2: нові коди реального HTTP-транспорту.
        Assert.Equal(NomadErrorCodes.ToolPathNotAllowed, ToolErrorCodes.ToNomadCode(WebErrorCodes.PortNotAllowed));
        Assert.Equal(NomadErrorCodes.ToolExecutionFailed, ToolErrorCodes.ToNomadCode(WebErrorCodes.ContentTypeNotAllowed));
        Assert.Equal(NomadErrorCodes.ToolPermissionDenied, ToolErrorCodes.ToNomadCode(WebErrorCodes.NetworkNotAllowed));
        // ADVANCED-01G.3: коди реального пошукового провайдера.
        Assert.Equal(NomadErrorCodes.ToolProviderUnavailable, ToolErrorCodes.ToNomadCode(WebErrorCodes.ProviderKeyMissing));
        Assert.Equal(NomadErrorCodes.ToolProviderUnavailable, ToolErrorCodes.ToNomadCode(WebErrorCodes.ProviderAuthFailed));
        Assert.Equal(NomadErrorCodes.ToolResourceLimitExceeded, ToolErrorCodes.ToNomadCode(WebErrorCodes.ProviderRateLimited));
        Assert.Equal(NomadErrorCodes.ToolExecutionFailed, ToolErrorCodes.ToNomadCode(WebErrorCodes.ProviderError));
        Assert.Equal(NomadErrorCodes.ToolExecutionFailed, ToolErrorCodes.ToNomadCode(WebErrorCodes.ProviderBadResponse));
        Assert.Equal(NomadErrorCodes.ToolInternalError, ToolErrorCodes.ToNomadCode("UNKNOWN_CODE"));
    }

    [Fact]
    public void Config_WebDefaults_AreSafeFoundationValues()
    {
        var web = new NomadConfig().Web;
        Assert.True(web.Enabled);
        Assert.Equal("mock", web.Provider);
        Assert.Equal(5, web.MaxResults);
        Assert.Equal(400, web.MaxQueryChars);
        Assert.Equal(15, web.TimeoutSeconds);
        Assert.Equal(2097152, web.MaxResponseBytes);
        Assert.Equal(5, web.MaxRedirects);
        Assert.Equal(20000, web.MaxTextChars);
        Assert.Equal("NOMAD-BI/2.1 (web-foundation; local)", web.UserAgent);
    }

    [Fact]
    public void Config_LocalOverlay_MergesWeb_AndNullWebUsesDefaults()
    {
        using var ws = new TestWorkspace("web-cfg-overlay");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        ws.WriteLocalConfig("""
        {
          "web": {
            "provider": "none",
            "maxResults": 3,
            "maxQueryChars": 100,
            "timeoutSeconds": 5,
            "maxResponseBytes": 131072,
            "maxRedirects": 2,
            "maxTextChars": 500,
            "userAgent": "TestAgent/1.0"
          }
        }
        """);
        var paths = NomadPaths.Discover(ws.Root);

        var loaded = NomadConfigLoader.Load(paths).Config.Web;
        Assert.True(loaded.Enabled); // не перекрито -> типове true
        Assert.Equal("none", loaded.Provider);
        Assert.Equal(3, loaded.MaxResults);
        Assert.Equal(100, loaded.MaxQueryChars);
        Assert.Equal(5, loaded.TimeoutSeconds);
        Assert.Equal(131072, loaded.MaxResponseBytes);
        Assert.Equal(2, loaded.MaxRedirects);
        Assert.Equal(500, loaded.MaxTextChars);
        Assert.Equal("TestAgent/1.0", loaded.UserAgent);

        // "web": null не має валити завантаження: Normalize підставляє типовий WebConfig.
        ws.WriteLocalConfig("""{ "web": null }""");
        var fallback = NomadConfigLoader.Load(paths).Config.Web;
        Assert.NotNull(fallback);
        Assert.Equal("mock", fallback.Provider);
        Assert.Equal(5, fallback.MaxResults);
        Assert.Equal(400, fallback.MaxQueryChars);
        Assert.Equal(15, fallback.TimeoutSeconds);
    }

    [Fact]
    public void Config_InvalidWebValues_AreRejectedWithConfigValidationFailed()
    {
        using var ws = new TestWorkspace("web-cfg-invalid");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        var paths = NomadPaths.Discover(ws.Root);

        var cases = new List<(string Name, string Json)>
        {
            ("provider", WrapWebJson("provider", "real")),
            ("maxResults-0", WrapWebJson("maxResults", 0)),
            ("maxResults-51", WrapWebJson("maxResults", 51)),
            ("maxQueryChars-9", WrapWebJson("maxQueryChars", 9)),
            ("maxQueryChars-2001", WrapWebJson("maxQueryChars", 2001)),
            ("timeoutSeconds-0", WrapWebJson("timeoutSeconds", 0)),
            ("timeoutSeconds-61", WrapWebJson("timeoutSeconds", 61)),
            ("maxResponseBytes-low", WrapWebJson("maxResponseBytes", 65535)),
            ("maxResponseBytes-high", WrapWebJson("maxResponseBytes", 16777217)),
            ("maxRedirects-negative", WrapWebJson("maxRedirects", -1)),
            ("maxRedirects-high", WrapWebJson("maxRedirects", 11)),
            ("maxTextChars-low", WrapWebJson("maxTextChars", 99)),
            ("maxTextChars-high", WrapWebJson("maxTextChars", 200001)),
            ("userAgent-empty", WrapWebJson("userAgent", "")),
            ("userAgent-whitespace", WrapWebJson("userAgent", "   ")),
            ("userAgent-newline", WrapWebJson("userAgent", "a\nb")),
            ("userAgent-too-long", WrapWebJson("userAgent", new string('a', 201)))
        };

        foreach (var (name, json) in cases)
        {
            ws.WriteLocalConfig(json);
            var ex = Assert.Throws<NomadException>(() => NomadConfigLoader.Load(paths));
            Assert.True(ex.Error.Code == NomadErrorCodes.ConfigValidationFailed, $"{name}: {ex.Error.Code}");
            Assert.Contains("web.", ex.Error.Message);
        }
    }

    [Fact]
    public void Config_RepositoryNomadJson_WebSection_MatchesDefaults()
    {
        var root = FindRepoRoot();
        var path = Path.Combine(root, "config", "nomad.json");
        Assert.True(File.Exists(path));
        var web = JsonNode.Parse(File.ReadAllText(path))!["web"]!.AsObject();
        var defaults = new WebConfig();
        Assert.True(web["enabled"]!.GetValue<bool>());
        Assert.Equal(defaults.Provider, web["provider"]!.GetValue<string>());
        Assert.Equal(defaults.MaxResults, web["maxResults"]!.GetValue<int>());
        Assert.Equal(defaults.MaxQueryChars, web["maxQueryChars"]!.GetValue<int>());
        Assert.Equal(defaults.TimeoutSeconds, web["timeoutSeconds"]!.GetValue<int>());
        Assert.Equal(defaults.MaxResponseBytes, web["maxResponseBytes"]!.GetValue<int>());
        Assert.Equal(defaults.MaxRedirects, web["maxRedirects"]!.GetValue<int>());
        Assert.Equal(defaults.MaxTextChars, web["maxTextChars"]!.GetValue<int>());
        Assert.Equal(defaults.UserAgent, web["userAgent"]!.GetValue<string>());
    }

    // ==================== 2. стан веб-модуля ====================

    [Fact]
    public void WebModule_Status_Mock_IsExplicitlyLabelled_AndNeverClaimsRealCapabilities()
    {
        var status = NewModule(Cfg()).GetStatus();

        Assert.Equal("web", status.Component);
        Assert.Equal(WebModuleStates.Ready, status.State);
        Assert.True(status.Enabled);
        Assert.Equal("mock", status.ProviderId);
        Assert.False(string.IsNullOrWhiteSpace(status.ProviderName));
        Assert.True(status.IsMock);
        Assert.False(status.RealSearchAvailable);
        Assert.False(status.RealTransportImplemented);
        Assert.Equal(WebTransportStates.NotSelected, status.TransportStatus);
        Assert.False(status.TransportAvailable);
        Assert.False(status.NetworkAllowed);
        Assert.True(status.SearchProviderAvailable);
        Assert.True(status.FetchProviderAvailable);
        Assert.Equal(5, status.MaxResults);
        Assert.Equal(400, status.MaxQueryChars);
        Assert.Equal(20000, status.MaxTextChars);
        Assert.Contains(WebWarnings.MockProvider, status.Warnings);
        Assert.Contains(WebWarnings.RealSearchNotImplemented, status.Warnings);
        Assert.Contains(WebWarnings.RealTransportNotSelected, status.Warnings);
        Assert.DoesNotContain(WebWarnings.RealTransportNotImplemented, status.Warnings);
        Assert.DoesNotContain(WebWarnings.NetworkNotAllowed, status.Warnings);

        Assert.Equal(new[] { "http", "https" }, status.Safety.AllowedSchemes);
        Assert.Equal(WebUrlGuard.BlockedAddressRanges, status.Safety.BlockedAddressRanges);
        Assert.True(status.Safety.LocalhostBlocked);
        Assert.True(status.Safety.PrivateNetworksBlocked);
        Assert.True(status.Safety.DnsCheckedAfterResolution);
        Assert.True(status.Safety.RecheckedOnEveryRedirect);
        Assert.True(status.Safety.AlternativeIpNotationRejected);
        Assert.True(status.Safety.CredentialsInUrlRejected);
        Assert.True(status.Safety.UntrustedContent);
        Assert.Equal(15, status.Safety.TimeoutSeconds);
        Assert.Equal(2097152, status.Safety.MaxResponseBytes);
        Assert.Equal(5, status.Safety.MaxRedirects);
    }

    [Fact]
    public async Task WebModule_Status_AndBehavior_Disabled_None_AndHttpTransport()
    {
        // enabled=false: стан DISABLED, а операції -> WEB_DISABLED.
        var disabledCfg = Cfg(w => w.Enabled = false);
        var disabled = NewModule(disabledCfg);
        var ds = disabled.GetStatus();
        Assert.Equal(WebModuleStates.Disabled, ds.State);
        Assert.False(ds.Enabled);
        Assert.Contains(WebWarnings.WebDisabled, ds.Warnings);
        Assert.Equal(WebErrorCodes.Disabled, await ErrorCode(async () => { await disabled.SearchAsync("запит"); }));
        Assert.Equal(WebErrorCodes.Disabled, await ErrorCode(async () => { await disabled.FetchAsync("https://example.com/"); }));

        // provider=none: жодного провайдера, без мережевих звернень.
        var none = NewModule(Cfg(w => w.Provider = "none"));
        var ns = none.GetStatus();
        Assert.Equal(WebModuleStates.Ready, ns.State);
        Assert.Equal("none", ns.ProviderId);
        Assert.False(ns.IsMock);
        Assert.False(ns.SearchProviderAvailable);
        Assert.False(ns.FetchProviderAvailable);
        Assert.False(ns.RealSearchAvailable);
        Assert.False(ns.RealTransportImplemented);
        Assert.Equal(WebTransportStates.NotSelected, ns.TransportStatus);
        Assert.Contains(WebWarnings.ProviderNone, ns.Warnings);
        Assert.Equal(WebErrorCodes.ProviderUnavailable, await ErrorCode(async () => { await none.SearchAsync("запит"); }));
        Assert.Equal(WebErrorCodes.ProviderUnavailable, await ErrorCode(async () => { await none.FetchAsync("https://example.com/"); }));

        // ADVANCED-01G.3: provider=http + типовий allowNetwork=false, ключа немає: транспорт реалізовано
        // (BclHttpWebTransport), але реальний доступ заблоковано політикою; пошук — WEB_NETWORK_NOT_ALLOWED
        // (жодного DNS/мережевого запиту), статус чесно показує відсутність ключа.
        var http = NewModule(Cfg(w => w.Provider = "http"), resolver: new FakeDnsResolver());
        var hs = http.GetStatus();
        Assert.Equal("http", hs.ProviderId);
        Assert.False(hs.IsMock);
        Assert.False(hs.SearchProviderAvailable);
        Assert.False(hs.FetchProviderAvailable);
        Assert.False(hs.RealSearchAvailable);
        Assert.False(hs.SearchApiKeyConfigured);
        Assert.False(string.IsNullOrWhiteSpace(hs.SearchProviderName));
        Assert.True(hs.RealTransportImplemented);
        Assert.Equal(WebTransportStates.BlockedByPolicy, hs.TransportStatus);
        Assert.False(hs.TransportAvailable);
        Assert.False(hs.NetworkAllowed);
        Assert.DoesNotContain(WebWarnings.RealSearchNotImplemented, hs.Warnings);
        Assert.Contains(WebWarnings.SearchApiKeyMissing, hs.Warnings);
        Assert.Contains(WebWarnings.NetworkNotAllowed, hs.Warnings);
        Assert.DoesNotContain(WebWarnings.RealTransportNotImplemented, hs.Warnings);
        Assert.DoesNotContain(WebWarnings.TransportNotConfigured, hs.Warnings);
        Assert.Equal(WebErrorCodes.NetworkNotAllowed, await ErrorCode(async () => { await http.SearchAsync("запит"); }));
        Assert.Equal(WebErrorCodes.NetworkNotAllowed,
            await ErrorCode(async () => { await http.FetchAsync("https://93.184.216.34/"); }));

        // provider=http + enabled=true + allowNetwork=true (без ключа): транспорт AVAILABLE, fetch працює (fake-транспорт),
        // реальний пошук недоступний через відсутній ключ -> WEB_PROVIDER_KEY_MISSING без мережевого запиту.
        var allowedCfg = Cfg(w => w.Provider = "http");
        allowedCfg.ToolBroker.AllowNetwork = true;
        var allowedTransport = new FakeTransport(Html("<html><head><title>Real</title></head><body><p>Real text.</p></body></html>"));
        var allowed = NewModule(allowedCfg, resolver: new FakeDnsResolver(), transport: allowedTransport);
        var as_ = allowed.GetStatus();
        Assert.True(as_.RealTransportImplemented);
        Assert.Equal(WebTransportStates.Available, as_.TransportStatus);
        Assert.True(as_.TransportAvailable);
        Assert.True(as_.NetworkAllowed);
        Assert.True(as_.FetchProviderAvailable);
        Assert.False(as_.SearchProviderAvailable);
        Assert.False(as_.RealSearchAvailable);
        Assert.False(as_.SearchApiKeyConfigured);
        Assert.False(string.IsNullOrWhiteSpace(as_.SearchProviderName));
        Assert.DoesNotContain(WebWarnings.RealSearchNotImplemented, as_.Warnings);
        Assert.Contains(WebWarnings.SearchApiKeyMissing, as_.Warnings);
        Assert.DoesNotContain(WebWarnings.NetworkNotAllowed, as_.Warnings);
        Assert.Equal(WebErrorCodes.ProviderKeyMissing, await ErrorCode(async () => { await allowed.SearchAsync("запит"); }));
        Assert.Empty(allowedTransport.Requests); // жодного мережевого запиту без ключа
        var fetched = await allowed.FetchAsync("https://example.com/page");
        Assert.False(fetched.IsMock);
        Assert.True(fetched.RealFetch);
        Assert.Equal("Real", fetched.Title);
        Assert.Contains("Real text.", fetched.Text);
        var pinnedRequest = Assert.Single(allowedTransport.Requests);
        Assert.Equal(new[] { IPAddress.Parse("93.184.216.34") }, pinnedRequest.ResolvedAddresses);

        // provider=http + enabled=false + allowNetwork=true: діагностика DISABLED, а не AVAILABLE.
        var offCfg = Cfg(w => { w.Provider = "http"; w.Enabled = false; });
        offCfg.ToolBroker.AllowNetwork = true;
        var off = NewModule(offCfg, resolver: new FakeDnsResolver());
        var os = off.GetStatus();
        Assert.Equal(WebModuleStates.Disabled, os.State);
        Assert.True(os.RealTransportImplemented);
        Assert.Equal(WebTransportStates.Disabled, os.TransportStatus);
        Assert.False(os.TransportAvailable);
        Assert.False(os.FetchProviderAvailable);
        Assert.Equal(WebErrorCodes.Disabled, await ErrorCode(async () => { await off.FetchAsync("https://example.com/"); }));
    }

    // ==================== 3. пошук ====================

    [Fact]
    public async Task WebSearch_DefaultMock_LabelsEveryResult_ClampsLimit_AndLogsWithoutQuery()
    {
        var cfg = Cfg(w => w.MaxResults = 3);
        var log = new CaptureLog();
        var module = NewModule(cfg, log);

        var r = await module.SearchAsync("  NOMAD тест  ", 10);

        Assert.Equal("NOMAD тест", r.Query);
        Assert.Equal("mock", r.ProviderId);
        Assert.False(string.IsNullOrWhiteSpace(r.ProviderName));
        Assert.True(r.IsMock);
        Assert.False(r.RealSearch);
        Assert.Equal(3, r.Results.Count);
        Assert.Equal(10, r.TotalAvailable);
        Assert.True(r.Truncated);
        Assert.Contains(WebWarnings.MockProvider, r.Warnings);
        Assert.Contains(WebWarnings.LimitClamped, r.Warnings);
        Assert.All(r.Results, hit =>
        {
            Assert.StartsWith("[MOCK]", hit.Title);
            Assert.StartsWith("https://mock.nomad.invalid/search/", hit.Url);
            Assert.False(string.IsNullOrWhiteSpace(hit.Snippet));
            Assert.Equal("mock", hit.Source);
        });

        var logText = log.Joined;
        Assert.Contains("search_start", logText);
        Assert.Contains("search_done", logText);
        Assert.Contains("результатів=3", logText);
        Assert.DoesNotContain("NOMAD тест", logText);
        Assert.DoesNotContain("NOMAD_тест", logText);
    }

    [Fact]
    public async Task WebSearch_ValidatesInput_AndDisabledOrNoneProvidersReturnStableCodes()
    {
        var cfg = Cfg(w =>
        {
            w.MaxQueryChars = 10;
            w.MaxResults = 3;
        });
        var module = NewModule(cfg);

        foreach (var query in new string?[] { null, "", "   ", new string('a', 11) })
            Assert.Equal(WebErrorCodes.InvalidQuery, await ErrorCode(async () => { await module.SearchAsync(query); }));
        Assert.Equal(WebErrorCodes.InvalidQuery, await ErrorCode(async () => { await module.SearchAsync("добре", 0); }));
        Assert.Equal(WebErrorCodes.InvalidQuery, await ErrorCode(async () => { await module.SearchAsync("добре", -5); }));

        // Без явного limit береться web.maxResults; провайдер не отримує більше за ліміт.
        var ok = await module.SearchAsync("добре");
        Assert.Equal(3, ok.Results.Count);
        Assert.DoesNotContain(WebWarnings.LimitClamped, ok.Warnings);
    }

    [Fact]
    public async Task WebSearch_MockFlagCannotBeCleared_AndNullResultIsProviderUnavailable()
    {
        // Навіть якщо mock-провайдер помилково заявить RealSearch=true, модуль зобов'язаний це перекрити.
        var fakeMock = new FakeSearchProvider
        {
            IsMock = true,
            Handler = (_, _) => Task.FromResult(new WebSearchResult
            {
                IsMock = true,
                RealSearch = true,
                TotalAvailable = 1,
                Results = new[]
                {
                    new WebSearchHit
                    {
                        Title = "[MOCK] x", Url = "https://mock.nomad.invalid/x", Snippet = "s", Source = "mock"
                    }
                }
            })
        };
        var mockResult = await NewModule(Cfg(), search: fakeMock).SearchAsync("q");
        Assert.True(mockResult.IsMock);
        Assert.False(mockResult.RealSearch);
        Assert.Equal("mock", mockResult.ProviderId);
        Assert.Equal(fakeMock.DisplayName, mockResult.ProviderName);

        // Немock-провайдер, що позначив власний результат як mock, не може зняти маркування.
        var nonMockProviderWithMockResult = new FakeSearchProvider
        {
            ProviderId = "fake-real",
            IsMock = false,
            Handler = (_, _) => Task.FromResult(new WebSearchResult
            {
                IsMock = true,
                RealSearch = true,
                Results = new[]
                {
                    new WebSearchHit
                    {
                        Title = "x", Url = "https://example.com/x", Snippet = "s", Source = "fake-real"
                    }
                }
            })
        };
        var markedMock = await NewModule(Cfg(), search: nonMockProviderWithMockResult).SearchAsync("q");
        Assert.True(markedMock.IsMock);

        // Порожній результат (null) -> WEB_PROVIDER_UNAVAILABLE, а не NRE.
        var nullProvider = new FakeSearchProvider
        {
            Handler = (_, _) => Task.FromResult<WebSearchResult>(null!)
        };
        var log = new CaptureLog();
        Assert.Equal(WebErrorCodes.ProviderUnavailable,
            await ErrorCode(async () => { await NewModule(Cfg(), log, search: nullProvider).SearchAsync("q"); }));
        Assert.Contains("search_failed", log.Joined);
    }

    [Fact]
    public async Task WebSearch_TimeoutAndCancellation_AreMappedToStableCodes()
    {
        var cfg = Cfg(w => w.TimeoutSeconds = 1);
        var slow = new FakeSearchProvider
        {
            Handler = async (_, ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new WebSearchResult();
            }
        };
        var module = NewModule(cfg, log: new CaptureLog(), search: slow);

        var sw = Stopwatch.StartNew();
        Assert.Equal(WebErrorCodes.Timeout, await ErrorCode(async () => { await module.SearchAsync("повільно"); }));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"тайм-аут застосовано занадто пізно: {sw.Elapsed}");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(WebErrorCodes.Cancelled,
            await ErrorCode(async () => { await module.SearchAsync("скасовано", 1, cts.Token); }));
    }

    // ==================== 4. читання сторінки ====================

    [Fact]
    public async Task WebFetch_DefaultMock_LabelsPage_UsesClock_AndTruncatesTextToConfiguredLimit()
    {
        var module = NewModule(Cfg(), clock: () => FixedNow);

        var r = await module.FetchAsync("https://example.com/a");
        Assert.Equal("https://example.com/a", r.Url);
        Assert.Equal("https://example.com/a", r.FinalUrl);
        Assert.StartsWith("[MOCK]", r.Title);
        Assert.False(string.IsNullOrWhiteSpace(r.Text));
        Assert.Contains("демонстраційна", r.Text);
        Assert.Equal(200, r.StatusCode);
        Assert.Equal("text/plain; charset=utf-8", r.ContentType);
        Assert.Equal(FixedNow, r.FetchedAt);
        Assert.True(r.IsMock);
        Assert.False(r.RealFetch);
        Assert.False(r.Truncated);
        Assert.True(r.BytesReceived > 0);
        Assert.Contains(WebWarnings.MockProvider, r.Warnings);
        Assert.DoesNotContain(WebWarnings.TextTruncated, r.Warnings);

        // MaxTextChars=100: mock-провайдер і модуль не віддають більше за ліміт, додається text_truncated.
        var truncatedModule = NewModule(Cfg(w => w.MaxTextChars = 100), clock: () => FixedNow);
        var t = await truncatedModule.FetchAsync("https://example.com/a");
        Assert.Equal(100, t.Text.Length);
        Assert.True(t.Truncated);
        Assert.Contains(WebWarnings.TextTruncated, t.Warnings);
        Assert.Contains(WebWarnings.MockProvider, t.Warnings);
    }

    [Fact]
    public async Task WebFetch_MockFlagAndRealFetchMarking_CannotBeForgedByMockProvider()
    {
        var clock = FixedNow;
        var fakeMock = new FakePageFetcher
        {
            IsMock = true,
            Handler = (_, _, _) => Task.FromResult(new WebFetchResult
            {
                IsMock = false,
                RealFetch = true,
                StatusCode = 200,
                Text = "mock forging attempt",
                FetchedAt = clock
            })
        };
        var mockResult = await NewModule(Cfg(), clock: () => clock, fetch: fakeMock).FetchAsync("https://example.com/a");
        Assert.True(mockResult.IsMock);
        Assert.False(mockResult.RealFetch);

        // Немок-фетчер (тестова точка впровадження майбутнього транспорту) з RealFetch=true зберігає прапорець.
        var fakeReal = new FakePageFetcher
        {
            ProviderId = "test-real",
            IsMock = false,
            Handler = (_, _, _) => Task.FromResult(new WebFetchResult
            {
                IsMock = false,
                RealFetch = true,
                FinalUrl = "https://example.com/final",
                Title = "Real page",
                Text = "real text",
                StatusCode = 200,
                ContentType = "text/plain",
                FetchedAt = clock
            })
        };
        var realResult = await NewModule(Cfg(), clock: () => clock, fetch: fakeReal).FetchAsync("https://example.com/start");
        Assert.False(realResult.IsMock);
        Assert.True(realResult.RealFetch);
        Assert.Equal("https://example.com/start", realResult.Url);
        Assert.Equal("https://example.com/final", realResult.FinalUrl);
        Assert.Equal("Real page", realResult.Title);
    }

    [Fact]
    public async Task WebFetch_DisabledUnavailableNullResultAndUnsafeUrl_ThrowStableCodes()
    {
        var disabled = NewModule(Cfg(w => w.Enabled = false));
        Assert.Equal(WebErrorCodes.Disabled, await ErrorCode(async () => { await disabled.FetchAsync("https://example.com/"); }));

        var none = NewModule(Cfg(w => w.Provider = "none"));
        Assert.Equal(WebErrorCodes.ProviderUnavailable, await ErrorCode(async () => { await none.FetchAsync("https://example.com/"); }));

        // Null від провайдера -> WEB_FETCH_FAILED, а не NRE.
        var nullFetcher = new FakePageFetcher
        {
            Handler = (_, _, _) => Task.FromResult<WebFetchResult>(null!)
        };
        Assert.Equal(WebErrorCodes.FetchFailed,
            await ErrorCode(async () => { await NewModule(Cfg(), fetch: nullFetcher).FetchAsync("https://example.com/"); }));

        // Небезпечний URL відхиляється політикою ДО виклику провайдера (mock не викликається).
        var untouched = new FakePageFetcher();
        Assert.Equal(WebErrorCodes.SchemeNotAllowed,
            await ErrorCode(async () => { await NewModule(Cfg(), fetch: untouched).FetchAsync("file:///C:/Windows/win.ini"); }));

        // provider=http + allowNetwork=false: реальний доступ заблоковано політикою (WEB_NETWORK_NOT_ALLOWED)
        // до будь-якого DNS/мережевого звернення; web.status показує BLOCKED_BY_POLICY.
        var http = NewModule(Cfg(w => w.Provider = "http"), resolver: new FakeDnsResolver());
        Assert.Equal(WebErrorCodes.NetworkNotAllowed,
            await ErrorCode(async () => { await http.FetchAsync("https://93.184.216.34/"); }));

        // Нереальний (нестандартний) порт відхиляється політикою URL навіть для mock-провайдера.
        Assert.Equal(WebErrorCodes.PortNotAllowed,
            await ErrorCode(async () => { await NewModule(Cfg(), fetch: untouched).FetchAsync("http://example.com:8080/"); }));
        Assert.Equal(WebErrorCodes.PortNotAllowed,
            await ErrorCode(async () => { await NewModule(Cfg(), fetch: untouched).FetchAsync("https://example.com:8443/"); }));
        Assert.Equal(WebErrorCodes.PortNotAllowed,
            await ErrorCode(async () => { await NewModule(Cfg(), fetch: untouched).FetchAsync("http://example.com:443/"); }));
    }

    [Fact]
    public async Task WebFetch_TimeoutAndCancellation_AreMappedToStableCodes()
    {
        var cfg = Cfg(w => w.TimeoutSeconds = 1);
        var slow = new FakePageFetcher
        {
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new WebFetchResult();
            }
        };
        var module = NewModule(cfg, log: new CaptureLog(), fetch: slow);

        var sw = Stopwatch.StartNew();
        Assert.Equal(WebErrorCodes.Timeout, await ErrorCode(async () => { await module.FetchAsync("https://93.184.216.34/"); }));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"тайм-аут застосовано занадто пізно: {sw.Elapsed}");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(WebErrorCodes.Cancelled,
            await ErrorCode(async () => { await module.FetchAsync("https://93.184.216.34/", cts.Token); }));
    }

    // ==================== 5. політика безпеки URL ====================

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("https://example.com/path?q=1")]
    [InlineData("http://8.8.8.8/")]
    [InlineData("http://[2606:4700:4700::1111]/")]
    public void UrlGuard_AllowsPublicHttpAndHttps(string url)
    {
        var uri = WebUrlGuard.ParseAndCheckStatic(url);
        Assert.NotNull(uri);
        Assert.True(uri.Scheme is "http" or "https");
    }

    [Theory]
    [InlineData("ftp://example.com/")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,hello")]
    public void UrlGuard_RejectsNonHttpSchemes(string url)
    {
        Assert.Equal(WebErrorCodes.SchemeNotAllowed, ErrorCodeSync(() => { _ = WebUrlGuard.ParseAndCheckStatic(url); }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://exa mple.com/")]
    [InlineData("http://example.com\\path")]
    [InlineData("http://example.com/a\nb")]
    [InlineData("http://ex%61mple.com/")]
    [InlineData("http://user:pass@example.com/")]
    [InlineData("http://example..com/")]
    [InlineData("http://")]
    [InlineData("http://./")]
    [InlineData("http:///path")]
    public void UrlGuard_RejectsMalformedOrAmbiguousUrls(string url)
    {
        Assert.Equal(WebErrorCodes.InvalidUrl, ErrorCodeSync(() => { _ = WebUrlGuard.ParseAndCheckStatic(url); }));
    }

    [Theory]
    [InlineData("http://localhost/")]
    [InlineData("http://LOCALHOST/")]
    [InlineData("http://localhost./")]
    [InlineData("http://foo.localhost/")]
    [InlineData("http://printer.local/")]
    [InlineData("http://svc.internal/")]
    [InlineData("http://metadata.google.internal/")]
    [InlineData("http://router.home.arpa/")]
    [InlineData("http://[::1%25eth0]/")]
    public void UrlGuard_RejectsLocalAndInternalHosts(string url)
    {
        Assert.Equal(WebErrorCodes.HostBlocked, ErrorCodeSync(() => { _ = WebUrlGuard.ParseAndCheckStatic(url); }));
    }

    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://10.0.0.1/")]
    [InlineData("http://172.16.0.1/")]
    [InlineData("http://192.168.1.1/")]
    [InlineData("http://169.254.169.254/")]
    [InlineData("http://100.64.0.1/")]
    [InlineData("http://0.0.0.0/")]
    [InlineData("http://198.18.0.1/")]
    [InlineData("http://224.0.0.1/")]
    [InlineData("http://255.255.255.255/")]
    public void UrlGuard_RejectsLoopbackPrivateAndReservedIPv4(string url)
    {
        Assert.Equal(WebErrorCodes.AddressBlocked, ErrorCodeSync(() => { _ = WebUrlGuard.ParseAndCheckStatic(url); }));
    }

    [Theory]
    [InlineData("http://[::1]/")]
    [InlineData("http://[::]/")]
    [InlineData("http://[fc00::1]/")]
    [InlineData("http://[fe80::1]/")]
    [InlineData("http://[ff02::1]/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://[64:ff9b::a00:1]/")]
    [InlineData("http://[2002:7f00:1::]/")]
    [InlineData("http://[fec0::1]/")]
    [InlineData("http://[100::1]/")]
    public void UrlGuard_RejectsLoopbackPrivateAndReservedIPv6(string url)
    {
        Assert.Equal(WebErrorCodes.AddressBlocked, ErrorCodeSync(() => { _ = WebUrlGuard.ParseAndCheckStatic(url); }));
    }

    [Theory]
    [InlineData("http://2130706433/")]
    [InlineData("http://0x7f000001/")]
    [InlineData("http://0177.0.0.1/")]
    [InlineData("http://127.1/")]
    [InlineData("http://0x7f.0.0.1/")]
    public void UrlGuard_RejectsAlternativeNumericIpNotation(string url)
    {
        Assert.Equal(WebErrorCodes.HostBlocked, ErrorCodeSync(() => { _ = WebUrlGuard.ParseAndCheckStatic(url); }));
    }

    [Fact]
    public void UrlGuard_RejectsOverlongUrl_AndExposesBlockedRanges()
    {
        var longUrl = "https://example.com/" + new string('a', WebUrlGuard.MaxUrlLength);
        Assert.Equal(WebErrorCodes.InvalidUrl, ErrorCodeSync(() => { _ = WebUrlGuard.ParseAndCheckStatic(longUrl); }));

        Assert.Equal(27, WebUrlGuard.BlockedAddressRanges.Length);
        Assert.Contains("127.0.0.0/8", WebUrlGuard.BlockedAddressRanges);
        Assert.Contains("169.254.0.0/16", WebUrlGuard.BlockedAddressRanges);
        Assert.Contains("::1/128", WebUrlGuard.BlockedAddressRanges);
        Assert.Contains("fc00::/7", WebUrlGuard.BlockedAddressRanges);
        Assert.Contains("64:ff9b::/96", WebUrlGuard.BlockedAddressRanges);
    }

    [Theory]
    [InlineData("8.8.8.8", false)]
    [InlineData("1.1.1.1", false)]
    [InlineData("93.184.216.34", false)]
    [InlineData("2606:4700:4700::1111", false)]
    [InlineData("2001:4860:4860::8888", false)]
    [InlineData("0.0.0.0", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("192.0.0.1", true)]
    [InlineData("192.168.1.1", true)]
    [InlineData("198.18.0.1", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("255.255.255.255", true)]
    [InlineData("::", true)]
    [InlineData("::1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fec0::1", true)]
    [InlineData("ff02::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("64:ff9b::a00:1", true)]
    [InlineData("2002:7f00:1::", true)]
    [InlineData("100::1", true)]
    public void IsBlockedAddress_ClassifiesPublicAndNonPublicAddresses(string ip, bool blocked)
    {
        Assert.Equal(blocked, WebUrlGuard.IsBlockedAddress(IPAddress.Parse(ip)));
    }

    // ==================== 6. DNS і межа майбутнього транспорту ====================

    [Fact]
    public async Task UrlGuard_ValidateAsync_ChecksEveryResolvedAddress_AndMapsDnsFailures()
    {
        const string url = "https://example.com/path";

        // Публічна адреса -> OK; резолвер викликано.
        var publicResolver = new FakeDnsResolver(IPAddress.Parse("93.184.216.34"));
        var allowed = await WebUrlGuard.ValidateAsync(url, publicResolver);
        Assert.Equal(url, allowed.AbsoluteUri);
        Assert.Equal(1, publicResolver.Calls);
        Assert.Equal("example.com", publicResolver.LastHost);

        // Якщо серед кількох адрес є приватна/loopback -> усе відхиляється.
        var mixedResolver = new FakeDnsResolver((_, _) => Task.FromResult<IReadOnlyList<IPAddress>>(new[]
        {
            IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.5")
        }));
        Assert.Equal(WebErrorCodes.AddressBlocked,
            await ErrorCode(async () => { await WebUrlGuard.ValidateAsync(url, mixedResolver); }));

        // Порожній результат DNS -> WEB_DNS_RESOLUTION_FAILED.
        var emptyResolver = new FakeDnsResolver((_, _) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(Array.Empty<IPAddress>()));
        Assert.Equal(WebErrorCodes.DnsResolutionFailed,
            await ErrorCode(async () => { await WebUrlGuard.ValidateAsync(url, emptyResolver); }));

        // Виняток резолвера -> WEB_DNS_RESOLUTION_FAILED (не InternalError).
        var throwingResolver = new FakeDnsResolver((_, _) => throw new InvalidOperationException("DNS недоступний"));
        Assert.Equal(WebErrorCodes.DnsResolutionFailed,
            await ErrorCode(async () => { await WebUrlGuard.ValidateAsync(url, throwingResolver); }));

        // Відсутній резолвер для імені хоста -> WEB_DNS_RESOLUTION_FAILED; для IP-літерала DNS не потрібен.
        Assert.Equal(WebErrorCodes.DnsResolutionFailed,
            await ErrorCode(async () => { await WebUrlGuard.ValidateAsync(url, null!); }));
        var literal = await WebUrlGuard.ValidateAsync("https://93.184.216.34/", null!);
        Assert.Equal("https://93.184.216.34/", literal.AbsoluteUri);
    }

    [Fact]
    public async Task GuardedWebFetcher_WithoutTransport_IsUnavailable_AndReportsNotImplemented()
    {
        var fetcher = new GuardedWebFetcher(null, new FakeDnsResolver());
        Assert.Equal(WebProviders.Http, fetcher.ProviderId);
        Assert.False(fetcher.IsMock);
        Assert.False(fetcher.IsAvailable);

        Assert.Equal(WebErrorCodes.TransportNotImplemented,
            await ErrorCode(async () => { await fetcher.FetchAsync(new Uri("https://example.com/"), Options(), default); }));
    }

    [Fact]
    public async Task GuardedWebFetcher_RedirectToLoopback_IsBlockedBeforeSecondTransportCall()
    {
        var transport = new FakeTransport(Redirect("http://127.0.0.1/secret"));
        var fetcher = new GuardedWebFetcher(transport, new FakeDnsResolver());

        var code = await ErrorCode(async () =>
        {
            await fetcher.FetchAsync(new Uri("https://example.com/start"), Options(), default);
        });

        Assert.Equal(WebErrorCodes.AddressBlocked, code);
        var sent = Assert.Single(transport.Requests);
        Assert.Equal("https://example.com/start", sent.Url.AbsoluteUri);
        Assert.Equal("GET", sent.Method);
        Assert.Equal("NOMAD-Test/1.0", sent.Headers["User-Agent"]);
        Assert.Equal(4096, sent.MaxResponseBytes);
    }

    [Fact]
    public async Task GuardedWebFetcher_RedirectToHostResolvingPrivate_IsBlocked()
    {
        var resolver = new FakeDnsResolver((host, _) => Task.FromResult<IReadOnlyList<IPAddress>>(new[]
        {
            IPAddress.Parse(string.Equals(host, "private.example", StringComparison.OrdinalIgnoreCase)
                ? "10.0.0.5"
                : "93.184.216.34")
        }));
        var transport = new FakeTransport(Redirect("https://private.example/secret"));
        var fetcher = new GuardedWebFetcher(transport, resolver);

        var code = await ErrorCode(async () =>
        {
            await fetcher.FetchAsync(new Uri("https://example.com/start"), Options(), default);
        });

        Assert.Equal(WebErrorCodes.AddressBlocked, code);
        Assert.Single(transport.Requests);
        Assert.True(resolver.Calls >= 2);
        Assert.Equal("private.example", resolver.LastHost);
    }

    [Fact]
    public async Task GuardedWebFetcher_EnforcesRedirectLimit_AndRejectsMalformedRedirects()
    {
        // Ліміт 2 перенаправлення: три відповіді 302 -> WEB_TOO_MANY_REDIRECTS, транспорт викликано 3 рази.
        var chainTransport = new FakeTransport(Redirect("/next"), Redirect("/next"), Redirect("/next"), Html("<p>never</p>"));
        var chainFetcher = new GuardedWebFetcher(chainTransport, new FakeDnsResolver());
        var tooMany = await ErrorCode(async () =>
        {
            await chainFetcher.FetchAsync(new Uri("https://example.com/0"), Options() with { MaxRedirects = 2 }, default);
        });
        Assert.Equal(WebErrorCodes.TooManyRedirects, tooMany);
        Assert.Equal(3, chainTransport.Requests.Count);

        // 302 без Location -> WEB_FETCH_FAILED.
        var missingLocationTransport = new FakeTransport(Redirect(null));
        var missingFetcher = new GuardedWebFetcher(missingLocationTransport, new FakeDnsResolver());
        Assert.Equal(WebErrorCodes.FetchFailed, await ErrorCode(async () =>
        {
            await missingFetcher.FetchAsync(new Uri("https://example.com/start"), Options(), default);
        }));
        Assert.Single(missingLocationTransport.Requests);
    }

    [Fact]
    public async Task GuardedWebFetcher_RejectsSchemeChangeOnRedirect()
    {
        foreach (var location in new[] { "file:///C:/Windows/win.ini", "javascript:alert(1)" })
        {
            var transport = new FakeTransport(Redirect(location));
            var fetcher = new GuardedWebFetcher(transport, new FakeDnsResolver());
            var code = await ErrorCode(async () =>
            {
                await fetcher.FetchAsync(new Uri("https://example.com/start"), Options(), default);
            });
            Assert.Equal(WebErrorCodes.SchemeNotAllowed, code);
            Assert.Single(transport.Requests);
        }
    }

    [Fact]
    public async Task GuardedWebFetcher_RejectsHttpErrors_OversizeBodies_TruncatedFlag_AndNullResponse()
    {
        async Task<string> FetchWith(FakeTransport transport, WebFetchOptions? options = null)
        {
            var fetcher = new GuardedWebFetcher(transport, new FakeDnsResolver());
            return await ErrorCode(async () =>
            {
                await fetcher.FetchAsync(new Uri("https://93.184.216.34/page"), options ?? Options(), default);
            });
        }

        var notFound = new FakeTransport(new WebTransportResponse { StatusCode = 404 });
        Assert.Equal(WebErrorCodes.FetchFailed, await FetchWith(notFound));

        var truncated = new FakeTransport(new WebTransportResponse
        {
            StatusCode = 200,
            ContentType = "text/plain",
            Body = Encoding.UTF8.GetBytes("x"),
            Truncated = true
        });
        Assert.Equal(WebErrorCodes.ResponseTooLarge, await FetchWith(truncated));

        var oversize = new FakeTransport(new WebTransportResponse
        {
            StatusCode = 200,
            ContentType = "text/plain",
            Body = Encoding.UTF8.GetBytes("0123456789")
        });
        Assert.Equal(WebErrorCodes.ResponseTooLarge, await FetchWith(oversize, Options() with { MaxResponseBytes = 5 }));

        var nullResponse = new FakeTransport((WebTransportResponse)null!);
        Assert.Equal(WebErrorCodes.FetchFailed, await FetchWith(nullResponse));
    }

    [Fact]
    public async Task GuardedWebFetcher_Success_FollowsRelativeRedirect_ExtractsHtml_AndUsesInjectedClock()
    {
        const string html = """
        <html><head><title>Hello &amp; World</title>
        <style>.secret { color: red; }</style>
        <script>alert('xss')</script></head>
        <body><!-- hidden comment --><h1>Heading</h1><p>First paragraph.</p>
        <p>Second &lt;b&gt;para&lt;/b&gt;.</p></body></html>
        """;
        var transport = new FakeTransport(Redirect("/final"), Html(html));
        var fetcher = new GuardedWebFetcher(transport, new FakeDnsResolver(), () => FixedNow);

        var result = await fetcher.FetchAsync(new Uri("https://example.com/start"), Options(), default);

        Assert.Equal("https://example.com/start", result.Url);
        Assert.Equal("https://example.com/final", result.FinalUrl);
        Assert.Equal("Hello & World", result.Title);
        Assert.Contains("Heading", result.Text);
        Assert.Contains("First paragraph.", result.Text);
        Assert.Contains("Second <b>para</b>.", result.Text);
        Assert.DoesNotContain("alert", result.Text);
        Assert.DoesNotContain("color: red", result.Text);
        Assert.DoesNotContain("hidden comment", result.Text);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("text/html; charset=utf-8", result.ContentType);
        Assert.Equal(FixedNow, result.FetchedAt);
        Assert.False(result.IsMock);
        Assert.True(result.RealFetch);
        Assert.False(result.Truncated);
        Assert.Equal(Encoding.UTF8.GetByteCount(html), result.BytesReceived);
        Assert.Empty(result.Warnings);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal("https://example.com/start", transport.Requests[0].Url.AbsoluteUri);
        Assert.Equal("https://example.com/final", transport.Requests[1].Url.AbsoluteUri);
        Assert.Equal("NOMAD-Test/1.0", transport.Requests[0].Headers["User-Agent"]);
        Assert.Equal(4096, transport.Requests[0].MaxResponseBytes);
    }

    [Fact]
    public async Task GuardedWebFetcher_TruncatesExtractedText_ToMaxTextChars()
    {
        var transport = new FakeTransport(Html("<html><body><p>0123456789abcdef</p></body></html>"));
        var fetcher = new GuardedWebFetcher(transport, new FakeDnsResolver(), () => FixedNow);

        var result = await fetcher.FetchAsync(new Uri("https://93.184.216.34/page"), Options() with { MaxTextChars = 10 }, default);

        Assert.Equal("0123456789", result.Text);
        Assert.True(result.Truncated);
        Assert.False(result.IsMock);
        Assert.True(result.RealFetch);
    }

    [Fact]
    public void TextExtractor_ExtractsTitle_StripsActiveContent_AndKeepsPlainText()
    {
        const string html = "<html><head><title> Заголовок &amp; тест </title><style>p{color:red}</style>" +
                            "<script>steal()</script></head><body><!-- c --><p>Привіт <b>світ</b></p></body></html>";

        var (title, text) = WebTextExtractor.Extract(html, "text/html; charset=utf-8");
        Assert.Equal("Заголовок & тест", title);
        Assert.Contains("Привіт світ", text);
        Assert.DoesNotContain("steal", text);
        Assert.DoesNotContain("color:red", text);
        Assert.DoesNotContain("<!--", text);
        Assert.DoesNotContain("<p>", text);

        var (plainTitle, plainText) = WebTextExtractor.Extract("Просто текст", "text/plain");
        Assert.Equal("", plainTitle);
        Assert.Equal("Просто текст", plainText);
    }

    // ==================== 7. інтеграція з Tool Broker ====================

    [Fact]
    public void Broker_BuiltInWebTools_AreRegistered_AsRiskAWebCategory_WithNoPermission()
    {
        using var ws = new TestWorkspace("web-broker-builtins");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;

        Assert.NotNull(broker.Web);
        Assert.Equal(37, broker.Registry.Count);
        var ids = broker.Registry.RegisteredIds;
        foreach (var id in new[] { "web.status", "web.search", "web.fetch" })
        {
            Assert.Contains(id, ids);
            var d = broker.Registry.Get(id)!.Descriptor;
            Assert.Equal(ToolRiskLevels.A, d.RiskLevel);
            Assert.Equal(ToolCategories.Web, d.Category);
            Assert.Equal(PermissionScopes.None, d.Permission);
            Assert.False(d.RequiresApproval);
        }
    }

    [Fact]
    public async Task Broker_WebTools_ReturnExplicitMockLabelledData_AndRejectUnsafeInput()
    {
        using var ws = new TestWorkspace("web-broker-tools");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;

        // web.status: каркас, mock, без реального пошуку/транспорту.
        var status = await FsTest.RunApprovedAsync(broker, "web.status");
        Assert.True(status.Success, status.Message);
        Assert.Equal(ToolExecutionStatuses.Succeeded, status.Status);
        Assert.Equal(ToolRiskLevels.A, status.RiskLevel);
        Assert.True(FsTest.Bool(status.Data, "isMock"));
        Assert.Equal("mock", FsTest.Str(status.Data, "providerId"));
        Assert.Equal("READY", FsTest.Str(status.Data, "state"));
        Assert.False(FsTest.Bool(status.Data, "realSearchAvailable"));
        Assert.False(FsTest.Bool(status.Data, "realTransportImplemented"));
        Assert.Equal(WebTransportStates.NotSelected, FsTest.Str(status.Data, "transportStatus"));
        Assert.False(FsTest.Bool(status.Data, "transportAvailable"));
        Assert.False(FsTest.Bool(status.Data, "networkAllowed"));
        var safety = status.Data!["safety"]!;
        Assert.Contains("http", safety["allowedSchemes"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Contains("https", safety["allowedSchemes"]!.AsArray().Select(n => n!.GetValue<string>()));

        // web.search: явно позначений mock, ліміт/обрізання, джерело "mock".
        var search = await FsTest.RunApprovedAsync(broker, "web.search",
            FsTest.Obj(("query", "NOMAD веб"), ("limit", 3)));
        Assert.True(search.Success, search.Message);
        Assert.True(FsTest.Bool(search.Data, "isMock"));
        Assert.False(FsTest.Bool(search.Data, "realSearch"));
        Assert.Equal("mock", FsTest.Str(search.Data, "providerId"));
        Assert.Equal(3, FsTest.Int(search.Data, "count"));
        Assert.Equal(10, FsTest.Int(search.Data, "totalAvailable"));
        Assert.True(FsTest.Bool(search.Data, "truncated"));
        var results = search.Data!["results"]!.AsArray();
        Assert.Equal(3, results.Count);
        Assert.All(results, n =>
        {
            var title = n!["title"]!.GetValue<string>();
            Assert.StartsWith("[MOCK]", title);
            Assert.Equal("mock", n["source"]!.GetValue<string>());
            Assert.StartsWith("https://mock.nomad.invalid/search/", n["url"]!.GetValue<string>());
            Assert.False(string.IsNullOrWhiteSpace(n["snippet"]!.GetValue<string>()));
        });
        Assert.Contains(WebWarnings.MockProvider, search.Data!["warnings"]!.AsArray().Select(n => n!.GetValue<string>()));

        // web.fetch: явно позначена демонстраційна сторінка; час отримання присутній.
        var fetch = await FsTest.RunApprovedAsync(broker, "web.fetch",
            FsTest.Obj(("url", "https://example.com/a")));
        Assert.True(fetch.Success, fetch.Message);
        Assert.True(FsTest.Bool(fetch.Data, "isMock"));
        Assert.False(FsTest.Bool(fetch.Data, "realFetch"));
        Assert.Equal(200, FsTest.Int(fetch.Data, "statusCode"));
        Assert.Equal("https://example.com/a", FsTest.Str(fetch.Data, "url"));
        Assert.Equal("https://example.com/a", FsTest.Str(fetch.Data, "finalUrl"));
        Assert.StartsWith("[MOCK]", FsTest.Str(fetch.Data, "title"));
        Assert.False(string.IsNullOrWhiteSpace(FsTest.Str(fetch.Data, "text")));
        Assert.False(string.IsNullOrWhiteSpace(FsTest.Str(fetch.Data, "fetchedAt")));
        Assert.Contains(WebWarnings.MockProvider, fetch.Data!["warnings"]!.AsArray().Select(n => n!.GetValue<string>()));

        // Небезпечні URL відхиляються до провайдера з стабільними кодами.
        var blocked = await FsTest.RunApprovedAsync(broker, "web.fetch", FsTest.Obj(("url", "http://127.0.0.1/")));
        Assert.False(blocked.Success);
        Assert.Equal(ToolExecutionStatuses.Failed, blocked.Status);
        Assert.Equal(WebErrorCodes.AddressBlocked, blocked.ErrorCode);

        var scheme = await FsTest.RunApprovedAsync(broker, "web.fetch", FsTest.Obj(("url", "file:///C:/Windows/win.ini")));
        Assert.False(scheme.Success);
        Assert.Equal(WebErrorCodes.SchemeNotAllowed, scheme.ErrorCode);

        var host = await FsTest.RunApprovedAsync(broker, "web.fetch", FsTest.Obj(("url", "https://localhost/")));
        Assert.False(host.Success);
        Assert.Equal(WebErrorCodes.HostBlocked, host.ErrorCode);

        var alt = await FsTest.RunApprovedAsync(broker, "web.fetch", FsTest.Obj(("url", "http://2130706433/")));
        Assert.False(alt.Success);
        Assert.Equal(WebErrorCodes.HostBlocked, alt.ErrorCode);

        // Валідація параметрів: порожній запит і відсутній URL.
        var badQuery = await FsTest.RunApprovedAsync(broker, "web.search", FsTest.Obj(("query", "   ")));
        Assert.False(badQuery.Success);
        Assert.Equal(WebErrorCodes.InvalidQuery, badQuery.ErrorCode);

        var missingUrl = await FsTest.RunApprovedAsync(broker, "web.fetch", new JsonObject());
        Assert.False(missingUrl.Success);
        Assert.Equal(ToolErrorCodes.InvalidParameters, missingUrl.ErrorCode);
    }

    [Fact]
    public async Task WebTools_WithoutWebContext_ReturnToolUnavailable()
    {
        using var ws = new TestWorkspace("web-no-context");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var context = new ToolExecutionContext
        {
            Paths = app.Paths,
            Config = app.Config,
            Log = app.Logger,
            Database = app.Database,
            Registry = broker.Registry,
            Web = null
        };

        var status = await new WebStatusTool().ExecuteAsync(
            new ToolRequest { ToolId = "web.status", Parameters = new JsonObject() }, context, default);
        Assert.False(status.Success);
        Assert.Equal(ToolErrorCodes.ToolUnavailable, status.ErrorCode);

        var search = await new WebSearchTool().ExecuteAsync(
            new ToolRequest { ToolId = "web.search", Parameters = new JsonObject { ["query"] = "x" } }, context, default);
        Assert.False(search.Success);
        Assert.Equal(ToolErrorCodes.ToolUnavailable, search.ErrorCode);

        var fetch = await new WebFetchTool().ExecuteAsync(
            new ToolRequest { ToolId = "web.fetch", Parameters = new JsonObject { ["url"] = "https://example.com/" } }, context, default);
        Assert.False(fetch.Success);
        Assert.Equal(ToolErrorCodes.ToolUnavailable, fetch.ErrorCode);
    }

    [Fact]
    public async Task WebTools_DisabledByConfig_ReturnWebDisabled_AndStatusShowsDisabled()
    {
        using var ws = new TestWorkspace("web-disabled");
        using var app = FsTest.NewApp(ws, """{ "web": { "enabled": false } }""");
        var broker = app.ToolBroker!;

        var status = await FsTest.RunApprovedAsync(broker, "web.status");
        Assert.True(status.Success, status.Message);
        Assert.Equal("DISABLED", FsTest.Str(status.Data, "state"));
        Assert.False(FsTest.Bool(status.Data, "enabled"));
        Assert.Contains(WebWarnings.WebDisabled, status.Data!["warnings"]!.AsArray().Select(n => n!.GetValue<string>()));

        var search = await FsTest.RunApprovedAsync(broker, "web.search", FsTest.Obj(("query", "x")));
        Assert.False(search.Success);
        Assert.Equal(WebErrorCodes.Disabled, search.ErrorCode);

        var fetch = await FsTest.RunApprovedAsync(broker, "web.fetch", FsTest.Obj(("url", "https://example.com/")));
        Assert.False(fetch.Success);
        Assert.Equal(WebErrorCodes.Disabled, fetch.ErrorCode);
    }

    [Fact]
    public async Task WebNetworkCapability_IsDeniedByPolicy_WhileLocalMockWebToolsRemainAllowed()
    {
        var policy = new ToolPermissionPolicy(new NomadConfig());

        var localDescriptor = new ToolDescriptor
        {
            ToolId = "web.status",
            Name = "Web status",
            Description = "Локальний статус",
            Category = ToolCategories.Web,
            Capabilities = new[] { ToolCapabilities.WebStatus },
            RiskLevel = ToolRiskLevels.A,
            Permission = PermissionScopes.None,
            TimeoutMs = 2000
        };
        var localDecision = policy.Evaluate(localDescriptor, new ToolRequest { ToolId = "web.status" });
        Assert.True(localDecision.Allowed);
        Assert.Equal(ToolPermissionDecisions.Allow, localDecision.Decision);

        foreach (var capability in new[] { ToolCapabilities.WebNetwork, "web.network.read" })
        {
            var networkDescriptor = new ToolDescriptor
            {
                ToolId = "test.web.network",
                Name = "Web network",
                Description = "Майбутній мережевий доступ",
                Category = ToolCategories.Web,
                Capabilities = new[] { capability },
                RiskLevel = ToolRiskLevels.A,
                Permission = PermissionScopes.None,
                TimeoutMs = 2000
            };
            var decision = policy.Evaluate(networkDescriptor, new ToolRequest { ToolId = networkDescriptor.ToolId });
            Assert.False(decision.Allowed);
            Assert.Equal(ToolPermissionDecisions.Deny, decision.Decision);
            Assert.Equal(PermissionScopes.SeparatePermission, decision.RequiredPermission);
            Assert.Equal(ToolErrorCodes.PermissionDenied, decision.ReasonCode);
        }

        // Інтеграційно: зареєстрований інструмент із web.network не виконується (обробник не викликається).
        using var ws = new TestWorkspace("web-network-tool");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var fake = new FakeTool();
        broker.Registry.Register(fake);

        var result = await broker.ExecuteAsync(FsTest.Input("test.web.network"));
        Assert.Equal(ToolExecutionStatuses.Denied, result.Status);
        Assert.False(result.Success);
        Assert.Equal(ToolErrorCodes.PermissionDenied, result.ErrorCode);
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task WebEvents_AreLoggedToRootJournalAndSystemEvents_WithoutQueryTextOrTokens()
    {
        using var ws = new TestWorkspace("web-logging");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;

        var search = await FsTest.RunApprovedAsync(broker, "web.search",
            FsTest.Obj(("query", "secret-query-123"), ("limit", 2)));
        Assert.True(search.Success, search.Message);

        var fetch = await FsTest.RunApprovedAsync(broker, "web.fetch",
            FsTest.Obj(("url", "https://example.com/path?token=supersecret")));
        Assert.True(fetch.Success, fetch.Message);

        var blocked = await FsTest.RunApprovedAsync(broker, "web.fetch",
            FsTest.Obj(("url", "http://127.0.0.1/private?token=supersecret")));
        Assert.False(blocked.Success);
        Assert.Equal(WebErrorCodes.AddressBlocked, blocked.ErrorCode);

        app.Logger.Flush();

        // Кореневий журнал (data/logs/nomad-*.log у тимчасовому корені).
        var logFiles = Directory.GetFiles(app.Paths.LogsDir, "nomad-*.log");
        Assert.NotEmpty(logFiles);
        var logText = string.Join("\n", logFiles.Select(ReadShared));
        Assert.Contains("[web]", logText);
        foreach (var ev in new[] { "search_start", "search_done", "fetch_start", "fetch_done", "fetch_blocked" })
            Assert.Contains("event=" + ev, logText);
        Assert.DoesNotContain("secret-query-123", logText);
        Assert.DoesNotContain("supersecret", logText);
        Assert.DoesNotContain("token=", logText);

        // Системні події SQLite: kind='web', source='web', з meta event=...; без секретів/запиту.
        var rows = new List<(string Kind, string Source, string Message, string Meta)>();
        using (var cn = app.Database.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT kind, source, message, meta FROM system_events WHERE kind = 'web' ORDER BY id;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? "" : reader.GetString(3)));
        }

        Assert.True(rows.Count >= 5, $"Очікувалося >= 5 подій web, отримано {rows.Count}.");
        Assert.All(rows, r =>
        {
            Assert.Equal("web", r.Kind);
            Assert.Equal("web", r.Source);
        });
        var events = rows.Select(r =>
            JsonDocument.Parse(r.Meta).RootElement.GetProperty("event").GetString() ?? "").ToList();
        foreach (var ev in new[] { "search_start", "search_done", "fetch_start", "fetch_done", "fetch_blocked" })
            Assert.Contains(ev, events);
        var dbText = string.Join("\n", rows.Select(r => r.Message + " " + r.Meta));
        Assert.DoesNotContain("secret-query-123", dbText);
        Assert.DoesNotContain("supersecret", dbText);
        Assert.DoesNotContain("token=", dbText);
        Assert.Contains("example.com", dbText);
        Assert.DoesNotContain("/path", dbText);
    }

    // ==================== 8. CLI та API ====================

    private sealed class ApiHost : IAsyncDisposable
    {
        public TestWorkspace Ws { get; }
        public NomadApplication App { get; }
        public NomadApiHost Api { get; }
        public HttpClient Http { get; }

        private ApiHost(TestWorkspace ws, NomadApplication app, NomadApiHost api)
        {
            Ws = ws;
            App = app;
            Api = api;
            Http = new HttpClient { BaseAddress = new Uri(api.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(30) };
            Http.DefaultRequestHeaders.Add("X-Nomad-Token", app.Config.Api.AuthToken);
        }

        public static async Task<ApiHost> StartAsync(string label)
        {
            var ws = new TestWorkspace(label);
            ws.WriteBaseConfig(port: TestWorkspace.FreePort());
            ws.CopyWebUi();
            var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
            var api = await NomadApiHost.StartAsync(app);
            return new ApiHost(ws, app, api);
        }

        public async Task<JsonDocument> PostOkAsync(string path, object body)
        {
            using var response = await Http.PostAsync(path,
                new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"POST {path} -> {(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text);
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Api.DisposeAsync();
            App.Dispose();
            Ws.Dispose();
        }
    }

    [Fact]
    public async Task ApiAndCli_WebTools_EndToEnd_MockLabels_AndMappedErrors()
    {
        await using var h = await ApiHost.StartAsync("web-api");

        // API: web.status -> явний mock-каркас без реального пошуку/транспорту.
        using (var status = await h.PostOkAsync("/api/tools/web.status/execute", new { parameters = new { } }))
        {
            var r = status.RootElement;
            Assert.Equal("web.status", r.GetProperty("toolId").GetString());
            Assert.Equal(ToolExecutionStatuses.Succeeded, r.GetProperty("status").GetString());
            Assert.True(r.GetProperty("success").GetBoolean());
            Assert.Equal(ToolRequestSources.Api, r.GetProperty("source").GetString());
            var data = r.GetProperty("data");
            Assert.True(data.GetProperty("isMock").GetBoolean());
            Assert.False(data.GetProperty("realSearchAvailable").GetBoolean());
            Assert.False(data.GetProperty("realTransportImplemented").GetBoolean());
            Assert.Equal(WebTransportStates.NotSelected, data.GetProperty("transportStatus").GetString());
            Assert.False(data.GetProperty("transportAvailable").GetBoolean());
            Assert.False(data.GetProperty("networkAllowed").GetBoolean());
            var schemes = data.GetProperty("safety").GetProperty("allowedSchemes").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains("http", schemes);
            Assert.Contains("https", schemes);
        }

        // API: web.search -> 3 явно позначені mock-результати.
        using (var search = await h.PostOkAsync("/api/tools/web.search/execute",
                   new { parameters = new { query = "NOMAD api", limit = 3 } }))
        {
            var r = search.RootElement;
            Assert.True(r.GetProperty("success").GetBoolean());
            var data = r.GetProperty("data");
            Assert.True(data.GetProperty("isMock").GetBoolean());
            Assert.False(data.GetProperty("realSearch").GetBoolean());
            Assert.Equal(3, data.GetProperty("count").GetInt32());
            var results = data.GetProperty("results").EnumerateArray().ToList();
            Assert.Equal(3, results.Count);
            Assert.All(results, item =>
            {
                Assert.StartsWith("[MOCK]", item.GetProperty("title").GetString());
                Assert.Equal("mock", item.GetProperty("source").GetString());
            });
        }

        // API: web.fetch -> mock-сторінка; небезпечний URL -> WEB_ADDRESS_BLOCKED; відсутній URL -> INVALID_PARAMETERS.
        using (var fetch = await h.PostOkAsync("/api/tools/web.fetch/execute",
                   new { parameters = new { url = "https://example.com/a" } }))
        {
            var r = fetch.RootElement;
            Assert.True(r.GetProperty("success").GetBoolean());
            var data = r.GetProperty("data");
            Assert.True(data.GetProperty("isMock").GetBoolean());
            Assert.False(data.GetProperty("realFetch").GetBoolean());
            Assert.Equal(200, data.GetProperty("statusCode").GetInt32());
            Assert.StartsWith("[MOCK]", data.GetProperty("title").GetString());
            Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("fetchedAt").GetString()));
        }
        using (var blocked = await h.PostOkAsync("/api/tools/web.fetch/execute",
                   new { parameters = new { url = "http://127.0.0.1/" } }))
        {
            var r = blocked.RootElement;
            Assert.False(r.GetProperty("success").GetBoolean());
            Assert.Equal(ToolExecutionStatuses.Failed, r.GetProperty("status").GetString());
            Assert.Equal(WebErrorCodes.AddressBlocked, r.GetProperty("errorCode").GetString());
        }
        using (var missing = await h.PostOkAsync("/api/tools/web.fetch/execute", new { parameters = new { } }))
        {
            var r = missing.RootElement;
            Assert.False(r.GetProperty("success").GetBoolean());
            Assert.Equal(ToolErrorCodes.InvalidParameters, r.GetProperty("errorCode").GetString());
        }

        // CLI: /tools list містить web.* (35 інструментів).
        using (var list = await h.PostOkAsync("/api/messages", new { text = "/tools list", language = "uk" }))
        {
            var c = list.RootElement.GetProperty("command");
            Assert.Equal("tools_list", c.GetProperty("action").GetString());
            Assert.Equal(37, c.GetProperty("tools").GetArrayLength());
            var ids = c.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("toolId").GetString()).ToList();
            Assert.Contains("web.status", ids);
            Assert.Contains("web.search", ids);
            Assert.Contains("web.fetch", ids);
        }

        // CLI: /tools run web.status -> успіх, isMock=true.
        using (var runStatus = await h.PostOkAsync("/api/messages", new { text = "/tools run web.status", language = "uk" }))
        {
            var c = runStatus.RootElement.GetProperty("command");
            Assert.Equal("tool_run", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            var tool = c.GetProperty("tool");
            Assert.True(tool.GetProperty("success").GetBoolean());
            Assert.True(tool.GetProperty("data").GetProperty("isMock").GetBoolean());
        }

        // CLI: /tools run web.fetch url=http://127.0.0.1/ -> помилка мапиться в NOMAD_TOOL_PATH_NOT_ALLOWED,
        // а код інструмента лишається WEB_ADDRESS_BLOCKED.
        using (var runBlocked = await h.PostOkAsync("/api/messages",
                   new { text = "/tools run web.fetch url=http://127.0.0.1/", language = "uk" }))
        {
            var c = runBlocked.RootElement.GetProperty("command");
            Assert.Equal("tool_run", c.GetProperty("action").GetString());
            Assert.True(c.GetProperty("isError").GetBoolean());
            Assert.Equal(NomadErrorCodes.ToolPathNotAllowed, c.GetProperty("errorCode").GetString());
            var tool = c.GetProperty("tool");
            Assert.False(tool.GetProperty("success").GetBoolean());
            Assert.Equal(WebErrorCodes.AddressBlocked, tool.GetProperty("errorCode").GetString());
        }

        // CLI: /tools run web.fetch url=https://example.com/ -> успіх із mock-маркуванням.
        using (var runFetch = await h.PostOkAsync("/api/messages",
                   new { text = "/tools run web.fetch url=https://example.com/", language = "uk" }))
        {
            var c = runFetch.RootElement.GetProperty("command");
            Assert.Equal("tool_run", c.GetProperty("action").GetString());
            Assert.False(c.GetProperty("isError").GetBoolean());
            var tool = c.GetProperty("tool");
            Assert.True(tool.GetProperty("success").GetBoolean());
            Assert.True(tool.GetProperty("data").GetProperty("isMock").GetBoolean());
            Assert.False(tool.GetProperty("data").GetProperty("realFetch").GetBoolean());
        }
    }

    // ==================== 9. BL-80: зовнішнє підтвердження/відхилення кроку Task Planner ====================

    private static TaskPlanCreateInput OneStepPlan(string name, string path) => new()
    {
        Name = name,
        Language = "uk",
        Activate = true,
        Steps = new[]
        {
            new TaskPlanStepInput
            {
                Name = "Створити каталог",
                ToolId = "filesystem.mkdir",
                Parameters = new JsonObject { ["path"] = path }
            }
        }
    };

    [Fact]
    public async Task TaskPlanner_WaitingStep_IsSyncedAfterExternalApproveRejectAndCancel()
    {
        using var ws = new TestWorkspace("web-bl80");
        using var app = FsTest.NewApp(ws);
        var planner = app.TaskPlanner!;
        var broker = app.ToolBroker!;
        var root = broker.Workspace.Root;

        // --- approve: WAITING -> COMPLETED, APPROVED, CompletedAt/ActualResult заповнені ---
        var plan = planner.CreatePlan(OneStepPlan("BL-80 approve", "bl80-approved"));
        var waiting = await planner.ExecuteStepAsync(plan.Id, "1");
        Assert.False(waiting.Executed);
        Assert.True(waiting.WaitingApproval);
        Assert.Equal(PlanStepStatuses.Waiting, waiting.Step!.Status);
        Assert.Equal(ToolApprovalStatuses.Pending, waiting.Step.ApprovalStatus);
        Assert.Contains("tool_waiting_approval", waiting.Step.Notes);
        Assert.False(Directory.Exists(Path.Combine(root, "bl80-approved")));

        var pending = Assert.Single(broker.ListPendingApprovals());
        Assert.Equal(plan.Id, pending.PlanId);
        Assert.Equal(waiting.Step.Id, pending.StepId);
        Assert.Equal("filesystem.mkdir", pending.ToolId);

        var approved = await broker.ApproveAsync(pending.RequestId, "ok");
        Assert.True(approved.Success, approved.Message);
        Assert.True(Directory.Exists(Path.Combine(root, "bl80-approved")));

        var afterApprove = planner.GetPlan(plan.Id);
        var approvedStep = Assert.Single(afterApprove.Steps);
        Assert.Equal(PlanStepStatuses.Completed, approvedStep.Status);
        Assert.Equal(ToolApprovalStatuses.Approved, approvedStep.ApprovalStatus);
        Assert.False(string.IsNullOrWhiteSpace(approvedStep.CompletedAt));
        Assert.False(string.IsNullOrWhiteSpace(approvedStep.ActualResult));
        Assert.Equal(approved.RequestId, approvedStep.ResultReference);
        Assert.DoesNotContain("tool_waiting_approval", approvedStep.Notes);
        Assert.Equal(PlanStatuses.Completed, afterApprove.Status);
        Assert.Empty(broker.ListPendingApprovals());

        // --- reject: WAITING -> FAILED, REJECTED, нотатка failed, каталог не створено ---
        var plan2 = planner.CreatePlan(OneStepPlan("BL-80 reject", "bl80-rejected"));
        var waiting2 = await planner.ExecuteStepAsync(plan2.Id, "1");
        Assert.True(waiting2.WaitingApproval);
        var pending2 = Assert.Single(broker.ListPendingApprovals());
        var rejected = await broker.RejectAsync(pending2.RequestId, "no");
        Assert.False(rejected.Success);
        Assert.Equal(ToolExecutionStatuses.Rejected, rejected.Status);

        var afterReject = planner.GetPlan(plan2.Id);
        var rejectedStep = Assert.Single(afterReject.Steps);
        Assert.Equal(PlanStepStatuses.Failed, rejectedStep.Status);
        Assert.Equal(ToolApprovalStatuses.Rejected, rejectedStep.ApprovalStatus);
        Assert.Contains("failed", rejectedStep.Notes);
        Assert.DoesNotContain("tool_waiting_approval", rejectedStep.Notes);
        Assert.Equal(PlanStatuses.Failed, afterReject.Status);
        Assert.False(Directory.Exists(Path.Combine(root, "bl80-rejected")));

        // --- cancel: WAITING -> FAILED, CANCELLED ---
        var plan3 = planner.CreatePlan(OneStepPlan("BL-80 cancel", "bl80-cancelled"));
        var waiting3 = await planner.ExecuteStepAsync(plan3.Id, "1");
        Assert.True(waiting3.WaitingApproval);
        var pending3 = Assert.Single(broker.ListPendingApprovals());
        var cancelled = await broker.CancelAsync(pending3.RequestId);
        Assert.Equal(ToolExecutionStatuses.Cancelled, cancelled.Status);

        var afterCancel = planner.GetPlan(plan3.Id);
        var cancelledStep = Assert.Single(afterCancel.Steps);
        Assert.Equal(PlanStepStatuses.Failed, cancelledStep.Status);
        Assert.Equal(ToolApprovalStatuses.Cancelled, cancelledStep.ApprovalStatus);
        Assert.Contains("failed", cancelledStep.Notes);
        Assert.DoesNotContain("tool_waiting_approval", cancelledStep.Notes);
        Assert.Equal(PlanStatuses.Failed, afterCancel.Status);
        Assert.False(Directory.Exists(Path.Combine(root, "bl80-cancelled")));

        // Подія завершення без PlanId/StepId (звичайний web.status) не ламає планувальник.
        var unrelated = await FsTest.RunApprovedAsync(broker, "web.status");
        Assert.True(unrelated.Success, unrelated.Message);
        Assert.Equal("", FsTest.Str(unrelated.Data, "unrelated"));
        Assert.Empty(broker.ListPendingApprovals());
    }
}
