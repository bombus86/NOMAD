using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Nomad.Core;

namespace Nomad.Chat.Tools;

/// <summary>system.info — інформація про систему (рівень A, §15.1 ТЗ). Реальні дані хоста.</summary>
public sealed class SystemInfoTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "system.info",
        Name = "Інформація про систему",
        Description = "Повертає відомості про операційну систему, архітектуру, процесори, обсяг RAM, версію NOMAD і режим роботи.",
        Version = "1.0.0",
        Category = ToolCategories.System,
        Capabilities = new[] { ToolCapabilities.SystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        OutputSchema = new[] { "os", "osVersion", "architecture", "processors", "totalRamMb", "nomadVersion", "runtimeVersion", "mode" },
        TimeoutMs = 5000,
        ActionDescription = "Отримати інформацію про систему",
        ExpectedResult = "Відомості про ОС, архітектуру, процесори, RAM, версію NOMAD і режим роботи",
        Limits = new[] { "лише читання; без змін системи" }
    };

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = context.Snapshot?.Invoke();
        var os = OperatingSystem.IsWindows() ? "Windows"
            : OperatingSystem.IsLinux() ? "Linux"
            : OperatingSystem.IsMacOS() ? "macOS"
            : RuntimeInformation.OSDescription;
        var totalRamMb = snapshot is not null && snapshot.TotalRamGb > 0
            ? (long)Math.Round(snapshot.TotalRamGb * 1024)
            : (long)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024));

        var data = new JsonObject
        {
            ["os"] = os,
            ["osDescription"] = RuntimeInformation.OSDescription,
            ["osVersion"] = Environment.OSVersion.VersionString,
            ["architecture"] = RuntimeInformation.OSArchitecture.ToString(),
            ["processArchitecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
            ["processors"] = Environment.ProcessorCount,
            ["totalRamMb"] = totalRamMb,
            ["nomadVersion"] = NomadInfo.Version,
            ["nomadRevision"] = NomadInfo.Revision,
            ["runtimeVersion"] = RuntimeInformation.FrameworkDescription,
            ["mode"] = snapshot?.EffectiveProfile ?? context.Config.Resources.Profile,
            ["launchMode"] = snapshot?.RootSource ?? context.Paths.Source.ToString(),
            ["cpuOnly"] = true
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, "Інформацію про систему отримано."));
    }
}

/// <summary>system.resources — поточні ресурси (рівень A, §15.2 ТЗ).</summary>
public sealed class SystemResourcesTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "system.resources",
        Name = "Ресурси системи",
        Description = "Повертає використання CPU процесом NOMAD, доступну та загальну RAM, пам'ять процесу NOMAD і вільне місце на диску кореня NOMAD.",
        Version = "1.0.0",
        Category = ToolCategories.System,
        Capabilities = new[] { ToolCapabilities.SystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        OutputSchema = new[] { "processCpuPercent", "availableRamMb", "totalRamMb", "processMemoryMb", "nomadDiskFreeGb" },
        TimeoutMs = 5000,
        ActionDescription = "Отримати інформацію про ресурси",
        ExpectedResult = "CPU, RAM, пам'ять процесу NOMAD, вільне місце на диску NOMAD",
        Limits = new[] { "перевіряється лише диск кореня NOMAD; інші диски не скануються" }
    };

    public async Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var snapshot = context.Snapshot?.Invoke();
        using var process = Process.GetCurrentProcess();

        var cpuBefore = process.TotalProcessorTime;
        var sw = Stopwatch.StartNew();
        await Task.Delay(120, cancellationToken);
        process.Refresh();
        sw.Stop();
        var cpuDelta = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds;
        var cpuPercent = sw.Elapsed.TotalMilliseconds > 0 && Environment.ProcessorCount > 0
            ? Math.Clamp(Math.Round(cpuDelta / (sw.Elapsed.TotalMilliseconds * Environment.ProcessorCount) * 100, 1), 0, 100)
            : 0;

        var gcInfo = GC.GetGCMemoryInfo();
        var totalRamMb = snapshot is not null && snapshot.TotalRamGb > 0
            ? (long)Math.Round(snapshot.TotalRamGb * 1024)
            : (long)(gcInfo.TotalAvailableMemoryBytes / (1024 * 1024));
        var availableRamMb = snapshot is not null && snapshot.TotalRamGb > 0
            ? (long)Math.Round(snapshot.AvailableRamGb * 1024)
            : (long)(gcInfo.TotalAvailableMemoryBytes / (1024 * 1024));

        double? diskFreeGb = null;
        double? diskTotalGb = null;
        try
        {
            var root = Path.GetPathRoot(context.Paths.Root);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    diskFreeGb = Math.Round(drive.AvailableFreeSpace / 1024d / 1024d / 1024d, 2);
                    diskTotalGb = Math.Round(drive.TotalSize / 1024d / 1024d / 1024d, 2);
                }
            }
        }
        catch
        {
            // Диск може бути недоступний — не валимо інструмент.
        }

        var data = new JsonObject
        {
            ["processCpuPercent"] = cpuPercent,
            ["cpuSampleMs"] = (long)Math.Round(sw.Elapsed.TotalMilliseconds),
            ["availableRamMb"] = availableRamMb,
            ["totalRamMb"] = totalRamMb,
            ["processMemoryMb"] = Math.Round(process.WorkingSet64 / 1024d / 1024d, 1),
            ["logicalCores"] = Environment.ProcessorCount,
            ["nomadDiskFreeGb"] = diskFreeGb is null ? null : JsonValue.Create(diskFreeGb.Value),
            ["nomadDiskTotalGb"] = diskTotalGb is null ? null : JsonValue.Create(diskTotalGb.Value)
        };
        return ToolExecutionOutcome.Ok(data, "Ресурси системи отримано.");
    }
}

/// <summary>system.time — локальні дата/час, часовий пояс, UTC (рівень A, §15.3 ТЗ).</summary>
public sealed class SystemTimeTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "system.time",
        Name = "Поточний час",
        Description = "Повертає локальну дату, локальний час, часовий пояс і час UTC.",
        Version = "1.0.0",
        Category = ToolCategories.System,
        Capabilities = new[] { ToolCapabilities.SystemRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        OutputSchema = new[] { "localDate", "localTime", "timeZone", "utcOffset", "utc" },
        TimeoutMs = 3000,
        ActionDescription = "Отримати поточний час",
        ExpectedResult = "Локальна дата, час, часовий пояс і UTC"
    };

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var now = context.Clock();
        var offset = TimeZoneInfo.Local.GetUtcOffset(now);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var data = new JsonObject
        {
            ["localDate"] = now.ToString("yyyy-MM-dd"),
            ["localTime"] = now.ToString("HH:mm:ss"),
            ["timeZone"] = TimeZoneInfo.Local.Id,
            ["timeZoneDisplay"] = TimeZoneInfo.Local.DisplayName,
            ["utcOffset"] = $"UTC{sign}{Math.Abs(offset.Hours):00}:{Math.Abs(offset.Minutes):00}",
            ["utc"] = now.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, "Поточний час отримано."));
    }
}

/// <summary>nomad.info — інформація про NOMAD (рівень A, §15.4 ТЗ).</summary>
public sealed class NomadInfoTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "nomad.info",
        Name = "Інформація про NOMAD",
        Description = "Повертає версію NOMAD, кореневий каталог, режим запуску, перелік підсистем і стан основних компонентів.",
        Version = "1.0.0",
        Category = ToolCategories.System,
        Capabilities = new[] { ToolCapabilities.SystemRead, ToolCapabilities.ToolsRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        OutputSchema = new[] { "version", "revision", "root", "launchMode", "subsystems", "components" },
        TimeoutMs = 5000,
        ActionDescription = "Отримати інформацію про NOMAD",
        ExpectedResult = "Версія, корінь, режим запуску, підсистеми та стан компонентів"
    };

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = context.Snapshot?.Invoke();
        var subsystems = new JsonArray();
        var components = new JsonArray();
        if (snapshot is not null)
        {
            foreach (var c in snapshot.Components)
            {
                components.Add(new JsonObject
                {
                    ["name"] = c.Name, ["title"] = c.Title, ["status"] = c.Status, ["detail"] = c.Detail
                });
                subsystems.Add(c.Name);
            }
        }
        var data = new JsonObject
        {
            ["product"] = NomadInfo.ProductName,
            ["version"] = NomadInfo.Version,
            ["edition"] = NomadInfo.Edition,
            ["revision"] = NomadInfo.Revision,
            ["root"] = context.Paths.Root,
            ["launchMode"] = snapshot?.RootSource ?? context.Paths.Source.ToString(),
            ["profile"] = snapshot?.EffectiveProfile ?? context.Config.Resources.Profile,
            ["databaseSchemaVersion"] = snapshot?.SchemaVersion ?? 0,
            ["subsystems"] = subsystems,
            ["components"] = components
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, "Інформацію про NOMAD отримано."));
    }
}

/// <summary>tools.list — перелік зареєстрованих інструментів із фільтрами (рівень A, §15.5 ТЗ).</summary>
public sealed class ToolsListTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "tools.list",
        Name = "Перелік інструментів",
        Description = "Повертає перелік зареєстрованих інструментів NOMAD із фільтрацією за категорією, рівнем ризику, доступністю та станом Enabled.",
        Version = "1.0.0",
        Category = ToolCategories.System,
        Capabilities = new[] { ToolCapabilities.ToolsRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "category", Type = "string", Description = "Категорія інструментів (System, Filesystem, ...)" },
            new ToolParameterDescriptor { Name = "riskLevel", Type = "string", Description = "Рівень ризику: A, B або C", AllowedValues = new[] { "A", "B", "C" } },
            new ToolParameterDescriptor { Name = "availability", Type = "string", Description = "Доступність: AVAILABLE, UNAVAILABLE, DISABLED або BLOCKED", AllowedValues = ToolAvailability.All },
            new ToolParameterDescriptor { Name = "enabled", Type = "boolean", Description = "true — лише увімкнені, false — лише вимкнені" }
        },
        OutputSchema = new[] { "count", "total", "tools" },
        TimeoutMs = 3000,
        ActionDescription = "Отримати перелік інструментів",
        ExpectedResult = "Фактично зареєстровані інструменти зі станом"
    };

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var p = request.Parameters;
        var filter = new ToolFilter
        {
            Category = ToolParameters.GetString(p, "category"),
            RiskLevel = ToolParameters.GetString(p, "riskLevel"),
            Availability = ToolParameters.GetString(p, "availability"),
            Enabled = ToolParameters.GetBool(p, "enabled")
        };
        var all = context.Registry.List();
        var filtered = context.Registry.List(filter);
        var max = Math.Max(1, context.Settings.MaxResultItems);
        var items = new JsonArray();
        foreach (var d in filtered.Take(max))
        {
            items.Add(new JsonObject
            {
                ["toolId"] = d.ToolId, ["name"] = d.Name, ["category"] = d.Category, ["description"] = d.Description,
                ["riskLevel"] = d.RiskLevel, ["enabled"] = d.Enabled, ["availability"] = d.Availability,
                ["requiresApproval"] = d.RequiresApproval || d.RiskLevel == ToolRiskLevels.B, ["version"] = d.Version
            });
        }
        var data = new JsonObject
        {
            ["count"] = items.Count,
            ["total"] = all.Count,
            ["truncated"] = filtered.Count > items.Count,
            ["tools"] = items
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, $"Інструментів знайдено: {items.Count} із {all.Count}."));
    }
}

/// <summary>tools.describe — повний опис конкретного інструмента (рівень A, §15.6 ТЗ).</summary>
public sealed class ToolsDescribeTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "tools.describe",
        Name = "Опис інструмента",
        Description = "Повертає повний опис конкретного зареєстрованого інструмента: можливості, параметри, результат, обмеження, версію, стан.",
        Version = "1.0.0",
        Category = ToolCategories.System,
        Capabilities = new[] { ToolCapabilities.ToolsRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "toolId", Type = "string", Required = true, Description = "Ідентифікатор інструмента, наприклад system.info", MaxLength = 100 }
        },
        OutputSchema = new[] { "toolId", "name", "description", "version", "category", "capabilities", "riskLevel", "permission", "enabled", "availability", "requiresApproval", "timeoutMs", "inputSchema", "outputSchema", "limits" },
        TimeoutMs = 3000,
        ActionDescription = "Отримати опис інструмента",
        ExpectedResult = "Повний опис інструмента"
    };

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        var toolId = ToolParameters.GetString(request.Parameters, "toolId") ?? "";
        var tool = context.Registry.Get(toolId);
        if (tool is null)
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.ToolNotFound, $"Інструмент '{toolId}' не знайдено."));
        var baseDescriptor = tool.Descriptor;
        var d = baseDescriptor.WithState(context.Registry.IsEnabled(baseDescriptor.ToolId), context.Registry.GetAvailability(baseDescriptor.ToolId));
        var schema = new JsonArray();
        foreach (var p in d.InputSchema)
        {
            var item = new JsonObject
            {
                ["name"] = p.Name, ["type"] = p.Type, ["required"] = p.Required, ["description"] = p.Description
            };
            if (p.Default is not null) item["default"] = p.Default;
            if (p.AllowedValues is { Count: > 0 }) item["allowedValues"] = new JsonArray(p.AllowedValues.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
            if (p.MaxLength is int maxLength) item["maxLength"] = maxLength;
            if (p.Min is int min) item["min"] = min;
            if (p.Max is int max) item["max"] = max;
            schema.Add(item);
        }
        var data = new JsonObject
        {
            ["toolId"] = d.ToolId, ["name"] = d.Name, ["description"] = d.Description, ["version"] = d.Version,
            ["category"] = d.Category, ["capabilities"] = new JsonArray(d.Capabilities.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["riskLevel"] = d.RiskLevel, ["permission"] = d.Permission, ["enabled"] = d.Enabled, ["availability"] = d.Availability,
            ["requiresApproval"] = d.RequiresApproval || d.RiskLevel == ToolRiskLevels.B, ["timeoutMs"] = d.TimeoutMs,
            ["platform"] = d.Platform, ["actionDescription"] = d.ActionDescription, ["expectedResult"] = d.ExpectedResult,
            ["consequences"] = d.Consequences,
            ["inputSchema"] = schema,
            ["outputSchema"] = new JsonArray(d.OutputSchema.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["limits"] = new JsonArray(d.Limits.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["providerId"] = d.ProviderId, ["providerVersion"] = d.ProviderVersion,
            ["inputDataTypes"] = new JsonArray(d.InputDataTypes.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["outputDataTypes"] = new JsonArray(d.OutputDataTypes.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["supportedFormats"] = new JsonArray(d.SupportedFormats.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["requiredModels"] = new JsonArray(d.RequiredModels.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["supportsCpu"] = d.SupportsCpu, ["estimatedRamMb"] = d.EstimatedRamMb,
            ["supportsStreaming"] = d.SupportsStreaming, ["supportsCancellation"] = d.SupportsCancellation,
            ["supportsTimeout"] = d.SupportsTimeout, ["requiresPhysicalDevice"] = d.RequiresPhysicalDevice,
            ["executionMode"] = d.ExecutionMode,
            ["requiredPermissions"] = new JsonArray(d.RequiredPermissions.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["sensitiveResources"] = new JsonArray(d.SensitiveResources.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray())
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, $"Опис інструмента {d.ToolId} отримано."));
    }
}
