using DbUp;
using DbUp.Engine;
using DbUp.Engine.Output;
using DbUp.Helpers;
using DbUpDeployer.Core.Configuration;
using DbUpDeployer.Core.Infrastructure;
using DbUpDeployer.Core.Models;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace DbUpDeployer.Core.Services;

/// <summary>
/// Orchestrates the full deployment pipeline:
///
///  1. Connect &amp; optionally create the target database
///  2. Discover scripts via <see cref="ScriptProvider"/>
///  3. Validate scripts via <see cref="ScriptValidator"/>
///  4. Open a run record in the system DB
///  5. Execute pending scripts via DbUp (respecting the journal)
///  6. Record every script result in the system DB
///  7. Close the run record with the final outcome
/// </summary>
public sealed class DeploymentEngine
{
    private readonly DeploymentConfig    _cfg;
    private readonly ILogger             _log;
    private readonly SystemDatabaseManager _sysDb;
    private readonly ScriptProvider      _provider;
    private readonly ScriptValidator     _validator;

    public DeploymentEngine(DeploymentConfig cfg, ILogger log)
    {
        _cfg       = cfg;
        _log       = log;
        _sysDb     = new SystemDatabaseManager(cfg, log);
        _provider  = new ScriptProvider(cfg, log);
        _validator = new ScriptValidator(log);
    }

    // ── Main entry point ─────────────────────────────────────────────────────

    public DeploymentResult Deploy()
    {
        var startedAt = DateTime.UtcNow;

        _log.LogInformation("═══════════════════════════════════════════════════");
        _log.LogInformation("DbUpDeployer  v{Version}  [{Env}]",
            _cfg.DeploymentVersion, _cfg.Environment);
        _log.LogInformation("Instance   : {Instance}", _cfg.SqlInstance);
        _log.LogInformation("Database   : {Database}", _cfg.TargetDatabase);
        _log.LogInformation("WhatIf     : {WhatIf}",   _cfg.WhatIf);
        _log.LogInformation("═══════════════════════════════════════════════════");

        // ── Step 0: ensure system schema ─────────────────────────────────────
        try { _sysDb.EnsureSchema(); }
        catch (Exception ex)
        {
            _log.LogWarning("System DB schema setup failed (tracking disabled): {Err}", ex.Message);
        }

        // ── Step 1: create database if requested ─────────────────────────────
        if (_cfg.CreateDatabaseIfNotExists)
        {
            EnsureDatabase();
        }

        // ── Step 2: discover scripts ──────────────────────────────────────────
        var scripts = _provider.GetScripts();

        if (scripts.Count == 0)
        {
            _log.LogWarning("No scripts found for [{Db}] in {Root}",
                _cfg.TargetDatabase, _cfg.ScriptsRootFolder);
        }

        // ── Step 3: validate ──────────────────────────────────────────────────
        var validations = new List<ValidationResult>();
        if (_cfg.ValidateScriptsBeforeDeploy && scripts.Count > 0)
        {
            _log.LogInformation("Validating {Count} script(s)...", scripts.Count);
            validations.AddRange(
                _validator.ValidateAll(scripts.Select(s => s.FullPath)));

            var invalid = validations.Where(v => !v.IsValid).ToList();
            if (invalid.Count > 0)
            {
                foreach (var v in invalid)
                    _log.LogError("  INVALID: {Name} – {Err}", v.ScriptName, v.ErrorMessage);

                return BuildFailedResult(startedAt, scripts.Count, validations,
                    $"{invalid.Count} script(s) failed validation.");
            }
            _log.LogInformation("All scripts passed validation.");
        }

        // ── Step 4: what-if short circuit ────────────────────────────────────
        if (_cfg.WhatIf)
            return BuildWhatIfResult(startedAt, scripts, validations);

        // ── Step 5: open system run ───────────────────────────────────────────
        int runId = -1;
        try
        {
            runId = _sysDb.BeginRun(
                _cfg.TargetDatabase, _cfg.DeploymentVersion,
                _cfg.Environment, scripts.Count, startedAt);
        }
        catch (Exception ex)
        {
            _log.LogWarning("Could not record run start in system DB: {Err}", ex.Message);
        }

        // ── Step 6: execute via DbUp ──────────────────────────────────────────
        var scriptResults = new List<ScriptResult>();
        var (appliedCount, skippedCount, failedCount, deployError) =
            ExecuteWithDbUp(scripts, scriptResults);

        // ── Step 7: record script history ────────────────────────────────────
        foreach (var sr in scriptResults)
        {
            try { _sysDb.RecordScript(runId, _cfg.TargetDatabase, sr); }
            catch (Exception ex)
            {
                _log.LogWarning("Could not record script [{Name}] in system DB: {Err}",
                    sr.ScriptName, ex.Message);
            }
        }

        // ── Step 8: build final result ────────────────────────────────────────
        var status = failedCount == 0
            ? DeploymentStatus.Success
            : (appliedCount > 0 ? DeploymentStatus.PartialSuccess : DeploymentStatus.Failed);

        var result = new DeploymentResult
        {
            Database          = _cfg.TargetDatabase,
            DeploymentVersion = _cfg.DeploymentVersion,
            Environment       = _cfg.Environment,
            Status            = status,
            StartedAt         = startedAt,
            CompletedAt       = DateTime.UtcNow,
            TotalScripts      = scripts.Count,
            AppliedCount      = appliedCount,
            SkippedCount      = skippedCount,
            FailedCount       = failedCount,
            Scripts           = scriptResults,
            Validations       = validations,
            ErrorMessage      = deployError
        };
        result.CompletedAt = DateTime.UtcNow;

        // ── Step 9: close system run ──────────────────────────────────────────
        try { _sysDb.EndRun(runId, result); }
        catch (Exception ex)
        {
            _log.LogWarning("Could not record run end in system DB: {Err}", ex.Message);
        }

        PrintSummary(result);
        return result;
    }

    // ── DbUp execution ───────────────────────────────────────────────────────

    private (int applied, int skipped, int failed, string? error)
        ExecuteWithDbUp(IReadOnlyList<ScriptFile> scripts, List<ScriptResult> results)
    {
        int applied = 0, skipped = 0, failed = 0;
        string? topError = null;

        var connectionString = ConnectionFactory.Build(
            _cfg.SqlInstance, _cfg.TargetDatabase, _cfg.ConnectionTimeoutSeconds);

        // Build the DbUp upgrader
        var builder = DeployChangesTo
            .SqlDatabase(connectionString)
            .WithScripts(BuildDbUpScripts(scripts))
            .JournalToSqlTable(_cfg.JournalSchema, _cfg.JournalTable)
            .LogTo(new DbUpLogger(_log))
            .WithTransactionPerScript();  // each script in its own transaction

        if (!_cfg.StopOnFirstError)
            builder = builder.ContinueAfterFailure();

        var upgrader = builder.Build();

        // Which scripts are already in the journal?
        var executed = upgrader.GetExecutedScripts();
        var pending  = upgrader.GetScriptsToExecute();

        skipped = executed.Count;
        _log.LogInformation("Journal: {Executed} already applied, {Pending} pending.",
            executed.Count, pending.Count);

        if (pending.Count == 0)
        {
            _log.LogInformation("Nothing to deploy – database is up to date.");
            // Build skipped results for all
            foreach (var s in scripts)
            {
                results.Add(new ScriptResult
                {
                    ScriptName = s.ScriptName, Category = s.Category,
                    FullPath   = s.FullPath,   Status   = ScriptStatus.Skipped,
                    Hash       = ScriptValidator.ComputeFileHash(s.FullPath)
                });
            }
            return (0, scripts.Count, 0, null);
        }

        // Execute pending scripts one by one so we can time and record each
        foreach (var dbupScript in pending)
        {
            var scriptFile = scripts.First(s => s.ScriptName == dbupScript.Name);
            var sw = Stopwatch.StartNew();
            ScriptResult scriptResult;

            try
            {
                var singleUpgrader = DeployChangesTo
                    .SqlDatabase(connectionString)
                    .WithScript(dbupScript)
                    .JournalToSqlTable(_cfg.JournalSchema, _cfg.JournalTable)
                    .LogTo(new DbUpLogger(_log))
                    .WithTransactionPerScript()
                    .Build();

                var upgradeResult = singleUpgrader.PerformUpgrade();
                sw.Stop();

                if (upgradeResult.Successful)
                {
                    applied++;
                    scriptResult = new ScriptResult
                    {
                        ScriptName  = scriptFile.ScriptName,
                        Category    = scriptFile.Category,
                        FullPath    = scriptFile.FullPath,
                        Status      = ScriptStatus.Applied,
                        Duration    = sw.Elapsed,
                        ExecutedAt  = DateTime.UtcNow,
                        Hash        = ScriptValidator.ComputeFileHash(scriptFile.FullPath)
                    };
                    _log.LogInformation("  ✓ Applied  [{Name}]  ({Ms}ms)",
                        scriptFile.ScriptName, sw.ElapsedMilliseconds);
                }
                else
                {
                    failed++;
                    var errMsg = upgradeResult.Error?.Message ?? "Unknown error";
                    topError ??= errMsg;
                    scriptResult = new ScriptResult
                    {
                        ScriptName    = scriptFile.ScriptName,
                        Category      = scriptFile.Category,
                        FullPath      = scriptFile.FullPath,
                        Status        = ScriptStatus.Failed,
                        ErrorMessage  = errMsg,
                        Duration      = sw.Elapsed,
                        ExecutedAt    = DateTime.UtcNow,
                        Hash          = ScriptValidator.ComputeFileHash(scriptFile.FullPath)
                    };
                    _log.LogError("  ✗ Failed   [{Name}]: {Err}",
                        scriptFile.ScriptName, errMsg);

                    if (_cfg.StopOnFirstError) { results.Add(scriptResult); break; }
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                failed++;
                topError ??= ex.Message;
                scriptResult = new ScriptResult
                {
                    ScriptName    = scriptFile.ScriptName,
                    Category      = scriptFile.Category,
                    FullPath      = scriptFile.FullPath,
                    Status        = ScriptStatus.Failed,
                    ErrorMessage  = ex.Message,
                    Duration      = sw.Elapsed,
                    ExecutedAt    = DateTime.UtcNow
                };
                _log.LogError(ex, "  ✗ Exception [{Name}]", scriptFile.ScriptName);
                if (_cfg.StopOnFirstError) { results.Add(scriptResult); break; }
            }

            results.Add(scriptResult);
        }

        // Mark all scripts not reached as skipped
        var executedNames = results.Select(r => r.ScriptName).ToHashSet();
        foreach (var s in scripts.Where(s => !executedNames.Contains(s.ScriptName)))
        {
            results.Add(new ScriptResult
            {
                ScriptName = s.ScriptName, Category = s.Category,
                FullPath   = s.FullPath,   Status   = ScriptStatus.Skipped,
                Hash       = ScriptValidator.ComputeFileHash(s.FullPath)
            });
            skipped++;
        }

        return (applied, skipped, failed, topError);
    }

    // ── DbUp script adapter ──────────────────────────────────────────────────

    private static IEnumerable<SqlScript> BuildDbUpScripts(IReadOnlyList<ScriptFile> files) =>
        files.Select(f => new SqlScript(
            f.ScriptName,
            File.ReadAllText(f.FullPath, System.Text.Encoding.UTF8)));

    // ── Database creation ────────────────────────────────────────────────────

    private void EnsureDatabase()
    {
        var connStr = ConnectionFactory.Build(
            _cfg.SqlInstance, "master", _cfg.ConnectionTimeoutSeconds);

        EnsureDatabase.For.SqlDatabase(connStr, _cfg.TargetDatabase);
        _log.LogInformation("Database [{Db}] exists (created if needed).", _cfg.TargetDatabase);
    }

    // ── Result builders ──────────────────────────────────────────────────────

    private DeploymentResult BuildWhatIfResult(
        DateTime startedAt,
        IReadOnlyList<ScriptFile> scripts,
        List<ValidationResult> validations)
    {
        _log.LogInformation("WHAT-IF mode – {Count} script(s) would be evaluated.", scripts.Count);

        // Determine which are pending vs already applied
        var connStr  = ConnectionFactory.Build(_cfg.SqlInstance, _cfg.TargetDatabase,
            _cfg.ConnectionTimeoutSeconds);
        var upgrader = DeployChangesTo
            .SqlDatabase(connStr)
            .WithScripts(BuildDbUpScripts(scripts))
            .JournalToSqlTable(_cfg.JournalSchema, _cfg.JournalTable)
            .LogTo(new DbUpLogger(_log))
            .Build();

        var pending   = upgrader.GetScriptsToExecute().Select(s => s.Name).ToHashSet();
        var scriptResults = scripts.Select(s => new ScriptResult
        {
            ScriptName = s.ScriptName,
            Category   = s.Category,
            FullPath   = s.FullPath,
            Status     = pending.Contains(s.ScriptName) ? ScriptStatus.WhatIf : ScriptStatus.Skipped,
            Hash       = ScriptValidator.ComputeFileHash(s.FullPath)
        }).ToList();

        _log.LogInformation("  Would apply : {Count}", scriptResults.Count(r => r.Status == ScriptStatus.WhatIf));
        _log.LogInformation("  Already applied (skip): {Count}", scriptResults.Count(r => r.Status == ScriptStatus.Skipped));

        return new DeploymentResult
        {
            Database          = _cfg.TargetDatabase,
            DeploymentVersion = _cfg.DeploymentVersion,
            Environment       = _cfg.Environment,
            Status            = DeploymentStatus.WhatIf,
            StartedAt         = startedAt,
            CompletedAt       = DateTime.UtcNow,
            TotalScripts      = scripts.Count,
            AppliedCount      = 0,
            SkippedCount      = scriptResults.Count,
            Scripts           = scriptResults,
            Validations       = validations
        };
    }

    private DeploymentResult BuildFailedResult(
        DateTime startedAt, int totalScripts,
        List<ValidationResult> validations, string error) =>
        new()
        {
            Database          = _cfg.TargetDatabase,
            DeploymentVersion = _cfg.DeploymentVersion,
            Environment       = _cfg.Environment,
            Status            = DeploymentStatus.Failed,
            StartedAt         = startedAt,
            CompletedAt       = DateTime.UtcNow,
            TotalScripts      = totalScripts,
            FailedCount       = validations.Count(v => !v.IsValid),
            Validations       = validations,
            ErrorMessage      = error
        };

    // ── Summary ──────────────────────────────────────────────────────────────

    private void PrintSummary(DeploymentResult r)
    {
        _log.LogInformation("═══════════════════════════════════════════════════");
        _log.LogInformation("Deployment complete  [{Status}]  {Duration:mm\\:ss\\.fff}",
            r.Status, r.Duration);
        _log.LogInformation("  Applied : {A}  |  Skipped : {S}  |  Failed : {F}",
            r.AppliedCount, r.SkippedCount, r.FailedCount);
        _log.LogInformation("═══════════════════════════════════════════════════");
    }
}

// ── DbUp logger adapter ──────────────────────────────────────────────────────

internal sealed class DbUpLogger : IUpgradeLog
{
    private readonly ILogger _log;
    public DbUpLogger(ILogger log) => _log = log;

    public void LogTrace(string format, params object[] args)        => _log.LogTrace(format, args);
    public void LogDebug(string format, params object[] args)        => _log.LogDebug(format, args);
    public void LogInformation(string format, params object[] args)  => _log.LogInformation(format, args);
    public void LogWarning(string format, params object[] args)      => _log.LogWarning(format, args);
    public void LogError(string format, params object[] args)        => _log.LogError(format, args);
    public void LogError(Exception ex, string format, params object[] args) => _log.LogError(ex, format, args);
}
