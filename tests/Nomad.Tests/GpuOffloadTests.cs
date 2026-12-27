using System.Text;
using System.Text.Json;
using Nomad.Ai;
using Nomad.Api;
using Nomad.Chat.Gpu;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;

namespace Nomad.Tests;

/// <summary>
/// GPU-04: NOMAD GPU ENGINE — LLM GPU Offloading. Перевіряються: контроль пам'яті та розрахунок gpuLayers,
/// вибір сумісного GPU-runtime llama.cpp, планувальник режимів/fallback, аргументи запуску llama-server,
/// інтеграція GpuModule.PlanLlmLaunch зі станом GPU ENGINE і виклик планувальника з LocalAiService.
/// </summary>
public sealed class GpuOffloadTests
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
        public GpuHardwareReport Detect() => new()
        {
            GeneratedAt = "2026-12-27T10:00:00.0000000+02:00",
            Platform = "Windows test",
            DetectionStatus = GpuDetectionStatuses.Detected,
            DetectionDetail = "Виявлено графічних адаптерів: 1.",
            Source = "fake-source",
            Devices = new[] { new GpuDeviceInfo { Index = 1, Name = "Test GPU", VendorId = "8086", DeviceId = "0412" } }
        };
    }

    private sealed class FakeProbe : IGpuApiProbe
    {
        private readonly Func<GpuApiProbeOutcome> _probe;
        public string Backend { get; }
        public FakeProbe(string backend, Func<GpuApiProbeOutcome> probe) { Backend = backend; _probe = probe; }
        public GpuApiProbeOutcome Probe() => _probe();
    }

    private sealed class FakePlanner : ILlmGpuOffloadPlanner
    {
        public LlmGpuOffloadRequest? LastRequest;
        public int Calls;
        private readonly Func<LlmGpuOffloadRequest, LlmGpuLaunchPlan> _plan;
        public FakePlanner(Func<LlmGpuOffloadRequest, LlmGpuLaunchPlan> plan) => _plan = plan;
        public LlmGpuLaunchPlan PlanLlmLaunch(LlmGpuOffloadRequest request)
        {
            Calls++;
            LastRequest = request;
            return _plan(request);
        }
    }

    private static readonly Func<DateTimeOffset> Clock = () => new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.FromHours(2));

    private static GpuExecutionPolicy Policy(bool enabled = true, string mode = GpuModes.Gpu, string preferredBackend = GpuBackends.Auto,
        string preferredDevice = "AUTO", bool cpuFallback = true, bool allowExperimental = false, string gpuLayers = "AUTO",
        string kvCacheType = "AUTO") => new()
    {
        Enabled = enabled, ConfiguredMode = mode, PreferredBackend = preferredBackend, PreferredDevice = preferredDevice,
        CpuFallback = cpuFallback, AllowExperimental = allowExperimental, GpuLayers = gpuLayers, KvCacheType = kvCacheType
    };

    private static GpuApiDevice GpuDevice(string name = "Test GPU", ulong? memory = 4294967296UL, string type = GpuDeviceTypes.Discrete) => new()
    {
        Name = name, Vendor = "Test Vendor", DeviceType = type, ApiVersion = "Vulkan 1.2", DriverVersion = "1.0.0",
        MemoryBytes = memory, Source = "fake:device"
    };

    private static GpuBackendInfo Backend(string name, string status, string apiStatus, string reason = "", params GpuApiDevice[] devices) => new()
    {
        Backend = name, DisplayName = GpuBackendManager.DisplayName(name), SupportStatus = status, Reason = reason,
        Devices = devices, ApiStatus = apiStatus,
        LibraryName = name == GpuBackends.Cpu ? "NOMAD CPU engine" : "fake",
        LibraryStatus = name == GpuBackends.Cpu ? GpuLibraryStatuses.Present : GpuLibraryStatuses.Present
    };

    private static GpuBackendDiscoveryReport Report(params GpuBackendInfo[] backends)
    {
        var entries = new List<GpuOperationSupport>();
        foreach (var b in backends)
            foreach (var op in GpuOperations.All)
                entries.Add(new GpuOperationSupport { Backend = b.Backend, Operation = op, Status = b.SupportStatus, Reason = b.Reason });
        return new GpuBackendDiscoveryReport
        {
            PreferredBackend = GpuBackends.Auto, SelectedBackend = GpuBackends.Cpu, Backends = backends,
            Matrix = new GpuCompatibilityMatrix { Entries = entries }
        };
    }

    private static GpuBackendDiscoveryReport VulkanReport(ulong? deviceMemory = 4294967296UL, string deviceType = GpuDeviceTypes.Discrete) => Report(
        Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported, GpuApiStatuses.NotApplicable, "обов'язковий CPU backend."),
        Backend(GpuBackends.Vulkan, GpuSupportStatuses.Unsupported, GpuApiStatuses.Available,
            "API Vulkan доступний, але виконання обчислень у GPU-02 не реалізовано (GPU-04+).", GpuDevice(memory: deviceMemory, type: deviceType)),
        Backend(GpuBackends.Cuda, GpuSupportStatuses.NoDriver, GpuApiStatuses.NoDriver, "nvcuda.dll не знайдена."));

    private static GpuLlmRuntimeMatch RuntimeMatch(string backend, string root) => new()
    {
        Backend = backend,
        RuntimeExe = Path.Combine(root, "engines", "llama.cpp", "test-gpu", "llama-server.exe"),
        Library = "ggml-vulkan.dll",
        Evidence = new[] { "runtime: llama-server.exe", "бібліотека backend: ggml-vulkan.dll" }
    };

    private static Dictionary<string, GpuLlmRuntimeMatch> Matches(params GpuLlmRuntimeMatch[] items) =>
        items.ToDictionary(m => m.Backend, m => m, StringComparer.OrdinalIgnoreCase);

    private static LlmGpuOffloadRequest Request(int? layers = 12, int? embedding = 512, int context = 2048,
        long modelSize = 500_000_000, string mode = GpuModes.Gpu, string? gpuLayers = null, string? kv = null,
        bool forceCpu = false, string? failure = null, ulong? availableRamBytes = null) => new()
    {
        Operation = GpuOperations.LlmInference,
        ModelId = "test-model",
        ModelName = "Test Mini",
        ModelPath = @"C:\models\test.gguf",
        ModelFormat = "GGUF",
        Quantization = "Q4_K_M",
        Architecture = "llama",
        LayerCount = layers,
        EmbeddingLength = embedding,
        ContextSize = context,
        ModelSizeBytes = modelSize,
        AvailableRamBytes = availableRamBytes,
        RuntimePath = @"C:\models\runtime\llama-server.exe",
        RequestedMode = mode,
        GpuLayers = gpuLayers,
        KvCacheType = kv,
        ForceCpu = forceCpu,
        FailureReason = failure
    };

    // ==================== контроль пам'яті ====================

    [Fact]
    public void MemoryPlanner_Auto_FitsAllLayers_WhenBudgetIsSufficient()
    {
        var plan = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = 12, EmbeddingLength = 512, ModelSizeBytes = 500_000_000, ContextSize = 2048,
            DeviceMemoryBytes = 4294967296UL, GpuLayersSetting = "AUTO", KvCacheType = "AUTO"
        });

        Assert.True(plan.Ok);
        Assert.Equal(LlmGpuFallbackCodes.None, plan.Code);
        Assert.Equal(12, plan.GpuLayers);
        Assert.Equal(12, plan.TotalLayers);
        Assert.Equal("AUTO", plan.KvCacheType);
        Assert.NotNull(plan.BudgetBytes);
        Assert.True(plan.EstimatedBytes > 0);
        Assert.Contains(plan.Notes, n => n.Contains("повний offload"));
    }

    [Fact]
    public void MemoryPlanner_Auto_PartiallyOffloads_WhenBudgetIsSmall()
    {
        var plan = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = 12, EmbeddingLength = 512, ModelSizeBytes = 500_000_000, ContextSize = 2048,
            DeviceMemoryBytes = 600UL * 1024 * 1024, GpuLayersSetting = "AUTO", KvCacheType = "f16"
        });

        Assert.True(plan.Ok);
        Assert.InRange(plan.GpuLayers, 1, 11);
        Assert.Equal(12, plan.TotalLayers);
        Assert.Equal("f16", plan.KvCacheType);
        Assert.Contains(plan.Notes, n => n.Contains("частковий offload"));
    }

    [Fact]
    public void MemoryPlanner_InsufficientMemory_ReturnsExplicitCode()
    {
        var plan = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = 24, EmbeddingLength = 2048, ModelSizeBytes = 4_000_000_000, ContextSize = 8192,
            DeviceMemoryBytes = 128UL * 1024 * 1024, GpuLayersSetting = "AUTO", KvCacheType = "f16"
        });

        Assert.False(plan.Ok);
        Assert.Equal(LlmGpuFallbackCodes.InsufficientGpuMemory, plan.Code);
        Assert.Equal(0, plan.GpuLayers);
        Assert.Contains("менший за службові буфери", plan.Reason);
    }

    [Fact]
    public void MemoryPlanner_ManualLayers_IsClampedAndUnverifiedWhenBudgetUnknown()
    {
        var clamped = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = 12, EmbeddingLength = 512, ModelSizeBytes = 500_000_000, ContextSize = 2048,
            DeviceMemoryBytes = 600UL * 1024 * 1024, GpuLayersSetting = "50", KvCacheType = "AUTO"
        });
        Assert.True(clamped.Ok);
        Assert.InRange(clamped.GpuLayers, 1, 11);
        Assert.Contains(clamped.Notes, n => n.Contains("перевищує"));

        var unknownBudget = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = 12, EmbeddingLength = 512, ModelSizeBytes = 500_000_000, ContextSize = 2048,
            DeviceMemoryBytes = null, GpuLayersSetting = "8", KvCacheType = "AUTO"
        });
        Assert.True(unknownBudget.Ok);
        Assert.Equal(8, unknownBudget.GpuLayers);
        Assert.Contains(unknownBudget.Notes, n => n.Contains("не перевірено"));
    }

    [Fact]
    public void MemoryPlanner_HandlesZeroUnknownLayersUnknownMemoryAndKvCache()
    {
        var zero = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = 12, EmbeddingLength = 512, ModelSizeBytes = 500_000_000, ContextSize = 2048,
            DeviceMemoryBytes = 4294967296UL, GpuLayersSetting = "0"
        });
        Assert.False(zero.Ok);
        Assert.Equal(LlmGpuFallbackCodes.GpuLayersZero, zero.Code);

        var unknownLayers = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = null, EmbeddingLength = 512, ModelSizeBytes = 500_000_000, ContextSize = 2048,
            DeviceMemoryBytes = 4294967296UL, GpuLayersSetting = "AUTO"
        });
        Assert.False(unknownLayers.Ok);
        Assert.Equal(LlmGpuFallbackCodes.LayerCountUnknown, unknownLayers.Code);

        var unknownMemory = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = 12, EmbeddingLength = 512, ModelSizeBytes = 500_000_000, ContextSize = 2048,
            DeviceMemoryBytes = null, GpuLayersSetting = "AUTO"
        });
        Assert.False(unknownMemory.Ok);
        Assert.Equal(LlmGpuFallbackCodes.InsufficientGpuMemory, unknownMemory.Code);

        var badKv = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = 12, EmbeddingLength = 512, ModelSizeBytes = 500_000_000, ContextSize = 2048,
            DeviceMemoryBytes = 4294967296UL, GpuLayersSetting = "AUTO", KvCacheType = "q2_magic"
        });
        Assert.True(badKv.Ok);
        Assert.Equal("AUTO", badKv.KvCacheType);
        Assert.Contains(badKv.Notes, n => n.Contains("невідомий"));
        Assert.Equal("q8_0", GpuLlmMemoryPlanner.NormalizeKvCacheType("Q8_0"));
    }

    [Fact]
    public void MemoryPlanner_IntegratedGpu_UsesSharedRamBudget()
    {
        var plan = GpuLlmMemoryPlanner.Plan(new GpuLlmMemoryInput
        {
            LayerCount = 12, EmbeddingLength = 512, ModelSizeBytes = 500_000_000, ContextSize = 2048,
            DeviceMemoryBytes = 8UL * 1024 * 1024 * 1024, Integrated = true,
            AvailableRamBytes = 600UL * 1024 * 1024, GpuLayersSetting = "AUTO"
        });

        Assert.True(plan.Ok);
        Assert.InRange(plan.GpuLayers, 1, 11);
        Assert.Contains(plan.Notes, n => n.Contains("інтегрований GPU"));
        Assert.True(plan.BudgetBytes < 600UL * 1024 * 1024);
    }

    // ==================== пошук сумісного GPU-runtime ====================

    [Fact]
    public void RuntimeLocator_FindsPortableGpuRuntime_AndRejectsCpuOnlyRuntime()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu04-locator-" + Guid.NewGuid().ToString("N"));
        try
        {
            var exe = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
            var cpuDir = Path.Combine(root, "engines", "llama.cpp", "b13368-cpu-x64");
            var gpuDir = Path.Combine(root, "engines", "llama.cpp", "b13368-vulkan-x64");
            Directory.CreateDirectory(cpuDir);
            Directory.CreateDirectory(gpuDir);
            File.WriteAllText(Path.Combine(cpuDir, exe), "cpu");
            File.WriteAllText(Path.Combine(gpuDir, exe), "gpu");
            File.WriteAllText(Path.Combine(gpuDir, "ggml-vulkan.dll"), "lib");

            // CPU-runtime не має бібліотеки Vulkan — шукається сусідній GPU-збірці у portable-корені.
            var found = GpuLlmRuntimeLocator.FindForBackend(GpuBackends.Vulkan, Path.Combine(cpuDir, exe), root);
            Assert.NotNull(found);
            Assert.Equal(Path.GetFullPath(Path.Combine(gpuDir, exe)), Path.GetFullPath(found!.RuntimeExe));
            // Без GPU-збірки в корені сумісний runtime не знаходиться.
            Assert.Null(GpuLlmRuntimeLocator.FindForBackend(GpuBackends.Vulkan, null, Path.Combine(root, "empty-root")));
            var foundByRoot = GpuLlmRuntimeLocator.FindForBackend(GpuBackends.Vulkan, null, root);
            Assert.NotNull(foundByRoot);
            Assert.Equal(GpuBackends.Vulkan, found!.Backend);
            Assert.Equal(Path.GetFullPath(Path.Combine(gpuDir, exe)), Path.GetFullPath(found.RuntimeExe));
            Assert.Equal("ggml-vulkan.dll", found.Library);
            Assert.Contains(found.Evidence, e => e.Contains("ggml-vulkan.dll"));

            Assert.Null(GpuLlmRuntimeLocator.FindForBackend(GpuBackends.Cuda, Path.Combine(cpuDir, exe), root));
            Assert.Null(GpuLlmRuntimeLocator.FindForBackend(GpuBackends.Cpu, null, root));
            Assert.Contains("ggml-cuda.dll", GpuLlmRuntimeLocator.LibraryNames(GpuBackends.Cuda));
            Assert.Contains("ggml-opencl.dll", GpuLlmRuntimeLocator.LibraryNames(GpuBackends.OpenCl));
            Assert.Contains("ggml-sycl.dll", GpuLlmRuntimeLocator.LibraryNames(GpuBackends.Sycl));

            // Бажаний runtime (той, що обрав LLM Engine) перевіряється першим.
            var preferred = Path.Combine(gpuDir, exe);
            var direct = GpuLlmRuntimeLocator.FindForBackend(GpuBackends.Vulkan, preferred, null);
            Assert.NotNull(direct);
            Assert.Equal(Path.GetFullPath(preferred), Path.GetFullPath(direct!.RuntimeExe));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* тимчасовий каталог */ }
        }
    }

    // ==================== планувальник LLM ====================

    [Fact]
    public void Planner_CpuMode_ReturnsCpu_WithoutRuntimeAndBackendCheck()
    {
        var plan = GpuLlmOffloadPlanner.Plan(Request(mode: GpuModes.Cpu), Policy(mode: GpuModes.Cpu), null,
            Matches(), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.Equal(GpuModes.Cpu, plan.RequestedMode);
        Assert.Equal(GpuBackends.Cpu, plan.Backend);
        Assert.Equal("CPU", plan.Device);
        Assert.Equal(0, plan.GpuLayers);
        Assert.False(plan.FallbackUsed);
        Assert.Equal(LlmGpuFallbackCodes.None, plan.FallbackReasonCode);
        Assert.Null(plan.RuntimePath);
        Assert.Equal(GpuAccelerationStatuses.NotImplemented, plan.AccelerationStatus);
        Assert.Equal("CPU", plan.LaunchParameters["backend"]);
        Assert.Equal("2048", plan.LaunchParameters["contextSize"]);
        Assert.Equal("Q4_K_M", plan.LaunchParameters["quantization"]);
    }

    [Fact]
    public void Planner_DisabledGpuEngine_FallsBackToCpu_OrRejectsWhenFallbackDisabled()
    {
        var fallback = GpuLlmOffloadPlanner.Plan(Request(), Policy(enabled: false, mode: GpuModes.Gpu),
            VulkanReport(), Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);
        Assert.True(fallback.Runnable);
        Assert.Equal(GpuModes.Cpu, fallback.Mode);
        Assert.True(fallback.FallbackUsed);
        Assert.Equal(LlmGpuFallbackCodes.Disabled, fallback.FallbackReasonCode);
        Assert.Equal(0, fallback.GpuLayers);

        var rejected = GpuLlmOffloadPlanner.Plan(Request(), Policy(enabled: false, mode: GpuModes.Gpu, cpuFallback: false),
            VulkanReport(), Matches(), Clock);
        Assert.False(rejected.Runnable);
        Assert.Equal(GpuModes.None, rejected.Mode);
        Assert.Equal(LlmGpuFallbackCodes.CpuFallbackDisabled, rejected.FallbackReasonCode);
        Assert.NotEmpty(rejected.Error);
    }

    [Fact]
    public void Planner_Auto_ChoosesCpu_BecauseNoBenchmarkYet()
    {
        var plan = GpuLlmOffloadPlanner.Plan(Request(mode: GpuModes.Auto), Policy(mode: GpuModes.Auto),
            VulkanReport(), Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.Equal(GpuModes.Auto, plan.RequestedMode);
        Assert.False(plan.FallbackUsed);
        Assert.Equal(LlmGpuFallbackCodes.AutoCpu, plan.FallbackReasonCode);
        Assert.Equal(0, plan.GpuLayers);
        Assert.Contains("GPU-05", plan.FallbackReason);
    }

    [Fact]
    public void Planner_NoCompatibleRuntime_FallsBackWithExplicitReason()
    {
        var plan = GpuLlmOffloadPlanner.Plan(Request(), Policy(), VulkanReport(), Matches(), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(LlmGpuFallbackCodes.GpuRuntimeNotCompatible, plan.FallbackReasonCode);
        Assert.Contains("ggml-vulkan", plan.FallbackReason);
        Assert.Equal(0, plan.GpuLayers);
    }

    [Fact]
    public void Planner_GpuMode_OffloadsAllLayers_WithCompatibleRuntimeAndMemory()
    {
        var root = @"C:\NOMAD";
        var plan = GpuLlmOffloadPlanner.Plan(Request(), Policy(), VulkanReport(),
            Matches(RuntimeMatch(GpuBackends.Vulkan, root)), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Gpu, plan.Mode);
        Assert.Equal(GpuBackends.Vulkan, plan.Backend);
        Assert.Equal("Test GPU", plan.Device);
        Assert.Equal("", plan.DeviceArgument);
        Assert.Equal(12, plan.GpuLayers);
        Assert.Equal(12, plan.TotalLayers);
        Assert.Equal("AUTO", plan.GpuLayersSetting);
        Assert.Equal("AUTO", plan.KvCacheType);
        Assert.Equal(GpuAccelerationStatuses.Implemented, plan.AccelerationStatus);
        Assert.False(plan.FallbackUsed);
        Assert.Equal(LlmGpuFallbackCodes.None, plan.FallbackReasonCode);
        Assert.NotNull(plan.RuntimePath);
        Assert.EndsWith("llama-server.exe", plan.RuntimePath!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("GPU", plan.LaunchParameters["mode"]);
        Assert.Equal("12", plan.LaunchParameters["gpuLayers"]);
        Assert.Equal("0", plan.LaunchParameters["layersOnCpu"]);
        Assert.Contains(plan.Diagnostics, d => d.Contains("не враховує GPU-04"));
    }

    [Fact]
    public void Planner_VulkanUsesMemoryReportedByAnotherApiForExactSameAdapter()
    {
        var report = Report(
            Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported, GpuApiStatuses.NotApplicable),
            Backend(GpuBackends.OpenCl, GpuSupportStatuses.Unsupported, GpuApiStatuses.Available,
                devices: new[] { GpuDevice(memory: 2UL * 1024 * 1024 * 1024) }),
            Backend(GpuBackends.Vulkan, GpuSupportStatuses.Unsupported, GpuApiStatuses.Available,
                devices: new[] { GpuDevice(memory: null) }),
            Backend(GpuBackends.Cuda, GpuSupportStatuses.NoDriver, GpuApiStatuses.NoDriver));

        var plan = GpuLlmOffloadPlanner.Plan(Request(mode: GpuModes.CpuGpu), Policy(mode: GpuModes.CpuGpu), report,
            Matches(RuntimeMatch(GpuBackends.Vulkan, @"C:\NOMAD")), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuBackends.Vulkan, plan.Backend);
        Assert.True(plan.GpuLayers > 0);
        Assert.Contains(plan.Diagnostics, d => d.Contains("Vulkan/API не повідомив пам'ять пристрою"));
        Assert.True(ulong.Parse(plan.LaunchParameters["gpuMemoryBudgetBytes"]) > 0);
    }

    [Fact]
    public void Planner_CpuGpuMode_PartiallyOffloads_WithManualKvCache()
    {
        var plan = GpuLlmOffloadPlanner.Plan(
            Request(mode: GpuModes.CpuGpu, kv: "q8_0"),
            Policy(mode: GpuModes.CpuGpu), VulkanReport(deviceMemory: 600UL * 1024 * 1024),
            Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.CpuGpu, plan.Mode);
        Assert.InRange(plan.GpuLayers, 1, 11);
        Assert.Equal("q8_0", plan.KvCacheType);
        Assert.Equal("q8_0", plan.LaunchParameters["kvCacheType"]);
        Assert.Equal((12 - plan.GpuLayers).ToString(), plan.LaunchParameters["layersOnCpu"]);
        Assert.Contains(plan.Diagnostics, d => d.Contains("частковий offload"));
    }

    [Fact]
    public void Planner_GpuMode_RequiresFullPlacement_ForAutoLayers_FallsBackIfOnlyPartialFits()
    {
        var plan = GpuLlmOffloadPlanner.Plan(Request(mode: GpuModes.Gpu), Policy(mode: GpuModes.Gpu),
            VulkanReport(deviceMemory: 600UL * 1024 * 1024), Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(LlmGpuFallbackCodes.InsufficientGpuMemory, plan.FallbackReasonCode);
        Assert.Contains("CPU-GPU", plan.FallbackReason);
    }

    [Fact]
    public void Planner_ManualGpuLayers_AllowsPartialInGpuMode_AndExplicitDeviceToken()
    {
        var plan = GpuLlmOffloadPlanner.Plan(
            Request(mode: GpuModes.Gpu, gpuLayers: "8"),
            Policy(mode: GpuModes.Gpu, preferredDevice: "Vulkan0"), VulkanReport(),
            Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(8, plan.GpuLayers);
        Assert.Equal(GpuModes.CpuGpu, plan.Mode);
        Assert.Equal("Vulkan0", plan.Device);
        Assert.Equal("Vulkan0", plan.DeviceArgument);
        Assert.Equal("Vulkan0", plan.LaunchParameters["deviceArgument"]);
    }

    [Fact]
    public void Planner_ManualLayersOnIntegratedGpu_UsesSharedRam_AndManualLayersWithoutBudgetAreNotVerified()
    {
        var integrated = GpuLlmOffloadPlanner.Plan(
            Request(mode: GpuModes.CpuGpu, availableRamBytes: 600UL * 1024 * 1024),
            Policy(mode: GpuModes.CpuGpu), VulkanReport(deviceMemory: 8UL * 1024 * 1024 * 1024, deviceType: GpuDeviceTypes.Integrated),
            Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);

        Assert.True(integrated.Runnable);
        Assert.Equal(GpuModes.CpuGpu, integrated.Mode);
        Assert.InRange(integrated.GpuLayers, 1, 11);
        Assert.Contains(integrated.Diagnostics, d => d.Contains("інтегрований GPU"));

        var unknownMemory = GpuLlmOffloadPlanner.Plan(
            Request(mode: GpuModes.CpuGpu, gpuLayers: "4"),
            Policy(mode: GpuModes.CpuGpu), VulkanReport(deviceMemory: null),
            Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);
        Assert.True(unknownMemory.Runnable);
        Assert.Equal(4, unknownMemory.GpuLayers);
        Assert.Contains(unknownMemory.Diagnostics, d => d.Contains("не перевірено"));
    }

    [Fact]
    public void Planner_ForceCpu_ReturnsCpuWithFailureReason_OrRejectsWithoutFallback()
    {
        var plan = GpuLlmOffloadPlanner.Plan(
            Request(forceCpu: true, failure: "CUDA out of memory"),
            Policy(cpuFallback: true), VulkanReport(), Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);
        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.Equal(0, plan.GpuLayers);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(LlmGpuFallbackCodes.GpuExecutionFailed, plan.FallbackReasonCode);
        Assert.Contains("CUDA out of memory", plan.FallbackReason);

        var rejected = GpuLlmOffloadPlanner.Plan(
            Request(forceCpu: true, failure: "OOM"),
            Policy(cpuFallback: false), VulkanReport(), Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);
        Assert.False(rejected.Runnable);
        Assert.Equal(LlmGpuFallbackCodes.CpuFallbackDisabled, rejected.FallbackReasonCode);
    }

    [Fact]
    public void Planner_MissingLayerMetadata_FallsBackToCpu()
    {
        var plan = GpuLlmOffloadPlanner.Plan(Request(layers: null), Policy(),
            VulkanReport(), Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.Equal(LlmGpuFallbackCodes.LayerCountUnknown, plan.FallbackReasonCode);
    }

    [Fact]
    public void Planner_PreferredCpu_FallsBackToCpu()
    {
        var plan = GpuLlmOffloadPlanner.Plan(Request(), Policy(preferredBackend: GpuBackends.Cpu),
            VulkanReport(), Matches(RuntimeMatch(GpuBackends.Vulkan, "R")), Clock);

        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.Equal(LlmGpuFallbackCodes.PreferredCpu, plan.FallbackReasonCode);
    }

    // ==================== аргументи llama-server ====================

    [Fact]
    public void LlamaServer_BuildArguments_CpuAndGpuModes()
    {
        var cpu = LlamaServerProcess.BuildArguments("/models/m.gguf", 8500, 4096, 8, "secret");
        Assert.Equal("-ngl", cpu[Array.IndexOf(cpu.ToArray(), "-ngl")]);
        Assert.Equal("0", cpu[Array.IndexOf(cpu.ToArray(), "-ngl") + 1]);
        Assert.Contains("-m", cpu);
        Assert.Contains("/models/m.gguf", cpu);
        Assert.Contains("--reasoning-budget", cpu);
        Assert.DoesNotContain("-dev", cpu);
        Assert.DoesNotContain("-ctk", cpu);
        Assert.DoesNotContain("-ctv", cpu);
        Assert.Equal("nomad-local", cpu[Array.IndexOf(cpu.ToArray(), "--alias") + 1]);

        var gpu = LlamaServerProcess.BuildArguments("/models/m.gguf", 8500, 4096, 8, "secret",
            new LlamaLaunchOptions { GpuLayers = 8, DeviceArgument = "Vulkan0", KvCacheType = "q8_0" });
        Assert.Equal("8", gpu[Array.IndexOf(gpu.ToArray(), "-ngl") + 1]);
        Assert.Equal("Vulkan0", gpu[Array.IndexOf(gpu.ToArray(), "-dev") + 1]);
        Assert.Equal("q8_0", gpu[Array.IndexOf(gpu.ToArray(), "-ctk") + 1]);
        Assert.Equal("q8_0", gpu[Array.IndexOf(gpu.ToArray(), "-ctv") + 1]);

        var gpuNoKv = LlamaServerProcess.BuildArguments("/models/m.gguf", 8500, 4096, 8, "secret",
            new LlamaLaunchOptions { GpuLayers = 4 });
        Assert.Equal("4", gpuNoKv[Array.IndexOf(gpuNoKv.ToArray(), "-ngl") + 1]);
        Assert.DoesNotContain("-ctk", gpuNoKv);
        Assert.DoesNotContain("-dev", gpuNoKv);
    }

    // ==================== інтеграція GpuModule ====================

    private static GpuBackendManager SupportedManager()
    {
        var probes = new List<FakeProbe>
        {
            new(GpuBackends.Cpu, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Cpu, LibraryName = "NOMAD CPU engine", LibraryStatus = GpuLibraryStatuses.Present,
                ApiStatus = GpuApiStatuses.NotApplicable
            }),
            new(GpuBackends.OpenCl, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.OpenCl, LibraryName = "OpenCL.dll", LibraryStatus = GpuLibraryStatuses.Present,
                ApiStatus = GpuApiStatuses.NoDriver, Detail = "тест: немає пристроїв OpenCL."
            }),
            new(GpuBackends.Vulkan, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Vulkan, LibraryName = "vulkan-1.dll", LibraryStatus = GpuLibraryStatuses.Present,
                LibraryVersion = "1.3.0", ApiStatus = GpuApiStatuses.Available, Detail = "API Vulkan відповів.",
                Devices = new[] { GpuDevice() }
            }),
            new(GpuBackends.Cuda, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Cuda, LibraryName = "nvcuda.dll", LibraryStatus = GpuLibraryStatuses.Absent,
                ApiStatus = GpuApiStatuses.NoDriver, Detail = "nvcuda.dll не знайдена."
            }),
            new(GpuBackends.Sycl, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Sycl, LibraryName = "sycl.dll", LibraryStatus = GpuLibraryStatuses.Absent,
                ApiStatus = GpuApiStatuses.NoBackend, Detail = "Backend SYCL не реалізовано."
            })
        };
        return new GpuBackendManager(probes);
    }

    [Fact]
    public void Module_PlanLlmLaunch_Integration_ReportsPartialAcceleration_WhenGpuRuntimePresent()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu04-module-" + Guid.NewGuid().ToString("N"));
        try
        {
            var exe = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
            var gpuDir = Path.Combine(root, "engines", "llama.cpp", "test-vulkan");
            Directory.CreateDirectory(gpuDir);
            File.WriteAllText(Path.Combine(gpuDir, exe), "gpu");
            File.WriteAllText(Path.Combine(gpuDir, "ggml-vulkan.dll"), "lib");

            var config = new NomadConfig();
            config.GpuEngine.Enabled = true;
            config.GpuEngine.Mode = GpuModes.Gpu;
            config.GpuEngine.PreferredBackend = GpuBackends.Auto;
            var log = new FakeLog();
            var module = new GpuModule(config, log, root: root, detector: new FakeDetector(), backends: SupportedManager());

            var before = module.GetStatus();
            Assert.False(before.AccelerationImplemented);
            Assert.Equal(GpuAccelerationStatuses.NotImplemented, before.AccelerationStatus);

            var plan = module.PlanLlmLaunch(Request(mode: GpuModes.Gpu));
            Assert.True(plan.Runnable);
            Assert.Equal(GpuModes.Gpu, plan.Mode);
            Assert.Equal(GpuBackends.Vulkan, plan.Backend);
            Assert.Equal(12, plan.GpuLayers);
            Assert.Equal(Path.GetFullPath(Path.Combine(gpuDir, exe)), Path.GetFullPath(plan.RuntimePath!));
            Assert.Equal(GpuAccelerationStatuses.Implemented, plan.AccelerationStatus);
            Assert.Contains(log.Lines, l => l.Contains("GPU-04") && l.Contains("VULKAN"));
            Assert.Contains(plan.Diagnostics, d => d.Contains("VULKAN=UNSUPPORTED"));

            var after = module.GetStatus();
            Assert.True(after.AccelerationImplemented);
            Assert.Equal(GpuAccelerationStatuses.Partial, after.AccelerationStatus);
            Assert.Contains("готовий", after.LlmOffloadSummary);
            Assert.Contains("VULKAN", after.LlmOffloadSummary);
            var text = GpuTexts.Status(after, Nomad.Chat.ChatLanguages.Ukrainian);
            Assert.Contains("LLM GPU offload", text);
            Assert.Contains("PARTIAL", text);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* тимчасовий каталог */ }
        }
    }

    [Fact]
    public void Module_PlanLlmLaunch_WithoutGpuRuntime_FallsBackToCpu_AndStatusStaysNotImplemented()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu04-module-cpu-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var config = new NomadConfig();
            config.GpuEngine.Enabled = true;
            config.GpuEngine.Mode = GpuModes.Gpu;
            var module = new GpuModule(config, new FakeLog(), root: root, detector: new FakeDetector(), backends: SupportedManager());

            var plan = module.PlanLlmLaunch(Request(mode: GpuModes.Gpu));
            Assert.Equal(GpuModes.Cpu, plan.Mode);
            Assert.True(plan.FallbackUsed);
            Assert.Equal(LlmGpuFallbackCodes.GpuRuntimeNotCompatible, plan.FallbackReasonCode);
            Assert.Equal(0, plan.GpuLayers);

            var status = module.GetStatus();
            Assert.False(status.AccelerationImplemented);
            Assert.Equal(GpuAccelerationStatuses.NotImplemented, status.AccelerationStatus);
            Assert.Contains("не знайдено", status.LlmOffloadSummary);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* тимчасовий каталог */ }
        }
    }

    // ==================== інтеграція з LocalAiService ====================

    private sealed record Kv(string Key, uint Type, object Value);
    private sealed record Arr(uint ElemType, object Value);

    private static void WriteGguf(string path, params (string Key, string Value)[] strings)
    {
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs, Encoding.UTF8);
        w.Write(0x46554747u);
        w.Write(3u);
        w.Write(0UL);
        w.Write((ulong)(strings.Length + 5));
        void WriteStr(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            w.Write((ulong)bytes.Length);
            w.Write(bytes);
        }
        void WriteU32(string key, uint value)
        {
            WriteStr(key);
            w.Write(4u);
            w.Write(value);
        }
        foreach (var (key, value) in strings)
        {
            WriteStr(key);
            w.Write(8u);
            WriteStr(value);
        }
        WriteU32("general.file_type", 15);
        WriteU32("llama.context_length", 4096);
        WriteU32("llama.block_count", 12);
        WriteU32("llama.embedding_length", 512);
        WriteU32("llama.vocab_size", 32000);
    }

    [Fact]
    public async Task LocalAiService_PassesModelMetadataToPlanner_AndRejectsWhenGpuRequiredButNoFallback()
    {
        using var ws = new TestWorkspace("gpu04-localai");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        var modelsDir = Path.Combine(ws.Root, "models");
        Directory.CreateDirectory(modelsDir);
        WriteGguf(Path.Combine(modelsDir, "mini-Q4_K_M.gguf"),
            ("general.architecture", "llama"), ("general.name", "Mini Test"));
        var runtimeDir = Path.Combine(ws.Root, "fake-runtime");
        Directory.CreateDirectory(runtimeDir);
        File.WriteAllText(Path.Combine(runtimeDir, LlamaRuntimeLocator.ExecutableName), "not executable");
        var local = new Dictionary<string, object?>
        {
            ["ai"] = new Dictionary<string, object?> { ["runtimePath"] = runtimeDir }
        };
        ws.WriteLocalConfig(JsonSerializer.Serialize(local));

        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
        var planner = new FakePlanner(_ => new LlmGpuLaunchPlan
        {
            Runnable = false, Mode = GpuModes.None, RequestedMode = GpuModes.Gpu, Backend = GpuBackends.None,
            Device = "NONE", FallbackReasonCode = LlmGpuFallbackCodes.CpuFallbackDisabled,
            FallbackReason = "тест: GPU недоступний, cpuFallback=false", Error = "rejected"
        });
        app.Ai.LocalAi.GpuPlanner = planner;

        var ex = await Assert.ThrowsAsync<LocalAiException>(async () => await app.Ai.LocalAi.StartAsync());
        Assert.Equal(NomadErrorCodes.AiGpuUnavailable, ex.Code);
        Assert.Equal(1, planner.Calls);
        var req = Assert.IsType<LlmGpuOffloadRequest>(planner.LastRequest);
        Assert.Equal("GGUF", req.ModelFormat);
        Assert.Equal("Q4_K_M", req.Quantization);
        Assert.Equal("llama", req.Architecture);
        Assert.Equal(12, req.LayerCount);
        Assert.Equal(512, req.EmbeddingLength);
        Assert.True(req.ContextSize > 0);
        Assert.True(req.ModelSizeBytes > 0);
        Assert.False(req.ForceCpu);
        Assert.EndsWith(LlamaRuntimeLocator.ExecutableName, req.RuntimePath!, StringComparison.OrdinalIgnoreCase);
    }
}
