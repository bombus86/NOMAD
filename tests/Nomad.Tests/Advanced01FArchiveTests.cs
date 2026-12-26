using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Nomad.Api;
using Nomad.Chat.Tools;

namespace Nomad.Tests;

/// <summary>
/// ADVANCED-01F §6, §8: Archive Engine — ZIP/TAR/TAR.GZ/GZIP (вбудовані .NET), провайдери 7z/RAR
/// (PROVIDER_UNAVAILABLE, без автоматичного завантаження), безпека архівів (Zip Slip, абсолютні шляхи,
/// symlink-записи, шифрування, zip-бомби, ліміти записів), паролі не зберігаються й не журналюються.
/// </summary>
public sealed class Advanced01FArchiveTests
{
    private static string WsDir(NomadApplication app) => app.ToolBroker!.Workspace.Root;

    private static string[] EntryNames(JsonNode? data) =>
        (data?["entries"] as JsonArray)?.OfType<JsonObject>().Select(e => FsTest.Str(e, "name")).ToArray() ?? Array.Empty<string>();

    private static string[] ItemPaths(JsonNode? data) =>
        (data?["items"] as JsonArray)?.OfType<JsonObject>().Select(e => FsTest.Str(e, "path")).ToArray() ?? Array.Empty<string>();

    /// <summary>ZIP із записом без стиснення (для точної підміни байтів даних).</summary>
    private static void CreateStoredZip(string zipPath, string entryName, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);
        var e = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
        using var s = e.Open();
        s.Write(data, 0, data.Length);
    }

    // ==================== §6.3: можливості та провайдери ====================

    [Fact]
    public async Task ArchiveCapabilities_ReportsZipWritable_And7zRarUnavailable_WithoutClaimingUnsupportedOps()
    {
        using var ws = new TestWorkspace("arch-caps");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;

        var caps = await broker.ExecuteAsync(FsTest.Input("archive.capabilities"));
        Assert.True(caps.Success, caps.Message);
        Assert.Equal(ToolRiskLevels.A, caps.RiskLevel);
        Assert.False(caps.ApprovalRequired);

        var formats = caps.Data!["formats"] as JsonArray;
        Assert.NotNull(formats);
        JsonObject? Find(string f) => formats!.OfType<JsonObject>().FirstOrDefault(x => FsTest.Str(x, "format") == f);

        var zip = Find("zip");
        Assert.NotNull(zip);
        Assert.True(FsTest.Bool(zip, "available"));
        var zipOps = zip!["operations"] as JsonObject;
        Assert.True(FsTest.Bool(zipOps, "list"));
        Assert.True(FsTest.Bool(zipOps, "test"));
        Assert.True(FsTest.Bool(zipOps, "extract"));
        Assert.True(FsTest.Bool(zipOps, "extractSelected"));
        Assert.True(FsTest.Bool(zipOps, "create"));
        Assert.False(FsTest.Bool(zipOps, "password")); // не заявляємо непідтримувані операції

        foreach (var f in new[] { "7z", "rar" })
        {
            var p = Find(f);
            Assert.NotNull(p);
            Assert.False(FsTest.Bool(p, "available"));
            Assert.Equal("PROVIDER_UNAVAILABLE", FsTest.Str(p, "status"));
            var ops = p!["operations"] as JsonObject;
            Assert.False(FsTest.Bool(ops, "list"));
            Assert.False(FsTest.Bool(ops, "extract"));
            Assert.False(FsTest.Bool(ops, "create"));
        }

        var writable = (caps.Data!["writable"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
        Assert.Contains("zip", writable);
        Assert.DoesNotContain("7z", writable);
        Assert.DoesNotContain("rar", writable);

        var unavailable = (caps.Data!["unavailable"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
        Assert.Contains("7z", unavailable);
        Assert.Contains("rar", unavailable);

        // Ліміти безпеки беруться з конфігурації.
        var limits = caps.Data!["limits"] as JsonObject;
        Assert.Equal(10000, FsTest.Int(limits, "maxEntries"));
        Assert.True(FsTest.Long(limits, "maxTotalBytes") > 0);
        Assert.True(FsTest.Int(limits, "maxCompressionRatio") >= 2);
        Assert.True(FsTest.Int(limits, "maxDepth") >= 1);
        Assert.Empty(broker.ListPendingApprovals());
    }

    [Fact]
    public async Task Archive_7z_Rar_ReturnProviderUnavailable_AndNeverCreateOrExtractAnything()
    {
        using var ws = new TestWorkspace("arch-providers");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        File.WriteAllText(Path.Combine(root, "docs", "a.txt"), "data");
        File.WriteAllBytes(Path.Combine(root, "fake.7z"), new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4 });
        File.WriteAllBytes(Path.Combine(root, "fake.rar"), new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0, 0 });

        foreach (var (tool, source) in new[] { ("archive.info", "fake.7z"), ("archive.list", "fake.7z"), ("archive.test", "fake.7z"),
                     ("archive.info", "fake.rar"), ("archive.list", "fake.rar"), ("archive.test", "fake.rar") })
        {
            var r = await broker.ExecuteAsync(FsTest.Input(tool, FsTest.Obj(("source", source))));
            Assert.False(r.Success, $"{tool} {source}");
            Assert.Equal(ToolErrorCodes.ProviderUnavailable, r.ErrorCode);
        }

        var extract = await broker.ExecuteAsync(FsTest.Input("archive.extract", FsTest.Obj(("source", "fake.rar"), ("destination", "out-rar"))));
        Assert.False(extract.Success);
        Assert.Equal(ToolErrorCodes.ProviderUnavailable, extract.ErrorCode);
        Assert.False(Directory.Exists(Path.Combine(root, "out-rar")));

        var create7z = await broker.ExecuteAsync(FsTest.Input("archive.create", FsTest.Obj(("source", "docs"), ("destination", "docs.7z"))));
        Assert.False(create7z.Success);
        Assert.Equal(ToolErrorCodes.ProviderUnavailable, create7z.ErrorCode);
        Assert.False(File.Exists(Path.Combine(root, "docs.7z")));

        var createRar = await broker.ExecuteAsync(FsTest.Input("archive.create", FsTest.Obj(("source", "docs"), ("destination", "docs.rar"))));
        Assert.False(createRar.Success);
        Assert.Equal(ToolErrorCodes.ProviderUnavailable, createRar.ErrorCode);
        Assert.False(File.Exists(Path.Combine(root, "docs.rar")));

        // Жодних запитів на підтвердження й жодних змін на диску.
        Assert.Empty(broker.ListPendingApprovals());
    }

    // ==================== §6.2: ZIP повний цикл ====================

    [Fact]
    public async Task Archive_Zip_CreateListInfoTestExtractSelected_Roundtrip_WithUnicodeNames_LevelsConflictsAndDryRun()
    {
        using var ws = new TestWorkspace("arch-zip");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs", "sub"));
        File.WriteAllText(Path.Combine(root, "docs", "звіт.txt"), "NOMAD звіт 2026", Encoding.UTF8);
        File.WriteAllText(Path.Combine(root, "docs", "sub", "дані.csv"), "a,b\n1,2\n", Encoding.UTF8);
        File.WriteAllText(Path.Combine(root, "docs", "readme.md"), "# NOMAD", Encoding.UTF8);

        // dry-run: лише план, архів не створюється (рівень B, але без змін і без підтвердження)
        var dry = await broker.ExecuteAsync(FsTest.Input("archive.create", FsTest.Obj(
            ("source", "docs"), ("destination", "docs.zip"), ("dryRun", true))));
        Assert.True(dry.Success, dry.Message);
        Assert.Equal(ToolExecutionStatuses.Succeeded, dry.Status);
        Assert.False(dry.ApprovalRequired);
        Assert.True(FsTest.Bool(dry.Data, "dryRun"));
        Assert.Equal(3, FsTest.Int(dry.Data, "files"));
        Assert.False(File.Exists(Path.Combine(root, "docs.zip")));
        Assert.Empty(broker.ListPendingApprovals());

        // створення: рівень B → очікування підтвердження, архів ще не існує
        var ask = await broker.ExecuteAsync(FsTest.Input("archive.create", FsTest.Obj(("source", "docs"), ("destination", "docs.zip"))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, ask.Status);
        Assert.Equal(ToolRiskLevels.B, ask.RiskLevel);
        Assert.True(ask.ApprovalRequired);
        Assert.False(File.Exists(Path.Combine(root, "docs.zip")));

        var created = await broker.ApproveAsync(ask.RequestId, "test-approve");
        Assert.True(created.Success, created.Message);
        Assert.True(File.Exists(Path.Combine(root, "docs.zip")));
        Assert.Equal("zip", FsTest.Str(created.Data, "format"));
        Assert.Equal(3, FsTest.Int(created.Data, "files"));
        Assert.True(FsTest.Bool(created.Data, "verified"));
        Assert.Equal(3, FsTest.Int(created.Data, "testedEntries"));
        Assert.Equal(0, FsTest.Int(created.Data, "skippedLinks"));

        // повторне створення без overwrite → конфлікт ще до підтвердження
        var conflict = await broker.ExecuteAsync(FsTest.Input("archive.create", FsTest.Obj(("source", "docs"), ("destination", "docs.zip"))));
        Assert.False(conflict.Success);
        Assert.Equal(ToolErrorCodes.ConflictDetected, conflict.ErrorCode);
        Assert.Empty(broker.ListPendingApprovals());

        // list / info / test — рівень A, без підтверджень
        var list = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "docs.zip"))));
        Assert.True(list.Success, list.Message);
        Assert.Equal(ToolRiskLevels.A, list.RiskLevel);
        Assert.Equal("zip", FsTest.Str(list.Data, "format"));
        Assert.Equal("nomad.zip", FsTest.Str(list.Data, "providerId"));
        var names = EntryNames(list.Data);
        Assert.Contains(names, n => n.EndsWith("звіт.txt", StringComparison.Ordinal));
        Assert.Contains(names, n => n.EndsWith("дані.csv", StringComparison.Ordinal));
        Assert.Contains(names, n => n.EndsWith("readme.md", StringComparison.Ordinal));
        Assert.True(FsTest.Long(list.Data, "totalUncompressedBytes") > 0);
        Assert.False(FsTest.Bool(list.Data, "encrypted"));
        Assert.Equal(0, (list.Data!["nestedArchives"] as JsonArray)?.Count ?? 0);

        var info = await broker.ExecuteAsync(FsTest.Input("archive.info", FsTest.Obj(("source", "docs.zip"))));
        Assert.True(info.Success, info.Message);
        Assert.Equal(ToolRiskLevels.A, info.RiskLevel);
        Assert.Equal("zip", FsTest.Str(info.Data, "format"));
        Assert.True(FsTest.Int(info.Data, "entryCount") >= 3);
        Assert.Equal(3, FsTest.Int(info.Data, "fileCount"));
        Assert.False(FsTest.Bool(info.Data, "encrypted"));

        var test = await broker.ExecuteAsync(FsTest.Input("archive.test", FsTest.Obj(("source", "docs.zip"))));
        Assert.True(test.Success, test.Message);
        Assert.Equal(ToolRiskLevels.A, test.RiskLevel);
        Assert.True(FsTest.Bool(test.Data, "ok"));
        Assert.Equal(3, FsTest.Int(test.Data, "entriesTested"));

        // вибіркове розпакування: dry-run не створює папку
        var selDry = await broker.ExecuteAsync(FsTest.Input("archive.extract_selected", FsTest.Obj(
            ("source", "docs.zip"), ("destination", "out-dry"), ("selectedEntries", "docs/readme.md"), ("dryRun", true))));
        Assert.True(selDry.Success, selDry.Message);
        Assert.True(FsTest.Bool(selDry.Data, "dryRun"));
        Assert.False(Directory.Exists(Path.Combine(root, "out-dry")));
        Assert.Empty(broker.ListPendingApprovals());

        // вибіркове розпакування: лише вибраний запис (рівень B → підтвердження)
        var sel = await FsTest.RunApprovedAsync(broker, "archive.extract_selected",
            FsTest.Obj(("source", "docs.zip"), ("destination", "out-sel"), ("selectedEntries", "docs/readme.md")));
        Assert.True(sel.Success, sel.Message);
        Assert.Equal(1, FsTest.Int(sel.Data, "createdFiles"));
        Assert.True(File.Exists(Path.Combine(root, "out-sel", "docs", "readme.md")));
        Assert.False(File.Exists(Path.Combine(root, "out-sel", "docs", "звіт.txt")));

        // невідомий запис у selectedEntries → помилка валідації/попередньої перевірки, без змін
        var selMissing = await broker.ExecuteAsync(FsTest.Input("archive.extract_selected",
            FsTest.Obj(("source", "docs.zip"), ("destination", "out-sel2"), ("selectedEntries", "docs/nope.txt"))));
        Assert.False(selMissing.Success);
        Assert.Equal(ToolErrorCodes.InvalidArgument, selMissing.ErrorCode);
        Assert.False(Directory.Exists(Path.Combine(root, "out-sel2")));

        // повне розпакування: рівень B, підтвердження; вміст (включно з Unicode-іменами) збігається
        var exAsk = await broker.ExecuteAsync(FsTest.Input("archive.extract", FsTest.Obj(("source", "docs.zip"), ("destination", "out"))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, exAsk.Status);
        Assert.Equal(ToolRiskLevels.B, exAsk.RiskLevel);
        Assert.False(Directory.Exists(Path.Combine(root, "out")));
        var extracted = await broker.ApproveAsync(exAsk.RequestId, "test-approve");
        Assert.True(extracted.Success, extracted.Message);
        Assert.Equal(3, FsTest.Int(extracted.Data, "createdFiles"));
        Assert.Equal("NOMAD звіт 2026", File.ReadAllText(Path.Combine(root, "out", "docs", "звіт.txt"), Encoding.UTF8));
        Assert.Equal("a,b\n1,2\n", File.ReadAllText(Path.Combine(root, "out", "docs", "sub", "дані.csv"), Encoding.UTF8));
        Assert.Equal("# NOMAD", File.ReadAllText(Path.Combine(root, "out", "docs", "readme.md"), Encoding.UTF8));
        Assert.Equal(FsTest.Sha256Hex(Path.Combine(root, "docs", "звіт.txt")), FsTest.Sha256Hex(Path.Combine(root, "out", "docs", "звіт.txt")));

        // конфлікт імен при повторному розпакуванні (overwrite=false) → CONFLICT_DETECTED до підтвердження
        var exConflict = await broker.ExecuteAsync(FsTest.Input("archive.extract", FsTest.Obj(("source", "docs.zip"), ("destination", "out"))));
        Assert.False(exConflict.Success);
        Assert.Equal(ToolErrorCodes.ConflictDetected, exConflict.ErrorCode);
        Assert.Empty(broker.ListPendingApprovals());

        // overwrite=true → перезапис дозволено явно, вміст оновлено
        File.WriteAllText(Path.Combine(root, "out", "docs", "readme.md"), "stale");
        var exOver = await FsTest.RunApprovedAsync(broker, "archive.extract",
            FsTest.Obj(("source", "docs.zip"), ("destination", "out"), ("overwrite", true)));
        Assert.True(exOver.Success, exOver.Message);
        Assert.Equal(3, FsTest.Int(exOver.Data, "overwritten"));
        Assert.Equal("# NOMAD", File.ReadAllText(Path.Combine(root, "out", "docs", "readme.md"), Encoding.UTF8));
    }

    // ==================== §6.1: TAR / TAR.GZ / GZIP (вбудовані провайдери .NET) ====================

    [Fact]
    public async Task Archive_Tar_TarGz_Gzip_CreateListTestExtract_Roundtrip_AndGzipRejectsFolder()
    {
        using var ws = new TestWorkspace("arch-tar");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs", "sub"));
        File.WriteAllText(Path.Combine(root, "docs", "a.txt"), "alpha", Encoding.UTF8);
        File.WriteAllText(Path.Combine(root, "docs", "sub", "b.txt"), "beta", Encoding.UTF8);

        // --- TAR ---
        var tar = await FsTest.RunApprovedAsync(broker, "archive.create", FsTest.Obj(("source", "docs"), ("destination", "docs.tar")));
        Assert.True(tar.Success, tar.Message + " | " + tar.ErrorDetails);
        Assert.Equal("tar", FsTest.Str(tar.Data, "format"));
        Assert.Equal(2, FsTest.Int(tar.Data, "files"));
        var tarList = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "docs.tar"))));
        Assert.True(tarList.Success, tarList.Message);
        Assert.Equal("tar", FsTest.Str(tarList.Data, "format"));
        Assert.Equal("nomad.tar", FsTest.Str(tarList.Data, "providerId"));
        Assert.Contains("docs/a.txt", EntryNames(tarList.Data));
        Assert.Contains("docs/sub/b.txt", EntryNames(tarList.Data));
        var tarTest = await broker.ExecuteAsync(FsTest.Input("archive.test", FsTest.Obj(("source", "docs.tar"))));
        Assert.True(tarTest.Success, tarTest.Message);
        var tarEx = await FsTest.RunApprovedAsync(broker, "archive.extract", FsTest.Obj(("source", "docs.tar"), ("destination", "out-tar")));
        Assert.True(tarEx.Success, tarEx.Message);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "out-tar", "docs", "a.txt"), Encoding.UTF8));
        Assert.Equal("beta", File.ReadAllText(Path.Combine(root, "out-tar", "docs", "sub", "b.txt"), Encoding.UTF8));

        // --- TAR.GZ ---
        var tgz = await FsTest.RunApprovedAsync(broker, "archive.create", FsTest.Obj(("source", "docs"), ("destination", "docs.tar.gz")));
        Assert.True(tgz.Success, tgz.Message);
        Assert.Equal("tar.gz", FsTest.Str(tgz.Data, "format"));
        var tgzList = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "docs.tar.gz"))));
        Assert.True(tgzList.Success, tgzList.Message);
        Assert.Equal("tar.gz", FsTest.Str(tgzList.Data, "format"));
        Assert.Equal("nomad.targz", FsTest.Str(tgzList.Data, "providerId"));
        Assert.Contains("docs/a.txt", EntryNames(tgzList.Data));
        var tgzTest = await broker.ExecuteAsync(FsTest.Input("archive.test", FsTest.Obj(("source", "docs.tar.gz"))));
        Assert.True(tgzTest.Success, tgzTest.Message);
        var tgzEx = await FsTest.RunApprovedAsync(broker, "archive.extract", FsTest.Obj(("source", "docs.tar.gz"), ("destination", "out-tgz")));
        Assert.True(tgzEx.Success, tgzEx.Message);
        Assert.Equal("beta", File.ReadAllText(Path.Combine(root, "out-tgz", "docs", "sub", "b.txt"), Encoding.UTF8));

        // --- GZIP (один файл) ---
        var gz = await FsTest.RunApprovedAsync(broker, "archive.create", FsTest.Obj(("source", "docs/a.txt"), ("destination", "single.txt.gz")));
        Assert.True(gz.Success, gz.Message);
        Assert.Equal("gz", FsTest.Str(gz.Data, "format"));
        var gzList = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "single.txt.gz"))));
        Assert.True(gzList.Success, gzList.Message);
        Assert.Equal("gz", FsTest.Str(gzList.Data, "format"));
        Assert.Equal("nomad.gzip", FsTest.Str(gzList.Data, "providerId"));
        Assert.Equal(new[] { "single.txt" }, EntryNames(gzList.Data));
        var gzTest = await broker.ExecuteAsync(FsTest.Input("archive.test", FsTest.Obj(("source", "single.txt.gz"))));
        Assert.True(gzTest.Success, gzTest.Message);
        var gzEx = await FsTest.RunApprovedAsync(broker, "archive.extract", FsTest.Obj(("source", "single.txt.gz"), ("destination", "out-gz")));
        Assert.True(gzEx.Success, gzEx.Message);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(root, "out-gz", "single.txt"), Encoding.UTF8));

        // GZIP не стискає папку → INVALID_ARGUMENT ще до підтвердження.
        var gzDir = await broker.ExecuteAsync(FsTest.Input("archive.create", FsTest.Obj(("source", "docs"), ("destination", "folder.gz"))));
        Assert.False(gzDir.Success);
        Assert.Equal(ToolErrorCodes.InvalidArgument, gzDir.ErrorCode);
        Assert.False(File.Exists(Path.Combine(root, "folder.gz")));
        Assert.Empty(broker.ListPendingApprovals());
    }

    // ==================== §8: пошкоджені/невідомі архіви ====================

    [Fact]
    public async Task Archive_CorruptedAndUnknownFiles_ReturnExactErrors_WithoutLeavingPartialFiles()
    {
        using var ws = new TestWorkspace("arch-corrupt");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "bad"));

        // не ZIP, але з розширенням .zip
        File.WriteAllText(Path.Combine(root, "bad", "garbage.zip"), new string('x', 200));
        var garbage = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "bad/garbage.zip"))));
        Assert.False(garbage.Success);
        Assert.Equal(ToolErrorCodes.ArchiveInvalid, garbage.ErrorCode);

        // замалий файл
        File.WriteAllBytes(Path.Combine(root, "bad", "tiny.zip"), new byte[] { 1, 2, 3 });
        var tiny = await broker.ExecuteAsync(FsTest.Input("archive.test", FsTest.Obj(("source", "bad/tiny.zip"))));
        Assert.False(tiny.Success);
        Assert.Equal(ToolErrorCodes.ArchiveInvalid, tiny.ErrorCode);

        // невідомий формат
        File.WriteAllText(Path.Combine(root, "bad", "note.xyz"), "not an archive");
        var unknown = await broker.ExecuteAsync(FsTest.Input("archive.info", FsTest.Obj(("source", "bad/note.xyz"))));
        Assert.False(unknown.Success);
        Assert.Equal(ToolErrorCodes.UnsupportedFormat, unknown.ErrorCode);

        // пошкоджені дані запису (CRC32 не збігається): list бачить каталог, test/extract — ARCHIVE_CORRUPTED
        var corrupt = Path.Combine(root, "bad", "corrupt.zip");
        var payload = Encoding.UTF8.GetBytes("ABCDEFGH");
        CreateStoredZip(corrupt, "data.txt", payload);
        var bytes = File.ReadAllBytes(corrupt);
        var idx = FindSequence(bytes, payload);
        Assert.True(idx > 0, "дані запису мають бути знайдені в ZIP без стиснення");
        bytes[idx] ^= 0xFF;
        File.WriteAllBytes(corrupt, bytes);

        var list = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "bad/corrupt.zip"))));
        Assert.True(list.Success, list.Message);
        var test = await broker.ExecuteAsync(FsTest.Input("archive.test", FsTest.Obj(("source", "bad/corrupt.zip"))));
        Assert.False(test.Success);
        Assert.Equal(ToolErrorCodes.ArchiveCorrupted, test.ErrorCode);

        var exAsk = await broker.ExecuteAsync(FsTest.Input("archive.extract", FsTest.Obj(("source", "bad/corrupt.zip"), ("destination", "out-corrupt"))));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, exAsk.Status);
        var ex = await broker.ApproveAsync(exAsk.RequestId, "test-approve");
        Assert.False(ex.Success);
        Assert.Equal(ToolErrorCodes.ArchiveCorrupted, ex.ErrorCode);
        Assert.True(ex.PartialChanges, "пошкодження під час розпакування позначається як часткові зміни");
        Assert.Equal("partial_changes_possible", ex.Warning);
        // часткових/тимчасових файлів не залишилося
        var outDir = Path.Combine(root, "out-corrupt");
        Assert.True(!Directory.Exists(outDir) || Directory.GetFiles(outDir, "*", SearchOption.AllDirectories).Length == 0);
        Assert.Empty(Directory.GetFiles(root, ".nomad-extract-*.tmp", SearchOption.AllDirectories));
    }

    private static int FindSequence(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i + needle.Length <= haystack.Length; i++)
        {
            var ok = true;
            for (var j = 0; j < needle.Length; j++)
                if (haystack[i + j] != needle[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    // ==================== §8: вкладені архіви не розпаковуються автоматично ====================

    [Fact]
    public async Task Archive_NestedArchive_IsExtractedAsPlainFile_AndNeverAutoExtracted()
    {
        using var ws = new TestWorkspace("arch-nested");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "bundle"));
        FsTest.CreateZip(Path.Combine(root, "bundle", "inner.zip"), ("inside.txt", Encoding.UTF8.GetBytes("inner-payload")));
        File.WriteAllText(Path.Combine(root, "bundle", "outer.txt"), "outer");

        var created = await FsTest.RunApprovedAsync(broker, "archive.create", FsTest.Obj(("source", "bundle"), ("destination", "bundle.zip")));
        Assert.True(created.Success, created.Message);

        var list = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "bundle.zip"))));
        Assert.True(list.Success, list.Message);
        var nestedInList = (list.Data!["nestedArchives"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
        Assert.Contains(nestedInList, n => n.EndsWith("inner.zip", StringComparison.OrdinalIgnoreCase));

        var extracted = await FsTest.RunApprovedAsync(broker, "archive.extract", FsTest.Obj(("source", "bundle.zip"), ("destination", "out-bundle")));
        Assert.True(extracted.Success, extracted.Message);
        var nested = (extracted.Data!["nestedArchives"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
        Assert.Contains(nested, n => n.EndsWith("inner.zip", StringComparison.OrdinalIgnoreCase));
        var warnings = (extracted.Data!["warnings"] as JsonArray)?.Select(w => w!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
        Assert.Contains(warnings, w => w.Contains("Вкладені архіви", StringComparison.OrdinalIgnoreCase));

        // вкладений архів лежить як звичайний файл; його вміст ніде не розпаковано
        Assert.True(File.Exists(Path.Combine(root, "out-bundle", "bundle", "inner.zip")));
        Assert.True(File.Exists(Path.Combine(root, "out-bundle", "bundle", "outer.txt")));
        Assert.Empty(Directory.GetFiles(root, "inside.txt", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(root, "inner", SearchOption.AllDirectories));
    }

    // ==================== §8: Zip Slip, абсолютні шляхи, ADS, symlink-записи ====================

    [Fact]
    public async Task Archive_UnsafeEntries_ZipSlip_AbsolutePath_DrivePath_Ads_Symlink_AreRejected_BeforeAnyWrite()
    {
        using var ws = new TestWorkspace("arch-unsafe");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "archives"));
        var payload = Encoding.UTF8.GetBytes("evil");
        var cases = new (string File, Action<string> Create)[]
        {
            ("slip.zip", p => FsTest.CreateZip(p, ("../evil.txt", payload))),
            ("nested-slip.zip", p => FsTest.CreateZip(p, ("docs/../../evil.txt", payload))),
            ("abs.zip", p => FsTest.CreateZip(p, ("/etc/evil.txt", payload))),
            ("drive.zip", p => FsTest.CreateZip(p, ("C:/Windows/evil.txt", payload))),
            ("ads.zip", p => FsTest.CreateZip(p, ("docs/a.txt:stream", payload))),
            ("link.zip", p => FsTest.CreateZipWithSymlinkEntry(p, "link", "../../outside.txt", "ok.txt", Encoding.UTF8.GetBytes("ok")))
        };

        foreach (var (file, create) in cases)
        {
            create(Path.Combine(root, "archives", file));
            var src = "archives/" + file;

            var list = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", src))));
            Assert.False(list.Success, $"{file}: list має бути відхилено");
            Assert.Equal(ToolErrorCodes.ArchiveUnsafe, list.ErrorCode);

            var test = await broker.ExecuteAsync(FsTest.Input("archive.test", FsTest.Obj(("source", src))));
            Assert.False(test.Success, $"{file}: test має бути відхилено");
            Assert.Equal(ToolErrorCodes.ArchiveUnsafe, test.ErrorCode);

            var extract = await broker.ExecuteAsync(FsTest.Input("archive.extract",
                FsTest.Obj(("source", src), ("destination", "out-" + Path.GetFileNameWithoutExtension(file)))));
            Assert.False(extract.Success, $"{file}: extract має бути відхилено");
            Assert.Equal(ToolErrorCodes.ArchiveUnsafe, extract.ErrorCode);
        }

        // Жодного підтвердження не створено, жодного файлу не записано (ні всередині, ні поза робочою областю).
        Assert.Empty(broker.ListPendingApprovals());
        Assert.False(File.Exists(Path.Combine(root, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(root, "workspace", "evil.txt")));
        Assert.False(File.Exists(Path.Combine(ws.Root, "evil.txt")));
        Assert.Empty(Directory.GetDirectories(root, "out-*"));
    }

    // ==================== §8: шифровані архіви; паролі не зберігаються й не журналюються ====================

    [Fact]
    public async Task Archive_EncryptedZip_IsRejected_AndPasswordIsNeverStoredInRequestsHistoryLogsOrDatabase()
    {
        using var ws = new TestWorkspace("arch-enc");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        var zip = Path.Combine(root, "enc.zip");
        FsTest.CreateZip(zip, ("secret.txt", Encoding.UTF8.GetBytes("payload")));
        FsTest.PatchZipAsEncrypted(zip);

        // Скан структури бачить прапорець шифрування → ARCHIVE_ENCRYPTED для читання й перевірки.
        var list = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "enc.zip"))));
        Assert.False(list.Success);
        Assert.Equal(ToolErrorCodes.ArchiveEncrypted, list.ErrorCode);
        var test = await broker.ExecuteAsync(FsTest.Input("archive.test", FsTest.Obj(("source", "enc.zip"))));
        Assert.False(test.Success);
        Assert.Equal(ToolErrorCodes.ArchiveEncrypted, test.ErrorCode);
        Assert.Empty(broker.ListPendingApprovals());

        // Спроба передати пароль: не підтримується, архів не розпаковується.
        const string secret = "TopSecret-01F-Passw0rd!";
        var withPass = await broker.ExecuteAsync(FsTest.Input("archive.extract",
            FsTest.Obj(("source", "enc.zip"), ("destination", "out-enc"), ("password", secret))));
        Assert.False(withPass.Success);
        Assert.Equal(ToolErrorCodes.ArchiveEncrypted, withPass.ErrorCode);
        Assert.DoesNotContain(secret, withPass.Message ?? "");
        Assert.DoesNotContain(secret, withPass.Data?.ToJsonString() ?? "");
        Assert.False(Directory.Exists(Path.Combine(root, "out-enc")));
        Assert.Empty(broker.ListPendingApprovals());

        // Без пароля — теж ARCHIVE_ENCRYPTED (захист до розпакування).
        var noPass = await broker.ExecuteAsync(FsTest.Input("archive.extract", FsTest.Obj(("source", "enc.zip"), ("destination", "out-enc"))));
        Assert.False(noPass.Success);
        Assert.Equal(ToolErrorCodes.ArchiveEncrypted, noPass.ErrorCode);
        Assert.Empty(broker.ListPendingApprovals());

        // Пароль замаскований у сховищі запитів, історії та журналах/БД.
        var req = broker.GetRequest(withPass.RequestId);
        Assert.NotNull(req);
        Assert.Equal("***", req!.Parameters["password"]?.GetValue<string>());
        var historyJson = System.Text.Json.JsonSerializer.Serialize(broker.GetHistory(limit: 100));
        Assert.DoesNotContain(secret, historyJson);
        var requestsJson = System.Text.Json.JsonSerializer.Serialize(broker.ListRequests(limit: 100));
        Assert.DoesNotContain(secret, requestsJson);

        var dataDir = Path.Combine(ws.Root, "data");
        if (Directory.Exists(dataDir))
        {
            foreach (var f in Directory.EnumerateFiles(dataDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var ms = new MemoryStream();
                    fs.CopyTo(ms);
                    Assert.DoesNotContain(secret, Encoding.UTF8.GetString(ms.ToArray()));
                }
                catch (IOException)
                {
                    // файл зайнятий іншим процесом — не валимо тест
                }
            }
        }
    }

    // ==================== §8: ліміти записів і zip-бомби ====================

    [Fact]
    public async Task Archive_Limits_EntryCountAndCompressionRatio_ReturnArchiveLimitExceeded_AndExtractNothing()
    {
        using var ws = new TestWorkspace("arch-limits");
        using var app = FsTest.NewApp(ws, "{\"toolBroker\":{\"archiveMaxEntries\":3,\"archiveMaxCompressionRatio\":2}}");
        var broker = app.ToolBroker!;
        var root = WsDir(app);

        // 4 записи при ліміті 3
        FsTest.CreateZip(Path.Combine(root, "many.zip"),
            ("a.txt", Encoding.UTF8.GetBytes("1")), ("b.txt", Encoding.UTF8.GetBytes("2")),
            ("c.txt", Encoding.UTF8.GetBytes("3")), ("d.txt", Encoding.UTF8.GetBytes("4")));
        var manyList = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "many.zip"))));
        Assert.False(manyList.Success);
        Assert.Equal(ToolErrorCodes.ArchiveLimitExceeded, manyList.ErrorCode);
        var manyEx = await broker.ExecuteAsync(FsTest.Input("archive.extract", FsTest.Obj(("source", "many.zip"), ("destination", "out-many"))));
        Assert.False(manyEx.Success);
        Assert.Equal(ToolErrorCodes.ArchiveLimitExceeded, manyEx.ErrorCode);
        Assert.False(Directory.Exists(Path.Combine(root, "out-many")));

        // zip-бомба: 2 МБ нуль-подібних даних стискаються у ~2 КБ (коефіцієнт >> 2)
        var big = new byte[2 * 1024 * 1024];
        Array.Fill(big, (byte)'A');
        FsTest.CreateZip(Path.Combine(root, "bomb.zip"), ("big.txt", big));
        var bombList = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "bomb.zip"))));
        Assert.False(bombList.Success);
        Assert.Equal(ToolErrorCodes.ArchiveLimitExceeded, bombList.ErrorCode);
        var bombTest = await broker.ExecuteAsync(FsTest.Input("archive.test", FsTest.Obj(("source", "bomb.zip"))));
        Assert.False(bombTest.Success);
        Assert.Equal(ToolErrorCodes.ArchiveLimitExceeded, bombTest.ErrorCode);
        var bombEx = await broker.ExecuteAsync(FsTest.Input("archive.extract", FsTest.Obj(("source", "bomb.zip"), ("destination", "out-bomb"))));
        Assert.False(bombEx.Success);
        Assert.Equal(ToolErrorCodes.ArchiveLimitExceeded, bombEx.ErrorCode);
        Assert.False(Directory.Exists(Path.Combine(root, "out-bomb")));
        Assert.Empty(broker.ListPendingApprovals());

        // Звичайний невеликий архів у межах лімітів працює.
        FsTest.CreateZip(Path.Combine(root, "ok.zip"), ("x.txt", Encoding.UTF8.GetBytes("x")), ("y.txt", Encoding.UTF8.GetBytes("y")));
        var ok = await broker.ExecuteAsync(FsTest.Input("archive.list", FsTest.Obj(("source", "ok.zip"))));
        Assert.True(ok.Success, ok.Message);
        Assert.Equal(2, EntryNames(ok.Data).Length);
    }

    // ==================== §7: безпека файлової системи ====================

    [Fact]
    public async Task FilesystemSecurity_Traversal_OutsideWorkspace_Ads_ReservedNames_Devices_AndJunctions_AreDenied()
    {
        using var ws = new TestWorkspace("fs-sec");
        using var app = FsTest.NewApp(ws);
        var broker = app.ToolBroker!;
        var root = WsDir(app);
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        File.WriteAllText(Path.Combine(root, "docs", "a.txt"), "data");

        async Task<ToolResult> Run(string tool, params (string, object?)[] p) =>
            await broker.ExecuteAsync(FsTest.Input(tool, FsTest.Obj(p)));

        // --- Path Traversal / вихід за workspace ---
        foreach (var bad in new[]
                 {
                     "../nomad.root", "../config/nomad.json", "../../config/nomad.json", "../../data/nomad.db",
                     "docs/../../../escape.txt", "../workspace/trash"
                 })
        {
            var r = await Run("filesystem.stat", ("path", bad));
            Assert.False(r.Success, $"'{bad}' має бути заборонено");
            Assert.Equal(ToolErrorCodes.PathNotAllowed, r.ErrorCode);
        }

        // --- абсолютний шлях поза робочою областю ---
        var outsideFile = Path.Combine(Path.GetTempPath(), "nomad-outside-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        var abs = await Run("filesystem.stat", ("path", outsideFile));
        Assert.False(abs.Success);
        Assert.Equal(ToolErrorCodes.PathNotAllowed, abs.ErrorCode);

        // --- UNC, пристрій, відносний до диска шлях ---
        foreach (var bad in new[] { @"\\server\share\x.txt", @"\\?\C:\Windows\win.ini", @"\\.\PhysicalDrive0", "C:relative.txt" })
        {
            var r = await Run("filesystem.exists", ("path", bad));
            Assert.False(r.Success, $"'{bad}' має бути заборонено");
            Assert.Equal(ToolErrorCodes.PathNotAllowed, r.ErrorCode);
        }

        // --- NTFS Alternate Data Streams, зарезервовані імена пристроїв, кінцева крапка ---
        foreach (var bad in new[] { "docs/a.txt:hidden", "docs/a.txt:$DATA", "docs/CON", "docs/NUL.txt", "docs/COM1", "docs/name.", "docs/LPT1" })
        {
            var r = await Run("filesystem.stat", ("path", bad));
            Assert.False(r.Success, $"'{bad}' має бути заборонено");
            Assert.Equal(ToolErrorCodes.PathNotAllowed, r.ErrorCode);
        }

        // --- запис поза робочою областю заборонено (нічого не створюється) ---
        var mkdirEscape = await Run("filesystem.mkdir", ("path", "../escape-dir"));
        Assert.False(mkdirEscape.Success);
        Assert.Equal(ToolErrorCodes.PathNotAllowed, mkdirEscape.ErrorCode);
        Assert.False(Directory.Exists(Path.Combine(root, "..", "escape-dir")));

        var copyEscape = await Run("filesystem.copy", ("source", "docs/a.txt"), ("destination", "../escape.txt"));
        Assert.False(copyEscape.Success);
        Assert.Equal(ToolErrorCodes.PathNotAllowed, copyEscape.ErrorCode);
        Assert.False(File.Exists(Path.Combine(root, "..", "escape.txt")));

        // --- junction усередині робочої області, що вказує поза неї ---
        var outsideDir = Path.Combine(ws.Root, "outside-secret");
        Directory.CreateDirectory(outsideDir);
        File.WriteAllText(Path.Combine(outsideDir, "secret.txt"), "TOP-SECRET-OUTSIDE");
        var link = Path.Combine(root, "link");
        if (FsTest.TryCreateJunction(link, outsideDir))
        {
            try
            {
                var viaLink = await Run("filesystem.stat", ("path", "link/secret.txt"));
                Assert.False(viaLink.Success);
                Assert.Equal(ToolErrorCodes.PathNotAllowed, viaLink.ErrorCode);

                var mkdirVia = await Run("filesystem.mkdir", ("path", "link/newdir"));
                Assert.False(mkdirVia.Success);
                Assert.Equal(ToolErrorCodes.PathNotAllowed, mkdirVia.ErrorCode);
                Assert.False(Directory.Exists(Path.Combine(outsideDir, "newdir")));

                var copyVia = await Run("filesystem.copy", ("source", "link/secret.txt"), ("destination", "leak.txt"));
                Assert.False(copyVia.Success);
                Assert.Equal(ToolErrorCodes.PathNotAllowed, copyVia.ErrorCode);
                Assert.False(File.Exists(Path.Combine(root, "leak.txt")));

                var searchVia = await Run("filesystem.search", ("path", "link"));
                Assert.False(searchVia.Success);
                Assert.Equal(ToolErrorCodes.PathNotAllowed, searchVia.ErrorCode);

                // Обхід дерева й пошук не заходять у junction і не розкривають зовнішні файли.
                var tree = await Run("filesystem.tree", ("path", "."), ("depth", 4), ("limit", 500));
                Assert.True(tree.Success, tree.Message);
                Assert.DoesNotContain("secret.txt", tree.Data!.ToJsonString());
                var search = await Run("filesystem.search", ("path", "."), ("name", "secret"));
                Assert.True(search.Success, search.Message);
                Assert.Empty(ItemPaths(search.Data));
            }
            finally
            {
                try { Directory.Delete(link); } catch { }
            }
        }

        // --- symlink на файл поза робочою областю (якщо ОС дозволяє створення) ---
        var sym = Path.Combine(root, "docs", "sym.txt");
        if (FsTest.TryCreateSymlink(sym, Path.Combine(outsideDir, "secret.txt")))
        {
            try
            {
                var stat = await Run("filesystem.stat", ("path", "docs/sym.txt"));
                Assert.False(stat.Success);
                Assert.Equal(ToolErrorCodes.PathNotAllowed, stat.ErrorCode);
                var read = await Run("filesystem.hash", ("path", "docs/sym.txt"));
                Assert.False(read.Success);
                Assert.Equal(ToolErrorCodes.PathNotAllowed, read.ErrorCode);
            }
            finally
            {
                try { File.Delete(sym); } catch { }
            }
        }

        // Жодних запитів на підтвердження відхилені операції не створюють.
        Assert.Empty(broker.ListPendingApprovals());
    }
}
