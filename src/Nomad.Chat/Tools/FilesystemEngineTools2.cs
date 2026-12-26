using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Nomad.Core.Security;

namespace Nomad.Chat.Tools;

/// <summary>filesystem.rename — перейменування файла/папки або пакетне перейменування за планом (рівень B).</summary>
public sealed class FilesystemRenameTool : ITool
{
    public const int MaxBatchItems = 100;

    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.rename",
        Name = "Перейменування файла або папки",
        Description = "Перейменовує файл або папку в межах тієї самої папки (path + newName) або виконує пакетне перейменування за планом (items: рядки «шлях=>нове_ім'я»). Потрібне підтвердження. dryRun=true повертає план і конфлікти без змін.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemWrite },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Description = "Шлях об'єкта для одиночного перейменування", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "newName", Type = "string", Description = "Нове ім'я (без шляхів)", MaxLength = 255 },
            new ToolParameterDescriptor { Name = "items", Type = "string", Description = "Пакетний план: рядки «шлях=>нове_ім'я» (до 100 рядків)", MaxLength = 8000 },
            new ToolParameterDescriptor { Name = "dryRun", Type = "boolean", Description = "Лише попередній перегляд без змін (типово false)" }
        },
        OutputSchema = new[] { "renamed", "count", "failed", "conflicts", "partial", "dryRun", "operationId" },
        TimeoutMs = 15000,
        ActionDescription = "Перейменувати файл або папку",
        ExpectedResult = "Об'єкт отримує нове ім'я в тій самій папці",
        Consequences = "Зміна імені в межах тієї самої папки. Існуючі об'єкти не перезаписуються.",
        Limits = new[] { "лише дозволена робоча область NOMAD", "перейменування лише в межах тієї самої папки", "пакет до 100 елементів", "перевірка імен і конфліктів" }
    };

    internal static List<(string From, string NewName)> ParseItems(JsonObject p, out string error)
    {
        error = "";
        var list = new List<(string From, string NewName)>();
        var items = ToolParameters.GetString(p, "items");
        if (!string.IsNullOrWhiteSpace(items))
        {
            foreach (var rawLine in items.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                var sep = line.IndexOf("=>", StringComparison.Ordinal);
                if (sep < 0) sep = line.IndexOf("->", StringComparison.Ordinal);
                if (sep <= 0 || sep + 2 >= line.Length)
                {
                    error = $"Некоректний рядок плану перейменування: '{line}' (очікується «шлях=>нове_ім'я»).";
                    return new List<(string, string)>();
                }
                list.Add((line[..sep].Trim(), line[(sep + 2)..].Trim()));
                if (list.Count > MaxBatchItems)
                {
                    error = $"Пакет перейменування перевищує ліміт {MaxBatchItems} елементів.";
                    return new List<(string, string)>();
                }
            }
        }
        else
        {
            var path = (ToolParameters.GetString(p, "path") ?? "").Trim();
            var newName = (ToolParameters.GetString(p, "newName") ?? "").Trim();
            if (path.Length > 0 || newName.Length > 0) list.Add((path, newName));
        }
        if (list.Count == 0)
            error = "Вкажіть path і newName або план items.";
        return list;
    }

    public ToolValidationResult Validate(ToolRequest request, ToolExecutionContext context)
    {
        var items = ParseItems(request.Parameters, out var error);
        if (error.Length > 0)
            return ToolValidationResult.Fail(ToolErrorCodes.InvalidArgument, error);
        foreach (var (from, newName) in items)
        {
            if (from.Length == 0)
                return ToolValidationResult.Fail(ToolErrorCodes.InvalidArgument, "У плані перейменування не вказано шлях.");
            if (!ToolWorkspace.IsValidName(newName, out var nameError))
                return ToolValidationResult.Fail(ToolErrorCodes.InvalidArgument, $"Некоректне нове ім'я '{newName}': {nameError}");
        }
        return ToolValidationResult.Success;
    }

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        var dryRun = ToolParameters.GetBool(request.Parameters, "dryRun") ?? false;
        var items = ParseItems(request.Parameters, out var error);
        if (error.Length > 0)
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, error, denied: false);
        foreach (var (from, newName) in items)
        {
            if (!ws.TryResolve(from, out var source, out var pathError))
                return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, pathError, denied: true);
            if (ws.IsWorkspaceRoot(source))
                return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Корінь робочої області перейменувати не можна.", denied: false);
            if (!File.Exists(source) && !Directory.Exists(source))
                return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Об'єкт не знайдено: {ws.DisplayRelative(source)}", denied: false);
            var parent = Path.GetDirectoryName(source) ?? ws.Root;
            var target = PathGuard.NormalizeDirectory(Path.Combine(parent, newName));
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            {
                // Зміна лише регістру літер: дозволено, якщо не існує іншого об'єкта з таким ім'ям.
                if (string.Equals(source, target, StringComparison.Ordinal)) continue;
            }
            else if ((File.Exists(target) || Directory.Exists(target)) && !dryRun)
            {
                return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected,
                    $"Нове ім'я вже зайняте: {ws.DisplayRelative(target)} (перейменування '{ws.DisplayRelative(source)}' → '{newName}').", denied: false);
            }
        }
        return ToolPrecheckResult.Success(items.Count == 1 ? items[0].From : $"{items.Count} елементів");
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var dryRun = ToolParameters.GetBool(request.Parameters, "dryRun") ?? false;
        var opId = request.RequestId;
        var items = ParseItems(request.Parameters, out var parseError);
        if (parseError.Length > 0)
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, parseError));

        var renamed = new JsonArray();
        var failed = new JsonArray();
        var conflicts = new JsonArray();
        var done = 0;

        // План: спершу перевірити всі елементи (для dry-run нічого не змінюємо).
        var resolved = new List<(string Source, string Target, string FromRel, string ToRel, bool CaseOnly)>();
        foreach (var (from, newName) in items)
        {
            if (!ws.TryResolve(from, out var source, out var pathError))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, pathError));
            if (ws.IsWorkspaceRoot(source))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, "Корінь робочої області перейменувати не можна."));
            if (!File.Exists(source) && !Directory.Exists(source))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Об'єкт не знайдено: {ws.DisplayRelative(source)}"));
            if (!ToolWorkspace.IsValidName(newName, out var nameError))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, $"Некоректне нове ім'я '{newName}': {nameError}"));
            var parent = Path.GetDirectoryName(source) ?? ws.Root;
            var target = PathGuard.NormalizeDirectory(Path.Combine(parent, newName));
            if (ws.HasReparsePoint(source) || ws.HasReparsePoint(parent))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction."));
            var same = string.Equals(source, target, StringComparison.Ordinal);
            var caseOnly = !same && string.Equals(source, target, StringComparison.OrdinalIgnoreCase);
            if (!same && !caseOnly && (File.Exists(target) || Directory.Exists(target)))
            {
                conflicts.Add(new JsonObject { ["from"] = ws.DisplayRelative(source), ["to"] = ws.DisplayRelative(target) });
                if (!dryRun)
                    return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected, $"Нове ім'я вже зайняте: {ws.DisplayRelative(target)}."));
            }
            resolved.Add((source, target, ws.DisplayRelative(source), ws.DisplayRelative(target), caseOnly));
        }

        if (dryRun)
        {
            var planItems = new JsonArray();
            foreach (var r in resolved)
                planItems.Add(new JsonObject { ["from"] = r.FromRel, ["to"] = r.ToRel, ["conflict"] = conflicts.Any(c => c is JsonObject o && o["to"]?.GetValue<string>() == r.ToRel) });
            var plan = new JsonObject
            {
                ["operation"] = "rename",
                ["count"] = resolved.Count,
                ["items"] = planItems,
                ["conflicts"] = conflicts.DeepClone(),
                ["dryRun"] = true,
                ["approvalRequired"] = true,
                ["operationId"] = opId
            };
            return Task.FromResult(ToolExecutionOutcome.Ok(plan,
                $"Попередній перегляд (dry-run): перейменувань {resolved.Count}, конфліктів {conflicts.Count}. Змін на диску не виконано."));
        }

        try
        {
            foreach (var r in resolved)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var isDir = Directory.Exists(r.Source);
                if (r.CaseOnly)
                {
                    var temp = Path.Combine(Path.GetDirectoryName(r.Source) ?? ws.Root, $".nomad-rename-{Guid.NewGuid():N}.tmp");
                    if (isDir) Directory.Move(r.Source, temp);
                    else File.Move(r.Source, temp);
                    if (isDir) Directory.Move(temp, r.Target);
                    else File.Move(temp, r.Target);
                }
                else if (isDir)
                {
                    Directory.Move(r.Source, r.Target);
                }
                else
                {
                    File.Move(r.Source, r.Target, overwrite: false);
                }
                done++;
                renamed.Add(new JsonObject { ["from"] = r.FromRel, ["to"] = r.ToRel });
            }
            var data = new JsonObject
            {
                ["renamed"] = renamed,
                ["count"] = done,
                ["failed"] = failed,
                ["conflicts"] = conflicts.DeepClone(),
                ["partial"] = false,
                ["dryRun"] = false,
                ["operationId"] = opId
            };
            return Task.FromResult(ToolExecutionOutcome.Ok(data, done == 1
                ? $"Перейменовано: {resolved[0].FromRel} → {resolved[0].ToRel}."
                : $"Перейменовано елементів: {done}."));
        }
        catch (OperationCanceledException)
        {
            throw new ToolPartialException(done > 0);
        }
        catch (UnauthorizedAccessException ex)
        {
            failed.Add(new JsonObject { ["error"] = "ACCESS_DENIED" });
            return Task.FromResult(new ToolExecutionOutcome(false,
                new JsonObject { ["renamed"] = renamed, ["count"] = done, ["failed"] = failed, ["partial"] = done > 0, ["dryRun"] = false, ["operationId"] = opId },
                $"Немає доступу для перейменування; виконано {done} з {resolved.Count}.", ToolErrorCodes.AccessDenied, ex.GetType().Name, done > 0));
        }
        catch (IOException ex)
        {
            failed.Add(new JsonObject { ["error"] = "EXECUTION_FAILED" });
            return Task.FromResult(new ToolExecutionOutcome(false,
                new JsonObject { ["renamed"] = renamed, ["count"] = done, ["failed"] = failed, ["partial"] = done > 0, ["dryRun"] = false, ["operationId"] = opId },
                $"Помилка перейменування; виконано {done} з {resolved.Count}.", ToolErrorCodes.ExecutionFailed, ex.GetType().Name + ": " + ex.Message, done > 0));
        }
    }
}

/// <summary>filesystem.trash — переміщення об'єкта в контрольований кошик NOMAD (рівень B).</summary>
public sealed class FilesystemTrashTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.trash",
        Name = "Переміщення в кошик NOMAD",
        Description = "Переміщує файл, порожню папку або папку з вмістом (recursive=true) у контрольований кошик NOMAD (workspace/trash) із записом метаданих (ID, оригінальний шлях, час, розмір, тип, операція). Безповоротне видалення не виконується. Відновлення — filesystem.restore.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemDelete },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Required = true, Description = "Шлях об'єкта відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "recursive", Type = "boolean", Description = "Дозволити переміщення непорожньої папки (типово false)" },
            new ToolParameterDescriptor { Name = "dryRun", Type = "boolean", Description = "Лише попередній перегляд без змін (типово false)" }
        },
        OutputSchema = new[] { "trashId", "originalPath", "trashedPath", "type", "files", "directories", "sizeBytes", "state", "trashedAt", "dryRun", "operationId" },
        TimeoutMs = 30000,
        ActionDescription = "Перемістити об'єкт у кошик NOMAD",
        ExpectedResult = "Об'єкт переміщено в кошик NOMAD; його можна відновити",
        Consequences = "Об'єкт зникає з робочої області та зберігається в кошику NOMAD. Автоматичне очищення кошика не виконується.",
        Limits = new[] { "лише дозволена робоча область NOMAD", "безповоротне видалення недоступне", "папки лише з recursive=true", "системні файли NOMAD захищені" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "path"), out var full, out var error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (ws.IsWorkspaceRoot(full))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Корінь робочої області не можна перемістити в кошик.", denied: false);
        if (Directory.Exists(full))
        {
            var recursive = ToolParameters.GetBool(p, "recursive") ?? false;
            if (!recursive)
            {
                bool hasEntries;
                try { hasEntries = Directory.EnumerateFileSystemEntries(full).Any(); }
                catch { hasEntries = true; }
                if (hasEntries)
                    return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Папка не порожня: для переміщення в кошик вкажіть recursive=true.", denied: false);
            }
            return ToolPrecheckResult.Success(ws.DisplayRelative(full));
        }
        if (File.Exists(full))
            return ToolPrecheckResult.Success(ws.DisplayRelative(full));
        return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Об'єкт не знайдено: {ws.DisplayRelative(full)}", denied: false);
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "path"), out var full, out var matchedRoot, out var error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        if (ws.IsWorkspaceRoot(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, "Корінь робочої області не можна перемістити в кошик."));
        var dryRun = ToolParameters.GetBool(p, "dryRun") ?? false;
        var recursive = ToolParameters.GetBool(p, "recursive") ?? false;
        var isDir = Directory.Exists(full);
        if (!isDir && !File.Exists(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Об'єкт не знайдено: {ws.DisplayRelative(full)}"));
        if (ws.HasReparsePoint(full))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction."));

        var originalRel = ws.DisplayRelative(full);
        var originalRootRel = Path.GetRelativePath(context.Paths.Root, matchedRoot).Replace('\\', '/');
        var opId = request.RequestId;
        var measure = isDir
            ? FsWalk.MeasureDirectory(full, 64, FsOps.MaxWalkEntries, 3000, cancellationToken)
            : new DirMeasure { Files = 1, Bytes = new FileInfo(full).Length };
        if (isDir && !recursive)
        {
            bool hasEntries;
            try { hasEntries = Directory.EnumerateFileSystemEntries(full).Any(); }
            catch { hasEntries = true; }
            if (hasEntries)
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.InvalidArgument, "Папка не порожня: для переміщення в кошик вкажіть recursive=true."));
        }

        if (dryRun)
        {
            var plan = new JsonObject
            {
                ["operation"] = "trash",
                ["path"] = originalRel,
                ["type"] = isDir ? "directory" : "file",
                ["files"] = measure.Files,
                ["directories"] = measure.Directories,
                ["sizeBytes"] = measure.Bytes,
                ["trashDir"] = "trash",
                ["recursive"] = recursive,
                ["dryRun"] = true,
                ["approvalRequired"] = true,
                ["operationId"] = opId
            };
            return Task.FromResult(ToolExecutionOutcome.Ok(plan,
                $"Попередній перегляд (dry-run): {originalRel} буде переміщено в кошик NOMAD (файлів {measure.Files}, байт {measure.Bytes}). Змін на диску не виконано."));
        }

        var now = context.Clock();
        var id = "trash-" + now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        var storedRel = $"items/{id}/{Path.GetFileName(full)}";
        string storedFull;
        try
        {
            ws.EnsureTrashRoot();
            var itemsDir = Path.Combine(ws.TrashRoot, "items", id);
            if (ws.HasReparsePoint(ws.TrashRoot) || ws.HasReparsePoint(itemsDir))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Кошик NOMAD проходить через symlink/junction."));
            Directory.CreateDirectory(itemsDir);
            storedFull = Path.Combine(itemsDir, Path.GetFileName(full));
            if (isDir) Directory.Move(full, storedFull);
            else File.Move(full, storedFull, overwrite: false);
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException ex)
        {
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.AccessDenied, "Немає доступу для переміщення в кошик.", ex.GetType().Name));
        }
        catch (IOException ex)
        {
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося перемістити об'єкт у кошик.", ex.GetType().Name + ": " + ex.Message));
        }

        var record = new TrashRecord
        {
            Id = id,
            OriginalPath = originalRel,
            OriginalRoot = originalRootRel,
            StoredPath = storedRel,
            ItemType = isDir ? "directory" : "file",
            SizeBytes = measure.Bytes,
            ItemCount = isDir ? measure.Files + measure.Directories : 1,
            State = "TRASHED",
            OperationId = opId,
            TrashedAt = now.ToString("O")
        };
        try
        {
            ToolTrashStore.Insert(context, record);
        }
        catch (Exception ex)
        {
            // Відкат: повертаємо об'єкт на місце, щоб не втратити дані.
            try
            {
                if (isDir) Directory.Move(storedFull, full);
                else File.Move(storedFull, full, overwrite: false);
                FsOps.TryDeleteDirectory(Path.GetDirectoryName(storedFull));
            }
            catch { /* ignore rollback failure */ }
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося записати метадані кошика; об'єкт повернуто на місце.", ex.GetType().Name));
        }

        var data = new JsonObject
        {
            ["trashId"] = id,
            ["originalPath"] = originalRel,
            ["trashedPath"] = "trash/" + storedRel,
            ["type"] = isDir ? "directory" : "file",
            ["files"] = measure.Files,
            ["directories"] = measure.Directories,
            ["sizeBytes"] = measure.Bytes,
            ["state"] = "TRASHED",
            ["trashedAt"] = record.TrashedAt,
            ["dryRun"] = false,
            ["operationId"] = opId
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data,
            $"Переміщено в кошик NOMAD: {originalRel} (id {id}, {measure.Bytes} байт). Відновлення: filesystem.restore."));
    }
}

/// <summary>filesystem.restore — відновлення об'єкта з кошика NOMAD (рівень B).</summary>
public sealed class FilesystemRestoreTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.restore",
        Name = "Відновлення з кошика NOMAD",
        Description = "Відновлює файл або папку з кошика NOMAD на оригінальний шлях. Конфлікт імен не перезаписується без overwrite=true і нового підтвердження.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemDelete },
        RiskLevel = ToolRiskLevels.B,
        Permission = PermissionScopes.UserConfirmation,
        RequiresApproval = true,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "trashId", Type = "string", Description = "Ідентифікатор запису кошика (trash-...)", MaxLength = 80 },
            new ToolParameterDescriptor { Name = "originalPath", Type = "string", Description = "Оригінальний відносний шлях (останній запис у кошику для цього шляху)", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "overwrite", Type = "boolean", Description = "Дозволити перезапис існуючого файла (типово false)" },
            new ToolParameterDescriptor { Name = "dryRun", Type = "boolean", Description = "Лише попередній перегляд без змін (типово false)" }
        },
        OutputSchema = new[] { "trashId", "originalPath", "restoredPath", "overwritten", "dryRun", "operationId" },
        TimeoutMs = 30000,
        ActionDescription = "Відновити об'єкт із кошика NOMAD",
        ExpectedResult = "Об'єкт повертається на оригінальний шлях",
        Consequences = "Об'єкт зникає з кошика та з'являється на оригінальному шляху. Існуючі файли не перезаписуються без overwrite=true.",
        Limits = new[] { "лише дозволена робоча область NOMAD", "конфлікт імен — без перезапису за замовчуванням" }
    };

    private static TrashRecord? ResolveRecord(ToolRequest request, ToolExecutionContext context, out string error)
    {
        error = "";
        var trashId = (ToolParameters.GetString(request.Parameters, "trashId") ?? "").Trim();
        var originalPath = (ToolParameters.GetString(request.Parameters, "originalPath") ?? "").Trim().Replace('\\', '/');
        if (trashId.Length > 0)
        {
            var rec = ToolTrashStore.FindById(context, trashId);
            if (rec is null || rec.State != "TRASHED")
            {
                error = $"Запис кошика не знайдено або вже відновлено: {trashId}.";
                return null;
            }
            return rec;
        }
        if (originalPath.Length > 0)
        {
            var rec = ToolTrashStore.FindLatestByOriginal(context, originalPath);
            if (rec is null)
            {
                error = $"У кошику немає запису для шляху: {originalPath}.";
                return null;
            }
            return rec;
        }
        error = "Вкажіть trashId або originalPath.";
        return null;
    }

    private static string StoredFullPath(ToolWorkspace ws, TrashRecord rec) =>
        PathGuard.NormalizeDirectory(Path.Combine(ws.TrashRoot, rec.StoredPath.Replace('/', Path.DirectorySeparatorChar)));

    private static bool TryOriginalFull(ToolExecutionContext context, ToolWorkspace ws, TrashRecord rec, out string full, out string error)
    {
        full = "";
        error = "";
        var root = string.IsNullOrWhiteSpace(rec.OriginalRoot) ? "." : rec.OriginalRoot;
        var combined = Path.Combine(context.Paths.Root, root.Replace('/', Path.DirectorySeparatorChar), rec.OriginalPath.Replace('/', Path.DirectorySeparatorChar));
        if (!ws.TryResolve(combined, out full, out error))
            return false;
        return true;
    }

    public ToolValidationResult Validate(ToolRequest request, ToolExecutionContext context)
    {
        var trashId = (ToolParameters.GetString(request.Parameters, "trashId") ?? "").Trim();
        var originalPath = (ToolParameters.GetString(request.Parameters, "originalPath") ?? "").Trim();
        if (trashId.Length == 0 && originalPath.Length == 0)
            return ToolValidationResult.Fail(ToolErrorCodes.InvalidArgument, "Вкажіть trashId або originalPath.");
        return ToolValidationResult.Success;
    }

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        var rec = ResolveRecord(request, context, out var error);
        if (rec is null)
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, error, denied: false);
        var stored = StoredFullPath(ws, rec);
        if (!PathGuard.IsWithin(stored, ws.TrashRoot))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, "Некоректний шлях кошика.", denied: true);
        if (!File.Exists(stored) && !Directory.Exists(stored))
            return ToolPrecheckResult.Fail(ToolErrorCodes.FileNotFound, $"Об'єкт у кошику відсутній: {rec.StoredPath}", denied: false);
        if (!TryOriginalFull(context, ws, rec, out var target, out error))
            return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
        if (ws.IsWorkspaceRoot(target))
            return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, "Оригінальний шлях вказує на корінь робочої області.", denied: false);
        var overwrite = ToolParameters.GetBool(request.Parameters, "overwrite") ?? false;
        var dryRun = ToolParameters.GetBool(request.Parameters, "dryRun") ?? false;
        if ((File.Exists(target) || Directory.Exists(target)) && !dryRun)
        {
            if (Directory.Exists(stored) || Directory.Exists(target) || !overwrite)
                return ToolPrecheckResult.Fail(ToolErrorCodes.ConflictDetected,
                    $"Оригінальний шлях уже зайнятий: {ws.DisplayRelative(target)} (потрібен новий дозвіл із overwrite=true для файла).", denied: false);
        }
        return ToolPrecheckResult.Success(ws.DisplayRelative(target));
    }

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ws = FsOps.Workspace(context);
        var rec = ResolveRecord(request, context, out var error);
        if (rec is null)
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, error));
        var stored = StoredFullPath(ws, rec);
        if (!PathGuard.IsWithin(stored, ws.TrashRoot))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Некоректний шлях кошика."));
        var isDir = Directory.Exists(stored);
        if (!isDir && !File.Exists(stored))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.FileNotFound, $"Об'єкт у кошику відсутній: {rec.StoredPath}"));
        if (!TryOriginalFull(context, ws, rec, out var target, out error))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error));
        var overwrite = ToolParameters.GetBool(request.Parameters, "overwrite") ?? false;
        var dryRun = ToolParameters.GetBool(request.Parameters, "dryRun") ?? false;
        var opId = request.RequestId;
        var targetRel = ws.DisplayRelative(target);
        var occupied = File.Exists(target) || Directory.Exists(target);

        if (dryRun)
        {
            var plan = new JsonObject
            {
                ["operation"] = "restore",
                ["trashId"] = rec.Id,
                ["originalPath"] = targetRel,
                ["restoredPath"] = targetRel,
                ["overwrite"] = overwrite,
                ["conflicts"] = occupied ? new JsonArray("exists") : new JsonArray(),
                ["dryRun"] = true,
                ["approvalRequired"] = true,
                ["operationId"] = opId
            };
            return Task.FromResult(ToolExecutionOutcome.Ok(plan,
                $"Попередній перегляд (dry-run): відновлення {targetRel} із кошика (id {rec.Id}). Змін на диску не виконано."));
        }

        if (occupied && (isDir || Directory.Exists(target) || !overwrite))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.ConflictDetected,
                $"Оригінальний шлях уже зайнятий: {targetRel}. Перезапис заборонено (потрібен новий дозвіл із overwrite=true для файла)."));

        try
        {
            var parent = Path.GetDirectoryName(target) ?? ws.Root;
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            if (ws.HasReparsePoint(target) || ws.HasReparsePoint(parent))
                return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, "Шлях проходить через symlink/junction."));
            var overwritten = File.Exists(target);
            if (isDir) Directory.Move(stored, target);
            else File.Move(stored, target, overwrite: overwritten && overwrite);
            try { ToolTrashStore.MarkRestored(context, rec.Id, context.Clock().ToString("O")); }
            catch { /* метадані кошика: об'єкт уже відновлено */ }
            var data = new JsonObject
            {
                ["trashId"] = rec.Id,
                ["originalPath"] = targetRel,
                ["restoredPath"] = targetRel,
                ["overwritten"] = overwritten,
                ["dryRun"] = false,
                ["operationId"] = opId
            };
            return Task.FromResult(ToolExecutionOutcome.Ok(data, $"Відновлено з кошика: {targetRel} (id {rec.Id})."));
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException ex)
        {
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.AccessDenied, "Немає доступу для відновлення.", ex.GetType().Name));
        }
        catch (IOException ex)
        {
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.ExecutionFailed, "Не вдалося відновити об'єкт.", ex.GetType().Name + ": " + ex.Message));
        }
    }
}

/// <summary>filesystem.trash_list — перегляд вмісту кошика NOMAD (рівень A).</summary>
public sealed class FilesystemTrashListTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.trash_list",
        Name = "Вміст кошика NOMAD",
        Description = "Показує записи кошика NOMAD: ідентифікатор, оригінальний шлях, тип, розмір, стан (TRASHED/RESTORED), час переміщення та операцію. Вміст файлів не читається.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "state", Type = "string", Description = "Фільтр стану: TRASHED або RESTORED", AllowedValues = new[] { "TRASHED", "RESTORED" } },
            new ToolParameterDescriptor { Name = "limit", Type = "integer", Description = "Максимум записів (типово 100)", Min = 1, Max = 500 }
        },
        OutputSchema = new[] { "count", "items" },
        TimeoutMs = 5000,
        ActionDescription = "Переглянути кошик NOMAD",
        ExpectedResult = "Список записів кошика NOMAD",
        Limits = new[] { "лише метадані кошика", "без автоматичного очищення" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context) => ToolPrecheckResult.Success("trash");

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = ToolParameters.GetString(request.Parameters, "state");
        var limit = Math.Clamp((int)(ToolParameters.GetInt(request.Parameters, "limit") ?? 100), 1, 500);
        var records = ToolTrashStore.List(context, state, limit);
        var items = new JsonArray();
        foreach (var r in records)
        {
            items.Add(new JsonObject
            {
                ["id"] = r.Id,
                ["originalPath"] = r.OriginalPath,
                ["itemType"] = r.ItemType,
                ["sizeBytes"] = r.SizeBytes,
                ["itemCount"] = r.ItemCount,
                ["state"] = r.State,
                ["operationId"] = r.OperationId,
                ["trashedAt"] = r.TrashedAt,
                ["restoredAt"] = r.RestoredAt
            });
        }
        var data = new JsonObject { ["count"] = records.Count, ["items"] = items };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, $"Записів кошика: {records.Count}."));
    }
}

/// <summary>filesystem.compare — порівняння двох папок (метадані або контрольні суми) (рівень A).</summary>
public sealed class FilesystemCompareTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.compare",
        Name = "Порівняння двох папок",
        Description = "Порівнює дві папки в дозволеній робочій області: лише в першій, лише в другій, однакові, відрізняються розміром, контрольною сумою (режим checksum) або датою зміни. Автоматична синхронізація не виконується.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "first", Type = "string", Required = true, Description = "Перша папка відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "second", Type = "string", Required = true, Description = "Друга папка відносно workspace/tools", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "mode", Type = "string", Description = "Режим: metadata (швидко) або checksum (SHA-256)", AllowedValues = new[] { "metadata", "checksum" } },
            new ToolParameterDescriptor { Name = "recursive", Type = "boolean", Description = "Рекурсивне порівняння (типово true)" },
            new ToolParameterDescriptor { Name = "maxDepth", Type = "integer", Description = "Максимальна глибина (1–8, типово 8)", Min = 1, Max = 8 },
            new ToolParameterDescriptor { Name = "limit", Type = "integer", Description = "Максимум елементів у кожному списку (типово 500)", Min = 1, Max = 2000 }
        },
        OutputSchema = new[] { "first", "second", "mode", "compared", "truncated", "onlyInFirst", "onlyInSecond", "identical", "differentSize", "differentHash", "differentModified", "summary" },
        TimeoutMs = 30000,
        ActionDescription = "Порівняти дві папки",
        ExpectedResult = "Структурований звіт про відмінності (без змін на диску)",
        Limits = new[] { "лише дозволена робоча область NOMAD", "глибина ≤ 8", "обмеження кількості елементів і часу", "без автоматичної синхронізації" }
    };

    public ToolPrecheckResult Precheck(ToolRequest request, ToolExecutionContext context)
    {
        var ws = FsOps.Workspace(context);
        foreach (var key in new[] { "first", "second" })
        {
            if (!ws.TryResolve(ToolParameters.GetString(request.Parameters, key), out var full, out var error))
                return ToolPrecheckResult.Fail(ToolErrorCodes.PathNotAllowed, error, denied: true);
            if (File.Exists(full))
                return ToolPrecheckResult.Fail(ToolErrorCodes.InvalidArgument, $"Шлях '{key}' не є папкою: {ws.DisplayRelative(full)}", denied: false);
            if (!Directory.Exists(full))
                return ToolPrecheckResult.Fail(ToolErrorCodes.DirectoryNotFound, $"Папку '{key}' не знайдено: {ws.DisplayRelative(full)}", denied: false);
        }
        return ToolPrecheckResult.Success("compare");
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        if (!ws.TryResolve(ToolParameters.GetString(p, "first"), out var first, out var error) ||
            !ws.TryResolve(ToolParameters.GetString(p, "second"), out var second, out error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (!Directory.Exists(first))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.DirectoryNotFound, $"Папку не знайдено: {ws.DisplayRelative(first)}");
        if (!Directory.Exists(second))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.DirectoryNotFound, $"Папку не знайдено: {ws.DisplayRelative(second)}");
        var mode = (ToolParameters.GetString(p, "mode") ?? "metadata").Trim().ToLowerInvariant();
        var recursive = ToolParameters.GetBool(p, "recursive") ?? true;
        var maxDepth = recursive ? Math.Clamp((int)(ToolParameters.GetInt(p, "maxDepth") ?? 8), 1, 8) : 1;
        var limit = Math.Clamp((int)(ToolParameters.GetInt(p, "limit") ?? 500), 1, Math.Max(1, context.Settings.MaxResultItems));
        var sw = Stopwatch.StartNew();
        var budgetMs = Math.Max(1000, Descriptor.TimeoutMs - 3000);

        var mapA = FsWalk.ListFiles(first, maxDepth, FsOps.MaxWalkEntries, budgetMs / 2, cancellationToken, out var truncA, out var linksA, sw)
            .ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
        var mapB = FsWalk.ListFiles(second, maxDepth, FsOps.MaxWalkEntries, budgetMs / 2, cancellationToken, out var truncB, out var linksB, sw)
            .ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
        var truncated = truncA || truncB;

        var onlyFirst = new JsonArray();
        var onlySecond = new JsonArray();
        var identical = new JsonArray();
        var diffSize = new JsonArray();
        var diffHash = new JsonArray();
        var diffModified = new JsonArray();
        int cIdentical = 0, cSize = 0, cHash = 0, cModified = 0;
        var compared = 0;

        void AddLimited(JsonArray arr, string value)
        {
            if (arr.Count < limit) arr.Add(value);
            else truncated = true;
        }

        foreach (var rel in mapA.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sw.ElapsedMilliseconds > budgetMs) { truncated = true; break; }
            if (!mapB.TryGetValue(rel, out var b))
            {
                cIdentical += 0;
                AddLimited(onlyFirst, rel);
                continue;
            }
            compared++;
            var a = mapA[rel];
            if (a.Size != b.Size)
            {
                cSize++;
                AddLimited(diffSize, rel);
                continue;
            }
            var mtimeDiff = Math.Abs((a.ModifiedAt - b.ModifiedAt).TotalSeconds) > 2.0;
            if (mode == "checksum")
            {
                var ha = await FsOps.HashFileAsync(a.FullPath, cancellationToken);
                var hb = await FsOps.HashFileAsync(b.FullPath, cancellationToken);
                if (!string.Equals(ha.Hash, hb.Hash, StringComparison.Ordinal))
                {
                    cHash++;
                    AddLimited(diffHash, rel);
                }
                else if (mtimeDiff)
                {
                    cModified++;
                    AddLimited(diffModified, rel);
                }
                else
                {
                    cIdentical++;
                    AddLimited(identical, rel);
                }
            }
            else
            {
                if (mtimeDiff)
                {
                    cModified++;
                    AddLimited(diffModified, rel);
                }
                else
                {
                    cIdentical++;
                    AddLimited(identical, rel);
                }
            }
        }
        foreach (var rel in mapB.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (sw.ElapsedMilliseconds > budgetMs) { truncated = true; break; }
            if (!mapA.ContainsKey(rel)) AddLimited(onlySecond, rel);
        }

        var summary = new JsonObject
        {
            ["identical"] = cIdentical,
            ["differentSize"] = cSize,
            ["differentHash"] = cHash,
            ["differentModified"] = cModified,
            ["onlyInFirst"] = onlyFirst.Count,
            ["onlyInSecond"] = onlySecond.Count
        };
        var data = new JsonObject
        {
            ["first"] = ws.DisplayRelative(first),
            ["second"] = ws.DisplayRelative(second),
            ["mode"] = mode,
            ["compared"] = compared,
            ["truncated"] = truncated,
            ["skippedLinks"] = linksA + linksB,
            ["onlyInFirst"] = onlyFirst,
            ["onlyInSecond"] = onlySecond,
            ["identical"] = identical,
            ["differentSize"] = diffSize,
            ["differentHash"] = diffHash,
            ["differentModified"] = diffModified,
            ["summary"] = summary
        };
        return ToolExecutionOutcome.Ok(data,
            $"Порівняння ({mode}): однакових {cIdentical}, інший розмір {cSize}, інша сума {cHash}, інша дата {cModified}, лише в першій {onlyFirst.Count}, лише в другій {onlySecond.Count}{(truncated ? " (обрізано)" : "")}.");
    }
}

/// <summary>filesystem.duplicates — пошук дублікатів за розміром → швидкою перевіркою → SHA-256 (рівень A).</summary>
public sealed class FilesystemDuplicatesTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "filesystem.duplicates",
        Name = "Пошук дублікатів файлів",
        Description = "Знаходить групи файлів з однаковим вмістом у дозволеній робочій області: групування за розміром → попередня швидка перевірка (перші/останні 4 КБ) → SHA-256. Збіг назви й розміру не є доказом. Файли ніколи не видаляються автоматично.",
        Version = "1.0.0",
        Category = ToolCategories.Filesystem,
        Capabilities = new[] { ToolCapabilities.FilesystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "path", Type = "string", Description = "Папка для пошуку відносно workspace/tools; порожньо — корінь робочої області", MaxLength = 400 },
            new ToolParameterDescriptor { Name = "recursive", Type = "boolean", Description = "Рекурсивний пошук (типово true)" },
            new ToolParameterDescriptor { Name = "maxDepth", Type = "integer", Description = "Максимальна глибина (1–8, типово 8)", Min = 1, Max = 8 },
            new ToolParameterDescriptor { Name = "minSize", Type = "integer", Description = "Мінімальний розмір файла в байтах (типово 1)", Min = 0, Max = 2147483647 },
            new ToolParameterDescriptor { Name = "quickCheck", Type = "boolean", Description = "Попередня швидка перевірка перед SHA-256 (типово true)" },
            new ToolParameterDescriptor { Name = "limit", Type = "integer", Description = "Максимум груп у звіті (типово 50)", Min = 1, Max = 200 }
        },
        OutputSchema = new[] { "path", "scannedFiles", "candidateGroups", "duplicateGroups", "duplicates", "wastedBytes", "truncated", "groups" },
        TimeoutMs = 30000,
        ActionDescription = "Знайти дублікати файлів",
        ExpectedResult = "Групи файлів з однаковим вмістом (лише звіт, без змін)",
        Limits = new[] { "лише дозволена робоча область NOMAD", "не більше 50 000 файлів", "обмеження часу", "без автоматичного видалення" }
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

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var ws = FsOps.Workspace(context);
        var p = request.Parameters;
        var path = ToolParameters.GetString(p, "path");
        string full;
        if (string.IsNullOrWhiteSpace(path)) full = ws.Root;
        else if (!ws.TryResolve(path, out full, out var error))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.PathNotAllowed, error);
        if (!Directory.Exists(full))
            return ToolExecutionOutcome.Fail(ToolErrorCodes.DirectoryNotFound, $"Папку не знайдено: {ws.DisplayRelative(full)}");
        var recursive = ToolParameters.GetBool(p, "recursive") ?? true;
        var maxDepth = recursive ? Math.Clamp((int)(ToolParameters.GetInt(p, "maxDepth") ?? 8), 1, 8) : 1;
        var minSize = Math.Max(0, ToolParameters.GetInt(p, "minSize") ?? 1);
        var quickCheck = ToolParameters.GetBool(p, "quickCheck") ?? true;
        var limit = Math.Clamp((int)(ToolParameters.GetInt(p, "limit") ?? 50), 1, 200);
        var sw = Stopwatch.StartNew();
        var budgetMs = Math.Max(1000, Descriptor.TimeoutMs - 4000);

        var files = FsWalk.ListFiles(full, maxDepth, FsOps.MaxWalkEntries, budgetMs, cancellationToken, out var truncated, out _, sw);
        var bySize = files.Where(f => f.Size >= minSize && f.Size > 0)
            .GroupBy(f => f.Size)
            .Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Key)
            .ToList();

        var groups = new List<(long Size, string Hash, List<FileEntry> Files)>();
        foreach (var sizeGroup in bySize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sw.ElapsedMilliseconds > budgetMs) { truncated = true; break; }
            IEnumerable<IGrouping<string, FileEntry>> candidates;
            if (quickCheck)
            {
                var quick = new List<(string Key, FileEntry File)>();
                foreach (var f in sizeGroup)
                {
                    try { quick.Add((await FsOps.QuickFingerprintAsync(f.FullPath, f.Size, cancellationToken), f)); }
                    catch (OperationCanceledException) { throw; }
                    catch { /* пропускаємо недоступні файли */ }
                }
                candidates = quick.GroupBy(x => x.Key, StringComparer.Ordinal).Select(g => g.Select(x => x.File).ToGrouping(g.Key));
            }
            else
            {
                candidates = new[] { sizeGroup }.Select(g => g.ToGrouping("size:" + g.Key));
            }
            foreach (var candidate in candidates)
            {
                if (candidate.Count() < 2) continue;
                cancellationToken.ThrowIfCancellationRequested();
                var byHash = new Dictionary<string, List<FileEntry>>(StringComparer.Ordinal);
                foreach (var f in candidate)
                {
                    try
                    {
                        var (_, hash) = await FsOps.HashFileAsync(f.FullPath, cancellationToken);
                        if (!byHash.TryGetValue(hash, out var list)) byHash[hash] = list = new List<FileEntry>();
                        list.Add(f);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { /* ignore */ }
                }
                foreach (var kv in byHash.Where(k => k.Value.Count > 1))
                    groups.Add((sizeGroup.Key, kv.Key, kv.Value));
            }
        }

        var reportGroups = new JsonArray();
        long duplicates = 0, wasted = 0;
        foreach (var g in groups.OrderByDescending(g => (g.Files.Count - 1) * g.Size))
        {
            duplicates += g.Files.Count - 1;
            wasted += (g.Files.Count - 1) * g.Size;
            if (reportGroups.Count >= limit) { truncated = true; continue; }
            var arr = new JsonArray();
            foreach (var f in g.Files.OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase))
                arr.Add(ws.DisplayRelative(f.FullPath));
            reportGroups.Add(new JsonObject
            {
                ["sizeBytes"] = g.Size,
                ["hash"] = g.Hash,
                ["count"] = g.Files.Count,
                ["files"] = arr
            });
        }

        var data = new JsonObject
        {
            ["path"] = ws.DisplayRelative(full),
            ["scannedFiles"] = files.Count,
            ["candidateGroups"] = bySize.Count,
            ["duplicateGroups"] = groups.Count,
            ["duplicates"] = duplicates,
            ["wastedBytes"] = wasted,
            ["truncated"] = truncated,
            ["groups"] = reportGroups
        };
        return ToolExecutionOutcome.Ok(data,
            $"Груп дублікатів: {groups.Count}; зайвих копій: {duplicates}; потенційно зайнято: {wasted} байт. Файли не змінювалися.");
    }
}

internal static class GroupingExtensions
{
    public static IGrouping<string, T> ToGrouping<T>(this IEnumerable<T> items, string key) => new SimpleGrouping<T>(key, items.ToList());

    private sealed class SimpleGrouping<T> : IGrouping<string, T>
    {
        private readonly List<T> _items;
        public SimpleGrouping(string key, List<T> items) { Key = key; _items = items; }
        public string Key { get; }
        public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _items.GetEnumerator();
    }
}
