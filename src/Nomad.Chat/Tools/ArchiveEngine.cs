using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Nomad.Core.Configuration;
using Nomad.Core.Security;

namespace Nomad.Chat.Tools;

// ==================== ADVANCED-01F: Archive Engine (§9–§11, §22 ТЗ) ====================

/// <summary>Формати архівів, які розпізнає Archive Engine.</summary>
public static class ArchiveFormats
{
    public const string Zip = "zip";
    public const string SevenZip = "7z";
    public const string Rar = "rar";
    public const string Tar = "tar";
    public const string Gzip = "gz";
    public const string TarGz = "tar.gz";

    public static readonly string[] All = { Zip, SevenZip, Rar, Tar, Gzip, TarGz };
    public static readonly string[] Writable = { Zip, Tar, TarGz, Gzip };

    public static bool IsKnown(string? format) =>
        !string.IsNullOrWhiteSpace(format) && All.Contains(format.Trim().ToLowerInvariant(), StringComparer.Ordinal);

    /// <summary>Визначення формату за розширенням імені (tar.gz перевіряється раніше за .gz).</summary>
    public static string DetectFromName(string? fileName)
    {
        var lower = (fileName ?? "").ToLowerInvariant();
        if (lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal)) return TarGz;
        if (lower.EndsWith(".zip", StringComparison.Ordinal)) return Zip;
        if (lower.EndsWith(".tar", StringComparison.Ordinal)) return Tar;
        if (lower.EndsWith(".gz", StringComparison.Ordinal)) return Gzip;
        if (lower.EndsWith(".7z", StringComparison.Ordinal)) return SevenZip;
        if (lower.EndsWith(".rar", StringComparison.Ordinal)) return Rar;
        return "";
    }

    /// <summary>Розпізнавання формату за сигнатурою вмісту (для файлів без відомого розширення).</summary>
    public static string DetectFromMagic(string fullPath)
    {
        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 512, FileOptions.SequentialScan);
            var head = new byte[512];
            var read = fs.Read(head, 0, head.Length);
            if (read >= 4 && head[0] == 0x50 && head[1] == 0x4B && (head[2] == 0x03 || head[2] == 0x05 || head[2] == 0x07)) return Zip;
            if (read >= 2 && head[0] == 0x1F && head[1] == 0x8B) return Gzip;
            if (read >= 6 && head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C) return SevenZip;
            if (read >= 4 && head[0] == (byte)'R' && head[1] == (byte)'a' && head[2] == (byte)'r' && head[3] == (byte)'!') return Rar;
            if (read >= 262 && head[257] == (byte)'u' && head[258] == (byte)'s' && head[259] == (byte)'t' && head[260] == (byte)'a' && head[261] == (byte)'r') return Tar;
            return "";
        }
        catch
        {
            return "";
        }
    }

    public static string ExtensionFor(string format) => format switch
    {
        Zip => ".zip",
        Tar => ".tar",
        TarGz => ".tar.gz",
        Gzip => ".gz",
        SevenZip => ".7z",
        Rar => ".rar",
        _ => ""
    };
}

/// <summary>Опис можливостей провайдера формату архіву (ніколи не заявляє непідтримувані операції).</summary>
public sealed class ArchiveProviderInfo
{
    public string Format { get; init; } = "";
    public string ProviderId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public bool Available { get; init; }
    public string Status { get; init; } = "AVAILABLE";
    public bool List { get; init; }
    public bool Test { get; init; }
    public bool Extract { get; init; }
    public bool ExtractSelected { get; init; }
    public bool Create { get; init; }
    public bool Add { get; init; }
    public bool Update { get; init; }
    public bool Password { get; init; }
    public string Note { get; init; } = "";
}

/// <summary>Каталог провайдерів форматів: ZIP/TAR/GZIP/TAR.GZ — вбудований .NET-рушій; 7z/RAR — лише провайдерна архітектура.</summary>
public static class ArchiveProviderCatalog
{
    public static readonly IReadOnlyList<ArchiveProviderInfo> All = new[]
    {
        new ArchiveProviderInfo
        {
            Format = ArchiveFormats.Zip, ProviderId = "nomad.zip", DisplayName = "ZIP (вбудований System.IO.Compression)", Available = true,
            List = true, Test = true, Extract = true, ExtractSelected = true, Create = true, Add = false, Update = false, Password = false,
            Note = "ZIP повністю підтримується вбудованим рушієм .NET (створення, перегляд, перевірка, розпакування, вибіркове розпакування). Додавання/оновлення та парольні ZIP не підтримуються; зашифровані архіви відхиляються з ARCHIVE_ENCRYPTED."
        },
        new ArchiveProviderInfo
        {
            Format = ArchiveFormats.Tar, ProviderId = "nomad.tar", DisplayName = "TAR (вбудований System.Formats.Tar)", Available = true,
            List = true, Test = true, Extract = true, ExtractSelected = true, Create = true, Add = false, Update = false, Password = false,
            Note = "TAR підтримується вбудованим рушієм .NET без стиснення."
        },
        new ArchiveProviderInfo
        {
            Format = ArchiveFormats.TarGz, ProviderId = "nomad.targz", DisplayName = "TAR.GZ (TAR + GZIP, вбудований .NET)", Available = true,
            List = true, Test = true, Extract = true, ExtractSelected = true, Create = true, Add = false, Update = false, Password = false,
            Note = "TAR.GZ/TGZ підтримується вбудованим рушієм .NET (TAR у GZIP)."
        },
        new ArchiveProviderInfo
        {
            Format = ArchiveFormats.Gzip, ProviderId = "nomad.gzip", DisplayName = "GZIP (один файл, вбудований .NET)", Available = true,
            List = true, Test = true, Extract = true, ExtractSelected = false, Create = true, Add = false, Update = false, Password = false,
            Note = "GZIP містить один файл; вибіркове розпакування не застосовується."
        },
        new ArchiveProviderInfo
        {
            Format = ArchiveFormats.SevenZip, ProviderId = "provider.7z", DisplayName = "7z (зовнішній провайдер)", Available = false,
            Status = "PROVIDER_UNAVAILABLE", Note = "7z-провайдер не встановлено. NOMAD не завантажує провайдери автоматично і не містить власного 7z-рушія; операції з 7z недоступні (PROVIDER_UNAVAILABLE)."
        },
        new ArchiveProviderInfo
        {
            Format = ArchiveFormats.Rar, ProviderId = "provider.rar", DisplayName = "RAR (зовнішній провайдер)", Available = false,
            Status = "PROVIDER_UNAVAILABLE", Note = "RAR-провайдер не встановлено. NOMAD не завантажує провайдери автоматично і не містить власного RAR-рушія; операції з RAR недоступні (PROVIDER_UNAVAILABLE)."
        }
    };

    public static ArchiveProviderInfo? Get(string? format) =>
        string.IsNullOrWhiteSpace(format) ? null : All.FirstOrDefault(p => string.Equals(p.Format, format.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Ліміти безпеки архіву (з конфігурації toolBroker).</summary>
public sealed record ArchiveLimits(int MaxEntries, long MaxTotalBytes, long MaxEntryBytes, int MaxCompressionRatio, int MaxDepth)
{
    public static ArchiveLimits From(ToolBrokerConfig cfg) =>
        new(cfg.ArchiveMaxEntries, cfg.ArchiveMaxTotalBytes, cfg.ArchiveMaxEntryBytes, cfg.ArchiveMaxCompressionRatio, cfg.ArchiveMaxDepth);
}

/// <summary>Запис архіву (метадані з центрального каталогу/заголовка).</summary>
public sealed class ArchiveEntryInfo
{
    public string Name { get; init; } = "";
    public bool IsDirectory { get; init; }
    public bool IsSymlink { get; init; }
    public bool IsEncrypted { get; init; }
    public long SizeBytes { get; init; }
    public long CompressedBytes { get; init; }
    public DateTime? ModifiedAt { get; init; }
    public uint Crc32 { get; init; }
    public int Method { get; init; }
    public long DataOffset { get; set; }
}

/// <summary>Помилка операції з архівом із точним кодом (§25 ТЗ).</summary>
public sealed class ArchiveException : Exception
{
    public string Code { get; }
    public ArchiveException(string code, string message) : base(message) { Code = code; }
}

/// <summary>Результат сканування архіву (структура, ліміти, безпека).</summary>
public sealed class ArchiveScanResult
{
    public bool Ok { get; init; }
    public string? ErrorCode { get; init; }
    public string? Message { get; init; }
    public string Format { get; init; } = "";
    public string ProviderId { get; init; } = "";
    public string FullPath { get; init; } = "";
    public List<ArchiveEntryInfo> Entries { get; init; } = new();
    public List<string> NestedArchives { get; init; } = new();
    public long TotalUncompressed { get; init; }
    public long TotalCompressed { get; init; }
    public bool Encrypted { get; init; }
    public bool Unsafe { get; init; }

    public static ArchiveScanResult Fail(string code, string message, string format = "", bool encrypted = false, bool unsaf = false) =>
        new() { Ok = false, ErrorCode = code, Message = message, Format = format, Encrypted = encrypted, Unsafe = unsaf };
}

internal static class Crc32
{
    private static readonly uint[] Table = Build();

    private static uint[] Build()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}

/// <summary>Потокове читання обмеженої ділянки файла (стиснені дані запису ZIP).</summary>
internal sealed class BoundedReadStream : Stream
{
    private readonly Stream _inner;
    private long _remaining;

    public BoundedReadStream(Stream inner, long length)
    {
        _inner = inner;
        _remaining = Math.Max(0, length);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_remaining <= 0) return 0;
        var toRead = (int)Math.Min(count, _remaining);
        var read = _inner.Read(buffer, offset, toRead);
        _remaining -= read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_remaining <= 0) return 0;
        var toRead = (int)Math.Min(buffer.Length, _remaining);
        var read = await _inner.ReadAsync(buffer[..toRead], cancellationToken);
        _remaining -= read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Читання центрального каталогу ZIP вручну: точні прапорці шифрування, symlink-атрибути, розміри, CRC.</summary>
internal static class ZipDirectoryReader
{
    private const uint EocdSig = 0x06054b50;
    private const uint Zip64LocatorSig = 0x07064b50;
    private const uint Zip64EocdSig = 0x06064b50;
    private const uint CentralSig = 0x02014b50;

    public static List<ArchiveEntryInfo> ReadEntries(Stream fs, long fileLength)
    {
        if (fileLength < 22) throw new ArchiveException(ToolErrorCodes.ArchiveInvalid, "Файл замалий для ZIP-архіву.");
        var tailLen = (int)Math.Min(fileLength, 65557);
        var tail = new byte[tailLen];
        fs.Seek(fileLength - tailLen, SeekOrigin.Begin);
        ReadExactly(fs, tail);
        var eocdIndex = -1;
        for (var i = tailLen - 22; i >= 0; i--)
        {
            if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
            {
                var commentLen = tail[i + 20] | (tail[i + 21] << 8);
                if (i + 22 + commentLen == tailLen) { eocdIndex = i; break; }
            }
        }
        if (eocdIndex < 0) throw new ArchiveException(ToolErrorCodes.ArchiveInvalid, "Не знайдено кінцевий запис ZIP (EOCD): файл не є ZIP-архівом або пошкоджений.");
        var eocdOffset = fileLength - tailLen + eocdIndex;
        long totalEntries = BitConverter.ToUInt16(tail, eocdIndex + 10);
        long cdSize = BitConverter.ToUInt32(tail, eocdIndex + 12);
        long cdOffset = BitConverter.ToUInt32(tail, eocdIndex + 16);

        if (totalEntries == 0xFFFF || cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF)
        {
            if (eocdOffset >= 20)
            {
                var loc = new byte[20];
                fs.Seek(eocdOffset - 20, SeekOrigin.Begin);
                ReadExactly(fs, loc);
                if (BitConverter.ToUInt32(loc, 0) == Zip64LocatorSig)
                {
                    var zip64Offset = (long)BitConverter.ToUInt64(loc, 8);
                    if (zip64Offset >= 0 && zip64Offset + 56 <= fileLength)
                    {
                        var z = new byte[56];
                        fs.Seek(zip64Offset, SeekOrigin.Begin);
                        ReadExactly(fs, z);
                        if (BitConverter.ToUInt32(z, 0) == Zip64EocdSig)
                        {
                            totalEntries = (long)BitConverter.ToUInt64(z, 32);
                            cdSize = (long)BitConverter.ToUInt64(z, 40);
                            cdOffset = (long)BitConverter.ToUInt64(z, 48);
                        }
                    }
                }
            }
        }

        if (cdOffset < 0 || cdSize < 0 || cdOffset + cdSize > fileLength || cdSize > 512L * 1024 * 1024)
            throw new ArchiveException(ToolErrorCodes.ArchiveInvalid, "Некоректні зміщення центрального каталогу ZIP.");
        if (totalEntries > 5_000_000)
            throw new ArchiveException(ToolErrorCodes.ArchiveLimitExceeded, "Надмірна кількість записів ZIP.");

        var cd = new byte[cdSize];
        fs.Seek(cdOffset, SeekOrigin.Begin);
        ReadExactly(fs, cd);

        var entries = new List<ArchiveEntryInfo>();
        var pos = 0;
        for (long n = 0; n < totalEntries; n++)
        {
            if (pos + 46 > cd.Length) throw new ArchiveException(ToolErrorCodes.ArchiveInvalid, "Центральний каталог ZIP обрізано.");
            if (BitConverter.ToUInt32(cd, pos) != CentralSig)
                throw new ArchiveException(ToolErrorCodes.ArchiveInvalid, "Пошкоджений заголовок центрального каталогу ZIP.");
            var flags = BitConverter.ToUInt16(cd, pos + 8);
            var method = BitConverter.ToUInt16(cd, pos + 10);
            var modTime = BitConverter.ToUInt16(cd, pos + 12);
            var modDate = BitConverter.ToUInt16(cd, pos + 14);
            var crc = BitConverter.ToUInt32(cd, pos + 16);
            long compSize = BitConverter.ToUInt32(cd, pos + 20);
            long uncompSize = BitConverter.ToUInt32(cd, pos + 24);
            var nameLen = BitConverter.ToUInt16(cd, pos + 28);
            var extraLen = BitConverter.ToUInt16(cd, pos + 30);
            var commentLen = BitConverter.ToUInt16(cd, pos + 32);
            var extAttr = BitConverter.ToUInt32(cd, pos + 38);
            long localOffset = BitConverter.ToUInt32(cd, pos + 42);
            var nameStart = pos + 46;
            if (nameStart + nameLen + extraLen + commentLen > cd.Length)
                throw new ArchiveException(ToolErrorCodes.ArchiveInvalid, "Запис центрального каталогу ZIP виходить за межі архіву.");
            var nameBytes = cd.AsSpan(nameStart, nameLen).ToArray();
            var name = (flags & 0x800) != 0 ? Encoding.UTF8.GetString(nameBytes) : DecodeName(nameBytes);
            var extraStart = nameStart + nameLen;
            if (uncompSize == 0xFFFFFFFF || compSize == 0xFFFFFFFF || localOffset == 0xFFFFFFFF)
                ReadZip64Extra(cd, extraStart, extraLen, ref uncompSize, ref compSize, ref localOffset);

            var isDir = name.EndsWith('/') || name.EndsWith('\\') || (extAttr & 0x10) != 0;
            var unixMode = (extAttr >> 16) & 0xFFFF;
            var isSymlink = (unixMode & 0xF000) == 0xA000;
            entries.Add(new ArchiveEntryInfo
            {
                Name = name,
                IsDirectory = isDir && !isSymlink,
                IsSymlink = isSymlink,
                IsEncrypted = (flags & 0x1) != 0,
                SizeBytes = uncompSize,
                CompressedBytes = compSize,
                ModifiedAt = TryDosTime(modDate, modTime),
                Crc32 = crc,
                Method = method,
                DataOffset = -1
            });
            pos = nameStart + nameLen + extraLen + commentLen;
        }
        return entries;
    }

    private static string DecodeName(byte[] bytes)
    {
        try
        {
            var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
            return strict.GetString(bytes);
        }
        catch
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static void ReadZip64Extra(byte[] cd, int start, int length, ref long uncompSize, ref long compSize, ref long localOffset)
    {
        var pos = start;
        var end = Math.Min(cd.Length, start + length);
        while (pos + 4 <= end)
        {
            var id = BitConverter.ToUInt16(cd, pos);
            var size = BitConverter.ToUInt16(cd, pos + 2);
            var data = pos + 4;
            if (data + size > end) break;
            if (id == 0x0001)
            {
                var p = data;
                if (uncompSize == 0xFFFFFFFF && p + 8 <= data + size) { uncompSize = (long)BitConverter.ToUInt64(cd, p); p += 8; }
                if (compSize == 0xFFFFFFFF && p + 8 <= data + size) { compSize = (long)BitConverter.ToUInt64(cd, p); p += 8; }
                if (localOffset == 0xFFFFFFFF && p + 8 <= data + size) { localOffset = (long)BitConverter.ToUInt64(cd, p); }
                return;
            }
            pos = data + size;
        }
    }

    private static DateTime? TryDosTime(int date, int time)
    {
        try
        {
            var year = 1980 + ((date >> 9) & 0x7F);
            var month = (date >> 5) & 0x0F;
            var day = date & 0x1F;
            var hour = (time >> 11) & 0x1F;
            var minute = (time >> 5) & 0x3F;
            var second = (time & 0x1F) * 2;
            if (month < 1 || month > 12 || day < 1 || day > 31) return null;
            return new DateTime(year, month, day, Math.Min(hour, 23), Math.Min(minute, 59), Math.Min(second, 59), DateTimeKind.Local);
        }
        catch
        {
            return null;
        }
    }

    public static void ReadExactly(Stream s, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = s.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0) throw new ArchiveException(ToolErrorCodes.ArchiveCorrupted, "Неочікуваний кінець архіву.");
            offset += read;
        }
    }

    /// <summary>Обчислює зміщення даних запису за локальним заголовком.</summary>
    public static long ReadDataOffset(Stream fs, ArchiveEntryInfo entry)
    {
        if (entry.DataOffset >= 0) return entry.DataOffset;
        throw new InvalidOperationException("DataOffset не обчислено.");
    }
}

/// <summary>Рушій архівів: сканування з перевіркою безпеки, перевірка цілісності, розпакування, створення.</summary>
public static class ArchiveEngine
{
    private static readonly string[] NestedExtensions =
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".cab", ".iso", ".jar"
    };

    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Нормалізує ім'я запису архіву; повертає false з причиною, якщо ім'я небезпечне (Zip Slip, абсолютний шлях, ADS тощо).</summary>
    public static bool TryNormalizeEntryName(string? rawName, out string normalized, out string error)
    {
        normalized = "";
        error = "";
        var name = (rawName ?? "").Replace('\\', '/').Trim();
        while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
        if (name.Length == 0)
        {
            error = "Порожнє ім'я запису архіву.";
            return false;
        }
        if (name.StartsWith('/'))
        {
            error = $"Абсолютний шлях у архіві заборонено: '{rawName}'.";
            return false;
        }
        if (name.Contains('\0'))
        {
            error = "Ім'я запису містить нульовий символ.";
            return false;
        }
        if (name.Length >= 2 && name[1] == ':')
        {
            error = $"Шлях із літерою диска в архіві заборонено: '{rawName}'.";
            return false;
        }
        var segments = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            error = "Некоректне ім'я запису архіву.";
            return false;
        }
        foreach (var segment in segments)
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                error = $"Виходження за межі каталогу призначення (..) у архіві заборонено: '{rawName}'.";
                return false;
            }
            if (segment.Contains(':'))
            {
                error = $"Ім'я запису містить ':' (альтернативний потік NTFS заборонено): '{rawName}'.";
                return false;
            }
            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                error = $"Сегмент імені запису закінчується крапкою або пробілом: '{rawName}'.";
                return false;
            }
            if (segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = $"Ім'я запису містить недопустимі символи: '{rawName}'.";
                return false;
            }
            var stem = Path.GetFileNameWithoutExtension(segment);
            if (ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
            {
                error = $"Зарезервоване ім'я пристрою '{segment}' у архіві заборонено.";
                return false;
            }
        }
        normalized = string.Join('/', segments.Where(s => s != "."));
        return true;
    }

    public static bool IsNestedArchiveName(string normalizedName)
    {
        var lower = normalizedName.ToLowerInvariant();
        if (lower.EndsWith(".tar.gz", StringComparison.Ordinal)) return true;
        return NestedExtensions.Any(ext => lower.EndsWith(ext, StringComparison.Ordinal));
    }

    /// <summary>Перевірка структури архіву до розпакування: шифрування, symlink, шляхи, ліміти, zip-бомби.</summary>
    public static ArchiveScanResult CheckEntries(List<ArchiveEntryInfo> entries, ArchiveLimits limits)
    {
        if (entries.Any(e => e.IsEncrypted))
            return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveEncrypted,
                "Архів зашифровано (парольний захист). Безпечний ввід пароля не підтримується; операцію відхилено (ARCHIVE_ENCRYPTED).", encrypted: true);
        if (entries.Count > limits.MaxEntries)
            return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveLimitExceeded,
                $"Перевищено ліміт кількості записів архіву: {entries.Count} > {limits.MaxEntries}.");
        long total = 0;
        var nested = new List<string>();
        foreach (var e in entries)
        {
            if (e.IsSymlink)
                return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveUnsafe,
                    $"Архів містить symlink/hardlink-запис '{e.Name}' — небезпечні посилання заборонено (ARCHIVE_UNSAFE).", unsaf: true);
            if (!TryNormalizeEntryName(e.Name, out var normalized, out var error))
                return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveUnsafe, $"Небезпечний запис архіву: {error}", unsaf: true);
            var depth = normalized.Count(c => c == '/');
            if (depth > limits.MaxDepth)
                return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveLimitExceeded,
                    $"Перевищено ліміт глибини шляху запису '{e.Name}': {depth} > {limits.MaxDepth}.");
            if (e.SizeBytes < 0)
                return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveInvalid, $"Некоректний розмір запису '{e.Name}'.");
            if (e.SizeBytes > limits.MaxEntryBytes)
                return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveLimitExceeded,
                    $"Запис '{e.Name}' перевищує ліміт розміру: {e.SizeBytes} > {limits.MaxEntryBytes} байт.");
            if (e.SizeBytes > 1024 * 1024)
            {
                if (e.CompressedBytes <= 0)
                    return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveLimitExceeded,
                        $"Підозрілий запис '{e.Name}': великий розмір без стиснених даних (можлива zip-бомба).");
                if (e.SizeBytes / Math.Max(1, e.CompressedBytes) > limits.MaxCompressionRatio)
                    return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveLimitExceeded,
                        $"Перевищено коефіцієнт стиснення запису '{e.Name}' ({e.SizeBytes / Math.Max(1, e.CompressedBytes)}:1 > {limits.MaxCompressionRatio}:1) — можлива zip-бомба.");
            }
            total += e.SizeBytes;
            if (total > limits.MaxTotalBytes)
                return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveLimitExceeded,
                    $"Перевищено ліміт сумарного розпакованого розміру архіву: понад {limits.MaxTotalBytes} байт.");
            if (!e.IsDirectory && IsNestedArchiveName(normalized)) nested.Add(normalized);
        }
        return new ArchiveScanResult { Ok = true, Entries = entries, NestedArchives = nested, TotalUncompressed = total };
    }

    public static string DetectFormat(string fullPath)
    {
        var byName = ArchiveFormats.DetectFromName(fullPath);
        if (byName.Length > 0) return byName;
        return ArchiveFormats.DetectFromMagic(fullPath);
    }

    /// <summary>Повне сканування архіву: формат, провайдер, записи, ліміти, безпека.</summary>
    public static ArchiveScanResult Scan(ToolExecutionContext context, string fullPath)
    {
        var limits = ArchiveLimits.From(context.Settings);
        var format = DetectFormat(fullPath);
        if (format.Length == 0)
            return ArchiveScanResult.Fail(ToolErrorCodes.UnsupportedFormat,
                $"Формат архіву не підтримується або не розпізнано: {Path.GetFileName(fullPath)}. Підтримуються: ZIP, TAR, GZIP, TAR.GZ; 7z/RAR — лише за наявності провайдера.");
        var provider = ArchiveProviderCatalog.Get(format);
        if (provider is null || !provider.Available)
            return ArchiveScanResult.Fail(ToolErrorCodes.ProviderUnavailable,
                provider?.Note ?? $"Провайдер для формату '{format}' недоступний (PROVIDER_UNAVAILABLE).", format);

        List<ArchiveEntryInfo> entries;
        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
            entries = format switch
            {
                ArchiveFormats.Zip => ReadZipEntries(fs, fullPath),
                ArchiveFormats.Tar => ReadTarEntries(fs, gzip: false),
                ArchiveFormats.TarGz => ReadTarEntries(fs, gzip: true),
                ArchiveFormats.Gzip => ReadGzipEntries(fs, fullPath),
                _ => throw new ArchiveException(ToolErrorCodes.UnsupportedFormat, $"Формат '{format}' не підтримується.")
            };
        }
        catch (ArchiveException ex)
        {
            return ArchiveScanResult.Fail(ex.Code, ex.Message, format);
        }
        catch (InvalidDataException ex)
        {
            return ArchiveScanResult.Fail(ToolErrorCodes.ArchiveCorrupted, $"Архів пошкоджено або не є коректним {format.ToUpperInvariant()}: {ex.Message}", format);
        }
        catch (IOException ex)
        {
            return ArchiveScanResult.Fail(ToolErrorCodes.ExecutionFailed, $"Не вдалося прочитати архів: {ex.Message}", format);
        }

        var check = CheckEntries(entries, limits);
        if (!check.Ok)
            return new ArchiveScanResult
            {
                Ok = false, ErrorCode = check.ErrorCode, Message = check.Message, Format = format, FullPath = fullPath,
                Encrypted = check.Encrypted, Unsafe = check.Unsafe
            };
        return new ArchiveScanResult
        {
            Ok = true, Format = format, ProviderId = provider.ProviderId, FullPath = fullPath, Entries = entries,
            NestedArchives = check.NestedArchives, TotalUncompressed = check.TotalUncompressed,
            TotalCompressed = entries.Sum(e => e.CompressedBytes)
        };
    }

    private static List<ArchiveEntryInfo> ReadZipEntries(FileStream fs, string fullPath)
    {
        // DataOffset обчислюється безпосередньо перед розпакуванням/перевіркою (ZipLocalOffsets).
        return ZipDirectoryReader.ReadEntries(fs, fs.Length);
    }

    private static List<ArchiveEntryInfo> ReadTarEntries(FileStream fs, bool gzip)
    {
        using Stream src = gzip ? new GZipStream(fs, CompressionMode.Decompress, leaveOpen: true) : fs;
        using var reader = new TarReader(src, leaveOpen: true);
        var entries = new List<ArchiveEntryInfo>();
        while (true)
        {
            var entry = reader.GetNextEntry(copyData: false);
            if (entry is null) break;
            var isLink = entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink;
            var isDir = entry.EntryType == TarEntryType.Directory;
            var size = isDir || isLink ? 0 : Math.Max(0, entry.Length);
            entries.Add(new ArchiveEntryInfo
            {
                Name = entry.Name,
                IsDirectory = isDir,
                IsSymlink = isLink,
                IsEncrypted = false,
                SizeBytes = size,
                CompressedBytes = size,
                ModifiedAt = entry.ModificationTime == default ? null : entry.ModificationTime.LocalDateTime,
                Crc32 = 0,
                Method = 0
            });
            if (entries.Count > 1_000_000)
                throw new ArchiveException(ToolErrorCodes.ArchiveLimitExceeded, "Надмірна кількість записів TAR.");
        }
        return entries;
    }

    private static List<ArchiveEntryInfo> ReadGzipEntries(FileStream fs, string fullPath)
    {
        long size = 0;
        if (fs.Length >= 4)
        {
            var tail = new byte[4];
            fs.Seek(fs.Length - 4, SeekOrigin.Begin);
            ZipDirectoryReader.ReadExactly(fs, tail);
            size = BitConverter.ToUInt32(tail, 0);
        }
        var name = Path.GetFileName(fullPath);
        if (name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        if (name.Length == 0) name = "content";
        return new List<ArchiveEntryInfo>
        {
            new()
            {
                Name = name,
                IsDirectory = false,
                SizeBytes = size,
                CompressedBytes = Math.Max(0, fs.Length - 18),
                ModifiedAt = File.GetLastWriteTime(fullPath),
                Crc32 = 0,
                Method = 8
            }
        };
    }

    // ==================== перевірка цілісності ====================

    public static async Task<(long EntriesTested, long TotalBytes)> TestAsync(ToolExecutionContext context, string fullPath, ArchiveScanResult scan, CancellationToken ct)
    {
        var limits = ArchiveLimits.From(context.Settings);
        long tested = 0, totalBytes = 0;
        try
        {
            if (scan.Format == ArchiveFormats.Zip)
            {
                await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                ResolveZipOffsets(fs, scan.Entries);
                foreach (var entry in scan.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.IsDirectory) continue;
                    var bytes = await ReadZipEntryAsync(fs, entry, Stream.Null, limits, ct);
                    tested++;
                    totalBytes += bytes;
                }
            }
            else if (scan.Format is ArchiveFormats.Tar or ArchiveFormats.TarGz)
            {
                await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using Stream src = scan.Format == ArchiveFormats.TarGz ? new GZipStream(fs, CompressionMode.Decompress, leaveOpen: true) : fs;
                using var reader = new TarReader(src, leaveOpen: true);
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = reader.GetNextEntry(copyData: false);
                    if (entry is null) break;
                    if (entry.EntryType == TarEntryType.Directory) { tested++; continue; }
                    if (entry.DataStream is null) { tested++; continue; }
                    var bytes = await CopyLimitedAsync(entry.DataStream, Stream.Null, limits.MaxEntryBytes, null, ct);
                    totalBytes += bytes;
                    if (totalBytes > limits.MaxTotalBytes)
                        throw new ArchiveException(ToolErrorCodes.ArchiveLimitExceeded, $"Перевищено ліміт сумарного розпакованого розміру архіву ({limits.MaxTotalBytes} байт).");
                    tested++;
                }
            }
            else if (scan.Format == ArchiveFormats.Gzip)
            {
                await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var gz = new GZipStream(fs, CompressionMode.Decompress);
                var bytes = await CopyLimitedAsync(gz, Stream.Null, Math.Min(limits.MaxEntryBytes, limits.MaxTotalBytes), null, ct);
                tested = 1;
                totalBytes = bytes;
            }
        }
        catch (InvalidDataException ex)
        {
            throw new ArchiveException(ToolErrorCodes.ArchiveCorrupted, $"Архів пошкоджено: {ex.Message}");
        }
        return (tested, totalBytes);
    }

    // ==================== розпакування ====================

    private static async Task<long> ReadZipEntryAsync(FileStream fs, ArchiveEntryInfo entry, Stream output, ArchiveLimits limits, CancellationToken ct)
    {
        if (entry.SizeBytes > limits.MaxEntryBytes)
            throw new ArchiveException(ToolErrorCodes.ArchiveLimitExceeded, $"Запис '{entry.Name}' перевищує ліміт розміру.");
        fs.Seek(entry.DataOffset, SeekOrigin.Begin);
        var header = new byte[30];
        ZipDirectoryReader.ReadExactly(fs, header);
        if (header[0] != 0x50 || header[1] != 0x4B || header[2] != 0x03 || header[3] != 0x04)
            throw new ArchiveException(ToolErrorCodes.ArchiveCorrupted, $"Пошкоджений локальний заголовок запису '{entry.Name}'.");
        var nameLen = BitConverter.ToUInt16(header, 26);
        var extraLen = BitConverter.ToUInt16(header, 28);
        var dataOffset = entry.DataOffset + 30 + nameLen + extraLen;
        if (dataOffset + entry.CompressedBytes > fs.Length)
            throw new ArchiveException(ToolErrorCodes.ArchiveCorrupted, $"Дані запису '{entry.Name}' виходять за межі архіву.");
        fs.Seek(dataOffset, SeekOrigin.Begin);
        using var bounded = new BoundedReadStream(fs, entry.CompressedBytes);
        Stream data;
        if (entry.Method == 0) data = bounded;
        else if (entry.Method == 8) data = new DeflateStream(bounded, CompressionMode.Decompress, leaveOpen: true);
        else throw new ArchiveException(ToolErrorCodes.UnsupportedFormat, $"Метод стиснення ZIP {entry.Method} запису '{entry.Name}' не підтримується.");
        await using (data)
        {
            var bytes = await CopyLimitedAsync(data, output, Math.Min(limits.MaxEntryBytes, limits.MaxTotalBytes), entry.Crc32, ct);
            if (bytes != entry.SizeBytes && entry.Method == 8)
                throw new ArchiveException(ToolErrorCodes.ArchiveCorrupted, $"Розмір розпакованого запису '{entry.Name}' не збігається із заявленим.");
            return bytes;
        }
    }

    /// <summary>Обчислює DataOffset для всіх записів ZIP (локальні заголовки) перед розпакуванням.</summary>
    private static void ResolveZipOffsets(FileStream fs, List<ArchiveEntryInfo> entries)
    {
        // ZipDirectoryReader не повертає DataOffset; повторно читаємо центральний каталог із локальними зміщеннями.
        var offsets = ZipLocalOffsets.Read(fs, fs.Length);
        for (var i = 0; i < entries.Count && i < offsets.Count; i++)
            entries[i].DataOffset = offsets[i];
    }

    public static async Task<ArchiveExtractResult> ExtractAsync(ToolExecutionContext context, string fullPath, ArchiveScanResult scan,
        string destinationFull, IReadOnlyList<ArchiveEntryInfo> selected, bool overwrite, CancellationToken ct)
    {
        var limits = ArchiveLimits.From(context.Settings);
        var result = new ArchiveExtractResult();
        var destRoot = PathGuard.NormalizeDirectory(destinationFull);
        Directory.CreateDirectory(destRoot);
        var selectedSet = new HashSet<string>(selected.Select(e => e.Name), StringComparer.Ordinal);
        result.TotalWritten = 0;

        try
        {
            if (scan.Format == ArchiveFormats.Zip)
            {
                await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                ResolveZipOffsets(fs, scan.Entries);
                foreach (var entry in scan.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!selectedSet.Contains(entry.Name)) continue;
                    await ExtractOneAsync(entry.Name, entry.IsDirectory, entry.SizeBytes, destRoot, overwrite, result, ct,
                        async (tempPath, token) =>
                        {
                            await using var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                            var written = await ReadZipEntryAsync(fs, entry, output, limits, token);
                            await output.FlushAsync(token);
                            return written;
                        }, limits);
                }
            }
            else if (scan.Format is ArchiveFormats.Tar or ArchiveFormats.TarGz)
            {
                await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using Stream src = scan.Format == ArchiveFormats.TarGz ? new GZipStream(fs, CompressionMode.Decompress, leaveOpen: true) : fs;
                using var reader = new TarReader(src, leaveOpen: true);
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = reader.GetNextEntry(copyData: false);
                    if (entry is null) break;
                    if (!selectedSet.Contains(entry.Name)) continue;
                    if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                        throw new ArchiveException(ToolErrorCodes.ArchiveUnsafe, $"Архів містить symlink-запис '{entry.Name}'.");
                    var isDir = entry.EntryType == TarEntryType.Directory;
                    var size = isDir ? 0 : Math.Max(0, entry.Length);
                    await ExtractOneAsync(entry.Name, isDir, size, destRoot, overwrite, result, ct,
                        async (tempPath, token) =>
                        {
                            await using var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                            var written = entry.DataStream is null ? 0 : await CopyLimitedAsync(entry.DataStream, output, Math.Min(limits.MaxEntryBytes, limits.MaxTotalBytes), null, token);
                            await output.FlushAsync(token);
                            return written;
                        }, limits);
                }
            }
            else if (scan.Format == ArchiveFormats.Gzip)
            {
                await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var entry = scan.Entries[0];
                await ExtractOneAsync(entry.Name, false, entry.SizeBytes, destRoot, overwrite, result, ct,
                    async (tempPath, token) =>
                    {
                        await using var gz = new GZipStream(fs, CompressionMode.Decompress);
                        await using var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                        var written = await CopyLimitedAsync(gz, output, Math.Min(limits.MaxEntryBytes, limits.MaxTotalBytes), null, token);
                        await output.FlushAsync(token);
                        return written;
                    }, limits);
            }
        }
        catch (InvalidDataException ex)
        {
            result.PartialChanges = result.CreatedFiles > 0;
            throw new ArchiveException(ToolErrorCodes.ArchiveCorrupted, $"Архів пошкоджено під час розпакування: {ex.Message}");
        }
        return result;
    }

    private static async Task ExtractOneAsync(string rawName, bool isDirectory, long declaredSize, string destRoot, bool overwrite,
        ArchiveExtractResult result, CancellationToken ct, Func<string, CancellationToken, Task<long>> writeTemp, ArchiveLimits limits)
    {
        if (!TryNormalizeEntryName(rawName, out var normalized, out var error))
            throw new ArchiveException(ToolErrorCodes.ArchiveUnsafe, $"Небезпечний запис архіву: {error}");
        var target = Path.GetFullPath(Path.Combine(destRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!PathGuard.IsWithin(target, destRoot))
            throw new ArchiveException(ToolErrorCodes.ArchiveUnsafe, $"Запис '{rawName}' виходить за межі каталогу призначення (Zip Slip).");
        if (PathGuard.HasReparsePointInPath(target, includeMissingTail: true))
            throw new ArchiveException(ToolErrorCodes.ArchiveUnsafe, $"Шлях призначення для '{rawName}' проходить через symlink/junction.");

        if (isDirectory)
        {
            if (File.Exists(target))
                throw new ArchiveException(ToolErrorCodes.ConflictDetected, $"Конфлікт: '{normalized}' є файлом, а в архіві це папка.");
            if (!Directory.Exists(target))
            {
                Directory.CreateDirectory(target);
                result.CreatedDirectories++;
            }
            result.ProcessedEntries++;
            return;
        }

        var parent = Path.GetDirectoryName(target) ?? destRoot;
        if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
        if (Directory.Exists(target))
            throw new ArchiveException(ToolErrorCodes.ConflictDetected, $"Конфлікт: '{normalized}' є папкою в каталозі призначення.");
        var existed = File.Exists(target);
        if (existed && !overwrite)
            throw new ArchiveException(ToolErrorCodes.ConflictDetected, $"Файл уже існує: '{normalized}' (overwrite=false).");
        var tempPath = Path.Combine(parent, $".nomad-extract-{Guid.NewGuid():N}.tmp");
        try
        {
            var written = await writeTemp(tempPath, ct);
            ct.ThrowIfCancellationRequested();
            result.TotalWritten += written;
            if (result.TotalWritten > limits.MaxTotalBytes)
                throw new ArchiveException(ToolErrorCodes.ArchiveLimitExceeded, $"Перевищено ліміт сумарного розпакованого розміру архіву ({limits.MaxTotalBytes} байт).");
            File.Move(tempPath, target, overwrite: existed && overwrite);
            result.CreatedFiles++;
            result.TotalBytes += written;
            if (existed) result.Overwritten++;
            result.ProcessedEntries++;
        }
        catch
        {
            FsOps.TryDeleteFile(tempPath);
            throw;
        }
    }

    // ==================== створення ====================

    public static async Task<ArchiveCreateResult> CreateAsync(ToolExecutionContext context, string sourceFull, string destinationTemp,
        string format, string compression, CancellationToken ct)
    {
        var result = new ArchiveCreateResult();
        var isDir = Directory.Exists(sourceFull);
        var files = new List<(string EntryName, string FullPath)>();
        var dirs = new List<string>();
        if (isDir)
        {
            var rootName = Path.GetFileName(sourceFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var stack = new Stack<(string Dir, string Rel)>();
            stack.Push((sourceFull, ""));
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (dir, rel) = stack.Pop();
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) { result.SkippedLinks++; continue; }
                    var childRel = rel.Length == 0 ? entry.Name : rel + "/" + entry.Name;
                    if ((entry.Attributes & FileAttributes.Directory) != 0)
                    {
                        dirs.Add(rootName + "/" + childRel);
                        stack.Push((entry.FullName, childRel));
                    }
                    else
                    {
                        files.Add((rootName + "/" + childRel, entry.FullName));
                    }
                }
            }
        }
        else
        {
            files.Add((Path.GetFileName(sourceFull), sourceFull));
        }

        var level = compression switch
        {
            "fastest" => CompressionLevel.Fastest,
            "none" => CompressionLevel.NoCompression,
            _ => CompressionLevel.Optimal
        };

        if (format == ArchiveFormats.Zip)
        {
            await using var outFs = new FileStream(destinationTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            using var zip = new ZipArchive(outFs, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var d in dirs)
            {
                ct.ThrowIfCancellationRequested();
                zip.CreateEntry(d.TrimEnd('/') + "/", CompressionLevel.NoCompression);
                result.Directories++;
            }
            foreach (var (entryName, full) in files)
            {
                ct.ThrowIfCancellationRequested();
                var info = new FileInfo(full);
                var entry = zip.CreateEntry(entryName, level);
                entry.LastWriteTime = info.LastWriteTime;
                await using var output = entry.Open();
                await using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var bytes = await CopyCountAsync(input, output, ct);
                result.Files++;
                result.TotalBytes += bytes;
            }
            await outFs.FlushAsync(ct);
        }
        else if (format is ArchiveFormats.Tar or ArchiveFormats.TarGz)
        {
            await using var outFs = new FileStream(destinationTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            // GZIP-обгортку закриваємо окремо (leaveOpen: true); для чистого TAR потік outFs не можна
            // закривати до FlushAsync — інакше ObjectDisposedException (виправлено в ADVANCED-01F).
            var gzip = format == ArchiveFormats.TarGz ? new GZipStream(outFs, level, leaveOpen: true) : null;
            try
            {
                var target = (Stream?)gzip ?? outFs;
                using (var writer = new TarWriter(target, TarEntryFormat.Pax, leaveOpen: true))
                {
                    foreach (var d in dirs)
                    {
                        ct.ThrowIfCancellationRequested();
                        writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, d.TrimEnd('/') + "/"));
                        result.Directories++;
                    }
                    foreach (var (entryName, full) in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        var info = new FileInfo(full);
                        await using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        var tarEntry = new PaxTarEntry(TarEntryType.RegularFile, entryName)
                        {
                            DataStream = input,
                            ModificationTime = new DateTimeOffset(info.LastWriteTime)
                        };
                        writer.WriteEntry(tarEntry);
                        result.Files++;
                        result.TotalBytes += info.Length;
                    }
                }
                if (gzip is not null) await gzip.FlushAsync(ct);
            }
            finally
            {
                if (gzip is not null) await gzip.DisposeAsync();
            }
            await outFs.FlushAsync(ct);
        }
        else if (format == ArchiveFormats.Gzip)
        {
            if (isDir) throw new ArchiveException(ToolErrorCodes.InvalidArgument, "GZIP підтримує стиснення лише одного файла, не папки.");
            await using var outFs = new FileStream(destinationTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            await using (var gz = new GZipStream(outFs, level, leaveOpen: true))
            {
                await using var input = new FileStream(sourceFull, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var bytes = await CopyCountAsync(input, gz, ct);
                result.Files++;
                result.TotalBytes += bytes;
            }
            await outFs.FlushAsync(ct);
        }
        else
        {
            throw new ArchiveException(ToolErrorCodes.UnsupportedFormat, $"Формат '{format}' не підтримується для створення.");
        }
        return result;
    }

    private static async Task<long> CopyCountAsync(Stream source, Stream dest, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            await dest.WriteAsync(buffer.AsMemory(0, read), ct);
            total += read;
        }
        return total;
    }

    public static async Task<long> CopyLimitedAsync(Stream source, Stream dest, long maxBytes, uint? expectedCrc, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        uint crc = 0xFFFFFFFF;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            total += read;
            if (total > maxBytes)
                throw new ArchiveException(ToolErrorCodes.ArchiveLimitExceeded, $"Перевищено ліміт розпакованого розміру ({maxBytes} байт).");
            if (expectedCrc is not null) crc = Crc32.Update(crc, buffer.AsSpan(0, read));
            await dest.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        if (expectedCrc is not null)
        {
            var actual = crc ^ 0xFFFFFFFF;
            if (actual != expectedCrc.Value)
                throw new ArchiveException(ToolErrorCodes.ArchiveCorrupted, "Контрольна сума CRC32 запису не збігається — архів пошкоджено.");
        }
        return total;
    }
}

public sealed class ArchiveExtractResult
{
    public int ProcessedEntries;
    public int CreatedFiles;
    public int CreatedDirectories;
    public long TotalBytes;
    public long TotalWritten;
    public int Overwritten;
    public int Skipped;
    public bool PartialChanges;
    public List<string> Warnings { get; } = new();
    public List<string> Errors { get; } = new();
}

public sealed class ArchiveCreateResult
{
    public int Files;
    public int Directories;
    public long TotalBytes;
    public int SkippedLinks;
}

/// <summary>Читання локальних зміщень записів ZIP (для розпакування).</summary>
internal static class ZipLocalOffsets
{
    public static List<long> Read(Stream fs, long fileLength)
    {
        // Використовуємо той самий розбір центрального каталогу, але з локальними зміщеннями.
        var offsets = new List<long>();
        var tailLen = (int)Math.Min(fileLength, 65557);
        var tail = new byte[tailLen];
        fs.Seek(fileLength - tailLen, SeekOrigin.Begin);
        ZipDirectoryReader.ReadExactly(fs, tail);
        var eocdIndex = -1;
        for (var i = tailLen - 22; i >= 0; i--)
        {
            if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
            {
                var commentLen = tail[i + 20] | (tail[i + 21] << 8);
                if (i + 22 + commentLen == tailLen) { eocdIndex = i; break; }
            }
        }
        if (eocdIndex < 0) throw new ArchiveException(ToolErrorCodes.ArchiveInvalid, "Не знайдено кінцевий запис ZIP (EOCD).");
        var eocdOffset = fileLength - tailLen + eocdIndex;
        long totalEntries = BitConverter.ToUInt16(tail, eocdIndex + 10);
        long cdSize = BitConverter.ToUInt32(tail, eocdIndex + 12);
        long cdOffset = BitConverter.ToUInt32(tail, eocdIndex + 16);
        if (totalEntries == 0xFFFF || cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF)
        {
            if (eocdOffset >= 20)
            {
                var loc = new byte[20];
                fs.Seek(eocdOffset - 20, SeekOrigin.Begin);
                ZipDirectoryReader.ReadExactly(fs, loc);
                if (BitConverter.ToUInt32(loc, 0) == 0x07064b50)
                {
                    var zip64Offset = (long)BitConverter.ToUInt64(loc, 8);
                    if (zip64Offset >= 0 && zip64Offset + 56 <= fileLength)
                    {
                        var z = new byte[56];
                        fs.Seek(zip64Offset, SeekOrigin.Begin);
                        ZipDirectoryReader.ReadExactly(fs, z);
                        if (BitConverter.ToUInt32(z, 0) == 0x06064b50)
                        {
                            totalEntries = (long)BitConverter.ToUInt64(z, 32);
                            cdSize = (long)BitConverter.ToUInt64(z, 40);
                            cdOffset = (long)BitConverter.ToUInt64(z, 48);
                        }
                    }
                }
            }
        }
        if (cdOffset < 0 || cdSize < 0 || cdOffset + cdSize > fileLength)
            throw new ArchiveException(ToolErrorCodes.ArchiveInvalid, "Некоректні зміщення центрального каталогу ZIP.");
        var cd = new byte[cdSize];
        fs.Seek(cdOffset, SeekOrigin.Begin);
        ZipDirectoryReader.ReadExactly(fs, cd);
        var pos = 0;
        for (long n = 0; n < totalEntries; n++)
        {
            if (pos + 46 > cd.Length) throw new ArchiveException(ToolErrorCodes.ArchiveInvalid, "Центральний каталог ZIP обрізано.");
            var nameLen = BitConverter.ToUInt16(cd, pos + 28);
            var extraLen = BitConverter.ToUInt16(cd, pos + 30);
            var commentLen = BitConverter.ToUInt16(cd, pos + 32);
            long localOffset = BitConverter.ToUInt32(cd, pos + 42);
            var extraStart = pos + 46 + nameLen;
            if (localOffset == 0xFFFFFFFF)
            {
                var p = extraStart;
                var end = Math.Min(cd.Length, extraStart + extraLen);
                while (p + 4 <= end)
                {
                    var id = BitConverter.ToUInt16(cd, p);
                    var size = BitConverter.ToUInt16(cd, p + 2);
                    if (p + 4 + size > end) break;
                    if (id == 0x0001)
                    {
                        // Поля ZIP64 extra: uncomp(8), comp(8), offset(8) — лише ті, що мали 0xFFFFFFFF.
                        var q = p + 4;
                        var uncomp = BitConverter.ToUInt32(cd, pos + 24);
                        var comp = BitConverter.ToUInt32(cd, pos + 20);
                        if (uncomp == 0xFFFFFFFF) q += 8;
                        if (comp == 0xFFFFFFFF) q += 8;
                        if (q + 8 <= p + 4 + size) localOffset = (long)BitConverter.ToUInt64(cd, q);
                        break;
                    }
                    p += 4 + size;
                }
            }
            offsets.Add(localOffset);
            pos += 46 + nameLen + extraLen + commentLen;
        }
        return offsets;
    }
}
