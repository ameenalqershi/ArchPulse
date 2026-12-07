// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using ArchPulse.TestJourney;
using Xunit;

namespace ArchPulse.TestJourney.Tests;

// Explicit CI opt-in: this test executes only the existing trusted Core.Tests
// assembly. A normal local test run does not authorize nested test execution.
public sealed class TrustedCaptureFactAttribute : FactAttribute
{
    public TrustedCaptureFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ARCHPULSE_ENABLE_TRUSTED_CAPTURE_TEST") != "1")
            Skip = "Requires an explicitly authorized clean, prebuilt trusted CI checkout.";
    }
}

public sealed class LocalCaptureReceiptIntegrationTests
{
    [TrustedCaptureFact]
    public async Task RealTrustedRunnerProducesIndependentlyCheckableReceipt()
    {
        var root = FindRoot();
        const string project = "tests/ArchPulse.Core.Tests/ArchPulse.Core.Tests.csproj";
        string output = Path.Combine(Path.GetTempPath(), "archpulse-capture-receipt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        try
        {
            var paths = LocalTestRunCapture.ValidatePaths(root, project, output);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(150));
            var receipt = await LocalTestRunCapture.CaptureAsync(root, project, output,
                explicitlyAllowed: true, cancellationToken: cancellation.Token);

            Assert.Equal(LocalTestRunCapture.Schema, receipt.Schema);
            Assert.Equal(0, receipt.RunnerExitCode);
            Assert.Equal(project, receipt.TestProjectRelative);
            Assert.Equal(paths.AssemblyRelative, receipt.ConventionalTestAssemblyRelative);
            Assert.Matches("^[a-f0-9]{40}$", receipt.SourceGitCommit);
            Assert.Equal("GitRevParseAndCleanStatusBeforeAfterOnLocalCheckout", receipt.GitEvidence);
            Assert.Equal("ConventionalPrebuiltOutputFileHashNotRunnerBinaryAttestation", receipt.AssemblyEvidence);
            Assert.Equal(Hash(paths.AssemblyPath), receipt.ConventionalAssemblySha256Before);
            Assert.Equal(receipt.ConventionalAssemblySha256Before, receipt.ConventionalAssemblySha256After);

            string trx = Path.Combine(output, LocalTestRunCapture.TrxFile);
            Assert.Equal(LocalTestRunCapture.TrxFile, receipt.TrxFilename);
            Assert.Equal(Hash(trx), receipt.TrxSha256);
            var imported = TrxEvidenceReader.Import(trx, receipt.SourceGitCommit, receipt.SourceGitCommit);
            Assert.Equal(imported.RunId, receipt.TrxRunId);
            Assert.Equal(imported.Counts, receipt.RunnerOutcomes);
            Assert.Equal(imported.AttemptCount, receipt.TestAttemptCount);
            Assert.True(receipt.TestAttemptCount > 0);
            Assert.Equal(receipt.TestAttemptCount, receipt.RunnerOutcomes.Passed);
            Assert.Equal("TRXOutcomeAppliesToRunnerAttemptOnly", receipt.TestOutcomeScope);
            Assert.Equal("NoSutCallOrReturnEvidence", receipt.SutExecutionEvidence);
            Assert.False(receipt.SutMethodCallsObserved);
            Assert.False(receipt.PerTestCoverageProven);
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ArchPulse.sln")))
                return directory.FullName;
        }
        throw new DirectoryNotFoundException("Cannot locate the trusted checkout.");
    }
}
