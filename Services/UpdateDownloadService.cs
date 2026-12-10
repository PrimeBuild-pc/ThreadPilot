/*
 * ThreadPilot - secure update installer download and verification.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;

    public sealed class UpdateDownloadService : IUpdateDownloadService
    {
        private readonly IUpdateDownloadClient downloadClient;
        private readonly IUpdateTempDirectoryProvider tempDirectoryProvider;
        private readonly IApplicationVersionProvider versionProvider;
        private readonly IUpdateSignatureVerifier signatureVerifier;
        private readonly IUpdateSignaturePolicy signaturePolicy;
        private readonly ILogger<UpdateDownloadService> logger;

        public UpdateDownloadService(
            IUpdateDownloadClient downloadClient,
            IUpdateTempDirectoryProvider tempDirectoryProvider,
            IApplicationVersionProvider versionProvider,
            IUpdateSignatureVerifier signatureVerifier,
            IUpdateSignaturePolicy signaturePolicy,
            ILogger<UpdateDownloadService> logger)
        {
            this.downloadClient = downloadClient ?? throw new ArgumentNullException(nameof(downloadClient));
            this.tempDirectoryProvider = tempDirectoryProvider ?? throw new ArgumentNullException(nameof(tempDirectoryProvider));
            this.versionProvider = versionProvider ?? throw new ArgumentNullException(nameof(versionProvider));
            this.signatureVerifier = signatureVerifier ?? throw new ArgumentNullException(nameof(signatureVerifier));
            this.signaturePolicy = signaturePolicy ?? throw new ArgumentNullException(nameof(signaturePolicy));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<UpdateDownloadResult> DownloadInstallerAsync(UpdateReleaseInfo release, CancellationToken cancellationToken = default)
        {
            if (release.Version <= this.versionProvider.CurrentVersion)
            {
                throw new InvalidOperationException("Refusing to download an update that is not newer than the installed version.");
            }

            if (!UpdateAssetSelector.TrySelectInstaller(release, out var installerAsset))
            {
                throw new InvalidOperationException("Release does not contain a ThreadPilot installer asset.");
            }

            // The installer runs elevated and silent: never without a checksum to check it against.
            var checksumAsset = UpdateAssetSelector.SelectChecksumAsset(release)
                ?? throw new InvalidOperationException("Release has no SHA256SUMS.txt, so the installer cannot be verified.");
            var signatureRequired = this.signaturePolicy.IsSignatureRequired(
                this.versionProvider.CurrentVersion,
                release.Version);
            var expectedPublisher = signatureRequired
                ? this.signaturePolicy.GetExpectedPublisher()
                : this.signaturePolicy.ExpectedPublisher;

            var tempDirectory = this.tempDirectoryProvider.CreateUpdateTempDirectory(release.Version);
            try
            {
                var installerPath = Path.Combine(tempDirectory, installerAsset.Name);
                await this.downloadClient.DownloadFileAsync(installerAsset.DownloadUrl, installerPath, cancellationToken)
                    .ConfigureAwait(false);

                var checksumText = await this.downloadClient.TryDownloadStringAsync(checksumAsset.DownloadUrl, cancellationToken)
                    .ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(checksumText) ||
                    !UpdateChecksumVerifier.TryFindExpectedHash(checksumText, installerAsset.Name, out var expectedHash))
                {
                    throw new InvalidOperationException("SHA256SUMS.txt did not contain the installer checksum.");
                }

                if (!UpdateChecksumVerifier.Verify(installerPath, expectedHash))
                {
                    throw new InvalidOperationException("Installer SHA256 checksum did not match SHA256SUMS.txt.");
                }

                var signatureStatus = this.signatureVerifier.Verify(installerPath, expectedPublisher);
                if (signatureStatus == UpdateSignatureStatus.Invalid ||
                    (signatureRequired && signatureStatus != UpdateSignatureStatus.Valid))
                {
                    throw new InvalidOperationException(signatureRequired
                        ? "Installer Authenticode verification failed for a release that requires a trusted signature."
                        : "Installer Authenticode signature is invalid.");
                }

                this.logger.LogInformation(
                    "Downloaded ThreadPilot update installer {InstallerName}; checksum verified; signature: {SignatureStatus}",
                    installerAsset.Name,
                    signatureStatus);

                return new UpdateDownloadResult(
                    installerPath,
                    tempDirectory,
                    signatureStatus,
                    signatureRequired
                        ? "Installer checksum and required Authenticode signature verified."
                        : "Installer checksum verified; legacy signature policy applied.");
            }
            catch
            {
                this.TryCleanup(tempDirectory);
                throw;
            }
        }

        private void TryCleanup(string tempDirectory)
        {
            try
            {
                this.tempDirectoryProvider.Cleanup(tempDirectory);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Failed to clean update temp directory {TempDirectory}", tempDirectory);
            }
        }
    }
}
