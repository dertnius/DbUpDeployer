namespace DbUpDeployer.Core.Configuration;

/// <summary>
/// All settings that control a single database deployment run.
/// Populated from appsettings.json, environment variables, or CLI args.
/// </summary>
public sealed class DeploymentConfig
{
    // ── Connection ──────────────────────────────────────────────────────────

    /// <summary>Target SQL Server instance (e.g. "localhost", "SQL01\INST").</summary>
    public string SqlInstance { get; set; } = "localhost";

    /// <summary>Target database to deploy scripts into.</summary>
    public string TargetDatabase { get; set; } = string.Empty;

    /// <summary>
    /// System / tracking database where cross-database deployment history is stored.
    /// Leave empty to disable cross-database tracking.
    /// </summary>
    public string SystemDatabase { get; set; } = "DbDeploySystem";

    /// <summary>
    /// Connection timeout in seconds.
    /// </summary>
    public int ConnectionTimeoutSeconds { get; set; } = 30;

    // ── Scripts ─────────────────────────────────────────────────────────────

    /// <summary>Root folder that contains per-database script sub-folders.</summary>
    public string ScriptsRootFolder { get; set; } = @"D:\Before";

    /// <summary>
    /// Sub-folder categories to deploy, in order.
    /// Scripts inside each folder are sorted by file name (version prefix recommended).
    /// </summary>
    public List<string> ScriptCategories { get; set; } =
    [
        "UserTypes",
        "Tables",
        "Views",
        "Functions",
        "StoredProcedures"
    ];

    /// <summary>Script file glob pattern.</summary>
    public string ScriptPattern { get; set; } = "*.sql";

    // ── DbUp journal ────────────────────────────────────────────────────────

    /// <summary>Schema for the DbUp journal table in the TARGET database.</summary>
    public string JournalSchema { get; set; } = "dbo";

    /// <summary>DbUp journal table name in the TARGET database.</summary>
    public string JournalTable { get; set; } = "SchemaVersions";

    // ── System tracking ─────────────────────────────────────────────────────

    /// <summary>Schema for cross-database tracking tables in the SYSTEM database.</summary>
    public string TrackingSchema { get; set; } = "deploy";

    /// <summary>Table that records every deployment run.</summary>
    public string DeploymentRunsTable { get; set; } = "DeploymentRuns";

    /// <summary>Table that records every script applied across all databases.</summary>
    public string ScriptHistoryTable { get; set; } = "ScriptHistory";

    // ── Version ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Deployment version label (e.g. "1.4.2", CI build number).
    /// Written into the tracking tables.
    /// </summary>
    public string DeploymentVersion { get; set; } = "0.0.0";

    /// <summary>
    /// Friendly release / environment label (e.g. "DEV", "UAT", "PROD").
    /// </summary>
    public string Environment { get; set; } = "DEV";

    // ── Behaviour ───────────────────────────────────────────────────────────

    /// <summary>
    /// When true, performs a dry-run: scripts are validated and logged but NOT executed.
    /// </summary>
    public bool WhatIf { get; set; } = false;

    /// <summary>
    /// When true, creates the target database if it does not exist.
    /// </summary>
    public bool CreateDatabaseIfNotExists { get; set; } = true;

    /// <summary>
    /// When true, execution stops on the first script error.
    /// When false, errors are logged and remaining scripts are skipped (logged as failed).
    /// </summary>
    public bool StopOnFirstError { get; set; } = true;

    /// <summary>
    /// Validate that every SQL script can be parsed (basic syntax check) before executing any.
    /// </summary>
    public bool ValidateScriptsBeforeDeploy { get; set; } = true;
}
