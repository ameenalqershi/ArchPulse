// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using ArchPulse.Graph;
using ArchPulse.TestJourney;
using Xunit;

namespace ArchPulse.TestJourney.Tests;

public sealed class TestJourneyCommandTests
{
    private const string Sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Theory]
    [InlineData("")]
    [InlineData("--unknown")]
    [InlineData("--trx")]
    [InlineData("--capture")]
    [InlineData("--trx input --tested-sha")]
    [InlineData("--trx input --tested-sha a --tested-sha b")]
    [InlineData("--trx input --unknown")]
    [InlineData("--trx input --store local")]
    [InlineData("--trx input --project Fixture")]
    [InlineData("--trx input --store local --project Fixture")]
    [InlineData("--capture tests/F/F.csproj")]
    [InlineData("--capture tests/F/F.csproj --allow-local-execution --allow-local-execution")]
    [InlineData("--capture tests/F/F.csproj --root local --root other")]
    [InlineData("--capture tests/F/F.csproj --output-dir")]
    public async Task InvalidArgumentsReturnUsageWithoutOutput(string command)
    {
        var args = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = await Execute(args);
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.Output);
        Assert.NotEmpty(result.Error);
    }

    [Fact]
    public async Task ValidImportPreservesResultOnlyEvidence()
    {
        using var fixture = new Fixture();
        var result = await Execute(["--trx", fixture.Trx, "--tested-sha", Sha, "--graph-sha", Sha]);
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output);
        var root = json.RootElement;
        Assert.Equal(TrxEvidenceReader.Schema, root.GetProperty("schema").GetString());
        Assert.Equal(1, root.GetProperty("attemptCount").GetInt32());
        Assert.False(root.GetProperty("methodCallsObserved").GetBoolean());
        Assert.False(root.GetProperty("perTestCoverageProven").GetBoolean());
        Assert.DoesNotContain("private-runner-output", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidXmlAndInvalidRevisionAreSanitized()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.Trx, "<private-runner-output");
        var malformed = await Execute(["--trx", fixture.Trx]);
        AssertRejected(malformed, "TRX import rejected (XmlException).");
        var invalidRevision = await Execute(["--trx", fixture.Trx, "--tested-sha", "invalid"]);
        AssertRejected(invalidRevision, "TRX import rejected (ArgumentException).");
    }

    [Fact]
    public async Task CorrelationRequiresBothExactStoredGraphAndDeclarationSidecar()
    {
        using var fixture = new Fixture();
        string[] args = ["--trx", fixture.Trx, "--tested-sha", Sha, "--graph-sha", Sha,
            "--store", fixture.Path, "--project", "Fixture"];
        AssertRejected(await Execute(args), "TRX import rejected (InvalidDataException).");
        var evidence = new SourceEvidence(Sha, "Fixture.cs", 1, 1, EvidenceKind.Static);
        var graph = new GraphSnapshot("Fixture", Sha,
            [new("project:Fixture", GraphNodeKind.Project, "Fixture", null, evidence)], [], []);
        new GraphSnapshotStore(fixture.Path).Save(graph);
        AssertRejected(await Execute(args), "TRX import rejected (InvalidDataException).");
        new StaticTestAssociationStore(fixture.Path).Save(graph, new StaticTestAssociationReport(
            "archpulse.method-test-associations/v1", "Fixture", Sha, "RoslynStaticDirectOnly",
            "NotRunnerDiscovered", "NoRunOrCoverageReceipts", [], [], []));
        var result = await Execute(args);
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal(TrxSourceCandidateMatcher.Schema, json.RootElement.GetProperty("schema").GetString());
        Assert.Equal("NoTestToSutRuntimeProof", json.RootElement.GetProperty("sutOutcomeEvidence").GetString());
    }

    [Fact]
    public async Task CaptureWithoutTrustedCheckoutDoesNotRunTests()
    {
        using var fixture = new Fixture();
        var output = System.IO.Path.Combine(fixture.Path, "output");
        Directory.CreateDirectory(output);
        var result = await Execute(["--capture", "tests/F/F.csproj", "--root", fixture.Path,
            "--output-dir", output, "--allow-local-execution"]);
        AssertRejected(result, "Local test capture rejected (InvalidDataException).");
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    private static void AssertRejected((int Exit, string Output, string Error) result, string message)
    {
        Assert.Equal(1, result.Exit);
        Assert.Empty(result.Output);
        Assert.Equal(message, result.Error.Trim());
        Assert.DoesNotContain("private-runner-output", result.Error, StringComparison.Ordinal);
    }

    private static async Task<(int Exit, string Output, string Error)> Execute(string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await TestJourneyCommand.RunAsync(args, output, error);
        return (exit, output.ToString(), error.ToString());
    }

    private sealed class Fixture : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-testjourney-command-" + Guid.NewGuid().ToString("N"));
        public string Trx => System.IO.Path.Combine(Path, "input.trx");
        public Fixture()
        {
            Directory.CreateDirectory(Path);
            File.WriteAllText(Trx, """
                <TestRun><Results><UnitTestResult testId="11111111-1111-4111-8111-111111111111"
                  outcome="Passed" duration="00:00:00.001"><Output><StdOut>private-runner-output</StdOut></Output>
                </UnitTestResult></Results></TestRun>
                """);
        }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
