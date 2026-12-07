// SPDX-License-Identifier: Apache-2.0
using ArchPulse.Graph;
using ArchPulse.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace ArchPulse.Roslyn.Tests;

public sealed class StaticSourceBoundaryTests
{
    [Fact]
    public void DirectoryIndexExcludesBuildArtifactsAndGitMetadata()
    {
        using var fixture = new SourceDirectory();
        fixture.Write("src/Outer.cs", "namespace Sample; public class Outer { public int Value { get; set; } }");
        fixture.Write("src/More.cs", "namespace Sample; public interface IContract {} public struct Value {} public record Receipt(int Id); public enum State { New }");
        foreach (var directory in new[] { "bin", "obj", ".git", "src/bin", "src/obj", "src/.git" })
            fixture.Write(directory + "/Generated.cs", "public class Generated {}");
        var graph = StaticGraphIndexer.IndexDirectory("Sample", fixture.Path, "rev");
        GraphSnapshotStore.Validate(graph);
        Assert.Empty(graph.Diagnostics);
        Assert.DoesNotContain(graph.Nodes, n => n.Label.Contains("Generated", StringComparison.Ordinal));
        var property = Assert.Single(graph.Nodes, n => n.Kind == GraphNodeKind.Property);
        Assert.Equal("Value", property.Label);
        Assert.Equal("src/Outer.cs", property.Evidence.RelativeFile);
        var owner = Assert.Single(graph.Nodes, n => n.SymbolId == property.ParentSymbolId);
        Assert.Equal(GraphNodeKind.Class, owner.Kind);
        foreach (var kind in new[] { GraphNodeKind.Interface, GraphNodeKind.Struct, GraphNodeKind.Record, GraphNodeKind.Enum })
            Assert.Single(graph.Nodes, n => n.Kind == kind);
        Assert.All(graph.Nodes, n => Assert.Equal("rev", n.Evidence.Revision));
    }

    [Fact]
    public void MissingDirectoryIsNotAnEmptySuccessfulGraph()
    {
        using var fixture = new SourceDirectory();
        Assert.Throws<DirectoryNotFoundException>(() =>
            StaticGraphIndexer.IndexDirectory("Sample", System.IO.Path.Combine(fixture.Path, "missing"), "rev"));
    }

    [Theory]
    [InlineData("", "rev", "projectName")]
    [InlineData(" ", "rev", "projectName")]
    [InlineData("Sample", "", "revision")]
    [InlineData("Sample", " ", "revision")]
    public void CompilationRequiresExactNonBlankIdentity(string project, string revision, string parameter)
    {
        var compilation = CSharpCompilation.Create("Sample");
        var failure = Assert.Throws<ArgumentException>(() =>
            StaticGraphIndexer.IndexCompilation(project, compilation, revision));
        Assert.Equal(parameter, failure.ParamName);
    }

    [Fact]
    public void UnknownInvocationRemainsDiagnosticWithoutInventedEdge()
    {
        var graph = StaticGraphIndexer.IndexSources("Sample",
            new Dictionary<string, string> { ["Source.cs"] = "public class Example { public void Run() => Missing(); }" }, "rev");
        Assert.Empty(graph.Edges);
        Assert.Contains(graph.Diagnostics, d => d == "Unknown call: Source.cs:1");
        Assert.Contains(graph.Diagnostics, d => d.Contains("CS0103", StringComparison.Ordinal));
    }

    [Fact]
    public void LocalFunctionDoesNotBecomeInventedCanonicalMethod()
    {
        var graph = StaticGraphIndexer.IndexSources("Sample",
            new Dictionary<string, string> { ["Source.cs"] = "public class Example { public void Run() { void Local() {} Local(); } }" }, "rev");
        Assert.Empty(graph.Diagnostics);
        Assert.Single(graph.Nodes, n => n.Kind == GraphNodeKind.Method);
        Assert.Empty(graph.Edges);
    }

    private sealed class SourceDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-index-boundary-" + Guid.NewGuid().ToString("N"));
        public SourceDirectory() => Directory.CreateDirectory(Path);
        public void Write(string relative, string source)
        {
            var file = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, source);
        }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
