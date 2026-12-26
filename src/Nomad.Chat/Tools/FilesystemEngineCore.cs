using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Nomad.Core.Resources;

namespace Nomad.Chat.Tools;

/// <summary>Спільні потокові операції Filesystem Engine (ADVANCED-01F §4, §22, §23).</summary>
internal static class FsOps
{
    public const int BufferSize = 81920;
    public const int MaxWalkEntries = 50000;

    /// <summary>
    /// Резерв місця для перевірки запису (BL-79): та сама адаптивна політика, що й у ResourcePolicy —
    /// явний resources.diskReserveGb (>0) або 0,5 % тому в межах 1–2 GiB; фіксованих 10 GiB чи 16 МБ більше немає.
    /// </summary>
    public static long DiskReserveBytesFor(string targetPath, int configuredReserveGb = 0) =>
        (long)Math.Ceiling(ResourcePolicy.EffectiveDiskReserveGb(targetPath, configuredReserveGb) * 1024d * 1024d * 1024d);

    public static ToolWorkspace Workspace(ToolExecutionContext context) => ToolWorkspace.FromConfig(context.Paths, context.Config);

    public static long? FreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return null;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch
        {
            return null;
        }
    }

    public static bool HasDiskSpace(string targetPath, long neededBytes, out string error, int configuredReserveGb = 0)
    {
        error = "";
        var free = FreeBytes(targetPath);
        if (free is null) return true;
        var reserveBytes = DiskReserveBytesFor(targetPath, configuredReserveGb);
        if (free.Value < neededBytes + reserveBytes)
        {
            error = $"Недостатньо вільного місця на диску: потрібно {neededBytes} байт (+резерв {reserveBytes} байт), вільно {free.Value} байт.";
            return false;
        }
        return true;
    }

    public static string TempPath(string directory, string kind) =>
        Path.Combine(directory, $".nomad-{kind}-{Guid.NewGuid():N}.tmp");

    public static bool TryDeleteFile(string? path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryDeleteDirectory(string? path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) Directory.Delete(path, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<(long Bytes, string Hash)> HashFileAsync(string path, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[BufferSize];
        long total = 0;
        int read;
        while ((read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            total += read;
        }
        return (total, Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant());
    }

    /// <summary>Потокове копіювання файла в тимчасовий файл у каталозі призначення (з перевіркою скасування).</summary>
    public static async Task<long> CopyFileStreamAsync(string source, string destTemp, CancellationToken ct)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize,
            FileOptions.Asynchronous);
        var buffer = new byte[BufferSize];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            total += read;
        }
        await output.FlushAsync(ct);
        return total;
    }

    /// <summary>Швидкий відбиток для попередньої перевірки дублікатів: перші та останні 4 КБ файла.</summary>
    public static async Task<string> QuickFingerprintAsync(string path, long size, CancellationToken ct)
    {
        const int chunk = 4096;
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, chunk,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var head = new byte[Math.Min(chunk, size)];
        var read = await fs.ReadAsync(head.AsMemory(0, head.Length), ct);
        sha.AppendData(head, 0, read);
        if (size > chunk * 2)
        {
            fs.Seek(-Math.Min(chunk, size), SeekOrigin.End);
            var tail = new byte[chunk];
            read = await fs.ReadAsync(tail.AsMemory(0, tail.Length), ct);
            sha.AppendData(tail, 0, read);
        }
        sha.AppendData(BitConverter.GetBytes(size));
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }
}

internal sealed class DirMeasure
{
    public long Files;
    public long Directories;
    public long Bytes;
    public bool Truncated;
    public int SkippedLinks;
}

internal static class FsWalk
{
    /// <summary>Обмежений вимір каталогу: глибина, кількість елементів, час; symlink/junction не обходяться.</summary>
    public static DirMeasure MeasureDirectory(string dir, int maxDepth, int maxEntries, long maxTimeMs, CancellationToken ct,
        Stopwatch? sw = null)
    {
        sw ??= Stopwatch.StartNew();
        var result = new DirMeasure();
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((dir, 1));
        var seen = 0;
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (sw.ElapsedMilliseconds > maxTimeMs) { result.Truncated = true; break; }
            var (current, depth) = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(current).EnumerateFileSystemInfos(); }
            catch { continue; }
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (++seen > maxEntries || sw.ElapsedMilliseconds > maxTimeMs) { result.Truncated = true; return result; }
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    result.SkippedLinks++;
                    continue;
                }
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    result.Directories++;
                    if (depth < maxDepth) stack.Push((entry.FullName, depth + 1));
                    else result.Truncated = true;
                }
                else
                {
                    result.Files++;
                    try { result.Bytes += ((FileInfo)entry).Length; } catch { /* ignore */ }
                }
            }
        }
        return result;
    }

    /// <summary>Список файлів (відносний шлях від кореня, повний шлях, розмір, зміна) з обмеженнями.</summary>
    public static List<FileEntry> ListFiles(string root, int maxDepth, int maxEntries, long maxTimeMs, CancellationToken ct,
        out bool truncated, out int skippedLinks, Stopwatch? sw = null)
    {
        sw ??= Stopwatch.StartNew();
        truncated = false;
        skippedLinks = 0;
        var list = new List<FileEntry>();
        var stack = new Stack<(string Dir, string Rel, int Depth)>();
        stack.Push((root, "", 1));
        var seen = 0;
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (sw.ElapsedMilliseconds > maxTimeMs) { truncated = true; break; }
            var (dir, rel, depth) = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos(); }
            catch { continue; }
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (++seen > maxEntries || sw.ElapsedMilliseconds > maxTimeMs) { truncated = true; return list; }
                var childRel = rel.Length == 0 ? entry.Name : rel + "/" + entry.Name;
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    skippedLinks++;
                    continue;
                }
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    if (depth < maxDepth) stack.Push((entry.FullName, childRel, depth + 1));
                    else truncated = true;
                }
                else
                {
                    long size = 0;
                    try { size = ((FileInfo)entry).Length; } catch { /* ignore */ }
                    list.Add(new FileEntry
                    {
                        RelativePath = childRel,
                        FullPath = entry.FullName,
                        Size = size,
                        ModifiedAt = entry.LastWriteTime
                    });
                }
            }
        }
        return list;
    }
}

internal sealed class FileEntry
{
    public string RelativePath { get; init; } = "";
    public string FullPath { get; init; } = "";
    public long Size { get; init; }
    public DateTime ModifiedAt { get; init; }
}

/// <summary>Запис кошика NOMAD (ADVANCED-01F §16 ТЗ).</summary>
public sealed class TrashRecord
{
    public string Id { get; init; } = "";
    public string OriginalPath { get; init; } = "";
    public string OriginalRoot { get; init; } = "";
    public string StoredPath { get; init; } = "";
    public string ItemType { get; init; } = "file";
    public long SizeBytes { get; init; }
    public long ItemCount { get; init; }
    public string State { get; init; } = "TRASHED";
    public string OperationId { get; init; } = "";
    public string TrashedAt { get; init; } = "";
    public string? RestoredAt { get; init; }
}

/// <summary>Сховище метаданих кошика NOMAD у SQLite (таблиця tool_trash, міграція v9).</summary>
public static class ToolTrashStore
{
    private const string SelectSql =
        "SELECT id, original_path, original_root, stored_path, item_type, size_bytes, item_count, state, operation_id, trashed_at, restored_at FROM tool_trash";

    public static void Insert(ToolExecutionContext context, TrashRecord r)
    {
        using var cn = context.Database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText =
            "INSERT INTO tool_trash (id, original_path, original_root, stored_path, item_type, size_bytes, item_count, state, operation_id, trashed_at, restored_at, note) " +
            "VALUES ($id, $orig, $root, $stored, $type, $size, $count, $state, $op, $trashed, NULL, '');";
        cmd.Parameters.AddWithValue("$id", r.Id);
        cmd.Parameters.AddWithValue("$orig", r.OriginalPath);
        cmd.Parameters.AddWithValue("$root", r.OriginalRoot);
        cmd.Parameters.AddWithValue("$stored", r.StoredPath);
        cmd.Parameters.AddWithValue("$type", r.ItemType);
        cmd.Parameters.AddWithValue("$size", r.SizeBytes);
        cmd.Parameters.AddWithValue("$count", r.ItemCount);
        cmd.Parameters.AddWithValue("$state", r.State);
        cmd.Parameters.AddWithValue("$op", r.OperationId);
        cmd.Parameters.AddWithValue("$trashed", r.TrashedAt);
        cmd.ExecuteNonQuery();
    }

    public static bool MarkRestored(ToolExecutionContext context, string id, string restoredAt)
    {
        using var cn = context.Database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "UPDATE tool_trash SET state = 'RESTORED', restored_at = $at WHERE id = $id AND state = 'TRASHED';";
        cmd.Parameters.AddWithValue("$at", restoredAt);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public static void DeleteRecord(ToolExecutionContext context, string id)
    {
        using var cn = context.Database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "DELETE FROM tool_trash WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public static TrashRecord? FindById(ToolExecutionContext context, string? idOrPrefix)
    {
        var id = (idOrPrefix ?? "").Trim();
        if (id.Length == 0) return null;
        using var cn = context.Database.OpenConnection();
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = SelectSql + " WHERE id = $id LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            if (reader.Read()) return Read(reader);
        }
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = SelectSql + " WHERE id LIKE $prefix ORDER BY trashed_at DESC LIMIT 2;";
            cmd.Parameters.AddWithValue("$prefix", id + "%");
            var matches = new List<TrashRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) matches.Add(Read(reader));
            return matches.Count == 1 ? matches[0] : null;
        }
    }

    public static TrashRecord? FindLatestByOriginal(ToolExecutionContext context, string originalPath)
    {
        using var cn = context.Database.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = SelectSql + " WHERE original_path = $orig AND state = 'TRASHED' ORDER BY trashed_at DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$orig", originalPath);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public static IReadOnlyList<TrashRecord> List(ToolExecutionContext context, string? state, int limit)
    {
        using var cn = context.Database.OpenConnection();
        using var cmd = cn.CreateCommand();
        var hasState = !string.IsNullOrWhiteSpace(state);
        cmd.CommandText = SelectSql + (hasState ? " WHERE state = $state" : "") + " ORDER BY trashed_at DESC, id DESC LIMIT $limit;";
        if (hasState) cmd.Parameters.AddWithValue("$state", state!.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        var list = new List<TrashRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(Read(reader));
        return list;
    }

    private static TrashRecord Read(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        OriginalPath = r.GetString(1),
        OriginalRoot = r.GetString(2),
        StoredPath = r.GetString(3),
        ItemType = r.GetString(4),
        SizeBytes = r.GetInt64(5),
        ItemCount = r.GetInt64(6),
        State = r.GetString(7),
        OperationId = r.GetString(8),
        TrashedAt = r.GetString(9),
        RestoredAt = r.IsDBNull(10) ? null : r.GetString(10)
    };
}
