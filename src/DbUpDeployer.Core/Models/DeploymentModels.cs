namespace DbUpDeployer.Core.Models;

// ── Enumerations ─────────────────────────────────────────────────────────────

public enum DeploymentStatus
{
    Success,
    PartialSuccess,   // some scripts failed but StopOnFirstError = false
    Failed,
    WhatIf            // dry-run, nothing was executed
}

public enum ScriptStatus
{
    Applied,
    Skipped,      // already in journal
    Failed,
    WhatIf,
    ValidationFailed
}

// ── Per-script result ────────────────────────────────────────────────────────

public sealed class ScriptResult
{
    public string ScriptName    { get; init; } = string.Empty;
    public string Category      { get; init; } = string.Empty;
    public string FullPath      { get; init; } = string.Empty;
    public ScriptStatus Status  { get; init; }
    public string? ErrorMessage { get; init; }
    public TimeSpan Duration    { get; init; }
    public DateTime ExecutedAt  { get; init; } = DateTime.UtcNow;
    public string? Hash         { get; init; }   // SHA-256 of script content
}

// ── Validation result ────────────────────────────────────────────────────────

public sealed class ValidationResult
{
    public string ScriptName    { get; init; } = string.Empty;
    public string FullPath      { get; init; } = string.Empty;
    public bool   IsValid       { get; init; }
    public string? ErrorMessage { get; init; }
}

// ── Overall deployment result ────────────────────────────────────────────────

public sealed class DeploymentResult
{
    public string            Database         { get; init; } = string.Empty;
    public string            DeploymentVersion{ get; init; } = string.Empty;
    public string            Environment      { get; init; } = string.Empty;
    public DeploymentStatus  Status           { get; init; }
    public DateTime          StartedAt        { get; init; }
    public DateTime          CompletedAt      { get; set; }
    public TimeSpan          Duration         => CompletedAt - StartedAt;
    public int               TotalScripts     { get; init; }
    public int               AppliedCount     { get; set; }
    public int               SkippedCount     { get; set; }
    public int               FailedCount      { get; set; }
    public List<ScriptResult>Scripts          { get; init; } = [];
    public List<ValidationResult> Validations { get; init; } = [];
    public string?           ErrorMessage     { get; set; }

    /// <summary>True when the deployment had no failures.</summary>
    public bool IsSuccess =>
        Status is DeploymentStatus.Success or DeploymentStatus.WhatIf;
}
