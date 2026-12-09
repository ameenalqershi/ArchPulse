// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using ArchPulse.Graph;
using Xunit;

namespace ArchPulse.Roslyn.Tests;

public sealed class GraphSnapshotIntegrityTests
{
    private static GraphSnapshot Graph(string project = "Graph", string revision = "r1")
    {
        var evidence = new SourceEvidence(revision, "Source.cs", 1, 2, EvidenceKind.Static);
        return new(project, revision,
        [
            new("root", GraphNodeKind.Solution, "Root", null, evidence),
            new("child", GraphNodeKind.Class, "Child", "root", evidence)
        ],
        [new("call", "root", "child", "Calls", evidence)], []);
    }

    [Theory]
    [InlineData("a\0b", "c")]
    [InlineData("a", "b\0c")]
    public void AmbiguousStorageIdentityIsRejectedBeforeAnyWrite(string project, string revision)
    {
        using var temp = new Temp();
        var store = new GraphSnapshotStore(temp.Path);
        Assert.Throws<InvalidDataException>(() => store.Save(Graph(project, revision)));
        Assert.Throws<ArgumentException>(() => store.Load(project, revision));
        Assert.False(Directory.Exists(temp.Path));
    }

    [Theory]
    [InlineData("node")]
    [InlineData("edge")]
    [InlineData("kind")]
    public void InvalidRecordsFailClosedInsteadOfBeingPersisted(string corruption)
    {
        using var temp = new Temp();
        var graph = Graph();
        var invalid = corruption switch
        {
            "node" => graph with { Nodes = [null!] },
            "edge" => graph with { Edges = [null!] },
            "kind" => graph with { Nodes = [graph.Nodes[0] with { Kind = (GraphNodeKind)999 }] },
            _ => throw new ArgumentOutOfRangeException(nameof(corruption))
        };
        Assert.Throws<InvalidDataException>(() => new GraphSnapshotStore(temp.Path).Save(invalid));
        Assert.False(Directory.Exists(temp.Path));
    }

    [Theory]
    [InlineData("\"Project\": \"Graph\"", "\"Project\": \"forged\", \"Project\": \"Graph\"")]
    [InlineData("\"Revision\": \"r1\"", "\"Revision\": \"wrong\", \"Revision\": \"r1\"")]
    [InlineData("\"Kind\": \"Static\"", "\"Kind\": \"Observed\", \"Kind\": \"Static\"")]
    public void DuplicateIdentityOrEvidencePropertiesAreRejected(string original, string replacement)
    {
        using var temp = new Temp();
        var store = new GraphSnapshotStore(temp.Path);
        string path = store.Save(Graph());
        string json = File.ReadAllText(path);
        Assert.Contains(original, json, StringComparison.Ordinal);
        File.WriteAllText(path, json.Replace(original, replacement, StringComparison.Ordinal));
        Assert.Throws<JsonException>(() => store.Load("Graph", "r1"));
    }

    [Fact]
    public void ValidDistinctIdentitiesRetainStablePathsAndIdempotence()
    {
        using var temp = new Temp();
        var store = new GraphSnapshotStore(temp.Path);
        var a = Graph("a", "bc");
        var b = Graph("ab", "c");
        string first = store.Save(a);
        string second = store.Save(b);
        Assert.NotEqual(first, second);
        Assert.Equal(first, store.Save(a));
        Assert.Equal(second, store.Save(b));
        Assert.Equal("bc", store.Load("a", "bc")!.Revision);
        Assert.Equal("ab", store.Load("ab", "c")!.Project);
    }

    [Theory]
    [InlineData("shorter")]
    [InlineData("longer")]
    [InlineData("same-length")]
    public void ImmutableReplayRejectsTamperingWithoutReplacingOriginalFile(string corruption)
    {
        using var temp = new Temp();
        var store = new GraphSnapshotStore(temp.Path);
        var graph = Graph();
        string path = store.Save(graph);
        byte[] original = File.ReadAllBytes(path);
        byte[] altered = corruption switch
        {
            "shorter" => original[..^1],
            "longer" => original.Append((byte)' ').ToArray(),
            "same-length" => original.Select((b, i) => i == 0 ? (byte)'[' : b).ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(corruption))
        };
        File.WriteAllBytes(path, altered);
        Assert.Throws<InvalidOperationException>(() => store.Save(graph));
        Assert.Equal(altered, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    private sealed class Temp : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-graph-integrity-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
