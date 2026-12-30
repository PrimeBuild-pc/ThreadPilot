namespace ThreadPilot.Core.Tests
{
    public sealed class PackagingMetadataTests
    {
        private const string ReleaseVersion = "1.12.0";
        private const string ReleaseAssemblyVersion = "1.12.0.0";

        [Fact]
        public void InnoInstaller_UsesStableDisplayNameAndSeparateVersionMetadata()
        {
            var root = FindRepositoryRoot();
            var script = File.ReadAllText(Path.Combine(root, "Installer", "setup.iss"));

            Assert.Contains("AppName={#MyAppName}", script, StringComparison.Ordinal);
            Assert.Contains("AppVersion={#MyAppVersion}", script, StringComparison.Ordinal);
            Assert.Contains("AppVerName={#MyAppName}", script, StringComparison.Ordinal);
            Assert.DoesNotContain("AppVerName={#MyAppName} {#MyAppVersion}", script, StringComparison.Ordinal);
            Assert.Contains($"#define MyAppVersion \"{ReleaseVersion}\"", script, StringComparison.Ordinal);
        }

        [Fact]
        public void PrimaryInstaller_ReplacesOldTasksBeforeAnythingOpensTheApp()
        {
            var script = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "Installer", "setup.iss"));
            var run = script[script.IndexOf("[Run]", StringComparison.Ordinal)..script.IndexOf("[Registry]", StringComparison.Ordinal)];
            var entries = run.Split('\n').Where(line => line.StartsWith("Filename:", StringComparison.Ordinal)).ToArray();

            Assert.Contains("Parameters: \"--migrate-tasks\"; Flags: runhidden waituntilterminated", entries[0], StringComparison.Ordinal);
            Assert.DoesNotContain("Check:", entries[0], StringComparison.Ordinal); // silent installs and in-app updates too
        }

        [Fact]
        public void CommandLineClient_ChecksTheLaunchTaskBeforeRunningIt()
        {
            var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "Cli", "AppConnection.cs"));

            Assert.InRange(source.IndexOf("LaunchTask.IsExpected(", StringComparison.Ordinal), 1, source.IndexOf("/Run /TN {taskName}", StringComparison.Ordinal));
            Assert.DoesNotContain("LegacyLaunchName", source, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ThreadPilot_Launch\"", source, StringComparison.Ordinal);
        }

        [Fact]
        public void PrimaryInstaller_AlwaysInstallsInProgramFiles_AndMovesOldFoldersWithoutTheOldUninstaller()
        {
            var root = FindRepositoryRoot();
            var script = File.ReadAllText(Path.Combine(root, "Installer", "setup.iss"));

            Assert.Contains(@"DefaultDirName={autopf}\{#MyAppName}", script, StringComparison.Ordinal);
            Assert.Contains("DisableDirPage=yes", script, StringComparison.Ordinal);
            Assert.Contains("UsePreviousAppDir=no", script, StringComparison.Ordinal);
            Assert.Contains("MovePreviousInstall", script, StringComparison.Ordinal);

            // The old uninstaller would also delete %AppData%\ThreadPilot, the user's settings.
            Assert.DoesNotContain("unins000.exe'", script.Replace("DeleteFile(AddBackslash(OldDir) + 'unins000.exe');", string.Empty), StringComparison.Ordinal);
            Assert.DoesNotContain("DelTree", script, StringComparison.Ordinal);

            // The old folder may be user-writable: swapped for a junction, admin deletes would land elsewhere.
            var move = script[script.IndexOf("procedure MovePreviousInstall()", StringComparison.Ordinal)..];
            Assert.True(
                move.IndexOf("if HasReparsePointOnPath(OldDir) then", StringComparison.Ordinal)
                < move.IndexOf("DelayDeleteFile(", StringComparison.Ordinal));
            Assert.Contains("external 'GetFileAttributesW@kernel32.dll stdcall'", script, StringComparison.Ordinal);

            // A copy still closing (in-app update) holds the exe for a moment; the rest goes only once it is gone.
            Assert.Contains("DelayDeleteFile(AddBackslash(OldDir) + '{#MyAppExeName}', 40);", move, StringComparison.Ordinal);
            Assert.Contains("if FileExists(AddBackslash(OldDir) + '{#MyAppExeName}') then", move, StringComparison.Ordinal);
        }

        [Fact]
        public void PrimaryInstaller_RemovesThreadPilotOwnedDataOnlyDuringUninstall()
        {
            var root = FindRepositoryRoot();
            var script = File.ReadAllText(Path.Combine(root, "Installer", "setup.iss"));

            Assert.Contains("UninstallLogMode=overwrite", script, StringComparison.Ordinal);
            Assert.Contains("--prepare-uninstall", script, StringComparison.Ordinal);
            Assert.Contains("{param:PURGEDATA|1}", script, StringComparison.Ordinal);
            Assert.Contains("Type: dirifempty; Name: \"{app}\"", script, StringComparison.Ordinal);
            Assert.DoesNotContain("filesandordirs", script, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("{userappdata}", script, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("[InstallDelete]", script, StringComparison.Ordinal);
            Assert.DoesNotContain("taskkill.exe", script, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void LocalAndPublishedPortablePackages_UseTheSameManifestAndUninstaller()
        {
            var root = FindRepositoryRoot();
            AssertFileContains(Path.Combine(root, "build", "portable-uninstall.ps1"), "uninstall-files.json");
            AssertFileContains(Path.Combine(root, "build", "package-release-zips.ps1"), "portable-uninstall.bat");
            AssertFileContains(Path.Combine(root, "build", "build-release.ps1"), "package-release-zips.ps1");
            AssertFileContains(Path.Combine(root, "build", "build-release.ps1"), "publish-tp.ps1");
            AssertFileContains(Path.Combine(root, "build", "build-installer.ps1"), "publish-tp.ps1");
            AssertFileContains(Path.Combine(root, ".github", "workflows", "release.yml"), "package-release-zips.ps1");
        }

        [Fact]
        public void PrimaryInstaller_CleansOnlyRecognizedLegacyBetaUninstallRegistryEntries()
        {
            var root = FindRepositoryRoot();
            var script = File.ReadAllText(Path.Combine(root, "Installer", "setup.iss"));

            Assert.Contains("ThreadPilot 0.1.0-beta", script, StringComparison.Ordinal);
            Assert.Contains("DeleteLegacyBetaUninstallEntry", script, StringComparison.Ordinal);
            Assert.Contains("DisplayName", script, StringComparison.Ordinal);
            Assert.Contains("InstallLocation", script, StringComparison.Ordinal);
            Assert.Contains("{autopf}\\ThreadPilot", script, StringComparison.Ordinal);
            Assert.DoesNotContain(@"DeleteKeyIncludingSubkeys(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall')", script, StringComparison.Ordinal);
        }

        [Fact]
        public void VersionMetadata_IsBumpedToReleaseVersion()
        {
            var root = FindRepositoryRoot();

            AssertFileContains(Path.Combine(root, "ThreadPilot.csproj"), $"<Version>{ReleaseVersion}</Version>");
            AssertFileContains(Path.Combine(root, "ThreadPilot.csproj"), $"<AssemblyVersion>{ReleaseAssemblyVersion}</AssemblyVersion>");
            AssertFileContains(Path.Combine(root, "ThreadPilot.csproj"), $"<FileVersion>{ReleaseAssemblyVersion}</FileVersion>");
            AssertFileContains(Path.Combine(root, "ThreadPilot.csproj"), $"<InformationalVersion>{ReleaseVersion}</InformationalVersion>");
            AssertFileContains(Path.Combine(root, "app.manifest"), $"version=\"{ReleaseAssemblyVersion}\"");
            AssertFileContains(Path.Combine(root, "app.store.manifest"), $"version=\"{ReleaseAssemblyVersion}\"");
            AssertFileContains(Path.Combine(root, "chocolatey", "threadpilot.nuspec"), $"<version>{ReleaseVersion}</version>");
            AssertFileContains(Path.Combine(root, "chocolatey", "threadpilot.nuspec"), $"releases/tag/v{ReleaseVersion}");
            AssertFileContains(Path.Combine(root, "build", "build-release.ps1"), $"[string]$Version = \"{ReleaseVersion}\"");
            AssertFileContains(Path.Combine(root, "build", "build-installer.ps1"), $"[string]$Version = \"{ReleaseVersion}\"");
            AssertFileContains(Path.Combine(root, "build", "package-release-zips.ps1"), $"[string]$Version = \"{ReleaseVersion}\"");
            AssertFileContains(Path.Combine(root, "docs", "release", "RELEASE_NOTES.md"), $"v{ReleaseVersion}");
        }

        [Fact]
        public void ReleaseWorkflow_SeparatesStableAndPreviewChannels()
        {
            var root = FindRepositoryRoot();
            var workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
            Assert.Contains("prerelease: ${{ needs.build.outputs.prerelease == 'true' }}", workflow, StringComparison.Ordinal);
            Assert.Contains("make_latest: ${{ needs.build.outputs.prerelease == 'true' && 'false' || 'true' }}", workflow, StringComparison.Ordinal);
            Assert.Contains("if: needs.release.result == 'success' && needs.build.outputs.prerelease != 'true'", workflow, StringComparison.Ordinal);
            Assert.Contains("cp \"docs/releases/${{ needs.build.outputs.tag }}.md\" release-notes.md", workflow, StringComparison.Ordinal);
            AssertFileContains(Path.Combine(root, ".github", "workflows", "ci-devsecops.yml"), "runs-on: windows-2025");
            Assert.True(File.Exists(Path.Combine(root, "docs", "releases", $"v{ReleaseVersion}.md")));
        }

        private static void AssertFileContains(string path, string expected)
        {
            var content = File.ReadAllText(path);
            Assert.Contains(expected, content, StringComparison.Ordinal);
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "ThreadPilot.csproj")) &&
                    Directory.Exists(Path.Combine(directory.FullName, "Installer")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new InvalidOperationException("Repository root could not be located.");
        }
    }
}
