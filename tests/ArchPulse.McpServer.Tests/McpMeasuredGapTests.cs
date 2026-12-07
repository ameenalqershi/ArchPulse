// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using ArchPulse.Graph;
using ArchPulse.McpServer;
using ModelContextProtocol.Protocol;
using Xunit;

namespace ArchPulse.McpServer.Tests;

public sealed class McpMeasuredGapTests
{
    [Theory]
    [InlineData("{", "malformed")]
    [InlineData("{}", "validation")]
    public void InvalidTestLinkDocumentsReturnSanitizedErrors(string document, string message)
    {
        using var fixture = new Fixture();
        var links = new StaticTestAssociationStore(fixture.Path);
        var path = links.Save(fixture.Graph, new StaticTestAssociationReport(
            "archpulse.method-test-associations/v1", "Billing", "rev",
            "RoslynStaticDirectOnly", "NotRunnerDiscovered", "NoRunOrCoverageReceipts",
            [], [], []));
        File.WriteAllText(path, document);
        AssertError(GraphTools.LinkedTests(fixture.Graphs, links, "Billing", "rev", Fixture.Method),
            message);
    }

    [Theory]
    [InlineData(500, false)]
    [InlineData(501, true)]
    public void LocalDataJourneyResponseCeilingIsIndependentOfStoreLimit(int count, bool rejected)
    {
        using var fixture = new Fixture();
        var journeys = new LocalDataJourneyStore(fixture.Path);
        var findings = Enumerable.Range(0, count).Select(i => new LocalDataFlowFinding(
            Fixture.Method, "annotated-sink:M:Example.Sink", LocalFlowDestination.DeclaredSink,
            LocalFlowOutcome.StaticPossibleRisk, Fixture.Method + "::parameter:input",
            fixture.Evidence with { Line = i + 10 })).ToArray();
        journeys.Save(fixture.Graph, new LocalDataJourneyReport(LocalDataJourneyContract.Schema,
            "Billing", "rev", LocalDataJourneyContract.Scope, LocalDataJourneyContract.RuntimeStatus,
            findings, []));
        var response = GraphTools.LocalDataJourney(fixture.Graphs, journeys, "Billing", "rev");
        if (rejected)
        {
            AssertError(response, "bounded local MCP response");
            return;
        }
        Assert.NotEqual(true, response.IsError);
        var json = Assert.IsType<JsonElement>(response.StructuredContent);
        Assert.Equal(count, json.GetProperty("findings").GetArrayLength());
        Assert.Equal("Unknown", json.GetProperty("runtimeStatus").GetString());
    }

    [Fact]
    public void InvalidDataJourneyEvidenceIsNotReturnedAsAnAssertion()
    {
        using var fixture = new Fixture();
        var journeys = new LocalDataJourneyStore(fixture.Path);
        var path = journeys.Save(fixture.Graph, new LocalDataJourneyReport(LocalDataJourneyContract.Schema,
            "Billing", "rev", LocalDataJourneyContract.Scope, LocalDataJourneyContract.RuntimeStatus,
            [], []));
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Unknown\"", "\"Observed\"", StringComparison.Ordinal));
        AssertError(GraphTools.LocalDataJourney(fixture.Graphs, journeys, "Billing", "rev"),
            "source evidence failed validation");
    }

    [Fact]
    public void PathWithUnknownEndpointDoesNotInventAnEmptySuccessfulRoute()
    {
        using var fixture = new Fixture();
        AssertError(GraphTools.Path(fixture.Graphs, "Billing", "rev", Fixture.Method, "absent"),
            "does not exist");
    }

    [Fact]
    public void FeatureSlugValidationRejectsOverlengthBeforeCatalogLookup()
    {
        using var fixture = new Fixture();
        var catalog = new FeatureCatalogStore(fixture.Path);
        AssertError(GraphTools.FeatureScope(fixture.Graphs, catalog, "Billing", "rev", new string('a', 65)),
            "bounded feature slug");
    }

    private static void AssertError(CallToolResult result, string message)
    {
        Assert.True(result.IsError);
        Assert.Null(result.StructuredContent);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
        Assert.Contains(message, text.Text, StringComparison.Ordinal);
    }

    private sealed class Fixture : IDisposable
    {
        public const string Method = "Billing::M:Example.Run(System.String)";
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-mcp-measured-gap-" + Guid.NewGuid().ToString("N"));
        public SourceEvidence Evidence { get; } = new("rev", "Example.cs", 1, 1, EvidenceKind.Static);
        public GraphSnapshot Graph { get; }
        public GraphSnapshotStore Graphs { get; }

        public Fixture()
        {
            Graphs = new GraphSnapshotStore(Path);
            Graph = new GraphSnapshot("Billing", "rev",
                [new("project:Billing", GraphNodeKind.Project, "Billing", null, Evidence),
                 new(Method, GraphNodeKind.Method, "Run", "project:Billing", Evidence)], [], []);
            Graphs.Save(Graph);
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
