using System.Text.Json.Nodes;
using Nomad.Core;

namespace Nomad.Chat.Tools;

/// <summary>
/// tools.capabilities — доповнення Perception Readiness (§4, §17): перелік можливостей NOMAD
/// із фактичним станом (PLANNED / REGISTERED / PROVIDER_INSTALLED / AVAILABLE / ACTIVE / BLOCKED).
/// Заплановані можливості майбутнього Perception Engine ніколи не відображаються як реалізовані.
/// Рівень A, лише читання.
/// </summary>
public sealed class ToolsCapabilitiesTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "tools.capabilities",
        Name = "Можливості інструментів",
        Description = "Повертає каталог можливостей (capabilities) NOMAD із фактичним станом: заплановані, зареєстровані, доступні, активні або заблоковані. Показує, які можливості реалізовано, а які лише заплановані.",
        Version = "1.0.0",
        Category = ToolCategories.System,
        Capabilities = new[] { ToolCapabilities.ToolsRead },
        RiskLevel = ToolRiskLevels.A,
        Permission = PermissionScopes.None,
        InputSchema = new[]
        {
            new ToolParameterDescriptor { Name = "namespace", Type = "string", Description = "Фільтр за простором імен (system, filesystem, audio, speech, camera, vision, video, perception, ml, ...)", MaxLength = 40 },
            new ToolParameterDescriptor { Name = "status", Type = "string", Description = "Фільтр за станом: PLANNED, REGISTERED, PROVIDER_INSTALLED, AVAILABLE, ACTIVE, BLOCKED", AllowedValues = ToolCapabilityStatuses.All }
        },
        OutputSchema = new[] { "count", "total", "available", "blocked", "planned", "namespaces", "capabilities" },
        TimeoutMs = 3000,
        ActionDescription = "Отримати перелік можливостей інструментів",
        ExpectedResult = "Каталог можливостей із фактичним станом кожної"
    };

    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var all = context.Capabilities?.Invoke()
                  ?? ToolCapabilityCatalog.Evaluate(context.Registry, null, null);
        var ns = ToolParameters.GetString(request.Parameters, "namespace");
        var status = ToolParameters.GetString(request.Parameters, "status");
        var filtered = all.Where(c =>
            (string.IsNullOrWhiteSpace(ns) || string.Equals(c.Namespace, ns.Trim(), StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(status) || string.Equals(c.Status, status.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();

        var max = Math.Max(1, context.Settings.MaxResultItems);
        var items = new JsonArray();
        foreach (var c in filtered.Take(max))
        {
            items.Add(new JsonObject
            {
                ["capability"] = c.Capability,
                ["namespace"] = c.Namespace,
                ["title"] = c.Title,
                ["status"] = c.Status,
                ["planned"] = c.Planned,
                ["registered"] = c.Registered,
                ["providerInstalled"] = c.ProviderInstalled,
                ["available"] = c.Available,
                ["active"] = c.Active,
                ["blocked"] = c.Blocked,
                ["tools"] = new JsonArray(c.Tools.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
                ["providers"] = new JsonArray(c.Providers.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
                ["detail"] = c.Detail
            });
        }
        var data = new JsonObject
        {
            ["count"] = items.Count,
            ["total"] = all.Count,
            ["available"] = all.Count(c => c.Available),
            ["blocked"] = all.Count(c => c.Blocked),
            ["planned"] = all.Count(c => c.Status == ToolCapabilityStatuses.Planned),
            ["truncated"] = filtered.Count > items.Count,
            ["namespaces"] = new JsonArray(all.Select(c => c.Namespace).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
            ["capabilities"] = items
        };
        return Task.FromResult(ToolExecutionOutcome.Ok(data, $"Можливостей: {items.Count} із {all.Count} (доступно: {all.Count(c => c.Available)}, заплановано: {all.Count(c => c.Status == ToolCapabilityStatuses.Planned)})."));
    }
}
