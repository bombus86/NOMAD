using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nomad.Ai;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Resources;
using Nomad.Chat.Tools;
using Nomad.Core.Resources;

namespace Nomad.Tests;

/// <summary>
/// RESOURCE-01 (BL-77): адаптивне керування ресурсами.
/// TEST-01 паралельний режим, TEST-02 послідовний режим (пошук → звільнення embedding → повторна перевірка RAM → LLM),
/// TEST-03 портативність (перенесений корінь), контрольована відмова, журналювання в наявний журнал подій.
/// Використовується контрольована імітація доступних ресурсів (ResourceSimulation) і легкі фейкові провайдери моделей.
/// </summary>
public sealed class ResourceAdaptiveTests
{
    private const string TestToken = "0123456789abcdef0123456789abcdef0123456789abcdef";
    private const int EmbeddingEstimateMb = 243; // 100 МБ файл: ceil(100*1.15)+128
    private const int LlmEstimateMb = 700;

    // ==================== фейкові провайдери моделей ====================

    private sealed class FakeLlm : ILlmProvider, IAdaptiveLlmControl
    {
        private readonly ResourcePolicy _resources;
        private readonly List<string> _events;
        private readonly int _estimateMb;

        public FakeLlm(ResourcePolicy resources, int estimateMb, List<string> events)
        {
            _resources = resources;
            _estimateMb = estimateMb;
            _events = events;
        }

        public bool Running { get; private set; }
        public int CompleteCalls { get; private set; }
        public int Releases { get; private set; }
        public string? LastRefusal { get; private set; }
        public List<string> Prompts { get; } = new();

        public string Id => "fake-llm";
        public bool IsConfigured => true;
        public string Status => Running ? "LOADED" : "READY";
        public string StatusDetail => "Тестовий LLM-провайдер (без реального runtime).";

        public Task<LlmResponse?> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            CompleteCalls++;
            Prompts.Add(request.SystemPrompt ?? "");
            if (!Running)
            {
                Running = true;
                _events.Add("llm.start");
                _resources.SetModelFootprint("llm", _estimateMb);
            }
            _events.Add("llm.complete");
            return Task.FromResult<LlmResponse?>(new LlmResponse(
                "Париж — столиця Франції; місто на річці Сена (тестова відповідь LLM).", "fake-llm", "fake-model"));
        }

        public ModelMemoryPlan GetMemoryPlan() => new(true, Running, "fake-model", _estimateMb);

        public bool ReleaseForResources(string reason)
        {
            if (!Running) return false;
            Running = false;
            Releases++;
            _resources.ClearModelFootprint("llm");
            _events.Add("llm.release");
            return true;
        }

        public void RecordResourceRefusal(string message) => LastRefusal = message;
    }

    private sealed class FakeEmbeddingProvider : IEmbeddingProvider, IResourceReleasableModel
    {
        private readonly ResourcePolicy _resources;
        private readonly List<string> _events;
        private readonly EmbeddingModelInfo _model = new()
        {
            Id = "emb_fake", Name = "Fake Embedding", Version = "1.0", FileName = "fake-embed.gguf", Path = "fake-embed.gguf",
            SizeBytes = 100L * 1024 * 1024, SizeMb = 100, Architecture = "gemma-embedding2", Quantization = "Q4_K_M",
            Format = "GGUF", ContextLength = 2048, Dimension = 4, Normalization = "L2", Pooling = "mean",
            QueryTemplate = LocalEmbeddingProvider.QueryTemplate, DocumentTemplate = LocalEmbeddingProvider.DocumentTemplate,
            PromptVersion = LocalEmbeddingProvider.PromptVersion, Status = EmbeddingModelStatuses.Available
        };

        public FakeEmbeddingProvider(ResourcePolicy resources, List<string> events)
        {
            _resources = resources;
            _events = events;
        }

        public bool Running { get; private set; }
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public int QueryCalls { get; private set; }
        public int DocumentCalls { get; private set; }

        public string Id => "fake-embed";
        public bool IsConfigured => true;
        public string Status => Running ? EmbeddingStatuses.Loaded : EmbeddingStatuses.Ready;
        public string StatusDetail => "Тестовий embedding-провайдер (без реального runtime).";
        public int? Dimension => Running ? 4 : null;

        public EmbeddingProviderState GetState() => new()
        {
            Status = Status,
            Detail = StatusDetail,
            ProviderId = Id,
            Configured = true,
            Running = Running,
            ProcessId = Running ? 4242 : null,
            Endpoint = Running ? "http://127.0.0.1:1" : null,
            Threads = Running ? 2 : null,
            ContextSize = Running ? 2048 : null,
            Model = _model,
            Runtime = new AiRuntimeInfo { Found = true, Path = "fake-runtime/llama-server.exe", Version = "fake-1.0", Source = "configured" }
        };

        public Task<EmbeddingModelInfo> EnsureReadyAsync(CancellationToken cancellationToken = default)
        {
            StartIfNeeded();
            return Task.FromResult(_model);
        }

        public Task<float[][]> EmbedAsync(IReadOnlyList<EmbeddingInput> inputs, EmbeddingKind kind, CancellationToken cancellationToken = default)
        {
            StartIfNeeded();
            if (kind == EmbeddingKind.Query)
            {
                QueryCalls++;
                _events.Add("embed.query");
            }
            else
            {
                DocumentCalls++;
            }
            var result = new float[inputs.Count][];
            for (var i = 0; i < inputs.Count; i++)
            {
                // Тематичний фейковий вектор: тексти про Париж/Францію/столицю — в одному напрямку, інші — ортогональні.
                var t = (inputs[i].Text ?? "").ToLowerInvariant();
                var paris = t.Contains("париж") || t.Contains("франц") || t.Contains("столиц") || t.Contains("сена");
                result[i] = paris ? new[] { 1f, 0f, 0f, 0f } : new[] { 0f, 1f, 0f, 0f };
            }
            return Task.FromResult(result);
        }

        private void StartIfNeeded()
        {
            if (Running) return;
            Running = true;
            Starts++;
            _resources.SetModelFootprint("embedding", EmbeddingEstimateMb);
            _events.Add("embed.start");
        }

        public bool ReleaseForResources(string reason)
        {
            if (!Running) return false;
            Running = false;
            Stops++;
            _resources.ClearModelFootprint("embedding");
            _events.Add("embed.stop");
            return true;
        }

        public void ResetCounters()
        {
            Starts = 0;
            Stops = 0;
            QueryCalls = 0;
            DocumentCalls = 0;
        }

        public void Stop() => ReleaseForResources("stop");
    }

    // ==================== тестовий стенд ====================

    private sealed record JournalEvent(string Kind, string Source, string Message, string Meta);

    private sealed class Harness : IDisposable
    {
        public required TestWorkspace Ws { get; init; }
        public required NomadApplication App { get; init; }
        public required List<string> Events { get; init; }
        public required FakeLlm Llm { get; init; }
        public FakeEmbeddingProvider? Emb { get; private set; }
        public EmbeddingService? Embedding { get; private set; }
        public required AdaptiveResourceManager Adaptive { get; set; }

        public static async Task<Harness> CreateAsync(string label, ResourceSimulation sim, bool withEmbedding = true, string? rootOverride = null, bool relativeLocalConfig = false)
        {
            var ws = new TestWorkspace(label);
            var root = rootOverride ?? ws.Root;
            if (rootOverride is null)
            {
                ws.WriteBaseConfig(port: TestWorkspace.FreePort());
                if (relativeLocalConfig)
                {
                    ws.WriteLocalConfig(JsonSerializer.Serialize(new Dictionary<string, object?>
                    {
                        ["api"] = new Dictionary<string, object?> { ["authToken"] = TestToken },
                        ["ai"] = new Dictionary<string, object?> { ["modelsDirectories"] = new[] { "models" }, ["runtimePath"] = "fake-runtime" },
                        ["embedding"] = new Dictionary<string, object?> { ["runtimePath"] = "fake-runtime", ["modelPath"] = "fake-embed.gguf" }
                    }));
                }
            }

            var app = NomadApplication.Create(root, applyCpuLimit: false, resourceSimulation: sim);
            var events = new List<string>();
            var llm = new FakeLlm(app.Resources, LlmEstimateMb, events);
            app.ChatService.LlmProviderOverride = llm;
            var h = new Harness { Ws = ws, App = app, Events = events, Llm = llm, Adaptive = null! };

            if (withEmbedding)
            {
                // Документ додається до створення EmbeddingService, щоб уникнути фонової черги індексації.
                app.Knowledge.Import("paris.txt", "Париж",
                    "Париж — столиця Франції. Місто розташоване на річці Сена; населення близько двох мільйонів мешканців.",
                    "uk", KnowledgeOrigins.User);
                h.Emb = new FakeEmbeddingProvider(app.Resources, events);
                h.Embedding = new EmbeddingService(app.Database, app.Paths, app.Config, app.Logger, h.Emb, app.Resources,
                    app.ChatStore, app.Knowledge, app.Memory);
                h.Adaptive = new AdaptiveResourceManager(app.Resources, app.Logger, app.Database, llm, h.Embedding);
                app.ChatService.Embedding = h.Embedding;
                if (rootOverride is null)
                {
                    await h.Embedding.IndexAllAsync(rebuild: true);
                    // Після індексації модель завантажена — скидаємо у стан «не активна», як на початку роботи NOMAD.
                    h.Embedding.ReleaseForResources("тест: скидання після індексації");
                    h.Emb.ResetCounters();
                    events.Clear();
                }
            }
            else
            {
                h.Adaptive = new AdaptiveResourceManager(app.Resources, app.Logger, app.Database, llm, app.Embedding);
            }
            app.ChatService.AdaptiveResources = h.Adaptive;
            return h;
        }

        public List<JournalEvent> ReadJournal()
        {
            var list = new List<JournalEvent>();
            using var cn = new SqliteConnection($"Data Source={App.Paths.DatabasePath}");
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "SELECT kind, source, message, meta FROM system_events ORDER BY id;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new JournalEvent(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
            return list;
        }

        public void Dispose() => Dispose(keepRoot: false);

        public void Dispose(bool keepRoot)
        {
            try { Embedding?.Dispose(); } catch { /* ignore */ }
            try { App.Dispose(); } catch { /* ignore */ }
            if (!keepRoot) Ws.Dispose();
        }
    }

    private static ResourceSnapshot Snap(double totalGb, double availGb, int reservePercent = 20, bool simulated = true) => new()
    {
        TotalRamGb = totalGb, AvailableRamGb = availGb, RamReservePercent = reservePercent,
        CpuLimitPercent = 50, LogicalCores = 4, RamSimulated = simulated
    };

    // ==================== юніт-тести рішень ====================

    [Fact]
    public void DecideForLlm_CoversParallel_Sequential_Refused_ByActualAvailableResources()
    {
        // total 2 GB = 2048 МБ, резерв 20% = 409.6 МБ; embedding 243 МБ, LLM 700 МБ.
        // Достатньо для обох (1500 - 243 - 700 = 557 >= 409.6) → PARALLEL.
        var parallel = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 1500 / 1024d), 243, false, true, 700, false);
        Assert.Equal(AdaptiveModes.Parallel, parallel.Mode);
        Assert.Equal("both_fit", parallel.ReasonCode);

        // Обмежені: разом не вміщуються (1200 - 943 = 257 < 409.6), LLM окремо вміщується (1200 - 700 = 500 >= 409.6) → SEQUENTIAL.
        var sequential = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 1200 / 1024d), 243, false, true, 700, false);
        Assert.Equal(AdaptiveModes.Sequential, sequential.Mode);
        Assert.Equal("sequential_embedding_then_llm", sequential.ReasonCode);

        // Критично мало: навіть LLM окремо не вміщується без резерву (650 - 700 = -50 < 0) → REFUSED.
        var refused = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 650 / 1024d), 243, false, true, 700, false);
        Assert.Equal(AdaptiveModes.Refused, refused.Mode);
        Assert.Equal("llm_insufficient_ram", refused.ReasonCode);
        Assert.Contains("RAM", refused.Explanation);

        // Модель уміщується за оцінкою (900 - 700 = 200 >= 0), але залишок менший за адаптивний запас 409.6 → попередження, не відмова.
        var belowReserve = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 900 / 1024d), 243, false, true, 700, false);
        Assert.Equal(AdaptiveModes.Sequential, belowReserve.Mode);
        Assert.Equal("sequential_embedding_then_llm", belowReserve.ReasonCode);
        Assert.Contains("попередження", belowReserve.Explanation);

        // Embedding уже активний (243 МБ враховано в доступній RAM): 1200 - 700 = 500 >= 409.6 → PARALLEL, обидві залишаються.
        var activeParallel = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 1200 / 1024d), 243, true, true, 700, false);
        Assert.Equal(AdaptiveModes.Parallel, activeParallel.Mode);
        Assert.Equal("fits_with_active_embedding", activeParallel.ReasonCode);

        // Embedding активний, але LLM поруч не вміщується (1000 - 700 = 300 < 409.6) → SEQUENTIAL зі звільненням embedding.
        var activeSequential = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 1000 / 1024d), 243, true, true, 700, false);
        Assert.Equal(AdaptiveModes.Sequential, activeSequential.Mode);
        Assert.Equal("release_embedding_for_llm", activeSequential.ReasonCode);

        // LLM уже завантажена → повторне використання, PARALLEL.
        var loaded = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 1000 / 1024d), 243, false, true, 700, true);
        Assert.Equal(AdaptiveModes.Parallel, loaded.Mode);
        Assert.Equal("llm_already_loaded", loaded.ReasonCode);

        // Embedding не задіяний: рішення лише за LLM.
        var llmOnly = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 1200 / 1024d), 0, false, false, 700, false);
        Assert.Equal(AdaptiveModes.Parallel, llmOnly.Mode);
        Assert.Equal("llm_fits_alone", llmOnly.ReasonCode);
        var llmOnlyWarning = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 900 / 1024d), 0, false, false, 700, false);
        Assert.Equal(AdaptiveModes.Parallel, llmOnlyWarning.Mode);
        Assert.Equal("llm_fits_alone", llmOnlyWarning.ReasonCode);
        Assert.Contains("попередження", llmOnlyWarning.Explanation);
        var llmOnlyRefused = AdaptiveResourceManager.DecideForLlm(Snap(2.0, 650 / 1024d), 0, false, false, 700, false);
        Assert.Equal(AdaptiveModes.Refused, llmOnlyRefused.Mode);

        // Рішення залежить від фактично вільної RAM, а не від загального обсягу: та сама total=2 GB дає різні режими.
        Assert.NotEqual(parallel.Mode, sequential.Mode);
        Assert.NotEqual(sequential.Mode, refused.Mode);
    }

    [Fact]
    public void DecideForEmbedding_ReleasesLlmOnlyWhenNeeded()
    {
        // LLM активна (700 МБ уже враховано): 1000 - 243 = 757 >= 409.6 → embedding вміщується поруч, PARALLEL.
        var parallel = AdaptiveResourceManager.DecideForEmbedding(Snap(2.0, 1000 / 1024d), 243, false, true, 700, true);
        Assert.Equal(AdaptiveModes.Parallel, parallel.Mode);
        Assert.Equal("embedding_fits_with_llm", parallel.ReasonCode);

        // 650 - 243 = 407 < 409.6 → embedding не вміщується поруч із LLM → SEQUENTIAL (звільнити LLM перед пошуком).
        var sequential = AdaptiveResourceManager.DecideForEmbedding(Snap(2.0, 650 / 1024d), 243, false, true, 700, true);
        Assert.Equal(AdaptiveModes.Sequential, sequential.Mode);
        Assert.Equal("release_llm_for_embedding", sequential.ReasonCode);

        // Embedding уже активний — нічого не робимо.
        var active = AdaptiveResourceManager.DecideForEmbedding(Snap(2.0, 650 / 1024d), 243, true, true, 700, true);
        Assert.Equal(AdaptiveModes.Parallel, active.Mode);
        Assert.Equal("embedding_already_loaded", active.ReasonCode);
    }

    [Fact]
    public void AdaptiveDefaults_RemoveForcedLowResource_AndAllowModelOnScreenshotConfig()
    {
        // Адаптивна політика: профіль LOW_RESOURCE не нав'язується за загальним обсягом RAM (≤8 ГБ) чи ядрами (≤2).
        Assert.Equal("STANDARD", ResourcePolicy.DetermineProfile("AUTO", 7.8, 4));
        Assert.Equal("STANDARD", ResourcePolicy.DetermineProfile("AUTO", 2.0, 2));
        Assert.Equal("LOW_RESOURCE", ResourcePolicy.DetermineProfile("LOW_RESOURCE", 32.0, 16));

        // Типовий резерв RAM — мінімальний адаптивний запас 3%, а не обов'язкові 20%.
        Assert.Equal(3, ResourcePolicy.EffectiveRamReservePercent(0));
        Assert.Equal(20, ResourcePolicy.EffectiveRamReservePercent(20));

        // Конфігурація зі скриншота: 7,8 ГБ RAM, вільно 1608 МБ, модель Qwen3.5-0.8B ~713 МБ.
        // Адаптивні типові налаштування (резерв 0 → 3% = 239 МБ): 1608 − 713 = 895 МБ >= 239 МБ → запуск дозволено.
        var adaptive = AdaptiveResourceManager.DecideForLlm(Snap(7.8, 1608 / 1024d, reservePercent: 0), 0, false, false, 713, false);
        Assert.Equal(AdaptiveModes.Parallel, adaptive.Mode);
        Assert.Equal("llm_fits_alone", adaptive.ReasonCode);
        // Навіть із великим резервом 20% (1597 МБ) модель, що вміщується за оцінкою (1608 - 713 = 895 >= 0),
        // отримує дозвіл із попередженням, а не відмову.
        var legacy = AdaptiveResourceManager.DecideForLlm(Snap(7.8, 1608 / 1024d, reservePercent: 20), 0, false, false, 713, false);
        Assert.Equal(AdaptiveModes.Parallel, legacy.Mode);
        Assert.Equal("llm_fits_alone", legacy.ReasonCode);
        Assert.Contains("попередження", legacy.Explanation);
    }

    [Fact]
    public void Snapshot_ExposesUsedRamAndCpuLoad_WithoutForcedLowResource()
    {
        using var ws = new TestWorkspace("res-adaptive-fields");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        ws.WriteLocalConfig(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["api"] = new Dictionary<string, object?> { ["authToken"] = TestToken },
            ["resources"] = new Dictionary<string, object?>
            {
                ["profile"] = "AUTO", ["cpuLimitPercent"] = 100, ["ramReservePercent"] = 0, ["diskReserveGb"] = 0
            }
        }));
        var sim = new ResourceSimulation { TotalRamGb = 7.8, AvailableRamGb = 1608 / 1024d, Source = "test:screenshot" };
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false, resourceSimulation: sim);

        var snap = app.Resources.Snapshot();
        Assert.Equal("STANDARD", snap.EffectiveProfile);
        Assert.Equal(3, snap.RamReservePercent);
        Assert.Equal(7.8, snap.TotalRamGb);
        Assert.Equal(1.57, snap.AvailableRamGb);
        Assert.Equal(6.23, snap.UsedRamGb);
        Assert.InRange(snap.CpuLoadPercent, 0, 100);
        Assert.Equal(100, snap.CpuLimitPercent);
        Assert.False(snap.CpuLimit.Enforced);
        Assert.Equal(CpuLimitMechanism.None, snap.CpuLimit.Mechanism);
    }

    [Fact]
    public void LocalAi_ModelFitsOnScreenshotConfig_WhenAdaptiveReserveReplaces20Percent()
    {
        static Dictionary<string, object?> LocalConfig(int reservePercent) => new()
        {
            ["api"] = new Dictionary<string, object?> { ["authToken"] = TestToken },
            ["resources"] = new Dictionary<string, object?>
            {
                ["profile"] = "AUTO", ["cpuLimitPercent"] = 100, ["ramReservePercent"] = reservePercent, ["diskReserveGb"] = 0
            },
            ["ai"] = new Dictionary<string, object?> { ["runtimePath"] = "fake-runtime", ["modelsDirectories"] = new[] { "models" } },
            ["embedding"] = new Dictionary<string, object?> { ["enabled"] = false }
        };

        // Мала модель (~128 МБ оцінки) у керованій імітації RAM 0,5 ГБ: вільно 200 МБ → після запуску ~72 МБ.
        // Резерв 20% (102 МБ) тепер лише попередження: модель уміщується за оцінкою → запуск дозволено.
        var sim = new ResourceSimulation { TotalRamGb = 0.5, AvailableRamGb = 200 / 1024d, Source = "test:screenshot-ai" };

        using (var ws = new TestWorkspace("res-ai-legacy"))
        {
            PrepareAiWorkspace(ws, LocalConfig(20));
            using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false, resourceSimulation: sim);
            var legacy = app.Ai.LocalAi.GetState();
            Assert.True(legacy.Resources.CanStart, legacy.Resources.Explanation);
            Assert.Equal(20, legacy.Resources.RamReservePercent);
            Assert.Contains("попередження", legacy.Resources.Explanation);
            Assert.Contains("запасу 20%", legacy.Resources.Explanation);
        }

        using (var ws = new TestWorkspace("res-ai-adaptive"))
        {
            PrepareAiWorkspace(ws, LocalConfig(0));
            using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false, resourceSimulation: sim);
            var adaptive = app.Ai.LocalAi.GetState();
            Assert.True(adaptive.Resources.CanStart, adaptive.Resources.Explanation);
            Assert.Equal(3, adaptive.Resources.RamReservePercent);
            Assert.Equal(100, adaptive.Resources.CpuLimitPercent);
            Assert.False(adaptive.Resources.CpuLimitEnforced);
            Assert.Equal(CpuLimitMechanism.None.ToString(), adaptive.Resources.CpuLimitMechanism);
            Assert.Equal(adaptive.Resources.LogicalCores, adaptive.Resources.Threads);
            Assert.Equal("STANDARD", adaptive.Resources.EffectiveProfile);
            Assert.Equal(0.5, adaptive.Resources.TotalRamGb);
            Assert.Equal(0.2, adaptive.Resources.AvailableRamGb);
            Assert.Equal(0.3, adaptive.Resources.UsedRamGb);
            Assert.InRange(adaptive.Resources.CpuLoadPercent, 0, 100);
            Assert.Contains("запас 3%", adaptive.Resources.Explanation);
        }

        // Вільно 140 МБ: після запуску ~11 МБ — менше адаптивного запасу 3% (15,4 МБ), але модель уміщується → попередження, не заборона.
        var simWarning = new ResourceSimulation { TotalRamGb = 0.5, AvailableRamGb = 140 / 1024d, Source = "test:screenshot-warning" };
        using (var ws = new TestWorkspace("res-ai-warning"))
        {
            PrepareAiWorkspace(ws, LocalConfig(0));
            using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false, resourceSimulation: simWarning);
            var state = app.Ai.LocalAi.GetState();
            Assert.True(state.Resources.CanStart, state.Resources.Explanation);
            Assert.Contains("попередження", state.Resources.Explanation);
            Assert.Contains("запуск дозволено", state.Resources.Explanation);
            Assert.Contains("запасу 3%", state.Resources.Explanation);
        }

        // Вільно 100 МБ: моделі (~129 МБ) не вистачає навіть без резерву → відмова з поясненням фактичної нестачі.
        var simRefuse = new ResourceSimulation { TotalRamGb = 0.5, AvailableRamGb = 100 / 1024d, Source = "test:screenshot-refuse" };
        using (var ws = new TestWorkspace("res-ai-refuse"))
        {
            PrepareAiWorkspace(ws, LocalConfig(0));
            using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false, resourceSimulation: simRefuse);
            var state = app.Ai.LocalAi.GetState();
            Assert.False(state.Resources.CanStart);
            Assert.Contains("Недостатньо вільної RAM", state.Resources.Explanation);
            Assert.Contains("навіть без резерву", state.Resources.Explanation);
        }
    }

    private static void PrepareAiWorkspace(TestWorkspace ws, Dictionary<string, object?> localConfig)
    {
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        ws.WriteLocalConfig(JsonSerializer.Serialize(localConfig));
        var runtime = Path.Combine(ws.Root, "fake-runtime");
        Directory.CreateDirectory(runtime);
        // Файл із правильним ім'ям, але не виконуваний: runtime «знайдено», запуск у цьому тесті не виконується.
        File.WriteAllText(Path.Combine(runtime, LlamaRuntimeLocator.ExecutableName), "not a real runtime executable");
        var models = Path.Combine(ws.Root, "models");
        Directory.CreateDirectory(models);
        WriteTestGguf(Path.Combine(models, "qwen3.5-0.8b-test.gguf"));
    }

    private static void WriteTestGguf(string path)
    {
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs, System.Text.Encoding.UTF8, leaveOpen: false);
        w.Write(0x46554747u); // "GGUF"
        w.Write(3u);
        w.Write(0UL); // tensor_count
        w.Write(6UL); // kv_count
        void Str(string key, string value)
        {
            WriteStr(w, key); w.Write(8u); WriteStr(w, value);
        }
        void U32(string key, uint value)
        {
            WriteStr(w, key); w.Write(4u); w.Write(value);
        }
        Str("general.architecture", "qwen35");
        Str("general.name", "Qwen3.5 Test");
        U32("general.file_type", 15u);
        U32("qwen35.context_length", 4096u);
        U32("qwen35.block_count", 12u);
        U32("qwen35.embedding_length", 512u);
    }

    private static void WriteStr(BinaryWriter w, string value)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(value);
        w.Write((ulong)bytes.Length);
        w.Write(bytes);
    }

    [Fact]
    public void ResourcePolicy_Simulation_AccountsModelFootprints_WithoutTouchingRealOs()
    {
        using var ws = new TestWorkspace("res-sim");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        var sim = new ResourceSimulation { TotalRamGb = 2.0, AvailableRamGb = 1200 / 1024d, Source = "test" };
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false, resourceSimulation: sim);

        var snap = app.Resources.Snapshot();
        Assert.True(snap.RamSimulated);
        Assert.Equal(2.0, snap.TotalRamGb);
        Assert.Equal(1.17, snap.AvailableRamGb); // 1200 МБ = 1.171875 GB → 1.17
        Assert.Equal(0, snap.ModelsFootprintGb);

        // Активна модель зменшує доступну RAM (як у справжній ОС); після завершення процесу — повертає.
        app.Resources.SetModelFootprint("embedding", 243);
        var withEmb = app.Resources.Snapshot();
        Assert.Equal(0.93, withEmb.AvailableRamGb); // (1200-243)/1024 = 0.9346 → 0.93
        Assert.Equal(0.237, withEmb.ModelsFootprintGb);

        app.Resources.SetModelFootprint("llm", 700);
        var withBoth = app.Resources.Snapshot();
        Assert.True(withBoth.AvailableRamGb < withEmb.AvailableRamGb);

        app.Resources.ClearModelFootprint("embedding");
        app.Resources.ClearModelFootprint("llm");
        Assert.Equal(1.17, app.Resources.Snapshot().AvailableRamGb);

        // Контрольна імітація не змінює реальні ліміти CPU/профіль і не зачіпає ОС.
        Assert.False(app.Resources.CpuLimit.Enforced);
    }

    // ==================== TEST-01: паралельний режим ====================

    [Fact]
    public async Task Test01_ParallelMode_KeepsBothModelsActive_AndReusesLoadedModels()
    {
        // total 4 GB (резерв 819.2 МБ), вільно 3000 МБ: 3000 - 243 - 700 = 2057 >= 819.2 → PARALLEL.
        var sim = new ResourceSimulation { TotalRamGb = 4.0, AvailableRamGb = 3000 / 1024d, Source = "test:parallel" };
        using var h = await Harness.CreateAsync("res-par", sim);

        var r1 = await h.App.ChatService.SendAsync(null, "Яка столиця Франції?", null, "uk", CancellationToken.None);
        Assert.Equal("llm", r1.Mode);
        Assert.Null(r1.AssistantMessage!.Meta.LlmNotice);
        Assert.Contains("Париж", r1.AssistantMessage.Content);
        Assert.Contains("Париж", h.Llm.Prompts[^1]);
        Assert.True(h.Emb!.Running, "У паралельному режимі embedding-модель має залишатися активною.");
        Assert.True(h.Llm.Running, "LLM має залишатися завантаженою.");
        Assert.Equal(0, h.Emb.Stops);
        Assert.Equal(1, h.Emb.Starts);
        Assert.Equal(1, h.Llm.CompleteCalls);
        // Пошук виконано до запуску LLM, але embedding не зупинявся.
        var events = string.Join(",", h.Events);
        Assert.DoesNotContain("embed.stop", events);
        Assert.True(h.Events.IndexOf("embed.query") < h.Events.IndexOf("llm.complete"), events);

        // Повторний запит: обидві моделі вже в пам'яті — повторне використання без перезапусків.
        h.Events.Clear();
        var r2 = await h.App.ChatService.SendAsync(r1.Conversation.Id, "А що ще відомо про Париж?", null, "uk", CancellationToken.None);
        Assert.Equal("llm", r2.Mode);
        Assert.Equal(1, h.Emb.Starts);
        Assert.Equal(0, h.Emb.Stops);
        Assert.Equal(2, h.Llm.CompleteCalls);
        Assert.Equal(0, h.Llm.Releases);
        // Два семантичні пошуки (Unified Context + база знань у запиті до LLM), обидва — без перезапуску моделей.
        // (Три запити embedding: KB-пошук етапу контексту, Unified-пошук і KB-пошук у запиті до LLM.)
        Assert.Equal("embed.query,embed.query,embed.query,llm.complete", string.Join(",", h.Events));
        Assert.True(h.Emb.Running && h.Llm.Running);

        // Журнал подій: визначені ресурси, режим PARALLEL, причина, результат запиту.
        var journal = h.ReadJournal();
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Message.Contains("Режим PARALLEL") && e.Meta.Contains("\"mode\":\"PARALLEL\""));
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Meta.Contains("\"reason\":\"fits_with_active_embedding\""));
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Meta.Contains("\"reason\":\"llm_already_loaded\""));
        Assert.Contains(journal, e => e.Kind == "request" && e.Source == "adaptive" && e.Meta.Contains("\"adaptiveMode\":\"PARALLEL\"") && e.Meta.Contains("\"llmUsed\":\"yes\""));
    }

    // ==================== TEST-02: послідовний режим ====================

    [Fact]
    public async Task Test02_SequentialMode_Searches_ReleasesEmbedding_RechecksRam_ThenRunsLlm()
    {
        // total 2 GB (резерв 409.6 МБ), вільно 1200 МБ: разом 1200-243-700=257 < 409.6, LLM окремо 1200-700=500 >= 409.6 → SEQUENTIAL.
        var sim = new ResourceSimulation { TotalRamGb = 2.0, AvailableRamGb = 1200 / 1024d, Source = "test:sequential" };
        using var h = await Harness.CreateAsync("res-seq", sim);

        var r1 = await h.App.ChatService.SendAsync(null, "Яка столиця Франції?", null, "uk", CancellationToken.None);
        Assert.Equal("llm", r1.Mode);
        Assert.NotNull(r1.AssistantMessage);
        Assert.Null(r1.AssistantMessage!.Meta.LlmNotice);
        Assert.Contains("Париж", r1.AssistantMessage.Content);

        // Порядок: пошук (embed.query) → коректне завершення embedding (embed.stop) → запуск LLM (llm.start/llm.complete).
        var seq = string.Join(",", h.Events);
        var q = h.Events.IndexOf("embed.query");
        var stop = h.Events.IndexOf("embed.stop");
        var start = h.Events.IndexOf("llm.start");
        var complete = h.Events.IndexOf("llm.complete");
        Assert.True(q >= 0 && stop > q && start > stop && complete > start, $"Неочікуваний порядок подій: {seq}");

        // Результати пошуку та джерела збережено й передано LLM.
        Assert.Contains("Париж", h.Llm.Prompts[^1]);
        Assert.Contains("Сена", h.Llm.Prompts[^1]);
        Assert.Contains(r1.AssistantMessage.Meta.Sources, s => s.Title.Contains("Париж"));
        Assert.True(h.Emb!.QueryCalls >= 1);

        // Після запиту: embedding-процес завершено (footprint знято), LLM активна; залишкових процесів немає.
        Assert.False(h.Emb.Running);
        Assert.Equal(1, h.Emb.Stops);
        Assert.Equal(1, h.Emb.Starts);
        Assert.Equal(LlmEstimateMb, (int)Math.Round(h.App.Resources.ModelsFootprintMb()));
        Assert.True(h.Llm.Running);
        Assert.Equal(1, h.Llm.CompleteCalls);

        // Журнал подій: ресурси, режим SEQUENTIAL, причина, звільнення ресурсів, повторна перевірка RAM, результат.
        var journal = h.ReadJournal();
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Message.Contains("Режим SEQUENTIAL") && e.Meta.Contains("\"mode\":\"SEQUENTIAL\""));
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Meta.Contains("\"reason\":\"release_embedding_for_llm\""));
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Message.Contains("Звільнення ресурсів") && e.Message.Contains("embedding-модель"));
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Message.Contains("Повторна перевірка RAM") && e.Message.Contains("достатньо"));
        Assert.Contains(journal, e => e.Kind == "request" && e.Source == "adaptive" && e.Meta.Contains("\"adaptiveMode\":\"SEQUENTIAL\"") && e.Meta.Contains("\"llmUsed\":\"yes\""));

        // Другий запит: LLM займає RAM, тому в послідовному режимі її звільняють перед пошуком, а потім запускають знову —
        // гібридний пошук із генерацією працює і на повторних запитах, без повторного введення користувачем.
        h.Events.Clear();
        var r2 = await h.App.ChatService.SendAsync(r1.Conversation.Id, "Що ще відомо про столицю Франції?", null, "uk", CancellationToken.None);
        Assert.Equal("llm", r2.Mode);
        Assert.Null(r2.AssistantMessage!.Meta.LlmNotice);
        var seq2 = string.Join(",", h.Events);
        Assert.Equal("llm.release,embed.start,embed.query,embed.query,embed.query,embed.stop,llm.start,llm.complete", seq2);
        Assert.Equal(1, h.Llm.Releases);
        Assert.Equal(2, h.Emb.Starts);
        Assert.Equal(2, h.Emb.Stops);
        Assert.Equal(2, h.Llm.CompleteCalls);
        Assert.False(h.Emb.Running);
        Assert.True(h.Llm.Running);
        Assert.Contains("Париж", r2.AssistantMessage.Content);

        var journal2 = h.ReadJournal();
        Assert.Contains(journal2, e => e.Kind == "resources" && e.Source == "adaptive" && e.Meta.Contains("\"reason\":\"release_llm_for_embedding\""));
        Assert.Contains(journal2, e => e.Kind == "resources" && e.Source == "adaptive" && e.Message.Contains("LLM-процес завершено для embedding-пошуку"));
        Assert.Contains(journal2, e => e.Kind == "resources" && e.Source == "adaptive" && e.Meta.Contains("\"reason\":\"release_embedding_for_llm\""));
    }

    // ==================== контрольована відмова ====================

    [Fact]
    public async Task CriticallyLowRam_ControlledRefusal_WithExplanation_AndNoLlmLaunch()
    {
        // total 2 GB (резерв 409.6 МБ), вільно 600 МБ: навіть LLM окремо 600-700 = -100 < 409.6 → REFUSED.
        var sim = new ResourceSimulation { TotalRamGb = 2.0, AvailableRamGb = 600 / 1024d, Source = "test:refusal" };
        using var h = await Harness.CreateAsync("res-refuse", sim, withEmbedding: false);

        var r = await h.App.ChatService.SendAsync(null, "Яка столиця Франції?", null, "uk", CancellationToken.None);
        Assert.Equal("base", r.Mode);
        Assert.NotNull(r.AssistantMessage);
        var notice = r.AssistantMessage!.Meta.LlmNotice ?? "";
        Assert.Contains("Контрольована відмова", notice);
        Assert.Contains("RAM", notice);
        Assert.Contains("базовим механізмом", notice);
        Assert.Equal(0, h.Llm.CompleteCalls);
        Assert.False(h.Llm.Running);
        Assert.NotNull(h.Llm.LastRefusal);
        Assert.Contains("Контрольована відмова", h.Llm.LastRefusal);

        var journal = h.ReadJournal();
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Message.Contains("Режим REFUSED") && e.Meta.Contains("\"mode\":\"REFUSED\""));
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Message.Contains("Відмова:") && e.Meta.Contains("\"reason\":\"llm_insufficient_ram\""));
        Assert.Contains(journal, e => e.Kind == "request" && e.Source == "adaptive" && e.Meta.Contains("\"adaptiveMode\":\"REFUSED\"") && e.Meta.Contains("\"llmUsed\":\"no\""));
    }

    [Fact]
    public async Task Refusal_WithEmbedding_ReleasesEmbeddingAfterBaseReply_NoModelsLeftRunning()
    {
        // total 2 GB (резерв 409.6 МБ), вільно 400 МБ: embedding (243 МБ) уміщується за оцінкою (400 >= 243),
        // а LLM (700 МБ) не вміщується навіть після звільнення embedding (400 - 700 = -300 < 0) → контрольована відмова.
        var sim = new ResourceSimulation { TotalRamGb = 2.0, AvailableRamGb = 400 / 1024d, Source = "test:refusal-embedding" };
        using var h = await Harness.CreateAsync("res-refuse-emb", sim);

        var r = await h.App.ChatService.SendAsync(null, "Яка столиця Франції?", null, "uk", CancellationToken.None);
        Assert.Equal("base", r.Mode);
        var notice = r.AssistantMessage!.Meta.LlmNotice ?? "";
        Assert.Contains("Контрольована відмова", notice);
        Assert.Contains("навіть після звільнення embedding-моделі", notice);
        Assert.Equal(0, h.Llm.CompleteCalls);
        Assert.False(h.Llm.Running);
        // Базовий механізм формує відповідь (пошук у базі знань), але після відмови embedding-процес не залишається зайнятим.
        Assert.False(h.Emb!.Running, "Після контрольованої відмови embedding-модель має бути звільнена.");
        Assert.Equal(0, h.App.Resources.ModelsFootprintMb());
        var journal = h.ReadJournal();
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Meta.Contains("\"phase\":\"refusal_after_release\""));
        Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Meta.Contains("\"phase\":\"release_after_refusal\"")
                                      && e.Message.Contains("embedding-модель коректно завершено після контрольованої відмови"));
        Assert.Contains(journal, e => e.Kind == "request" && e.Source == "adaptive" && e.Meta.Contains("\"adaptiveMode\":\"REFUSED\"") && e.Meta.Contains("\"llmUsed\":\"no\""));
    }

    // ==================== TEST-03: портативність ====================

    [Fact]
    public async Task Test03_Portability_AdaptiveMechanismWorksAfterMovingRoot_WithoutEditingAbsolutePaths()
    {
        var sim = new ResourceSimulation { TotalRamGb = 2.0, AvailableRamGb = 1200 / 1024d, Source = "test:portability" };
        var movedParent = Path.Combine(Path.GetTempPath(), "nomad-foundation-tests", "Перенесений корінь " + Guid.NewGuid().ToString("N")[..6]);
        var movedRoot = Path.Combine(movedParent, "NOMAD копія");
        string? originalRoot = null;
        try
        {
            // 1. Робочий корінь із відносними шляхами в локальній конфігурації (як у portable-постачанні).
            var first = await Harness.CreateAsync("res-port-src", sim, relativeLocalConfig: true);
            string originalLocalConfig;
            try
            {
                originalRoot = first.App.Paths.Root;
                Assert.Equal(Path.GetFullPath(first.Ws.Root), Path.GetFullPath(originalRoot));
                originalLocalConfig = File.ReadAllText(first.App.Paths.LocalConfigPath);
                Assert.DoesNotContain(originalRoot, originalLocalConfig, StringComparison.OrdinalIgnoreCase);

                // Індекс і документ уже створено в корені; перший запит у послідовному режимі працює.
                var r0 = await first.App.ChatService.SendAsync(null, "Яка столиця Франції?", null, "uk", CancellationToken.None);
                Assert.Equal("llm", r0.Mode);
            }
            finally
            {
                first.Dispose(keepRoot: true);
            }

            // 2. Переносимо корінь у каталог із пробілами та кирилицею (без редагування жодного файлу).
            CopyDirectory(originalRoot, movedRoot);
            Assert.Equal(originalLocalConfig, File.ReadAllText(Path.Combine(movedRoot, "config", "nomad.local.json")));

            // 3. Новий застосунок стартує з перенесеного кореня: шляхи відносні, індекс і документ збережені.
            var h = await Harness.CreateAsync("res-port-moved", sim, rootOverride: movedRoot);
            try
            {
                Assert.Equal(Path.GetFullPath(movedRoot), Path.GetFullPath(h.App.Paths.Root));
                Assert.StartsWith(Path.GetFullPath(movedRoot), h.App.Paths.Resolve("models"), StringComparison.OrdinalIgnoreCase);
                Assert.StartsWith(Path.GetFullPath(movedRoot), h.App.Paths.Resolve("data"), StringComparison.OrdinalIgnoreCase);

                // 4. Адаптивний механізм працює в перенесеному корені: пошук → звільнення embedding → повторна перевірка RAM → LLM.
                var r = await h.App.ChatService.SendAsync(null, "Яка столиця Франції?", null, "uk", CancellationToken.None);
                Assert.Equal("llm", r.Mode);
                Assert.Null(r.AssistantMessage!.Meta.LlmNotice);
                Assert.Contains("Париж", r.AssistantMessage.Content);
                Assert.Contains("Париж", h.Llm.Prompts[^1]);
                Assert.Equal("embed.start,embed.query,embed.query,embed.query,embed.stop,llm.start,llm.complete", string.Join(",", h.Events));
                Assert.False(h.Emb!.Running);
                Assert.True(h.Llm.Running);

                var journal = h.ReadJournal();
                Assert.Contains(journal, e => e.Kind == "resources" && e.Source == "adaptive" && e.Meta.Contains("\"mode\":\"SEQUENTIAL\"") && e.Meta.Contains("\"simulated\":\"yes\""));
                Assert.Contains(journal, e => e.Kind == "request" && e.Source == "adaptive" && e.Meta.Contains("\"adaptiveMode\":\"SEQUENTIAL\""));
            }
            finally
            {
                h.Dispose();
            }
        }
        finally
        {
            try { if (Directory.Exists(movedParent)) Directory.Delete(movedParent, recursive: true); } catch { /* тимчасовий каталог */ }
            try { if (originalRoot is not null && Directory.Exists(originalRoot)) Directory.Delete(originalRoot, recursive: true); } catch { /* тимчасовий каталог */ }
        }
    }

    [Fact]
    public void Filesystem_DiskReserve_UsesAdaptivePolicy_NotFixed16Mb()
    {
        var root = Path.GetPathRoot(Path.GetFullPath(Environment.CurrentDirectory)) ?? "C:\\";
        var expectedGb = ResourcePolicy.EffectiveDiskReserveGb(root, 0);
        var bytes = FsOps.DiskReserveBytesFor(root, 0);

        Assert.InRange(expectedGb, ResourcePolicy.AdaptiveDiskReserveMinGb, ResourcePolicy.AdaptiveDiskReserveMaxGb);
        Assert.Equal((long)Math.Ceiling(expectedGb * 1024d * 1024d * 1024d), bytes);
        Assert.True(bytes >= 1024L * 1024 * 1024, "адаптивний резерв диска має бути не менше 1 GiB, а не 16 МБ");
        Assert.Equal(3L * 1024 * 1024 * 1024, FsOps.DiskReserveBytesFor(root, 3));
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }
}
