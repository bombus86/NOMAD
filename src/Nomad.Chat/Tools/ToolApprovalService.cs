using Microsoft.Data.Sqlite;
using Nomad.Core.Storage;

namespace Nomad.Chat.Tools;

/// <summary>
/// Підтвердження користувача (ADVANCED-01E §10 ТЗ): зберігаються в tool_approvals і прив'язані
/// до конкретного запиту (RequestId), Tool ID та хешу параметрів. Термін дії обмежений (ExpiresAt).
/// </summary>
public sealed class ToolApprovalService : IToolApprovalService
{
    private readonly NomadDatabase _db;
    private readonly Func<DateTimeOffset> _clock;

    public ToolApprovalService(NomadDatabase database, Func<DateTimeOffset>? clock = null)
    {
        _db = database;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public ToolApproval CreatePending(ToolRequestRecord request, DateTimeOffset now, TimeSpan ttl)
    {
        var id = "apr-" + Guid.NewGuid().ToString("N")[..12];
        var expires = now + ttl;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tool_approvals(id, request_id, tool_id, parameters_hash, risk_level, required_permission, status,
                requested_at, expires_at, created_at, updated_at)
            VALUES ($id, $requestId, $toolId, $hash, $risk, $permission, $status, $requestedAt, $expiresAt, $at, $at);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$requestId", request.RequestId);
        cmd.Parameters.AddWithValue("$toolId", request.ToolId);
        cmd.Parameters.AddWithValue("$hash", request.ParametersHash);
        cmd.Parameters.AddWithValue("$risk", request.RiskLevel);
        cmd.Parameters.AddWithValue("$permission", request.RequiredPermission);
        cmd.Parameters.AddWithValue("$status", ToolApprovalStatuses.Pending);
        cmd.Parameters.AddWithValue("$requestedAt", now.ToString("O"));
        cmd.Parameters.AddWithValue("$expiresAt", expires.ToString("O"));
        cmd.Parameters.AddWithValue("$at", now.ToString("O"));
        cmd.ExecuteNonQuery();

        return new ToolApproval
        {
            Id = id, RequestId = request.RequestId, ToolId = request.ToolId, ParametersHash = request.ParametersHash,
            RiskLevel = request.RiskLevel, RequiredPermission = request.RequiredPermission,
            Status = ToolApprovalStatuses.Pending, RequestedAt = now, ExpiresAt = expires
        };
    }

    public ToolApproval? Get(string? approvalId)
    {
        if (string.IsNullOrWhiteSpace(approvalId)) return null;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = SelectSql + " WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", approvalId!.Trim());
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public ToolApproval? FindByRequest(string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return null;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = SelectSql + " WHERE request_id = $requestId ORDER BY created_at DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$requestId", requestId.Trim());
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public bool MarkApproved(string approvalId, string decidedBy, string? note, DateTimeOffset now) =>
        Decide(approvalId, ToolApprovalStatuses.Approved, decidedBy, note, now);

    public bool MarkRejected(string approvalId, string decidedBy, string? note, DateTimeOffset now) =>
        Decide(approvalId, ToolApprovalStatuses.Rejected, decidedBy, note, now);

    public bool MarkCancelled(string approvalId, string decidedBy, string? note, DateTimeOffset now) =>
        Decide(approvalId, ToolApprovalStatuses.Cancelled, decidedBy, note, now);

    public bool MarkExpired(string approvalId, DateTimeOffset now) => Decide(approvalId, ToolApprovalStatuses.Expired, "system", null, now);

    private bool Decide(string approvalId, string status, string decidedBy, string? note, DateTimeOffset now)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            UPDATE tool_approvals
               SET status = $status, decided_at = $at, decided_by = $by, note = $note, updated_at = $at
             WHERE id = $id AND status = 'PENDING';
            """;
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$at", now.ToString("O"));
        cmd.Parameters.AddWithValue("$by", decidedBy);
        cmd.Parameters.AddWithValue("$note", (note ?? "").Trim());
        cmd.Parameters.AddWithValue("$id", approvalId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public IReadOnlyList<ToolApproval> ListPending()
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = SelectSql + " WHERE status = 'PENDING' ORDER BY requested_at DESC;";
        var list = new List<ToolApproval>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(Read(reader));
        return list;
    }

    /// <summary>Позначає прострочені PENDING-підтвердження як EXPIRED; повертає кількість змінених.</summary>
    public int ExpireOverdue(DateTimeOffset now)
    {
        var pending = ListPending();
        var count = 0;
        foreach (var approval in pending)
        {
            if (approval.ExpiresAt <= now && MarkExpired(approval.Id, now))
                count++;
        }
        return count;
    }

    private const string SelectSql =
        "SELECT id, request_id, tool_id, parameters_hash, risk_level, required_permission, status, requested_at, expires_at, " +
        "decided_at, decided_by, note FROM tool_approvals";

    private static ToolApproval Read(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        RequestId = r.GetString(1),
        ToolId = r.GetString(2),
        ParametersHash = r.GetString(3),
        RiskLevel = r.GetString(4),
        RequiredPermission = r.GetString(5),
        Status = r.GetString(6),
        RequestedAt = ToolAuditService.ParseDate(r.GetString(7)),
        ExpiresAt = ToolAuditService.ParseDate(r.GetString(8)),
        DecidedAt = r.IsDBNull(9) ? null : ToolAuditService.ParseDate(r.GetString(9)),
        DecidedBy = r.IsDBNull(10) ? null : r.GetString(10),
        Note = r.IsDBNull(11) ? "" : r.GetString(11)
    };
}
