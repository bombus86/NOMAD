using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Security;

namespace Nomad.Chat.Tools;

/// <summary>
/// Робоча область файлових інструментів (ADVANCED-01E §16 ТЗ, розширено ADVANCED-01F §12, §16):
/// основний дозволений каталог &lt;NOMAD_ROOT&gt;\workspace\tools (або toolBroker.workspaceDir) та
/// додаткові дозволені корені з toolBroker.additionalAllowedRoots (лише відносні шляхи в межах кореня NOMAD).
/// Шлях нормалізується, абсолютні шляхи дозволені лише всередині області,
/// UNC/пристрої/.. /ADS/symlink/junction/зарезервовані імена відхиляються (fail closed).
/// Кошик NOMAD (toolBroker.trashDir) недоступний для прямих файлових інструментів і системних тек
/// захищених каталогів NOMAD (data, config, logs, backups).
/// </summary>
public sealed class ToolWorkspace
{
    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly NomadPaths _paths;
    private readonly List<string> _roots = new();
    private readonly List<string> _protected = new();

    /// <summary>Основний дозволений корінь (workspace/tools).</summary>
    public string Root { get; }
    /// <summary>Кошик NOMAD (workspace/trash); не входить до дозволених коренів інструментів.</summary>
    public string TrashRoot { get; }
    /// <summary>Усі дозволені корені (основний + додаткові).</summary>
    public IReadOnlyList<string> Roots => _roots;

    public ToolWorkspace(NomadPaths paths, string relativeDir, string? trashDir = null, IEnumerable<string>? additionalRoots = null)
    {
        _paths = paths;
        var rel = NormalizeRelativeDir(relativeDir, "workspace/tools");
        Root = PathGuard.NormalizeDirectory(Path.Combine(paths.Root, rel.Replace('/', Path.DirectorySeparatorChar)));
        _roots.Add(Root);

        var trashRel = NormalizeRelativeDir(trashDir ?? "workspace/trash", "workspace/trash");
        TrashRoot = PathGuard.NormalizeDirectory(Path.Combine(paths.Root, trashRel.Replace('/', Path.DirectorySeparatorChar)));

        foreach (var extra in additionalRoots ?? Array.Empty<string>())
        {
            var extraRel = NormalizeRelativeDir(extra, "");
            if (extraRel.Length == 0) continue;
            var full = PathGuard.NormalizeDirectory(Path.Combine(paths.Root, extraRel.Replace('/', Path.DirectorySeparatorChar)));
            if (!PathGuard.IsWithin(full, paths.Root)) continue;
            if (IsProtectedNomadPath(full)) continue;
            if (PathGuard.IsWithin(full, TrashRoot) || PathGuard.IsWithin(TrashRoot, full)) continue;
            if (_roots.Any(r => string.Equals(r, full, StringComparison.OrdinalIgnoreCase))) continue;
            _roots.Add(full);
        }

        _protected.Add(PathGuard.NormalizeDirectory(paths.DataDir));
        _protected.Add(PathGuard.NormalizeDirectory(paths.ConfigDir));
        _protected.Add(PathGuard.NormalizeDirectory(paths.LogsDir));
        _protected.Add(PathGuard.NormalizeDirectory(paths.BackupsDir));
        _protected.Add(TrashRoot);
    }

    private static string NormalizeRelativeDir(string? value, string fallback)
    {
        var rel = (value ?? "").Trim().Replace('\\', '/').Trim('/');
        if (rel.Length == 0 || rel == "." || Path.IsPathRooted(rel) || rel.Split('/').Any(p => p is ".." or "." or "") || rel.Contains(':'))
            return fallback;
        return rel;
    }

    public static ToolWorkspace FromConfig(NomadPaths paths, NomadConfig config) =>
        new(paths, config.ToolBroker.WorkspaceDir, config.ToolBroker.TrashDir, config.ToolBroker.AdditionalAllowedRoots);

    /// <summary>Відносний шлях для показу: відносно кореня, у якому лежить об'єкт (або відносно кореня NOMAD для кошика).</summary>
    public string DisplayRelative(string fullPath)
    {
        try
        {
            var normalized = PathGuard.NormalizeDirectory(fullPath);
            foreach (var root in _roots)
            {
                if (PathGuard.IsWithin(normalized, root))
                    return Path.GetRelativePath(root, normalized).Replace('\\', '/');
            }
            if (PathGuard.IsWithin(normalized, TrashRoot))
                return "trash/" + Path.GetRelativePath(TrashRoot, normalized).Replace('\\', '/');
            if (PathGuard.IsWithin(normalized, _paths.Root))
                return Path.GetRelativePath(_paths.Root, normalized).Replace('\\', '/');
            return fullPath;
        }
        catch
        {
            return fullPath;
        }
    }

    /// <summary>Нормалізує та перевіряє шлях користувача. Повертає false з причиною PATH_NOT_ALLOWED при порушенні.</summary>
    public bool TryResolve(string? userPath, out string fullPath, out string error) =>
        TryResolve(userPath, out fullPath, out _, out error);

    public bool TryResolve(string? userPath, out string fullPath, out string matchedRoot, out string error)
    {
        fullPath = "";
        matchedRoot = "";
        error = "";
        var raw = (userPath ?? "").Trim();
        if (raw.Length == 0)
        {
            error = "Шлях не задано.";
            return false;
        }
        if (raw.Length > 400)
        {
            error = "Шлях задовгий.";
            return false;
        }
        if (raw.IndexOf('\0') >= 0)
        {
            error = "Шлях містить недопустимі символи.";
            return false;
        }
        if (raw.StartsWith(@"\\", StringComparison.Ordinal) || raw.StartsWith("//", StringComparison.Ordinal))
        {
            error = "UNC-шляхи та шляхи пристроїв заборонено.";
            return false;
        }
        if (raw.Length >= 2 && raw[1] == ':' && (raw.Length == 2 || raw[2] is not ('\\' or '/')))
        {
            error = "Відносні до диска шляхи заборонено.";
            return false;
        }

        // Сегменти: забороняємо ':' (альтернативні потоки NTFS), кінцеві крапки/пробіли, зарезервовані імена пристроїв.
        // Абсолютний шлях із літерою диска (напр. C:\...\workspace\tools\file) дозволено лише якщо після
        // нормалізації він лежить усередині дозволеного кореня (перевірка нижче); префікс диска не є сегментом імені.
        var rootedInput = Path.IsPathRooted(raw);
        var segments = raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var segStart = 0;
        if (rootedInput && segments.Length > 0 && segments[0].Length == 2 && segments[0][1] == ':' && char.IsAsciiLetter(segments[0][0]))
            segStart = 1;
        for (var si = segStart; si < segments.Length; si++)
        {
            var segment = segments[si];
            if (segment == "." || segment == "..") continue;
            if (segment.Contains(':'))
            {
                error = "Шлях містить недопустимий символ ':'.";
                return false;
            }
            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                error = "Сегмент шляху не може закінчуватися крапкою або пробілом.";
                return false;
            }
            if (segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = "Шлях містить недопустимі символи.";
                return false;
            }
            if (IsReservedDeviceName(segment))
            {
                error = $"Зарезервоване ім'я пристрою '{segment}' заборонено.";
                return false;
            }
        }

        string full;
        try
        {
            full = Path.IsPathRooted(raw)
                ? Path.GetFullPath(raw)
                : Path.GetFullPath(Path.Combine(Root, raw));
        }
        catch
        {
            error = "Некоректний шлях.";
            return false;
        }

        full = PathGuard.NormalizeDirectory(full);
        var root = _roots.FirstOrDefault(r => PathGuard.IsWithin(full, r));
        if (root is null)
        {
            error = $"Шлях '{raw}' поза дозволеною робочою областю NOMAD (workspace/tools).";
            return false;
        }
        if (IsProtectedNomadPath(full))
        {
            error = $"Шлях '{raw}' належить до захищених системних даних NOMAD і недоступний для файлових операцій.";
            return false;
        }
        if (PathGuard.HasReparsePointInPath(full, includeMissingTail: true))
        {
            error = "Шлях проходить через symlink/junction, що заборонено політикою безпеки.";
            return false;
        }
        fullPath = full;
        matchedRoot = root;
        return true;
    }

    /// <summary>Перевіряє ім'я (один сегмент) для перейменування/створення: без шляхів, ':', кінцевих крапок/пробілів, зарезервованих імен.</summary>
    public static bool IsValidName(string? name, out string error)
    {
        error = "";
        var raw = (name ?? "").Trim();
        if (raw.Length == 0)
        {
            error = "Ім'я не задано.";
            return false;
        }
        if (raw.Length > 255)
        {
            error = "Ім'я задовге (максимум 255 символів).";
            return false;
        }
        if (raw.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
        {
            error = "Ім'я не може містити роздільники шляху або ':'.";
            return false;
        }
        if (raw == "." || raw == "..")
        {
            error = "Ім'я '.' або '..' заборонене.";
            return false;
        }
        if (raw.EndsWith('.') || raw.EndsWith(' '))
        {
            error = "Ім'я не може закінчуватися крапкою або пробілом.";
            return false;
        }
        if (raw.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || raw.IndexOf('\0') >= 0)
        {
            error = "Ім'я містить недопустимі символи.";
            return false;
        }
        if (IsReservedDeviceName(raw))
        {
            error = $"Зарезервоване ім'я пристрою '{raw}' заборонено.";
            return false;
        }
        return true;
    }

    public static bool IsReservedDeviceName(string segment)
    {
        var stem = Path.GetFileNameWithoutExtension(segment);
        return ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Шлях належить до захищених системних даних NOMAD (корінь, data, config, logs, backups, кошик).</summary>
    public bool IsProtectedNomadPath(string fullPath)
    {
        try
        {
            var normalized = PathGuard.NormalizeDirectory(fullPath);
            if (string.Equals(normalized, PathGuard.NormalizeDirectory(_paths.Root), StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var p in _protected)
            {
                if (string.Equals(normalized, p, StringComparison.OrdinalIgnoreCase)) return true;
                if (PathGuard.IsWithin(normalized, p)) return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    public bool IsInTrash(string fullPath) => PathGuard.IsWithin(PathGuard.NormalizeDirectory(fullPath), TrashRoot);

    public bool IsWorkspaceRoot(string fullPath) =>
        _roots.Any(r => string.Equals(PathGuard.NormalizeDirectory(fullPath), r, StringComparison.OrdinalIgnoreCase));

    public void EnsureRoot()
    {
        if (!Directory.Exists(Root))
            Directory.CreateDirectory(Root);
    }

    public void EnsureTrashRoot()
    {
        if (!Directory.Exists(TrashRoot))
            Directory.CreateDirectory(TrashRoot);
    }

    /// <summary>Перевіряє, що всі наявні батьківські каталоги цілі не є reparse point (безпосередньо перед операцією).</summary>
    public bool HasReparsePoint(string fullPath) => PathGuard.HasReparsePointInPath(fullPath, includeMissingTail: true);
}
