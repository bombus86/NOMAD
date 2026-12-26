using System.Runtime.InteropServices;

namespace Nomad.Api;

/// <summary>
/// Честна класифікація платформного профілю. Підтримка не заявляється лише за фактом компіляції:
/// статуси SUPPORTED_TESTED / SUPPORTED_LIMITED / BUILD_ONLY / NOT_SUPPORTED / NOT_TESTED.
/// </summary>
public static class PlatformProfile
{
    public static PlatformInfoDto Describe()
    {
        var arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        var osVersion = Environment.OSVersion.Version;
        string os;
        if (OperatingSystem.IsWindows()) os = "Windows";
        else if (OperatingSystem.IsLinux()) os = "Linux";
        else if (OperatingSystem.IsMacOS()) os = "macOS";
        else os = RuntimeInformation.OSDescription;

        var (profile, status, detail) = Classify(os, osVersion, arch);
        return new PlatformInfoDto
        {
            Os = os,
            OsVersion = osVersion.ToString(),
            Architecture = arch,
            Framework = RuntimeInformation.FrameworkDescription,
            Profile = profile,
            ProfileStatus = status,
            ProfileDetail = detail,
            CpuOnly = true
        };
    }

    public static (string Profile, string Status, string Detail) Classify(string os, Version osVersion, string arch)
    {
        if (os == "Windows")
        {
            if (arch != "x64")
                return ("windows-" + arch, "NOT_SUPPORTED",
                    "Поточний профіль збірки .NET 10 існує лише для x64; x86/ARM64 не збиралися й не перевірялися.");
            if (osVersion.Major < 10)
                return ("legacy-windows-x64", "NOT_SUPPORTED",
                    "Поточний runtime (.NET 10) не підтримує Windows 7/8/8.1. Потрібен окремий legacy-профіль/хост (рішення власника).");
            return ("modern-windows-x64", "SUPPORTED_TESTED",
                "Перевірено на Windows 11 x64 (поточна машина): запуск, API, БД, CLI.");
        }

        if (os == "Linux")
        {
            if (arch == "x64")
                return ("linux-x64", "NOT_TESTED",
                    "Скрипти та інструкції підготовлено; виконання на Linux у цій ревізії не перевірялося.");
            return ("linux-" + arch, "NOT_SUPPORTED", "Профіль не збирався й не перевірявся.");
        }

        return (os.ToLowerInvariant() + "-" + arch, "NOT_SUPPORTED", "Платформа не входить до матриці сумісності 2.1.");
    }
}
