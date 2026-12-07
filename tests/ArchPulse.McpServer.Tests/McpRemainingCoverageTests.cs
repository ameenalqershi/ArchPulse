// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using ArchPulse.Graph;
using ArchPulse.McpServer;
using ModelContextProtocol.Protocol;
using Xunit;

namespace ArchPulse.McpServer.Tests;

public sealed class McpRemainingCoverageTests
{
    [Theory]
    [InlineData(500, false)]
    [InlineData(501, true)]
    public void FeatureSignalResponseCeilingIsEnforced(int count, bool rejected)
    {
        using var f = new Fixture(count);
        var store = new FeatureDiscoveryStore(f.Path);
        var signals = f.Graph.Nodes.Select(node => new FeatureCandidateSignal(
            "feature-signal:NamedHandler:" + node.SymbolId, FeatureSignalKind.NamedHandler,
            node.SymbolId, "candidate-feature", "HandlerTypeAndMethodNaming;NotRuntimeRegistration",
            "Candidate source signal", node.Evidence, EvidenceKind.Inferred, null, null)).ToArray();
        store.Save(f.Graph, new FeatureDiscoveryReport(FeatureDiscoveryContract.Schema,
            "Billing", "rev", FeatureDiscoveryContract.Scope, "Unknown", signals, []));
        var result = GraphTools.FeatureSignals(f.Graphs, store, "Billing", "rev");
        if (rejected)
            AssertError(result, "bounded MCP response");
        else
            Assert.Equal(count, Assert.IsType<JsonElement>(result.StructuredContent)
                .GetProperty("signals").GetArrayLength());
    }

    [Fact]
    public void MalformedFeatureSignalsReturnOnlySanitizedError()
    {
        using var f = new Fixture(2);
        var store = new FeatureDiscoveryStore(f.Path);
        var path = store.Save(f.Graph, new FeatureDiscoveryReport(FeatureDiscoveryContract.Schema,
            "Billing", "rev", FeatureDiscoveryContract.Scope, "Unknown", [], []));
        File.WriteAllText(path, "{");
        AssertError(GraphTools.FeatureSignals(f.Graphs, store, "Billing", "rev"), "unreadable");
    }

    [Theory]
    [InlineData(10000, false)]
    [InlineData(10001, true)]
    public void DenseFeatureScopeHonorsEdgeCeiling(int count, bool rejected)
    {
        using var f = new Fixture(2, count);
        var store = new FeatureCatalogStore(f.Path);
        store.Save(f.Graph, f.Catalog());
        var result = GraphTools.FeatureScope(f.Graphs, store, "Billing", "rev", "candidate-feature");
        if (rejected)
            AssertError(result, "bounded local MCP response");
        else
            Assert.Equal(count, Assert.IsType<JsonElement>(result.StructuredContent)
                .GetProperty("staticEdges").GetArrayLength());
    }

    [Fact]
    public void MalformedCatalogCannotBecomeScopeReviewOrImpactAssertion()
    {
        using var f = new Fixture(2);
        var store = new FeatureCatalogStore(f.Path);
        var path = store.Save(f.Graph, f.Catalog());
        f.Graphs.Save(f.Graph with
        {
            Revision = "next",
            Nodes = f.Graph.Nodes.Select(node => node with
                { Evidence = node.Evidence with { Revision = "next" } }).ToArray()
        });
        File.WriteAllText(path, "{");
        AssertError(GraphTools.FeatureScope(f.Graphs, store, "Billing", "rev", "candidate-feature"),
            "malformed");
        AssertError(GraphTools.FeatureReviews(f.Graphs, store, new FeatureReviewJournal(f.Path),
            "Billing", "rev"), "cannot be parsed");
        AssertError(GraphTools.FeatureImpact(f.Graphs, store, "Billing", "rev", "next"), "unreadable");
    }

    [Fact]
    public void PathTraversalCannotExceedFiveThousandVisitedSymbols()
    {
        using var f = new Fixture(5001, chain: true);
        AssertError(GraphTools.Path(f.Graphs, "Billing", "rev", "n0", "n5000"),
            "safety limit exceeded");
    }

    [Fact]
    public void InvalidGuardianRuleDoesNotReturnPolicyAssertions()
    {
        using var f = new Fixture(2);
        AssertError(GraphTools.GuardianCheck(f.Graphs, "Billing", "rev", "", "Billing", "Calls"),
            "concrete project and relation");
    }

    private static void AssertError(CallToolResult result, string message)
    {
        Assert.True(result.IsError);
        Assert.Null(result.StructuredContent);
        Assert.Contains(message, Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text,
            StringComparison.Ordinal);
    }

    private sealed class Fixture : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-mcp-remaining-" + Guid.NewGuid().ToString("N"));
        public GraphSnapshot Graph { get; }
        public GraphSnapshotStore Graphs { get; }

        public Fixture(int nodeCount, int edgeCount = 0, bool chain = false)
        {
            var evidence = new SourceEvidence("rev", "Fixture.cs", 1, 1, EvidenceKind.Static);
            var nodes = Enumerable.Range(0, nodeCount)
                .Select(i => new GraphNode($"n{i}", GraphNodeKind.Method, $"Method{i}", null, evidence))
                .ToArray();
            var edges = Enumerable.Range(0, chain ? nodeCount - 1 : edgeCount)
                .Select(i => new GraphEdge($"edge{i}", chain ? $"n{i}" : "n0",
                    chain ? $"n{i + 1}" : "n1", "Calls", evidence)).ToArray();
            Graph = new GraphSnapshot("Billing", "rev", nodes, edges, []);
            Graphs = new GraphSnapshotStore(Path);
            Graphs.Save(Graph);
        }

        public FeatureCatalog Catalog() => new(FeatureAtlas.Schema, "Billing", "rev",
            [new BusinessFeature("candidate-feature", "Candidate", "Source only", "Billing",
                FeatureCriticality.P1, [], [],
                Graph.Nodes.Select(n => new FeatureMembership(n.SymbolId, "Candidate",
                    EvidenceKind.Inferred)).ToArray())]);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
