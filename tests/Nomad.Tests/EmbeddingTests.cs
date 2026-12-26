using System.Net;
using System.Text;
using System.Text.Json;
using Nomad.Ai;
using Nomad.Api;
using Nomad.Chat;

namespace Nomad.Tests;

/// <summary>EMBEDDING-01: юніт-тести ранжування (RRF / одноканальні режими), опису сумісності індексу та API без моделі.</summary>
public sealed class EmbeddingTests
{
    private sealed class Host : IAsyncDisposable
    {
        public NomadApplication App { get; }
        public NomadApiHost Api { get; }
        public HttpClient Http { get; }

        private Host(NomadApplication app, NomadApiHost api)
        {
            App = app;
            Api = api;
            Http = new HttpClient { BaseAddress = new Uri(api.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(20) };
            Http.DefaultRequestHeaders.Add("X-Nomad-Token", app.Config.Api.AuthToken);
        }

        public static async Task<Host> StartAsync(string label)
        {
            var ws = new TestWorkspace(label);
            ws.WriteBaseConfig(port: TestWorkspace.FreePort());
            ws.CopyWebUi();
            var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
            var api = await NomadApiHost.StartAsync(app);
            return new Host(app, api);
        }

        public async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            var response = await Http.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Api.DisposeAsync();
            App.Dispose();
        }
    }

    [Fact]
    public async Task Without_model_fts_and_chat_keep_working_and_api_reports_not_configured()
    {
        await using var host = await Host.StartAsync("emb-nomodel");

        var (status, statusBody) = await host.SendAsync(HttpMethod.Get, "/api/embedding/status");
        Assert.Equal(HttpStatusCode.OK, status);
        using (var doc = JsonDocument.Parse(statusBody))
        {
            Assert.Equal("NOT CONFIGURED", doc.RootElement.GetProperty("moduleStatus").GetString());
            Assert.False(doc.RootElement.GetProperty("providerConfigured").GetBoolean());
            Assert.Equal("FTS_ONLY", doc.RootElement.GetProperty("effectiveMode").GetString());
        }

        // KB-пошук без параметра mode не повинен падати (регресія: порожній mode вважався невалідним).
        var (kbStatus, kbBody) = await host.SendAsync(HttpMethod.Get, "/api/knowledge/search?q=NOMAD&limit=3&language=uk");
        Assert.Equal(HttpStatusCode.OK, kbStatus);
        using (var doc = JsonDocument.Parse(kbBody))
            Assert.True(doc.RootElement.GetProperty("results").GetArrayLength() > 0);

        // FTS_ONLY працює без моделі.
        var (ftsStatus, ftsBody) = await host.SendAsync(HttpMethod.Post, "/api/embedding/search",
            new { query = "NOMAD", limit = 3, mode = "FTS_ONLY", language = "uk" });
        Assert.Equal(HttpStatusCode.OK, ftsStatus);
        using (var doc = JsonDocument.Parse(ftsBody))
        {
            Assert.Equal("FTS_ONLY", doc.RootElement.GetProperty("effectiveMode").GetString());
            Assert.True(doc.RootElement.GetProperty("count").GetInt32() > 0);
        }

        // AUTO/HYBRID без моделі безпечно відкочуються на FTS5 із поясненням.
        var (autoStatus, autoBody) = await host.SendAsync(HttpMethod.Post, "/api/embedding/search",
            new { query = "NOMAD", limit = 3, mode = "AUTO", language = "uk" });
        Assert.Equal(HttpStatusCode.OK, autoStatus);
        using (var doc = JsonDocument.Parse(autoBody))
        {
            Assert.Equal("FTS_ONLY", doc.RootElement.GetProperty("effectiveMode").GetString());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("notice").GetString()));
        }

        // SEMANTIC_ONLY без моделі — зрозуміла помилка конфігурації, не 500.
        var (semStatus, semBody) = await host.SendAsync(HttpMethod.Post, "/api/embedding/search",
            new { query = "NOMAD", limit = 3, mode = "SEMANTIC_ONLY", language = "uk" });
        Assert.Equal(HttpStatusCode.Conflict, semStatus);
        Assert.Contains(Nomad.Core.Errors.NomadErrorCodes.EmbeddingNotConfigured, semBody);

        // Невалідний режим — 400 з кодом.
        var (modeStatus, modeBody) = await host.SendAsync(HttpMethod.Post, "/api/embedding/mode", new { mode = "VECTOR" });
        Assert.Equal(HttpStatusCode.BadRequest, modeStatus);
        Assert.Contains(Nomad.Core.Errors.NomadErrorCodes.EmbeddingInvalidMode, modeBody);

        // CLI-команда /embedding status працює через спільний сервіс.
        var (cmdStatus, cmdBody) = await host.SendAsync(HttpMethod.Post, "/api/messages",
            new { text = "/embedding status", language = "uk" });
        Assert.Equal(HttpStatusCode.OK, cmdStatus);
        using (var doc = JsonDocument.Parse(cmdBody))
        {
            var cmd = doc.RootElement.GetProperty("command");
            Assert.True(cmd.GetProperty("handled").GetBoolean());
            Assert.Contains("NOT CONFIGURED", cmd.GetProperty("text").GetString() ?? "");
        }

        // Чат працює без embedding-моделі.
        var (chatStatus, chatBody) = await host.SendAsync(HttpMethod.Post, "/api/messages",
            new { text = "Що таке NOMAD?", language = "uk" });
        Assert.Equal(HttpStatusCode.OK, chatStatus);
        using (var doc = JsonDocument.Parse(chatBody))
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("assistantMessage").GetProperty("content").GetString()));

        // WEB-сторінка містить розділ Embedding Engine.
        var (webStatus, webHtml) = await host.SendAsync(HttpMethod.Get, "/");
        Assert.Equal(HttpStatusCode.OK, webStatus);
        Assert.Contains("view-embedding", webHtml);
        Assert.Contains("data-tab=\"embedding\"", webHtml);
    }

    private static EmbeddingSearchHit Hit(string kind, string id, int chunk, string title, double score, string searchType)
    {
        return new EmbeddingSearchHit
        {
            SourceKind = kind, SourceId = id, DocumentId = kind == EmbeddingSourceKinds.Knowledge ? id : "",
            MemoryId = kind == EmbeddingSourceKinds.Memory ? id : null, ChunkIndex = chunk, Title = title,
            SourceType = kind == EmbeddingSourceKinds.Knowledge ? "text" : "PREFERENCE",
            Origin = kind == EmbeddingSourceKinds.Knowledge ? "USER" : "MEMORY",
            Snippet = title + " …", Score = score,
            FtsScore = searchType == HybridRanker.SearchTypeFts ? score : null,
            SemanticScore = searchType == HybridRanker.SearchTypeSemantic ? score : null,
            SearchType = searchType
        };
    }

    [Fact]
    public void Semantic_only_uses_similarity_scores_and_orders_across_sources()
    {
        var kb = new[]
        {
            Hit(EmbeddingSourceKinds.Knowledge, "doc_1", 0, "A", 0.91, HybridRanker.SearchTypeSemantic),
            Hit(EmbeddingSourceKinds.Knowledge, "doc_2", 0, "B", 0.64, HybridRanker.SearchTypeSemantic)
        };
        var mem = new[]
        {
            Hit(EmbeddingSourceKinds.Memory, "mem_1", 0, "M1", 0.83, HybridRanker.SearchTypeSemantic),
            Hit(EmbeddingSourceKinds.Memory, "mem_2", 0, "M2", 0.57, HybridRanker.SearchTypeSemantic)
        };
        var merged = HybridRanker.MergeSingleChannel(kb, mem, semantic: true, limit: 10);
        Assert.Equal(new[] { "doc_1", "mem_1", "doc_2", "mem_2" }, merged.Select(h => h.SourceId));
        Assert.Equal(new[] { 0.91, 0.83, 0.64, 0.57 }, merged.Select(h => h.Score));
        Assert.All(merged, h =>
        {
            Assert.Equal(HybridRanker.SearchTypeSemantic, h.SearchType);
            Assert.NotNull(h.SemanticScore);
            Assert.Null(h.FtsScore);
            Assert.True(h.Score > 0.5, "оцінка має бути семантичною подібністю, а не RRF");
        });
    }

    [Fact]
    public void Fts_only_keeps_channel_scores_and_balances_kb_and_memory()
    {
        // bm25 бази знань (десятки) і оцінка пам'яті (0..1) незставні напряму — порядок за нормалізованою оцінкою.
        var kb = new[]
        {
            Hit(EmbeddingSourceKinds.Knowledge, "doc_1", 0, "A", 48.0, HybridRanker.SearchTypeFts),
            Hit(EmbeddingSourceKinds.Knowledge, "doc_2", 0, "B", 24.0, HybridRanker.SearchTypeFts)
        };
        var mem = new[]
        {
            Hit(EmbeddingSourceKinds.Memory, "mem_1", 0, "M1", 0.9, HybridRanker.SearchTypeFts)
        };
        var merged = HybridRanker.MergeSingleChannel(kb, mem, semantic: false, limit: 10);
        Assert.Equal(new[] { "doc_1", "mem_1", "doc_2" }, merged.Select(h => h.SourceId));
        Assert.Equal(48.0, merged[0].Score);
        Assert.Equal(0.9, merged[1].Score);
        Assert.Equal(24.0, merged[2].Score);
        Assert.All(merged, h =>
        {
            Assert.Equal(HybridRanker.SearchTypeFts, h.SearchType);
            Assert.NotNull(h.FtsScore);
            Assert.Null(h.SemanticScore);
        });
    }

    [Fact]
    public void Single_channel_merge_dedupes_and_respects_limit()
    {
        var kb = new[]
        {
            Hit(EmbeddingSourceKinds.Knowledge, "doc_1", 0, "A", 0.9, HybridRanker.SearchTypeSemantic),
            Hit(EmbeddingSourceKinds.Knowledge, "doc_1", 0, "A", 0.8, HybridRanker.SearchTypeSemantic),
            Hit(EmbeddingSourceKinds.Knowledge, "doc_2", 0, "B", 0.7, HybridRanker.SearchTypeSemantic)
        };
        var merged = HybridRanker.MergeSingleChannel(kb, Array.Empty<EmbeddingSearchHit>(), semantic: true, limit: 2);
        Assert.Equal(2, merged.Count);
        Assert.Equal(new[] { "doc_1", "doc_2" }, merged.Select(h => h.SourceId));
    }

    [Fact]
    public void Hybrid_rrf_dedupes_same_fragment_and_marks_hybrid()
    {
        var kbFts = new[] { Hit(EmbeddingSourceKinds.Knowledge, "doc_1", 0, "A", 50.0, HybridRanker.SearchTypeFts) };
        var kbSem = new[] { Hit(EmbeddingSourceKinds.Knowledge, "doc_1", 0, "A", 0.88, HybridRanker.SearchTypeSemantic) };
        var memSem = new[] { Hit(EmbeddingSourceKinds.Memory, "mem_1", 0, "M", 0.7, HybridRanker.SearchTypeSemantic) };
        var opts = new EmbeddingFusionOptions(60, 1.0, 1.0);
        var fused = HybridRanker.FuseUnified(kbFts, Array.Empty<EmbeddingSearchHit>(), kbSem, memSem, opts, 10);
        Assert.Equal(2, fused.Count);
        var top = fused[0];
        Assert.Equal("doc_1", top.SourceId);
        Assert.Equal(HybridRanker.SearchTypeHybrid, top.SearchType);
        Assert.Equal(Math.Round(1.0 / 61 + 1.0 / 61, 6), top.Score);
        Assert.Equal(50.0, top.FtsScore);
        Assert.Equal(0.88, top.SemanticScore);
        Assert.Equal("mem_1", fused[1].SourceId);
        Assert.Equal(HybridRanker.SearchTypeSemantic, fused[1].SearchType);
        Assert.Equal(Math.Round(1.0 / 61, 6), fused[1].Score);
        Assert.True(fused.Select(h => h.SourceKind + "|" + h.SourceId + "|" + h.ChunkIndex).Distinct().Count() == fused.Count);
    }

    [Fact]
    public void Descriptor_keys_are_not_serialized_and_stable()
    {
        var d = new EmbeddingIndexDescriptor("EMBEDDING-01/llama.cpp", "llama.cpp", "emb_x", "Embeddinggemma 2", "2",
            "embeddinggemma-2-UD-Q4_K_XL.gguf", 175673856, "version: 1.2.0-dev", "mean", "L2", "embeddinggemma-2-v1",
            "task: search result | query: {content}", "title: {title} | text: {content}", "kb_chunks_v1+memory_window_v1",
            1200, 150, 1000, 768);
        var json = d.ToJson();
        Assert.DoesNotContain("staticKey", json);
        Assert.DoesNotContain("fullKey", json);
        Assert.False(string.IsNullOrWhiteSpace(d.StaticKey));
        Assert.False(string.IsNullOrWhiteSpace(d.FullKey));
        Assert.NotEqual(d.StaticKey, d.FullKey);
        Assert.Equal(d.StaticKey, (d with { Dimension = null }).StaticKey);
        Assert.Equal(d.StaticKey, (d with { Dimension = 384 }).StaticKey);
        Assert.Equal(d.FullKey, d.FullKey);
        var round = EmbeddingIndexDescriptor.FromJson(json);
        Assert.NotNull(round);
        Assert.Equal(d.FullKey, round!.FullKey);
        Assert.Contains("модель", string.Join(";", EmbeddingIndexDescriptor.Diff(d, d with { ModelName = "Інша" })));
    }

    [Fact]
    public void Mode_normalization_accepts_known_modes_only()
    {
        Assert.Equal(EmbeddingModes.FtsOnly, EmbeddingModes.Normalize(" fts_only "));
        Assert.Equal(EmbeddingModes.SemanticOnly, EmbeddingModes.Normalize("semantic_only"));
        Assert.Equal(EmbeddingModes.Hybrid, EmbeddingModes.Normalize("Hybrid"));
        Assert.Equal(EmbeddingModes.Auto, EmbeddingModes.Normalize("auto"));
        Assert.Null(EmbeddingModes.Normalize("VECTOR"));
        Assert.Null(EmbeddingModes.Normalize(""));
    }
}
