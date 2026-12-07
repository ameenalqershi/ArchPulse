// SPDX-License-Identifier: Apache-2.0
using ArchPulse.Graph;
using ArchPulse.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace ArchPulse.Roslyn.Tests;

public sealed class LocalDataJourneyBoundaryTests
{
    private const string Prefix = """
        using System;
        namespace ArchPulse.DataJourney
        {
            [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Method)]
            public sealed class SensitiveSourceAttribute : Attribute {}
            [AttributeUsage(AttributeTargets.Method)]
            public sealed class SensitiveSinkAttribute : Attribute {}
            [AttributeUsage(AttributeTargets.Method)]
            public sealed class DeclaredSanitizerAttribute : Attribute {}
        }
        namespace Example
        {
            using ArchPulse.DataJourney;
            public static class Flow
            {
                [SensitiveSink] public static void Sink(string value) {}
                [DeclaredSanitizer] public static string Sanitize(string value) => value;
        """;

    [Theory]
    [InlineData(127, true)]
    [InlineData(128, false)]
    public void StraightLineStatementLimitDoesNotFabricateSafety(int assignments, bool analyzed)
    {
        var body = string.Concat(Enumerable.Repeat("token = token;\n", assignments)) + "Sink(token);";
        var (graph, report) = Analyze("public static void Probe([SensitiveSource] string token) {" + body + "}");
        LocalDataJourneyContract.Validate(graph, report);
        if (analyzed)
        {
            var finding = Assert.Single(report.Findings);
            Assert.Equal(LocalFlowOutcome.StaticPossibleRisk, finding.Outcome);
            Assert.Equal(EvidenceKind.Static, finding.Location.Kind);
        }
        else
        {
            Assert.Empty(report.Findings);
            Assert.Contains(report.Diagnostics, d => d.Contains("straight-line analysis bound", StringComparison.Ordinal));
        }
        Assert.Equal("Unknown", report.RuntimeStatus);
    }

    [Theory]
    [InlineData("Sink(((token)));", LocalFlowOutcome.StaticPossibleRisk)]
    [InlineData("var alias = ((token)); Sink(alias);", LocalFlowOutcome.StaticPossibleRisk)]
    [InlineData("Sink(token + \"suffix\");", LocalFlowOutcome.Unknown)]
    [InlineData("while (flag) { Sink(token); break; }", LocalFlowOutcome.Unknown)]
    [InlineData("try { Sink(token); } finally {}", LocalFlowOutcome.Unknown)]
    [InlineData("Sink(Sanitize(other));", LocalFlowOutcome.Unknown)]
    public void UnsupportedExpressionsAndControlFlowNeverBecomePrivacyProof(
        string body, LocalFlowOutcome expected)
    {
        var (graph, report) = Analyze(
            "public static void Probe([SensitiveSource] string token, string other, bool flag) {" + body + "}");
        LocalDataJourneyContract.Validate(graph, report);
        var finding = Assert.Single(report.Findings);
        Assert.Equal(expected, finding.Outcome);
        Assert.Equal(LocalFlowDestination.DeclaredSink, finding.Destination);
        Assert.Equal("rev", finding.Location.Revision);
        Assert.Equal("FlowBoundary.cs", finding.Location.RelativeFile);
        Assert.Equal("Unknown", report.RuntimeStatus);
    }

    [Fact]
    public void ExpressionBodiedMethodIsOutsideLocalSubset()
    {
        var (_, report) = Analyze("public static string Probe([SensitiveSource] string token) => token;");
        Assert.Empty(report.Findings);
        Assert.Equal("Unknown", report.RuntimeStatus);
    }

    private static (GraphSnapshot Graph, LocalDataJourneyReport Report) Analyze(string member)
    {
        var tree = CSharpSyntaxTree.ParseText(Prefix + "\n" + member + "\n}}", path: "FlowBoundary.cs");
        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Corpus", [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var graph = StaticGraphIndexer.IndexCompilation("Corpus", compilation, "rev");
        return (graph, LocalDataJourneyAnalyzer.Analyze(graph,
            [("Corpus", compilation)], Directory.GetCurrentDirectory()));
    }
}
