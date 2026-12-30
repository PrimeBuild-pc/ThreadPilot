#if DEBUG
using ThreadPilot.Tests;
#endif
using ThreadPilot.Services;
using ThreadPilot.ViewModels;

namespace ThreadPilot
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Windows;
    using System.Windows.Threading;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    public partial class App : System.Windows.Application
    {
        // Marks the copy started with a UAC prompt: if it is still not elevated it must not ask again.
        private const string RegisterLaunchTaskArgument = "--register-launch-task";
        private const string LaunchedViaTaskArgument = "--launched-via-task";

        private Mutex? singleInstanceMutex;
        private EventWaitHandle? uninstallShutdownSignal;
        private EventWaitHandle? showWindowSignal;
        private RegisteredWaitHandle? showWindowWait;
        private string[]? storeCleanupArguments;
        private bool serviceProviderDisposed;
        private int uiExceptionDialogOpen;
        private DateTime lastUiExceptionDialogUtc = DateTime.MinValue;

        public IServiceProvider ServiceProvider { get; private set; }

        public App()
        {
            ServiceCollection services = new ServiceCollection();

            // Use the new centralized service configuration
            services.ConfigureApplicationServices();

            this.ServiceProvider = services.BuildServiceProvider();
            this.ServiceProvider.GetRequiredService<FileLoggerProvider>()
                .Attach(this.ServiceProvider.GetRequiredService<IEnhancedLoggingService>());

            // Validate service configuration
            // (not in the non-elevated copy: it only hands over to an elevated one and should do so quickly)
            var arguments = Environment.GetCommandLineArgs();
            if (!arguments.Contains(UninstallCleanup.Argument)
                && (Environment.IsPrivilegedProcess || arguments.Any(arg => arg.ToLowerInvariant() is "--smoke-test" or "--test")))
            {
                ServiceConfiguration.ValidateServiceConfiguration(this.ServiceProvider);
            }
        }



        internal void ScheduleStoreCleanup(bool purge, bool restore)
        {
            var args = new List<string> { UninstallCleanup.Argument };
            if (!purge)
            {
                args.Add("--keep-data");
            }

            if (!restore)
            {
                args.Add("--keep-windows-changes");
            }

            this.storeCleanupArguments = args.ToArray();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            if (e.Args.Contains(UninstallCleanup.Argument))
            {
                this.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                if (!Environment.IsPrivilegedProcess)
                {
                    // Started from a normal prompt (portable uninstall.bat). The caller reads the exit code, so wait for it;
                    // 2 means the cleanup did not run.
                    this.Shutdown(e.Args.Contains(RegisterLaunchTaskArgument)
                        ? 2
                        : ElevationService.RunElevatedAndWait(e.Args.Append(RegisterLaunchTaskArgument)) ?? 2);
                    return;
                }

                var result = UninstallCleanup.Run(
                    e.Args,
                    () => this.ServiceProvider.GetRequiredService<IGameSessionService>().RecoverForUninstallAsync(),
                    this.DisposeServiceProvider);
                this.Shutdown(result);
                return;
            }

            // Parse command line arguments early so special startup modes can short-circuit normal flow.
            var startupMode = StartupMode.Parse(e.Args);
            if (startupMode.LaunchedViaTask && ThreadPilot.Cli.Protocol.CliStartMarker.IsFresh())
            {
                startupMode = startupMode with { StartMinimized = true };
            }

            bool effectiveStartMinimized = false;
            ApplicationSettingsModel? loadedSettings = null;

            effectiveStartMinimized = startupMode.StartMinimized;

            if (startupMode.IsSmokeTest)
            {
                var smokeLogger = this.ServiceProvider.GetRequiredService<ILogger<App>>();
                var smokeTestResult = this.RunSmokeTestWithTimeout(smokeLogger, TimeSpan.FromSeconds(10));
                Environment.ExitCode = smokeTestResult;
                this.Shutdown(smokeTestResult);
                Environment.Exit(smokeTestResult);
                return;
            }

            // Set up global exception handlers first
            AppDomain.CurrentDomain.UnhandledException += this.OnUnhandledException;
            this.DispatcherUnhandledException += this.OnDispatcherUnhandledException;
            TaskScheduler.UnobservedTaskException += this.OnUnobservedTaskException;

            // Check elevation status first
            var elevationService = this.ServiceProvider.GetRequiredService<IElevationService>();
            var elevatedTaskService = this.ServiceProvider.GetRequiredService<IElevatedTaskService>();
            var logger = this.ServiceProvider.GetRequiredService<ILogger<App>>();
            var isRunningAsAdministrator = elevationService.IsRunningAsAdministrator();

            if (isRunningAsAdministrator)
            {
                logger.LogInformation("Application is running with administrator privileges");
            }
            else
            {
                if (startupMode.LaunchedViaTask)
                {
                    // Whoever ran the task (the shortcut's copy, tp) sees no elevated instance and asks for UAC itself.
                    logger.LogError("Application was launched via managed task marker but is still not elevated.");
                    this.Shutdown(1);
                    return;
                }
#if DEBUG
                else if (!startupMode.IsTestMode)
#else
                else
#endif
                {
                    if (!startupMode.RegisterLaunchTask)
                    {
                        var handoff = new LaunchHandoff
                        {
                            RunTask = () => Task.Run(elevatedTaskService.TryRunLaunchTaskAsync).GetAwaiter().GetResult(),
                            StartWithUac = () => elevationService.StartElevatedCopy(RegisterLaunchTaskArgument),
                        }.Run(startupMode.StartMinimized, startupMode.IsAutostart);
                        logger.LogInformation("Non-elevated launch handed over: {Result}", handoff);

                        if (handoff == LaunchHandoffResult.RunningInstanceUnreachable)
                        {
                            ShowAlreadyRunningMessage();
                        }

                        if (handoff != LaunchHandoffResult.Failed)
                        {
                            this.Shutdown(handoff == LaunchHandoffResult.Declined ? 1 : 0);
                            return;
                        }
                    }
                }

#if DEBUG
                if (!startupMode.IsTestMode)
#else
                if (true)
#endif
                {
                    logger.LogError("ThreadPilot requires administrator privileges and cannot continue without elevation.");
                    this.ShowElevationRequiredMessage();
                    this.Shutdown(1);
                    return;
                }
            }

            // Enforce single-instance after elevation bootstrap logic to avoid mutex races during handoff.
            bool createdNew;
            try
            {
                this.singleInstanceMutex = new Mutex(initiallyOwned: true, name: ThreadPilot.Cli.Protocol.AppInstance.MutexName, createdNew: out createdNew);
            }
            catch (UnauthorizedAccessException)
            {
                // Created by another user's session with an ACL we cannot open: an instance is already running there.
                createdNew = false;
            }

            if (!createdNew)
            {
                // Opened again as administrator, or two starts at once. A tray start has nothing to show.
                if (!startupMode.StartMinimized && !startupMode.IsAutostart && !ShowWindowSignal.TrySend())
                {
                    ShowAlreadyRunningMessage();
                }

                this.Shutdown();
                return;
            }

            try
            {
                this.showWindowSignal = ShowWindowSignal.Create();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or WaitHandleCannotBeOpenedException)
            {
                logger.LogWarning(ex, "Could not register the show-window signal: a second launch will only say that ThreadPilot is running");
            }

            base.OnStartup(e);

            // Check for test mode
#if DEBUG
            if (startupMode.IsTestMode)
            {
                // Run in console test mode
                AllocConsole();
                _ = Task.Run(async () =>
                {
                    await TestRunner.RunTests();
                    this.Dispatcher.Invoke(() => this.Shutdown());
                });
                return;
            }
#endif

            try
            {
                var settingsService = this.ServiceProvider.GetRequiredService<IApplicationSettingsService>();
                var themeService = this.ServiceProvider.GetRequiredService<IThemeService>();
                var localizationService = this.ServiceProvider.GetRequiredService<ILocalizationService>();

                Task.Run(async () => await settingsService.LoadSettingsAsync()).GetAwaiter().GetResult();
                var settings = settingsService.Settings;
                loadedSettings = settings;
                localizationService.ApplyLanguage(settings.Language);
                var useDarkTheme = settings.HasUserThemePreference
                    ? settings.UseDarkTheme
                    : themeService.GetSystemUsesDarkTheme();

                if (!settings.HasUserThemePreference && settings.UseDarkTheme != useDarkTheme)
                {
                    Task.Run(() => settingsService.EditSettingsAsync(draft =>
                    {
                        if (!draft.HasUserThemePreference)
                        {
                            draft.UseDarkTheme = useDarkTheme;
                        }
                    })).GetAwaiter().GetResult();
                }

                themeService.ApplyTheme(useDarkTheme);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to preload theme settings during startup");
            }

            if (isRunningAsAdministrator)
            {
                // Off the UI thread. Both scheduled tasks (logon and UAC-free launch) exist only while the user
                // has autostart on: EnsureAutostartAsync registers them again when they are missing, altered or of an
                // earlier version; otherwise they are removed. The Store build's sign-in task follows the setting only.
                var autostartService = this.ServiceProvider.GetRequiredService<IAutostartService>();
                var wantsAutostart = loadedSettings?.AutostartWithWindows == true;
                var autostartMinimized = loadedSettings?.StartMinimized ?? true;
                TaskSafety.FireAndForget(
                    Task.Run(async () =>
                    {
                        if (wantsAutostart)
                        {
                            await autostartService.EnsureAutostartAsync(autostartMinimized);
                        }
                        else
                        {
                            await elevatedTaskService.RemoveLaunchTaskAsync();
                            if (loadedSettings != null && !StoreDistribution.IsStoreBuild)
                            {
                                await elevatedTaskService.RemoveAutostartTaskAsync();
                            }
                        }

                        new UpdateTempDirectoryProvider().CleanupStale(TimeSpan.FromDays(1));
                    }),
                    ex => logger.LogWarning(ex, "Failed to ensure elevated tasks during startup"));
            }

            var mainWindow = this.ServiceProvider.GetRequiredService<MainWindow>();
            this.MainWindow = mainWindow;
            try
            {
                this.uninstallShutdownSignal = UninstallCleanup.RegisterShutdown(() =>
                {
                    this.Dispatcher.BeginInvoke(new Action(() =>
                        TaskSafety.FireAndForget(mainWindow.ShutdownForUninstallAsync(), _ => { })));
                });
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException)
            {
                logger.LogWarning(ex, "Could not register graceful close for uninstall");
            }


            // Handle startup behavior with comprehensive error handling
            try
            {
                logger.LogInformation("Attempting to show main window...");

                // Ensure the window is properly initialized
                if (mainWindow == null)
                {
                    throw new InvalidOperationException("MainWindow could not be created");
                }

                var startupWindowBehavior = StartupWindowBehavior.Resolve(startupMode.IsAutostart, effectiveStartMinimized, UiStateStore.Current.WindowMaximized);
                var showStartupSuggestion = loadedSettings != null
                    && StartupMinimizedSuggestionPolicy.ShouldShow(loadedSettings, startupWindowBehavior);
                mainWindow.ConfigureStartupMode(
                    isSilentStartupMode: !startupWindowBehavior.ShouldShowWindow,
                    showStartupMinimizedSuggestionOnReady: showStartupSuggestion);

                mainWindow.ShowInTaskbar = startupWindowBehavior.ShowInTaskbar;
                mainWindow.Visibility = startupWindowBehavior.Visibility;
                mainWindow.WindowState = startupWindowBehavior.WindowState;

                if (startupWindowBehavior.ShouldShowWindow)
                {
                    mainWindow.Show();

                    if (startupWindowBehavior.HideAfterShow)
                    {
                        mainWindow.Hide();
                    }
                    else if (startupWindowBehavior.ActivateAfterShow)
                    {
                        mainWindow.EnsureDashboardVisibleOnScreen();
                        mainWindow.Activate();
                    }
                }

                if (this.showWindowSignal != null)
                {
                    this.showWindowWait = ShowWindowSignal.Listen(
                        this.showWindowSignal,
                        () => this.Dispatcher.BeginInvoke(new Action(mainWindow.ShowForSecondLaunch)));
                }

                logger.LogInformation("Startup window behavior applied successfully");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Critical error during application startup");

                // Show error message and exit gracefully
                var errorMessage = UiText.Text("Msg_App_ThreadpilotFailedToStart", "ThreadPilot failed to start:") + $"\n\n{ex.Message}\n\nStack Trace:\n{ex.StackTrace}";
                ThreadPilot.Helpers.AppMessageBox.Show(errorMessage, UiText.Text("Msg_App_ThreadpilotStartupError", "ThreadPilot Startup Error"),
                    MessageBoxButton.OK, MessageBoxImage.Error);

                // Exit the application
                this.Shutdown(1);
                return;
            }
        }

        private int RunSmokeTestWithTimeout(ILogger logger, TimeSpan timeout)
        {
            var smokeTestTask = Task.Run(() => this.RunSmokeTest(logger));
            if (smokeTestTask.Wait(timeout))
            {
                return smokeTestTask.GetAwaiter().GetResult();
            }

            logger.LogError("ThreadPilot smoke test timed out after {TimeoutSeconds} seconds", timeout.TotalSeconds);
            return 2;
        }

        private int RunSmokeTest(ILogger logger)
        {
            try
            {
                logger.LogInformation("Starting ThreadPilot smoke test");

                _ = this.ServiceProvider.GetRequiredService<ILoggerFactory>();
                _ = this.ServiceProvider.GetRequiredService<IApplicationSettingsService>();
                _ = this.ServiceProvider.GetRequiredService<IThemeService>();
                _ = this.ServiceProvider.GetRequiredService<ILocalizationService>();

                if (!System.IO.Directory.Exists(AppContext.BaseDirectory))
                {
                    throw new InvalidOperationException("Application base directory was not found.");
                }

                logger.LogInformation("ThreadPilot smoke test completed successfully");
                return 0;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "ThreadPilot smoke test failed");
                return 1;
            }
        }

        private readonly struct StartupMode
        {
            public bool StartMinimized { get; init; }

            public bool IsAutostart { get; init; }

            public bool IsSmokeTest { get; init; }

            public bool RegisterLaunchTask { get; init; }

            public bool LaunchedViaTask { get; init; }

            public bool IsTestMode { get; init; }

            public static StartupMode Parse(IEnumerable<string> args)
            {
                var mode = default(StartupMode);
                foreach (var arg in args)
                {
                    switch (arg.ToLowerInvariant())
                    {
                        case "--test":
                            mode = mode with { IsTestMode = true };
                            break;
                        case "--smoke-test":
                            mode = mode with { IsSmokeTest = true };
                            break;
                        case "--start-minimized":
                            mode = mode with { StartMinimized = true };
                            break;
                        case "--autostart":
                            mode = mode with { IsAutostart = true };
                            break;
                        case "--startup":
                            mode = mode with { IsAutostart = true, StartMinimized = true };
                            break;
                        case RegisterLaunchTaskArgument:
                            mode = mode with { RegisterLaunchTask = true };
                            break;
                        case LaunchedViaTaskArgument:
                            mode = mode with { LaunchedViaTask = true };
                            break;
                    }
                }

                return mode;
            }
        }

        // Arrow keys select the row they move to, but nothing selected the row Tab lands on: Space does.
        private void TabStopCell_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Space
                && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None
                && System.Windows.Controls.DataGridRow.GetRowContainingElement((FrameworkElement)sender) is { } row)
            {
                row.IsSelected = true;
                e.Handled = true;
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            AppDomain.CurrentDomain.UnhandledException -= this.OnUnhandledException;
            this.DispatcherUnhandledException -= this.OnDispatcherUnhandledException;
            TaskScheduler.UnobservedTaskException -= this.OnUnobservedTaskException;

            this.showWindowWait?.Unregister(null);
            this.showWindowSignal?.Dispose();
            this.uninstallShutdownSignal?.Dispose();
            this.DisposeServiceProvider();
            if (this.storeCleanupArguments != null)
            {
                UninstallCleanup.Run(this.storeCleanupArguments, fromStoreWindow: true);
            }

            if (this.singleInstanceMutex != null)
            {
                try
                {
                    this.singleInstanceMutex.ReleaseMutex();
                }
                catch
                {
                    // Ignore; we just want to clean up quietly
                }
                this.singleInstanceMutex.Dispose();
                this.singleInstanceMutex = null;
            }

            base.OnExit(e);
        }

        private void DisposeServiceProvider()
        {
            if (this.serviceProviderDisposed || this.ServiceProvider is not IDisposable disposableProvider)
            {
                return;
            }

            var logger = this.ServiceProvider.GetService<ILogger<App>>();
            this.serviceProviderDisposed = true;
            try
            {
                disposableProvider.Dispose();
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to dispose the application service provider during shutdown");
            }
        }

#if DEBUG
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool AllocConsole();
#endif

        private static void ShowAlreadyRunningMessage() =>
            ThreadPilot.Helpers.AppMessageBox.Show(
                UiText.Text("Msg_App_ThreadpilotIsAlreadyRunning", "ThreadPilot is already running."),
                UiText.Text("Msg_App_InstanceAlreadyOpen", "Instance already open"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);

        private void ShowElevationRequiredMessage()
        {
            // Don't show the message during autostart to avoid interrupting the user
            var args = Environment.GetCommandLineArgs();
            if (args.Any(arg => arg.Equals("--autostart", StringComparison.OrdinalIgnoreCase) ||
                               arg.Equals("--startup", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            ThreadPilot.Helpers.AppMessageBox.Show(
                UiText.Text("Msg_App_ThreadpilotRequiresAdministratorPrivilegesTo", "ThreadPilot requires administrator privileges to start.") + "\n\n" +
                UiText.Text("Msg_App_PleaseRelaunchTheApplicationAnd", "Please relaunch the application and approve the UAC prompt.") + "\n\n" +
                UiText.Text("Msg_App_ThisInstanceWillNowClose", "This instance will now close."),
                UiText.Text("Msg_Elevation_AdministratorPrivilegesRequired", "Administrator Privileges Required"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var exception = e.ExceptionObject as Exception ?? new InvalidOperationException("Unhandled non-Exception object was raised.");
            this.ReportUnhandledException(exception, "AppDomain.CurrentDomain.UnhandledException", LogLevel.Critical);

            var errorMessage = UiText.Text("Msg_App_ACriticalErrorOccurred", "A critical error occurred:") + $"\n\n{exception?.Message}\n\n" + UiText.Text("Msg_App_TheApplicationWillNowExit", "The application will now exit.");
            ThreadPilot.Helpers.AppMessageBox.Show(errorMessage, UiText.Text("Msg_App_CriticalError", "Critical Error"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            this.ReportUnhandledException(e.Exception, "Application.DispatcherUnhandledException", LogLevel.Error);

            if (Interlocked.CompareExchange(ref this.uiExceptionDialogOpen, 1, 0) != 0)
            {
                e.Handled = true;
                return;
            }

            if (DateTime.UtcNow - this.lastUiExceptionDialogUtc < TimeSpan.FromSeconds(2))
            {
                e.Handled = true;
                Interlocked.Exchange(ref this.uiExceptionDialogOpen, 0);
                return;
            }

            this.lastUiExceptionDialogUtc = DateTime.UtcNow;

            var errorMessage = UiText.Text("Msg_App_AnErrorOccurredInTheInterface", "An error occurred in the user interface:") + $"\n\n{e.Exception.Message}\n\n" + UiText.Text("Msg_Masks_DoYouWantToContinue", "Do you want to continue?");
            var result = ThreadPilot.Helpers.AppMessageBox.Show(errorMessage, UiText.Text("Msg_App_InterfaceError", "UI Error"),
                MessageBoxButton.YesNo, MessageBoxImage.Error);

            if (result == MessageBoxResult.Yes)
            {
                e.Handled = true; // Continue running
            }
            else
            {
                e.Handled = false; // Let the application crash
            }

            Interlocked.Exchange(ref this.uiExceptionDialogOpen, 0);
        }

        private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            var exception = e.Exception.Flatten();
            this.ReportUnhandledException(exception, "TaskScheduler.UnobservedTaskException", LogLevel.Error);
            e.SetObserved();
        }

        private void ReportUnhandledException(Exception exception, string source, LogLevel level)
        {
            var logger = this.ServiceProvider?.GetService<ILogger<App>>();
            if (level == LogLevel.Critical)
            {
                logger?.LogCritical(exception, "Unhandled exception in {Source}", source);
            }
            else
            {
                logger?.LogError(exception, "Unhandled exception in {Source}", source);
            }

            var enhancedLogger = this.ServiceProvider?.GetService<IEnhancedLoggingService>();
            if (enhancedLogger == null)
            {
                return;
            }

            var context = new Dictionary<string, object>
            {
                ["Source"] = source,
                [LogProperties.ErrorCode] = "Unhandled",
                [LogProperties.CorrelationId] = enhancedLogger.GetCurrentCorrelationId() ?? "N/A",
                ["IsTerminatingLevel"] = level == LogLevel.Critical,
            };

            TaskSafety.FireAndForget(
                enhancedLogger.LogErrorAsync(exception, source, context),
                logFailure => logger?.LogWarning(logFailure, "Failed to persist unhandled exception report"));
        }
    }
}
