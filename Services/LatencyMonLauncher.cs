/*
 * ThreadPilot - opens LatencyMon (Resplendence) as an independent check of the interrupt measurements.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Threading.Tasks;
    using ThreadPilot.Services.Abstractions;

    public interface ILatencyMonLauncher
    {
        bool IsInstalled { get; }

        /// <summary>Installs LatencyMon with winget; returns null on success, otherwise what went wrong.</summary>
        Task<string?> InstallAsync();

        void Open();
    }

    public sealed class LatencyMonLauncher : ILatencyMonLauncher
    {
        private const string WingetId = "Resplendence.LatencyMon";

        private readonly IProcessRunner processRunner;

        public LatencyMonLauncher(IProcessRunner processRunner) => this.processRunner = processRunner;

        public bool IsInstalled => FindExecutable() != null;

        public async Task<string?> InstallAsync()
        {
            // The packaged winget.exe in Program Files, not the per-user alias: ThreadPilot runs elevated and
            // must not start a program from a folder a normal process can write.
            var installer = new Windows.Management.Deployment.PackageManager()
                .FindPackagesForUser(string.Empty, "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe")
                .FirstOrDefault();
            if (installer == null)
            {
                return "winget is not available on this PC.";
            }

            var result = await this.processRunner.RunAsync(
                Path.Combine(installer.InstalledLocation.Path, "winget.exe"),
                ["install", "--id", WingetId, "--exact", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"],
                TimeSpan.FromMinutes(5)).ConfigureAwait(false);

            if (this.IsInstalled)
            {
                return null;
            }

            var detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
            return $"winget exit code {result.ExitCode}. {detail.Trim().Split('\n').LastOrDefault()?.Trim()}";
        }

        public void Open()
        {
            var executable = FindExecutable() ?? throw new FileNotFoundException("LatencyMon is not installed.");
            using var process = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
        }

        private static string? FindExecutable() => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(folder => Path.Combine(Environment.GetFolderPath(folder), "LatencyMon", "LatMon.exe"))
            .FirstOrDefault(File.Exists);
    }
}
