using System.Net;
using System.Net.Sockets;

namespace Nomad.Tests;

/// <summary>Ізольований тимчасовий корінь NOMAD для тестів.</summary>
internal sealed class TestWorkspace : IDisposable
{
    public string Root { get; }

    public TestWorkspace(string? label = null)
    {
        var name = (label ?? "ws") + "-" + Guid.NewGuid().ToString("N")[..8];
        Root = Path.Combine(Path.GetTempPath(), "nomad-foundation-tests", name);
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "nomad.root"), "NOMAD test root marker");
        Directory.CreateDirectory(Path.Combine(Root, "config"));
    }

    public string WriteBaseConfig(int port = 8420, bool allowLan = false, string authToken = "")
    {
        var path = Path.Combine(Root, "config", "nomad.json");
        var json = $$"""
        {
          "version": 1,
          "general": { "instanceName": "NOMAD", "uiLanguage": "uk", "responseLanguage": "auto" },
          "api": { "host": "127.0.0.1", "port": {{port}}, "allowLan": {{(allowLan ? "true" : "false")}}, "authToken": "{{authToken}}" },
          "resources": { "profile": "AUTO", "cpuLimitPercent": 50, "ramReservePercent": 20, "diskReserveGb": 10 },
          "ai": { "defaultMode": "AUTO", "modelsDirectories": ["models"] },
          "storage": { "dataDir": "data", "backupBeforeMigration": true },
          "security": { "allowedRoots": ["data"] },
          "logging": { "level": "info", "retentionDays": 30, "maxFileSizeMb": 5, "dedupeSeconds": 30 }
        }
        """;
        File.WriteAllText(path, json);
        return path;
    }

    /// <summary>Копіює реальний web/index.html із кореня репозиторію в тимчасовий корінь (для тестів WEB CHAT).</summary>
    public void CopyWebUi()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "nomad.root")))
            dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("Не знайдено корінь репозиторію NOMAD (nomad.root).");
        var source = Path.Combine(dir.FullName, "web", "index.html");
        if (!File.Exists(source)) throw new InvalidOperationException("Не знайдено web/index.html у корені репозиторію.");
        var targetDir = Path.Combine(Root, "web");
        Directory.CreateDirectory(targetDir);
        File.Copy(source, Path.Combine(targetDir, "index.html"), overwrite: true);
    }

    public string WriteLocalConfig(string json)
    {
        var path = Path.Combine(Root, "config", "nomad.local.json");
        File.WriteAllText(path, json);
        return path;
    }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch
        {
            // Тимчасовий каталог може бути зайнятий антивірусом/індексатором — не валимо тест.
        }
    }
}
