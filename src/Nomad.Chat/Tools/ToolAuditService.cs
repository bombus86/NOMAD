using Microsoft.Data.Sqlite;
using Nomad.Core.Logging;
using Nomad.Core.Security;
using Nomad.Core.Storage;

namespace Nomad.Chat.Tools;

/// <summary>
/// Журнал Tool Broker (ADVANCED-01E §23 ТЗ): пише події до центрального журналу NOMAD
/// (INomadLog, джерело "tool-broker") та в таблицю tool_execution_log для історії/фільтрів.
/// У журнал потрапляють лише метадані (requestId, toolId, source, risk, status, errorCode, durationMs,
/// planId, stepId, approvalId, permissionDecision) — без параметрів, вмісту файлів і секретів.
/// </summary>
public sealed class ToolAuditService : IToolAuditService
{
    public const string LogSource = "tool-broker";
    private const int MaxDetailsChars = 400;

    private readonly NomadDatabase _db;
    private readonly INomadLog _log;
    private readonly SecretRedactor _redactor = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _sync = new();

    public ToolAuditService(NomadDatabase database, INomadLog log, Func<DateTimeOffset>? clock = null)
    {
        _db = database;
        _log = log;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public void Record(string eventName, ToolRequestRecord? request = null, string? status = null, string? errorCode = null,
        long durationMs = 0, string? approvalId = null, string? permissionDecision = null, string details = "",
        string? toolId = null, string? source = null, string? riskLevel = null)
    {
        var now = _clock();
        var reqId = request?.RequestId;
        var tid = toolId ?? request?.ToolId;
        var src = source ?? request?.Source;
        var risk = riskLevel ?? request?.RiskLevel;
        var st = status ?? request?.Status;
        var cleanDetails = Sanitize(details);

        var context = new Dictionary<string, string>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) context[key] = value!;
        }
        Add("event", eventName);
        Add("requestId", reqId);
        Add("toolId", tid);
        Add("source", src);
        Add("risk", risk);
        Add("status", st);
        Add("errorCode", errorCode);
        if (durationMs > 0) context["durationMs"] = durationMs.ToString();
        Add("planId", request?.PlanId);
        Add("stepId", request?.StepId);
        Add("approvalId", approvalId ?? request?.ApprovalId);
        Add("permission", permissionDecision);

        var warn = errorCode is not null || status is ToolExecutionStatuses.Failed or ToolExecutionStatuses.Denied
            or ToolExecutionStatuses.TimedOut or ToolExecutionStatuses.Cancelled or ToolExecutionStatuses.Rejected ||
            eventName is ToolEvents.ValidationFailed or ToolEvents.ExecutionFailed or ToolEvents.ExecutionCancelled
                or ToolEvents.ExecutionTimeout or ToolEvents.Rejected or ToolEvents.ApprovalExpired;
        var message = $"{eventName} tool={tid ?? "-"} status={st ?? "-"}{(errorCode is null ? "" : $" error={errorCode}")}";
        if (warn)
            _log.Warn(LogSource, message, context);
        else
            _log.Info(LogSource, message, context);

        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO tool_execution_log(occurred_at, event, request_id, tool_id, source, risk_level, status, duration_ms,
                    error_code, plan_id, step_id, approval_id, permission_decision, details)
                VALUES ($at, $event, $requestId, $toolId, $source, $risk, $status, $duration, $error, $plan, $step, $approval, $permission, $details);
                """;
            cmd.Parameters.AddWithValue("$at", now.ToString("O"));
            cmd.Parameters.AddWithValue("$event", eventName);
            cmd.Parameters.AddWithValue("$requestId", (object?)reqId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$toolId", (object?)tid ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$source", (object?)src ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$risk", (object?)risk ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$status", (object?)st ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$duration", durationMs);
            cmd.Parameters.AddWithValue("$error", (object?)errorCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$plan", (object?)request?.PlanId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$step", (object?)request?.StepId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$approval", (object?)(approvalId ?? request?.ApprovalId) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$permission", (object?)permissionDecision ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$details", cleanDetails);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            // Журнал не повинен валити виконання інструмента.
            _log.Warn(LogSource, $"Не вдалося записати подію журналу Tool Broker ({eventName}): {ex.Message}");
        }
    }

    public IReadOnlyList<ToolExecutionLogEntry> History(string? toolId = null, string? status = null, string? source = null,
        string? riskLevel = null, string? date = null, int limit = 50)
    {
        var take = Math.Clamp(limit, 1, 500);
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            var where = new List<string>();
            if (!string.IsNullOrWhiteSpace(toolId)) where.Add("tool_id = $toolId");
            if (!string.IsNullOrWhiteSpace(status)) where.Add("status = $status");
            if (!string.IsNullOrWhiteSpace(source)) where.Add("source = $source");
            if (!string.IsNullOrWhiteSpace(riskLevel)) where.Add("risk_level = $risk");
            if (!string.IsNullOrWhiteSpace(date)) where.Add("occurred_at LIKE $date");
            cmd.CommandText = "SELECT id, occurred_at, event, request_id, tool_id, source, risk_level, status, duration_ms, " +
                              "error_code, plan_id, step_id, approval_id, permission_decision, details FROM tool_execution_log" +
                              (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
                              " ORDER BY id DESC LIMIT $limit;";
            if (!string.IsNullOrWhiteSpace(toolId)) cmd.Parameters.AddWithValue("$toolId", toolId!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) cmd.Parameters.AddWithValue("$status", status!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(source)) cmd.Parameters.AddWithValue("$source", source!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(riskLevel)) cmd.Parameters.AddWithValue("$risk", riskLevel!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(date)) cmd.Parameters.AddWithValue("$date", date!.Trim() + "%");
            cmd.Parameters.AddWithValue("$limit", take);

            var list = new List<ToolExecutionLogEntry>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ToolExecutionLogEntry
                {
                    Id = reader.GetInt64(0),
                    OccurredAt = ParseDate(reader.GetString(1)),
                    Event = reader.GetString(2),
                    RequestId = reader.IsDBNull(3) ? null : reader.GetString(3),
                    ToolId = reader.IsDBNull(4) ? null : reader.GetString(4),
                    Source = reader.IsDBNull(5) ? null : reader.GetString(5),
                    RiskLevel = reader.IsDBNull(6) ? null : reader.GetString(6),
                    Status = reader.IsDBNull(7) ? null : reader.GetString(7),
                    DurationMs = reader.GetInt64(8),
                    ErrorCode = reader.IsDBNull(9) ? null : reader.GetString(9),
                    PlanId = reader.IsDBNull(10) ? null : reader.GetString(10),
                    StepId = reader.IsDBNull(11) ? null : reader.GetString(11),
                    ApprovalId = reader.IsDBNull(12) ? null : reader.GetString(12),
                    PermissionDecision = reader.IsDBNull(13) ? null : reader.GetString(13),
                    Details = reader.GetString(14)
                });
            }
            return list;
        }
        catch (Exception ex)
        {
            _log.Warn(LogSource, $"Не вдалося прочитати історію Tool Broker: {ex.Message}");
            return Array.Empty<ToolExecutionLogEntry>();
        }
    }

    public int Count()
    {
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM tool_execution_log;";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch
        {
            return 0;
        }
    }

    private string Sanitize(string? details)
    {
        var text = _redactor.Redact((details ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim());
        return text.Length <= MaxDetailsChars ? text : text[..MaxDetailsChars] + "…";
    }

    internal static DateTimeOffset ParseDate(string value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var parsed) ? parsed : DateTimeOffset.MinValue;
}
