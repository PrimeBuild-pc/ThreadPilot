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
        public void SignaturePolicy_LeavesPublisherEnforcementDisabledWhenConfigurationIsEmpty()
        {
            Assert.Null(new UpdateSignaturePolicy(null).ExpectedPublisher);
            Assert.Null(new UpdateSignaturePolicy(string.Empty).ExpectedPublisher);
            Assert.Null(new UpdateSignaturePolicy(" ").ExpectedPublisher);
        }

        [Fact]
        public void SignaturePolicy_PreservesCommaContainingPublisherExactly()
        {
            const string Publisher = "CN=SignPath Foundation, O=SignPath Foundation, C=US";
            var policy = new UpdateSignaturePolicy(Publisher);

            Assert.Equal(Publisher, policy.ExpectedPublisher);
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
