namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Security.Principal;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Services.Abstractions;

    /// <summary>
    /// The sign-in task of the Microsoft Store package. It is not elevated: it activates the package, and Windows asks for
    /// UAC. The installed app uses LaunchTaskService.
    /// </summary>
    public partial class StoreTaskService : IElevatedTaskService
    {
        private static readonly string SchTasksExecutablePath = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
        private static readonly TimeSpan ScheduledTaskTimeout = TimeSpan.FromSeconds(20);

        private readonly ILogger<StoreTaskService> logger;
        private readonly IProcessRunner processRunner;
        private readonly Func<string>? currentUserProvider;
        private readonly Func<string?, bool> isProtectedInstallPath;
        private readonly Func<string?> packageFamilyNameProvider;

        public StoreTaskService(ILogger<StoreTaskService> logger, IProcessRunner processRunner)
            : this(logger, processRunner, null)
        {
        }

        public StoreTaskService(
            ILogger<StoreTaskService> logger,
            IProcessRunner processRunner,
            Func<string>? currentUserProvider,
            Func<string?, bool>? isProtectedInstallPath = null,
            Func<string?>? packageFamilyNameProvider = null)
        {
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
            this.currentUserProvider = currentUserProvider;
            this.isProtectedInstallPath = isProtectedInstallPath ?? InstallPath.IsProtected;
            this.packageFamilyNameProvider = packageFamilyNameProvider ?? GetCurrentPackageFamilyName;
        }

        /// <summary>
        /// Store build: the logon task runs this (non-elevated) to activate the package by its app ID. Started by path,
        /// a packaged exe has no package identity and can fail to load files MSIX shares between packages; activation
        /// gives identity, and Windows then asks for UAC consent because the exe requires administrator rights.
        /// </summary>
        public static string StoreActivationLauncherPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        public string LaunchTaskName => "ThreadPilot_Store_Launch";

        public string AutostartTaskName => "ThreadPilot_Store_Startup";

        /// <summary>No UAC-free launch in the Store build: every elevation is a UAC prompt. Drops any older task.</summary>
        public async Task<bool> EnsureLaunchTaskAsync()
        {
            await this.RemoveLaunchTaskAsync();
            return false;
        }

        public Task<bool> TryRunLaunchTaskAsync() => Task.FromResult(false);

        public async Task<bool> RemoveLaunchTaskAsync()
        {
            try
            {
                await this.RemoveTasksOutsideProtectedLocationsAsync();
                var result = await this.RunSchTasksAsync(new List<string> { "/Delete", "/TN", this.LaunchTaskName, "/F" });

                var removed = result.ExitCode == 0 || (result.ExitCode == 1 && await this.IsTaskAbsentAsync(this.LaunchTaskName));
                LogLaunchTaskRemoved(this.logger, this.LaunchTaskName, result.ExitCode);
                return removed;
            }
            catch (Exception ex)
            {
                LogRemoveLaunchTaskException(this.logger, ex);
                return false;
            }
        }

        public async Task<string?> GetAutostartTaskExecutablePathAsync()
        {
            try
            {
                return await this.QueryTaskCommandAsync(this.AutostartTaskName);
            }
            catch (Exception ex)
            {
                LogAutostartTaskQueryException(this.logger, ex);
                return null;
            }
        }

        public async Task<bool> EnsureAutostartTaskAsync(string executablePath, string arguments)
        {
            try
            {
                if (!IsValidExecutablePath(executablePath))
                {
                    LogSkipEnsureAutostartTaskInvalidPath(this.logger, executablePath);
                    return false;
                }

                if (!this.isProtectedInstallPath(executablePath))
                {
                    LogAutostartTaskNotRegisteredUnprotectedPath(this.logger, executablePath);
                    return false;
                }

                var packageFamilyName = this.packageFamilyNameProvider();
                if (string.IsNullOrWhiteSpace(packageFamilyName))
                {
                    LogAutostartTaskNoPackageIdentity(this.logger);
                    return false;
                }

                var result = await this.RunSchTasksAsync(new List<string>
                {
                    "/Create",
                    "/TN", this.AutostartTaskName,
                    "/TR", $"\"{StoreActivationLauncherPath}\" shell:AppsFolder\\{packageFamilyName}!App", // no arguments: "Start minimized" is read from settings
                    "/SC", "ONLOGON",
                    "/RL", "LIMITED",
                    "/F",
                    "/RU", this.currentUserProvider?.Invoke() ?? GetCurrentUserName(),
                });

                if (result.ExitCode == 0)
                {
                    LogAutostartTaskEnsured(this.logger, this.AutostartTaskName);
                    return true;
                }

                LogEnsureAutostartTaskFailed(this.logger, result.ExitCode, result.StandardError);
                return false;
            }
            catch (Exception ex)
            {
                LogEnsureAutostartTaskException(this.logger, ex);
                return false;
            }
        }

        public async Task<bool> RemoveAutostartTaskAsync()
        {
            try
            {
                var result = await this.RunSchTasksAsync(new List<string>
                {
                    "/Delete",
                    "/TN", this.AutostartTaskName,
                    "/F",
                });

                if (result.ExitCode == 0)
                {
                    LogAutostartTaskRemoved(this.logger, this.AutostartTaskName);
                    return true;
                }

                // Exit code 1 also covers access denied: only "already removed" if the task is really gone.
                if (result.ExitCode == 1 && await this.IsTaskAbsentAsync(this.AutostartTaskName))
                {
                    LogAutostartTaskAlreadyRemoved(this.logger, this.AutostartTaskName);
                    return true;
                }

                LogRemoveAutostartTaskFailed(this.logger, result.ExitCode, result.StandardError);
                return false;
            }
            catch (Exception ex)
            {
                LogRemoveAutostartTaskException(this.logger, ex);
                return false;
            }
        }

        private async Task<bool> IsTaskAbsentAsync(string taskName) =>
            (await this.RunSchTasksAsync(new List<string> { "/Query", "/TN", taskName })).ExitCode != 0;

        public async Task<bool> IsAutostartTaskRegisteredAsync()
        {
            try
            {
                var result = await this.RunSchTasksAsync(new List<string>
                {
                    "/Query",
                    "/TN", this.AutostartTaskName,
                });

                var exists = result.ExitCode == 0;
                LogAutostartTaskQueryResult(this.logger, this.AutostartTaskName, exists, result.ExitCode);
                return exists;
            }
            catch (Exception ex)
            {
                LogAutostartTaskQueryException(this.logger, ex);
                return false;
            }
        }

        // Deletes ThreadPilot tasks left pointing at a user-writable exe (portable or dev copies, older versions).
        private async Task RemoveTasksOutsideProtectedLocationsAsync()
        {
            foreach (var taskName in new[] { this.LaunchTaskName, this.AutostartTaskName })
            {
                var command = await this.QueryTaskCommandAsync(taskName);
                if (command == null || this.isProtectedInstallPath(command) || IsStoreActivationCommand(command))
                {
                    continue;
                }

                var result = await this.RunSchTasksAsync(new List<string> { "/Delete", "/TN", taskName, "/F" });
                LogUnprotectedTaskRemoved(this.logger, taskName, command, result.ExitCode);
            }
        }

        // schtasks prints the XML in the console code page despite its UTF-16 header, so read it as text.
        private async Task<string?> QueryTaskCommandAsync(string taskName)
        {
            var result = await this.RunSchTasksAsync(new List<string> { "/Query", "/TN", taskName, "/XML" });
            if (result.ExitCode != 0)
            {
                return null;
            }

            var match = Regex.Match(result.StandardOutput ?? string.Empty, "<Command>(.*?)</Command>", RegexOptions.Singleline);
            return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value).Trim().Trim('"') : null;
        }

        private static bool IsStoreActivationCommand(string command) =>
            string.Equals(command, StoreActivationLauncherPath, StringComparison.OrdinalIgnoreCase);

        private static string? GetCurrentPackageFamilyName()
        {
            var length = 0;
            if (GetCurrentPackageFamilyNameNative(ref length, null) != ErrorInsufficientBuffer)
            {
                return null; // APPMODEL_ERROR_NO_PACKAGE: not running with package identity.
            }

            var buffer = new StringBuilder(length);
            return GetCurrentPackageFamilyNameNative(ref length, buffer) == 0 ? buffer.ToString() : null;
        }

        private const int ErrorInsufficientBuffer = 122;

        [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "GetCurrentPackageFamilyName", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetCurrentPackageFamilyNameNative(ref int packageFamilyNameLength, StringBuilder? packageFamilyName);

        private static bool IsValidExecutablePath(string? executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath))
            {
                return false;
            }

            return File.Exists(executablePath) &&
                   string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase);
        }

        private static string GetCurrentUserName()
        {
            var userName = WindowsIdentity.GetCurrent().Name;
            if (string.IsNullOrWhiteSpace(userName))
            {
                throw new InvalidOperationException("Could not determine current user identity for launch task registration.");
            }

            return userName;
        }

        private Task<ProcessRunResult> RunSchTasksAsync(IReadOnlyList<string> arguments)
        {
            return this.processRunner.RunAsync(SchTasksExecutablePath, arguments, ScheduledTaskTimeout);
        }

        [LoggerMessage(EventId = 4257, Level = LogLevel.Warning, Message = "Skipping autostart task registration due to invalid executable path: {Path}")]
        private static partial void LogSkipEnsureAutostartTaskInvalidPath(ILogger logger, string path);

        [LoggerMessage(EventId = 4258, Level = LogLevel.Information, Message = "Ensured autostart task '{TaskName}'")]
        private static partial void LogAutostartTaskEnsured(ILogger logger, string taskName);

        [LoggerMessage(EventId = 4259, Level = LogLevel.Warning, Message = "Failed to ensure autostart task. Exit code: {ExitCode}, Error: {Error}")]
        private static partial void LogEnsureAutostartTaskFailed(ILogger logger, int exitCode, string error);

        [LoggerMessage(EventId = 4260, Level = LogLevel.Warning, Message = "Exception while ensuring autostart task")]
        private static partial void LogEnsureAutostartTaskException(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4261, Level = LogLevel.Information, Message = "Removed autostart task '{TaskName}'")]
        private static partial void LogAutostartTaskRemoved(ILogger logger, string taskName);

        [LoggerMessage(EventId = 4262, Level = LogLevel.Debug, Message = "Autostart task '{TaskName}' was already absent")]
        private static partial void LogAutostartTaskAlreadyRemoved(ILogger logger, string taskName);

        [LoggerMessage(EventId = 4263, Level = LogLevel.Warning, Message = "Failed to remove autostart task. Exit code: {ExitCode}, Error: {Error}")]
        private static partial void LogRemoveAutostartTaskFailed(ILogger logger, int exitCode, string error);

        [LoggerMessage(EventId = 4264, Level = LogLevel.Warning, Message = "Exception while removing autostart task")]
        private static partial void LogRemoveAutostartTaskException(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4265, Level = LogLevel.Debug, Message = "Autostart task query for '{TaskName}': Exists={Exists}, ExitCode={ExitCode}")]
        private static partial void LogAutostartTaskQueryResult(ILogger logger, string taskName, bool exists, int exitCode);

        [LoggerMessage(EventId = 4266, Level = LogLevel.Warning, Message = "Exception while querying autostart task")]
        private static partial void LogAutostartTaskQueryException(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4270, Level = LogLevel.Warning, Message = "Autostart task not registered: '{ExecutablePath}' is outside Program Files, so a non-admin user could replace it")]
        private static partial void LogAutostartTaskNotRegisteredUnprotectedPath(ILogger logger, string executablePath);

        [LoggerMessage(EventId = 4271, Level = LogLevel.Warning, Message = "Removed task '{TaskName}' pointing at '{Command}' outside Program Files (schtasks exit code {ExitCode})")]
        private static partial void LogUnprotectedTaskRemoved(ILogger logger, string taskName, string command, int exitCode);

        [LoggerMessage(EventId = 4272, Level = LogLevel.Debug, Message = "Launch task '{TaskName}' removed because autostart is off (schtasks exit code {ExitCode})")]
        private static partial void LogLaunchTaskRemoved(ILogger logger, string taskName, int exitCode);

        [LoggerMessage(EventId = 4273, Level = LogLevel.Warning, Message = "Exception while removing elevated launch task")]
        private static partial void LogRemoveLaunchTaskException(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4274, Level = LogLevel.Warning, Message = "Autostart task not registered: the Store build is running without package identity")]
        private static partial void LogAutostartTaskNoPackageIdentity(ILogger logger);
    }
}
