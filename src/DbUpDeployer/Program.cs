using DbUpDeployer.Core.Configuration;
using DbUpDeployer.Core.Models;
using DbUpDeployer.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// ══════════════════════════════════════════════════════════════════════════════
//  DbUpDeployer – entry point
//
//  CLI examples:
//    Deploy all user databases found in D:\Before:
//      DbUpDeployer.exe
//
//    Deploy specific databases:
//      DbUpDeployer.exe --Deployment:TargetDatabase=AppDB
//      DbUpDeployer.exe --Deployment:TargetDatabase=AppDB,ReportDB
//
//    Dry run:
//      DbUpDeployer.exe --Deployment:WhatIf=true
//
//    Override root and version:
//      DbUpDeployer.exe --Deployment:ScriptsRootFolder=E:\Scripts
//                       --Deployment:DeploymentVersion=2.1.0
//                       --Deployment:Environment=PROD
//
//  All Deployment:* keys can also be set via environment variables:
//    Deployment__TargetDatabase=AppDB
// ══════════════════════════════════════════════════════════════════════════════

// ── Configuration ─────────────────────────────────────────────────────────────

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
    .AddEnvironmentVariables()          // Deployment__TargetDatabase=...
    .AddCommandLine(args)               // --Deployment:TargetDatabase=...
    .Build();

// ── DI / Logging ──────────────────────────────────────────────────────────────

var services = new ServiceCollection();
services.AddLogging(lb =>
{
    lb.AddConfiguration(config.GetSection("Logging"));
    lb.AddConsole(opts =>
    {
        opts.FormatterName = "simple";
    });
});
var provider = services.BuildServiceProvider();
var logFactory = provider.GetRequiredService<ILoggerFactory>();
var log = logFactory.CreateLogger("DbUpDeployer");

// ── Base config ───────────────────────────────────────────────────────────────

var baseConfig = new DeploymentConfig();
config.GetSection("Deployment").Bind(baseConfig);

// ── Resolve database list ─────────────────────────────────────────────────────

List<string> databases;

if (!string.IsNullOrWhiteSpace(baseConfig.TargetDatabase))
{
    // One or more databases specified explicitly (comma-separated)
    databases = baseConfig.TargetDatabase
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToList();
}
else
{
    // Auto-discover: any sub-folder of ScriptsRootFolder that is not a category name
    databases = DiscoverDatabases(baseConfig.ScriptsRootFolder, baseConfig.ScriptCategories, log);
}

if (databases.Count == 0)
{
    log.LogWarning("No databases to process. Set Deployment:TargetDatabase or ensure "
        + "sub-folders exist under Deployment:ScriptsRootFolder.");
    return 1;
}

log.LogInformation("Databases queued: {List}", string.Join(", ", databases));

// ── Deploy each database ──────────────────────────────────────────────────────

int exitCode = 0;

foreach (var dbName in databases)
{
    // Clone config and set the specific target database for this run
    var cfg = CloneConfig(baseConfig, dbName);

    log.LogInformation("");
    log.LogInformation("▶ Starting deployment for [{Db}]", dbName);

    try
    {
        var engine = new DeploymentEngine(cfg, log);
        var result = engine.Deploy();

        if (!result.IsSuccess)
        {
            log.LogError("✗ Deployment FAILED for [{Db}]: {Err}", dbName, result.ErrorMessage);
            exitCode = 1;
        }
        else
        {
            log.LogInformation("✓ Deployment succeeded for [{Db}]", dbName);
        }
    }
    catch (Exception ex)
    {
        log.LogError(ex, "✗ Unhandled exception deploying [{Db}]", dbName);
        exitCode = 1;
    }
}

return exitCode;

// ── Helpers ───────────────────────────────────────────────────────────────────

static List<string> DiscoverDatabases(
    string rootFolder,
    List<string> categoryNames,
    ILogger logger)
{
    if (!Directory.Exists(rootFolder))
    {
        logger.LogWarning("Scripts root folder not found: {Root}", rootFolder);
        return [];
    }

    var categorySet = categoryNames.ToHashSet(StringComparer.OrdinalIgnoreCase);

    var dirs = Directory.GetDirectories(rootFolder)
        .Select(d => Path.GetFileName(d)!)
        .Where(name => !categorySet.Contains(name))
        .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    logger.LogInformation("Auto-discovered {Count} database folder(s) in {Root}",
        dirs.Count, rootFolder);

    return dirs;
}

static DeploymentConfig CloneConfig(DeploymentConfig src, string targetDatabase) => new()
{
    SqlInstance                 = src.SqlInstance,
    TargetDatabase              = targetDatabase,
    SystemDatabase              = src.SystemDatabase,
    ConnectionTimeoutSeconds    = src.ConnectionTimeoutSeconds,
    ScriptsRootFolder           = src.ScriptsRootFolder,
    ScriptCategories            = src.ScriptCategories,
    ScriptPattern               = src.ScriptPattern,
    JournalSchema               = src.JournalSchema,
    JournalTable                = src.JournalTable,
    TrackingSchema              = src.TrackingSchema,
    DeploymentRunsTable         = src.DeploymentRunsTable,
    ScriptHistoryTable          = src.ScriptHistoryTable,
    DeploymentVersion           = src.DeploymentVersion,
    Environment                 = src.Environment,
    WhatIf                      = src.WhatIf,
    CreateDatabaseIfNotExists   = src.CreateDatabaseIfNotExists,
    StopOnFirstError            = src.StopOnFirstError,
    ValidateScriptsBeforeDeploy = src.ValidateScriptsBeforeDeploy
};
