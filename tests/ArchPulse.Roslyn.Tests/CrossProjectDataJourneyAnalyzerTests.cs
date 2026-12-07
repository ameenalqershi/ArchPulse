// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using ArchPulse.Graph;
using ArchPulse.Roslyn;
using Xunit;

namespace ArchPulse.Roslyn.Tests;

public sealed class CrossProjectDataJourneyAnalyzerTests
{
    [Fact]
    public async Task RestoredThreeProjectSolutionProducesOnlySourceBackedBoundedWitnesses()
    {
        var (graph, report) = await new SolutionGraphIndexer()
            .IndexCrossProjectDataJourneyAsync(FixturePath(), "cross-coverage-rev");
        GraphSnapshotStore.Validate(graph);
        Assert.Equal(CrossProjectDataJourneyStore.Schema, report.Schema);
        Assert.Equal(graph.Project, report.Project);
        Assert.Equal(graph.Revision, report.Revision);
        Assert.Equal(EvidenceKind.Static, report.Evidence);
        Assert.Equal("Unknown", report.RuntimeStatus);
        Assert.True(report.Truncated); // Recursive call reaches the analysis guard.

        var named = SinkFrom("Named");
        Assert.Equal(2, named.Hops.Count);
        Assert.All(named.Hops, hop => Assert.Equal(DataJourneyHopKind.Argument, hop.Kind));
        Assert.Contains("Entry::", named.Hops[0].From, StringComparison.Ordinal);
        Assert.Contains("Service::", named.Hops[0].To, StringComparison.Ordinal);
        Assert.Contains("Storage::", named.Hops[1].To, StringComparison.Ordinal);

        var roundTrip = SinkFrom("ReturnRoundTrip");
        Assert.Equal(new[] { DataJourneyHopKind.Argument, DataJourneyHopKind.Return,
            DataJourneyHopKind.Argument }, roundTrip.Hops.Select(h => h.Kind));
        Assert.Equal(roundTrip.Hops[0].Call, roundTrip.Hops[1].Call);

        var source = Assert.Single(report.Findings, flow =>
            flow.SourceMethodSymbolId.Contains(".Read", StringComparison.Ordinal) &&
            flow.Boundary == DataJourneyBoundary.AnnotatedSink);
        Assert.Equal(new[] { DataJourneyHopKind.Return, DataJourneyHopKind.Argument },
            source.Hops.Select(h => h.Kind));

        AssertBoundary("Serialize", DataJourneyBoundary.OpaqueCall);
        AssertBoundary("AsyncBoundary", DataJourneyBoundary.OpaqueCall);
        AssertBoundary("Conditional", DataJourneyBoundary.UnsupportedSyntax);
        AssertBoundary("Recursive", DataJourneyBoundary.AnalysisLimit);
        AssertBoundary("ClaimedSanitizer", DataJourneyBoundary.DeclaredSanitizer);
        AssertBoundary("AssignmentInArgument", DataJourneyBoundary.UnsupportedSyntax);
        AssertBoundary("DynamicSql", DataJourneyBoundary.UnsupportedSyntax);
        AssertBoundary("Reflection", DataJourneyBoundary.UnsupportedSyntax);

        foreach (var method in new[] { "Serialize", "AsyncBoundary", "Conditional",
            "Recursive", "ClaimedSanitizer", "AssignmentInArgument", "DynamicSql",
            "Reflection", "Overwrite", "Unmarked", "WrongArgument" })
            Assert.DoesNotContain(report.Findings, flow => IsOrigin(flow, method) &&
                flow.Boundary == DataJourneyBoundary.AnnotatedSink);

        Assert.NotEmpty(report.Findings);
        Assert.All(report.Findings, flow =>
        {
            Assert.Equal(graph.Revision, flow.Source.Revision);
            Assert.Equal(EvidenceKind.Static, flow.Source.Kind);
            Assert.Equal(graph.Revision, flow.Destination.Revision);
            Assert.Equal(EvidenceKind.Static, flow.Destination.Kind);
            Assert.InRange(flow.Hops.Count, 0, CrossProjectDataJourneyStore.MaxHops);
            var current = flow.SourceMethodSymbolId;
            foreach (var hop in flow.Hops)
            {
                Assert.Equal(current, hop.From);
                Assert.Contains(hop.Call, graph.Edges);
                Assert.Equal("Calls", hop.Call.Relation);
                current = hop.To;
            }
        });

        using var temp = new TempStore();
        var store = new CrossProjectDataJourneyStore(temp.Path);
        store.Save(graph, report);
        var loaded = Assert.IsType<CrossProjectDataJourneyReport>(store.Load(graph));
        var json = JsonSerializer.Serialize(report);
        Assert.Equal(json, JsonSerializer.Serialize(loaded));
        Assert.DoesNotContain("FIXTURE-SECRET-DO-NOT-SERIALIZE", json, StringComparison.Ordinal);
        Assert.DoesNotContain("FIXTURE-PUBLIC-DO-NOT-SERIALIZE", json, StringComparison.Ordinal);

        CrossProjectDataFlow SinkFrom(string method) => Assert.Single(report.Findings,
            flow => IsOrigin(flow, method) && flow.Boundary == DataJourneyBoundary.AnnotatedSink);

        void AssertBoundary(string method, DataJourneyBoundary boundary) =>
            Assert.Contains(report.Findings, flow => IsOrigin(flow, method) && flow.Boundary == boundary);
    }

    [Fact]
    public async Task CrossProjectEntryPointRejectsMissingSolutionAndBlankRevision()
    {
        var indexer = new SolutionGraphIndexer();
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            indexer.AnalyzeCrossProjectDataJourneyAsync(FixturePath() + ".missing", "rev"));
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            indexer.AnalyzeCrossProjectDataJourneyAsync(FixturePath(), " "));
        Assert.Equal("revision", error.ParamName);
    }

    private static bool IsOrigin(CrossProjectDataFlow flow, string method) =>
        flow.SourceMethodSymbolId.Contains(".Entrypoints." + method + "(", StringComparison.Ordinal);

    private static string FixturePath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ArchPulse.sln")))
                return Path.Combine(directory.FullName, "examples", "datajourney-cross-project", "Journey.slnx");
        }
        throw new DirectoryNotFoundException("Cannot find repository root.");
    }

    private sealed class TempStore : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-cross-analyzer-" + Guid.NewGuid().ToString("N"));
        public TempStore() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
