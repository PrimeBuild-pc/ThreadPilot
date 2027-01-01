namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Helpers;

    public partial class PerformanceViewModel : BaseViewModel
    {
        private readonly IPerformanceMonitoringService performanceService;
        private readonly IProcessService processService;
        private readonly IProcessPowerPlanAssociationService associationService;
        private readonly IPowerPlanService powerPlanService;
        private readonly IProcessMonitorManagerService processMonitorManagerService;
        private readonly ISystemTweaksService systemTweaksService;
        private readonly ILogger<PerformanceViewModel> logger;
        private readonly IPersistentProcessRuleStore? ruleStore;
        private readonly IPersistentProcessRuleMatcher? ruleMatcher;
        private readonly IGameSessionService? gameSessionService;
        private readonly IApplicationSettingsService? settingsService;
        private readonly IApplicationVersionProvider? versionProvider;

        [ObservableProperty]
        private ObservableCollection<CpuCoreUsage> coreUsages = new();

        [ObservableProperty]
        private ObservableCollection<ProcessPerformanceInfo> topCpuProcesses = new();

        [ObservableProperty]
        private ObservableCollection<SystemPerformanceMetrics> historicalData = new();

        [ObservableProperty]
        private ObservableCollection<PerformanceTimelineEvent> timelineEvents = new();

        [ObservableProperty]
        private ProcessPerformanceInfo? selectedHotspotProcess;

        [ObservableProperty]
        private bool isMonitoring;

        [ObservableProperty]
        private string monitoringStatusText = UiText.Text("Msg_Performance_LiveMetricsStopped", "Live metrics stopped");

        [ObservableProperty]
        private DateTime lastUpdateTime;

        [ObservableProperty]
        private double totalCpuUsage;

        [ObservableProperty]
        private long totalMemoryUsage;

        [ObservableProperty]
        private long totalMemory;

        [ObservableProperty]
        private long availableMemory;

        [ObservableProperty]
        private double memoryUsagePercentage;

        [ObservableProperty]
        private int activeProcessCount;

        [ObservableProperty]
        private string cpuUsageText = "0.0%";

        [ObservableProperty]
        private string memoryUsageText = "0 MB / 0 MB";

        [ObservableProperty]
        private string processCountText = "0";

        [ObservableProperty]
        private string currentGlobalPowerPlanText = UiText.Text("Msg_ProcessMonitorManager_Unknown", "Unknown");

        [ObservableProperty]
        private string monitoringStateText = UiText.Text("Msg_Performance_MetricsStopped", "Stopped");

        [ObservableProperty]
        private string selectedProcessName = UiText.Text("Msg_Performance_NoHotspotSelected", "No hotspot selected");

        [ObservableProperty]
        private string selectedProcessExecutable = "-";

        [ObservableProperty]
        private string selectedProcessCpuText = "-";

        [ObservableProperty]
        private string selectedProcessMemoryText = "-";

        [ObservableProperty]
        private string selectedProcessRuleStatus = UiText.Text("Msg_Performance_NoLinkedRule", "No linked rule");

        [ObservableProperty]
        private string selectedProcessRuleSummary = UiText.Text("Msg_Performance_CreateARuleFromThis", "Create a rule from this process to automate affinity and priority behavior.");

        [ObservableProperty]
        private string selectedProcessLastApplyText = UiText.Text("Msg_Performance_NoRecentAutomationEvent", "No recent automation event");

        [ObservableProperty]
        private bool canCreateRuleFromSelectedProcess;

        [ObservableProperty]
        private string timelineSampleCountText = UiText.Text("Msg_Performance_Samples", "{0} samples", 0);

        [ObservableProperty]
        private string lastTimelineEventText = UiText.Text("Msg_Performance_NoEventsYet", "No events yet");

        [ObservableProperty]
        private int updateInterval = 2000;

        [ObservableProperty]
        private bool showCoreDetails = true;

        [ObservableProperty]
        private bool showProcessDetails = true;

        [ObservableProperty]
        private bool showOnlyRuleBackedHotspots;

        [ObservableProperty]
        private bool showOnlyActionableHotspots = true;

        [ObservableProperty]
        private string sortMode = "Cpu";

        [ObservableProperty]
        private string lastManualRefreshText = UiText.Text("Msg_Performance_NotRefreshedYet", "Not refreshed yet");

        [ObservableProperty]
        private string processSearchText = string.Empty;

        [ObservableProperty]
        private bool isRuleCreateBusy;

        [ObservableProperty]
        private bool isPopupVisible;

        [ObservableProperty]
        private string popupTitle = string.Empty;

        [ObservableProperty]
        private string popupContent = string.Empty;

        [ObservableProperty]
        private int blurRadius;

        private readonly Dictionary<string, DateTime> lastRuleApplyByExecutable = new(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim topProcessRefreshGate = new(1, 1);
        private bool pendingTopProcessRefresh;
        private bool diagnosticsActivated;
        private Task? activationTask;

        [ObservableProperty]
        private bool isLoading;

        public PerformanceViewModel(
            IPerformanceMonitoringService performanceService,
            IProcessService processService,
            IProcessPowerPlanAssociationService associationService,
            IPowerPlanService powerPlanService,
            IProcessMonitorManagerService processMonitorManagerService,
            ISystemTweaksService systemTweaksService,
            ILogger<PerformanceViewModel> logger,
            IEnhancedLoggingService? enhancedLoggingService = null,
            IActivityAuditService? activityAuditService = null,
            IPersistentProcessRuleStore? ruleStore = null,
            IPersistentProcessRuleMatcher? ruleMatcher = null,
            IGameSessionService? gameSessionService = null,
            IApplicationSettingsService? settingsService = null,
            IApplicationVersionProvider? versionProvider = null)
            : base(logger, enhancedLoggingService, activityAuditService)
        {
            this.performanceService = performanceService;
            this.processService = processService;
            this.associationService = associationService;
            this.powerPlanService = powerPlanService;
            this.processMonitorManagerService = processMonitorManagerService;
            this.systemTweaksService = systemTweaksService;
            this.logger = logger;
            this.ruleStore = ruleStore;
            this.ruleMatcher = ruleMatcher;
            this.gameSessionService = gameSessionService;
            this.settingsService = settingsService;
            this.versionProvider = versionProvider;

            this.performanceService.MetricsUpdated += this.OnMetricsUpdated;
            this.processMonitorManagerService.ProcessPowerPlanChanged += this.OnProcessPowerPlanChanged;
            this.powerPlanService.PowerPlanChanged += this.OnPowerPlanChanged;
            this.systemTweaksService.TweakStatusChanged += this.OnTweakStatusChanged;
        }

        public override async Task InitializeAsync()
        {
            this.MonitoringStateText = UiText.Text("Msg_Performance_MetricsStopped", "Stopped");
            this.MonitoringStatusText = UiText.Text("Msg_Performance_DiagnosticsInactive", "Diagnostics inactive");
            this.SetStatus(UiText.Text("Msg_Performance_DiagnosticsAreInactiveUntilOpened", "Diagnostics are inactive until opened."), false);
            await Task.CompletedTask;
        }

        public async Task ActivateDiagnosticsAsync()
        {
            await this.ActivateDiagnosticsCoreAsync(auditActivity: false);
        }

        private Task ActivateDiagnosticsCoreAsync(bool auditActivity)
        {
            // Reopening the tab while a load runs joins it instead of loading twice.
            if (this.activationTask is not { IsCompleted: false })
            {
                this.activationTask = this.LoadDiagnosticsAsync(auditActivity);
            }

            return this.activationTask;
        }

        private async Task LoadDiagnosticsAsync(bool auditActivity)
        {
            try
            {
                this.IsLoading = !this.diagnosticsActivated;
                this.SetStatus(UiText.Text("Msg_Performance_LoadingOptionalDiagnostics", "Loading optional diagnostics..."));

                var snapshotLoaded = await this.RefreshMetricsSnapshotAsync(auditActivity);
                await this.LoadHistoricalDataAsync();

                this.diagnosticsActivated = true;
                this.MonitoringStateText = this.IsMonitoring ? UiText.Text("Msg_Performance_MetricsActive", "Active") : UiText.Text("Msg_Performance_MetricsStopped", "Stopped");
                if (snapshotLoaded)
                {
                    this.MonitoringStatusText = this.IsMonitoring ? UiText.Text("Msg_Performance_LiveMetricsActive", "Live metrics active") : UiText.Text("Msg_Performance_DiagnosticsSnapshotLoaded", "Diagnostics snapshot loaded");
                    this.SetStatus(UiText.Text("Msg_Performance_OptionalDiagnosticsLoaded", "Optional diagnostics loaded"), false);
                }
                else
                {
                    this.MonitoringStatusText = UiText.Text("Msg_Performance_DiagnosticsSnapshotFailed", "Diagnostics snapshot failed");
                }
            }
            catch (Exception ex)
            {
                this.SetError(UiText.Text("Msg_Performance_FailedToLoadOptionalDiagnostics", "Failed to load optional diagnostics"), ex);
                this.logger.LogError(ex, "Error loading optional diagnostics");
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        public async Task DeactivateDiagnosticsAsync()
        {
            try
            {
                if (this.IsMonitoring)
                {
                    await this.performanceService.StopMonitoringAsync();
                }

                this.IsMonitoring = false;
                this.MonitoringStatusText = this.diagnosticsActivated
                    ? UiText.Text("Msg_Performance_DiagnosticsInactive", "Diagnostics inactive")
                    : UiText.Text("Msg_Performance_LiveMetricsStopped", "Live metrics stopped");
                this.MonitoringStateText = UiText.Text("Msg_Performance_MetricsStopped", "Stopped");
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Failed to deactivate optional diagnostics");
            }
        }

        [RelayCommand]
        private async Task StartMonitoringAsync()
        {
            try
            {
                if (!this.diagnosticsActivated)
                {
                    await this.ActivateDiagnosticsAsync();
                }

                this.SetStatus(UiText.Text("Msg_Performance_StartingPerformanceMonitoring", "Starting performance monitoring..."));
                await this.performanceService.StartMonitoringAsync();

                this.IsMonitoring = true;
                this.MonitoringStatusText = UiText.Text("Msg_Performance_LiveMetricsActive", "Live metrics active");
                this.MonitoringStateText = UiText.Text("Msg_Performance_MetricsActive", "Active");
                this.AddTimelineEvent(UiText.Text("Msg_Performance_LiveMetrics", "Live Metrics"), UiText.Text("Msg_Performance_LiveMetricsStarted", "Live metrics started."), "Info");

                this.SetStatus(UiText.Text("Msg_Performance_PerformanceMonitoringStarted", "Performance monitoring started"), false);
                await this.LogUserActionAsync("OptimizationMonitoringStarted", UiText.Text("Msg_Performance_PerformanceMonitoringStarted", "Performance monitoring started"));
            }
            catch (Exception ex)
            {
                this.SetError(UiText.Text("Msg_Performance_FailedToStartPerformanceMonitoring", "Failed to start performance monitoring"), ex);
                await this.LogUserActionAsync("OptimizationActionFailed", UiText.Text("Activity_PerfStartFailed", "Failed to start performance monitoring: {0}", ex.Message));
            }
        }

        [RelayCommand]
        private async Task StopMonitoringAsync()
        {
            try
            {
                this.SetStatus(UiText.Text("Msg_Performance_StoppingPerformanceMonitoring", "Stopping performance monitoring..."));
                await this.performanceService.StopMonitoringAsync();

                this.IsMonitoring = false;
                this.MonitoringStatusText = UiText.Text("Msg_Performance_LiveMetricsStopped", "Live metrics stopped");
                this.MonitoringStateText = UiText.Text("Msg_Performance_MetricsStopped", "Stopped");
                this.AddTimelineEvent(UiText.Text("Msg_Performance_LiveMetrics", "Live Metrics"), UiText.Text("Msg_Performance_LiveMetricsStopped2", "Live metrics stopped."), "Warning");

                this.SetStatus(UiText.Text("Msg_Performance_PerformanceMonitoringStopped", "Performance monitoring stopped"), false);
                await this.LogUserActionAsync("OptimizationMonitoringStopped", UiText.Text("Msg_Performance_PerformanceMonitoringStopped", "Performance monitoring stopped"));
            }
            catch (Exception ex)
            {
                this.SetError(UiText.Text("Msg_Performance_FailedToStopPerformanceMonitoring", "Failed to stop performance monitoring"), ex);
                await this.LogUserActionAsync("OptimizationActionFailed", UiText.Text("Activity_PerfStopFailed", "Failed to stop performance monitoring: {0}", ex.Message));
            }
        }

        public async Task SuspendBackgroundMonitoringAsync()
        {
            try
            {
                await this.DeactivateDiagnosticsAsync();
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Failed to suspend performance diagnostics");
            }
        }

        public async Task ResumeBackgroundMonitoringAsync()
        {
            await Task.CompletedTask;
        }

        [RelayCommand]
        private async Task RefreshMetricsAsync()
        {
            if (!this.diagnosticsActivated)
            {
                await this.ActivateDiagnosticsCoreAsync(auditActivity: true);
                return;
            }

            await this.RefreshMetricsSnapshotAsync(auditActivity: true);
        }

        private async Task<bool> RefreshMetricsSnapshotAsync(bool auditActivity)
        {
            try
            {
                this.SetStatus(UiText.Text("Msg_Performance_RefreshingPerformanceSnapshot", "Refreshing performance snapshot..."));

                var metrics = await this.performanceService.GetSystemMetricsAsync();
                await this.RefreshGlobalPowerPlanAsync();
                await this.LoadTopProcessesAsync();
                this.UpdateMetrics(metrics);

                this.LastManualRefreshText = UiText.Text("Activity_RefreshedAt", "Refreshed at {0:HH:mm:ss}", DateTime.Now);
                this.SetStatus(UiText.Text("Msg_Performance_PerformanceSnapshotRefreshed", "Performance snapshot refreshed"), false);
                if (auditActivity)
                {
                    await this.LogUserActionAsync("OptimizationSnapshotRefreshed", UiText.Text("Msg_Performance_PerformanceSnapshotRefreshed", "Performance snapshot refreshed"));
                }
                return true;
            }
            catch (Exception ex)
            {
                this.SetError(UiText.Text("Msg_Performance_FailedToRefreshPerformanceSnapshot", "Failed to refresh performance snapshot"), ex);
                if (auditActivity)
                {
                    await this.LogUserActionAsync("OptimizationActionFailed", UiText.Text("Activity_SnapshotFailed", "Failed to refresh performance snapshot: {0}", ex.Message));
                }
                return false;
            }
        }

        [RelayCommand]
        private async Task ClearHistoricalDataAsync()
        {
            try
            {
                await this.performanceService.ClearHistoricalDataAsync();
                this.HistoricalData.Clear();
                this.UpdateTimelineSummary();
                this.AddTimelineEvent(UiText.Text("SettingsView_NotificationHistory", "History"), UiText.Text("Msg_Performance_HistoricalMetricsCleared", "Historical metrics cleared."), "Info");
                this.SetStatus(UiText.Text("Msg_Performance_HistoricalDataCleared", "Historical data cleared"), false);
                await this.LogUserActionAsync("OptimizationHistoryCleared", UiText.Text("Activity_HistoryCleared", "Historical metrics cleared"));
            }
            catch (Exception ex)
            {
                this.SetError(UiText.Text("Msg_Performance_FailedToClearHistoricalData", "Failed to clear historical data"), ex);
                await this.LogUserActionAsync("OptimizationActionFailed", UiText.Text("Activity_HistoryClearFailed", "Failed to clear historical data: {0}", ex.Message));
            }
        }

        [RelayCommand]
        private async Task LoadHistoricalDataAsync()
        {
            try
            {
                var history = await this.performanceService.GetHistoricalDataAsync(TimeSpan.FromHours(1));
                this.HistoricalData = new ObservableCollection<SystemPerformanceMetrics>(history);
                this.UpdateTimelineSummary();
            }
            catch (Exception ex)
            {
                this.SetError(UiText.Text("Msg_Performance_FailedToLoadHistoricalData", "Failed to load historical data"), ex);
            }
        }

        [RelayCommand]
        private async Task CreateRuleFromSelectedProcessAsync()
        {
            if (this.SelectedHotspotProcess == null || this.IsRuleCreateBusy)
            {
                return;
            }

            this.IsRuleCreateBusy = true;

            try
            {
                var liveProcesses = await this.processService.GetProcessesAsync();
                var targetProcess = liveProcesses.FirstOrDefault(p => p.ProcessId == this.SelectedHotspotProcess.ProcessId)
                                   ?? liveProcesses.FirstOrDefault(p =>
                                       string.Equals(p.Name, this.SelectedHotspotProcess.ProcessName, StringComparison.OrdinalIgnoreCase));

                if (targetProcess == null)
                {
                    this.SetStatus(UiText.Text("Msg_Performance_SelectedHotspotProcessIsNo", "Selected hotspot process is no longer running"), false);
                    return;
                }

                var activePlan = await this.powerPlanService.GetActivePowerPlan();
                if (activePlan == null)
                {
                    this.SetStatus(UiText.Text("Msg_Performance_CouldNotResolveActiveGlobal", "Could not resolve active global power plan"), false);
                    return;
                }

                var executableName = NormalizeExecutableName(targetProcess.Name);
                var existing = await this.associationService.FindAssociationByExecutableAsync(executableName);

                if (existing == null)
                {
                    var association = new ProcessPowerPlanAssociation
                    {
                        ExecutableName = executableName,
                        ExecutablePath = targetProcess.ExecutablePath ?? string.Empty,
                        PowerPlanGuid = activePlan.Guid,
                        PowerPlanName = activePlan.Name,
                        ProcessPriority = targetProcess.Priority.ToString(),
                        MatchByPath = !string.IsNullOrWhiteSpace(targetProcess.ExecutablePath),
                        Priority = 0,
                        Description = $"Created from Performance hotspot on {DateTime.Now:g}",
                        IsEnabled = true,
                        UpdatedAt = DateTime.UtcNow,
                    };

                    var added = await this.associationService.AddAssociationAsync(association);
                    if (!added)
                    {
                        this.SetStatus(UiText.Text("Msg_Performance_ARuleAlreadyExistsAnd", "A rule already exists and could not be created"), false);
                        return;
                    }

                    this.AddTimelineEvent(UiText.Text("Activity_CategoryRule", "Rule"), UiText.Text("Msg_Performance_RuleCreatedForFromHotspot", "Rule created for {0} from hotspot panel.", executableName), "Success");
                    this.SetStatus(UiText.Text("Msg_Performance_RuleCreatedForAndReady", "Rule created for {0} and ready for automation.", executableName), false);
                    await this.LogUserActionAsync("PersistentRuleSaved", UiText.Text("Msg_Performance_RuleCreatedForFromHotspot", "Rule created for {0} from hotspot panel.", executableName));
                }
                else
                {
                    existing.ExecutablePath = targetProcess.ExecutablePath ?? existing.ExecutablePath;
                    existing.PowerPlanGuid = activePlan.Guid;
                    existing.PowerPlanName = activePlan.Name;
                    existing.ProcessPriority = targetProcess.Priority.ToString();
                    existing.IsEnabled = true;
                    existing.MatchByPath = !string.IsNullOrWhiteSpace(existing.ExecutablePath);
                    existing.Description = $"Updated from Performance hotspot on {DateTime.Now:g}";
                    existing.UpdatedAt = DateTime.UtcNow;

                    var updated = await this.associationService.UpdateAssociationAsync(existing);
                    if (!updated)
                    {
                        this.SetStatus(UiText.Text("Msg_Performance_FailedToUpdateExistingRule", "Failed to update existing rule from hotspot"), false);
                        return;
                    }

                    this.AddTimelineEvent(UiText.Text("Activity_CategoryRule", "Rule"), UiText.Text("Msg_Performance_RuleUpdatedForFromHotspot", "Rule updated for {0} from hotspot panel.", executableName), "Success");
                    this.SetStatus(UiText.Text("Msg_Performance_RuleUpdatedForFromHotspot", "Rule updated for {0} from hotspot panel.", executableName), false);
                    await this.LogUserActionAsync("PersistentRuleUpdated", UiText.Text("Msg_Performance_RuleUpdatedForFromHotspot", "Rule updated for {0} from hotspot panel.", executableName));
                }

                await this.RefreshSelectedProcessRuleImpactAsync();
                await this.LoadTopProcessesAsync();
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to create or update rule from performance hotspot");
                this.SetError(UiText.Text("Msg_Performance_FailedToCreateRuleFrom", "Failed to create rule from selected hotspot"), ex);
                await this.LogUserActionAsync("PersistentRuleSaveFailed", UiText.Text("Activity_HotspotRuleFailed", "Failed to create rule from selected hotspot: {0}", ex.Message));
            }
            finally
            {
                this.IsRuleCreateBusy = false;
            }
        }

        [RelayCommand]
        private void ToggleCoreDetails()
        {
            this.ShowCoreDetails = !this.ShowCoreDetails;
        }

        [RelayCommand]
        private void ToggleProcessDetails()
        {
            this.ShowProcessDetails = !this.ShowProcessDetails;
        }

        [RelayCommand]
        private void ShowPopup((string Title, string Content) parameters)
        {
            this.PopupTitle = parameters.Title;
            this.PopupContent = parameters.Content;
            this.IsPopupVisible = true;
        }

        [RelayCommand]
        private void HidePopup()
        {
            this.IsPopupVisible = false;
        }

        partial void OnSelectedHotspotProcessChanged(ProcessPerformanceInfo? value)
        {
            _ = RefreshSelectedProcessRuleImpactAsync();
            CanCreateRuleFromSelectedProcess = value != null;
        }

        partial void OnShowOnlyRuleBackedHotspotsChanged(bool value)
        {
            if (this.diagnosticsActivated)
            {
                _ = LoadTopProcessesAsync();
            }
        }

        partial void OnShowOnlyActionableHotspotsChanged(bool value)
        {
            if (this.diagnosticsActivated)
            {
                _ = LoadTopProcessesAsync();
            }
        }

        partial void OnSortModeChanged(string value)
        {
            if (this.diagnosticsActivated)
            {
                _ = LoadTopProcessesAsync();
            }
        }

        partial void OnProcessSearchTextChanged(string value)
        {
            if (this.diagnosticsActivated)
            {
                _ = LoadTopProcessesAsync();
            }
        }

        partial void OnIsPopupVisibleChanged(bool value)
        {
            this.BlurRadius = value ? 15 : 0;
        }

        private async Task RefreshSelectedProcessRuleImpactAsync()
        {
            try
            {
                if (this.SelectedHotspotProcess == null)
                {
                    this.SelectedProcessName = UiText.Text("Msg_Performance_NoHotspotSelected", "No hotspot selected");
                    this.SelectedProcessExecutable = "-";
                    this.SelectedProcessCpuText = "-";
                    this.SelectedProcessMemoryText = "-";
                    this.SelectedProcessRuleStatus = UiText.Text("Msg_Performance_NoLinkedRule", "No linked rule");
                    this.SelectedProcessRuleSummary = UiText.Text("Msg_Performance_CreateARuleFromThis", "Create a rule from this process to automate affinity and priority behavior.");
                    this.SelectedProcessLastApplyText = UiText.Text("Msg_Performance_NoRecentAutomationEvent", "No recent automation event");
                    return;
                }

                var executableName = NormalizeExecutableName(this.SelectedHotspotProcess.ProcessName);
                var association = await this.associationService.FindAssociationByExecutableAsync(executableName);

                this.SelectedProcessName = this.SelectedHotspotProcess.ProcessName;
                this.SelectedProcessExecutable = string.IsNullOrWhiteSpace(this.SelectedHotspotProcess.ExecutablePath)
                    ? executableName
                    : this.SelectedHotspotProcess.ExecutablePath;
                this.SelectedProcessCpuText = this.SelectedHotspotProcess.CpuUsage.HasValue
                    ? $"{ThreadPilot.Converters.CpuUsageDisplayConverter.FormatValue(this.SelectedHotspotProcess.CpuUsage, System.Globalization.CultureInfo.CurrentCulture)}% CPU"
                    : UiText.Text("Activity_CpuNotAvailable", "n/a CPU");
                this.SelectedProcessMemoryText = FormatBytes(this.SelectedHotspotProcess.MemoryUsage);

                if (association == null)
                {
                    this.SelectedProcessRuleStatus = UiText.Text("Msg_Performance_NoLinkedRule", "No linked rule");
                    this.SelectedProcessRuleSummary = UiText.Text("Msg_Performance_NoAutomationRuleMatchesThis", "No automation rule matches this executable yet.");
                }
                else
                {
                    this.SelectedProcessRuleStatus = association.IsEnabled ? UiText.Text("Msg_Performance_LinkedRuleIsActive", "Linked rule is active") : UiText.Text("Activity_LinkedRuleDisabled", "Linked rule is disabled");
                    this.SelectedProcessRuleSummary = BuildRuleSummary(association);
                }

                if (this.lastRuleApplyByExecutable.TryGetValue(executableName, out var appliedAt))
                {
                    this.SelectedProcessLastApplyText = UiText.Text("Msg_Performance_LastRuleApplication", "Last rule application: {0:HH:mm:ss}", appliedAt);
                }
                else
                {
                    this.SelectedProcessLastApplyText = UiText.Text("Msg_Performance_NoRecentAutomationEvent", "No recent automation event");
                }
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to refresh rule impact panel");
            }
        }

        private async Task LoadTopProcessesAsync()
        {
            if (this.topProcessRefreshGate.CurrentCount == 0)
            {
                this.pendingTopProcessRefresh = true;
                return;
            }

            await this.topProcessRefreshGate.WaitAsync();

            try
            {
                do
                {
                    this.pendingTopProcessRefresh = false;

                    var topCpu = await this.performanceService.GetTopCpuProcessesAsync(25);
                    var topMemory = await this.performanceService.GetTopMemoryProcessesAsync(25);

                    var merged = topCpu
                        .Concat(topMemory)
                        .GroupBy(p => p.ProcessId)
                        .Select(g => g.OrderByDescending(x => x.CpuUsage ?? double.NegativeInfinity).First())
                        .ToList();

                    var associations = await this.associationService.GetAssociationsAsync();
                    var associationSet = associations
                        .Select(a => NormalizeExecutableName(a.ExecutableName))
                        .Where(name => !string.IsNullOrWhiteSpace(name))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    IEnumerable<ProcessPerformanceInfo> filtered = merged;

                    if (!string.IsNullOrWhiteSpace(this.ProcessSearchText))
                    {
                        filtered = filtered.Where(p => p.ProcessName.Contains(this.ProcessSearchText, StringComparison.OrdinalIgnoreCase));
                    }

                    if (this.ShowOnlyRuleBackedHotspots)
                    {
                        filtered = filtered.Where(p => associationSet.Contains(NormalizeExecutableName(p.ProcessName)));
                    }

                    if (this.ShowOnlyActionableHotspots)
                    {
                        filtered = filtered.Where(p => p.CpuUsage is >= 1.0 || p.MemoryUsage >= (200L * 1024 * 1024));
                    }

                    filtered = this.SortMode switch
                    {
                        "Memory" => filtered.OrderByDescending(p => p.MemoryUsage),
                        "Name" => filtered.OrderBy(p => p.ProcessName),
                        _ => filtered.OrderByDescending(p => p.CpuUsage ?? double.NegativeInfinity),
                    };

                    var snapshot = filtered.Take(50).ToList();

                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    void Apply()
                    {
                        this.TopCpuProcesses = new ObservableCollection<ProcessPerformanceInfo>(snapshot);

                        if (this.SelectedHotspotProcess != null)
                        {
                            var refreshedSelection = this.TopCpuProcesses.FirstOrDefault(p => p.ProcessId == this.SelectedHotspotProcess.ProcessId);
                            if (refreshedSelection != null)
                            {
                                this.SelectedHotspotProcess = refreshedSelection;
                            }
                        }
                    }

                    if (dispatcher != null && !dispatcher.CheckAccess())
                    {
                        await dispatcher.InvokeAsync(Apply);
                    }
                    else
                    {
                        Apply();
                    }

                    await this.RefreshSelectedProcessRuleImpactAsync();
                }
                while (this.pendingTopProcessRefresh);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error loading hotspot process lists");
            }
            finally
            {
                this.topProcessRefreshGate.Release();
            }
        }

        private async Task RefreshGlobalPowerPlanAsync()
        {
            try
            {
                var activePlan = await this.powerPlanService.GetActivePowerPlan();
                this.CurrentGlobalPowerPlanText = activePlan?.Name ?? UiText.Text("Msg_ProcessMonitorManager_Unknown", "Unknown");
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Failed to refresh global power plan text");
                this.CurrentGlobalPowerPlanText = UiText.Text("Msg_ProcessMonitorManager_Unknown", "Unknown");
            }
        }

        private void OnMetricsUpdated(object? sender, PerformanceMetricsUpdatedEventArgs e)
        {
            try
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    this.UpdateMetrics(e.Metrics);
                    _ = this.LoadTopProcessesAsync();
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error updating performance metrics in UI");
            }
        }

        private void UpdateMetrics(SystemPerformanceMetrics metrics)
        {
            this.TotalCpuUsage = metrics.TotalCpuUsage;
            this.TotalMemoryUsage = metrics.TotalMemoryUsage;
            this.AvailableMemory = metrics.AvailableMemory;
            this.TotalMemory = metrics.TotalMemory;
            this.MemoryUsagePercentage = metrics.MemoryUsagePercentage;
            this.ActiveProcessCount = metrics.ActiveProcessCount;
            this.LastUpdateTime = metrics.LocalTimestamp;

            this.CpuUsageText = $"{this.TotalCpuUsage:F1}%";
            this.MemoryUsageText = $"{FormatBytes(this.TotalMemoryUsage)} / {FormatBytes(this.TotalMemory)}";
            this.ProcessCountText = this.ActiveProcessCount.ToString();

            void Apply()
            {
                this.CoreUsages = new ObservableCollection<CpuCoreUsage>(metrics.CpuCoreUsages);

                if (this.IsMonitoring)
                {
                    this.HistoricalData.Add(metrics);
                    while (this.HistoricalData.Count > 360)
                    {
                        this.HistoricalData.RemoveAt(0);
                    }
                }

                this.UpdateTimelineSummary();
            }

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(Apply);
            }
            else
            {
                Apply();
            }
        }

        private void OnProcessPowerPlanChanged(object? sender, ProcessPowerPlanChangeEventArgs e)
        {
            try
            {
                var executable = NormalizeExecutableName(e.Process.Name);
                this.lastRuleApplyByExecutable[executable] = e.Timestamp;

                var planName = e.NewPowerPlan?.Name ?? UiText.Text("Msg_ProcessMonitorManager_Unknown", "Unknown");
                var detail = e.Action == "DefaultRestored"
                    ? UiText.Text("Msg_ProcessMonitorManager_PlanPutBack", "Power plan put back to {0}: no rule asks for another one", planName)
                    : UiText.Text("Msg_ProcessMonitorManager_PlanChangedFor", "Power plan changed to {0} for {1}", planName, e.Process.Name);
                this.AddTimelineEvent(UiText.Text("Activity_CategoryRuleApplied", "Rule Applied"), detail, "Success");

                _ = this.RefreshSelectedProcessRuleImpactAsync();
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Failed handling process power plan change event");
            }
        }

        private void OnPowerPlanChanged(object? sender, PowerPlanChangedEventArgs e)
        {
            var detail = UiText.Text("Msg_Performance_GlobalPlanChangedTo", "Global plan changed to {0}", e.NewPowerPlan?.Name ?? UiText.Text("Msg_ProcessMonitorManager_Unknown", "Unknown"));
            this.AddTimelineEvent(UiText.Text("Activity_CategoryPowerPlan", "Power Plan"), detail, "Info");
            this.CurrentGlobalPowerPlanText = e.NewPowerPlan?.Name ?? UiText.Text("Msg_ProcessMonitorManager_Unknown", "Unknown");
        }

        private void OnTweakStatusChanged(object? sender, TweakStatusChangedEventArgs e)
        {
            var name = UiText.Text($"SystemTweak_{e.TweakName}_Name", e.TweakName);
            var detail = e.Status.IsEnabled
                ? UiText.Text("Activity_Enabled", "{0} enabled", name)
                : UiText.Text("Activity_Disabled", "{0} disabled", name);
            this.AddTimelineEvent(UiText.Text("Activity_CategoryTweak", "Tweak"), detail, "Warning");
        }

        private void AddTimelineEvent(string category, string detail, string severity)
        {
            var evt = new PerformanceTimelineEvent
            {
                Category = category,
                Detail = detail,
                Severity = severity,
                Timestamp = DateTime.Now,
            };

            void Apply()
            {
                this.TimelineEvents.Insert(0, evt);
                while (this.TimelineEvents.Count > 200)
                {
                    this.TimelineEvents.RemoveAt(this.TimelineEvents.Count - 1);
                }

                this.UpdateTimelineSummary();
            }

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(Apply);
            }
            else
            {
                Apply();
            }
        }

        private void UpdateTimelineSummary()
        {
            this.TimelineSampleCountText = UiText.Text("Msg_Performance_Samples", "{0} samples", this.HistoricalData.Count);
            if (this.TimelineEvents.Count == 0)
            {
                this.LastTimelineEventText = UiText.Text("Msg_Performance_NoEventsYet", "No events yet");
                return;
            }

            var latest = this.TimelineEvents[0];
            this.LastTimelineEventText = $"{latest.Timestamp:HH:mm:ss} - {latest.Category}";
        }

        private static string BuildRuleSummary(ProcessPowerPlanAssociation association)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(association.PowerPlanName))
            {
                parts.Add(UiText.Text("Activity_RulePlan", "Plan: {0}", association.PowerPlanName));
            }

            if (!string.IsNullOrWhiteSpace(association.CoreMaskName))
            {
                parts.Add(UiText.Text("Activity_RuleMask", "Mask: {0}", association.CoreMaskName));
            }

            if (!string.IsNullOrWhiteSpace(association.ProcessPriority))
            {
                parts.Add(UiText.Text("Activity_RulePriority", "Priority: {0}", LocalizedTexts.Priority(association.ProcessPriority)));
            }

            return parts.Count == 0
                ? UiText.Text("Msg_Performance_RuleExistsButHasNo", "Rule exists but has no advanced affinity/priority settings.")
                : string.Join(" | ", parts);
        }

        private static string NormalizeExecutableName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            return System.IO.Path.GetFileNameWithoutExtension(name.Trim());
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes <= 0)
            {
                return "0 MB";
            }

            const double kb = 1024d;
            const double mb = kb * 1024d;
            const double gb = mb * 1024d;

            if (bytes >= gb)
            {
                return $"{bytes / gb:F2} GB";
            }

            return $"{bytes / mb:F0} MB";
        }

        protected override void OnDispose()
        {
            this.performanceService.MetricsUpdated -= this.OnMetricsUpdated;
            this.processMonitorManagerService.ProcessPowerPlanChanged -= this.OnProcessPowerPlanChanged;
            this.powerPlanService.PowerPlanChanged -= this.OnPowerPlanChanged;
            this.systemTweaksService.TweakStatusChanged -= this.OnTweakStatusChanged;

            this.topProcessRefreshGate.Dispose();

            if (this.IsMonitoring)
            {
                _ = Task.Run(async () => await this.performanceService.StopMonitoringAsync());
            }

            base.OnDispose();
        }
    }

    public class PerformanceTimelineEvent
    {
        public DateTime Timestamp { get; set; }

        public string Category { get; set; } = string.Empty;

        public string Detail { get; set; } = string.Empty;

        public string Severity { get; set; } = "Info";

        public override string ToString() => this.Detail;
    }
}
