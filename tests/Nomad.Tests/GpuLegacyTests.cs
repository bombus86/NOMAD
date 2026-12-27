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
/// GPU-07: Legacy GPU Support. Перевіряються: каталог цільових поколінь (ТЗ §17), зіставлення пристроїв
/// (PCI ID / назва), чиста оцінка вердиктів за фактичною перевіркою API (Vulkan ≥ 1.2, CUDA ≥ 5.0,
/// наявність GPU-runtime llama.cpp), тексти, команда /gpu legacy і збереження звіту. Без обчислень на GPU.
/// </summary>
public sealed class GpuLegacyTests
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
        private readonly Func<GpuHardwareReport> _detect;
        public FakeDetector(Func<GpuHardwareReport> detect) => _detect = detect;
        public GpuHardwareReport Detect() => _detect();
    }

    private static GpuDeviceInfo Device(string name, string vendorId, string deviceId, int index = 1) => new()
    {
        Index = index, Name = name, VendorId = vendorId, DeviceId = deviceId
    };

    private static GpuHardwareReport Hardware(params GpuDeviceInfo[] devices) => new()
    {
        GeneratedAt = "2026-12-27T19:00:00.0000000+02:00",
        Platform = "Windows test",
        DetectionStatus = devices.Length > 0 ? GpuDetectionStatuses.Detected : GpuDetectionStatuses.NoGpu,
        Source = "fake-source",
        Devices = devices
    };

    private static GpuApiProbeOutcome Cpu() => new()
    {
        Backend = GpuBackends.Cpu, LibraryName = "NOMAD CPU engine", LibraryStatus = GpuLibraryStatuses.Present,
        ApiStatus = GpuApiStatuses.NotApplicable
    };

    private static GpuApiProbeOutcome OpenCl(params GpuApiDevice[] devices) => new()
    {
        Backend = GpuBackends.OpenCl, LibraryName = "OpenCL.dll", LibraryStatus = GpuLibraryStatuses.Present,
        LibraryVersion = "3.0.1.0", ApiStatus = GpuApiStatuses.Available, Devices = devices
    };

    private static GpuApiProbeOutcome Vulkan(string apiStatus, params GpuApiDevice[] devices) => new()
    {
        Backend = GpuBackends.Vulkan, LibraryName = "vulkan-1.dll", LibraryStatus = GpuLibraryStatuses.Present,
        LibraryVersion = "1.3.204.1", ApiStatus = apiStatus, Devices = devices
    };

    private static GpuApiProbeOutcome Cuda(string apiStatus, params GpuApiDevice[] devices) => new()
    {
        Backend = GpuBackends.Cuda, LibraryName = "nvcuda.dll",
        LibraryStatus = apiStatus == GpuApiStatuses.NoBackend ? GpuLibraryStatuses.Absent : GpuLibraryStatuses.Present,
        ApiStatus = apiStatus, Devices = devices
    };

    private static GpuApiProbeOutcome Sycl() => new()
    {
        Backend = GpuBackends.Sycl, LibraryName = "sycl", LibraryStatus = GpuLibraryStatuses.Absent,
        ApiStatus = GpuApiStatuses.NoBackend
    };

    private static GpuApiDevice ApiDevice(string name, string version) => new()
    {
        Name = name, ApiVersion = version, DriverVersion = "test-driver"
    };

    private static GpuBackendManager Manager(IGpuApiProbe[] probes) => new(probes);

    // ==================== каталог ====================

    [Fact]
    public void Catalog_CoversAllTargetGenerations_WithReasonsAndSources()
    {
        var all = GpuLegacyCatalog.All;
        Assert.Equal(11, all.Count);
        Assert.Equal(all.Count, all.Select(f => f.Id).Distinct().Count());
        Assert.Equal(all.Count, all.Select(f => f.Name).Distinct().Count());

        // Усі PCI ID унікальні між сімействами (немає неоднозначного зіставлення).
        var pci = all.SelectMany(f => f.PciIds).ToList();
        Assert.Equal(pci.Count, pci.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var validVerdicts = new[]
        {
            GpuLegacyVerdicts.Confirmed, GpuLegacyVerdicts.Possible, GpuLegacyVerdicts.NeedsRuntime,
            GpuLegacyVerdicts.Unsupported, GpuLegacyVerdicts.Unverified
        };
        foreach (var f in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Reason));
            Assert.NotEmpty(f.Evidence);
            Assert.Contains(f.Verdict, validVerdicts);
            Assert.Contains(f.LlmPath, new[] { GpuLegacyPaths.None, GpuLegacyPaths.Vulkan, GpuLegacyPaths.Cuda, GpuLegacyPaths.VulkanCuda });
            if (f.Verdict == GpuLegacyVerdicts.Unsupported) Assert.Equal(GpuLegacyPaths.None, f.LlmPath);
        }

        // Підтверджене виміром покоління лише одне — GT 710 (реальний вимір GPU-06); решта не CONFIRMED.
        var confirmed = Assert.Single(all, f => f.Verdict == GpuLegacyVerdicts.Confirmed);
        Assert.Equal("nvidia-gt-710", confirmed.Id);
        Assert.Contains("5.8", confirmed.Reason);
        Assert.Contains("25.8", confirmed.Reason);
    }

    [Theory]
    [InlineData("8086:0412", "intel-hd-4200-4600")]
    [InlineData("8086:0166", "intel-hd-2500-4000")]
    [InlineData("8086:1912", "intel-hd-500-630")]
    [InlineData("10de:128b", "nvidia-gt-710")]
    [InlineData("10de:1d01", "nvidia-gt-1030")]
    [InlineData("10de:1380", "nvidia-gtx-750")]
    public void Match_ByPciId_ResolvesFamily(string pci, string familyId)
    {
        var (family, matchedBy) = GpuLegacyCatalog.Match(pci, null);
        Assert.NotNull(family);
        Assert.Equal(familyId, family!.Id);
        Assert.Equal(GpuLegacyCodes.MatchedByPci, matchedBy);
    }

    [Theory]
    [InlineData("Intel(R) HD Graphics 4600", "intel-hd-4200-4600")]
    [InlineData("Intel(R) HD Graphics 5000", "intel-hd-4200-4600")] // не HD 500 (Skylake): межа слова
    [InlineData("Intel(R) HD Graphics 530", "intel-hd-500-630")]
    [InlineData("Intel(R) UHD Graphics 630", "intel-hd-500-630")]
    [InlineData("Intel(R) UHD Graphics 710", "intel-uhd-710")]
    [InlineData("NVIDIA GeForce GT 710", "nvidia-gt-710")]
    [InlineData("NVIDIA GeForce GTX 750 Ti", "nvidia-gtx-750")]
    [InlineData("NVIDIA GeForce GTX 650 Ti", "nvidia-gtx-650")]
    [InlineData("NVIDIA GeForce GT 1030", "nvidia-gt-1030")]
    [InlineData("NVIDIA GeForce GT 520", "nvidia-gt-440-520")]
    [InlineData("Intel(R) HD Graphics 3000", "intel-hd-2000-3000")]
    public void Match_ByName_ResolvesFamily(string name, string familyId)
    {
        var (family, matchedBy) = GpuLegacyCatalog.Match("UNKNOWN", name);
        Assert.NotNull(family);
        Assert.Equal(familyId, family!.Id);
        Assert.Equal(GpuLegacyCodes.MatchedByName, matchedBy);
    }

    [Fact]
    public void Match_UnknownDevice_ReturnsNull()
    {
        var (family, matchedBy) = GpuLegacyCatalog.Match("UNKNOWN", "AMD Radeon(TM) Vega 3 Graphics");
        Assert.Null(family);
        Assert.Equal(GpuLegacyCodes.NotInCatalog, matchedBy);
    }

    // ==================== вимоги llama.cpp ====================

    [Theory]
    [InlineData("1.2.175", true)]
    [InlineData("1.2", true)]
    [InlineData("1.3.204", true)]
    [InlineData("1.1.0", false)]
    [InlineData("1.0.0", false)]
    [InlineData("UNKNOWN", false)]
    [InlineData("", false)]
    public void VulkanMeets_Requires12(string version, bool expected) =>
        Assert.Equal(expected, GpuLegacyAssessor.VulkanMeets(version));

    [Theory]
    [InlineData("compute 6.1", true)]
    [InlineData("compute 5.0", true)]
    [InlineData("compute 3.5", false)]
    [InlineData("compute 2.1", false)]
    [InlineData("UNKNOWN", false)]
    public void CudaMeets_Requires50(string version, bool expected) =>
        Assert.Equal(expected, GpuLegacyAssessor.CudaMeets(version));

    // ==================== оцінка пристроїв ====================

    [Fact]
    public void Assess_WithoutBackendCheck_IsUnverified()
    {
        var report = GpuLegacyAssessor.Assess(Hardware(Device("Intel(R) HD Graphics 4600", "8086", "0412")), backends: null);

        Assert.False(report.BackendsChecked);
        var d = Assert.Single(report.Devices);
        Assert.Equal(GpuLegacyVerdicts.Unverified, d.Verdict);
        Assert.Equal(GpuLegacyCodes.BackendCheckPending, d.ReasonCode);
        Assert.Equal("intel-hd-4200-4600", d.FamilyId);
        Assert.Empty(d.ApiFacts);
        Assert.Equal(11, report.Families.Count);
    }

    [Fact]
    public void Assess_IntelHd4600_OpenClOnly_IsUnsupportedWithDocumentedReason()
    {
        var hw = Hardware(Device("Intel(R) HD Graphics 4600", "8086", "0412"));
        var backends = Manager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, Cpu),
            new FakeProbe(GpuBackends.OpenCl, () => OpenCl(ApiDevice("Intel(R) HD Graphics 4600", "OpenCL 1.2"))),
            new FakeProbe(GpuBackends.Vulkan, () => Vulkan(GpuApiStatuses.NoDriver)),
            new FakeProbe(GpuBackends.Cuda, () => Cuda(GpuApiStatuses.NoBackend)),
            new FakeProbe(GpuBackends.Sycl, Sycl)
        }).GetReport(false, GpuBackends.Auto, "DETECTED: 1 — Intel(R) HD Graphics 4600", "Windows test");

        var report = GpuLegacyAssessor.Assess(hw, backends, Array.Empty<string>());

        var d = Assert.Single(report.Devices);
        Assert.Equal(GpuLegacyVerdicts.Unsupported, d.Verdict);
        Assert.Equal(GpuLegacyCodes.NoLlmPath, d.ReasonCode);
        Assert.Equal(GpuLegacyPaths.None, d.LlmPath);
        Assert.False(d.VulkanMeetsLlama);
        Assert.False(d.CudaMeetsLlama);
        Assert.Equal("1.2", d.CatalogOpenCl);
        Assert.Equal("N/A", d.CatalogVulkan);
        Assert.Contains("Vulkan N/A", d.Reason);
        Assert.Contains(d.ApiFacts, f => f.Backend == GpuBackends.OpenCl && f.DeviceEnumerated && f.ApiVersion == "OpenCL 1.2");
        Assert.Contains(d.ApiFacts, f => f.Backend == GpuBackends.Vulkan && !f.DeviceEnumerated);
        Assert.DoesNotContain(d.ApiFacts, f => f.Backend == GpuBackends.Cpu);
    }

    [Fact]
    public void Assess_Gt710_WithVulkanRuntime_IsConfirmedByMeasurement()
    {
        var hw = Hardware(Device("NVIDIA GeForce GT 710", "10de", "128b"));
        var backends = Manager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, Cpu),
            new FakeProbe(GpuBackends.OpenCl, () => OpenCl(ApiDevice("NVIDIA GeForce GT 710", "OpenCL 3.0 CUDA"))),
            new FakeProbe(GpuBackends.Vulkan, () => Vulkan(GpuApiStatuses.Available, ApiDevice("NVIDIA GeForce GT 710", "1.2.175"))),
            new FakeProbe(GpuBackends.Cuda, () => Cuda(GpuApiStatuses.Available, ApiDevice("NVIDIA GeForce GT 710", "compute 3.5"))),
            new FakeProbe(GpuBackends.Sycl, Sycl)
        }).GetReport(false, GpuBackends.Auto, "DETECTED: 1 — NVIDIA GeForce GT 710", "Windows test");

        var report = GpuLegacyAssessor.Assess(hw, backends, new[] { GpuBackends.Vulkan });

        var d = Assert.Single(report.Devices);
        Assert.Equal(GpuLegacyVerdicts.Confirmed, d.Verdict);
        Assert.Equal(GpuLegacyCodes.VulkanConfirmed, d.ReasonCode);
        Assert.Equal(GpuLegacyPaths.Vulkan, d.LlmPath);
        Assert.True(d.VulkanMeetsLlama);
        Assert.False(d.CudaMeetsLlama); // compute 3.5 < 5.0
        Assert.Contains("5.8 tok/s", d.Reason);
        Assert.Contains(GpuBackends.Vulkan, report.RuntimeBackends);
    }

    [Fact]
    public void Assess_Vulkan12WithoutRuntime_NeedsRuntime_AndPossibleWithRuntime()
    {
        var hw = Hardware(Device("Intel(R) UHD Graphics 630", "8086", "3e92"));
        GpuBackendManager Build() => Manager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, Cpu),
            new FakeProbe(GpuBackends.OpenCl, () => OpenCl(ApiDevice("Intel(R) UHD Graphics 630", "OpenCL 2.1"))),
            new FakeProbe(GpuBackends.Vulkan, () => Vulkan(GpuApiStatuses.Available, ApiDevice("Intel(R) UHD Graphics 630", "1.3.204"))),
            new FakeProbe(GpuBackends.Cuda, () => Cuda(GpuApiStatuses.NoBackend)),
            new FakeProbe(GpuBackends.Sycl, Sycl)
        });
        var backends = Build().GetReport(false, GpuBackends.Auto, "DETECTED: 1", "Windows test");

        var noRuntime = Assert.Single(GpuLegacyAssessor.Assess(hw, backends, Array.Empty<string>()).Devices);
        Assert.Equal(GpuLegacyVerdicts.NeedsRuntime, noRuntime.Verdict);
        Assert.Equal(GpuLegacyCodes.RuntimeMissing, noRuntime.ReasonCode);
        Assert.Equal(GpuLegacyPaths.Vulkan, noRuntime.LlmPath);

        var withRuntime = Assert.Single(GpuLegacyAssessor.Assess(hw, backends, new[] { GpuBackends.Vulkan }).Devices);
        Assert.Equal(GpuLegacyVerdicts.Possible, withRuntime.Verdict);
        Assert.Equal(GpuLegacyCodes.VulkanPath, withRuntime.ReasonCode);
        Assert.Equal("intel-hd-500-630", withRuntime.FamilyId);
    }

    [Fact]
    public void Assess_OldVulkanOrOldCuda_IsUnsupportedWithSpecificCode()
    {
        // GTX 650 із драйвером, що дає Vulkan 1.1 → VULKAN_TOO_OLD.
        var hw650 = Hardware(Device("NVIDIA GeForce GTX 650", "10de", "0fc6"));
        var back650 = Manager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, Cpu),
            new FakeProbe(GpuBackends.OpenCl, () => OpenCl(ApiDevice("NVIDIA GeForce GTX 650", "OpenCL 1.2"))),
            new FakeProbe(GpuBackends.Vulkan, () => Vulkan(GpuApiStatuses.Available, ApiDevice("NVIDIA GeForce GTX 650", "1.1.0"))),
            new FakeProbe(GpuBackends.Cuda, () => Cuda(GpuApiStatuses.NoBackend)),
            new FakeProbe(GpuBackends.Sycl, Sycl)
        }).GetReport(false, GpuBackends.Auto, "DETECTED: 1", "Windows test");
        var d650 = Assert.Single(GpuLegacyAssessor.Assess(hw650, back650, new[] { GpuBackends.Vulkan }).Devices);
        Assert.Equal(GpuLegacyVerdicts.Unsupported, d650.Verdict);
        Assert.Equal(GpuLegacyCodes.VulkanTooOld, d650.ReasonCode);
        Assert.False(d650.VulkanMeetsLlama);

        // GT 710 без Vulkan, але з CUDA compute 3.5 → CUDA_TOO_OLD.
        var hw710 = Hardware(Device("NVIDIA GeForce GT 710", "10de", "128b"));
        var back710 = Manager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, Cpu),
            new FakeProbe(GpuBackends.OpenCl, () => OpenCl(ApiDevice("NVIDIA GeForce GT 710", "OpenCL 3.0 CUDA"))),
            new FakeProbe(GpuBackends.Vulkan, () => Vulkan(GpuApiStatuses.NoDriver)),
            new FakeProbe(GpuBackends.Cuda, () => Cuda(GpuApiStatuses.Available, ApiDevice("NVIDIA GeForce GT 710", "compute 3.5"))),
            new FakeProbe(GpuBackends.Sycl, Sycl)
        }).GetReport(false, GpuBackends.Auto, "DETECTED: 1", "Windows test");
        var d710 = Assert.Single(GpuLegacyAssessor.Assess(hw710, back710, new[] { GpuBackends.Vulkan }).Devices);
        Assert.Equal(GpuLegacyVerdicts.Unsupported, d710.Verdict);
        Assert.Equal(GpuLegacyCodes.CudaTooOld, d710.ReasonCode);
        Assert.Equal(GpuLegacyPaths.None, d710.LlmPath);
    }

    [Fact]
    public void Assess_CudaPath_NeedsRuntimeAndPossibleWithCudaRuntime()
    {
        var hw = Hardware(Device("NVIDIA GeForce GT 1030", "10de", "1d01"));
        GpuBackendManager Build() => Manager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, Cpu),
            new FakeProbe(GpuBackends.OpenCl, () => OpenCl(ApiDevice("NVIDIA GeForce GT 1030", "OpenCL 3.0 CUDA"))),
            new FakeProbe(GpuBackends.Vulkan, () => Vulkan(GpuApiStatuses.NoDriver)),
            new FakeProbe(GpuBackends.Cuda, () => Cuda(GpuApiStatuses.Available, ApiDevice("NVIDIA GeForce GT 1030", "compute 6.1"))),
            new FakeProbe(GpuBackends.Sycl, Sycl)
        });
        var backends = Build().GetReport(false, GpuBackends.Auto, "DETECTED: 1", "Windows test");

        var noRuntime = Assert.Single(GpuLegacyAssessor.Assess(hw, backends, Array.Empty<string>()).Devices);
        Assert.Equal(GpuLegacyVerdicts.NeedsRuntime, noRuntime.Verdict);
        Assert.Equal(GpuLegacyPaths.Cuda, noRuntime.LlmPath);

        var withCuda = Assert.Single(GpuLegacyAssessor.Assess(hw, backends, new[] { GpuBackends.Cuda }).Devices);
        Assert.Equal(GpuLegacyVerdicts.Possible, withCuda.Verdict);
        Assert.Equal(GpuLegacyCodes.CudaPath, withCuda.ReasonCode);
        Assert.Equal("nvidia-gt-1030", withCuda.FamilyId);
    }

    [Fact]
    public void Assess_UnknownDevice_IsUnverified_AndNoDevices_IsHandled()
    {
        var hw = Hardware(Device("AMD Radeon(TM) Vega 3 Graphics", "1002", "15d8"));
        var backends = Manager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, Cpu),
            new FakeProbe(GpuBackends.OpenCl, () => OpenCl(ApiDevice("AMD Radeon(TM) Vega 3 Graphics", "OpenCL 2.0 AMD-APP"))),
            new FakeProbe(GpuBackends.Vulkan, () => Vulkan(GpuApiStatuses.NoDriver)),
            new FakeProbe(GpuBackends.Cuda, () => Cuda(GpuApiStatuses.NoBackend)),
            new FakeProbe(GpuBackends.Sycl, Sycl)
        }).GetReport(false, GpuBackends.Auto, "DETECTED: 1", "Windows test");

        var d = Assert.Single(GpuLegacyAssessor.Assess(hw, backends, Array.Empty<string>()).Devices);
        Assert.Equal(GpuLegacyVerdicts.Unverified, d.Verdict);
        Assert.Equal(GpuLegacyCodes.NotInCatalog, d.ReasonCode);
        Assert.Equal("", d.FamilyId);
        Assert.Equal(GpuLegacyCodes.NotInCatalog, d.MatchedBy);

        var empty = GpuLegacyAssessor.Assess(Hardware(), backends, Array.Empty<string>());
        Assert.Empty(empty.Devices);
        Assert.Contains(empty.Notes, n => n.Contains("CPU-only"));
        Assert.Equal("пристроїв не виявлено; CPU-only", GpuTexts.LegacySummary(empty));
    }

    // ==================== тексти ====================

    [Fact]
    public void Texts_Legacy_ShowsVerdictsFamiliesAndRecommendation()
    {
        var hw = Hardware(Device("Intel(R) HD Graphics 4600", "8086", "0412"));
        var backends = Manager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, Cpu),
            new FakeProbe(GpuBackends.OpenCl, () => OpenCl(ApiDevice("Intel(R) HD Graphics 4600", "OpenCL 1.2"))),
            new FakeProbe(GpuBackends.Vulkan, () => Vulkan(GpuApiStatuses.NoDriver)),
            new FakeProbe(GpuBackends.Cuda, () => Cuda(GpuApiStatuses.NoBackend)),
            new FakeProbe(GpuBackends.Sycl, Sycl)
        }).GetReport(false, GpuBackends.Auto, "DETECTED: 1", "Windows test");
        var report = GpuLegacyAssessor.Assess(hw, backends, Array.Empty<string>());

        var uk = GpuTexts.Legacy(report, ChatLanguages.Ukrainian);
        Assert.Contains("NOMAD GPU ENGINE — legacy GPU support (GPU-07)", uk);
        Assert.Contains("[1] Intel(R) HD Graphics 4600 (8086:0412)", uk);
        Assert.Contains("Intel HD Graphics 4200–4600", uk);
        Assert.Contains("Вердикт: UNSUPPORTED (NO_LLM_PATH)", uk);
        Assert.Contains("Цільові покоління GPU-07 (ТЗ §17):", uk);
        Assert.Contains("NVIDIA GeForce GT 710", uk);
        Assert.Contains("CONFIRMED", uk);
        Assert.Contains("CPU-only", uk);

        var en = GpuTexts.Legacy(report, ChatLanguages.English);
        Assert.Contains("GPU-07 target generations (spec §17):", en);
        Assert.Contains("Verdict: UNSUPPORTED (NO_LLM_PATH)", en);
        Assert.Contains("CPU-only", en);

        var ru = GpuTexts.Legacy(report, ChatLanguages.Russian);
        Assert.Contains("Целевые поколения GPU-07 (ТЗ §17):", ru);

        Assert.Contains("UNSUPPORTED (NO_LLM_PATH)", GpuTexts.LegacySummary(report));
    }

    [Fact]
    public void Help_IncludesLegacyCommand_InAllLanguages()
    {
        foreach (var lang in new[] { ChatLanguages.Ukrainian, ChatLanguages.Russian, ChatLanguages.English })
        {
            var help = GpuTexts.Help(lang);
            Assert.Contains("/gpu legacy", help);
            Assert.Contains("GPU-01–07", help);
        }
    }

    // ==================== модуль і команда /gpu legacy ====================

    private static GpuBackendManager Hd4600Manager() => Manager(new IGpuApiProbe[]
    {
        new FakeProbe(GpuBackends.Cpu, Cpu),
        new FakeProbe(GpuBackends.OpenCl, () => OpenCl(ApiDevice("Intel(R) HD Graphics 4600", "OpenCL 1.2"))),
        new FakeProbe(GpuBackends.Vulkan, () => Vulkan(GpuApiStatuses.NoDriver)),
        new FakeProbe(GpuBackends.Cuda, () => Cuda(GpuApiStatuses.NoBackend)),
        new FakeProbe(GpuBackends.Sycl, Sycl)
    });

    [Fact]
    public void Module_GetLegacyReport_AssessesDetectedDevice_AndSavesJson()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu07-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var log = new FakeLog();
            var module = new GpuModule(new NomadConfig(), log, root: root,
                detector: new FakeDetector(() => Hardware(Device("Intel(R) HD Graphics 4600", "8086", "0412"))),
                backends: Hd4600Manager(), clock: () => new DateTimeOffset(2026, 12, 27, 19, 30, 0, TimeSpan.FromHours(2)));

            var report = module.GetLegacyReport();
            var d = Assert.Single(report.Devices);
            Assert.Equal(GpuLegacyVerdicts.Unsupported, d.Verdict);
            Assert.Equal(GpuLegacyCodes.NoLlmPath, d.ReasonCode);
            Assert.True(report.BackendsChecked);
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] GPU-07: оцінка legacy-підтримки:"));

            var saved = module.SaveLegacyReport();
            Assert.Equal("GPU/Reports/legacy-20261227-173000-000.json", saved);
            var path = Path.Combine(root, "GPU", "Reports", "legacy-20261227-173000-000.json");
            Assert.True(File.Exists(path));
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(GpuLegacyVerdicts.Unsupported, doc.RootElement.GetProperty("Devices")[0].GetProperty("Verdict").GetString());
            Assert.Equal(11, doc.RootElement.GetProperty("Families").GetArrayLength());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Command_GpuLegacy_ReturnsAssessment_AndSavesReport()
    {
        using var ws = new TestWorkspace("gpu-legacy-cmd");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);

        var legacy = app.ChatService.ExecuteCommand(null, "/gpu legacy");

        Assert.True(legacy.Handled);
        Assert.False(legacy.IsError);
        Assert.Equal("gpu_legacy", legacy.Action);
        Assert.Contains("NOMAD GPU ENGINE — legacy GPU support (GPU-07)", legacy.Text);
        Assert.Contains("Цільові покоління GPU-07 (ТЗ §17):", legacy.Text);
        Assert.Contains("NVIDIA GeForce GT 710", legacy.Text);
        Assert.Contains("Вердикт:", legacy.Text);
        Assert.Contains("CPU-only", legacy.Text);

        var saved = app.ChatService.ExecuteCommand(null, "/gpu legacy report");
        Assert.Equal("gpu_legacy_report", saved.Action);
        Assert.False(saved.IsError);
        Assert.Contains("Звіт legacy-підтримки збережено: GPU/Reports/legacy-", saved.Text);
        Assert.Single(Directory.GetFiles(Path.Combine(ws.Root, "GPU", "Reports"), "legacy-*.json"));

        var bad = app.ChatService.ExecuteCommand(null, "/gpu legacy bad");
        Assert.Equal("gpu_legacy_usage", bad.Action);
        Assert.True(bad.IsError);
        Assert.Contains("/gpu legacy report", bad.Text);

        var en = app.ChatService.ExecuteCommand(null, "/gpu legacy", new ChatSettings { UiLanguage = "en", ResponseLanguage = "en" });
        Assert.Equal("gpu_legacy", en.Action);
        Assert.Contains("NOMAD GPU ENGINE — legacy GPU support (GPU-07)", en.Text);
        Assert.Contains("GPU-07 target generations (spec §17):", en.Text);

        // Журнал кореня: оцінка GPU-07; system_events: подія legacy.
        var logs = Directory.GetFiles(Path.Combine(ws.Root, "data", "logs"), "*.log").Select(ReadShared).ToList();
        Assert.Contains("[gpu] GPU-07: оцінка legacy-підтримки:", string.Join("\n", logs));
        using var cn = new SqliteConnection($"Data Source={app.Paths.DatabasePath}");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM system_events WHERE kind = 'gpu' AND source = 'legacy';";
        Assert.True(Convert.ToInt64(cmd.ExecuteScalar()) >= 1);
    }

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }
}
