using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nomad.Chat.Web;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Resources;
using Nomad.Core.Storage;

namespace Nomad.Chat.Tools;

/// <summary>
/// TOOL BROKER (ADVANCED-01E): єдина точка виконання інструментів NOMAD.
/// Кожен виклик проходить єдиний pipeline (§14 ТЗ): запит → перевірка існування/доступності/Enabled →
/// валідація параметрів → попередня перевірка ресурсів → рівень ризику → детермінована політика дозволів →
/// підтвердження (рівень B) → повторна перевірка → виконання з тайм-аутом, скасуванням і лімітом
/// одночасності → перевірка результату → журнал → Tool Result → подія для Orchestrator/Task Planner.
/// </summary>
public sealed class ToolBrokerService : IToolBroker, IDisposable
{
    public const string LogSource = "tool-broker";
    private const string DisabledToolsSettingKey = "tool_broker.disabled_tools";

    private readonly NomadPaths _paths;
    private readonly NomadConfig _config;
    private readonly INomadLog _log;
    private readonly NomadDatabase _db;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<SystemSnapshot>? _snapshotProvider;
    private readonly ToolWorkspace _workspace;
    private readonly SemaphoreSlim _gate;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _activeSync = new();
    private readonly Dictionary<string, CancellationTokenSource> _active = new(StringComparer.Ordinal);
    private bool _disposed;

    public ToolRegistry Registry { get; }
    public ToolProviderRegistry Providers { get; } = new();
    public IToolPermissionPolicy Policy { get; }
    public IToolValidator Validator { get; }
    public ToolApprovalService Approvals { get; }
    public ToolAuditService Audit { get; }
    /// <summary>ADVANCED-01G.1/01G.2: веб-модуль — mock-каркас типово; реальний HTTP-транспорт (BL-83 pinning) лише за provider=http + allowNetwork=true.</summary>
    public WebModule Web { get; }
    public Nomad.Chat.Web.Browser.BrowserEngine Browser { get; }

    /// <summary>Викликається після кожного завершеного (термінального) виконання — для Task Planner та інтеграцій.</summary>
    public event Action<ToolResult>? ExecutionCompleted;

    public ToolBrokerService(NomadDatabase database, NomadPaths paths, NomadConfig config, INomadLog log,
        Func<SystemSnapshot>? snapshot = null, Func<DateTimeOffset>? clock = null, ToolRegistry? registry = null,
        bool registerBuiltIns = true)
    {
        _db = database;
        _paths = paths;
        _config = config;
        _log = log;
        _snapshotProvider = snapshot;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _workspace = ToolWorkspace.FromConfig(paths, config);
        // ADVANCED-01G.1: веб-модуль створюється разом із брокером (конфігурація web.*, журнал, події).
        Web = new WebModule(config, log, database, _clock, root: paths.Root);
        Browser = new Nomad.Chat.Web.Browser.BrowserEngine(Web);

        Registry = registry ?? new ToolRegistry();
        Registry.Log = log;
        Audit = new ToolAuditService(database, log, _clock);
        Registry.Audit = Audit;
        Approvals = new ToolApprovalService(database, _clock);
        Policy = new ToolPermissionPolicy(config);
        Validator = new ToolValidator();
        Registry.Providers = Providers;
        Registry.PolicyBlock = descriptor => !Policy.Evaluate(descriptor, new ToolRequest { ToolId = descriptor.ToolId }).Allowed;

        Registry.AttachPersistence(LoadDisabledTools, SaveDisabledTools);
        if (registerBuiltIns) RegisterBuiltIns();
        Registry.LoadDisabledState();

        var maxConcurrent = Math.Max(1, config.ToolBroker.MaxConcurrentExecutions);
        _gate = new SemaphoreSlim(maxConcurrent, maxConcurrent);
    }

    public ToolWorkspace Workspace => _workspace;

    // Wave 3: лише читання незмінних шляхів/конфігурації для наявних безпечних механізмів (кошик NOMAD).
    public NomadPaths Paths => _paths;

    public NomadConfig Config => _config;

    private void RegisterBuiltIns()
    {
        foreach (var tool in new ITool[]
                 {
                     new SystemInfoTool(), new SystemResourcesTool(), new SystemTimeTool(), new NomadInfoTool(),
                     new ToolsListTool(), new ToolsDescribeTool(), new ToolsCapabilitiesTool(),
                     new FilesystemInfoTool(), new FilesystemListTool(), new FilesystemReadTextTool(), new FilesystemWriteTextTool(),
                     // ADVANCED-01F: Filesystem Engine
                     new FilesystemExistsTool(), new FilesystemStatTool(), new FilesystemTreeTool(), new FilesystemSearchTool(),
                     new FilesystemHashTool(), new FilesystemMkdirTool(), new FilesystemCopyTool(), new FilesystemMoveTool(),
                     new FilesystemRenameTool(), new FilesystemTrashTool(), new FilesystemRestoreTool(), new FilesystemTrashListTool(),
                     new FilesystemCompareTool(), new FilesystemDuplicatesTool(),
                     // ADVANCED-01F: Archive Engine
                     new ArchiveCapabilitiesTool(), new ArchiveInfoTool(), new ArchiveListTool(), new ArchiveTestTool(),
                     new ArchiveCreateTool(), new ArchiveExtractTool(), new ArchiveExtractSelectedTool(),
                     // ADVANCED-01G.1: Web Search & Browser Foundation (каркас: web.status, web.search, web.fetch; mock)
                     new WebStatusTool(), new WebSearchTool(), new WebFetchTool(),
                     new KnowledgeSearchTool(), new KnowledgeOpenTool()
                 })
        {
            Registry.Register(tool);
        }
    }

    /// <summary>
    /// Доповнення Perception Readiness (§5, §17): програмна реєстрація провайдера та його інструментів.
    /// Провайдер не отримує жодних додаткових дозволів: кожен його інструмент проходить ту саму політику,
    /// валідацію й журналювання. Тестові провайдери реєструються лише в ізольованих тестах, не в production.
    /// </summary>
    public void RegisterProvider(IToolProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var descriptor = provider.Descriptor ?? throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
            "Провайдер інструментів не має опису.", ErrorSeverity.High, false);
        var tools = provider.GetTools() ?? Array.Empty<ITool>();
        // Валідація виконується ДО реєстрації: провайдер і його інструменти додаються атомарно.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            if (tool is null)
                throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
                    $"Провайдер '{descriptor.ProviderId}' повернув порожній інструмент.", ErrorSeverity.High, false);
            var d = tool.Descriptor;
            if (string.IsNullOrWhiteSpace(d.ProviderId) ||
                !string.Equals(d.ProviderId, descriptor.ProviderId, StringComparison.Ordinal))
                throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
                    $"Інструмент '{d.ToolId}' провайдера '{descriptor.ProviderId}' має невідповідний ProviderId.", ErrorSeverity.High, false);
            if (!seen.Add(d.ToolId) || Registry.Exists(d.ToolId))
                throw NomadException.Create(NomadErrorCodes.ToolDuplicate, ErrorCategory.Tool,
                    $"Інструмент '{d.ToolId}' провайдера '{descriptor.ProviderId}' уже зареєстровано: повторна реєстрація заборонена.",
                    ErrorSeverity.High, false, new Dictionary<string, string> { ["toolId"] = d.ToolId });
        }
        Providers.Register(provider);
        foreach (var tool in tools) Registry.Register(tool);
        Audit.Record(ToolEvents.ProviderRegistered, status: descriptor.Status, details: $"provider={descriptor.ProviderId} tools={tools.Count}");
        _log.Info(LogSource, $"Провайдера інструментів зареєстровано: {descriptor.ProviderId} (статус {descriptor.Status}, інструментів {tools.Count}).");
    }

    // ==================== публічний API ====================

    public async Task<ToolResult> ExecuteAsync(ToolRequestInput input, CancellationToken cancellationToken = default)
    {
        var now = _clock();
        var toolId = (input?.ToolId ?? "").Trim();
        var parameters = ToolParameters.Clone(input?.Parameters);
        var source = ToolRequestSources.Normalize(input?.Source);
        var record = new ToolRequestRecord
        {
            RequestId = NewRequestId(),
            ToolId = toolId,
            Parameters = parameters,
            ParametersHash = ToolParameters.Hash(parameters),
            Source = source,
            Status = ToolExecutionStatuses.Created,
            CreatedAt = now,
            UpdatedAt = now,
            PlanId = NullIfEmpty(input?.PlanId),
            StepId = NullIfEmpty(input?.StepId),
            ConversationId = NullIfEmpty(input?.ConversationId),
            SessionId = NullIfEmpty(input?.SessionId),
            UserContext = input?.UserContext ?? ""
        };
        InsertRequest(record);
        Audit.Record(ToolEvents.RequestCreated, record, status: ToolExecutionStatuses.Created);

        if (!_config.ToolBroker.Enabled)
            return Finalize(record, ToolExecutionStatuses.Denied, ToolErrorCodes.ToolDisabled,
                "Tool Broker вимкнено конфігурацією (toolBroker.enabled=false).");

        // 3–5. Існування, доступність, стан Enabled.
        var tool = Registry.Get(toolId);
        if (tool is null)
            return Finalize(record, ToolExecutionStatuses.Failed, ToolErrorCodes.ToolNotFound,
                $"Інструмент '{toolId}' не знайдено серед зареєстрованих.");

        var descriptor = tool.Descriptor;
        record.RiskLevel = descriptor.RiskLevel;
        record.PermissionLevel = descriptor.RiskLevel;
        record.RequiredPermission = descriptor.Permission;

        if (!Registry.IsEnabled(toolId))
            return Finalize(record, ToolExecutionStatuses.Denied, ToolErrorCodes.ToolDisabled,
                $"Інструмент '{toolId}' вимкнено (disabled).");
        var request = ToRequest(record);
        var availability = Registry.GetAvailability(toolId);
        if (availability == ToolAvailability.Blocked)
        {
            var blocked = Policy.Evaluate(descriptor, request);
            return Finalize(record, ToolExecutionStatuses.Denied, blocked.ReasonCode ?? ToolErrorCodes.PermissionDenied,
                blocked.Message, permissionDecision: blocked.Decision);
        }
        if (availability != ToolAvailability.Available)
            return Finalize(record, ToolExecutionStatuses.Failed, ToolErrorCodes.ToolUnavailable,
                $"Інструмент '{toolId}' недоступний на цьому хості.");

        var context = CreateContext();

        // 6. Перевірка параметрів (схема + додаткова перевірка інструмента).
        record.Status = ToolExecutionStatuses.Validating;
        record.UpdatedAt = _clock();
        UpdateRequest(record);
        Audit.Record(ToolEvents.ValidationStarted, record, status: ToolExecutionStatuses.Validating);

        var validation = Validator.Validate(descriptor, parameters);
        if (validation.Ok)
        {
            try { validation = tool.Validate(request, context); }
            catch (Exception ex)
            {
                validation = ToolValidationResult.Fail(ToolErrorCodes.ValidationFailed,
                    "Помилка перевірки параметрів інструмента.", ex.GetType().Name + ": " + ex.Message);
            }
        }
        if (!validation.Ok)
        {
            Audit.Record(ToolEvents.ValidationFailed, record, status: ToolExecutionStatuses.Failed,
                errorCode: validation.ErrorCode, details: "validation_failed");
            return Finalize(record, ToolExecutionStatuses.Failed, validation.ErrorCode ?? ToolErrorCodes.InvalidParameters,
                validation.Message, details: validation.Errors is { Count: > 0 } ? string.Join("; ", validation.Errors) : null,
                permissionDecision: null, audit: false);
        }
        record.Status = ToolExecutionStatuses.Validated;
        record.UpdatedAt = _clock();
        UpdateRequest(record);

        // 7. Перевірка дозволених ресурсів (шлях, існування, розмір) до запиту підтвердження.
        ToolPrecheckResult precheck;
        try { precheck = tool.Precheck(request, context); }
        catch (Exception ex)
        {
            precheck = ToolPrecheckResult.Fail(ToolErrorCodes.InternalError, "Помилка попередньої перевірки ресурсів.", false);
            _log.Warn(LogSource, $"Помилка precheck інструмента {toolId}: {ex.GetType().Name}.", new Dictionary<string, string> { ["requestId"] = record.RequestId });
        }
        if (!precheck.Ok)
            return Finalize(record, precheck.Denied ? ToolExecutionStatuses.Denied : ToolExecutionStatuses.Failed,
                precheck.ErrorCode ?? ToolErrorCodes.ValidationFailed, precheck.Message);

        // 7.5. Доповнення Perception Readiness (§14): перевірка орієнтовних вимог до RAM до запуску
        // ресурсоємного інструмента (резерв RAM NOMAD зберігається; GPU-залежні блокує політика).
        var resourceError = CheckResourceRequirements(descriptor);
        if (resourceError is not null)
            return Finalize(record, ToolExecutionStatuses.Failed, ToolErrorCodes.ResourceLimitExceeded, resourceError);

        // 8–9. Рівень ризику визначено описом; політика дозволів — детермінована.
        var decision = Policy.Evaluate(descriptor, request);
        if (!decision.Allowed)
            return Finalize(record, ToolExecutionStatuses.Denied, decision.ReasonCode ?? ToolErrorCodes.PermissionDenied,
                decision.Message, permissionDecision: decision.Decision);

        // 10. Підтвердження користувача (рівень B).
        if (decision.Decision == ToolPermissionDecisions.RequireApproval)
        {
            var ttl = TimeSpan.FromSeconds(Math.Max(10, _config.ToolBroker.ApprovalTimeoutSeconds));
            var approval = Approvals.CreatePending(record, _clock(), ttl);
            record.ApprovalId = approval.Id;
            record.ApprovalStatus = ToolApprovalStatuses.Pending;
            record.ApprovalExpiresAt = approval.ExpiresAt;
            record.Status = ToolExecutionStatuses.WaitingApproval;
            record.Message = "Потрібне підтвердження користувача.";
            record.UpdatedAt = _clock();
            UpdateRequest(record);
            Audit.Record(ToolEvents.ApprovalRequested, record, status: ToolExecutionStatuses.WaitingApproval,
                approvalId: approval.Id, permissionDecision: decision.Decision, details: $"risk={descriptor.RiskLevel}");
            return BuildResult(record, BuildApprovalInfo(descriptor, record, approval, precheck.Target));
        }
        if (decision.Decision == ToolPermissionDecisions.RequireStrongApproval)
            return Finalize(record, ToolExecutionStatuses.Denied, ToolErrorCodes.PermissionDenied,
                "Операції рівня C не виконуються на етапі ADVANCED-01E.");

        // 11. Повторна перевірка виконується безпосередньо перед запуском: інструмент сам повторно
        // перевіряє шляхи/ресурси (TOCTOU), а для рівня B ApproveAsync повторює валідацію, precheck і політику.

        // 12–17. Виконання, контроль часу, результат, журнал.
        return await RunExecutionAsync(record, tool, descriptor, request, context, decision, cancellationToken);
    }

    public async Task<ToolResult> ApproveAsync(string requestId, string? note = null, JsonObject? changedParameters = null,
        CancellationToken cancellationToken = default)
    {
        var record = FindRequestOrThrow(requestId);
        ExpireOverdue(_clock());
        record = FindRequest(record.RequestId) ?? record;

        if (record.Status != ToolExecutionStatuses.WaitingApproval)
        {
            // Прострочений запит уже закритий ExpireOverdue: повертаємо точний код APPROVAL_EXPIRED.
            if (record.ApprovalStatus == ToolApprovalStatuses.Expired || record.ErrorCode == ToolErrorCodes.ApprovalExpired)
                return WithError(record, ToolErrorCodes.ApprovalExpired, "Термін дії підтвердження минув. Створіть новий запит.");
            return WithError(record, ToolErrorCodes.ApprovalInvalid,
                $"Запит {record.RequestId} не очікує підтвердження (поточний статус: {record.Status}).");
        }

        var approval = Approvals.Get(record.ApprovalId) ?? Approvals.FindByRequest(record.RequestId);
        if (approval is null)
            return DenyInvalidApproval(record, null, ToolErrorCodes.ApprovalInvalid,
                "Підтвердження для запиту не знайдено. Створіть новий запит.");

        var now = _clock();
        if (approval.Status == ToolApprovalStatuses.Expired || approval.ExpiresAt <= now)
        {
            if (approval.Status == ToolApprovalStatuses.Pending) Approvals.MarkExpired(approval.Id, now);
            return DenyInvalidApproval(record, approval.Id, ToolErrorCodes.ApprovalExpired,
                "Термін дії підтвердження минув. Створіть новий запит.", markApproval: false);
        }
        if (approval.Status != ToolApprovalStatuses.Pending)
            return WithError(record, ToolErrorCodes.ApprovalInvalid,
                $"Підтвердження вже вирішено (статус: {approval.Status}); повторне виконання не допускається.");

        // Прив'язка підтвердження: конкретний Tool ID, Request ID, параметри.
        if (!string.Equals(approval.ToolId, record.ToolId, StringComparison.Ordinal) ||
            !string.Equals(approval.RequestId, record.RequestId, StringComparison.Ordinal) ||
            !string.Equals(approval.ParametersHash, record.ParametersHash, StringComparison.Ordinal))
            return DenyInvalidApproval(record, approval.Id, ToolErrorCodes.ApprovalInvalid,
                "Підтвердження не відповідає запиту (інструмент або параметри змінилися). Створіть новий запит.");

        if (changedParameters is not null)
        {
            var newHash = ToolParameters.Hash(changedParameters);
            if (!string.Equals(newHash, record.ParametersHash, StringComparison.Ordinal))
                return DenyInvalidApproval(record, approval.Id, ToolErrorCodes.ApprovalInvalid,
                    "Параметри запиту змінилися після підтвердження — попереднє підтвердження недійсне. Створіть новий запит.");
        }

        // Повторна перевірка перед виконанням (інструмент міг бути вимкнений, файл — з'явитися тощо).
        var tool = Registry.Get(record.ToolId);
        if (tool is null)
            return DenyInvalidApproval(record, approval.Id, ToolErrorCodes.ToolNotFound, $"Інструмент '{record.ToolId}' більше не зареєстровано.");
        var descriptor = tool.Descriptor;
        record.RiskLevel = descriptor.RiskLevel;
        record.PermissionLevel = descriptor.RiskLevel;
        record.RequiredPermission = descriptor.Permission;
        if (!Registry.IsEnabled(record.ToolId))
            return DenyInvalidApproval(record, approval.Id, ToolErrorCodes.ToolDisabled, $"Інструмент '{record.ToolId}' вимкнено.");
        var request = ToRequest(record);
        var availability = Registry.GetAvailability(record.ToolId);
        if (availability == ToolAvailability.Blocked)
        {
            var blocked = Policy.Evaluate(descriptor, request);
            return DenyInvalidApproval(record, approval.Id, blocked.ReasonCode ?? ToolErrorCodes.PermissionDenied, blocked.Message);
        }
        if (availability != ToolAvailability.Available)
            return DenyInvalidApproval(record, approval.Id, ToolErrorCodes.ToolUnavailable, $"Інструмент '{record.ToolId}' недоступний.");

        var context = CreateContext();
        var validation = Validator.Validate(descriptor, record.Parameters);
        if (validation.Ok)
        {
            try { validation = tool.Validate(request, context); }
            catch (Exception ex) { validation = ToolValidationResult.Fail(ToolErrorCodes.ValidationFailed, "Помилка перевірки параметрів.", ex.GetType().Name + ": " + ex.Message); }
        }
        if (!validation.Ok)
            return DenyInvalidApproval(record, approval.Id, validation.ErrorCode ?? ToolErrorCodes.InvalidParameters, validation.Message, markApproval: true);

        ToolPrecheckResult precheck;
        try { precheck = tool.Precheck(request, context); }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Помилка precheck інструмента {record.ToolId}: {ex.GetType().Name}.", new Dictionary<string, string> { ["requestId"] = record.RequestId });
            precheck = ToolPrecheckResult.Fail(ToolErrorCodes.InternalError, "Помилка попередньої перевірки ресурсів.", false);
        }
        if (!precheck.Ok)
            return DenyInvalidApproval(record, approval.Id, precheck.ErrorCode ?? ToolErrorCodes.ValidationFailed, precheck.Message,
                markApproval: true, denied: precheck.Denied);

        var resourceError = CheckResourceRequirements(descriptor);
        if (resourceError is not null)
            return DenyInvalidApproval(record, approval.Id, ToolErrorCodes.ResourceLimitExceeded, resourceError, markApproval: true, denied: false);

        var decision = Policy.Evaluate(descriptor, request);
        if (!decision.Allowed)
            return DenyInvalidApproval(record, approval.Id, decision.ReasonCode ?? ToolErrorCodes.PermissionDenied, decision.Message, markApproval: true);

        if (!Approvals.MarkApproved(approval.Id, "user", note, now))
            return WithError(record, ToolErrorCodes.ApprovalInvalid, "Підтвердження вже вирішено; повторне виконання не допускається.");

        record.ApprovalStatus = ToolApprovalStatuses.Approved;
        record.ApprovedAt = now;
        record.DecidedAt = now;
        record.DecisionNote = (note ?? "").Trim();
        record.Status = ToolExecutionStatuses.Approved;
        record.UpdatedAt = now;
        UpdateRequest(record);
        Audit.Record(ToolEvents.Approved, record, status: ToolExecutionStatuses.Approved, approvalId: approval.Id,
            permissionDecision: decision.Decision, details: "approved_by_user");

        return await RunExecutionAsync(record, tool, descriptor, request, context, decision, cancellationToken);
    }

    public Task<ToolResult> RejectAsync(string requestId, string? note = null)
    {
        var record = FindRequestOrThrow(requestId);
        ExpireOverdue(_clock());
        record = FindRequest(record.RequestId) ?? record;

        if (record.Status != ToolExecutionStatuses.WaitingApproval)
            return Task.FromResult(WithError(record, ToolErrorCodes.ApprovalInvalid,
                $"Запит {record.RequestId} не очікує підтвердження (поточний статус: {record.Status})."));

        var approval = Approvals.Get(record.ApprovalId) ?? Approvals.FindByRequest(record.RequestId);
        var now = _clock();
        if (approval is not null && (approval.Status == ToolApprovalStatuses.Expired || approval.ExpiresAt <= now))
        {
            if (approval.Status == ToolApprovalStatuses.Pending) Approvals.MarkExpired(approval.Id, now);
            return Task.FromResult(DenyInvalidApproval(record, approval.Id, ToolErrorCodes.ApprovalExpired,
                "Термін дії підтвердження минув. Запит закрито.", markApproval: false));
        }
        if (approval is not null) Approvals.MarkRejected(approval.Id, "user", note, now);

        record.ApprovalStatus = ToolApprovalStatuses.Rejected;
        record.Status = ToolExecutionStatuses.Rejected;
        record.Success = false;
        record.ErrorCode = ToolErrorCodes.ApprovalRejected;
        record.Message = "Користувач відхилив виконання інструмента. Дію не виконано.";
        record.DecidedAt = now;
        record.DecisionNote = (note ?? "").Trim();
        record.CompletedAt = now;
        record.UpdatedAt = now;
        UpdateRequest(record);
        Audit.Record(ToolEvents.Rejected, record, status: ToolExecutionStatuses.Rejected,
            errorCode: ToolErrorCodes.ApprovalRejected, approvalId: approval?.Id, permissionDecision: "REJECTED_BY_USER");
        var result = BuildResult(record);
        RaiseCompleted(result);
        return Task.FromResult(result);
    }

    public async Task<ToolResult> CancelAsync(string requestId)
    {
        var record = FindRequestOrThrow(requestId);
        ExpireOverdue(_clock());
        record = FindRequest(record.RequestId) ?? record;
        var now = _clock();

        if (record.Status == ToolExecutionStatuses.WaitingApproval)
        {
            var approval = Approvals.Get(record.ApprovalId) ?? Approvals.FindByRequest(record.RequestId);
            if (approval is not null && approval.Status == ToolApprovalStatuses.Pending)
                Approvals.MarkCancelled(approval.Id, "user", "cancelled", now);
            record.ApprovalStatus = ToolApprovalStatuses.Cancelled;
            record.Status = ToolExecutionStatuses.Cancelled;
            record.Success = false;
            record.ErrorCode = ToolErrorCodes.ExecutionCancelled;
            record.Message = "Запит скасовано користувачем. Дію не виконано.";
            record.DecidedAt = now;
            record.CompletedAt = now;
            record.UpdatedAt = now;
            UpdateRequest(record);
            Audit.Record(ToolEvents.Cancelled, record, status: ToolExecutionStatuses.Cancelled,
                errorCode: ToolErrorCodes.ExecutionCancelled, approvalId: approval?.Id, permissionDecision: "CANCELLED_BY_USER");
            var cancelled = BuildResult(record);
            RaiseCompleted(cancelled);
            return cancelled;
        }

        if (record.Status is ToolExecutionStatuses.Queued or ToolExecutionStatuses.Running or ToolExecutionStatuses.Approved)
        {
            lock (_activeSync)
            {
                if (_active.TryGetValue(record.RequestId, out var cts))
                {
                    try { cts.Cancel(); } catch { /* ignore */ }
                }
            }
            // Чекаємо, поки виконання завершиться контрольовано (CANCELLED/TIMED_OUT/SUCCEEDED).
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(40);
                var fresh = FindRequest(record.RequestId);
                if (fresh is not null && fresh.IsTerminal) return BuildResult(fresh);
            }
            var current = FindRequest(record.RequestId) ?? record;
            return WithError(current, ToolErrorCodes.ExecutionCancelled,
                "Скасування надіслано, але інструмент ще не підтвердив завершення. Перевірте статус запиту пізніше.");
        }

        return WithError(record, ToolErrorCodes.ApprovalInvalid, $"Запит уже завершено (статус: {record.Status}).");
    }

    public ToolRequestRecord? GetRequest(string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return null;
        var id = requestId.Trim();
        using var cn = _db.OpenConnection();
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = SelectRequestSql + " WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            if (reader.Read()) return ReadRequest(reader);
        }
        // Пошук за префіксом (зручно для CLI), лише якщо збіг однозначний.
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = SelectRequestSql + " WHERE id LIKE $prefix ORDER BY created_at DESC LIMIT 3;";
            cmd.Parameters.AddWithValue("$prefix", id + "%");
            var matches = new List<ToolRequestRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) matches.Add(ReadRequest(reader));
            return matches.Count == 1 ? matches[0] : null;
        }
    }

    public IReadOnlyList<ToolRequestRecord> ListRequests(string? status = null, string? toolId = null, string? source = null,
        string? riskLevel = null, string? date = null, int limit = 100)
    {
        ExpireOverdue(_clock());
        var take = Math.Clamp(limit, 1, 500);
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            var where = new List<string>();
            if (!string.IsNullOrWhiteSpace(status)) where.Add("status = $status");
            if (!string.IsNullOrWhiteSpace(toolId)) where.Add("tool_id = $toolId");
            if (!string.IsNullOrWhiteSpace(source)) where.Add("source = $source");
            if (!string.IsNullOrWhiteSpace(riskLevel)) where.Add("risk_level = $risk");
            if (!string.IsNullOrWhiteSpace(date)) where.Add("created_at LIKE $date");
            cmd.CommandText = SelectRequestSql + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
                              " ORDER BY created_at DESC, id DESC LIMIT $limit;";
            if (!string.IsNullOrWhiteSpace(status)) cmd.Parameters.AddWithValue("$status", status!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(toolId)) cmd.Parameters.AddWithValue("$toolId", toolId!.Trim());
            if (!string.IsNullOrWhiteSpace(source)) cmd.Parameters.AddWithValue("$source", source!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(riskLevel)) cmd.Parameters.AddWithValue("$risk", riskLevel!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(date)) cmd.Parameters.AddWithValue("$date", date!.Trim() + "%");
            cmd.Parameters.AddWithValue("$limit", take);
            var list = new List<ToolRequestRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadRequest(reader));
            return list;
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Не вдалося прочитати запити Tool Broker: {ex.Message}");
            return Array.Empty<ToolRequestRecord>();
        }
    }

    public IReadOnlyList<ToolRequestRecord> ListPendingApprovals(string? conversationId = null)
    {
        ExpireOverdue(_clock());
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = SelectRequestSql +
                              " WHERE status = 'WAITING_APPROVAL'" +
                              (string.IsNullOrWhiteSpace(conversationId) ? "" : " AND conversation_id = $conv") +
                              " ORDER BY created_at DESC LIMIT 100;";
            if (!string.IsNullOrWhiteSpace(conversationId)) cmd.Parameters.AddWithValue("$conv", conversationId!.Trim());
            var list = new List<ToolRequestRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadRequest(reader));
            return list;
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Не вдалося прочитати очікувані підтвердження: {ex.Message}");
            return Array.Empty<ToolRequestRecord>();
        }
    }

    public ToolRequestRecord? FindPendingApprovalForConversation(string? conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId)) return null;
        return ListPendingApprovals(conversationId).FirstOrDefault();
    }

    public IReadOnlyList<ToolExecutionLogEntry> GetHistory(string? toolId = null, string? status = null, string? source = null,
        string? riskLevel = null, string? date = null, int limit = 50) =>
        Audit.History(toolId, status, source, riskLevel, date, limit);

    public ToolBrokerStatus GetStatus()
    {
        ExpireOverdue(_clock());
        var all = Registry.List();
        int pending = 0, total = 0, succeeded = 0, failed = 0, denied = 0;
        try
        {
            using var cn = _db.OpenConnection();
            using (var cmd = cn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT
                      SUM(CASE WHEN status = 'WAITING_APPROVAL' THEN 1 ELSE 0 END),
                      COUNT(*),
                      SUM(CASE WHEN status = 'SUCCEEDED' THEN 1 ELSE 0 END),
                      SUM(CASE WHEN status IN ('FAILED','TIMED_OUT') THEN 1 ELSE 0 END),
                      SUM(CASE WHEN status IN ('DENIED','REJECTED','CANCELLED') THEN 1 ELSE 0 END)
                    FROM tool_requests;
                    """;
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    pending = reader.IsDBNull(0) ? 0 : Convert.ToInt32(reader.GetValue(0));
                    total = reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetValue(1));
                    succeeded = reader.IsDBNull(2) ? 0 : Convert.ToInt32(reader.GetValue(2));
                    failed = reader.IsDBNull(3) ? 0 : Convert.ToInt32(reader.GetValue(3));
                    denied = reader.IsDBNull(4) ? 0 : Convert.ToInt32(reader.GetValue(4));
                }
            }
        }
        catch
        {
            // статус не повинен падати через лічильники
        }
        var enabled = _config.ToolBroker.Enabled;
        IReadOnlyList<ToolCapabilityStatusInfo> caps;
        try { caps = GetCapabilities(); }
        catch { caps = Array.Empty<ToolCapabilityStatusInfo>(); }
        return new ToolBrokerStatus
        {
            Component = "tools",
            Status = enabled ? "READY" : "DISABLED",
            Detail = enabled
                ? $"Зареєстровано інструментів: {all.Count} (увімкнено {all.Count(d => d.Enabled)}); очікують підтвердження: {pending}."
                : "Tool Broker вимкнено конфігурацією (toolBroker.enabled=false).",
            Enabled = enabled,
            ToolsRegistered = all.Count,
            ToolsEnabled = all.Count(d => d.Enabled),
            PendingApprovals = pending,
            RequestsTotal = total,
            RequestsSucceeded = succeeded,
            RequestsFailed = failed,
            RequestsDenied = denied,
            HistoryEntries = Audit.Count(),
            DefaultTimeoutMs = _config.ToolBroker.DefaultTimeoutMs,
            MaxConcurrentExecutions = _config.ToolBroker.MaxConcurrentExecutions,
            MaxTextFileSizeBytes = _config.ToolBroker.MaxTextFileSizeBytes,
            MaxResultItems = _config.ToolBroker.MaxResultItems,
            WorkspaceDir = _workspace.DisplayRelative(_workspace.Root),
            RequireApprovalForWrites = _config.ToolBroker.RequireApprovalForWrites,
            AllowShell = _config.ToolBroker.AllowShell,
            AllowExternalExecutables = _config.ToolBroker.AllowExternalExecutables,
            AllowNetwork = _config.ToolBroker.AllowNetwork,
            AllowPerception = _config.ToolBroker.AllowPerception,
            ProvidersRegistered = Providers.Count,
            CapabilitiesTotal = caps.Count,
            CapabilitiesAvailable = caps.Count(c => c.Available),
            CapabilitiesBlocked = caps.Count(c => c.Blocked),
            CapabilitiesPlanned = caps.Count(c => c.Status == ToolCapabilityStatuses.Planned),
            Categories = Registry.Categories.Names
        };
    }

    /// <summary>
    /// Доповнення Perception Readiness (§4, §17): фактичний стан можливостей.
    /// Запланована можливість без зареєстрованого інструмента лишається PLANNED; політико-заборонений інструмент — BLOCKED.
    /// </summary>
    public IReadOnlyList<ToolCapabilityStatusInfo> GetCapabilities()
    {
        var active = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT tool_id FROM tool_requests WHERE status IN ('RUNNING','QUEUED');";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                if (!reader.IsDBNull(0)) active.Add(reader.GetString(0));
        }
        catch
        {
            // стан активності не має валити статус можливостей
        }
        return ToolCapabilityCatalog.Evaluate(Registry, Providers, Policy, active.Contains);
    }

    public IReadOnlyList<ToolProviderDescriptor> ListProviders() => Providers.List();

    // ==================== виконання ====================

    /// <summary>Перевіряє орієнтовні вимоги до RAM (оцінка з опису) з урахуванням резерву RAM NOMAD.</summary>
    private string? CheckResourceRequirements(ToolDescriptor descriptor)
    {
        if (descriptor.EstimatedRamMb <= 0) return null;
        SystemSnapshot? snapshot;
        try { snapshot = _snapshotProvider?.Invoke(); }
        catch { snapshot = null; }
        if (snapshot is null || snapshot.TotalRamGb <= 0) return null;
        var reservePercent = ResourcePolicy.EffectiveRamReservePercent(Math.Clamp(_config.Resources.RamReservePercent, 0, 90));
        var reserveMb = snapshot.TotalRamGb * 1024.0 * reservePercent / 100.0;
        var usableMb = snapshot.AvailableRamGb * 1024.0 - reserveMb;
        if (descriptor.EstimatedRamMb > usableMb)
            return $"Недостатньо RAM для інструмента '{descriptor.ToolId}': потрібно ~{descriptor.EstimatedRamMb} МБ, " +
                   $"доступно з урахуванням резерву {Math.Max(0, Math.Round(usableMb))} МБ. Запуск скасовано.";
        return null;
    }

    private async Task<ToolResult> RunExecutionAsync(ToolRequestRecord record, ITool tool, ToolDescriptor descriptor,
        ToolRequest request, ToolExecutionContext context, ToolPermissionDecision decision, CancellationToken cancellationToken)
    {
        var isWrite = descriptor.RiskLevel is ToolRiskLevels.B or ToolRiskLevels.C || descriptor.RequiresApproval;
        var timeoutMs = descriptor.TimeoutMs > 0 ? descriptor.TimeoutMs : _config.ToolBroker.DefaultTimeoutMs;
        timeoutMs = Math.Clamp(timeoutMs, 100, 120000);

        record.Status = ToolExecutionStatuses.Queued;
        record.UpdatedAt = _clock();
        UpdateRequest(record);

        var gateHeld = false;
        var writeHeld = false;
        try
        {
            try
            {
                await _gate.WaitAsync(cancellationToken);
                gateHeld = true;
                if (isWrite)
                {
                    await _writeGate.WaitAsync(cancellationToken);
                    writeHeld = true;
                }
            }
            catch (OperationCanceledException)
            {
                return Finalize(record, ToolExecutionStatuses.Cancelled, ToolErrorCodes.ExecutionCancelled,
                    "Виконання скасовано до запуску.", permissionDecision: decision.Decision);
            }

            var startedAt = _clock();
            record.Status = ToolExecutionStatuses.Running;
            record.StartedAt = startedAt;
            record.UpdatedAt = startedAt;
            UpdateRequest(record);
            Audit.Record(ToolEvents.ExecutionStarted, record, status: ToolExecutionStatuses.Running,
                approvalId: record.ApprovalId, permissionDecision: decision.Decision, details: $"timeoutMs={timeoutMs}");

            using var timeoutCts = new CancellationTokenSource(timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            lock (_activeSync) _active[record.RequestId] = linked;

            var sw = Stopwatch.StartNew();
            ToolExecutionOutcome? outcome = null;
            var timedOut = false;
            var cancelled = false;
            var partial = false;
            Exception? failure = null;
            Task<ToolExecutionOutcome>? task = null;
            try
            {
                task = tool.ExecuteAsync(request, context, linked.Token);
                outcome = await task.WaitAsync(linked.Token);
            }
            catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested)
            {
                timedOut = true;
                partial = ex is ToolPartialException tp && tp.PartialChanges;
            }
            catch (OperationCanceledException ex)
            {
                cancelled = true;
                partial = ex is ToolPartialException tp && tp.PartialChanges;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                sw.Stop();
                lock (_activeSync) _active.Remove(record.RequestId);
                if (task is not null && !task.IsCompleted)
                {
                    // Інструмент не підтримав скасування: спостерігаємо за винятком, щоб не було unobserved task exception.
                    _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                }
            }

            var durationMs = (long)Math.Max(0, sw.ElapsedMilliseconds);
            if (timedOut)
            {
                return Finalize(record, ToolExecutionStatuses.TimedOut, ToolErrorCodes.ExecutionTimeout,
                    $"Інструмент не завершив роботу за {timeoutMs} мс. Час виконання вичерпано.",
                    durationMs: durationMs, partialChanges: partial, permissionDecision: decision.Decision,
                    warning: partial ? "partial_changes_possible" : null);
            }
            if (cancelled)
            {
                return Finalize(record, ToolExecutionStatuses.Cancelled, ToolErrorCodes.ExecutionCancelled,
                    partial ? "Виконання скасовано; можливі часткові зміни." : "Виконання скасовано.",
                    durationMs: durationMs, partialChanges: partial, permissionDecision: decision.Decision,
                    warning: partial ? "partial_changes_possible" : null);
            }
            if (failure is not null || outcome is null)
            {
                return Finalize(record, ToolExecutionStatuses.Failed, ToolErrorCodes.ExecutionFailed,
                    "Помилка виконання інструмента. NOMAD продовжує роботу.",
                    details: failure is null ? "outcome=null" : failure.GetType().Name + ": " + failure.Message,
                    durationMs: durationMs, permissionDecision: decision.Decision);
            }
            if (outcome.Success)
            {
                return Finalize(record, ToolExecutionStatuses.Succeeded, null,
                    string.IsNullOrWhiteSpace(outcome.Message) ? "Операцію виконано." : outcome.Message,
                    data: outcome.Data, durationMs: durationMs, partialChanges: outcome.PartialChanges,
                    permissionDecision: decision.Decision,
                    warning: outcome.PartialChanges ? "partial_changes_possible" : null);
            }
            return Finalize(record, ToolExecutionStatuses.Failed, outcome.ErrorCode ?? ToolErrorCodes.ExecutionFailed,
                string.IsNullOrWhiteSpace(outcome.Message) ? "Інструмент повідомив про помилку виконання." : outcome.Message,
                details: outcome.ErrorDetails, durationMs: durationMs, partialChanges: outcome.PartialChanges,
                permissionDecision: decision.Decision,
                warning: outcome.PartialChanges ? "partial_changes_possible" : null);
        }
        finally
        {
            if (writeHeld) _writeGate.Release();
            if (gateHeld) _gate.Release();
        }
    }

    private ToolResult Finalize(ToolRequestRecord record, string status, string? errorCode, string message,
        string? details = null, JsonNode? data = null, long? durationMs = null, bool partialChanges = false,
        string? permissionDecision = null, string? warning = null, bool? successOverride = null, bool audit = true)
    {
        var now = _clock();
        record.Status = status;
        record.Success = successOverride ?? (status == ToolExecutionStatuses.Succeeded);
        record.Message = message;
        record.ErrorCode = errorCode;
        record.ErrorDetails = details;
        record.Data = data;
        record.PartialChanges = partialChanges;
        record.CompletedAt = now;
        record.UpdatedAt = now;
        record.DurationMs = durationMs ?? (record.StartedAt is DateTimeOffset started
            ? (long)Math.Max(0, (now - started).TotalMilliseconds)
            : 0);
        UpdateRequest(record);

        if (audit)
        {
            var auditEvent = status switch
            {
                ToolExecutionStatuses.Succeeded => ToolEvents.ExecutionSucceeded,
                ToolExecutionStatuses.TimedOut => ToolEvents.ExecutionTimeout,
                ToolExecutionStatuses.Cancelled => ToolEvents.ExecutionCancelled,
                ToolExecutionStatuses.Rejected => ToolEvents.Rejected,
                ToolExecutionStatuses.Denied when errorCode == ToolErrorCodes.ApprovalExpired => ToolEvents.ApprovalExpired,
                _ => ToolEvents.ExecutionFailed
            };
            Audit.Record(auditEvent, record, status: status, errorCode: errorCode, durationMs: record.DurationMs,
                approvalId: record.ApprovalId, permissionDecision: permissionDecision, details: errorCode is null ? "" : $"status={status}");
        }

        var result = BuildResult(record, warning: warning);
        RaiseCompleted(result);
        return result;
    }

    private ToolResult DenyInvalidApproval(ToolRequestRecord record, string? approvalId, string errorCode, string message,
        bool markApproval = false, bool denied = true)
    {
        var now = _clock();
        if (markApproval && approvalId is not null)
        {
            var approval = Approvals.Get(approvalId);
            if (approval is not null && approval.Status == ToolApprovalStatuses.Pending)
                Approvals.MarkCancelled(approvalId, "system", errorCode.ToLowerInvariant(), now);
        }
        record.ApprovalStatus = approvalId is null
            ? ToolApprovalStatuses.NotRequired
            : Approvals.Get(approvalId)?.Status ?? ToolApprovalStatuses.Cancelled;
        record.Status = denied ? ToolExecutionStatuses.Denied : ToolExecutionStatuses.Failed;
        record.Success = false;
        record.ErrorCode = errorCode;
        record.Message = message;
        record.CompletedAt = now;
        record.UpdatedAt = now;
        record.DurationMs = 0;
        UpdateRequest(record);
        var auditEvent = errorCode == ToolErrorCodes.ApprovalExpired ? ToolEvents.ApprovalExpired : ToolEvents.ExecutionFailed;
        Audit.Record(auditEvent, record, status: record.Status, errorCode: errorCode, approvalId: approvalId,
            permissionDecision: "APPROVAL_REJECTED_BY_POLICY", details: "approval_not_valid");
        var result = BuildResult(record);
        RaiseCompleted(result);
        return result;
    }

    private ToolResult WithError(ToolRequestRecord record, string errorCode, string message) =>
        new()
        {
            RequestId = record.RequestId, ToolId = record.ToolId, Status = record.Status, Success = false,
            Data = record.Data, Message = message, ErrorCode = errorCode, ErrorDetails = record.ErrorDetails,
            StartedAt = record.StartedAt, CompletedAt = record.CompletedAt, DurationMs = record.DurationMs,
            RiskLevel = record.RiskLevel, Source = record.Source, ApprovalRequired = false,
            ApprovalId = record.ApprovalId, ApprovalStatus = record.ApprovalStatus, ApprovalExpiresAt = record.ApprovalExpiresAt,
            PartialChanges = record.PartialChanges, PlanId = record.PlanId, StepId = record.StepId, ConversationId = record.ConversationId
        };

    private static ToolResult BuildResult(ToolRequestRecord record, ToolApprovalInfo? approvalInfo = null, string? warning = null) =>
        new()
        {
            RequestId = record.RequestId,
            ToolId = record.ToolId,
            Status = record.Status,
            Success = record.Success,
            Data = record.Data,
            Message = record.Message,
            ErrorCode = record.ErrorCode,
            ErrorDetails = record.ErrorDetails,
            StartedAt = record.StartedAt,
            CompletedAt = record.CompletedAt,
            DurationMs = record.DurationMs,
            RiskLevel = record.RiskLevel,
            Source = record.Source,
            ApprovalRequired = record.Status == ToolExecutionStatuses.WaitingApproval,
            ApprovalId = record.ApprovalId,
            ApprovalStatus = record.ApprovalStatus,
            ApprovalExpiresAt = record.ApprovalExpiresAt,
            Approval = approvalInfo,
            PartialChanges = record.PartialChanges,
            PlanId = record.PlanId,
            StepId = record.StepId,
            ConversationId = record.ConversationId,
            Warning = warning
        };

    private static ToolApprovalInfo BuildApprovalInfo(ToolDescriptor descriptor, ToolRequestRecord record, ToolApproval approval, string target) =>
        new()
        {
            RequestId = record.RequestId,
            ApprovalId = approval.Id,
            ToolId = descriptor.ToolId,
            ToolName = descriptor.Name,
            ActionDescription = string.IsNullOrWhiteSpace(descriptor.ActionDescription) ? descriptor.Name : descriptor.ActionDescription,
            Target = target,
            Parameters = ToolParameters.MaskSecrets(record.Parameters),
            RiskLevel = descriptor.RiskLevel,
            RequiredPermission = descriptor.Permission,
            ExpectedResult = descriptor.ExpectedResult,
            Consequences = descriptor.Consequences,
            ExpiresAt = approval.ExpiresAt,
            Message = "Потрібне підтвердження користувача."
        };

    private void RaiseCompleted(ToolResult result)
    {
        try { ExecutionCompleted?.Invoke(result); }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Помилка обробника завершення інструмента: {ex.GetType().Name}.", new Dictionary<string, string> { ["requestId"] = result.RequestId });
        }
    }

    /// <summary>Позначає прострочені запити WAITING_APPROVAL як DENIED (APPROVAL_EXPIRED).</summary>
    private void ExpireOverdue(DateTimeOffset now)
    {
        try
        {
            using var cn = _db.OpenConnection();
            var overdue = new List<string>();
            using (var cmd = cn.CreateCommand())
            {
                cmd.CommandText = "SELECT id FROM tool_requests WHERE status = 'WAITING_APPROVAL' AND approval_expires_at IS NOT NULL AND approval_expires_at <= $now;";
                cmd.Parameters.AddWithValue("$now", now.ToString("O"));
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) overdue.Add(reader.GetString(0));
            }
            foreach (var id in overdue)
            {
                var record = GetRequest(id);
                if (record is null || record.Status != ToolExecutionStatuses.WaitingApproval) continue;
                var approval = Approvals.Get(record.ApprovalId) ?? Approvals.FindByRequest(record.RequestId);
                if (approval is not null && approval.Status == ToolApprovalStatuses.Pending)
                    Approvals.MarkExpired(approval.Id, now);
                record.ApprovalStatus = ToolApprovalStatuses.Expired;
                record.Status = ToolExecutionStatuses.Denied;
                record.Success = false;
                record.ErrorCode = ToolErrorCodes.ApprovalExpired;
                record.Message = "Термін дії підтвердження минув. Створіть новий запит.";
                record.CompletedAt = now;
                record.UpdatedAt = now;
                UpdateRequest(record);
                Audit.Record(ToolEvents.ApprovalExpired, record, status: ToolExecutionStatuses.Denied,
                    errorCode: ToolErrorCodes.ApprovalExpired, approvalId: record.ApprovalId, details: "expired");
            }
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Не вдалося обробити прострочені підтвердження: {ex.Message}");
        }
    }

    // ==================== SQLite ====================

    private void InsertRequest(ToolRequestRecord r)
    {
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO tool_requests(id, tool_id, parameters, parameters_hash, source, status, risk_level, permission_level,
                    required_permission, approval_id, approval_status, approval_expires_at, approved_at, decided_at, decision_note,
                    plan_id, step_id, conversation_id, session_id, user_context, created_at, updated_at, started_at, completed_at,
                    duration_ms, success, message, error_code, error_details, result_data, partial_changes)
                VALUES ($id, $toolId, $parameters, $hash, $source, $status, $risk, $permissionLevel, $requiredPermission, $approvalId,
                    $approvalStatus, $approvalExpiresAt, $approvedAt, $decidedAt, $decisionNote, $planId, $stepId, $conversationId,
                    $sessionId, $userContext, $createdAt, $updatedAt, $startedAt, $completedAt, $durationMs, $success, $message,
                    $errorCode, $errorDetails, $resultData, $partialChanges);
                """;
            BindRequest(cmd, r);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Не вдалося зберегти запит Tool Broker {r.RequestId}: {ex.Message}");
        }
    }

    private void UpdateRequest(ToolRequestRecord r)
    {
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = """
                UPDATE tool_requests SET
                    status = $status, risk_level = $risk, permission_level = $permissionLevel, required_permission = $requiredPermission,
                    approval_id = $approvalId, approval_status = $approvalStatus, approval_expires_at = $approvalExpiresAt,
                    approved_at = $approvedAt, decided_at = $decidedAt, decision_note = $decisionNote, updated_at = $updatedAt,
                    started_at = $startedAt, completed_at = $completedAt, duration_ms = $durationMs, success = $success,
                    message = $message, error_code = $errorCode, error_details = $errorDetails, result_data = $resultData,
                    partial_changes = $partialChanges
                WHERE id = $id;
                """;
            BindRequest(cmd, r);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Не вдалося оновити запит Tool Broker {r.RequestId}: {ex.Message}");
        }
    }

    private static void BindRequest(SqliteCommand cmd, ToolRequestRecord r)
    {
        cmd.Parameters.AddWithValue("$id", r.RequestId);
        cmd.Parameters.AddWithValue("$toolId", r.ToolId);
        // ADVANCED-01F §26 ТЗ: паролі/секрети ніколи не записуються в SQLite у відкритому вигляді.
        // Прив'язка підтвердження використовує хеш оригінальних параметрів (r.ParametersHash).
        cmd.Parameters.AddWithValue("$parameters", ToolParameters.MaskSecrets(r.Parameters).ToJsonString());
        cmd.Parameters.AddWithValue("$hash", r.ParametersHash);
        cmd.Parameters.AddWithValue("$source", r.Source);
        cmd.Parameters.AddWithValue("$status", r.Status);
        cmd.Parameters.AddWithValue("$risk", r.RiskLevel);
        cmd.Parameters.AddWithValue("$permissionLevel", r.PermissionLevel);
        cmd.Parameters.AddWithValue("$requiredPermission", r.RequiredPermission);
        cmd.Parameters.AddWithValue("$approvalId", (object?)r.ApprovalId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$approvalStatus", r.ApprovalStatus);
        cmd.Parameters.AddWithValue("$approvalExpiresAt", r.ApprovalExpiresAt is null ? DBNull.Value : r.ApprovalExpiresAt.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$approvedAt", r.ApprovedAt is null ? DBNull.Value : r.ApprovedAt.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$decidedAt", r.DecidedAt is null ? DBNull.Value : r.DecidedAt.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$decisionNote", r.DecisionNote ?? "");
        cmd.Parameters.AddWithValue("$planId", (object?)r.PlanId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$stepId", (object?)r.StepId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$conversationId", (object?)r.ConversationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sessionId", (object?)r.SessionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$userContext", r.UserContext ?? "");
        cmd.Parameters.AddWithValue("$createdAt", r.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$updatedAt", r.UpdatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$startedAt", r.StartedAt is null ? DBNull.Value : r.StartedAt.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$completedAt", r.CompletedAt is null ? DBNull.Value : r.CompletedAt.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$durationMs", r.DurationMs);
        cmd.Parameters.AddWithValue("$success", r.Success ? 1 : 0);
        cmd.Parameters.AddWithValue("$message", r.Message ?? "");
        cmd.Parameters.AddWithValue("$errorCode", (object?)r.ErrorCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$errorDetails", (object?)r.ErrorDetails ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$resultData", r.Data is null ? DBNull.Value : r.Data.ToJsonString());
        cmd.Parameters.AddWithValue("$partialChanges", r.PartialChanges ? 1 : 0);
    }

    private const string SelectRequestSql =
        "SELECT id, tool_id, parameters, parameters_hash, source, status, risk_level, permission_level, required_permission, " +
        "approval_id, approval_status, approval_expires_at, approved_at, decided_at, decision_note, plan_id, step_id, " +
        "conversation_id, session_id, user_context, created_at, updated_at, started_at, completed_at, duration_ms, success, " +
        "message, error_code, error_details, result_data, partial_changes FROM tool_requests";

    private static ToolRequestRecord ReadRequest(SqliteDataReader r)
    {
        var parameters = ToolParameters.TryParse(r.IsDBNull(2) ? null : r.GetString(2)) ?? new JsonObject();
        JsonNode? data = null;
        if (!r.IsDBNull(29))
        {
            try { data = JsonNode.Parse(r.GetString(29)); }
            catch (JsonException) { data = null; }
        }
        return new ToolRequestRecord
        {
            RequestId = r.GetString(0),
            ToolId = r.GetString(1),
            Parameters = parameters,
            ParametersHash = r.IsDBNull(3) ? "" : r.GetString(3),
            Source = r.IsDBNull(4) ? ToolRequestSources.Api : r.GetString(4),
            Status = r.IsDBNull(5) ? ToolExecutionStatuses.Created : r.GetString(5),
            RiskLevel = r.IsDBNull(6) ? ToolRiskLevels.A : r.GetString(6),
            PermissionLevel = r.IsDBNull(7) ? ToolRiskLevels.A : r.GetString(7),
            RequiredPermission = r.IsDBNull(8) ? PermissionScopes.None : r.GetString(8),
            ApprovalId = r.IsDBNull(9) ? null : r.GetString(9),
            ApprovalStatus = r.IsDBNull(10) ? ToolApprovalStatuses.NotRequired : r.GetString(10),
            ApprovalExpiresAt = r.IsDBNull(11) ? null : ToolAuditService.ParseDate(r.GetString(11)),
            ApprovedAt = r.IsDBNull(12) ? null : ToolAuditService.ParseDate(r.GetString(12)),
            DecidedAt = r.IsDBNull(13) ? null : ToolAuditService.ParseDate(r.GetString(13)),
            DecisionNote = r.IsDBNull(14) ? "" : r.GetString(14),
            PlanId = r.IsDBNull(15) ? null : r.GetString(15),
            StepId = r.IsDBNull(16) ? null : r.GetString(16),
            ConversationId = r.IsDBNull(17) ? null : r.GetString(17),
            SessionId = r.IsDBNull(18) ? null : r.GetString(18),
            UserContext = r.IsDBNull(19) ? "" : r.GetString(19),
            CreatedAt = ToolAuditService.ParseDate(r.GetString(20)),
            UpdatedAt = ToolAuditService.ParseDate(r.GetString(21)),
            StartedAt = r.IsDBNull(22) ? null : ToolAuditService.ParseDate(r.GetString(22)),
            CompletedAt = r.IsDBNull(23) ? null : ToolAuditService.ParseDate(r.GetString(23)),
            DurationMs = r.IsDBNull(24) ? 0 : r.GetInt64(24),
            Success = !r.IsDBNull(25) && r.GetInt64(25) != 0,
            Message = r.IsDBNull(26) ? "" : r.GetString(26),
            ErrorCode = r.IsDBNull(27) ? null : r.GetString(27),
            ErrorDetails = r.IsDBNull(28) ? null : r.GetString(28),
            Data = data,
            PartialChanges = !r.IsDBNull(30) && r.GetInt64(30) != 0
        };
    }

    private IReadOnlyList<string> LoadDisabledTools()
    {
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", DisabledToolsSettingKey);
            var raw = cmd.ExecuteScalar() as string;
            if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
            var list = JsonSerializer.Deserialize<List<string>>(raw);
            return list ?? new List<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private void SaveDisabledTools(IReadOnlyList<string> ids)
    {
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key, value, updated_at) VALUES ($key, $value, $at) " +
                              "ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;";
            cmd.Parameters.AddWithValue("$key", DisabledToolsSettingKey);
            cmd.Parameters.AddWithValue("$value", JsonSerializer.Serialize(ids ?? Array.Empty<string>()));
            cmd.Parameters.AddWithValue("$at", _clock().ToString("O"));
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Не вдалося зберегти список вимкнених інструментів: {ex.Message}");
        }
    }

    // ==================== допоміжне ====================

    private ToolRequestRecord? FindRequest(string requestId) => GetRequest(requestId);

    private ToolRequestRecord FindRequestOrThrow(string requestId)
    {
        var record = GetRequest(requestId);
        if (record is null)
            throw NomadException.Create(NomadErrorCodes.ToolRequestNotFound, ErrorCategory.Tool,
                $"Запит Tool Broker не знайдено: {requestId}", ErrorSeverity.Low, true,
                new Dictionary<string, string> { ["requestId"] = requestId ?? "" });
        return record;
    }

    private ToolExecutionContext CreateContext() => new()
    {
        Paths = _paths,
        Config = _config,
        Log = _log,
        Database = _db,
        Registry = Registry,
        Snapshot = _snapshotProvider,
        WorkspaceDir = _workspace.Root,
        Clock = _clock,
        Capabilities = GetCapabilities,
        Web = Web,
        Browser = Browser
    };

    private static ToolRequest ToRequest(ToolRequestRecord record) => new()
    {
        RequestId = record.RequestId,
        ToolId = record.ToolId,
        Parameters = record.Parameters,
        Source = record.Source,
        ConversationId = record.ConversationId,
        SessionId = record.SessionId,
        PlanId = record.PlanId,
        StepId = record.StepId,
        UserContext = record.UserContext,
        CreatedAt = record.CreatedAt
    };

    private static string NewRequestId() => Guid.NewGuid().ToString("N")[..16];

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Browser.Dispose();
        try { _gate.Dispose(); } catch { }
        try { _writeGate.Dispose(); } catch { }
    }
}
