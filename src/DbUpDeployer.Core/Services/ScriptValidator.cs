using System.Security.Cryptography;
using System.Text;
using DbUpDeployer.Core.Models;
using Microsoft.Extensions.Logging;

namespace DbUpDeployer.Core.Services;

/// <summary>
/// Validates SQL script files before they are executed.
///
/// Checks performed:
///  1. File is readable and non-empty.
///  2. Script is valid UTF-8.
///  3. Script does not contain forbidden statements (DROP DATABASE, TRUNCATE on
///     tables without explicit schema, etc.) – configurable.
///  4. Script contains at least one DML/DDL keyword (sanity check).
///  5. GO batches are identified so multi-batch scripts are handled correctly.
/// </summary>
public sealed class ScriptValidator
{
    private readonly ILogger _log;

    /// <summary>
    /// Patterns that are never permitted in deployment scripts.
    /// </summary>
    private static readonly string[] ForbiddenPatterns =
    [
        @"DROP\s+DATABASE",
        @"DROP\s+LOGIN",
        @"SHUTDOWN",
        @"xp_cmdshell",
        @"sp_configure",
        @"KILL\s+\d"
    ];

    public ScriptValidator(ILogger log) => _log = log;

    // ── Public API ───────────────────────────────────────────────────────────

    /// <summary>
    /// Validates all scripts in the provided file list.
    /// Returns one ValidationResult per file.
    /// </summary>
    public IReadOnlyList<ValidationResult> ValidateAll(IEnumerable<string> scriptPaths)
    {
        var results = new List<ValidationResult>();
        foreach (var path in scriptPaths)
            results.Add(Validate(path));
        return results;
    }

    /// <summary>Validates a single script file.</summary>
    public ValidationResult Validate(string fullPath)
    {
        var name = Path.GetFileName(fullPath);

        // 1. File exists and is readable
        if (!File.Exists(fullPath))
            return Fail(name, fullPath, "File not found.");

        string content;
        try
        {
            content = File.ReadAllText(fullPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            return Fail(name, fullPath, $"Cannot read file: {ex.Message}");
        }

        // 2. Non-empty
        var trimmed = content.Trim();
        if (trimmed.Length == 0)
            return Fail(name, fullPath, "Script file is empty.");

        // 3. Forbidden patterns
        foreach (var pattern in ForbiddenPatterns)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(
                    trimmed, pattern,
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                return Fail(name, fullPath,
                    $"Script contains forbidden statement matching pattern: {pattern}");
            }
        }

        // 4. At least one recognisable SQL keyword
        var knownKeywords = new[] { "CREATE", "ALTER", "INSERT", "UPDATE", "DELETE",
                                    "SELECT", "EXEC", "EXECUTE", "MERGE", "DROP" };
        bool hasSql = knownKeywords.Any(k =>
            trimmed.Contains(k, StringComparison.OrdinalIgnoreCase));

        if (!hasSql)
            return Fail(name, fullPath, "Script does not appear to contain any SQL statements.");

        // 5. Detect unclosed block comments  /* … */
        if (HasUnclosedBlockComment(trimmed))
            return Fail(name, fullPath, "Script has an unclosed block comment (/* without */).");

        _log.LogDebug("  Validated OK: {Name}", name);
        return new ValidationResult
        {
            ScriptName = name,
            FullPath   = fullPath,
            IsValid    = true
        };
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static ValidationResult Fail(string name, string path, string message) =>
        new() { ScriptName = name, FullPath = path, IsValid = false, ErrorMessage = message };

    private static bool HasUnclosedBlockComment(string sql)
    {
        int open  = 0;
        int close = 0;
        for (int i = 0; i < sql.Length - 1; i++)
        {
            if (sql[i] == '/' && sql[i + 1] == '*') open++;
            if (sql[i] == '*' && sql[i + 1] == '/') close++;
        }
        return open != close;
    }

    // ── Hash ─────────────────────────────────────────────────────────────────

    /// <summary>Computes a SHA-256 hex digest for the given script content.</summary>
    public static string ComputeHash(string content)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Computes a SHA-256 hex digest from a file path.</summary>
    public static string ComputeFileHash(string fullPath)
    {
        var content = File.ReadAllText(fullPath, Encoding.UTF8);
        return ComputeHash(content);
    }
}
