// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using ArchPulse.TestJourney;
using Xunit;

namespace ArchPulse.TestJourney.Tests;

public sealed class LocalCaptureGitBoundaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirtyTrackedOrUntrackedCheckoutIsRejectedBeforeRunner(bool tracked)
    {
        using var f = new GitFixture();
        if (tracked)
            File.AppendAllText(Path.Combine(f.Root, "ArchPulse.sln"), "\nchanged");
        else
            File.WriteAllText(Path.Combine(f.Root, "untracked.txt"), "untracked");
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() =>
            LocalTestRunCapture.CaptureAsync(f.Root, f.Project, f.Output, true));
        Assert.Contains("tracked/untracked edits", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Output));
    }

    [Fact]
    public async Task NestedRootCannotBorrowParentCheckoutIdentity()
    {
        using var f = new GitFixture();
        var nested = Path.Combine(f.Root, "nested");
        GitFixture.CreateFiles(nested);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() =>
            LocalTestRunCapture.CaptureAsync(nested, f.Project, f.Output, true));
        Assert.Contains("exact checkout top-level", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Output));
    }

    private sealed class GitFixture : IDisposable
    {
        private readonly string _base = Path.Combine(Path.GetTempPath(),
            "archpulse-git-boundary-" + Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(_base, "source");
        public string Output => Path.Combine(_base, "output");
        public string Project => "tests/Fixture.Tests/Fixture.Tests.csproj";

        public GitFixture()
        {
            CreateFiles(Root);
            Directory.CreateDirectory(Output);
            Git("init", "--quiet");
            Git("add", "--all");
            Git("-c", "user.name=ArchPulse Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "-c", "core.hooksPath=" + Path.Combine(_base, "no-hooks"),
                "commit", "--quiet", "-m", "Trusted fixture");
        }

        public static void CreateFiles(string root)
        {
            var assembly = Path.Combine(root, "tests/Fixture.Tests/bin/Release/net10.0/Fixture.Tests.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(assembly)!);
            File.WriteAllText(Path.Combine(root, "ArchPulse.sln"), "fixture only");
            File.WriteAllText(Path.Combine(root, "tests/Fixture.Tests/Fixture.Tests.csproj"), "<Project />");
            File.WriteAllBytes(assembly, [1, 2, 3, 4]);
        }

        private void Git(params string[] args)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo("git")
                {
                    WorkingDirectory = Root, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true
                }
            };
            foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
            Assert.True(process.Start());
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("Git fixture setup timed out.");
            }
            Task.WhenAll(output, error).GetAwaiter().GetResult();
            Assert.True(process.ExitCode == 0, "Git fixture setup failed: " + error.Result);
        }

        public void Dispose() => Directory.Delete(_base, recursive: true);
    }
}
