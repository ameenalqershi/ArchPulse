// SPDX-License-Identifier: Apache-2.0
using ArchPulse.Graph;
using Xunit;

namespace ArchPulse.Roslyn.Tests;

public sealed class CanonicalExpansionBoundaryRegressionTests
{
    private static GraphSnapshot CreateGraph()
    {
        var e = new SourceEvidence("r1", "Source.cs", 1, 2, EvidenceKind.Static);
        return new("project", "r1",
        [
            new("b1", GraphNodeKind.Method, "B1", "b", e),
            new("outside", GraphNodeKind.Class, "Outside", "foreign", e),
            new("b", GraphNodeKind.Class, "B", "root", e),
            new("a1", GraphNodeKind.Method, "A1", "a", e with { Kind = EvidenceKind.Inferred }),
            new("foreign", GraphNodeKind.Solution, "Foreign", null, e),
            new("root", GraphNodeKind.Solution, "Root", null, e),
            new("a", GraphNodeKind.Class, "A", "root", e)
        ],
        [
            new("cross", "a1", "outside", "Calls", e),
            new("cycle", "outside", "a1", "Calls", e)
        ], []);
    }

    [Theory]
    [InlineData("architecture")]
    [InlineData("dependency")]
    [InlineData("feature")]
    [InlineData("data")]
    [InlineData("test")]
    [InlineData("impact")]
    public void LocalLensPreservesIdentityAndCanonicalEvidenceWithoutGrantingAccess(string lens)
    {
        var graph = CreateGraph();
        var scope = LocalViewScopeDescriptor.Create(graph, "a", lens, depth: 8);
        var result = BoundedCanonicalExpansion.Execute(graph, scope);
        Assert.Equal(LocalCanonicalExpansion.ContractSchema, result.Schema);
        Assert.Equal(graph.Project, result.Project);
        Assert.Equal(graph.Revision, result.Revision);
        Assert.Equal("a", result.RootSymbolId);
        Assert.Equal(lens, result.Lens);
        Assert.Equal("AuthorizationNotEvaluated", result.AccessStatus);
        Assert.Equal("NoContinuationAvailable", result.ContinuationStatus);
        Assert.Equal(new[] { "a", "a1" }, result.Nodes.Select(n => n.SymbolId));
        var link = Assert.Single(result.CanonicalLinks);
        Assert.Equal("a", link.ParentSymbolId);
        Assert.Equal("a1", link.ChildSymbolId);
        Assert.Equal(result.Nodes[1].Evidence, link.Evidence);
        Assert.Equal(EvidenceKind.Inferred, link.Evidence.Kind);
        Assert.False(result.Partial);
    }

    [Theory]
    [InlineData(0, 1, 1, 1, 0, false, false)]
    [InlineData(1, 3, 2, 3, 2, false, false)]
    [InlineData(2, 5, 4, 5, 4, false, false)]
    [InlineData(2, 4, 4, 4, 3, true, false)]
    [InlineData(2, 5, 2, 5, 2, false, true)]
    [InlineData(2, 4, 1, 4, 1, true, true)]
    public void IndependentBudgetsReportOnlyActualTruncation(
        int depth, int maxNodes, int maxEdges, int nodes, int links,
        bool nodeTruncated, bool edgeTruncated)
    {
        var graph = CreateGraph();
        var scope = LocalViewScopeDescriptor.Create(graph, "root",
            maxNodes: maxNodes, maxEdges: maxEdges, depth: depth);
        var result = BoundedCanonicalExpansion.Execute(graph, scope);
        Assert.Equal(new[] { "root", "a", "b", "a1", "b1" }.Take(nodes),
            result.Nodes.Select(n => n.SymbolId));
        Assert.Equal(links, result.CanonicalLinks.Count);
        Assert.Equal(nodeTruncated, result.NodeBudgetReached);
        Assert.Equal(edgeTruncated, result.EdgeBudgetReached);
        Assert.Equal(nodeTruncated || edgeTruncated, result.Partial);
        var selected = result.Nodes.ToDictionary(n => n.SymbolId);
        Assert.All(result.CanonicalLinks, link =>
        {
            Assert.True(selected.ContainsKey(link.ParentSymbolId));
            Assert.Equal(link.ParentSymbolId, selected[link.ChildSymbolId].ParentSymbolId);
            Assert.Equal(selected[link.ChildSymbolId].Evidence, link.Evidence);
        });
    }

    [Fact]
    public void PermutedInputHasIdenticalCanonicalWireProjection()
    {
        var graph = CreateGraph();
        var scope = LocalViewScopeDescriptor.Create(graph, "root", depth: 8);
        var first = BoundedCanonicalExpansion.Execute(graph, scope);
        var second = BoundedCanonicalExpansion.Execute(graph with
        {
            Nodes = graph.Nodes.Reverse().ToArray(),
            Edges = graph.Edges.Reverse().ToArray()
        }, scope);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(first),
            System.Text.Json.JsonSerializer.Serialize(second));
    }

    [Theory]
    [InlineData(999, false)]
    [InlineData(1000, true)]
    public void ExactNodeCeilingAndOneBeyondRemainDeterministicallyBounded(
        int childCount, bool truncated)
    {
        var e = new SourceEvidence("r1", "Source.cs", 1, 2, EvidenceKind.Static);
        var children = Enumerable.Range(0, childCount)
            .Select(i => new GraphNode($"child:{i:D4}", GraphNodeKind.Class, $"Child {i}", "root", e))
            .Reverse();
        var graph = new GraphSnapshot("project", "r1",
            children.Append(new GraphNode("root", GraphNodeKind.Solution, "Root", null, e)).ToArray(),
            [], []);
        var scope = LocalViewScopeDescriptor.Create(graph, "root", maxNodes: 1000,
            maxEdges: 2000, depth: 8);
        var result = BoundedCanonicalExpansion.Execute(graph, scope);
        Assert.Equal(1000, result.Nodes.Count);
        Assert.Equal(999, result.CanonicalLinks.Count);
        Assert.Equal("root", result.Nodes[0].SymbolId);
        Assert.Equal("child:0998", result.Nodes[^1].SymbolId);
        Assert.Equal(truncated, result.NodeBudgetReached);
        Assert.Equal(truncated, result.Partial);
        Assert.False(result.EdgeBudgetReached);
    }

    [Fact]
    public void CorruptCanonicalOwnershipAndForeignEvidenceFailBeforeProjection()
    {
        var graph = CreateGraph();
        var scope = LocalViewScopeDescriptor.Create(graph, "root", depth: 8);
        var cycle = graph with
        {
            Nodes = graph.Nodes.Select(n => n.SymbolId == "root"
                ? n with { ParentSymbolId = "a1" } : n).ToArray()
        };
        Assert.Throws<InvalidDataException>(() => BoundedCanonicalExpansion.Execute(cycle, scope));
        var foreignEvidence = graph with
        {
            Nodes = graph.Nodes.Select(n => n.SymbolId == "outside"
                ? n with { Evidence = n.Evidence with { Revision = "r2" } } : n).ToArray()
        };
        Assert.Throws<InvalidDataException>(() =>
            BoundedCanonicalExpansion.Execute(foreignEvidence, scope));
    }
}
