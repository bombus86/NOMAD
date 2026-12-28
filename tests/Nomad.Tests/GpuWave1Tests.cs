using System.Text.Json;
using Nomad.Ai;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Gpu;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Resources;

namespace Nomad.Tests;

/// <summary>
/// Wave 1: HYBRID COMPUTE ENGINE &amp; EXECUTION MODES. Перевіряються: режими BASIC / AUTO / MANUAL і AUTO_DETECT,
/// явний вибір USER_SELECTED без автоперезапису, окремі effectiveState для LLM/EMBEDDINGS, GPU Opportunity Detection,
/// пріоритет інтерактивного чату, строгий GPU-Only без прихованого CPU fallback (GPU_INSUFFICIENT_VRAM /
/// GPU_OP_UNSUPPORTED), GpuMemoryResidency (повний слід, безпечне вивантаження лише без активних операцій/запитів),
/// журнал рішень, парне порівняння p95 (ідентичність профілю/моделі/контексту/сценарію), CLI/WEB контракт.
/// </summary>
public sealed class GpuWave1Tests
{
    private sealed class FakeLog : INomadLog
    {
        public readonly List<string> Lines = new();
        public void Debug(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Lines.Add($"[debug][{source}] {message}");
        public void Info(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Lines.Add($"[info][{source}] {message}");
        public void Warn(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Lines.Add($"[warn][{source}] {message}");
        public void Error(string source, string message, IReadOnlyDictionary<string, string>? context = null, Exception? exception = null) => Lines.Add($"[error][{source}] {message}");
        public void LogError(NomadError error, Exception? exception = null) => Lines.Add("[error] " + error.Code);
        public void Flush() { }
        public void Dispose() { }
    }

    private sealed class FakeDetector : IGpuDetector
    {
        private readonly bool _withGpu;
        public FakeDetector(bool withGpu = true) => _withGpu = withGpu;
        public GpuHardwareReport Detect() => new()
        {
            GeneratedAt = "2026-12-28T10:00:00.0000000+02:00",
            Platform = "Windows test",
            DetectionStatus = _withGpu ? GpuDetectionStatuses.Detected : GpuDetectionStatuses.NoGpu,
            DetectionDetail = _withGpu ? "Виявлено графічних адаптерів: 1." : "Графічних адаптерів не виявлено.",
            Source = "fake-source",
            Devices = _withGpu
                ? new[] { new GpuDeviceInfo { Index = 1, Name = "Test GPU", Vendor = "TestVendor", VendorId = "1002", DeviceId = "699f", Type = GpuDeviceTypes.Discrete, ReportedMemoryBytes = 2UL * 1024 * 1024 * 1024, MemoryStatus = "REPORTED", DriverVersion = "1.0" } }
                : Array.Empty<GpuDeviceInfo>()
        };
    }

    private sealed class FakeProbe : IGpuApiProbe
    {
        private readonly Func<GpuApiProbeOutcome> _probe;
        public string Backend { get; }
        public FakeProbe(string backend, Func<GpuApiProbeOutcome> probe) { Backend = backend; _probe = probe; }
        public GpuApiProbeOutcome Probe() => _probe();
    }

    private static readonly Func<DateTimeOffset> Clock = () => new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.FromHours(2));

    private static GpuBackendManager Manager(bool vulkanAvailable = true, ulong? vram = 2UL * 1024 * 1024 * 1024)
    {
        return new GpuBackendManager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Cpu, LibraryName = "NOMAD CPU engine", LibraryStatus = GpuLibraryStatuses.Present,
                ApiStatus = GpuApiStatuses.NotApplicable
            }),
            new FakeProbe(GpuBackends.OpenCl, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.OpenCl, LibraryName = "OpenCL.dll", LibraryStatus = GpuLibraryStatuses.Present,
                ApiStatus = GpuApiStatuses.NoDriver, Detail = "тест: немає OpenCL."
            }),
            new FakeProbe(GpuBackends.Vulkan, () => vulkanAvailable
                ? new GpuApiProbeOutcome
                {
                    Backend = GpuBackends.Vulkan, LibraryName = "vulkan-1.dll", LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = "1.3.0", ApiStatus = GpuApiStatuses.Available, Detail = "API Vulkan відповів.",
                    Devices = new[]
                    {
                        new GpuApiDevice { Name = "Test GPU", Vendor = "TestVendor", DeviceType = GpuDeviceTypes.Discrete, MemoryBytes = vram }
                    }
                }
                : new GpuApiProbeOutcome
                {
                    Backend = GpuBackends.Vulkan, LibraryName = "vulkan-1.dll", LibraryStatus = GpuLibraryStatuses.Present,
                    ApiStatus = GpuApiStatuses.NoDriver, Detail = "тест: драйвер Vulkan відсутній."
                }),
            new FakeProbe(GpuBackends.Cuda, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Cuda, LibraryName = "nvcuda.dll", LibraryStatus = GpuLibraryStatuses.Absent,
                ApiStatus = GpuApiStatuses.NoDriver, Detail = "nvcuda.dll не знайдена."
            }),
            new FakeProbe(GpuBackends.Sycl, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Sycl, LibraryName = "sycl.dll", LibraryStatus = GpuLibraryStatuses.Absent,
                ApiStatus = GpuApiStatuses.NoBackend, Detail = "Backend SYCL не реалізовано."
            })
        });
    }

    private static string CreateRuntime(string root)
    {
        var exe = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        var lib = OperatingSystem.IsWindows() ? "ggml-vulkan.dll" : "libggml-vulkan.so";
        var dir = Path.Combine(root, "engines", "llama.cpp", "test-vulkan");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, exe), "gpu");
        File.WriteAllText(Path.Combine(dir, lib), "lib");
        return Path.Combine(dir, exe);
    }

    private static EmbeddingState EmbeddingWithModel(string runtimeExe, long sizeBytes = 50_000_000) => new()
    {
        Status = EmbeddingStatuses.Loaded,
        Model = new EmbeddingModelInfo
        {
            Id = "emb-1", Name = "EmbeddingGemma 2", SizeBytes = sizeBytes, LayerCount = 12, HiddenSize = 256,
            ContextLength = 512, Format = "GGUF", Quantization = "Q4_K_M", Architecture = "embeddinggemma",
            Status = EmbeddingModelStatuses.Available
        },
        Runtime = new AiRuntimeInfo { Found = true, Status = "FOUND", Path = runtimeExe },
        Resources = new EmbeddingResourceInfo { AvailableRamGb = 8, TotalRamGb = 16 },
        Gpu = new AiGpuLaunchInfo { Mode = GpuModes.Cpu, Backend = GpuBackends.Cpu }
    };

    private static LlmGpuOffloadRequest LlmRequest(string modelId = "m1", long sizeBytes = 500_000_000) => new()
    {
        Operation = GpuOperations.LlmInference, ModelId = modelId, ModelName = "TestModel", ModelFormat = "GGUF",
        Quantization = "Q4_K_M", Architecture = "qwen", LayerCount = 12, EmbeddingLength = 256,
        ContextSize = 512, ModelSizeBytes = sizeBytes
    };

    private static EmbeddingGpuOffloadRequest EmbeddingRequest(string modelId = "emb-1", long sizeBytes = 50_000_000) => new()
    {
        Operation = GpuOperations.Embeddings, Purpose = "test", ModelId = modelId, ModelName = "EmbeddingGemma 2",
        ModelFormat = "GGUF", Quantization = "Q4_K_M", Architecture = "embeddinggemma", LayerCount = 12,
        EmbeddingLength = 256, ContextSize = 512, ModelSizeBytes = sizeBytes
    };

    private static NomadConfig Config(bool enabled, string mode = GpuModes.Cpu)
    {
        var config = new NomadConfig();
        config.GpuEngine.Enabled = enabled;
        config.GpuEngine.Mode = mode;
        return config;
    }

    private static GpuModule Module(NomadConfig config, FakeLog log, string root, bool withGpu = true, bool vulkan = true,
        ulong? vram = 2UL * 1024 * 1024 * 1024, Func<ResourceSnapshot?>? resources = null) =>
        new(config, log, root: root, detector: new FakeDetector(withGpu), backends: Manager(vulkan, vram), clock: Clock,
            resourcesOverride: resources ?? (() => new ResourceSnapshot { TotalRamGb = 16, AvailableRamGb = 8 }));

    private static string TempRoot(string label)
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-wave1-" + label + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "config"));
        return root;
    }

    private static void SafeDelete(string root)
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ==================== AUTO_DETECT / USER_SELECTED ====================

    [Fact]
    public void ExecutionMode_AutoDetect_NoGpu_SelectsBasic()
    {
        var root = TempRoot("nogpu");
        try
        {
            var log = new FakeLog();
            var module = Module(Config(enabled: true), log, root, withGpu: false);

            var state = module.GetExecutionModeState();

            Assert.Equal(GpuSelectionSources.AutoDetect, state.SelectionSource);
            Assert.Equal(GpuExecutionModes.Basic, state.RequestedMode);
            Assert.Equal(GpuExecutionModes.Basic, state.EffectiveMode);
            Assert.Equal(GpuWave1Codes.AutoDetectNoGpu, state.ReasonCode);
            Assert.True(state.AutoDetected);
            Assert.False(state.GpuCompatible);
            var status = module.GetStatus();
            Assert.Equal(GpuExecutionModes.Basic, status.ExecutionMode);
            Assert.Equal(GpuSelectionSources.AutoDetect, status.SelectionSource);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void ExecutionMode_AutoDetect_GpuButEngineDisabled_SelectsBasic()
    {
        var root = TempRoot("disabled");
        try
        {
            var module = Module(Config(enabled: false), new FakeLog(), root);
            var state = module.GetExecutionModeState();
            Assert.Equal(GpuExecutionModes.Basic, state.RequestedMode);
            Assert.Equal(GpuWave1Codes.AutoDetectDisabled, state.ReasonCode);
            Assert.True(state.GpuCompatible || !state.SupportedScenario);
            Assert.False(state.SupportedScenario);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void ExecutionMode_AutoDetect_GpuAndSupportedScenario_SelectsAuto()
    {
        var root = TempRoot("auto");
        try
        {
            CreateRuntime(root);
            var module = Module(Config(enabled: true), new FakeLog(), root);
            var state = module.GetExecutionModeState();
            Assert.Equal(GpuSelectionSources.AutoDetect, state.SelectionSource);
            Assert.Equal(GpuExecutionModes.Auto, state.RequestedMode);
            Assert.Equal(GpuWave1Codes.AutoDetectGpuAvailable, state.ReasonCode);
            Assert.True(state.GpuCompatible);
            Assert.True(state.SupportedScenario);
            Assert.Contains("VULKAN", state.Reason);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void ExecutionMode_AutoDetect_GpuWithoutCompatibleRuntime_SelectsBasic()
    {
        var root = TempRoot("noruntime");
        try
        {
            var module = Module(Config(enabled: true), new FakeLog(), root);
            var state = module.GetExecutionModeState();
            Assert.Equal(GpuExecutionModes.Basic, state.RequestedMode);
            Assert.Equal(GpuWave1Codes.AutoDetectNoScenario, state.ReasonCode);
            Assert.True(state.GpuCompatible);
            Assert.False(state.SupportedScenario);
            Assert.Contains("GPU-runtime", state.Reason);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void ExecutionMode_UserSelected_IsNotOverwrittenByAutoDetect_AndPersistsToOverlay()
    {
        var root = TempRoot("userselect");
        try
        {
            CreateRuntime(root);
            var basePath = Path.Combine(root, "config", "nomad.json");
            var localPath = Path.Combine(root, "config", "nomad.local.json");
            File.WriteAllText(basePath, "{ \"version\": 1 }");
            File.WriteAllText(localPath, "{ \"version\": 1, \"api\": { \"authToken\": \"0123456789abcdef0123456789abcdef\" } }");
            var baseBefore = File.ReadAllText(basePath);

            var config = Config(enabled: true);
            var module = Module(config, new FakeLog(), root);
            Assert.Equal(GpuExecutionModes.Auto, module.GetExecutionModeState().RequestedMode); // AUTO_DETECT → AUTO

            var r = module.SetExecutionMode("basic");
            Assert.True(r.Ok);
            Assert.Equal(GpuExecutionModes.Basic, r.Mode);
            Assert.Equal(GpuSelectionSources.UserSelected, r.SelectionSource);
            Assert.True(r.Persisted);
            Assert.Equal("config/nomad.local.json", r.PersistPath);
            Assert.Equal(GpuExecutionModes.Basic, config.GpuEngine.ExecutionMode);
            Assert.Equal(GpuSelectionSources.UserSelected, config.GpuEngine.SelectionSource);
            Assert.Equal(GpuModes.Cpu, config.GpuEngine.Mode);

            // Наступні оцінки не перезаписують явний вибір (навіть якщо GPU сумісний).
            var state = module.GetExecutionModeState();
            Assert.Equal(GpuSelectionSources.UserSelected, state.SelectionSource);
            Assert.Equal(GpuExecutionModes.Basic, state.RequestedMode);
            Assert.False(state.AutoDetected);
            Assert.Equal(GpuWave1Codes.UserSelected, state.ReasonCode);

            using (var doc = JsonDocument.Parse(File.ReadAllText(localPath)))
            {
                var gpu = doc.RootElement.GetProperty("gpuEngine");
                Assert.Equal("BASIC", gpu.GetProperty("executionMode").GetString());
                Assert.Equal("USER_SELECTED", gpu.GetProperty("selectionSource").GetString());
                Assert.Equal("CPU", gpu.GetProperty("mode").GetString());
                Assert.Equal("0123456789abcdef0123456789abcdef", doc.RootElement.GetProperty("api").GetProperty("authToken").GetString());
            }
            Assert.Equal(baseBefore, File.ReadAllText(basePath));

            var r2 = module.SetExecutionMode("manual");
            Assert.True(r2.Ok);
            Assert.Equal(GpuExecutionModes.Manual, config.GpuEngine.ExecutionMode);
            Assert.Equal(GpuModes.Gpu, config.GpuEngine.Mode);
            using (var doc = JsonDocument.Parse(File.ReadAllText(localPath)))
            {
                Assert.Equal("MANUAL", doc.RootElement.GetProperty("gpuEngine").GetProperty("executionMode").GetString());
                Assert.Equal("USER_SELECTED", doc.RootElement.GetProperty("gpuEngine").GetProperty("selectionSource").GetString());
                Assert.Equal("GPU", doc.RootElement.GetProperty("gpuEngine").GetProperty("mode").GetString());
            }

            var bad = module.SetExecutionMode("turbo");
            Assert.False(bad.Ok);
            Assert.Contains("невідомий режим", bad.Error);
            Assert.Equal(GpuExecutionModes.Manual, config.GpuEngine.ExecutionMode);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void ExecutionMode_LegacySetMode_ClearsWave1ExplicitSelection()
    {
        var root = TempRoot("legacyclear");
        try
        {
            var localPath = Path.Combine(root, "config", "nomad.local.json");
            File.WriteAllText(localPath, "{ \"version\": 1 }");
            var config = Config(enabled: false);
            var module = Module(config, new FakeLog(), root);
            Assert.True(module.SetExecutionMode("manual").Ok);
            Assert.Equal("MANUAL", config.GpuEngine.ExecutionMode);

            var legacy = module.SetMode("cpu");
            Assert.True(legacy.Ok);
            Assert.Equal("", config.GpuEngine.ExecutionMode);
            Assert.Equal(GpuSelectionSources.AutoDetect, config.GpuEngine.SelectionSource);
            Assert.Equal(GpuSelectionSources.AutoDetect, module.GetExecutionModeState().SelectionSource);
            using var doc = JsonDocument.Parse(File.ReadAllText(localPath));
            Assert.Equal("CPU", doc.RootElement.GetProperty("gpuEngine").GetProperty("mode").GetString());
            Assert.False(doc.RootElement.GetProperty("gpuEngine").TryGetProperty("executionMode", out _));
            Assert.False(doc.RootElement.GetProperty("gpuEngine").TryGetProperty("selectionSource", out _));
        }
        finally { SafeDelete(root); }
    }

    // ==================== BASIC ====================

    [Fact]
    public void Basic_ForcesCpuOnly_EvenWithCompatibleGpu()
    {
        var root = TempRoot("basic");
        try
        {
            var exe = CreateRuntime(root);
            var config = Config(enabled: true, mode: GpuModes.Gpu);
            var module = Module(config, new FakeLog(), root);
            module.EmbeddingStateProvider = () => EmbeddingWithModel(exe);
            Assert.True(module.SetExecutionMode("basic").Ok);

            var llm = module.PlanLlmLaunch(LlmRequest());
            Assert.True(llm.Runnable);
            Assert.Equal(GpuModes.Cpu, llm.Mode);
            Assert.Equal(GpuModes.Cpu, llm.RequestedMode);
            Assert.Equal(GpuBackends.Cpu, llm.Backend);
            Assert.Equal(0, llm.GpuLayers);
            Assert.False(llm.FallbackUsed);

            var emb = module.PlanEmbeddingLaunch(EmbeddingRequest());
            Assert.True(emb.Runnable);
            Assert.Equal(GpuModes.Cpu, emb.Mode);
            Assert.Equal(0, emb.GpuLayers);
            Assert.False(emb.FallbackUsed);

            var exec = module.PlanExecution(new GpuExecutionRequest { RequestedMode = GpuModes.Gpu });
            Assert.Equal(GpuModes.Cpu, exec.EffectiveMode);
            Assert.Equal(GpuBackends.Cpu, exec.SelectedBackend);

            var state = module.GetWave1Status();
            var llmState = state.TaskStates.Single(t => t.TaskType == GpuTaskTypes.Llm);
            var embState = state.TaskStates.Single(t => t.TaskType == GpuTaskTypes.Embeddings);
            Assert.Equal(GpuEffectiveStates.Cpu, llmState.EffectiveState);
            Assert.Equal(GpuWave1Codes.BasicCpuOnly, llmState.ReasonCode);
            Assert.Equal(GpuEffectiveStates.Cpu, embState.EffectiveState);
            Assert.Equal(GpuWave1Codes.BasicCpuOnly, embState.ReasonCode);
        }
        finally { SafeDelete(root); }
    }

    // ==================== AUTO ====================

    [Fact]
    public void Auto_SeparateEffectiveState_LlmCpu_EmbeddingsGpuOpportunity()
    {
        var root = TempRoot("auto-hybrid");
        try
        {
            var exe = CreateRuntime(root);
            var config = Config(enabled: true);
            var module = Module(config, new FakeLog(), root);
            module.EmbeddingStateProvider = () => EmbeddingWithModel(exe);
            Assert.True(module.SetExecutionMode("auto").Ok);

            // LLM без актуального benchmark-профілю залишається на CPU (адаптивний вибір GPU-06).
            var llm = module.PlanLlmLaunch(LlmRequest());
            Assert.True(llm.Runnable);
            Assert.Equal(GpuModes.Auto, llm.RequestedMode);
            Assert.Equal(GpuModes.Cpu, llm.Mode);
            Assert.Equal(0, llm.GpuLayers);

            // GPU Opportunity Detection знаходить корисну GPU-роботу для embeddings, поки LLM на CPU.
            var opportunity = module.GetOpportunityReport();
            var cand = opportunity.Candidates.Single(c => c.TaskType == GpuTaskTypes.Embeddings && !c.ContractOnly);
            Assert.True(cand.Available);
            Assert.Equal(GpuWave1Codes.OpportunityEmbeddings, cand.ReasonCode);
            Assert.Equal(GpuBackends.Vulkan, cand.Backend);
            Assert.Equal("Test GPU", cand.RecommendedDevice);
            Assert.InRange(cand.GpuLayers, 1, 12);
            Assert.True(cand.EstimatedFootprintBytes > 0);

            var emb = module.PlanEmbeddingLaunch(EmbeddingRequest());
            Assert.True(emb.Runnable);
            Assert.Equal(GpuModes.Auto, emb.RequestedMode);
            Assert.Equal(GpuModes.CpuGpu, emb.Mode);
            Assert.Equal(GpuBackends.Vulkan, emb.Backend);
            Assert.InRange(emb.GpuLayers, 1, 12);
            Assert.False(emb.FallbackUsed);
            Assert.Contains(emb.Diagnostics, d => d.Contains("GPU Opportunity Detection"));

            var status = module.GetWave1Status();
            Assert.Equal(GpuExecutionModes.Auto, status.ExecutionMode.RequestedMode);
            Assert.Equal(GpuSelectionSources.UserSelected, status.ExecutionMode.SelectionSource);
            var llmState = status.TaskStates.Single(t => t.TaskType == GpuTaskTypes.Llm);
            var embState = status.TaskStates.Single(t => t.TaskType == GpuTaskTypes.Embeddings);
            Assert.Equal(GpuEffectiveStates.Cpu, llmState.EffectiveState);
            Assert.NotEqual(GpuEffectiveStates.Cpu, embState.EffectiveState);
            Assert.Equal(GpuWave1Codes.OpportunityEmbeddings, embState.ReasonCode);
            Assert.Equal(GpuBackends.Vulkan, embState.Backend);
            Assert.True(embState.GpuActive);
            // Контракти Vector/Image/Audio не імітують готовність.
            foreach (var contract in new[] { GpuTaskTypes.Vector, GpuTaskTypes.Image, GpuTaskTypes.Audio })
            {
                var ts = status.TaskStates.Single(t => t.TaskType == contract);
                Assert.True(ts.ContractOnly);
                Assert.False(ts.GpuActive);
                Assert.Equal(GpuWave1Codes.OpportunityContractOnly, ts.ReasonCode);
            }
            Assert.Equal(5, status.TaskStates.Count);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void Auto_OpportunityDetection_GpuPresenceAloneIsNotEnough()
    {
        var root = TempRoot("auto-noopp");
        try
        {
            var config = Config(enabled: true);
            var module = Module(config, new FakeLog(), root); // GPU є, але сумісного GPU-runtime немає
            module.EmbeddingStateProvider = () => EmbeddingWithModel(Path.Combine(root, "missing-runtime.exe"));
            Assert.True(module.SetExecutionMode("auto").Ok);

            var opportunity = module.GetOpportunityReport();
            var cand = opportunity.Candidates.Single(c => c.TaskType == GpuTaskTypes.Embeddings && !c.ContractOnly);
            Assert.False(cand.Available);
            Assert.Equal(GpuWave1Codes.NoGpuOpportunity, cand.ReasonCode);
            Assert.Contains("GPU-runtime", cand.Reason);

            var emb = module.PlanEmbeddingLaunch(EmbeddingRequest());
            Assert.True(emb.Runnable);
            Assert.Equal(GpuModes.Cpu, emb.Mode);
            Assert.Equal(0, emb.GpuLayers);
            Assert.False(emb.FallbackUsed);
            Assert.Equal(GpuWave1Codes.NoGpuOpportunity, emb.FallbackReasonCode);
            var embState = module.GetWave1Status().TaskStates.Single(t => t.TaskType == GpuTaskTypes.Embeddings);
            Assert.Equal(GpuEffectiveStates.Cpu, embState.EffectiveState);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void Auto_InteractiveChatPriority_DefersBackgroundGpuEmbeddings()
    {
        var root = TempRoot("auto-priority");
        try
        {
            var exe = CreateRuntime(root);
            var module = Module(Config(enabled: true), new FakeLog(), root);
            module.EmbeddingStateProvider = () => EmbeddingWithModel(exe);
            Assert.True(module.SetExecutionMode("auto").Ok);

            // Реєструємо резидентну LLM (CPU) і позначаємо активний інтерактивний запит.
            var key = module.Register(GpuResidencyFootprint.ForLlm("m1", "TestModel", "CPU", GpuBackends.Cpu, GpuModes.Cpu, 0, 12, 500_000_000, null));
            using (var lease = module.BeginRequest(key, "LLM_INFERENCE"))
            {
                Assert.NotNull(lease);
                var workloads = module.GetWorkloadsReport();
                Assert.Equal(1, workloads.ActiveInteractive);
                Assert.True(workloads.BackgroundGpuDeferred);

                var opportunity = module.GetOpportunityReport();
                Assert.True(opportunity.InteractiveBusy);
                var cand = opportunity.Candidates.Single(c => c.TaskType == GpuTaskTypes.Embeddings && !c.ContractOnly);
                Assert.False(cand.Available);
                Assert.Equal(GpuWave1Codes.InteractivePriority, cand.ReasonCode);

                var emb = module.PlanEmbeddingLaunch(EmbeddingRequest());
                Assert.True(emb.Runnable);
                Assert.Equal(GpuModes.Cpu, emb.Mode);
                Assert.Equal(0, emb.GpuLayers);
                Assert.True(emb.FallbackUsed);
                Assert.Equal(GpuWave1Codes.InteractivePriority, emb.FallbackReasonCode);
            }
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void Auto_ForceCpu_FallsBackSafely_WithReasonCode()
    {
        var root = TempRoot("auto-forcecpu");
        try
        {
            CreateRuntime(root);
            var module = Module(Config(enabled: true), new FakeLog(), root);
            Assert.True(module.SetExecutionMode("auto").Ok);

            var plan = module.PlanLlmLaunch(LlmRequest() with { ForceCpu = true, FailureReason = "GPU runtime crash (out of memory)" });
            Assert.True(plan.Runnable);
            Assert.Equal(GpuModes.Cpu, plan.Mode);
            Assert.True(plan.FallbackUsed);
            Assert.Equal(LlmGpuFallbackCodes.GpuExecutionFailed, plan.FallbackReasonCode);
            Assert.Contains("out of memory", plan.FallbackReason);
        }
        finally { SafeDelete(root); }
    }

    // ==================== MANUAL ====================

    [Fact]
    public void Manual_StrictGpuOnly_FullOffloadSucceeds_ForLlmAndEmbeddings()
    {
        var root = TempRoot("manual-ok");
        try
        {
            var exe = CreateRuntime(root);
            var config = Config(enabled: true);
            var module = Module(config, new FakeLog(), root);
            module.EmbeddingStateProvider = () => EmbeddingWithModel(exe);
            Assert.True(module.SetExecutionMode("manual").Ok);

            var llm = module.PlanLlmLaunch(LlmRequest(sizeBytes: 50_000_000));
            Assert.True(llm.Runnable);
            Assert.Equal(GpuModes.Gpu, llm.Mode);
            Assert.Equal(GpuModes.Gpu, llm.RequestedMode);
            Assert.Equal(GpuBackends.Vulkan, llm.Backend);
            Assert.Equal(12, llm.GpuLayers);
            Assert.False(llm.FallbackUsed);
            Assert.Equal(LlmGpuFallbackCodes.None, llm.FallbackReasonCode);

            var emb = module.PlanEmbeddingLaunch(EmbeddingRequest());
            Assert.True(emb.Runnable);
            Assert.Equal(GpuModes.Gpu, emb.Mode);
            Assert.Equal(GpuBackends.Vulkan, emb.Backend);
            Assert.Equal(12, emb.GpuLayers);
            Assert.False(emb.FallbackUsed);

            var status = module.GetWave1Status();
            var llmState = status.TaskStates.Single(t => t.TaskType == GpuTaskTypes.Llm);
            Assert.Equal(GpuEffectiveStates.Gpu, llmState.EffectiveState);
            Assert.Equal(GpuBackends.Vulkan, llmState.Backend);
            Assert.Equal(GpuEffectiveStates.Gpu, status.TaskStates.Single(t => t.TaskType == GpuTaskTypes.Embeddings).EffectiveState);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void Manual_InsufficientVram_ReturnsGpuInsufficientVram_NoHiddenCpuFallback()
    {
        var root = TempRoot("manual-vram");
        try
        {
            var exe = CreateRuntime(root);
            // 600 МБ VRAM: 500 МБ модель (12 шарів) не вміщується повністю → частковий offload заборонено.
            var module = Module(Config(enabled: true), new FakeLog(), root, vram: 600UL * 1024 * 1024);
            module.EmbeddingStateProvider = () => EmbeddingWithModel(exe, 500_000_000);
            Assert.True(module.SetExecutionMode("manual").Ok);

            var llm = module.PlanLlmLaunch(LlmRequest());
            Assert.False(llm.Runnable);
            Assert.Equal(GpuModes.None, llm.Mode);
            Assert.Equal(GpuWave1Codes.GpuInsufficientVram, llm.FallbackReasonCode);
            Assert.False(llm.FallbackUsed);
            Assert.Equal(0, llm.GpuLayers);
            Assert.Contains(GpuWave1Codes.ManualHintSwitchMode, llm.Error);

            var emb = module.PlanEmbeddingLaunch(EmbeddingRequest(sizeBytes: 500_000_000));
            Assert.False(emb.Runnable);
            Assert.Equal(GpuWave1Codes.GpuInsufficientVram, emb.FallbackReasonCode);
            Assert.Contains(GpuWave1Codes.ManualHintSwitchMode, emb.Error);

            var status = module.GetWave1Status();
            var llmState = status.TaskStates.Single(t => t.TaskType == GpuTaskTypes.Llm);
            Assert.Equal(GpuEffectiveStates.None, llmState.EffectiveState);
            Assert.Equal(GpuWave1Codes.GpuInsufficientVram, llmState.ReasonCode);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void Manual_TinyVram_EvenOneLayerDoesNotFit_ReturnsGpuInsufficientVram()
    {
        var root = TempRoot("manual-tiny");
        try
        {
            CreateRuntime(root);
            var module = Module(Config(enabled: true), new FakeLog(), root, vram: 100UL * 1024 * 1024);
            Assert.True(module.SetExecutionMode("manual").Ok);
            var llm = module.PlanLlmLaunch(LlmRequest());
            Assert.False(llm.Runnable);
            Assert.Equal(GpuWave1Codes.GpuInsufficientVram, llm.FallbackReasonCode);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void Manual_UnsupportedOperationOrBackend_ReturnsGpuOpUnsupported()
    {
        var root = TempRoot("manual-unsupported");
        try
        {
            CreateRuntime(root);
            // Vulkan API недоступний (NO_DRIVER) → GPU не підтримує операцію.
            var module = Module(Config(enabled: true), new FakeLog(), root, vulkan: false);
            Assert.True(module.SetExecutionMode("manual").Ok);

            var llm = module.PlanLlmLaunch(LlmRequest());
            Assert.False(llm.Runnable);
            Assert.Equal(GpuModes.None, llm.Mode);
            Assert.Equal(GpuWave1Codes.GpuOpUnsupported, llm.FallbackReasonCode);
            Assert.False(llm.FallbackUsed);
            Assert.Contains(GpuWave1Codes.ManualHintSwitchMode, llm.Error);

            var emb = module.PlanEmbeddingLaunch(EmbeddingRequest());
            Assert.False(emb.Runnable);
            Assert.Equal(GpuWave1Codes.GpuOpUnsupported, emb.FallbackReasonCode);

            // Медіа-операція не підтримується GPU → GPU_OP_UNSUPPORTED (без прихованого CPU).
            var image = module.PlanExecution(new GpuExecutionRequest { Operation = GpuOperations.ImageProcessing });
            Assert.False(image.Runnable);
            Assert.Equal(GpuWave1Codes.GpuOpUnsupported, image.FallbackReasonCode);
            Assert.Equal(GpuBackends.None, image.SelectedBackend);
            Assert.Contains(GpuWave1Codes.ManualHintSwitchMode, image.FallbackReason);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void Manual_ForceCpu_IsRejected_WithExplicitReason()
    {
        var root = TempRoot("manual-forcecpu");
        try
        {
            CreateRuntime(root);
            var module = Module(Config(enabled: true), new FakeLog(), root);
            Assert.True(module.SetExecutionMode("manual").Ok);

            var oom = module.PlanLlmLaunch(LlmRequest() with { ForceCpu = true, FailureReason = "runtime llama.cpp out of memory" });
            Assert.False(oom.Runnable);
            Assert.Equal(GpuWave1Codes.GpuInsufficientVram, oom.FallbackReasonCode);
            Assert.False(oom.FallbackUsed);

            var crash = module.PlanLlmLaunch(LlmRequest() with { ForceCpu = true, FailureReason = "runtime llama.cpp exited with code 3" });
            Assert.False(crash.Runnable);
            Assert.Equal(GpuWave1Codes.GpuOpUnsupported, crash.FallbackReasonCode);

            var emb = module.PlanEmbeddingLaunch(EmbeddingRequest() with { ForceCpu = true, FailureReason = "GPU backend error" });
            Assert.False(emb.Runnable);
            Assert.Equal(GpuWave1Codes.GpuOpUnsupported, emb.FallbackReasonCode);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void Manual_PlanExecution_RejectsWithoutCallingCpuHandler()
    {
        var root = TempRoot("manual-exec");
        try
        {
            CreateRuntime(root);
            var module = Module(Config(enabled: true), new FakeLog(), root);
            Assert.True(module.SetExecutionMode("manual").Ok);

            var plan = module.PlanExecution(new GpuExecutionRequest { Operation = GpuOperations.LlmInference });
            Assert.False(plan.Runnable);
            Assert.Equal(GpuModes.None, plan.EffectiveMode);
            Assert.Equal(GpuBackends.None, plan.SelectedBackend);
            Assert.Equal(GpuWave1Codes.GpuOpUnsupported, plan.FallbackReasonCode);
            Assert.False(plan.FallbackUsed);

            var calls = 0;
            var cpu = new CountingCpuHandler(() => calls++);
            var result = module.Execute(new GpuExecutionRequest { Operation = GpuOperations.LlmInference }, cpu);
            Assert.Equal(GpuExecutionStatuses.Rejected, result.Status);
            Assert.Equal(GpuBackends.None, result.BackendUsed);
            Assert.Equal(0, calls);
            Assert.Equal(GpuWave1Codes.GpuOpUnsupported, result.Plan.FallbackReasonCode);
        }
        finally { SafeDelete(root); }
    }

    private sealed class CountingCpuHandler : IGpuExecutionHandler
    {
        private readonly Action _onExecute;
        public CountingCpuHandler(Action onExecute) => _onExecute = onExecute;
        public string Backend => GpuBackends.Cpu;
        public IReadOnlyList<string> Operations { get; } = new[] { GpuOperations.LlmInference, GpuOperations.Embeddings };
        public GpuExecutionResult Execute(GpuExecutionRequest request, GpuExecutionPlan plan)
        {
            _onExecute();
            return new GpuExecutionResult { Status = GpuExecutionStatuses.Ok, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = plan, Attempts = 1 };
        }
    }

    // ==================== GpuMemoryResidency: повний слід і безпечне вивантаження ====================

    private static GpuResidencyEnvironment Env(ulong deviceBytes = 1000UL * 1024 * 1024, double availRamGb = 8) => new()
    {
        Devices = new[]
        {
            new GpuResidencyDeviceBudget { Name = "Test GPU", TotalBytes = deviceBytes, ReserveBytes = 1, Source = "test", IsGpu = true }
        },
        TotalRamGb = 16, AvailableRamGb = availRamGb, ModelsFootprintGb = 0
    };

    private static GpuResidencyRequest GpuModel(string id, ulong weightsMb, ulong overheadMb, int gpuLayers = 12) => new()
    {
        TaskType = GpuResidencyTaskTypes.Llm, ModelId = id, ModelName = id, Device = "Test GPU", Backend = GpuBackends.Vulkan,
        Mode = GpuModes.Gpu, GpuLayers = gpuLayers, TotalLayers = 12,
        WeightsBytes = weightsMb * 1024 * 1024, OverheadBytes = overheadMb * 1024 * 1024,
        TotalBytes = (weightsMb + overheadMb) * 1024 * 1024, Reason = "test"
    };

    [Fact]
    public void Residency_UsesFullFootprint_NotFileSize()
    {
        var residency = new GpuMemoryResidency(() => Env(), Clock);
        var req = GpuModel("m1", weightsMb: 167, overheadMb: 120);
        var admission = residency.Admit(req);
        Assert.True(admission.Allowed);
        var key = residency.Register(req);
        var snap = residency.Snapshot();
        var model = Assert.Single(snap.Models);
        Assert.Equal(key, model.Key);
        Assert.Equal(167UL * 1024 * 1024, model.WeightsBytes);
        Assert.Equal(120UL * 1024 * 1024, model.OverheadBytes);
        Assert.Equal(287UL * 1024 * 1024, model.TotalBytes);
        Assert.Contains("weights", model.FootprintFormula);
        Assert.Contains("overhead", model.FootprintFormula);
        Assert.Equal(287UL * 1024 * 1024, snap.Budget.UsedByResidentsBytes);
        Assert.Equal(287UL * 1024 * 1024, snap.PeakResidentBytes);
        Assert.Equal(287, (int)Math.Round(snap.PeakVramMb));
    }

    [Fact]
    public void Residency_UnloadRefused_WhileActiveRequest_ThenUnloadsAfterRelease()
    {
        var residency = new GpuMemoryResidency(() => Env(), Clock);
        var handlerCalls = 0;
        residency.RegisterUnloadHandler(GpuResidencyTaskTypes.Llm, (_, _) => { handlerCalls++; return true; });
        var key = residency.Register(GpuModel("m1", 200, 100));

        var lease = residency.BeginRequest(key, "LLM_INFERENCE");
        Assert.NotNull(lease);
        var busy = residency.RequestUnload(key, "тест тиску");
        Assert.False(busy.Unloaded);
        Assert.True(busy.Deferred);
        Assert.Equal(GpuWave1Codes.ModelBusyActiveRequests, busy.ReasonCode);
        Assert.Equal(0, handlerCalls); // ресурси моделі не звільнялися
        var still = Assert.Single(residency.Snapshot().Models);
        Assert.Equal(GpuResidencyStates.Resident, still.State);
        Assert.True(still.Pinned);
        Assert.Equal(1, still.ActiveRequests);
        Assert.Equal(1, residency.Snapshot().UnloadDeferredBusyCount);

        lease!.Dispose();
        var ok = residency.RequestUnload(key, "тест тиску");
        Assert.True(ok.Unloaded);
        Assert.False(ok.Deferred);
        Assert.Equal(GpuWave1Codes.ResidencyUnloaded, ok.ReasonCode);
        Assert.Equal(1, handlerCalls);
        Assert.Empty(residency.Snapshot().Models);
        Assert.Equal(1, residency.Snapshot().UnloadCompletedCount);
    }

    [Fact]
    public void Residency_UnloadRefused_WhileActiveOperation()
    {
        var residency = new GpuMemoryResidency(() => Env(), Clock);
        var handlerCalls = 0;
        residency.RegisterUnloadHandler(GpuResidencyTaskTypes.Embeddings, (_, _) => { handlerCalls++; return true; });
        var req = new GpuResidencyRequest
        {
            TaskType = GpuResidencyTaskTypes.Embeddings, ModelId = "emb-1", Device = "Test GPU", Backend = GpuBackends.Vulkan,
            Mode = GpuModes.Gpu, GpuLayers = 12, TotalLayers = 12,
            WeightsBytes = 160UL * 1024 * 1024, OverheadBytes = 90UL * 1024 * 1024, TotalBytes = 250UL * 1024 * 1024
        };
        var key = residency.Register(req);
        using (var op = residency.BeginOperation(key, "KB_INDEXING"))
        {
            var busy = residency.RequestUnload(key, "тиск");
            Assert.True(busy.Deferred);
            Assert.Equal(0, handlerCalls);
        }
        Assert.True(residency.RequestUnload(key, "тиск").Unloaded);
        Assert.Equal(1, handlerCalls);
    }

    [Fact]
    public void Residency_Pressure_EvictsOnlyIdleLru_KeepsBusy()
    {
        var residency = new GpuMemoryResidency(() => Env(1000UL * 1024 * 1024), Clock);
        var evicted = new List<string>();
        residency.RegisterUnloadHandler(GpuResidencyTaskTypes.Llm, (key, _) => { evicted.Add(key); return true; });
        var keyA = residency.Register(GpuModel("A", 400, 0));
        var keyB = residency.Register(GpuModel("B", 400, 0));
        var leaseB = residency.BeginRequest(keyB, "LLM_INFERENCE");
        Assert.NotNull(leaseB);

        // C (400 МБ) не вміщується (800 + 400 > 1000): вивантажується лише простоююча A, зайнята B — ні.
        var admission = residency.Admit(GpuModel("C", 400, 0));
        Assert.True(admission.Allowed);
        Assert.Contains(keyA, admission.EvictedKeys);
        Assert.Contains(keyB, admission.BusyKeys);
        Assert.DoesNotContain(keyB, evicted);
        var models = residency.Snapshot().Models;
        Assert.DoesNotContain(models, m => m.Key == keyA);
        var b = models.Single(m => m.Key == keyB);
        Assert.True(b.Pinned);
        Assert.Equal(1, b.ActiveRequests);
        leaseB!.Dispose();
    }

    [Fact]
    public void Residency_Pressure_AllBusy_RejectsWithoutTouchingBusy()
    {
        var residency = new GpuMemoryResidency(() => Env(1000UL * 1024 * 1024), Clock);
        var handlerCalls = 0;
        residency.RegisterUnloadHandler(GpuResidencyTaskTypes.Llm, (_, _) => { handlerCalls++; return true; });
        var keyA = residency.Register(GpuModel("A", 500, 0));
        var keyB = residency.Register(GpuModel("B", 500, 0));
        var leaseA = residency.BeginRequest(keyA, "LLM_INFERENCE");
        var leaseB = residency.BeginRequest(keyB, "LLM_INFERENCE");
        try
        {
            var admission = residency.Admit(GpuModel("C", 300, 0));
            Assert.False(admission.Allowed);
            Assert.Equal(GpuWave1Codes.ResidencyInsufficientBudget, admission.ReasonCode);
            Assert.Equal(0, handlerCalls);
            Assert.Contains(keyA, admission.BusyKeys);
            Assert.Contains(keyB, admission.BusyKeys);
            Assert.Equal(2, residency.Snapshot().Models.Count);
            Assert.Equal(2, residency.Snapshot().UnloadDeferredBusyCount);
        }
        finally
        {
            leaseA!.Dispose();
            leaseB!.Dispose();
        }
    }

    [Fact]
    public async Task Residency_NewRequestDuringUnloading_RevivesModel_UnloadDeferred()
    {
        var residency = new GpuMemoryResidency(() => Env(), Clock);
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        residency.RegisterUnloadHandler(GpuResidencyTaskTypes.Llm, (_, _) =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            return false; // обробник відмовляє: модель зайнята
        });
        var key = residency.Register(GpuModel("m1", 100, 50));

        var unloadTask = Task.Run(() => residency.RequestUnload(key, "тиск"));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        // Поки триває спроба вивантаження, надходить новий запит: він повертає модель у RESIDENT і pin.
        var lease = residency.BeginRequest(key, "LLM_INFERENCE");
        Assert.NotNull(lease);
        release.Set();
        var result = await unloadTask;
        Assert.False(result.Unloaded);
        Assert.True(result.Deferred);
        var model = Assert.Single(residency.Snapshot().Models);
        Assert.Equal(GpuResidencyStates.Resident, model.State);
        Assert.True(model.Pinned);
        Assert.Equal(1, model.ActiveRequests);
        lease!.Dispose();
        release.Dispose();
        entered.Dispose();
    }

    [Fact]
    public void Residency_ReleaseIdle_SkipsPinnedModels()
    {
        var residency = new GpuMemoryResidency(() => Env(), Clock);
        residency.RegisterUnloadHandler(GpuResidencyTaskTypes.Llm, (_, _) => true);
        var idle = residency.Register(GpuModel("idle", 100, 0));
        var busy = residency.Register(GpuModel("busy", 100, 0));
        using var lease = residency.BeginRequest(busy, "LLM_INFERENCE");
        var released = residency.ReleaseIdle("тиск пам'яті");
        Assert.Equal(1, released);
        var remaining = Assert.Single(residency.Snapshot().Models);
        Assert.Equal(busy, remaining.Key);
        Assert.DoesNotContain(residency.Snapshot().Models, m => m.Key == idle);
    }

    [Fact]
    public void Module_ResidencyCoordinator_RefusesUnloadWhileActive_AndJournalHasRequiredFields()
    {
        var root = TempRoot("module-residency");
        try
        {
            var module = Module(Config(enabled: true), new FakeLog(), root);
            Assert.True(module.SetExecutionMode("auto").Ok);
            var unloadCalls = 0;
            module.RegisterResidencyUnloadHandler(GpuResidencyTaskTypes.Llm, (_, _) => { unloadCalls++; return true; });
            var key = module.Register(GpuResidencyFootprint.ForLlm("m1", "TestModel", "CPU", GpuBackends.Cpu, GpuModes.Cpu, 0, 12, 500_000_000, null));

            using (var lease = module.BeginRequest(key, "LLM_INFERENCE"))
            {
                Assert.NotNull(lease);
                var busy = module.RequestUnload(key, "тиск");
                Assert.True(busy.Deferred);
                Assert.Equal(GpuWave1Codes.ModelBusyActiveRequests, busy.ReasonCode);
                Assert.Equal(0, unloadCalls);
                var report = module.GetWorkloadsReport();
                Assert.Equal(1, report.ActiveInteractive);
                Assert.Equal(GpuTaskTypes.Llm, report.Active.Single().TaskType);
                Assert.Equal(GpuWorkloadPriorities.Interactive, report.Active.Single().Priority);
            }
            // Після завершення запиту модель вільна: вивантаження дозволено.
            Assert.True(module.RequestUnload(key, "тиск").Unloaded);
            Assert.Equal(1, unloadCalls);

            var reportAfter = module.GetWorkloadsReport();
            Assert.Equal(0, reportAfter.ActiveInteractive);
            var decision = reportAfter.RecentDecisions.FirstOrDefault(d => d.TaskType == GpuTaskTypes.Llm && d.Operation == "LLM_INFERENCE" && d.Status == GpuWorkloadStates.Completed);
            Assert.NotNull(decision);
            Assert.False(string.IsNullOrEmpty(decision!.SelectionSource));
            Assert.False(string.IsNullOrEmpty(decision.RequestedMode));
            Assert.False(string.IsNullOrEmpty(decision.EffectiveState));
            Assert.Equal("CPU", decision.Device);
            Assert.Equal(GpuBackends.Cpu, decision.Backend);
            Assert.True(decision.DurationMs >= 0);
            Assert.True(decision.PeakRamMb >= 0);
            Assert.True(decision.PeakVramMb >= 0);
        }
        finally { SafeDelete(root); }
    }

    [Fact]
    public void WorkloadManager_OperationRegistry_ActiveAndContractOnly()
    {
        var active = GpuWorkloadManager.OperationRegistry.Where(o => o.Status == GpuOperationRegistryStatuses.Active).Select(o => o.TaskType).Distinct().ToList();
        Assert.Contains(GpuTaskTypes.Llm, active);
        Assert.Contains(GpuTaskTypes.Embeddings, active);
        foreach (var contract in new[] { GpuTaskTypes.Vector, GpuTaskTypes.Image, GpuTaskTypes.Audio })
        {
            var entries = GpuWorkloadManager.OperationRegistry.Where(o => o.TaskType == contract).ToList();
            Assert.NotEmpty(entries);
            Assert.All(entries, e => Assert.Equal(GpuOperationRegistryStatuses.ContractOnly, e.Status));
            Assert.All(entries, e => Assert.Equal("", e.GpuHandler));
        }
    }

    // ==================== Парне порівняння p95 ====================

    private static GpuPairedProfile PairedProfile() => new()
    {
        ProfileId = "interactive-fixed-v1", ModelId = "models/Qwen3.5-0.8B-Q4_K_M.gguf", Quantization = "Q4_K_M",
        ContextSize = 512, Threads = 4, Backend = GpuBackends.Cpu, GpuLayers = 0, KvCacheType = "AUTO",
        LoadScenario = "interactive-chat-short", Prompt = "Say hello in one short sentence.", MaxTokens = 16,
        WarmupRequests = 1, MeasuredRequests = 5, BackgroundLoad = "embeddings-gpu",
        BackgroundModelId = "models/embeddinggemma-2-UD-Q4_K_XL.gguf", BackgroundGpuLayers = 99, BackgroundIterations = 40
    };

    [Fact]
    public void Paired_IdenticalProfiles_ComputesP95_DeviationAndPass()
    {
        var profile = PairedProfile();
        var data = new GpuPairedRunData
        {
            BaselineProfile = profile,
            TreatmentProfile = profile with { },
            BaselineLatencyMs = new[] { 100.0, 110.0, 120.0, 130.0, 140.0 },
            TreatmentLatencyMs = new[] { 105.0, 115.0, 125.0, 135.0, 145.0 },
            PeakRamMb = 512.5, PeakVramMb = 320.0, LimitPercent = 25
        };
        var report = GpuPairedComparison.Compare(data, Clock);

        Assert.Equal(GpuPairedStatuses.Pass, report.Status);
        Assert.Equal(GpuWave1Codes.PairedWithinLimit, report.ReasonCode);
        Assert.True(report.ProfilesMatch);
        Assert.Empty(report.MismatchedComponents);
        Assert.Equal(profile.Fingerprint, report.ProfileFingerprint);
        Assert.Equal(140.0, report.Baseline.P95Ms);
        Assert.Equal(145.0, report.Treatment.P95Ms);
        Assert.Equal(5.0, report.DeltaP95Ms);
        Assert.Equal(3.57, report.DeltaP95Percent);
        Assert.Equal(0, report.BaselineTimeouts + report.TreatmentTimeouts);
        Assert.False(report.SwapDetected);
        Assert.Empty(report.OrphanProcesses);
        Assert.Equal(512.5, report.PeakRamMb);
        Assert.Equal(320.0, report.PeakVramMb);
        Assert.Contains(report.Notes, n => n.Contains("відхилення"));
        Assert.Contains(report.Notes, n => n.Contains("своп"));
    }

    [Fact]
    public void Paired_ProfileMismatch_IsInvalid_NoDegradationVerdict()
    {
        var baseline = PairedProfile();
        var cases = new (GpuPairedProfile Treatment, string Component)[]
        {
            (baseline with { ModelId = "models/other-model.gguf" }, "model"),
            (baseline with { ContextSize = 1024 }, "contextSize"),
            (baseline with { Prompt = "Another prompt" }, "prompt"),
            (baseline with { BackgroundLoad = "llm-gpu" }, "backgroundLoad"),
            (baseline with { MeasuredRequests = 10 }, "measuredRequests"),
            (baseline with { Quantization = "Q8_0" }, "quantization"),
            (baseline with { GpuLayers = 12 }, "gpuLayers")
        };
        foreach (var (treatment, component) in cases)
        {
            Assert.NotEqual(baseline.Fingerprint, treatment.Fingerprint);
            var report = GpuPairedComparison.Compare(new GpuPairedRunData
            {
                BaselineProfile = baseline, TreatmentProfile = treatment,
                BaselineLatencyMs = new[] { 100.0, 110.0, 120.0 }, TreatmentLatencyMs = new[] { 300.0, 310.0, 320.0 },
                LimitPercent = 25
            }, Clock);
            Assert.Equal(GpuPairedStatuses.Invalid, report.Status);
            Assert.Equal(GpuWave1Codes.PairedProfileMismatch, report.ReasonCode);
            Assert.False(report.ProfilesMatch);
            Assert.Contains(component, report.MismatchedComponents);
            Assert.Contains("недостовірне", report.Reason);
            Assert.DoesNotContain("перевищує ліміт", report.Reason);
        }
    }

    [Fact]
    public void Paired_Timeouts_Swap_Orphans_AndDegradation_AreRecorded()
    {
        var profile = PairedProfile();
        GpuPairedComparisonReport Compare(GpuPairedRunData d) => GpuPairedComparison.Compare(d, Clock);
        GpuPairedRunData Base() => new()
        {
            BaselineProfile = profile, TreatmentProfile = profile,
            BaselineLatencyMs = new[] { 100.0, 110.0, 120.0 }, TreatmentLatencyMs = new[] { 105.0, 115.0, 125.0 }, LimitPercent = 25
        };

        var timeout = Compare(Base() with { TreatmentTimeouts = 1 });
        Assert.Equal(GpuPairedStatuses.Degraded, timeout.Status);
        Assert.Equal(GpuWave1Codes.PairedTimeout, timeout.ReasonCode);
        Assert.Contains("тайм-аути", timeout.Reason);

        var swap = Compare(Base() with { SwapDetected = true, SwapDetail = "мін. вільно RAM 120 МБ" });
        Assert.Equal(GpuPairedStatuses.Degraded, swap.Status);
        Assert.Equal(GpuWave1Codes.PairedSwapDetected, swap.ReasonCode);
        Assert.Contains("своп", swap.Reason);

        var orphans = Compare(Base() with { OrphanProcesses = new[] { "llama-server(pid=1234)" } });
        Assert.Equal(GpuPairedStatuses.Degraded, orphans.Status);
        Assert.Equal(GpuWave1Codes.PairedOrphanProcesses, orphans.ReasonCode);
        Assert.Contains("сирітські", orphans.Reason);

        var degraded = Compare(Base() with { TreatmentLatencyMs = new[] { 150.0, 160.0, 170.0 } });
        Assert.Equal(GpuPairedStatuses.Degraded, degraded.Status);
        Assert.Equal(GpuWave1Codes.PairedDegraded, degraded.ReasonCode);
        Assert.True(degraded.DeltaP95Percent > 25);
        Assert.Contains("перевищує ліміт", degraded.Reason);
        Assert.Contains(degraded.DeltaP95Percent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), degraded.Reason);

        var incomplete = Compare(Base() with { IncompleteReasonCode = "PAIRED_BACKGROUND_LOAD_UNAVAILABLE", IncompleteReason = "фон не запустився" });
        Assert.Equal(GpuPairedStatuses.Incomplete, incomplete.Status);
        Assert.Equal("PAIRED_BACKGROUND_LOAD_UNAVAILABLE", incomplete.ReasonCode);
    }

    [Fact]
    public void Paired_Stats_NearestRank()
    {
        var stats = GpuLatencyStatistics.Compute(new[] { 100.0, 10.0, 90.0, 20.0, 80.0, 30.0, 70.0, 40.0, 60.0, 50.0 });
        Assert.Equal(10, stats.Count);
        Assert.Equal(10.0, stats.MinMs);
        Assert.Equal(100.0, stats.MaxMs);
        Assert.Equal(55.0, stats.MeanMs);
        Assert.Equal(50.0, stats.P50Ms);
        Assert.Equal(100.0, stats.P95Ms);

        var single = GpuLatencyStatistics.Compute(new[] { 42.0 });
        Assert.Equal(42.0, single.P50Ms);
        Assert.Equal(42.0, single.P95Ms);

        Assert.Equal(0, GpuLatencyStatistics.Compute(Array.Empty<double>()).Count);
    }

    // ==================== CLI / WEB контракт ====================

    [Fact]
    public void Command_Wave1Mode_Devices_Workloads_Memory_Report_P95()
    {
        using var ws = new TestWorkspace("wave1-cmd");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
        var baseConfigPath = Path.Combine(ws.Root, "config", "nomad.json");
        var baseBefore = File.ReadAllText(baseConfigPath);
        var localPath = Path.Combine(ws.Root, "config", "nomad.local.json");

        var mode = app.ChatService.ExecuteCommand(null, "/gpu mode");
        Assert.Equal("gpu_mode", mode.Action);
        Assert.False(mode.IsError);
        Assert.Contains("NOMAD GPU ENGINE — режим обчислення (GPU-03)", mode.Text);
        Assert.Contains("NOMAD GPU ENGINE — режим виконання (Wave 1: BASIC / AUTO / MANUAL)", mode.Text);
        Assert.Contains("Режим виконання (Wave 1): BASIC", mode.Text);
        Assert.Contains("AUTO_DETECT", mode.Text);

        var setBasic = app.ChatService.ExecuteCommand(null, "/gpu mode basic");
        Assert.Equal("gpu_mode", setBasic.Action);
        Assert.False(setBasic.IsError);
        Assert.Contains("Режим виконання Wave 1 змінено: BASIC → BASIC", setBasic.Text);
        Assert.Contains("USER_SELECTED", setBasic.Text);
        Assert.Contains("gpuEngine.executionMode=BASIC", setBasic.Text);
        using (var doc = JsonDocument.Parse(File.ReadAllText(localPath)))
        {
            Assert.Equal("BASIC", doc.RootElement.GetProperty("gpuEngine").GetProperty("executionMode").GetString());
            Assert.Equal("USER_SELECTED", doc.RootElement.GetProperty("gpuEngine").GetProperty("selectionSource").GetString());
        }
        Assert.Equal(baseBefore, File.ReadAllText(baseConfigPath));

        var setAuto = app.ChatService.ExecuteCommand(null, "/gpu mode auto");
        Assert.False(setAuto.IsError);
        Assert.Contains("Режим виконання Wave 1 змінено: BASIC → AUTO", setAuto.Text);
        Assert.Contains("Режим GPU ENGINE змінено: CPU → AUTO.", setAuto.Text);
        Assert.Contains("Фактичний режим: CPU — DISABLED: gpuEngine.enabled=false", setAuto.Text);
        using (var doc = JsonDocument.Parse(File.ReadAllText(localPath)))
        {
            Assert.Equal("AUTO", doc.RootElement.GetProperty("gpuEngine").GetProperty("executionMode").GetString());
            Assert.Equal("USER_SELECTED", doc.RootElement.GetProperty("gpuEngine").GetProperty("selectionSource").GetString());
        }

        var setManual = app.ChatService.ExecuteCommand(null, "/gpu mode manual");
        Assert.False(setManual.IsError);
        Assert.Contains("Режим виконання Wave 1 змінено: AUTO → MANUAL", setManual.Text);
        using (var doc = JsonDocument.Parse(File.ReadAllText(localPath)))
        {
            Assert.Equal("MANUAL", doc.RootElement.GetProperty("gpuEngine").GetProperty("executionMode").GetString());
            Assert.Equal("GPU", doc.RootElement.GetProperty("gpuEngine").GetProperty("mode").GetString());
        }

        var status = app.ChatService.ExecuteCommand(null, "/gpu status");
        Assert.Equal("gpu_status", status.Action);
        Assert.Contains("NOMAD GPU ENGINE — Wave 1: режим виконання та резидентної пам'яті", status.Text);
        Assert.Contains("Режим виконання (Wave 1): MANUAL", status.Text);
        Assert.Contains("LLM: MANUAL →", status.Text);
        Assert.Contains("EMBEDDINGS: MANUAL →", status.Text);

        var devices = app.ChatService.ExecuteCommand(null, "/gpu devices");
        Assert.Equal("gpu_devices", devices.Action);
        Assert.Contains("NOMAD GPU ENGINE — пристрої (Wave 1)", devices.Text);
        var workloads = app.ChatService.ExecuteCommand(null, "/gpu workloads");
        Assert.Equal("gpu_workloads", workloads.Action);
        Assert.Contains("NOMAD GPU ENGINE — задачі та журнал рішень (Wave 1)", workloads.Text);
        Assert.Contains("LLM / LLM_INFERENCE: ACTIVE", workloads.Text);
        Assert.Contains("VECTOR / VECTOR_SEARCH: CONTRACT_ONLY", workloads.Text);
        var memory = app.ChatService.ExecuteCommand(null, "/gpu memory");
        Assert.Equal("gpu_memory", memory.Action);
        Assert.Contains("NOMAD GPU ENGINE — резидентна пам'ять (Wave 1: GpuMemoryResidency)", memory.Text);
        var opportunity = app.ChatService.ExecuteCommand(null, "/gpu opportunity");
        Assert.Equal("gpu_opportunity", opportunity.Action);
        Assert.Contains("GPU Opportunity Detection", opportunity.Text);

        var p95None = app.ChatService.ExecuteCommand(null, "/gpu p95");
        Assert.Equal("gpu_p95", p95None.Action);
        Assert.Contains("Парне порівняння p95 ще не виконувалося", p95None.Text);
        var p95Bad = app.ChatService.ExecuteCommand(null, "/gpu p95 bad");
        Assert.True(p95Bad.IsError);
        Assert.Equal("gpu_p95_usage", p95Bad.Action);

        var report = app.ChatService.ExecuteCommand(null, "/gpu report");
        Assert.Equal("gpu_report", report.Action);
        Assert.False(report.IsError);
        Assert.Contains("Звіт про обладнання збережено: GPU/Reports/hardware-", report.Text);
        Assert.Contains("Звіт Wave 1 збережено: GPU/Reports/wave1-", report.Text);
        Assert.Single(Directory.GetFiles(Path.Combine(ws.Root, "GPU", "Reports"), "wave1-*.json"));

        var help = app.ChatService.ExecuteCommand(null, "/gpu help");
        Assert.Contains("/gpu devices", help.Text);
        Assert.Contains("/gpu workloads", help.Text);
        Assert.Contains("/gpu memory", help.Text);
        Assert.Contains("/gpu p95", help.Text);
        Assert.Contains("/gpu mode basic|auto|manual", help.Text);
    }

    [Fact]
    public void WebUi_ContainsGpuTabAndWave1Controls()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "nomad.root"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var html = File.ReadAllText(Path.Combine(dir!.FullName, "web", "index.html"));
        Assert.Contains("data-tab=\"gpu\"", html);
        Assert.Contains("id=\"view-gpu\"", html);
        Assert.Contains("id=\"gpuModeBasic\"", html);
        Assert.Contains("id=\"gpuModeAuto\"", html);
        Assert.Contains("id=\"gpuModeManual\"", html);
        Assert.Contains("data-gpu-mode=\"BASIC\"", html);
        Assert.Contains("data-gpu-mode=\"AUTO\"", html);
        Assert.Contains("data-gpu-mode=\"MANUAL\"", html);
        Assert.Contains("/api/gpu/status", html);
        Assert.Contains("/api/gpu/mode", html);
        Assert.Contains("id=\"gpuTaskBody\"", html);
        Assert.Contains("id=\"gpuDevicesBox\"", html);
        Assert.Contains("id=\"gpuMemoryBody\"", html);
        Assert.Contains("id=\"gpuDecisionBody\"", html);
        Assert.Contains("id=\"gpuPairedBox\"", html);
        Assert.Contains("gpuSelectionSource", html);
        Assert.Contains("gpuAutoDetect", html);
        Assert.Contains("gpuUserSelected", html);
    }
}
