// SPDX-License-Identifier: Apache-2.0
using ArchPulse.TraceabilityValidator;
using Xunit;

namespace ArchPulse.Tooling.Tests;

public sealed class ValidatorCommandTests
{
    [Theory]
    [InlineData("", "FOUNDATION STRUCTURE VALIDATED", "NOT proof of product functionality")]
    [InlineData("--adr", "ADR CONTRACT VALIDATED", "NOT proof of human review/approval")]
    [InlineData("--handoffs", "ALL HANDOFF CHECKPOINTS VALIDATED", "NOT evidence of external effects")]
    public void RepositoryCommandPreservesScopeAndNonClaims(string scope, string expected, string disclaimer)
    {
        var args = scope.Length == 0 ? Array.Empty<string>() : new[] { scope };
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, RepositoryValidationCommand.Run(args, output, error));
        Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
        Assert.Contains(disclaimer, output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("", "FOUNDATION VALIDATION FAILED")]
    [InlineData("--adr", "ADR VALIDATION FAILED")]
    [InlineData("--handoffs", "HANDOFF VALIDATION FAILED")]
    public void IncompleteRepositoryCannotPassAnyScope(string scope, string expected)
    {
        using var fixture = new EmptyRoot();
        string[] args = scope.Length == 0 ? ["--root", fixture.Path] : ["--root", fixture.Path, scope];
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, RepositoryValidationCommand.Run(args, output, error));
        Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
        Assert.Contains("ERROR ", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--adr --handoffs")]
    [InlineData("--unknown")]
    [InlineData("--root")]
    public void InvalidRepositoryScopesThrowInsteadOfReportingSuccess(string arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Throws<ArgumentException>(() =>
            RepositoryValidationCommand.Run(arguments.Split(' '), output, error));
        Assert.Empty(output.ToString());
    }

    [Theory]
    [InlineData(false, "TRACEABILITY INDEX VALIDATED", "NOT product acceptance")]
    [InlineData(true, "REQUIREMENT BASELINE VALIDATED", "NOT implementation acceptance")]
    public void TraceabilityCommandPreservesProposedStatus(bool baseline, string expected, string disclaimer)
    {
        var args = baseline ? new[] { "--baseline" } : Array.Empty<string>();
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, TraceabilityValidationCommand.Run(args, output, error));
        Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
        Assert.Contains(disclaimer, output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData(false, "TRACEABILITY VALIDATION FAILED")]
    [InlineData(true, "REQUIREMENT BASELINE FAILED")]
    public void MissingTraceabilityEvidenceReturnsFailure(bool baseline, string expected)
    {
        using var fixture = new EmptyRoot();
        string[] args = baseline ? ["--root", fixture.Path, "--baseline"] : ["--root", fixture.Path];
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, TraceabilityValidationCommand.Run(args, output, error));
        Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
        Assert.Contains("ERROR ", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TraceabilityRejectsUnknownArguments()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Throws<ArgumentException>(() => TraceabilityValidationCommand.Run(["--unknown"], output, error));
        Assert.Empty(output.ToString());
    }

    private sealed class EmptyRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-validator-command-" + Guid.NewGuid().ToString("N"));
        public EmptyRoot() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
