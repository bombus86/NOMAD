using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Nomad.Ai;

public sealed class GgufHeaderInfo
{
    public bool IsGguf { get; init; }
    public bool Readable { get; init; } = true;
    public string? Error { get; init; }
    public uint Version { get; init; }
    public ulong TensorCount { get; init; }
    public string? Architecture { get; init; }
    public string? GeneralName { get; init; }
    public string? GeneralVersion { get; init; }
    public string? License { get; init; }
    public string? BaseName { get; init; }
    public string? SizeLabel { get; init; }
    public uint? FileType { get; init; }
    public int? ContextLength { get; init; }
    public int? LayerCount { get; init; }
    public int? EmbeddingLength { get; init; }
}

/// <summary>
/// Читання заголовка GGUF (magic, version, metadata KV). Читаються лише метадані заголовка —
/// ваги й тензори не завантажуються. Невідомі або відсутні поля повертаються як null (UNKNOWN).
/// </summary>
public static class GgufInspector
{
    private const uint GgufMagic = 0x46554747; // "GGUF" little-endian
    private const ulong MaxKvPairs = 4096;
    private const int MaxStringBytes = 4096;
    private const long MaxSkipBytes = 64L * 1024 * 1024;

    private static readonly Dictionary<uint, string> FileTypes = new()
    {
        [0] = "F32", [1] = "F16", [2] = "Q4_0", [3] = "Q4_1", [7] = "Q8_0", [8] = "Q5_0", [9] = "Q5_1",
        [10] = "Q2_K", [11] = "Q3_K_S", [12] = "Q3_K_M", [13] = "Q3_K_L", [14] = "Q4_K_S", [15] = "Q4_K_M",
        [16] = "Q5_K_S", [17] = "Q5_K_M", [18] = "Q6_K", [19] = "IQ2_XXS", [20] = "IQ2_XS", [21] = "Q2_K_S",
        [22] = "IQ3_XS", [23] = "IQ3_XXS", [24] = "IQ1_S", [25] = "IQ4_NL", [26] = "IQ3_S", [27] = "IQ3_M",
        [28] = "IQ2_S", [29] = "IQ2_M", [30] = "IQ4_XS", [31] = "IQ1_M", [32] = "BF16",
        [33] = "Q4_0_4_4", [34] = "Q4_0_4_8", [35] = "Q4_0_8_8", [36] = "TQ1_0", [37] = "TQ2_0", [38] = "MXFP4_MOE"
    };

    private static readonly Regex NameQuant = new(
        @"(?i)(IQ\d+_[A-Z0-9]+|Q\d+_K_[SMLX]+|Q\d+_K|Q\d+_\d+_\d+|Q\d+_\d+|MXFP4|BF16|F16|F32)",
        RegexOptions.Compiled);

    public static string? QuantizationFromName(string fileName)
    {
        var m = NameQuant.Match(fileName ?? "");
        return m.Success ? m.Value.ToUpperInvariant() : null;
    }

    public static string? QuantizationFromFileType(uint fileType) =>
        FileTypes.TryGetValue(fileType, out var name) ? name : null;

    public static GgufHeaderInfo Inspect(string path)
    {
        FileStream? fs = null;
        try
        {
            fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024,
                FileOptions.SequentialScan);
            var fileLength = fs.Length;
            Span<byte> b4 = stackalloc byte[4];
            Span<byte> b8 = stackalloc byte[8];
            if (fileLength < 24 || !TryReadExactly(fs, b4)) return Unreadable("файл занадто малий для заголовка GGUF");
            var magic = BinaryPrimitives.ReadUInt32LittleEndian(b4);
            if (magic != GgufMagic) return new GgufHeaderInfo { IsGguf = false, Error = "magic не відповідає GGUF" };

            if (!TryReadExactly(fs, b4)) return Unreadable("обірваний заголовок GGUF (version)");
            var version = BinaryPrimitives.ReadUInt32LittleEndian(b4);
            if (!TryReadExactly(fs, b8)) return Unreadable("обірваний заголовок GGUF (tensor_count)");
            var tensorCount = BinaryPrimitives.ReadUInt64LittleEndian(b8);
            if (!TryReadExactly(fs, b8)) return Unreadable("обірваний заголовок GGUF (metadata_kv_count)");
            var kvCount = BinaryPrimitives.ReadUInt64LittleEndian(b8);

            if (version is < 1 or > 3)
            {
                return new GgufHeaderInfo
                {
                    IsGguf = true, Version = version, TensorCount = tensorCount,
                    Error = $"непідтримувана версія GGUF v{version}"
                };
            }

            var strings = new Dictionary<string, string>(StringComparer.Ordinal);
            var numbers = new Dictionary<string, ulong>(StringComparer.Ordinal);
            var limit = Math.Min(kvCount, MaxKvPairs);
            for (ulong i = 0; i < limit; i++)
            {
                var key = ReadString(fs, fileLength, allowLargeSkip: true);
                if (key is null) break;
                if (!TryReadExactly(fs, b4)) break;
                var type = BinaryPrimitives.ReadUInt32LittleEndian(b4);
                if (!SkipOrReadValue(fs, fileLength, type, key, strings, numbers)) break;
            }

            strings.TryGetValue("general.architecture", out var arch);
            strings.TryGetValue("general.name", out var name);
            strings.TryGetValue("general.size_label", out var sizeLabel);
            strings.TryGetValue("general.version", out var generalVersion);
            if (generalVersion is null && numbers.TryGetValue("general.version", out var gv))
                generalVersion = gv.ToString();
            strings.TryGetValue("general.license", out var license);
            strings.TryGetValue("general.basename", out var baseName);
            uint? fileType = numbers.TryGetValue("general.file_type", out var ft) ? (uint)Math.Min(ft, uint.MaxValue) : null;

            int? ctx = null, layers = null, emb = null;
            if (!string.IsNullOrWhiteSpace(arch))
            {
                if (numbers.TryGetValue(arch + ".context_length", out var c) && c is > 0 and <= 100_000_000) ctx = (int)c;
                if (numbers.TryGetValue(arch + ".block_count", out var l) && l is > 0 and <= 100_000) layers = (int)l;
                if (numbers.TryGetValue(arch + ".embedding_length", out var e) && e is > 0 and <= 10_000_000) emb = (int)e;
            }

            return new GgufHeaderInfo
            {
                IsGguf = true,
                Version = version,
                TensorCount = tensorCount,
                Architecture = NullIfEmpty(arch),
                GeneralName = NullIfEmpty(name),
                GeneralVersion = NullIfEmpty(generalVersion),
                License = NullIfEmpty(license),
                BaseName = NullIfEmpty(baseName),
                SizeLabel = NullIfEmpty(sizeLabel),
                FileType = fileType,
                ContextLength = ctx,
                LayerCount = layers,
                EmbeddingLength = emb
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new GgufHeaderInfo { Readable = false, Error = ex.Message };
        }
        finally
        {
            fs?.Dispose();
        }
    }

    private static GgufHeaderInfo Unreadable(string error) => new() { Readable = false, Error = error };

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool TryReadExactly(Stream s, Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = s.Read(buffer[read..]);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    private static string? ReadString(Stream s, long fileLength, bool allowLargeSkip)
    {
        Span<byte> b8 = stackalloc byte[8];
        if (!TryReadExactly(s, b8)) return null;
        var len = BinaryPrimitives.ReadUInt64LittleEndian(b8);
        if (len > (ulong)Math.Max(0, fileLength - s.Position)) return null;
        if (len > MaxStringBytes)
        {
            if (!allowLargeSkip || len > (ulong)MaxSkipBytes) return null;
            s.Seek((long)len, SeekOrigin.Current);
            return null;
        }
        var bytes = new byte[(int)len];
        if (!TryReadExactly(s, bytes)) return null;
        return Encoding.UTF8.GetString(bytes);
    }

    private static bool SkipOrReadValue(Stream s, long fileLength, uint type, string key,
        Dictionary<string, string> strings, Dictionary<string, ulong> numbers)
    {
        Span<byte> b8 = stackalloc byte[8];
        switch (type)
        {
            case 0: // UINT8
            case 7: // BOOL
            {
                if (!TryReadExactly(s, b8[..1])) return false;
                if (key is "general.file_type") numbers[key] = b8[0];
                return true;
            }
            case 1: // INT8
            {
                if (!TryReadExactly(s, b8[..1])) return false;
                return true;
            }
            case 2: // UINT16
            {
                if (!TryReadExactly(s, b8[..2])) return false;
                if (key is "general.file_type") numbers[key] = BinaryPrimitives.ReadUInt16LittleEndian(b8);
                return true;
            }
            case 3: // INT16
            {
                if (!TryReadExactly(s, b8[..2])) return false;
                return true;
            }
            case 4: // UINT32
            case 5: // INT32
            case 6: // FLOAT32
            {
                if (!TryReadExactly(s, b8[..4])) return false;
                if (type is 4 or 5) numbers[key] = type == 4
                    ? BinaryPrimitives.ReadUInt32LittleEndian(b8)
                    : (ulong)(long)BinaryPrimitives.ReadInt32LittleEndian(b8);
                return true;
            }
            case 8: // STRING
            {
                var value = ReadString(s, fileLength, allowLargeSkip: true);
                if (value is not null) strings[key] = value;
                return true;
            }
            case 9: // ARRAY
            {
                Span<byte> b4 = stackalloc byte[4];
                if (!TryReadExactly(s, b4)) return false;
                var elemType = BinaryPrimitives.ReadUInt32LittleEndian(b4);
                if (!TryReadExactly(s, b8)) return false;
                var count = BinaryPrimitives.ReadUInt64LittleEndian(b8);
                var elemSize = elemType switch
                {
                    0 or 1 or 7 => 1,
                    2 or 3 => 2,
                    4 or 5 or 6 => 4,
                    10 or 11 or 12 => 8,
                    _ => 0
                };
                if (elemSize > 0)
                {
                    if (count > (ulong)(fileLength - s.Position) / (ulong)elemSize) return false;
                    var total = (long)count * elemSize;
                    if (total > MaxSkipBytes) return false;
                    s.Seek(total, SeekOrigin.Current);
                    return true;
                }
                if (elemType == 8)
                {
                    if (count > 1_000_000) return false;
                    for (ulong i = 0; i < count; i++)
                    {
                        if (!TryReadExactly(s, b8)) return false;
                        var len = BinaryPrimitives.ReadUInt64LittleEndian(b8);
                        if (len > (ulong)Math.Max(0, fileLength - s.Position)) return false;
                        if (len > (ulong)MaxSkipBytes) return false;
                        s.Seek((long)len, SeekOrigin.Current);
                    }
                    return true;
                }
                return false;
            }
            case 10: // UINT64
            case 11: // INT64
            case 12: // FLOAT64
            {
                if (!TryReadExactly(s, b8)) return false;
                if (type == 10) numbers[key] = BinaryPrimitives.ReadUInt64LittleEndian(b8);
                else if (type == 11) numbers[key] = (ulong)BinaryPrimitives.ReadInt64LittleEndian(b8);
                return true;
            }
            default:
                return false;
        }
    }
}
