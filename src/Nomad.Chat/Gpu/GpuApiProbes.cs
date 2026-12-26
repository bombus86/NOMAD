using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace Nomad.Chat.Gpu;

/// <summary>Допоміжні факти файлової системи/реєстру для перевірки API (лише читання, без адмінправ).</summary>
public static class GpuProbeFacts
{
    public static string? System32Path(string fileName)
    {
        try
        {
            var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrEmpty(systemRoot)) systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? "";
            if (systemRoot.Length == 0) return null;
            return Path.Combine(systemRoot, "System32", fileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static bool System32FileExists(string fileName)
    {
        var path = System32Path(fileName);
        if (path is null) return false;
        try { return File.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Версія файлу з ресурсу версії (FileVersionInfo); null, якщо недоступна.</summary>
    public static string? FileVersion(string fileName)
    {
        var path = System32Path(fileName);
        if (path is null) return null;
        try
        {
            if (!File.Exists(path)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            var version = info.FileVersion ?? info.ProductVersion;
            return string.IsNullOrWhiteSpace(version) ? null : version!.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Імена значень реєстру HKLM (64-бітний вигляд) для перелічених підключів; порожній список за відсутності.</summary>
    public static IReadOnlyList<string> RegistryValueNames(params string[] subKeys)
    {
        var names = new List<string>();
        if (!OperatingSystem.IsWindows()) return names;
        foreach (var subKey in subKeys)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = baseKey.OpenSubKey(subKey, writable: false);
                if (key is null) continue;
                foreach (var name in key.GetValueNames())
                    if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                        names.Add(name.Trim());
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or PlatformNotSupportedException or ArgumentException)
            {
                // Один недоступний ключ не зриває перевірку API.
            }
        }
        return names;
    }
}

/// <summary>CPU backend: обов'язковий; системний API не потрібен, обчислення завжди доступні.</summary>
public sealed class CpuBackendProbe : IGpuApiProbe
{
    public string Backend => GpuBackends.Cpu;

    public GpuApiProbeOutcome Probe() => new()
    {
        Backend = GpuBackends.Cpu,
        LibraryName = "NOMAD CPU engine",
        LibraryStatus = GpuLibraryStatuses.Present,
        LibraryVersion = null,
        ApiStatus = GpuApiStatuses.NotApplicable,
        Detail = null,
        Evidence = new[]
        {
            "Обов'язковий CPU backend NOMAD: локальний LLM-рушій llama.cpp (CPU-only), embeddings, семантичний/векторний пошук бази знань.",
            "Системний обчислювальний API не потрібен; CPU backend доступний завжди."
        }
    };
}

/// <summary>
/// Перевірка OpenCL (GPU-02): факти файлу/реєстру + реальне опитування API (clGetPlatformIDs / clGetDeviceIDs /
/// clGetPlatformInfo / clGetDeviceInfo). Лише читання даних API: жодних обчислень, жодного встановлення компонентів.
/// </summary>
public sealed class OpenClApiProbe : IGpuApiProbe
{
    private const string Library = "OpenCL.dll";
    private const int ClSuccess = 0;
    private const int ClPlatformNotFound = -1001;
    private const ulong ClDeviceTypeAll = 0xFFFFFFFF;
    private const uint PlatformName = 0x0902, PlatformVendor = 0x0903, PlatformVersion = 0x0901;
    private const uint DeviceName = 0x102B, DeviceVendor = 0x102C, DeviceType = 0x1000, DeviceVersion = 0x102F,
        DriverVersion = 0x102D, GlobalMemSize = 0x101F, MaxComputeUnits = 0x1002;

    public string Backend => GpuBackends.OpenCl;

    public GpuApiProbeOutcome Probe()
    {
        var watch = Stopwatch.StartNew();
        var evidence = new List<string>();
        var devices = new List<GpuApiDevice>();

        var icd64 = GpuProbeFacts.RegistryValueNames(@"SOFTWARE\Khronos\OpenCL\Vendors");
        var icd32 = GpuProbeFacts.RegistryValueNames(@"SOFTWARE\WOW6432Node\Khronos\OpenCL\Vendors");
        evidence.Add(icd64.Count > 0
            ? "Реєстр OpenCL\\Vendors (64): " + string.Join(", ", icd64)
            : "Реєстр OpenCL\\Vendors (64): записів немає");
        if (icd32.Count > 0) evidence.Add("Реєстр OpenCL\\Vendors (32): " + string.Join(", ", icd32));

        if (!GpuProbeFacts.System32FileExists(Library))
        {
            evidence.Add("System32\\" + Library + ": відсутня");
            return new GpuApiProbeOutcome
            {
                Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Absent,
                ApiStatus = GpuApiStatuses.NoBackend,
                Detail = "Бібліотека OpenCL.dll не знайдена — OpenCL backend відсутній.",
                Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
            };
        }

        var version = GpuProbeFacts.FileVersion(Library);
        evidence.Add("System32\\" + Library + ": PRESENT" + (version is null ? "" : ", версія " + version));
        var path = GpuProbeFacts.System32Path(Library);

        IntPtr lib = IntPtr.Zero;
        try
        {
            if (path is null || !NativeLibrary.TryLoad(path, out lib))
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                    Detail = "Не вдалося завантажити OpenCL.dll для перевірки API.",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            var getPlatformIds = Export<ClGetPlatformIDs>(lib, "clGetPlatformIDs");
            var getPlatformInfo = Export<ClGetPlatformInfo>(lib, "clGetPlatformInfo");
            var getDeviceIds = Export<ClGetDeviceIDs>(lib, "clGetDeviceIDs");
            var getDeviceInfo = Export<ClGetDeviceInfo>(lib, "clGetDeviceInfo");
            if (getPlatformIds is null || getPlatformInfo is null || getDeviceIds is null || getDeviceInfo is null)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                    Detail = "OpenCL.dll не експортує очікувані функції (clGetPlatformIDs/clGetPlatformInfo/clGetDeviceIDs/clGetDeviceInfo).",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            var rc = getPlatformIds(0, IntPtr.Zero, out var platformCount);
            if (rc == ClPlatformNotFound || (rc == ClSuccess && platformCount == 0))
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.NoDriver,
                    Detail = "OpenCL.dll є, але жодної платформи OpenCL не знайдено (ICD драйвера не зареєстровано або не завантажується).",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }
            if (rc != ClSuccess)
            {
                return Failed(version, evidence, watch, "clGetPlatformIDs → код " + rc.ToString(CultureInfo.InvariantCulture));
            }

            var platformArray = AllocPlatforms(platformCount);
            try
            {
                rc = getPlatformIds(platformCount, platformArray, out platformCount);
                if (rc != ClSuccess) return Failed(version, evidence, watch, "clGetPlatformIDs(2) → код " + rc.ToString(CultureInfo.InvariantCulture));

                for (var i = 0; i < (int)platformCount; i++)
                {
                    var platform = Marshal.ReadIntPtr(platformArray, i * IntPtr.Size);
                    var pName = QueryPlatformString(getPlatformInfo, platform, PlatformName) ?? GpuDetectionStatuses.Unknown;
                    var pVendor = QueryPlatformString(getPlatformInfo, platform, PlatformVendor) ?? GpuDetectionStatuses.Unknown;
                    var pVersion = QueryPlatformString(getPlatformInfo, platform, PlatformVersion) ?? GpuDetectionStatuses.Unknown;
                    evidence.Add($"Платформа [{i + 1}]: {pName}; {pVendor}; {pVersion}");

                    var drc = getDeviceIds(platform, ClDeviceTypeAll, 0, IntPtr.Zero, out var deviceCount);
                    if (drc != ClSuccess || deviceCount == 0)
                    {
                        evidence.Add($"Платформа [{i + 1}]: пристроїв не знайдено (clGetDeviceIDs → код {drc.ToString(CultureInfo.InvariantCulture)})");
                        continue;
                    }

                    var deviceArray = AllocPlatforms(deviceCount);
                    try
                    {
                        drc = getDeviceIds(platform, ClDeviceTypeAll, deviceCount, deviceArray, out deviceCount);
                        if (drc != ClSuccess) continue;
                        for (var j = 0; j < (int)deviceCount; j++)
                        {
                            var device = Marshal.ReadIntPtr(deviceArray, j * IntPtr.Size);
                            var name = QueryDeviceString(getDeviceInfo, device, DeviceName) ?? GpuDetectionStatuses.Unknown;
                            var vendor = QueryDeviceString(getDeviceInfo, device, DeviceVendor) ?? GpuDetectionStatuses.Unknown;
                            var apiVersion = QueryDeviceString(getDeviceInfo, device, DeviceVersion) ?? GpuDetectionStatuses.Unknown;
                            var driverVersion = QueryDeviceString(getDeviceInfo, device, DriverVersion) ?? GpuDetectionStatuses.Unknown;
                            var typeMask = QueryDeviceUInt64(getDeviceInfo, device, DeviceType);
                            var mem = QueryDeviceUInt64(getDeviceInfo, device, GlobalMemSize);
                            var units = QueryDeviceUInt32(getDeviceInfo, device, MaxComputeUnits);

                            var typeText = OpenClDeviceType(typeMask ?? 0);
                            devices.Add(new GpuApiDevice
                            {
                                Name = name,
                                Vendor = vendor,
                                DeviceType = typeText,
                                ApiVersion = apiVersion,
                                DriverVersion = driverVersion,
                                MemoryBytes = mem is > 0 ? mem : null,
                                Source = "OpenCL:clGetDeviceInfo",
                                Note = units is > 0 ? "Обчислювальних блоків (max compute units): " + units.Value.ToString(CultureInfo.InvariantCulture) : null
                            });
                            evidence.Add($"Пристрій: {name} ({typeText}); {apiVersion}; драйвер {driverVersion}" +
                                         (mem is > 0 ? $"; пам'ять (заявлена API) {GpuTexts.Memory(mem.Value)}" : "; пам'ять UNKNOWN"));
                        }
                    }
                    finally { Marshal.FreeHGlobal(deviceArray); }
                }
            }
            finally { Marshal.FreeHGlobal(platformArray); }

            if (devices.Count == 0)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.NoDriver,
                    Detail = "Платформи OpenCL є, але жодного пристрою OpenCL не знайдено.",
                    Evidence = evidence, Devices = devices, DurationMs = watch.ElapsedMilliseconds
                };
            }

            evidence.Add("Наявність OpenCL не гарантує сумісності з LLM-рушієм (ТЗ §6.2); обчислення не виконувалися.");
            return new GpuApiProbeOutcome
            {
                Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                LibraryVersion = version, ApiStatus = GpuApiStatuses.Available,
                Detail = "API OpenCL відповів: платформ " + platformCount.ToString(CultureInfo.InvariantCulture) + ", пристроїв " + devices.Count.ToString(CultureInfo.InvariantCulture) + ".",
                Evidence = evidence, Devices = devices, DurationMs = watch.ElapsedMilliseconds
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            evidence.Add("Помилка перевірки API: " + ex.GetType().Name);
            return new GpuApiProbeOutcome
            {
                Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                Detail = "Помилка перевірки API OpenCL: " + ex.GetType().Name + ": " + ex.Message,
                Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
            };
        }
        finally
        {
            if (lib != IntPtr.Zero)
            {
                try { NativeLibrary.Free(lib); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
        }
    }

    private static GpuApiProbeOutcome Failed(string? version, List<string> evidence, Stopwatch watch, string detail) => new()
    {
        Backend = GpuBackends.OpenCl, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
        LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed, Detail = "Помилка API OpenCL: " + detail + ".",
        Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
    };

    private static IntPtr AllocPlatforms(uint count)
    {
        var size = checked((int)count * IntPtr.Size);
        var ptr = Marshal.AllocHGlobal(size);
        for (var i = 0; i < (int)count; i++) Marshal.WriteIntPtr(ptr, i * IntPtr.Size, IntPtr.Zero);
        return ptr;
    }

    private static T? Export<T>(IntPtr lib, string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(lib, name, out var address) || address == IntPtr.Zero) return null;
        try { return Marshal.GetDelegateForFunctionPointer<T>(address); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
    }

    private delegate int ClInfoCall(IntPtr handle, uint param, UIntPtr valueSize, IntPtr value, out UIntPtr sizeRet);

    private static string? QueryString(ClInfoCall call, IntPtr handle, uint param)
    {
        var rc = call(handle, param, UIntPtr.Zero, IntPtr.Zero, out var size);
        if (rc != ClSuccess || size == UIntPtr.Zero) return null;
        var length = checked((int)size.ToUInt64());
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            rc = call(handle, param, (UIntPtr)length, buffer, out _);
            if (rc != ClSuccess) return null;
            return Marshal.PtrToStringUTF8(buffer)?.Trim();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static string? QueryPlatformString(ClGetPlatformInfo fn, IntPtr platform, uint param) =>
        QueryString((IntPtr h, uint p, UIntPtr s, IntPtr b, out UIntPtr r) => fn(h, p, s, b, out r), platform, param);

    private static string? QueryDeviceString(ClGetDeviceInfo fn, IntPtr device, uint param) =>
        QueryString((IntPtr h, uint p, UIntPtr s, IntPtr b, out UIntPtr r) => fn(h, p, s, b, out r), device, param);

    private static ulong? QueryDeviceUInt64(ClGetDeviceInfo fn, IntPtr device, uint param)
    {
        var buffer = Marshal.AllocHGlobal(8);
        try
        {
            for (var i = 0; i < 8; i++) Marshal.WriteByte(buffer, i, 0);
            var rc = fn(device, param, (UIntPtr)8, buffer, out _);
            if (rc != ClSuccess) return null;
            return (ulong)Marshal.ReadInt64(buffer);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static uint? QueryDeviceUInt32(ClGetDeviceInfo fn, IntPtr device, uint param)
    {
        var buffer = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(buffer, 0);
            var rc = fn(device, param, (UIntPtr)4, buffer, out _);
            if (rc != ClSuccess) return null;
            return (uint)Marshal.ReadInt32(buffer);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static string OpenClDeviceType(ulong mask) => (mask & (1UL << 2)) != 0 ? "GPU"
        : (mask & (1UL << 1)) != 0 ? "CPU"
        : (mask & (1UL << 3)) != 0 ? "ACCELERATOR"
        : (mask & (1UL << 4)) != 0 ? "CUSTOM"
        : GpuDeviceTypes.Unknown;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClGetPlatformIDs(uint numEntries, IntPtr platforms, out uint numPlatforms);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClGetPlatformInfo(IntPtr platform, uint paramName, UIntPtr paramValueSize, IntPtr paramValue, out UIntPtr paramValueSizeRet);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClGetDeviceIDs(IntPtr platform, ulong deviceType, uint numEntries, IntPtr devices, out uint numDevices);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClGetDeviceInfo(IntPtr device, uint paramName, UIntPtr paramValueSize, IntPtr paramValue, out UIntPtr paramValueSizeRet);
}

/// <summary>
/// Перевірка Vulkan (GPU-02): факти файлу/реєстру ICD + реальне опитування loader'а
/// (версія instance API, розширення instance, фізичні пристрої через vkCreateInstance/vkEnumeratePhysicalDevices).
/// Лише читання даних API; обчислень і встановлення компонентів немає.
/// </summary>
public sealed class VulkanApiProbe : IGpuApiProbe
{
    private const string Library = "vulkan-1.dll";
    private const int VkSuccess = 0;
    private const int VkErrorIncompatibleDriver = -9;
    private const uint VkApiVersion10 = (1u << 22);
    private const int DevicePropertiesBufferSize = 4096;

    public string Backend => GpuBackends.Vulkan;

    public GpuApiProbeOutcome Probe()
    {
        var watch = Stopwatch.StartNew();
        var evidence = new List<string>();
        var devices = new List<GpuApiDevice>();
        var extensions = new List<string>();

        var icd = GpuProbeFacts.RegistryValueNames(@"SOFTWARE\Khronos\Vulkan\Drivers", @"SOFTWARE\WOW6432Node\Khronos\Vulkan\Drivers");
        if (icd.Count == 0)
        {
            evidence.Add("Реєстр Vulkan\\Drivers: ICD не зареєстровано");
        }
        else
        {
            foreach (var icdPath in icd)
            {
                bool exists;
                try { exists = File.Exists(icdPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { exists = false; }
                evidence.Add("ICD: " + icdPath + (exists ? " (файл є)" : " (файл відсутній)"));
            }
        }

        if (!GpuProbeFacts.System32FileExists(Library))
        {
            evidence.Add("System32\\" + Library + ": відсутня");
            return new GpuApiProbeOutcome
            {
                Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Absent,
                ApiStatus = GpuApiStatuses.NoBackend,
                Detail = "Бібліотека vulkan-1.dll не знайдена — Vulkan backend відсутній.",
                Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
            };
        }

        var version = GpuProbeFacts.FileVersion(Library);
        evidence.Add("System32\\" + Library + ": PRESENT" + (version is null ? "" : ", версія " + version));
        var path = GpuProbeFacts.System32Path(Library);

        IntPtr lib = IntPtr.Zero;
        IntPtr instance = IntPtr.Zero;
        var appName = IntPtr.Zero;
        var engineName = IntPtr.Zero;
        try
        {
            if (path is null || !NativeLibrary.TryLoad(path, out lib))
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                    Detail = "Не вдалося завантажити vulkan-1.dll для перевірки API.",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            var getProc = Export<VkGetInstanceProcAddr>(lib, "vkGetInstanceProcAddr");
            if (getProc is null)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                    Detail = "vulkan-1.dll не експортує vkGetInstanceProcAddr.",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            var enumVersion = Proc<VkEnumerateInstanceVersion>(getProc, IntPtr.Zero, "vkEnumerateInstanceVersion");
            uint instanceVersion = VkApiVersion10;
            if (enumVersion is not null && enumVersion(ref instanceVersion) == VkSuccess)
                evidence.Add("Версія Vulkan loader (instance): " + FormatApiVersion(instanceVersion));
            else
            {
                instanceVersion = VkApiVersion10;
                evidence.Add("Версія Vulkan loader: vkEnumerateInstanceVersion недоступна (loader < 1.1); прийнято 1.0.0 для створення instance");
            }

            var enumExtensions = Proc<VkEnumerateInstanceExtensionProperties>(getProc, IntPtr.Zero, "vkEnumerateInstanceExtensionProperties");
            if (enumExtensions is not null)
            {
                var count = 0u;
                if (enumExtensions(IntPtr.Zero, ref count, IntPtr.Zero) == VkSuccess && count > 0)
                {
                    var take = Math.Min(count, 128u);
                    var props = Marshal.AllocHGlobal(checked((int)take * 260));
                    try
                    {
                        for (var i = 0; i < (int)take * 260; i++) Marshal.WriteByte(props, i, 0);
                        var actual = take;
                        if (enumExtensions(IntPtr.Zero, ref actual, props) == VkSuccess)
                        {
                            for (var i = 0; i < (int)Math.Min(actual, take); i++)
                            {
                                var name = ReadFixedString(props + i * 260, 256);
                                if (!string.IsNullOrEmpty(name)) extensions.Add(name);
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(props); }
                }
                evidence.Add("Розширень instance Vulkan: " + extensions.Count.ToString(CultureInfo.InvariantCulture));
            }

            var createInstance = Proc<VkCreateInstance>(getProc, IntPtr.Zero, "vkCreateInstance");
            if (createInstance is null)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                    Detail = "vulkan-1.dll не надає vkCreateInstance.",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            appName = Marshal.StringToHGlobalAnsi("NOMAD GPU ENGINE");
            engineName = Marshal.StringToHGlobalAnsi("NOMAD");
            var appInfo = new VkApplicationInfo
            {
                SType = 0, PNext = IntPtr.Zero, PApplicationName = appName, ApplicationVersion = 1,
                PEngineName = engineName, EngineVersion = 1, ApiVersion = VkApiVersion10
            };
            var createInfo = new VkInstanceCreateInfo
            {
                SType = 1, PNext = IntPtr.Zero, Flags = 0, PApplicationInfo = IntPtr.Zero,
                EnabledLayerCount = 0, PpEnabledLayerNames = IntPtr.Zero,
                EnabledExtensionCount = 0, PpEnabledExtensionNames = IntPtr.Zero
            };
            var appInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<VkApplicationInfo>());
            var createInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<VkInstanceCreateInfo>());
            try
            {
                Marshal.StructureToPtr(appInfo, appInfoPtr, false);
                createInfo.PApplicationInfo = appInfoPtr;
                Marshal.StructureToPtr(createInfo, createInfoPtr, false);
                var rc = createInstance(ref createInfo, IntPtr.Zero, out instance);
                if (rc != VkSuccess || instance == IntPtr.Zero)
                {
                    instance = IntPtr.Zero;
                    var detail = rc == VkErrorIncompatibleDriver
                        ? "Vulkan loader є, але ICD драйвера не знайдено або несумісний (vkCreateInstance → VK_ERROR_INCOMPATIBLE_DRIVER)."
                        : "vkCreateInstance → код " + rc.ToString(CultureInfo.InvariantCulture) + ".";
                    return new GpuApiProbeOutcome
                    {
                        Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                        LibraryVersion = version, ApiStatus = GpuApiStatuses.NoDriver, Detail = detail,
                        Evidence = evidence, Extensions = extensions, DurationMs = watch.ElapsedMilliseconds
                    };
                }
            }
            finally
            {
                Marshal.FreeHGlobal(appInfoPtr);
                Marshal.FreeHGlobal(createInfoPtr);
            }

            var enumDevices = Proc<VkEnumeratePhysicalDevices>(getProc, instance, "vkEnumeratePhysicalDevices");
            var getProperties = Proc<VkGetPhysicalDeviceProperties>(getProc, instance, "vkGetPhysicalDeviceProperties");
            if (enumDevices is null || getProperties is null)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                    Detail = "Vulkan instance створено, але функції переліку пристроїв недоступні.",
                    Evidence = evidence, Extensions = extensions, DurationMs = watch.ElapsedMilliseconds
                };
            }

            var deviceCount = 0u;
            var drc = enumDevices(instance, ref deviceCount, IntPtr.Zero);
            if (drc != VkSuccess)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                    Detail = "vkEnumeratePhysicalDevices → код " + drc.ToString(CultureInfo.InvariantCulture) + ".",
                    Evidence = evidence, Extensions = extensions, DurationMs = watch.ElapsedMilliseconds
                };
            }

            if (deviceCount == 0)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.NoDriver,
                    Detail = "Vulkan loader є, але фізичних пристроїв Vulkan не знайдено (ICD драйвера відсутній).",
                    Evidence = evidence, Extensions = extensions, DurationMs = watch.ElapsedMilliseconds
                };
            }

            var devicePtrs = AllocPlatforms(deviceCount);
            try
            {
                drc = enumDevices(instance, ref deviceCount, devicePtrs);
                if (drc != VkSuccess)
                {
                    return new GpuApiProbeOutcome
                    {
                        Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                        LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                        Detail = "vkEnumeratePhysicalDevices(2) → код " + drc.ToString(CultureInfo.InvariantCulture) + ".",
                        Evidence = evidence, Extensions = extensions, DurationMs = watch.ElapsedMilliseconds
                    };
                }

                var buffer = Marshal.AllocHGlobal(DevicePropertiesBufferSize);
                try
                {
                    for (var i = 0; i < (int)deviceCount; i++)
                    {
                        for (var b = 0; b < DevicePropertiesBufferSize; b++) Marshal.WriteByte(buffer, b, 0);
                        var device = Marshal.ReadIntPtr(devicePtrs, i * IntPtr.Size);
                        getProperties(device, buffer);
                        var api = (uint)Marshal.ReadInt32(buffer, 0);
                        var driver = (uint)Marshal.ReadInt32(buffer, 4);
                        var vendorId = (uint)Marshal.ReadInt32(buffer, 8);
                        var deviceId = (uint)Marshal.ReadInt32(buffer, 12);
                        var deviceType = (uint)Marshal.ReadInt32(buffer, 16);
                        var name = ReadFixedString(buffer + 20, 256);
                        var typeText = VulkanDeviceType(deviceType);
                        var vendor = GpuKnownDevices.TryGetVendorName((int)vendorId, out var known) ? known : "0x" + vendorId.ToString("x4", CultureInfo.InvariantCulture);
                        devices.Add(new GpuApiDevice
                        {
                            Name = string.IsNullOrEmpty(name) ? GpuDetectionStatuses.Unknown : name,
                            Vendor = vendor,
                            DeviceType = typeText,
                            ApiVersion = FormatApiVersion(api),
                            DriverVersion = FormatVulkanDriverVersion(vendorId, driver),
                            MemoryBytes = null,
                            Source = "Vulkan:vkGetPhysicalDeviceProperties",
                            Note = "PCI " + vendorId.ToString("x4", CultureInfo.InvariantCulture) + ":" + deviceId.ToString("x4", CultureInfo.InvariantCulture) +
                                   "; обсяг пам'яті Vulkan у GPU-02 не запитувався — UNKNOWN"
                        });
                        evidence.Add($"Фізичний пристрій: {(string.IsNullOrEmpty(name) ? GpuDetectionStatuses.Unknown : name)} ({typeText}); Vulkan {FormatApiVersion(api)}; драйвер {FormatVulkanDriverVersion(vendorId, driver)}; PCI {vendorId.ToString("x4", CultureInfo.InvariantCulture)}:{deviceId.ToString("x4", CultureInfo.InvariantCulture)}");
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { Marshal.FreeHGlobal(devicePtrs); }

            evidence.Add("Доступні розширення/типи даних пристроїв і сумісність з LLM-рушієм у GPU-02 не перевіряються; обчислення не виконувалися.");
            return new GpuApiProbeOutcome
            {
                Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                LibraryVersion = version, ApiStatus = GpuApiStatuses.Available,
                Detail = "API Vulkan відповів: фізичних пристроїв " + devices.Count.ToString(CultureInfo.InvariantCulture) + ".",
                Evidence = evidence, Devices = devices, Extensions = extensions, DurationMs = watch.ElapsedMilliseconds
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            evidence.Add("Помилка перевірки API: " + ex.GetType().Name);
            return new GpuApiProbeOutcome
            {
                Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                Detail = "Помилка перевірки API Vulkan: " + ex.GetType().Name + ": " + ex.Message,
                Evidence = evidence, Extensions = extensions, DurationMs = watch.ElapsedMilliseconds
            };
        }
        finally
        {
            if (instance != IntPtr.Zero && lib != IntPtr.Zero)
            {
                try
                {
                    var getProc = Export<VkGetInstanceProcAddr>(lib, "vkGetInstanceProcAddr");
                    var destroy = getProc is null ? null : Proc<VkDestroyInstance>(getProc, instance, "vkDestroyInstance");
                    destroy?.Invoke(instance, IntPtr.Zero);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
            if (appName != IntPtr.Zero) Marshal.FreeHGlobal(appName);
            if (engineName != IntPtr.Zero) Marshal.FreeHGlobal(engineName);
            if (lib != IntPtr.Zero)
            {
                try { NativeLibrary.Free(lib); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
        }
    }

    internal static string FormatApiVersion(uint version) =>
        $"{(version >> 22) & 0x7F}.{(version >> 12) & 0x3FF}.{version & 0xFFF}";

    /// <summary>Декодування driverVersion за вендором (специфікація Vulkan): NVIDIA, Intel, решта — major.minor.patch.</summary>
    internal static string FormatVulkanDriverVersion(uint vendorId, uint driverVersion)
    {
        if (vendorId == 0x10DE)
            return $"{(driverVersion >> 22) & 0x3FF}.{(driverVersion >> 14) & 0xFF}.{(driverVersion >> 6) & 0xFF}.{driverVersion & 0x3F}";
        if (vendorId == 0x8086)
            return $"{(driverVersion >> 14) & 0x3FFFF}.{(driverVersion >> 6) & 0xFF}.{driverVersion & 0x3F}";
        return FormatApiVersion(driverVersion);
    }

    internal static string VulkanDeviceType(uint type) => type switch
    {
        1 => GpuDeviceTypes.Integrated,
        2 => GpuDeviceTypes.Discrete,
        3 => "VIRTUAL",
        4 => "CPU",
        _ => "OTHER"
    };

    private static string ReadFixedString(IntPtr ptr, int maxLength)
    {
        var bytes = new byte[maxLength];
        Marshal.Copy(ptr, bytes, 0, maxLength);
        var length = Array.IndexOf(bytes, (byte)0);
        if (length < 0) length = maxLength;
        return Encoding.UTF8.GetString(bytes, 0, length).Trim();
    }

    private static IntPtr AllocPlatforms(uint count)
    {
        var size = checked((int)count * IntPtr.Size);
        var ptr = Marshal.AllocHGlobal(size);
        for (var i = 0; i < (int)count; i++) Marshal.WriteIntPtr(ptr, i * IntPtr.Size, IntPtr.Zero);
        return ptr;
    }

    private static T? Export<T>(IntPtr lib, string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(lib, name, out var address) || address == IntPtr.Zero) return null;
        try { return Marshal.GetDelegateForFunctionPointer<T>(address); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
    }

    private static T? Proc<T>(VkGetInstanceProcAddr getProc, IntPtr instance, string name) where T : Delegate
    {
        var address = getProc(instance, name);
        if (address == IntPtr.Zero) return null;
        try { return Marshal.GetDelegateForFunctionPointer<T>(address); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VkApplicationInfo
    {
        public uint SType;
        public IntPtr PNext;
        public IntPtr PApplicationName;
        public uint ApplicationVersion;
        public IntPtr PEngineName;
        public uint EngineVersion;
        public uint ApiVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VkInstanceCreateInfo
    {
        public uint SType;
        public IntPtr PNext;
        public uint Flags;
        public IntPtr PApplicationInfo;
        public uint EnabledLayerCount;
        public IntPtr PpEnabledLayerNames;
        public uint EnabledExtensionCount;
        public IntPtr PpEnabledExtensionNames;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr VkGetInstanceProcAddr(IntPtr instance, [MarshalAs(UnmanagedType.LPStr)] string name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int VkEnumerateInstanceVersion(ref uint version);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int VkEnumerateInstanceExtensionProperties(IntPtr layerName, ref uint propertyCount, IntPtr properties);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int VkCreateInstance(ref VkInstanceCreateInfo createInfo, IntPtr allocator, out IntPtr instance);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VkDestroyInstance(IntPtr instance, IntPtr allocator);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int VkEnumeratePhysicalDevices(IntPtr instance, ref uint deviceCount, IntPtr devices);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VkGetPhysicalDeviceProperties(IntPtr physicalDevice, IntPtr properties);
}

/// <summary>
/// Перевірка CUDA (GPU-02): nvcuda.dll — бібліотека драйвера NVIDIA (CUDA driver API). Якщо її немає —
/// драйвер NVIDIA відсутній (NO_DRIVER). Якщо є — cuInit/cuDeviceGetCount/cuDeviceGetName/cuDeviceTotalMem.
/// Обчислень немає. На машині без NVIDIA ця гілка не виконується (перевірено лише логікою з підміною).
/// </summary>
public sealed class CudaApiProbe : IGpuApiProbe
{
    private const string Library = "nvcuda.dll";
    private const int CudaErrorNoDevice = 100;
    private const int AttrComputeMajor = 75, AttrComputeMinor = 76;

    public string Backend => GpuBackends.Cuda;

    public GpuApiProbeOutcome Probe()
    {
        var watch = Stopwatch.StartNew();
        var evidence = new List<string>();
        var devices = new List<GpuApiDevice>();

        if (!GpuProbeFacts.System32FileExists(Library))
        {
            evidence.Add("System32\\" + Library + ": відсутня (драйвер NVIDIA не встановлено)");
            return new GpuApiProbeOutcome
            {
                Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Absent,
                ApiStatus = GpuApiStatuses.NoDriver,
                Detail = "Бібліотека драйвера CUDA (nvcuda.dll) не знайдена — драйвер NVIDIA відсутній.",
                Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
            };
        }

        var version = GpuProbeFacts.FileVersion(Library);
        evidence.Add("System32\\" + Library + ": PRESENT" + (version is null ? "" : ", версія " + version));
        var path = GpuProbeFacts.System32Path(Library);

        IntPtr lib = IntPtr.Zero;
        try
        {
            if (path is null || !NativeLibrary.TryLoad(path, out lib))
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                    Detail = "Не вдалося завантажити nvcuda.dll для перевірки API.",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            var cuInit = Export<CuInit>(lib, "cuInit");
            var cuDriverGetVersion = Export<CuDriverGetVersion>(lib, "cuDriverGetVersion");
            var cuDeviceGetCount = Export<CuDeviceGetCount>(lib, "cuDeviceGetCount");
            var cuDeviceGetName = Export<CuDeviceGetName>(lib, "cuDeviceGetName");
            var cuDeviceTotalMem = Export<CuDeviceTotalMemV2>(lib, "cuDeviceTotalMem_v2") ?? Export<CuDeviceTotalMemV2>(lib, "cuDeviceTotalMem");
            var cuDeviceGetAttribute = Export<CuDeviceGetAttribute>(lib, "cuDeviceGetAttribute");
            if (cuInit is null || cuDeviceGetCount is null || cuDeviceGetName is null)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                    Detail = "nvcuda.dll не експортує очікувані функції CUDA driver API.",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            var rc = cuInit(0);
            if (rc != 0)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.NoDriver,
                    Detail = rc == CudaErrorNoDevice
                        ? "Драйвер NVIDIA є, але пристроїв CUDA не знайдено (cuInit → CUDA_ERROR_NO_DEVICE)."
                        : "cuInit → код " + rc.ToString(CultureInfo.InvariantCulture) + ".",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            string? cudaVersion = null;
            if (cuDriverGetVersion is not null && cuDriverGetVersion(out var dv) == 0 && dv > 0)
            {
                cudaVersion = (dv / 1000).ToString(CultureInfo.InvariantCulture) + "." + ((dv % 1000) / 10).ToString(CultureInfo.InvariantCulture);
                evidence.Add("CUDA driver API: " + cudaVersion);
            }

            if (cuDeviceGetCount(out var count) != 0 || count <= 0)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.NoDriver,
                    Detail = "Драйвер NVIDIA є, але CUDA-пристроїв не знайдено.",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            for (var i = 0; i < count; i++)
            {
                var nameBuffer = Marshal.AllocHGlobal(256);
                try
                {
                    for (var b = 0; b < 256; b++) Marshal.WriteByte(nameBuffer, b, 0);
                    var name = cuDeviceGetName(nameBuffer, 256, i) == 0
                        ? (Marshal.PtrToStringUTF8(nameBuffer) ?? GpuDetectionStatuses.Unknown).Trim()
                        : GpuDetectionStatuses.Unknown;

                    ulong? memory = null;
                    if (cuDeviceTotalMem is not null && cuDeviceTotalMem(out var total, i) == 0)
                    {
                        var bytes = total.ToUInt64();
                        if (bytes > 0) memory = bytes;
                    }

                    string? compute = null;
                    if (cuDeviceGetAttribute is not null &&
                        cuDeviceGetAttribute(out var major, AttrComputeMajor, i) == 0 &&
                        cuDeviceGetAttribute(out var minor, AttrComputeMinor, i) == 0)
                        compute = "compute " + major.ToString(CultureInfo.InvariantCulture) + "." + minor.ToString(CultureInfo.InvariantCulture);

                    devices.Add(new GpuApiDevice
                    {
                        Name = name,
                        Vendor = "NVIDIA Corporation",
                        DeviceType = "GPU",
                        ApiVersion = compute ?? (cudaVersion is null ? GpuDetectionStatuses.Unknown : "CUDA " + cudaVersion),
                        DriverVersion = cudaVersion is null ? GpuDetectionStatuses.Unknown : "CUDA driver API " + cudaVersion,
                        MemoryBytes = memory,
                        Source = "CUDA:cuDeviceGetName/cuDeviceTotalMem",
                        Note = null
                    });
                    evidence.Add($"Пристрій [{i}]: {name}" + (compute is null ? "" : "; " + compute) +
                                 (memory is null ? "; пам'ять UNKNOWN" : "; пам'ять " + GpuTexts.Memory(memory.Value)));
                }
                finally { Marshal.FreeHGlobal(nameBuffer); }
            }

            if (devices.Count == 0)
            {
                return new GpuApiProbeOutcome
                {
                    Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                    LibraryVersion = version, ApiStatus = GpuApiStatuses.NoDriver,
                    Detail = "Драйвер NVIDIA є, але жодного CUDA-пристрою не отримано.",
                    Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
                };
            }

            evidence.Add("Обчислення CUDA не виконувалися; сумісність з LLM-рушієм не перевірялася.");
            return new GpuApiProbeOutcome
            {
                Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                LibraryVersion = version, ApiStatus = GpuApiStatuses.Available,
                Detail = "API CUDA відповів: пристроїв " + devices.Count.ToString(CultureInfo.InvariantCulture) + ".",
                Evidence = evidence, Devices = devices, DurationMs = watch.ElapsedMilliseconds
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            evidence.Add("Помилка перевірки API: " + ex.GetType().Name);
            return new GpuApiProbeOutcome
            {
                Backend = Backend, LibraryName = Library, LibraryStatus = GpuLibraryStatuses.Present,
                LibraryVersion = version, ApiStatus = GpuApiStatuses.Failed,
                Detail = "Помилка перевірки API CUDA: " + ex.GetType().Name + ": " + ex.Message,
                Evidence = evidence, DurationMs = watch.ElapsedMilliseconds
            };
        }
        finally
        {
            if (lib != IntPtr.Zero)
            {
                try { NativeLibrary.Free(lib); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
        }
    }

    private static T? Export<T>(IntPtr lib, string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(lib, name, out var address) || address == IntPtr.Zero) return null;
        try { return Marshal.GetDelegateForFunctionPointer<T>(address); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CuInit(uint flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CuDriverGetVersion(out int version);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CuDeviceGetCount(out int count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CuDeviceGetName(IntPtr name, int length, int device);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CuDeviceTotalMemV2(out UIntPtr bytes, int device);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CuDeviceGetAttribute(out int value, int attribute, int device);
}

/// <summary>
/// SYCL (GPU-02): стандартної системної бібліотеки SYCL немає; перевіряються лише факти наявності відомих
/// імен файлів. Backend SYCL у NOMAD не реалізовано (не обов'язковий для першої версії) — статус NO_BACKEND.
/// </summary>
public sealed class SyclApiProbe : IGpuApiProbe
{
    public static readonly string[] CandidateLibraries = { "sycl.dll", "sycl6.dll", "sycl7.dll", "sycl8.dll", "sycl9.dll" };

    public string Backend => GpuBackends.Sycl;

    public GpuApiProbeOutcome Probe()
    {
        var watch = Stopwatch.StartNew();
        var evidence = new List<string>();
        var found = new List<string>();
        foreach (var candidate in CandidateLibraries)
        {
            var present = GpuProbeFacts.System32FileExists(candidate);
            evidence.Add("System32\\" + candidate + ": " + (present ? "PRESENT" : "відсутня"));
            if (present) found.Add(candidate);
        }
        evidence.Add("SYCL не має єдиного стандартного ABI/системної бібліотеки; перевірка обмежена наявністю файлів, без завантаження.");
        return new GpuApiProbeOutcome
        {
            Backend = Backend,
            LibraryName = "SYCL runtime",
            LibraryStatus = found.Count > 0 ? GpuLibraryStatuses.Present : GpuLibraryStatuses.Absent,
            LibraryVersion = found.Count > 0 ? GpuProbeFacts.FileVersion(found[0]) : null,
            ApiStatus = GpuApiStatuses.NoBackend,
            Detail = "Backend SYCL у NOMAD не реалізовано (не обов'язковий для першої версії); " +
                     (found.Count > 0 ? "знайдено бібліотеки: " + string.Join(", ", found) + "." : "відомих бібліотек SYCL у System32 не знайдено."),
            Evidence = evidence,
            DurationMs = watch.ElapsedMilliseconds
        };
    }
}
