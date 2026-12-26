using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Nomad.Chat.Gpu;

/// <summary>
/// Локальна таблиця відомих PCI ID (вендор:пристрій → архітектура/сімейство).
/// Містить лише перевірені/документовані цільові пристрої з ТЗ (розділ 3); усе інше — UNKNOWN.
/// Характеристики обладнання ніколи не вигадуються (ТЗ §5.2).
/// </summary>
public static class GpuKnownDevices
{
    private static readonly Dictionary<(int Vendor, int Device), string> Architectures = new()
    {
        [(0x8086, 0x0102)] = "Intel Sandy Bridge (Gen 6) — HD 2000",
        [(0x8086, 0x0126)] = "Intel Sandy Bridge (Gen 6) — HD 3000",
        [(0x8086, 0x0152)] = "Intel Ivy Bridge (Gen 7) — HD 2500",
        [(0x8086, 0x0166)] = "Intel Ivy Bridge (Gen 7) — HD 4000",
        [(0x8086, 0x0412)] = "Intel Haswell (Gen 7.5) — HD 4600",
        [(0x8086, 0x0416)] = "Intel Haswell (Gen 7.5) — HD 4400",
        [(0x8086, 0x1912)] = "Intel Skylake (Gen 9) — HD 530",
        [(0x8086, 0x1916)] = "Intel Skylake (Gen 9) — HD 520",
        [(0x8086, 0x5912)] = "Intel Kaby Lake (Gen 9.5) — HD 630",
        [(0x8086, 0x5916)] = "Intel Kaby Lake (Gen 9.5) — HD 620",
        [(0x8086, 0x3E92)] = "Intel Coffee Lake (Gen 9.5) — UHD 630",
        [(0x10DE, 0x1380)] = "NVIDIA Maxwell (GM107) — GeForce GTX 750 Ti",
        [(0x10DE, 0x1381)] = "NVIDIA Maxwell (GM107) — GeForce GTX 750",
        [(0x10DE, 0x128B)] = "NVIDIA Kepler (GK208) — GeForce GT 710",
        [(0x10DE, 0x1D01)] = "NVIDIA Pascal (GP108) — GeForce GT 1030",
    };

    private static readonly Dictionary<int, string> Vendors = new()
    {
        [0x8086] = "Intel Corporation",
        [0x10DE] = "NVIDIA Corporation",
        [0x1002] = "Advanced Micro Devices, Inc.",
        [0x1022] = "Advanced Micro Devices, Inc.",
        [0x5143] = "Qualcomm",
        [0x13B5] = "ARM",
        [0x1414] = "Microsoft Corporation",
        [0x1AF4] = "Red Hat (virtio)",
        [0x1234] = "QEMU (standard VGA)",
        [0x15AD] = "VMware",
        [0x80EE] = "Oracle (VirtualBox)",
    };

    public static bool TryGetArchitecture(int vendorId, int deviceId, out string architecture) =>
        Architectures.TryGetValue((vendorId, deviceId), out architecture!);

    public static bool TryGetVendorName(int vendorId, out string vendor) =>
        Vendors.TryGetValue(vendorId, out vendor!);

    public static int KnownArchitectureCount => Architectures.Count;
}

/// <summary>
/// Читання списку графічних адаптерів із реєстру Windows (лише читання, без прав адміністратора
/// і без звернень до драйверів/API обчислень). Ключ класу дисплейних адаптерів містить по підключу
/// на пристрій (0000, 0001, …): DriverDesc, ProviderName, DriverVersion, MatchingDeviceId,
/// HardwareInformation.qwMemorySize / HardwareInformation.MemorySize.
/// </summary>
public sealed class WindowsRegistryGpuSource : IGpuHardwareSource
{
    private const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public string SourceName => "windows-registry:display-adapters";

    public IReadOnlyList<GpuRawAdapter> ReadAdapters()
    {
        var list = new List<GpuRawAdapter>();
        if (!OperatingSystem.IsWindows()) return list;
        try
        {
            using var baseKey = OpenBaseKey();
            if (baseKey is null) return list;
            using var classKey = baseKey.OpenSubKey(DisplayClassKey, writable: false);
            if (classKey is null) return list;
            foreach (var subName in classKey.GetSubKeyNames())
            {
                if (subName.Length != 4 || !subName.All(char.IsDigit)) continue;
                try
                {
                    using var key = classKey.OpenSubKey(subName, writable: false);
                    if (key is null) continue;
                    var name = Clean(key.GetValue("DriverDesc") as string);
                    var pnp = Clean(key.GetValue("MatchingDeviceId") as string);
                    if (name is null && pnp is null) continue;
                    var (memory, memorySource) = ReadMemory(key);
                    list.Add(new GpuRawAdapter
                    {
                        Name = name,
                        VendorName = Clean(key.GetValue("ProviderName") as string),
                        DriverVersion = Clean(key.GetValue("DriverVersion") as string),
                        DriverDate = Clean(key.GetValue("DriverDate") as string),
                        PnpId = pnp,
                        ReportedMemoryBytes = memory,
                        MemorySource = memorySource,
                        SourceKey = "HKLM\\" + DisplayClassKey + "\\" + subName
                    });
                }
                catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or InvalidCastException)
                {
                    // Один пошкоджений запис не має зривати виявлення решти адаптерів.
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            // Немає доступу до реєстру — повертаємо те, що встигли прочитати (можливо, порожній список).
        }
        return list;
    }

    [SupportedOSPlatform("windows")]
    private static RegistryKey? OpenBaseKey()
    {
        try { return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64); }
        catch (PlatformNotSupportedException) { return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default); }
        catch (Exception ex) when (ex is ArgumentException or IOException or SecurityException or UnauthorizedAccessException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static (ulong? Bytes, string? Source) ReadMemory(RegistryKey key)
    {
        try
        {
            var qw = key.GetValue("HardwareInformation.qwMemorySize");
            if (qw is long l && l > 0) return ((ulong)l, "HardwareInformation.qwMemorySize");
            if (qw is int i && i > 0) return ((ulong)(uint)i, "HardwareInformation.qwMemorySize");
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException or InvalidCastException) { }

        try
        {
            var raw = key.GetValue("HardwareInformation.MemorySize");
            if (raw is int i32 && i32 > 0) return ((ulong)(uint)i32, "HardwareInformation.MemorySize");
            if (raw is long l64 && l64 > 0) return ((ulong)l64, "HardwareInformation.MemorySize");
            if (raw is byte[] bytes && bytes.Length == 4)
            {
                var value = BitConverter.ToUInt32(bytes, 0);
                if (value > 0) return (value, "HardwareInformation.MemorySize");
            }
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException or InvalidCastException) { }

        return (null, null);
    }

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}

/// <summary>
/// Виявлення GPU (GPU-01): нормалізує сирі дані ОС у звіт про обладнання.
/// Лише читання фактів: жодних викликів драйверів, OpenCL/Vulkan/CUDA, без запуску LLM і без обчислень на GPU.
/// Невідомі значення позначаються UNKNOWN; часткова відсутність даних не є помилкою.
/// </summary>
public sealed class GpuDetector : IGpuDetector
{
    private static readonly Regex PciRegex = new(@"ven_([0-9a-f]{4}).*?dev_([0-9a-f]{4})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly IGpuHardwareSource _source;
    private readonly Func<string, bool> _fileExists;
    private readonly bool _isWindows;
    private readonly Func<DateTimeOffset> _clock;

    public GpuDetector(IGpuHardwareSource? source = null, Func<string, bool>? fileExists = null,
        bool? isWindows = null, Func<DateTimeOffset>? clock = null)
    {
        _source = source ?? new WindowsRegistryGpuSource();
        _isWindows = isWindows ?? OperatingSystem.IsWindows();
        _fileExists = fileExists ?? DefaultFileExists;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    private static bool DefaultFileExists(string fileName)
    {
        try
        {
            var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrEmpty(systemRoot)) systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? "";
            if (systemRoot.Length == 0) return false;
            return File.Exists(Path.Combine(systemRoot, "System32", fileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public GpuHardwareReport Detect()
    {
        var watch = Stopwatch.StartNew();
        var generatedAt = _clock().ToString("O");
        var platform = DescribePlatform();
        var notes = new List<string>();

        if (!_isWindows)
        {
            notes.Add("Виявлення GPU у GPU-01 реалізовано лише для Windows; на цій платформі обладнання не визначалося.");
            return new GpuHardwareReport
            {
                GeneratedAt = generatedAt,
                Platform = platform,
                DetectionStatus = GpuDetectionStatuses.NotSupported,
                DetectionDetail = "Платформа не підтримується реалізацією GPU-01 (лише Windows).",
                Source = _source.SourceName,
                ApiLibraries = ProbeApiLibraries(checkedPlatform: false),
                AccelerationImplemented = false,
                AccelerationStatus = GpuAccelerationStatuses.NotImplemented,
                DetectionDurationMs = watch.ElapsedMilliseconds,
                Notes = notes
            };
        }

        IReadOnlyList<GpuRawAdapter> raw;
        try
        {
            raw = _source.ReadAdapters() ?? Array.Empty<GpuRawAdapter>();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            notes.Add("Читання даних обладнання завершилося помилкою; NOMAD продовжує роботу в CPU-only режимі.");
            return new GpuHardwareReport
            {
                GeneratedAt = generatedAt,
                Platform = platform,
                DetectionStatus = GpuDetectionStatuses.Failed,
                DetectionDetail = "Помилка читання даних GPU: " + ex.GetType().Name + ".",
                Source = _source.SourceName,
                ApiLibraries = ProbeApiLibraries(checkedPlatform: true),
                AccelerationImplemented = false,
                AccelerationStatus = GpuAccelerationStatuses.NotImplemented,
                DetectionDurationMs = watch.ElapsedMilliseconds,
                Notes = notes
            };
        }

        var devices = new List<GpuDeviceInfo>();
        foreach (var adapter in raw)
            devices.Add(Normalize(adapter, devices.Count, _source.SourceName));

        var status = devices.Count > 0 ? GpuDetectionStatuses.Detected : GpuDetectionStatuses.NoGpu;
        var detail = devices.Count > 0
            ? $"Виявлено графічних адаптерів: {devices.Count}."
            : "Графічних адаптерів не знайдено (або драйвер не повідомляє жодного пристрою).";
        notes.Add("Обчислювальні можливості конкретного пристрою (сумісність з рушієм) не перевіряються — статус UNKNOWN; статус підтримки backend — у матриці сумісності (/gpu backends, GPU-02).");
        notes.Add("Наявність файлу бібліотеки API не є підтвердженням сумісності з рушієм LLM (ТЗ §6.2).");

        return new GpuHardwareReport
        {
            GeneratedAt = generatedAt,
            Platform = platform,
            DetectionStatus = status,
            DetectionDetail = detail,
            Source = _source.SourceName,
            Devices = devices,
            ApiLibraries = ProbeApiLibraries(checkedPlatform: true),
            AccelerationImplemented = false,
            AccelerationStatus = GpuAccelerationStatuses.NotImplemented,
            DetectionDurationMs = watch.ElapsedMilliseconds,
            Notes = notes
        };
    }

    /// <summary>Звіт про відмову (виняток детектора не має блокувати NOMAD).</summary>
    public static GpuHardwareReport FailedReport(Exception exception, Func<DateTimeOffset>? clock = null)
    {
        var now = (clock ?? (() => DateTimeOffset.Now))();
        return new GpuHardwareReport
        {
            GeneratedAt = now.ToString("O"),
            Platform = DescribePlatform(),
            DetectionStatus = GpuDetectionStatuses.Failed,
            DetectionDetail = "Помилка виявлення GPU: " + exception.GetType().Name + ".",
            Source = GpuDetectionStatuses.Unknown,
            AccelerationImplemented = false,
            AccelerationStatus = GpuAccelerationStatuses.NotImplemented,
            Notes = new[] { "NOMAD продовжує роботу в CPU-only режимі." }
        };
    }

    private static GpuDeviceInfo Normalize(GpuRawAdapter raw, int index, string sourceName)
    {
        var name = string.IsNullOrWhiteSpace(raw.Name) ? GpuDetectionStatuses.Unknown : raw.Name!.Trim();
        int? vendorId = null;
        int? deviceId = null;
        var pnp = raw.PnpId ?? "";
        var match = PciRegex.Match(pnp);
        if (match.Success &&
            int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) &&
            int.TryParse(match.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var d))
        {
            vendorId = v;
            deviceId = d;
        }

        var vendor = !string.IsNullOrWhiteSpace(raw.VendorName)
            ? raw.VendorName!.Trim()
            : vendorId is int vid && GpuKnownDevices.TryGetVendorName(vid, out var knownVendor)
                ? knownVendor
                : GpuDetectionStatuses.Unknown;

        string architecture = GpuDetectionStatuses.Unknown;
        var architectureSource = GpuDetectionStatuses.Unknown;
        if (vendorId is int av && deviceId is int ad && GpuKnownDevices.TryGetArchitecture(av, ad, out var knownArch))
        {
            architecture = knownArch;
            architectureSource = "pci-id-table";
        }

        var (type, typeSource) = ClassifyType(vendorId, name);

        var memory = raw.ReportedMemoryBytes is > 0 ? raw.ReportedMemoryBytes : null;
        var memoryStatus = memory is not null ? "REPORTED" : GpuDetectionStatuses.Unknown;
        var memorySource = memory is not null
            ? (string.IsNullOrWhiteSpace(raw.MemorySource) ? GpuDetectionStatuses.Unknown : raw.MemorySource!.Trim())
            : GpuDetectionStatuses.Unknown;

        string? note = null;
        if (type == GpuDeviceTypes.Integrated && memory is not null)
            note = "Для інтегрованого GPU заявлений драйвером обсяг може відображати спільну системну пам'ять, а не виділену VRAM.";
        else if (type == GpuDeviceTypes.Unknown && vendorId == 0x1414)
            note = "Базовий дисплейний адаптер Microsoft: обчислювальний GPU-рушій не очікується; статус обчислень UNKNOWN.";

        return new GpuDeviceInfo
        {
            Index = index + 1,
            Name = name,
            Vendor = vendor,
            VendorId = vendorId is int vh ? vh.ToString("x4", CultureInfo.InvariantCulture) : GpuDetectionStatuses.Unknown,
            DeviceId = deviceId is int dh ? dh.ToString("x4", CultureInfo.InvariantCulture) : GpuDetectionStatuses.Unknown,
            Architecture = architecture,
            ArchitectureSource = architectureSource,
            DriverVersion = string.IsNullOrWhiteSpace(raw.DriverVersion) ? GpuDetectionStatuses.Unknown : raw.DriverVersion!.Trim(),
            DriverDate = string.IsNullOrWhiteSpace(raw.DriverDate) ? GpuDetectionStatuses.Unknown : raw.DriverDate!.Trim(),
            ReportedMemoryBytes = memory,
            MemoryStatus = memoryStatus,
            MemorySource = memorySource,
            Type = type,
            TypeSource = typeSource,
            ComputeStatus = GpuSupportStatuses.Unknown,
            Source = string.IsNullOrWhiteSpace(raw.SourceKey) ? sourceName : raw.SourceKey!.Trim(),
            Note = note
        };
    }

    /// <summary>
    /// Евристика типу GPU за вендором і назвою. Це класифікація, а не характеристика від драйвера:
    /// джерело завжди фіксується в TypeSource; за недостатності даних — UNKNOWN.
    /// </summary>
    internal static (string Type, string Source) ClassifyType(int? vendorId, string name)
    {
        var lower = name.ToLowerInvariant();
        if (vendorId == 0x8086)
        {
            if (lower.Contains("arc")) return (GpuDeviceTypes.Discrete, "heuristic:vendor+name");
            return (GpuDeviceTypes.Integrated, "heuristic:vendor");
        }
        if (vendorId == 0x10DE) return (GpuDeviceTypes.Discrete, "heuristic:vendor");
        if (vendorId is 0x1002 or 0x1022)
        {
            if (lower.Contains(" rx ") || lower.StartsWith("amd radeon rx") || lower.Contains("radeon rx") ||
                lower.Contains("radeon pro") || lower.Contains("radeon vii") || lower.Contains("firepro"))
                return (GpuDeviceTypes.Discrete, "heuristic:vendor+name");
            if (lower.Contains("radeon") && (lower.Contains("graphics") || lower.Contains("vega 8") || lower.Contains("vega 11") ||
                                             lower.Contains("vega 3") || lower.Contains("vega 6") || lower.Contains("vega 7") ||
                                             lower.Contains("vega 9") || lower.Contains("680m") || lower.Contains("660m") ||
                                             lower.Contains("780m") || lower.Contains("760m")))
                return (GpuDeviceTypes.Integrated, "heuristic:vendor+name");
            return (GpuDeviceTypes.Unknown, GpuDetectionStatuses.Unknown);
        }
        return (GpuDeviceTypes.Unknown, GpuDetectionStatuses.Unknown);
    }

    private IReadOnlyList<GpuApiLibraryInfo> ProbeApiLibraries(bool checkedPlatform)
    {
        var result = new List<GpuApiLibraryInfo>();
        foreach (var (api, library) in ApiLibrariesToProbe)
        {
            if (!checkedPlatform)
            {
                result.Add(new GpuApiLibraryInfo { Api = api, Library = library, Status = GpuLibraryStatuses.Unknown });
                continue;
            }
            bool present;
            try { present = _fileExists(library); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                result.Add(new GpuApiLibraryInfo { Api = api, Library = library, Status = GpuLibraryStatuses.Unknown });
                continue;
            }
            result.Add(new GpuApiLibraryInfo
            {
                Api = api,
                Library = library,
                Status = present ? GpuLibraryStatuses.Present : GpuLibraryStatuses.Absent,
                Evidence = present ? "System32\\" + library : null
            });
        }
        return result;
    }

    /// <summary>Бібліотеки API, наявність яких перевіряється фактом існування файлу (без завантаження).</summary>
    public static readonly IReadOnlyList<(string Api, string Library)> ApiLibrariesToProbe = new[]
    {
        (GpuBackends.OpenCl, "OpenCL.dll"),
        (GpuBackends.Vulkan, "vulkan-1.dll"),
        (GpuBackends.Cuda, "nvcuda.dll")
    };

    public static string DescribePlatform()
    {
        string os;
        if (OperatingSystem.IsWindows()) os = "Windows " + Environment.OSVersion.Version.ToString(3);
        else if (OperatingSystem.IsLinux()) os = "Linux";
        else if (OperatingSystem.IsMacOS()) os = "macOS";
        else os = RuntimeInformation.OSDescription;
        return os + " (" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant() + ")";
    }
}
