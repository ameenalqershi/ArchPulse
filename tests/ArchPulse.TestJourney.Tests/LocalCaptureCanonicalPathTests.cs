// SPDX-License-Identifier: Apache-2.0
using ArchPulse.TestJourney;
using Xunit;

namespace ArchPulse.TestJourney.Tests;

public sealed class LocalCaptureCanonicalPathTests
{
    [Theory]
    [InlineData("tests/../apps/Fixture/Fixture.csproj", "apps/Fixture/Fixture.csproj")]
    [InlineData("tests/Nested/../../apps/Fixture/Fixture.csproj", "apps/Fixture/Fixture.csproj")]
    [InlineData("tests/./Fixture/Fixture.csproj", "tests/Fixture/Fixture.csproj")]
    [InlineData("tests/Nested/../Fixture/Fixture.csproj", "tests/Fixture/Fixture.csproj")]
    [InlineData("tests/Fixture/./Fixture.csproj", "tests/Fixture/Fixture.csproj")]
    public void ExistingProjectAndAssemblyDoNotAuthorizeNoncanonicalPaths(
        string supplied, string canonical)
    {
        using var fixture = new Fixture(canonical);
        Assert.True(File.Exists(fixture.Project));
        Assert.True(File.Exists(fixture.Assembly));
        Assert.Equal(fixture.Project, Path.GetFullPath(Path.Combine(fixture.Root, supplied)));
        Assert.Throws<InvalidDataException>(() =>
            LocalTestRunCapture.ValidatePaths(fixture.Root, supplied, fixture.Output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Output));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(fixture.Assembly));
    }

    [Theory]
    [InlineData("tests/Fixture/Fixture.csproj")]
    [InlineData("tests/nested/Fixture.Tests/Fixture.Tests.csproj")]
    [InlineData("tests/Fixture-v1_2/Fixture-v1_2.csproj")]
    public void CanonicalExistingTestProjectsStillPass(string canonical)
    {
        using var fixture = new Fixture(canonical);
        var paths = LocalTestRunCapture.ValidatePaths(fixture.Root, canonical, fixture.Output);
        Assert.Equal(canonical, paths.ProjectRelative);
        Assert.Equal(fixture.Project, paths.ProjectPath);
        Assert.Equal(fixture.Assembly, paths.AssemblyPath);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Output));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _base = Path.Combine(Path.GetTempPath(),
            "archpulse-canonical-test-path-" + Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(_base, "source");
        public string Output => Path.Combine(_base, "output");
        public string Project { get; }
        public string Assembly { get; }

        public Fixture(string canonical)
        {
            Project = Path.GetFullPath(Path.Combine(Root, canonical));
            Assembly = Path.Combine(Path.GetDirectoryName(Project)!, "bin", "Release", "net10.0",
                Path.GetFileNameWithoutExtension(Project) + ".dll");
            Directory.CreateDirectory(Path.GetDirectoryName(Assembly)!);
            Directory.CreateDirectory(Path.Combine(Root, "tests", "Nested"));
            Directory.CreateDirectory(Output);
            File.WriteAllText(Path.Combine(Root, "ArchPulse.sln"), "fixture");
            File.WriteAllText(Project, "<Project />");
            File.WriteAllBytes(Assembly, [1, 2, 3]);
        }

        public void Dispose() => Directory.Delete(_base, recursive: true);
    }
}
