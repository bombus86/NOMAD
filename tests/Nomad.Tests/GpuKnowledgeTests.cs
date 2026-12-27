using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nomad.Ai;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Gpu;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;

namespace Nomad.Tests;

/// <summary>
/// GPU-08: Knowledge &amp; Vector Computing. Перевіряються: чистий планувальник запуску embedding-рушія
/// (режими CPU/CPU-GPU/GPU/AUTO, backend, runtime, пам'ять, fallback), аргументи embedding llama-server
/// (-ngl/-dev/-ctk/-ctv), інтеграція GpuModule (план, звіт /gpu knowledge, збереження JSON), тексти та команда.
/// Без обчислень на GPU.
/// </summary>
public sealed class GpuKnowledgeTests
{
    // ==================== допоміжні підміни ====================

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

    private sealed class FakeProbe : IGpuApiProbe
    {
        private readonly Func<GpuApiProbeOutcome> _probe;
        public string Backend { get; }
        public FakeProbe(string backend, Func<GpuApiProbeOutcome> probe) { Backend = backend; _probe = probe; }
        public GpuApiProbeOutcome Probe() => _probe();
    }

    private sealed class FakeDetector : IGpuDetector
    {
        public GpuHardwareReport Detect() => new()
        {
            GeneratedAt = "2026-12-27T19:00:00.0000000+02:00",
            Platform = "Windows test",
            DetectionStatus = GpuDetectionStatuses.Detected,
            DetectionDetail = "Виявлено графічних адаптерів: 1.",
            Source = "fake-source",
            Devices = new[] { new GpuDeviceInfo { Index = 1, Name = "Test GPU", VendorId = "10de", DeviceId = "128b" } }
        };
    }

    private static readonly Func<DateTimeOffset> Clock = () => new DateTimeOffset(2026, 12, 27, 19, 30, 0, TimeSpan.FromHours(2));

    private static GpuApiDevice GpuDevice(string name = "Test GPU", ulong? memory = 4294967296UL, string type = GpuDeviceTypes.Discrete) => new()
    {
        Name = name, Vendor = "Test Vendor", DeviceType = type, ApiVersion = "Vulkan 1.2", DriverVersion = "1.0.0",
        MemoryBytes = memory, Source = "fake:device"
    };

    private static GpuBackendInfo Backend(string name, string status, string apiStatus, string reason = "", params GpuApiDevice[] devices) => new()
    {
        Backend = name, DisplayName = GpuBackendManager.DisplayName(name), SupportStatus = status, Reason = reason,
        Devices = devices, ApiStatus = apiStatus,
        LibraryName = name == GpuBackends.Cpu ? "NOMAD CPU engine" : "fake", LibraryStatus = GpuLibraryStatuses.Present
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
            "API Vulkan доступний, але виконання обчислень не реалізовано.", GpuDevice(memory: deviceMemory, type: deviceType)),
        Backend(GpuBackends.Cuda, GpuSupportStatuses.NoDriver, GpuApiStatuses.NoDriver, "nvcuda.dll не знайдена."));

    private static GpuBackendDiscoveryReport NoDriverReport() => Report(
        Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported, GpuApiStatuses.NotApplicable, "обов'язковий CPU backend."),
        Backend(GpuBackends.Vulkan, GpuSupportStatuses.NoDriver, GpuApiStatuses.NoDriver, "ICD не зареєстровано."));

    private static GpuExecutionPolicy Policy(bool enabled = true, string mode = GpuModes.Gpu, string preferredBackend = GpuBackends.Auto,
        string preferredDevice = "AUTO", bool cpuFallback = true, bool allowExperimental = false, string gpuLayers = "AUTO",
        string kvCacheType = "AUTO") => new()
    {
        Enabled = enabled, ConfiguredMode = mode, PreferredBackend = preferredBackend, PreferredDevice = preferredDevice,
        CpuFallback = cpuFallback, AllowExperimental = allowExperimental, GpuLayers = gpuLayers, KvCacheType = kvCacheType
    };

    private static EmbeddingGpuOffloadRequest Request(string? mode = null, int? layers = 24, int? embedding = 768, int context = 512,
        long size = 200_000_000, ulong? ram = null, bool forceCpu = false, string? failure = null, string? gpuLayers = null,
        string? kv = null, string? runtimePath = null, string? purpose = null) => new()
    {
        Operation = GpuOperations.Embeddings,
        Purpose = purpose ?? "embeddings",
        ModelId = "emb-1",
        ModelName = "EmbeddingGemma 2",
        ModelPath = @"C:\models\embeddinggemma.gguf",
        ModelFormat = "GGUF",
        Quantization = "Q4_K_XL",
        Architecture = "gemma-embedding2",
        LayerCount = layers,
        EmbeddingLength = embedding,
        ContextSize = context,
        ModelSizeBytes = size,
        AvailableRamBytes = ram,
        RequestedMode = mode,
        GpuLayers = gpuLayers,
        KvCacheType = kv,
        RuntimePath = runtimePath,
        ForceCpu = forceCpu,
        FailureReason = failure
    };

    private static GpuLlmRuntimeMatch RuntimeMatch(string backend, string root) => new()
    {
        Backend = backend,
        RuntimeExe = Path.Combine(root, "engines", "llama.cpp", "test-vulkan", "llama-server.exe"),
        Library = "ggml-vulkan.dll",
        Evidence = new[] { "runtime: llama-server.exe", "бібліотека backend: ggml-vulkan.dll" }
    };

    private static Dictionary<string, GpuLlmRuntimeMatch> Matches(params GpuLlmRuntimeMatch[] items) =>
        items.ToDictionary(m => m.Backend, m => m, StringComparer.OrdinalIgnoreCase);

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

    private static string CreateRuntime(string root)
    {
        var exe = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        var gpuDir = Path.Combine(root, "engines", "llama.cpp", "test-vulkan");
        Directory.CreateDirectory(gpuDir);
        File.WriteAllText(Path.Combine(gpuDir, exe), "gpu");
        File.WriteAllText(Path.Combine(gpuDir, "ggml-vulkan.dll"), "lib");
        return Path.Combine(gpuDir, exe);
    }

    // ==================== планувальник GPU-08 ====================

    [Fact]
    public void Planner_CpuMode_ReturnsCpuPlan_WithoutFallback()
    {
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Cpu), Policy(mode: GpuModes.Cpu), null, Matches(), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.Equal(GpuModes.Cpu, plan.RequestedMode);
        Assert.Equal(GpuBackends.Cpu, plan.Backend);
        Assert.Equal(0, plan.GpuLayers);
        Assert.False(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.None, plan.FallbackReasonCode);
        Assert.Null(plan.RuntimePath);
        Assert.Equal(GpuOperations.Embeddings, plan.LaunchParameters["operation"]);
        Assert.Contains(plan.Diagnostics, d => d.Contains("GPU-08") && d.Contains("EMBEDDINGS"));
    }

    [Fact]
    public void Planner_Disabled_FallsBackToCpu_WithDisabledCode()
    {
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu), Policy(enabled: false), VulkanReport(), Matches(), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.Disabled, plan.FallbackReasonCode);
        Assert.Equal(0, plan.GpuLayers);
    }

    [Fact]
    public void Planner_Auto_ChoosesCpu_WithAutoCpuCode()
    {
        var root = Path.GetTempPath();
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Auto), Policy(mode: GpuModes.Auto), VulkanReport(),
            Matches(RuntimeMatch(GpuBackends.Vulkan, root)), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.Equal(GpuModes.Auto, plan.RequestedMode);
        Assert.False(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.AutoCpu, plan.FallbackReasonCode);
        Assert.Equal(0, plan.GpuLayers);
        Assert.Contains(plan.Diagnostics, d => d.Contains("AUTO") && d.Contains("benchmark"));
    }

    [Fact]
    public void Planner_GpuMode_WithVulkanRuntime_OffloadsAllLayers()
    {
        var root = Path.GetTempPath();
        var match = RuntimeMatch(GpuBackends.Vulkan, root);
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu, runtimePath: Path.Combine(root, "runtime", "llama-server.exe")),
            Policy(), VulkanReport(), Matches(match), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Gpu, plan.Mode);
        Assert.Equal(GpuModes.Gpu, plan.RequestedMode);
        Assert.Equal(GpuBackends.Vulkan, plan.Backend);
        Assert.Equal(24, plan.GpuLayers);
        Assert.Equal(24, plan.TotalLayers);
        Assert.False(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.None, plan.FallbackReasonCode);
        Assert.Equal(GpuAccelerationStatuses.Implemented, plan.AccelerationStatus);
        Assert.Equal(Path.GetFullPath(match.RuntimeExe), Path.GetFullPath(plan.RuntimePath!));
        Assert.Equal("EMBEDDINGS", plan.LaunchParameters["operation"]);
        Assert.Equal("24", plan.LaunchParameters["gpuLayers"]);
        Assert.Equal("0", plan.LaunchParameters["layersOnCpu"]);
        Assert.Contains(plan.Diagnostics, d => d.Contains("GPU-08"));
        Assert.Contains(plan.Diagnostics, d => d.Contains("VULKAN=UNSUPPORTED") && d.Contains("EMBEDDINGS"));
        Assert.Equal("", plan.DeviceArgument);
    }

    [Fact]
    public void Planner_GpuMode_PreferredDeviceToken_IsPassedAsDeviceArgument()
    {
        var root = Path.GetTempPath();
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu), Policy(preferredDevice: "Vulkan0"), VulkanReport(),
            Matches(RuntimeMatch(GpuBackends.Vulkan, root)), Clock);

        Assert.Equal(GpuModes.Gpu, plan.Mode);
        Assert.Equal("Vulkan0", plan.Device);
        Assert.Equal("Vulkan0", plan.DeviceArgument);
        Assert.Equal("Vulkan0", plan.LaunchParameters["deviceArgument"]);
    }

    [Fact]
    public void Planner_CpuGpuMode_PartialOffload_KeepsRemainingLayersOnCpu()
    {
        var root = Path.GetTempPath();
        // 320 МБ пам'яті пристрою: бюджет після резерву 64 МБ і службових буферів 64 МБ вміщує частину з 24 шарів.
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.CpuGpu), Policy(mode: GpuModes.CpuGpu),
            VulkanReport(deviceMemory: 320UL * 1024 * 1024), Matches(RuntimeMatch(GpuBackends.Vulkan, root)), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.CpuGpu, plan.Mode);
        Assert.InRange(plan.GpuLayers, 1, 23);
        Assert.False(plan.FallbackUsed);
        Assert.Equal((24 - plan.GpuLayers).ToString(), plan.LaunchParameters["layersOnCpu"]);
        Assert.Contains(plan.Diagnostics, d => d.Contains("частковий offload"));
    }

    [Fact]
    public void Planner_GpuMode_PartialFit_FallsBackToCpu_WithInsufficientMemory()
    {
        var root = Path.GetTempPath();
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu), Policy(mode: GpuModes.Gpu),
            VulkanReport(deviceMemory: 320UL * 1024 * 1024), Matches(RuntimeMatch(GpuBackends.Vulkan, root)), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.InsufficientGpuMemory, plan.FallbackReasonCode);
        Assert.Equal(0, plan.GpuLayers);
    }

    [Fact]
    public void Planner_MissingGpuRuntime_FallsBackToCpu_WithRuntimeNotCompatible()
    {
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu), Policy(), VulkanReport(), Matches(), Clock);

        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.GpuRuntimeNotCompatible, plan.FallbackReasonCode);
        Assert.Contains("ggml-vulkan", plan.FallbackReason);
    }

    [Fact]
    public void Planner_NoUsableBackend_FallsBackToCpu_WithNoGpuBackend()
    {
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu), Policy(), NoDriverReport(), Matches(), Clock);

        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.NoGpuBackend, plan.FallbackReasonCode);
    }

    [Fact]
    public void Planner_PreferredCpu_FallsBackToCpu()
    {
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu), Policy(preferredBackend: GpuBackends.Cpu), VulkanReport(), Matches(), Clock);

        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.PreferredCpu, plan.FallbackReasonCode);
    }

    [Fact]
    public void Planner_CpuFallbackDisabled_Rejects()
    {
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu), Policy(cpuFallback: false), NoDriverReport(), Matches(), Clock);

        Assert.False(plan.Runnable);
        Assert.Equal(GpuModes.None, plan.Mode);
        Assert.Equal(EmbeddingGpuFallbackCodes.CpuFallbackDisabled, plan.FallbackReasonCode);
        Assert.NotEmpty(plan.Error);
    }

    [Fact]
    public void Planner_LayerCountUnknown_FallsBackToCpu()
    {
        var root = Path.GetTempPath();
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu, layers: null), Policy(), VulkanReport(),
            Matches(RuntimeMatch(GpuBackends.Vulkan, root)), Clock);

        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.LayerCountUnknown, plan.FallbackReasonCode);
    }

    [Fact]
    public void Planner_GpuLayersZero_FallsBackToCpu()
    {
        var root = Path.GetTempPath();
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.CpuGpu, gpuLayers: "0"), Policy(mode: GpuModes.CpuGpu),
            VulkanReport(), Matches(RuntimeMatch(GpuBackends.Vulkan, root)), Clock);

        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.GpuLayersZero, plan.FallbackReasonCode);
    }

    [Fact]
    public void Planner_ForceCpu_ReturnsCpuPlan_WithFailureReason()
    {
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu, forceCpu: true, failure: "runtime exited with code 1"),
            Policy(), VulkanReport(), Matches(), Clock);

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.Mode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(EmbeddingGpuFallbackCodes.GpuExecutionFailed, plan.FallbackReasonCode);
        Assert.Contains("runtime exited with code 1", plan.FallbackReason);
    }

    [Fact]
    public void Planner_KvCacheType_IsCarriedIntoPlan()
    {
        var root = Path.GetTempPath();
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Gpu, kv: "q8_0"), Policy(), VulkanReport(),
            Matches(RuntimeMatch(GpuBackends.Vulkan, root)), Clock);

        Assert.Equal(GpuModes.Gpu, plan.Mode);
        Assert.Equal("q8_0", plan.KvCacheType);
        Assert.Equal("q8_0", plan.LaunchParameters["kvCacheType"]);
    }

    [Fact]
    public void Planner_Purpose_IsReflectedInDiagnostics()
    {
        var plan = GpuEmbeddingPlanner.Plan(Request(mode: GpuModes.Cpu, purpose: "indexing"), Policy(mode: GpuModes.Cpu), null, Matches(), Clock);

        Assert.Contains(plan.Diagnostics, d => d.Contains("призначення indexing"));
    }

    // ==================== аргументи embedding llama-server ====================

    [Fact]
    public void BuildArguments_CpuOnly_IsDefault_WithNglZero()
    {
        var args = EmbeddingServerProcess.BuildArguments("/models/emb.gguf", 8501, "key", 512, 4);

        Assert.Equal("0", args[Array.IndexOf(args.ToArray(), "-ngl") + 1]);
        Assert.Contains("--embedding", args);
        Assert.Equal("mean", args[Array.IndexOf(args.ToArray(), "--pooling") + 1]);
        Assert.Equal("2", args[Array.IndexOf(args.ToArray(), "--embd-normalize") + 1]);
        Assert.DoesNotContain("-dev", args);
        Assert.DoesNotContain("-ctk", args);
        Assert.DoesNotContain("-ctv", args);
        Assert.Equal("1", args[Array.IndexOf(args.ToArray(), "-np") + 1]);
        Assert.Contains("--no-webui", args);
    }

    [Fact]
    public void BuildArguments_GpuOffload_IncludesDevAndKvCache()
    {
        var args = EmbeddingServerProcess.BuildArguments("/models/emb.gguf", 8501, "key", 512, 4,
            new EmbeddingLaunchOptions { GpuLayers = 24, DeviceArgument = "Vulkan0", KvCacheType = "q8_0" });

        Assert.Equal("24", args[Array.IndexOf(args.ToArray(), "-ngl") + 1]);
        Assert.Equal("Vulkan0", args[Array.IndexOf(args.ToArray(), "-dev") + 1]);
        Assert.Equal("q8_0", args[Array.IndexOf(args.ToArray(), "-ctk") + 1]);
        Assert.Equal("q8_0", args[Array.IndexOf(args.ToArray(), "-ctv") + 1]);
        Assert.Contains("--embedding", args);
    }

    [Fact]
    public void BuildArguments_AutoKvAndEmptyDevice_AreNotPassed()
    {
        var args = EmbeddingServerProcess.BuildArguments("/models/emb.gguf", 8501, "key", 512, 4,
            new EmbeddingLaunchOptions { GpuLayers = 8, DeviceArgument = "", KvCacheType = "AUTO" });

        Assert.Equal("8", args[Array.IndexOf(args.ToArray(), "-ngl") + 1]);
        Assert.DoesNotContain("-dev", args);
        Assert.DoesNotContain("-ctk", args);
        Assert.DoesNotContain("-ctv", args);
    }

    [Fact]
    public void BuildArguments_NegativeGpuLayers_AreClampedToZero()
    {
        var args = EmbeddingServerProcess.BuildArguments("/models/emb.gguf", 8501, "key", 512, 4,
            new EmbeddingLaunchOptions { GpuLayers = -3 });

        Assert.Equal("0", args[Array.IndexOf(args.ToArray(), "-ngl") + 1]);
    }

    // ==================== інтеграція GpuModule ====================

    [Fact]
    public void Module_PlanEmbeddingLaunch_LogsPlan_AndStatusShowsKnowledgeReady()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu08-module-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            CreateRuntime(root);
            var config = new NomadConfig();
            config.GpuEngine.Enabled = true;
            config.GpuEngine.Mode = GpuModes.Gpu;
            var log = new FakeLog();
            var module = new GpuModule(config, log, root: root, detector: new FakeDetector(), backends: SupportedManager(), clock: Clock);

            var before = module.GetStatus();
            Assert.Contains("перевірка backend ще не виконувалася", before.KnowledgeSummary);

            var plan = module.PlanEmbeddingLaunch(Request(mode: GpuModes.Gpu, runtimePath: Path.Combine(root, "runtime", "llama-server.exe")));

            Assert.True(plan.Runnable);
            Assert.Equal(GpuModes.Gpu, plan.Mode);
            Assert.Equal(GpuBackends.Vulkan, plan.Backend);
            Assert.Equal(24, plan.GpuLayers);
            Assert.Equal(GpuAccelerationStatuses.Implemented, plan.AccelerationStatus);
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] GPU-08: embedding «EmbeddingGemma 2» (embeddings):"));

            var status = module.GetStatus();
            Assert.Contains("Knowledge & Vector Computing", status.KnowledgeSummary);
            Assert.Contains("GPU offload готовий", status.KnowledgeSummary);
            Assert.Contains("VULKAN", status.KnowledgeSummary);
            Assert.Contains("GPU-обробник не зареєстровано", status.KnowledgeSummary);
            var text = GpuTexts.Status(status, ChatLanguages.Ukrainian);
            Assert.Contains("GPU-01–08", text);
            Assert.Contains("Knowledge & Vector Computing", text);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Module_PlanEmbeddingLaunch_WithoutRuntime_FallsBackToCpu()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu08-noruntime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var config = new NomadConfig();
            config.GpuEngine.Enabled = true;
            config.GpuEngine.Mode = GpuModes.Gpu;
            var log = new FakeLog();
            var module = new GpuModule(config, log, root: root, detector: new FakeDetector(), backends: SupportedManager(), clock: Clock);

            var plan = module.PlanEmbeddingLaunch(Request(mode: GpuModes.Gpu));

            Assert.Equal(GpuModes.Cpu, plan.Mode);
            Assert.True(plan.FallbackUsed);
            Assert.Equal(EmbeddingGpuFallbackCodes.GpuRuntimeNotCompatible, plan.FallbackReasonCode);
            Assert.Contains(log.Lines, l => l.Contains("GPU-08") && l.Contains("fallback GPU_RUNTIME_NOT_COMPATIBLE"));

            var status = module.GetStatus();
            Assert.Contains("CPU-only", status.KnowledgeSummary);
            Assert.DoesNotContain("GPU offload готовий", status.KnowledgeSummary);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Module_GetKnowledgeReport_ContainsEmbeddingPlan_AndVectorCpuPlan_AndSavesJson()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu08-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var exe = CreateRuntime(root);
            var config = new NomadConfig();
            config.GpuEngine.Enabled = true;
            config.GpuEngine.Mode = GpuModes.Gpu;
            var log = new FakeLog();
            var module = new GpuModule(config, log, root: root, detector: new FakeDetector(), backends: SupportedManager(), clock: Clock);
            module.EmbeddingStateProvider = () => new EmbeddingState
            {
                Status = EmbeddingStatuses.Ready,
                Model = new EmbeddingModelInfo
                {
                    Id = "emb-1", Name = "EmbeddingGemma 2", FileName = "embeddinggemma.gguf", SizeBytes = 50_000_000,
                    Architecture = "gemma-embedding2", Quantization = "Q4_K_XL", Format = "GGUF", LayerCount = 12,
                    HiddenSize = 256, ContextLength = 512, Status = EmbeddingModelStatuses.Available
                },
                Runtime = new AiRuntimeInfo { Found = true, Status = "FOUND", Kind = "llama.cpp", Path = exe, Version = "b13368" },
                Resources = new EmbeddingResourceInfo { AvailableRamGb = 4, TotalRamGb = 8 },
                Gpu = new AiGpuLaunchInfo()
            };

            var report = module.GetKnowledgeReport();

            Assert.True(report.BackendsChecked);
            Assert.True(report.EmbeddingOffloadReady);
            Assert.Equal(EmbeddingStatuses.Ready, report.EmbeddingStatus);
            Assert.Equal("EmbeddingGemma 2", report.EmbeddingModel);
            Assert.Equal("VULKAN", string.Join(",", report.RuntimeBackends));
            Assert.NotNull(report.EmbeddingPlan);
            Assert.Equal(GpuModes.Gpu, report.EmbeddingPlan!.Mode);
            Assert.Equal(GpuBackends.Vulkan, report.EmbeddingPlan.Backend);
            Assert.Equal(12, report.EmbeddingPlan.GpuLayers);
            Assert.Equal(4, report.Operations.Count);
            var operations = report.Operations.Select(o => o.Operation).ToList();
            Assert.Contains(GpuOperations.Embeddings, operations);
            Assert.Contains("KB_INDEXING", operations);
            Assert.Contains(GpuOperations.VectorSearch, operations);
            Assert.Contains("VECTOR_COMPARE", operations);

            var embOp = report.Operations.First(o => o.Operation == GpuOperations.Embeddings);
            Assert.True(embOp.GpuAccelerationAvailable);
            Assert.Equal(GpuKnowledgeStatuses.GpuReady, embOp.Status);
            Assert.Equal(GpuModes.Gpu, embOp.PlannedMode);
            var indexOp = report.Operations.First(o => o.Operation == "KB_INDEXING");
            Assert.True(indexOp.GpuAccelerationAvailable);
            Assert.Equal(GpuKnowledgeStatuses.GpuReady, indexOp.Status);
            var vectorOp = report.Operations.First(o => o.Operation == GpuOperations.VectorSearch);
            Assert.False(vectorOp.GpuAccelerationAvailable);
            Assert.Equal(GpuKnowledgeStatuses.Cpu, vectorOp.Status);
            Assert.Equal(GpuModes.Cpu, vectorOp.PlannedMode);
            Assert.NotEqual(EmbeddingGpuFallbackCodes.None, vectorOp.FallbackReasonCode);
            var compareOp = report.Operations.First(o => o.Operation == "VECTOR_COMPARE");
            Assert.False(compareOp.GpuAccelerationAvailable);
            Assert.Equal(GpuKnowledgeStatuses.Cpu, compareOp.Status);
            Assert.Contains("EMBEDDINGS: GPU", report.Summary);
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] GPU-08: оцінка Knowledge & Vector Computing:"));

            var saved = module.SaveKnowledgeReport();
            Assert.Equal("GPU/Reports/knowledge-20261227-173000-000.json", saved);
            var path = Path.Combine(root, "GPU", "Reports", "knowledge-20261227-173000-000.json");
            Assert.True(File.Exists(path));
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.True(doc.RootElement.GetProperty("EmbeddingOffloadReady").GetBoolean());
            Assert.Equal(4, doc.RootElement.GetProperty("Operations").GetArrayLength());
            Assert.Equal(12, doc.RootElement.GetProperty("EmbeddingPlan").GetProperty("GpuLayers").GetInt32());
            Assert.Equal("VULKAN", doc.RootElement.GetProperty("EmbeddingPlan").GetProperty("Backend").GetString());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Module_GetKnowledgeReport_WithoutEmbeddingModel_ShowsNotConfigured()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu08-nomodel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var config = new NomadConfig();
            var module = new GpuModule(config, new FakeLog(), root: root, detector: new FakeDetector(), backends: SupportedManager(), clock: Clock);
            module.EmbeddingStateProvider = () => new EmbeddingState { Status = EmbeddingStatuses.NotConfigured, Resources = new EmbeddingResourceInfo() };

            var report = module.GetKnowledgeReport();

            Assert.False(report.EmbeddingOffloadReady);
            Assert.Null(report.EmbeddingPlan);
            Assert.Equal(EmbeddingStatuses.NotConfigured, report.EmbeddingStatus);
            var embOp = report.Operations.First(o => o.Operation == GpuOperations.Embeddings);
            Assert.Equal(GpuKnowledgeStatuses.NotConfigured, embOp.Status);
            Assert.False(embOp.GpuAccelerationAvailable);
            Assert.Equal("NOT_CONFIGURED", embOp.FallbackReasonCode);
            Assert.Contains("немає embedding-моделі", report.Summary);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ==================== тексти ====================

    [Fact]
    public void Texts_Knowledge_ContainsAllSections_InAllLanguages()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu08-texts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var exe = CreateRuntime(root);
            var config = new NomadConfig();
            config.GpuEngine.Enabled = true;
            config.GpuEngine.Mode = GpuModes.Cpu;
            var module = new GpuModule(config, new FakeLog(), root: root, detector: new FakeDetector(), backends: SupportedManager(), clock: Clock);
            module.EmbeddingStateProvider = () => new EmbeddingState
            {
                Status = EmbeddingStatuses.Loaded,
                Model = new EmbeddingModelInfo { Id = "emb-1", Name = "EmbeddingGemma 2", SizeBytes = 50_000_000, LayerCount = 12, HiddenSize = 256, ContextLength = 512, Status = EmbeddingModelStatuses.Available },
                Runtime = new AiRuntimeInfo { Found = true, Status = "FOUND", Path = exe },
                Resources = new EmbeddingResourceInfo { AvailableRamGb = 4, TotalRamGb = 8 },
                Gpu = new AiGpuLaunchInfo { Mode = GpuModes.Cpu, Backend = GpuBackends.Cpu }
            };
            var report = module.GetKnowledgeReport();

            foreach (var lang in new[] { ChatLanguages.Ukrainian, ChatLanguages.Russian, ChatLanguages.English })
            {
                var text = GpuTexts.Knowledge(report, lang);
                Assert.Contains("NOMAD GPU ENGINE — Knowledge & Vector Computing (GPU-08)", text);
                Assert.Contains("EMBEDDINGS", text);
                Assert.Contains("KB_INDEXING", text);
                Assert.Contains("VECTOR_SEARCH", text);
                Assert.Contains("VECTOR_COMPARE", text);
                Assert.Contains("CPU", text);
                Assert.Contains("GPU-runtime llama.cpp", text);
                Assert.Contains("EmbeddingGemma 2", text);

                var help = GpuTexts.Help(lang);
                Assert.Contains("/gpu knowledge", help);
                Assert.Contains("GPU-01–08", help);

                Assert.Contains("knowledge", GpuTexts.KnowledgeUsage("bad", lang));
                Assert.Contains("GPU/Reports/knowledge-x.json", GpuTexts.KnowledgeReportSaved("GPU/Reports/knowledge-x.json", lang));
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ==================== команда /gpu knowledge ====================

    [Fact]
    public void Command_GpuKnowledge_ReturnsReport_AndSavesJson()
    {
        using var ws = new TestWorkspace("gpu-knowledge-cmd");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);

        var knowledge = app.ChatService.ExecuteCommand(null, "/gpu knowledge");

        Assert.True(knowledge.Handled);
        Assert.False(knowledge.IsError);
        Assert.Equal("gpu_knowledge", knowledge.Action);
        Assert.Contains("NOMAD GPU ENGINE — Knowledge & Vector Computing (GPU-08)", knowledge.Text);
        Assert.Contains("EMBEDDINGS", knowledge.Text);
        Assert.Contains("KB_INDEXING", knowledge.Text);
        Assert.Contains("VECTOR_SEARCH", knowledge.Text);
        Assert.Contains("VECTOR_COMPARE", knowledge.Text);
        Assert.Contains("CPU", knowledge.Text);

        var saved = app.ChatService.ExecuteCommand(null, "/gpu knowledge report");
        Assert.Equal("gpu_knowledge_report", saved.Action);
        Assert.False(saved.IsError);
        Assert.Contains("Звіт Knowledge & Vector Computing збережено: GPU/Reports/knowledge-", saved.Text);
        Assert.Single(Directory.GetFiles(Path.Combine(ws.Root, "GPU", "Reports"), "knowledge-*.json"));

        var bad = app.ChatService.ExecuteCommand(null, "/gpu knowledge bad");
        Assert.Equal("gpu_knowledge_usage", bad.Action);
        Assert.True(bad.IsError);
        Assert.Contains("/gpu knowledge report", bad.Text);

        var en = app.ChatService.ExecuteCommand(null, "/gpu knowledge", new ChatSettings { UiLanguage = "en", ResponseLanguage = "en" });
        Assert.Equal("gpu_knowledge", en.Action);
        Assert.Contains("NOMAD GPU ENGINE — Knowledge & Vector Computing (GPU-08)", en.Text);
        Assert.Contains("Embedding runtime launch plan (GPU-08):", en.Text);

        var logs = Directory.GetFiles(Path.Combine(ws.Root, "data", "logs"), "*.log").Select(ReadShared).ToList();
        Assert.Contains("[gpu] GPU-08: оцінка Knowledge & Vector Computing:", string.Join("\n", logs));
        using var cn = new SqliteConnection($"Data Source={app.Paths.DatabasePath}");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM system_events WHERE kind = 'gpu' AND source = 'knowledge';";
        Assert.True(Convert.ToInt64(cmd.ExecuteScalar()) >= 1);
    }

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }
}
