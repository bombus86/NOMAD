using System.Diagnostics;
using System.Text.Json.Nodes;
using Nomad.Core.Security;

namespace Nomad.Chat.Tools;

// ==================== ADVANCED-01F: інструменти Archive Engine (§10 ТЗ) ====================

/// <summary>archive.capabilities — можливості форматів архівів і провайдерів (рівень A).</summary>
public sealed class ArchiveCapabilitiesTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "archive.capabilities",
        Name = "Можливості архівних форматів",
        Description = "Повертає перелік форматів архівів, доступність провайдерів і підтримувані операції (list/test/extract/extractSelected/create/add/update/password), а також діючі ліміти безпеки. Ніколи не заявляє непідтримувані операції.",
        Version = "1.0.0",
        Category = ToolCategories.Archive,
        Capabilities = new[] { ToolCapabilities.ArchiveRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "format", Type = "string", Description = "Формат (zip, 7z, rar, tar, gz, tar.gz); порожньо — усі", MaxLength = 20 }
        },
        OutputSchema = new[] { "formats", "writable", "unavailable", "limits" },
        TimeoutMs = 5000,
        ActionDescription = "Отримати можливості архівних форматів",
        ExpectedResult = "Таблиця форматів, провайдерів і операцій",
        Limits = new[] { "лише фактичні можливості провайдерів", "7z/RAR недоступні без зовнішнього провайдера" }
    };

    public ToolValidationResult Validate(ToolRequest request, ToolExecutionContext context)
    {
        var format = ToolParameters.GetString(request.Parameters, "format");
        if (!string.IsNullOrWhiteSpace(format) && !ArchiveFormats.IsKnown(format))
            return ToolValidationResult.Fail(ToolErrorCodes.InvalidArgument,
                $"Невідомий формат '{format}'. Дозволено: {string.Join(", ", ArchiveFormats.All)}.");
        return ToolValidationResult.Success;
    }

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context) => ToolPrecheckResult.Success("archive.capabilities");

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var format = (ToolParameters.GetString(request.Parameters, "format") ?? "").Trim().ToLowerInvariant();
        var providers = ArchiveProviderCatalog.All.Where(p => format.Length == 0 || string.Equals(p.Format, format, StringComparison.OrdinalIgnoreCase)).ToList();
        var formats = new JsonArray();
        foreach (var p in providers)
        {
            formats.Add(new JsonObject
            {
                ["format"] = p.Format,
                ["providerId"] = p.ProviderId,
                ["displayName"] = p.DisplayName,
                ["available"] = p.Available,
                ["status"] = p.Status,
                ["operations"] = new JsonObject
                {
                    ["list"] = p.List,
                    ["test"] = p.Test,
                    ["extract"] = p.Extract,
                    ["extractSelected"] = p.ExtractSelected,
                    ["create"] = p.Create,
                    ["add"] = p.Add,
                    ["update"] = p.Update,
                    ["password"] = p.Password
                },
                ["note"] = p.Note
            });
        }
        var cfg = context.Settings;
        var data = new JsonObject
        {
            ["formats"] = formats,
            ["writable"] = new JsonArray(ArchiveFormats.Writable.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()),
            ["unavailable"] = new JsonArray(ArchiveProviderCatalog.All.Where(p => !p.Available).Select(p => (JsonNode)JsonValue.Create(p.Format)!).ToArray()),
            ["limits"] = new JsonObject
            {
                ["maxEntries"] = cfg.ArchiveMaxEntries,
                ["maxTotalBytes"] = cfg.ArchiveMaxTotalBytes,
                ["maxEntryBytes"] = cfg.ArchiveMaxEntryBytes,
                ["maxCompressionRatio"] = cfg.ArchiveMaxCompressionRatio,
                ["maxDepth"] = cfg.ArchiveMaxDepth
            }
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data,
            $"Форматів: {providers.Count}; доступні операції: перегляд/перевірка/розпакування/створення для ZIP, TAR, GZIP, TAR.GZ; 7z/RAR — PROVIDER_UNAVAILABLE."));
    }
}

/// <summary>archive.info — загальна інформація про архів (рівень A).</summary>
public sealed class ArchiveInfoTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "archive.info",
        Name = "Інформація про архів",
        Description = "Повертає формат, провайдера, кількість записів, сумарні розміри, наявність вкладених архівів. Структура архіву перевіряється на небезпечні шляхи, symlink, шифрування та ліміти.",
        Version = "1.0.0",
        Category = ToolCategories.Archive,
        Capabilities = new[] { ToolCapabilities.ArchiveRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "source", Type = "string", Required = true, Description = "Шлях до архіву відносно workspace/tools", MaxLength = 400 }
        },
        OutputSchema = new[] { "source", "format", "providerId", "entryCount", "fileCount", "directoryCount", "totalUncompressedBytes", "totalCompressedBytes", "encrypted", "nestedArchives" },
        TimeoutMs = 10000,
        ActionDescription = "Отримати інформацію про архів",
        ExpectedResult = "Формат, кількість записів, розміри, попередження",
        Limits = new[] { "лише дозволена робоча область NOMAD", "ліміти записів/розміру/глибини", "зашифровані та небезпечні архіви відхиляються" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "source"), out var full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, $"Шлях є папкою, а не архівом: {ws.DisplayRelative(full)}", denied: false);
        if (!File.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Архів не знайдено: {ws.DisplayRelative(full)}", denied: false);
        var scan = ArchiveEngine.Scan(context, full);
        if (!scan.Ok)
            return ToolPrecheckResult.Fail(scan.ErrorCode ?? ToolErrorCodes.ArchiveInvalid, scan.Message ?? "Архів недійсний.", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "source"), out var full, out var error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        if (!File.Exists(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Архів не знайдено: {ws.DisplayRelative(full)}"));
        var scan = ArchiveEngine.Scan(context, full);
        if (!scan.Ok)
            return Task.FromResult(ToolExecutionOutcome.Fail(scan.ErrorCode ?? ToolErrorCodes.ArchiveInvalid, scan.Message ?? "Архів недійсний."));
        var files = scan.Entries.Count(e => !e.IsDirectory);
        var dirs = scan.Entries.Count(e => e.IsDirectory);
        var data = new JsonObject
        {
            ["source"] = ws.DisplayRelative(full),
            ["format"] = scan.Format,
            ["providerId"] = scan.ProviderId,
            ["available"] = true,
            ["entryCount"] = scan.Entries.Count,
            ["fileCount"] = files,
            ["directoryCount"] = dirs,
            ["totalUncompressedBytes"] = scan.TotalUncompressed,
            ["totalCompressedBytes"] = scan.TotalCompressed,
            ["encrypted"] = false,
            ["nestedArchives"] = new JsonArray(scan.NestedArchives.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray())
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data,
            $"Архів {scan.Format}: записів {scan.Entries.Count} (файлів {files}, папок {dirs}), розпакований розмір {scan.TotalUncompressed} байт."));
    }
}

/// <summary>archive.list — перелік записів архіву (рівень A).</summary>
public sealed class ArchiveListTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "archive.list",
        Name = "Вміст архіву",
        Description = "Показує записи архіву (ім'я, тип, розмір, стиснений розмір, дата, коефіцієнт стиснення). Структура перевіряється на небезпечні шляхи, symlink, шифрування та ліміти.",
        Version = "1.0.0",
        Category = ToolCategories.Archive,
        Capabilities = new[] { ToolCapabilities.ArchiveRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "source", Type = "string", Required = true, Description = "Шлях до архіву відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "limit", Type = "integer", Description = "Максимум записів у відповіді (типово 200)", Min = 1, Max = 2000 }
        },
        OutputSchema = new[] { "source", "format", "providerId", "count", "totalEntries", "totalUncompressedBytes", "totalCompressedBytes", "encrypted", "truncated", "entries", "nestedArchives", "warnings" },
        TimeoutMs = 10000,
        ActionDescription = "Переглянути вміст архіву",
        ExpectedResult = "Список записів архіву",
        Limits = new[] { "лише дозволена робоча область NOMAD", "ліміти записів/розміру/глибини", "без розпакування" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "source"), out var full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, $"Шлях є папкою, а не архівом: {ws.DisplayRelative(full)}", denied: false);
        if (!File.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Архів не знайдено: {ws.DisplayRelative(full)}", denied: false);
        var scan = ArchiveEngine.Scan(context, full);
        if (!scan.Ok)
            return ToolPrecheckResult.Fail(scan.ErrorCode ?? ToolErrorCodes.ArchiveInvalid, scan.Message ?? "Архів недійсний.", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "source"), out var full, out var error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        if (!File.Exists(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Архів не знайдено: {ws.DisplayRelative(full)}"));
        var scan = ArchiveEngine.Scan(context, full);
        if (!scan.Ok)
            return Task.FromResult(ToolExecutionOutcome.Fail(scan.ErrorCode ?? ToolErrorCodes.ArchiveInvalid, scan.Message ?? "Архів недійсний."));
        var limit = Math.Clamp((int)(ToolParameters.GetInt(request.Parameters, "limit") ?? 200), 1, 2000);
        var entries = new JsonArray();
        var truncated = false;
        foreach (var e in scan.Entries)
        {
            if (entries.Count >= limit) { truncated = true; break; }
            entries.Add(new JsonObject
            {
                ["name"] = e.Name,
                ["type"] = e.IsDirectory ? "directory" : "file",
                ["sizeBytes"] = e.SizeBytes,
                ["compressedBytes"] = e.CompressedBytes,
                ["modifiedAt"] = e.ModifiedAt?.ToString("O"),
                ["encrypted"] = e.IsEncrypted,
                ["ratio"] = e.CompressedBytes > 0 ? Math.Round((double)e.SizeBytes / e.CompressedBytes, 2) : 0
            });
        }
        var warnings = new JsonArray();
        if (scan.NestedArchives.Count > 0)
            warnings.Add("Вкладені архіви не розпаковуються автоматично: " + string.Join(", ", scan.NestedArchives.Take(10)));
        var data = new JsonObject
        {
            ["source"] = ws.DisplayRelative(full),
            ["format"] = scan.Format,
            ["providerId"] = scan.ProviderId,
            ["count"] = entries.Count,
            ["totalEntries"] = scan.Entries.Count,
            ["totalUncompressedBytes"] = scan.TotalUncompressed,
            ["totalCompressedBytes"] = scan.TotalCompressed,
            ["encrypted"] = false,
            ["truncated"] = truncated,
            ["entries"] = entries,
            ["nestedArchives"] = new JsonArray(scan.NestedArchives.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
            ["warnings"] = warnings
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data,
            $"Записів архіву: {scan.Entries.Count}{(truncated ? $" (показано {entries.Count})" : "")}; розпакований розмір {scan.TotalUncompressed} байт."));
    }
}

/// <summary>archive.test — перевірка цілісності архіву (рівень A).</summary>
public sealed class ArchiveTestTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "archive.test",
        Name = "Перевірка архіву",
        Description = "Перевіряє цілісність архіву: розпаковує записи в потік без запису на диск, перевіряє CRC32 (ZIP) і контрольні суми GZIP. Зашифровані, небезпечні та надмірні архіви відхиляються.",
        Version = "1.0.0",
        Category = ToolCategories.Archive,
        Capabilities = new[] { ToolCapabilities.ArchiveRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "source", Type = "string", Required = true, Description = "Шлях до архіву відносно workspace/tools", MaxLength = 400 }
        },
        OutputSchema = new[] { "source", "format", "entriesTested", "totalBytes", "ok", "warnings" },
        TimeoutMs = 60000,
        ActionDescription = "Перевірити цілісність архіву",
        ExpectedResult = "Архів цілісний або точна помилка (ARCHIVE_CORRUPTED тощо)",
        Limits = new[] { "лише дозволена робоча область NOMAD", "ліміти розміру/записів", "без запису на диск" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "source"), out var full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (Directory.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, $"Шлях є папкою, а не архівом: {ws.DisplayRelative(full)}", denied: false);
        if (!File.Exists(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Архів не знайдено: {ws.DisplayRelative(full)}", denied: false);
        var scan = ArchiveEngine.Scan(context, full);
        if (!scan.Ok)
            return ToolPrecheckResult.Fail(scan.ErrorCode ?? ToolErrorCodes.ArchiveInvalid, scan.Message ?? "Архів недійсний.", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(full));
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, "source"), out var full, out var error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (!File.Exists(full))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Архів не знайдено: {ws.DisplayRelative(full)}");
        var scan = ArchiveEngine.Scan(context, full);
        if (!scan.Ok)
            return ToolExecutionOutcome.Fail(scan.ErrorCode ?? ToolErrorCodes.ArchiveInvalid, scan.Message ?? "Архів недійсний.");
        try
        {
            var (tested, total) = await ArchiveEngine.TestAsync(context, full, scan, cancellationToken);
            var warnings = new JsonArray();
            if (scan.NestedArchives.Count > 0)
                warnings.Add("Вкладені архіви не розпаковуються автоматично: " + string.Join(", ", scan.NestedArchives.Take(10)));
            var data = new JsonObject
            {
                ["source"] = ws.DisplayRelative(full),
                ["format"] = scan.Format,
                ["entriesTested"] = tested,
                ["totalBytes"] = total,
                ["ok"] = true,
                ["warnings"] = warnings
            };
            return ToolExecutionOutcome.Ok(data, $"Архів цілісний: {ws.DisplayRelative(full)} ({scan.Format}, перевірено записів {tested}, {total} байт).");
        }
        catch (OperationCanceledException) { throw; }
        catch (ArchiveException ex)
        {
            return ToolExecutionOutcome.Fail(ex.Code, ex.Message);
        }
        catch (IOException ex)
        {
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ArchiveCorrupted, $"Помилка читання архіву: {ex.Message}");
        }
    }
}

/// <summary>archive.create — створення архіву ZIP/TAR/TAR.GZ/GZ (рівень B; dryRun підтримується).</summary>
public sealed class ArchiveCreateTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "archive.create",
        Name = "Створення архіву",
        Description = "Створює архів із файла або папки в дозволеній робочій області NOMAD. Формат визначається розширенням призначення або параметром format: zip (типово), tar, tar.gz, gz. Архів створюється через тимчасовий файл, перевіряється та перейменовується. Перезапис за замовчуванням заборонено.",
        Version = "1.0.0",
        Category = ToolCategories.Archive,
        Capabilities = new[] { ToolCapabilities.ArchiveCreate },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "source", Type = "string", Required = true, Description = "Файл або папка для пакування відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "destination", Type = "string", Required = true, Description = "Шлях архіву (наприклад Documents.zip)", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "format", Type = "string", Description = "Формат: zip, tar, tar.gz, gz (типово — за розширенням)", AllowedValues = new[] { "zip", "tar", "tar.gz", "gz" } },
            new ToolParameterDescriptor { Name = "compression", Type = "string", Description = "Стиснення: optimal (типово), fastest, none", AllowedValues = new[] { "optimal", "fastest", "none" } },
            new ToolParameterDescriptor { Name = "overwrite", Type = "boolean", Description = "Дозволити перезапис існуючого архіву (типово false)" },
            new ToolParameterDescriptor { Name = "dryRun", Type = "boolean", Description = "Лише попередній перегляд без змін (типово false)" }
        },
        OutputSchema = new[] { "source", "destination", "format", "files", "directories", "entries", "totalBytes", "archiveBytes", "verified", "dryRun", "operationId" },
        TimeoutMs = 120000,
        ActionDescription = "Створити архів",
        ExpectedResult = "Архів створено в дозволеній робочій області та перевірено",
        Consequences = "Створення архіву. Існуючий архів перезаписується лише з overwrite=true. Джерело не змінюється.",
        Limits = new[] { "лише дозволена робоча область NOMAD", "ZIP/TAR/TAR.GZ/GZ; 7z/RAR недоступні", "перевірка вільного місця", "symlink/junction не пакуються", "перевірка цілісності після створення" }
    };

    private static string ResolveFormat(JsonObject p, string destination)
    {
        var format = (ToolParameters.GetString(p, "format") ?? "").Trim().ToLowerInvariant();
        if (format.Length == 0) format = ArchiveFormats.DetectFromName(destination);
        return format;
    }

    public ToolValidationResult Validate(ToolRequest request, ToolExecutionContext context)
    {
        var destination = ToolParameters.GetString(request.Parameters, "destination") ?? "";
        var format = ResolveFormat(request.Parameters, destination);
        if (format.Length == 0)
            return ToolValidationResult.Fail(ToolErrorCodes.UnsupportedFormat,
                "Формат архіву не визначено: вкажіть format (zip, tar, tar.gz, gz) або розширення призначення.");
        if (!ArchiveFormats.IsKnown(format))
            return ToolValidationResult.Fail(ToolErrorCodes.UnsupportedFormat, $"Формат '{format}' не підтримується.");
        return ToolValidationResult.Success;
    }

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "source"), out var source, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (ws.IsWorkspaceRoot(source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Корінь робочої області не можна запакувати.", denied: false);
        var isDir = Directory.Exists(source);
        if (!isDir && !File.Exists(source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Джерело не знайдено: {ws.DisplayRelative(source)}", denied: false);
        if (!ws.TryResolve(ToolParameters.GetString(p, "destination"), out var destination, out error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (ws.IsWorkspaceRoot(destination))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Призначення не може бути коренем робочої області.", denied: false);
        var format = ResolveFormat(p, destination);
        var provider = ArchiveProviderCatalog.Get(format);
        if (provider is null)
            return ToolPrecheckResult.Fail(ToolErrorCodes.UnsupportedFormat, $"Формат '{format}' не підтримується.", denied: false);
        if (!provider.Available)
            return ToolPrecheckResult.Fail(ToolErrorCodes.ProviderUnavailable, provider.Note, denied: false);
        if (!provider.Create)
            return ToolPrecheckResult.Fail(ToolErrorCodes.UnsupportedFormat, $"Створення формату '{format}' не підтримується провайдером.", denied: false);
        if (format == ArchiveFormats.Gzip && isDir)
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "GZIP стискає лише один файл; для папки використайте ZIP, TAR або TAR.GZ.", denied: false);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Джерело і призначення архіву збігаються.", denied: false);
        if (isDir && PathGuard.IsWithin(destination, source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Архів не можна створити всередині папки, яку пакують.", denied: false);
        if (Directory.Exists(destination))
            return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected, $"Призначення вже існує як папка: {ws.DisplayRelative(destination)}", denied: false);
        var overwrite = ToolParameters.GetBool(p, "overwrite") ?? false;
        var dryRun = ToolParameters.GetBool(p, "dryRun") ?? false;
        if (File.Exists(destination) && !overwrite && !dryRun)
            return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected, $"Архів уже існує: {ws.DisplayRelative(destination)} (overwrite=false).", denied: false);
        return ToolPrecheckResult.Success(ws.DisplayRelative(destination));
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "source"), out var source, out var error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (!ws.TryResolve(ToolParameters.GetString(p, "destination"), out var destination, out error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        var isDir = Directory.Exists(source);
        if (!isDir && !File.Exists(source))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Джерело не знайдено: {ws.DisplayRelative(source)}");
        var format = ResolveFormat(p, destination);
        var provider = ArchiveProviderCatalog.Get(format);
        if (provider is null || !provider.Available)
            return ToolExecutionOutcome.Fail(provider is null ? ToolErrorCodes.UnsupportedFormat : ToolErrorCodes.ProviderUnavailable,
                provider?.Note ?? $"Формат '{format}' не підтримується.");
        var compression = (ToolParameters.GetString(p, "compression") ?? "optimal").Trim().ToLowerInvariant();
        var overwrite = ToolParameters.GetBool(p, "overwrite") ?? false;
        var dryRun = ToolParameters.GetBool(p, "dryRun") ?? false;
        var opId = request.RequestId;
        var sourceRel = ws.DisplayRelative(source);
        var destRel = ws.DisplayRelative(destination);

        if (dryRun)
        {
            var measure = isDir
                ? FsWalk.MeasureDirectory(source, 64, FsOps.MaxWalkEntries, 2000, cancellationToken)
                : new DirMeasure { Files = 1, Bytes = new FileInfo(source).Length };
            var conflicts = new JsonArray();
            if (File.Exists(destination)) conflicts.Add("file_exists");
            if (Directory.Exists(destination)) conflicts.Add("directory_exists");
            var plan = new JsonObject
            {
                ["operation"] = "create",
                ["source"] = sourceRel,
                ["destination"] = destRel,
                ["format"] = format,
                ["files"] = measure.Files,
                ["directories"] = measure.Directories,
                ["bytes"] = measure.Bytes,
                ["conflicts"] = conflicts,
                ["dryRun"] = true,
                ["approvalRequired"] = true,
                ["operationId"] = opId
            };
            return ToolExecutionOutcome.Ok(plan,
                $"Попередній перегляд (dry-run): створення {destRel} ({format}) із {sourceRel} (файлів {measure.Files}, байт {measure.Bytes}). Змін на диску не виконано.");
        }

        if (Directory.Exists(destination))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Призначення вже існує як папка: {destRel}");
        if (File.Exists(destination) && !overwrite)
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Архів уже існує: {destRel} (overwrite=false).");
        if (format == ArchiveFormats.Gzip && isDir)
            return ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, "GZIP стискає лише один файл.");

        var measureAll = isDir
            ? FsWalk.MeasureDirectory(source, 64, FsOps.MaxWalkEntries, 3000, cancellationToken)
            : new DirMeasure { Files = 1, Bytes = new FileInfo(source).Length };
        if (!FsOps.HasDiskSpace(destination, measureAll.Bytes + 1024 * 1024, out var spaceError, context.Config.Resources.DiskReserveGb))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.InsufficientDiskSpace, spaceError);

        var parent = Path.GetDirectoryName(destination) ?? ws.Root;
        var tempPath = "";
        try
        {
            ws.EnsureRoot();
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            if (ws.HasReparsePoint(parent) || ws.HasReparsePoint(destination))
                return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction.");
            tempPath = Path.Combine(parent, $".nomad-archive-{opId}{ArchiveFormats.ExtensionFor(format)}");
            if (File.Exists(tempPath)) File.Delete(tempPath);
            var created = await ArchiveEngine.CreateAsync(context, source, tempPath, format, compression, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // Перевірка створеного архіву перед перейменуванням.
            var verifyScan = ArchiveEngine.Scan(context, tempPath);
            if (!verifyScan.Ok)
            {
                FsOps.TryDeleteFile(tempPath);
                return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Перевірка створеного архіву не пройдена: " + verifyScan.Message);
            }
            var (tested, _) = await ArchiveEngine.TestAsync(context, tempPath, verifyScan, cancellationToken);
            var archiveBytes = new FileInfo(tempPath).Length;
            var existedBefore = File.Exists(destination);
            if (existedBefore && !overwrite)
            {
                FsOps.TryDeleteFile(tempPath);
                return ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Архів уже існує: {destRel} (overwrite=false).");
            }
            File.Move(tempPath, destination, overwrite: existedBefore);
            tempPath = "";

            var data = new JsonObject
            {
                ["source"] = sourceRel,
                ["destination"] = destRel,
                ["format"] = format,
                ["files"] = created.Files,
                ["directories"] = created.Directories,
                ["entries"] = created.Files + created.Directories,
                ["totalBytes"] = created.TotalBytes,
                ["archiveBytes"] = archiveBytes,
                ["verified"] = true,
                ["testedEntries"] = tested,
                ["skippedLinks"] = created.SkippedLinks,
                ["dryRun"] = false,
                ["operationId"] = opId
            };
            return ToolExecutionOutcome.Ok(data,
                $"Архів створено та перевірено: {destRel} ({format}, файлів {created.Files}, папок {created.Directories}, {archiveBytes} байт).");
        }
        catch (OperationCanceledException)
        {
            var partial = tempPath.Length > 0 && !FsOps.TryDeleteFile(tempPath);
            throw new ToolPartialException(partial);
        }
        catch (ArchiveException ex)
        {
            FsOps.TryDeleteFile(tempPath);
            return ToolExecutionOutcome.Fail(ex.Code, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            FsOps.TryDeleteFile(tempPath);
            return ToolExecutionOutcome.Fail(ToolErrorCodes.AccessDenied, "Немає доступу для створення архіву.", ex.GetType().Name);
        }
        catch (IOException ex)
        {
            FsOps.TryDeleteFile(tempPath);
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося створити архів.", ex.GetType().Name + ": " + ex.Message);
        }
    }
}

/// <summary>Спільна база archive.extract / archive.extract_selected (рівень B).</summary>
public abstract class ArchiveExtractToolBase : ITool
{
    public abstract ToolDescriptor Descriptor { get; }
    protected virtual bool RequireSelected => false;

    internal static List<string> ParseSelection(JsonObject p)
    {
        var raw = ToolParameters.GetString(p, "selectedEntries") ?? "";
        return raw.Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static List<ArchiveEntryInfo> Select(ArchiveScanResult scan, List<string> selection, out List<string> missing)
    {
        missing = new List<string>();
        if (selection.Count == 0) return scan.Entries.ToList();
        var selected = new List<ArchiveEntryInfo>();
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sel in selection)
        {
            var norm = sel.Replace('\\', '/').Trim('/');
            var found = false;
            foreach (var e in scan.Entries)
            {
                var name = e.Name.Replace('\\', '/').TrimEnd('/');
                if (string.Equals(name, norm, StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith(norm + "/", StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    if (matched.Add(e.Name)) selected.Add(e);
                }
            }
            if (!found) missing.Add(sel);
        }
        return selected;
    }

    public ToolValidationResult Validate(ToolRequest request, ToolExecutionContext context)
    {
        if (!string.IsNullOrEmpty(ToolParameters.GetString(request.Parameters, "password")))
            return ToolValidationResult.Fail(ToolErrorCodes.ArchiveEncrypted,
                "Введення пароля архіву не підтримується: NOMAD не має безпечного способу передати пароль, а паролі ніколи не зберігаються й не журналюються. Зашифровані архіви не розпаковуються.");
        if (RequireSelected && ParseSelection(request.Parameters).Count == 0)
            return ToolValidationResult.Fail(ToolErrorCodes.InvalidArgument, "Вкажіть selectedEntries — записи архіву для розпакування.");
        return ToolValidationResult.Success;
    }

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "source"), out var source, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (Directory.Exists(source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, $"Шлях є папкою, а не архівом: {ws.DisplayRelative(source)}", denied: false);
        if (!File.Exists(source))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Архів не знайдено: {ws.DisplayRelative(source)}", denied: false);
        if (!ws.TryResolve(ToolParameters.GetString(p, "destination"), out var destination, out error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (File.Exists(destination))
            return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected, $"Призначення є файлом, а не папкою: {ws.DisplayRelative(destination)}", denied: false);
        var scan = ArchiveEngine.Scan(context, source);
        if (!scan.Ok)
            return ToolPrecheckResult.Fail(scan.ErrorCode ?? ToolErrorCodes.ArchiveInvalid, scan.Message ?? "Архів недійсний.", denied: false);
        var selection = ParseSelection(p);
        if (RequireSelected && selection.Count == 0)
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Вкажіть selectedEntries — записи архіву для розпакування.", denied: false);
        var selected = Select(scan, selection, out var missing);
        if (missing.Count > 0)
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, $"Записи не знайдено в архіві: {string.Join(", ", missing.Take(5))}", denied: false);
        var overwrite = ToolParameters.GetBool(p, "overwrite") ?? false;
        var dryRun = ToolParameters.GetBool(p, "dryRun") ?? false;
        foreach (var e in selected)
        {
            if (e.IsDirectory) continue;
            if (!ArchiveEngine.TryNormalizeEntryName(e.Name, out var normalized, out var nameError))
                return ToolPrecheckResult.Fail(ToolErrorCodes.ArchiveUnsafe, $"Небезпечний запис архіву: {nameError}", denied: false);
            var target = Path.GetFullPath(Path.Combine(destination, normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!PathGuard.IsWithin(target, destination))
                return ToolPrecheckResult.Fail(ToolErrorCodes.ArchiveUnsafe, $"Запис '{e.Name}' виходить за межі каталогу призначення.", denied: false);
            if ((File.Exists(target) || Directory.Exists(target)) && !overwrite && !dryRun)
                return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected,
                    $"Конфлікт: '{normalized}' уже існує в каталозі призначення (overwrite=false).", denied: false);
        }
        return ToolPrecheckResult.Success(ws.DisplayRelative(destination));
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "source"), out var source, out var error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (!ws.TryResolve(ToolParameters.GetString(p, "destination"), out var destination, out error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (!File.Exists(source))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Архів не знайдено: {ws.DisplayRelative(source)}");
        if (File.Exists(destination))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Призначення є файлом, а не папкою: {ws.DisplayRelative(destination)}");
        var scan = ArchiveEngine.Scan(context, source);
        if (!scan.Ok)
            return ToolExecutionOutcome.Fail(scan.ErrorCode ?? ToolErrorCodes.ArchiveInvalid, scan.Message ?? "Архів недійсний.");
        var selection = ParseSelection(p);
        var selected = Select(scan, selection, out var missing);
        if (missing.Count > 0)
            return ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, $"Записи не знайдено в архіві: {string.Join(", ", missing.Take(5))}");
        var overwrite = ToolParameters.GetBool(p, "overwrite") ?? false;
        var dryRun = ToolParameters.GetBool(p, "dryRun") ?? false;
        var opId = request.RequestId;
        var sourceRel = ws.DisplayRelative(source);
        var destRel = ws.DisplayRelative(destination);

        var files = selected.Where(e => !e.IsDirectory).ToList();
        var dirs = selected.Count(e => e.IsDirectory);
        var totalBytes = files.Sum(e => e.SizeBytes);
        var nested = selected.Where(e => !e.IsDirectory && ArchiveEngine.TryNormalizeEntryName(e.Name, out var n, out _) && ArchiveEngine.IsNestedArchiveName(n))
            .Select(e => e.Name).ToList();
        var warnings = new JsonArray();
        if (nested.Count > 0)
            warnings.Add("Вкладені архіви не розпаковуються автоматично (розпаковані як файли): " + string.Join(", ", nested.Take(10)));

        if (dryRun)
        {
            var conflicts = new JsonArray();
            foreach (var e in files)
            {
                if (!ArchiveEngine.TryNormalizeEntryName(e.Name, out var normalized, out _)) continue;
                var target = Path.GetFullPath(Path.Combine(destination, normalized.Replace('/', Path.DirectorySeparatorChar)));
                if (File.Exists(target) || Directory.Exists(target))
                    conflicts.Add(normalized);
            }
            var plan = new JsonObject
            {
                ["operation"] = "extract",
                ["source"] = sourceRel,
                ["destination"] = destRel,
                ["format"] = scan.Format,
                ["entries"] = selected.Count,
                ["files"] = files.Count,
                ["directories"] = dirs,
                ["totalBytes"] = totalBytes,
                ["conflicts"] = conflicts,
                ["nestedArchives"] = new JsonArray(nested.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
                ["warnings"] = warnings.DeepClone(),
                ["overwrite"] = overwrite,
                ["dryRun"] = true,
                ["approvalRequired"] = true,
                ["operationId"] = opId
            };
            return ToolExecutionOutcome.Ok(plan,
                $"Попередній перегляд (dry-run): розпакування {sourceRel} → {destRel} (записів {selected.Count}, файлів {files.Count}, байт {totalBytes}, конфліктів {conflicts.Count}). Змін на диску не виконано.");
        }

        if (ws.HasReparsePoint(destination))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях призначення проходить через symlink/junction.");

        var limit = ArchiveLimits.From(context.Settings);
        if (totalBytes > limit.MaxTotalBytes)
            return ToolExecutionOutcome.Fail(ToolErrorCodes.ArchiveLimitExceeded,
                $"Розпакований розмір вибраних записів перевищує ліміт ({limit.MaxTotalBytes} байт).");
        if (!FsOps.HasDiskSpace(destination, totalBytes, out var spaceError, context.Config.Resources.DiskReserveGb))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.InsufficientDiskSpace, spaceError);

        try
        {
            var result = await ArchiveEngine.ExtractAsync(context, source, scan, destination, selected, overwrite, cancellationToken);
            var data = new JsonObject
            {
                ["source"] = sourceRel,
                ["destination"] = destRel,
                ["format"] = scan.Format,
                ["processedEntries"] = result.ProcessedEntries,
                ["createdFiles"] = result.CreatedFiles,
                ["createdDirectories"] = result.CreatedDirectories,
                ["totalBytes"] = result.TotalBytes,
                ["skipped"] = result.Skipped,
                ["overwritten"] = result.Overwritten,
                ["nestedArchives"] = new JsonArray(nested.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
                ["warnings"] = warnings.DeepClone(),
                ["errors"] = new JsonArray(),
                ["dryRun"] = false,
                ["operationId"] = opId
            };
            return ToolExecutionOutcome.Ok(data,
                $"Розпаковано: {sourceRel} → {destRel} (записів {result.ProcessedEntries}, створено файлів {result.CreatedFiles}, папок {result.CreatedDirectories}, {result.TotalBytes} байт).");
        }
        catch (OperationCanceledException)
        {
            throw new ToolPartialException(true);
        }
        catch (ArchiveException ex)
        {
            var partial = ex.Code is ToolErrorCodes.ArchiveLimitExceeded or ToolErrorCodes.ArchiveCorrupted or ToolErrorCodes.ConflictDetected;
            return new ToolExecutionOutcome(false,
                partial ? new JsonObject { ["source"] = sourceRel, ["destination"] = destRel, ["partial"] = true, ["operationId"] = opId } : null,
                ex.Message, ex.Code, null, partial);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new ToolExecutionOutcome(false, null, "Немає доступу для розпакування архіву.", ToolErrorCodes.AccessDenied, ex.GetType().Name, true);
        }
        catch (IOException ex)
        {
            return new ToolExecutionOutcome(false, null, "Помилка розпакування архіву.", ToolErrorCodes.ExecutionFailed, ex.GetType().Name + ": " + ex.Message, true);
        }
    }
}

/// <summary>archive.extract — розпакування архіву в папку призначення (рівень B).</summary>
public sealed class ArchiveExtractTool : ArchiveExtractToolBase
{
    public override ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "archive.extract",
        Name = "Розпакування архіву",
        Description = "Розпаковує архів (ZIP, TAR, TAR.GZ, GZIP) у папку призначення в дозволеній робочій області NOMAD. Перед розпакуванням перевіряються Zip Slip, абсолютні шляхи, symlink, шифрування, ліміти та конфлікти. Вкладені архіви не розпаковуються автоматично. dryRun=true повертає план без змін.",
        Version = "1.0.0",
        Category = ToolCategories.Archive,
        Capabilities = new[] { ToolCapabilities.ArchiveExtract },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "source", Type = "string", Required = true, Description = "Шлях до архіву відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "destination", Type = "string", Required = true, Description = "Папка призначення відносно workspace/tools (буде створена за потреби)", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "overwrite", Type = "boolean", Description = "Дозволити перезапис існуючих файлів (типово false)" },
            new ToolParameterDescriptor { Name = "selectedEntries", Type = "string", Description = "Необов'язково: імена записів або папок через кому/новий рядок", MaxLength = 8000 },
            new ToolParameterDescriptor { Name = "password", Type = "string", Description = "Пароль (не підтримується; ніколи не журналюється; зашифровані архіви відхиляються)", MaxLength = 200 },
            new ToolParameterDescriptor { Name = "dryRun", Type = "boolean", Description = "Лише попередній перегляд без змін (типово false)" }
        },
        OutputSchema = new[] { "source", "destination", "format", "processedEntries", "createdFiles", "createdDirectories", "totalBytes", "skipped", "overwritten", "nestedArchives", "warnings", "errors", "dryRun", "operationId" },
        TimeoutMs = 120000,
        ActionDescription = "Розпакувати архів",
        ExpectedResult = "Файли архіву створені в папці призначення",
        Consequences = "Створення файлів і папок у папці призначення. Існуючі файли перезаписуються лише з overwrite=true. Часткові зміни можливі при скасуванні.",
        Limits = new[] { "лише дозволена робоча область NOMAD", "Zip Slip / абсолютні шляхи / symlink заборонені", "ліміти записів, розміру, глибини, коефіцієнта стиснення", "вкладені архіви не розпаковуються автоматично", "перевірка вільного місця" }
    };
}

/// <summary>archive.extract_selected — вибіркове розпакування записів архіву (рівень B).</summary>
public sealed class ArchiveExtractSelectedTool : ArchiveExtractToolBase
{
    protected override bool RequireSelected => true;

    public override ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "archive.extract_selected",
        Name = "Вибіркове розпакування архіву",
        Description = "Розпаковує лише вибрані записи (файли або папки) архіву ZIP/TAR/TAR.GZ у папку призначення. Потрібен параметр selectedEntries. Ті самі перевірки безпеки, що й для archive.extract.",
        Version = "1.0.0",
        Category = ToolCategories.Archive,
        Capabilities = new[] { ToolCapabilities.ArchiveExtract },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "source", Type = "string", Required = true, Description = "Шлях до архіву відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "destination", Type = "string", Required = true, Description = "Папка призначення відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "selectedEntries", Type = "string", Required = true, Description = "Імена записів або папок через кому/новий рядок", MaxLength = 8000 },
            new ToolParameterDescriptor { Name = "overwrite", Type = "boolean", Description = "Дозволити перезапис існуючих файлів (типово false)" },
            new ToolParameterDescriptor { Name = "password", Type = "string", Description = "Пароль (не підтримується; ніколи не журналюється)", MaxLength = 200 },
            new ToolParameterDescriptor { Name = "dryRun", Type = "boolean", Description = "Лише попередній перегляд без змін (типово false)" }
        },
        OutputSchema = new[] { "source", "destination", "format", "processedEntries", "createdFiles", "createdDirectories", "totalBytes", "skipped", "overwritten", "nestedArchives", "warnings", "errors", "dryRun", "operationId" },
        TimeoutMs = 120000,
        ActionDescription = "Розпакувати вибрані записи архіву",
        ExpectedResult = "Вибрані файли архіву створені в папці призначення",
        Consequences = "Створення вибраних файлів і папок у папці призначення. Існуючі файли перезаписуються лише з overwrite=true.",
        Limits = new[] { "лише дозволена робоча область NOMAD", "Zip Slip / абсолютні шляхи / symlink заборонені", "ліміти записів, розміру, глибини, коефіцієнта стиснення", "GZIP не підтримує вибіркове розпакування" }
    };
}
