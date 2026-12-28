using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Gpu;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;

namespace Nomad.Tests;

/// <summary>
/// GPU-03: NOMAD GPU ENGINE — CPU-GPU Execution Mode. Перевіряються: режими CPU/CPU-GPU/GPU/AUTO,
/// єдиний інтерфейс виконання (план → обробник → результат), вибір backend/пристрою, Fallback Manager
/// (планований і під час виконання, лише коли безпечно й дозволено), тайм-аут GPU-обробника, інтеграція
/// з конфігурацією (/gpu mode → config/nomad.local.json), журналювання, команди /gpu mode та /gpu exec.
/// Обчислення на GPU не виконуються: GPU-обробників у продукті немає (GPU-04+).
/// </summary>
public sealed class GpuExecutionTests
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

    private sealed class FakeDetector : IGpuDetector
    {
        public GpuHardwareReport Detect() => new()
        {
            GeneratedAt = "2026-12-26T16:00:00.0000000+02:00",
            Platform = "Windows test",
            DetectionStatus = GpuDetectionStatuses.Detected,
            DetectionDetail = "Виявлено графічних адаптерів: 1.",
            Source = "fake-source",
            Devices = new[] { new GpuDeviceInfo { Index = 1, Name = "Intel(R) HD Graphics 4600", VendorId = "8086", DeviceId = "0412" } }
        };
    }

    private sealed class FakeProbe : IGpuApiProbe
    {
        private readonly Func<GpuApiProbeOutcome> _probe;
        public string Backend { get; }
        public FakeProbe(string backend, Func<GpuApiProbeOutcome> probe) { Backend = backend; _probe = probe; }
        public GpuApiProbeOutcome Probe() => _probe();
    }

    private sealed class FakeHandler : IGpuExecutionHandler
    {
        private readonly Func<GpuExecutionRequest, GpuExecutionPlan, GpuExecutionResult> _execute;
        public string Backend { get; }
        public IReadOnlyList<string> Operations { get; }
        public int Calls;

        public FakeHandler(string backend, Func<GpuExecutionRequest, GpuExecutionPlan, GpuExecutionResult>? execute = null,
            IReadOnlyList<string>? operations = null)
        {
            Backend = backend;
            Operations = operations ?? GpuOperations.All;
            _execute = execute ?? ((req, plan) => new GpuExecutionResult
            {
                Status = GpuExecutionStatuses.Ok, BackendUsed = backend, ModeUsed = plan.EffectiveMode, Plan = plan, Output = backend + "-ok"
            });
        }

        public GpuExecutionResult Execute(GpuExecutionRequest request, GpuExecutionPlan plan) { Calls++; return _execute(request, plan); }
    }

    private static readonly Func<DateTimeOffset> Clock = () => new DateTimeOffset(2026, 12, 26, 16, 0, 0, TimeSpan.FromHours(2));

    private static GpuExecutionPolicy Policy(bool enabled = false, string mode = GpuModes.Cpu, string? sessionMode = null,
        string preferredBackend = GpuBackends.Auto, string preferredDevice = "AUTO", bool cpuFallback = true,
        bool allowExperimental = false, string gpuLayers = "AUTO") => new()
    {
        Enabled = enabled, ConfiguredMode = mode, SessionMode = sessionMode, PreferredBackend = preferredBackend,
        PreferredDevice = preferredDevice, CpuFallback = cpuFallback, AllowExperimental = allowExperimental, GpuLayers = gpuLayers
    };

    private static GpuApiDevice GpuDevice(string name = "Intel(R) HD Graphics 4600") => new()
    {
        Name = name, Vendor = "Intel(R) Corporation", DeviceType = "GPU", ApiVersion = "OpenCL 2.0 ", DriverVersion = "20.19.15.4531",
        MemoryBytes = 1073741824, Source = "OpenCL:clGetDeviceInfo"
    };

    private static GpuBackendInfo Backend(string name, string status, string reason = "", params GpuApiDevice[] devices) => new()
    {
        Backend = name, DisplayName = GpuBackendManager.DisplayName(name), SupportStatus = status, Reason = reason, Devices = devices,
        ApiStatus = name == GpuBackends.Cpu ? GpuApiStatuses.NotApplicable : GpuApiStatuses.Available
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

    private static GpuBackendDiscoveryReport RealisticReport() => Report(
        Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported, "обов'язковий CPU backend."),
        Backend(GpuBackends.OpenCl, GpuSupportStatuses.Unsupported, "API OpenCL доступний, виконання не реалізовано.", GpuDevice()),
        Backend(GpuBackends.Vulkan, GpuSupportStatuses.NoDriver, "ICD Vulkan не зареєстровано."),
        Backend(GpuBackends.Cuda, GpuSupportStatuses.NoDriver, "nvcuda.dll не знайдена."),
        Backend(GpuBackends.Sycl, GpuSupportStatuses.NoBackend, "Backend SYCL не реалізовано."));

    private static GpuBackendDiscoveryReport SupportedOpenClReport(params GpuApiDevice[] devices) => Report(
        Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported, "обов'язковий CPU backend."),
        Backend(GpuBackends.OpenCl, GpuSupportStatuses.Supported, "тестовий підтримуваний GPU backend.", devices.Length > 0 ? devices : new[] { GpuDevice() }));

    private static GpuBackendDiscoveryReport WithEntry(GpuBackendDiscoveryReport report, string backend, string op, string status)
    {
        var entries = report.Matrix.Entries
            .Select(e => e.Backend == backend && e.Operation == op ? e with { Status = status } : e).ToList();
        return report with { Matrix = report.Matrix with { Entries = entries } };
    }

    private static GpuBackendManager FakeManager(out List<FakeProbe> probes)
    {
        probes = new List<FakeProbe>
        {
            new(GpuBackends.Cpu, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Cpu, LibraryName = "NOMAD CPU engine", LibraryStatus = GpuLibraryStatuses.Present,
                ApiStatus = GpuApiStatuses.NotApplicable
            }),
            new(GpuBackends.OpenCl, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.OpenCl, LibraryName = "OpenCL.dll", LibraryStatus = GpuLibraryStatuses.Present,
                LibraryVersion = "3.0.6.0", ApiStatus = GpuApiStatuses.Available, Detail = "API OpenCL відповів.",
                Devices = new[] { GpuDevice() }
            }),
            new(GpuBackends.Vulkan, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Vulkan, LibraryName = "vulkan-1.dll", LibraryStatus = GpuLibraryStatuses.Present,
                ApiStatus = GpuApiStatuses.NoDriver, Detail = "ICD Vulkan не зареєстровано."
            }),
            new(GpuBackends.Cuda, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Cuda, LibraryName = "nvcuda.dll", LibraryStatus = GpuLibraryStatuses.Absent,
                ApiStatus = GpuApiStatuses.NoDriver, Detail = "nvcuda.dll не знайдена."
            }),
            new(GpuBackends.Sycl, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Sycl, LibraryName = "sycl.dll", LibraryStatus = GpuLibraryStatuses.Absent,
                ApiStatus = GpuApiStatuses.NoBackend, Detail = "Backend SYCL у NOMAD не реалізовано."
            })
        };
        return new GpuBackendManager(probes);
    }

    private static GpuExecutionPlan Plan(GpuExecutionRequest request, GpuExecutionPolicy policy,
        Func<GpuBackendDiscoveryReport?>? backends = null, IReadOnlyList<IGpuExecutionHandler>? handlers = null)
        => GpuExecutionPlanner.Plan(request, policy, backends ?? (() => RealisticReport()), handlers, Clock);

    private static GpuExecutionService Service(GpuExecutionPolicy policy, Func<GpuBackendDiscoveryReport?>? backends,
        FakeLog log, int timeoutMs = 1000) =>
        new(() => policy, backends ?? (() => RealisticReport()), () => timeoutMs, log, null, Clock);

    // ==================== планувальник: режими та fallback ====================

    [Fact]
    public void Planner_CpuMode_SelectsCpu_WithoutBackendCheck()
    {
        var called = false;
        var plan = Plan(new GpuExecutionRequest(), Policy(enabled: false, mode: GpuModes.Cpu),
            () => { called = true; return RealisticReport(); });

        Assert.True(plan.Runnable);
        Assert.Equal(GpuOperations.LlmInference, plan.Operation);
        Assert.Equal(GpuModes.Cpu, plan.ConfiguredMode);
        Assert.Equal(GpuModes.Cpu, plan.RequestedMode);
        Assert.Equal(GpuModes.Cpu, plan.EffectiveMode);
        Assert.Equal(GpuBackends.Cpu, plan.SelectedBackend);
        Assert.Equal("CPU", plan.SelectedDevice);
        Assert.False(plan.FallbackUsed);
        Assert.Equal(GpuFallbackCodes.None, plan.FallbackReasonCode);
        Assert.Equal("", plan.FallbackReason);
        Assert.Equal(GpuBackends.Cpu, plan.Launch.Backend);
        Assert.Equal("CPU", plan.Launch.Device);
        Assert.Equal("0", plan.Launch.GpuLayers);
        Assert.Equal(GpuModes.Cpu, plan.Launch.Mode);
        Assert.Equal(GpuAccelerationStatuses.NotImplemented, plan.AccelerationStatus);
        Assert.Equal("2026-12-26T16:00:00.0000000+02:00", plan.CreatedAt);
        Assert.False(called);
    }

    [Fact]
    public void Planner_CpuMode_UnsupportedOperation_Rejected()
    {
        var plan = Plan(new GpuExecutionRequest { Operation = GpuOperations.ImageProcessing }, Policy(mode: GpuModes.Cpu));

        Assert.False(plan.Runnable);
        Assert.Equal(GpuModes.None, plan.EffectiveMode);
        Assert.Equal(GpuBackends.None, plan.SelectedBackend);
        Assert.Equal("NONE", plan.SelectedDevice);
        Assert.Equal(GpuBackends.None, plan.Launch.Backend);
        Assert.Equal(GpuFallbackCodes.OperationNotOnCpu, plan.FallbackReasonCode);
        Assert.Contains("IMAGE_PROCESSING", plan.FallbackReason);
        Assert.False(plan.FallbackUsed);
    }

    [Fact]
    public void Planner_RequestMode_OverridesSessionAndConfig()
    {
        var session = Plan(new GpuExecutionRequest(), Policy(mode: GpuModes.Cpu, sessionMode: GpuModes.CpuGpu));
        Assert.Equal(GpuModes.CpuGpu, session.RequestedMode);
        Assert.Equal(GpuModes.Cpu, session.EffectiveMode);
        Assert.True(session.FallbackUsed);
        Assert.Equal(GpuFallbackCodes.Disabled, session.FallbackReasonCode);

        var request = Plan(new GpuExecutionRequest { RequestedMode = "cpu-gpu" }, Policy(mode: GpuModes.Gpu));
        Assert.Equal(GpuModes.CpuGpu, request.RequestedMode);
        Assert.Equal(GpuFallbackCodes.Disabled, request.FallbackReasonCode);

        var invalid = Plan(new GpuExecutionRequest { RequestedMode = "turbo" }, Policy(mode: GpuModes.Cpu));
        Assert.Equal(GpuModes.Cpu, invalid.RequestedMode);
        Assert.Equal(GpuModes.Cpu, invalid.EffectiveMode);
        Assert.Equal(GpuFallbackCodes.None, invalid.FallbackReasonCode);
    }

    [Fact]
    public void Planner_Disabled_ExplicitGpu_FallsBackToCpu_WithReason()
    {
        var plan = Plan(new GpuExecutionRequest(), Policy(enabled: false, mode: GpuModes.Gpu));

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Gpu, plan.RequestedMode);
        Assert.Equal(GpuModes.Cpu, plan.EffectiveMode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(GpuFallbackCodes.Disabled, plan.FallbackReasonCode);
        Assert.Contains("gpuEngine.enabled=false", plan.FallbackReason);
        Assert.Equal(GpuBackends.Cpu, plan.SelectedBackend);
        Assert.Equal(GpuModes.Cpu, plan.Launch.Mode);
        Assert.Contains(plan.Diagnostics, d => d.Contains("Fallback на CPU (DISABLED)"));
    }

    [Fact]
    public void Planner_Disabled_CpuFallbackFalse_Rejected()
    {
        var plan = Plan(new GpuExecutionRequest(), Policy(enabled: false, mode: GpuModes.Gpu, cpuFallback: false));

        Assert.False(plan.Runnable);
        Assert.Equal(GpuModes.None, plan.EffectiveMode);
        Assert.Equal(GpuBackends.None, plan.SelectedBackend);
        Assert.False(plan.FallbackUsed);
        Assert.Equal(GpuFallbackCodes.CpuFallbackDisabled, plan.FallbackReasonCode);
        Assert.Contains("Повернення на CPU заборонено", plan.FallbackReason);
        Assert.Contains(plan.Diagnostics, d => d.Contains("cpuFallback=false"));
    }

    [Fact]
    public void Planner_Disabled_UnsupportedOnCpu_Rejected_NotFallback()
    {
        var plan = Plan(new GpuExecutionRequest { Operation = GpuOperations.ImageProcessing },
            Policy(enabled: false, mode: GpuModes.Gpu));

        Assert.False(plan.Runnable);
        Assert.Equal(GpuModes.None, plan.EffectiveMode);
        Assert.Equal(GpuFallbackCodes.OperationNotOnCpu, plan.FallbackReasonCode);
        Assert.Contains("CPU не підтримує операцію IMAGE_PROCESSING", plan.FallbackReason);
    }

    [Fact]
    public void Planner_Auto_ChoosesCpu_WithoutBackendCheck_AndNotAsFallback()
    {
        var called = false;
        var plan = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Auto),
            () => { called = true; return RealisticReport(); });

        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Auto, plan.RequestedMode);
        Assert.Equal(GpuModes.Cpu, plan.EffectiveMode);
        Assert.Equal(GpuBackends.Cpu, plan.SelectedBackend);
        Assert.False(plan.FallbackUsed);
        Assert.Equal(GpuFallbackCodes.AutoCpu, plan.FallbackReasonCode);
        Assert.Contains("AUTO", plan.FallbackReason);
        Assert.False(called);

        var unsupported = Plan(new GpuExecutionRequest { Operation = GpuOperations.Math }, Policy(enabled: true, mode: GpuModes.Auto));
        Assert.False(unsupported.Runnable);
        Assert.Equal(GpuFallbackCodes.OperationNotOnCpu, unsupported.FallbackReasonCode);
    }

    [Fact]
    public void Planner_GpuModes_PreferredCpu_FallsBack_WithPreferredCpu()
    {
        var called = false;
        var plan = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.CpuGpu, preferredBackend: GpuBackends.Cpu),
            () => { called = true; return RealisticReport(); });

        Assert.Equal(GpuModes.Cpu, plan.EffectiveMode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(GpuFallbackCodes.PreferredCpu, plan.FallbackReasonCode);
        Assert.Contains("preferredBackend=CPU", plan.FallbackReason);
        Assert.False(called);
    }

    [Fact]
    public void Planner_RealisticBackends_NoGpuBackend_FallbackToCpu()
    {
        var calls = 0;
        var plan = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu),
            () => { calls++; return RealisticReport(); });

        Assert.Equal(1, calls);
        Assert.True(plan.Runnable);
        Assert.Equal(GpuModes.Cpu, plan.EffectiveMode);
        Assert.True(plan.FallbackUsed);
        Assert.Equal(GpuFallbackCodes.NoGpuBackend, plan.FallbackReasonCode);
        Assert.Contains("OPENCL=UNSUPPORTED", plan.FallbackReason);
        Assert.Contains("VULKAN=NO_DRIVER", plan.FallbackReason);
        Assert.Equal(GpuBackends.Cpu, plan.SelectedBackend);
        Assert.Equal("0", plan.Launch.GpuLayers);
    }

    [Fact]
    public void Planner_NoBackendReport_BackendCheckPending()
    {
        var none = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu), () => null);
        Assert.Equal(GpuFallbackCodes.BackendCheckPending, none.FallbackReasonCode);
        Assert.Equal(GpuModes.Cpu, none.EffectiveMode);

        var empty = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu), () => new GpuBackendDiscoveryReport());
        Assert.Equal(GpuFallbackCodes.BackendCheckPending, empty.FallbackReasonCode);
    }

    [Fact]
    public void Planner_PreferredSpecificBackendMissing_NoGpuBackend()
    {
        var plan = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu, preferredBackend: GpuBackends.Cuda),
            () => Report(Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported), Backend(GpuBackends.OpenCl, GpuSupportStatuses.Unsupported, "x", GpuDevice())));

        Assert.Equal(GpuFallbackCodes.NoGpuBackend, plan.FallbackReasonCode);
        Assert.Contains("backend CUDA відсутній", plan.FallbackReason);
    }

    [Fact]
    public void Planner_Experimental_NotAllowed_FallsBack_AllowedWithHandler_SelectsGpu()
    {
        var report = Report(
            Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported),
            Backend(GpuBackends.OpenCl, GpuSupportStatuses.Experimental, "legacy", GpuDevice()));
        var handlers = new IGpuExecutionHandler[] { new FakeHandler(GpuBackends.OpenCl) };

        var blocked = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu), () => report, handlers);
        Assert.Equal(GpuModes.Cpu, blocked.EffectiveMode);
        Assert.Equal(GpuFallbackCodes.ExperimentalNotAllowed, blocked.FallbackReasonCode);

        var request = new GpuExecutionRequest
        {
            ModelId = "qwen2.5-0.5b", ModelFormat = "GGUF", Quantization = "Q4_K_M", ContextSize = 2048,
            GpuLayers = "12", EstimatedMemoryBytes = 123
        };
        var gpu = Plan(request, Policy(enabled: true, mode: GpuModes.Gpu, allowExperimental: true), () => report, handlers);
        Assert.True(gpu.Runnable);
        Assert.Equal(GpuModes.Gpu, gpu.EffectiveMode);
        Assert.Equal(GpuBackends.OpenCl, gpu.SelectedBackend);
        Assert.Equal("Intel(R) HD Graphics 4600", gpu.SelectedDevice);
        Assert.False(gpu.FallbackUsed);
        Assert.Equal(GpuFallbackCodes.None, gpu.FallbackReasonCode);
        Assert.Equal(GpuBackends.OpenCl, gpu.Launch.Backend);
        Assert.Equal(GpuModes.Gpu, gpu.Launch.Mode);
        Assert.Equal("12", gpu.Launch.GpuLayers);
        Assert.Equal("qwen2.5-0.5b", gpu.Launch.Parameters["modelId"]);
        Assert.Equal("GGUF", gpu.Launch.Parameters["modelFormat"]);
        Assert.Equal("Q4_K_M", gpu.Launch.Parameters["quantization"]);
        Assert.Equal("2048", gpu.Launch.Parameters["contextSize"]);
        Assert.Equal("123", gpu.Launch.Parameters["estimatedMemoryBytes"]);
        Assert.Equal("LLM_INFERENCE", gpu.Launch.Parameters["operation"]);

        var hybrid = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.CpuGpu, allowExperimental: true), () => report, handlers);
        Assert.Equal(GpuModes.CpuGpu, hybrid.EffectiveMode);
        Assert.Equal(GpuModes.CpuGpu, hybrid.Launch.Mode);
        Assert.Equal("AUTO", hybrid.Launch.GpuLayers);
    }

    [Fact]
    public void Planner_SupportedBackend_WithoutHandler_GpuHandlerMissing()
    {
        var report = SupportedOpenClReport();

        var fallback = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu), () => report);
        Assert.Equal(GpuModes.Cpu, fallback.EffectiveMode);
        Assert.True(fallback.FallbackUsed);
        Assert.Equal(GpuFallbackCodes.GpuHandlerMissing, fallback.FallbackReasonCode);
        Assert.Contains("GPU-обробник для OPENCL", fallback.FallbackReason);
        Assert.Contains("GPU-04+", fallback.FallbackReason);

        var rejected = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu, cpuFallback: false), () => report);
        Assert.False(rejected.Runnable);
        Assert.Equal(GpuModes.None, rejected.EffectiveMode);
        Assert.Equal(GpuFallbackCodes.CpuFallbackDisabled, rejected.FallbackReasonCode);
    }

    [Fact]
    public void Planner_SupportedBackend_OperationUnsupportedInMatrix_FallsBack()
    {
        var report = WithEntry(SupportedOpenClReport(), GpuBackends.OpenCl, GpuOperations.LlmInference, GpuSupportStatuses.Unsupported);
        var plan = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu), () => report,
            new IGpuExecutionHandler[] { new FakeHandler(GpuBackends.OpenCl) });

        Assert.Equal(GpuModes.Cpu, plan.EffectiveMode);
        Assert.Equal(GpuFallbackCodes.OperationUnsupported, plan.FallbackReasonCode);
        Assert.Contains("не підтримується GPU backend", plan.FallbackReason);
    }

    [Fact]
    public void Planner_PreferredDevice_Selection()
    {
        var report = Report(
            Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported),
            Backend(GpuBackends.OpenCl, GpuSupportStatuses.Supported, "ok",
                new GpuApiDevice { Name = "Intel(R) Core(TM) i3-4330TE CPU", DeviceType = "CPU", ApiVersion = "OpenCL 1.2" },
                GpuDevice("Intel(R) HD Graphics 4600")));
        var handlers = new IGpuExecutionHandler[] { new FakeHandler(GpuBackends.OpenCl) };

        var auto = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu), () => report, handlers);
        Assert.Equal("Intel(R) HD Graphics 4600", auto.SelectedDevice);

        var partial = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu, preferredDevice: "i3-4330TE"), () => report, handlers);
        Assert.Equal("Intel(R) Core(TM) i3-4330TE CPU", partial.SelectedDevice);
        Assert.Contains(partial.Diagnostics, d => d.Contains("запитано i3-4330TE"));

        var missing = Plan(new GpuExecutionRequest(), Policy(enabled: true, mode: GpuModes.Gpu, preferredDevice: "NVIDIA RTX"), () => report, handlers);
        Assert.Equal("Intel(R) HD Graphics 4600", missing.SelectedDevice);
        Assert.Contains(missing.Diagnostics, d => d.Contains("не знайдено"));
    }

    [Fact]
    public void Planner_NormalizeMode_And_Layers()
    {
        Assert.Equal(GpuModes.Cpu, GpuExecutionPlanner.NormalizeMode("cpu"));
        Assert.Equal(GpuModes.CpuGpu, GpuExecutionPlanner.NormalizeMode(" CPU-GPU "));
        Assert.Equal(GpuModes.Gpu, GpuExecutionPlanner.NormalizeMode("Gpu"));
        Assert.Equal(GpuModes.Auto, GpuExecutionPlanner.NormalizeMode("auto"));
        Assert.Null(GpuExecutionPlanner.NormalizeMode("turbo"));
        Assert.Null(GpuExecutionPlanner.NormalizeMode(""));
        Assert.Null(GpuExecutionPlanner.NormalizeMode(null));

        Assert.Equal("AUTO", GpuExecutionPlanner.NormalizeGpuLayers("auto"));
        Assert.Equal("12", GpuExecutionPlanner.NormalizeGpuLayers(" 12 "));
        Assert.Equal("0", GpuExecutionPlanner.NormalizeGpuLayers("0"));
        Assert.Equal("AUTO", GpuExecutionPlanner.NormalizeGpuLayers("1000"));
        Assert.Equal("AUTO", GpuExecutionPlanner.NormalizeGpuLayers("abc"));
        Assert.Equal("AUTO", GpuExecutionPlanner.NormalizeGpuLayers(null));
    }

    [Fact]
    public void Operations_Parse_Aliases()
    {
        Assert.Equal(GpuOperations.LlmInference, GpuOperations.Parse("llm"));
        Assert.Equal(GpuOperations.LlmInference, GpuOperations.Parse("LLM_INFERENCE"));
        Assert.Equal(GpuOperations.Embeddings, GpuOperations.Parse("embedding"));
        Assert.Equal(GpuOperations.VectorSearch, GpuOperations.Parse("vector-search"));
        Assert.Equal(GpuOperations.ImageProcessing, GpuOperations.Parse("image"));
        Assert.Equal(GpuOperations.AudioProcessing, GpuOperations.Parse("audio"));
        Assert.Equal(GpuOperations.Math, GpuOperations.Parse("math"));
        Assert.Null(GpuOperations.Parse("unknown"));
        Assert.Null(GpuOperations.Parse(""));
    }

    // ==================== сервіс виконання: обробники, fallback, тайм-аут ====================

    [Fact]
    public void Service_CpuMode_ExecutesCpuHandler_ReturnsOk_Logs()
    {
        var log = new FakeLog();
        var cpu = new FakeHandler(GpuBackends.Cpu);
        var svc = Service(Policy(mode: GpuModes.Cpu), null, log);

        var r = svc.Execute(new GpuExecutionRequest(), cpu);

        Assert.Equal(GpuExecutionStatuses.Ok, r.Status);
        Assert.Equal(GpuBackends.Cpu, r.BackendUsed);
        Assert.Equal(GpuModes.Cpu, r.ModeUsed);
        Assert.Equal(1, r.Attempts);
        Assert.False(r.FallbackUsed);
        Assert.Equal("CPU-ok", r.Output);
        Assert.Equal(1, cpu.Calls);
        Assert.True(r.DurationMs >= 0);
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Виконання операції LLM_INFERENCE: режим запиту CPU; фактичний режим CPU; backend CPU; пристрій CPU; запуск: mode=CPU, backend=CPU, device=CPU, gpuLayers=0."));
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Виконання операції LLM_INFERENCE завершено: статус OK; backend CPU; режим CPU; спроби 1; тривалість"));
    }

    [Fact]
    public void Service_CpuMode_WithoutHandler_Fails()
    {
        var log = new FakeLog();
        var svc = Service(Policy(mode: GpuModes.Cpu), null, log);

        var r = svc.Execute(new GpuExecutionRequest(), null);

        Assert.Equal(GpuExecutionStatuses.Failed, r.Status);
        Assert.Equal(GpuBackends.None, r.BackendUsed);
        Assert.Equal(GpuModes.None, r.ModeUsed);
        Assert.Equal(0, r.Attempts);
        Assert.Contains("CPU-обробник не надано", r.Error);
        Assert.Contains(log.Lines, l => l.StartsWith("[warn][gpu]") && l.Contains("CPU-обробник не надано"));
    }

    [Fact]
    public void Service_CpuHandlerReturnsFailed_Fails()
    {
        var svc = Service(Policy(mode: GpuModes.Cpu), null, new FakeLog());
        var cpu = new FakeHandler(GpuBackends.Cpu, (req, plan) => new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Failed, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = plan, Error = "boom"
        });

        var r = svc.Execute(new GpuExecutionRequest(), cpu);

        Assert.Equal(GpuExecutionStatuses.Failed, r.Status);
        Assert.Equal(GpuBackends.Cpu, r.BackendUsed);
        Assert.Equal(1, r.Attempts);
        Assert.Equal("boom", r.Error);
    }

    [Fact]
    public void Service_GpuMode_Disabled_PlannedFallback_ReturnsFallbackOk()
    {
        var log = new FakeLog();
        var cpu = new FakeHandler(GpuBackends.Cpu);
        var svc = Service(Policy(enabled: false, mode: GpuModes.Gpu), null, log);

        var r = svc.Execute(new GpuExecutionRequest(), cpu);

        Assert.Equal(GpuExecutionStatuses.FallbackOk, r.Status);
        Assert.Equal(GpuBackends.Cpu, r.BackendUsed);
        Assert.Equal(GpuModes.Cpu, r.ModeUsed);
        Assert.True(r.FallbackUsed);
        Assert.Equal(1, r.Attempts);
        Assert.Equal(GpuFallbackCodes.Disabled, r.Plan.FallbackReasonCode);
        Assert.Contains("gpuEngine.enabled=false", r.FallbackReason);
        Assert.Equal(1, cpu.Calls);
        Assert.Contains(log.Lines, l => l.StartsWith("[warn][gpu] Fallback на CPU (DISABLED):"));
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Виконання операції LLM_INFERENCE завершено: статус FALLBACK_OK; backend CPU; режим CPU; спроби 1;"));
    }

    [Fact]
    public void Service_Rejected_NoHandlerCall()
    {
        var log = new FakeLog();
        var cpu = new FakeHandler(GpuBackends.Cpu);
        var svc = Service(Policy(enabled: false, mode: GpuModes.Gpu, cpuFallback: false), null, log);

        var r = svc.Execute(new GpuExecutionRequest(), cpu);

        Assert.Equal(GpuExecutionStatuses.Rejected, r.Status);
        Assert.Equal(GpuBackends.None, r.BackendUsed);
        Assert.Equal(GpuModes.None, r.ModeUsed);
        Assert.Equal(0, r.Attempts);
        Assert.False(r.FallbackUsed);
        Assert.Contains("Повернення на CPU заборонено", r.FallbackReason);
        Assert.Equal(0, cpu.Calls);
        Assert.Contains(log.Lines, l => l.StartsWith("[warn][gpu]") && l.Contains("відхилено планом (CPU_FALLBACK_DISABLED)"));
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Виконання операції LLM_INFERENCE завершено: статус REJECTED;"));
    }

    [Fact]
    public void Service_GpuHandlerSucceeds_ReturnsOk_WithGpuBackend()
    {
        var log = new FakeLog();
        var gpu = new FakeHandler(GpuBackends.OpenCl);
        var cpu = new FakeHandler(GpuBackends.Cpu);
        var svc = Service(Policy(enabled: true, mode: GpuModes.CpuGpu), () => SupportedOpenClReport(), log);
        svc.RegisterHandler(gpu);

        var r = svc.Execute(new GpuExecutionRequest(), cpu);

        Assert.Equal(GpuExecutionStatuses.Ok, r.Status);
        Assert.Equal(GpuBackends.OpenCl, r.BackendUsed);
        Assert.Equal(GpuModes.CpuGpu, r.ModeUsed);
        Assert.Equal(1, r.Attempts);
        Assert.False(r.FallbackUsed);
        Assert.Equal("OPENCL-ok", r.Output);
        Assert.Equal(1, gpu.Calls);
        Assert.Equal(0, cpu.Calls);
    }

    [Fact]
    public void Service_GpuHandlerFails_FallbackToCpu_ReturnsFallbackOk()
    {
        var log = new FakeLog();
        var gpu = new FakeHandler(GpuBackends.OpenCl, (req, plan) => new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Failed, BackendUsed = GpuBackends.OpenCl, ModeUsed = plan.EffectiveMode, Plan = plan, Error = "gpu-boom"
        });
        var cpu = new FakeHandler(GpuBackends.Cpu);
        var svc = Service(Policy(enabled: true, mode: GpuModes.Gpu), () => SupportedOpenClReport(), log);
        svc.RegisterHandler(gpu);

        var r = svc.Execute(new GpuExecutionRequest(), cpu);

        Assert.Equal(GpuExecutionStatuses.FallbackOk, r.Status);
        Assert.Equal(GpuBackends.Cpu, r.BackendUsed);
        Assert.Equal(GpuModes.Cpu, r.ModeUsed);
        Assert.True(r.FallbackUsed);
        Assert.Equal(2, r.Attempts);
        Assert.Equal(GpuFallbackCodes.GpuExecutionFailed, r.Plan.FallbackReasonCode);
        Assert.Contains("GPU-виконання на OPENCL не вдалося: gpu-boom", r.FallbackReason);
        Assert.Equal("CPU-ok", r.Output);
        Assert.Equal(1, gpu.Calls);
        Assert.Equal(1, cpu.Calls);
        Assert.Contains(log.Lines, l => l.StartsWith("[warn][gpu] Операція LLM_INFERENCE на OPENCL не вдалася: gpu-boom"));
        Assert.Contains(log.Lines, l => l.StartsWith("[warn][gpu] Fallback на CPU (GPU_EXECUTION_FAILED): gpu-boom"));
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Виконання операції LLM_INFERENCE завершено: статус FALLBACK_OK; backend CPU; режим CPU; спроби 2;"));
    }

    [Fact]
    public void Service_GpuHandlerThrows_FallbackToCpu()
    {
        var gpu = new FakeHandler(GpuBackends.OpenCl, (req, plan) => throw new InvalidOperationException("kaboom"));
        var cpu = new FakeHandler(GpuBackends.Cpu);
        var svc = Service(Policy(enabled: true, mode: GpuModes.Gpu), () => SupportedOpenClReport(), new FakeLog());
        svc.RegisterHandler(gpu);

        var r = svc.Execute(new GpuExecutionRequest(), cpu);

        Assert.Equal(GpuExecutionStatuses.FallbackOk, r.Status);
        Assert.Equal(2, r.Attempts);
        Assert.Contains("виняток обробника OPENCL: InvalidOperationException: kaboom", r.FallbackReason);
        Assert.Equal(1, cpu.Calls);
    }

    [Fact]
    public void Service_GpuHandlerFails_CpuFallbackDisabled_Failed()
    {
        var gpu = new FakeHandler(GpuBackends.OpenCl, (req, plan) => new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Failed, BackendUsed = GpuBackends.OpenCl, ModeUsed = plan.EffectiveMode, Plan = plan, Error = "gpu-boom"
        });
        var cpu = new FakeHandler(GpuBackends.Cpu);
        var svc = Service(Policy(enabled: true, mode: GpuModes.Gpu, cpuFallback: false), () => SupportedOpenClReport(), new FakeLog());
        svc.RegisterHandler(gpu);

        var r = svc.Execute(new GpuExecutionRequest(), cpu);

        Assert.Equal(GpuExecutionStatuses.Failed, r.Status);
        Assert.Equal(GpuBackends.OpenCl, r.BackendUsed);
        Assert.Equal(GpuModes.Gpu, r.ModeUsed);
        Assert.Equal(1, r.Attempts);
        Assert.Contains("Повернення на CPU заборонено", r.Error);
        Assert.Equal(0, cpu.Calls);
    }

    [Fact]
    public void Service_GpuHandlerFails_CpuCannotDoOperation_Failed_NotFallback()
    {
        var report = WithEntry(SupportedOpenClReport(), GpuBackends.OpenCl, GpuOperations.ImageProcessing, GpuSupportStatuses.Supported);
        var gpu = new FakeHandler(GpuBackends.OpenCl, (req, plan) => new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Failed, BackendUsed = GpuBackends.OpenCl, ModeUsed = plan.EffectiveMode, Plan = plan, Error = "img-boom"
        }, new[] { GpuOperations.ImageProcessing });
        var cpu = new FakeHandler(GpuBackends.Cpu);
        var svc = Service(Policy(enabled: true, mode: GpuModes.Gpu), () => report, new FakeLog());
        svc.RegisterHandler(gpu);

        var r = svc.Execute(new GpuExecutionRequest { Operation = GpuOperations.ImageProcessing }, cpu);

        Assert.Equal(GpuExecutionStatuses.Failed, r.Status);
        Assert.Equal(GpuBackends.OpenCl, r.BackendUsed);
        Assert.Equal(1, r.Attempts);
        Assert.Contains("Fallback неможливий: операція IMAGE_PROCESSING не підтримується на CPU", r.Error);
        Assert.Equal(0, cpu.Calls);
    }

    [Fact]
    public void Service_GpuHandlerTimeout_FallbackToCpu()
    {
        var gpu = new FakeHandler(GpuBackends.OpenCl, (req, plan) =>
        {
            Thread.Sleep(500);
            return new GpuExecutionResult { Status = GpuExecutionStatuses.Ok, BackendUsed = GpuBackends.OpenCl, ModeUsed = plan.EffectiveMode, Plan = plan };
        });
        var cpu = new FakeHandler(GpuBackends.Cpu);
        var svc = Service(Policy(enabled: true, mode: GpuModes.Gpu), () => SupportedOpenClReport(), new FakeLog(), timeoutMs: 60);
        svc.RegisterHandler(gpu);

        var r = svc.Execute(new GpuExecutionRequest(), cpu);

        Assert.Equal(GpuExecutionStatuses.FallbackOk, r.Status);
        Assert.Equal(2, r.Attempts);
        Assert.Contains("перевищено тайм-аут операції (60 мс", r.FallbackReason);
        Assert.Equal(1, cpu.Calls);
    }

    [Fact]
    public void Service_RegisterHandler_ReplacesSameBackend()
    {
        var svc = Service(Policy(mode: GpuModes.Cpu), null, new FakeLog());
        var first = new FakeHandler(GpuBackends.Cpu);
        var second = new FakeHandler(GpuBackends.Cpu, (req, plan) => new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Ok, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = plan, Output = "second"
        });

        svc.RegisterHandler(first);
        svc.RegisterHandler(second);

        Assert.Equal(new[] { GpuBackends.Cpu }, svc.RegisteredBackends);
        var r = svc.Execute(new GpuExecutionRequest(), null);
        Assert.Equal(GpuExecutionStatuses.Ok, r.Status);
        Assert.Equal("second", r.Output);
        Assert.Equal(0, first.Calls);
        Assert.Equal(1, second.Calls);
    }

    // ==================== модуль: /gpu mode, статус, реєстр обробників ====================

    [Fact]
    public void Module_SetMode_PersistsToLocalConfig_AndUpdatesStatus()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu03-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        try
        {
            var local = Path.Combine(root, "config", "nomad.local.json");
            const string token = "0123456789abcdef0123456789abcdef";
            File.WriteAllText(local, "{ \"version\": 1, \"api\": { \"authToken\": \"" + token + "\" } }");

            var log = new FakeLog();
            var config = new NomadConfig();
            var module = new GpuModule(config, log, root: root, detector: new FakeDetector(), backends: FakeManager(out _));

            var r = module.SetMode("gpu");

            Assert.True(r.Ok);
            Assert.Equal("CPU", r.PreviousMode);
            Assert.Equal("GPU", r.Mode);
            Assert.True(r.Persisted);
            Assert.Equal("config/nomad.local.json", r.PersistPath);
            Assert.Null(r.PersistError);
            Assert.Equal("GPU", config.GpuEngine.Mode);
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Режим GPU ENGINE змінено власником: CPU → GPU; збережено: config/nomad.local.json."));

            using (var doc = JsonDocument.Parse(File.ReadAllText(local)))
            {
                Assert.Equal("GPU", doc.RootElement.GetProperty("gpuEngine").GetProperty("mode").GetString());
                Assert.Equal(token, doc.RootElement.GetProperty("api").GetProperty("authToken").GetString());
                Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
            }

            var status = module.GetStatus();
            Assert.Equal("GPU", status.ConfiguredMode);
            Assert.Equal(GpuModes.Cpu, status.EffectiveMode);
            Assert.Equal(GpuFallbackCodes.Disabled, status.EffectiveModeReasonCode);
            Assert.Equal("", status.GpuHandlers);

            var bad = module.SetMode("turbo");
            Assert.False(bad.Ok);
            Assert.Contains("невідомий режим", bad.Error);
            Assert.Equal("GPU", config.GpuEngine.Mode);

            var r2 = module.SetMode("cpu-gpu");
            Assert.True(r2.Ok);
            Assert.Equal("GPU", r2.PreviousMode);
            Assert.Equal("CPU-GPU", r2.Mode);
            using (var doc = JsonDocument.Parse(File.ReadAllText(local)))
            {
                Assert.Equal("CPU-GPU", doc.RootElement.GetProperty("gpuEngine").GetProperty("mode").GetString());
                Assert.Equal(token, doc.RootElement.GetProperty("api").GetProperty("authToken").GetString());
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Module_SetMode_WithoutRoot_AppliedForProcessOnly()
    {
        var log = new FakeLog();
        var config = new NomadConfig();
        var module = new GpuModule(config, log, detector: new FakeDetector(), backends: FakeManager(out _));

        var r = module.SetMode("auto");

        Assert.True(r.Ok);
        Assert.False(r.Persisted);
        Assert.Null(r.PersistPath);
        Assert.Contains("корінь NOMAD невідомий", r.PersistError);
        Assert.Equal("AUTO", config.GpuEngine.Mode);
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Режим GPU ENGINE змінено власником: CPU → AUTO; збережено: ні ("));
    }

    [Fact]
    public void Module_SetMode_EnabledGpuMode_NoBackend_StatusShowsReason()
    {
        var log = new FakeLog();
        var config = new NomadConfig();
        config.GpuEngine.Enabled = true;
        var module = new GpuModule(config, log, detector: new FakeDetector(), backends: FakeManager(out _));

        var r = module.SetMode("gpu");
        Assert.True(r.Ok);
        Assert.False(r.Persisted);

        var status = module.GetStatus();
        Assert.True(status.Enabled);
        Assert.Equal("GPU", status.ConfiguredMode);
        Assert.Equal(GpuModes.Cpu, status.EffectiveMode);
        Assert.Equal(GpuFallbackCodes.NoGpuBackend, status.EffectiveModeReasonCode);
        Assert.Contains("OPENCL=UNSUPPORTED", status.EffectiveModeReason);
        Assert.Equal(GpuBackends.Cpu, status.SelectedBackend);
        Assert.Equal("", status.GpuHandlers);

        var text = GpuTexts.Status(status, ChatLanguages.Ukrainian);
        Assert.Contains("NOMAD GPU ENGINE — стан (GPU-01–10)", text);
        Assert.Contains("Фактичний режим: CPU", text);
        Assert.Contains("не застосовано (код NO_GPU_BACKEND)", text);
        Assert.Contains("OPENCL=UNSUPPORTED", text);
        Assert.Contains("Обробники виконання: не зареєстровано", text);
    }

    [Fact]
    public void Module_Execute_WithDiagnosticHandler_ReportsCpuExecution()
    {
        var log = new FakeLog();
        var config = new NomadConfig();
        var module = new GpuModule(config, log, detector: new FakeDetector(), backends: FakeManager(out _));

        var plan = module.PlanExecution();
        Assert.Equal(GpuModes.Cpu, plan.EffectiveMode);
        Assert.Equal(GpuBackends.Cpu, plan.SelectedBackend);

        var r = module.Execute(new GpuExecutionRequest
        {
            ModelId = "m1", Quantization = "Q4_K_M", ContextSize = 1024
        }, GpuCpuDiagnosticHandler.Instance);

        Assert.Equal(GpuExecutionStatuses.Ok, r.Status);
        Assert.Equal(GpuBackends.Cpu, r.BackendUsed);
        Assert.Equal(GpuModes.Cpu, r.ModeUsed);
        Assert.Equal(1, r.Attempts);
        Assert.Contains("cpu-diagnostic: operation=LLM_INFERENCE; modelId=m1; modelFormat=—; quantization=Q4_K_M; contextSize=1024; gpuLayers=0;", r.Output);
        Assert.Contains("LLM не запускався", r.Output);
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Виконання операції LLM_INFERENCE завершено: статус OK; backend CPU; режим CPU; спроби 1;"));
    }

    [Fact]
    public void Module_RegisterHandler_VisibleInStatus_AndUsedByExecute()
    {
        var config = new NomadConfig();
        var module = new GpuModule(config, new FakeLog(), detector: new FakeDetector(), backends: FakeManager(out _));
        var cpu = new FakeHandler(GpuBackends.Cpu, (req, plan) => new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Ok, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = plan, Output = "registered-cpu"
        });

        module.RegisterHandler(cpu);

        Assert.Equal(new[] { GpuBackends.Cpu }, module.RegisteredHandlers);
        Assert.Equal("CPU", module.GetStatus().GpuHandlers);
        var r = module.Execute(new GpuExecutionRequest(), null);
        Assert.Equal(GpuExecutionStatuses.Ok, r.Status);
        Assert.Equal("registered-cpu", r.Output);
        Assert.Equal(1, cpu.Calls);
    }

    // ==================== тексти GPU-03 ====================

    [Fact]
    public void Texts_Mode_ModeChanged_Execution_AllLanguages()
    {
        var disabledStatus = new GpuEngineStatus
        {
            Enabled = false, ConfiguredMode = "GPU", EffectiveMode = GpuModes.Cpu,
            EffectiveModeReasonCode = GpuFallbackCodes.Disabled,
            EffectiveModeReason = "gpuEngine.enabled=false — GPU ENGINE вимкнено конфігурацією; GPU не використовується.",
            CpuFallback = true, PreferredBackend = GpuBackends.Auto, SelectedBackend = GpuBackends.Cpu, GpuHandlers = ""
        };

        var mode = GpuTexts.Mode(disabledStatus, ChatLanguages.Ukrainian);
        Assert.Contains("NOMAD GPU ENGINE — режим обчислення (GPU-03)", mode);
        Assert.Contains("Режим (конфігурація): GPU", mode);
        Assert.Contains("Фактичний режим: CPU", mode);
        Assert.Contains("Причина: DISABLED — gpuEngine.enabled=false", mode);
        Assert.Contains("Режими: CPU | CPU-GPU | GPU | AUTO.", mode);
        Assert.Contains("Змінити: /gpu mode cpu | cpu-gpu | gpu | auto", mode);
        Assert.Contains("Обробники виконання: не зареєстровано", mode);
        Assert.Contains("NOMAD GPU ENGINE — execution mode (GPU-03)", GpuTexts.Mode(disabledStatus, ChatLanguages.English));
        Assert.Contains("NOMAD GPU ENGINE — режим вычислений (GPU-03)", GpuTexts.Mode(disabledStatus, ChatLanguages.Russian));

        var changed = GpuTexts.ModeChanged(new GpuModeChangeResult
        {
            Ok = true, PreviousMode = "CPU", Mode = "GPU", Persisted = true, PersistPath = "config/nomad.local.json"
        }, disabledStatus, ChatLanguages.Ukrainian);
        Assert.Contains("Режим GPU ENGINE змінено: CPU → GPU.", changed);
        Assert.Contains("Збережено: config/nomad.local.json (gpuEngine.mode).", changed);
        Assert.Contains("Увага: gpuEngine.enabled=false", changed);
        Assert.Contains("GPU-шлях недоступний", changed);
        Assert.Contains("Фактичний режим: CPU — DISABLED: gpuEngine.enabled=false", changed);

        var notSaved = GpuTexts.ModeChanged(new GpuModeChangeResult
        {
            Ok = true, PreviousMode = "CPU", Mode = "CPU", Persisted = false, PersistError = "IOException: disk"
        }, new GpuEngineStatus { ConfiguredMode = "CPU", EffectiveMode = "CPU" }, ChatLanguages.Ukrainian);
        Assert.Contains("Не збережено: IOException: disk", notSaved);

        var enabledFallback = new GpuEngineStatus
        {
            Enabled = true, ConfiguredMode = "CPU-GPU", EffectiveMode = GpuModes.Cpu,
            EffectiveModeReasonCode = GpuFallbackCodes.NoGpuBackend,
            EffectiveModeReason = "жоден GPU backend не здатен виконати операцію LLM_INFERENCE: OPENCL=UNSUPPORTED."
        };
        var hybrid = GpuTexts.ModeChanged(new GpuModeChangeResult
        {
            Ok = true, PreviousMode = "CPU", Mode = "CPU-GPU", Persisted = true, PersistPath = "config/nomad.local.json"
        }, enabledFallback, ChatLanguages.Ukrainian);
        Assert.DoesNotContain("Увага: gpuEngine.enabled=false", hybrid);
        Assert.Contains("GPU-шлях недоступний", hybrid);

        var rejectedStatus = new GpuEngineStatus
        {
            Enabled = false, ConfiguredMode = "GPU", EffectiveMode = GpuModes.None,
            EffectiveModeReasonCode = GpuFallbackCodes.CpuFallbackDisabled, EffectiveModeReason = "gpuEngine.enabled=false ..."
        };
        var rejected = GpuTexts.ModeChanged(new GpuModeChangeResult
        {
            Ok = true, PreviousMode = "CPU", Mode = "GPU", Persisted = true, PersistPath = "config/nomad.local.json"
        }, rejectedStatus, ChatLanguages.Ukrainian);
        Assert.Contains("Виконання відхилятиметься планом", rejected);

        var enChanged = GpuTexts.ModeChanged(new GpuModeChangeResult
        {
            Ok = true, PreviousMode = "CPU", Mode = "GPU", Persisted = true, PersistPath = "config/nomad.local.json"
        }, disabledStatus, ChatLanguages.English);
        Assert.Contains("GPU ENGINE mode changed: CPU → GPU.", enChanged);
        Assert.Contains("Effective mode: CPU — DISABLED", enChanged);

        var okPlan = Plan(new GpuExecutionRequest(), Policy(mode: GpuModes.Cpu));
        var okResult = new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Ok, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = okPlan,
            Output = "cpu-diagnostic: operation=LLM_INFERENCE", Attempts = 1, DurationMs = 3
        };
        var exec = GpuTexts.Execution(okResult, ChatLanguages.Ukrainian);
        Assert.Contains("NOMAD GPU ENGINE — виконання операції (GPU-03)", exec);
        Assert.Contains("Статус: OK", exec);
        Assert.Contains("Backend (вибрано): CPU; Backend (використано): CPU", exec);
        Assert.Contains("Параметри запуску: backend=CPU; device=CPU; gpuLayers=0; mode=CPU; operation=LLM_INFERENCE", exec);
        Assert.Contains("Fallback: ні (код: NONE)", exec);
        Assert.Contains("Спроби: 1; тривалість: 3 мс", exec);
        Assert.Contains("Результат: cpu-diagnostic: operation=LLM_INFERENCE", exec);
        Assert.Contains("Діагностика:", exec);

        var enExec = GpuTexts.Execution(okResult, ChatLanguages.English);
        Assert.Contains("NOMAD GPU ENGINE — operation execution (GPU-03)", enExec);
        Assert.Contains("Status: OK", enExec);
        Assert.Contains("Fallback: no (code: NONE)", enExec);

        var rejectedResult = new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Rejected, BackendUsed = GpuBackends.None, ModeUsed = GpuModes.None,
            Plan = Plan(new GpuExecutionRequest(), Policy(enabled: false, mode: GpuModes.Gpu, cpuFallback: false)),
            FallbackReason = "…", Attempts = 0
        };
        var rejectedExec = GpuTexts.Execution(rejectedResult, ChatLanguages.Ukrainian);
        Assert.Contains("Статус: REJECTED", rejectedExec);
        Assert.Contains("Backend (використано): NONE", rejectedExec);
        Assert.Contains("Спроби: 0;", rejectedExec);
        Assert.Contains("Fallback: ні (код: CPU_FALLBACK_DISABLED)", rejectedExec);

        Assert.Contains("Невідомий режим: 'turbo'", GpuTexts.ModeUsage("turbo", ChatLanguages.Ukrainian));
        Assert.Contains("Unknown mode: 'turbo'", GpuTexts.ModeUsage("turbo", ChatLanguages.English));
        Assert.Contains("Невідома операція: 'bad'", GpuTexts.ExecUsage("bad", ChatLanguages.Ukrainian));
        Assert.Contains("Unknown operation: 'bad'", GpuTexts.ExecUsage("bad", ChatLanguages.English));
    }

    [Fact]
    public void Help_IncludesModeAndExecCommands_InAllLanguages()
    {
        foreach (var lang in new[] { ChatLanguages.Ukrainian, ChatLanguages.Russian, ChatLanguages.English })
        {
            var help = GpuTexts.Help(lang);
            Assert.Contains("/gpu mode", help);
            Assert.Contains("/gpu exec", help);
            Assert.Contains("/gpu benchmark", help);
            Assert.Contains("GPU-01–10", help);
            Assert.Contains("/gpu scheduler", help);
        }
    }

    // ==================== команди /gpu mode та /gpu exec у застосунку ====================

    [Fact]
    public void Command_GpuMode_And_GpuExec_WorkWithConfigIntegration()
    {
        using var ws = new TestWorkspace("gpu-mode-cmd");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
        var baseConfigPath = Path.Combine(ws.Root, "config", "nomad.json");
        var baseBefore = File.ReadAllText(baseConfigPath);
        var localPath = Path.Combine(ws.Root, "config", "nomad.local.json");

        // /gpu mode без аргументу — поточний режим.
        var current = app.ChatService.ExecuteCommand(null, "/gpu mode");
        Assert.Equal("gpu_mode", current.Action);
        Assert.False(current.IsError);
        Assert.Contains("NOMAD GPU ENGINE — режим обчислення (GPU-03)", current.Text);
        Assert.Contains("Режим (конфігурація): CPU", current.Text);
        Assert.Contains("Фактичний режим: CPU", current.Text);
        Assert.Contains("Змінити: /gpu mode", current.Text);

        // /gpu mode gpu — явна зміна режиму зі збереженням у config/nomad.local.json.
        var setGpu = app.ChatService.ExecuteCommand(null, "/gpu mode gpu");
        Assert.Equal("gpu_mode", setGpu.Action);
        Assert.False(setGpu.IsError);
        Assert.Contains("Режим GPU ENGINE змінено: CPU → GPU.", setGpu.Text);
        Assert.Contains("Збережено: config/nomad.local.json (gpuEngine.mode).", setGpu.Text);
        Assert.Contains("Увага: gpuEngine.enabled=false", setGpu.Text);
        Assert.Contains("Фактичний режим: CPU — DISABLED: gpuEngine.enabled=false", setGpu.Text);
        Assert.Equal("GPU", app.Config.GpuEngine.Mode);
        Assert.Equal("GPU", app.Gpu.GetStatus().ConfiguredMode);
        Assert.Equal("CPU", app.Gpu.GetStatus().EffectiveMode);
        Assert.Equal(GpuFallbackCodes.Disabled, app.Gpu.GetStatus().EffectiveModeReasonCode);

        using (var doc = JsonDocument.Parse(File.ReadAllText(localPath)))
        {
            Assert.Equal("GPU", doc.RootElement.GetProperty("gpuEngine").GetProperty("mode").GetString());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("api").GetProperty("authToken").GetString()));
        }
        Assert.Equal(baseBefore, File.ReadAllText(baseConfigPath));

        // /gpu status відображає новий режим і причину.
        var status = app.ChatService.ExecuteCommand(null, "/gpu status");
        Assert.Equal("gpu_status", status.Action);
        Assert.Contains("Режим (конфігурація): GPU", status.Text);
        Assert.Contains("Фактичний режим: CPU", status.Text);
        Assert.Contains("не застосовано (код DISABLED)", status.Text);

        // /gpu exec у режимі GPU з вимкненим GPU ENGINE — планований fallback на CPU (діагностичний обробник).
        var execGpu = app.ChatService.ExecuteCommand(null, "/gpu exec");
        Assert.Equal("gpu_exec", execGpu.Action);
        Assert.False(execGpu.IsError);
        Assert.Contains("NOMAD GPU ENGINE — виконання операції (GPU-03)", execGpu.Text);
        Assert.Contains("Статус: FALLBACK_OK", execGpu.Text);
        Assert.Contains("Режим (запит): GPU; режим (фактичний): CPU", execGpu.Text);
        Assert.Contains("Backend (вибрано): CPU; Backend (використано): CPU", execGpu.Text);
        Assert.Contains("Fallback: так (код: DISABLED)", execGpu.Text);
        Assert.Contains("Спроби: 1;", execGpu.Text);
        Assert.Contains("Результат: cpu-diagnostic: operation=LLM_INFERENCE", execGpu.Text);
        Assert.Contains("LLM не запускався", execGpu.Text);

        // Операція, якої немає на CPU, не відправляється на CPU навіть як fallback.
        var execImage = app.ChatService.ExecuteCommand(null, "/gpu exec image");
        Assert.Equal("gpu_exec", execImage.Action);
        Assert.Contains("Статус: REJECTED", execImage.Text);
        Assert.Contains("Backend (використано): NONE", execImage.Text);
        Assert.Contains("Fallback: ні (код: OPERATION_NOT_ON_CPU)", execImage.Text);
        Assert.Contains("CPU не підтримує операцію IMAGE_PROCESSING", execImage.Text);
        Assert.Contains("Спроби: 0;", execImage.Text);

        // Повернення до CPU: звичайне виконання на CPU.
        var setCpu = app.ChatService.ExecuteCommand(null, "/gpu mode cpu");
        Assert.Equal("gpu_mode", setCpu.Action);
        Assert.Contains("Режим GPU ENGINE змінено: GPU → CPU.", setCpu.Text);
        Assert.Contains("Фактичний режим: CPU", setCpu.Text);
        var execCpu = app.ChatService.ExecuteCommand(null, "/gpu exec llm");
        Assert.Contains("Статус: OK", execCpu.Text);
        Assert.Contains("Fallback: ні (код: NONE)", execCpu.Text);
        Assert.Contains("Спроби: 1;", execCpu.Text);

        // Режим AUTO: GPU ENGINE вимкнено → фактично CPU (fallback, причина DISABLED).
        var setAuto = app.ChatService.ExecuteCommand(null, "/gpu mode auto");
        Assert.Equal("gpu_mode", setAuto.Action);
        Assert.Contains("Режим GPU ENGINE змінено: CPU → AUTO.", setAuto.Text);
        Assert.Contains("Фактичний режим: CPU — DISABLED: gpuEngine.enabled=false", setAuto.Text);

        // Помилки аргументів.
        var badMode = app.ChatService.ExecuteCommand(null, "/gpu mode turbo");
        Assert.True(badMode.IsError);
        Assert.Equal("gpu_mode_usage", badMode.Action);
        Assert.Equal(NomadErrorCodes.ValidationFailed, badMode.ErrorCode);
        Assert.Contains("Невідомий режим: 'turbo'", badMode.Text);
        var badExec = app.ChatService.ExecuteCommand(null, "/gpu exec bad");
        Assert.True(badExec.IsError);
        Assert.Equal("gpu_exec_usage", badExec.Action);
        Assert.Equal(NomadErrorCodes.ValidationFailed, badExec.ErrorCode);
        Assert.Contains("Невідома операція: 'bad'", badExec.Text);

        // Англійська мова відповіді.
        var en = app.ChatService.ExecuteCommand(null, "/gpu mode", new ChatSettings { UiLanguage = "en", ResponseLanguage = "en" });
        Assert.Equal("gpu_mode", en.Action);
        Assert.Contains("NOMAD GPU ENGINE — execution mode (GPU-03)", en.Text);
        Assert.Contains("Mode (configured): AUTO", en.Text);

        // Журнал кореня та system_events.
        var logs = Directory.GetFiles(Path.Combine(ws.Root, "data", "logs"), "*.log").Select(ReadShared).ToList();
        var joined = string.Join("\n", logs);
        Assert.Contains("[gpu] Режим GPU ENGINE змінено власником: CPU → GPU; збережено: config/nomad.local.json.", joined);
        Assert.Contains("[gpu] Виконання операції LLM_INFERENCE: режим запиту GPU; фактичний режим CPU; backend CPU; пристрій CPU;", joined);
        Assert.Contains("[gpu] Виконання операції LLM_INFERENCE завершено: статус FALLBACK_OK; backend CPU; режим CPU; спроби 1;", joined);
        Assert.Contains("[gpu] Виконання операції IMAGE_PROCESSING завершено: статус REJECTED;", joined);

        using var cn = new SqliteConnection($"Data Source={app.Paths.DatabasePath}");
        cn.Open();
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM system_events WHERE kind = 'gpu' AND source = 'gpu-engine' AND message LIKE 'Режим GPU ENGINE змінено:%';";
            Assert.True(Convert.ToInt64(cmd.ExecuteScalar()) >= 3);
        }
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM system_events WHERE kind = 'gpu' AND source = 'gpu-engine' AND message LIKE 'Виконання операції %:%';";
            Assert.True(Convert.ToInt64(cmd.ExecuteScalar()) >= 3);
        }
    }

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }
}
