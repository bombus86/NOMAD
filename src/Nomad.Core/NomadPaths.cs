using Nomad.Core.Errors;

namespace Nomad.Core;

/// <summary>Звідки отримано кореневий каталог NOMAD.</summary>
public enum RootSource
{
    Explicit,
    Environment,
    Marker,
    ExecutableDirectory
}

/// <summary>
/// Визначення кореневого каталогу NOMAD та runtime-шляхів.
/// Origin: NOMAD legacy v2.4.0 / src/Nomad.Core/NomadPaths.cs / FOUNDATION-01 (адаптовано й спрощено:
/// прибрано legacy-каталоги, додано джерело кореня та мінімальний layout 2.1).
/// Корінь визначається відносно розташування програми або через NOMAD_ROOT / --root,
/// ніколи не через поточний робочий каталог процесу (CWD).
/// </summary>
public sealed class NomadPaths
{
    public const string MarkerFileName = "nomad.root";
    public const string EnvironmentVariable = "NOMAD_ROOT";
    private const int MaxParentLevels = 8;

    public string Root { get; }
    public RootSource Source { get; }
    public string ConfigDir => Path.Combine(Root, "config");
    public string DataDir { get; }
    public string LogsDir => Path.Combine(DataDir, "logs");
    public string BackupsDir => Path.Combine(DataDir, "backups");
    public string DatabasePath => Path.Combine(DataDir, "nomad.db");
    public string BaseConfigPath => Path.Combine(ConfigDir, "nomad.json");
    public string LocalConfigPath => Path.Combine(ConfigDir, "nomad.local.json");
    public string WebDir => Path.Combine(Root, "web");
    public string DocsDir => Path.Combine(Root, "docs");
    public string ToolsDir => Path.Combine(Root, "tools");
    public string ModelsDir => Path.Combine(Root, "models");

    private NomadPaths(string root, string dataDir, RootSource source)
    {
        Root = NormalizeDirectory(root);
        DataDir = NormalizeDirectory(dataDir);
        Source = source;
    }

    public static NomadPaths Discover(string? explicitRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
            return Create(explicitRoot!, "data", RootSource.Explicit);

        var env = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env))
            return Create(env!, "data", RootSource.Environment);

        var markerRoot = FindRootFrom(AppContext.BaseDirectory);
        if (markerRoot is not null)
            return new NomadPaths(markerRoot, Path.Combine(markerRoot, "data"), RootSource.Marker);

        // Останній безпечний варіант: каталог програми (ніколи не CWD).
        var exeDir = AppContext.BaseDirectory;
        return new NomadPaths(exeDir, Path.Combine(exeDir, "data"), RootSource.ExecutableDirectory);
    }

    public static NomadPaths Create(string root, string dataDir, RootSource source)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw NomadException.Create(NomadErrorCodes.RootInvalid, ErrorCategory.Configuration,
                "Кореневий каталог NOMAD не задано.", ErrorSeverity.Critical, false);

        string fullRoot;
        try
        {
            fullRoot = NormalizeDirectory(Path.GetFullPath(root));
        }
        catch (Exception ex)
        {
            throw NomadException.Create(NomadErrorCodes.RootInvalid, ErrorCategory.Configuration,
                $"Некоректний шлях кореня NOMAD: '{root}'.", ErrorSeverity.Critical, false,
                new Dictionary<string, string> { ["root"] = root }, ex);
        }

        if (!Directory.Exists(fullRoot))
            throw NomadException.Create(NomadErrorCodes.RootInvalid, ErrorCategory.Configuration,
                $"Кореневий каталог NOMAD не існує: {fullRoot}", ErrorSeverity.Critical, false,
                new Dictionary<string, string> { ["root"] = fullRoot });

        string fullData;
        if (Path.IsPathRooted(dataDir))
        {
            fullData = NormalizeDirectory(dataDir);
        }
        else
        {
            fullData = NormalizeDirectory(Path.Combine(fullRoot, dataDir));
        }

        return new NomadPaths(fullRoot, fullData, source);
    }

    /// <summary>Повертає копію з іншим каталогом даних (з конфігурації), не змінюючи корінь.</summary>
    public NomadPaths WithDataDir(string dataDir) => Create(Root, dataDir, Source);

    /// <summary>
    /// Піднімається від start вгору до MaxParentLevels рівнів у пошуку маркера nomad.root.
    /// Використовується лише для визначення кореня; диски не скануються.
    /// </summary>
    public static string? FindRootFrom(string start)
    {
        try
        {
            var dir = new DirectoryInfo(Path.GetFullPath(start));
            for (var i = 0; i < MaxParentLevels && dir is not null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, MarkerFileName)))
                    return NormalizeDirectory(dir.FullName);
            }
        }
        catch
        {
            // Недоступний шлях — маркер не знайдено.
        }
        return null;
    }

    /// <summary>Відносний шлях прив'язується до кореня NOMAD, а не до CWD.</summary>
    public string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Root;
        path = path.Trim();
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(Root, path));
    }

    /// <summary>Шлях відносно кореня, якщо можливо; інакше — абсолютний.</summary>
    public string Display(string path)
    {
        try
        {
            var full = Resolve(path);
            var rel = Path.GetRelativePath(Root, full);
            if (!rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel))
                return rel.Replace('\\', '/');
            return full;
        }
        catch
        {
            return path;
        }
    }

    /// <summary>Створює лише мінімальний runtime-layout FOUNDATION усередині кореня.</summary>
    public void EnsureLayout()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(BackupsDir);
    }

    public bool IsWithinRoot(string path)
    {
        var full = NormalizeDirectory(Resolve(path));
        return string.Equals(full, Root, PathComparison)
               || full.StartsWith(Root + Path.DirectorySeparatorChar, PathComparison)
               || full.StartsWith(Root + Path.AltDirectorySeparatorChar, PathComparison);
    }

    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string NormalizeDirectory(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return full;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
