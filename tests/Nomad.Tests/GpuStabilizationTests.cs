using Nomad.Chat;
using Nomad.Chat.Gpu;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;

namespace Nomad.Tests;

/// <summary>
/// GPU-10: GPU ENGINE Stabilization. Перевіряються: відсутність дублювання «(не реалізовано)» у /gpu media
/// (BL-105), тексти GPU-01–10, ізоляція помилок файлової системи під час збереження звітів, стійкість до
/// помилок перевірки backend і незмінність конфігурації власника (CPU-only/disabled за замовчуванням).
/// </summary>
public sealed class GpuStabilizationTests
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

    private sealed class FixedDetector : IGpuDetector
    {
        public GpuHardwareReport Detect() => new()
        {
            GeneratedAt = "2026-12-28T10:00:00.0000000+02:00",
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

    private static readonly Func<DateTimeOffset> Clock = () => new DateTimeOffset(2026, 12, 28, 10, 30, 0, TimeSpan.FromHours(2));

    private static GpuBackendManager CpuOnlyManager() => new(new IGpuApiProbe[]
    {
        new FakeProbe(GpuBackends.Cpu, () => new GpuApiProbeOutcome
        {
            Backend = GpuBackends.Cpu, LibraryName = "NOMAD CPU engine",
            LibraryStatus = GpuLibraryStatuses.Present, ApiStatus = GpuApiStatuses.NotApplicable
        })
    });

    // ==================== BL-105: /gpu media ====================

    [Fact]
    public void MediaText_DoesNotDuplicateNotImplementedSuffix_AllLanguages()
    {
        var config = new NomadConfig();
        config.GpuEngine.Enabled = true;
        var module = new GpuModule(config, new FakeLog(), detector: new FixedDetector(), backends: CpuOnlyManager(), clock: Clock);
        var report = module.GetMediaReport();

        foreach (var lang in new[] { ChatLanguages.Ukrainian, ChatLanguages.Russian, ChatLanguages.English })
        {
            var text = GpuTexts.Media(report, lang);
            foreach (var op in report.Operations)
                Assert.Contains(op.CandidateGpuPath.TrimEnd(), text);
            Assert.DoesNotContain("не реалізовано (не реалізовано)", text);
            Assert.DoesNotContain("не реалізовано (не реализовано)", text);
            Assert.DoesNotContain("не реалізовано (not implemented)", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ==================== GPU-01–10: тексти ====================

    [Fact]
    public void Texts_MentionGpu10_AllLanguages()
    {
        var config = new NomadConfig();
        config.GpuEngine.Enabled = true;
        var module = new GpuModule(config, new FakeLog(), detector: new FixedDetector(), backends: CpuOnlyManager(), clock: Clock);
        var status = module.GetStatus();
        var backends = module.GetBackends();

        foreach (var lang in new[] { ChatLanguages.Ukrainian, ChatLanguages.Russian, ChatLanguages.English })
        {
            Assert.Contains("GPU-01–10", GpuTexts.Status(status, lang));
            Assert.Contains("GPU-01–10", GpuTexts.Help(lang));
            Assert.Contains("GPU-10", GpuTexts.Help(lang));
            Assert.Contains("GPU-01–GPU-10", GpuTexts.Backends(backends, config.GpuEngine, lang));
            Assert.Contains("GPU-10", GpuTexts.Mode(status, lang));
            Assert.DoesNotContain("GPU-01–09", GpuTexts.Mode(status, lang));
            Assert.Contains("GPU-01–GPU-10", GpuTexts.Info(module.GetReport(), config.GpuEngine, lang, status));
            Assert.DoesNotContain("GPU-01–09", GpuTexts.Status(status, lang));
            Assert.DoesNotContain("GPU-01–GPU-09", GpuTexts.Backends(backends, config.GpuEngine, lang));
        }
    }

    // ==================== контроль помилок ====================

    [Fact]
    public void SaveReports_FilesystemError_ReturnsNull_DoesNotThrow_AndLogsWarning()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu10-tests", "blocked-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            // Файл із іменем "GPU" блокує створення каталогу <root>/GPU/Reports.
            File.WriteAllText(Path.Combine(root, "GPU"), "blocker");
            var log = new FakeLog();
            var module = new GpuModule(new NomadConfig(), log, root: root, detector: new FixedDetector(),
                backends: CpuOnlyManager(), clock: Clock);

            Assert.Null(module.SaveReport());
            Assert.Null(module.SaveLegacyReport());
            Assert.Null(module.SaveKnowledgeReport());
            Assert.Null(module.SaveMediaReport());
            Assert.Contains(log.Lines, l => l.StartsWith("[warn][gpu]") && l.Contains("Не вдалося зберегти звіт"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Backends_ProbeThrows_IsIsolated_SelectedCpu()
    {
        var log = new FakeLog();
        var manager = new GpuBackendManager(new IGpuApiProbe[]
        {
            new FakeProbe(GpuBackends.Cpu, () => new GpuApiProbeOutcome
            {
                Backend = GpuBackends.Cpu, LibraryName = "NOMAD CPU engine",
                LibraryStatus = GpuLibraryStatuses.Present, ApiStatus = GpuApiStatuses.NotApplicable
            }),
            new FakeProbe(GpuBackends.Vulkan, () => throw new InvalidOperationException("probe boom"))
        });
        var module = new GpuModule(new NomadConfig(), log, detector: new FixedDetector(), backends: manager, clock: Clock);

        var report = module.GetBackends();

        Assert.Equal(GpuBackends.Cpu, report.SelectedBackend);
        var vulkan = Assert.Single(report.Backends, b => b.Backend == GpuBackends.Vulkan);
        Assert.Equal(GpuApiStatuses.Failed, vulkan.ApiStatus);
        Assert.Equal(GpuModes.Cpu, module.GetStatus().EffectiveMode);
    }

    // ==================== CPU-only та незмінність конфігурації ====================

    [Fact]
    public void StatusAndMedia_DisabledByDefault_DoNotModifyLocalConfig()
    {
        var root = Path.Combine(Path.GetTempPath(), "nomad-gpu10-tests", "cfg-" + Guid.NewGuid().ToString("N")[..8]);
        var configDir = Path.Combine(root, "config");
        Directory.CreateDirectory(configDir);
        var local = Path.Combine(configDir, "nomad.local.json");
        const string original = "{\n  \"version\": 1,\n  \"gpuEngine\": {\n    \"enabled\": false,\n    \"mode\": \"CPU\"\n  }\n}\n";
        File.WriteAllText(local, original);
        try
        {
            var config = new NomadConfig(); // типово gpuEngine.enabled=false, mode=CPU
            var module = new GpuModule(config, new FakeLog(), root: root, detector: new FixedDetector(),
                backends: CpuOnlyManager(), clock: Clock);

            var status = module.GetStatus();
            _ = module.GetMediaReport();
            _ = module.GetKnowledgeReport();
            _ = module.GetLegacyReport();

            Assert.False(status.Enabled);
            Assert.Equal(GpuModes.Cpu, status.EffectiveMode);
            Assert.False(status.AccelerationImplemented);
            Assert.Equal(original, File.ReadAllText(local));
            Assert.DoesNotContain(Directory.GetFiles(root, "*", SearchOption.AllDirectories),
                f => f.EndsWith("nomad.local.json", StringComparison.OrdinalIgnoreCase) && f != local);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
