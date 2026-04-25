using DbUpDeployer.Core.Configuration;
using DbUpDeployer.Core.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace DbUpDeployer.Core.Infrastructure;

/// <summary>
/// Manages the cross-database deployment tracking schema in the system database.
///
/// Schema layout in [SystemDatabase].[deploy]:
///
///   DeploymentRuns   – one row per deployment run (database + version + outcome)
///   ScriptHistory    – one row per script applied during any run
/// </summary>
public sealed class SystemDatabaseManager
{
    private readonly DeploymentConfig _cfg;
    private readonly ILogger          _log;

    public SystemDatabaseManager(DeploymentConfig cfg, ILogger log)
    {
        _cfg = cfg;
        _log = log;
    }

    // ── Schema provisioning ──────────────────────────────────────────────────

    /// <summary>
    /// Ensures the tracking schema and tables exist in the system database.
    /// Idempotent – safe to call on every run.
    /// </summary>
    public void EnsureSchema()
    {
        if (string.IsNullOrWhiteSpace(_cfg.SystemDatabase))
            return;

        _log.LogInformation("Ensuring system tracking schema in [{Db}].[{Schema}]",
            _cfg.SystemDatabase, _cfg.TrackingSchema);

        using var conn = ConnectionFactory.Open(_cfg.SqlInstance, _cfg.SystemDatabase,
            _cfg.ConnectionTimeoutSeconds);

        ExecuteNonQuery(conn, $"""
            IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'{_cfg.TrackingSchema}')
                EXEC sp_executesql N'CREATE SCHEMA [{_cfg.TrackingSchema}]';
            """);

        ExecuteNonQuery(conn, $"""
            IF NOT EXISTS (
                SELECT 1 FROM sys.tables t
                JOIN sys.schemas s ON s.schema_id = t.schema_id
                WHERE s.name = N'{_cfg.TrackingSchema}'
                  AND t.name = N'{_cfg.DeploymentRunsTable}')
            BEGIN
                CREATE TABLE [{_cfg.TrackingSchema}].[{_cfg.DeploymentRunsTable}] (
                    RunId               INT          IDENTITY(1,1) PRIMARY KEY,
                    TargetDatabase      NVARCHAR(128) NOT NULL,
                    SqlInstance         NVARCHAR(256) NOT NULL,
                    DeploymentVersion   NVARCHAR(64)  NOT NULL,
                    Environment         NVARCHAR(64)  NOT NULL,
                    Status              NVARCHAR(32)  NOT NULL,
                    StartedAt           DATETIME2     NOT NULL,
                    CompletedAt         DATETIME2     NULL,
                    TotalScripts        INT           NOT NULL DEFAULT 0,
                    AppliedCount        INT           NOT NULL DEFAULT 0,
                    SkippedCount        INT           NOT NULL DEFAULT 0,
                    FailedCount         INT           NOT NULL DEFAULT 0,
                    ErrorMessage        NVARCHAR(MAX) NULL,
                    ExecutedBy          NVARCHAR(256) NOT NULL
                        CONSTRAINT DF_{_cfg.DeploymentRunsTable}_ExecutedBy
                            DEFAULT SYSTEM_USER
                );
            END
            """);

        ExecuteNonQuery(conn, $"""
            IF NOT EXISTS (
                SELECT 1 FROM sys.tables t
                JOIN sys.schemas s ON s.schema_id = t.schema_id
                WHERE s.name = N'{_cfg.TrackingSchema}'
                  AND t.name = N'{_cfg.ScriptHistoryTable}')
            BEGIN
                CREATE TABLE [{_cfg.TrackingSchema}].[{_cfg.ScriptHistoryTable}] (
                    HistoryId           INT           IDENTITY(1,1) PRIMARY KEY,
                    RunId               INT           NOT NULL
                        CONSTRAINT FK_{_cfg.ScriptHistoryTable}_RunId
                            REFERENCES [{_cfg.TrackingSchema}].[{_cfg.DeploymentRunsTable}](RunId),
                    TargetDatabase      NVARCHAR(128) NOT NULL,
                    Category            NVARCHAR(128) NOT NULL,
                    ScriptName          NVARCHAR(512) NOT NULL,
                    ScriptHash          NVARCHAR(64)  NULL,
                    Status              NVARCHAR(32)  NOT NULL,
                    ExecutedAt          DATETIME2     NOT NULL,
                    DurationMs          BIGINT        NOT NULL DEFAULT 0,
                    ErrorMessage        NVARCHAR(MAX) NULL,
                    INDEX IX_{_cfg.ScriptHistoryTable}_Database
                        (TargetDatabase, ScriptName)
                );
            END
            """);

        _log.LogInformation("System tracking schema ready.");
    }

    // ── Run lifecycle ────────────────────────────────────────────────────────

    /// <summary>Opens a new deployment run record; returns its RunId.</summary>
    public int BeginRun(string targetDatabase, string version, string environment,
        int totalScripts, DateTime startedAt)
    {
        if (string.IsNullOrWhiteSpace(_cfg.SystemDatabase))
            return -1;

        using var conn = ConnectionFactory.Open(_cfg.SqlInstance, _cfg.SystemDatabase,
            _cfg.ConnectionTimeoutSeconds);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            INSERT INTO [{_cfg.TrackingSchema}].[{_cfg.DeploymentRunsTable}]
                (TargetDatabase, SqlInstance, DeploymentVersion, Environment,
                 Status, StartedAt, TotalScripts)
            VALUES
                (@db, @inst, @ver, @env, 'Running', @started, @total);
            SELECT SCOPE_IDENTITY();
            """;
        cmd.Parameters.AddWithValue("@db",      targetDatabase);
        cmd.Parameters.AddWithValue("@inst",    _cfg.SqlInstance);
        cmd.Parameters.AddWithValue("@ver",     version);
        cmd.Parameters.AddWithValue("@env",     environment);
        cmd.Parameters.AddWithValue("@started", startedAt);
        cmd.Parameters.AddWithValue("@total",   totalScripts);

        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>Closes the deployment run record with final outcome.</summary>
    public void EndRun(int runId, DeploymentResult result)
    {
        if (runId < 0 || string.IsNullOrWhiteSpace(_cfg.SystemDatabase))
            return;

        using var conn = ConnectionFactory.Open(_cfg.SqlInstance, _cfg.SystemDatabase,
            _cfg.ConnectionTimeoutSeconds);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            UPDATE [{_cfg.TrackingSchema}].[{_cfg.DeploymentRunsTable}]
            SET Status       = @status,
                CompletedAt  = @completed,
                AppliedCount = @applied,
                SkippedCount = @skipped,
                FailedCount  = @failed,
                ErrorMessage = @err
            WHERE RunId = @runId;
            """;
        cmd.Parameters.AddWithValue("@runId",     runId);
        cmd.Parameters.AddWithValue("@status",    result.Status.ToString());
        cmd.Parameters.AddWithValue("@completed", result.CompletedAt);
        cmd.Parameters.AddWithValue("@applied",   result.AppliedCount);
        cmd.Parameters.AddWithValue("@skipped",   result.SkippedCount);
        cmd.Parameters.AddWithValue("@failed",    result.FailedCount);
        cmd.Parameters.AddWithValue("@err",
            (object?)result.ErrorMessage ?? DBNull.Value);

        cmd.ExecuteNonQuery();
    }

    // ── Script history ───────────────────────────────────────────────────────

    /// <summary>Appends a script result record to the ScriptHistory table.</summary>
    public void RecordScript(int runId, string targetDatabase, ScriptResult script)
    {
        if (runId < 0 || string.IsNullOrWhiteSpace(_cfg.SystemDatabase))
            return;

        using var conn = ConnectionFactory.Open(_cfg.SqlInstance, _cfg.SystemDatabase,
            _cfg.ConnectionTimeoutSeconds);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            INSERT INTO [{_cfg.TrackingSchema}].[{_cfg.ScriptHistoryTable}]
                (RunId, TargetDatabase, Category, ScriptName,
                 ScriptHash, Status, ExecutedAt, DurationMs, ErrorMessage)
            VALUES
                (@runId, @db, @cat, @name,
                 @hash, @status, @execAt, @durMs, @err);
            """;
        cmd.Parameters.AddWithValue("@runId",   runId);
        cmd.Parameters.AddWithValue("@db",      targetDatabase);
        cmd.Parameters.AddWithValue("@cat",     script.Category);
        cmd.Parameters.AddWithValue("@name",    script.ScriptName);
        cmd.Parameters.AddWithValue("@hash",    (object?)script.Hash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@status",  script.Status.ToString());
        cmd.Parameters.AddWithValue("@execAt",  script.ExecutedAt);
        cmd.Parameters.AddWithValue("@durMs",   (long)script.Duration.TotalMilliseconds);
        cmd.Parameters.AddWithValue("@err",
            (object?)script.ErrorMessage ?? DBNull.Value);

        cmd.ExecuteNonQuery();
    }

    // ── Queries ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns all deployment runs for a given database, newest first.
    /// </summary>
    public IReadOnlyList<DeploymentRunSummary> GetRunHistory(string targetDatabase, int top = 50)
    {
        if (string.IsNullOrWhiteSpace(_cfg.SystemDatabase))
            return [];

        var results = new List<DeploymentRunSummary>();
        using var conn = ConnectionFactory.Open(_cfg.SqlInstance, _cfg.SystemDatabase,
            _cfg.ConnectionTimeoutSeconds);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT TOP (@top)
                RunId, TargetDatabase, SqlInstance,
                DeploymentVersion, Environment, Status,
                StartedAt, CompletedAt,
                TotalScripts, AppliedCount, SkippedCount, FailedCount,
                ErrorMessage, ExecutedBy
            FROM [{_cfg.TrackingSchema}].[{_cfg.DeploymentRunsTable}]
            WHERE TargetDatabase = @db
            ORDER BY StartedAt DESC;
            """;
        cmd.Parameters.AddWithValue("@top", top);
        cmd.Parameters.AddWithValue("@db",  targetDatabase);

        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
        {
            results.Add(new DeploymentRunSummary
            {
                RunId             = rdr.GetInt32(0),
                TargetDatabase    = rdr.GetString(1),
                SqlInstance       = rdr.GetString(2),
                DeploymentVersion = rdr.GetString(3),
                Environment       = rdr.GetString(4),
                Status            = rdr.GetString(5),
                StartedAt         = rdr.GetDateTime(6),
                CompletedAt       = rdr.IsDBNull(7) ? null : rdr.GetDateTime(7),
                TotalScripts      = rdr.GetInt32(8),
                AppliedCount      = rdr.GetInt32(9),
                SkippedCount      = rdr.GetInt32(10),
                FailedCount       = rdr.GetInt32(11),
                ErrorMessage      = rdr.IsDBNull(12) ? null : rdr.GetString(12),
                ExecutedBy        = rdr.GetString(13)
            });
        }
        return results;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static void ExecuteNonQuery(SqlConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 60;
        cmd.ExecuteNonQuery();
    }
}

/// <summary>Lightweight summary row returned from GetRunHistory.</summary>
public sealed class DeploymentRunSummary
{
    public int       RunId             { get; init; }
    public string    TargetDatabase    { get; init; } = string.Empty;
    public string    SqlInstance       { get; init; } = string.Empty;
    public string    DeploymentVersion { get; init; } = string.Empty;
    public string    Environment       { get; init; } = string.Empty;
    public string    Status            { get; init; } = string.Empty;
    public DateTime  StartedAt         { get; init; }
    public DateTime? CompletedAt       { get; init; }
    public int       TotalScripts      { get; init; }
    public int       AppliedCount      { get; init; }
    public int       SkippedCount      { get; init; }
    public int       FailedCount       { get; init; }
    public string?   ErrorMessage      { get; init; }
    public string    ExecutedBy        { get; init; } = string.Empty;
}
