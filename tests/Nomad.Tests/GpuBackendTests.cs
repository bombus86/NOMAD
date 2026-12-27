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
/// GPU-02: NOMAD GPU ENGINE — Backend Discovery. Перевіряються: правила статусів (API → підтримка NOMAD),
/// матриця сумісності backend × операція, кешування/ізоляція помилок Backend Manager, вибір backend,
/// журналювання, команда /gpu backends і реальна перевірка API на цій машині (без обчислень на GPU).
/// </summary>
public sealed class GpuBackendTests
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
        public int Calls;
        public string Backend { get; }

        public FakeProbe(string backend, Func<GpuApiProbeOutcome> probe)
        {
            Backend = backend;
            _probe = probe;
        }

        public GpuApiProbeOutcome Probe() { Calls++; return _probe(); }
    }

    private sealed class FakeDetector : IGpuDetector
    {
        public GpuHardwareReport Detect() => new()
        {
            GeneratedAt = "2026-12-26T15:00:00.0000000+02:00",
            Platform = "Windows test",
            DetectionStatus = GpuDetectionStatuses.Detected,
            DetectionDetail = "Виявлено графічних адаптерів: 1.",
            Source = "fake-source",
            Devices = new[] { new GpuDeviceInfo { Index = 1, Name = "Intel(R) HD Graphics 4600", VendorId = "8086", DeviceId = "0412" } }
        };
    }

    private static GpuApiProbeOutcome CpuOutcome() => new()
    {
        Backend = GpuBackends.Cpu,
        LibraryName = "NOMAD CPU engine",
        LibraryStatus = GpuLibraryStatuses.Present,
        ApiStatus = GpuApiStatuses.NotApplicable,
        Evidence = new[] { "Обов'язковий CPU backend NOMAD." }
    };

    private static GpuApiProbeOutcome OpenClAvailable() => new()
    {
        Backend = GpuBackends.OpenCl,
        LibraryName = "OpenCL.dll",
        LibraryStatus = GpuLibraryStatuses.Present,
        LibraryVersion = "3.0.6.0",
        ApiStatus = GpuApiStatuses.Available,
        Detail = "API OpenCL відповів: платформ 1, пристроїв 1.",
        Devices = new[]
        {
            new GpuApiDevice
            {
                Name = "Intel(R) HD Graphics 4600", Vendor = "Intel(R) Corporation", DeviceType = "GPU",
                ApiVersion = "OpenCL 2.0 ", DriverVersion = "20.19.15.4531", MemoryBytes = 1073741824,
                Source = "OpenCL:clGetDeviceInfo"
            }
        },
        Evidence = new[] { "Платформа [1]: Intel(R) OpenCL Graphics; Intel(R) Corporation; OpenCL 2.0" }
    };

    private static GpuApiProbeOutcome NoDriver(string backend, string detail) => new()
    {
        Backend = backend, LibraryName = backend == GpuBackends.Cuda ? "nvcuda.dll" : "vulkan-1.dll",
        LibraryStatus = GpuLibraryStatuses.Present, ApiStatus = GpuApiStatuses.NoDriver, Detail = detail,
        Evidence = new[] { detail }
    };

    private static GpuApiProbeOutcome NoBackend(string backend, string detail) => new()
    {
        Backend = backend, LibraryName = "lib", LibraryStatus = GpuLibraryStatuses.Absent,
        ApiStatus = GpuApiStatuses.NoBackend, Detail = detail, Evidence = new[] { detail }
    };

    private static GpuBackendManager FakeManager(out List<FakeProbe> probes)
    {
        probes = new List<FakeProbe>
        {
            new(GpuBackends.Cpu, CpuOutcome),
            new(GpuBackends.OpenCl, OpenClAvailable),
            new(GpuBackends.Vulkan, () => NoDriver(GpuBackends.Vulkan, "ICD Vulkan не зареєстровано.")),
            new(GpuBackends.Cuda, () => NoDriver(GpuBackends.Cuda, "nvcuda.dll не знайдена.")),
            new(GpuBackends.Sycl, () => NoBackend(GpuBackends.Sycl, "Backend SYCL у NOMAD не реалізовано."))
        };
        return new GpuBackendManager(probes);
    }

    // ==================== правила статусів ====================

    [Fact]
    public void Rules_AvailableApi_IsUnsupportedForGpu_NotSupported()
    {
        var (status, reason) = GpuSupportRules.Evaluate(OpenClAvailable());

        Assert.Equal(GpuSupportStatuses.Unsupported, status);
        Assert.Contains("не реалізовано", reason);
        Assert.Contains("GPU-04+", reason);
    }

    [Theory]
    [InlineData(GpuApiStatuses.NoDriver, GpuSupportStatuses.NoDriver)]
    [InlineData(GpuApiStatuses.NoBackend, GpuSupportStatuses.NoBackend)]
    [InlineData(GpuApiStatuses.Failed, GpuSupportStatuses.Failed)]
    [InlineData(GpuApiStatuses.Unknown, GpuSupportStatuses.Unknown)]
    [InlineData("SOMETHING_ELSE", GpuSupportStatuses.Unknown)]
    public void Rules_ApiStatus_MapsToSupportStatus(string apiStatus, string expected)
    {
        var outcome = new GpuApiProbeOutcome { Backend = GpuBackends.Vulkan, ApiStatus = apiStatus, Detail = "деталь" };

        var (status, reason) = GpuSupportRules.Evaluate(outcome);

        Assert.Equal(expected, status);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void Rules_Cpu_IsSupported_NotApplicable()
    {
        var (status, reason) = GpuSupportRules.Evaluate(CpuOutcome());

        Assert.Equal(GpuSupportStatuses.Supported, status);
        Assert.Contains("CPU", reason);
    }

    [Fact]
    public void Rules_CpuOperations_OnlyRealCpuEnginesAreSupported()
    {
        Assert.Equal(GpuSupportStatuses.Supported, GpuSupportRules.CpuOperation(GpuOperations.LlmInference).Status);
        Assert.Equal(GpuSupportStatuses.Supported, GpuSupportRules.CpuOperation(GpuOperations.Embeddings).Status);
        Assert.Equal(GpuSupportStatuses.Supported, GpuSupportRules.CpuOperation(GpuOperations.VectorSearch).Status);
        Assert.Equal(GpuSupportStatuses.Unsupported, GpuSupportRules.CpuOperation(GpuOperations.ImageProcessing).Status);
        Assert.Equal(GpuSupportStatuses.Unsupported, GpuSupportRules.CpuOperation(GpuOperations.AudioProcessing).Status);
        Assert.Equal(GpuSupportStatuses.Unsupported, GpuSupportRules.CpuOperation(GpuOperations.Math).Status);
    }

    // ==================== Backend Manager: виявлення, матриця, вибір ====================

    [Fact]
    public void Manager_AvailableOpenCl_BuildsMatrix_CpuSupported_GpuNotSupported()
    {
        var manager = FakeManager(out _);
        var report = manager.GetReport(refresh: false, GpuBackends.Auto, "DETECTED: 1 — Intel(R) HD Graphics 4600", "Windows test");

        Assert.Equal(5, report.Backends.Count);
        Assert.Equal(GpuSupportStatuses.Supported, Assert.Single(report.Backends, b => b.Backend == GpuBackends.Cpu).SupportStatus);
        var cl = Assert.Single(report.Backends, b => b.Backend == GpuBackends.OpenCl);
        Assert.Equal(GpuApiStatuses.Available, cl.ApiStatus);
        Assert.Equal(GpuSupportStatuses.Unsupported, cl.SupportStatus);
        Assert.Equal("3.0.6.0", cl.LibraryVersion);
        Assert.Equal("Intel(R) HD Graphics 4600", Assert.Single(cl.Devices).Name);
        Assert.Equal(GpuSupportStatuses.NoDriver, Assert.Single(report.Backends, b => b.Backend == GpuBackends.Vulkan).SupportStatus);
        Assert.Equal(GpuSupportStatuses.NoDriver, Assert.Single(report.Backends, b => b.Backend == GpuBackends.Cuda).SupportStatus);
        Assert.Equal(GpuSupportStatuses.NoBackend, Assert.Single(report.Backends, b => b.Backend == GpuBackends.Sycl).SupportStatus);

        // Матриця: 5 backend × 6 операцій, статус окремо для кожного backend і типу операції (ТЗ §6.6).
        Assert.Equal(5 * GpuOperations.All.Length, report.Matrix.Entries.Count);
        foreach (var op in new[] { GpuOperations.LlmInference, GpuOperations.Embeddings, GpuOperations.VectorSearch })
            Assert.Equal(GpuSupportStatuses.Supported, Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.Cpu && e.Operation == op).Status);
        foreach (var op in new[] { GpuOperations.ImageProcessing, GpuOperations.AudioProcessing, GpuOperations.Math })
            Assert.Equal(GpuSupportStatuses.Unsupported, Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.Cpu && e.Operation == op).Status);
        Assert.All(GpuOperations.All, op =>
            Assert.Equal(GpuSupportStatuses.Unsupported, Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.OpenCl && e.Operation == op).Status));
        Assert.All(GpuOperations.All, op =>
            Assert.Equal(GpuSupportStatuses.NoDriver, Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.Vulkan && e.Operation == op).Status));
        Assert.All(GpuOperations.All, op =>
            Assert.Equal(GpuSupportStatuses.NoBackend, Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.Sycl && e.Operation == op).Status));
        var imageOnCpu = Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.Cpu && e.Operation == GpuOperations.ImageProcessing);
        Assert.Equal(GpuSupportStatuses.Unsupported, imageOnCpu.Status);

        // Вибір backend і відсутність прискорення: у GPU-02 завжди CPU.
        Assert.Equal(GpuBackends.Cpu, report.SelectedBackend);
        Assert.Contains("AUTO", report.SelectionReason);
        Assert.False(report.AccelerationImplemented);
        Assert.Equal(GpuAccelerationStatuses.NotImplemented, report.AccelerationStatus);
        Assert.Contains("не встановлювалися", string.Join(" ", report.Notes));
    }

    [Fact]
    public void Manager_CachesProbeResults_UntilRefresh()
    {
        var manager = FakeManager(out var probes);
        manager.GetReport(false, GpuBackends.Auto, "hw", "win");
        manager.GetReport(false, GpuBackends.Auto, "hw", "win");
        Assert.All(probes, p => Assert.Equal(1, p.Calls));

        manager.GetReport(true, GpuBackends.Auto, "hw", "win");
        Assert.All(probes, p => Assert.Equal(2, p.Calls));
    }

    [Fact]
    public void Manager_ProbeThrows_IsIsolated_AsFailed_AndCpuStillSelected()
    {
        var probes = new List<FakeProbe>
        {
            new(GpuBackends.Cpu, CpuOutcome),
            new(GpuBackends.OpenCl, () => throw new InvalidOperationException("boom")),
            new(GpuBackends.Vulkan, () => NoDriver(GpuBackends.Vulkan, "ICD немає")),
            new(GpuBackends.Cuda, () => NoDriver(GpuBackends.Cuda, "nvcuda немає")),
            new(GpuBackends.Sycl, () => NoBackend(GpuBackends.Sycl, "немає"))
        };
        var manager = new GpuBackendManager(probes);

        var report = manager.GetReport(false, GpuBackends.Auto, "hw", "win");

        var cl = Assert.Single(report.Backends, b => b.Backend == GpuBackends.OpenCl);
        Assert.Equal(GpuApiStatuses.Failed, cl.ApiStatus);
        Assert.Equal(GpuSupportStatuses.Failed, cl.SupportStatus);
        Assert.Contains("InvalidOperationException", cl.Reason);
        Assert.Equal(GpuSupportStatuses.Supported, Assert.Single(report.Backends, b => b.Backend == GpuBackends.Cpu).SupportStatus);
        Assert.Equal(GpuBackends.Cpu, report.SelectedBackend);
        Assert.Equal(5 * GpuOperations.All.Length, report.Matrix.Entries.Count);
    }

    [Fact]
    public void Manager_ProbeReturnsNull_IsTreatedAsFailed()
    {
        var probes = new List<FakeProbe> { new(GpuBackends.OpenCl, () => null!) };
        var manager = new GpuBackendManager(probes);

        var report = manager.GetReport(false, GpuBackends.Auto, "hw", "win");

        var cl = Assert.Single(report.Backends);
        Assert.Equal(GpuApiStatuses.Failed, cl.ApiStatus);
        Assert.Equal(GpuSupportStatuses.Failed, cl.SupportStatus);
    }

    [Fact]
    public void Manager_SelectBackend_ExplicitGpuUnsupported_FallsBackToCpu_WithReason()
    {
        var manager = FakeManager(out _);
        var report = manager.GetReport(false, GpuBackends.OpenCl, "hw", "win");

        Assert.Equal(GpuBackends.Cpu, report.SelectedBackend);
        Assert.Contains("OPENCL", report.SelectionReason);
        Assert.Contains("UNSUPPORTED", report.SelectionReason);
        Assert.Contains("CPU", report.SelectionReason);
    }

    [Fact]
    public void Manager_SelectBackend_ExplicitCpu_AndUnknownName()
    {
        var manager = FakeManager(out _);

        var cpu = manager.GetReport(false, GpuBackends.Cpu, "hw", "win");
        Assert.Equal(GpuBackends.Cpu, cpu.SelectedBackend);
        Assert.Contains("запитано CPU", cpu.SelectionReason);

        var unknown = manager.GetReport(false, "DIRECTX", "hw", "win");
        Assert.Equal(GpuBackends.Cpu, unknown.SelectedBackend);
        Assert.Contains("невідомий backend", unknown.SelectionReason);
    }

    [Fact]
    public void Manager_SelectBackend_ExplicitGpu_WhenSupported_IsSelected()
    {
        var backends = new[]
        {
            new GpuBackendInfo { Backend = GpuBackends.OpenCl, SupportStatus = GpuSupportStatuses.Supported, Reason = "тест" }
        };

        var (selected, reason) = GpuBackendManager.SelectBackend(GpuBackends.OpenCl, backends);

        Assert.Equal(GpuBackends.OpenCl, selected);
        Assert.Contains("SUPPORTED", reason);
    }

    [Fact]
    public void Manager_NoGpuBackendAvailable_StillSelectsCpu()
    {
        var probes = new List<FakeProbe>
        {
            new(GpuBackends.Cpu, CpuOutcome),
            new(GpuBackends.OpenCl, () => NoBackend(GpuBackends.OpenCl, "OpenCL.dll відсутня.")),
            new(GpuBackends.Vulkan, () => NoBackend(GpuBackends.Vulkan, "vulkan-1.dll відсутня.")),
            new(GpuBackends.Cuda, () => NoDriver(GpuBackends.Cuda, "nvcuda.dll відсутня.")),
            new(GpuBackends.Sycl, () => NoBackend(GpuBackends.Sycl, "немає."))
        };
        var manager = new GpuBackendManager(probes);

        var report = manager.GetReport(false, GpuBackends.Auto, "NO_GPU", "win");

        Assert.Equal(GpuBackends.Cpu, report.SelectedBackend);
        Assert.Equal(GpuSupportStatuses.NoBackend, Assert.Single(report.Backends, b => b.Backend == GpuBackends.OpenCl).SupportStatus);
        Assert.Equal(GpuSupportStatuses.Supported, Assert.Single(report.Backends, b => b.Backend == GpuBackends.Cpu).SupportStatus);
    }

    [Fact]
    public void Manager_Initialize_Shutdown_SetsState()
    {
        var manager = FakeManager(out _);
        Assert.False(manager.IsInitialized);

        var (ok, note) = manager.Initialize(GpuBackends.OpenCl);
        Assert.True(ok);
        Assert.True(manager.IsInitialized);
        Assert.Equal(GpuBackends.Cpu, manager.InitializedBackend); // GPU backend у GPU-02 не завантажуються
        Assert.Contains("CPU backend", note);

        var shutdown = manager.Shutdown();
        Assert.False(manager.IsInitialized);
        Assert.Contains("GPU-02", shutdown);
    }

    // ==================== реальні перевірки API на цій машині ====================

    [Fact]
    public void RealProbes_DefaultSet_ReturnOutcomes_AndCpuIsSupported()
    {
        var probes = GpuBackendManager.DefaultProbes();
        Assert.Equal(new[] { GpuBackends.Cpu, GpuBackends.OpenCl, GpuBackends.Vulkan, GpuBackends.Cuda, GpuBackends.Sycl },
            probes.Select(p => p.Backend).ToArray());

        foreach (var probe in probes)
        {
            var outcome = probe.Probe();
            Assert.NotNull(outcome);
            Assert.Equal(probe.Backend, outcome.Backend);
            Assert.Contains(outcome.ApiStatus, new[]
            {
                GpuApiStatuses.Available, GpuApiStatuses.NoDriver, GpuApiStatuses.NoBackend,
                GpuApiStatuses.Failed, GpuApiStatuses.Unknown, GpuApiStatuses.NotApplicable
            });
            Assert.False(string.IsNullOrWhiteSpace(outcome.Detail ?? outcome.Evidence.FirstOrDefault() ?? "x"));
        }

        var manager = new GpuBackendManager(probes);
        var report = manager.GetReport(false, GpuBackends.Auto, "hw", GpuDetector.DescribePlatform());

        Assert.Equal(GpuSupportStatuses.Supported, Assert.Single(report.Backends, b => b.Backend == GpuBackends.Cpu).SupportStatus);
        Assert.Equal(GpuBackends.Cpu, report.SelectedBackend);
        Assert.Equal(5 * GpuOperations.All.Length, report.Matrix.Entries.Count);
        Assert.False(report.AccelerationImplemented);
        Assert.Equal(GpuAccelerationStatuses.NotImplemented, report.AccelerationStatus);
        // CPU-операції підтримуються; жоден GPU backend не може бути SUPPORTED без фактичного тестування (ТЗ §19).
        Assert.All(report.Backends.Where(b => b.Backend != GpuBackends.Cpu),
            b => Assert.NotEqual(GpuSupportStatuses.Supported, b.SupportStatus));
    }

    [Fact]
    public void RealProbe_Cpu_ReportsNotApplicable()
    {
        var outcome = new CpuBackendProbe().Probe();

        Assert.Equal(GpuApiStatuses.NotApplicable, outcome.ApiStatus);
        Assert.Equal(GpuLibraryStatuses.Present, outcome.LibraryStatus);
        Assert.Equal(GpuSupportStatuses.Supported, GpuSupportRules.Evaluate(outcome).SupportStatus);
    }

    [Fact]
    public void RealProbe_Sycl_IsNoBackend()
    {
        var outcome = new SyclApiProbe().Probe();

        Assert.Equal(GpuApiStatuses.NoBackend, outcome.ApiStatus);
        Assert.Equal(GpuSupportStatuses.NoBackend, GpuSupportRules.Evaluate(outcome).SupportStatus);
        Assert.Contains("не реалізовано", outcome.Detail);
    }

    // ==================== формат фактів API ====================

    [Theory]
    [InlineData(1UL << 2, "GPU")]
    [InlineData(1UL << 1, "CPU")]
    [InlineData(1UL << 3, "ACCELERATOR")]
    [InlineData(1UL << 4, "CUSTOM")]
    [InlineData(0UL, "UNKNOWN")]
    public void OpenCl_DeviceType_MapsMask(ulong mask, string expected) =>
        Assert.Equal(expected, OpenClApiProbe.OpenClDeviceType(mask));

    [Fact]
    public void Vulkan_VersionAndTypeFormatting()
    {
        Assert.Equal("1.0.0", VulkanApiProbe.FormatApiVersion(0x00400000));
        Assert.Equal("1.3.300", VulkanApiProbe.FormatApiVersion((1u << 22) | (3u << 12) | 300u));
        Assert.Equal("30.101.18", VulkanApiProbe.FormatVulkanDriverVersion(0x8086, (30u << 14) | (101u << 6) | 18u));
        Assert.Equal("1.0.0", VulkanApiProbe.FormatVulkanDriverVersion(0x1002, 0x00400000));
        Assert.Equal("INTEGRATED", VulkanApiProbe.VulkanDeviceType(1));
        Assert.Equal("DISCRETE", VulkanApiProbe.VulkanDeviceType(2));
        Assert.Equal("CPU", VulkanApiProbe.VulkanDeviceType(4));
        Assert.Equal("OTHER", VulkanApiProbe.VulkanDeviceType(99));
    }

    // ==================== модуль: кеш, журнал, матриця, /status ====================

    [Fact]
    public void Module_GetBackends_Caches_Logs_AndSavesMatrixCache()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu02-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var log = new FakeLog();
            var manager = FakeManager(out var probes);
            var module = new GpuModule(new NomadConfig(), log, root: root, detector: new FakeDetector(), backends: manager);

            var first = module.GetBackends();
            Assert.Equal(GpuBackends.Cpu, first.SelectedBackend);
            Assert.All(probes, p => Assert.Equal(1, p.Calls));
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Початок перевірки backend."));
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Перевірку backend завершено: CPU=SUPPORTED, OPENCL=UNSUPPORTED, VULKAN=NO_DRIVER, CUDA=NO_DRIVER, SYCL=NO_BACKEND"));
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Вибір backend: CPU"));
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Матрицю сумісності збережено: GPU/Cache/compatibility-matrix.json."));
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Backend Manager: ініціалізовано CPU backend"));

            var matrixPath = Path.Combine(root, "GPU", "Cache", "compatibility-matrix.json");
            Assert.True(File.Exists(matrixPath));
            using (var doc = JsonDocument.Parse(File.ReadAllText(matrixPath)))
            {
                var rootEl = doc.RootElement;
                Assert.Equal("CPU", rootEl.GetProperty("SelectedBackend").GetString());
                Assert.Equal(5, rootEl.GetProperty("Backends").GetArrayLength());
                Assert.Equal(5 * GpuOperations.All.Length, rootEl.GetProperty("Matrix").GetProperty("Entries").GetArrayLength());
                Assert.False(rootEl.GetProperty("AccelerationImplemented").GetBoolean());
                Assert.Equal("NOT_IMPLEMENTED", rootEl.GetProperty("AccelerationStatus").GetString());
                Assert.Equal("OPENCL", rootEl.GetProperty("Backends")[1].GetProperty("Backend").GetString());
                Assert.Equal("UNSUPPORTED", rootEl.GetProperty("Backends")[1].GetProperty("SupportStatus").GetString());
                Assert.Equal("Intel(R) HD Graphics 4600", rootEl.GetProperty("Backends")[1].GetProperty("Devices")[0].GetProperty("Name").GetString());
            }

            // Повторний виклик — з кешу, без повторної перевірки API.
            var second = module.GetBackends();
            Assert.Same(first, second);
            Assert.All(probes, p => Assert.Equal(1, p.Calls));
            Assert.Single(log.Lines, l => l.StartsWith("[info][gpu] Початок перевірки backend."));

            // refresh=true — повторна перевірка.
            module.GetBackends(refresh: true);
            Assert.All(probes, p => Assert.Equal(2, p.Calls));
            Assert.Single(log.Lines, l => l.StartsWith("[info][gpu] Початок повторної перевірки backend."));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Module_GetStatus_IncludesBackendFields_AfterDiscovery_EffectiveModeStaysCpu()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu02-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var log = new FakeLog();
            var config = new NomadConfig();
            config.GpuEngine.Mode = GpuModes.CpuGpu;
            config.GpuEngine.PreferredBackend = GpuBackends.OpenCl;
            var module = new GpuModule(config, log, root: root, detector: new FakeDetector(), backends: FakeManager(out _));

            var before = module.GetStatus();
            Assert.Equal("", before.BackendSummary);
            Assert.Equal(GpuBackends.OpenCl, before.PreferredBackend);
            Assert.Equal(GpuBackends.Cpu, before.SelectedBackend);
            Assert.Equal(GpuModes.CpuGpu, before.ConfiguredMode);
            Assert.Equal(GpuModes.Cpu, before.EffectiveMode);

            module.GetBackends();

            var after = module.GetStatus();
            Assert.Equal("CPU=SUPPORTED, OPENCL=UNSUPPORTED, VULKAN=NO_DRIVER, CUDA=NO_DRIVER, SYCL=NO_BACKEND", after.BackendSummary);
            Assert.Equal(GpuBackends.Cpu, after.SelectedBackend);
            Assert.Equal(GpuModes.Cpu, after.EffectiveMode);
            Assert.False(after.AccelerationImplemented);

            var text = GpuTexts.Status(after, ChatLanguages.Ukrainian);
            Assert.Contains("Backend (запит): OPENCL", text);
            Assert.Contains("Backend (вибрано): CPU", text);
            Assert.Contains("Backend: CPU=SUPPORTED", text);
            Assert.Contains("Фактичний режим: CPU", text);
            Assert.Contains("не застосовано", text);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Texts_Backends_ShowsApiFactsAndMatrix()
    {
        var manager = FakeManager(out _);
        var report = manager.GetReport(false, GpuBackends.Auto, "DETECTED: 1 — Intel(R) HD Graphics 4600", "Windows test");

        var text = GpuTexts.Backends(report, new NomadConfig().GpuEngine, ChatLanguages.Ukrainian);

        Assert.Contains("NOMAD GPU ENGINE — backend (GPU-02: Backend Discovery)", text);
        Assert.Contains("[CPU] CPU — SUPPORTED", text);
        Assert.Contains("API: NOT_APPLICABLE", text);
        Assert.Contains("[OPENCL] OpenCL — UNSUPPORTED", text);
        Assert.Contains("API: AVAILABLE; бібліотека: OpenCL.dll — PRESENT (3.0.6.0)", text);
        Assert.Contains("Intel(R) HD Graphics 4600 (GPU); OpenCL 2.0", text);
        Assert.Contains("[VULKAN] Vulkan — NO_DRIVER", text);
        Assert.Contains("[CUDA] CUDA — NO_DRIVER", text);
        Assert.Contains("[SYCL] SYCL — NO_BACKEND", text);
        Assert.Contains("Матриця сумісності (backend × операція):", text);
        Assert.Contains("LLM_INFERENCE=SUPPORTED", text);
        Assert.Contains("LLM_INFERENCE=UNSUPPORTED", text);
        Assert.Contains("Backend (запит): AUTO", text);
        Assert.Contains("Backend (вибрано): CPU", text);
        Assert.Contains("Прискорення GPU: NOT_IMPLEMENTED", text);
        Assert.Contains("CPU-only", text);

        var en = GpuTexts.Backends(report, new NomadConfig().GpuEngine, ChatLanguages.English);
        Assert.Contains("NOMAD GPU ENGINE — backends (GPU-02: Backend Discovery)", en);
        Assert.Contains("Compatibility matrix (backend × operation):", en);
        Assert.Contains("Backend (selected): CPU", en);

        var ru = GpuTexts.Backends(report, new NomadConfig().GpuEngine, ChatLanguages.Russian);
        Assert.Contains("Матрица совместимости (backend × операция):", ru);
    }

    // ==================== команда /gpu backends в застосунку ====================

    [Fact]
    public void Command_GpuBackends_ReturnsReport_UpdatesStatus_AndRecordsEvent()
    {
        using var ws = new TestWorkspace("gpu-backends-cmd");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);

        var backends = app.ChatService.ExecuteCommand(null, "/gpu backends");

        Assert.True(backends.Handled);
        Assert.False(backends.IsError);
        Assert.Equal("gpu_backends", backends.Action);
        Assert.Contains("NOMAD GPU ENGINE — backend (GPU-02: Backend Discovery)", backends.Text);
        Assert.Contains("[CPU] CPU — SUPPORTED", backends.Text);
        Assert.Contains("OPENCL", backends.Text);
        Assert.Contains("Матриця сумісності (backend × операція):", backends.Text);
        Assert.Contains("Backend (запит): AUTO", backends.Text);
        Assert.Contains("Backend (вибрано): CPU", backends.Text);
        Assert.Contains("Прискорення GPU: NOT_IMPLEMENTED", backends.Text);
        Assert.Contains("CPU-only", backends.Text);

        // Матриця збережена в межах кореня NOMAD; /status показує backend після перевірки.
        var matrix = Path.Combine(ws.Root, "GPU", "Cache", "compatibility-matrix.json");
        Assert.True(File.Exists(matrix));
        using (var doc = JsonDocument.Parse(File.ReadAllText(matrix)))
        {
            Assert.Equal("CPU", doc.RootElement.GetProperty("SelectedBackend").GetString());
            Assert.Equal(5 * GpuOperations.All.Length, doc.RootElement.GetProperty("Matrix").GetProperty("Entries").GetArrayLength());
        }

        var status = app.ChatService.ExecuteCommand(null, "/gpu status");
        Assert.Equal("gpu_status", status.Action);
        Assert.Contains("Backend (вибрано): CPU", status.Text);
        Assert.Contains("Backend: CPU=SUPPORTED", status.Text);
        Assert.Contains("Фактичний режим: CPU", status.Text);
        Assert.Equal("CPU", app.Gpu.GetStatus().EffectiveMode);

        var en = app.ChatService.ExecuteCommand(null, "/gpu backends", new ChatSettings { UiLanguage = "en", ResponseLanguage = "en" });
        Assert.Equal("gpu_backends", en.Action);
        Assert.Contains("NOMAD GPU ENGINE — backends (GPU-02: Backend Discovery)", en.Text);

        // /gpu detect повторює і виявлення обладнання, і перевірку backend.
        var detect = app.ChatService.ExecuteCommand(null, "/gpu detect");
        Assert.Equal("gpu_detect", detect.Action);
        Assert.False(detect.IsError);
        Assert.Contains("Backend: CPU=SUPPORTED", detect.Text);

        // Журнал кореня: перевірка backend і вибір backend; system_events: подія перевірки backend.
        var logs = Directory.GetFiles(Path.Combine(ws.Root, "data", "logs"), "*.log").Select(ReadShared).ToList();
        var joined = string.Join("\n", logs);
        Assert.Contains("[gpu] Перевірку backend завершено: CPU=SUPPORTED", joined);
        Assert.Contains("[gpu] Вибір backend: CPU", joined);
        Assert.Contains("[gpu] Початок повторної перевірки backend.", joined);

        using var cn = new SqliteConnection($"Data Source={app.Paths.DatabasePath}");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM system_events WHERE kind = 'gpu' AND source = 'gpu-engine' AND message LIKE 'Перевірка backend:%';";
        Assert.True(Convert.ToInt64(cmd.ExecuteScalar()) >= 1);
    }

    [Fact]
    public void Help_IncludesBackendsCommand_InAllLanguages()
    {
        Assert.Contains("/gpu backends", GpuTexts.Help(ChatLanguages.Ukrainian));
        Assert.Contains("/gpu backends", GpuTexts.Help(ChatLanguages.Russian));
        Assert.Contains("/gpu backends", GpuTexts.Help(ChatLanguages.English));
    }

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }
}
