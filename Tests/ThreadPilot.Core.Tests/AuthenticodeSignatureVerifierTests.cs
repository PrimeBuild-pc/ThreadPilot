/*
 * ThreadPilot - Authenticode trust and release-policy tests.
 */
namespace ThreadPilot.Core.Tests
{
    using System;
    using System.IO;
    using Moq;
    using ThreadPilot.Services;

    public sealed class AuthenticodeSignatureVerifierTests
    {
        [Fact]
        public void Verify_AcceptsOnlyTheExpectedPublisherAfterPlatformTrustSucceeds()
        {
            var trustProvider = new Mock<IAuthenticodeTrustProvider>();
            trustProvider
                .Setup(provider => provider.VerifyImage("installer.exe"))
                .Returns(new AuthenticodeTrustResult(UpdateSignatureStatus.Valid, "CN=ThreadPilot"));
            var verifier = new AuthenticodeSignatureVerifier(trustProvider.Object);

            Assert.Equal(UpdateSignatureStatus.Valid, verifier.Verify("installer.exe", "CN=ThreadPilot"));
            Assert.Equal(UpdateSignatureStatus.Invalid, verifier.Verify("installer.exe", "CN=Unexpected"));
        }

        [Theory]
        [InlineData(UpdateSignatureStatus.Invalid)]
        [InlineData(UpdateSignatureStatus.Unknown)]
        public void Verify_PreservesPlatformFailureStatus(UpdateSignatureStatus status)
        {
            var trustProvider = new Mock<IAuthenticodeTrustProvider>();
            trustProvider
                .Setup(provider => provider.VerifyImage("installer.exe"))
                .Returns(new AuthenticodeTrustResult(status));
            var verifier = new AuthenticodeSignatureVerifier(trustProvider.Object);

            Assert.Equal(status, verifier.Verify("installer.exe", "CN=ThreadPilot"));
        }

        [Fact]
        public void WindowsTrustProvider_ReportsUnknownWhenPlatformCannotVerifyAuthenticode()
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            using var tempDirectory = new TemporaryDirectory();
            var installerPath = Path.Combine(tempDirectory.Path, "installer.exe");
            File.WriteAllText(installerPath, "not a PE file");

            var result = new WindowsAuthenticodeTrustProvider().VerifyImage(installerPath);

            Assert.Equal(UpdateSignatureStatus.Unknown, result.Status);
        }

        [Fact]
        public void WindowsTrustProvider_ReportsMissingSignatureAsUnknown()
        {
            var result = new WindowsAuthenticodeTrustProvider().VerifyImage(
                typeof(AuthenticodeSignatureVerifierTests).Assembly.Location);

            Assert.Equal(UpdateSignatureStatus.Unknown, result.Status);
        }

        [Fact]
        public void SignaturePolicy_RequiresSignaturesFromConfiguredCutoffAndFailsClosedWithoutPublisher()
        {
            var policy = new UpdateSignaturePolicy("1.5.0", "CN=ThreadPilot");
            var missingPublisherPolicy = new UpdateSignaturePolicy("1.5.0", null);

            Assert.False(policy.IsSignatureRequired(new SemanticVersion(1, 4, 8), new SemanticVersion(1, 4, 9)));
            Assert.True(policy.IsSignatureRequired(new SemanticVersion(1, 4, 8), new SemanticVersion(1, 5, 0)));
            Assert.True(policy.IsSignatureRequired(new SemanticVersion(1, 5, 0), new SemanticVersion(1, 5, 1)));
            Assert.Equal("CN=ThreadPilot", policy.GetExpectedPublisher());
            Assert.Throws<InvalidOperationException>(() => missingPublisherPolicy.GetExpectedPublisher());
        }

        private sealed class TemporaryDirectory : IDisposable
        {
            public string Path { get; } = Directory.CreateTempSubdirectory("ThreadPilotAuthenticodeTest").FullName;

            public void Dispose()
            {
                if (Directory.Exists(this.Path))
                {
                    Directory.Delete(this.Path, recursive: true);
                }
            }
        }
    }
}
