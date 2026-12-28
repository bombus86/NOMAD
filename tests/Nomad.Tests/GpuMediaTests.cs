using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Gpu;
using Nomad.Chat.Tools;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;

namespace Nomad.Tests;

/// <summary>
/// GPU-09: Image &amp; Audio Computing. Перевіряються: каталог медіа-операцій (ТЗ §8.3, §8.4, §17 GPU-09),
/// відповідність запланованим можливостям ADVANCED-01E, чиста оцінка (вердикт NOT_IMPLEMENTED, без вигаданого
/// прискорення), розширення матриці сумісності (OCR/ASR/VIDEO_PROCESSING), інтеграція GpuModule
/// (звіт /gpu media, збереження JSON, журнал, system_events), тексти uk/ru/en і команда. Без обчислень на GPU.
/// </summary>
public sealed class GpuMediaTests
{
    // ==================== допоміжні підміни ====================

    private sealed class FakeLog : INomadLog
    {
        public readonly List<string> Lines = new();
        public void Debug(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Lines.Add($"[debug][{source}] {message}");
        public void Info(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Lines.Add($"[info][{source}] {message}");
        public void Warn(string source, string message, IReadOnlyDictionary<string, string>? context = null) => Lines.Add($"[warn][{source}] {message}");
        public void Error(string source, string message, IReadOnlyDictionary<string, string>? context = null, Exception? exception = null) => Lines.Add($"[error][{source}] {message}");
        public void LogError(Nomad.Core.Errors.NomadError error, Exception? exception = null) => Lines.Add("[error] " + error.Code);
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
            GeneratedAt = "2026-12-27T20:00:00.0000000+02:00",
            Platform = "Windows test",
            DetectionStatus = GpuDetectionStatuses.Detected,
            DetectionDetail = "Виявлено графічних адаптерів: 1.",
            Source = "fake-source",
            Devices = new[] { new GpuDeviceInfo { Index = 1, Name = "Test GPU", VendorId = "8086", DeviceId = "0412" } }
        };
    }

    private static readonly Func<DateTimeOffset> Clock = () => new DateTimeOffset(2026, 12, 27, 20, 30, 0, TimeSpan.FromHours(2));

    private static GpuApiDevice GpuDevice(string name = "Test GPU") => new()
    {
        Name = name, Vendor = "Test Vendor", DeviceType = GpuDeviceTypes.Integrated, ApiVersion = "OpenCL 1.2",
        DriverVersion = "1.0.0", MemoryBytes = 1708759450UL, Source = "fake:device"
    };

    private static GpuApiProbeOutcome CpuOutcome() => new()
    {
        Backend = GpuBackends.Cpu, LibraryName = "NOMAD CPU engine", LibraryStatus = GpuLibraryStatuses.Present,
        ApiStatus = GpuApiStatuses.NotApplicable
    };

    private static GpuApiProbeOutcome OpenClAvailable() => new()
    {
        Backend = GpuBackends.OpenCl, LibraryName = "OpenCL.dll", LibraryStatus = GpuLibraryStatuses.Present,
        LibraryVersion = "3.0.6.0", ApiStatus = GpuApiStatuses.Available, Detail = "API OpenCL відповів.",
        Devices = new[] { GpuDevice() }
    };

    private static GpuApiProbeOutcome VulkanNoDriver() => new()
    {
        Backend = GpuBackends.Vulkan, LibraryName = "vulkan-1.dll", LibraryStatus = GpuLibraryStatuses.Present,
        LibraryVersion = "1.3.300.0", ApiStatus = GpuApiStatuses.NoDriver, Detail = "ICD не зареєстровано."
    };

    private static GpuApiProbeOutcome CudaNoDriver() => new()
    {
        Backend = GpuBackends.Cuda, LibraryName = "nvcuda.dll", LibraryStatus = GpuLibraryStatuses.Absent,
        ApiStatus = GpuApiStatuses.NoDriver, Detail = "nvcuda.dll не знайдена."
    };

    private static GpuApiProbeOutcome SyclNoBackend() => new()
    {
        Backend = GpuBackends.Sycl, LibraryName = "SYCL runtime", LibraryStatus = GpuLibraryStatuses.Absent,
        ApiStatus = GpuApiStatuses.NoBackend, Detail = "Backend SYCL у NOMAD не реалізовано."
    };

    /// <summary>Набір перевірок, що відповідає реальному ПК сесії: OpenCL AVAILABLE, Vulkan/CUDA NO_DRIVER, SYCL NO_BACKEND.</summary>
    private static GpuBackendManager RealLikeManager() => new(new IGpuApiProbe[]
    {
        new FakeProbe(GpuBackends.Cpu, CpuOutcome),
        new FakeProbe(GpuBackends.OpenCl, OpenClAvailable),
        new FakeProbe(GpuBackends.Vulkan, VulkanNoDriver),
        new FakeProbe(GpuBackends.Cuda, CudaNoDriver),
        new FakeProbe(GpuBackends.Sycl, SyclNoBackend)
    });

    private static GpuBackendInfo Backend(string name, string status, string apiStatus, string reason = "", params GpuApiDevice[] devices) => new()
    {
        Backend = name, DisplayName = GpuBackendManager.DisplayName(name), SupportStatus = status, Reason = reason,
        Devices = devices, ApiStatus = apiStatus,
        LibraryName = name == GpuBackends.Cpu ? "NOMAD CPU engine" : "fake", LibraryStatus = GpuLibraryStatuses.Present
    };

    private static GpuBackendDiscoveryReport ReportWithRules(params GpuBackendInfo[] backends)
    {
        var entries = new List<GpuOperationSupport>();
        foreach (var b in backends)
        {
            foreach (var op in GpuOperations.All)
            {
                var (status, reason) = b.Backend == GpuBackends.Cpu
                    ? GpuSupportRules.CpuOperation(op)
                    : GpuSupportRules.GpuOperation(b, op);
                entries.Add(new GpuOperationSupport { Backend = b.Backend, Operation = op, Status = status, Reason = reason });
            }
        }
        return new GpuBackendDiscoveryReport
        {
            PreferredBackend = GpuBackends.Auto, SelectedBackend = GpuBackends.Cpu, Backends = backends,
            Matrix = new GpuCompatibilityMatrix { Entries = entries }
        };
    }

    private static GpuBackendDiscoveryReport RealLikeReport() => ReportWithRules(
        Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported, GpuApiStatuses.NotApplicable, "обов'язковий CPU backend."),
        Backend(GpuBackends.OpenCl, GpuSupportStatuses.Unsupported, GpuApiStatuses.Available, "API OpenCL доступний, виконання не реалізовано.", GpuDevice()),
        Backend(GpuBackends.Vulkan, GpuSupportStatuses.NoDriver, GpuApiStatuses.NoDriver, "ICD не зареєстровано."),
        Backend(GpuBackends.Cuda, GpuSupportStatuses.NoDriver, GpuApiStatuses.NoDriver, "nvcuda.dll не знайдена."),
        Backend(GpuBackends.Sycl, GpuSupportStatuses.NoBackend, GpuApiStatuses.NoBackend, "Backend SYCL не реалізовано."));

    private static GpuHardwareReport Hardware() => new()
    {
        GeneratedAt = "2026-12-27T20:00:00.0000000+02:00",
        Platform = "Windows test",
        DetectionStatus = GpuDetectionStatuses.Detected,
        DetectionDetail = "Виявлено графічних адаптерів: 1.",
        Devices = new[] { new GpuDeviceInfo { Index = 1, Name = "Intel(R) HD Graphics 4600", VendorId = "8086", DeviceId = "0412" } }
    };

    // ==================== каталог GPU-09 ====================

    [Fact]
    public void Catalog_CoversSpecSections_ImageAudioAndOtherMultimedia()
    {
        var all = GpuMediaCatalog.All;
        var subOps = all.Select(d => d.SubOperation).ToList();

        Assert.Equal(subOps.Count, subOps.Distinct(StringComparer.Ordinal).Count());
        Assert.All(all, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Title));
            Assert.False(string.IsNullOrWhiteSpace(d.SpecSection));
            Assert.False(string.IsNullOrWhiteSpace(d.NomadCapability));
            Assert.NotEmpty(d.CandidateEngines);
            Assert.False(string.IsNullOrWhiteSpace(d.CandidateGpuPath));
            Assert.Contains(d.Operation, GpuOperations.All);
        });

        // ТЗ §8.3 Image Processing
        foreach (var sub in new[] { "IMAGE_SCALING", "IMAGE_COLOR_CONVERSION", "IMAGE_FILTERING", "IMAGE_PIXEL_PROCESSING",
                     "OBJECT_DETECTION", "OCR", "IMAGE_PREPROCESSING" })
            Assert.Contains(sub, subOps);
        // ТЗ §8.4 Audio Processing
        foreach (var sub in new[] { "AUDIO_SIGNAL_PROCESSING", "AUDIO_SPECTRAL_TRANSFORMS", "ASR", "ASR_OTHER" })
            Assert.Contains(sub, subOps);
        // ТЗ §17 GPU-09: інші сумісні мультимедійні операції
        Assert.Contains("VIDEO_PROCESSING", subOps);

        var ocr = all.Single(d => d.SubOperation == "OCR");
        Assert.Equal(GpuOperations.Ocr, ocr.Operation);
        Assert.Equal("§8.3", ocr.SpecSection);
        var asr = all.Single(d => d.SubOperation == "ASR");
        Assert.Equal(GpuOperations.Asr, asr.Operation);
        Assert.Equal("§8.4", asr.SpecSection);
        Assert.Equal(GpuOperations.VideoProcessing, all.Single(d => d.SubOperation == "VIDEO_PROCESSING").Operation);

        var types = GpuMediaCatalog.OperationTypes;
        Assert.Contains(GpuOperations.ImageProcessing, types);
        Assert.Contains(GpuOperations.AudioProcessing, types);
        Assert.Contains(GpuOperations.Ocr, types);
        Assert.Contains(GpuOperations.Asr, types);
        Assert.Contains(GpuOperations.VideoProcessing, types);
    }

    [Fact]
    public void Catalog_Capabilities_AreKnownAndPlannedInAdvanced01E()
    {
        Assert.All(GpuMediaCatalog.All, d =>
        {
            Assert.True(ToolCapabilityCatalog.IsKnown(d.NomadCapability), $"невідома можливість: {d.NomadCapability}");
            var def = ToolCapabilityCatalog.Get(d.NomadCapability);
            Assert.NotNull(def);
            Assert.True(def!.Planned, $"можливість {d.NomadCapability} не має бути реалізованою (ADVANCED-01E — PLANNED)");
        });
    }

    [Fact]
    public void Catalog_CandidateEngines_AreDocumentedOnly_NotIntegrated()
    {
        Assert.All(GpuMediaCatalog.All, d =>
            Assert.All(d.CandidateEngines, e =>
            {
                Assert.Contains("не інтегровано", e);
                Assert.Contains("не перевірялося", e);
            }));
        Assert.Contains("документально", GpuMediaCatalog.CandidateNote);
    }

    // ==================== оцінка GPU-09 ====================

    [Fact]
    public void Assessor_AllOperations_AreNotImplemented_WithoutGpuAcceleration()
    {
        var report = GpuMediaAssessor.Assess(Hardware(), RealLikeReport(), new[] { "VULKAN" }, Clock);

        Assert.False(report.GpuAccelerationAvailable);
        Assert.True(report.BackendsChecked);
        Assert.Equal(GpuMediaCatalog.All.Count, report.Operations.Count);
        Assert.Equal("VULKAN", string.Join(",", report.RuntimeBackends));
        Assert.Contains("медіа-рушії не підключено", report.MediaModulesSummary);
        Assert.Contains("PLANNED", report.CapabilitiesSummary);
        Assert.Contains("не реалізовано", report.GpuAccelerationSummary);
        Assert.All(report.Operations, op =>
        {
            Assert.Equal(GpuMediaVerdicts.NotImplemented, op.Verdict);
            Assert.Equal(GpuMediaCodes.NoMediaModule, op.VerdictCode);
            Assert.False(op.GpuAccelerationAvailable);
            Assert.Equal(GpuMediaStatuses.NotImplemented, op.CpuStatus);
            Assert.Equal(GpuMediaStatuses.NotImplemented, op.GpuStatus);
            Assert.Equal(GpuMediaStatuses.Planned, op.NomadCapabilityStatus);
            Assert.Equal(GpuModes.Cpu, op.PlannedMode);
            Assert.Equal(GpuBackends.Cpu, op.PlannedBackend);
            Assert.Equal(0, op.GpuLayers);
            Assert.Equal(GpuSupportStatuses.Unsupported, op.MatrixCpuStatus);
            Assert.Contains("не реалізовано", op.CpuPath);
            Assert.Contains("не реалізовано", op.GpuPath);
            Assert.Contains("не зареєстровано", op.GpuPath);
            Assert.Contains("ADVANCED-01E", op.VerdictReason);
            Assert.Contains("не зареєстровано", op.VerdictReason);
        });
        Assert.Equal(GpuMediaCatalog.All.Count, report.Operations.Select(o => o.SubOperation).Distinct().Count());
        Assert.Contains("медіа-рушії не підключено", report.Summary);
        Assert.Contains("реалізовано на GPU: 0", report.Summary);
        Assert.Contains("GPU-09: медіа-обчислення", report.Notes[0]);
        Assert.Contains(report.Notes, n => n.Contains("§8.5"));
        Assert.Contains(report.Notes, n => n.Contains("§19"));
        Assert.Contains(report.Notes, n => n.Contains("не виконує обчислень"));
        Assert.Contains(report.Notes, n => n.Contains("CPU-only"));
    }

    [Fact]
    public void Assessor_BackendsNotChecked_ReportsUnverifiedMatrix_ButStillNotImplemented()
    {
        var report = GpuMediaAssessor.Assess(null, null, null, Clock);

        Assert.False(report.BackendsChecked);
        Assert.Equal("", report.BackendSummary);
        Assert.Empty(report.RuntimeBackends);
        Assert.All(report.Operations, op =>
        {
            Assert.Equal(GpuSupportStatuses.Unknown, op.MatrixCpuStatus);
            Assert.Empty(op.BackendSupport);
            Assert.Equal(GpuMediaVerdicts.NotImplemented, op.Verdict);
            Assert.False(op.GpuAccelerationAvailable);
        });
        Assert.Contains("перевірка backend не виконувалася", report.Summary);
        Assert.Contains("немає", report.Summary);
    }

    [Fact]
    public void Assessor_BackendSupport_ReflectsApiAndMatrix_NoMediaBackendSupported()
    {
        var report = GpuMediaAssessor.Assess(Hardware(), RealLikeReport(), Array.Empty<string>(), Clock);

        Assert.All(report.Operations, op =>
        {
            Assert.Equal(4, op.BackendSupport.Count);
            var cl = op.BackendSupport.Single(b => b.Backend == GpuBackends.OpenCl);
            Assert.Equal(GpuApiStatuses.Available, cl.ApiStatus);
            Assert.Equal(GpuSupportStatuses.Unsupported, cl.SupportStatus);
            Assert.Equal(GpuSupportStatuses.Unsupported, cl.MatrixStatus);
            var vk = op.BackendSupport.Single(b => b.Backend == GpuBackends.Vulkan);
            Assert.Equal(GpuApiStatuses.NoDriver, vk.ApiStatus);
            Assert.Equal(GpuSupportStatuses.NoDriver, vk.MatrixStatus);
            var cuda = op.BackendSupport.Single(b => b.Backend == GpuBackends.Cuda);
            Assert.Equal(GpuSupportStatuses.NoDriver, cuda.MatrixStatus);
            var sycl = op.BackendSupport.Single(b => b.Backend == GpuBackends.Sycl);
            Assert.Equal(GpuSupportStatuses.NoBackend, sycl.MatrixStatus);
            Assert.DoesNotContain(op.BackendSupport, b => b.MatrixStatus is GpuSupportStatuses.Supported or GpuSupportStatuses.Partial);
        });
        Assert.Contains("немає", report.Summary);
    }

    [Fact]
    public void Assessor_EvenWithSupportedBackend_DoesNotClaimGpuAcceleration()
    {
        var report = ReportWithRules(
            Backend(GpuBackends.Cpu, GpuSupportStatuses.Supported, GpuApiStatuses.NotApplicable, "CPU."),
            Backend(GpuBackends.Vulkan, GpuSupportStatuses.Supported, GpuApiStatuses.Available, "гіпотетично підтримується.", GpuDevice()));

        var result = GpuMediaAssessor.Assess(Hardware(), report, new[] { "VULKAN" }, Clock);

        Assert.False(result.GpuAccelerationAvailable);
        Assert.All(result.Operations, op =>
        {
            Assert.Equal(GpuMediaVerdicts.NotImplemented, op.Verdict);
            Assert.False(op.GpuAccelerationAvailable);
            Assert.Equal(GpuMediaCodes.NoMediaModule, op.VerdictCode);
        });
        Assert.Contains("реалізовано на GPU: 0", result.Summary);
    }

    [Fact]
    public void Assessor_IsDeterministic_AndUsesClock()
    {
        var a = GpuMediaAssessor.Assess(Hardware(), RealLikeReport(), new[] { "VULKAN" }, Clock);
        var b = GpuMediaAssessor.Assess(Hardware(), RealLikeReport(), new[] { "VULKAN" }, Clock);

        Assert.Equal("2026-12-27T20:30:00.0000000+02:00", a.GeneratedAt);
        Assert.Equal(a.GeneratedAt, b.GeneratedAt);
        Assert.Equal(a.Summary, b.Summary);
        Assert.Equal(a.Operations.Count, b.Operations.Count);
        Assert.Equal(a.Operations.Select(o => o.SubOperation), b.Operations.Select(o => o.SubOperation));
    }

    // ==================== матриця сумісності та правила CPU ====================

    [Fact]
    public void Operations_Parse_RecognizesOcrAsrVideo()
    {
        Assert.Equal(GpuOperations.Ocr, GpuOperations.Parse("ocr"));
        Assert.Equal(GpuOperations.Ocr, GpuOperations.Parse(" OCR "));
        Assert.Equal(GpuOperations.Asr, GpuOperations.Parse("asr"));
        Assert.Equal(GpuOperations.Asr, GpuOperations.Parse("speech"));
        Assert.Equal(GpuOperations.VideoProcessing, GpuOperations.Parse("video"));
        Assert.Equal(GpuOperations.VideoProcessing, GpuOperations.Parse("video-processing"));
        Assert.Contains(GpuOperations.Ocr, GpuOperations.All);
        Assert.Contains(GpuOperations.Asr, GpuOperations.All);
        Assert.Contains(GpuOperations.VideoProcessing, GpuOperations.All);
    }

    [Fact]
    public void Rules_CpuMediaOperations_AreUnsupported_WithHonestReason()
    {
        foreach (var op in new[] { GpuOperations.ImageProcessing, GpuOperations.AudioProcessing, GpuOperations.Ocr, GpuOperations.Asr, GpuOperations.VideoProcessing })
        {
            var (status, reason) = GpuSupportRules.CpuOperation(op);
            Assert.Equal(GpuSupportStatuses.Unsupported, status);
            Assert.Contains("медіа-обчислення", reason);
            Assert.Contains("не реалізовано", reason);
            Assert.Contains("медіа-рушії не підключено", reason);
        }
        var math = GpuSupportRules.CpuOperation(GpuOperations.Math);
        Assert.Equal(GpuSupportStatuses.Unsupported, math.Status);
        Assert.Contains("поза обсягом", math.Reason);
        Assert.DoesNotContain("GPU-08/GPU-09", math.Reason);
    }

    [Fact]
    public void Matrix_IncludesOcrAsrVideo_OnAllBackends_WithPerOperationStatus()
    {
        var manager = RealLikeManager();
        var report = manager.GetReport(refresh: false, GpuBackends.Auto, "DETECTED: 1 — Intel(R) HD Graphics 4600", "Windows test");

        Assert.Equal(5 * GpuOperations.All.Length, report.Matrix.Entries.Count);
        foreach (var op in new[] { GpuOperations.ImageProcessing, GpuOperations.AudioProcessing, GpuOperations.Ocr, GpuOperations.Asr, GpuOperations.VideoProcessing })
        {
            var cpu = Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.Cpu && e.Operation == op);
            Assert.Equal(GpuSupportStatuses.Unsupported, cpu.Status);
            Assert.Contains("медіа-рушії не підключено", cpu.Reason);
            var cl = Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.OpenCl && e.Operation == op);
            Assert.Equal(GpuSupportStatuses.Unsupported, cl.Status);
            var vk = Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.Vulkan && e.Operation == op);
            Assert.Equal(GpuSupportStatuses.NoDriver, vk.Status);
            var sycl = Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.Sycl && e.Operation == op);
            Assert.Equal(GpuSupportStatuses.NoBackend, sycl.Status);
        }
        // Реальні CPU-операції не змінилися.
        foreach (var op in new[] { GpuOperations.LlmInference, GpuOperations.Embeddings, GpuOperations.VectorSearch })
            Assert.Equal(GpuSupportStatuses.Supported, Assert.Single(report.Matrix.Entries, e => e.Backend == GpuBackends.Cpu && e.Operation == op).Status);
    }

    // ==================== інтеграція GpuModule ====================

    [Fact]
    public void Module_GetMediaReport_LogsAssessment_AndStatusShowsMediaSummary()
    {
        var config = new NomadConfig();
        config.GpuEngine.Enabled = true;
        config.GpuEngine.Mode = GpuModes.Gpu;
        var log = new FakeLog();
        var module = new GpuModule(config, log, detector: new FakeDetector(), backends: RealLikeManager(), clock: Clock);

        var before = module.GetStatus();
        Assert.Contains("перевірка backend ще не виконувалася", before.MediaSummary);
        Assert.Contains("GPU-обробники не зареєстровано", before.MediaSummary);

        var report = module.GetMediaReport();

        Assert.False(report.GpuAccelerationAvailable);
        Assert.Equal(GpuMediaCatalog.All.Count, report.Operations.Count);
        Assert.All(report.Operations, o => Assert.Equal(GpuMediaVerdicts.NotImplemented, o.Verdict));
        Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] GPU-09: оцінка Image & Audio Computing: медіа-рушії не підключено;"));

        var status = module.GetStatus();
        Assert.Contains("Image & Audio Computing (GPU-09)", status.MediaSummary);
        Assert.Contains("медіа-рушії не підключено", status.MediaSummary);
        Assert.Contains("GPU-прискорення зображень/OCR/аудіо/ASR/відео не реалізовано", status.MediaSummary);
        Assert.Contains($"{GpuMediaCatalog.All.Count} операцій NOT_IMPLEMENTED", status.MediaSummary);
        Assert.Contains("CPU-only без медіа-операцій", status.MediaSummary);

        var text = GpuTexts.Status(status, ChatLanguages.Ukrainian);
        Assert.Contains("GPU-01–10", text);
        Assert.Contains("Image & Audio Computing (GPU-09)", text);
        Assert.Contains("Knowledge & Vector Computing", text);
    }

    [Fact]
    public void Module_SaveMediaReport_SavesJsonReport()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu09-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Фікстура GPU-runtime llama.cpp (Vulkan) у тестовому корені: лише наявність файлів, без запуску.
            var exe = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
            var gpuDir = Path.Combine(root, "engines", "llama.cpp", "test-vulkan");
            Directory.CreateDirectory(gpuDir);
            File.WriteAllText(Path.Combine(gpuDir, exe), "gpu");
            File.WriteAllText(Path.Combine(gpuDir, "ggml-vulkan.dll"), "lib");

            var config = new NomadConfig();
            config.GpuEngine.Enabled = true;
            config.GpuEngine.Mode = GpuModes.Gpu;
            var log = new FakeLog();
            var module = new GpuModule(config, log, root: root, detector: new FakeDetector(), backends: RealLikeManager(), clock: Clock);

            var saved = module.SaveMediaReport();

            Assert.Equal("GPU/Reports/media-20261227-183000-000.json", saved);
            var path = Path.Combine(root, "GPU", "Reports", "media-20261227-183000-000.json");
            Assert.True(File.Exists(path));
            Assert.Contains(log.Lines, l => l.StartsWith("[info][gpu] Звіт Image & Audio Computing збережено: GPU/Reports/media-"));
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.False(doc.RootElement.GetProperty("GpuAccelerationAvailable").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("BackendsChecked").GetBoolean());
            Assert.Equal(GpuMediaCatalog.All.Count, doc.RootElement.GetProperty("Operations").GetArrayLength());
            var first = doc.RootElement.GetProperty("Operations")[0];
            Assert.Equal(GpuMediaVerdicts.NotImplemented, first.GetProperty("Verdict").GetString());
            Assert.Equal(GpuMediaCodes.NoMediaModule, first.GetProperty("VerdictCode").GetString());
            Assert.False(first.GetProperty("GpuAccelerationAvailable").GetBoolean());
            Assert.Equal(GpuMediaStatuses.Planned, first.GetProperty("NomadCapabilityStatus").GetString());
            Assert.Contains("медіа-рушії не підключено", doc.RootElement.GetProperty("Summary").GetString());
            Assert.Equal("VULKAN", string.Join(",", doc.RootElement.GetProperty("RuntimeBackends").EnumerateArray().Select(e => e.GetString())));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ==================== тексти ====================

    [Fact]
    public void Texts_Media_ContainsAllSections_InAllLanguages()
    {
        var report = GpuMediaAssessor.Assess(Hardware(), RealLikeReport(), new[] { "VULKAN" }, Clock);

        foreach (var lang in new[] { ChatLanguages.Ukrainian, ChatLanguages.Russian, ChatLanguages.English })
        {
            var text = GpuTexts.Media(report, lang);
            Assert.Contains("NOMAD GPU ENGINE — Image & Audio Computing (GPU-09)", text);
            Assert.Contains("OCR", text);
            Assert.Contains("ASR", text);
            Assert.Contains("VIDEO_PROCESSING", text);
            Assert.Contains("NOT_IMPLEMENTED", text);
            Assert.Contains("NO_MEDIA_MODULE", text);
            Assert.Contains("ADVANCED-01E", text);
            Assert.Contains("PLANNED", text);
            Assert.Contains("CPU", text);
            Assert.Contains("llama.cpp", text);
            Assert.Contains("Candidate", text.Replace("Кандидатні", "Candidate").Replace("Кандидатные", "Candidate"));
            if (lang == ChatLanguages.English)
                Assert.Contains("not integrated", text);
            else
                Assert.Contains("не інтегровано", text.Replace("не интегрировано", "не інтегровано"));

            var help = GpuTexts.Help(lang);
            Assert.Contains("/gpu media", help);
            Assert.Contains("GPU-01–10", help);
            Assert.Contains("GPU-09", help);

            Assert.Contains("media", GpuTexts.MediaUsage("bad", lang));
            Assert.Contains("GPU/Reports/media-x.json", GpuTexts.MediaReportSaved("GPU/Reports/media-x.json", lang));
        }
    }

    [Fact]
    public void Texts_StatusAndBackendsAndMode_MentionGpu09_AllLanguages()
    {
        var config = new NomadConfig();
        config.GpuEngine.Enabled = true;
        var module = new GpuModule(config, new FakeLog(), detector: new FakeDetector(), backends: RealLikeManager(), clock: Clock);
        var status = module.GetStatus();
        var backends = module.GetBackends();

        foreach (var lang in new[] { ChatLanguages.Ukrainian, ChatLanguages.Russian, ChatLanguages.English })
        {
            Assert.Contains("GPU-01–10", GpuTexts.Status(status, lang));
            Assert.Contains("Image & Audio Computing", GpuTexts.Status(status, lang));
            Assert.Contains("GPU-01–GPU-10", GpuTexts.Backends(backends, config.GpuEngine, lang));
            Assert.Contains("/gpu media", GpuTexts.Backends(backends, config.GpuEngine, lang));
            Assert.Contains("/gpu media", GpuTexts.Mode(status, lang));
            Assert.Contains("Image & Audio Computing", GpuTexts.Info(module.GetReport(), config.GpuEngine, lang, status));
            Assert.Contains("GPU-01–GPU-10", GpuTexts.Info(module.GetReport(), config.GpuEngine, lang, status));
            Assert.DoesNotContain("GPU-01–08", GpuTexts.Status(status, lang));
        }
    }

    // ==================== команда /gpu media ====================

    [Fact]
    public void Command_GpuMedia_ReturnsReport_AndSavesJson()
    {
        using var ws = new TestWorkspace("gpu-media-cmd");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);

        var media = app.ChatService.ExecuteCommand(null, "/gpu media");

        Assert.True(media.Handled);
        Assert.False(media.IsError);
        Assert.Equal("gpu_media", media.Action);
        Assert.Contains("NOMAD GPU ENGINE — Image & Audio Computing (GPU-09)", media.Text);
        Assert.Contains("IMAGE_SCALING", media.Text);
        Assert.Contains("OCR", media.Text);
        Assert.Contains("ASR", media.Text);
        Assert.Contains("VIDEO_PROCESSING", media.Text);
        Assert.Contains("NOT_IMPLEMENTED", media.Text);
        Assert.Contains("NO_MEDIA_MODULE", media.Text);
        Assert.Contains("медіа-рушії не підключено", media.Text);

        var saved = app.ChatService.ExecuteCommand(null, "/gpu media report");
        Assert.Equal("gpu_media_report", saved.Action);
        Assert.False(saved.IsError);
        Assert.Contains("Звіт Image & Audio Computing збережено: GPU/Reports/media-", saved.Text);
        Assert.Single(Directory.GetFiles(Path.Combine(ws.Root, "GPU", "Reports"), "media-*.json"));

        var bad = app.ChatService.ExecuteCommand(null, "/gpu media bad");
        Assert.Equal("gpu_media_usage", bad.Action);
        Assert.True(bad.IsError);
        Assert.Contains("/gpu media report", bad.Text);

        var en = app.ChatService.ExecuteCommand(null, "/gpu media", new ChatSettings { UiLanguage = "en", ResponseLanguage = "en" });
        Assert.Equal("gpu_media", en.Action);
        Assert.Contains("NOMAD GPU ENGINE — Image & Audio Computing (GPU-09)", en.Text);
        Assert.Contains("Candidate engines (documented, not integrated):", en.Text);

        var status = app.ChatService.ExecuteCommand(null, "/gpu status");
        Assert.Equal("gpu_status", status.Action);
        Assert.Contains("GPU-01–10", status.Text);
        Assert.Contains("Image & Audio Computing (GPU-09)", status.Text);

        var logs = Directory.GetFiles(Path.Combine(ws.Root, "data", "logs"), "*.log").Select(ReadShared).ToList();
        Assert.Contains("[gpu] GPU-09: оцінка Image & Audio Computing:", string.Join("\n", logs));
        using var cn = new SqliteConnection($"Data Source={app.Paths.DatabasePath}");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM system_events WHERE kind = 'gpu' AND source = 'media';";
        Assert.True(Convert.ToInt64(cmd.ExecuteScalar()) >= 1);
    }

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }
}
