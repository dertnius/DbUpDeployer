using DbUpDeployer.Core.Configuration;
using DbUpDeployer.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbUpDeployer.Tests;

public sealed class ScriptProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"DbUpTest_{Guid.NewGuid():N}");

    private ScriptProvider BuildProvider(string dbName, List<string>? categories = null)
    {
        var cfg = new DeploymentConfig
        {
            ScriptsRootFolder = _root,
            TargetDatabase    = dbName,
            ScriptCategories  = categories ?? ["UserTypes", "Tables", "Views", "Functions", "StoredProcedures"],
            ScriptPattern     = "*.sql"
        };
        return new ScriptProvider(cfg, NullLogger.Instance);
    }

    private void CreateScript(string dbName, string category, string fileName, string content = "SELECT 1;")
    {
        var dir = Path.Combine(_root, dbName, category);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, fileName), content);
    }

    // ── Tests ─────────────────────────────────────────────────────────────────

    [Fact]
    public void GetScripts_NoFolder_ReturnsEmpty()
    {
        var provider = BuildProvider("NonExistentDb");
        provider.GetScripts().Should().BeEmpty();
    }

    [Fact]
    public void GetScripts_SingleCategory_ReturnsOrderedScripts()
    {
        CreateScript("TestDb", "Tables", "002_dbo.Orders.sql");
        CreateScript("TestDb", "Tables", "001_dbo.Products.sql");

        var scripts = BuildProvider("TestDb").GetScripts();

        scripts.Should().HaveCount(2);
        scripts[0].ScriptName.Should().Be("Tables/001_dbo.Products.sql");
        scripts[1].ScriptName.Should().Be("Tables/002_dbo.Orders.sql");
    }

    [Fact]
    public void GetScripts_MultipleCategories_RespectsConfiguredOrder()
    {
        CreateScript("TestDb2", "StoredProcedures", "usp_Test.sql");
        CreateScript("TestDb2", "Tables",           "dbo.Users.sql");

        var scripts = BuildProvider("TestDb2",
            ["UserTypes", "Tables", "Views", "Functions", "StoredProcedures"]).GetScripts();

        var names = scripts.Select(s => s.Category).ToList();
        names.IndexOf("Tables").Should().BeLessThan(names.IndexOf("StoredProcedures"));
    }

    [Fact]
    public void GetScripts_ScriptName_IncludesCategory()
    {
        CreateScript("TestDb3", "Views", "dbo.vw_Test.sql");

        var scripts = BuildProvider("TestDb3").GetScripts();

        scripts[0].ScriptName.Should().Be("Views/dbo.vw_Test.sql");
    }

    [Fact]
    public void GetScripts_MissingCategoryFolder_IsSkipped()
    {
        CreateScript("TestDb4", "Tables", "dbo.T.sql");
        // No Views folder created

        var scripts = BuildProvider("TestDb4").GetScripts();

        scripts.All(s => s.Category == "Tables").Should().BeTrue();
    }

    [Fact]
    public void DatabaseFolderExists_ExistingFolder_ReturnsTrue()
    {
        Directory.CreateDirectory(Path.Combine(_root, "ExistsDb"));
        BuildProvider("ExistsDb").DatabaseFolderExists().Should().BeTrue();
    }

    [Fact]
    public void DatabaseFolderExists_MissingFolder_ReturnsFalse()
    {
        BuildProvider("GhostDb").DatabaseFolderExists().Should().BeFalse();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
