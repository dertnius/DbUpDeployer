using DbUpDeployer.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace DbUpDeployer.Core.Services;

/// <summary>
/// Discovers SQL scripts from the folder structure:
///
///   {ScriptsRootFolder}\{DatabaseName}\{Category}\*.sql
///
/// Scripts within each category folder are sorted alphabetically so a
/// version prefix (e.g. "001_", "V1.0__", "20240101_") controls order.
/// </summary>
public sealed class ScriptProvider
{
    private readonly DeploymentConfig _cfg;
    private readonly ILogger          _log;

    public ScriptProvider(DeploymentConfig cfg, ILogger log)
    {
        _cfg = cfg;
        _log = log;
    }

    // ── Public ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns all script paths for the configured database, grouped by category,
    /// ordered as defined in <see cref="DeploymentConfig.ScriptCategories"/>.
    /// </summary>
    public IReadOnlyList<ScriptFile> GetScripts()
    {
        var dbFolder = Path.Combine(_cfg.ScriptsRootFolder, _cfg.TargetDatabase);

        if (!Directory.Exists(dbFolder))
        {
            _log.LogWarning("Script folder not found: {Folder}", dbFolder);
            return [];
        }

        var result = new List<ScriptFile>();

        foreach (var category in _cfg.ScriptCategories)
        {
            var categoryFolder = Path.Combine(dbFolder, category);

            if (!Directory.Exists(categoryFolder))
            {
                _log.LogDebug("  Category folder missing (skipped): {Category}", category);
                continue;
            }

            var files = Directory
                .GetFiles(categoryFolder, _cfg.ScriptPattern, SearchOption.TopDirectoryOnly)
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .Select(f => new ScriptFile
                {
                    // DbUp script name: "Category/filename.sql"  – must be unique per DB
                    ScriptName = $"{category}/{Path.GetFileName(f)}",
                    Category   = category,
                    FullPath   = f
                })
                .ToList();

            _log.LogDebug("  {Category}: {Count} script(s) found.", category, files.Count);
            result.AddRange(files);
        }

        _log.LogInformation("Total scripts discovered for [{Db}]: {Total}",
            _cfg.TargetDatabase, result.Count);

        return result;
    }

    /// <summary>
    /// Verifies the database script folder exists.
    /// </summary>
    public bool DatabaseFolderExists() =>
        Directory.Exists(Path.Combine(_cfg.ScriptsRootFolder, _cfg.TargetDatabase));
}

/// <summary>Represents a single discovered SQL script file.</summary>
public sealed record ScriptFile
{
    /// <summary>Unique name used as the DbUp journal key (e.g. "Tables/dbo.Orders.sql").</summary>
    public string ScriptName { get; init; } = string.Empty;

    /// <summary>Category folder name (e.g. "Tables").</summary>
    public string Category   { get; init; } = string.Empty;

    /// <summary>Absolute file system path.</summary>
    public string FullPath   { get; init; } = string.Empty;
}
