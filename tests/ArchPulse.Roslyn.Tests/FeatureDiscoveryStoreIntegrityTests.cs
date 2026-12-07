// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using ArchPulse.Graph;
using Xunit;

namespace ArchPulse.Roslyn.Tests;

public sealed class FeatureDiscoveryStoreIntegrityTests
{
    [Theory]
    [InlineData("\"runtimeStatus\": \"Unknown\"", "\"runtimeStatus\": \"Verified\", \"runtimeStatus\": \"Unknown\"")]
    [InlineData("\"runtimeStatus\": \"Unknown\"", "\"RuntimeStatus\": \"Verified\", \"runtimeStatus\": \"Unknown\"")]
    [InlineData("\"businessClaim\": \"Inferred\"", "\"businessClaim\": \"Verified\", \"businessClaim\": \"Inferred\"")]
    [InlineData("\"kind\": \"Static\"", "\"KIND\": \"Observed\", \"kind\": \"Static\"")]
    public void RejectsAmbiguousTopLevelAndNestedProperties(string original, string duplicate)
    {
        using var f = new Fixture();
        var json = File.ReadAllText(f.Path);
        Assert.Contains(original, json, StringComparison.Ordinal);
        string altered = json.Replace(original, duplicate, StringComparison.Ordinal);
        using var parsed = JsonDocument.Parse(altered);
        File.WriteAllText(f.Path, altered);
        Assert.Throws<InvalidDataException>(() => f.Store.Load(f.Graph));
        Assert.Equal(altered, File.ReadAllText(f.Path));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4194305)]
    public void RejectsOutOfBoundsExistingFileOnLoadAndSave(int length)
    {
        using var f = new Fixture();
        using (var stream = File.OpenWrite(f.Path))
            stream.SetLength(length);
        Assert.Throws<InvalidDataException>(() => f.Store.Load(f.Graph));
        Assert.Throws<InvalidDataException>(() => f.Store.Save(f.Graph, f.Report));
        Assert.Equal(length, new FileInfo(f.Path).Length);
        Assert.Single(Directory.GetFiles(f.DirectoryPath));
    }

    [Fact]
    public void UnambiguousReportRemainsIdempotentAndImmutable()
    {
        using var f = new Fixture();
        byte[] original = File.ReadAllBytes(f.Path);
        Assert.Equal(f.Path, f.Store.Save(f.Graph, f.Report));
        var restored = Assert.IsType<FeatureDiscoveryReport>(f.Store.Load(f.Graph));
        Assert.Equal(EvidenceKind.Inferred, Assert.Single(restored.Signals).BusinessClaim);
        Assert.Throws<InvalidOperationException>(() => f.Store.Save(f.Graph,
            f.Report with { Diagnostics = ["changed"] }));
        Assert.Equal(original, File.ReadAllBytes(f.Path));
    }

    private sealed class Fixture : IDisposable
    {
        public string DirectoryPath { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-feature-integrity-" + Guid.NewGuid().ToString("N"));
        public GraphSnapshot Graph { get; }
        public FeatureDiscoveryReport Report { get; }
        public FeatureDiscoveryStore Store { get; }
        public string Path { get; }

        public Fixture()
        {
            const string symbol = "Billing::M:InvoicesController.CreateInvoice";
            var evidence = new SourceEvidence("rev", "Invoice.cs", 1, 1, EvidenceKind.Static);
            Graph = new("Billing", "rev",
                [new("project:Billing", GraphNodeKind.Project, "Billing", null, evidence),
                 new(symbol, GraphNodeKind.Method, "CreateInvoice()", "project:Billing", evidence)], [], []);
            Report = new(FeatureDiscoveryContract.Schema, Graph.Project, Graph.Revision,
                FeatureDiscoveryContract.Scope, FeatureDiscoveryContract.RuntimeStatus,
                [new("feature-signal:ControllerAction:" + symbol,
                    FeatureSignalKind.ControllerAction, symbol, "create-invoice",
                    "KnownMvcHttpAttributeName;NotRegisteredRoute",
                    "Attribute-name signal only.", evidence, EvidenceKind.Inferred, "POST", null)], []);
            Store = new(DirectoryPath);
            Path = Store.Save(Graph, Report);
        }

        public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
    }
}
