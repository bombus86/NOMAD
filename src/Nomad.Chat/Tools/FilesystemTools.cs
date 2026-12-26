using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Nomad.Core.Security;

namespace Nomad.Chat.Tools;

/// <summary>Спільні помічники файлових інструментів (робоча область workspace/tools, §16 ТЗ).</summary>
internal static class FilesystemToolHelpers
{
    public static readonly string[] TextExtensions =
    {
        ".txt", ".md", ".json", ".xml", ".csv", ".yaml", ".yml", ".log", ".ini", ".cfg"
    };

    public static ToolPrecheckResult ResolveInWorkspace(ToolExecutionContext context, string? userPath, out string fullPath, out ToolWorkspace workspace)
    {
        workspace = ToolWorkspace.FromConfig(context.Paths, context.Config);
        if (!workspace.TryResolve(userPath, out fullPath, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        return ToolPrecheckResult.Success(workspace.DisplayRelative(fullPath));
    }

    public static bool IsAllowedTextExtension(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return TextExtensions.Contains(ext, StringComparer.Ordinal);
    }
}

/// <summary>filesystem.info — інформація про файл або папку в дозволеній області (рівень A, §15.7 ТЗ).</summary>
public sealed class FilesystemInfoTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.info",
        Name = "Інформація про файл або папку",
        Description = "Повертає ім'я, тип, розмір, дати створення/зміни та атрибути файла або папки в робочій області NOMAD (workspace/tools).",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Required = true, Description = "Шлях відносно workspace/tools (або абсолютний усередині нього)", MaxLength = 400 }
        },
        OutputSchema = new[] { "path", "name", "type", "sizeBytes", "createdAt", "modifiedAt", "attributes" },
        TimeoutMs = 5000,
        ActionDescription = "Отримати інформацію про файл або папку",
        ExpectedResult = "Ім'я, тип, розмір, дати, атрибути",
        Limits = new[] { "лише робоча область workspace/tools; symlink/junction заборонені" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var path = ToolParameters.GetString(request.Parameters, "path");
        var resolve = FilesystemToolHelpers.ResolveInWorkspace(context, path, out var full, out var ws);
        if (!resolve.Ok) return resolve;
        if (!File.Exists(full) && !Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Файл або папку не знайдено: {ws.DisplayRelative(full)}", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = ToolParameters.GetString(request.Parameters, "path");
        var ws = ToolWorkspace.FromConfig(context.Paths, context.Config);
        if (!ws.TryResolve(path, out var full, out var error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        if (ws.HasReparsePoint(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction."));

        FileSystemInfo info = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
        if (!info.Exists)
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Файл або папку не знайдено: {ws.DisplayRelative(full)}"));

        var isDir = info is DirectoryInfo;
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
        return Task.FromResult(ToolExecutionOutcome.Ok(data, $"Інформацію отримано: {ws.DisplayRelative(full)}."));
    }
}

/// <summary>filesystem.list — перегляд вмісту дозволеної папки (рівень A, §15.8 ТЗ). Без рекурсії за замовчуванням.</summary>
public sealed class FilesystemListTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.list",
        Name = "Вміст папки",
        Description = "Показує вміст папки в робочій області NOMAD (workspace/tools). За замовчуванням без рекурсії; кількість записів, глибина та час обмежені.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Description = "Папка відносно workspace/tools; порожньо — корінь робочої області", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "limit", Type = "integer", Description = "Максимум записів (типово 100)", Min = 1, Max = 2000 },
            new ToolParameterDescriptor { Name = "recursive", Type = "boolean", Description = "Рекурсивний обхід (типово false)" },
            new ToolParameterDescriptor { Name = "depth", Type = "integer", Description = "Глибина вкладеності при recursive=true (1–3)", Min = 1, Max = 3 }
        },
        OutputSchema = new[] { "path", "exists", "count", "truncated", "skippedLinks", "items" },
        TimeoutMs = 5000,
        ActionDescription = "Переглянути вміст папки",
        ExpectedResult = "Список файлів і папок у робочій області",
        Limits = new[] { "лише workspace/tools", "без рекурсії за замовчуванням", "ліміт записів і глибини", "symlink/junction не обходяться" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var path = ToolParameters.GetString(request.Parameters, "path");
        if (string.IsNullOrWhiteSpace(path))
        {
            var ws0 = ToolWorkspace.FromConfig(context.Paths, context.Config);
            return ToolPrecheckResult.Success(".");
        }
        var resolve = FilesystemToolHelpers.ResolveInWorkspace(context, path, out var full, out var ws);
        if (!resolve.Ok) return resolve;
        if (File.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidParameters, $"Шлях не є папкою: {ws.DisplayRelative(full)}", denied: false);
        if (!Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Папку не знайдено: {ws.DisplayRelative(full)}", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var p = request.Parameters;
        var path = ToolParameters.GetString(p, "path");
        var ws = ToolWorkspace.FromConfig(context.Paths, context.Config);
        string full;
        if (string.IsNullOrWhiteSpace(path))
        {
            full = ws.Root;
        }
        else if (!ws.TryResolve(path, out full, out var error))
        {
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        }

        var recursive = ToolParameters.GetBool(p, "recursive") ?? false;
        var depth = Math.Clamp((int)(ToolParameters.GetInt(p, "depth") ?? 1), 1, 3);
        var maxLimit = Math.Max(1, context.Settings.MaxResultItems);
        var limit = Math.Clamp((int)(ToolParameters.GetInt(p, "limit") ?? 100), 1, maxLimit);

        if (!Directory.Exists(full))
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                var empty = new JsonObject
                {
                    ["path"] = ".", ["exists"] = false, ["count"] = 0, ["truncated"] = false, ["skippedLinks"] = 0,
                    ["items"] = new JsonArray()
                };
                return Task.FromResult(ToolExecutionOutcome.Ok(empty, "Робоча область ще порожня."));
            }
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Папку не знайдено: {ws.DisplayRelative(full)}"));
        }
        if (ws.HasReparsePoint(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction."));

        var items = new JsonArray();
        var truncated = false;
        var skippedLinks = 0;
        var sw = Stopwatch.StartNew();
        var budgetMs = Math.Max(500, Descriptor.TimeoutMs - 1200);

        void Walk(string dir, int level)
        {
            if (truncated) return;
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos(); }
            catch { return; }
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sw.ElapsedMilliseconds > budgetMs) { truncated = true; return; }
                if (items.Count >= limit) { truncated = true; return; }
                var isDir = (entry.Attributes & FileAttributes.Directory) != 0;
                var isLink = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                if (isLink) { skippedLinks++; continue; }
                items.Add(new JsonObject
                {
                    ["name"] = entry.Name,
                    ["path"] = ws.DisplayRelative(entry.FullName),
                    ["type"] = isDir ? "directory" : "file",
                    ["sizeBytes"] = isDir ? null : JsonValue.Create(((FileInfo)entry).Length),
                    ["modifiedAt"] = entry.LastWriteTime.ToString("O")
                });
                if (isDir && recursive && level < depth)
                    Walk(entry.FullName, level + 1);
                if (truncated) return;
            }
        }

        Walk(full, 1);
        var data = new JsonObject
        {
            ["path"] = string.IsNullOrWhiteSpace(path) ? "." : ws.DisplayRelative(full),
            ["exists"] = true,
            ["count"] = items.Count,
            ["truncated"] = truncated,
            ["skippedLinks"] = skippedLinks,
            ["recursive"] = recursive,
            ["depth"] = recursive ? depth : 1,
            ["items"] = items
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, $"Елементів: {items.Count}{(truncated ? " (список обрізано)" : "")}."));
    }
}

/// <summary>filesystem.read_text — читання текстового файла в дозволеній області (рівень A, §15.9 ТЗ).</summary>
public sealed class FilesystemReadTextTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.read_text",
        Name = "Читання текстового файла",
        Description = "Читає текстовий файл (TXT, MD, JSON, XML, CSV, YAML, LOG, INI, CFG) у робочій області NOMAD. Розмір файла та обсяг результату обмежені.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Required = true, Description = "Шлях до файла відносно workspace/tools", MaxLength = 400 }
        },
        OutputSchema = new[] { "path", "name", "extension", "sizeBytes", "encoding", "truncated", "chars", "content" },
        TimeoutMs = 8000,
        ActionDescription = "Прочитати текстовий файл",
        ExpectedResult = "Вміст текстового файла",
        Limits = new[] { "лише workspace/tools", "лише текстові розширення TXT/MD/JSON/XML/CSV/YAML/LOG/INI/CFG", "ліміт розміру файла та обсягу результату" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var path = ToolParameters.GetString(request.Parameters, "path");
        var resolve = FilesystemToolHelpers.ResolveInWorkspace(context, path, out var full, out var ws);
        if (!resolve.Ok) return resolve;
        if (Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidParameters, $"Шлях є папкою, а не файлом: {ws.DisplayRelative(full)}", denied: false);
        if (!File.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Файл не знайдено: {ws.DisplayRelative(full)}", denied: false);
        if (!FilesystemToolHelpers.IsAllowedTextExtension(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.ValidationFailed,
                $"Розширення '{Path.GetExtension(full)}' не підтримується для читання тексту. Дозволено: {string.Join(", ", FilesystemToolHelpers.TextExtensions)}.", denied: false);
        var max = context.Settings.MaxTextFileSizeBytes;
        var size = new FileInfo(full).Length;
        if (size > max)
            return ToolPrecheckResult.Fail(ToolErrorCodes.ResourceLimitExceeded, $"Файл завеликий: {size} байт (ліміт {max} байт).", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var path = ToolParameters.GetString(request.Parameters, "path");
        var ws = ToolWorkspace.FromConfig(context.Paths, context.Config);
        if (!ws.TryResolve(path, out var full, out var error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (ws.HasReparsePoint(full))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction.");
        if (!File.Exists(full))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Файл не знайдено: {ws.DisplayRelative(full)}");
        if (!FilesystemToolHelpers.IsAllowedTextExtension(full))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ValidationFailed, $"Розширення '{Path.GetExtension(full)}' не підтримується для читання тексту.");
        var max = context.Settings.MaxTextFileSizeBytes;
        var info = new FileInfo(full);
        if (info.Length > max)
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ResourceLimitExceeded, $"Файл завеликий: {info.Length} байт (ліміт {max} байт).");

        byte[] bytes;
        try
        {
            await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            bytes = new byte[info.Length];
            var offset = 0;
            while (offset < bytes.Length)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(offset, bytes.Length - offset), cancellationToken);
                if (read == 0) break;
                offset += read;
            }
            if (offset < bytes.Length) Array.Resize(ref bytes, offset);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося прочитати файл.", ex.GetType().Name + ": " + ex.Message);
        }

        string content;
        try
        {
            content = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetString(bytes);
            if (content.Length > 0 && content[0] == '\uFEFF') content = content[1..];
        }
        catch (Exception ex)
        {
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося декодувати текст файла.", ex.GetType().Name + ": " + ex.Message);
        }

        var maxChars = Math.Max(500, context.Settings.MaxResultChars);
        var truncated = content.Length > maxChars;
        if (truncated) content = content[..maxChars];

        var data = new JsonObject
        {
            ["path"] = ws.DisplayRelative(full),
            ["name"] = info.Name,
            ["extension"] = info.Extension.ToLowerInvariant(),
            ["sizeBytes"] = bytes.Length,
            ["encoding"] = "utf-8",
            ["truncated"] = truncated,
            ["chars"] = content.Length,
            ["content"] = content
        };
        return ToolExecutionOutcome.Ok(data, truncated
            ? $"Файл прочитано (показано перші {content.Length} символів; файл обрізано)."
            : $"Файл прочитано: {ws.DisplayRelative(full)} ({bytes.Length} байт).");
    }
}

/// <summary>filesystem.write_text — створення текстового файла в робочій області (рівень B, §15.10 ТЗ).</summary>
public sealed class FilesystemWriteTextTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.write_text",
        Name = "Створення текстового файла",
        Description = "Створює текстовий файл у робочій області NOMAD (workspace/tools). Потрібне підтвердження користувача; перезапис існуючого файла за замовчуванням заборонено.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemWrite },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Required = true, Description = "Шлях до файла відносно workspace/tools (наприклад hello.txt або notes/hello.txt)", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "content", Type = "string", Required = true, Description = "Текстовий вміст файла (UTF-8)" },
            new ToolParameterDescriptor { Name = "overwrite", Type = "boolean", Description = "Дозволити перезапис існуючого файла (типово false)" }
        },
        OutputSchema = new[] { "path", "fullPath", "bytes", "created", "overwritten" },
        TimeoutMs = 8000,
        ActionDescription = "Створити текстовий файл",
        ExpectedResult = "Текстовий файл створено в робочій області NOMAD; повертається фактичний шлях",
        Consequences = "Створення нового файла в workspace/tools. Перезапис існуючого файла заборонено, якщо overwrite=false. Файли поза workspace/tools недоступні.",
        Limits = new[] { "лише workspace/tools", "ліміт розміру файла", "перезапис лише з overwrite=true і підтвердженням", "без symlink/junction" }
    };

    public ToolValidationResult Validate(ToolRequest request, ToolExecutionContext context)
    {
        var content = ToolParameters.GetString(request.Parameters, "content") ?? "";
        var bytes = Encoding.UTF8.GetByteCount(content);
        var max = context.Settings.MaxTextFileSizeBytes;
        if (bytes > max)
            return ToolValidationResult.Fail(ToolErrorCodes.ResourceLimitExceeded, $"Вміст завеликий: {bytes} байт (ліміт {max} байт).");
        return ToolValidationResult.Success;
    }

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var path = ToolParameters.GetString(request.Parameters, "path");
        var resolve = FilesystemToolHelpers.ResolveInWorkspace(context, path, out var full, out var ws);
        if (!resolve.Ok) return resolve;
        if (string.Equals(full, ws.Root, StringComparison.OrdinalIgnoreCase))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidParameters, "Шлях має вказувати на файл, а не на корінь робочої області.", denied: true);
        if (Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileAlreadyExists, $"Шлях '{ws.DisplayRelative(full)}' є папкою; створення файла з таким іменем неможливе.", denied: true, ws.DisplayRelative(full));
        var overwrite = ToolParameters.GetBool(request.Parameters, "overwrite") ?? false;
        if (File.Exists(full) && !overwrite)
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileAlreadyExists,
                $"Файл уже існує: {ws.DisplayRelative(full)}. Перезапис заборонено (overwrite=false).", denied: true, ws.DisplayRelative(full));
        var content = ToolParameters.GetString(request.Parameters, "content") ?? "";
        var bytes = Encoding.UTF8.GetByteCount(content);
        var max = context.Settings.MaxTextFileSizeBytes;
        if (bytes > max)
            return ToolPrecheckResult.Fail(ToolErrorCodes.ResourceLimitExceeded, $"Вміст завеликий: {bytes} байт (ліміт {max} байт).", denied: false, ws.DisplayRelative(full));
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var path = ToolParameters.GetString(request.Parameters, "path");
        var content = ToolParameters.GetString(request.Parameters, "content") ?? "";
        var overwrite = ToolParameters.GetBool(request.Parameters, "overwrite") ?? false;
        var ws = ToolWorkspace.FromConfig(context.Paths, context.Config);
        if (!ws.TryResolve(path, out var full, out var error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (string.Equals(full, ws.Root, StringComparison.OrdinalIgnoreCase) || Directory.Exists(full))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.FileAlreadyExists, "Шлях вказує на папку; створення файла неможливе.");
        if (ws.HasReparsePoint(full))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction.");

        var bytes = Encoding.UTF8.GetBytes(content);
        var max = context.Settings.MaxTextFileSizeBytes;
        if (bytes.Length > max)
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ResourceLimitExceeded, $"Вміст завеликий: {bytes.Length} байт (ліміт {max} байт).");

        var existedBefore = File.Exists(full);
        if (existedBefore && !overwrite)
            return ToolExecutionOutcome.Fail(ToolErrorCodes.FileAlreadyExists, $"Файл уже існує: {ws.DisplayRelative(full)}. Перезапис заборонено.");

        var tempPath = "";
        try
        {
            ws.EnsureRoot();
            var parent = Path.GetDirectoryName(full) ?? ws.Root;
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            if (ws.HasReparsePoint(full) || ws.HasReparsePoint(parent))
                return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction.");

            tempPath = Path.Combine(parent, "." + Path.GetFileName(full) + ".tmp-" + Guid.NewGuid().ToString("N")[..8]);
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var overwritten = false;
            if (File.Exists(full))
            {
                if (!overwrite)
                {
                    TryDelete(tempPath);
                    return ToolExecutionOutcome.Fail(ToolErrorCodes.FileAlreadyExists, $"Файл уже існує: {ws.DisplayRelative(full)}. Перезапис заборонено.");
                }
                File.Move(tempPath, full, overwrite: true);
                overwritten = true;
            }
            else
            {
                File.Move(tempPath, full, overwrite: false);
            }
            tempPath = "";

            var data = new JsonObject
            {
                ["path"] = ws.DisplayRelative(full),
                ["fullPath"] = full,
                ["bytes"] = bytes.Length,
                ["created"] = !existedBefore,
                ["overwritten"] = overwritten
            };
            var message = overwritten
                ? $"Файл перезаписано: {ws.DisplayRelative(full)}"
                : $"Файл створено: {ws.DisplayRelative(full)}";
            return ToolExecutionOutcome.Ok(data, message);
        }
        catch (OperationCanceledException)
        {
            var partial = tempPath.Length > 0 && !TryDelete(tempPath);
            throw new ToolPartialException(partial);
        }
        catch (IOException ex)
        {
            TryDelete(tempPath);
            if (!overwrite && File.Exists(full))
                return ToolExecutionOutcome.Fail(ToolErrorCodes.FileAlreadyExists, $"Файл уже існує: {ws.DisplayRelative(full)}. Перезапис заборонено.");
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося записати файл.", ex.GetType().Name + ": " + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            TryDelete(tempPath);
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Немає доступу для запису файла.", ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (path.Length > 0 && File.Exists(path)) File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>Внутрішній сигнал: операцію скасовано після можливої часткової зміни (тимчасовий файл не прибрано).</summary>
internal sealed class ToolPartialException : OperationCanceledException
{
    public bool PartialChanges { get; }
    public ToolPartialException(bool partialChanges) : base("Операцію скасовано.")
    {
        PartialChanges = partialChanges;
    }
}
