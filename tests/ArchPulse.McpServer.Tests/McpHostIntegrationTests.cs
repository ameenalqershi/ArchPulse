// SPDX-License-Identifier: Apache-2.0
using System.Net.Http.Json;
using System.Text.Json;
using ArchPulse.Graph;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Xunit;

namespace ArchPulse.McpServer.Tests;

public sealed class McpHostIntegrationTests
{
    [Fact]
    public async Task RealLoopbackTransportResolvesRegisteredToolsAndExactGraph()
    {
        using var fixture = new StoreFixture();
        await using var app = McpHost.Build(["--ARCHPULSE_GRAPH_STORE=" + fixture.Path]);
        // Only this test host uses an OS-assigned loopback port; production retains 5231.
        app.Urls.Clear();
        app.Urls.Add("http://127.0.0.1:0");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await app.StartAsync(timeout.Token);
        try
        {
            var address = Assert.Single(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses);
            var uri = new Uri(address);
            Assert.Equal("127.0.0.1", uri.Host);
            using var http = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(10) };
            var health = await http.GetFromJsonAsync<JsonElement>("/health", timeout.Token);
            Assert.False(health.GetProperty("publicDeploymentReady").GetBoolean());
            Assert.Equal("none-localhost-only", health.GetProperty("authorization").GetString());

            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new()
            {
                Endpoint = new Uri(uri, "/mcp")
            }), cancellationToken: timeout.Token);
            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            Assert.Contains(tools, t => t.Name == "archpulse_graph_snapshot");
            Assert.Contains(tools, t => t.Name == "archpulse_linked_tests");
            Assert.Contains(tools, t => t.Name == "archpulse_feature_signals");
            Assert.Contains(tools, t => t.Name == "archpulse_feature_scope");
            Assert.Contains(tools, t => t.Name == "archpulse_feature_reviews");
            Assert.Contains(tools, t => t.Name == "archpulse_datajourney_local");

            var graph = await client.CallToolAsync("archpulse_graph_snapshot",
                new Dictionary<string, object?> { ["project"] = "Fixture", ["revision"] = "rev" },
                cancellationToken: timeout.Token);
            Assert.NotEqual(true, graph.IsError);
            var json = Assert.IsType<JsonElement>(graph.StructuredContent);
            Assert.Equal("rev", json.GetProperty("revision").GetString());
            Assert.Equal("Fixture", json.GetProperty("project").GetString());

            var missing = await client.CallToolAsync("archpulse_graph_snapshot",
                new Dictionary<string, object?> { ["project"] = "Fixture", ["revision"] = "missing" },
                cancellationToken: timeout.Token);
            Assert.True(missing.IsError);

            Assert.NotNull(app.Services.GetRequiredService<StaticTestAssociationStore>());
            Assert.NotNull(app.Services.GetRequiredService<FeatureCatalogStore>());
            Assert.NotNull(app.Services.GetRequiredService<FeatureDiscoveryStore>());
            Assert.NotNull(app.Services.GetRequiredService<FeatureReviewJournal>());
            Assert.NotNull(app.Services.GetRequiredService<LocalDataJourneyStore>());
        }
        finally
        {
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await app.StopAsync(shutdown.Token);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrNonexistentStoreFailsClosedForEveryRegistration(bool nonexistent)
    {
        using var fixture = new StoreFixture();
        string path = nonexistent ? System.IO.Path.Combine(fixture.Path, "missing") : "";
        await using var app = McpHost.Build(["--ARCHPULSE_GRAPH_STORE=" + path]);
        if (nonexistent)
            Assert.Throws<DirectoryNotFoundException>(() => app.Services.GetRequiredService<GraphSnapshotStore>());
        else
            Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<GraphSnapshotStore>());
        Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<StaticTestAssociationStore>());
        Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<FeatureCatalogStore>());
        Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<FeatureDiscoveryStore>());
        Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<FeatureReviewJournal>());
        Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<LocalDataJourneyStore>());
    }

    private sealed class StoreFixture : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "archpulse-mcp-host-" + Guid.NewGuid().ToString("N"));
        public StoreFixture()
        {
            var ev = new SourceEvidence("rev", "Fixture.cs", 1, 1, EvidenceKind.Static);
            new GraphSnapshotStore(Path).Save(new GraphSnapshot("Fixture", "rev",
                [new("project:Fixture", GraphNodeKind.Project, "Fixture", null, ev)], [], []));
        }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
