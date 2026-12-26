using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Tools;

namespace Nomad.Tests;

/// <summary>Допоміжні засоби для тестів ADVANCED-01F (лише ізольовані тимчасові корені).</summary>
internal static class FsTest
{
    public static NomadApplication NewApp(TestWorkspace ws, string? localJson = null)
    {
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        if (localJson is not null) ws.WriteLocalConfig(localJson);
        return NomadApplication.Create(ws.Root, applyCpuLimit: false);
    }

    public static ToolRequestInput Input(string toolId, JsonObject? parameters = null, string source = ToolRequestSources.Api) =>
        new() { ToolId = toolId, Parameters = parameters, Source = source, UserContext = "test" };

    public static JsonObject Obj(params (string Key, object? Value)[] items)
    {
        var o = new JsonObject();
        foreach (var (k, v) in items)
        {
            o[k] = v switch
            {
                null => null,
                JsonNode n => n.DeepClone(),
                bool b => JsonValue.Create(b),
                int i => JsonValue.Create((long)i),
                long l => JsonValue.Create(l),
                string s => JsonValue.Create(s),
                _ => JsonValue.Create(v.ToString())
            };
        }
        return o;
    }

    /// <summary>Виконати; якщо рівень B — підтвердити (лише для очікуваного успішного сценарію).</summary>
    public static async Task<ToolResult> RunApprovedAsync(ToolBrokerService broker, string toolId, JsonObject? parameters = null)
    {
        var r = await broker.ExecuteAsync(Input(toolId, parameters));
        if (r.Status == ToolExecutionStatuses.WaitingApproval)
            r = await broker.ApproveAsync(r.RequestId, "test-approve");
        return r;
    }

    public static string Str(JsonNode? node, string key) =>
        node?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static int Int(JsonNode? node, string key)
    {
        if (node?[key] is not JsonValue v) return -1;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<long>(out var l)) return checked((int)l);
        if (v.TryGetValue<double>(out var d)) return checked((int)d);
        return -1;
    }

    public static long Long(JsonNode? node, string key) =>
        node?[key] is JsonValue v && v.TryGetValue<long>(out var l) ? l : -1;

    public static bool Bool(JsonNode? node, string key) =>
        node?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public static string Sha256Hex(string path)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(path))).ToLowerInvariant();
    }

    // ---------- створення тестових архівів (лише у тимчасовому корені) ----------

    public static void CreateZip(string zipPath, params (string Name, byte[] Data)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);
        foreach (var (name, data) in entries)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var s = e.Open();
            s.Write(data, 0, data.Length);
        }
    }

    public static void CreateZipWithSymlinkEntry(string zipPath, string entryName, string linkTarget, string? extraName = null, byte[]? extraData = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);
        var link = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
        link.ExternalAttributes = unchecked((int)0xA1FF0000u);
        using (var s = link.Open()) { var b = Encoding.UTF8.GetBytes(linkTarget); s.Write(b, 0, b.Length); }
        if (extraName is not null)
        {
            var e = zip.CreateEntry(extraName, CompressionLevel.Optimal);
            using var s = e.Open();
            var d = extraData ?? Encoding.UTF8.GetBytes("ok");
            s.Write(d, 0, d.Length);
        }
    }

    /// <summary>Позначити всі записи ZIP прапорцем шифрування (general purpose bit 0) у локальних і центральних заголовках.</summary>
    public static void PatchZipAsEncrypted(string zipPath)
    {
        var bytes = File.ReadAllBytes(zipPath);
        for (var i = 0; i + 30 <= bytes.Length; i++)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x03 && bytes[i + 3] == 0x04)
                bytes[i + 6] |= 0x01;
            else if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x01 && bytes[i + 3] == 0x02)
                bytes[i + 8] |= 0x01;
        }
        File.WriteAllBytes(zipPath, bytes);
    }

    /// <summary>Створити junction (без адмін-прав) або symlink; false — якщо ОС не дозволила.</summary>
    public static bool TryCreateJunction(string linkPath, string targetPath)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.WaitForExit(5000);
            return Directory.Exists(linkPath) && (new DirectoryInfo(linkPath).Attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch { return false; }
    }

    public static bool TryCreateSymlink(string linkPath, string targetPath, bool directory = false)
    {
        try
        {
            if (directory) Directory.CreateSymbolicLink(linkPath, targetPath);
            else File.CreateSymbolicLink(linkPath, targetPath);
            var attr = directory ? (File.GetAttributes(linkPath)) : (File.GetAttributes(linkPath));
            return (attr & FileAttributes.ReparsePoint) != 0;
        }
        catch { return false; }
    }
}
