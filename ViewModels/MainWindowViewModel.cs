namespace ThreadPilot
{
    using System;
    using System.Reflection;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;
    using ThreadPilot.Helpers;

    public partial class MainWindowViewModel : BaseViewModel
    {
        private readonly IProcessMonitorManagerService? processMonitorManagerService;
        private readonly INotificationService? notificationService;
        private readonly IElevationService? elevationService;
        private readonly ISecurityService? securityService;
        private readonly ICpuTopologyProvider? cpuTopologyProvider;
        private readonly ICpuTopologyService? cpuTopologyService;
        private CpuTopologySnapshot? cpuSnapshot;

        [ObservableProperty]
        private bool isProcessMonitoringActive = false;

        [ObservableProperty]
        private string processMonitoringStatusText = UiText.Text("Msg_MainWindow_AutomationMonitoringInactive", "Automation Monitoring: Inactive");

        [ObservableProperty]
        private bool isRunningAsAdministrator = false;

        [ObservableProperty]
        private string elevationStatusText = UiText.Text("Msg_MainWindow_CheckingElevationStatus", "Checking elevation status...");

        [ObservableProperty]
        private bool showElevationPrompt = false;

        [ObservableProperty]
        private string initializationStage = "Starting ThreadPilot...";

        [ObservableProperty]
        private string initializationDetails = UiText.Text("Msg_MainWindow_PreparingStartupSequence", "Preparing startup sequence.");

        [ObservableProperty]
        private bool isDarkTheme = false;

        [ObservableProperty]
        private string applicationVersion = "v0.0.0";

        public string CpuSummary => this.cpuSnapshot == null ? string.Empty : CpuSummaryText(this.cpuSnapshot);

        public bool HasCpuSummary => this.CpuSummary.Length > 0;

        public string CpuToolTip
        {
            get
            {
                var model = this.cpuTopologyService?.CurrentTopology?.CpuBrand;
                return string.IsNullOrWhiteSpace(model) || model == "Unknown"
                    ? this.CpuSummary
                    : model.Trim() + Environment.NewLine + this.CpuSummary;
            }
        }

        public MainWindowViewModel(
            ILogger<MainWindowViewModel> logger,
            IEnhancedLoggingService? enhancedLoggingService = null,
            IProcessMonitorManagerService? processMonitorManagerService = null,
            INotificationService? notificationService = null,
            IElevationService? elevationService = null,
            ISecurityService? securityService = null,
            IActivityAuditService? activityAuditService = null,
            ICpuTopologyProvider? cpuTopologyProvider = null,
            ICpuTopologyService? cpuTopologyService = null,
            ILocalizationService? localizationService = null)
            : base(logger, enhancedLoggingService, activityAuditService)
        {
            this.processMonitorManagerService = processMonitorManagerService;
            this.notificationService = notificationService;
            this.elevationService = elevationService;
            this.securityService = securityService;
            this.ApplicationVersion = GetApplicationVersion();

            this.cpuTopologyProvider = cpuTopologyProvider;
            this.cpuTopologyService = cpuTopologyService;

            // The model name arrives with the app's one topology detection; nothing is detected twice.
            if (cpuTopologyService != null)
            {
                cpuTopologyService.TopologyDetected += (_, _) => this.OnPropertyChanged(nameof(this.CpuToolTip));
            }

            if (localizationService != null)
            {
                localizationService.LanguageChanged += (_, _) =>
                {
                    this.ShowCpu();
                    this.UpdateElevationStatus();
                };
            }
        }

        // Counts come from the group-aware provider, which does not guess SMT on large or hybrid CPUs.
        internal static string CpuSummaryText(CpuTopologySnapshot topology)
        {
            var cpu = topology.Signature;

            // No package data means Windows gave no core layout: show nothing rather than a guess.
            if (cpu.PackageCount == 0 || cpu.PhysicalCoreCount == 0)
            {
                return string.Empty;
            }

            return cpu.LogicalProcessorCount > cpu.PhysicalCoreCount
                ? UiText.Text("MainWindow_CpuSummarySmtOnFormat", "Cores: {0} · Threads: {1} · SMT on", cpu.PhysicalCoreCount, cpu.LogicalProcessorCount)
                : UiText.Text("MainWindow_CpuSummarySmtOffFormat", "Cores: {0} · Threads: {1} · SMT off", cpu.PhysicalCoreCount, cpu.LogicalProcessorCount);
        }

        internal async Task LoadCpuAsync()
        {
            if (this.cpuTopologyProvider == null)
            {
                return;
            }

            try
            {
                this.cpuSnapshot = await this.cpuTopologyProvider.GetTopologySnapshotAsync();
                this.ShowCpu();
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not read the CPU summary for the sidebar");
            }
        }

        private void ShowCpu()
        {
            this.OnPropertyChanged(nameof(this.CpuSummary));
            this.OnPropertyChanged(nameof(this.HasCpuSummary));
            this.OnPropertyChanged(nameof(this.CpuToolTip));
        }

        public override async Task InitializeAsync()
        {
            await this.ExecuteAsync(
                async () =>
            {
                // Subscribe to service events
                if (this.processMonitorManagerService != null)
                {
                    this.processMonitorManagerService.ServiceStatusChanged += this.OnServiceStatusChanged;
                }

                // Initialize status
                await this.UpdateStatusAsync();
                this.UpdateElevationStatus();
                await this.LoadCpuAsync();

                await this.LogUserActionAsync("MainWindow", UiText.Text("Activity_WindowReady", "Initialized main window"), UiText.Text("Activity_Startup", "Application startup"));
            }, UiText.Text("Msg_MainWindow_InitializingMainWindow", "Initializing main window..."));
        }

        [RelayCommand]
        private async Task ToggleProcessMonitoringAsync()
        {
            if (this.processMonitorManagerService == null)
            {
                return;
            }

            await this.ExecuteAsync(
                async () =>
            {
                if (this.IsProcessMonitoringActive)
                {
                    await this.processMonitorManagerService.SetAutomationMonitoringEnabledAsync(false);
                    await this.LogUserActionAsync("ProcessMonitoring", UiText.Text("Activity_MonitoringStopped", "Stopped automation monitoring"), UiText.Text("Activity_UserAction", "User action"));
                }
                else
                {
                    await this.processMonitorManagerService.SetAutomationMonitoringEnabledAsync(true);
                    await this.LogUserActionAsync("ProcessMonitoring", UiText.Text("Activity_MonitoringStarted", "Started automation monitoring"), UiText.Text("Activity_UserAction", "User action"));
                }
            }, this.IsProcessMonitoringActive ? UiText.Text("Msg_MainWindow_StoppingAutomationMonitoring", "Stopping automation monitoring...") : UiText.Text("Msg_MainWindow_StartingAutomationMonitoring", "Starting automation monitoring..."));
        }

        [RelayCommand]
        private async Task RequestElevationAsync()
        {
            if (this.elevationService == null)
            {
                return;
            }

            await this.ExecuteAsync(
                async () =>
            {
                var success = await this.elevationService.RequestElevationIfNeeded();
                if (success)
                {
                    await this.LogUserActionAsync("Elevation", UiText.Text("Activity_ElevationRequested", "Requested elevation"), UiText.Text("Activity_UserAction", "User action"));
                }
                else
                {
                    await this.LogUserActionAsync("ElevationFailed", UiText.Text("Activity_ElevationFailed", "Elevation request failed or cancelled"), UiText.Text("Activity_UserAction", "User action"));
                }
            }, "Requesting elevation...");
        }

        private async Task UpdateStatusAsync()
        {
            try
            {
                // Update process monitoring status
                if (this.processMonitorManagerService != null)
                {
                    this.IsProcessMonitoringActive = this.processMonitorManagerService.IsRunning;
                    this.ProcessMonitoringStatusText = this.IsProcessMonitoringActive
                        ? UiText.Text("Msg_MainWindow_AutomationMonitoringActive", "Automation Monitoring: Active")
                        : UiText.Text("Msg_MainWindow_AutomationMonitoringInactive", "Automation Monitoring: Inactive");
                }

                // Update elevation status
                this.UpdateElevationStatus();
            }
            catch (Exception ex)
            {
                this.SetError(UiText.Text("Msg_MainWindow_FailedToUpdateStatus", "Failed to update status"), ex);
            }
        }

        private void UpdateElevationStatus()
        {
            if (this.elevationService == null)
            {
                this.IsRunningAsAdministrator = false;
                this.ElevationStatusText = UiText.Text("Msg_MainWindow_ElevationServiceNotAvailable", "Elevation service not available");
                this.ShowElevationPrompt = false;
                return;
            }

            this.IsRunningAsAdministrator = this.elevationService.IsRunningAsAdministrator();
            this.ElevationStatusText = this.elevationService.GetElevationStatus();
            this.ShowElevationPrompt = !this.IsRunningAsAdministrator;
        }

        private void OnServiceStatusChanged(object? sender, ServiceStatusEventArgs e)
        {
            // Marshal UI updates to the UI thread to prevent cross-thread access exceptions
            System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                this.IsProcessMonitoringActive = e.IsRunning;
                this.ProcessMonitoringStatusText = UiText.Text("Msg_MainWindow_AutomationMonitoring", "Automation Monitoring: {0}", e.Status);
            });
        }

        public void UpdateProcessMonitoringStatus(bool isActive, string status)
        {
            if (System.Windows.Application.Current.Dispatcher.CheckAccess())
            {
                this.IsProcessMonitoringActive = isActive;
                this.ProcessMonitoringStatusText = UiText.Text("Msg_MainWindow_AutomationMonitoring", "Automation Monitoring: {0}", status);
            }
            else
            {
                System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.IsProcessMonitoringActive = isActive;
                    this.ProcessMonitoringStatusText = UiText.Text("Msg_MainWindow_AutomationMonitoring", "Automation Monitoring: {0}", status);
                });
            }
        }

        protected override void OnDispose()
        {
            if (this.processMonitorManagerService != null)
            {
                this.processMonitorManagerService.ServiceStatusChanged -= this.OnServiceStatusChanged;
            }

            base.OnDispose();
        }

        private static string GetApplicationVersion()
        {
            var assembly = typeof(MainWindowViewModel).Assembly;
            var informationalVersion = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;

            var normalizedVersion = string.IsNullOrWhiteSpace(informationalVersion)
                ? assembly.GetName().Version?.ToString(3) ?? "0.0.0"
                : informationalVersion.Split('+')[0];

            return normalizedVersion.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                ? normalizedVersion
                : $"v{normalizedVersion}";
        }
    }
}
