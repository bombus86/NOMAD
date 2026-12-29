using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nomad.Core.Errors;
using Nomad.Core.Logging;

namespace Nomad.Core.Storage;

public sealed record DatabaseMigration(int Version, string Name, string Sql);

public static class DatabaseMigrations
{
    public static readonly IReadOnlyList<DatabaseMigration> All = new List<DatabaseMigration>
    {
        new(1, "foundation-core", """
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS system_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                occurred_at TEXT NOT NULL,
                kind TEXT NOT NULL,
                source TEXT NOT NULL,
                message TEXT NOT NULL,
                meta TEXT NOT NULL DEFAULT '{}'
            );

            CREATE INDEX IF NOT EXISTS ix_system_events_time ON system_events(occurred_at DESC);
            CREATE INDEX IF NOT EXISTS ix_system_events_kind ON system_events(kind, occurred_at DESC);
            """),
        new(2, "minimal-chat", """
            CREATE TABLE IF NOT EXISTS conversations (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                language TEXT NOT NULL DEFAULT 'uk',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                context_cleared_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_conversations_updated ON conversations(updated_at DESC);

            CREATE TABLE IF NOT EXISTS messages (
                id TEXT PRIMARY KEY,
                conversation_id TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
                role TEXT NOT NULL CHECK (role IN ('user','assistant','system')),
                content TEXT NOT NULL,
                language TEXT NULL,
                created_at TEXT NOT NULL,
                client_message_id TEXT NULL,
                reply_to TEXT NULL,
                meta TEXT NOT NULL DEFAULT '{}'
            );
            CREATE INDEX IF NOT EXISTS ix_messages_conversation ON messages(conversation_id, created_at);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_messages_client
                ON messages(conversation_id, client_message_id) WHERE client_message_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_messages_reply ON messages(conversation_id, reply_to);

            CREATE TABLE IF NOT EXISTS chat_settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS kb_documents (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                source_type TEXT NOT NULL,
                origin TEXT NOT NULL CHECK (origin IN ('SYSTEM','USER','UNVERIFIED')),
                language TEXT NULL,
                imported_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                size_bytes INTEGER NOT NULL,
                char_count INTEGER NOT NULL,
                checksum TEXT NOT NULL,
                status TEXT NOT NULL DEFAULT 'READY',
                meta TEXT NOT NULL DEFAULT '{}'
            );
            CREATE INDEX IF NOT EXISTS ix_kb_documents_origin ON kb_documents(origin, imported_at DESC);

            CREATE TABLE IF NOT EXISTS kb_chunks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                document_id TEXT NOT NULL REFERENCES kb_documents(id) ON DELETE CASCADE,
                chunk_index INTEGER NOT NULL,
                heading TEXT NULL,
                content TEXT NOT NULL,
                char_count INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_kb_chunks_document ON kb_chunks(document_id, chunk_index);

            CREATE VIRTUAL TABLE IF NOT EXISTS kb_fts USING fts5(
                title, content, tokenize = 'unicode61 remove_diacritics 2'
            );

            CREATE TABLE IF NOT EXISTS memory_drafts (
                id TEXT PRIMARY KEY,
                category TEXT NOT NULL CHECK (category IN ('USER','PROJECT','PREFERENCE','EVENT','SYSTEM')),
                content TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                source TEXT NOT NULL,
                confidence REAL NOT NULL DEFAULT 0.5,
                status TEXT NOT NULL DEFAULT 'DRAFT' CHECK (status IN ('DRAFT','APPROVED','REJECTED')),
                conversation_id TEXT NULL,
                message_id TEXT NULL,
                decided_at TEXT NULL,
                meta TEXT NOT NULL DEFAULT '{}'
            );
            CREATE INDEX IF NOT EXISTS ix_memory_status ON memory_drafts(status, created_at DESC);
            """),
        new(3, "memory-longterm", """
            ALTER TABLE memory_drafts ADD COLUMN title TEXT NOT NULL DEFAULT '';
            ALTER TABLE memory_drafts ADD COLUMN reliability TEXT NOT NULL DEFAULT 'UNVERIFIED'
                CHECK (reliability IN ('CONFIRMED','INFERRED','UNVERIFIED'));
            ALTER TABLE memory_drafts ADD COLUMN source_ref TEXT NULL;
            ALTER TABLE memory_drafts ADD COLUMN project_ref TEXT NULL;
            ALTER TABLE memory_drafts ADD COLUMN identity_key TEXT NULL;

            UPDATE memory_drafts SET title = substr(content, 1, 80) WHERE title = '';
            UPDATE memory_drafts SET reliability = 'CONFIRMED' WHERE status = 'APPROVED' AND reliability = 'UNVERIFIED';

            CREATE UNIQUE INDEX IF NOT EXISTS ux_memory_identity ON memory_drafts(identity_key) WHERE identity_key IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_memory_category ON memory_drafts(category, status, created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_memory_reliability ON memory_drafts(reliability, status);

            CREATE VIRTUAL TABLE IF NOT EXISTS memory_fts USING fts5(
                record_id UNINDEXED, title, content, category, tokenize = 'unicode61 remove_diacritics 2'
            );
            INSERT INTO memory_fts(record_id, title, content, category)
                SELECT id, title, content, category FROM memory_drafts;

            CREATE TABLE IF NOT EXISTS memory_refusals (
                hash TEXT PRIMARY KEY,
                created_at TEXT NOT NULL
            );
            """),
        new(4, "standard01-documents", """
            ALTER TABLE kb_documents ADD COLUMN source_name TEXT NOT NULL DEFAULT '';
            ALTER TABLE kb_documents ADD COLUMN original_size INTEGER NOT NULL DEFAULT 0;

            UPDATE kb_documents SET source_name = COALESCE(json_extract(meta, '$.filename'), '')
                WHERE source_name = '' AND json_valid(meta);

            CREATE INDEX IF NOT EXISTS ix_kb_documents_checksum ON kb_documents(checksum);
            CREATE INDEX IF NOT EXISTS ix_kb_documents_type ON kb_documents(source_type, origin, imported_at DESC);
            """),
        new(5, "embedding01-engine", """
            CREATE TABLE IF NOT EXISTS embedding_vectors (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                generation TEXT NOT NULL,
                source_kind TEXT NOT NULL CHECK (source_kind IN ('kb','memory')),
                source_id TEXT NOT NULL,
                chunk_index INTEGER NOT NULL,
                source_type TEXT NOT NULL DEFAULT '',
                title TEXT NOT NULL DEFAULT '',
                content TEXT NOT NULL,
                vector BLOB NOT NULL,
                dimension INTEGER NOT NULL,
                config_key TEXT NOT NULL,
                indexed_at TEXT NOT NULL,
                UNIQUE(generation, source_kind, source_id, chunk_index)
            );
            CREATE INDEX IF NOT EXISTS ix_embedding_vectors_source
                ON embedding_vectors(generation, source_kind, source_id);
            CREATE INDEX IF NOT EXISTS ix_embedding_vectors_config
                ON embedding_vectors(generation, config_key);

            CREATE TABLE IF NOT EXISTS embedding_sources (
                generation TEXT NOT NULL,
                source_kind TEXT NOT NULL,
                source_id TEXT NOT NULL,
                checksum TEXT NOT NULL,
                chunks INTEGER NOT NULL,
                indexed_at TEXT NOT NULL,
                PRIMARY KEY (generation, source_kind, source_id)
            );

            CREATE TABLE IF NOT EXISTS embedding_meta (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            """),
        new(6, "advanced01b-task-planner", """
            CREATE TABLE IF NOT EXISTS task_plans (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                description TEXT NOT NULL DEFAULT '',
                original_request TEXT NOT NULL DEFAULT '',
                goal TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL DEFAULT 'DRAFT',
                language TEXT NOT NULL DEFAULT 'uk',
                source TEXT NOT NULL DEFAULT 'manual',
                conversation_id TEXT NULL,
                message_id TEXT NULL,
                version INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                meta TEXT NOT NULL DEFAULT '{}'
            );
            CREATE INDEX IF NOT EXISTS ix_task_plans_updated ON task_plans(updated_at DESC);
            CREATE INDEX IF NOT EXISTS ix_task_plans_status ON task_plans(status, updated_at DESC);
            CREATE INDEX IF NOT EXISTS ix_task_plans_conversation ON task_plans(conversation_id, updated_at DESC);

            CREATE TABLE IF NOT EXISTS task_plan_steps (
                id TEXT PRIMARY KEY,
                plan_id TEXT NOT NULL REFERENCES task_plans(id) ON DELETE CASCADE,
                number INTEGER NOT NULL,
                name TEXT NOT NULL,
                description TEXT NOT NULL DEFAULT '',
                expected_result TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL DEFAULT 'PENDING',
                depends_on TEXT NOT NULL DEFAULT '[]',
                required_capabilities TEXT NOT NULL DEFAULT '[]',
                permission_level TEXT NOT NULL DEFAULT 'A' CHECK (permission_level IN ('A','B','C')),
                actual_result TEXT NOT NULL DEFAULT '',
                notes TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_task_plan_steps_plan ON task_plan_steps(plan_id, number);

            CREATE TABLE IF NOT EXISTS task_plan_proposals (
                id TEXT PRIMARY KEY,
                plan_id TEXT NOT NULL REFERENCES task_plans(id) ON DELETE CASCADE,
                conversation_id TEXT NULL,
                summary TEXT NOT NULL DEFAULT '',
                changes TEXT NOT NULL DEFAULT '[]',
                status TEXT NOT NULL DEFAULT 'PENDING',
                source TEXT NOT NULL DEFAULT 'manual',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_task_plan_proposals_plan ON task_plan_proposals(plan_id, created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_task_plan_proposals_status ON task_plan_proposals(status, created_at DESC);
            """),
        new(7, "advanced01c-memory-suggestions", """
            CREATE TABLE IF NOT EXISTS memory_suggestions (
                id TEXT PRIMARY KEY,
                content TEXT NOT NULL,
                title TEXT NOT NULL DEFAULT '',
                category TEXT NOT NULL DEFAULT 'PROFILE',
                status TEXT NOT NULL DEFAULT 'DRAFT' CHECK (status IN ('DRAFT','APPROVED','REJECTED')),
                confidence TEXT NOT NULL DEFAULT 'MEDIUM' CHECK (confidence IN ('LOW','MEDIUM','HIGH')),
                confidence_score REAL NOT NULL DEFAULT 0.6,
                source_type TEXT NOT NULL DEFAULT 'user_message',
                source_message_id TEXT NULL,
                conversation_id TEXT NULL,
                content_hash TEXT NOT NULL DEFAULT '',
                duplicate_of TEXT NULL,
                duplicate_kind TEXT NULL,
                conflict_with TEXT NULL,
                conflict_reason TEXT NULL,
                conflict_old_fact TEXT NULL,
                decision_at TEXT NULL,
                decision_reason TEXT NULL,
                memory_id TEXT NULL,
                refusal_cleared INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_memory_suggestions_status ON memory_suggestions(status, created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_memory_suggestions_created ON memory_suggestions(created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_memory_suggestions_message ON memory_suggestions(source_message_id);
            CREATE INDEX IF NOT EXISTS ix_memory_suggestions_hash ON memory_suggestions(content_hash);
            CREATE INDEX IF NOT EXISTS ix_memory_suggestions_conflict ON memory_suggestions(conflict_with) WHERE conflict_with IS NOT NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS ux_memory_suggestions_active_hash ON memory_suggestions(content_hash) WHERE status = 'DRAFT';

            CREATE TABLE IF NOT EXISTS memory_category_refusals (
                category TEXT PRIMARY KEY,
                created_at TEXT NOT NULL
            );
            """),
        new(8, "advanced01e-tool-broker", """
            CREATE TABLE IF NOT EXISTS tool_requests (
                id TEXT PRIMARY KEY,
                tool_id TEXT NOT NULL,
                parameters TEXT NOT NULL DEFAULT '{}',
                parameters_hash TEXT NOT NULL DEFAULT '',
                source TEXT NOT NULL DEFAULT 'API',
                status TEXT NOT NULL DEFAULT 'CREATED',
                risk_level TEXT NOT NULL DEFAULT 'A',
                permission_level TEXT NOT NULL DEFAULT 'A',
                required_permission TEXT NOT NULL DEFAULT 'NONE',
                approval_id TEXT NULL,
                approval_status TEXT NOT NULL DEFAULT 'NOT_REQUIRED',
                approval_expires_at TEXT NULL,
                approved_at TEXT NULL,
                decided_at TEXT NULL,
                decision_note TEXT NOT NULL DEFAULT '',
                plan_id TEXT NULL,
                step_id TEXT NULL,
                conversation_id TEXT NULL,
                session_id TEXT NULL,
                user_context TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                started_at TEXT NULL,
                completed_at TEXT NULL,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                success INTEGER NOT NULL DEFAULT 0,
                message TEXT NOT NULL DEFAULT '',
                error_code TEXT NULL,
                error_details TEXT NULL,
                result_data TEXT NULL,
                partial_changes INTEGER NOT NULL DEFAULT 0,
                meta TEXT NOT NULL DEFAULT '{}'
            );
            CREATE INDEX IF NOT EXISTS ix_tool_requests_created ON tool_requests(created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_tool_requests_tool ON tool_requests(tool_id, created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_tool_requests_status ON tool_requests(status, created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_tool_requests_source ON tool_requests(source, created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_tool_requests_risk ON tool_requests(risk_level, created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_tool_requests_plan ON tool_requests(plan_id, step_id);
            CREATE INDEX IF NOT EXISTS ix_tool_requests_conversation ON tool_requests(conversation_id, created_at DESC);

            CREATE TABLE IF NOT EXISTS tool_approvals (
                id TEXT PRIMARY KEY,
                request_id TEXT NOT NULL REFERENCES tool_requests(id) ON DELETE CASCADE,
                tool_id TEXT NOT NULL,
                parameters_hash TEXT NOT NULL,
                risk_level TEXT NOT NULL DEFAULT 'B',
                required_permission TEXT NOT NULL DEFAULT 'USER_CONFIRMATION',
                status TEXT NOT NULL DEFAULT 'PENDING',
                requested_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                decided_at TEXT NULL,
                decided_by TEXT NULL,
                note TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_tool_approvals_request ON tool_approvals(request_id);
            CREATE INDEX IF NOT EXISTS ix_tool_approvals_status ON tool_approvals(status, expires_at);

            CREATE TABLE IF NOT EXISTS tool_execution_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                occurred_at TEXT NOT NULL,
                event TEXT NOT NULL,
                request_id TEXT NULL,
                tool_id TEXT NULL,
                source TEXT NULL,
                risk_level TEXT NULL,
                status TEXT NULL,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                error_code TEXT NULL,
                plan_id TEXT NULL,
                step_id TEXT NULL,
                approval_id TEXT NULL,
                permission_decision TEXT NULL,
                details TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX IF NOT EXISTS ix_tool_execution_log_time ON tool_execution_log(occurred_at DESC);
            CREATE INDEX IF NOT EXISTS ix_tool_execution_log_request ON tool_execution_log(request_id);
            CREATE INDEX IF NOT EXISTS ix_tool_execution_log_tool ON tool_execution_log(tool_id, occurred_at DESC);
            CREATE INDEX IF NOT EXISTS ix_tool_execution_log_event ON tool_execution_log(event, occurred_at DESC);

            ALTER TABLE task_plan_steps ADD COLUMN tool_id TEXT NULL;
            ALTER TABLE task_plan_steps ADD COLUMN tool_parameters TEXT NOT NULL DEFAULT '{}';
            ALTER TABLE task_plan_steps ADD COLUMN required_permission TEXT NULL;
            ALTER TABLE task_plan_steps ADD COLUMN approval_status TEXT NULL;
            ALTER TABLE task_plan_steps ADD COLUMN execution_status TEXT NULL;
            ALTER TABLE task_plan_steps ADD COLUMN result_reference TEXT NULL;
            """),
        new(9, "advanced01f-filesystem-archive", """
            CREATE TABLE IF NOT EXISTS tool_trash (
                id TEXT PRIMARY KEY,
                original_path TEXT NOT NULL,
                original_root TEXT NOT NULL DEFAULT '',
                stored_path TEXT NOT NULL,
                item_type TEXT NOT NULL DEFAULT 'file',
                size_bytes INTEGER NOT NULL DEFAULT 0,
                item_count INTEGER NOT NULL DEFAULT 0,
                state TEXT NOT NULL DEFAULT 'TRASHED',
                operation_id TEXT NOT NULL DEFAULT '',
                trashed_at TEXT NOT NULL,
                restored_at TEXT NULL,
                note TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX IF NOT EXISTS ix_tool_trash_state ON tool_trash(state, trashed_at DESC);
            CREATE INDEX IF NOT EXISTS ix_tool_trash_original ON tool_trash(original_path);
            CREATE INDEX IF NOT EXISTS ix_tool_trash_operation ON tool_trash(operation_id);
            """),
        // NOMAD AI AGENT ENGINE — WAVE 1 (AGENT FOUNDATION): строго адитивна міграція v10.
        // Створюються ЛИШЕ нові таблиці agent_runs і agent_step_attempts; жодна таблиця v9
        // не змінюється, не перебудовується й не видаляється. Зовнішніх ключів на task_plans /
        // task_plan_steps немає, щоб не змінювати поведінку видалення планів v9.
        new(10, "agent-engine-wave1-foundation", """
            CREATE TABLE IF NOT EXISTS agent_runs (
                id TEXT PRIMARY KEY,
                parent_run_id TEXT NULL,
                agent_role TEXT NOT NULL DEFAULT 'assistant',
                active_plan_id TEXT NULL,
                status TEXT NOT NULL DEFAULT 'CREATED',
                stop_reason TEXT NULL,
                max_tool_retries INTEGER NOT NULL DEFAULT 2,
                max_llm_replans INTEGER NOT NULL DEFAULT 2,
                max_steps_per_run INTEGER NOT NULL DEFAULT 20,
                max_duration_seconds INTEGER NOT NULL DEFAULT 600,
                tool_retries_used INTEGER NOT NULL DEFAULT 0,
                llm_replans_used INTEGER NOT NULL DEFAULT 0,
                steps_used INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                started_at TEXT NULL,
                completed_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_agent_runs_status ON agent_runs(status, updated_at DESC);
            CREATE INDEX IF NOT EXISTS ix_agent_runs_created ON agent_runs(created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_agent_runs_parent ON agent_runs(parent_run_id) WHERE parent_run_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_agent_runs_plan ON agent_runs(active_plan_id) WHERE active_plan_id IS NOT NULL;

            CREATE TABLE IF NOT EXISTS agent_step_attempts (
                id TEXT PRIMARY KEY,
                run_id TEXT NOT NULL REFERENCES agent_runs(id) ON DELETE CASCADE,
                plan_id TEXT NULL,
                step_id TEXT NULL,
                attempt_number INTEGER NOT NULL DEFAULT 1,
                idempotency_key TEXT NOT NULL DEFAULT '',
                initiated_by TEXT NOT NULL DEFAULT 'user',
                status TEXT NOT NULL DEFAULT 'PENDING',
                error_code TEXT NULL,
                started_at TEXT NOT NULL,
                completed_at TEXT NULL,
                result_reference TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_agent_step_attempts_run ON agent_step_attempts(run_id, started_at);
            CREATE INDEX IF NOT EXISTS ix_agent_step_attempts_step ON agent_step_attempts(run_id, plan_id, step_id, attempt_number);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_agent_step_attempts_idempotency ON agent_step_attempts(run_id, idempotency_key) WHERE idempotency_key <> '';
            """),
        // NOMAD AI AGENT ENGINE — WAVE 3 (VERIFICATION & RECOVERY): строго адитивна міграція v11.
        // Створюються ЛИШЕ нові таблиці agent_verifications, agent_checkpoints, agent_rollbacks;
        // жодна таблиця v9/v10 не змінюється, не перебудовується й не видаляється.
        new(11, "agent-engine-wave3-verification-recovery", """
            CREATE TABLE IF NOT EXISTS agent_verifications (
                id TEXT PRIMARY KEY,
                run_id TEXT NOT NULL,
                plan_id TEXT NULL,
                step_id TEXT NULL,
                attempt_id TEXT NOT NULL,
                tool_id TEXT NULL,
                tool_request_id TEXT NULL,
                outcome TEXT NOT NULL,
                reason_code TEXT NOT NULL DEFAULT '',
                details TEXT NOT NULL DEFAULT '',
                evidence TEXT NOT NULL DEFAULT '{}',
                verified_at TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_agent_verifications_run ON agent_verifications(run_id, verified_at);
            CREATE INDEX IF NOT EXISTS ix_agent_verifications_attempt ON agent_verifications(attempt_id);

            CREATE TABLE IF NOT EXISTS agent_checkpoints (
                id TEXT PRIMARY KEY,
                run_id TEXT NOT NULL,
                plan_id TEXT NULL,
                step_id TEXT NULL,
                attempt_id TEXT NULL,
                run_status TEXT NOT NULL,
                plan_status TEXT NULL,
                steps_used INTEGER NOT NULL DEFAULT 0,
                tool_retries_used INTEGER NOT NULL DEFAULT 0,
                llm_replans_used INTEGER NOT NULL DEFAULT 0,
                max_tool_retries INTEGER NOT NULL DEFAULT 0,
                max_llm_replans INTEGER NOT NULL DEFAULT 0,
                max_steps_per_run INTEGER NOT NULL DEFAULT 0,
                max_duration_seconds INTEGER NOT NULL DEFAULT 0,
                last_verified_step_id TEXT NULL,
                checkpoint_hash TEXT NOT NULL,
                note TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_agent_checkpoints_run ON agent_checkpoints(run_id, created_at);

            CREATE TABLE IF NOT EXISTS agent_rollbacks (
                id TEXT PRIMARY KEY,
                run_id TEXT NOT NULL,
                attempt_id TEXT NOT NULL,
                plan_id TEXT NULL,
                step_id TEXT NULL,
                tool_id TEXT NULL,
                status TEXT NOT NULL,
                reason TEXT NOT NULL DEFAULT '',
                details TEXT NOT NULL DEFAULT '',
                restore_reference TEXT NULL,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_agent_rollbacks_run ON agent_rollbacks(run_id, created_at);
            CREATE INDEX IF NOT EXISTS ix_agent_rollbacks_attempt ON agent_rollbacks(attempt_id);
            """)
    };

    public static int LatestVersion => All.Count == 0 ? 0 : All.Max(m => m.Version);
}

public sealed class DatabaseStatus
{
    public string Path { get; init; } = "";
    public bool Exists { get; init; }
    public int SchemaVersion { get; init; }
    public int LatestSchemaVersion { get; init; }
    public long SizeBytes { get; init; }
    public int SystemEvents { get; init; }
}

/// <summary>
/// SQLite-сховище NOMAD 2.1 з версійними міграціями через PRAGMA user_version.
/// Кожна міграція виконується в транзакції; перед зміною вже існуючої БД
/// створюється резервна копія в data/backups. Файли БД/WAL/SHM ніколи не видаляються.
/// </summary>
public sealed class NomadDatabase : IDisposable
{
    private readonly NomadPaths _paths;
    private readonly INomadLog _log;
    private readonly bool _backupBeforeMigration;
    private readonly IReadOnlyList<DatabaseMigration> _migrations;

    private SqliteConnection? _keeper;
    private bool _walEnabled;

    /// <summary>Чи увімкнено WAL-журнал для цієї БД (перевіряється тестами та діагностикою).</summary>
    public bool WalEnabled => _walEnabled;

    public int SchemaVersion { get; private set; }
    public int LatestSchemaVersion => _migrations.Count == 0 ? 0 : _migrations.Max(m => m.Version);
    public string DatabasePath => _paths.DatabasePath;
    public string? LastBackupPath { get; private set; }

    public NomadDatabase(NomadPaths paths, INomadLog log, bool backupBeforeMigration = true,
        IReadOnlyList<DatabaseMigration>? migrations = null)
    {
        _paths = paths;
        _log = log;
        _backupBeforeMigration = backupBeforeMigration;
        _migrations = (migrations ?? DatabaseMigrations.All).OrderBy(m => m.Version).ToList();
    }

    /// <summary>Відкриває нове з'єднання з БД (по одному на операцію, без пулу) для репозиторіїв чату/знань.</summary>
    public SqliteConnection OpenConnection()
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = _paths.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 10
        }.ToString();
        var cn = new SqliteConnection(cs);
        cn.Open();
        using var pragma = cn.CreateCommand();
        // synchronous=NORMAL у парі з WAL (див. Initialize) прибирає fsync на кожному коміті:
        // на повільних дисках це зменшує затримку запиту з сотень мс до одиниць мс. Дані не пошкоджуються.
        pragma.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();
        return cn;
    }

    public void Initialize()
    {
        Directory.CreateDirectory(_paths.DataDir);
        Directory.CreateDirectory(_paths.BackupsDir);
        var existedBefore = File.Exists(_paths.DatabasePath);

        try
        {
            using var cn = OpenConnection();
            // WAL-журнал: коміт без повного fsync, читачі не блокують письменника. Режим зберігається в заголовку БД;
            // якщо файлова система не підтримує WAL — лишається звичайний rollback-журнал без помилки.
            try
            {
                using var wal = cn.CreateCommand();
                wal.CommandText = "PRAGMA journal_mode=WAL;";
                _walEnabled = string.Equals(wal.ExecuteScalar()?.ToString(), "wal", StringComparison.OrdinalIgnoreCase);
                if (_walEnabled && _keeper is null)
                {
                    // Тримаємо одне відкрите з'єднання, щоб WAL не чекпойнтингувався і не видалявся після кожного запиту
                    // (інакше кожен коміт знову робив би fsync під час закриття останнього з'єднання).
                    _keeper = OpenConnection();
                    using var keep = _keeper.CreateCommand();
                    keep.CommandText = "SELECT 1;";
                    keep.ExecuteScalar();
                }
            }
            catch { _walEnabled = false; /* не критично: працюємо в rollback-журналі */ }
            var current = ReadUserVersion(cn);
            var latest = LatestSchemaVersion;

            if (current > latest)
            {
                throw NomadException.Create(
                    NomadErrorCodes.DatabaseSchemaNewer, ErrorCategory.Storage,
                    $"База даних має новішу версію схеми ({current}), ніж підтримує застосунок ({latest}). " +
                    "Оновіть NOMAD або використайте інший каталог даних; зниження версії не виконується.",
                    ErrorSeverity.Critical, false,
                    new Dictionary<string, string>
                    {
                        ["schemaVersion"] = current.ToString(),
                        ["supportedVersion"] = latest.ToString()
                    });
            }

            var pending = _migrations.Where(m => m.Version > current).ToList();
            if (pending.Count == 0)
            {
                SchemaVersion = current;
                if (!existedBefore)
                    _log.Info("storage", $"Базу даних ініціалізовано: {_paths.Display(_paths.DatabasePath)} (схема v{SchemaVersion}).");
                else
                    _log.Info("storage", $"Базу даних відкрито: {_paths.Display(_paths.DatabasePath)} (схема v{SchemaVersion}).");
                return;
            }

            if (existedBefore && current > 0 && _backupBeforeMigration)
                BackupBeforeMigration(cn, current);

            foreach (var migration in pending)
            {
                ApplyMigration(cn, migration);
            }

            SchemaVersion = ReadUserVersion(cn);
            _log.Info("storage", $"Міграції застосовано: v{current} → v{SchemaVersion} ({_paths.Display(_paths.DatabasePath)}).");
        }
        catch (NomadException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw NomadException.Create(
                NomadErrorCodes.DatabaseOpenFailed, ErrorCategory.Storage,
                $"Не вдалося відкрити або ініціалізувати базу даних {_paths.Display(_paths.DatabasePath)}: {ex.Message}",
                ErrorSeverity.Critical, true,
                new Dictionary<string, string> { ["path"] = _paths.Display(_paths.DatabasePath) }, ex);
        }
    }

    private void BackupBeforeMigration(SqliteConnection source, int fromVersion)
    {
        string? backupPath = null;
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            backupPath = Path.Combine(_paths.BackupsDir, $"nomad-pre-migration-v{fromVersion}-{stamp}.db");
            var counter = 1;
            while (File.Exists(backupPath))
                backupPath = Path.Combine(_paths.BackupsDir, $"nomad-pre-migration-v{fromVersion}-{stamp}-{counter++}.db");

            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = backupPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Private,
                Pooling = false
            }.ToString();
            using (var destination = new SqliteConnection(cs))
            {
                destination.Open();
                source.BackupDatabase(destination);
            }

            var info = new FileInfo(backupPath);
            if (!info.Exists || info.Length == 0)
                throw new IOException("Файл резервної копії порожній або не створений.");

            LastBackupPath = backupPath;
            _log.Info("storage", $"Резервну копію перед міграцією створено: {_paths.Display(backupPath)} ({info.Length} байт).");
        }
        catch (Exception ex) when (ex is not NomadException)
        {
            throw NomadException.Create(
                NomadErrorCodes.DatabaseBackupFailed, ErrorCategory.Storage,
                $"Не вдалося створити резервну копію перед міграцією; міграцію зупинено, БД не змінено: {ex.Message}",
                ErrorSeverity.Critical, true,
                new Dictionary<string, string>
                {
                    ["schemaVersion"] = fromVersion.ToString(),
                    ["backup"] = backupPath is null ? "" : _paths.Display(backupPath)
                }, ex);
        }
    }

    private void ApplyMigration(SqliteConnection cn, DatabaseMigration migration)
    {
        try
        {
            using var tx = cn.BeginTransaction();
            if (migration.Sql.Contains("ADD COLUMN", StringComparison.OrdinalIgnoreCase))
            {
                // Міграції з ALTER TABLE ... ADD COLUMN виконуються по одному оператору з перевіркою наявності стовпця:
                // це робить їх безпечними для БД, де частина стовпців уже існує (наприклад, після відновлення з копії).
                foreach (var raw in migration.Sql.Split(';'))
                {
                    var stmt = raw.Trim();
                    if (stmt.Length == 0) continue;
                    var m = System.Text.RegularExpressions.Regex.Match(stmt,
                        "^ALTER\\s+TABLE\\s+[\"`]?(\\w+)[\"`]?\\s+ADD\\s+COLUMN\\s+[\"`]?(\\w+)[\"`]?",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success && ColumnExists(cn, tx, m.Groups[1].Value, m.Groups[2].Value))
                    {
                        _log.Info("storage", $"Міграція v{migration.Version}: стовпець {m.Groups[1].Value}.{m.Groups[2].Value} уже існує — пропущено.");
                        continue;
                    }
                    using var cmd = cn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = stmt;
                    cmd.ExecuteNonQuery();
                }
                using (var ver = cn.CreateCommand())
                {
                    ver.Transaction = tx;
                    ver.CommandText = $"PRAGMA user_version = {migration.Version};";
                    ver.ExecuteNonQuery();
                }
            }
            else
            {
                using var cmd = cn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = migration.Sql + $"\nPRAGMA user_version = {migration.Version};";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            _log.Info("storage", $"Міграцію v{migration.Version} ({migration.Name}) застосовано.");
        }
        catch (Exception ex)
        {
            throw NomadException.Create(
                NomadErrorCodes.DatabaseMigrationFailed, ErrorCategory.Storage,
                $"Міграція схеми v{migration.Version} ({migration.Name}) не виконана; зміни скасовано: {ex.Message}",
                ErrorSeverity.Critical, true,
                new Dictionary<string, string>
                {
                    ["migration"] = migration.Version.ToString(),
                    ["name"] = migration.Name
                }, ex);
        }
    }

    private static bool ColumnExists(SqliteConnection cn, SqliteTransaction tx, string table, string column)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA table_info(\"{table.Replace("\"", "\"\"")}\");";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static int ReadUserVersion(SqliteConnection cn)
    {
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0 : Convert.ToInt32(value);
    }

    public void RecordSystemEvent(string kind, string source, string message, IDictionary<string, string>? meta = null)
    {
        try
        {
            using var cn = OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "INSERT INTO system_events(occurred_at, kind, source, message, meta) VALUES ($at, $kind, $source, $message, $meta);";
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$kind", kind);
            cmd.Parameters.AddWithValue("$source", source);
            cmd.Parameters.AddWithValue("$message", message);
            cmd.Parameters.AddWithValue("$meta", meta is null ? "{}" : JsonSerializer.Serialize(meta));
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _log.Warn("storage", $"Не вдалося записати системну подію '{kind}': {ex.Message}");
        }
    }

    public DatabaseStatus GetStatus()
    {
        var exists = File.Exists(_paths.DatabasePath);
        long size = 0;
        var events = 0;
        try
        {
            if (exists) size = new FileInfo(_paths.DatabasePath).Length;
            if (exists)
            {
                using var cn = OpenConnection();
                using var cmd = cn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM system_events;";
                events = Convert.ToInt32(cmd.ExecuteScalar());
            }
        }
        catch
        {
            // Статус не повинен падати через читання лічильника.
        }
        return new DatabaseStatus
        {
            Path = _paths.Display(_paths.DatabasePath),
            Exists = exists,
            SchemaVersion = SchemaVersion,
            LatestSchemaVersion = LatestSchemaVersion,
            SizeBytes = size,
            SystemEvents = events
        };
    }

    public void Dispose()
    {
        try { _keeper?.Dispose(); } catch { /* закриття не повинно валити завершення */ }
        _keeper = null;
        SqliteConnection.ClearAllPools();
    }
}
