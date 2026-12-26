using Nomad.Core.Errors;
using Nomad.Core.Logging;

namespace Nomad.Chat.Tools;

/// <summary>
/// Централізований реєстр інструментів NOMAD (ADVANCED-01E §5 ТЗ).
/// Реєстрація — лише програмна, у композиційному корені (жодного завантаження DLL із довільних папок).
/// Повторна реєстрація однакового Tool ID — помилка конфігурації (без мовчазної заміни).
/// Стан Enabled/Disabled зберігається в SQLite (таблиця settings) через делегати персистентності.
/// </summary>
public sealed class ToolRegistry : IToolRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ITool> _tools = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    private readonly HashSet<string> _disabled = new(StringComparer.Ordinal);
    private Func<IReadOnlyList<string>>? _loadDisabled;
    private Action<IReadOnlyList<string>>? _saveDisabled;

    public IToolAuditService? Audit { get; set; }
    public INomadLog? Log { get; set; }
    /// <summary>Розширюваний каталог категорій (доповнення §3): базові + зареєстровані провайдерами.</summary>
    public ToolCategoryCatalog Categories { get; } = new();
    /// <summary>Реєстр провайдерів (вбудований + підключені). Встановлюється брокером.</summary>
    public IToolProviderRegistry? Providers { get; set; }
    /// <summary>Предикат політики: true — інструмент заблоковано політикою (availability=BLOCKED).</summary>
    public Func<ToolDescriptor, bool>? PolicyBlock { get; set; }

    public int Count
    {
        get { lock (_sync) return _tools.Count; }
    }

    /// <summary>Реєструє додаткову категорію без зміни коду брокера (повертає false, якщо існує або некоректна).</summary>
    public bool RegisterCategory(string? name, string? description = null)
    {
        var ok = Categories.Register(name, description);
        if (ok)
        {
            Audit?.Record(ToolEvents.CategoryRegistered, status: "REGISTERED", details: $"category={(name ?? "").Trim()}");
            Log?.Info("tool-broker", $"Категорію інструментів зареєстровано: {(name ?? "").Trim()}.");
        }
        return ok;
    }

    public IReadOnlyList<string> RegisteredIds
    {
        get { lock (_sync) return _order.ToList(); }
    }

    /// <summary>Підключає збереження вимкнених інструментів (settings key tool_broker.disabled_tools).</summary>
    public void AttachPersistence(Func<IReadOnlyList<string>> loadDisabled, Action<IReadOnlyList<string>> saveDisabled)
    {
        _loadDisabled = loadDisabled;
        _saveDisabled = saveDisabled;
    }

    public void LoadDisabledState()
    {
        if (_loadDisabled is null) return;
        IReadOnlyList<string> ids;
        try { ids = _loadDisabled(); }
        catch { return; }
        lock (_sync)
        {
            _disabled.Clear();
            foreach (var id in ids)
                if (!string.IsNullOrWhiteSpace(id) && _tools.ContainsKey(id))
                    _disabled.Add(id);
        }
    }

    public void Register(ITool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var d = tool.Descriptor ?? throw new ArgumentException("Інструмент без опису.", nameof(tool));
        var id = (d.ToolId ?? "").Trim();
        if (id.Length == 0)
            throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
                "Інструмент не має Tool ID.", ErrorSeverity.High, false);
        if (string.IsNullOrWhiteSpace(d.Name))
            throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
                $"Інструмент '{id}' не має назви.", ErrorSeverity.High, false,
                new Dictionary<string, string> { ["toolId"] = id });
        if (!ToolRiskLevels.IsKnown(d.RiskLevel))
            throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
                $"Інструмент '{id}' має невідомий рівень ризику '{d.RiskLevel}'.", ErrorSeverity.High, false,
                new Dictionary<string, string> { ["toolId"] = id });
        if (!Categories.IsKnown(d.Category))
            throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
                $"Інструмент '{id}' має невідому категорію '{d.Category}'.", ErrorSeverity.High, false,
                new Dictionary<string, string> { ["toolId"] = id });
        if (!PermissionScopes.All.Contains(d.Permission, StringComparer.Ordinal))
            throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
                $"Інструмент '{id}' має невідомий дозвіл '{d.Permission}'.", ErrorSeverity.High, false,
                new Dictionary<string, string> { ["toolId"] = id });

        lock (_sync)
        {
            if (_tools.ContainsKey(id))
                throw NomadException.Create(NomadErrorCodes.ToolDuplicate, ErrorCategory.Tool,
                    $"Інструмент '{id}' уже зареєстровано: повторна реєстрація заборонена.", ErrorSeverity.High, false,
                    new Dictionary<string, string> { ["toolId"] = id });
            _tools[id] = tool;
            _order.Add(id);
        }

        Audit?.Record(ToolEvents.Registered, status: ToolAvailability.Available, toolId: id, riskLevel: d.RiskLevel,
            details: $"category={d.Category} version={d.Version}");
        Log?.Info("tool-broker", $"Інструмент зареєстровано: {id} (ризик {d.RiskLevel}, категорія {d.Category}, v{d.Version}).");
    }

    public ITool? Get(string? toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId)) return null;
        lock (_sync)
            return _tools.TryGetValue(toolId.Trim(), out var tool) ? tool : null;
    }

    public bool Exists(string? toolId) => Get(toolId) is not null;

    public IReadOnlyList<ToolDescriptor> List(ToolFilter? filter = null)
    {
        lock (_sync)
        {
            return _order
                .Select(id => Describe(id, _tools[id]))
                .Where(d => Matches(d, filter))
                .ToList();
        }
    }

    public IReadOnlyList<ToolDescriptor> Search(string? query, ToolFilter? filter = null)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return List(filter);
        lock (_sync)
        {
            return _order
                .Select(id => Describe(id, _tools[id]))
                .Where(d => Matches(d, filter))
                .Where(d => d.ToolId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            d.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            d.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            d.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            d.Capabilities.Any(c => c.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    public IReadOnlyList<string> GetCapabilities(string toolId) => Get(toolId)?.Descriptor.Capabilities ?? Array.Empty<string>();

    public string GetAvailability(string toolId)
    {
        var tool = Get(toolId);
        if (tool is null) return ToolAvailability.Unavailable;
        return ComputeAvailability(toolId, tool);
    }

    /// <summary>
    /// Доступність: DISABLED (вимкнено) → UNAVAILABLE (хост/провайдер/платформа) → BLOCKED (політика) → AVAILABLE.
    /// </summary>
    private string ComputeAvailability(string id, ITool tool)
    {
        if (!IsEnabled(id)) return ToolAvailability.Disabled;
        bool hostAvailable;
        try { hostAvailable = tool.IsAvailable; }
        catch { hostAvailable = false; }
        if (!hostAvailable) return ToolAvailability.Unavailable;
        var descriptor = tool.Descriptor;
        if (Providers is not null && !Providers.IsProviderAvailable(descriptor.ProviderId)) return ToolAvailability.Unavailable;
        if (PolicyBlock is not null)
        {
            try { if (PolicyBlock(descriptor)) return ToolAvailability.Blocked; }
            catch { return ToolAvailability.Unavailable; }
        }
        return ToolAvailability.Available;
    }

    public bool Enable(string toolId) => SetEnabled(toolId, true);

    public bool Disable(string toolId) => SetEnabled(toolId, false);

    public bool IsEnabled(string toolId)
    {
        lock (_sync)
            return _tools.ContainsKey(toolId) && !_disabled.Contains(toolId);
    }

    private bool SetEnabled(string toolId, bool enabled)
    {
        var id = (toolId ?? "").Trim();
        ITool? tool;
        bool changed;
        lock (_sync)
        {
            if (!_tools.TryGetValue(id, out tool)) return false;
            changed = enabled ? _disabled.Remove(id) : _disabled.Add(id);
        }
        if (!changed) return true;

        var ids = DisabledIds();
        try { _saveDisabled?.Invoke(ids); }
        catch (Exception ex) { Log?.Warn("tool-broker", $"Не вдалося зберегти стан інструмента '{id}': {ex.Message}"); }

        Audit?.Record(enabled ? ToolEvents.Enabled : ToolEvents.Disabled, status: enabled ? ToolAvailability.Available : ToolAvailability.Disabled,
            toolId: id, riskLevel: tool?.Descriptor.RiskLevel, details: enabled ? "enabled" : "disabled");
        Log?.Info("tool-broker", $"Інструмент {id}: {(enabled ? "увімкнено" : "вимкнено")}.");
        return true;
    }

    private IReadOnlyList<string> DisabledIds()
    {
        lock (_sync) return _disabled.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    private ToolDescriptor Describe(string id, ITool tool)
    {
        var availability = ComputeAvailability(id, tool);
        return tool.Descriptor.WithState(availability != ToolAvailability.Disabled, availability);
    }

    private static bool Matches(ToolDescriptor d, ToolFilter? filter)
    {
        if (filter is null) return true;
        if (!string.IsNullOrWhiteSpace(filter.Category) && !string.Equals(d.Category, filter.Category, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(filter.RiskLevel) && !string.Equals(d.RiskLevel, filter.RiskLevel, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(filter.Availability) && !string.Equals(d.Availability, filter.Availability, StringComparison.OrdinalIgnoreCase))
            return false;
        if (filter.Enabled is bool enabled && d.Enabled != enabled)
            return false;
        return true;
    }
}
