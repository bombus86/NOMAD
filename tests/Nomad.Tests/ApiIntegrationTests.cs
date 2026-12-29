using System.Text.Json;
using Nomad.Api;

namespace Nomad.Tests;

public sealed class ApiIntegrationTests
{
    [Fact]
    public async Task Api_HealthAndStatus_WorkWithoutLlmOrInternet()
    {
        using var ws = new TestWorkspace("api");
        var port = TestWorkspace.FreePort();
        ws.WriteBaseConfig(port: port);
        ws.CopyWebUi();

        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
        await using var host = await NomadApiHost.StartAsync(app);
        using var http = new HttpClient { BaseAddress = new Uri(host.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(10) };

        // /health відкритий без токена.
        var healthResponse = await http.GetAsync("/health");
        Assert.True(healthResponse.IsSuccessStatusCode);
        using var health = JsonDocument.Parse(await healthResponse.Content.ReadAsStringAsync());
        Assert.Equal("ok", health.RootElement.GetProperty("status").GetString());
        Assert.Equal("2.1.0", health.RootElement.GetProperty("version").GetString());
        Assert.Equal("EMBEDDING-01", health.RootElement.GetProperty("revision").GetString());

        // /status захищений токеном із config/nomad.local.json.
        var token = app.Config.Api.AuthToken;
        Assert.True(token.Length >= 16);

        var noToken = await http.GetAsync("/status");
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, noToken.StatusCode);
        using (var unauthorized = JsonDocument.Parse(await noToken.Content.ReadAsStringAsync()))
            Assert.Equal("NOMAD_API_UNAUTHORIZED", unauthorized.RootElement.GetProperty("error").GetProperty("code").GetString());

        using var authed = new HttpClient { BaseAddress = new Uri(host.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(10) };
        authed.DefaultRequestHeaders.Add("X-Nomad-Token", token);

        var statusResponse = await authed.GetAsync("/status");
        Assert.True(statusResponse.IsSuccessStatusCode);
        using var status = JsonDocument.Parse(await statusResponse.Content.ReadAsStringAsync());
        var root = status.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal("2.1.0", root.GetProperty("version").GetString());
        Assert.Equal("EMBEDDING-01", root.GetProperty("revision").GetString());
        Assert.Equal("EMBEDDING", root.GetProperty("stage").GetString());
        // NOMAD AI AGENT ENGINE — WAVE 3: схема v11 (адитивні таблиці agent_verifications / agent_checkpoints / agent_rollbacks).
        Assert.Equal(11, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("Explicit", root.GetProperty("root").GetProperty("source").GetString());
        Assert.Equal(Nomad.Core.NomadPaths.NormalizeDirectory(ws.Root),
            root.GetProperty("root").GetProperty("path").GetString());
        Assert.True(root.GetProperty("root").GetProperty("markerPresent").GetBoolean());
        Assert.Equal("ok", root.GetProperty("config").GetProperty("status").GetString());
        Assert.True(root.GetProperty("database").GetProperty("exists").GetBoolean());
        Assert.Equal(11, root.GetProperty("database").GetProperty("schemaVersion").GetInt32());
        Assert.Equal("127.0.0.1", root.GetProperty("api").GetProperty("host").GetString());
        Assert.False(root.GetProperty("api").GetProperty("allowLan").GetBoolean());
        Assert.True(root.GetProperty("api").GetProperty("running").GetBoolean());
        Assert.Equal("NOT CONFIGURED", root.GetProperty("ai").GetProperty("llmStatus").GetString());
        Assert.Equal("LIMITED", root.GetProperty("ai").GetProperty("translationStatus").GetString());

        var components = root.GetProperty("components").EnumerateArray()
            .ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("status").GetString()!);
        Assert.Equal("NOT CONFIGURED", components["llm"]);
        Assert.Equal("LIMITED", components["translation"]);
        Assert.Equal("READY", components["chat"]);
        Assert.Equal("LIMITED", components["ai"]);
        Assert.Equal("READY", components["core"]);
        Assert.Equal("READY", components["sqlite"]);
        Assert.Equal("READY", components["api"]);
        Assert.Equal("READY", components["web"]);
        Assert.Equal("READY", components["cli"]);
        Assert.Equal("READY", components["knowledge"]);
        Assert.Equal("READY", components["memory"]);
        Assert.Equal("READY", components["task-planner"]);

        // Невідомий endpoint: без токена — 401, з токеном — 404 у форматі NOMAD.
        var unknownNoAuth = await http.GetAsync("/no-such-endpoint");
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, unknownNoAuth.StatusCode);

        var unknown = await authed.GetAsync("/no-such-endpoint");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, unknown.StatusCode);
        using var unknownJson = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
        Assert.Equal("NOMAD_API_NOT_FOUND", unknownJson.RootElement.GetProperty("error").GetProperty("code").GetString());
    }
}
