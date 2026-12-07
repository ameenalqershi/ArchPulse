// SPDX-License-Identifier: Apache-2.0
using ArchPulse.TestJourney;
using Xunit;

namespace ArchPulse.TestJourney.Tests;

public sealed class LocalCapturePreflightBoundaryTests
{
    [Theory]
    [InlineData("root")]
    [InlineData("project")]
    [InlineData("output")]
    public void RejectsWhitespaceRequiredArguments(string argument)
    {
        using var f = new Fixture();
        Assert.Throws<ArgumentException>(() => LocalTestRunCapture.ValidatePaths(
            argument == "root" ? " " : f.Root,
            argument == "project" ? " " : f.RelativeProject,
            argument == "output" ? " " : f.Output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Output));
    }

    [Fact]
    public void RejectsRootWithoutSolutionMarker()
    {
        using var f = new Fixture();
        File.Delete(Path.Combine(f.Root, "ArchPulse.sln"));
        Assert.Throws<InvalidDataException>(() => f.Validate());
    }

    [Fact]
    public void RejectsMissingProjectEvenWhenAssemblyExists()
    {
        using var f = new Fixture();
        File.Delete(f.Project);
        Assert.Throws<InvalidDataException>(() => f.Validate());
        Assert.True(File.Exists(f.Assembly));
    }

    [Theory]
    [InlineData(134217728L, true)]
    [InlineData(134217729L, false)]
    public void AssemblyLengthBoundaryIsInclusive(long length, bool accepted)
    {
        using var f = new Fixture();
        using (var stream = File.OpenWrite(f.Assembly))
            stream.SetLength(length);
        if (accepted)
            Assert.Equal(f.Assembly, f.Validate().AssemblyPath);
        else
            Assert.Throws<InvalidDataException>(() => f.Validate());
        Assert.Equal(length, new FileInfo(f.Assembly).Length);
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Output));
    }

    [Fact]
    public void AcceptsNestedTestProjectAndResolvesConventionalAssembly()
    {
        using var f = new Fixture();
        var result = f.Validate();
        Assert.Equal(f.Root, result.Root);
        Assert.Equal(f.RelativeProject, result.ProjectRelative);
        Assert.Equal(f.Project, result.ProjectPath);
        Assert.Equal("tests/nested/Example.Tests/bin/Release/net10.0/Example.Tests.dll",
            result.AssemblyRelative);
        Assert.Equal(f.Assembly, result.AssemblyPath);
        Assert.Equal(f.Output, result.OutputDirectory);
    }

    [Fact]
    public void AcceptsPrivateSiblingWithRepositoryNamePrefix()
    {
        using var f = new Fixture();
        string sibling = f.Root + "-private";
        Directory.CreateDirectory(sibling);
        Assert.Equal(sibling, LocalTestRunCapture.ValidatePaths(
            f.Root, f.RelativeProject, sibling).OutputDirectory);
        Assert.Empty(Directory.EnumerateFileSystemEntries(sibling));
    }

    [Fact]
    public void RejectsRepositoryRootAsOutput()
    {
        using var f = new Fixture();
        Assert.Throws<InvalidDataException>(() => LocalTestRunCapture.ValidatePaths(
            f.Root, f.RelativeProject, f.Root));
    }

    [Fact]
    public void RejectsSymlinkedProjectEvenWhenTargetIsInsideRoot()
    {
        if (OperatingSystem.IsWindows()) return;
        using var f = new Fixture();
        string target = Path.Combine(f.Root, "actual.csproj");
        File.Move(f.Project, target);
        File.CreateSymbolicLink(f.Project, target);
        Assert.Throws<InvalidDataException>(() => f.Validate());
        Assert.True(File.Exists(target));
    }

    [Fact]
    public void RejectsSymlinkedIntermediateProjectDirectory()
    {
        if (OperatingSystem.IsWindows()) return;
        using var f = new Fixture();
        string directory = Path.GetDirectoryName(f.Project)!;
        string target = Path.Combine(f.Base, "external-project");
        Directory.Move(directory, target);
        Directory.CreateSymbolicLink(directory, target);
        Assert.Throws<InvalidDataException>(() => f.Validate());
        Assert.True(File.Exists(Path.Combine(target, "Example.Tests.csproj")));
    }

    [Fact]
    public void RejectsSymlinkedOutputDirectory()
    {
        if (OperatingSystem.IsWindows()) return;
        using var f = new Fixture();
        string link = Path.Combine(f.Base, "output-link");
        Directory.CreateSymbolicLink(link, f.Output);
        Assert.Throws<InvalidDataException>(() => LocalTestRunCapture.ValidatePaths(
            f.Root, f.RelativeProject, link));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Output));
    }

    [Fact]
    public void RejectsSymlinkedRepositoryRoot()
    {
        if (OperatingSystem.IsWindows()) return;
        using var f = new Fixture();
        string link = Path.Combine(f.Base, "source-link");
        Directory.CreateSymbolicLink(link, f.Root);
        Assert.Throws<InvalidDataException>(() => LocalTestRunCapture.ValidatePaths(
            link, f.RelativeProject, f.Output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Output));
    }

    private sealed class Fixture : IDisposable
    {
        public string Base { get; } = Path.Combine(Path.GetTempPath(),
            "archpulse-capture-boundaries-" + Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(Base, "source");
        public string Output => Path.Combine(Base, "output");
        public string RelativeProject => "tests/nested/Example.Tests/Example.Tests.csproj";
        public string Project => Path.Combine(Root, "tests", "nested", "Example.Tests", "Example.Tests.csproj");
        public string Assembly => Path.Combine(Path.GetDirectoryName(Project)!,
            "bin", "Release", "net10.0", "Example.Tests.dll");

        public Fixture()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Assembly)!);
            Directory.CreateDirectory(Output);
            File.WriteAllText(Path.Combine(Root, "ArchPulse.sln"), "fixture");
            File.WriteAllText(Project, "<Project />");
            File.WriteAllBytes(Assembly, [1, 2, 3]);
        }

        public CapturePaths Validate() => LocalTestRunCapture.ValidatePaths(
            Root, RelativeProject, Output);

        public void Dispose() => Directory.Delete(Base, recursive: true);
    }
}
