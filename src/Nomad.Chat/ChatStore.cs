using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nomad.Ai;
using Nomad.Core.Configuration;
using Nomad.Core.Storage;

namespace Nomad.Chat;

/// <summary>SQLite-сховище NOMAD CHAT: розмови, повідомлення, налаштування чату, чернетки пам'яті.</summary>
public sealed class ChatStore : IAiSettingsStore
{
    private readonly NomadDatabase _db;

    private static readonly JsonSerializerOptions MetaJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public ChatStore(NomadDatabase db) => _db = db;

    /// <summary>Фактична версія схеми відкритої БД (для статичних довідкових відповідей без знімка стану).</summary>
    public int SchemaVersion => _db.SchemaVersion;

    public static string Now() => DateTimeOffset.UtcNow.ToString("O");

    private const string ConversationColumns = """
        c.id, c.title, c.language, c.created_at, c.updated_at, c.context_cleared_at,
        (SELECT COUNT(*) FROM messages m WHERE m.conversation_id = c.id) AS message_count,
        (SELECT m.content FROM messages m WHERE m.conversation_id = c.id ORDER BY m.rowid DESC LIMIT 1) AS preview
        """;

    private const string MessageColumns =
        "id, conversation_id, role, content, language, created_at, client_message_id, reply_to, meta";

    // ---------- conversations ----------

    public ChatConversation CreateConversation(string title, string language)
    {
        var id = "c_" + Guid.NewGuid().ToString("N");
        var now = Now();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "INSERT INTO conversations(id, title, language, created_at, updated_at) VALUES($id, $title, $lang, $now, $now);";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$lang", language);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();
        return new ChatConversation { Id = id, Title = title, Language = language, CreatedAt = now, UpdatedAt = now };
    }

    public ChatConversation? GetConversation(string id, bool includeMessages = false)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {ConversationColumns} FROM conversations c WHERE c.id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var conversation = ReadConversation(reader);
        reader.Close();
        return includeMessages
            ? new ChatConversation
            {
                Id = conversation.Id, Title = conversation.Title, Language = conversation.Language,
                CreatedAt = conversation.CreatedAt, UpdatedAt = conversation.UpdatedAt,
                ContextClearedAt = conversation.ContextClearedAt, MessageCount = conversation.MessageCount,
                Preview = conversation.Preview, Messages = GetMessages(id)
            }
            : conversation;
    }

    public IReadOnlyList<ChatConversation> ListConversations(int limit = 200)
    {
        var list = new List<ChatConversation>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {ConversationColumns} FROM conversations c ORDER BY c.updated_at DESC, c.rowid DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadConversation(reader));
        return list;
    }

    public bool DeleteConversation(string id)
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        // Явно видаляємо повідомлення в тій самій транзакції, не покладаючись лише на ON DELETE CASCADE.
        using (var messages = cn.CreateCommand())
        {
            messages.Transaction = tx;
            messages.CommandText = "DELETE FROM messages WHERE conversation_id = $id;";
            messages.Parameters.AddWithValue("$id", id);
            messages.ExecuteNonQuery();
        }
        using (var titleSource = cn.CreateCommand())
        {
            titleSource.Transaction = tx;
            titleSource.CommandText = "DELETE FROM chat_settings WHERE key = $k;";
            titleSource.Parameters.AddWithValue("$k", ConversationTitleSourceKey(id));
            titleSource.ExecuteNonQuery();
        }
        using (var cmd = cn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM conversations WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            var affected = cmd.ExecuteNonQuery();
            tx.Commit();
            return affected > 0;
        }
    }

    public bool RenameConversation(string id, string title)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "UPDATE conversations SET title = $title, updated_at = $now WHERE id = $id;";
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$now", Now());
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool SetConversationLanguage(string id, string language)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "UPDATE conversations SET language = $lang WHERE id = $id;";
        cmd.Parameters.AddWithValue("$lang", language);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool SetContextCleared(string id, string timestamp)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "UPDATE conversations SET context_cleared_at = $ts, updated_at = $ts WHERE id = $id;";
        cmd.Parameters.AddWithValue("$ts", timestamp);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool TouchConversation(string id, string timestamp)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "UPDATE conversations SET updated_at = $ts WHERE id = $id;";
        cmd.Parameters.AddWithValue("$ts", timestamp);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    // ---------- messages ----------

    public IReadOnlyList<ChatMessage> GetMessages(string conversationId)
    {
        var list = new List<ChatMessage>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {MessageColumns} FROM messages WHERE conversation_id = $cid ORDER BY rowid ASC;";
        cmd.Parameters.AddWithValue("$cid", conversationId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadMessage(reader));
        return list;
    }

    /// <summary>Повідомлення активного контексту: після останнього /clear (історія до /clear лишається в БД).</summary>
    public IReadOnlyList<ChatMessage> GetActiveMessages(string conversationId)
    {
        var list = new List<ChatMessage>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {MessageColumns} FROM messages
            WHERE conversation_id = $cid
              AND created_at > COALESCE((SELECT context_cleared_at FROM conversations WHERE id = $cid), '')
            ORDER BY rowid ASC;
            """;
        cmd.Parameters.AddWithValue("$cid", conversationId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadMessage(reader));
        return list;
    }

    public ChatMessage? FindByClientMessageId(string conversationId, string clientMessageId)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {MessageColumns} FROM messages WHERE conversation_id = $cid AND client_message_id = $cmid LIMIT 1;";
        cmd.Parameters.AddWithValue("$cid", conversationId);
        cmd.Parameters.AddWithValue("$cmid", clientMessageId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadMessage(reader) : null;
    }

    public ChatMessage? FindReplyTo(string conversationId, string userMessageId)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {MessageColumns} FROM messages WHERE conversation_id = $cid AND reply_to = $rid LIMIT 1;";
        cmd.Parameters.AddWithValue("$cid", conversationId);
        cmd.Parameters.AddWithValue("$rid", userMessageId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadMessage(reader) : null;
    }

    public ChatMessage AddMessage(string conversationId, string role, string content, string? language,
        ChatMessageMeta meta, string? clientMessageId = null, string? replyTo = null)
    {
        var id = "m_" + Guid.NewGuid().ToString("N");
        var now = Now();
        var metaJson = JsonSerializer.Serialize(meta, MetaJson);
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        using (var cmd = cn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO messages(id, conversation_id, role, content, language, created_at, client_message_id, reply_to, meta)
                VALUES($id, $cid, $role, $content, $lang, $now, $cmid, $reply, $meta);
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$cid", conversationId);
            cmd.Parameters.AddWithValue("$role", role);
            cmd.Parameters.AddWithValue("$content", content);
            cmd.Parameters.AddWithValue("$lang", (object?)language ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$cmid", (object?)clientMessageId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$reply", (object?)replyTo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$meta", metaJson);
            cmd.ExecuteNonQuery();
        }
        using (var touch = cn.CreateCommand())
        {
            touch.Transaction = tx;
            touch.CommandText = "UPDATE conversations SET updated_at = $now WHERE id = $cid;";
            touch.Parameters.AddWithValue("$now", now);
            touch.Parameters.AddWithValue("$cid", conversationId);
            touch.ExecuteNonQuery();
        }
        tx.Commit();

        return new ChatMessage
        {
            Id = id, ConversationId = conversationId, Role = role, Content = content, Language = language,
            CreatedAt = now, ClientMessageId = clientMessageId, ReplyTo = replyTo, Meta = meta
        };
    }

    // ---------- chat settings ----------

    public ChatSettings GetSettings(NomadConfig config)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT key, value FROM chat_settings;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) values[reader.GetString(0)] = reader.GetString(1);
        }

        var ui = values.TryGetValue("uiLanguage", out var rawUi) ? ChatLanguages.Normalize(rawUi) : "";
        if (!ChatLanguages.IsSupported(ui)) ui = ChatLanguages.Normalize(config.General.UiLanguage);
        if (!ChatLanguages.IsSupported(ui)) ui = ChatLanguages.Ukrainian;

        var response = values.TryGetValue("responseLanguage", out var rawResp)
            ? ChatLanguages.NormalizeResponse(rawResp)
            : ChatLanguages.NormalizeResponse(config.General.ResponseLanguage);
        if (response == "") response = ChatLanguages.Auto;

        return new ChatSettings
        {
            UiLanguage = ui,
            ResponseLanguage = response,
            MaxHistoryTokens = config.Chat.MaxHistoryTokens,
            ContextUnitNote = ContextBuilder.UnitNote,
            UpdatedAt = values.TryGetValue("updatedAt", out var updated) ? updated : ""
        };
    }

    public ChatSettings SaveSettings(NomadConfig config, string? uiLanguage, string? responseLanguage)
    {
        var now = Now();
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        void Upsert(string key, string value)
        {
            using var cmd = cn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO chat_settings(key, value, updated_at) VALUES($k, $v, $now)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.ExecuteNonQuery();
        }
        if (uiLanguage is not null) Upsert("uiLanguage", uiLanguage);
        if (responseLanguage is not null) Upsert("responseLanguage", responseLanguage);
        Upsert("updatedAt", now);
        tx.Commit();
        return GetSettings(config);
    }

    // ---------- generic key/value settings (AI mode, selected model) ----------

    public string? GetValue(string key)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT value FROM chat_settings WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    public void SetValue(string key, string value)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO chat_settings(key, value, updated_at) VALUES($k, $v, $now)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.Parameters.AddWithValue("$now", Now());
        cmd.ExecuteNonQuery();
    }

    // ---------- conversation title provenance (auto-title after first message; manual titles are protected) ----------

    private static string ConversationTitleSourceKey(string id) => "conversationTitleSource:" + id;

    public string? GetConversationTitleSource(string id) => GetValue(ConversationTitleSourceKey(id));

    public void SetConversationTitleSource(string id, string source) => SetValue(ConversationTitleSourceKey(id), source);

    // ---------- mapping ----------

    private static ChatConversation ReadConversation(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Title = r.GetString(1),
        Language = r.GetString(2),
        CreatedAt = r.GetString(3),
        UpdatedAt = r.GetString(4),
        ContextClearedAt = r.IsDBNull(5) ? null : r.GetString(5),
        MessageCount = r.GetInt32(6),
        Preview = r.IsDBNull(7) ? null : r.GetString(7)
    };

    private static ChatMessage ReadMessage(SqliteDataReader r)
    {
        ChatMessageMeta meta;
        try
        {
            meta = JsonSerializer.Deserialize<ChatMessageMeta>(r.GetString(8), MetaJson) ?? new ChatMessageMeta();
        }
        catch
        {
            meta = new ChatMessageMeta();
        }
        return new ChatMessage
        {
            Id = r.GetString(0),
            ConversationId = r.GetString(1),
            Role = r.GetString(2),
            Content = r.GetString(3),
            Language = r.IsDBNull(4) ? null : r.GetString(4),
            CreatedAt = r.GetString(5),
            ClientMessageId = r.IsDBNull(6) ? null : r.GetString(6),
            ReplyTo = r.IsDBNull(7) ? null : r.GetString(7),
            Meta = meta
        };
    }
}
