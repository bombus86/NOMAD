using Nomad.Core.Configuration;
using Nomad.Core.Errors;

namespace Nomad.Core.Security;

/// <summary>
/// Центральна межа доступу до файлів: нормалізує шлях, відсікає traversal та
/// symlink/junction і забороняє вихід за дозволені каталоги NOMAD.
/// Origin: NOMAD legacy v2.4.0 / src/Nomad.Core/Security/PathGuard.cs / FOUNDATION-01
/// (адаптовано під NomadConfig 2.1 та єдину модель помилок NomadException).
/// </summary>
public sealed class PathGuard
{
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();
    private readonly NomadPaths _paths;
    private readonly string[] _allowedRoots;

    public PathGuard(NomadPaths paths, NomadConfig config)
    {
        _paths = paths;
        _allowedRoots = config.Security.AllowedRoots
            .Select(p => NormalizeDirectory(paths.Resolve(p)))
            .Append(NormalizeDirectory(paths.Root))
            .Append(NormalizeDirectory(paths.DataDir))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public IReadOnlyList<string> AllowedRoots => _allowedRoots;

    public static string NormalizeDirectory(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return root;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool IsWithin(string candidate, string root)
    {
        var c = NormalizeDirectory(candidate);
        var r = NormalizeDirectory(root);
        if (string.Equals(c, r, StringComparison.OrdinalIgnoreCase)) return true;
        return c.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               c.StartsWith(r + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public bool IsAllowed(string path) => _allowedRoots.Any(r => IsWithin(path, r));

    /// <summary>Відносний шлях прив'язується до кореня NOMAD; результат має бути в дозволених каталогах.</summary>
    public string ResolveAllowed(string userPath)
    {
        var full = _paths.Resolve(userPath);
        if (!IsAllowed(full))
        {
            throw NomadException.Create(
                NomadErrorCodes.SecurityPathDenied, ErrorCategory.Security,
                $"Шлях '{userPath}' поза дозволеними каталогами NOMAD.",
                ErrorSeverity.High, true,
                new Dictionary<string, string> { ["path"] = userPath });
        }
        return full;
    }

    public string ResolveWithin(string userPath, string allowedDirectory)
    {
        var root = NormalizeDirectory(_paths.Resolve(allowedDirectory));
        var full = _paths.Resolve(userPath);
        if (!IsWithin(full, root))
        {
            throw NomadException.Create(
                NomadErrorCodes.SecurityPathDenied, ErrorCategory.Security,
                $"Шлях '{userPath}' поза дозволеним каталогом ({_paths.Display(root)}).",
                ErrorSeverity.High, true,
                new Dictionary<string, string> { ["path"] = userPath });
        }
        if (HasReparsePointInPath(full))
        {
            throw NomadException.Create(
                NomadErrorCodes.SecurityPathDenied, ErrorCategory.Security,
                "Файл розташований за symlink/junction, що заборонено політикою безпеки.",
                ErrorSeverity.High, true,
                new Dictionary<string, string> { ["path"] = userPath });
        }
        return full;
    }

    public string ResolveExistingFile(string userPath, long maxBytes = 0)
    {
        var full = ResolveAllowed(userPath);
        if (!File.Exists(full))
        {
            throw NomadException.Create(
                NomadErrorCodes.SecurityPathDenied, ErrorCategory.NotFound,
                $"Файл не знайдено: {_paths.Display(full)}",
                ErrorSeverity.Low, true,
                new Dictionary<string, string> { ["path"] = userPath });
        }

        if (maxBytes > 0 && new FileInfo(full).Length > maxBytes)
        {
            throw NomadException.Create(
                NomadErrorCodes.SecurityPathDenied, ErrorCategory.Security,
                $"Файл завеликий: ліміт {maxBytes} байт.",
                ErrorSeverity.Medium, true,
                new Dictionary<string, string> { ["path"] = userPath });
        }

        if (HasReparsePointInPath(full))
        {
            throw NomadException.Create(
                NomadErrorCodes.SecurityPathDenied, ErrorCategory.Security,
                "Файл розташований за symlink/junction, що заборонено політикою безпеки.",
                ErrorSeverity.High, true,
                new Dictionary<string, string> { ["path"] = userPath });
        }
        return full;
    }

    public string ResolveNewFile(string directory, string fileName)
    {
        var safeName = SanitizeFileName(fileName);
        var dir = ResolveAllowed(directory);
        var full = Path.GetFullPath(Path.Combine(dir, safeName));
        if (!IsWithin(full, dir) || !IsAllowed(full))
        {
            throw NomadException.Create(
                NomadErrorCodes.SecurityPathDenied, ErrorCategory.Security,
                "Небезпечне ім'я файлу або вихід за межі дозволеного каталогу.",
                ErrorSeverity.High, true,
                new Dictionary<string, string> { ["file"] = fileName });
        }
        return full;
    }

    public string EnsureDirectory(string userPath)
    {
        var full = ResolveAllowed(userPath);
        if (HasReparsePointInPath(full, includeMissingTail: true))
        {
            throw NomadException.Create(
                NomadErrorCodes.SecurityPathDenied, ErrorCategory.Security,
                "Створення каталогу через symlink/junction заборонено.",
                ErrorSeverity.High, true,
                new Dictionary<string, string> { ["path"] = userPath });
        }
        Directory.CreateDirectory(full);
        return full;
    }

    public static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "file";
        name = Path.GetFileName(name.Trim());
        var chars = name.Select(ch => InvalidNameChars.Contains(ch) || ch == ':' ? '_' : ch).ToArray();
        var cleaned = new string(chars).Trim().TrimEnd('.');
        if (cleaned.Length == 0) return "file";
        if (cleaned.Length > 180) cleaned = cleaned[..180];
        var reserved = new[]
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7",
            "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };
        var stem = Path.GetFileNameWithoutExtension(cleaned);
        if (reserved.Contains(stem, StringComparer.OrdinalIgnoreCase)) cleaned = "_" + cleaned;
        return cleaned;
    }

    public static bool HasReparsePointInPath(string path, bool includeMissingTail = false)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var current = includeMissingTail && !File.Exists(full) && !Directory.Exists(full)
                ? Path.GetDirectoryName(full)
                : full;
            while (!string.IsNullOrWhiteSpace(current))
            {
                var info = Directory.Exists(current)
                    ? (FileSystemInfo)new DirectoryInfo(current)
                    : new FileInfo(current);
                if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return true;
                var parent = Directory.GetParent(current);
                if (parent is null) break;
                current = parent.FullName;
            }
        }
        catch
        {
            // Fail closed: невідомий шлях не використовується для запису.
            return true;
        }
        return false;
    }
}
