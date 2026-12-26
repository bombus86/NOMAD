using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;

namespace Nomad.Core.Resources;

public enum CpuLimitMechanism
{
    None,
    WindowsJobObject,
    Unsupported
}

public sealed class CpuLimitInfo
{
    public bool Enforced { get; init; }
    public CpuLimitMechanism Mechanism { get; init; } = CpuLimitMechanism.None;
    public int RequestedPercent { get; init; }
    public int EffectivePercent { get; init; }
    public string Detail { get; init; } = "";

    public string MechanismLabel => Mechanism switch
    {
        CpuLimitMechanism.WindowsJobObject => "Windows Job Object (CPU rate hard cap)",
        CpuLimitMechanism.Unsupported => "недоступно",
        _ => "не застосовано"
    };
}

/// <summary>
/// Контрольована імітація доступних ресурсів (RESOURCE-01 §8): дозволяє перевірити адаптивний вибір режиму
/// для різних конфігурацій без кількох фізичних комп'ютерів. Не змінює ОС і реальні ліміти.
/// AvailableRamGb — базова вільна RAM без урахування моделей NOMAD; моделі, запущені NOMAD,
/// враховуються через реєстр footprint (як у справжній ОС).
/// </summary>
public sealed class ResourceSimulation
{
    public double TotalRamGb { get; set; }
    public double AvailableRamGb { get; set; }
    public string Source { get; set; } = "test";
}

public sealed class ResourceSnapshot
{
    public string ConfiguredProfile { get; init; } = "AUTO";
    public string EffectiveProfile { get; init; } = "STANDARD";
    public int CpuLimitPercent { get; init; }
    public int RamReservePercent { get; init; }
    public int DiskReserveGb { get; init; }
    public double TotalRamGb { get; init; }
    public double AvailableRamGb { get; init; }
    /// <summary>Загальний, зайнятий і вільний обсяг RAM (ГБ): зайнято = загальний − вільний.</summary>
    public double UsedRamGb { get; init; }
    /// <summary>Фактичне поточне навантаження CPU всієї системи, % (0–100); не ліміт.</summary>
    public double CpuLoadPercent { get; init; }
    /// <summary>true — значення RAM отримано з контрольної імітації (не з ОС).</summary>
    public bool RamSimulated { get; init; }
    /// <summary>Сумарний орієнтовний обсяг моделей NOMAD, активних зараз (для імітації та журналу).</summary>
    public double ModelsFootprintGb { get; init; }
    public bool RamReserveOk { get; init; }
    public int LogicalCores { get; init; }
    public double? RootVolumeFreeGb { get; init; }
    public bool? RootVolumeReserveOk { get; init; }
    public string RootVolumePath { get; init; } = "";
    public double ProcessCpuPercent { get; init; }
    public CpuLimitInfo CpuLimit { get; init; } = new();
    public bool CpuOnly { get; init; } = true;
}

/// <summary>
/// Адаптивна політика ресурсів (NOMAD AI — Adaptive Environment &amp; Resource Policy): CPU-only, без штучних
/// жорстких обмежень CPU (типово повне використання; явний ліміт 5–99 % — лише за рішенням власника),
/// мінімальний адаптивний запас RAM 3 % (явний резерв власника має пріоритет), адаптивний захист диска
/// від переповнення (1–2 GiB, 0,5 % тому) лише для тому кореня NOMAD. Профіль LOW_RESOURCE не нав'язується
/// за загальним обсягом RAM чи кількістю ядер: режим роботи обирається за фактично доступними ресурсами.
/// </summary>
public sealed class ResourcePolicy : IDisposable
{
    private readonly NomadPaths _paths;
    private readonly ResourcesConfig _config;
    private readonly INomadLog? _log;
    private readonly object _sync = new();
    private readonly Dictionary<string, double> _footprints = new(StringComparer.OrdinalIgnoreCase);
    private IntPtr _jobHandle = IntPtr.Zero;
    private DateTimeOffset _lastCpuSampleAt = DateTimeOffset.MinValue;
    private TimeSpan _lastCpuTime;
    private bool _hasSystemCpuSample;
    private ulong _prevSystemIdle;
    private ulong _prevSystemTotal;
    private DateTimeOffset _lastSystemCpuAt = DateTimeOffset.MinValue;
    private double _lastCpuLoadPercent;

    public CpuLimitInfo CpuLimit { get; private set; }

    /// <summary>
    /// Контрольована імітація доступних ресурсів (RESOURCE-01 §8). null — використовуються реальні дані ОС.
    /// Може бути задана явно (тести/діагностика) або через змінні середовища NOMAD_RESOURCE_SIM_TOTAL_MB / NOMAD_RESOURCE_SIM_AVAIL_MB.
    /// </summary>
    public ResourceSimulation? Simulation { get; set; }

    public ResourcePolicy(NomadPaths paths, ResourcesConfig config, INomadLog? log = null, bool applyCpuLimit = true,
        ResourceSimulation? simulation = null)
    {
        _paths = paths;
        _config = config;
        _log = log;
        Simulation = simulation ?? TryCreateSimulationFromEnvironment();
        if (Simulation is not null)
            _log?.Warn("resources", $"Увімкнено контрольовану імітацію ресурсів ({Simulation.Source}): " +
                                    $"total={Simulation.TotalRamGb:0.##} GB, базова вільно доступна RAM={Simulation.AvailableRamGb:0.##} GB. " +
                                    "Це не реальні дані ОС; імітація не змінює системні налаштування.");
        CpuLimit = new CpuLimitInfo
        {
            RequestedPercent = config.CpuLimitPercent,
            Detail = "Обмеження CPU ще не застосовано."
        };
        if (applyCpuLimit) ApplyCpuLimit();
    }

    private static ResourceSimulation? TryCreateSimulationFromEnvironment()
    {
        static double? ReadMb(string name)
        {
            var raw = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) && mb > 0 ? mb : null;
        }
        var totalMb = ReadMb("NOMAD_RESOURCE_SIM_TOTAL_MB");
        var availMb = ReadMb("NOMAD_RESOURCE_SIM_AVAIL_MB");
        if (totalMb is null || availMb is null) return null;
        return new ResourceSimulation
        {
            TotalRamGb = Math.Round(totalMb.Value / 1024d, 4),
            AvailableRamGb = Math.Round(Math.Min(availMb.Value, totalMb.Value) / 1024d, 4),
            Source = "env:NOMAD_RESOURCE_SIM_*"
        };
    }

    // ==================== модельні footprint-и (лише для контрольної імітації та журналу) ====================

    /// <summary>Реєструє орієнтовний обсяг пам'яті активної моделі NOMAD (МБ). Викликається провайдерами при старті/зупинці.</summary>
    public void SetModelFootprint(string owner, double megabytes)
    {
        if (string.IsNullOrWhiteSpace(owner)) return;
        lock (_sync) _footprints[owner] = Math.Max(0, megabytes);
    }

    public void ClearModelFootprint(string owner)
    {
        if (string.IsNullOrWhiteSpace(owner)) return;
        lock (_sync) _footprints.Remove(owner);
    }

    public double ModelsFootprintMb()
    {
        lock (_sync) return _footprints.Values.Sum();
    }

    /// <summary>Мінімальний безпечний залишок RAM в адаптивному режимі (частка фізичної RAM, не фіксований поріг).</summary>
    public const int AdaptiveRamReservePercent = 3;
    public const int AdaptiveDiskReserveMinGb = 1;
    public const int AdaptiveDiskReserveMaxGb = 2;

    /// <summary>Ефективний резерв RAM: явний резерв власника (1–60%) або адаптивний мінімальний залишок 3%.</summary>
    public static int EffectiveRamReservePercent(int configuredPercent) =>
        configuredPercent > 0 ? Math.Min(configuredPercent, 60) : AdaptiveRamReservePercent;

    public static double EffectiveRamReserveMb(double totalMb, int configuredPercent) =>
        Math.Max(0, totalMb) * EffectiveRamReservePercent(configuredPercent) / 100d;

    /// <summary>
    /// Адаптивний захист диска від переповнення без фіксованого порога 10 GiB: для тому кореня NOMAD
    /// резерв становить 0,5% обсягу тому в межах 1–2 GiB. Явний резерв власника (&gt;0) має пріоритет.
    /// </summary>
    public static int EffectiveDiskReserveGb(string root, int configuredGb)
    {
        if (configuredGb > 0) return configuredGb;
        try
        {
            var volumeRoot = Path.GetPathRoot(Path.GetFullPath(root));
            if (string.IsNullOrWhiteSpace(volumeRoot)) return AdaptiveDiskReserveMinGb;
            var drive = new DriveInfo(volumeRoot);
            if (!drive.IsReady) return AdaptiveDiskReserveMinGb;
            var totalGb = drive.TotalSize / 1024d / 1024d / 1024d;
            var adaptive = (int)Math.Round(totalGb * 0.005d, MidpointRounding.AwayFromZero);
            return Math.Clamp(adaptive, AdaptiveDiskReserveMinGb, AdaptiveDiskReserveMaxGb);
        }
        catch
        {
            return AdaptiveDiskReserveMinGb;
        }
    }

    private void ApplyCpuLimit()
    {
        var disabled = Environment.GetEnvironmentVariable("NOMAD_DISABLE_CPU_LIMIT");
        if (disabled is "1" or "true" or "TRUE")
        {
            CpuLimit = new CpuLimitInfo
            {
                RequestedPercent = _config.CpuLimitPercent,
                Mechanism = CpuLimitMechanism.None,
                Detail = "Обмеження CPU вимкнено оператором через NOMAD_DISABLE_CPU_LIMIT."
            };
            _log?.Warn("resources", CpuLimit.Detail);
            return;
        }

        // Адаптивна політика: жодних штучних жорстких обмежень CPU. Повне використання ресурсів —
        // типовий режим; Job Object на Windows створюється лише для гарантованого завершення дочірніх процесів.
        if (_config.CpuLimitPercent >= 100)
        {
            CpuLimit = OperatingSystem.IsWindows()
                ? ApplyWindowsJobObject(0)
                : new CpuLimitInfo
                {
                    RequestedPercent = _config.CpuLimitPercent,
                    EffectivePercent = 100,
                    Mechanism = CpuLimitMechanism.None,
                    Enforced = false,
                    Detail = "Адаптивний режим: повне використання CPU без штучного обмеження."
                };
            _log?.Info("resources", CpuLimit.Detail);
            return;
        }

        if (OperatingSystem.IsWindows())
            CpuLimit = ApplyWindowsJobObject(_config.CpuLimitPercent);
        else
            CpuLimit = new CpuLimitInfo
            {
                RequestedPercent = _config.CpuLimitPercent,
                Mechanism = CpuLimitMechanism.Unsupported,
                Detail = "Для цієї платформи жорсткий ліміт CPU не застосовується; " +
                         "політика задекларована, ліміт не гарантовано."
            };

        if (CpuLimit.Enforced)
            _log?.Info("resources", $"Обмеження CPU активне: {CpuLimit.EffectivePercent}% ({CpuLimit.MechanismLabel}).");
        else
            _log?.Warn("resources", $"Обмеження CPU не активне: {CpuLimit.Detail}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectCpuRateControlInformation
    {
        public uint ControlFlags;
        public uint CpuRate;
    }

    private const int JobObjectCpuRateControlInformationClass = 15;
    private const uint CpuRateControlEnable = 0x1;
    private const uint CpuRateControlHardCap = 0x4;
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass,
        ref JobObjectCpuRateControlInformation info, uint infoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass,
        ref JobObjectExtendedLimitInformation info, uint infoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    private CpuLimitInfo ApplyWindowsJobObject(int percent)
    {
        try
        {
            _jobHandle = CreateJobObjectW(IntPtr.Zero, null);
            if (_jobHandle == IntPtr.Zero)
                return Failure($"CreateJobObject: код {Marshal.GetLastWin32Error()}");

            // Дочірні процеси (зокрема llama-server) успадковують job автоматично:
            // CPU hard cap діє і на runtime, а KillOnJobClose гарантує завершення runtime при будь-якому виході NOMAD.
            var extended = new JobObjectExtendedLimitInformation();
            extended.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
            if (!SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformationClass,
                    ref extended, (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
            {
                var code = Marshal.GetLastWin32Error();
                CloseHandle(_jobHandle);
                _jobHandle = IntPtr.Zero;
                return Failure($"SetInformationJobObject(extended): код {code}");
            }

            // percent <= 0 — адаптивний режим: без CPU rate control, job лише для KillOnJobClose.
            if (percent > 0)
            {
                var info = new JobObjectCpuRateControlInformation
                {
                    ControlFlags = CpuRateControlEnable | CpuRateControlHardCap,
                    CpuRate = (uint)(percent * 100) // соті частки відсотка
                };

                if (!SetInformationJobObject(_jobHandle, JobObjectCpuRateControlInformationClass,
                        ref info, (uint)Marshal.SizeOf<JobObjectCpuRateControlInformation>()))
                {
                    var code = Marshal.GetLastWin32Error();
                    CloseHandle(_jobHandle);
                    _jobHandle = IntPtr.Zero;
                    return Failure($"SetInformationJobObject: код {code}");
                }
            }

            using var current = Process.GetCurrentProcess();
            if (!AssignProcessToJobObject(_jobHandle, current.Handle))
            {
                var code = Marshal.GetLastWin32Error();
                CloseHandle(_jobHandle);
                _jobHandle = IntPtr.Zero;
                return Failure($"AssignProcessToJobObject: код {code}");
            }

            if (percent <= 0)
                return new CpuLimitInfo
                {
                    RequestedPercent = _config.CpuLimitPercent,
                    EffectivePercent = 100,
                    Mechanism = CpuLimitMechanism.None,
                    Enforced = false,
                    Detail = "Адаптивний режим: штучне обмеження CPU не застосовується (повне використання); " +
                             "Job Object лише для гарантованого завершення дочірніх процесів разом із NOMAD."
                };

            return new CpuLimitInfo
            {
                Enforced = true,
                Mechanism = CpuLimitMechanism.WindowsJobObject,
                RequestedPercent = percent,
                EffectivePercent = percent,
                Detail = "Жорсткий ліміт CPU через Windows Job Object; дочірні процеси (зокрема локальний LLM runtime) " +
                         "успадковують обмеження CPU і завершуються разом із NOMAD."
            };
        }
        catch (Exception ex)
        {
            return Failure(ex.Message);
        }
    }

    private static CpuLimitInfo Failure(string detail) => new()
    {
        Enforced = false,
        Mechanism = CpuLimitMechanism.Unsupported,
        Detail = $"Не вдалося застосувати обмеження CPU ({detail}); ліміт не гарантовано."
    };

    public ResourceSnapshot Snapshot()
    {
        var simulation = Simulation;
        double totalGb, availableGb, footprintGb = 0;
        var simulated = false;
        if (simulation is not null)
        {
            footprintGb = ModelsFootprintMb() / 1024d;
            totalGb = Math.Max(0, simulation.TotalRamGb);
            availableGb = Math.Max(0, simulation.AvailableRamGb - footprintGb);
            simulated = true;
        }
        else
        {
            (totalGb, availableGb) = ReadMemoryGb();
        }
        var cores = Math.Max(1, Environment.ProcessorCount);
        var effectiveReservePercent = EffectiveRamReservePercent(_config.RamReservePercent);
        var ramReserveOk = totalGb > 0 && availableGb / totalGb * 100d >= effectiveReservePercent;
        var effectiveDiskReserveGb = EffectiveDiskReserveGb(_paths.Root, _config.DiskReserveGb);
        var (freeGb, reserveOk) = CheckRootVolume(_paths.Root, effectiveDiskReserveGb);
        var usedGb = Math.Max(0, totalGb - availableGb);
        return new ResourceSnapshot
        {
            ConfiguredProfile = _config.Profile,
            EffectiveProfile = DetermineProfile(_config.Profile, totalGb, cores),
            CpuLimitPercent = _config.CpuLimitPercent,
            RamReservePercent = effectiveReservePercent,
            DiskReserveGb = effectiveDiskReserveGb,
            TotalRamGb = Math.Round(totalGb, 2),
            AvailableRamGb = Math.Round(availableGb, 2),
            UsedRamGb = Math.Round(usedGb, 2),
            CpuLoadPercent = simulation is not null ? 0 : ReadSystemCpuLoadPercent(),
            RamSimulated = simulated,
            ModelsFootprintGb = Math.Round(footprintGb, 3),
            RamReserveOk = ramReserveOk,
            LogicalCores = cores,
            RootVolumeFreeGb = freeGb,
            RootVolumeReserveOk = reserveOk,
            RootVolumePath = RootVolumeLabel(_paths.Root),
            ProcessCpuPercent = SampleProcessCpuPercent(cores),
            CpuLimit = CpuLimit,
            CpuOnly = true
        };
    }

    /// <summary>
    /// Адаптивна політика: профіль не нав'язується за загальним обсягом RAM (≤8 ГБ) чи кількістю ядер (≤2).
    /// LOW_RESOURCE лишається лише явним вибором власника (resources.profile); інакше — STANDARD.
    /// Режим роботи (PARALLEL / SEQUENTIAL / REFUSED) визначається за фактично доступними ресурсами.
    /// </summary>
    public static string DetermineProfile(string configuredProfile, double totalRamGb, int logicalCores)
    {
        if (string.Equals(configuredProfile, "LOW_RESOURCE", StringComparison.OrdinalIgnoreCase))
            return "LOW_RESOURCE";
        return "STANDARD";
    }

    public static bool IsRamReserveOk(double totalGb, double availableGb, int reservePercent) =>
        totalGb > 0 && availableGb / totalGb * 100d >= EffectiveRamReservePercent(reservePercent);

    /// <summary>Перевіряє лише том, на якому розташовано корінь NOMAD; інші диски не чіпаються.</summary>
    public static (double? FreeGb, bool? ReserveOk) CheckRootVolume(string root, int requiredGb)
    {
        try
        {
            var volumeRoot = Path.GetPathRoot(Path.GetFullPath(root));
            if (string.IsNullOrWhiteSpace(volumeRoot)) return (null, null);
            var drive = new DriveInfo(volumeRoot);
            if (!drive.IsReady) return (null, null);
            var effectiveRequiredGb = requiredGb > 0 ? requiredGb : EffectiveDiskReserveGb(root, 0);
            var freeGb = drive.AvailableFreeSpace / 1024d / 1024d / 1024d;
            return (Math.Round(freeGb, 2), freeGb >= effectiveRequiredGb);
        }
        catch
        {
            return (null, null);
        }
    }

    private static string RootVolumeLabel(string root)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(root)) ?? "";
        }
        catch
        {
            return "";
        }
    }

    private double SampleProcessCpuPercent(int logicalCores)
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            var now = DateTimeOffset.UtcNow;
            var cpuTime = proc.TotalProcessorTime;
            lock (_sync)
            {
                if (_lastCpuSampleAt == DateTimeOffset.MinValue)
                {
                    _lastCpuSampleAt = now;
                    _lastCpuTime = cpuTime;
                    return 0;
                }
                var wall = (now - _lastCpuSampleAt).TotalMilliseconds;
                var cpu = (cpuTime - _lastCpuTime).TotalMilliseconds;
                _lastCpuSampleAt = now;
                _lastCpuTime = cpuTime;
                if (wall <= 0 || cpu < 0) return 0;
                var percent = cpu / (wall * logicalCores) * 100d;
                return Math.Round(Math.Clamp(percent, 0, 100), 1);
            }
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Фактичне навантаження CPU всієї системи, % (0–100): різниця idle/total між двома послідовними
    /// знімками (Windows GetSystemTimes; Linux /proc/stat). Перший виклик лише запам'ятовує базовий зріз
    /// і повертає 0; занадто часті виклики (<250 мс) повертають останнє значення.
    /// </summary>
    private double ReadSystemCpuLoadPercent()
    {
        try
        {
            lock (_sync)
            {
                var now = DateTimeOffset.UtcNow;
                if (_hasSystemCpuSample && (now - _lastSystemCpuAt).TotalMilliseconds < 250)
                    return _lastCpuLoadPercent;
                if (!TryReadSystemCpuTimes(out var idle, out var total) || total == 0)
                    return _lastCpuLoadPercent;
                if (!_hasSystemCpuSample)
                {
                    _hasSystemCpuSample = true;
                    _prevSystemIdle = idle;
                    _prevSystemTotal = total;
                    _lastSystemCpuAt = now;
                    _lastCpuLoadPercent = 0;
                    return 0;
                }
                var idleDelta = idle >= _prevSystemIdle ? idle - _prevSystemIdle : 0;
                var totalDelta = total >= _prevSystemTotal ? total - _prevSystemTotal : 0;
                _prevSystemIdle = idle;
                _prevSystemTotal = total;
                _lastSystemCpuAt = now;
                if (totalDelta == 0)
                {
                    _lastCpuLoadPercent = 0;
                    return 0;
                }
                var load = (1d - (double)idleDelta / totalDelta) * 100d;
                _lastCpuLoadPercent = Math.Round(Math.Clamp(load, 0, 100), 1);
                return _lastCpuLoadPercent;
            }
        }
        catch
        {
            return _lastCpuLoadPercent;
        }
    }

    private static bool TryReadSystemCpuTimes(out ulong idle, out ulong total)
    {
        idle = 0;
        total = 0;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime)) return false;
                var idleTicks = ToUInt64(idleTime);
                var kernelTicks = ToUInt64(kernelTime);
                var userTicks = ToUInt64(userTime);
                // kernelTime включає idleTime; total = kernel + user.
                idle = idleTicks;
                total = kernelTicks + userTicks;
                return total > 0;
            }
            if (OperatingSystem.IsLinux() && File.Exists("/proc/stat"))
            {
                foreach (var line in File.ReadLines("/proc/stat"))
                {
                    if (!line.StartsWith("cpu ", StringComparison.Ordinal)) continue;
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    // cpu user nice system idle iowait irq softirq steal [guest guest_nice]
                    if (parts.Length < 5) return false;
                    ulong sum = 0;
                    for (var i = 1; i < parts.Length && i <= 8; i++)
                    {
                        if (!ulong.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return false;
                        sum += v;
                        if (i == 4 || i == 5) idle += v; // idle + iowait
                    }
                    total = sum;
                    return total > 0;
                }
            }
        }
        catch
        {
            // Нижче — безпечний fallback.
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemFileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    private static ulong ToUInt64(SystemFileTime ft) => ((ulong)ft.HighDateTime << 32) | ft.LowDateTime;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out SystemFileTime idleTime, out SystemFileTime kernelTime, out SystemFileTime userTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    public static (double TotalGb, double AvailableGb) ReadMemoryGb()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
                {
                    const double gb = 1024d * 1024d * 1024d;
                    return (status.ullTotalPhys / gb, status.ullAvailPhys / gb);
                }
            }
            else if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
            {
                double totalKb = 0, availableKb = 0;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal) &&
                        TryParseKb(line, out var t)) totalKb = t;
                    else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal) &&
                             TryParseKb(line, out var a)) availableKb = a;
                }
                if (totalKb > 0)
                    return (totalKb / 1024d / 1024d, availableKb / 1024d / 1024d);
            }
        }
        catch
        {
            // Нижче — безпечний fallback.
        }
        var info = GC.GetGCMemoryInfo();
        var fallbackTotal = info.TotalAvailableMemoryBytes / 1024d / 1024d / 1024d;
        return (fallbackTotal, fallbackTotal * 0.5);
    }

    private static bool TryParseKb(string line, out double kb)
    {
        kb = 0;
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out kb);
    }

    public void Dispose()
    {
        // Job Object із KillOnJobClose навмисно не закривається під час роботи процесу:
        // закриття останнього дескриптора знищило б усі процеси job, включно з самим NOMAD.
        // Дескриптор закриє ОС при завершенні процесу — тоді дочірній runtime (llama-server) гарантовано завершиться.
        if (_jobHandle != IntPtr.Zero && CpuLimit.Enforced)
        {
            _jobHandle = IntPtr.Zero;
        }
        else if (_jobHandle != IntPtr.Zero)
        {
            CloseHandle(_jobHandle);
            _jobHandle = IntPtr.Zero;
        }
    }
}
