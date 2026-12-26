namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Principal;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Cli.Protocol;

    /// <summary>
    /// The tasks of the installed app (see LaunchTask): open without a prompt, and start at sign-in. Both run the SYSTEM
    /// broker, are registered only for an exe in Program Files and belong to one user. Tasks of versions up to 1.11.0 are
    /// deleted, and replaced where possible: they gave administrator rights to any program of the user.
    /// </summary>
    internal sealed partial class LaunchTaskService : IElevatedTaskService
    {
        private readonly ILogger<LaunchTaskService> logger;
        private readonly ITaskStore store;
        private readonly string? executable;
        private readonly string userSid;
        private readonly Func<string?, bool> isProtected;

        public LaunchTaskService(ILogger<LaunchTaskService> logger)
            : this(logger, new WindowsTaskStore(), Environment.ProcessPath, CurrentUserSid(), InstallPath.IsProtectedWithoutLinks)
        {
        }

        internal LaunchTaskService(ILogger<LaunchTaskService> logger, ITaskStore store, string? executable, string userSid, Func<string?, bool> isProtected)
        {
            this.logger = logger;
            this.store = store;
            this.executable = executable;
            this.userSid = userSid;
            this.isProtected = isProtected;
        }

        public string LaunchTaskName => LaunchTask.Name(LaunchTask.LaunchMode, this.userSid);

        public string AutostartTaskName => LaunchTask.Name(LaunchTask.SignInMode, this.userSid);

        public Task<bool> EnsureLaunchTaskAsync() => this.RunAsync("register the launch task", () =>
        {
            this.ReplaceLegacyTasks(includeCurrentUser: false);
            return this.Register(LaunchTask.LaunchMode, this.userSid);
        });

        public Task<bool> EnsureAutostartTaskAsync(string executablePath, string arguments) => this.RunAsync("register the sign-in task", () =>
        {
            this.ReplaceLegacyTasks(includeCurrentUser: false);
            var tray = arguments.Split(' ').Contains("--start-minimized", StringComparer.OrdinalIgnoreCase);
            return string.Equals(executablePath, this.executable, StringComparison.OrdinalIgnoreCase)
                && this.Register(tray ? LaunchTask.SignInTrayMode : LaunchTask.SignInMode, this.userSid);
        });

        public Task<bool> TryRunLaunchTaskAsync() => this.RunAsync("run the launch task", () =>
        {
            // A portable copy asks for UAC itself instead of opening the installed one. Tasks of earlier versions have
            // another name and are never run; one put under this name by a program of the user would not run as SYSTEM.
            if (!this.isProtected(this.executable)
                || this.store.Find(this.LaunchTaskName) is not { } task
                || !LaunchTask.IsExpected(task.Xml, this.executable!, LaunchTask.LaunchMode, this.userSid, IsAccount))
            {
                return false;
            }

            this.store.Run(this.LaunchTaskName);
            return true;
        });

        public Task<bool> RemoveLaunchTaskAsync() => this.RunAsync("remove the launch task", () =>
        {
            this.ReplaceLegacyTasks(includeCurrentUser: false);
            this.store.Delete(this.LaunchTaskName);
            return this.store.Find(this.LaunchTaskName) == null;
        });

        public Task<bool> RemoveAutostartTaskAsync() => this.RunAsync("remove the sign-in task", () =>
        {
            this.ReplaceLegacyTasks(includeCurrentUser: false);
            this.store.Delete(this.AutostartTaskName);
            return this.store.Find(this.AutostartTaskName) == null;
        });

        /// <summary>The exe, only when the sign-in task is intact; anything else must be registered again.</summary>
        public async Task<string?> GetAutostartTaskExecutablePathAsync() =>
            await this.RunAsync("read the sign-in task", () =>
                this.store.Find(this.AutostartTaskName) is { } task
                && TaskSecurity.IsLockedDown(task.Security)
                && new[] { LaunchTask.SignInMode, LaunchTask.SignInTrayMode }.Any(mode =>
                    LaunchTask.IsExpected(task.Xml, this.executable ?? string.Empty, mode, this.userSid, IsAccount)))
                ? this.executable
                : null;

        public Task<bool> IsAutostartTaskRegisteredAsync() =>
            this.RunAsync("read the sign-in task", () => this.store.Find(this.AutostartTaskName) != null);

        /// <summary>
        /// Setup, after an update: the app may not be opened for days, and until then the old tasks would stay. Replaces them
        /// for the users they were made for.
        /// </summary>
        public Task<bool> MigrateAsync() => this.RunAsync("replace the tasks of an earlier version", () => this.ReplaceLegacyTasks(includeCurrentUser: true));

        private static string CurrentUserSid()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!.Value;
        }

        // Windows may write an account back as a name.
        private static string? ToSid(string account)
        {
            try
            {
                return account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
                    ? new SecurityIdentifier(account).Value
                    : ((SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier))).Value;
            }
            catch (SystemException)
            {
                return null;
            }
        }

        private static bool IsAccount(string account, string sid) => ToSid(account) == sid;

        private bool Register(string mode, string sid)
        {
            if (!this.isProtected(this.executable))
            {
                LogNotProtected(this.logger, this.executable ?? "(null)");
                return false;
            }

            var name = LaunchTask.Name(mode, sid);
            var existing = this.store.Find(name);
            if (existing != null)
            {
                // A disabled launch task is useless; a disabled sign-in task is the user's choice in Task Scheduler.
                if (this.IsIntact(existing, mode, sid) && (mode != LaunchTask.LaunchMode || LaunchTask.IsEnabled(existing.Xml)))
                {
                    return true;
                }

                // Deleted and not updated: a task somebody else prepared would keep its owner and permissions.
                this.store.Delete(name);
            }

            StoredTask created;
            try
            {
                created = this.store.Create(name, LaunchTask.BuildXml(this.executable!, mode, sid), TaskSecurity.Build(sid, userMayRun: mode == LaunchTask.LaunchMode));
            }
            catch (Exception ex)
            {
                LogFailed(this.logger, "register " + name, ex);
                return false;
            }

            if (this.IsIntact(created, mode, sid))
            {
                LogRegistered(this.logger, name);
                return true;
            }

            this.store.Delete(name);
            LogNotIntact(this.logger, name);
            return false;
        }

        private bool IsIntact(StoredTask task, string mode, string sid) =>
            LaunchTask.IsExpected(task.Xml, this.executable!, mode, sid, IsAccount) && TaskSecurity.IsLockedDown(task.Security);

        /// <summary>
        /// Deletes the tasks of versions up to 1.11.0. They were shared by the whole PC, so another user's is
        /// registered again in the new form; the current user's follows the Start with Windows setting instead. A portable
        /// copy touches only tasks that point outside Program Files.
        /// </summary>
        private bool ReplaceLegacyTasks(bool includeCurrentUser)
        {
            var done = true;
            foreach (var name in new[] { LaunchTask.LegacyLaunchName, LaunchTask.LegacySignInName })
            {
                try
                {
                    done &= this.ReplaceLegacyTask(name, includeCurrentUser);
                }
                catch (Exception ex)
                {
                    LogFailed(this.logger, "remove " + name, ex);
                    done = false;
                }
            }

            return done;
        }

        private bool ReplaceLegacyTask(string name, bool includeCurrentUser)
        {
            if (this.store.Find(name) is not { } task)
            {
                return true;
            }

            var legacy = LaunchTask.ReadLegacy(task.Xml);
            var installed = this.isProtected(this.executable);
            if (!installed && InstallPath.IsProtected(legacy?.Command))
            {
                return true;
            }

            // Deleted first, so that nothing that goes wrong after this can leave it behind.
            this.store.Delete(name);
            LogLegacyRemoved(this.logger, name);

            // Only an administrator can register a task with highest privileges: without them, anyone could have made this one.
            if (!installed
                || legacy is not { Highest: true } old
                || !string.Equals(old.Command, this.executable, StringComparison.OrdinalIgnoreCase)
                || ToSid(old.Account) is not { } owner
                || (owner == this.userSid && !includeCurrentUser))
            {
                return true;
            }

            var mode = name == LaunchTask.LegacyLaunchName ? LaunchTask.LaunchMode
                : old.Arguments.Contains("--start-minimized", StringComparison.OrdinalIgnoreCase) ? LaunchTask.SignInTrayMode
                : LaunchTask.SignInMode;
            return this.Register(mode, owner);
        }

        private Task<bool> RunAsync(string operation, Func<bool> action) => Task.Run(() =>
        {
            try
            {
                return action();
            }
            catch (Exception ex)
            {
                LogFailed(this.logger, operation, ex);
                return false;
            }
        });

        [LoggerMessage(EventId = 4280, Level = LogLevel.Information, Message = "Registered task '{TaskName}'")]
        private static partial void LogRegistered(ILogger logger, string taskName);

        [LoggerMessage(EventId = 4281, Level = LogLevel.Error, Message = "Task '{TaskName}' was not stored as requested and was removed")]
        private static partial void LogNotIntact(ILogger logger, string taskName);

        [LoggerMessage(EventId = 4282, Level = LogLevel.Information, Message = "No task registered: '{ExecutablePath}' is outside Program Files or behind a link, so a non-admin program could replace it")]
        private static partial void LogNotProtected(ILogger logger, string executablePath);

        [LoggerMessage(EventId = 4283, Level = LogLevel.Information, Message = "Removed task '{TaskName}' of an earlier version")]
        private static partial void LogLegacyRemoved(ILogger logger, string taskName);

        [LoggerMessage(EventId = 4284, Level = LogLevel.Warning, Message = "Could not {Operation}")]
        private static partial void LogFailed(ILogger logger, string operation, Exception ex);
    }
}
