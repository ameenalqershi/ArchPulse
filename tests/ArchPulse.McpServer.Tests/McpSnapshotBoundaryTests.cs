// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using ArchPulse.Graph;
using ArchPulse.McpServer;
using ModelContextProtocol.Protocol;
using Xunit;

namespace ArchPulse.McpServer.Tests;

public sealed class McpSnapshotBoundaryTests
{
    [Theory]
    [InlineData("", "r1")]
    [InlineData(" ", "r1")]
    [InlineData("Billing", "")]
    [InlineData("Billing", " ")]
    [InlineData("billing", "r1")]
    [InlineData("Billing", "R1")]
    public void InvalidOrNonExactIdentityReturnsNoGraph(string project, string revision)
    {
        using var fixture = new StoreFixture();
        fixture.Save("Billing", "r1", 2, 1);
        AssertFailure(GraphTools.Snapshot(fixture.Store, project, revision), "No stored graph");
        AssertFailure(GraphTools.OpenGraph(fixture.Store, project, revision), "No stored graph");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverlengthIdentityIsRejectedBeforeStorageLookup(bool projectTooLong)
    {
        using var fixture = new StoreFixture();
        var longKey = new string('a', 161);
        var project = projectTooLong ? longKey : "Billing";
        var revision = projectTooLong ? "r1" : longKey;
        fixture.Save(project, revision, 2, 1);
        AssertFailure(GraphTools.Snapshot(fixture.Store, project, revision), "No stored graph");
    }

    [Fact]
    public void ExactMaximumIdentityLengthRemainsReadable()
    {
        using var fixture = new StoreFixture();
        var project = new string('p', 160);
        var revision = new string('r', 160);
        fixture.Save(project, revision, 2, 1);
        var data = AssertSuccess(GraphTools.Snapshot(fixture.Store, project, revision));
        Assert.Equal(project, data.GetProperty("project").GetString());
        Assert.Equal(revision, data.GetProperty("revision").GetString());
    }

    [Theory]
    [InlineData(5000, 0, false)]
    [InlineData(5001, 0, true)]
    [InlineData(2, 10000, false)]
    [InlineData(2, 10001, true)]
    public void SnapshotAndOpenGraphEnforceIndependentResponseLimits(
        int nodes, int edges, bool rejected)
    {
        using var fixture = new StoreFixture();
        var file = fixture.Save("Billing", "r1", nodes, edges);
        var before = File.ReadAllBytes(file);
        var snapshot = GraphTools.Snapshot(fixture.Store, "Billing", "r1");
        var open = GraphTools.OpenGraph(fixture.Store, "Billing", "r1");
        if (rejected)
        {
            AssertFailure(snapshot, "bounded local MCP response");
            AssertFailure(open, "bounded local MCP response");
        }
        else
        {
            var data = AssertSuccess(snapshot);
            Assert.Equal(nodes, data.GetProperty("nodes").GetArrayLength());
            Assert.Equal(edges, data.GetProperty("edges").GetArrayLength());
            Assert.Equal(data.GetRawText(), AssertSuccess(open).GetRawText());
        }
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Single(Directory.EnumerateFiles(fixture.DirectoryPath));
    }

    private static JsonElement AssertSuccess(CallToolResult response)
    {
        Assert.NotEqual(true, response.IsError);
        return Assert.IsType<JsonElement>(response.StructuredContent);
    }

    private static void AssertFailure(CallToolResult response, string expected)
    {
        Assert.True(response.IsError);
        Assert.Null(response.StructuredContent);
        var message = Assert.IsType<TextContentBlock>(Assert.Single(response.Content));
        Assert.Contains(expected, message.Text, StringComparison.Ordinal);
    }

    private sealed class StoreFixture : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(
            Path.GetTempPath(), "archpulse-mcp-boundaries-" + Guid.NewGuid().ToString("N"));
        public GraphSnapshotStore Store { get; }

        public StoreFixture()
        {
            Directory.CreateDirectory(DirectoryPath);
            Store = new GraphSnapshotStore(DirectoryPath);
        }

        public string Save(string project, string revision, int nodes, int edges)
        {
            var evidence = new SourceEvidence(revision, "Source.cs", 1, 1, EvidenceKind.Static);
            var graphNodes = Enumerable.Range(0, nodes)
                .Select(i => new GraphNode($"n{i}", GraphNodeKind.Method, $"Method{i}", null, evidence))
                .ToArray();
            var graphEdges = Enumerable.Range(0, edges)
                .Select(i => new GraphEdge($"edge{i}", "n0", "n1", "Calls", evidence))
                .ToArray();
            return Store.Save(new GraphSnapshot(project, revision, graphNodes, graphEdges, []));
        }

        public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
    }
}
