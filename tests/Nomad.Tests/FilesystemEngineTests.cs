using System.Text;
using System.Text.Json.Nodes;
using Nomad.Api;
using Nomad.Chat.Tools;

namespace Nomad.Tests;

/// <summary>
/// ADVANCED-01F §4–§8, §13–§15: Filesystem Engine — читання (рівень A), зміни лише з підтвердженням (рівень B),
/// dry-run без змін, кошик/відновлення, порівняння, дублікати. Усі дії — лише в ізольованому тимчасовому workspace/tools.
/// </summary>
public sealed class FilesystemEngineTests
{
    private static string WsDir(NomadApplication app) => app.ToolBroker!.Workspace.Root;

    private static string[] Paths(JsonNode? data)
    {
        var items = data?["items"] as JsonArray;
        return items == null
            ? Array.Empty<string>()
            : items.OfType<JsonObject>().Select(i => FsTest.Str(i, "path")).ToArray();
    }

    [Fact]
    public async Task ReadTools_Exists_Stat_List_Tree_Search_Hash_AreLevelA_AndDoNotModifyFiles()
    {
        using var ws = new TestWorkspace("fs-read");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs", "sub"));
        var file = Path.Combine(root, "docs", "a.txt");
        File.WriteAllText(file, "hello NOMAD", Encoding.UTF8);
        File.WriteAllBytes(Path.Combine(root, "docs", "sub", "b.bin"), new byte[] { 1, 2, 3, 4 });
        var before = File.GetLastWriteTimeUtc(file);
        var sha = FsTest.Sha256Hex(file);

        var exists = await broker.ExecuteAsync(FsTest.Input("filesystem.exists", FsTest.Obj(("path", "docs/a.txt"))));
        Assert.True(exists.Success, exists.Message);
        Assert.Equal(ToolRiskLevels.A, exists.RiskLevel);
        Assert.False(exists.ApprovalRequired);
        Assert.True(FsTest.Bool(exists.Data, "exists"));
        Assert.Equal("file", FsTest.Str(exists.Data, "type"));

        var missing = await broker.ExecuteAsync(FsTest.Input("filesystem.exists", FsTest.Obj(("path", "docs/nope.txt"))));
        Assert.True(missing.Success);
        Assert.False(FsTest.Bool(missing.Data, "exists"));

        // stat: лише метадані, вміст файла не повертається.
        var stat = await broker.ExecuteAsync(FsTest.Input("filesystem.stat", FsTest.Obj(("path", "docs/a.txt"))));
        Assert.True(stat.Success, stat.Message);
        Assert.Equal(ToolRiskLevels.A, stat.RiskLevel);
        Assert.Equal("file", FsTest.Str(stat.Data, "type"));
        Assert.Equal(new FileInfo(file).Length, FsTest.Long(stat.Data, "sizeBytes"));
        Assert.DoesNotContain("hello NOMAD", stat.Data!.ToJsonString());
        Assert.Equal("docs/a.txt", FsTest.Str(stat.Data, "path"));

        var list = await broker.ExecuteAsync(FsTest.Input("filesystem.list", FsTest.Obj(("path", "docs"))));
        Assert.True(list.Success, list.Message);
        Assert.Equal(ToolRiskLevels.A, list.RiskLevel);
        var paths = Paths(list.Data);
        Assert.Contains("docs/a.txt", paths);
        Assert.Contains("docs/sub", paths);
        Assert.True(FsTest.Int(list.Data, "count") >= 2);

        var tree = await broker.ExecuteAsync(FsTest.Input("filesystem.tree", FsTest.Obj(("path", "docs"), ("depth", 3), ("limit", 50))));
        Assert.True(tree.Success, tree.Message);
        Assert.Equal(ToolRiskLevels.A, tree.RiskLevel);
        Assert.Equal(2, FsTest.Int(tree.Data, "totalFiles"));
        Assert.True(FsTest.Int(tree.Data, "totalDirectories") >= 1);
        Assert.NotNull(tree.Data!["tree"]);

        var search = await broker.ExecuteAsync(FsTest.Input("filesystem.search", FsTest.Obj(("path", "docs"), ("extension", "txt"))));
        Assert.True(search.Success, search.Message);
        Assert.Equal(ToolRiskLevels.A, search.RiskLevel);
        Assert.Equal(new[] { "docs/a.txt" }, Paths(search.Data));

        var hash = await broker.ExecuteAsync(FsTest.Input("filesystem.hash", FsTest.Obj(("path", "docs/a.txt"))));
        Assert.True(hash.Success, hash.Message);
        Assert.Equal(ToolRiskLevels.A, hash.RiskLevel);
        Assert.Equal(sha, FsTest.Str(hash.Data, "hash"));
        Assert.Equal(66, sha.Length + 2);

        // Рівень A не створює запитів на підтвердження й не змінює файли.
        Assert.Empty(broker.ListPendingApprovals());
        Assert.Equal(before, File.GetLastWriteTimeUtc(file));
        Assert.Equal("hello NOMAD", File.ReadAllText(file, Encoding.UTF8));

        // hash для папки — помилка, не виняток.
        var hashDir = await broker.ExecuteAsync(FsTest.Input("filesystem.hash", FsTest.Obj(("path", "docs"))));
        Assert.False(hashDir.Success);
        Assert.Equal(ToolErrorCodes.InvalidArgument, hashDir.ErrorCode);

        // відсутній файл для stat → FILE_NOT_FOUND.
        var statMissing = await broker.ExecuteAsync(FsTest.Input("filesystem.stat", FsTest.Obj(("path", "docs/none.txt"))));
        Assert.False(statMissing.Success);
        Assert.Equal(ToolErrorCodes.FileNotFound, statMissing.ErrorCode);
    }

    [Fact]
    public async Task Search_FiltersByNameExtensionGlobSizeDatesContentAndLimits()
    {
        using var ws = new TestWorkspace("fs-search");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs", "sub"));
        File.WriteAllText(Path.Combine(root, "docs", "report.pdf"), new string('a', 100));
        File.WriteAllText(Path.Combine(root, "docs", "notes.txt"), "needle in text");
        File.WriteAllText(Path.Combine(root, "docs", "sub", "REPORT-2.PDF"), new string('b', 500));
        File.WriteAllText(Path.Combine(root, "docs", "sub", "other.txt"), "no match here");
        File.WriteAllText(Path.Combine(root, "docs", "sub", "deep.bin"), "binary-ish");
        File.SetLastWriteTimeUtc(Path.Combine(root, "docs", "report.pdf"), new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        async Task<string[]> Find(params (string, object?)[] p)
        {
            var r = await broker.ExecuteAsync(FsTest.Input("filesystem.search", FsTest.Obj(p)));
            Assert.True(r.Success, r.Message);
            Assert.Equal(ToolRiskLevels.A, r.RiskLevel);
            return Paths(r.Data).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        Assert.Equal(new[] { "docs/report.pdf", "docs/sub/REPORT-2.PDF" },
            await Find(("path", "docs"), ("extension", "pdf")));
        Assert.Equal(new[] { "docs/report.pdf", "docs/sub/REPORT-2.PDF" },
            await Find(("path", "docs"), ("pattern", "*.pdf")));
        Assert.Equal(new[] { "docs/notes.txt", "docs/sub/other.txt" },
            await Find(("path", "docs"), ("pattern", "*.txt")));
        Assert.Equal(new[] { "docs/report.pdf" },
            await Find(("path", "docs"), ("name", "report"), ("recursive", false)));
        Assert.Equal(new[] { "docs/notes.txt" },
            await Find(("path", "docs"), ("content", "needle")));
        var big = await Find(("path", "docs"), ("minSize", 200));
        Assert.Equal(new[] { "docs/sub/REPORT-2.PDF" }, big);
        var small = await Find(("path", "docs"), ("maxSize", 50));
        Assert.Equal(new[] { "docs/notes.txt", "docs/sub/deep.bin", "docs/sub/other.txt" }, small);
        var old = await Find(("path", "docs"), ("modifiedBefore", "2021-01-01"));
        Assert.Equal(new[] { "docs/report.pdf" }, old);
        var future = await Find(("path", "docs"), ("modifiedAfter", "2035-01-01"));
        Assert.Empty(future);
        var deepOnly = await Find(("path", "docs"), ("maxDepth", 1));
        Assert.Contains("docs/notes.txt", deepOnly);
        Assert.DoesNotContain("docs/sub/other.txt", deepOnly);

        // Ліміт результатів і прапорець truncated.
        var limited = await broker.ExecuteAsync(FsTest.Input("filesystem.search", FsTest.Obj(("path", "docs"), ("limit", 1))));
        Assert.True(limited.Success);
        Assert.Single(Paths(limited.Data));
        Assert.True(FsTest.Bool(limited.Data, "truncated"));
        // Пошук поза робочою областю → PATH_NOT_ALLOWED.
        var denied = await broker.ExecuteAsync(FsTest.Input("filesystem.search", FsTest.Obj(("path", "../"))));
        Assert.False(denied.Success);
        Assert.Equal(ToolErrorCodes.PathNotAllowed, denied.ErrorCode);
    }

    [Fact]
    public async Task Mkdir_Copy_Move_Rename_RequireApproval_AndKeepDefaultSafety()
    {
        using var ws = new TestWorkspace("fs-mod");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "a.txt"), "alpha");
        Directory.CreateDirectory(Path.Combine(root, "pack"));
        File.WriteAllText(Path.Combine(root, "pack", "one.txt"), "1");
        File.WriteAllText(Path.Combine(root, "pack", "two.txt"), "2");

        // --- mkdir ---
        // Без parents=true вкладений шлях не створюється.
        var nestedNoParents = await broker.ExecuteAsync(FsTest.Input("filesystem.mkdir", FsTest.Obj(("path", "A/B/C"))));
        Assert.False(nestedNoParents.Success);
        Assert.False(Directory.Exists(Path.Combine(root, "A")));

        var mkdirWait = await broker.ExecuteAsync(FsTest.Input("filesystem.mkdir", FsTest.Obj(("path", "A/B"), ("parents", true))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, mkdirWait.Status);
        Assert.Equal(ToolRiskLevels.B, mkdirWait.RiskLevel);
        Assert.True(mkdirWait.ApprovalRequired);
        Assert.False(Directory.Exists(Path.Combine(root, "A"))); // до підтвердження — нічого
        var mkdirDone = await broker.ApproveAsync(mkdirWait.RequestId, "ok");
        Assert.True(mkdirDone.Success, mkdirDone.Message);
        Assert.True(Directory.Exists(Path.Combine(root, "A", "B")));

        var mkdirExists = await broker.ExecuteAsync(FsTest.Input("filesystem.mkdir", FsTest.Obj(("path", "A/B"))));
        Assert.False(mkdirExists.Success);
        Assert.Equal(ToolErrorCodes.DirectoryAlreadyExists, mkdirExists.ErrorCode);

        // --- copy file ---
        var copyWait = await broker.ExecuteAsync(FsTest.Input("filesystem.copy", FsTest.Obj(
            ("source", "a.txt"), ("destination", "copy.txt"))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, copyWait.Status);
        Assert.False(File.Exists(Path.Combine(root, "copy.txt")));
        var copyDone = await broker.ApproveAsync(copyWait.RequestId, "ok");
        Assert.True(copyDone.Success, copyDone.Message);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "copy.txt")));
        Assert.True(FsTest.Bool(copyDone.Data, "verified"));
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "a.txt")));

        // Без overwrite існуючий файл не перезаписується (відмова до підтвердження, без pending-запиту).
        var pendingBefore = broker.ListPendingApprovals().Count;
        var copyConflict = await broker.ExecuteAsync(FsTest.Input("filesystem.copy", FsTest.Obj(
            ("source", "a.txt"), ("destination", "copy.txt"))));
        Assert.False(copyConflict.Success);
        Assert.Equal(ToolErrorCodes.ConflictDetected, copyConflict.ErrorCode);
        Assert.Equal(pendingBefore, broker.ListPendingApprovals().Count);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "copy.txt")));

        // overwrite=true + новий дозвіл → перезапис.
        File.WriteAllText(Path.Combine(root, "src2.txt"), "new-content");
        var copyOverwrite = await broker.ExecuteAsync(FsTest.Input("filesystem.copy", FsTest.Obj(
            ("source", "src2.txt"), ("destination", "copy.txt"), ("overwrite", true))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, copyOverwrite.Status);
        var copyOverwriteDone = await broker.ApproveAsync(copyOverwrite.RequestId, "ok");
        Assert.True(copyOverwriteDone.Success, copyOverwriteDone.Message);
        Assert.Equal("new-content", File.ReadAllText(Path.Combine(root, "copy.txt")));

        // Копіювання папки без recursive=false заборонено; з recursive=true — працює.
        var copyDirNoRec = await broker.ExecuteAsync(FsTest.Input("filesystem.copy", FsTest.Obj(
            ("source", "pack"), ("destination", "pack-copy"))));
        Assert.False(copyDirNoRec.Success);
        Assert.Equal(ToolErrorCodes.InvalidArgument, copyDirNoRec.ErrorCode);
        var copyDirWait = await broker.ExecuteAsync(FsTest.Input("filesystem.copy", FsTest.Obj(
            ("source", "pack"), ("destination", "pack-copy"), ("recursive", true))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, copyDirWait.Status);
        var copyDirDone = await broker.ApproveAsync(copyDirWait.RequestId, "ok");
        Assert.True(copyDirDone.Success, copyDirDone.Message);
        Assert.Equal("1", File.ReadAllText(Path.Combine(root, "pack-copy", "one.txt")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(root, "pack-copy", "two.txt")));

        // --- move ---
        var moveWait = await broker.ExecuteAsync(FsTest.Input("filesystem.move", FsTest.Obj(
            ("source", "src2.txt"), ("destination", "moved/moved.txt"))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, moveWait.Status);
        Assert.True(File.Exists(Path.Combine(root, "src2.txt")));
        var moveDone = await broker.ApproveAsync(moveWait.RequestId, "ok");
        Assert.True(moveDone.Success, moveDone.Message);
        Assert.True(File.Exists(Path.Combine(root, "moved", "moved.txt")));
        Assert.False(File.Exists(Path.Combine(root, "src2.txt")));

        // move на зайнятий шлях без overwrite → конфлікт, джерело на місці.
        var moveConflict = await broker.ExecuteAsync(FsTest.Input("filesystem.move", FsTest.Obj(
            ("source", "a.txt"), ("destination", "copy.txt"))));
        Assert.False(moveConflict.Success);
        Assert.Equal(ToolErrorCodes.ConflictDetected, moveConflict.ErrorCode);
        Assert.True(File.Exists(Path.Combine(root, "a.txt")));
        Assert.Equal("new-content", File.ReadAllText(Path.Combine(root, "copy.txt")));

        // --- rename (одиночне) ---
        var renameWait = await broker.ExecuteAsync(FsTest.Input("filesystem.rename", FsTest.Obj(
            ("path", "a.txt"), ("newName", "renamed.txt"))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, renameWait.Status);
        Assert.True(File.Exists(Path.Combine(root, "a.txt")));
        var renameDone = await broker.ApproveAsync(renameWait.RequestId, "ok");
        Assert.True(renameDone.Success, renameDone.Message);
        Assert.True(File.Exists(Path.Combine(root, "renamed.txt")));
        Assert.False(File.Exists(Path.Combine(root, "a.txt")));

        // rename на існуюче ім'я → конфлікт; небезпечне ім'я → відмова валідації.
        var renameConflict = await broker.ExecuteAsync(FsTest.Input("filesystem.rename", FsTest.Obj(
            ("path", "renamed.txt"), ("newName", "copy.txt"))));
        Assert.False(renameConflict.Success);
        Assert.True(File.Exists(Path.Combine(root, "renamed.txt")));
        var renameBad = await broker.ExecuteAsync(FsTest.Input("filesystem.rename", FsTest.Obj(
            ("path", "renamed.txt"), ("newName", "CON"))));
        Assert.False(renameBad.Success);
        Assert.Equal(ToolErrorCodes.InvalidArgument, renameBad.ErrorCode);

        // --- rename (пакетне, з підтвердженням) ---
        File.WriteAllText(Path.Combine(root, "b1.txt"), "b1");
        File.WriteAllText(Path.Combine(root, "b2.txt"), "b2");
        var batchWait = await broker.ExecuteAsync(FsTest.Input("filesystem.rename", FsTest.Obj(
            ("items", "b1.txt=>c1.txt\nb2.txt=>c2.txt"))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, batchWait.Status);
        Assert.True(File.Exists(Path.Combine(root, "b1.txt")));
        var batchDone = await broker.ApproveAsync(batchWait.RequestId, "ok");
        Assert.True(batchDone.Success, batchDone.Message);
        Assert.True(File.Exists(Path.Combine(root, "c1.txt")));
        Assert.True(File.Exists(Path.Combine(root, "c2.txt")));
        Assert.False(File.Exists(Path.Combine(root, "b1.txt")));

        // Пакет із конфліктом: жодного часткового перейменування.
        File.WriteAllText(Path.Combine(root, "d1.txt"), "d1");
        var batchConflict = await broker.ExecuteAsync(FsTest.Input("filesystem.rename", FsTest.Obj(
            ("items", "d1.txt=>d2.txt\nd1.txt=>copy.txt"))));
        Assert.False(batchConflict.Success);
        Assert.True(File.Exists(Path.Combine(root, "d1.txt")));
        Assert.Equal("new-content", File.ReadAllText(Path.Combine(root, "copy.txt")));
    }

    [Fact]
    public async Task DryRun_Preview_ForLevelB_IsAutoAllowed_OnlyForRealBooleanTrue_AndMutatesNothing()
    {
        using var ws = new TestWorkspace("fs-dry");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "Docs"));
        File.WriteAllText(Path.Combine(root, "Docs", "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(root, "pack.txt"), "to-pack");

        // mkdir dryRun=true — виконується автоматично, папки не створює.
        var mk = await broker.ExecuteAsync(FsTest.Input("filesystem.mkdir", FsTest.Obj(("path", "NewDir"), ("dryRun", true))));
        Assert.True(mk.Success, mk.Message);
        Assert.Equal(ToolExecutionStatuses.Succeeded, mk.Status);
        Assert.False(mk.ApprovalRequired);
        Assert.True(FsTest.Bool(mk.Data, "dryRun"));
        Assert.False(Directory.Exists(Path.Combine(root, "NewDir")));

        // copy / move / rename / trash / restore dry-run — плани без змін і без pending-запитів.
        var cp = await broker.ExecuteAsync(FsTest.Input("filesystem.copy", FsTest.Obj(
            ("source", "Docs/a.txt"), ("destination", "Docs/b.txt"), ("dryRun", true))));
        Assert.True(cp.Success, cp.Message);
        Assert.False(cp.ApprovalRequired);
        Assert.True(FsTest.Bool(cp.Data, "dryRun"));
        Assert.False(File.Exists(Path.Combine(root, "Docs", "b.txt")));
        Assert.NotNull(cp.Data!["operationId"]);

        var mv = await broker.ExecuteAsync(FsTest.Input("filesystem.move", FsTest.Obj(
            ("source", "Docs/a.txt"), ("destination", "Docs/moved.txt"), ("dryRun", true))));
        Assert.True(mv.Success, mv.Message);
        Assert.True(File.Exists(Path.Combine(root, "Docs", "a.txt")));
        Assert.False(File.Exists(Path.Combine(root, "Docs", "moved.txt")));

        var rn = await broker.ExecuteAsync(FsTest.Input("filesystem.rename", FsTest.Obj(
            ("path", "Docs/a.txt"), ("newName", "renamed.txt"), ("dryRun", true))));
        Assert.True(rn.Success, rn.Message);
        Assert.True(File.Exists(Path.Combine(root, "Docs", "a.txt")));

        var tr = await broker.ExecuteAsync(FsTest.Input("filesystem.trash", FsTest.Obj(
            ("path", "Docs/a.txt"), ("dryRun", true))));
        Assert.True(tr.Success, tr.Message);
        Assert.True(File.Exists(Path.Combine(root, "Docs", "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(root, "workspace", "trash")));

        var arCreate = await broker.ExecuteAsync(FsTest.Input("archive.create", FsTest.Obj(
            ("source", "pack.txt"), ("destination", "pack.zip"), ("dryRun", true))));
        Assert.True(arCreate.Success, arCreate.Message);
        Assert.False(File.Exists(Path.Combine(root, "pack.zip")));

        // Рядкове "true" / число 1 не вважаються справжнім boolean dryRun=true → не auto-allow.
        foreach (var fake in new JsonNode?[] { JsonValue.Create("true"), JsonValue.Create(1) })
        {
            var bad = await broker.ExecuteAsync(FsTest.Input("filesystem.mkdir", FsTest.Obj(("path", "FakeDir"), ("dryRun", fake))));
            Assert.False(bad.Success, "рядковий/числовий dryRun не має виконуватися");
            Assert.False(Directory.Exists(Path.Combine(root, "FakeDir")));
        }

        // dryRun=false (справжній false) — звичайний рівень B: очікує підтвердження.
        var real = await broker.ExecuteAsync(FsTest.Input("filesystem.mkdir", FsTest.Obj(("path", "RealDir"), ("dryRun", false))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, real.Status);
        Assert.False(Directory.Exists(Path.Combine(root, "RealDir")));
        Assert.Single(broker.ListPendingApprovals());

        // dry-run не створює файлів, папок, кошика чи архівів.
        Assert.Empty(Directory.GetDirectories(root, "NewDir"));
        Assert.False(Directory.Exists(Path.Combine(root, "workspace", "trash")));
    }

    [Fact]
    public async Task Trash_Restore_Lifecycle_RecordsMetadata_AndProtectsConflictsAndSystemPaths()
    {
        using var ws = new TestWorkspace("fs-trash");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "work"));
        File.WriteAllText(Path.Combine(root, "work", "secret-report.txt"), "important data");
        var original = Path.Combine(root, "work", "secret-report.txt");

        // --- trash файла ---
        var trashWait = await broker.ExecuteAsync(FsTest.Input("filesystem.trash", FsTest.Obj(("path", "work/secret-report.txt"))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, trashWait.Status);
        Assert.True(File.Exists(original));
        var trashed = await broker.ApproveAsync(trashWait.RequestId, "ok");
        Assert.True(trashed.Success, trashed.Message);
        Assert.False(File.Exists(original));
        var trashId = FsTest.Str(trashed.Data, "trashId");
        Assert.StartsWith("trash-", trashId);
        Assert.Equal("work/secret-report.txt", FsTest.Str(trashed.Data, "originalPath"));
        Assert.StartsWith("trash/", FsTest.Str(trashed.Data, "trashedPath"));
        Assert.Equal("TRASHED", FsTest.Str(trashed.Data, "state"));
        Assert.Equal(14, FsTest.Long(trashed.Data, "sizeBytes"));
        Assert.Equal(trashWait.RequestId, FsTest.Str(trashed.Data, "operationId"));
        // Об'єкт фізично в кошику NOMAD (workspace/trash), не видалений.
        var trashRoot = app.ToolBroker!.Workspace.TrashRoot;
        Assert.True(Directory.EnumerateFiles(trashRoot, "secret-report.txt", SearchOption.AllDirectories).Any());

        // --- trash_list: запис із метаданими ---
        var list = await broker.ExecuteAsync(FsTest.Input("filesystem.trash_list", FsTest.Obj(("state", "TRASHED"))));
        Assert.True(list.Success, list.Message);
        Assert.Equal(ToolRiskLevels.A, list.RiskLevel);
        var rec = (list.Data!["items"] as JsonArray)!.OfType<JsonObject>().FirstOrDefault(i => FsTest.Str(i, "id") == trashId);
        Assert.NotNull(rec);
        Assert.Equal("work/secret-report.txt", FsTest.Str(rec!, "originalPath"));
        Assert.Equal("file", FsTest.Str(rec!, "itemType"));
        Assert.Equal(14, FsTest.Long(rec!, "sizeBytes"));
        Assert.Equal("TRASHED", FsTest.Str(rec!, "state"));
        Assert.Equal(trashWait.RequestId, FsTest.Str(rec!, "operationId"));
        Assert.False(string.IsNullOrWhiteSpace(FsTest.Str(rec!, "trashedAt")));

        // --- restore за originalPath ---
        var restoreWait = await broker.ExecuteAsync(FsTest.Input("filesystem.restore", FsTest.Obj(("originalPath", "work/secret-report.txt"))));
        Assert.True(restoreWait.Status == ToolExecutionStatuses.WaitingApproval,
            $"restore: status={restoreWait.Status}, code={restoreWait.ErrorCode}, message={restoreWait.Message}");
        Assert.False(File.Exists(original));
        var restored = await broker.ApproveAsync(restoreWait.RequestId, "ok");
        Assert.True(restored.Success, restored.Message);
        Assert.True(File.Exists(original));
        Assert.Equal("important data", File.ReadAllText(original));
        var list2 = await broker.ExecuteAsync(FsTest.Input("filesystem.trash_list", FsTest.Obj(("state", "RESTORED"))));
        Assert.Contains((list2.Data!["items"] as JsonArray)!.OfType<JsonObject>(), i => FsTest.Str(i, "id") == trashId);

        // --- конфлікт при відновленні ---
        var trash2 = await FsTest.RunApprovedAsync(broker, "filesystem.trash", FsTest.Obj(("path", "work/secret-report.txt")));
        Assert.True(trash2.Success, trash2.Message);
        var trash2Id = FsTest.Str(trash2.Data, "trashId");
        File.WriteAllText(original, "new file occupying path");
        var conflict = await broker.ExecuteAsync(FsTest.Input("filesystem.restore", FsTest.Obj(("trashId", trash2Id))));
        Assert.False(conflict.Success);
        Assert.Equal(ToolErrorCodes.ConflictDetected, conflict.ErrorCode);
        Assert.Equal("new file occupying path", File.ReadAllText(original));
        // overwrite=true (новий дозвіл) — перезаписує і фіксує overwritten=true.
        var overWait = await broker.ExecuteAsync(FsTest.Input("filesystem.restore", FsTest.Obj(("trashId", trash2Id), ("overwrite", true))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, overWait.Status);
        var overDone = await broker.ApproveAsync(overWait.RequestId, "ok");
        Assert.True(overDone.Success, overDone.Message);
        Assert.Equal("important data", File.ReadAllText(original));
        Assert.True(FsTest.Bool(overDone.Data, "overwritten"));

        // --- папка: без recursive заборонено, з recursive=true — у кошик і назад ---
        Directory.CreateDirectory(Path.Combine(root, "work", "dir"));
        File.WriteAllText(Path.Combine(root, "work", "dir", "in.txt"), "dir content");
        var dirNoRec = await broker.ExecuteAsync(FsTest.Input("filesystem.trash", FsTest.Obj(("path", "work/dir"))));
        Assert.False(dirNoRec.Success);
        Assert.Equal(ToolErrorCodes.InvalidArgument, dirNoRec.ErrorCode);
        Assert.True(Directory.Exists(Path.Combine(root, "work", "dir")));

        var dirTrash = await FsTest.RunApprovedAsync(broker, "filesystem.trash", FsTest.Obj(("path", "work/dir"), ("recursive", true)));
        Assert.True(dirTrash.Success, dirTrash.Message);
        Assert.Equal("directory", FsTest.Str(dirTrash.Data, "type"));
        Assert.False(Directory.Exists(Path.Combine(root, "work", "dir")));
        var dirRestore = await FsTest.RunApprovedAsync(broker, "filesystem.restore", FsTest.Obj(("trashId", FsTest.Str(dirTrash.Data, "trashId"))));
        Assert.True(dirRestore.Success, dirRestore.Message);
        Assert.Equal("dir content", File.ReadAllText(Path.Combine(root, "work", "dir", "in.txt")));

        // --- захист кореня робочої області та системних шляхів NOMAD ---
        var trashRootDir = await broker.ExecuteAsync(FsTest.Input("filesystem.trash", FsTest.Obj(("path", "."))));
        Assert.False(trashRootDir.Success);
        foreach (var protectedPath in new[] { "../data", "../config", "../logs", "../backups", "../workspace/trash" })
        {
            var p = await broker.ExecuteAsync(FsTest.Input("filesystem.trash", FsTest.Obj(("path", protectedPath))));
            Assert.False(p.Success, $"'{protectedPath}' не можна переміщувати в кошик");
            Assert.Equal(ToolErrorCodes.PathNotAllowed, p.ErrorCode);
        }
        // Невідомий trashId → FILE_NOT_FOUND.
        var missingRestore = await broker.ExecuteAsync(FsTest.Input("filesystem.restore", FsTest.Obj(("trashId", "trash-nope"))));
        Assert.False(missingRestore.Success);
        Assert.Equal(ToolErrorCodes.FileNotFound, missingRestore.ErrorCode);
    }

    [Fact]
    public async Task Compare_ReportsMetadataAndChecksumDifferences_WithoutChangingEitherFolder()
    {
        using var ws = new TestWorkspace("fs-cmp");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        var first = Path.Combine(root, "First");
        var second = Path.Combine(root, "Second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);

        File.WriteAllText(Path.Combine(first, "same.txt"), "identical");
        File.WriteAllText(Path.Combine(second, "same.txt"), "identical");
        var t1 = new DateTime(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(first, "same.txt"), t1);
        File.SetLastWriteTimeUtc(Path.Combine(second, "same.txt"), t1);

        File.WriteAllText(Path.Combine(first, "size.txt"), "short");
        File.WriteAllText(Path.Combine(second, "size.txt"), "much longer content");

        File.WriteAllText(Path.Combine(first, "hash.txt"), "ABCDEFGH");
        File.WriteAllText(Path.Combine(second, "hash.txt"), "ABCDEFGI"); // той самий розмір, інший вміст

        File.WriteAllText(Path.Combine(first, "mtime.txt"), "same bytes");
        File.WriteAllText(Path.Combine(second, "mtime.txt"), "same bytes");
        File.SetLastWriteTimeUtc(Path.Combine(first, "mtime.txt"), new DateTime(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(Path.Combine(second, "mtime.txt"), new DateTime(2024, 5, 2, 10, 0, 0, DateTimeKind.Utc));

        File.WriteAllText(Path.Combine(first, "only1.txt"), "only first");
        File.WriteAllText(Path.Combine(second, "only2.txt"), "only second");

        var snapshotFirst = Directory.GetFiles(first).ToDictionary(f => Path.GetFileName(f)!, f => Convert.ToHexString(File.ReadAllBytes(f!)));
        var snapshotSecond = Directory.GetFiles(second).ToDictionary(f => Path.GetFileName(f)!, f => Convert.ToHexString(File.ReadAllBytes(f!)));

        var meta = await broker.ExecuteAsync(FsTest.Input("filesystem.compare", FsTest.Obj(("first", "First"), ("second", "Second"), ("mode", "metadata"))));
        Assert.True(meta.Success, meta.Message);
        Assert.Equal(ToolRiskLevels.A, meta.RiskLevel);
        Assert.Equal("metadata", FsTest.Str(meta.Data, "mode"));
        var s = meta.Data!["summary"]!;
        Assert.Equal(1, FsTest.Int(s, "onlyInFirst"));
        Assert.Equal(1, FsTest.Int(s, "onlyInSecond"));
        Assert.Equal(1, FsTest.Int(s, "differentSize"));
        Assert.Contains("only1.txt", meta.Data["onlyInFirst"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Contains("only2.txt", meta.Data["onlyInSecond"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Contains("size.txt", meta.Data["differentSize"]!.AsArray().Select(x => x!.GetValue<string>()));
        // metadata-режим не порівнює хеші.
        Assert.Equal(0, FsTest.Int(s, "differentHash"));

        var sum = await broker.ExecuteAsync(FsTest.Input("filesystem.compare", FsTest.Obj(("first", "First"), ("second", "Second"), ("mode", "checksum"))));
        Assert.True(sum.Success, sum.Message);
        Assert.Equal("checksum", FsTest.Str(sum.Data, "mode"));
        var s2 = sum.Data!["summary"]!;
        var diffHash = sum.Data["differentHash"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Contains("hash.txt", diffHash);
        Assert.DoesNotContain("same.txt", diffHash);
        Assert.Equal(1, FsTest.Int(s2, "differentHash"));
        Assert.Contains("same.txt", sum.Data["identical"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Contains("mtime.txt", sum.Data["differentModified"]!.AsArray().Select(x => x!.GetValue<string>()));

        // Жодна папка не змінювалася (автосинхронізації немає).
        Assert.Equal(snapshotFirst, Directory.GetFiles(first).ToDictionary(f => Path.GetFileName(f)!, f => Convert.ToHexString(File.ReadAllBytes(f!))));
        Assert.Equal(snapshotSecond, Directory.GetFiles(second).ToDictionary(f => Path.GetFileName(f)!, f => Convert.ToHexString(File.ReadAllBytes(f!))));

        // Неіснуюча папка → DIRECTORY_NOT_FOUND.
        var missing = await broker.ExecuteAsync(FsTest.Input("filesystem.compare", FsTest.Obj(("first", "First"), ("second", "Nope"))));
        Assert.False(missing.Success);
        Assert.Equal(ToolErrorCodes.DirectoryNotFound, missing.ErrorCode);
    }

    [Fact]
    public async Task Duplicates_GroupsByIdentity_NeverDeletesFiles_AndReportsWastedBytes()
    {
        using var ws = new TestWorkspace("fs-dup");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "D", "sub"));
        var payload = "duplicate-content-0123456789";
        File.WriteAllText(Path.Combine(root, "D", "a.txt"), payload);
        File.WriteAllText(Path.Combine(root, "D", "sub", "b.txt"), payload);
        File.WriteAllText(Path.Combine(root, "D", "c.txt"), "duplicate-content-012345678X"); // той самий розмір, інший вміст
        File.WriteAllText(Path.Combine(root, "D", "unique.txt"), "unique content of another length");

        var r = await broker.ExecuteAsync(FsTest.Input("filesystem.duplicates", FsTest.Obj(("path", "D"))));
        Assert.True(r.Success, r.Message);
        Assert.Equal(ToolRiskLevels.A, r.RiskLevel);
        Assert.False(r.ApprovalRequired);
        Assert.Equal(1, FsTest.Int(r.Data, "duplicateGroups"));
        // duplicates — кількість зайвих копій (по групі з двох файлів: 1), wastedBytes — їхній розмір.
        Assert.Equal(1, FsTest.Int(r.Data, "duplicates"));
        Assert.Equal(payload.Length, FsTest.Long(r.Data, "wastedBytes"));
        var groups = (r.Data!["groups"] as JsonArray)!.OfType<JsonObject>().ToList();
        Assert.Single(groups);
        var files = groups[0]["files"]!.AsArray().Select(x => x!.GetValue<string>()).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(new[] { "D/a.txt", "D/sub/b.txt" }, files);
        Assert.Equal(64, FsTest.Str(groups[0], "hash").Length);
        Assert.Equal(2, FsTest.Int(groups[0], "count"));

        // Жоден файл не видалено й не змінено.
        Assert.True(File.Exists(Path.Combine(root, "D", "a.txt")));
        Assert.True(File.Exists(Path.Combine(root, "D", "sub", "b.txt")));
        Assert.True(File.Exists(Path.Combine(root, "D", "c.txt")));
        Assert.Empty(broker.ListPendingApprovals());

        // Порожня папка: груп немає.
        Directory.CreateDirectory(Path.Combine(root, "Empty"));
        var empty = await broker.ExecuteAsync(FsTest.Input("filesystem.duplicates", FsTest.Obj(("path", "Empty"))));
        Assert.True(empty.Success);
        Assert.Equal(0, FsTest.Int(empty.Data, "duplicateGroups"));
    }
}
