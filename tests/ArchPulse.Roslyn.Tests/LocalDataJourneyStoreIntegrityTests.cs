// SPDX-License-Identifier: Apache-2.0
using ArchPulse.Graph;
using Xunit;

namespace ArchPulse.Roslyn.Tests;

public sealed class LocalDataJourneyStoreIntegrityTests
{
    [Theory]
    [InlineData("\"runtimeStatus\": \"Unknown\"", "\"runtimeStatus\": \"Observed\", \"runtimeStatus\": \"Unknown\"")]
    [InlineData("\"runtimeStatus\": \"Unknown\"", "\"RuntimeStatus\": \"Observed\", \"runtimeStatus\": \"Unknown\"")]
    [InlineData("\"outcome\": \"StaticPossibleRisk\"", "\"outcome\": \"NoCandidateInSubset\", \"outcome\": \"StaticPossibleRisk\"")]
    [InlineData("\"kind\": \"Static\"", "\"KIND\": \"Verified\", \"kind\": \"Static\"")]
    public void AmbiguousRootAndNestedPropertiesAreRejected(string original, string duplicate)
    {
        using var f = new Fixture();
        var json = File.ReadAllText(f.Path);
        Assert.Contains(original, json, StringComparison.Ordinal);
        string altered = json.Replace(original, duplicate, StringComparison.Ordinal);
        File.WriteAllText(f.Path, altered);
        Assert.Throws<InvalidDataException>(() => f.Store.Load(f.Graph));
        Assert.Equal(altered, File.ReadAllText(f.Path));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4194305)]
    public void InvalidExistingLengthRejectsLoadAndReplay(int length)
    {
        using var f = new Fixture();
        using (var file = File.OpenWrite(f.Path))
            file.SetLength(length);
        Assert.Throws<InvalidDataException>(() => f.Store.Load(f.Graph));
        Assert.Throws<InvalidDataException>(() => f.Store.Save(f.Graph, f.Report));
        Assert.Equal(length, new FileInfo(f.Path).Length);
        Assert.Single(Directory.GetFiles(f.DirectoryPath));
    }

    [Fact]
    public void ValidReportRemainsIdempotentAndImmutable()
    {
        using var f = new Fixture();
        byte[] before = File.ReadAllBytes(f.Path);
        Assert.Equal(f.Path, f.Store.Save(f.Graph, f.Report));
        var restored = Assert.IsType<LocalDataJourneyReport>(f.Store.Load(f.Graph));
        Assert.Equal(LocalFlowOutcome.StaticPossibleRisk, Assert.Single(restored.Findings).Outcome);
        Assert.Equal("Unknown", restored.RuntimeStatus);
        Assert.Throws<InvalidOperationException>(() => f.Store.Save(f.Graph,
            f.Report with { Diagnostics = ["changed"] }));
        Assert.Equal(before, File.ReadAllBytes(f.Path));
    }

    private sealed class Fixture : IDisposable
    {
        public string DirectoryPath { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-datajourney-integrity-" + Guid.NewGuid().ToString("N"));
        public GraphSnapshot Graph { get; }
        public LocalDataJourneyReport Report { get; }
        public LocalDataJourneyStore Store { get; }
        public string Path { get; }

        public Fixture()
        {
            const string method = "Corpus::M:Flows.Unsafe";
            var evidence = new SourceEvidence("rev", "Flows.cs", 8, 2, EvidenceKind.Static);
            Graph = new("Corpus", "rev",
                [new("project:Corpus", GraphNodeKind.Project, "Corpus", null, evidence),
                 new(method, GraphNodeKind.Method, "Unsafe()", "project:Corpus", evidence)], [], []);
            Report = new(LocalDataJourneyContract.Schema, Graph.Project, Graph.Revision,
                LocalDataJourneyContract.Scope, LocalDataJourneyContract.RuntimeStatus,
                [new(method, "Corpus::M:Flows.Sink", LocalFlowDestination.DeclaredSink,
                    LocalFlowOutcome.StaticPossibleRisk, method + "::parameter:token", evidence)], []);
            Store = new(DirectoryPath);
            Path = Store.Save(Graph, Report);
        }

        public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
    }
}
