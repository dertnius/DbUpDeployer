using DbUpDeployer.Core.Configuration;
using DbUpDeployer.Core.Models;
using FluentAssertions;

namespace DbUpDeployer.Tests;

public sealed class DeploymentConfigTests
{
    [Fact]
    public void Defaults_AreCorrect()
    {
        var cfg = new DeploymentConfig();

        cfg.SqlInstance.Should().Be("localhost");
        cfg.SystemDatabase.Should().Be("DbDeploySystem");
        cfg.JournalTable.Should().Be("SchemaVersions");
        cfg.TrackingSchema.Should().Be("deploy");
        cfg.StopOnFirstError.Should().BeTrue();
        cfg.ValidateScriptsBeforeDeploy.Should().BeTrue();
        cfg.CreateDatabaseIfNotExists.Should().BeTrue();
        cfg.WhatIf.Should().BeFalse();
        cfg.ScriptCategories.Should().ContainInOrder(
            "UserTypes", "Tables", "Views", "Functions", "StoredProcedures");
    }

    [Fact]
    public void DeploymentResult_Duration_ComputedFromStartAndComplete()
    {
        var start = new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var end   = start.AddSeconds(45);

        var result = new DeploymentResult
        {
            StartedAt    = start,
            CompletedAt  = end,
            Status       = DeploymentStatus.Success
        };

        result.Duration.TotalSeconds.Should().Be(45);
    }

    [Fact]
    public void DeploymentResult_IsSuccess_TrueForSuccessAndWhatIf()
    {
        new DeploymentResult { Status = DeploymentStatus.Success    }.IsSuccess.Should().BeTrue();
        new DeploymentResult { Status = DeploymentStatus.WhatIf     }.IsSuccess.Should().BeTrue();
        new DeploymentResult { Status = DeploymentStatus.Failed     }.IsSuccess.Should().BeFalse();
        new DeploymentResult { Status = DeploymentStatus.PartialSuccess }.IsSuccess.Should().BeFalse();
    }
}
