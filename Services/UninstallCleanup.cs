namespace ThreadPilot.Services;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using ThreadPilot.Cli.Protocol;
using ThreadPilot.Helpers;

internal static partial class UninstallCleanup
{
    internal const string Argument = "--prepare-uninstall";
    private const string InstanceMutex = ThreadPilot.Cli.Protocol.AppInstance.MutexName;
    private const string PackageFamily = "LorenzoMassafra.ThreadPilot_2j208vxf88tt6";
    private const string InstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{E8F7A3B2-5C4D-4E6F-8A9B-1C2D3E4F5A6B}_is1";
    private const int TokenElevationTypeClass = 18;
    private const int TokenElevationTypeDefault = 1;
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    internal static EventWaitHandle RegisterShutdown(Action request)
    {
        var security = new EventWaitHandleSecurity();
        using var identity = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var allowed = elevated ? administrators : identity.User!;
        security.SetOwner(allowed);
        security.AddAccessRule(new EventWaitHandleAccessRule(allowed, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new EventWaitHandleAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
        var signal = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, ShutdownEventName(Environment.ProcessId), out _, security);
        ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => request(), null, Timeout.Infinite, executeOnlyOnce: true);
        return signal;
    }

    internal static bool TryChooseOptions(string title, out bool purge, out bool restore)
    {
        var data = new System.Windows.Controls.CheckBox
        {
            Content = new System.Windows.Controls.TextBlock { Text = UiText.Text("Msg_UninstallCleanup_RemoveThreadpilotSettingsProfilesRules", "Remove ThreadPilot settings, profiles, rules, logs and temporary files"), TextWrapping = TextWrapping.Wrap },
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 12),
        };
        var windows = new System.Windows.Controls.CheckBox
        {
            Content = new System.Windows.Controls.TextBlock { Text = UiText.Text("Msg_UninstallCleanup_RestoreWindowsChangesTrackedBy", "Restore Windows changes tracked by ThreadPilot"), TextWrapping = TextWrapping.Wrap },
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 18),
        };
        var panel = new System.Windows.Controls.StackPanel();
        panel.Children.Add(data);
        panel.Children.Add(windows);
        var buttons = new System.Windows.Controls.StackPanel();
        var proceed = ThreadPilot.Helpers.AppMessageBox.CreateButton("Continue", primary: true);
        proceed.IsDefault = true;
        var cancel = ThreadPilot.Helpers.AppMessageBox.CreateButton("Cancel", primary: false);
        cancel.IsCancel = true;
        buttons.Children.Add(proceed);
        buttons.Children.Add(cancel);

        var owner = System.Windows.Application.Current.MainWindow is { IsVisible: true } main ? main : null;
        var window = ThreadPilot.Helpers.AppMessageBox.CreateCard(owner, title, panel, buttons);
        proceed.Click += (_, _) => window.DialogResult = true;

        var confirmed = window.ShowDialog() == true;
        purge = data.IsChecked == true;
        restore = windows.IsChecked == true;
        return confirmed;
    }

    internal static int Run(string[] args, Func<Task>? recoverGameBoost = null, Action? closeServices = null, bool fromStoreWindow = false)
    {
        var silent = args.Contains("--silent");
        var purge = !args.Contains("--keep-data");
        var restore = !args.Contains("--keep-windows-changes");
        if (!silent && !fromStoreWindow && !TryChooseOptions("Uninstall ThreadPilot", out purge, out restore))
        {
            return 2;
        }

        var residuals = new List<string>();
        string? legacyNote = null;
        try
        {
            if (!fromStoreWindow)
            {
                StopMatchingInstance();
            }
        }
        catch (Exception ex)
        {
            Report([ex.Message], silent, fromStoreWindow);
            return 2;
        }

        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("ThreadPilot executable path is unavailable.");
            using var install = Registry.LocalMachine.OpenSubKey(InstallKey);
            var installedPath = install?.GetValue("InstallLocation") is string installDir
                ? Path.Combine(installDir, "ThreadPilot.exe")
                : null;
            var sameUser = WindowsSessionUser.IsCurrent();
            var shared = StoreDistribution.IsStoreBuild
                ? installedPath != null
                : IsStoreInstalled() || (installedPath != null && !SamePath(installedPath, executable));

            RemoveStartup(executable, sameUser, residuals);

            // Policies live only until a restart and are ours by name: removed whatever the choices above.
            if (!shared)
            {
                Attempt("Game Boost network priority policies", residuals, () => new GameQosPolicy().RemoveAll());
            }
            if (!sameUser)
            {
                residuals.Add("User data and Windows recovery were retained because the elevated account differs from the signed-in account, or no interactive account is available.");
            }
            else if (shared)
            {
                residuals.Add("Shared data and Windows settings were retained because another ThreadPilot distribution is installed.");
            }
            else
            {
                var journal = Path.Combine(StoragePaths.AppDataRoot, "game_boost_journal.json");
                if (restore)
                {
                    var failures = new List<string>();
                    if (recoverGameBoost != null && File.Exists(journal))
                    {
                        Attempt("Game Boost recovery", failures, () =>
                        {
                            if (HasReparsePoint(journal))
                            {
                                throw new InvalidOperationException("Linked recovery journal was retained.");
                            }

                            Task.Run(recoverGameBoost).GetAwaiter().GetResult();
                            closeServices?.Invoke();
                            if (File.Exists(journal))
                            {
                                throw new InvalidOperationException("Recovery journal was retained.");
                            }
                        });
                    }

                    Attempt("Devices disabled by ThreadPilot", failures, () => DeviceControlService.EnableAllForUninstall(failures));
                    Attempt("Priorities Windows applies for saved rules", failures, () => WindowsPriorityRuleService.RemoveAll(residuals, failures));
                    Attempt("Windows registry recovery", failures, () => RegistryTweakHistory.Restore(residuals, failures));
                    Attempt("Power plan and SysMain recovery", failures, () => WindowsTweakHistory.Restore(residuals, failures));
                    if (failures.Count != 0)
                    {
                        residuals.AddRange(failures);
                        Report(residuals, silent, fromStoreWindow);
                        return 2;
                    }

                    Attempt("ThreadPilot registry cleanup", residuals, () =>
                    {
                        const string appKey = @"SOFTWARE\ThreadPilot";
                        using var key = Registry.LocalMachine.OpenSubKey(appKey);
                        if (key is { ValueCount: 0, SubKeyCount: 0 })
                        {
                            Registry.LocalMachine.DeleteSubKey(appKey, throwOnMissingSubKey: false);
                        }
                    });
                }

                if (File.Exists(journal))
                {
                    residuals.Add("Game Boost recovery journal retained.");
                }

                var legacyBackup = StoragePaths.DeviceTweakBackupsFilePath;
                if (File.Exists(legacyBackup))
                {
                    residuals.Add("device_tweak_backups.json retained for older driver changes without a recorded last-written value.");
                }

                Attempt("Windows recovery for other accounts", residuals, () =>
                {
                    using var history = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ThreadPilot");
                    foreach (var section in new[] { "TweakHistory", "PowerSettings", "ServiceSettings", "ImportedPlans", "DevicePower" })
                    {
                        using var entries = history?.OpenSubKey(section);
                        if (entries?.GetSubKeyNames().Any(sid => sid != RegistryTweakHistory.CurrentUserSid) == true)
                        {
                            residuals.Add($"{section}: recovery data belonging to another Windows account was retained.");
                        }
                    }
                });

                var hadSettings = File.Exists(StoragePaths.SettingsFilePath);
                if (purge)
                {
                    RemoveData(residuals);
                }

                if (hadSettings)
                {
                    legacyNote = "If you applied tweaks with an older ThreadPilot version, verify Game Mode, pointer precision, SysMain, scheduler, prefetch, power throttling, power plans and IFEO priorities. Older versions could change these without recording a verifiable baseline.";
                }
            }
        }
        catch (Exception ex)
        {
            residuals.Add("Cleanup could not finish: " + ex.Message);
        }

        Report(residuals, silent, fromStoreWindow, legacyNote);
        return residuals.Count == 0 ? 0 : 1;
    }

    private static void StopMatchingInstance()
    {
        foreach (var process in Process.GetProcessesByName("ThreadPilot"))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId || process.HasExited)
                {
                    continue;
                }

                try
                {
                    if (process.MainModule?.FileName is not string path || !SamePath(path, Environment.ProcessPath!))
                    {
                        continue;
                    }

                    if (!EventWaitHandle.TryOpenExisting(ShutdownEventName(process.Id), out var signal))
                    {
                        // Not a running app, or one that is still starting: the mutex check below tells them apart. The
                        // non-elevated copy that asked for this elevated cleanup, and waits for it, is the first kind.
                        continue;
                    }

                    using (signal)
                    {
                        if (!signal.Set())
                        {
                            throw new InvalidOperationException("Could not request a graceful ThreadPilot shutdown.");
                        }
                    }

                    if (!process.WaitForExit(30000))
                    {
                        throw new InvalidOperationException("ThreadPilot did not finish shutting down. Retry when cleanup has completed.");
                    }
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }
            }
        }

        if (Mutex.TryOpenExisting(InstanceMutex, out var running))
        {
            running.Dispose();
            throw new InvalidOperationException("Another ThreadPilot distribution is running. Close it from its tray menu before uninstalling.");
        }
    }

    /// <summary>The launch and sign-in tasks of every user of this PC, and those of earlier versions.</summary>
    internal static string[] ExeTaskNames(IEnumerable<string> registered) =>
        registered.Where(name =>
            name.Equals(LaunchTask.LegacyLaunchName, StringComparison.OrdinalIgnoreCase)
            || name.Equals(LaunchTask.LegacySignInName, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(LaunchTask.LaunchPrefix + "S-1-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(LaunchTask.SignInPrefix + "S-1-", StringComparison.OrdinalIgnoreCase)).ToArray();

    private static void RemoveStartup(string executable, bool sameUser, List<string> residuals)
    {
        Attempt("Scheduled tasks", residuals, () =>
        {
            var schedulerType = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
            dynamic scheduler = Activator.CreateInstance(schedulerType)!;
            scheduler.Connect();
            dynamic folder = scheduler.GetFolder("\\");
            var names = StoreDistribution.IsStoreBuild
                ? ["ThreadPilot_Store_Startup", "ThreadPilot_Store_Launch"]
                : ExeTaskNames(new WindowsTaskStore().Names());

            foreach (var name in names)
            {
                Attempt(name, residuals, () =>
                {
                    dynamic task;
                    try
                    {
                        task = folder.GetTask(name);
                    }
                    catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002))
                    {
                        return;
                    }

                    var definition = System.Xml.Linq.XDocument.Parse((string)task.Xml);
                    var actions = definition.Descendants().Where(e => e.Name.LocalName == "Exec").ToArray();
                    if (actions.Length != 1)
                    {
                        residuals.Add($"{name}: unrecognized action retained.");
                        return;
                    }

                    var action = actions[0];
                    var command = action.Elements().FirstOrDefault(e => e.Name.LocalName == "Command")?.Value;
                    var arguments = action.Elements().FirstOrDefault(e => e.Name.LocalName == "Arguments")?.Value;
                    var packageLaunch = StoreDistribution.IsStoreBuild
                        && SamePath(Environment.ExpandEnvironmentVariables(command ?? string.Empty),
                            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                        && string.Equals(arguments, $"shell:AppsFolder\\{PackageFamily}!App", StringComparison.OrdinalIgnoreCase);
                    var windowsApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps") + Path.DirectorySeparatorChar;
                    var legacyStorePath = command != null && command.StartsWith(windowsApps, StringComparison.OrdinalIgnoreCase)
                        ? command[windowsApps.Length..].Split(Path.DirectorySeparatorChar)
                        : [];
                    var legacyStoreLaunch = StoreDistribution.IsStoreBuild && legacyStorePath.Length == 3
                        && StoreTaskPackage().IsMatch(legacyStorePath[0])
                        && string.Equals(legacyStorePath[1], "App", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(legacyStorePath[2], "ThreadPilot.exe", StringComparison.OrdinalIgnoreCase);
                    if (packageLaunch || legacyStoreLaunch || SamePath(command, executable))
                    {
                        folder.DeleteTask(name, 0);
                    }
                    else
                    {
                        residuals.Add($"{name}: task points to another copy or an unrecognized command.");
                    }
                });
            }
        });

        if (sameUser && !StoreDistribution.IsStoreBuild)
        {
            Attempt("Legacy startup entry", residuals, () =>
            {
                using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
                if (run?.GetValue("ThreadPilot") is string command
                    && (SamePath(command, executable)
                        || command.StartsWith($"\"{executable}\" ", StringComparison.OrdinalIgnoreCase)
                        || command.StartsWith(executable + " ", StringComparison.OrdinalIgnoreCase)))
                {
                    run.DeleteValue("ThreadPilot", throwOnMissingValue: false);
                }
            });
        }
    }

    private static void RemoveData(List<string> residuals)
    {
        var roaming = StoragePaths.AppDataRoot;
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ThreadPilot");
        var temp = Path.GetTempPath();
        Attempt("User data", residuals, () =>
        {
            using var identity = WindowsIdentity.GetCurrent();
            // Use the interactive user's shell token. A linked UAC token can be limited to identification.
            _ = GetWindowThreadProcessId(GetShellWindow(), out var shellPid);
            if (shellPid == 0)
            {
                throw new InvalidOperationException("No interactive shell token is available.");
            }

            using var shell = Process.GetProcessById((int)shellPid);
            const uint tokenDuplicateAndQuery = 0x0002 | 0x0008;
            if (!OpenProcessToken(shell.SafeHandle, tokenDuplicateAndQuery, out var token))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            using (token)
            {
                if (!GetTokenInformation(token, TokenElevationTypeClass, out var elevationType, sizeof(int), out _))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                using var shellIdentity = new WindowsIdentity(token.DangerousGetHandle());
                if (shellIdentity.User != identity.User
                    || !IsSafeShellToken(new WindowsPrincipal(shellIdentity).IsInRole(WindowsBuiltInRole.Administrator), elevationType))
                {
                    throw new InvalidOperationException("The shell does not have a limited token for this user.");
                }

                WindowsIdentity.RunImpersonated(token, () => RemoveUserData(roaming, local, temp, residuals));
            }
        });
        Attempt("Update and task temporary folders", residuals, () =>
        {
            var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            foreach (var directory in new DirectoryInfo(AdminOnlyDirectory.DefaultRoot).EnumerateDirectories("ThreadPilot-*"))
            {
                if (!TempFolderName().IsMatch(directory.Name))
                {
                    continue;
                }

                Attempt(directory.FullName, residuals, () =>
                {
                    if (HasReparsePoint(directory.FullName)
                        || !administrators.Equals(directory.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))
                        || directory.EnumerateFileSystemInfos().Any(item =>
                            (item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0))
                    {
                        residuals.Add($"{directory.FullName}: ownership or contents could not be verified.");
                        return;
                    }

                    directory.Delete(recursive: true);
                });
            }
        });

    }

    // With UAC off (or the built-in Administrator) the token has no limited half: every process of the user is already
    // elevated, so there is no lower privilege to protect from. An elevated shell with UAC on stays refused.
    internal static bool IsSafeShellToken(bool administrator, int elevationType) =>
        !administrator || elevationType == TokenElevationTypeDefault;

    internal static void RemoveUserData(string root, string local, string temp, List<string> residuals)
    {
        string[] rootFiles = ["settings.json", "core_masks.json", "persistent_rules.json", "ui-state.json", "ui-state.json.tmp", "interrupt_baseline.json", "interrupt_tweaks.json", "toast-icon.png"];
        RemoveFrom(root, name => MatchesDataArtifact(name, candidate => rootFiles.Contains(candidate, StringComparer.OrdinalIgnoreCase)));
        RemoveFrom(Path.Combine(root, "Configuration"), name => MatchesDataArtifact(name, candidate => candidate.Equals("ProcessPowerPlanAssociations.json", StringComparison.OrdinalIgnoreCase)));
        RemoveFrom(Path.Combine(root, "Profiles"), name => MatchesDataArtifact(name, candidate => candidate.EndsWith(".json", StringComparison.OrdinalIgnoreCase)),
            verifyFile: path =>
            {
                using var stream = File.OpenRead(path);
                return IsProcessProfile(stream);
            });
        // Existing .pow files have no ownership record that distinguishes app copies from user exports.
        RemoveFrom(Path.Combine(root, "Powerplans"), _ => false);
        RemoveFrom(Path.Combine(local, "Logs"), name => AppLogName().IsMatch(name));
        RemoveFrom(local, name => name.Equals(Path.GetFileName(ThreadPilot.Cli.Protocol.CliStartMarker.FilePath), StringComparison.OrdinalIgnoreCase));
        RemoveFrom(temp, name => name.Equals("ThreadPilot_Debug.log", StringComparison.OrdinalIgnoreCase), removeDirectory: false);

        foreach (var path in new[] { root, local })
        {
            Attempt(path, residuals, () =>
            {
                if (!DirectoryExistsForCleanup(path))
                {
                    return;
                }

                if (HasReparsePoint(path) || Directory.EnumerateFileSystemEntries(path).Any())
                {
                    residuals.Add($"{path}: remaining files were retained.");
                    return;
                }

                Directory.Delete(path);
            });
        }

        void RemoveFrom(string path, Func<string, bool> isOwnedFile, bool removeDirectory = true, Func<string, bool>? verifyFile = null)
        {
            Attempt(path, residuals, () =>
            {
                if (!DirectoryExistsForCleanup(path))
                {
                    return;
                }

                if (HasReparsePoint(path))
                {
                    residuals.Add($"{path}: linked folder retained.");
                    return;
                }

                foreach (var file in new DirectoryInfo(path).EnumerateFiles().Where(file => isOwnedFile(file.Name)))
                {
                    if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        residuals.Add($"{file.FullName}: linked file retained.");
                        continue;
                    }

                    Attempt(file.FullName, residuals, () =>
                    {
                        if (verifyFile == null || verifyFile(file.FullName))
                        {
                            file.Delete();
                        }
                        else
                        {
                            residuals.Add($"{file.FullName}: ownership could not be verified.");
                        }
                    });
                }

                if (removeDirectory && !Directory.EnumerateFileSystemEntries(path).Any())
                {
                    Directory.Delete(path);
                }
            });
        }
    }

    internal static bool IsProcessProfile(Stream stream)
    {
        try
        {
            using var reader = new StreamReader(stream, leaveOpen: true);
            using var profile = JsonDocument.Parse(reader.ReadToEnd());
            var root = profile.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("ProcessName", out var name) && name.ValueKind == JsonValueKind.String
                && root.TryGetProperty("Priority", out var priority) && priority.ValueKind == JsonValueKind.Number
                && root.TryGetProperty("ProcessorAffinity", out var affinity) && affinity.ValueKind == JsonValueKind.Number;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool MatchesDataArtifact(string name, Func<string, bool> matchesDataFile)
    {
        if (matchesDataFile(name))
        {
            return true;
        }

        if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
        {
            return matchesDataFile(name[..^4]);
        }

        var copy = UnreadableCopyName().Match(name);
        if (copy.Success)
        {
            return matchesDataFile(copy.Groups[1].Value);
        }

        var temp = AtomicDataName().Match(name);
        return temp.Success && matchesDataFile(temp.Groups[1].Value);
    }

    private static bool DirectoryExistsForCleanup(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.Directory) != 0;
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            return false;
        }
    }

    private static bool IsStoreInstalled()
    {
        uint count = 0;
        uint size = 0;
        var status = GetPackagesByPackageFamily(PackageFamily, ref count, IntPtr.Zero, ref size, IntPtr.Zero);
        return status switch
        {
            0 => count > 0,
            122 => true,
            _ => throw new Win32Exception(status, "Could not determine whether ThreadPilot from Microsoft Store is installed."),
        };
    }

    internal static bool HasReparsePoint(string path)
    {
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool SamePath(string? left, string right) =>
        string.Equals(left?.Trim().Trim('"'), right, StringComparison.OrdinalIgnoreCase);

    private static string ShutdownEventName(int pid) => $@"Global\ThreadPilot_Uninstall_{pid}";

    private static void Attempt(string operation, List<string> residuals, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            residuals.Add($"{operation}: {ex.Message}");
        }
    }

    private static void Report(IReadOnlyList<string> residuals, bool silent, bool fromStoreWindow, string? legacyNote = null)
    {
        var summary = residuals.Count == 0
            ? "ThreadPilot cleanup completed."
            : "Items requiring attention:" + Environment.NewLine + string.Join(Environment.NewLine, residuals);
        if (legacyNote != null)
        {
            summary += Environment.NewLine + Environment.NewLine + legacyNote;
        }

        if (fromStoreWindow)
        {
            summary += Environment.NewLine + Environment.NewLine + "To remove the package, open Windows Settings → Apps → Installed apps → ThreadPilot.";
        }

        if (!silent)
        {
            ThreadPilot.Helpers.AppMessageBox.Show(summary, UiText.Text("Msg_UninstallCleanup_ThreadpilotCleanup", "ThreadPilot cleanup"), MessageBoxButton.OK,
                residuals.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        if (silent && residuals.Count != 0)
        {
            // Create a new admin-owned directory before writing from the elevated cleanup process.
            try
            {
                var directory = AdminOnlyDirectory.Create(Path.Combine(AdminOnlyDirectory.DefaultRoot, $"ThreadPilot-uninstall-{Guid.NewGuid():N}"));
                File.WriteAllText(Path.Combine(directory, "cleanup.log"), summary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Could not write ThreadPilot uninstall report: {0}", ex.Message);
            }
        }
    }

    [GeneratedRegex(@"^[.](.+)[.][0-9a-f]{32}[.]tmp$", RegexOptions.IgnoreCase)]
    private static partial Regex AtomicDataName();

    [GeneratedRegex(@"^(.+)[.](?:corrupt-[0-9]{14}|unreadable[.][0-9]{17}[.][0-9a-f]{32})$", RegexOptions.IgnoreCase)]
    private static partial Regex UnreadableCopyName();

    [GeneratedRegex(@"^LorenzoMassafra[.]ThreadPilot_[0-9.]+_x64__2j208vxf88tt6$", RegexOptions.IgnoreCase)]
    private static partial Regex StoreTaskPackage();

    [GeneratedRegex(@"^ThreadPilot(?:_\d{8}_\d{6})?\.log$", RegexOptions.IgnoreCase)]
    private static partial Regex AppLogName();

    [GeneratedRegex(@"^ThreadPilot-(?:task-|uninstall-|update-[0-9A-Za-z.+-]+-)[0-9a-f]{32}$", RegexOptions.IgnoreCase)]
    private static partial Regex TempFolderName();

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, out int info, int length, out int returned);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr fullNames, ref uint bufferLength, IntPtr buffer);


}
