using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Nomad.Core.Security;

namespace Nomad.Chat.Tools;

// ==================== ADVANCED-01F: Filesystem Engine (§4–§8, §12–§16 ТЗ) ====================

/// <summary>filesystem.exists — перевірка існування об'єкта (рівень A).</summary>
public sealed class FilesystemExistsTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.exists",
        Name = "Перевірка існування файла або папки",
        Description = "Перевіряє, чи існує файл або папка в дозволеній робочій області NOMAD. Вміст не читається.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Required = true, Description = "Шлях відносно workspace/tools", MaxLength = 400 }
        },
        OutputSchema = new[] { "path", "fullPath", "exists", "type" },
        TimeoutMs = 5000,
        ActionDescription = "Перевірити існування файла або папки",
        ExpectedResult = "exists=true/false та тип об'єкта (file/directory/none)",
        Limits = new[] { "лише дозволена робоча область NOMAD", "symlink/junction заборонені" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "path"), out var full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "path"), out var full, out var error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        var isDir = Directory.Exists(full);
        var isFile = !isDir && File.Exists(full);
        var type = isDir ? "directory" : isFile ? "file" : "none";
        var data = new JsonObject
        {
            ["path"] = ws.DisplayRelative(full),
            ["fullPath"] = full,
            ["exists"] = isDir || isFile,
            ["type"] = type
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, isDir || isFile
            ? $"Об'єкт існує: {ws.DisplayRelative(full)} ({type})."
            : $"Об'єкт не знайдено: {ws.DisplayRelative(full)}."));
    }
}

/// <summary>filesystem.stat — метадані файла або папки без читання вмісту (рівень A).</summary>
public sealed class FilesystemStatTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.stat",
        Name = "Метадані файла або папки",
        Description = "Повертає метадані об'єкта: ім'я, розширення, відносний шлях, розмір, дати створення/зміни/доступу, атрибути, ознаку лише читання, тип. Вміст файла не читається.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Required = true, Description = "Шлях відносно workspace/tools", MaxLength = 400 }
        },
        OutputSchema = new[] { "path", "fullPath", "name", "extension", "type", "sizeBytes", "createdAt", "modifiedAt", "accessedAt", "attributes", "readOnly", "isSymlink" },
        TimeoutMs = 5000,
        ActionDescription = "Отримати метадані файла або папки",
        ExpectedResult = "Метадані об'єкта без читання вмісту",
        Limits = new[] { "лише дозволена робоча область NOMAD", "symlink/junction не обходяться" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "path"), out var full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (!File.Exists(full) && !Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Файл або папку не знайдено: {ws.DisplayRelative(full)}", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "path"), out var full, out var error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        var isDir = Directory.Exists(full);
        FileSystemInfo info = isDir ? new DirectoryInfo(full) : new FileInfo(full);
        if (!info.Exists)
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Файл або папку не знайдено: {ws.DisplayRelative(full)}"));
        var isLink = (info.Attributes & FileAttributes.ReparsePoint) != 0;
        var data = new JsonObject
        {
            ["path"] = ws.DisplayRelative(full),
            ["relativePath"] = ws.DisplayRelative(full),
            ["fullPath"] = full,
            ["name"] = info.Name,
            ["extension"] = isDir ? "" : info.Extension.ToLowerInvariant(),
            ["type"] = isDir ? "directory" : "file",
            ["sizeBytes"] = isDir ? null : JsonValue.Create(((FileInfo)info).Length),
            ["createdAt"] = info.CreationTime.ToString("O"),
            ["modifiedAt"] = info.LastWriteTime.ToString("O"),
            ["accessedAt"] = info.LastAccessTime.ToString("O"),
            ["attributes"] = info.Attributes.ToString(),
            ["readOnly"] = (info.Attributes & FileAttributes.ReadOnly) != 0,
            ["isSymlink"] = isLink,
            ["isReparsePoint"] = isLink,
            ["exists"] = true
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, $"Метадані отримано: {ws.DisplayRelative(full)}."));
    }
}

/// <summary>filesystem.tree — дерево каталогу з обмеженнями глибини, кількості та часу (рівень A).</summary>
public sealed class FilesystemTreeTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.tree",
        Name = "Дерево каталогу",
        Description = "Повертає структуру папки у вигляді дерева з обмеженнями глибини, кількості вузлів і часу виконання. Symlink/junction не обходяться.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Description = "Папка відносно workspace/tools; порожньо — корінь робочої області", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "depth", Type = "integer", Description = "Максимальна глибина (1–8, типово 3)", Min = 1, Max = 8 },
            new ToolParameterDescriptor { Name = "limit", Type = "integer", Description = "Максимум вузлів дерева (типово 200)", Min = 1, Max = 2000 }
        },
        OutputSchema = new[] { "path", "name", "type", "depth", "limit", "truncated", "skippedLinks", "totalFiles", "totalDirectories", "totalBytes", "tree" },
        TimeoutMs = 10000,
        ActionDescription = "Переглянути дерево папки",
        ExpectedResult = "Структуроване дерево папки з лічильниками",
        Limits = new[] { "лише дозволена робоча область NOMAD", "глибина ≤ 8", "кількість вузлів обмежена", "symlink/junction не обходяться" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        var path = ToolParameters.GetString(request.Parameters, "path");
        var full = ws.Root;
        if (!string.IsNullOrWhiteSpace(path) && !ws.TryResolve(path, out full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (File.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, $"Шлях не є папкою: {ws.DisplayRelative(full)}", denied: false);
        if (!Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.DirectoryNotFound, $"Папку не знайдено: {ws.DisplayRelative(full)}", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    private sealed class TreeState
    {
        public int Nodes;
        public int Limit;
        public bool Truncated;
        public int SkippedLinks;
        public long TotalFiles;
        public long TotalDirectories;
        public long TotalBytes;
        public int MaxDepth;
        public long BudgetMs;
        public Stopwatch Watch = new();
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var path = ToolParameters.GetString(request.Parameters, "path");
        string full;
        if (string.IsNullOrWhiteSpace(path)) full = ws.Root;
        else if (!ws.TryResolve(path, out full, out var error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        if (!Directory.Exists(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.DirectoryNotFound, $"Папку не знайдено: {ws.DisplayRelative(full)}"));

        var depth = Math.Clamp((int)(ToolParameters.GetInt(request.Parameters, "depth") ?? 3), 1, 8);
        var limit = Math.Clamp((int)(ToolParameters.GetInt(request.Parameters, "limit") ?? 200), 1, Math.Max(1, context.Settings.MaxResultItems));
        var state = new TreeState { Limit = limit, MaxDepth = depth, BudgetMs = Math.Max(500, Descriptor.TimeoutMs - 1500) };
        state.Watch.Start();

        JsonObject Build(string dir, int level)
        {
            var info = new DirectoryInfo(dir);
            var node = new JsonObject
            {
                ["name"] = info.Name,
                ["path"] = ws.DisplayRelative(dir),
                ["type"] = "directory",
                ["modifiedAt"] = info.LastWriteTime.ToString("O"),
                ["children"] = new JsonArray()
            };
            var children = (JsonArray)node["children"]!;
            if (level > state.MaxDepth || state.Watch.ElapsedMilliseconds > state.BudgetMs)
            {
                state.Truncated = true;
                return node;
            }
            IEnumerable<FileSystemInfo> entries;
            try { entries = info.EnumerateFileSystemInfos().OrderBy(e => ((e.Attributes & FileAttributes.Directory) != 0) ? 0 : 1).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase); }
            catch { return node; }
            var hasSubDirs = false;
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (state.Nodes >= state.Limit || state.Watch.ElapsedMilliseconds > state.BudgetMs)
                {
                    state.Truncated = true;
                    break;
                }
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    state.SkippedLinks++;
                    continue;
                }
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    hasSubDirs = true;
                    state.Nodes++;
                    state.TotalDirectories++;
                    children.Add(Build(entry.FullName, level + 1));
                }
                else
                {
                    long size = 0;
                    try { size = ((FileInfo)entry).Length; } catch { /* ignore */ }
                    state.Nodes++;
                    state.TotalFiles++;
                    state.TotalBytes += size;
                    children.Add(new JsonObject
                    {
                        ["name"] = entry.Name,
                        ["path"] = ws.DisplayRelative(entry.FullName),
                        ["type"] = "file",
                        ["sizeBytes"] = size,
                        ["modifiedAt"] = entry.LastWriteTime.ToString("O")
                    });
                }
            }
            if (hasSubDirs && level >= state.MaxDepth && children.Count > 0 && state.Truncated == false && level == state.MaxDepth)
                state.Truncated = true;
            return node;
        }

        var tree = Build(full, 1);
        var data = new JsonObject
        {
            ["path"] = ws.DisplayRelative(full),
            ["name"] = new DirectoryInfo(full).Name,
            ["type"] = "directory",
            ["depth"] = depth,
            ["limit"] = limit,
            ["truncated"] = state.Truncated,
            ["skippedLinks"] = state.SkippedLinks,
            ["totalFiles"] = state.TotalFiles,
            ["totalDirectories"] = state.TotalDirectories,
            ["totalBytes"] = state.TotalBytes,
            ["tree"] = tree
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data,
            $"Дерево: файлів {state.TotalFiles}, папок {state.TotalDirectories}, обсяг {state.TotalBytes} байт{(state.Truncated ? " (обрізано лімітами)" : "")}."));
    }
}

/// <summary>filesystem.search — пошук за назвою, розширенням, маскою, розміром, датами та вмістом (рівень A).</summary>
public sealed class FilesystemSearchTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.search",
        Name = "Пошук файлів",
        Description = "Пошук файлів у дозволеній робочій області за назвою/частиною назви, розширенням, маскою, розміром, датами зміни та вмістом текстових файлів. Обхід обмежено глибиною, кількістю результатів і часом; увесь диск ніколи не сканується.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Description = "Корінь пошуку відносно workspace/tools; порожньо — корінь робочої області", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "name", Type = "string", Description = "Частина назви або маска з * і ?", MaxLength = 200 },
            new ToolParameterDescriptor { Name = "extension", Type = "string", Description = "Розширення (наприклад pdf або .pdf)", MaxLength = 20 },
            new ToolParameterDescriptor { Name = "pattern", Type = "string", Description = "Маска назви (glob), наприклад *.pdf або report-?.txt", MaxLength = 200 },
            new ToolParameterDescriptor { Name = "minSize", Type = "integer", Description = "Мінімальний розмір файла в байтах", Min = 0, Max = 2147483647 },
            new ToolParameterDescriptor { Name = "maxSize", Type = "integer", Description = "Максимальний розмір файла в байтах", Min = 0, Max = 2147483647 },
            new ToolParameterDescriptor { Name = "modifiedAfter", Type = "string", Description = "Змінено після дати (yyyy-MM-dd або ISO)", MaxLength = 40 },
            new ToolParameterDescriptor { Name = "modifiedBefore", Type = "string", Description = "Змінено до дати (yyyy-MM-dd або ISO)", MaxLength = 40 },
            new ToolParameterDescriptor { Name = "content", Type = "string", Description = "Текст для пошуку у вмісті текстових файлів (TXT/MD/JSON/XML/CSV/YAML/LOG/INI/CFG)", MaxLength = 200 },
            new ToolParameterDescriptor { Name = "recursive", Type = "boolean", Description = "Рекурсивний пошук (типово true)" },
            new ToolParameterDescriptor { Name = "maxDepth", Type = "integer", Description = "Максимальна глибина (1–8, типово 8)", Min = 1, Max = 8 },
            new ToolParameterDescriptor { Name = "limit", Type = "integer", Description = "Максимум результатів (типово 100)", Min = 1, Max = 2000 }
        },
        OutputSchema = new[] { "path", "count", "truncated", "scanned", "skippedLinks", "items" },
        TimeoutMs = 10000,
        ActionDescription = "Знайти файли в робочій області",
        ExpectedResult = "Список знайдених файлів із метаданими",
        Limits = new[] { "лише дозволена робоча область NOMAD", "глибина ≤ 8", "не більше 50 000 переглянутих об'єктів", "пошук за вмістом лише для текстових файлів у межах ліміту розміру" }
    };

    public ToolValidationResult Validate(ToolRequest request, ToolExecutionContext context)
    {
        var min = ToolParameters.GetInt(request.Parameters, "minSize");
        var max = ToolParameters.GetInt(request.Parameters, "maxSize");
        if (min is not null && max is not null && min > max)
            return ToolValidationResult.Fail(ToolErrorCodes.InvalidArgument, "minSize не може бути більшим за maxSize.");
        if (!string.IsNullOrWhiteSpace(ToolParameters.GetString(request.Parameters, "modifiedAfter")) &&
            !TryParseDate(ToolParameters.GetString(request.Parameters, "modifiedAfter"), out _))
            return ToolValidationResult.Fail(ToolErrorCodes.InvalidArgument, "modifiedAfter: очікується дата yyyy-MM-dd або ISO.");
        if (!string.IsNullOrWhiteSpace(ToolParameters.GetString(request.Parameters, "modifiedBefore")) &&
            !TryParseDate(ToolParameters.GetString(request.Parameters, "modifiedBefore"), out _))
            return ToolValidationResult.Fail(ToolErrorCodes.InvalidArgument, "modifiedBefore: очікується дата yyyy-MM-dd або ISO.");
        return ToolValidationResult.Success;
    }

    private static bool TryParseDate(string? value, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        return DateTime.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out date) ||
               DateTime.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date);
    }

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        var path = ToolParameters.GetString(request.Parameters, "path");
        var full = ws.Root;
        if (!string.IsNullOrWhiteSpace(path) && !ws.TryResolve(path, out full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (File.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, $"Шлях не є папкою: {ws.DisplayRelative(full)}", denied: false);
        if (!Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.DirectoryNotFound, $"Папку не знайдено: {ws.DisplayRelative(full)}", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        var path = ToolParameters.GetString(p, "path");
        string full;
        if (string.IsNullOrWhiteSpace(path)) full = ws.Root;
        else if (!ws.TryResolve(path, out full, out var error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        if (!Directory.Exists(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.DirectoryNotFound, $"Папку не знайдено: {ws.DisplayRelative(full)}"));

        var nameFilter = (ToolParameters.GetString(p, "name") ?? "").Trim();
        var extFilter = (ToolParameters.GetString(p, "extension") ?? "").Trim().ToLowerInvariant();
        if (extFilter.Length > 0 && !extFilter.StartsWith('.')) extFilter = "." + extFilter;
        var pattern = (ToolParameters.GetString(p, "pattern") ?? "").Trim();
        var minSize = ToolParameters.GetInt(p, "minSize");
        var maxSize = ToolParameters.GetInt(p, "maxSize");
        DateTime? after = TryParseDate(ToolParameters.GetString(p, "modifiedAfter"), out var a) ? a : null;
        DateTime? before = TryParseDate(ToolParameters.GetString(p, "modifiedBefore"), out var b) ? b : null;
        if (before is not null && ToolParameters.GetString(p, "modifiedBefore")!.Trim().Length <= 10)
            before = before.Value.Date.AddDays(1).AddTicks(-1);
        var content = (ToolParameters.GetString(p, "content") ?? "").Trim();
        var recursive = ToolParameters.GetBool(p, "recursive") ?? true;
        var maxDepth = recursive ? Math.Clamp((int)(ToolParameters.GetInt(p, "maxDepth") ?? 8), 1, 8) : 1;
        var maxLimit = Math.Max(1, context.Settings.MaxResultItems);
        var limit = Math.Clamp((int)(ToolParameters.GetInt(p, "limit") ?? 100), 1, maxLimit);
        var maxText = context.Settings.MaxTextFileSizeBytes;

        var items = new JsonArray();
        var truncated = false;
        var scanned = 0;
        var skippedLinks = 0;
        var sw = Stopwatch.StartNew();
        var budgetMs = Math.Max(500, Descriptor.TimeoutMs - 1800);

        bool NameMatches(string fileName)
        {
            if (nameFilter.Length > 0)
            {
                var ok = nameFilter.Contains('*') || nameFilter.Contains('?')
                    ? GlobMatch(nameFilter, fileName)
                    : fileName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase);
                if (!ok) return false;
            }
            if (pattern.Length > 0 && !GlobMatch(pattern, fileName)) return false;
            return true;
        }

        void Walk(string dir, int level)
        {
            if (truncated) return;
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos(); }
            catch { return; }
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sw.ElapsedMilliseconds > budgetMs || scanned >= FsOps.MaxWalkEntries) { truncated = true; return; }
                scanned++;
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) { skippedLinks++; continue; }
                var isDir = (entry.Attributes & FileAttributes.Directory) != 0;
                if (isDir)
                {
                    if (recursive && level < maxDepth) Walk(entry.FullName, level + 1);
                    if (truncated) return;
                    continue;
                }
                var fileName = entry.Name;
                var ext = Path.GetExtension(fileName).ToLowerInvariant();
                if (extFilter.Length > 0 && !string.Equals(ext, extFilter, StringComparison.Ordinal)) continue;
                if (!NameMatches(fileName)) continue;
                long size;
                try { size = ((FileInfo)entry).Length; } catch { continue; }
                if (minSize is not null && size < minSize.Value) continue;
                if (maxSize is not null && size > maxSize.Value) continue;
                var modified = entry.LastWriteTime;
                if (after is not null && modified < after.Value) continue;
                if (before is not null && modified > before.Value) continue;

                var contentMatched = false;
                if (content.Length > 0)
                {
                    if (!FilesystemToolHelpers.IsAllowedTextExtension(fileName) || size > maxText) continue;
                    try
                    {
                        using var fs = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 8192, FileOptions.SequentialScan);
                        using var reader = new StreamReader(fs, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true);
                        var text = reader.ReadToEnd();
                        if (text.IndexOf(content, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        contentMatched = true;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { continue; }
                }

                if (items.Count >= limit) { truncated = true; return; }
                items.Add(new JsonObject
                {
                    ["name"] = fileName,
                    ["path"] = ws.DisplayRelative(entry.FullName),
                    ["type"] = "file",
                    ["extension"] = ext,
                    ["sizeBytes"] = size,
                    ["modifiedAt"] = modified.ToString("O"),
                    ["contentMatched"] = contentMatched
                });
            }
        }

        Walk(full, 1);
        var data = new JsonObject
        {
            ["path"] = ws.DisplayRelative(full),
            ["count"] = items.Count,
            ["truncated"] = truncated,
            ["scanned"] = scanned,
            ["skippedLinks"] = skippedLinks,
            ["items"] = items
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data,
            $"Знайдено файлів: {items.Count}{(truncated ? " (список обрізано лімітами)" : "")}; переглянуто об'єктів: {scanned}."));
    }

    internal static bool GlobMatch(string pattern, string text)
    {
        var p = pattern.Replace('\\', '/');
        var t = text;
        var pi = 0;
        var ti = 0;
        var star = -1;
        var match = 0;
        while (ti < t.Length)
        {
            if (pi < p.Length && (p[pi] == '?' || char.ToLowerInvariant(p[pi]) == char.ToLowerInvariant(t[ti])))
            {
                pi++; ti++;
            }
            else if (pi < p.Length && p[pi] == '*')
            {
                star = pi++;
                match = ti;
            }
            else if (star != -1)
            {
                pi = star + 1;
                ti = ++match;
            }
            else
            {
                return false;
            }
        }
        while (pi < p.Length && p[pi] == '*') pi++;
        return pi == p.Length;
    }
}

/// <summary>filesystem.hash — обчислення SHA-256 потоково (рівень A).</summary>
public sealed class FilesystemHashTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.hash",
        Name = "Контрольна сума файла",
        Description = "Обчислює SHA-256 файла в дозволеній робочій області NOMAD потоково, без завантаження файла в пам'ять.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Required = true, Description = "Шлях до файла відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "algorithm", Type = "string", Description = "Алгоритм (лише sha256)", AllowedValues = new[] { "sha256" } }
        },
        OutputSchema = new[] { "path", "algorithm", "hash", "sizeBytes" },
        TimeoutMs = 30000,
        ActionDescription = "Обчислити SHA-256 файла",
        ExpectedResult = "SHA-256 та розмір файла",
        Limits = new[] { "лише дозволена робоча область NOMAD", "потокове читання", "лише файли (не папки)" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "path"), out var full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, $"Шлях є папкою, а не файлом: {ws.DisplayRelative(full)}", denied: false);
        if (!File.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Файл не знайдено: {ws.DisplayRelative(full)}", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "path"), out var full, out var error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (!File.Exists(full))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Файл не знайдено: {ws.DisplayRelative(full)}");
        try
        {
            var (bytes, hash) = await FsOps.HashFileAsync(full, cancellationToken);
            var data = new JsonObject
            {
                ["path"] = ws.DisplayRelative(full),
                ["algorithm"] = "sha256",
                ["hash"] = hash,
                ["sizeBytes"] = bytes
            };
            return ToolExecutionOutcome.Ok(data, $"SHA-256: {hash} ({ws.DisplayRelative(full)}, {bytes} байт).");
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException ex)
        {
            return ToolExecutionOutcome.Fail(ToolErrorCodes.AccessDenied, "Немає доступу для читання файла.", ex.GetType().Name);
        }
        catch (IOException ex)
        {
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося прочитати файл.", ex.GetType().Name);
        }
    }
}

/// <summary>filesystem.mkdir — створення папки (рівень B; dryRun підтримується).</summary>
public sealed class FilesystemMkdirTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.mkdir",
        Name = "Створення папки",
        Description = "Створює папку в дозволеній робочій області NOMAD. Потрібне підтвердження користувача. Вкладене створення — лише з parents=true. dryRun=true повертає план без змін на диску.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemWrite },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Required = true, Description = "Шлях папки відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "parents", Type = "boolean", Description = "Створювати відсутні батьківські папки (типово false)" },
            new ToolParameterDescriptor { Name = "dryRun", Type = "boolean", Description = "Лише попередній перегляд без змін (типово false)" }
        },
        OutputSchema = new[] { "path", "fullPath", "created", "dryRun", "parents", "existsBefore" },
        TimeoutMs = 15000,
        ActionDescription = "Створити папку",
        ExpectedResult = "Папку створено в робочій області NOMAD",
        Consequences = "Створення каталогу в дозволеній робочій області. Існуючі папки не змінюються.",
        Limits = new[] { "лише дозволена робоча область NOMAD", "symlink/junction заборонені" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "path"), out var full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (ws.IsWorkspaceRoot(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Корінь робочої області вже існує.", denied: false);
        var dryRun = ToolParameters.GetBool(request.Parameters, "dryRun") ?? false;
        var parents = ToolParameters.GetBool(request.Parameters, "parents") ?? false;
        if (File.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileAlreadyExists, $"Шлях уже зайнятий файлом: {ws.DisplayRelative(full)}", denied: false);
        if (Directory.Exists(full))
        {
            if (dryRun) return ToolPrecheckResult.Success(ws.DisplayRelative(full));
            return ToolPrecheckResult.Fail(ToolErrorCodes.DirectoryAlreadyExists, $"Папка вже існує: {ws.DisplayRelative(full)}", denied: false);
        }
        var parent = Path.GetDirectoryName(full);
        // STABILIZATION-01: EnsureRoot() у ExecuteAsync створює корінь робочої області за потреби,
        // тому для папки першого рівня відсутній ще не створений корінь не є помилкою.
        var parentIsWorkspaceRoot = string.Equals(parent, ws.Root, StringComparison.OrdinalIgnoreCase);
        if (!parents && !string.IsNullOrEmpty(parent) && !parentIsWorkspaceRoot && !Directory.Exists(parent))
            return ToolPrecheckResult.Fail(ToolErrorCodes.DirectoryNotFound, $"Батьківську папку не знайдено: {ws.DisplayRelative(parent!)} (вкажіть parents=true для вкладеного створення).", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "path"), out var full, out var error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        var dryRun = ToolParameters.GetBool(request.Parameters, "dryRun") ?? false;
        var parents = ToolParameters.GetBool(request.Parameters, "parents") ?? false;
        var rel = ws.DisplayRelative(full);
        var existed = Directory.Exists(full);
        if (File.Exists(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileAlreadyExists, $"Шлях уже зайнятий файлом: {rel}"));

        if (dryRun)
        {
            var conflicts = new JsonArray();
            if (existed) conflicts.Add("directory_exists");
            if (!parents && !string.IsNullOrEmpty(Path.GetDirectoryName(full)) && !Directory.Exists(Path.GetDirectoryName(full)!))
                conflicts.Add("parent_missing");
            var plan = new JsonObject
            {
                ["operation"] = "mkdir",
                ["path"] = rel,
                ["fullPath"] = full,
                ["existsBefore"] = existed,
                ["wouldCreate"] = !existed,
                ["parents"] = parents,
                ["dryRun"] = true,
                ["conflicts"] = conflicts,
                ["approvalRequired"] = true
            };
            return Task.FromResult(ToolExecutionOutcome.Ok(plan, existed
                ? $"Попередній перегляд (dry-run): папка вже існує: {rel}."
                : $"Попередній перегляд (dry-run): буде створено папку {rel}. Змін на диску не виконано."));
        }

        try
        {
            ws.EnsureRoot();
            var parent = Path.GetDirectoryName(full) ?? ws.Root;
            if (ws.HasReparsePoint(full) || ws.HasReparsePoint(parent))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction."));
            if (!Directory.Exists(full))
                Directory.CreateDirectory(full);
            var data = new JsonObject
            {
                ["path"] = rel,
                ["fullPath"] = full,
                ["created"] = !existed,
                ["dryRun"] = false,
                ["parents"] = parents,
                ["existsBefore"] = existed
            };
            return Task.FromResult(ToolExecutionOutcome.Ok(data, existed ? $"Папка вже існує: {rel}" : $"Папку створено: {rel}"));
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException ex)
        {
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.AccessDenied, "Немає доступу для створення папки.", ex.GetType().Name));
        }
        catch (IOException ex)
        {
            if (File.Exists(full))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileAlreadyExists, $"Шлях уже зайнятий файлом: {rel}"));
            if (Directory.Exists(full))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.DirectoryAlreadyExists, $"Папка вже існує: {rel}"));
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося створити папку.", ex.GetType().Name));
        }
    }
}

/// <summary>filesystem.copy — копіювання файла або папки з перевіркою результату (рівень B).</summary>
public sealed class FilesystemCopyTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.copy",
        Name = "Копіювання файла або папки",
        Description = "Копіює файл або папку в дозволеній робочій області NOMAD. Папки — лише з recursive=true. Перезапис існуючих об'єктів за замовчуванням заборонено (overwrite=false). Потокове копіювання через тимчасовий файл; результат перевіряється (розмір і SHA-256).",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemWrite },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "source", Type = "string", Required = true, Description = "Джерело відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "destination", Type = "string", Required = true, Description = "Призначення (новий шлях або існуюча папка)", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "recursive", Type = "boolean", Description = "Копіювати папку рекурсивно (типово false)" },
            new ToolParameterDescriptor { Name = "overwrite", Type = "boolean", Description = "Дозволити перезапис існуючих файлів (типово false)" },
            new ToolParameterDescriptor { Name = "verify", Type = "boolean", Description = "Перевірити результат (розмір і SHA-256, типово true)" },
            new ToolParameterDescriptor { Name = "dryRun", Type = "boolean", Description = "Лише попередній перегляд без змін (типово false)" }
        },
        OutputSchema = new[] { "source", "destination", "type", "copiedFiles", "copiedDirectories", "copiedBytes", "skippedLinks", "overwritten", "verified", "dryRun", "operationId" },
        TimeoutMs = 60000,
        ActionDescription = "Скопіювати файл або папку",
        ExpectedResult = "Копія створена в дозволеній робочій області; джерело не змінюється",
        Consequences = "Створення копії. Існуючі файли перезаписуються лише з overwrite=true. Часткові зміни можливі при скасуванні.",
        Limits = new[] { "лише дозволена робоча область NOMAD", "перезапис лише з overwrite=true", "папки лише з recursive=true", "symlink/junction не копіюються", "перевірка вільного місця" }
    };

    internal static bool TryResolveTarget(ToolWorkspace ws, string sourceFull, string destinationRaw, out string targetFull, out string error)
    {
        targetFull = "";
        error = "";
        if (!ws.TryResolve(destinationRaw, out var dest, out error)) return false;
        if (Directory.Exists(dest))
        {
            var name = Path.GetFileName(sourceFull);
            dest = Path.Combine(dest, name);
            if (PathGuard.IsWithin(dest, ws.TrashRoot) || ws.IsProtectedNomadPath(dest))
            {
                error = "Призначення недоступне.";
                return false;
            }
        }
        targetFull = PathGuard.NormalizeDirectory(dest);
        return true;
    }

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "source"), out var source, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (ws.IsWorkspaceRoot(source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Корінь робочої області не можна копіювати.", denied: false);
        var isDir = Directory.Exists(source);
        if (!isDir && !File.Exists(source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Джерело не знайдено: {ws.DisplayRelative(source)}", denied: false);
        var recursive = ToolParameters.GetBool(p, "recursive") ?? false;
        if (isDir && !recursive)
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Для копіювання папки вкажіть recursive=true.", denied: false);
        if (!TryResolveTarget(ws, source, ToolParameters.GetString(p, "destination") ?? "", out var target, out error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Джерело і призначення збігаються.", denied: false);
        if (isDir && PathGuard.IsWithin(target, source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Неможливо скопіювати папку в саму себе.", denied: false);
        if (Directory.Exists(target))
            return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected, $"Призначення вже існує як папка: {ws.DisplayRelative(target)}", denied: false);
        var overwrite = ToolParameters.GetBool(p, "overwrite") ?? false;
        var dryRun = ToolParameters.GetBool(p, "dryRun") ?? false;
        if (File.Exists(target) && !overwrite && !dryRun)
            return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected, $"Файл уже існує: {ws.DisplayRelative(target)} (overwrite=false).", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(target));
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "source"), out var source, out var error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (!TryResolveTarget(ws, source, ToolParameters.GetString(p, "destination") ?? "", out var target, out error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        var overwrite = ToolParameters.GetBool(p, "overwrite") ?? false;
        var verify = ToolParameters.GetBool(p, "verify") ?? true;
        var dryRun = ToolParameters.GetBool(p, "dryRun") ?? false;
        var isDir = Directory.Exists(source);
        if (!isDir && !File.Exists(source))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Джерело не знайдено: {ws.DisplayRelative(source)}");
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, "Джерело і призначення збігаються.");
        if (isDir && PathGuard.IsWithin(target, source))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, "Неможливо скопіювати папку в саму себе.");
        if (ws.HasReparsePoint(source) || ws.HasReparsePoint(target))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction.");

        var opId = request.RequestId;
        var sourceRel = ws.DisplayRelative(source);
        var targetRel = ws.DisplayRelative(target);

        if (dryRun)
        {
            var measure = isDir
                ? FsWalk.MeasureDirectory(source, 32, 20000, 1500, cancellationToken)
                : new DirMeasure { Files = 1, Bytes = new FileInfo(source).Length };
            var conflicts = new JsonArray();
            if (File.Exists(target)) conflicts.Add("file_exists");
            if (Directory.Exists(target)) conflicts.Add("directory_exists");
            var plan = new JsonObject
            {
                ["operation"] = "copy",
                ["source"] = sourceRel,
                ["destination"] = targetRel,
                ["type"] = isDir ? "directory" : "file",
                ["files"] = measure.Files,
                ["directories"] = measure.Directories,
                ["bytes"] = measure.Bytes,
                ["overwrite"] = overwrite,
                ["conflicts"] = conflicts,
                ["approvalRequired"] = true,
                ["dryRun"] = true,
                ["operationId"] = opId
            };
            return ToolExecutionOutcome.Ok(plan, $"Попередній перегляд (dry-run): копіювання {sourceRel} → {targetRel} ({measure.Files} файлів, {measure.Bytes} байт). Змін на диску не виконано.");
        }

        if (Directory.Exists(target))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Призначення вже існує як папка: {targetRel}");
        if (File.Exists(target) && !overwrite)
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Файл уже існує: {targetRel} (overwrite=false).");

        long copiedFiles = 0, copiedDirs = 0, copiedBytes = 0;
        var skippedLinks = 0;
        var overwritten = false;
        var partial = false;
        var currentTemp = "";
        try
        {
            if (!isDir)
            {
                var length = new FileInfo(source).Length;
                if (!FsOps.HasDiskSpace(target, length, out var spaceError, context.Config.Resources.DiskReserveGb))
                    return ToolExecutionOutcome.Fail(ToolErrorCodes.InsufficientDiskSpace, spaceError);
                ws.EnsureRoot();
                var parent = Path.GetDirectoryName(target) ?? ws.Root;
                if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                if (ws.HasReparsePoint(parent))
                    return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction.");
                currentTemp = FsOps.TempPath(parent, "copy");
                var bytes = await FsOps.CopyFileStreamAsync(source, currentTemp, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (verify)
                {
                    var srcHash = await FsOps.HashFileAsync(source, cancellationToken);
                    var dstHash = await FsOps.HashFileAsync(currentTemp, cancellationToken);
                    if (srcHash.Bytes != dstHash.Bytes || !string.Equals(srcHash.Hash, dstHash.Hash, StringComparison.Ordinal))
                    {
                        FsOps.TryDeleteFile(currentTemp);
                        return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Перевірка копії не пройдена: контрольні суми не збігаються.");
                    }
                }
                var existedBefore = File.Exists(target);
                if (existedBefore && !overwrite)
                {
                    FsOps.TryDeleteFile(currentTemp);
                    return ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Файл уже існує: {targetRel} (overwrite=false).");
                }
                File.Move(currentTemp, target, overwrite: existedBefore);
                currentTemp = "";
                overwritten = existedBefore;
                copiedFiles = 1;
                copiedBytes = bytes;
            }
            else
            {
                var measure = FsWalk.MeasureDirectory(source, 64, FsOps.MaxWalkEntries, 3000, cancellationToken);
                if (!FsOps.HasDiskSpace(target, measure.Bytes, out var spaceError, context.Config.Resources.DiskReserveGb))
                    return ToolExecutionOutcome.Fail(ToolErrorCodes.InsufficientDiskSpace, spaceError);
                ws.EnsureRoot();
                var parent = Path.GetDirectoryName(target) ?? ws.Root;
                if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                if (ws.HasReparsePoint(parent))
                    return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction.");
                var stack = new Stack<(string Src, string Dst)>();
                stack.Push((source, target));
                while (stack.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (srcDir, dstDir) = stack.Pop();
                    if (!Directory.Exists(dstDir))
                    {
                        Directory.CreateDirectory(dstDir);
                        copiedDirs++;
                    }
                    IEnumerable<FileSystemInfo> entries;
                    try { entries = new DirectoryInfo(srcDir).EnumerateFileSystemInfos(); }
                    catch { continue; }
                    foreach (var entry in entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) { skippedLinks++; continue; }
                        var dstEntry = Path.Combine(dstDir, entry.Name);
                        if ((entry.Attributes & FileAttributes.Directory) != 0)
                        {
                            stack.Push((entry.FullName, dstEntry));
                            continue;
                        }
                        if (File.Exists(dstEntry) && !overwrite)
                            return PartialFail(ToolErrorCodes.ConflictDetected, $"Файл уже існує: {ws.DisplayRelative(dstEntry)} (overwrite=false).", sourceRel, targetRel, copiedFiles, copiedDirs, copiedBytes, skippedLinks, overwritten, verify, opId);
                        if (File.Exists(dstEntry)) overwritten = true;
                        currentTemp = FsOps.TempPath(dstDir, "copy");
                        var bytes = await FsOps.CopyFileStreamAsync(entry.FullName, currentTemp, cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        if (verify)
                        {
                            var srcH = await FsOps.HashFileAsync(entry.FullName, cancellationToken);
                            var dstH = await FsOps.HashFileAsync(currentTemp, cancellationToken);
                            if (srcH.Bytes != dstH.Bytes || !string.Equals(srcH.Hash, dstH.Hash, StringComparison.Ordinal))
                            {
                                FsOps.TryDeleteFile(currentTemp);
                                currentTemp = "";
                                return PartialFail(ToolErrorCodes.ExecutionFailed, $"Перевірка копії не пройдена для {ws.DisplayRelative(entry.FullName)}.", sourceRel, targetRel, copiedFiles, copiedDirs, copiedBytes, skippedLinks, overwritten, verify, opId);
                            }
                        }
                        File.Move(currentTemp, dstEntry, overwrite: File.Exists(dstEntry));
                        currentTemp = "";
                        copiedFiles++;
                        copiedBytes += bytes;
                    }
                }
            }

            var data = new JsonObject
            {
                ["source"] = sourceRel,
                ["destination"] = targetRel,
                ["type"] = isDir ? "directory" : "file",
                ["copiedFiles"] = copiedFiles,
                ["copiedDirectories"] = copiedDirs,
                ["copiedBytes"] = copiedBytes,
                ["skippedLinks"] = skippedLinks,
                ["overwritten"] = overwritten,
                ["verified"] = verify,
                ["dryRun"] = false,
                ["operationId"] = opId
            };
            return ToolExecutionOutcome.Ok(data, $"Скопійовано: {sourceRel} → {targetRel} (файлів {copiedFiles}, папок {copiedDirs}, байт {copiedBytes}).");
        }
        catch (OperationCanceledException)
        {
            partial = currentTemp.Length > 0 && !FsOps.TryDeleteFile(currentTemp);
            throw new ToolPartialException(partial || copiedFiles > 0 || copiedDirs > 0);
        }
        catch (UnauthorizedAccessException ex)
        {
            FsOps.TryDeleteFile(currentTemp);
            return PartialFail(ToolErrorCodes.AccessDenied, "Немає доступу для копіювання.", sourceRel, targetRel, copiedFiles, copiedDirs, copiedBytes, skippedLinks, overwritten, verify, opId, ex.GetType().Name);
        }
        catch (IOException ex)
        {
            FsOps.TryDeleteFile(currentTemp);
            return PartialFail(ToolErrorCodes.ExecutionFailed, "Помилка копіювання.", sourceRel, targetRel, copiedFiles, copiedDirs, copiedBytes, skippedLinks, overwritten, verify, opId, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static ToolExecutionOutcome PartialFail(string code, string message, string source, string destination,
        long files, long dirs, long bytes, int skippedLinks, bool overwritten, bool verify, string opId, string? details = null)
    {
        var partial = files > 0 || dirs > 0;
        var data = new JsonObject
        {
            ["source"] = source,
            ["destination"] = destination,
            ["copiedFiles"] = files,
            ["copiedDirectories"] = dirs,
            ["copiedBytes"] = bytes,
            ["skippedLinks"] = skippedLinks,
            ["overwritten"] = overwritten,
            ["verified"] = verify,
            ["dryRun"] = false,
            ["operationId"] = opId,
            ["partial"] = partial
        };
        return new ToolExecutionOutcome(false, data, message, code, details, partial);
    }
}

/// <summary>filesystem.move — переміщення/перейменування в межах дозволеної області (рівень B).</summary>
public sealed class FilesystemMoveTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.move",
        Name = "Переміщення файла або папки",
        Description = "Переміщує файл або папку в дозволеній робочій області NOMAD (також виконує перейменування в іншу папку). Перезапис за замовчуванням заборонено. При копіюванні між томами джерело не видаляється, якщо копіювання не вдалося.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemWrite },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "source", Type = "string", Required = true, Description = "Джерело відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "destination", Type = "string", Required = true, Description = "Призначення (новий шлях або існуюча папка)", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "overwrite", Type = "boolean", Description = "Дозволити перезапис існуючого файла (типово false)" },
            new ToolParameterDescriptor { Name = "dryRun", Type = "boolean", Description = "Лише попередній перегляд без змін (типово false)" }
        },
        OutputSchema = new[] { "source", "destination", "type", "movedFiles", "movedDirectories", "movedBytes", "overwritten", "crossVolume", "dryRun", "operationId" },
        TimeoutMs = 60000,
        ActionDescription = "Перемістити файл або папку",
        ExpectedResult = "Об'єкт переміщено в дозволеній робочій області",
        Consequences = "Джерело зникає за старим шляхом і з'являється за новим. Перезапис існуючих файлів лише з overwrite=true.",
        Limits = new[] { "лише дозволена робоча область NOMAD", "перезапис папок заборонено", "перевірка конфліктів", "symlink/junction заборонені" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "source"), out var source, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (ws.IsWorkspaceRoot(source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Корінь робочої області не можна переміщувати.", denied: false);
        var isDir = Directory.Exists(source);
        if (!isDir && !File.Exists(source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Джерело не знайдено: {ws.DisplayRelative(source)}", denied: false);
        if (!FilesystemCopyTool.TryResolveTarget(ws, source, ToolParameters.GetString(p, "destination") ?? "", out var target, out error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Джерело і призначення збігаються.", denied: false);
        if (isDir && PathGuard.IsWithin(target, source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Неможливо перемістити папку в саму себе.", denied: false);
        var overwrite = ToolParameters.GetBool(p, "overwrite") ?? false;
        var dryRun = ToolParameters.GetBool(p, "dryRun") ?? false;
        if (Directory.Exists(target) && !dryRun)
            return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected, $"Призначення вже існує як папка: {ws.DisplayRelative(target)}", denied: false);
        if (File.Exists(target) && !overwrite && !dryRun)
            return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected, $"Файл уже існує: {ws.DisplayRelative(target)} (overwrite=false).", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(target));
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "source"), out var source, out var error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (!FilesystemCopyTool.TryResolveTarget(ws, source, ToolParameters.GetString(p, "destination") ?? "", out var target, out error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        var overwrite = ToolParameters.GetBool(p, "overwrite") ?? false;
        var dryRun = ToolParameters.GetBool(p, "dryRun") ?? false;
        var isDir = Directory.Exists(source);
        if (!isDir && !File.Exists(source))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Джерело не знайдено: {ws.DisplayRelative(source)}");
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, "Джерело і призначення збігаються.");
        if (isDir && PathGuard.IsWithin(target, source))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, "Неможливо перемістити папку в саму себе.");
        if (ws.HasReparsePoint(source) || ws.HasReparsePoint(target))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction.");

        var opId = request.RequestId;
        var sourceRel = ws.DisplayRelative(source);
        var targetRel = ws.DisplayRelative(target);

        if (dryRun)
        {
            var measure = isDir
                ? FsWalk.MeasureDirectory(source, 32, 20000, 1500, cancellationToken)
                : new DirMeasure { Files = 1, Bytes = new FileInfo(source).Length };
            var conflicts = new JsonArray();
            if (File.Exists(target)) conflicts.Add("file_exists");
            if (Directory.Exists(target)) conflicts.Add("directory_exists");
            var plan = new JsonObject
            {
                ["operation"] = "move",
                ["source"] = sourceRel,
                ["destination"] = targetRel,
                ["type"] = isDir ? "directory" : "file",
                ["files"] = measure.Files,
                ["directories"] = measure.Directories,
                ["bytes"] = measure.Bytes,
                ["overwrite"] = overwrite,
                ["conflicts"] = conflicts,
                ["approvalRequired"] = true,
                ["dryRun"] = true,
                ["operationId"] = opId
            };
            return ToolExecutionOutcome.Ok(plan, $"Попередній перегляд (dry-run): переміщення {sourceRel} → {targetRel}. Змін на диску не виконано.");
        }

        if (Directory.Exists(target))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Призначення вже існує як папка: {targetRel}");
        if (File.Exists(target) && !overwrite)
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Файл уже існує: {targetRel} (overwrite=false).");

        var measureBefore = isDir
            ? FsWalk.MeasureDirectory(source, 64, FsOps.MaxWalkEntries, 3000, cancellationToken)
            : new DirMeasure { Files = 1, Bytes = new FileInfo(source).Length };

        try
        {
            ws.EnsureRoot();
            var parent = Path.GetDirectoryName(target) ?? ws.Root;
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            if (ws.HasReparsePoint(parent))
                return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction.");
            var sourceRoot = Path.GetPathRoot(Path.GetFullPath(source));
            var targetRoot = Path.GetPathRoot(Path.GetFullPath(target));
            var crossVolume = !string.Equals(sourceRoot, targetRoot, StringComparison.OrdinalIgnoreCase);
            var overwritten = false;
            long movedFiles = 0, movedDirs = 0, movedBytes = 0;
            if (!crossVolume)
            {
                if (isDir) Directory.Move(source, target);
                else
                {
                    var existed = File.Exists(target);
                    File.Move(source, target, overwrite: existed && overwrite);
                    overwritten = existed;
                }
                movedFiles = measureBefore.Files;
                movedDirs = measureBefore.Directories;
                movedBytes = measureBefore.Bytes;
            }
            else
            {
                // Інший том: спочатку копіювання з перевіркою, і лише після успіху — видалення джерела.
                if (!FsOps.HasDiskSpace(target, measureBefore.Bytes, out var spaceError, context.Config.Resources.DiskReserveGb))
                    return ToolExecutionOutcome.Fail(ToolErrorCodes.InsufficientDiskSpace, spaceError);
                if (isDir)
                {
                    var stack = new Stack<(string Src, string Dst)>();
                    stack.Push((source, target));
                    while (stack.Count > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var (srcDir, dstDir) = stack.Pop();
                        if (!Directory.Exists(dstDir)) { Directory.CreateDirectory(dstDir); movedDirs++; }
                        foreach (var entry in new DirectoryInfo(srcDir).EnumerateFileSystemInfos())
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            var dstEntry = Path.Combine(dstDir, entry.Name);
                            if ((entry.Attributes & FileAttributes.Directory) != 0) { stack.Push((entry.FullName, dstEntry)); continue; }
                            var tmp = FsOps.TempPath(dstDir, "move");
                            try
                            {
                                var bytes = await FsOps.CopyFileStreamAsync(entry.FullName, tmp, cancellationToken);
                                File.Move(tmp, dstEntry, overwrite: File.Exists(dstEntry) && overwrite);
                                movedFiles++;
                                movedBytes += bytes;
                            }
                            catch
                            {
                                FsOps.TryDeleteFile(tmp);
                                throw;
                            }
                        }
                    }
                    if (movedFiles != measureBefore.Files)
                        return new ToolExecutionOutcome(false, null, "Копіювання перед видаленням джерела неповне; джерело збережено.", ToolErrorCodes.ExecutionFailed, "files mismatch", true);
                    Directory.Delete(source, recursive: true);
                }
                else
                {
                    var tmp = FsOps.TempPath(parent, "move");
                    try
                    {
                        var bytes = await FsOps.CopyFileStreamAsync(source, tmp, cancellationToken);
                        var srcHash = await FsOps.HashFileAsync(source, cancellationToken);
                        var dstHash = await FsOps.HashFileAsync(tmp, cancellationToken);
                        if (!string.Equals(srcHash.Hash, dstHash.Hash, StringComparison.Ordinal))
                        {
                            FsOps.TryDeleteFile(tmp);
                            return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Перевірка копії перед видаленням джерела не пройдена; джерело збережено.");
                        }
                        var existed = File.Exists(target);
                        File.Move(tmp, target, overwrite: existed && overwrite);
                        overwritten = existed;
                        File.Delete(source);
                        movedFiles = 1;
                        movedBytes = bytes;
                    }
                    catch
                    {
                        FsOps.TryDeleteFile(tmp);
                        throw;
                    }
                }
            }

            var data = new JsonObject
            {
                ["source"] = sourceRel,
                ["destination"] = targetRel,
                ["type"] = isDir ? "directory" : "file",
                ["movedFiles"] = movedFiles,
                ["movedDirectories"] = movedDirs,
                ["movedBytes"] = movedBytes,
                ["overwritten"] = overwritten,
                ["crossVolume"] = crossVolume,
                ["dryRun"] = false,
                ["operationId"] = opId
            };
            return ToolExecutionOutcome.Ok(data, $"Переміщено: {sourceRel} → {targetRel}.");
        }
        catch (OperationCanceledException)
        {
            throw new ToolPartialException(true);
        }
        catch (UnauthorizedAccessException ex)
        {
            return ToolExecutionOutcome.Fail(ToolErrorCodes.AccessDenied, "Немає доступу для переміщення.", ex.GetType().Name);
        }
        catch (IOException ex)
        {
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося перемістити об'єкт.", ex.GetType().Name + ": " + ex.Message);
        }
    }
}
