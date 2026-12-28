using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Gpu;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;

namespace Nomad.Tests;

/// <summary>
/// GPU-01: NOMAD GPU ENGINE — Hardware Detection. Перевіряються лише факти: нормалізація даних ОС,
/// UNKNOWN замість вигаданих характеристик, ізоляція помилок, журналювання, команда /gpu та конфігурація.
/// </summary>
public sealed class GpuTests
{
    // ==================== допоміжні підміни ====================

    private sealed class FakeSource : IGpuHardwareSource
    {
        private readonly Func<IReadOnlyList<GpuRawAdapter>> _read;
        public int Calls;

        public FakeSource(Func<IReadOnlyList<GpuRawAdapter>> read) => _read = read;
        public FakeSource(params GpuRawAdapter[] adapters) : this(() => adapters) { }

        public string SourceName => "fake-source";
        public IReadOnlyList<GpuRawAdapter> ReadAdapters() { Calls++; return _read(); }
    }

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

    private sealed class CountingDetector : IGpuDetector
    {
        private readonly Func<GpuHardwareReport> _detect;
        public int Calls;
        public CountingDetector(Func<GpuHardwareReport> detect) => _detect = detect;
        public GpuHardwareReport Detect() { Calls++; return _detect(); }
    }

    private static GpuRawAdapter IntelHd4600() => new()
    {
        Name = "Intel(R) HD Graphics 4600",
        VendorName = "Intel Corporation",
        DriverVersion = "20.19.15.4531",
        DriverDate = "20160311000000.000000-000",
        PnpId = @"pci\ven_8086&dev_0412&subsys_04121849",
        ReportedMemoryBytes = 1073741824,
        MemorySource = "HardwareInformation.qwMemorySize",
        SourceKey = @"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000"
    };

    private static GpuRawAdapter NvidiaGt710() => new()
    {
        Name = "NVIDIA GeForce GT 710",
        VendorName = "NVIDIA",
        DriverVersion = "23.21.13.9135",
        PnpId = @"pci\ven_10de&dev_128b&subsys_128b174b",
        ReportedMemoryBytes = 2147483648,
        MemorySource = "HardwareInformation.qwMemorySize",
        SourceKey = @"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0001"
    };

    private static NomadConfig NewConfig() => new();

    // ==================== детектор: нормалізація фактів ====================

    [Fact]
    public void Detector_IntelHd4600_ReportsFactsWithoutInventing()
    {
        var detector = new GpuDetector(new FakeSource(IntelHd4600()), _ => false, isWindows: true);

        var report = detector.Detect();

        Assert.Equal(GpuDetectionStatuses.Detected, report.DetectionStatus);
        var d = Assert.Single(report.Devices);
        Assert.Equal(1, d.Index);
        Assert.Equal("Intel(R) HD Graphics 4600", d.Name);
        Assert.Equal("Intel Corporation", d.Vendor);
        Assert.Equal("8086", d.VendorId);
        Assert.Equal("0412", d.DeviceId);
        Assert.Equal("8086:0412", d.PciId);
        Assert.Equal(GpuDeviceTypes.Integrated, d.Type);
        Assert.Equal("heuristic:vendor", d.TypeSource);
        Assert.Contains("Haswell", d.Architecture);
        Assert.Equal("pci-id-table", d.ArchitectureSource);
        Assert.Equal("20.19.15.4531", d.DriverVersion);
        Assert.Equal(1073741824UL, d.ReportedMemoryBytes);
        Assert.Equal("REPORTED", d.MemoryStatus);
        Assert.Equal("HardwareInformation.qwMemorySize", d.MemorySource);
        Assert.Equal(GpuSupportStatuses.Unknown, d.ComputeStatus);
        Assert.NotNull(d.Note); // інтегрований GPU: заявлений обсяг може бути спільною пам'яттю
        Assert.False(report.AccelerationImplemented);
        Assert.Equal(GpuAccelerationStatuses.NotImplemented, report.AccelerationStatus);
        Assert.Equal("fake-source", report.Source);
    }

    [Fact]
    public void Detector_NvidiaGt710_IsDiscreteWithReportedMemory()
    {
        var detector = new GpuDetector(new FakeSource(NvidiaGt710()), _ => false, isWindows: true);

        var report = detector.Detect();

        var d = Assert.Single(report.Devices);
        Assert.Equal("NVIDIA", d.Vendor);
        Assert.Equal("10de", d.VendorId);
        Assert.Equal("128b", d.DeviceId);
        Assert.Equal("10de:128b", d.PciId);
        Assert.Equal(GpuDeviceTypes.Discrete, d.Type);
        Assert.Equal("heuristic:vendor", d.TypeSource);
        Assert.Contains("Kepler", d.Architecture);
        Assert.Equal("pci-id-table", d.ArchitectureSource);
        Assert.Equal(2147483648UL, d.ReportedMemoryBytes);
        Assert.Equal("REPORTED", d.MemoryStatus);
        Assert.Null(d.Note);
    }

    [Fact]
    public void Detector_UnknownMemory_RemainsUnknownNotZero()
    {
        var raw = IntelHd4600() with { ReportedMemoryBytes = null, MemorySource = null };
        var detector = new GpuDetector(new FakeSource(raw), _ => false, isWindows: true);

        var report = detector.Detect();

        var d = Assert.Single(report.Devices);
        Assert.Null(d.ReportedMemoryBytes);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.MemoryStatus);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.MemorySource);
        var text = GpuTexts.Info(report, NewConfig().GpuEngine, ChatLanguages.Ukrainian);
        Assert.Contains("Пам'ять (заявлена драйвером): UNKNOWN", text);
        Assert.DoesNotContain("0.00 GB", text);
    }

    [Fact]
    public void Detector_NoAdapters_ReportsNoGpu_AndCpuOnlyContinues()
    {
        var detector = new GpuDetector(new FakeSource(), _ => false, isWindows: true);

        var report = detector.Detect();

        Assert.Equal(GpuDetectionStatuses.NoGpu, report.DetectionStatus);
        Assert.Empty(report.Devices);
        var text = GpuTexts.Info(report, NewConfig().GpuEngine, ChatLanguages.Ukrainian);
        Assert.Contains("NO_GPU", text);
        Assert.Contains("CPU-only", text);
        Assert.Contains("NOT_IMPLEMENTED", text);
    }

    [Fact]
    public void Detector_UnparsablePnpId_LeavesIdsAndArchitectureUnknown()
    {
        var raw = new GpuRawAdapter
        {
            Name = "Microsoft Basic Display Adapter",
            VendorName = "Microsoft",
            PnpId = @"ROOT\DISPLAY\0000",
            DriverVersion = "10.0.26100.1"
        };
        var detector = new GpuDetector(new FakeSource(raw), _ => false, isWindows: true);

        var report = detector.Detect();

        var d = Assert.Single(report.Devices);
        Assert.Equal("Microsoft", d.Vendor);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.VendorId);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.DeviceId);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.PciId);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.Architecture);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.ArchitectureSource);
        Assert.Equal(GpuDeviceTypes.Unknown, d.Type);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.MemoryStatus);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.DriverDate);
    }

    [Fact]
    public void Detector_UnknownPciDevice_ArchitectureUnknownButVendorHeuristicApplies()
    {
        var raw = new GpuRawAdapter
        {
            Name = "Intel(R) UHD Graphics 710",
            VendorName = "Intel Corporation",
            PnpId = @"pci\ven_8086&dev_9999&subsys_00000000",
            DriverVersion = "31.0.101.4502"
        };
        var detector = new GpuDetector(new FakeSource(raw), _ => false, isWindows: true);

        var d = Assert.Single(detector.Detect().Devices);

        Assert.Equal("8086", d.VendorId);
        Assert.Equal("9999", d.DeviceId);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.Architecture);
        Assert.Equal(GpuDetectionStatuses.Unknown, d.ArchitectureSource);
        Assert.Equal(GpuDeviceTypes.Integrated, d.Type);
        Assert.Equal("heuristic:vendor", d.TypeSource);
        Assert.Equal(GpuSupportStatuses.Unknown, d.ComputeStatus);
    }

    [Fact]
    public void Detector_VendorFallsBackToPciIdTable_WhenProviderNameMissing()
    {
        var raw = NvidiaGt710() with { VendorName = null };
        var detector = new GpuDetector(new FakeSource(raw), _ => false, isWindows: true);

        var d = Assert.Single(detector.Detect().Devices);

        Assert.Equal("NVIDIA Corporation", d.Vendor);
    }

    [Fact]
    public void Detector_NonWindows_ReturnsNotSupported_WithoutTouchingSource()
    {
        var source = new FakeSource(() => throw new InvalidOperationException("source must not be called"));
        var detector = new GpuDetector(source, _ => true, isWindows: false);

        var report = detector.Detect();

        Assert.Equal(GpuDetectionStatuses.NotSupported, report.DetectionStatus);
        Assert.Empty(report.Devices);
        Assert.Equal(0, source.Calls);
        Assert.All(report.ApiLibraries, l => Assert.Equal(GpuLibraryStatuses.Unknown, l.Status));
        Assert.Contains("лише Windows", GpuTexts.Info(report, NewConfig().GpuEngine, ChatLanguages.Ukrainian));
    }

    [Fact]
    public void Detector_SourceThrows_ReturnsFailedReportInsteadOfException()
    {
        var source = new FakeSource(() => throw new InvalidOperationException("registry unavailable"));
        var detector = new GpuDetector(source, _ => false, isWindows: true);

        var report = detector.Detect();

        Assert.Equal(GpuDetectionStatuses.Failed, report.DetectionStatus);
        Assert.Empty(report.Devices);
        Assert.Contains("InvalidOperationException", report.DetectionDetail);
        Assert.NotEmpty(report.Notes);
    }

    [Fact]
    public void Detector_ApiLibraries_AreFilePresenceFactsOnly()
    {
        var detector = new GpuDetector(new FakeSource(IntelHd4600()), name => name == "OpenCL.dll", isWindows: true);

        var report = detector.Detect();

        Assert.Equal(3, report.ApiLibraries.Count);
        var cl = Assert.Single(report.ApiLibraries, l => l.Api == GpuBackends.OpenCl);
        Assert.Equal(GpuLibraryStatuses.Present, cl.Status);
        Assert.Equal("System32\\OpenCL.dll", cl.Evidence);
        Assert.Equal(GpuLibraryStatuses.Absent, Assert.Single(report.ApiLibraries, l => l.Api == GpuBackends.Vulkan).Status);
        Assert.Equal(GpuLibraryStatuses.Absent, Assert.Single(report.ApiLibraries, l => l.Api == GpuBackends.Cuda).Status);
        Assert.Contains("не є підтвердженням сумісності", string.Join(" ", report.Notes));
    }

    [Theory]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", GpuDeviceTypes.Discrete)]
    [InlineData("Intel(R) Iris(R) Xe Graphics", GpuDeviceTypes.Integrated)]
    [InlineData("AMD Radeon RX 580 Series", GpuDeviceTypes.Discrete)]
    [InlineData("AMD Radeon(TM) Graphics", GpuDeviceTypes.Integrated)]
    [InlineData("Some Unknown Adapter", GpuDeviceTypes.Unknown)]
    public void ClassifyType_IsHeuristic_AndUnknownWhenUnclear(string name, string expected)
    {
        int? vendor = name.Contains("Intel") ? 0x8086 : name.Contains("AMD") ? 0x1002 : null;
        var (type, source) = GpuDetector.ClassifyType(vendor, name);
        Assert.Equal(expected, type);
        if (expected == GpuDeviceTypes.Unknown) Assert.Equal(GpuDetectionStatuses.Unknown, source);
        else Assert.StartsWith("heuristic:", source);
    }

    // ==================== модуль: кеш, журнал, ізоляція помилок ====================

    [Fact]
    public void Module_CachesDetection_AndLogsStartAndEnd()
    {
        var log = new FakeLog();
        var detector = new CountingDetector(() => new GpuDetector(new FakeSource(IntelHd4600()), _ => false, isWindows: true).Detect());
        var module = new GpuModule(NewConfig(), log, detector: detector);

        var first = module.GetReport();
        var second = module.GetReport();
        Assert.Same(first, second);
        Assert.Equal(1, detector.Calls);

        var refreshed = module.GetReport(refresh: true);
        Assert.NotSame(first, refreshed);
        Assert.Equal(2, detector.Calls);

        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Початок виявлення GPU"));
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Виявлення GPU завершено: DETECTED"));
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Початок повторного виявлення GPU"));
        Assert.DoesNotContain(log.Lines, l => l.StartsWith("[error]"));
    }

    [Fact]
    public void Module_DetectorThrows_IsIsolated_LoggedAsWarning()
    {
        var log = new FakeLog();
        var detector = new CountingDetector(() => throw new InvalidOperationException("boom"));
        var module = new GpuModule(NewConfig(), log, detector: detector);

        var report = module.GetReport();

        Assert.Equal(GpuDetectionStatuses.Failed, report.DetectionStatus);
        Assert.Contains(log.Lines, l => l.StartsWith("[warn][gpu]") && l.Contains("InvalidOperationException"));
        Assert.DoesNotContain(log.Lines, l => l.StartsWith("[error]"));
        Assert.Equal(GpuModes.Cpu, module.GetStatus().EffectiveMode);
    }

    [Fact]
    public void Module_SaveReport_WritesJsonIntoGpuReportsFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            var tick = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
            var log = new FakeLog();
            var detector = new CountingDetector(() => new GpuDetector(new FakeSource(IntelHd4600()), _ => false, isWindows: true).Detect());
            var module = new GpuModule(NewConfig(), log, root: root, detector: detector, clock: () => tick);

            var first = module.SaveReport();
            tick = tick.AddSeconds(1);
            var second = module.SaveReport();

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.StartsWith("GPU/Reports/hardware-", first);
            Assert.NotEqual(first, second);
            var path = Path.Combine(root, first!.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path));
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(GpuDetectionStatuses.Detected, doc.RootElement.GetProperty("DetectionStatus").GetString());
            Assert.Equal("Intel(R) HD Graphics 4600", doc.RootElement.GetProperty("Devices")[0].GetProperty("Name").GetString());
            Assert.False(doc.RootElement.GetProperty("AccelerationImplemented").GetBoolean());
            Assert.Contains(log.Lines, l => l.Contains("Звіт про обладнання збережено: " + first));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* прибирання тимчасового каталогу */ }
        }
    }

    [Fact]
    public void Module_WithoutRoot_SaveReportReturnsNull()
    {
        var log = new FakeLog();
        var module = new GpuModule(NewConfig(), log, detector: new CountingDetector(() => new GpuHardwareReport()));
        Assert.Null(module.SaveReport());
    }

    [Fact]
    public void Module_Status_EffectiveModeStaysCpu_EvenIfAutoConfigured()
    {
        var config = NewConfig();
        config.GpuEngine.Mode = GpuModes.Auto;
        config.GpuEngine.Enabled = true;
        var module = new GpuModule(config, new FakeLog(),
            detector: new CountingDetector(() => new GpuDetector(new FakeSource(IntelHd4600()), _ => false, isWindows: true).Detect()));

        var status = module.GetStatus();

        Assert.True(status.Enabled);
        Assert.Equal(GpuModes.Auto, status.ConfiguredMode);
        Assert.Equal(GpuModes.Cpu, status.EffectiveMode);
        Assert.False(status.AccelerationImplemented);
        var text = GpuTexts.Status(status, ChatLanguages.Ukrainian);
        Assert.Contains("Фактичний режим: CPU", text);
        Assert.Contains("не застосовано", text);
    }

    // ==================== команда /gpu та інтеграція ====================

    [Fact]
    public void Command_GpuInfo_ReturnsHardwareReport_WithoutGpuCompute()
    {
        using var ws = new TestWorkspace("gpu-info");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);

        var outcome = app.ChatService.ExecuteCommand(null, "/gpu info");

        Assert.True(outcome.Handled);
        Assert.False(outcome.IsError);
        Assert.Equal("gpu_info", outcome.Action);
        Assert.Contains("NOMAD GPU ENGINE — інформація про обладнання (GPU-01)", outcome.Text);
        Assert.Contains("CPU-only", outcome.Text);
        Assert.Contains("NOT_IMPLEMENTED", outcome.Text);
        Assert.Contains("Режим: налаштовано CPU; фактично CPU", outcome.Text);
    }

    [Fact]
    public void Command_Gpu_Subcommands_BehaveAsSpecified()
    {
        using var ws = new TestWorkspace("gpu-cmd");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);

        var def = app.ChatService.ExecuteCommand(null, "/gpu");
        Assert.Equal("gpu_info", def.Action);
        Assert.False(def.IsError);

        var status = app.ChatService.ExecuteCommand(null, "/gpu status");
        Assert.Equal("gpu_status", status.Action);
        Assert.Contains("Фактичний режим: CPU", status.Text);

        var help = app.ChatService.ExecuteCommand(null, "/gpu help");
        Assert.Equal("gpu_help", help.Action);
        Assert.Contains("/gpu info", help.Text);
        Assert.Contains("/gpu report", help.Text);

        var detect = app.ChatService.ExecuteCommand(null, "/gpu detect");
        Assert.Equal("gpu_detect", detect.Action);
        Assert.False(detect.IsError);

        var report = app.ChatService.ExecuteCommand(null, "/gpu report");
        Assert.Equal("gpu_report", report.Action);
        Assert.False(report.IsError);
        Assert.Contains("GPU/Reports/hardware-", report.Text);
        var saved = Directory.GetFiles(Path.Combine(ws.Root, "GPU", "Reports"), "hardware-*.json");
        Assert.Single(saved);
        Assert.Contains("\"AccelerationImplemented\": false", File.ReadAllText(saved[0]));

        var unknown = app.ChatService.ExecuteCommand(null, "/gpu turbo");
        Assert.True(unknown.IsError);
        Assert.Equal(NomadErrorCodes.ValidationFailed, unknown.ErrorCode);
        Assert.Contains("/gpu info", unknown.Text);

        var en = app.ChatService.ExecuteCommand(null, "/gpu info", new ChatSettings { UiLanguage = "en", ResponseLanguage = "en" });
        Assert.Contains("NOMAD GPU ENGINE — hardware information (GPU-01)", en.Text);
    }

    [Fact]
    public void Help_IncludesGpuCommand_InAllLanguages()
    {
        Assert.Contains("/gpu", ChatTexts.Help(ChatLanguages.Ukrainian, null));
        Assert.Contains("/gpu", ChatTexts.Help(ChatLanguages.Russian, null));
        Assert.Contains("/gpu", ChatTexts.Help(ChatLanguages.English, null));
    }

    [Fact]
    public void App_StartupDetection_LogsToRootJournal_AndRecordsSystemEvent()
    {
        using var ws = new TestWorkspace("gpu-app");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);

        var report = app.Gpu.GetReport();
        Assert.Contains(report.DetectionStatus, new[]
        {
            GpuDetectionStatuses.Detected, GpuDetectionStatuses.NoGpu, GpuDetectionStatuses.NotSupported
        });

        var logs = Directory.GetFiles(Path.Combine(ws.Root, "data", "logs"), "*.log")
            .Select(ReadShared).ToList();
        var joined = string.Join("\n", logs);
        Assert.Contains("[gpu]", joined);
        Assert.Contains("Виявлення GPU завершено", joined);

        using var cn = new SqliteConnection($"Data Source={app.Paths.DatabasePath}");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM system_events WHERE kind = 'gpu' AND source = 'gpu-engine';";
        Assert.True(Convert.ToInt64(cmd.ExecuteScalar()) >= 1);
    }

    [Fact]
    public void App_Status_ExposesGpuComponent_AsDisabledOptionalModule()
    {
        using var ws = new TestWorkspace("gpu-status");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);

        var components = SystemStatusService.BuildComponents(app, new ApiRuntimeInfo(app.Config.Api.Port, "http://127.0.0.1", true, app.StartedAt));
        var gpu = Assert.Single(components, c => c.Name == "gpu");

        Assert.Equal("NOMAD GPU ENGINE", gpu.Title);
        Assert.Equal("DISABLED", gpu.Status); // типово gpuEngine.enabled=false
        Assert.Contains("GPU-01", gpu.Detail);
        Assert.Contains("GPU-01–10", gpu.Detail);
        Assert.Contains("Планувальник (GPU-06):", gpu.Detail);
        Assert.Contains("Benchmark:", gpu.Detail);
        Assert.Contains("LLM GPU offload", gpu.Detail);
        Assert.Contains("Image & Audio Computing", gpu.Detail);
        Assert.Contains("медіа-рушії не підключено", gpu.Detail);
        Assert.Contains("Knowledge & Vector Computing", gpu.Detail);
        Assert.Contains("фактично CPU", gpu.Detail);
        Assert.Equal("CPU", app.Gpu.GetStatus().EffectiveMode);
    }

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }

    // ==================== конфігурація ====================

    [Fact]
    public void Config_GpuEngine_Defaults_AreSafeAndCpuFirst()
    {
        using var ws = new TestWorkspace("gpu-cfg");
        ws.WriteBaseConfig();
        var result = NomadConfigLoader.Load(NomadPaths.Discover(ws.Root));
        var g = result.Config.GpuEngine;

        Assert.False(g.Enabled);
        Assert.Equal("CPU", g.Mode);
        Assert.Equal("AUTO", g.PreferredBackend);
        Assert.Equal("AUTO", g.PreferredDevice);
        Assert.True(g.CpuFallback);
        Assert.True(g.BenchmarkEnabled);
        Assert.False(g.BenchmarkOnStartup);
        Assert.False(g.AllowExperimental);
        Assert.Equal("AUTO", g.GpuLayers);
        Assert.Equal(1, g.MaxConcurrentOperations);
        Assert.InRange(g.DetectTimeoutMs, 100, 60000);
        Assert.InRange(g.BenchmarkTimeoutMs, 1000, 300000);
        Assert.InRange(g.OperationTimeoutMs, 1000, 300000);
        Assert.InRange(g.InitTimeoutMs, 1000, 600000);
        Assert.InRange(g.ProcessStopTimeoutMs, 500, 60000);
    }

    [Fact]
    public void Config_GpuEngine_AcceptsExplicitValues_AndNormalizes()
    {
        using var ws = new TestWorkspace("gpu-cfg-ok");
        ws.WriteBaseConfig();
        ws.WriteLocalConfig("""
        { "gpuEngine": { "enabled": true, "mode": "auto", "preferredBackend": "opencl", "gpuLayers": "12", "maxConcurrentOperations": 2, "detectTimeoutMs": 2000 } }
        """);

        var result = NomadConfigLoader.Load(NomadPaths.Discover(ws.Root));
        var g = result.Config.GpuEngine;

        Assert.True(g.Enabled);
        Assert.Equal("AUTO", g.Mode);
        Assert.Equal("OPENCL", g.PreferredBackend);
        Assert.Equal("12", g.GpuLayers);
        Assert.Equal(2, g.MaxConcurrentOperations);
        Assert.Equal(2000, g.DetectTimeoutMs);
    }

    [Theory]
    [InlineData("""{ "gpuEngine": { "mode": "TURBO" } }""")]
    [InlineData("""{ "gpuEngine": { "preferredBackend": "DIRECTX" } }""")]
    [InlineData("""{ "gpuEngine": { "gpuLayers": "MANY" } }""")]
    [InlineData("""{ "gpuEngine": { "gpuLayers": "-1" } }""")]
    [InlineData("""{ "gpuEngine": { "maxConcurrentOperations": 0 } }""")]
    [InlineData("""{ "gpuEngine": { "detectTimeoutMs": 10 } }""")]
    [InlineData("""{ "gpuEngine": { "benchmarkTimeoutMs": 999999 } }""")]
    [InlineData("""{ "gpuEngine": { "processStopTimeoutMs": 10 } }""")]
    [InlineData("""{ "gpuEngine": { "preferredDevice": "" } }""")]
    public void Config_GpuEngine_InvalidValues_AreRejected(string localJson)
    {
        using var ws = new TestWorkspace("gpu-cfg-bad");
        ws.WriteBaseConfig();
        ws.WriteLocalConfig(localJson);

        var ex = Assert.Throws<NomadException>(() => NomadConfigLoader.Load(NomadPaths.Discover(ws.Root)));
        Assert.Equal(NomadErrorCodes.ConfigValidationFailed, ex.Error.Code);
        Assert.Contains("gpuEngine.", ex.Error.Message);
    }
}
