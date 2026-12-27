using System.Text;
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
/// GPU-05: NOMAD GPU ENGINE — Hardware Benchmark. Перевіряються: ключ і застарілість профілю (ТЗ §9.4),
/// оцінка стійкості, рекомендація режиму (ТЗ §9.3), розбір фактичних буферів пристроїв із журналу runtime,
/// сервіс benchmark із підміною probe (CPU-only, CPU-GPU швидший/повільніший, вимкнений benchmark, відсутній
/// runtime/модель, тайм-аут), збереження звіту/профілю, інтеграція GpuModule/текстів/команди /gpu benchmark.
/// </summary>
public sealed class GpuBenchmarkTests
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
        public GpuHardwareReport Detect() => Hardware();
    }

    private static GpuHardwareReport Hardware() => new()
    {
        GeneratedAt = "2026-12-27T14:30:00.0000000+02:00",
        Platform = "Windows test",
        DetectionStatus = GpuDetectionStatuses.Detected,
        DetectionDetail = "Виявлено графічних адаптерів: 1.",
        Source = "fake-source",
        Devices = new[]
        {
            new GpuDeviceInfo
            {
                Index = 1, Name = "Test GPU", Vendor = "Test Vendor", VendorId = "10de", DeviceId = "0f02",
                DriverVersion = "31.0.1", Type = GpuDeviceTypes.Discrete
            }
        }
    };

    private sealed class FakeProbe : IGpuApiProbe
    {
        private readonly Func<GpuApiProbeOutcome> _probe;
        public string Backend { get; }
        public FakeProbe(string backend, Func<GpuApiProbeOutcome> probe) { Backend = backend; _probe = probe; }
        public GpuApiProbeOutcome Probe() => _probe();
    }

    private sealed class FakeBenchmarkProbe : IGpuBenchmarkProbe
    {
        public readonly List<GpuBenchmarkProbeRequest> Requests = new();
        private readonly Func<GpuBenchmarkProbeRequest, CancellationToken, Task<GpuBenchmarkProbeResult>> _handler;

        public FakeBenchmarkProbe(Func<GpuBenchmarkProbeRequest, GpuBenchmarkProbeResult> handler)
        {
            _handler = (r, _) => Task.FromResult(handler(r));
        }

        public FakeBenchmarkProbe(Func<GpuBenchmarkProbeRequest, CancellationToken, Task<GpuBenchmarkProbeResult>> handler)
        {
            _handler = handler;
        }

        public Task<GpuBenchmarkProbeResult> RunAsync(GpuBenchmarkProbeRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return _handler(request, cancellationToken);
        }
    }

    private static readonly Func<DateTimeOffset> Clock = () => new DateTimeOffset(2026, 12, 27, 14, 30, 0, TimeSpan.FromHours(2));

    private static ResourceSnapshot Snapshot() => new()
    {
        TotalRamGb = 8, AvailableRamGb = 4, LogicalCores = 4, CpuLimitPercent = 100
    };

    private static NomadConfig Config(bool benchmarkEnabled = true, int runs = 2, int context = 512, int maxTokens = 16)
    {
        var config = new NomadConfig();
        config.GpuEngine.Enabled = false;
        config.GpuEngine.Mode = GpuModes.Cpu;
        config.GpuEngine.BenchmarkEnabled = benchmarkEnabled;
        config.GpuEngine.BenchmarkRuns = runs;
        config.GpuEngine.BenchmarkContextSize = context;
        config.GpuEngine.BenchmarkMaxTokens = maxTokens;
        config.Resources.CpuLimitPercent = 100;
        return config;
    }

    // ==================== синтетичний GGUF і тимчасовий корінь ====================

    private static void WriteStr(BinaryWriter w, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        w.Write((ulong)bytes.Length);
        w.Write(bytes);
    }

    private static void WriteGguf(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false);
        w.Write(0x46554747u); // "GGUF"
        w.Write(3u);
        w.Write(0UL); // tensor_count
        w.Write(6UL); // kv_count
        void Str(string key, string value) { WriteStr(w, key); w.Write(8u); WriteStr(w, value); }
        void U32(string key, uint value) { WriteStr(w, key); w.Write(4u); w.Write(value); }
        Str("general.architecture", "llama");
        Str("general.name", "Test Mini");
        U32("general.file_type", 15u); // Q4_K_M
        U32("llama.context_length", 4096u);
        U32("llama.block_count", 12u);
        U32("llama.embedding_length", 512u);
        w.Write(new byte[64]); // тіло файлу (ваги в тесті не потрібні)
    }

    private static string SetupRoot(TestWorkspace ws, bool withCpuRuntime = true, bool withGpuRuntime = false, bool withModel = true)
    {
        var exe = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        if (withCpuRuntime)
        {
            var dir = Path.Combine(ws.Root, "engines", "llama.cpp", "b13368-cpu-x64");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, exe), "cpu-runtime");
        }
        if (withGpuRuntime)
        {
            var dir = Path.Combine(ws.Root, "engines", "llama.cpp", "test-vulkan");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, exe), "gpu-runtime");
            File.WriteAllText(Path.Combine(dir, "ggml-vulkan.dll"), "lib");
        }
        if (withModel) WriteGguf(Path.Combine(ws.Root, "models", "mini-Q4_K_M.gguf"));
        return ws.Root;
    }

    // ==================== плани/результати для підмін ====================

    private static LlmGpuLaunchPlan CpuPlan(string requested = GpuModes.Cpu) => new()
    {
        Runnable = true, Mode = GpuModes.Cpu, RequestedMode = requested, Backend = GpuBackends.Cpu, Device = "CPU",
        GpuLayers = 0, GpuLayersSetting = "0", TotalLayers = 12, KvCacheType = "AUTO",
        FallbackUsed = false, FallbackReasonCode = LlmGpuFallbackCodes.None, CreatedAt = "2026-12-27T14:30:00+02:00"
    };

    private static LlmGpuLaunchPlan SkippedGpuPlan(string code, string reason) => new()
    {
        Runnable = true, Mode = GpuModes.Cpu, RequestedMode = GpuModes.CpuGpu, Backend = GpuBackends.Vulkan, Device = "Vulkan0",
        GpuLayers = 0, GpuLayersSetting = "AUTO", TotalLayers = 12, KvCacheType = "AUTO",
        FallbackUsed = true, FallbackReasonCode = code, FallbackReason = reason, CreatedAt = "2026-12-27T14:30:00+02:00"
    };

    private static LlmGpuLaunchPlan GpuPlan(int layers = 12, string backend = GpuBackends.Vulkan) => new()
    {
        Runnable = true, Mode = GpuModes.CpuGpu, RequestedMode = GpuModes.CpuGpu, Backend = backend, Device = "Vulkan0",
        DeviceArgument = "Vulkan0", GpuLayers = layers, GpuLayersSetting = "AUTO", TotalLayers = 12, KvCacheType = "AUTO",
        FallbackUsed = false, FallbackReasonCode = LlmGpuFallbackCodes.None, CreatedAt = "2026-12-27T14:30:00+02:00",
        Diagnostics = new[] { $"gpu-layers: {layers}/12" }
    };

    private static GpuBenchmarkProbeResult ProbeResult(double genTps, double promptTps = 50, double ttft = 300, double load = 1000,
        int runs = 2, ulong? vram = null)
    {
        var samples = Enumerable.Range(1, runs).Select(i => new GpuBenchmarkSample
        {
            Run = i, Ok = true, TimeToFirstTokenMs = ttft, PromptTokens = 18, PromptTokensPerSecond = promptTps,
            GeneratedTokens = 24, GenerationTokensPerSecond = genTps + (i - 1) * 0.2, TotalMs = 1500
        }).ToList();
        return new GpuBenchmarkProbeResult
        {
            Ok = true, LoadTimeMs = load, WorkingSetBytes = 900L * 1024 * 1024, PeakWorkingSetBytes = 950L * 1024 * 1024,
            VramBytes = vram, VramStatus = vram is null ? "UNKNOWN" : "MEASURED", Samples = samples
        };
    }

    private static GpuBenchmarkService NewService(TestWorkspace ws, NomadConfig config, FakeBenchmarkProbe probe,
        Func<LlmGpuOffloadRequest, LlmGpuLaunchPlan>? plan = null, FakeLog? log = null) => new(
        config, log ?? new FakeLog(), ws.Root, Hardware,
        plan ?? (req => req.RequestedMode == GpuModes.CpuGpu ? SkippedGpuPlan(LlmGpuFallbackCodes.NoGpuBackend, "GPU backend не підтримує LLM_INFERENCE.") : CpuPlan(req.RequestedMode ?? GpuModes.Cpu)),
        probe, Clock, () => "Test CPU", Snapshot);

    private static GpuBackendManager VulkanManager()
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
                Devices = new[]
                {
                    new GpuApiDevice
                    {
                        Name = "Test GPU", Vendor = "Test Vendor", DeviceType = GpuDeviceTypes.Discrete,
                        ApiVersion = "Vulkan 1.2", DriverVersion = "1.0.0", MemoryBytes = 4294967296UL, Source = "fake:device"
                    }
                }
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

    // ==================== чисті функції: профіль/стійкість/рекомендація/VRAM ====================

    [Fact]
    public void Planner_ProfileKey_IsDeterministic_AndDependsOnEveryComponent()
    {
        var a = GpuBenchmarkPlanner.Components("CPU A", "GPU A", "31.0.1", "VULKAN", "b13368", "models/m.gguf", "Q4_K_M", 512, 4);
        var b = GpuBenchmarkPlanner.Components("CPU A", "GPU A", "31.0.1", "VULKAN", "b13368", "models/m.gguf", "Q4_K_M", 512, 4);
        var key = GpuBenchmarkPlanner.Key(a);
        Assert.Equal(64, key.Length);
        Assert.Equal(key, GpuBenchmarkPlanner.Key(b));
        Assert.All(key, ch => Assert.True(Uri.IsHexDigit(ch)));

        var replacements = new Dictionary<string, string>
        {
            ["cpu"] = "CPU B", ["gpu"] = "GPU B", ["gpuDriver"] = "32.0.1", ["backend"] = "CUDA",
            ["engineVersion"] = "b99999", ["model"] = "models/other.gguf", ["quantization"] = "Q8_0",
            ["contextSize"] = "1024", ["threads"] = "8"
        };
        foreach (var name in GpuBenchmarkPlanner.ComponentNames)
        {
            var changed = new Dictionary<string, string>(a) { [name] = replacements[name] };
            Assert.NotEqual(key, GpuBenchmarkPlanner.Key(changed));
        }
    }

    [Fact]
    public void Planner_Staleness_ListsOnlyChangedComponents()
    {
        var components = GpuBenchmarkPlanner.Components("CPU A", "GPU A", "31.0.1", "VULKAN", "b13368", "models/m.gguf", "Q4_K_M", 512, 4);
        var profile = new GpuBenchmarkProfile { Key = GpuBenchmarkPlanner.Key(components), Components = components, RecommendedMode = GpuModes.Cpu };

        var same = GpuBenchmarkPlanner.EvaluateStaleness(profile, components);
        Assert.False(same.Stale);
        Assert.Empty(same.ChangedComponents);

        var current = new Dictionary<string, string>(components) { ["model"] = "models/other.gguf", ["gpuDriver"] = "32.0.1" };
        var stale = GpuBenchmarkPlanner.EvaluateStaleness(profile, current);
        Assert.True(stale.Stale);
        Assert.Equal(new[] { "gpuDriver", "model" }, stale.ChangedComponents);
    }

    [Fact]
    public void Planner_Stability_ClassifiesRuns()
    {
        static GpuBenchmarkSample Ok(double tps) => new() { Ok = true, GenerationTokensPerSecond = tps, TimeToFirstTokenMs = 100, TotalMs = 500 };
        static GpuBenchmarkSample Bad() => new() { Ok = false, Error = "fail" };

        Assert.Equal(GpuBenchmarkStabilities.NotMeasured, GpuBenchmarkPlanner.EvaluateStability(Array.Empty<GpuBenchmarkSample>(), 2));
        Assert.Equal(GpuBenchmarkStabilities.Stable, GpuBenchmarkPlanner.EvaluateStability(new[] { Ok(20), Ok(21) }, 2));
        Assert.Equal(GpuBenchmarkStabilities.Stable, GpuBenchmarkPlanner.EvaluateStability(new[] { Ok(20) }, 1));
        Assert.Equal(GpuBenchmarkStabilities.Unstable, GpuBenchmarkPlanner.EvaluateStability(new[] { Ok(20), Ok(35) }, 2));
        Assert.Equal(GpuBenchmarkStabilities.Unstable, GpuBenchmarkPlanner.EvaluateStability(new[] { Ok(20), Bad() }, 2));
        Assert.Equal(GpuBenchmarkStabilities.Failed, GpuBenchmarkPlanner.EvaluateStability(new[] { Bad(), Bad() }, 2));
    }

    [Fact]
    public void Planner_Recommend_ChoosesCpuGpuOnlyWhenMeasuredFasterAndStable()
    {
        static GpuBenchmarkMeasurement M(string mode, string status, double tps, string stability = GpuBenchmarkStabilities.Stable,
            string code = LlmGpuFallbackCodes.None, string reason = "") => new()
        {
            Mode = mode, RequestedMode = mode, Status = status, GenerationTokensPerSecond = tps, Stability = stability,
            ReasonCode = code, Reason = reason, RunsRequested = 2, RunsCompleted = status == GpuBenchmarkStatuses.Pass ? 2 : 0
        };

        var cpu = M(GpuModes.Cpu, GpuBenchmarkStatuses.Pass, 10);

        var faster = GpuBenchmarkPlanner.Recommend(cpu, M(GpuModes.CpuGpu, GpuBenchmarkStatuses.Pass, 15));
        Assert.Equal(GpuModes.CpuGpu, faster.Mode);
        Assert.Contains("+50.0%", faster.Reason);

        var slower = GpuBenchmarkPlanner.Recommend(cpu, M(GpuModes.CpuGpu, GpuBenchmarkStatuses.Pass, 7));
        Assert.Equal(GpuModes.Cpu, slower.Mode);
        Assert.Contains("не швидший", slower.Reason);

        var unstable = GpuBenchmarkPlanner.Recommend(cpu, M(GpuModes.CpuGpu, GpuBenchmarkStatuses.Pass, 30, GpuBenchmarkStabilities.Unstable));
        Assert.Equal(GpuModes.Cpu, unstable.Mode);
        Assert.Contains("нестабільний", unstable.Reason);

        var skipped = GpuBenchmarkPlanner.Recommend(cpu, M(GpuModes.CpuGpu, GpuBenchmarkStatuses.Skipped, 0, GpuBenchmarkStabilities.NotMeasured, LlmGpuFallbackCodes.NoGpuBackend, "немає backend"));
        Assert.Equal(GpuModes.Cpu, skipped.Mode);
        Assert.Contains("NO_GPU_BACKEND", skipped.Reason);

        var noGpu = GpuBenchmarkPlanner.Recommend(cpu, null);
        Assert.Equal(GpuModes.Cpu, noGpu.Mode);

        var noCpu = GpuBenchmarkPlanner.Recommend(M(GpuModes.Cpu, GpuBenchmarkStatuses.Failed, 0), M(GpuModes.CpuGpu, GpuBenchmarkStatuses.Pass, 20));
        Assert.Equal(GpuBenchmarkRecommendations.Unknown, noCpu.Mode);
    }

    [Fact]
    public void Planner_ParseVramBytes_ReadsOnlyGpuDeviceBuffers()
    {
        var lines = new[]
        {
            "0.01.000 I load_tensors: loading model tensors, this can take a while... (mmap = true)",
            "0.01.100 I load_tensors: offloading 12 repeating layers to GPU",
            "0.01.200 I load_tensors:   CPU_Mapped model buffer size =   469.44 MiB",
            "0.01.300 I load_tensors:        Vulkan0 model buffer size =   420.00 MiB",
            "0.01.400 I load_tensors:        Vulkan0 compute buffer size =    16.50 MiB",
            "0.01.500 I llama_kv_cache:        Vulkan0 KV self size =    32.00 MiB"
        };
        var bytes = GpuBenchmarkPlanner.ParseVramBytes(lines);
        Assert.NotNull(bytes);
        Assert.Equal((ulong)Math.Round((420.00 + 16.50) * 1048576d), bytes!.Value);

        Assert.Null(GpuBenchmarkPlanner.ParseVramBytes(new[] { "load_tensors:   CPU_Mapped model buffer size =   469.44 MiB" }));
        Assert.Null(GpuBenchmarkPlanner.ParseVramBytes(Array.Empty<string>()));
        Assert.Null(GpuBenchmarkPlanner.ParseVramBytes(null));

        var cuda = GpuBenchmarkPlanner.ParseVramBytes(new[] { "load_tensors:        CUDA0 model buffer size =   512.00 MiB", "load_tensors:        CUDA1 model buffer size =   256.00 MiB" });
        Assert.Equal((ulong)Math.Round(768.0 * 1048576d), cuda);
    }

    // ==================== сервіс benchmark із підміною probe ====================

    [Fact]
    public async Task Service_CpuOnly_WhenGpuPlanFallsBack_SavesReportAndProfile()
    {
        using var ws = new TestWorkspace("gpu05-cpu");
        SetupRoot(ws);
        var config = Config();
        var log = new FakeLog();
        var probe = new FakeBenchmarkProbe(_ => ProbeResult(genTps: 20, promptTps: 55, ttft: 280, load: 900));
        var service = NewService(ws, config, probe, log: log);

        var report = await service.RunAsync();

        Assert.Equal(GpuBenchmarkStatuses.Pass, report.Status);
        Assert.Equal(GpuModes.Cpu, report.RecommendedMode);
        Assert.Equal("Test CPU", report.CpuName);
        Assert.Equal("Test GPU", report.GpuName);
        Assert.Equal("31.0.1", report.GpuDriver);
        Assert.Equal("Test Mini", report.ModelName);
        Assert.Equal("Q4_K_M", report.Quantization);
        Assert.Equal(12, report.LayerCount);
        Assert.Equal(512, report.ContextSize);
        Assert.Equal(4, report.Threads);
        Assert.Equal(GpuBackends.Cpu, report.Backend);

        var cpu = Assert.Single(report.Measurements, m => m.Mode == GpuModes.Cpu);
        Assert.Equal(GpuBenchmarkStatuses.Pass, cpu.Status);
        Assert.Equal(20.1, cpu.GenerationTokensPerSecond, 3);
        Assert.Equal(55, cpu.PromptTokensPerSecond, 3);
        Assert.Equal(280, cpu.TimeToFirstTokenMs, 3);
        Assert.Equal(900, cpu.LoadTimeMs, 3);
        Assert.Equal(GpuBenchmarkStabilities.Stable, cpu.Stability);
        Assert.Equal(2, cpu.RunsCompleted);
        Assert.Equal("NOT_APPLICABLE", cpu.VramStatus);
        Assert.Equal(0UL, cpu.VramBytes);

        var cpuGpu = Assert.Single(report.Measurements, m => m.Mode == GpuModes.CpuGpu);
        Assert.Equal(GpuBenchmarkStatuses.Skipped, cpuGpu.Status);
        Assert.Equal(LlmGpuFallbackCodes.NoGpuBackend, cpuGpu.ReasonCode);
        Assert.Contains("NO_GPU_BACKEND", report.RecommendationReason);

        var req = Assert.Single(probe.Requests);
        Assert.Equal(GpuModes.Cpu, req.Mode);
        Assert.Equal(0, req.GpuLayers);
        Assert.Equal(512, req.ContextSize);
        Assert.Equal(4, req.Threads);
        Assert.Equal(16, req.MaxTokens);
        Assert.Equal(2, req.MeasuredRuns);
        Assert.Equal(1, req.WarmupRuns);
        Assert.Equal(GpuBenchmarkPlanner.DefaultPrompt, req.Prompt);
        var exeName = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        Assert.EndsWith(exeName, req.RuntimeExe.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(64, report.ProfileKey.Length);
        Assert.Equal("GPU/Benchmarks/benchmark-20261227-123000-000.json", report.ReportFile);
        Assert.True(File.Exists(Path.Combine(ws.Root, "GPU", "Benchmarks", "benchmark-20261227-123000-000.json")));
        var profilePath = Path.Combine(ws.Root, "GPU", "Profiles", "benchmark-" + report.ProfileKey + ".json");
        Assert.True(File.Exists(profilePath));
        using (var doc = JsonDocument.Parse(File.ReadAllText(profilePath)))
        {
            var root = doc.RootElement;
            Assert.Equal(report.ProfileKey, root.GetProperty("Key").GetString());
            Assert.Equal("CPU", root.GetProperty("RecommendedMode").GetString());
            Assert.Equal(20.1, root.GetProperty("CpuGenerationTokensPerSecond").GetDouble(), 3);
            Assert.Equal("SKIPPED", root.GetProperty("CpuGpuStatus").GetString());
            Assert.Equal("512", root.GetProperty("Components").GetProperty("contextSize").GetString());
        }

        var view = service.GetView();
        Assert.True(view.HasProfile);
        Assert.False(view.Stale);
        Assert.Contains("рекомендовано CPU", view.Summary);
        Assert.Contains("профіль актуальний", view.Summary);
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] GPU-05: початок benchmark"));
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] GPU-05: benchmark завершено: статус PASS"));
    }

    [Fact]
    public async Task Service_RecommendsCpuGpu_WhenGpuPathMeasuredFaster_AndProfileBecomesStaleOnConfigChange()
    {
        using var ws = new TestWorkspace("gpu05-gpu");
        SetupRoot(ws);
        var config = Config();
        var probe = new FakeBenchmarkProbe(req => req.Mode == GpuModes.CpuGpu
            ? ProbeResult(genTps: 18, vram: 512UL * 1024 * 1024)
            : ProbeResult(genTps: 10));
        var service = NewService(ws, config, probe,
            plan: req => req.RequestedMode == GpuModes.CpuGpu ? GpuPlan(12) : CpuPlan());

        var report = await service.RunAsync();

        Assert.Equal(GpuBenchmarkStatuses.Pass, report.Status);
        Assert.Equal(GpuModes.CpuGpu, report.RecommendedMode);
        Assert.Equal(GpuBackends.Vulkan, report.Backend);
        Assert.Contains("+", report.RecommendationReason);

        var cpuGpu = Assert.Single(report.Measurements, m => m.Mode == GpuModes.CpuGpu);
        Assert.Equal(GpuBenchmarkStatuses.Pass, cpuGpu.Status);
        Assert.Equal(12, cpuGpu.GpuLayers);
        Assert.Equal(12, cpuGpu.TotalLayers);
        Assert.Equal("Vulkan0", cpuGpu.Device);
        Assert.Equal("MEASURED", cpuGpu.VramStatus);
        Assert.Equal(512UL * 1024 * 1024, cpuGpu.VramBytes);
        Assert.Equal(2, probe.Requests.Count);
        var gpuReq = probe.Requests[1];
        Assert.Equal(GpuModes.CpuGpu, gpuReq.Mode);
        Assert.Equal(12, gpuReq.GpuLayers);
        Assert.Equal("Vulkan0", gpuReq.DeviceArgument);

        var profile = service.GetView();
        Assert.True(profile.HasProfile);
        Assert.False(profile.Stale);
        Assert.Equal(GpuModes.CpuGpu, profile.Profile!.RecommendedMode);
        Assert.Equal(18.1, profile.Profile.CpuGpuGenerationTokensPerSecond!.Value, 3);

        // Зміна параметра контексту робить профіль застарілим (ТЗ §9.4).
        config.GpuEngine.BenchmarkContextSize = 1024;
        var stale = service.GetView();
        Assert.True(stale.Stale);
        Assert.Contains("contextSize", stale.ChangedComponents);
        Assert.Contains("застарілий", stale.Summary);
    }

    [Fact]
    public async Task Service_BenchmarkDisabled_ReturnsSkipped_WithoutProbeOrFiles()
    {
        using var ws = new TestWorkspace("gpu05-disabled");
        SetupRoot(ws);
        var probe = new FakeBenchmarkProbe(_ => ProbeResult(20));
        var service = NewService(ws, Config(benchmarkEnabled: false), probe);

        var report = await service.RunAsync();

        Assert.Equal(GpuBenchmarkStatuses.Skipped, report.Status);
        Assert.Equal(GpuBenchmarkRecommendations.Unknown, report.RecommendedMode);
        Assert.Contains(report.Notes, n => n.Contains("benchmarkEnabled=false"));
        Assert.Empty(probe.Requests);
        Assert.False(Directory.Exists(Path.Combine(ws.Root, "GPU", "Benchmarks")));
        Assert.False(service.GetView().HasProfile);
    }

    [Fact]
    public async Task Service_MissingRuntimeOrModel_ReturnsFailed_WithoutProbe()
    {
        using (var ws = new TestWorkspace("gpu05-noruntime"))
        {
            SetupRoot(ws, withCpuRuntime: false);
            var probe = new FakeBenchmarkProbe(_ => ProbeResult(20));
            var service = NewService(ws, Config(), probe);
            var report = await service.RunAsync();
            Assert.Equal(GpuBenchmarkStatuses.Failed, report.Status);
            Assert.Equal(GpuBenchmarkRecommendations.Unknown, report.RecommendedMode);
            Assert.Contains(report.Notes, n => n.Contains("runtime llama.cpp не знайдено"));
            Assert.Empty(probe.Requests);
        }

        using (var ws = new TestWorkspace("gpu05-nomodel"))
        {
            SetupRoot(ws, withModel: false);
            var probe = new FakeBenchmarkProbe(_ => ProbeResult(20));
            var service = NewService(ws, Config(), probe);
            var report = await service.RunAsync(new GpuBenchmarkRequest { ModelQuery = "missing-model" });
            Assert.Equal(GpuBenchmarkStatuses.Failed, report.Status);
            Assert.Contains(report.Notes, n => n.Contains("missing-model") && n.Contains("не знайдено"));
            Assert.Empty(probe.Requests);
            Assert.False(service.GetView().HasProfile);
        }
    }

    [Fact]
    public async Task Service_ProbeFailure_MarksCpuFailed_AndDoesNotRecommend()
    {
        using var ws = new TestWorkspace("gpu05-probefail");
        SetupRoot(ws);
        var probe = new FakeBenchmarkProbe(_ => new GpuBenchmarkProbeResult { Ok = false, Error = "AI_RUNTIME_START_FAILED: тест", LoadTimeMs = 12 });
        var service = NewService(ws, Config(), probe);

        var report = await service.RunAsync();

        Assert.Equal(GpuBenchmarkStatuses.Failed, report.Status);
        Assert.Equal(GpuBenchmarkRecommendations.Unknown, report.RecommendedMode);
        var cpu = Assert.Single(report.Measurements, m => m.Mode == GpuModes.Cpu);
        Assert.Equal(GpuBenchmarkStatuses.Failed, cpu.Status);
        Assert.Contains("тест", cpu.Reason);
        Assert.True(File.Exists(Path.Combine(ws.Root, report.ReportFile)));
        Assert.False(service.GetView().HasProfile);
    }

    // ==================== GpuModule: реальний планувальник, журнал, статус, тайм-аут ====================

    [Fact]
    public async Task Module_RunBenchmarkAsync_UsesPlannerAndRecordsJournalStatusAndEvents()
    {
        using var ws = new TestWorkspace("gpu05-module");
        SetupRoot(ws, withGpuRuntime: true);
        var config = Config();
        config.GpuEngine.Enabled = true;
        var log = new FakeLog();
        var probe = new FakeBenchmarkProbe(req => req.Mode == GpuModes.CpuGpu ? ProbeResult(18) : ProbeResult(10));
        var module = new GpuModule(config, log, root: ws.Root, detector: new FakeDetector(), clock: Clock,
            backends: VulkanManager(), benchmarkProbe: probe, cpuName: () => "Test CPU");

        var before = module.GetStatus();
        Assert.Contains("не виконувався", before.BenchmarkSummary);
        Assert.Equal("", before.RecommendedMode);
        Assert.Null(before.BenchmarkProfileStale);

        var report = await module.RunBenchmarkAsync();

        Assert.Equal(GpuBenchmarkStatuses.Pass, report.Status);
        Assert.Equal(GpuModes.CpuGpu, report.RecommendedMode);
        Assert.Equal(GpuBackends.Vulkan, report.Backend);
        var gpu = Assert.Single(report.Measurements, m => m.Mode == GpuModes.CpuGpu);
        Assert.Equal(GpuBenchmarkStatuses.Pass, gpu.Status);
        Assert.Equal(12, gpu.GpuLayers);
        Assert.Equal(GpuBackends.Vulkan, gpu.Backend);
        Assert.Equal(2, probe.Requests.Count);
        Assert.Equal(12, probe.Requests[1].GpuLayers);

        var status = module.GetStatus();
        Assert.Equal(GpuModes.CpuGpu, status.RecommendedMode);
        Assert.False(status.BenchmarkProfileStale);
        Assert.Contains("рекомендовано CPU-GPU", status.BenchmarkSummary);
        Assert.Contains("профіль актуальний", status.BenchmarkSummary);

        Assert.Contains(log.Lines, l => l.Contains("GPU-05: початок benchmark"));
        Assert.Contains(log.Lines, l => l.Contains("GPU-05: результат benchmark: статус PASS; рекомендовано CPU-GPU"));

        var view = module.GetBenchmark();
        Assert.True(view.HasProfile);
        Assert.False(view.Stale);
        var text = GpuTexts.BenchmarkView(view, ChatLanguages.Ukrainian);
        Assert.Contains("NOMAD GPU ENGINE — benchmark (GPU-05)", text);
        Assert.Contains("Рекомендований режим: CPU-GPU", text);
        Assert.Contains("Профіль: актуальний", text);
        Assert.Contains("GPU/Benchmarks/benchmark-", text);
    }

    [Fact]
    public async Task Module_RunBenchmarkAsync_TimesOut_AndKeepsWorkingInCpuMode()
    {
        using var ws = new TestWorkspace("gpu05-timeout");
        SetupRoot(ws);
        var config = Config();
        config.GpuEngine.BenchmarkTimeoutMs = 1000;
        var log = new FakeLog();
        var probe = new FakeBenchmarkProbe(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return ProbeResult(20);
        });
        var module = new GpuModule(config, log, root: ws.Root, detector: new FakeDetector(), clock: Clock,
            backends: VulkanManager(), benchmarkProbe: probe, cpuName: () => "Test CPU");

        var report = await module.RunBenchmarkAsync();

        Assert.Equal(GpuBenchmarkStatuses.Timeout, report.Status);
        Assert.Equal(GpuBenchmarkRecommendations.Unknown, report.RecommendedMode);
        Assert.Contains(report.Notes, n => n.Contains("тайм-аут"));
        Assert.Contains(log.Lines, l => l.Contains("benchmark перервано"));
        Assert.Equal(GpuModes.Cpu, module.GetStatus().EffectiveMode);
    }

    // ==================== тексти та команда /gpu benchmark ====================

    [Fact]
    public async Task Texts_BenchmarkReport_ContainsFormatSectionsAndMetrics()
    {
        using var ws = new TestWorkspace("gpu05-text");
        SetupRoot(ws);
        var service = NewService(ws, Config(), new FakeBenchmarkProbe(_ => ProbeResult(genTps: 20, promptTps: 55, ttft: 280, load: 900)));
        var report = await service.RunAsync();

        foreach (var lang in new[] { ChatLanguages.Ukrainian, ChatLanguages.Russian, ChatLanguages.English })
        {
            var text = GpuTexts.BenchmarkReport(report, lang);
            Assert.Contains("NOMAD GPU BENCHMARK", text);
            Assert.Contains("Test Mini", text);
            Assert.Contains("Q4_K_M", text);
            Assert.Contains("CPU:", text);
            Assert.Contains("CPU-GPU:", text);
            Assert.Contains("SKIPPED", text);
            Assert.Contains("NO_GPU_BACKEND", text);
            Assert.Contains("20.1 tok/s", text);
            Assert.Contains("55.0 tok/s", text);
            Assert.Contains("280 ms", text);
            Assert.Contains("900 ms", text);
            Assert.Contains("STABLE (2/2", text);
            Assert.Contains("CPU-only", text);
            Assert.Contains("GPU/Benchmarks/benchmark-", text);
        }

        var viewText = GpuTexts.BenchmarkView(new GpuBenchmarkView { HasProfile = false }, ChatLanguages.English);
        Assert.Contains("benchmark has not been run yet", viewText);
        Assert.Contains("/gpu benchmark run", viewText);
        Assert.Contains("/gpu benchmark", GpuTexts.Help(ChatLanguages.Ukrainian));
        Assert.Contains("/gpu benchmark", GpuTexts.Help(ChatLanguages.English));
    }

    [Fact]
    public void Command_GpuBenchmark_ShowsViewUsageAndFailsWithoutRuntime()
    {
        using var ws = new TestWorkspace("gpu05-cmd");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);

        var view = app.ChatService.ExecuteCommand(null, "/gpu benchmark");
        Assert.Equal("gpu_benchmark", view.Action);
        Assert.False(view.IsError);
        Assert.Contains("NOMAD GPU ENGINE — benchmark (GPU-05)", view.Text);
        Assert.Contains("benchmark ще не виконувався", view.Text);
        Assert.Contains("/gpu benchmark run", view.Text);

        var bad = app.ChatService.ExecuteCommand(null, "/gpu benchmark bad");
        Assert.Equal("gpu_benchmark_usage", bad.Action);
        Assert.True(bad.IsError);
        Assert.Contains("Невідома підкоманда benchmark", bad.Text);

        var status = app.ChatService.ExecuteCommand(null, "/gpu status");
        Assert.Equal("gpu_status", status.Action);
        Assert.Contains("Benchmark: не виконувався (/gpu benchmark run).", status.Text);

        // У тимчасовому корені немає runtime llama.cpp — benchmark чесно завершується FAILED, без вигадок.
        var run = app.ChatService.ExecuteCommand(null, "/gpu benchmark run");
        Assert.Equal("gpu_benchmark", run.Action);
        Assert.True(run.IsError);
        Assert.Contains("NOMAD GPU BENCHMARK", run.Text);
        Assert.Contains("runtime llama.cpp не знайдено", run.Text);
        Assert.Contains("Рекомендований режим: UNKNOWN", run.Text);
    }

    [Fact]
    public void RuntimeArguments_Verbose_IsOptional()
    {
        var plain = LlamaServerProcess.BuildArguments("/models/m.gguf", 8500, 512, 4, "secret");
        Assert.DoesNotContain("--verbose", plain);

        var verbose = LlamaServerProcess.BuildArguments("/models/m.gguf", 8500, 512, 4, "secret", verbose: true);
        Assert.Contains("--verbose", verbose);
        Assert.Equal("0", verbose[Array.IndexOf(verbose.ToArray(), "-ngl") + 1]);
    }
}
