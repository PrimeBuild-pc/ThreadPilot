namespace ThreadPilot.Core.Tests
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Services.Abstractions;

    public sealed class UpdateServiceTests
    {
        [Fact]
        public async Task StorePackageBlocksChecksAndDownloadsBeforeNetworkOrInstallerCalls()
        {
            if (!StoreDistribution.IsStoreBuild) return;
            var harness = new Harness();
            var check = await harness.Service.CheckForUpdatesAsync(new UpdateCheckRequest(UpdateCheckTrigger.Manual));
            Assert.Equal(UpdateCheckStatus.Skipped, check.Status);
            Assert.False(harness.ReleaseClient.RequestedReleases);
            var install = await harness.Service.DownloadAndInstallAsync(null!);
            Assert.Equal(UpdateInstallStatus.Failed, install.Status);
            harness.Download.VerifyNoOtherCalls();
            harness.Installer.Verify(service => service.LaunchInstallerElevatedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public void SemanticVersion_OrdersStableAbovePrerelease()
        {
            Assert.True(SemanticVersion.TryParse("v1.4.0-beta.1", out var prerelease));
            Assert.True(SemanticVersion.TryParse("1.4.0", out var stable));

            Assert.True(stable > prerelease);
            Assert.Equal(0, stable.CompareTo(new SemanticVersion(1, 4, 0)));
        }

        [Theory]
        [InlineData("1.7.8-beta.10", "1.7.8-beta.9")]
        [InlineData("1.7.8-rc.1", "1.7.8-beta.10")]
        [InlineData("1.7.8-beta.1.1", "1.7.8-beta.1")]
        public void SemanticVersion_ComparesNumericPrereleasePartsAsNumbers(string newer, string older)
        {
            // Text order put beta.10 before beta.9, so a beta.9 user was never offered beta.10.
            Assert.True(SemanticVersion.TryParse(newer, out var high));
            Assert.True(SemanticVersion.TryParse(older, out var low));

            Assert.True(high > low);
            Assert.True(low < high);
        }

        [Fact]
        public async Task GitHubUpdateChecker_ExcludesPrereleasesByDefault()
        {
            var checker = new GitHubUpdateChecker(new FakeGitHubReleaseClient(
                """
                [
                  { "tag_name": "v1.5.0-beta.1", "prerelease": true, "draft": false, "html_url": "https://github.com/PrimeBuild-pc/ThreadPilot/releases/tag/v1.5.0-beta.1", "assets": [] },
                  { "tag_name": "v1.4.0", "prerelease": false, "draft": false, "html_url": "https://github.com/PrimeBuild-pc/ThreadPilot/releases/tag/v1.4.0", "assets": [] }
                ]
                """));

            var release = await checker.GetLatestReleaseInfoAsync("PrimeBuild-pc", "ThreadPilot");

            Assert.NotNull(release);
            Assert.Equal("1.4.0", release.Version.ToString());
        }

        [Fact]
        public async Task CheckForUpdatesAsync_StartupChecksOnEveryLaunch()
        {
            var harness = new Harness();
            harness.Settings.LastUpdateCheckUtc = harness.Clock.GetUtcNow().AddDays(-2);

            var result = await harness.Service.CheckForUpdatesAsync(new UpdateCheckRequest(UpdateCheckTrigger.Startup));

            Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
            Assert.Same(result.Release, harness.Service.AvailableRelease);
            Assert.True(harness.ReleaseClient.RequestedReleases);
        }

        [Fact]
        public async Task CheckForUpdatesAsync_ManualFindsNewerStableRelease()
        {
            var harness = new Harness();

            var result = await harness.Service.CheckForUpdatesAsync(new UpdateCheckRequest(UpdateCheckTrigger.Manual));

            Assert.True(result.IsUpdateAvailable);
            Assert.Equal("1.4.0", result.Release?.Version.ToString());
            Assert.Equal(harness.Clock.GetUtcNow(), harness.SavedSettings?.LastUpdateCheckUtc);
        }

        [Fact]
        public void UpdateAssetSelector_SelectsInstallerAndRejectsPortable()
        {
            var release = CreateRelease(
                new UpdateAsset("ThreadPilot_v1.4.0_Portable.zip", new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/ThreadPilot_v1.4.0_Portable.zip"), 1),
                new UpdateAsset("ThreadPilot_v1.4.0_Setup.exe", new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/ThreadPilot_v1.4.0_Setup.exe"), 1));

            var selected = UpdateAssetSelector.TrySelectInstaller(release, out var asset);

            Assert.True(selected);
            Assert.Equal("ThreadPilot_v1.4.0_Setup.exe", asset.Name);
        }

        [Fact]
        public void UpdateAssetSelector_RejectsInstallerPathTraversal()
        {
            var release = CreateRelease(
                new UpdateAsset(
                    "../ThreadPilot_v1.4.0_Setup.exe",
                    new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/ThreadPilot_v1.4.0_Setup.exe"),
                    1));

            Assert.False(UpdateAssetSelector.TrySelectInstaller(release, out _));
        }

        [Fact]
        public void UpdateAssetSelector_RejectsAmbiguousInstallerAndChecksumAssets()
        {
            var duplicateInstallerRelease = CreateRelease(
                new UpdateAsset(
                    "ThreadPilot_v1.4.0_Setup.exe",
                    new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/ThreadPilot_v1.4.0_Setup.exe"),
                    1),
                new UpdateAsset(
                    "ThreadPilot_v1.4.0_Installer.exe",
                    new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/ThreadPilot_v1.4.0_Installer.exe"),
                    1));
            var duplicateChecksumRelease = CreateRelease(
                new UpdateAsset(
                    "SHA256SUMS.txt",
                    new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/SHA256SUMS.txt"),
                    1),
                new UpdateAsset(
                    "sha256sums.txt",
                    new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/sha256sums.txt"),
                    1));

            Assert.False(UpdateAssetSelector.TrySelectInstaller(duplicateInstallerRelease, out _));
            Assert.Null(UpdateAssetSelector.SelectChecksumAsset(duplicateChecksumRelease));
        }

        [Fact]
        public async Task DownloadInstallerAsync_VerifiesChecksum()
        {
            using var tempRoot = new TempDirectory();
            var installerBytes = Encoding.UTF8.GetBytes("installer-content");
            var expectedHash = ComputeSha256(installerBytes);
            var client = new FakeUpdateDownloadClient(installerBytes, $"{expectedHash}  ThreadPilot_v1.4.0_Setup.exe");
            var service = CreateDownloadService(tempRoot.Path, client);

            var result = await service.DownloadInstallerAsync(CreateReleaseWithInstallerAndChecksum());

            Assert.True(File.Exists(result.InstallerPath));
            Assert.Equal(UpdateSignatureStatus.Unknown, result.SignatureStatus);
        }

        [Fact]
        public async Task DownloadInstallerAsync_RejectsUnknownSignatureWhenPublisherIsConfigured()
        {
            using var tempRoot = new TempDirectory();
            var installerBytes = Encoding.UTF8.GetBytes("installer-content");
            var client = new FakeUpdateDownloadClient(
                installerBytes,
                $"{ComputeSha256(installerBytes)}  ThreadPilot_v1.4.0_Setup.exe");
            var service = CreateDownloadService(
                tempRoot.Path,
                client,
                new UpdateSignaturePolicy("CN=ThreadPilot"),
                UpdateSignatureStatus.Unknown);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.DownloadInstallerAsync(CreateReleaseWithInstallerAndChecksum()));

            Assert.Empty(Directory.GetDirectories(tempRoot.Path));
        }

        [Fact]
        public async Task DownloadInstallerAsync_RejectsInvalidSignatureEvenForLegacyRelease()
        {
            using var tempRoot = new TempDirectory();
            var installerBytes = Encoding.UTF8.GetBytes("installer-content");
            var client = new FakeUpdateDownloadClient(
                installerBytes,
                $"{ComputeSha256(installerBytes)}  ThreadPilot_v1.4.0_Setup.exe");
            var service = CreateDownloadService(
                tempRoot.Path,
                client,
                status: UpdateSignatureStatus.Invalid);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.DownloadInstallerAsync(CreateReleaseWithInstallerAndChecksum()));

            Assert.Empty(Directory.GetDirectories(tempRoot.Path));
        }

        [Fact]
        public async Task DownloadInstallerAsync_RejectsInvalidSignatureWhenPublisherIsConfigured()
        {
            using var tempRoot = new TempDirectory();
            var installerBytes = Encoding.UTF8.GetBytes("installer-content");
            var client = new FakeUpdateDownloadClient(
                installerBytes,
                $"{ComputeSha256(installerBytes)}  ThreadPilot_v1.4.0_Setup.exe");
            var service = CreateDownloadService(
                tempRoot.Path,
                client,
                new UpdateSignaturePolicy("CN=ThreadPilot"),
                UpdateSignatureStatus.Invalid);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.DownloadInstallerAsync(CreateReleaseWithInstallerAndChecksum()));

            Assert.Empty(Directory.GetDirectories(tempRoot.Path));
        }

        [Fact]
        public async Task DownloadInstallerAsync_RejectsMismatchedPublisherWhenConfigured()
        {
            using var tempRoot = new TempDirectory();
            var installerBytes = Encoding.UTF8.GetBytes("installer-content");
            var client = new FakeUpdateDownloadClient(
                installerBytes,
                $"{ComputeSha256(installerBytes)}  ThreadPilot_v1.4.0_Setup.exe");
            var signature = new Mock<IUpdateSignatureVerifier>();
            signature.Setup(verifier => verifier.Verify(It.IsAny<string>(), "CN=SignPath Foundation, O=SignPath Foundation"))
                .Returns(UpdateSignatureStatus.Invalid);
            var service = CreateDownloadService(
                tempRoot.Path,
                client,
                new UpdateSignaturePolicy("CN=SignPath Foundation, O=SignPath Foundation"),
                signature.Object);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.DownloadInstallerAsync(CreateReleaseWithInstallerAndChecksum()));

            signature.Verify(
                verifier => verifier.Verify(It.IsAny<string>(), "CN=SignPath Foundation, O=SignPath Foundation"),
                Times.Once);
            Assert.Empty(Directory.GetDirectories(tempRoot.Path));
        }

        [Fact]
        public async Task DownloadInstallerAsync_AllowsUnknownSignatureWhenPublisherIsNotConfigured()
        {
            using var tempRoot = new TempDirectory();
            var installerBytes = Encoding.UTF8.GetBytes("installer-content");
            var client = new FakeUpdateDownloadClient(
                installerBytes,
                $"{ComputeSha256(installerBytes)}  ThreadPilot_v1.4.0_Setup.exe");
            var signature = new Mock<IUpdateSignatureVerifier>();
            signature.Setup(verifier => verifier.Verify(It.IsAny<string>(), null))
                .Returns(UpdateSignatureStatus.Unknown);
            var service = CreateDownloadService(tempRoot.Path, client, signaturePolicy: null, signature: signature.Object);

            var result = await service.DownloadInstallerAsync(CreateReleaseWithInstallerAndChecksum());

            Assert.Equal(UpdateSignatureStatus.Unknown, result.SignatureStatus);
            signature.Verify(verifier => verifier.Verify(It.IsAny<string>(), null), Times.Once);
        }

        [Fact]
        public async Task DownloadInstallerAsync_AllowsValidConfiguredPublisherSignature()
        {
            using var tempRoot = new TempDirectory();
            var installerBytes = Encoding.UTF8.GetBytes("installer-content");
            var client = new FakeUpdateDownloadClient(
                installerBytes,
                $"{ComputeSha256(installerBytes)}  ThreadPilot_v1.4.0_Setup.exe");
            var signature = new Mock<IUpdateSignatureVerifier>();
            signature.Setup(verifier => verifier.Verify(It.IsAny<string>(), "CN=ThreadPilot"))
                .Returns(UpdateSignatureStatus.Valid);
            var service = CreateDownloadService(
                tempRoot.Path,
                client,
                new UpdateSignaturePolicy("CN=ThreadPilot"),
                signature.Object);

            var result = await service.DownloadInstallerAsync(CreateReleaseWithInstallerAndChecksum());

            Assert.Equal(UpdateSignatureStatus.Valid, result.SignatureStatus);
            signature.Verify(verifier => verifier.Verify(It.IsAny<string>(), "CN=ThreadPilot"), Times.Once);
        }

        [Fact]
        public void UpdateChecksumVerifier_RejectsMissingMalformedAndDuplicateInstallerEntries()
        {
            var hash = new string('A', 64);

            Assert.False(UpdateChecksumVerifier.TryFindExpectedHash(
                $"{hash}  ThreadPilot_v1.4.0_Portable.zip",
                "ThreadPilot_v1.4.0_Setup.exe",
                out _));
            Assert.False(UpdateChecksumVerifier.TryFindExpectedHash(
                $"{hash}  ThreadPilot_v1.4.0_Setup.exe\nnot-a-checksum",
                "ThreadPilot_v1.4.0_Setup.exe",
                out _));
            Assert.False(UpdateChecksumVerifier.TryFindExpectedHash(
                $"{hash}  ThreadPilot_v1.4.0_Setup.exe\n{hash}  ThreadPilot_v1.4.0_Setup.exe",
                "ThreadPilot_v1.4.0_Setup.exe",
                out _));
        }

        [Fact]
        public void UpdateChecksumVerifier_RecognizesSupportedFormatsAndRejectsChangedInstaller()
        {
            using var tempRoot = new TempDirectory();
            var installerPath = Path.Combine(tempRoot.Path, "ThreadPilot_v1.4.0_Setup.exe");
            File.WriteAllText(installerPath, "installer-content");
            var expectedHash = UpdateChecksumVerifier.ComputeSha256(installerPath);

            Assert.True(UpdateChecksumVerifier.TryFindExpectedHash(
                $"SHA256({Path.GetFileName(installerPath)})={expectedHash}",
                Path.GetFileName(installerPath),
                out var parsedHash));
            Assert.Equal(expectedHash, parsedHash);
            Assert.True(UpdateChecksumVerifier.Verify(installerPath, parsedHash));

            File.AppendAllText(installerPath, "-modified");

            Assert.False(UpdateChecksumVerifier.Verify(installerPath, parsedHash));
        }

        [Fact]
        public async Task DownloadInstallerAsync_RejectsInvalidChecksumAndCleansTemp()
        {
            using var tempRoot = new TempDirectory();
            var client = new FakeUpdateDownloadClient(Encoding.UTF8.GetBytes("installer-content"), $"{new string('0', 64)}  ThreadPilot_v1.4.0_Setup.exe");
            var service = CreateDownloadService(tempRoot.Path, client);

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadInstallerAsync(CreateReleaseWithInstallerAndChecksum()));
            Assert.Empty(Directory.GetDirectories(tempRoot.Path));
        }

        [Fact]
        public async Task DownloadInstallerAsync_WithoutChecksumAsset_RefusesBeforeDownloading()
        {
            using var tempRoot = new TempDirectory();
            var client = new FakeUpdateDownloadClient(Encoding.UTF8.GetBytes("installer-content"), null);
            var service = CreateDownloadService(tempRoot.Path, client);
            var release = CreateRelease(
                new UpdateAsset("ThreadPilot_v1.4.0_Setup.exe", new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/ThreadPilot_v1.4.0_Setup.exe"), 10),
                new UpdateAsset("SHA256SUMS.txt", new Uri("https://example.com/SHA256SUMS.txt"), 10));

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadInstallerAsync(release));
            Assert.Empty(Directory.GetFileSystemEntries(tempRoot.Path));
        }

        [Fact]
        public async Task DownloadInstallerAsync_CancellationCleansTemporaryDownloadDirectory()
        {
            using var tempRoot = new TempDirectory();
            var client = new Mock<IUpdateDownloadClient>();
            client
                .Setup(download => download.DownloadFileAsync(
                    It.IsAny<Uri>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());
            var service = CreateDownloadService(tempRoot.Path, client.Object);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => service.DownloadInstallerAsync(CreateReleaseWithInstallerAndChecksum()));

            Assert.Empty(Directory.GetDirectories(tempRoot.Path));
        }

        [Fact]
        public void UpdateTempDirectoryProvider_DoesNotDeleteOutsideUpdateRoot()
        {
            using var tempRoot = new TempDirectory();
            using var outside = new TempDirectory();
            File.WriteAllText(Path.Combine(outside.Path, "settings.json"), "{}");
            var provider = new UpdateTempDirectoryProvider(tempRoot.Path);

            provider.Cleanup(outside.Path);

            Assert.True(File.Exists(Path.Combine(outside.Path, "settings.json")));
        }

        [Fact]
        public async Task StartupCheck_DoesNotDownloadOrInstallWithoutUserConsent()
        {
            var harness = new Harness();

            var result = await harness.Service.CheckForUpdatesAsync(new UpdateCheckRequest(UpdateCheckTrigger.Startup));

            Assert.True(result.IsUpdateAvailable);
            harness.Download.Verify(service => service.DownloadInstallerAsync(It.IsAny<UpdateReleaseInfo>(), It.IsAny<CancellationToken>()), Times.Never);
            harness.Installer.Verify(service => service.LaunchInstallerElevatedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task DownloadAndInstallAsync_StartsInstallerAndRequestsShutdown()
        {
            var harness = new Harness();
            harness.Download
                .Setup(service => service.DownloadInstallerAsync(It.IsAny<UpdateReleaseInfo>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UpdateDownloadResult(
                    Path.Combine(harness.TempDirectory, "ThreadPilot_v1.4.0_Setup.exe"),
                    harness.TempDirectory,
                    UpdateSignatureStatus.Unknown,
                    "ok"));
            File.WriteAllText(Path.Combine(harness.TempDirectory, "ThreadPilot_v1.4.0_Setup.exe"), "installer");

            var result = await harness.Service.DownloadAndInstallAsync(CreateReleaseWithInstallerAndChecksum());

            Assert.Equal(UpdateInstallStatus.Started, result.Status);
            harness.Installer.Verify(service => service.LaunchInstallerElevatedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
            harness.Shutdown.Verify(service => service.RequestShutdownForUpdate(), Times.Once);
            harness.TempProvider.Verify(provider => provider.Cleanup(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task DownloadAndInstallAsync_RejectsDowngradeBeforeDownloadOrLaunch()
        {
            var harness = new Harness();
            var olderRelease = CreateReleaseWithInstallerAndChecksum() with
            {
                Version = new SemanticVersion(1, 3, 0),
            };

            var result = await harness.Service.DownloadAndInstallAsync(olderRelease);

            Assert.Equal(UpdateInstallStatus.Failed, result.Status);
            harness.Download.Verify(
                service => service.DownloadInstallerAsync(It.IsAny<UpdateReleaseInfo>(), It.IsAny<CancellationToken>()),
                Times.Never);
            harness.Installer.Verify(
                service => service.LaunchInstallerElevatedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task DownloadAndInstallAsync_DoesNotLaunchWhenDownloadVerificationFails()
        {
            var harness = new Harness();
            harness.Download
                .Setup(service => service.DownloadInstallerAsync(It.IsAny<UpdateReleaseInfo>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("signature verification failed"));

            var result = await harness.Service.DownloadAndInstallAsync(CreateReleaseWithInstallerAndChecksum());

            Assert.Equal(UpdateInstallStatus.Failed, result.Status);
            harness.Installer.Verify(
                service => service.LaunchInstallerElevatedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
            harness.Shutdown.Verify(service => service.RequestShutdownForUpdate(), Times.Never);
        }

        [Fact]
        public async Task DownloadAndInstallAsync_CleansVerifiedDownloadWhenLaunchIsCancelled()
        {
            var harness = new Harness();
            harness.Download
                .Setup(service => service.DownloadInstallerAsync(It.IsAny<UpdateReleaseInfo>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UpdateDownloadResult(
                    Path.Combine(harness.TempDirectory, "ThreadPilot_v1.4.0_Setup.exe"),
                    harness.TempDirectory,
                    UpdateSignatureStatus.Valid,
                    "verified"));
            harness.Installer
                .Setup(service => service.LaunchInstallerElevatedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => harness.Service.DownloadAndInstallAsync(CreateReleaseWithInstallerAndChecksum()));

            harness.TempProvider.Verify(provider => provider.Cleanup(harness.TempDirectory), Times.Once);
            harness.Shutdown.Verify(service => service.RequestShutdownForUpdate(), Times.Never);
        }

        [Fact]
        public void CleanupStale_DeletesOnlyOldAdminOwnedUpdateFolders()
        {
            // A successful update exits right after launching the installer, so its folder (~55 MB) was never deleted.
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (!new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            {
                return; // only an elevated process creates Administrators-owned folders
            }

            using var tempRoot = new TempDirectory();
            var old = new UpdateTempDirectoryProvider(tempRoot.Path).CreateUpdateTempDirectory(new SemanticVersion(1, 5, 0));
            var recent = new UpdateTempDirectoryProvider(tempRoot.Path).CreateUpdateTempDirectory(new SemanticVersion(1, 6, 0));
            var userOwned = Directory.CreateDirectory(Path.Combine(tempRoot.Path, "ThreadPilot-update-planted")).FullName;
            var userSecurity = new DirectoryInfo(userOwned).GetAccessControl();
            userSecurity.SetOwner(identity.User!);
            new DirectoryInfo(userOwned).SetAccessControl(userSecurity);
            File.WriteAllText(Path.Combine(old, "setup.exe"), "installer");
            foreach (var directory in new[] { old, userOwned })
            {
                Directory.SetCreationTimeUtc(directory, DateTime.UtcNow.AddDays(-2));
            }

            new UpdateTempDirectoryProvider(tempRoot.Path).CleanupStale(TimeSpan.FromDays(1));

            Assert.False(Directory.Exists(old));
            Assert.True(Directory.Exists(recent));
            Assert.True(Directory.Exists(userOwned));
        }

        [Fact]
        public async Task UpdateInstallerService_UsesSilentRestartingUpdateMode()
        {
            using var tempRoot = new TempDirectory();
            var tempProvider = new UpdateTempDirectoryProvider(tempRoot.Path);
            var updateDirectory = tempProvider.CreateUpdateTempDirectory(new SemanticVersion(1, 5, 0));
            var installerPath = Path.Combine(updateDirectory, "ThreadPilot_v1.5.0_Setup.exe");
            File.WriteAllText(installerPath, "installer");
            IReadOnlyList<string>? launchedArguments = null;
            var launcher = new Mock<IUpdateProcessLauncher>();
            launcher
                .Setup(service => service.LaunchElevatedAsync(installerPath, It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
                .Callback<string, IReadOnlyList<string>, CancellationToken>((_, arguments, _) => launchedArguments = arguments)
                .Returns(Task.CompletedTask);
            var service = new UpdateInstallerService(tempProvider, launcher.Object);

            await service.LaunchInstallerElevatedAsync(installerPath);

            Assert.NotNull(launchedArguments);
            Assert.Contains("/VERYSILENT", launchedArguments);
            Assert.Contains("/CLOSEAPPLICATIONS", launchedArguments);
            Assert.Contains("/RESTARTAPPLICATIONS", launchedArguments);
            Assert.Contains("/THREADPILOTUPDATE=1", launchedArguments);
        }

        [Fact]
        public void InstallerScript_RestartsOnlyInAppUpdates()
        {
            var setupScript = File.ReadAllText(Path.Combine(GetRepositoryRoot(), "Installer", "setup.iss"));

            Assert.Contains("[Run]", setupScript, StringComparison.Ordinal);
            Assert.Contains("Check: IsThreadPilotUpdate", setupScript, StringComparison.Ordinal);
            Assert.Contains("{param:THREADPILOTUPDATE|0}", setupScript, StringComparison.Ordinal);
        }

        [Fact]
        public void ReleaseWorkflow_SignsAndVerifiesBeforeGeneratingAndUploadingChecksums()
        {
            var workflow = File.ReadAllText(Path.Combine(GetRepositoryRoot(), ".github", "workflows", "release.yml"));
            var signIndex = workflow.IndexOf("- name: Sign installer with SignPath", StringComparison.Ordinal);
            var verifyIndex = workflow.IndexOf("- name: Use the signed installer and verify Authenticode", StringComparison.Ordinal);
            var checksumIndex = workflow.IndexOf("- name: Generate checksums", StringComparison.Ordinal);
            var uploadIndex = workflow.IndexOf("- name: Upload checksums artifact", StringComparison.Ordinal);

            Assert.True(signIndex >= 0);
            Assert.True(verifyIndex > signIndex);
            Assert.True(checksumIndex > verifyIndex);
            Assert.True(uploadIndex > checksumIndex);
        }

        [Fact]
        public void ReleaseWorkflow_RequiresPublisherForProductionSigningAndRejectsUnsignedWhenConfigured()
        {
            var workflow = File.ReadAllText(Path.Combine(GetRepositoryRoot(), ".github", "workflows", "release.yml"));

            Assert.Contains("UPDATE_EXPECTED_PUBLISHER must be configured", workflow, StringComparison.Ordinal);
            Assert.Contains("Cannot publish an unsigned release while UPDATE_EXPECTED_PUBLISHER is configured.", workflow, StringComparison.Ordinal);
        }

        private static UpdateDownloadService CreateDownloadService(
            string tempRoot,
            IUpdateDownloadClient client,
            UpdateSignaturePolicy? signaturePolicy = null,
            UpdateSignatureStatus status = UpdateSignatureStatus.Unknown)
        {
            var signature = new Mock<IUpdateSignatureVerifier>();
            signature.Setup(verifier => verifier.Verify(It.IsAny<string>(), It.IsAny<string?>())).Returns(status);
            return CreateDownloadService(tempRoot, client, signaturePolicy, signature.Object);
        }

        private static UpdateDownloadService CreateDownloadService(
            string tempRoot,
            IUpdateDownloadClient client,
            UpdateSignaturePolicy? signaturePolicy,
            IUpdateSignatureVerifier signature)
        {
            return new UpdateDownloadService(
                client,
                new UpdateTempDirectoryProvider(tempRoot),
                CreateVersionProvider(),
                signature,
                signaturePolicy ?? new UpdateSignaturePolicy(null),
                NullLogger<UpdateDownloadService>.Instance);
        }

        private static IApplicationVersionProvider CreateVersionProvider()
        {
            var versionProvider = new Mock<IApplicationVersionProvider>();
            versionProvider.SetupGet(provider => provider.CurrentVersion).Returns(new SemanticVersion(1, 3, 1));
            versionProvider.SetupGet(provider => provider.DisplayVersion).Returns("v1.3.1");
            return versionProvider.Object;
        }

        private static UpdateReleaseInfo CreateReleaseWithInstallerAndChecksum()
        {
            return CreateRelease(
                new UpdateAsset("ThreadPilot_v1.4.0_Setup.exe", new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/ThreadPilot_v1.4.0_Setup.exe"), 10),
                new UpdateAsset("SHA256SUMS.txt", new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/SHA256SUMS.txt"), 10));
        }

        private static UpdateReleaseInfo CreateRelease(params UpdateAsset[] assets)
        {
            return new UpdateReleaseInfo(
                new SemanticVersion(1, 4, 0),
                "v1.4.0",
                new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases/tag/v1.4.0"),
                false,
                assets);
        }

        private static string ComputeSha256(byte[] bytes)
        {
            var hash = System.Security.Cryptography.SHA256.HashData(bytes);
            return Convert.ToHexString(hash);
        }

        private static string GetRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ThreadPilot.csproj")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("Repository root was not found.");
        }

        private sealed class Harness
        {
            public ApplicationSettingsModel Settings { get; } = new();

            public ApplicationSettingsModel? SavedSettings { get; private set; }

            public FakeClock Clock { get; } = new();

            public FakeGitHubReleaseClient ReleaseClient { get; } = new(
                """
                [
                  {
                    "tag_name": "v1.4.0",
                    "prerelease": false,
                    "draft": false,
                    "html_url": "https://github.com/PrimeBuild-pc/ThreadPilot/releases/tag/v1.4.0",
                    "assets": [
                      { "name": "ThreadPilot_v1.4.0_Setup.exe", "browser_download_url": "https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/ThreadPilot_v1.4.0_Setup.exe", "size": 100 },
                      { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/SHA256SUMS.txt", "size": 100 }
                    ]
                  }
                ]
                """);

            public Mock<IUpdateDownloadService> Download { get; } = new(MockBehavior.Strict);

            public Mock<IUpdateInstallerService> Installer { get; } = new(MockBehavior.Strict);

            public Mock<IApplicationShutdownService> Shutdown { get; } = new(MockBehavior.Strict);

            public Mock<IUpdateTempDirectoryProvider> TempProvider { get; } = new(MockBehavior.Strict);

            public string TempDirectory { get; }

            public UpdateService Service { get; }

            public Harness()
            {
                this.TempDirectory = Directory.CreateTempSubdirectory("ThreadPilotUpdateTest").FullName;
                var settingsService = new Mock<IApplicationSettingsService>();
                settingsService.SetupGet(service => service.Settings).Returns(() => this.Settings.Clone());
                settingsService
                    .Setup(service => service.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                    .Callback<Action<ApplicationSettingsModel>>(edit =>
                    {
                        edit(this.Settings);
                        this.SavedSettings = this.Settings.Clone();
                    })
                    .Returns(Task.CompletedTask);

                var versionProvider = new Mock<IApplicationVersionProvider>();
                versionProvider.SetupGet(provider => provider.CurrentVersion).Returns(new SemanticVersion(1, 3, 1));
                versionProvider.SetupGet(provider => provider.DisplayVersion).Returns("v1.3.1");

                this.TempProvider.Setup(provider => provider.Cleanup(It.IsAny<string>()));

                this.Shutdown.Setup(service => service.RequestShutdownForUpdate());
                this.Installer
                    .Setup(service => service.LaunchInstallerElevatedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .Returns(Task.CompletedTask);

                this.Service = new UpdateService(
                    new GitHubUpdateChecker(this.ReleaseClient),
                    settingsService.Object,
                    versionProvider.Object,
                    this.Download.Object,
                    this.Installer.Object,
                    this.TempProvider.Object,
                    this.Shutdown.Object,
                    this.Clock,
                    NullLogger<UpdateService>.Instance);
            }
        }

        private sealed class FakeClock : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(2026, 6, 7, 12, 0, 0, TimeSpan.Zero);
        }

        private sealed class FakeGitHubReleaseClient : IGitHubReleaseClient
        {
            private readonly string releasesJson;

            public bool RequestedReleases { get; private set; }

            public FakeGitHubReleaseClient(string releasesJson)
            {
                this.releasesJson = releasesJson;
            }

            public Task<string> GetReleasesJsonAsync(string owner, string repo, CancellationToken cancellationToken = default)
            {
                this.RequestedReleases = true;
                return Task.FromResult(this.releasesJson);
            }
        }

        private sealed class FakeUpdateDownloadClient : IUpdateDownloadClient
        {
            private readonly byte[] fileBytes;
            private readonly string? checksumsText;

            public FakeUpdateDownloadClient(byte[] fileBytes, string? checksumsText)
            {
                this.fileBytes = fileBytes;
                this.checksumsText = checksumsText;
            }

            public Task DownloadFileAsync(Uri uri, string destinationPath, CancellationToken cancellationToken = default)
            {
                File.WriteAllBytes(destinationPath, this.fileBytes);
                return Task.CompletedTask;
            }

            public Task<string?> TryDownloadStringAsync(Uri uri, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(this.checksumsText);
            }
        }

        private sealed class TempDirectory : IDisposable
        {
            public string Path { get; } = Directory.CreateTempSubdirectory("ThreadPilotUpdateTest").FullName;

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
