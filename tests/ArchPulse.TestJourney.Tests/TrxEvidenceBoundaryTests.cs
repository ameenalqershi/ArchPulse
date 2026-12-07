// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text.Json;
using ArchPulse.TestJourney;
using Xunit;

namespace ArchPulse.TestJourney.Tests;

public sealed class TrxEvidenceBoundaryTests
{
    private const string TestId = "11111111-1111-4111-8111-111111111111";
    private const string Sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Theory]
    [InlineData("00:00:00", 0d)]
    [InlineData("00:00:00.001", 1d)]
    [InlineData("7.00:00:00", 604800000d)]
    [InlineData("7.00:00:00.001", null)]
    [InlineData("-00:00:00.001", null)]
    [InlineData("not-a-duration", null)]
    [InlineData("", null)]
    public void DurationBoundsDoNotChangeReportedOutcome(string duration, double? milliseconds)
    {
        using var file = new TempTrx($"<TestRun><Results><UnitTestResult testId=\"{TestId}\" outcome=\"Failed\" duration=\"{duration}\"/></Results></TestRun>");
        var report = TrxEvidenceReader.Import(file.Path);
        var attempt = Assert.Single(report.Attempts);
        Assert.Equal(milliseconds, attempt.DurationMilliseconds);
        Assert.Equal("Failed", attempt.Outcome);
        Assert.Equal(1, report.Counts.Failed);
        Assert.False(report.PerTestCoverageProven);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("gaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void InvalidGraphRevisionIsNotAccepted(string revision)
    {
        using var file = new TempTrx("<TestRun/>");
        var error = Assert.Throws<ArgumentException>(() =>
            TrxEvidenceReader.Import(file.Path, Sha, revision));
        Assert.Equal("graphRevision", error.ParamName);
    }

    [Fact]
    public void MissingAndEmptyFilesFailBeforeProducingEvidence()
    {
        using var file = new TempTrx("");
        Assert.Throws<InvalidDataException>(() => TrxEvidenceReader.Import(file.Path));
        File.Delete(file.Path);
        Assert.Throws<FileNotFoundException>(() => TrxEvidenceReader.Import(file.Path));
    }

    [Theory]
    [InlineData(20000, false)]
    [InlineData(20001, true)]
    public void AttemptCeilingAcceptsExactLimitAndRejectsOneBeyond(int count, bool rejected)
    {
        var result = $"<UnitTestResult testId=\"{TestId}\" outcome=\"Passed\"/>";
        using var file = new TempTrx("<TestRun><Results>" +
            string.Concat(Enumerable.Repeat(result, count)) + "</Results></TestRun>");
        if (rejected)
        {
            Assert.Throws<InvalidDataException>(() => TrxEvidenceReader.Import(file.Path));
            return;
        }

        var report = TrxEvidenceReader.Import(file.Path);
        Assert.Equal(count, report.AttemptCount);
        Assert.Equal(count, report.Counts.Passed);
        Assert.Equal(1, report.DistinctTestIds);
        Assert.Equal(count, report.Attempts.Select(a => a.AttemptId).Distinct(StringComparer.Ordinal).Count());
        Assert.All(report.Attempts, a => Assert.Equal("OrdinalOnly", a.AttemptIdentityEvidence));
    }

    [Fact]
    public void InvalidIdentifiersAreDerivedWithoutExposingRawValues()
    {
        const string raw = "private raw test identifier";
        using var file = new TempTrx(
            $"<TestRun id=\"private raw run identifier\"><Results><UnitTestResult testId=\"{raw}\" executionId=\"private raw execution identifier\" outcome=\"Passed\"/></Results></TestRun>");
        var first = TrxEvidenceReader.Import(file.Path);
        var second = TrxEvidenceReader.Import(file.Path);
        var digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file.Path)));
        Assert.Equal(digest, first.TrxSha256);
        Assert.Equal("derived-" + digest[..24], first.RunId);
        Assert.Equal("ContentDerived", first.RunIdEvidence);
        var attempt = Assert.Single(first.Attempts);
        Assert.StartsWith("unresolved-", attempt.TestCaseId, StringComparison.Ordinal);
        Assert.Equal("OrdinalOnly", attempt.AttemptIdentityEvidence);
        Assert.Equal(attempt.AttemptId, Assert.Single(second.Attempts).AttemptId);
        Assert.DoesNotContain("private raw", JsonSerializer.Serialize(first), StringComparison.Ordinal);
    }

    [Fact]
    public void UnsafeCodeLabelsAndUnverifiedRevisionCannotBecomeSourceClaims()
    {
        using var file = new TempTrx(
            $"<TestRun><TestDefinitions><UnitTest id=\"{TestId}\"><TestMethod className=\"unsafe class label\" name=\"unsafe method label\"/></UnitTest></TestDefinitions><Results><UnitTestResult testId=\"{TestId}\" outcome=\"Passed\"/></Results></TestRun>");
        var report = TrxEvidenceReader.Import(file.Path, Sha);
        var attempt = Assert.Single(report.Attempts);
        Assert.Null(attempt.TestClass);
        Assert.Null(attempt.TestMethod);
        Assert.Equal("Unknown", report.Freshness);
        Assert.Equal("CallerProvidedUnverified", report.RevisionVerification);
        Assert.Equal("NoSutAssociationEvidence", attempt.SutAssociationEvidence);
        Assert.False(report.ValuesCaptured);
        Assert.False(report.MethodCallsObserved);
        Assert.False(report.PerTestCoverageProven);
        Assert.DoesNotContain("unsafe class label", JsonSerializer.Serialize(report), StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe method label", JsonSerializer.Serialize(report), StringComparison.Ordinal);
    }

    private sealed class TempTrx : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "archpulse-trx-boundary-" + Guid.NewGuid().ToString("N") + ".trx");

        public TempTrx(string content) => File.WriteAllText(Path, content);

        public void Dispose() => File.Delete(Path);
    }
}
