namespace ThreadPilot.Services
{
    using System;
    using System.IO;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;

    public partial class AutostartService : IAutostartService
    {
        private const string REGISTRYKEYPATH = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string APPLICATIONNAME = "ThreadPilot";

        private readonly ILogger<AutostartService> logger;
        private readonly IElevationService elevationService;
        private readonly IElevatedTaskService elevatedTaskService;
        private volatile bool isAutostartEnabled;
        private volatile string? autostartPath;

        public event EventHandler<AutostartStatusChangedEventArgs>? AutostartStatusChanged;

        public bool IsAutostartEnabled => this.isAutostartEnabled;

        public string? AutostartPath => this.autostartPath;

        public AutostartService(ILogger<AutostartService> logger, IElevationService elevationService, IElevatedTaskService elevatedTaskService)
        {
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.elevationService = elevationService ?? throw new ArgumentNullException(nameof(elevationService));
            this.elevatedTaskService = elevatedTaskService ?? throw new ArgumentNullException(nameof(elevatedTaskService));

            // Initialize current status without surfacing startup exceptions.
            TaskSafety.FireAndForget(this.CheckAutostartStatusAsync(), ex =>
            {
                LogAutostartInitializationFailed(this.logger, ex);
            });
        }

        public bool IsAutostartSupported => InstallPath.IsProtected(this.GetExecutablePath());

        public async Task EnsureAutostartAsync(bool startMinimized)
        {
            // A Store update installs into a new versioned folder, so a task that still exists may point at a removed exe. For the
            // installed app, a task that is missing, altered or of an earlier version is reported as not pointing here.
            if (this.IsAutostartSupported && !await this.AutostartTaskTargetsCurrentExecutableAsync())
            {
                await this.EnableAutostartAsync(startMinimized);
                return;
            }

            // Registers the launch task when it is missing or altered; also drops the tasks of earlier versions.
            await this.elevatedTaskService.EnsureLaunchTaskAsync();
        }

        private async Task<bool> AutostartTaskTargetsCurrentExecutableAsync()
        {
            var taskPath = await this.elevatedTaskService.GetAutostartTaskExecutablePathAsync();

            // The Store task activates the package by app ID, which survives updates; an older task that ran the exe by path does not match.
            var currentPath = StoreDistribution.IsStoreBuild ? StoreTaskService.StoreActivationLauncherPath : this.GetExecutablePath();
            if (string.IsNullOrWhiteSpace(taskPath) || string.IsNullOrWhiteSpace(currentPath))
            {
                return false;
            }

            try
            {
                return string.Equals(Path.GetFullPath(taskPath), Path.GetFullPath(currentPath), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        public async Task<bool> EnableAutostartAsync(bool startMinimized = true)
        {
            try
            {
                var executablePath = this.GetExecutablePath();
                if (string.IsNullOrEmpty(executablePath))
                {
                    LogAutostartExecutablePathMissing(this.logger);
                    return false;
                }

                var arguments = this.GetAutostartArguments(startMinimized);
                var fullCommand = $"\"{executablePath}\" {arguments}";

                if (!this.elevationService.IsRunningAsAdministrator())
                {
                    LogAutostartRequiresElevation(this.logger);

                    var elevationRequested = await this.elevationService.RequestElevationIfNeeded();
                    if (!elevationRequested)
                    {
                        return false;
                    }

                    LogAutostartDeferredToElevatedInstance(this.logger);
                    return false;
                }

                var scheduledTaskCreated = await this.elevatedTaskService.EnsureAutostartTaskAsync(executablePath, arguments);
                if (scheduledTaskCreated)
                {
                    this.TryRemoveLegacyRegistryAutostart();
                }

                if (!scheduledTaskCreated)
                {
                    LogAutostartTaskRegistrationFailed(this.logger);
                    return false;
                }

                // The UAC-free launch task exists only while autostart is on; the Store build deletes it instead (no UAC-free path).
                if (!await this.elevatedTaskService.EnsureLaunchTaskAsync() && !StoreDistribution.IsStoreBuild)
                {
                    LogLaunchTaskNotEnsured(this.logger);
                }

                this.isAutostartEnabled = true;
                this.autostartPath = fullCommand;

                LogAutostartEnabled(this.logger, fullCommand);

                this.AutostartStatusChanged?.Invoke(this, new AutostartStatusChangedEventArgs(
                    true, startMinimized, fullCommand));

                return true;
            }
            catch (Exception ex)
            {
                LogEnableAutostartFailed(this.logger, ex);

                this.AutostartStatusChanged?.Invoke(this, new AutostartStatusChangedEventArgs(
                    false, startMinimized, null, ex));

                return false;
            }
        }

        public async Task<bool> DisableAutostartAsync()
        {
            try
            {
                if (!this.elevationService.IsRunningAsAdministrator())
                {
                    LogAutostartDisableRequiresElevation(this.logger);

                    var elevationRequested = await this.elevationService.RequestElevationIfNeeded();
                    if (!elevationRequested)
                    {
                        return false;
                    }

                    LogAutostartDisableDeferredToElevatedInstance(this.logger);
                    return false;
                }

                var scheduledTaskRemoved = await this.elevatedTaskService.RemoveAutostartTaskAsync();
                if (!scheduledTaskRemoved)
                {
                    LogAutostartTaskRemovalFailed(this.logger);
                    return false;
                }

                this.TryRemoveLegacyRegistryAutostart();

                if (!await this.elevatedTaskService.RemoveLaunchTaskAsync())
                {
                    LogLaunchTaskNotRemoved(this.logger);
                }

                LogAutostartDisabled(this.logger);

                this.isAutostartEnabled = false;
                this.autostartPath = null;

                this.AutostartStatusChanged?.Invoke(this, new AutostartStatusChangedEventArgs(false));

                return true;
            }
            catch (Exception ex)
            {
                LogDisableAutostartFailed(this.logger, ex);

                this.AutostartStatusChanged?.Invoke(this, new AutostartStatusChangedEventArgs(
                    false, false, null, ex));

                return false;
            }
        }

        public async Task<bool> CheckAutostartStatusAsync()
        {
            try
            {
                var taskRegistered = await this.elevatedTaskService.IsAutostartTaskRegisteredAsync();
                var legacyRegistryValue = this.TryReadLegacyRegistryAutostart();

                // Only the task starts the app elevated at logon. A leftover HKCU\Run entry starts a normal copy, which never
                // asks for UAC at logon (LaunchHandoff) and so exits when there is no launch task.
                this.isAutostartEnabled = taskRegistered;
                this.autostartPath = taskRegistered
                    ? $"task://{this.elevatedTaskService.AutostartTaskName}"
                    : legacyRegistryValue;

                LogAutostartStatusChecked(this.logger, this.isAutostartEnabled, this.autostartPath);

                return this.isAutostartEnabled;
            }
            catch (Exception ex)
            {
                LogCheckAutostartStatusFailed(this.logger, ex);
                this.isAutostartEnabled = false;
                this.autostartPath = null;
                return false;
            }
        }

        public async Task<bool> UpdateAutostartAsync(bool startMinimized = true)
        {
            return await this.EnableAutostartAsync(startMinimized);
        }

        public string GetAutostartArguments(bool startMinimized = true)
        {
            var args = new System.Collections.Generic.List<string>();

            if (startMinimized)
            {
                args.Add("--start-minimized");
            }

            // Add any other startup arguments as needed
            args.Add("--autostart");

            return string.Join(" ", args);
        }

        internal virtual string? GetExecutablePath()
        {
            try
            {
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                var location = assembly.Location;

                // Handle .NET Core/5+ scenarios where Location might be empty
                if (string.IsNullOrEmpty(location))
                {
                    location = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
                }

                // If we're running from a .dll, try to find the .exe
                if (!string.IsNullOrEmpty(location) && location.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    var exePath = Path.ChangeExtension(location, ".exe");
                    if (File.Exists(exePath))
                    {
                        location = exePath;
                    }
                }

                return location;
            }
            catch (Exception ex)
            {
                LogGetExecutablePathFailed(this.logger, ex);
                return null;
            }
        }

        internal virtual string? TryReadLegacyRegistryAutostart()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(REGISTRYKEYPATH, false);
                return key?.GetValue(APPLICATIONNAME) as string;
            }
            catch (Exception ex)
            {
                LogLegacyRegistryReadFailed(this.logger, ex);
                return null;
            }
        }

        private void TryRemoveLegacyRegistryAutostart()
        {
            // The Store package virtualizes HKCU\Run, so a delete would hide the EXE edition's entry instead of removing it.
            if (StoreDistribution.IsStoreBuild)
            {
                return;
            }

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(REGISTRYKEYPATH, true);
                if (key?.GetValue(APPLICATIONNAME) != null)
                {
                    key.DeleteValue(APPLICATIONNAME, false);
                    LogLegacyRegistryEntryRemoved(this.logger);
                }
            }
            catch (Exception ex)
            {
                LogLegacyRegistryCleanupFailed(this.logger, ex);
            }
        }

        [LoggerMessage(EventId = 4200, Level = LogLevel.Debug, Message = "Autostart status initialization failed")]
        private static partial void LogAutostartInitializationFailed(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4201, Level = LogLevel.Error, Message = "Could not determine executable path for autostart")]
        private static partial void LogAutostartExecutablePathMissing(ILogger logger);

        [LoggerMessage(EventId = 4203, Level = LogLevel.Information, Message = "Autostart enabled: {Command}")]
        private static partial void LogAutostartEnabled(ILogger logger, string command);

        [LoggerMessage(EventId = 4204, Level = LogLevel.Error, Message = "Failed to enable autostart")]
        private static partial void LogEnableAutostartFailed(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4206, Level = LogLevel.Information, Message = "Autostart disabled")]
        private static partial void LogAutostartDisabled(ILogger logger);

        [LoggerMessage(EventId = 4207, Level = LogLevel.Error, Message = "Failed to disable autostart")]
        private static partial void LogDisableAutostartFailed(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4208, Level = LogLevel.Debug, Message = "Autostart status checked: {IsEnabled}, Path: {Path}")]
        private static partial void LogAutostartStatusChecked(ILogger logger, bool isEnabled, string? path);

        [LoggerMessage(EventId = 4209, Level = LogLevel.Error, Message = "Failed to check autostart status")]
        private static partial void LogCheckAutostartStatusFailed(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4210, Level = LogLevel.Error, Message = "Failed to get executable path")]
        private static partial void LogGetExecutablePathFailed(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4218, Level = LogLevel.Information, Message = "Autostart configuration requires elevation; requesting elevated restart")]
        private static partial void LogAutostartRequiresElevation(ILogger logger);

        [LoggerMessage(EventId = 4219, Level = LogLevel.Information, Message = "Autostart enable request delegated to elevated instance")]
        private static partial void LogAutostartDeferredToElevatedInstance(ILogger logger);

        [LoggerMessage(EventId = 4220, Level = LogLevel.Warning, Message = "Failed to register elevated autostart task")]
        private static partial void LogAutostartTaskRegistrationFailed(ILogger logger);

        [LoggerMessage(EventId = 4221, Level = LogLevel.Information, Message = "Autostart disable requires elevation; requesting elevated restart")]
        private static partial void LogAutostartDisableRequiresElevation(ILogger logger);

        [LoggerMessage(EventId = 4222, Level = LogLevel.Information, Message = "Autostart disable request delegated to elevated instance")]
        private static partial void LogAutostartDisableDeferredToElevatedInstance(ILogger logger);

        [LoggerMessage(EventId = 4223, Level = LogLevel.Warning, Message = "Failed to remove elevated autostart task")]
        private static partial void LogAutostartTaskRemovalFailed(ILogger logger);

        [LoggerMessage(EventId = 4224, Level = LogLevel.Debug, Message = "Legacy HKCU Run autostart value removed")]
        private static partial void LogLegacyRegistryEntryRemoved(ILogger logger);

        [LoggerMessage(EventId = 4225, Level = LogLevel.Debug, Message = "Failed to read legacy HKCU Run autostart value")]
        private static partial void LogLegacyRegistryReadFailed(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4226, Level = LogLevel.Debug, Message = "Failed to remove legacy HKCU Run autostart value")]
        private static partial void LogLegacyRegistryCleanupFailed(ILogger logger, Exception ex);

        [LoggerMessage(EventId = 4227, Level = LogLevel.Warning, Message = "Autostart enabled but the elevated launch task could not be registered")]
        private static partial void LogLaunchTaskNotEnsured(ILogger logger);

        [LoggerMessage(EventId = 4228, Level = LogLevel.Warning, Message = "Autostart disabled but the elevated launch task could not be removed")]
        private static partial void LogLaunchTaskNotRemoved(ILogger logger);
    }
}

