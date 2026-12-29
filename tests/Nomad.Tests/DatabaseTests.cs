using Microsoft.Data.Sqlite;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Tests;

public sealed class DatabaseTests
{
    private static (NomadPaths Paths, NomadLogger Logger) Prepare(TestWorkspace ws)
    {
        var paths = NomadPaths.Discover(ws.Root);
        paths.EnsureLayout();
        return (paths, new NomadLogger(paths, new LoggingConfig()));
    }

    private static int ReadUserVersion(string dbPath)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static long Scalar(string dbPath, string sql)
    {
        using var cn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public void Initialize_NewDatabase_CreatesLatestSchema_AndRecordsSystemEvent()
    {
        using var ws = new TestWorkspace("dbnew");
        var (paths, logger) = Prepare(ws);
        using var log = logger;

        using var db = new NomadDatabase(paths, log);
        db.Initialize();

        Assert.True(File.Exists(paths.DatabasePath));
        // NOMAD AI AGENT ENGINE — WAVE 3: актуальна схема v11 (адитивні таблиці agent_verifications / agent_checkpoints / agent_rollbacks).
        Assert.Equal(11, db.SchemaVersion);
        Assert.Equal(11, db.LatestSchemaVersion);
        Assert.Equal(11, ReadUserVersion(paths.DatabasePath));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='settings';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='system_events';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='conversations';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='messages';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='chat_settings';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='kb_documents';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='kb_chunks';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='kb_fts';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='memory_drafts';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='memory_fts';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='memory_refusals';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='embedding_vectors';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='embedding_sources';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='embedding_meta';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='task_plans';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='task_plan_steps';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='task_plan_proposals';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='memory_suggestions';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='memory_category_refusals';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='tool_requests';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='tool_approvals';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='tool_execution_log';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='tool_trash';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='agent_runs';"));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='agent_step_attempts';"));

        db.RecordSystemEvent("startup", "test", "Тестовий запуск", new Dictionary<string, string> { ["k"] = "v" });
        var status = db.GetStatus();
        Assert.True(status.Exists);
        Assert.Equal(1, status.SystemEvents);
        Assert.Equal(11, status.SchemaVersion);
        Assert.True(status.SizeBytes > 0);
    }

    [Fact]
    public void Initialize_SchemaNewerThanSupported_ThrowsSchemaNewer_AndKeepsDatabase()
    {
        using var ws = new TestWorkspace("dbnewer");
        var (paths, logger) = Prepare(ws);
        using var log = logger;
        using (var cn = new SqliteConnection($"Data Source={paths.DatabasePath};Pooling=False"))
        {
            cn.Open();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "CREATE TABLE future (id INTEGER PRIMARY KEY); PRAGMA user_version = 99;";
            cmd.ExecuteNonQuery();
        }

        using var db = new NomadDatabase(paths, log);
        var ex = Assert.Throws<NomadException>(() => db.Initialize());

        Assert.Equal(NomadErrorCodes.DatabaseSchemaNewer, ex.Error.Code);
        Assert.True(File.Exists(paths.DatabasePath));
        Assert.Equal(99, ReadUserVersion(paths.DatabasePath));
    }

    [Fact]
    public void Initialize_PendingMigration_CreatesBackup_AndUpgradesSchema()
    {
        using var ws = new TestWorkspace("dbupgrade");
        var (paths, logger) = Prepare(ws);
        using var log = logger;
        var v1 = DatabaseMigrations.All[0];
        var v2 = new DatabaseMigration(2, "test-v2", "CREATE TABLE test_v2 (id INTEGER PRIMARY KEY, note TEXT);");

        using (var db1 = new NomadDatabase(paths, log, backupBeforeMigration: true, migrations: new[] { v1 }))
        {
            db1.Initialize();
            Assert.Equal(1, db1.SchemaVersion);
        }

        using var db2 = new NomadDatabase(paths, log, backupBeforeMigration: true, migrations: new[] { v1, v2 });
        db2.Initialize();

        Assert.Equal(2, db2.SchemaVersion);
        Assert.Equal(2, ReadUserVersion(paths.DatabasePath));
        Assert.NotNull(db2.LastBackupPath);
        Assert.True(File.Exists(db2.LastBackupPath));
        Assert.StartsWith(paths.BackupsDir, db2.LastBackupPath!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, ReadUserVersion(db2.LastBackupPath!));
        Assert.Equal(1, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='test_v2';"));
    }

    [Fact]
    public void Initialize_FailedMigration_RollsBack_AndKeepsPreviousVersion()
    {
        using var ws = new TestWorkspace("dbfail");
        var (paths, logger) = Prepare(ws);
        using var log = logger;
        var v1 = DatabaseMigrations.All[0];
        var bad = new DatabaseMigration(2, "bad-v2",
            "CREATE TABLE should_rollback (id INTEGER);\nINSERT INTO missing_table (x) VALUES (1);");

        using (var db1 = new NomadDatabase(paths, log, migrations: new[] { v1 }))
        {
            db1.Initialize();
        }

        using var db2 = new NomadDatabase(paths, log, backupBeforeMigration: true, migrations: new[] { v1, bad });
        var ex = Assert.Throws<NomadException>(() => db2.Initialize());

        Assert.Equal(NomadErrorCodes.DatabaseMigrationFailed, ex.Error.Code);
        Assert.Equal(1, ReadUserVersion(paths.DatabasePath));
        Assert.Equal(0, Scalar(paths.DatabasePath, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='should_rollback';"));
        Assert.True(File.Exists(paths.DatabasePath));
    }
}
