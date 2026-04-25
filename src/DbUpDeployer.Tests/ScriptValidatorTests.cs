using DbUpDeployer.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbUpDeployer.Tests;

public sealed class ScriptValidatorTests : IDisposable
{
    private readonly ScriptValidator _sut = new(NullLogger.Instance);
    private readonly List<string>    _tempFiles = [];

    // ── Helpers ───────────────────────────────────────────────────────────────

    private string WriteTempScript(string content, string? name = null)
    {
        var path = Path.Combine(Path.GetTempPath(),
            name ?? $"test_{Guid.NewGuid():N}.sql");
        File.WriteAllText(path, content);
        _tempFiles.Add(path);
        return path;
    }

    // ── Valid scripts ─────────────────────────────────────────────────────────

    [Fact]
    public void Validate_ValidCreateProcedure_ReturnsValid()
    {
        var path = WriteTempScript("""
            CREATE OR ALTER PROCEDURE [dbo].[usp_Test]
            AS
            BEGIN
                SELECT 1;
            END
            """);

        var result = _sut.Validate(path);

        result.IsValid.Should().BeTrue();
        result.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public void Validate_ValidCreateTable_ReturnsValid()
    {
        var path = WriteTempScript("""
            CREATE TABLE [dbo].[Orders] (
                OrderId   INT IDENTITY(1,1) PRIMARY KEY,
                OrderDate DATETIME2 NOT NULL DEFAULT GETUTCDATE()
            );
            """);

        _sut.Validate(path).IsValid.Should().BeTrue();
    }

    // ── Invalid scripts ───────────────────────────────────────────────────────

    [Fact]
    public void Validate_EmptyFile_ReturnsFail()
    {
        var path = WriteTempScript("   ");
        var result = _sut.Validate(path);
        result.IsValid.Should().BeFalse();
        result.ErrorMessage.Should().Contain("empty");
    }

    [Fact]
    public void Validate_FileNotFound_ReturnsFail()
    {
        var result = _sut.Validate(@"C:\DoesNotExist\fake.sql");
        result.IsValid.Should().BeFalse();
        result.ErrorMessage.Should().Contain("not found");
    }

    [Fact]
    public void Validate_ForbiddenDropDatabase_ReturnsFail()
    {
        var path = WriteTempScript("DROP DATABASE MyDb;");
        var result = _sut.Validate(path);
        result.IsValid.Should().BeFalse();
        result.ErrorMessage.Should().Contain("forbidden");
    }

    [Fact]
    public void Validate_ForbiddenXpCmdShell_ReturnsFail()
    {
        var path = WriteTempScript("EXEC xp_cmdshell 'dir';");
        var result = _sut.Validate(path);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_NoSqlKeywords_ReturnsFail()
    {
        var path = WriteTempScript("-- just a comment, no SQL");
        var result = _sut.Validate(path);
        result.IsValid.Should().BeFalse();
        result.ErrorMessage.Should().Contain("SQL statements");
    }

    [Fact]
    public void Validate_UnclosedBlockComment_ReturnsFail()
    {
        var path = WriteTempScript("/* open comment\nCREATE TABLE t (id INT);");
        var result = _sut.Validate(path);
        result.IsValid.Should().BeFalse();
        result.ErrorMessage.Should().Contain("block comment");
    }

    // ── Batch validation ──────────────────────────────────────────────────────

    [Fact]
    public void ValidateAll_MixedScripts_ReturnsCorrectCounts()
    {
        var valid   = WriteTempScript("CREATE TABLE [dbo].[T1] (Id INT);");
        var invalid = WriteTempScript("   ");  // empty

        var results = _sut.ValidateAll([valid, invalid]);

        results.Should().HaveCount(2);
        results.Count(r =>  r.IsValid).Should().Be(1);
        results.Count(r => !r.IsValid).Should().Be(1);
    }

    // ── Hash ──────────────────────────────────────────────────────────────────

    [Fact]
    public void ComputeHash_SameContent_SameHash()
    {
        var content = "SELECT 1;";
        var h1 = ScriptValidator.ComputeHash(content);
        var h2 = ScriptValidator.ComputeHash(content);
        h1.Should().Be(h2);
    }

    [Fact]
    public void ComputeHash_DifferentContent_DifferentHash()
    {
        var h1 = ScriptValidator.ComputeHash("SELECT 1;");
        var h2 = ScriptValidator.ComputeHash("SELECT 2;");
        h1.Should().NotBe(h2);
    }

    [Fact]
    public void ComputeHash_ReturnsLowercaseHex()
    {
        var hash = ScriptValidator.ComputeHash("SELECT 1;");
        hash.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    // ── Teardown ──────────────────────────────────────────────────────────────

    public void Dispose()
    {
        foreach (var f in _tempFiles)
            if (File.Exists(f)) File.Delete(f);
    }
}
