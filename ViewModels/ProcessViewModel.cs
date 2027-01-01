namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.ComponentModel;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading.Tasks;
    using System.Windows.Input;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Logging.Abstractions;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Helpers;

    public partial class ProcessViewModel : BaseViewModel
    {
        public event EventHandler? OpenRulesRequested;

        public event EventHandler? OpenMasksRequested;

        // Just over the shortest interval the sampler measures.
        private static readonly TimeSpan FirstRatesDelay = TimeSpan.FromMilliseconds(1100);

        private readonly IProcessService processService;
        private readonly ProcessFilterService processFilterService;
        private readonly IProcessIoSampler? processIoSampler;
        private System.Timers.Timer? ioTimer;
        private int isRefreshIoInProgress;
        private bool showNetworkColumn = UiStateStore.Current.ShowNetworkColumn;
        private bool showDiskColumn = UiStateStore.Current.ShowDiskColumn;
        private readonly IVirtualizedProcessService virtualizedProcessService;
        private readonly ICpuTopologyService cpuTopologyService;
        private readonly IPowerPlanService powerPlanService;
        private readonly INotificationService notificationService;
        private readonly ISystemTrayService systemTrayService;
        private readonly ICoreMaskService coreMaskService;
        private readonly IProcessPowerPlanAssociationService associationService;
        private readonly IGameModeService gameModeService;
        private readonly IAffinityApplyService affinityApplyService;
        private readonly IProcessAffinityApplyCoordinator processAffinityApplyCoordinator;
        private readonly IProcessMemoryPriorityService? memoryPriorityService;
        private readonly ProcessPowerRequestService? powerRequestService;
        private readonly IProcessRuleCreationService? processRuleCreationService;
        private readonly IApplicationSettingsService? settingsService;
        private readonly ILocalizationService? uiLocalization;
        private readonly IPersistentProcessRuleStore? persistentRuleStore;
        private readonly IPersistentProcessRuleMatcher? persistentRuleMatcher;
        private readonly IGameSessionService? gameSessionService;
        private readonly Action<string> clipboardSetter;
        private readonly Action<string> executableLocationOpener;
        private System.Timers.Timer? refreshTimer;
        private bool isUiRefreshPaused;
        private bool isProcessViewActive = true;
        private bool isVirtualizedPreloadAllowedByPolicy = true;
        private int isRefreshProcessesInProgress;
        private readonly ThrottledRefreshCoordinator searchRefreshCoordinator;
        private readonly ThrottledRefreshCoordinator filterRefreshCoordinator;
        private bool isApplyingFilter;
        private bool filterRefreshPending;
        private bool suppressCoreSelectionEvents;
        private bool suppressCoreMaskPickerSync;
        private bool suppressCpuAssignmentModeChanges;
        private bool cpuAssignmentModeOverriddenByRule;
        private string? currentSoftCpuAssignmentText;
        private string? currentAffinityNote;

        [ObservableProperty]
        private bool isAutomationMonitoringEnabled = true;

        [ObservableProperty]
        private ObservableCollection<ProcessModel> processes = new();

        [ObservableProperty]
        private ProcessModel? selectedProcess;

        [ObservableProperty]
        private string searchText = string.Empty;

        [ObservableProperty]
        private ObservableCollection<ProcessModel> filteredProcesses = new();

        [ObservableProperty]
        private string profileName = string.Empty;

        // CPU Topology and Affinity
        [ObservableProperty]
        private CpuTopologyModel? cpuTopology;

        [ObservableProperty]
        private ObservableCollection<CpuCoreModel> cpuCores = new();

        [ObservableProperty]
        private ObservableCollection<CpuAffinityPreset> affinityPresets = new();

        // Core Masks - Available masks from the service
        [ObservableProperty]
        private ObservableCollection<CoreMask> availableCoreMasks = new();

        [ObservableProperty]
        private CoreMask? selectedCoreMask;

        [ObservableProperty]
        private bool hasPendingAffinityEdits;

        [ObservableProperty]
        private string currentAffinityText = Helpers.UiText.Text("Msg_Process_CurrentOsAffinityNoProcess", "Current OS affinity: no process selected");

        [ObservableProperty]
        private string pendingAffinityText = Helpers.UiText.Text("Msg_Process_PendingCoreMaskNone", "Pending core mask: none");

        [ObservableProperty]
        private string affinityEditStateText = Helpers.UiText.Text("Msg_Process_SelectAProcessToView", "Select a process to view its current Windows affinity.");

        [ObservableProperty]
        private string coreMaskPickerHint = string.Empty;

        [ObservableProperty]
        private string cpuSetDiagnosticText = string.Empty;

        [ObservableProperty]
        private bool isTopologyDetectionSuccessful = false;

        [ObservableProperty]
        private string topologyStatus = "Detecting CPU topology...";

        [ObservableProperty]
        private bool areAdvancedFeaturesAvailable = false;

        [ObservableProperty]
        private CpuAssignmentMode selectedCpuAssignmentMode = CpuAssignmentMode.Automatic;

        [ObservableProperty]
        private PowerPlanModel? selectedPowerPlan;

        [ObservableProperty]
        private ObservableCollection<PowerPlanModel> powerPlans = new();

        // Note: EnableHyperThreading property removed - now using read-only status indicator

        [ObservableProperty]
        private bool showActiveApplicationsOnly = false;

        [ObservableProperty]
        private bool hideSystemProcesses = false;

        [ObservableProperty]
        private bool hideIdleProcesses = false;

        [ObservableProperty]
        private string sortMode = "CpuUsage";

        // Hyperthreading/SMT Status Properties
        [ObservableProperty]
        private string hyperThreadingStatusText = Helpers.UiText.Text("Msg_Process_MultiThreadingUnknown", "Multi-Threading: Unknown");

        [ObservableProperty]
        private bool isHyperThreadingActive = false;

        // New feature properties
        [ObservableProperty]
        private bool isIdleServerDisabled = false;

        [ObservableProperty]
        private bool isRegistryPriorityEnabled = false;

        [ObservableProperty]
        private bool isProcessListLocked = false;

        // PERFORMANCE IMPROVEMENT: Progressive loading support
        [ObservableProperty]
        private string loadingStatusText = string.Empty;

        // VIRTUALIZATION ENHANCEMENT: Batch loading support
        [ObservableProperty]
        private int currentBatchIndex = 0;

        [ObservableProperty]
        private int totalBatches = 0;

        [ObservableProperty]
        private int totalProcessCount = 0;

        [ObservableProperty]
        private bool hasMoreBatches = false;

        [ObservableProperty]
        private bool isVirtualizationEnabled = true;

        public ProcessViewModel(
            ILogger<ProcessViewModel> logger,
            IProcessService processService,
            ProcessFilterService processFilterService,
            IVirtualizedProcessService virtualizedProcessService,
            ICpuTopologyService cpuTopologyService,
            IPowerPlanService powerPlanService,
            INotificationService notificationService,
            ISystemTrayService systemTrayService,
            ICoreMaskService coreMaskService,
            IProcessPowerPlanAssociationService associationService,
            IGameModeService gameModeService,
            IAffinityApplyService? affinityApplyService = null,
            IProcessAffinityApplyCoordinator? processAffinityApplyCoordinator = null,
            ICpuTopologyProvider? cpuTopologyProvider = null,
            IEnhancedLoggingService? enhancedLoggingService = null,
            IActivityAuditService? activityAuditService = null,
            IProcessMemoryPriorityService? memoryPriorityService = null,
            IPersistentProcessRuleStore? persistentRuleStore = null,
            IPersistentProcessRuleMatcher? persistentRuleMatcher = null,
            IProcessRuleCreationService? processRuleCreationService = null,
            Action<string>? clipboardSetter = null,
            Action<string>? executableLocationOpener = null,
            ILocalizationService? localizationService = null,
            IApplicationSettingsService? settingsService = null,
            ProcessPowerRequestService? powerRequestService = null,
            IGameSessionService? gameSessionService = null,
            IProcessIoSampler? processIoSampler = null,
            IProcessAttentionService? processAttentionService = null)
            : base(logger, enhancedLoggingService, activityAuditService)
        {
            this.processService = processService ?? throw new ArgumentNullException(nameof(processService));
            this.processFilterService = processFilterService ?? throw new ArgumentNullException(nameof(processFilterService));
            this.processIoSampler = processIoSampler;
            this.processAttentionService = processAttentionService;
            this.attentionLog = enhancedLoggingService;
            this.virtualizedProcessService = virtualizedProcessService ?? throw new ArgumentNullException(nameof(virtualizedProcessService));
            this.cpuTopologyService = cpuTopologyService ?? throw new ArgumentNullException(nameof(cpuTopologyService));
            this.powerPlanService = powerPlanService ?? throw new ArgumentNullException(nameof(powerPlanService));
            this.notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));
            this.systemTrayService = systemTrayService ?? throw new ArgumentNullException(nameof(systemTrayService));
            this.coreMaskService = coreMaskService ?? throw new ArgumentNullException(nameof(coreMaskService));
            this.associationService = associationService ?? throw new ArgumentNullException(nameof(associationService));
            this.gameModeService = gameModeService ?? throw new ArgumentNullException(nameof(gameModeService));
            this.affinityApplyService = affinityApplyService ?? new AffinityApplyService(
                this.processService,
                this.cpuTopologyService,
                NullLogger<AffinityApplyService>.Instance);
            this.processAffinityApplyCoordinator = processAffinityApplyCoordinator ?? new ProcessAffinityApplyCoordinator(
                this.affinityApplyService,
                cpuTopologyProvider,
                new CpuSelectionMigrationService(),
                NullLogger<ProcessAffinityApplyCoordinator>.Instance);
            this.memoryPriorityService = memoryPriorityService;
            this.powerRequestService = powerRequestService;
            this.settingsService = settingsService;
            this.uiLocalization = localizationService;
            this.persistentRuleStore = persistentRuleStore;
            this.persistentRuleMatcher = persistentRuleMatcher;
            this.gameSessionService = gameSessionService;
            this.SelectedCpuAssignmentMode = settingsService?.Settings.DefaultCpuAssignmentMode ?? CpuAssignmentMode.Automatic;

            // Fields, not properties: the change handlers would reload and re-save the list during construction.
            var uiState = UiStateStore.Current;
            this.showActiveApplicationsOnly = uiState.ShowActiveApplicationsOnly;
            this.hideSystemProcesses = uiState.HideSystemProcesses;
            this.hideIdleProcesses = uiState.HideIdleProcesses;
            this.highlightProcessesToCheck = uiState.HighlightProcessesToCheck;
            this.sortMode = string.IsNullOrWhiteSpace(uiState.SortMode) ? this.sortMode : uiState.SortMode;
            this.IsAutomationMonitoringEnabled = settingsService?.Settings.EnableAutomationMonitoring ?? true;
            if (settingsService != null)
            {
                settingsService.SettingsChanged += this.OnSettingsChanged;
            }

            this.processRuleCreationService = processRuleCreationService ?? (persistentRuleStore == null
                ? null
                : new ProcessRuleCreationService(
                    persistentRuleStore,
                    cpuTopologyProvider,
                    new CpuSelectionMigrationService(),
                    NullLogger<ProcessRuleCreationService>.Instance));
            this.clipboardSetter = clipboardSetter ?? System.Windows.Clipboard.SetText;
            this.executableLocationOpener = executableLocationOpener ?? OpenExecutableLocationInExplorer;
            this.SelectedProcessSummary = new SelectedProcessSummaryViewModel(
                memoryPriorityService,
                persistentRuleStore,
                persistentRuleMatcher,
                localizationService,
                SystemTweaksService.IsPowerThrottlingOff);
            this.SelectedProcessSummary.PropertyChanged += this.OnSelectedProcessSummaryChanged;

            if (localizationService != null)
            {
                // These texts are built in code: without this they keep the old language until another process is selected.
                localizationService.LanguageChanged += (_, _) =>
                {
                    this.UpdatePendingChanges();
                    this.UpdateSelectedProcessSummary(this.SelectedProcess);
                };
            }

            if (persistentRuleStore != null)
            {
                persistentRuleStore.Changed += (_, _) => TaskSafety.FireAndForget(
                    this.ReloadSummaryRulesAsync(),
                    ex => this.Logger.LogWarning(ex, "Could not reload rules for the list summary"));
                TaskSafety.FireAndForget(
                    this.ReloadSummaryRulesAsync(),
                    ex => this.Logger.LogWarning(ex, "Could not load rules for the list summary"));
            }

            // Subscribe to topology detection events
            this.cpuTopologyService.TopologyDetected += this.OnTopologyDetected;

            // Subscribe to system tray events
            this.systemTrayService.QuickApplyRequested += this.OnTrayQuickApplyRequested;

            this.searchRefreshCoordinator = new ThrottledRefreshCoordinator(
                TimeSpan.FromMilliseconds(300),
                this.ApplyFiltersOnUiAsync,
                ex => this.Logger.LogWarning(ex, "Search filter refresh failed"));

            this.filterRefreshCoordinator = new ThrottledRefreshCoordinator(
                TimeSpan.FromMilliseconds(100),
                this.ApplyFiltersOnUiAsync,
                ex => this.Logger.LogWarning(ex, "Filter refresh failed"));

            this.SetupRefreshTimer();
            this.SetupVirtualizedProcessService();
            // Note: InitializeAsync() will be called explicitly by MainWindow loading overlay
        }

        private void OnSettingsChanged(object? sender, ApplicationSettingsChangedEventArgs e)
        {
            this.IsAutomationMonitoringEnabled = e.NewSettings.EnableAutomationMonitoring;
            if (this.refreshTimer != null)
            {
                this.refreshTimer.Interval = Math.Clamp(e.NewSettings.PollingIntervalMs, 1000, 60000);
            }

            if (this.ioTimer != null)
            {
                this.ioTimer.Interval = Math.Clamp(e.NewSettings.IoRefreshIntervalMs, 1000, 10000);
            }

            if (!this.cpuAssignmentModeOverriddenByRule)
            {
                this.SetCpuAssignmentMode(e.NewSettings.DefaultCpuAssignmentMode, overriddenByRule: false);
            }
            this.SetUiRefreshEnabled(this.isProcessViewActive && !this.IsProcessListLocked);
            _ = InvokeOnUiAsync(this.UpdateListSummary);
        }

        public IReadOnlyList<ProcessPriorityClass> ContextMenuCpuPriorityActions { get; } =
        [
            ProcessPriorityClass.BelowNormal,
            ProcessPriorityClass.Normal,
            ProcessPriorityClass.AboveNormal,
            ProcessPriorityClass.High,
        ];

        public SelectedProcessSummaryViewModel SelectedProcessSummary { get; }

        // Who set the CPU Sets shown for the selected process, as far as ThreadPilot can tell.
        private enum CpuSetsSource
        {
            Other,
            GameBoost,
            Rule,
        }

        private static void OpenExecutableLocationInExplorer(string executablePath)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = $"/select,\"{executablePath}\"",
                UseShellExecute = true,
            };

            Process.Start(startInfo);
        }
    }
}
