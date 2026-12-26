using System.Text.Json.Nodes;
using Nomad.Chat.Web;
using Nomad.Core.Configuration;

namespace Nomad.Chat.Tools;

/// <summary>
/// Детермінована політика дозволів Tool Broker (ADVANCED-01E §9 ТЗ).
/// Рішення приймає лише програмна логіка (ніколи LLM або текст запиту):
///   A — автоматичне виконання (читання/інформація);
///   B — обов'язкове підтвердження користувача (зміна даних);
///   C — заборона на етапі ADVANCED-01E (реальне виконання операцій підвищеного контролю не активовано);
///   DENY — операції, заборонені політикою/конфігурацією (shell, мережа, зовнішні програми, GUI/IoT тощо).
/// </summary>
public sealed class ToolPermissionPolicy : IToolPermissionPolicy
{
    private readonly NomadConfig _config;

    public ToolPermissionPolicy(NomadConfig config)
    {
        _config = config;
    }

    public ToolPermissionDecision Evaluate(ToolDescriptor descriptor, ToolRequest request)
    {
        var cfg = _config.ToolBroker;

        // Рівень C на етапі ADVANCED-01E не виконується навіть із підтвердженням.
        if (string.Equals(descriptor.RiskLevel, ToolRiskLevels.C, StringComparison.Ordinal))
            return Deny(descriptor, PermissionScopes.SeparatePermission,
                "Операції рівня C (підвищений контроль) не виконуються на етапі ADVANCED-01E.");

        // Доповнення Perception Readiness: GPU-залежні інструменти, потокові/сесійні режими,
        // фізичні пристрої та чутливі ресурси (мікрофон, камера, біометрія, зовнішня передача)
        // не активуються на етапі ADVANCED-01E; кожен чутливий ресурс — окремий дозвіл.
        if (!descriptor.SupportsCpu)
            return Deny(descriptor, PermissionScopes.SeparatePermission,
                "Інструмент потребує GPU/спеціалізованого прискорювача; NOMAD працює CPU-only.");
        if (!ToolExecutionModes.IsKnown(descriptor.ExecutionMode) ||
            !string.Equals(descriptor.ExecutionMode, ToolExecutionModes.OneShot, StringComparison.OrdinalIgnoreCase))
            return Deny(descriptor, PermissionScopes.SeparatePermission,
                $"Режим виконання '{descriptor.ExecutionMode}' не підтримується на етапі ADVANCED-01E (лише одноразовий виклик ONESHOT).");
        var sensitive = new List<string>();
        foreach (var r in descriptor.SensitiveResources ?? Array.Empty<string>())
            if (!string.IsNullOrWhiteSpace(r)) sensitive.Add(r.Trim().ToLowerInvariant());
        foreach (var p in descriptor.RequiredPermissions ?? Array.Empty<string>())
            if (ToolSensitiveResources.IsKnown(p)) sensitive.Add(p.Trim().ToLowerInvariant());
        if (sensitive.Count > 0 || descriptor.RequiresPhysicalDevice)
        {
            var what = sensitive.Count > 0 ? string.Join(", ", sensitive.Distinct(StringComparer.Ordinal)) : "фізичний пристрій";
            return Deny(descriptor, PermissionScopes.SeparatePermission,
                $"Чутливий ресурс ({what}) потребує окремого дозволу; на етапі ADVANCED-01E доступ до мікрофона, камери, пристроїв і біометрії не активовано.");
        }

        // Категорії та можливості, вимкнені політикою конфігурації.
        var category = descriptor.Category ?? "";
        if (string.Equals(category, ToolCategories.Shell, StringComparison.OrdinalIgnoreCase) && !cfg.AllowShell)
            return Deny(descriptor, PermissionScopes.SeparatePermission, "Shell-інструменти заборонено (allowShell=false).");
        if (category is ToolCategories.Network or ToolCategories.Browser or ToolCategories.Download &&
            !cfg.AllowNetwork)
            return Deny(descriptor, PermissionScopes.SeparatePermission, "Мережеві інструменти заборонено (allowNetwork=false).");
        // ADVANCED-01G.1/01G.2: категорія Web — веб-модуль. Реальний мережевий доступ (provider=http, транспорт
        // BclHttpWebTransport) дозволено лише за явного allowNetwork=true; web.fetch при provider=http і
        // allowNetwork=false забороняється (навіть попри рівень A), щоб не обійти мережевий дозвіл.
        // Mock-каркас (provider=mock; web.status/web.search/web.fetch без реальної мережі) виконується локально.
        if (string.Equals(category, ToolCategories.Web, StringComparison.OrdinalIgnoreCase) && !cfg.AllowNetwork)
        {
            if (descriptor.ToolId == "web.fetch" &&
                string.Equals(ToolParameters.GetString(request.Parameters, "action"), "browser-open", StringComparison.OrdinalIgnoreCase))
                return Deny(descriptor, PermissionScopes.SeparatePermission, "Вебдослідження потребує дозволу мережі.");
            if (descriptor.Capabilities.Any(c => c.StartsWith("web.network", StringComparison.OrdinalIgnoreCase)))
                return Deny(descriptor, PermissionScopes.SeparatePermission, "Реальний мережевий доступ веб-модуля заборонено (allowNetwork=false).");
            var provider = (_config.Web?.Provider ?? "").Trim().ToLowerInvariant();
            var action = ToolParameters.GetString(request.Parameters, "action")?.ToLowerInvariant();
            var localNavigation = action is "back" or "forward" or "history" or "clear-history";
            var cacheOnly = descriptor.ToolId == "web.fetch" && (localNavigation ||
                string.Equals(ToolParameters.GetString(request.Parameters, "cachePolicy"), "cache-only", StringComparison.OrdinalIgnoreCase));
            if (provider == WebProviders.Http && !cacheOnly &&
                descriptor.Capabilities.Any(c => string.Equals(c, ToolCapabilities.WebFetch, StringComparison.OrdinalIgnoreCase)))
                return Deny(descriptor, PermissionScopes.SeparatePermission,
                    "Реальний web.fetch (provider=http) заборонено політикою (allowNetwork=false).");
            // ADVANCED-01G.3: реальний вебпошук (provider=http, Brave Search API) — лише за allowNetwork=true.
            if (provider == WebProviders.Http &&
                descriptor.Capabilities.Any(c => string.Equals(c, ToolCapabilities.WebSearch, StringComparison.OrdinalIgnoreCase)))
                return Deny(descriptor, PermissionScopes.SeparatePermission,
                    "Реальний web.search (provider=http) заборонено політикою (allowNetwork=false).");
        }
        if (category is ToolCategories.Software or ToolCategories.Process &&
            !cfg.AllowExternalExecutables)
            return Deny(descriptor, PermissionScopes.SeparatePermission, "Запуск зовнішніх програм заборонено (allowExternalExecutables=false).");
        if (category is ToolCategories.GUI or ToolCategories.Graphics or ToolCategories.IoT)
            return Deny(descriptor, PermissionScopes.SeparatePermission,
                $"Категорія {category} не реалізована на етапі ADVANCED-01E.");
        if (ToolCategories.IsPerceptionCategory(category) && !cfg.AllowPerception)
            return Deny(descriptor, PermissionScopes.SeparatePermission,
                $"Категорія {category} (сприйняття/медіа/пристрої) не реалізована на етапі ADVANCED-01E; підключення провайдера не активує доступ до пристроїв.");

        foreach (var capability in descriptor.Capabilities)
        {
            if (capability.StartsWith("network.", StringComparison.OrdinalIgnoreCase) && !cfg.AllowNetwork)
                return Deny(descriptor, PermissionScopes.SeparatePermission, $"Можливість '{capability}' заборонена (allowNetwork=false).");
            if ((capability.StartsWith("software.", StringComparison.OrdinalIgnoreCase) ||
                 capability.StartsWith("process.", StringComparison.OrdinalIgnoreCase)) && !cfg.AllowExternalExecutables)
                return Deny(descriptor, PermissionScopes.SeparatePermission, $"Можливість '{capability}' заборонена (allowExternalExecutables=false).");
            if (capability.StartsWith("gui.", StringComparison.OrdinalIgnoreCase) || capability.StartsWith("iot.", StringComparison.OrdinalIgnoreCase))
                return Deny(descriptor, PermissionScopes.SeparatePermission, $"Можливість '{capability}' не реалізована на етапі ADVANCED-01E.");
            if (ToolCapabilityNamespaces.IsPerceptionCapability(capability) && !cfg.AllowPerception)
                return Deny(descriptor, PermissionScopes.SeparatePermission,
                    $"Можливість '{capability}' належить до майбутнього NOMAD Perception Engine і не активована на етапі ADVANCED-01E.");
        }

        // ADVANCED-01F §14 ТЗ: Dry Run для операцій зміни даних (файлові/архівні інструменти рівня B).
        // Попередній перегляд не змінює файлову систему, тому дозволяється автоматично — але лише
        // якщо інструмент справді оголошує булевий параметр dryRun, а в запиті передано саме true.
        if (string.Equals(descriptor.RiskLevel, ToolRiskLevels.B, StringComparison.Ordinal) && IsDryRunPreview(descriptor, request))
            return new ToolPermissionDecision(true, ToolPermissionDecisions.Allow, PermissionScopes.None, null,
                "Dry Run: попередній перегляд без змін файлової системи (дозволено автоматично).");

        // Рівень B (або інструмент явно вимагає підтвердження): автоматичне виконання заборонено.
        if (string.Equals(descriptor.RiskLevel, ToolRiskLevels.B, StringComparison.Ordinal) || descriptor.RequiresApproval)
            return new ToolPermissionDecision(true, ToolPermissionDecisions.RequireApproval, PermissionScopes.UserConfirmation,
                null, "Потрібне підтвердження користувача.");

        // Рівень A: читання/інформація в дозволених межах.
        return new ToolPermissionDecision(true, ToolPermissionDecisions.Allow, PermissionScopes.None, null, "Дозволено автоматично.");
    }

    /// <summary>
    /// True лише для файлових/архівних інструментів рівня B, що оголошують булевий параметр dryRun,
    /// коли в запиті передано саме логічне true. Інші значення (рядок "true", 1, відсутній параметр)
    /// не дають автоматичного дозволу.
    /// </summary>
    private static bool IsDryRunPreview(ToolDescriptor descriptor, ToolRequest request)
    {
        if (!string.Equals(descriptor.Category, ToolCategories.Filesystem, StringComparison.Ordinal) &&
            !string.Equals(descriptor.Category, ToolCategories.Archive, StringComparison.Ordinal))
            return false;
        var declaresDryRun = (descriptor.InputSchema ?? Array.Empty<ToolParameterDescriptor>()).Any(p =>
            string.Equals(p.Name, "dryRun", StringComparison.Ordinal) &&
            string.Equals(p.Type, "boolean", StringComparison.OrdinalIgnoreCase));
        if (!declaresDryRun) return false;
        if (request?.Parameters is null || !request.Parameters.TryGetPropertyValue("dryRun", out var node))
            return false;
        return node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
    }

    private static ToolPermissionDecision Deny(ToolDescriptor descriptor, string requiredPermission, string message) =>
        new(false, ToolPermissionDecisions.Deny, requiredPermission, ToolErrorCodes.PermissionDenied, message);
}
