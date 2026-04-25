# DbUpDeployer

A production-grade .NET 8 database deployment tool built on **DbUp**, designed to deploy SQL Server 2019 scripts via Ansible using Windows authentication.

---

## Architecture

```
DbUpDeployer.sln
├── src/
│   ├── DbUpDeployer.Core/              ← class library
│   │   ├── Configuration/
│   │   │   └── DeploymentConfig.cs     ← all settings in one POCO
│   │   ├── Infrastructure/
│   │   │   ├── ConnectionFactory.cs    ← Windows auth connections
│   │   │   └── SystemDatabaseManager.cs← cross-DB tracking schema
│   │   ├── Models/
│   │   │   └── DeploymentModels.cs     ← result/status types
│   │   └── Services/
│   │       ├── ScriptProvider.cs       ← discovers scripts from folder tree
│   │       ├── ScriptValidator.cs      ← pre-flight checks + SHA-256 hash
│   │       └── DeploymentEngine.cs     ← orchestrates the full pipeline
│   │
│   ├── DbUpDeployer/                   ← console entry point
│   │   ├── Program.cs                  ← DI, config, multi-DB loop
│   │   └── appsettings.json            ← defaults
│   │
│   └── DbUpDeployer.Tests/             ← xUnit unit tests
│
└── deploy_databases.yml                ← Ansible playbook
```

---

## Script Folder Structure

```
D:\Before\
└── <DatabaseName>\
    ├── UserTypes\         ← deployed first
    ├── Tables\
    ├── Views\
    ├── Functions\
    └── StoredProcedures\  ← deployed last
```

Scripts within each category folder are **sorted alphabetically**, so prefix with a version number to control order:

```
Tables/
  001_dbo.Customers.sql
  002_dbo.Orders.sql
  003_dbo.OrderLines.sql
```

---

## System Database Tracking

When `SystemDatabase` is set (default: `DbDeploySystem`), the tool maintains a tracking schema in that database:

```sql
[deploy].[DeploymentRuns]   -- one row per deployment run
[deploy].[ScriptHistory]    -- one row per script, linked to its run
```

This gives you a full audit trail across **all** databases from a single location:

```sql
-- What ran against AppDB in the last 30 days?
SELECT r.DeploymentVersion, r.Environment, r.Status,
       r.StartedAt, r.AppliedCount, r.FailedCount,
       h.Category, h.ScriptName, h.Status, h.DurationMs
FROM   deploy.DeploymentRuns r
JOIN   deploy.ScriptHistory  h ON h.RunId = r.RunId
WHERE  r.TargetDatabase = 'AppDB'
  AND  r.StartedAt >= DATEADD(DAY, -30, GETUTCDATE())
ORDER  BY r.StartedAt DESC, h.HistoryId;
```

---

## DbUp Journal (per-database)

Each target database gets a standard DbUp journal table:

```sql
[dbo].[SchemaVersions]  -- tracks which scripts have been applied
```

Scripts already present in the journal are **skipped** on subsequent runs (idempotent).

---

## Configuration

All settings live under the `Deployment:` key and can be set in `appsettings.json`, environment variables, or CLI arguments.

| Key | Default | Description |
|-----|---------|-------------|
| `SqlInstance` | `localhost` | SQL Server instance |
| `TargetDatabase` | _(empty)_ | Comma-separated databases; empty = auto-discover |
| `SystemDatabase` | `DbDeploySystem` | Cross-DB tracking database |
| `ScriptsRootFolder` | `D:\Before` | Root folder for script trees |
| `ScriptCategories` | `UserTypes,Tables,Views,Functions,StoredProcedures` | Deployment order |
| `JournalTable` | `SchemaVersions` | DbUp journal table |
| `DeploymentVersion` | `0.0.0` | Version label written to tracking |
| `Environment` | `DEV` | Environment label |
| `WhatIf` | `false` | Dry run – validate without executing |
| `StopOnFirstError` | `true` | Abort on first failure |
| `ValidateScriptsBeforeDeploy` | `true` | Pre-flight validation |
| `CreateDatabaseIfNotExists` | `true` | Auto-create target DB |

### Environment variables (for CI/CD)

```bash
Deployment__TargetDatabase=AppDB
Deployment__DeploymentVersion=2.1.0
Deployment__Environment=PROD
```

---

## Building

```bash
# Restore + build
dotnet build DbUpDeployer.sln

# Run tests
dotnet test DbUpDeployer.sln

# Publish self-contained single file for deployment
dotnet publish src/DbUpDeployer/DbUpDeployer.csproj \
  -c Release \
  -r win-x64 \
  --self-contained false \
  -o ./publish
```

---

## Running Locally

```powershell
# All databases auto-discovered under D:\Before
.\DbUpDeployer.exe

# Specific databases
.\DbUpDeployer.exe --Deployment:TargetDatabase=AppDB,ReportDB

# Dry-run (validate only)
.\DbUpDeployer.exe --Deployment:WhatIf=true

# PROD release
.\DbUpDeployer.exe `
  --Deployment:TargetDatabase=AppDB `
  --Deployment:DeploymentVersion=2.1.0 `
  --Deployment:Environment=PROD
```

---

## Ansible Usage

```bash
# All databases, DEV
ansible-playbook deploy_databases.yml -i inventory.ini

# Specific databases
ansible-playbook deploy_databases.yml -i inventory.ini \
  -e "target_databases=AppDB,ReportDB"

# PROD release
ansible-playbook deploy_databases.yml -i inventory.ini \
  -e "target_databases=AppDB" \
  -e "deployment_version=2.1.0" \
  -e "deploy_environment=PROD"

# Dry-run first
ansible-playbook deploy_databases.yml -i inventory.ini \
  -e "what_if=true"
```

---

## Script Validation Checks

Before any script is executed, the validator checks:

1. **File readable** – file exists and is valid UTF-8
2. **Non-empty** – at least one non-whitespace character
3. **Forbidden statements** – rejects `DROP DATABASE`, `DROP LOGIN`, `SHUTDOWN`, `xp_cmdshell`, `sp_configure`, `KILL`
4. **SQL content** – must contain at least one recognisable DDL/DML keyword
5. **Unclosed block comments** – mismatched `/*` / `*/` pairs

If any script fails validation, **no scripts are executed** for that database.

---

## Exit Codes

| Code | Meaning |
|------|---------|
| `0` | All databases deployed successfully |
| `1` | One or more databases had failures |
