// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Xunit;

namespace ArchPulse.LicenseAudit.Tests;

public sealed class LicenseAuditCommandTests
{
    [Theory]
    [InlineData("")]
    [InlineData("--unknown")]
    [InlineData("--repo")]
    [InlineData("--repo repo --packages")]
    [InlineData("--repo repo --policy")]
    [InlineData("--repo repo --output")]
    [InlineData("--repo repo --unknown")]
    public void InvalidArgumentsReturnUsageOrOptionError(string command)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, LicenseAuditCommand.Run(command.Split(' ', StringSplitOptions.RemoveEmptyEntries), output, error));
        Assert.Empty(output.ToString());
        Assert.NotEmpty(error.ToString());
    }

    [Theory]
    [InlineData("MIT", 0)]
    [InlineData("GPL-3.0-only", 1)]
    public void MetadataAuditWritesReportAndCorrectExitCode(string license, int expected)
    {
        using var fixture = new Fixture(license);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(expected, LicenseAuditCommand.Run(fixture.Args, output, error));
        using var json = JsonDocument.Parse(File.ReadAllText(fixture.Report));
        Assert.Equal(expected == 0, json.RootElement.GetProperty("passed").GetBoolean());
        Assert.Single(json.RootElement.GetProperty("packages").EnumerateArray());
        Assert.Contains("fixture.one@1.2.3", output.ToString(), StringComparison.Ordinal);
        if (expected == 0)
            Assert.Empty(error.ToString());
        else
            Assert.Contains("ERROR ", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingPackageMetadataDoesNotWriteSuccessfulReport()
    {
        using var fixture = new Fixture("MIT");
        File.Delete(fixture.Nuspec);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, LicenseAuditCommand.Run(fixture.Args, output, error));
        Assert.Contains("NuGet metadata audit error:", error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.Report));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "archpulse-license-command-" + Guid.NewGuid().ToString("N"));
        public string Repo => Path.Combine(_root, "repo");
        public string Cache => Path.Combine(_root, "cache");
        public string Policy => Path.Combine(_root, "policy.json");
        public string Report => Path.Combine(_root, "out", "audit.json");
        public string Nuspec => Path.Combine(Cache, "fixture.one", "1.2.3", "fixture.one.nuspec");
        public string[] Args => ["--repo", Repo, "--packages", Cache, "--policy", Policy, "--output", Report, "--require-complete"];

        public Fixture(string license)
        {
            Directory.CreateDirectory(Repo);
            Directory.CreateDirectory(Path.GetDirectoryName(Nuspec)!);
            File.WriteAllText(Nuspec, $"<package><metadata><license type='expression'>{license}</license></metadata></package>");
            File.WriteAllText(Policy, """
                {"schema":"archpulse-nuget-license-policy/v1","acceptedSpdxExpressions":["MIT"],"pendingLegacyMetadataReviews":{}}
                """);
            File.WriteAllText(Path.Combine(Repo, "packages.lock.json"), """
                {"version":1,"dependencies":{"net10.0":{"fixture.one":{"type":"Direct","requested":"[1.2.3, )","resolved":"1.2.3","contentHash":"test"}}}}
                """);
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
