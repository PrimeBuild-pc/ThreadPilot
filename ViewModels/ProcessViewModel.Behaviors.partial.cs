namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.ObjectModel;
    using System.ComponentModel;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Windows.Input;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Helpers;

    public partial class ProcessViewModel : BaseViewModel
    {
        private async Task ApplyFiltersOnUiAsync()
        {
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(this.FilterProcesses);
        }

        private void SetupVirtualizedProcessService()
        {
            // Configure virtualization settings
            this.virtualizedProcessService.Configuration.BatchSize = 50;
            this.virtualizedProcessService.Configuration.EnableBackgroundLoading = true;

            // Subscribe to events
            this.virtualizedProcessService.BackgroundBatchLoaded += this.OnBackgroundBatchLoaded;
        }

        private void OnBackgroundBatchLoaded(object? sender, ProcessBatchResult e)
        {
            this.Logger.LogDebug(
                "Background batch {BatchIndex} loaded with {ProcessCount} processes",
                e.BatchIndex, e.Processes.Count);
        }

        public override async Task InitializeAsync()
        {
            try
            {
                // Update status on UI thread
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_InitializingCpuTopologyAndPower", "Initializing CPU topology and power plans..."));
                });
                System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: Starting initialization");

                // Initialize CPU topology
                System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: About to detect CPU topology");
                await this.cpuTopologyService.DetectTopologyAsync();
                System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: CPU topology detection completed");

                // Initialize core masks service
                System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: About to initialize core masks");
                await this.coreMaskService.InitializeAsync();
                this.AvailableCoreMasks = this.coreMaskService.AvailableMasks;
                this.SelectedCoreMask = this.coreMaskService.DefaultMask;
                System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: Core masks initialized");

                // Load power plans
                System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: About to load power plans");
                await this.RefreshPowerPlansAsync();
                System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: Power plans loaded");

                // Load processes automatically only while automation monitoring is enabled.
                if (this.isProcessViewActive)
                {
                    System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: About to load processes automatically");
                    await this.LoadProcessesCommand.ExecuteAsync(null);
                }

                // Access process count on UI thread to avoid threading issues
                int processCount = 0;
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    processCount = this.Processes?.Count ?? 0;
                });
                System.Diagnostics.Debug.WriteLine($"ProcessViewModel.InitializeAsync: Processes loaded automatically, count: {processCount}");

                // Start refresh timer only while automation monitoring is enabled.
                if (this.isProcessViewActive)
                {
                    System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: Starting refresh timer");
                    this.refreshTimer?.Start();
                }
                System.Diagnostics.Debug.WriteLine("ProcessViewModel.InitializeAsync: Initialization completed successfully");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ProcessViewModel.InitializeAsync: Exception occurred: {ex.Message}");
                // Update status on UI thread
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_FailedToInitialize", "Failed to initialize: {0}", ex.Message), false);
                });
            }
        }

        private async Task RefreshPowerPlansAsync()
        {
            try
            {
                var plans = await this.powerPlanService.GetPowerPlansAsync();
                var activePlan = plans.FirstOrDefault(plan => plan.IsActive);

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.PowerPlans.Clear();
                    foreach (var plan in plans)
                    {
                        plan.IsActive = plan.Guid == activePlan?.Guid;
                        this.PowerPlans.Add(plan);
                    }

                    this.SelectedPowerPlan = this.PowerPlans.FirstOrDefault(p => p.Guid == activePlan?.Guid);
                });
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_FailedToLoadPowerPlans", "Failed to load power plans: {0}", ex.Message), false);
                });
            }
        }

        partial void OnSelectedProcessChanged(ProcessModel? value)
        {
            this.CpuSetDiagnosticText = string.Empty;
            this.ApplyResultText = string.Empty;
            this.IsRuleFlowOpen = false;
            this.SetCpuAssignmentMode(
                this.settingsService?.Settings.DefaultCpuAssignmentMode ?? CpuAssignmentMode.Automatic,
                overriddenByRule: false);
            this.UpdateSelectedProcessSummary(value);

            if (value != null && CpuTopology != null)
            {
                this.HasPendingAffinityEdits = false;
                this.UpdateAffinityDisplayState();
                // Immediately fetch and display real-time process information
                TaskSafety.FireAndForget(HandleSelectedProcessChangedAsync(value), ex =>
                {
                    this.Logger.LogWarning(ex, "Failed while handling selected process change for {ProcessName}", value.Name);
                });
            }
            else if (value == null)
            {
                // Clear selection
                this.ClearProcessSelection();
            }

            // Update system tray context menu
            this.systemTrayService.UpdateContextMenu(value?.Name, value != null);
            this.UpdatePendingChanges();
        }

        partial void OnSelectedCpuAssignmentModeChanged(CpuAssignmentMode value)
        {
            if (!this.suppressCpuAssignmentModeChanges && this.SelectedProcess != null)
            {
                this.HasPendingAffinityEdits = true;
                this.cpuAssignmentModeOverriddenByRule = true;
            }
        }

        private async Task<(CpuAssignmentMode Mode, bool FromRule)> ResolveCpuAssignmentModeAsync(ProcessModel process)
        {
            var defaultMode = this.settingsService?.Settings.DefaultCpuAssignmentMode ?? CpuAssignmentMode.Automatic;
            if (this.persistentRuleStore == null || this.persistentRuleMatcher == null)
            {
                return (defaultMode, false);
            }

            try
            {
                var rules = await this.persistentRuleStore.LoadAsync().ConfigureAwait(false);
                var rule = PersistentRuleResolution.MatchInApplyOrder(rules, process, this.persistentRuleMatcher).LastOrDefault(candidate => candidate.ApplyAffinityOnStart);
                return rule == null ? (defaultMode, false) : (rule.CpuAssignmentMode, true);
            }
            catch (Exception ex)
            {
                this.Logger.LogDebug(ex, "Could not resolve saved CPU assignment mode for {ProcessName}", process.Name);
                return (defaultMode, false);
            }
        }

        private void SetCpuAssignmentMode(CpuAssignmentMode mode, bool overriddenByRule)
        {
            this.suppressCpuAssignmentModeChanges = true;
            this.SelectedCpuAssignmentMode = Enum.IsDefined(mode) ? mode : CpuAssignmentMode.Automatic;
            this.suppressCpuAssignmentModeChanges = false;
            this.cpuAssignmentModeOverriddenByRule = overriddenByRule;
        }

        private void UpdateSelectedProcessSummary(ProcessModel? process)
        {
            TaskSafety.FireAndForget(
                this.UpdateSelectedProcessSummaryAsync(process),
                ex => this.Logger.LogWarning(ex, "Failed to update selected process summary"));
        }

        private Task UpdateSelectedProcessSummaryAsync(ProcessModel? process)
        {
            return this.SelectedProcessSummary.UpdateAsync(process, this.StatusMessage, this.HasError);
        }

        private async Task HandleSelectedProcessChangedAsync(ProcessModel value)
        {
            try
            {
                // First check if the process is still running
                bool isStillRunning = await this.processService.IsProcessStillRunning(value);
                if (!isStillRunning)
                {
                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        this.SetStatus(Helpers.UiText.Text("Msg_Process_ProcessPidHasTerminated", "Process {0} (PID: {1}) has terminated", value.Name, value.ProcessId), false);
                        this.SelectedProcess = null;
                        this.ClearProcessSelection();
                    });
                    return;
                }

                // Refresh process info to get current state from OS
                await this.processService.RefreshProcessInfo(value);
                var assignment = await this.ResolveCpuAssignmentModeAsync(value);
                var cpuSetIndexes = await this.processService.GetCpuAssignmentLogicalProcessorIndexesAsync(
                    value,
                    CpuAssignmentMode.CpuSets);
                IReadOnlyList<int>? softAssignmentIndexes;
                var cpuSetsSource = CpuSetsSource.Other;
                if (cpuSetIndexes is { Count: > 0 })
                {
                    assignment = (CpuAssignmentMode.CpuSets, assignment.FromRule && assignment.Mode == CpuAssignmentMode.CpuSets);
                    softAssignmentIndexes = cpuSetIndexes;
                    if (this.gameSessionService?.HasAppliedCpuSets(value.ProcessId) == true)
                    {
                        cpuSetsSource = CpuSetsSource.GameBoost;
                    }
                    else if (assignment.FromRule)
                    {
                        cpuSetsSource = CpuSetsSource.Rule;
                    }
                }
                else
                {
                    softAssignmentIndexes = assignment.Mode == CpuAssignmentMode.IdealProcessor
                        ? await this.processService.GetCpuAssignmentLogicalProcessorIndexesAsync(value, assignment.Mode)
                        : null;
                }

                // Update UI on main thread with fresh data
                await InvokeOnUiAsync(() =>
                {
                    if (!ReferenceEquals(this.SelectedProcess, value))
                    {
                        return;
                    }

                    this.SetCpuAssignmentMode(assignment.Mode, assignment.FromRule);
                    if (softAssignmentIndexes is { Count: > 0 })
                    {
                        this.UpdateCoreSelections(softAssignmentIndexes, assignment.Mode, cpuSetsSource: cpuSetsSource);
                    }
                    else
                    {
                        // An empty list (not null) means Windows answered: the process has no CPU Sets of its own.
                        this.UpdateCoreSelections(
                            value.ProcessorAffinity,
                            note: cpuSetIndexes is { Count: 0 } ? this.UiText("ProcessView_NoCpuSetsNote", "no CPU Sets, Windows picks the cores") : null);
                    }

                    this.UpdateAffinityDisplayState();
                    value.ForceNotifyProcessorAffinityChanged();

                    // Update priority display - trigger property change to refresh ComboBox
                    this.OnPropertyChanged(nameof(this.SelectedProcess));

                    // Update feature states from the selected process
                    this.IsIdleServerDisabled = value.IsIdleServerDisabled;
                    this.IsRegistryPriorityEnabled = value.IsRegistryPriorityEnabled;

                    // BUG FIX: Update status without setting busy state for process selection
                    this.SetStatus(
                        Helpers.UiText.Text("Msg_Process_SelectedProcessPid", "Selected process: {0} (PID: {1}) -", value.Name, value.ProcessId) + " " +
                            Helpers.UiText.Text("Msg_Process_PriorityAffinityX", "Priority: {0}, Affinity: 0x{1:X}", value.Priority, value.ProcessorAffinity), false);
                });
                if (ReferenceEquals(this.SelectedProcess, value))
                {
                    // Keep this second update for refreshed process fields and the latest operation message.
                    this.UpdateSelectedProcessSummary(value);
                }

                // Load current power plan association if available
                await this.LoadProcessPowerPlanAssociation(value);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("terminated") || ex.Message.Contains("exited") || ex.Message.Contains("no longer exists"))
            {
                // Process has terminated
                this.Logger.LogInformation("Process {ProcessName} (PID: {ProcessId}) has terminated", value.Name, value.ProcessId);
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_ProcessPidHasTerminated", "Process {0} (PID: {1}) has terminated", value.Name, value.ProcessId), false);
                    this.SelectedProcess = null;
                    this.ClearProcessSelection();
                });
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Failed to refresh process info for {ProcessName}", value.Name);
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_WarningCouldNotAccessProcess", "Warning: Could not access process {0} - it may have terminated or require elevated privileges", value.Name), false);
                });
                if (ReferenceEquals(this.SelectedProcess, value))
                {
                    this.UpdateSelectedProcessSummary(value);
                }
            }
        }

        private void OnTrayQuickApplyRequested(object? sender, EventArgs e)
        {
            TaskSafety.FireAndForget(this.OnTrayQuickApplyRequestedAsync(), ex =>
            {
                this.Logger.LogWarning(ex, "Quick apply request failed");
            });
        }

        private async Task OnTrayQuickApplyRequestedAsync()
        {
            try
            {
                // Marshal UI operations to the UI thread to prevent cross-thread access exceptions
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
                {
                    await this.QuickApplyAffinityAndPowerPlanCommand.ExecuteAsync(null);
                    this.systemTrayService.ShowBalloonTip(
                        "ThreadPilot",
                        Helpers.UiText.Text("Msg_Process_PendingSettingsAppliedTo", "Pending settings applied to {0}", this.SelectedProcess?.Name ?? "selected process"), 2000);
                });
            }
            catch (Exception ex)
            {
                // Marshal UI operations to the UI thread to prevent cross-thread access exceptions
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.systemTrayService.ShowBalloonTip(
                        Helpers.UiText.Text("Msg_Process_ThreadpilotError", "ThreadPilot Error"),
                        Helpers.UiText.Text("Msg_Process_FailedToApplyPendingSettings", "Failed to apply pending settings: {0}", ex.Message), 3000);
                });
            }
        }

        private void OnTopologyDetected(object? sender, CpuTopologyDetectedEventArgs e)
        {
            // Ensure all UI updates happen on the dispatcher thread
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                this.CpuTopology = e.Topology;
                this.IsTopologyDetectionSuccessful = e.DetectionSuccessful;

                if (e.DetectionSuccessful)
                {
                    this.TopologyStatus = $"Detected: {e.Topology.TotalLogicalCores} logical CPUs, " +
                                   $"{e.Topology.TotalPhysicalCores} physical CPUs";
                    this.AreAdvancedFeaturesAvailable = e.Topology.HasIntelHybrid || e.Topology.HasAmdCcd || e.Topology.HasHyperThreading;
                }
                else
                {
                    this.TopologyStatus = $"Detection failed: {e.ErrorMessage ?? "Unknown error"}";
                    this.AreAdvancedFeaturesAvailable = false;
                }

                this.UpdateCpuCores();
                this.UpdateAffinityPresets();
                this.UpdateHyperThreadingStatus();
            });
        }

        private void UpdateCpuCores()
        {
            if (this.CpuTopology == null)
            {
                return;
            }

            this.CpuCores.Clear();
            foreach (var core in this.CpuTopology.LogicalCores)
            {
                core.PropertyChanged -= this.OnCorePropertyChanged;
                core.PropertyChanged += this.OnCorePropertyChanged;
                this.CpuCores.Add(core);
            }
        }

        private void OnCorePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            // Note: Advanced CPU Affinity cores are now read-only (ProcessView.xaml has IsHitTestVisible="False")
            // This event handler is kept for compatibility but should not be triggered
            // Core modifications are done exclusively through the Core Mask tab
            if (this.suppressCoreSelectionEvents)
            {
                return;
            }

            this.Logger.LogDebug("Core property changed but cores are read-only - no action taken");
        }

        private void UpdateHyperThreadingStatus()
        {
            if (this.CpuTopology == null)
            {
                this.HyperThreadingStatusText = Helpers.UiText.Text("Msg_Process_MultiThreadingUnknown", "Multi-Threading: Unknown");
                this.IsHyperThreadingActive = false;
                return;
            }

            // Determine if hyperthreading/SMT is present and active
            bool hasMultiThreading = this.CpuTopology.HasHyperThreading;
            this.IsHyperThreadingActive = hasMultiThreading;

            // Determine the appropriate technology name based on CPU vendor
            string technologyName = "Multi-Threading";
            if (this.CpuTopology.CpuBrand.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            {
                technologyName = "Hyper-Threading";
            }
            else if (this.CpuTopology.CpuBrand.Contains("AMD", StringComparison.OrdinalIgnoreCase))
            {
                technologyName = "SMT";
            }

            // Set the status text
            string status = hasMultiThreading ? "Active" : "Not Available";
            this.HyperThreadingStatusText = $"{technologyName}: {status}";

            this.Logger.LogInformation(
                "Updated hyperthreading status: {StatusText} (Active: {IsActive})",
                this.HyperThreadingStatusText, this.IsHyperThreadingActive);
        }

        private void UpdateAffinityPresets()
        {
            this.AffinityPresets.Clear();
            var presets = this.cpuTopologyService.GetAffinityPresets();
            foreach (var preset in presets)
            {
                this.AffinityPresets.Add(preset);
            }
        }

        private void UpdateCoreSelections(long affinityMask, bool forceSync = false, string? note = null)
        {
            this.currentSoftCpuAssignmentText = null;
            this.currentAffinityNote = note;
            this.UpdateCoreSelections(
                core => (affinityMask & core.AffinityMask) != 0,
                $"affinity mask 0x{affinityMask:X}",
                forceSync);
        }

        private void UpdateCoreSelections(
            IReadOnlyCollection<int> logicalProcessorIndexes,
            CpuAssignmentMode mode,
            bool forceSync = false,
            CpuSetsSource cpuSetsSource = CpuSetsSource.Other)
        {
            var selectedIndexes = logicalProcessorIndexes.ToHashSet();
            var cpus = string.Join(", ", selectedIndexes.OrderBy(index => index));
            this.currentAffinityNote = null;
            this.currentSoftCpuAssignmentText = mode == CpuAssignmentMode.CpuSets
                ? string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    this.UiText("ProcessView_CurrentCpuSets", "Current CPU Sets: CPU {0} ({1})"),
                    cpus,
                    cpuSetsSource switch
                    {
                        CpuSetsSource.GameBoost => this.UiText("ProcessView_CpuSetsFromGameBoost", "set by Game Boost while the game runs"),
                        CpuSetsSource.Rule => this.UiText("ProcessView_CpuSetsFromRule", "from your saved rule"),
                        _ => this.UiText("ProcessView_CpuSetsFromOther", "set by hand, by the app itself or by another tool"),
                    })
                : string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    this.UiText("ProcessView_CurrentIdealProcessors", "Current ideal processors: CPU {0}"),
                    cpus);
            this.UpdateCoreSelections(
                core => selectedIndexes.Contains(core.LogicalCoreId),
                this.currentSoftCpuAssignmentText,
                forceSync);
        }

        private void UpdateCoreSelections(
            Func<CpuCoreModel, bool> isSelected,
            string source,
            bool forceSync)
        {
            if (this.CpuTopology == null || this.CpuCores.Count == 0)
            {
                this.Logger.LogWarning(
                    "Cannot update core selections: CpuTopology={CpuTopology}, CpuCores.Count={CpuCoresCount}",
                    this.CpuTopology != null, this.CpuCores.Count);
                return;
            }

            if (this.HasPendingAffinityEdits && !forceSync)
            {
                this.Logger.LogDebug("Skipping affinity sync because user edits are pending");
                return;
            }

            try
            {
                this.suppressCoreSelectionEvents = true;

                foreach (var core in this.CpuCores)
                {
                    core.IsSelected = isSelected(core);
                }
            }
            finally
            {
                this.suppressCoreSelectionEvents = false;
            }

            var selectedCoreIds = this.CpuCores.Where(c => c.IsSelected).Select(c => c.LogicalCoreId).OrderBy(id => id).ToList();
            this.Logger.LogInformation(
                "Updated core selections from {Source}: selected {SelectedCount}/{TotalCores} cores: [{CoreIds}]",
                source, selectedCoreIds.Count, this.CpuCores.Count, string.Join(", ", selectedCoreIds));

            if (forceSync)
            {
                this.HasPendingAffinityEdits = false;
            }

            this.UpdateAffinityDisplayState();
            this.SyncCoreMaskPickerToDisplayedCores();
        }

        private long CalculateAffinityMask()
        {
            if (this.CpuTopology == null)
            {
                return 0;
            }

            var selectedCores = this.CpuCores.Where(core => core.IsSelected);

            // Note: Removed hyperthreading filtering - user can manually select desired cores
            // All selected cores (including HT siblings) are now included in the affinity mask

            return selectedCores.Aggregate(0L, (mask, core) => mask | core.AffinityMask);
        }

        private List<bool> GetPendingCoreSelectionMask()
        {
            return this.CpuCores
                .OrderBy(core => core.LogicalCoreId)
                .Select(core => core.IsSelected)
                .ToList();
        }

        private static List<int> GetSelectedLogicalProcessorIndexes(IReadOnlyList<bool> selection) =>
            selection.Select((selected, index) => (selected, index))
                .Where(item => item.selected)
                .Select(item => item.index)
                .ToList();

        private void UpdateAffinityDisplayState()
        {
            var currentMask = this.SelectedProcess?.ProcessorAffinity;
            this.CurrentAffinityText = this.currentSoftCpuAssignmentText ?? (currentMask.HasValue
                ? (this.currentAffinityNote == null ? $"Current OS affinity: 0x{currentMask.Value:X}" : $"Current OS affinity: 0x{currentMask.Value:X} ({this.currentAffinityNote})")
                : Helpers.UiText.Text("Msg_Process_CurrentOsAffinityNoProcess", "Current OS affinity: no process selected"));

            if (this.SelectedProcess == null)
            {
                this.PendingAffinityText = Helpers.UiText.Text("Msg_Process_PendingCoreMaskNone", "Pending core mask: none");
                this.AffinityEditStateText = Helpers.UiText.Text("Msg_Process_SelectAProcessToView", "Select a process to view its current Windows affinity.");
                return;
            }

            if (!this.HasPendingAffinityEdits)
            {
                this.PendingAffinityText = Helpers.UiText.Text("Msg_Process_PendingCoreMaskNone", "Pending core mask: none");
                this.AffinityEditStateText = this.currentSoftCpuAssignmentText == null
                    ? Helpers.UiText.Text("Msg_Process_CurrentOsAffinityIsDisplayed", "Current OS affinity is displayed. Select a core mask to stage a change.")
                    : Helpers.UiText.Text("Msg_Process_CurrentSoftCpuAssignmentIs", "Current soft CPU assignment is displayed. Select a core mask to stage a change.");
                return;
            }

            var pendingMask = this.CalculateAffinityMask();
            this.PendingAffinityText = pendingMask > 0
                ? Helpers.UiText.Text("Msg_Process_PendingCoreMaskX", "Pending core mask: 0x{0:X}", pendingMask)
                : Helpers.UiText.Text("Msg_Process_PendingCoreMaskNoCores", "Pending core mask: no cores selected");
            this.AffinityEditStateText = Helpers.UiText.Text("Msg_Process_CpuSelectionStagedUseApply", "CPU selection staged. Use Apply to apply it.");
        }

        [RelayCommand]
        public async Task LoadMoreProcesses()
        {
            if (!this.ShouldRunProcessUiRefresh() || !this.IsVirtualizationEnabled || !this.HasMoreBatches || this.IsBusy)
            {
                return;
            }

            try
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_LoadingMoreProcessesBatch", "Loading more processes (batch {0})...", this.CurrentBatchIndex + 2));
                });

                var nextBatchIndex = this.CurrentBatchIndex + 1;
                var batch = await this.virtualizedProcessService.LoadProcessBatchAsync(nextBatchIndex, this.ShowActiveApplicationsOnly);

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    // Add new processes to existing collection
                    foreach (var process in batch.Processes)
                    {
                        this.Processes.Add(process);
                    }

                    this.CurrentBatchIndex = batch.BatchIndex;
                    this.TotalBatches = batch.TotalBatches;
                    this.HasMoreBatches = batch.HasMoreBatches;
                    this.TotalProcessCount = batch.TotalProcessCount;

                    this.FilterProcesses();

                    // BUG FIX: Ensure loading state is properly cleared
                    this.ClearStatus();
                    this.LoadingStatusText = string.Empty;
                });

                await this.PreloadNextBatchIfAllowedAsync(this.CurrentBatchIndex);
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    // BUG FIX: Ensure loading state is cleared even on error
                    this.LoadingStatusText = string.Empty;
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_ErrorLoadingMoreProcesses", "Error loading more processes: {0}", ex.Message), false);
                });
            }
        }

        [RelayCommand]
        public async Task LoadProcesses()
        {
            if (!this.ShouldRunProcessUiRefresh())
            {
                return;
            }

            try
            {
                System.Diagnostics.Debug.WriteLine($"LoadProcesses: Starting, ShowActiveApplicationsOnly={this.ShowActiveApplicationsOnly}");

                // PERFORMANCE IMPROVEMENT: Progressive loading with status updates
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.LoadingStatusText = this.ShowActiveApplicationsOnly ? Helpers.UiText.Text("Msg_Process_LoadingActiveApplications", "Loading active applications...") : Helpers.UiText.Text("Msg_Process_LoadingProcesses", "Loading processes...");
                    this.SetStatus(this.LoadingStatusText);
                });

                ObservableCollection<ProcessModel> newProcesses;

                // VIRTUALIZATION ENHANCEMENT: Use virtualized loading for large process lists
                if (this.IsVirtualizationEnabled)
                {
                    System.Diagnostics.Debug.WriteLine("LoadProcesses: Using virtualized loading");
                    await this.virtualizedProcessService.InitializeAsync();

                    var totalCount = await this.virtualizedProcessService.GetTotalProcessCountAsync(this.ShowActiveApplicationsOnly);
                    if (totalCount > this.virtualizedProcessService.Configuration.BatchSize)
                    {
                        // Load first batch only
                        var batch = await this.virtualizedProcessService.LoadProcessBatchAsync(0, this.ShowActiveApplicationsOnly);
                        newProcesses = new ObservableCollection<ProcessModel>(batch.Processes);

                        // Update virtualization state
                        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            this.CurrentBatchIndex = batch.BatchIndex;
                            this.TotalBatches = batch.TotalBatches;
                            this.HasMoreBatches = batch.HasMoreBatches;
                            this.TotalProcessCount = batch.TotalProcessCount;
                        });

                        await this.PreloadNextBatchIfAllowedAsync(0);
                    }
                    else
                    {
                        // Small list, load all processes normally
                        newProcesses = this.ShowActiveApplicationsOnly
                            ? await this.processService.GetActiveApplicationsAsync()
                            : await this.processService.GetProcessesAsync();
                    }
                }
                else
                {
                    // Traditional loading
                    if (this.ShowActiveApplicationsOnly)
                    {
                        System.Diagnostics.Debug.WriteLine("LoadProcesses: Getting active applications");
                        newProcesses = await this.processService.GetActiveApplicationsAsync();
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine("LoadProcesses: Getting all processes");
                        newProcesses = await this.processService.GetProcessesAsync();
                    }
                }

                // Update UI on the UI thread
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.Processes = newProcesses;
                    System.Diagnostics.Debug.WriteLine($"LoadProcesses: Retrieved {this.Processes?.Count ?? 0} processes");
                    this.FilterProcesses();
                    System.Diagnostics.Debug.WriteLine($"LoadProcesses: After filtering, {this.FilteredProcesses?.Count ?? 0} processes visible");

                    // BUG FIX: Ensure loading state is properly cleared
                    this.ClearStatus();
                    this.LoadingStatusText = string.Empty;
                });

                System.Diagnostics.Debug.WriteLine("LoadProcesses: Completed successfully");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadProcesses: Exception occurred: {ex.Message}");
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    // BUG FIX: Ensure loading state is cleared even on error
                    this.LoadingStatusText = string.Empty;
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_ErrorLoadingProcesses", "Error loading processes: {0}", ex.Message), false);
                });
            }
        }

        [RelayCommand]
        private async Task RefreshProcesses()
        {
            if (!this.ShouldRunProcessUiRefresh())
            {
                return;
            }

            if (this.IsBusy || Interlocked.Exchange(ref this.isRefreshProcessesInProgress, 1) == 1)
            {
                return;
            }

            try
            {
                var selectedProcessId = this.SelectedProcess?.ProcessId;

                var currentProcesses = this.ShowActiveApplicationsOnly
                    ? await this.processService.GetActiveApplicationsAsync()
                    : await this.processService.GetProcessesAsync();

                if (this.processIoSampler != null)
                {
                    var onlyStarted = await Task.Run(() =>
                    {
                        this.UpdateIoSampling();
                        return this.processIoSampler.Apply(currentProcesses);
                    });
                    if (onlyStarted)
                    {
                        TaskSafety.FireAndForget(
                            this.RefreshForFirstRatesAsync(),
                            ex => this.Logger.LogDebug(ex, "Early refresh for the first disk and network rates failed"));
                    }
                }

                await InvokeOnUiAsync(() =>
                {
                    var deltaResult = ProcessListDeltaUpdater.ApplyDelta(
                        this.Processes,
                        currentProcesses,
                        selectedProcessId);

                    // A refresh brings in every process, so no batch is left to load.
                    this.HasMoreBatches = false;

                    this.FilterProcesses();

                    if (deltaResult.SelectedProcess != null)
                    {
                        var processToSelect = this.FilteredProcesses.FirstOrDefault(
                            p => p.ProcessId == deltaResult.SelectedProcess.ProcessId);
                        if (processToSelect != null)
                        {
                            this.SelectedProcess = processToSelect;
                        }
                    }
                    else if (deltaResult.SelectedProcessTerminated)
                    {
                        this.SelectedProcess = null;
                        this.ClearProcessSelection();
                    }
                });
            }
            catch (Exception ex)
            {
                await InvokeOnUiAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_ErrorRefreshingProcesses", "Error refreshing processes: {0}", ex.Message), false);
                });
            }
            finally
            {
                Interlocked.Exchange(ref this.isRefreshProcessesInProgress, 0);
            }
        }

        // Disk and network have their own clock: they cost one kernel snapshot, not a whole list refresh.
        private async Task RefreshIoRatesAsync()
        {
            if (Interlocked.Exchange(ref this.isRefreshIoInProgress, 1) == 1)
            {
                return;
            }

            try
            {
                ProcessModel[] shown = [];
                await InvokeOnUiAsync(() => shown = this.Processes.ToArray());
                if (shown.Length > 0 && this.ShouldRunProcessUiRefresh())
                {
                    this.processIoSampler?.Apply(shown);
                }
            }
            catch (Exception ex)
            {
                this.Logger.LogDebug(ex, "Disk and network rate refresh failed");
            }
            finally
            {
                Interlocked.Exchange(ref this.isRefreshIoInProgress, 0);
            }
        }

        // A rate needs two readings: the second one does not wait for the refresh interval, which can be a minute.
        private async Task RefreshForFirstRatesAsync()
        {
            await Task.Delay(FirstRatesDelay);
            await InvokeOnUiAsync(() => this.RefreshProcessesCommand.ExecuteAsync(null));
        }

        [RelayCommand]
        private async Task SetAffinity()
        {
            var selectedProcess = this.SelectedProcess;
            if (selectedProcess == null)
            {
                return;
            }

            await this.ApplyAffinityToProcessAsync(selectedProcess, "Manual Process tab CPU selection");
        }

        [RelayCommand]
        private async Task ApplyContextAffinity(ProcessModel? process)
        {
            if (process == null)
            {
                return;
            }

            if (!ReferenceEquals(this.SelectedProcess, process))
            {
                this.SelectedProcess = process;
            }

            await this.ApplyAffinityToProcessAsync(process, "Manual Process tab context menu CPU selection");
        }

        [RelayCommand]
        private async Task SaveCurrentSettingsAsRule(ProcessModel? process)
        {
            var targetProcess = process ?? this.SelectedProcess;
            if (targetProcess == null)
            {
                return;
            }

            if (this.processRuleCreationService == null)
            {
                this.SetContextError(Helpers.UiText.Text("Msg_Process_PersistentRulesAreUnavailable", "Persistent rules are unavailable."));
                await this.UpdateSelectedProcessSummaryAsync(targetProcess);
                return;
            }

            if (!ReferenceEquals(this.SelectedProcess, targetProcess))
            {
                this.SelectedProcess = targetProcess;
            }

            await this.UpdateSelectedProcessSummaryAsync(targetProcess);

            // Capture what the core checkboxes currently show, not only staged edits: soft modes
            // (CPU Sets / Ideal Processor) leave ProcessorAffinity untouched, so falling back to it
            // saved a rule pinned to every CPU - a rule that does nothing when applied.
            var currentCoreSelection = this.CpuCores.Count > 0
                ? this.GetPendingCoreSelectionMask()
                : null;
            var result = await this.processRuleCreationService.SaveCurrentSettingsAsRuleAsync(
                targetProcess,
                currentCoreSelection,
                this.SelectedProcessSummary.MemoryPriority,
                this.SelectedCpuAssignmentMode,
                this.SelectedProcessSummary.IoPriority,
                this.IsIdleServerDisabled,
                this.SelectedProcessSummary.EfficiencyMode);

            this.ApplyRuleCreationResultStatus(result);
            await this.LogUserActionAsync(
                result.Success ? "PersistentRuleSaved" : "PersistentRuleSaveFailed",
                result.UserMessage,
                $"Process: {targetProcess.Name}, PID: {targetProcess.ProcessId}");
            await this.UpdateSelectedProcessSummaryAsync(targetProcess);
        }

        [RelayCommand]
        private async Task ApplyAffinityAndSaveAsRule(ProcessModel? process)
        {
            if (process == null)
            {
                return;
            }

            if (this.processRuleCreationService == null)
            {
                this.SetContextError(Helpers.UiText.Text("Msg_Process_PersistentRulesAreUnavailable", "Persistent rules are unavailable."));
                await this.UpdateSelectedProcessSummaryAsync(process);
                return;
            }

            if (!ReferenceEquals(this.SelectedProcess, process))
            {
                this.SelectedProcess = process;
            }

            var pendingSelection = this.GetPendingCoreSelectionMask();
            var applyResult = await this.processAffinityApplyCoordinator.ApplyCoreSelectionAsync(
                process,
                pendingSelection,
                "Manual Process tab context menu CPU selection",
                this.SelectedCpuAssignmentMode);

            if (!applyResult.Success)
            {
                this.SetContextError(applyResult.Message);
                await this.LogUserActionAsync(
                    "ProcessCpuAssignmentFailed",
                    applyResult.Message,
                    $"Process: {process.Name}, PID: {process.ProcessId}, RequestedMode: {applyResult.RequestedMode}, EffectiveMode: {applyResult.EffectiveMode}, RequestedMask: 0x{applyResult.RequestedMask:X}");
                await this.UpdateSelectedProcessSummaryAsync(process);
                return;
            }

            if (applyResult.EffectiveMode == CpuAssignmentMode.AffinityMask)
            {
                this.UpdateCoreSelections(process.ProcessorAffinity, true);
            }
            else
            {
                this.UpdateCoreSelections(
                    GetSelectedLogicalProcessorIndexes(pendingSelection),
                    applyResult.EffectiveMode,
                    true);
            }

            process.ForceNotifyProcessorAffinityChanged();
            this.OnPropertyChanged(nameof(this.SelectedProcess));
            this.HasPendingAffinityEdits = false;
            this.UpdateAffinityDisplayState();

            // Refresh first, then pass what the process actually has: this used to save nulls, and
            // a rule saved through this menu item lost the memory and I/O priority of the rule it
            // replaced. The service merges rather than overwrites now, but sending the real values
            // is what makes this item a full snapshot rather than an affinity-only one.
            await this.UpdateSelectedProcessSummaryAsync(process);
            var saveResult = await this.processRuleCreationService.SaveCurrentSettingsAsRuleAsync(
                process,
                pendingSelection,
                this.SelectedProcessSummary.MemoryPriority,
                cpuAssignmentMode: this.SelectedCpuAssignmentMode,
                currentIoPriority: this.SelectedProcessSummary.IoPriority,
                preventSystemSleepWhileRunning: this.IsIdleServerDisabled,
                currentEfficiencyMode: this.SelectedProcessSummary.EfficiencyMode);

            this.ApplyRuleCreationResultStatus(saveResult);
            await this.LogUserActionAsync(
                saveResult.Success ? "PersistentRuleSaved" : "PersistentRuleSaveFailed",
                saveResult.UserMessage,
                $"Process: {process.Name}, PID: {process.ProcessId}");
            await this.UpdateSelectedProcessSummaryAsync(process);
        }

        [RelayCommand]
        private async Task DeleteSavedRule(ProcessModel? process)
        {
            var targetProcess = process ?? this.SelectedProcess;
            if (targetProcess == null)
            {
                return;
            }

            if (this.processRuleCreationService == null)
            {
                this.SetContextError(Helpers.UiText.Text("Msg_Process_PersistentRulesAreUnavailable", "Persistent rules are unavailable."));
                return;
            }

            if (!ReferenceEquals(this.SelectedProcess, targetProcess))
            {
                this.SelectedProcess = targetProcess;
            }

            var result = await this.processRuleCreationService.DeleteRuleAsync(targetProcess);

            this.ApplyRuleCreationResultStatus(result);
            await this.LogUserActionAsync(
                result.Success ? "PersistentRuleDeleted" : "PersistentRuleDeleteFailed",
                result.UserMessage,
                $"Process: {targetProcess.Name}, PID: {targetProcess.ProcessId}");
            await this.UpdateSelectedProcessSummaryAsync(targetProcess);
        }

        private void ApplyRuleCreationResultStatus(ProcessRuleCreationResult result)
        {
            if (result.Success)
            {
                this.SetStatus(result.UserMessage, false);
                return;
            }

            this.SetContextError(string.IsNullOrWhiteSpace(result.UserMessage)
                ? ProcessRuleCreationService.NoCurrentSettingsMessage
                : result.UserMessage);
        }

        private async Task<bool> ApplyAffinityToProcessAsync(ProcessModel selectedProcess, string selectionReason)
        {
            try
            {
                var pendingSelection = this.GetPendingCoreSelectionMask();

                await InvokeOnUiAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_SettingAffinityFor", "Setting affinity for {0}...", selectedProcess.Name));
                });

                // Read before applying, so Undo can put the old cores back.
                var cpuSetsBefore = await this.processService.GetCpuAssignmentLogicalProcessorIndexesAsync(selectedProcess, CpuAssignmentMode.CpuSets);
                var undo = selectedProcess.ProcessorAffinity == 0
                    ? null
                    : ProcessUndoSnapshot.Capture(selectedProcess, affinity: selectedProcess.ProcessorAffinity, cpuSets: cpuSetsBefore);

                var result = await this.processAffinityApplyCoordinator.ApplyCoreSelectionAsync(
                    selectedProcess,
                    pendingSelection,
                    selectionReason,
                    this.SelectedCpuAssignmentMode);

                await InvokeOnUiAsync(() =>
                {
                    if (result.EffectiveMode == CpuAssignmentMode.AffinityMask)
                    {
                        this.UpdateCoreSelections(selectedProcess.ProcessorAffinity, true);
                    }

                    selectedProcess.ForceNotifyProcessorAffinityChanged();
                    this.OnPropertyChanged(nameof(this.SelectedProcess));

                    // A verification mismatch still changed something.
                    if (result.Success || result.FailureReason == AffinityApplyFailureReason.VerificationMismatch)
                    {
                        this.RememberPriority(undo);
                    }

                    if (result.Success)
                    {
                        if (result.EffectiveMode is CpuAssignmentMode.CpuSets or CpuAssignmentMode.IdealProcessor)
                        {
                            this.UpdateCoreSelections(
                                GetSelectedLogicalProcessorIndexes(pendingSelection),
                                result.EffectiveMode,
                                true);
                        }

                        this.HasPendingAffinityEdits = false;
                        this.UpdateAffinityDisplayState();
                        this.SetStatus(Helpers.UiText.Text("Msg_Process_CpuAssignmentAppliedSuccessfullyTo", "CPU assignment applied successfully to {0} using {1}.", selectedProcess.Name, result.EffectiveMode), false);
                        _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_CpuAssignmentApplied", "CPU assignment applied"), $"{selectedProcess.Name}: {result.EffectiveMode}", NotificationType.Success);
                    }
                    else if (result.FailureReason == AffinityApplyFailureReason.VerificationMismatch)
                    {
                        this.HasPendingAffinityEdits = false;
                        this.UpdateAffinityDisplayState();
                        this.SetStatus(result.Message, false);
                        _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_CpuAssignmentAdjusted", "CPU assignment adjusted"), result.Message, NotificationType.Warning);
                    }
                    else if (result.FailureReason == AffinityApplyFailureReason.ProcessTerminated)
                    {
                        this.SelectedProcess = null;
                        this.ClearProcessSelection();
                        this.SetCriticalStatus(result.Message);
                        _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_CpuAssignmentFailed", "CPU assignment failed"), result.Message, NotificationType.Warning);
                    }
                    else if (result.FailureReason == AffinityApplyFailureReason.AccessDenied)
                    {
                        this.SetCriticalStatus(result.Message);
                        _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_CpuAssignmentBlocked", "CPU assignment blocked"), result.Message, NotificationType.Warning);
                    }
                    else if (result.IsInvalidTopology || result.IsLegacyFallbackBlocked)
                    {
                        this.SetCriticalStatus(result.Message);
                        _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_CpuAssignmentBlocked", "CPU assignment blocked"), result.Message, NotificationType.Warning);
                    }
                    else
                    {
                        this.SetStatus(result.Message, false);
                        _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_CpuAssignmentError", "CPU assignment error"), result.Message, NotificationType.Error);
                    }
                });

                await this.LogUserActionAsync(
                    result.Success ? "ProcessCpuAssignmentApplied" : "ProcessCpuAssignmentFailed",
                    result.Message,
                    $"Process: {selectedProcess.Name}, PID: {selectedProcess.ProcessId}, RequestedMode: {result.RequestedMode}, EffectiveMode: {result.EffectiveMode}, Threads: {result.AppliedThreadCount}, RequestedMask: 0x{result.RequestedMask:X}, VerifiedMask: 0x{result.VerifiedMask:X}");
                await this.UpdateSelectedProcessSummaryAsync(selectedProcess);
                this.lastContextError = result.Success ? null : result.Message;
                return result.Success;
            }
            catch (Exception ex)
            {
                var friendly = ex.Message;
                _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_CpuAssignmentError", "CPU assignment error"), friendly, NotificationType.Error);
                await this.LogUserActionAsync(
                    "ProcessCpuAssignmentFailed",
                    friendly,
                    $"Process: {selectedProcess.Name}, PID: {selectedProcess.ProcessId}, Mode: {this.SelectedCpuAssignmentMode}");

                await InvokeOnUiAsync(() =>
                {
                    this.SetCriticalStatus(Helpers.UiText.Text("Msg_Process_ErrorApplyingCpuAssignment", "Error applying CPU assignment: {0}", friendly));
                });

                // Try to refresh process info even if setting failed, to show current state
                try
                {
                    if (this.SelectedProcess != null)
                    {
                        await this.processService.RefreshProcessInfo(this.SelectedProcess);
                    }

                    await InvokeOnUiAsync(() =>
                    {
                        if (this.SelectedProcess != null)
                        {
                            this.UpdateCoreSelections(this.SelectedProcess.ProcessorAffinity, true);
                            this.OnPropertyChanged(nameof(this.SelectedProcess));
                        }
                    });
                }
                catch
                {
                    // Process may have terminated
                }

                await this.UpdateSelectedProcessSummaryAsync(selectedProcess);
                this.lastContextError = friendly;
                return false;
            }
        }

        private static Task InvokeOnUiAsync(Action action)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                action();
                return Task.CompletedTask;
            }

            return dispatcher.InvokeAsync(action).Task;
        }

        private static Task InvokeOnUiAsync(Func<Task> action)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                return action();
            }

            return dispatcher.InvokeAsync(action).Task.Unwrap();
        }

        [RelayCommand]
        private async Task ApplyAffinityPreset(CpuAffinityPreset preset)
        {
            if (preset == null || !preset.IsAvailable || this.CpuTopology == null)
            {
                return;
            }

            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    this.suppressCoreSelectionEvents = true;

                    // Clear all selections first
                    foreach (var core in this.CpuCores)
                    {
                        core.IsSelected = false;
                    }

                    // Apply preset mask
                    foreach (var core in this.CpuCores)
                    {
                        core.IsSelected = (preset.AffinityMask & core.AffinityMask) != 0;
                    }

                    // Notify UI of changes
                    this.OnPropertyChanged(nameof(this.CpuCores));
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_AppliedPreset", "Applied preset: {0}", preset.Name));
                }
                finally
                {
                    this.suppressCoreSelectionEvents = false;
                }

                // Keep the preset as a pending selection; affinity changes require an explicit apply command.
                this.HasPendingAffinityEdits = true;
                this.UpdateAffinityDisplayState();
            });
        }


        // Was hunting for a TabControl in the visual tree and setting SelectedIndex; the window has
        // been a NavigationView for several versions, so the lookup returned null and the button did
        // nothing at all. Navigation belongs to the window, which already owns this exact pattern
        // for the Rules tab.
        [RelayCommand]
        private void CreateCustomMask()
        {
            this.OpenMasksRequested?.Invoke(this, EventArgs.Empty);
        }

        partial void OnSelectedCoreMaskChanged(CoreMask? oldValue, CoreMask? newValue)
        {
            if (this.suppressCoreMaskPickerSync || newValue == null)
            {
                return;
            }

            this.UpdateCoreSelectionsFromMask(newValue);
        }

        private void SyncCoreMaskPickerToDisplayedCores()
        {
            if (this.HasPendingAffinityEdits || this.CpuCores.Count == 0)
            {
                return;
            }

            var match = this.FindMaskMatchingDisplayedCores();
            this.SetDisplayedCoreMask(match);
            var cpuSetsAreActive = this.currentSoftCpuAssignmentText != null
                && this.SelectedCpuAssignmentMode == CpuAssignmentMode.CpuSets;
            this.CoreMaskPickerHint = match == null && cpuSetsAreActive && this.SelectedProcess != null
                ? this.UiText(
                    "ProcessView_CpuSetsNotAMask",
                    "CPU Sets are active. This is not the All Cores mask.")
                : string.Empty;
        }

        private CoreMask? FindMaskMatchingDisplayedCores()
        {
            if (this.SelectedCoreMask != null && this.MaskMatchesDisplayedCores(this.SelectedCoreMask))
            {
                return this.SelectedCoreMask;
            }

            return this.AvailableCoreMasks.FirstOrDefault(this.MaskMatchesDisplayedCores);
        }

        private bool MaskMatchesDisplayedCores(CoreMask mask)
        {
            if (mask.BoolMask.Count == 0)
            {
                return false;
            }

            foreach (var core in this.CpuCores)
            {
                if (core.LogicalCoreId < 0 || core.LogicalCoreId >= mask.BoolMask.Count)
                {
                    return false;
                }

                if (core.IsSelected != mask.BoolMask[core.LogicalCoreId])
                {
                    return false;
                }
            }

            return true;
        }

        private void SetDisplayedCoreMask(CoreMask? mask)
        {
            if (ReferenceEquals(this.SelectedCoreMask, mask))
            {
                return;
            }

            this.suppressCoreMaskPickerSync = true;
            try
            {
                this.SelectedCoreMask = mask;
            }
            finally
            {
                this.suppressCoreMaskPickerSync = false;
            }
        }

        private void UpdateCoreSelectionsFromMask(CoreMask mask)
        {
            if (mask == null || this.CpuCores.Count == 0)
            {
                return;
            }

            try
            {
                this.suppressCoreSelectionEvents = true;

                for (int i = 0; i < this.CpuCores.Count && i < mask.BoolMask.Count; i++)
                {
                    this.CpuCores[i].IsSelected = mask.BoolMask[i];
                }

                this.OnPropertyChanged(nameof(this.CpuCores));
                this.HasPendingAffinityEdits = this.SelectedProcess != null;
                this.UpdateAffinityDisplayState();
            }
            finally
            {
                this.suppressCoreSelectionEvents = false;
            }
        }


        [RelayCommand]
        private async Task QuickApplyAffinityAndPowerPlan()
        {
            var selectedProcess = this.SelectedProcess;
            if (selectedProcess == null)
            {
                return;
            }

            try
            {
                var affinityModeChangedOsAffinity = false;

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_ApplyingPendingSettingsTo", "Applying pending settings to {0}...", selectedProcess.Name));
                });

                // Apply CPU affinity
                var pendingSelection = this.GetPendingCoreSelectionMask();
                if (pendingSelection.Any(selected => selected))
                {
                    var result = await this.processAffinityApplyCoordinator.ApplyCoreSelectionAsync(
                        selectedProcess,
                        pendingSelection,
                        "Manual Process tab quick apply CPU selection",
                        this.SelectedCpuAssignmentMode);
                    if (!result.Success)
                    {
                        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            if (result.EffectiveMode == CpuAssignmentMode.AffinityMask)
                            {
                                this.UpdateCoreSelections(selectedProcess.ProcessorAffinity, true);
                            }

                            selectedProcess.ForceNotifyProcessorAffinityChanged();
                            this.OnPropertyChanged(nameof(this.SelectedProcess));
                            this.SetStatus(result.Message, false);
                        });
                        return;
                    }

                    if (result.EffectiveMode is CpuAssignmentMode.CpuSets or CpuAssignmentMode.IdealProcessor)
                    {
                        this.UpdateCoreSelections(
                            GetSelectedLogicalProcessorIndexes(pendingSelection),
                            result.EffectiveMode,
                            true);
                    }

                    this.HasPendingAffinityEdits = false;
                    this.UpdateAffinityDisplayState();
                    affinityModeChangedOsAffinity = result.EffectiveMode == CpuAssignmentMode.AffinityMask;
                }

                // Apply power plan if selected
                if (this.SelectedPowerPlan != null)
                {
                    await this.powerPlanService.SetActivePowerPlan(this.SelectedPowerPlan);
                }

                await this.processService.RefreshProcessInfo(selectedProcess);

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (affinityModeChangedOsAffinity)
                    {
                        this.UpdateCoreSelections(selectedProcess.ProcessorAffinity, true);
                    }
                    else
                    {
                        this.UpdateAffinityDisplayState();
                    }

                    selectedProcess.ForceNotifyProcessorAffinityChanged();
                    this.OnPropertyChanged(nameof(this.SelectedProcess));
                });

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_PendingSettingsAppliedTo2", "Pending settings applied to {0}.", selectedProcess.Name), false);
                });
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_ErrorApplyingPendingSettings", "Error applying pending settings: {0}", ex.Message), false);
                });
            }
        }

        [RelayCommand]
        private async Task RefreshTopology()
        {
            try
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_RefreshingCpuTopology", "Refreshing CPU topology..."));
                });
                await this.cpuTopologyService.RefreshTopologyAsync();
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_ErrorRefreshingTopology", "Error refreshing topology: {0}", ex.Message), false);
                });
            }
        }

        [RelayCommand]
        private async Task SetPowerPlan()
        {
            if (this.SelectedPowerPlan == null)
            {
                return;
            }

            try
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_SettingPowerPlanTo", "Setting power plan to {0}...", this.SelectedPowerPlan.Name));
                });

                var success = await this.powerPlanService.SetActivePowerPlan(this.SelectedPowerPlan);

                await this.RefreshPowerPlansAsync();

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var activePlan = this.PowerPlans.FirstOrDefault(p => p.IsActive);
                    if (success && activePlan?.Guid == this.SelectedPowerPlan.Guid)
                    {
                        this.SetStatus(Helpers.UiText.Text("Msg_Process_PowerPlanSetSuccessfullyTo", "Power plan set successfully to {0}", this.SelectedPowerPlan.Name), false);
                    }
                    else
                    {
                        this.SetStatus(Helpers.UiText.Text("Msg_Process_PowerPlanChangeAttemptedCurrent", "Power plan change attempted - current plan: {0}", activePlan?.Name ?? "Unknown"), false);
                    }
                });
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_ErrorSettingPowerPlan", "Error setting power plan: {0}", ex.Message), false);
                });

                try
                {
                    await this.RefreshPowerPlansAsync();
                }
                catch
                {
                    // ignored
                }
            }
            finally
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(this.ClearStatus);
            }
        }

        [RelayCommand]
        private async Task SetPriority(ProcessPriorityClass priority)
        {
            var selectedProcess = this.SelectedProcess;
            if (selectedProcess == null)
            {
                return;
            }

            if (ProcessPriorityGuardrails.IsBlocked(priority))
            {
                var message = ProcessOperationUserMessages.RealtimePriorityBlocked;
                await InvokeOnUiAsync(() =>
                {
                    this.SetCriticalStatus(message);
                });
                _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityBlocked", "Priority blocked"), message, NotificationType.Warning);
                await this.LogUserActionAsync(
                    "ProcessPriorityBlocked",
                    message,
                    $"Process: {selectedProcess.Name}, PID: {selectedProcess.ProcessId}, Priority: {priority}");
                return;
            }

            try
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_SettingPriorityForTo", "Setting priority for {0} to {1}...", selectedProcess.Name, priority));
                });

                // Apply the priority change
                await this.processService.SetProcessPriority(selectedProcess, priority, ProcessPriorityWriteSource.ManualUiAction);

                // Immediately refresh the process to get the actual system state
                await this.processService.RefreshProcessInfo(selectedProcess);

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    // Notify UI that the process properties have changed
                    this.OnPropertyChanged(nameof(this.SelectedProcess));

                    // Verify the priority was set correctly
                    if (selectedProcess.Priority == priority)
                    {
                        var warning = ProcessPriorityGuardrails.GetWarning(priority);
                        if (!string.IsNullOrWhiteSpace(warning))
                        {
                            this.SetCriticalStatus(warning);
                            _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityWarning", "Priority warning"), warning, NotificationType.Warning);
                        }
                        else
                        {
                            this.SetStatus(Helpers.UiText.Text("Msg_Process_PriorityAppliedSuccessfullyTo", "Priority applied successfully to {0}: {1}.", selectedProcess.Name, priority), false);
                            _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityApplied", "Priority applied"), $"{selectedProcess.Name}: {priority}", NotificationType.Success);
                        }
                    }
                    else
                    {
                        this.SetStatus(Helpers.UiText.Text("Msg_Process_PriorityAdjustedBySystemFor", "Priority adjusted by system for {0} to {1}.", selectedProcess.Name, selectedProcess.Priority), false);
                        _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityAdjusted", "Priority adjusted"), $"{selectedProcess.Name}: {selectedProcess.Priority}", NotificationType.Warning);
                    }
                });
                await this.LogUserActionAsync(
                    "ProcessPriorityChanged",
                    Helpers.UiText.Text("Activity_CpuPriorityChanged", "CPU priority changed for {0}: {1}", selectedProcess.Name, Helpers.LocalizedTexts.Priority(priority)),
                    $"PID: {selectedProcess.ProcessId}");
            }
            catch (Exception ex)
            {
                var message = ex.Message;
                if (message == ProcessOperationUserMessages.RealtimePriorityBlocked)
                {
                    _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityBlocked", "Priority blocked"), message, NotificationType.Warning);
                }
                else if (AffinityApplyExceptionClassifier.IsAccessDenied(ex))
                {
                    message = ProcessOperationUserMessages.AccessDenied;
                    _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityBlocked", "Priority blocked"), message, NotificationType.Warning);
                }
                else
                {
                    _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityError", "Priority error"), message, NotificationType.Error);
                }

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetCriticalStatus(Helpers.UiText.Text("Msg_Process_ErrorSettingPriority", "Error setting priority: {0}", message));
                });
                await this.LogUserActionAsync(
                    message == ProcessOperationUserMessages.RealtimePriorityBlocked ? "ProcessPriorityBlocked" : "ProcessPriorityChangeFailed",
                    message,
                    $"Process: {selectedProcess.Name}, PID: {selectedProcess.ProcessId}, Priority: {priority}");

                // Try to refresh process info even if setting failed, to show current state
                try
                {
                    await this.processService.RefreshProcessInfo(selectedProcess);
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        this.OnPropertyChanged(nameof(this.SelectedProcess));
                    });
                }
                catch
                {
                    // Process may have terminated
                }
            }
            finally
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(this.ClearStatus);
            }
        }

        [RelayCommand]
        private Task SetContextBelowNormalPriority(ProcessModel? process) =>
            this.SetContextCpuPriorityAsync(process, ProcessPriorityClass.BelowNormal);

        [RelayCommand]
        private Task SetContextNormalPriority(ProcessModel? process) =>
            this.SetContextCpuPriorityAsync(process, ProcessPriorityClass.Normal);

        [RelayCommand]
        private Task SetContextAboveNormalPriority(ProcessModel? process) =>
            this.SetContextCpuPriorityAsync(process, ProcessPriorityClass.AboveNormal);

        [RelayCommand]
        private Task SetContextHighPriority(ProcessModel? process) =>
            this.SetContextCpuPriorityAsync(process, ProcessPriorityClass.High);

        [RelayCommand]
        private Task SetContextMemoryPriorityVeryLow(ProcessModel? process) =>
            this.SetContextMemoryPriorityAsync(process, ProcessMemoryPriority.VeryLow);

        [RelayCommand]
        private Task SetContextMemoryPriorityLow(ProcessModel? process) =>
            this.SetContextMemoryPriorityAsync(process, ProcessMemoryPriority.Low);

        [RelayCommand]
        private Task SetContextMemoryPriorityMedium(ProcessModel? process) =>
            this.SetContextMemoryPriorityAsync(process, ProcessMemoryPriority.Medium);

        [RelayCommand]
        private Task SetContextMemoryPriorityBelowNormal(ProcessModel? process) =>
            this.SetContextMemoryPriorityAsync(process, ProcessMemoryPriority.BelowNormal);

        [RelayCommand]
        private Task SetContextMemoryPriorityNormal(ProcessModel? process) =>
            this.SetContextMemoryPriorityAsync(process, ProcessMemoryPriority.Normal);

        [RelayCommand]
        private Task SetContextIoPriorityVeryLow(ProcessModel? process) =>
            this.SetContextIoPriorityAsync(process, ProcessIoPriority.VeryLow);

        [RelayCommand]
        private Task SetContextIoPriorityLow(ProcessModel? process) =>
            this.SetContextIoPriorityAsync(process, ProcessIoPriority.Low);

        [RelayCommand]
        private Task SetContextIoPriorityNormal(ProcessModel? process) =>
            this.SetContextIoPriorityAsync(process, ProcessIoPriority.Normal);

        [RelayCommand]
        private Task SetContextIoPriorityHigh(ProcessModel? process) =>
            this.SetContextIoPriorityAsync(process, ProcessIoPriority.High);

        [RelayCommand]
        private async Task ClearContextCpuSets(ProcessModel? process)
        {
            if (process == null)
            {
                return;
            }

            try
            {
                this.processAffinityApplyCoordinator.CancelPendingRuleCheck(process.ProcessId);
                var success = await this.processService.ClearProcessCpuSetAsync(process);
                if (!success)
                {
                    this.SetContextError(ProcessOperationUserMessages.AccessDenied);
                    await this.LogUserActionAsync(
                        "CpuSetsClearFailed",
                        ProcessOperationUserMessages.AccessDenied,
                        $"Process: {process.Name}, PID: {process.ProcessId}");
                    await this.UpdateSelectedProcessSummaryAsync(process);
                    return;
                }

                await this.processService.RefreshProcessInfo(process);
                if (ReferenceEquals(this.SelectedProcess, process))
                {
                    // The chips were showing the soft assignment that has just been removed. Without
                    // this they keep advertising cores the process is no longer pinned to until it
                    // happens to be reselected - and a rule saved in between would capture them.
                    this.UpdateCoreSelections(process.ProcessorAffinity, true);
                    this.UpdateAffinityDisplayState();
                }

                this.SetStatus(Helpers.UiText.Text("Msg_Process_CpuSetsClearedFor", "CPU Sets cleared for {0}.", process.Name), false);
                await this.LogUserActionAsync(
                    "CpuSetsCleared",
                    Helpers.UiText.Text("Activity_CpuSetsCleared", "CPU Sets cleared for {0}", process.Name),
                    $"PID: {process.ProcessId}");
                await this.UpdateSelectedProcessSummaryAsync(process);
            }
            catch (Exception ex)
            {
                var message = MapProcessOperationException(ex);
                this.SetContextError(message);
                await this.LogUserActionAsync(
                    "CpuSetsClearFailed",
                    message,
                    $"Process: {process.Name}, PID: {process.ProcessId}");
                await this.TryRefreshContextProcessSummaryAsync(process);
            }
        }

        [RelayCommand]
        private async Task RefreshContextProcessInfo(ProcessModel? process)
        {
            if (process == null)
            {
                return;
            }

            try
            {
                await this.processService.RefreshProcessInfo(process);
                this.SetStatus(Helpers.UiText.Text("Msg_Process_ProcessInfoRefreshedFor", "Process info refreshed for {0}.", process.Name), false);
                await this.LogUserActionAsync(
                    "ProcessInfoRefreshed",
                    Helpers.UiText.Text("Msg_Process_ProcessInfoRefreshedFor", "Process info refreshed for {0}.", process.Name),
                    $"PID: {process.ProcessId}");
                await this.UpdateSelectedProcessSummaryAsync(process);
            }
            catch (Exception ex)
            {
                var message = MapProcessOperationException(ex);
                this.SetContextError(message);
                await this.LogUserActionAsync(
                    "ProcessInfoRefreshFailed",
                    message,
                    $"Process: {process.Name}, PID: {process.ProcessId}");
                await this.TryRefreshContextProcessSummaryAsync(process);
            }
        }

        [RelayCommand]
        private async Task OpenContextExecutableLocation(ProcessModel? process)
        {
            if (process == null)
            {
                return;
            }

            var path = process.ExecutablePath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                var message = Helpers.UiText.Text("Msg_Process_ExecutablePathIsUnavailableFor", "Executable path is unavailable for {0}.", process.Name);
                this.SetContextError(message);
                await this.LogUserActionAsync(
                    "ProcessExecutableOpenFailed",
                    message,
                    $"Process: {process.Name}, PID: {process.ProcessId}");
                await this.UpdateSelectedProcessSummaryAsync(process);
                return;
            }

            try
            {
                this.executableLocationOpener(path);
                this.SetStatus(Helpers.UiText.Text("Msg_Process_OpenedExecutableLocationFor", "Opened executable location for {0}.", process.Name), false);
                await this.LogUserActionAsync(
                    "ProcessExecutableLocationOpened",
                    Helpers.UiText.Text("Msg_Process_OpenedExecutableLocationFor", "Opened executable location for {0}.", process.Name),
                    path);
                await this.UpdateSelectedProcessSummaryAsync(process);
            }
            catch (Exception ex)
            {
                var message = Helpers.UiText.Text("Msg_Process_CouldNotOpenExecutableLocation", "Could not open executable location: {0}", ex.Message);
                this.SetContextError(message);
                await this.LogUserActionAsync(
                    "ProcessExecutableOpenFailed",
                    message,
                    $"Process: {process.Name}, PID: {process.ProcessId}");
                await this.UpdateSelectedProcessSummaryAsync(process);
            }
        }

        [RelayCommand]
        private async Task CopyContextProcessInfo(ProcessModel? process)
        {
            if (process == null)
            {
                return;
            }

            await this.UpdateSelectedProcessSummaryAsync(process);

            var path = string.IsNullOrWhiteSpace(process.ExecutablePath)
                ? "unavailable"
                : process.ExecutablePath;
            var builder = new StringBuilder()
                .AppendLine($"Name: {process.Name}")
                .AppendLine($"PID: {process.ProcessId}")
                .AppendLine($"Path: {path}")
                .AppendLine($"CPU priority: {process.Priority}")
                .AppendLine($"Memory priority: {this.SelectedProcessSummary.MemoryPriority?.ToString() ?? "unavailable"}")
                .AppendLine($"I/O priority: {this.SelectedProcessSummary.IoPriority?.ToString() ?? "unavailable"}")
                .AppendLine($"Efficiency mode: {this.SelectedProcessSummary.EfficiencyMode?.ToString() ?? "unavailable"}")
                .AppendLine($"Affinity: 0x{process.ProcessorAffinity:X}")
                .AppendLine($"Rule status: {this.SelectedProcessSummary.RuleStatusText}");

            try
            {
                this.clipboardSetter(builder.ToString().TrimEnd());
                this.SetStatus(Helpers.UiText.Text("Msg_Process_CopiedProcessInfoFor", "Copied process info for {0}.", process.Name), false);
                await this.LogUserActionAsync(
                    "ProcessInfoCopied",
                    Helpers.UiText.Text("Msg_Process_CopiedProcessInfoFor", "Copied process info for {0}.", process.Name),
                    $"PID: {process.ProcessId}");
                await this.UpdateSelectedProcessSummaryAsync(process);
            }
            catch (Exception ex)
            {
                var message = Helpers.UiText.Text("Msg_Process_CouldNotCopyProcessInfo", "Could not copy process info: {0}", ex.Message);
                this.SetContextError(message);
                await this.LogUserActionAsync(
                    "ProcessInfoCopyFailed",
                    message,
                    $"Process: {process.Name}, PID: {process.ProcessId}");
                await this.UpdateSelectedProcessSummaryAsync(process);
            }
        }

        private async Task<bool> SetContextCpuPriorityAsync(ProcessModel? process, ProcessPriorityClass priority)
        {
            if (process == null)
            {
                return false;
            }

            if (ProcessPriorityGuardrails.IsBlocked(priority))
            {
                this.SetContextError(ProcessOperationUserMessages.RealtimePriorityBlocked);
                await this.LogUserActionAsync(
                    "ProcessPriorityBlocked",
                    ProcessOperationUserMessages.RealtimePriorityBlocked,
                    $"Process: {process.Name}, PID: {process.ProcessId}, Priority: {priority}");
                await this.UpdateSelectedProcessSummaryAsync(process);
                return false;
            }

            try
            {
                var undo = ProcessUndoSnapshot.Capture(process, cpu: true);
                await this.processService.SetProcessPriority(process, priority, ProcessPriorityWriteSource.ManualUiAction);
                this.RememberPriority(undo);
                await this.processService.RefreshProcessInfo(process);

                var warning = ProcessPriorityGuardrails.GetWarning(priority);
                if (!string.IsNullOrWhiteSpace(warning))
                {
                    this.SetCriticalStatus(warning);
                    _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityWarning", "Priority warning"), warning, NotificationType.Warning);
                }
                else
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_PriorityAppliedSuccessfullyTo", "Priority applied successfully to {0}: {1}.", process.Name, priority), false);
                    _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityApplied", "Priority applied"), $"{process.Name}: {priority}", NotificationType.Success);
                }

                await this.LogUserActionAsync(
                    "ProcessPriorityChanged",
                    Helpers.UiText.Text("Activity_CpuPriorityChanged", "CPU priority changed for {0}: {1}", process.Name, Helpers.LocalizedTexts.Priority(priority)),
                    $"PID: {process.ProcessId}");
                await this.UpdateSelectedProcessSummaryAsync(process);
                return true;
            }
            catch (Exception ex)
            {
                var message = MapProcessOperationException(ex);
                this.SetContextError(message);
                _ = this.notificationService.ShowNotificationAsync(Helpers.UiText.Text("Msg_Process_PriorityBlocked", "Priority blocked"), message, NotificationType.Warning);
                await this.LogUserActionAsync(
                    "ProcessPriorityChangeFailed",
                    message,
                    $"Process: {process.Name}, PID: {process.ProcessId}, Priority: {priority}");
                await this.TryRefreshContextProcessSummaryAsync(process);
                return false;
            }
        }

        private async Task<bool> SetContextMemoryPriorityAsync(ProcessModel? process, ProcessMemoryPriority priority)
        {
            if (process == null)
            {
                return false;
            }

            if (this.memoryPriorityService == null)
            {
                this.SetContextError(Helpers.UiText.Text("Msg_Process_MemoryPriorityIsUnavailableOn", "Memory priority is unavailable on this system."));
                await this.UpdateSelectedProcessSummaryAsync(process);
                return false;
            }

            try
            {
                var previous = await this.memoryPriorityService.GetMemoryPriorityAsync(process);
                var undo = previous.HasValue ? ProcessUndoSnapshot.Capture(process, memory: previous) : null;
                var result = await this.memoryPriorityService.SetMemoryPriorityAsync(process, priority);
                if (!result.Success)
                {
                    var message = string.IsNullOrWhiteSpace(result.UserMessage)
                        ? ProcessOperationUserMessages.AccessDenied
                        : result.UserMessage;
                    this.SetContextError(message);
                    await this.LogUserActionAsync(
                        "ProcessMemoryPriorityFailed",
                        message,
                        $"Process: {process.Name}, PID: {process.ProcessId}, Priority: {priority}");
                    await this.UpdateSelectedProcessSummaryAsync(process);
                    return false;
                }

                this.RememberPriority(undo);
                this.SetStatus(Helpers.UiText.Text("Msg_Process_MemoryPriorityAppliedSuccessfullyTo", "Memory priority applied successfully to {0}: {1}.", process.Name, priority), false);
                await this.LogUserActionAsync(
                    "ProcessMemoryPriorityChanged",
                    Helpers.UiText.Text("Activity_MemoryPriorityChanged", "Memory priority changed for {0}: {1}", process.Name, Helpers.UiText.Text("ProcessView_Priority" + priority, priority.ToString())),
                    $"PID: {process.ProcessId}");
                await this.UpdateSelectedProcessSummaryAsync(process);
                return true;
            }
            catch (Exception ex)
            {
                var message = MapProcessOperationException(ex);
                this.SetContextError(message);
                await this.LogUserActionAsync(
                    "ProcessMemoryPriorityFailed",
                    message,
                    $"Process: {process.Name}, PID: {process.ProcessId}, Priority: {priority}");
                await this.UpdateSelectedProcessSummaryAsync(process);
                return false;
            }
        }

        private async Task<bool> SetContextIoPriorityAsync(ProcessModel? process, ProcessIoPriority priority)
        {
            if (process == null || this.memoryPriorityService == null)
            {
                return false;
            }

            var previous = await this.memoryPriorityService.GetIoPriorityAsync(process);
            var undo = previous.HasValue ? ProcessUndoSnapshot.Capture(process, io: previous) : null;
            var result = await this.memoryPriorityService.SetIoPriorityAsync(process, priority);
            if (!result.Success)
            {
                this.SetContextError(result.UserMessage);
                await this.LogUserActionAsync(
                    "ProcessIoPriorityFailed",
                    result.UserMessage,
                    $"Process: {process.Name}, PID: {process.ProcessId}, Priority: {priority}");
                await this.UpdateSelectedProcessSummaryAsync(process);
                return false;
            }

            this.RememberPriority(undo);
            this.SetStatus(Helpers.UiText.Text("Msg_Process_IOPriorityAppliedSuccessfully", "I/O priority applied successfully to {0}: {1}.", process.Name, priority), false);
            await this.LogUserActionAsync(
                "ProcessIoPriorityChanged",
                Helpers.UiText.Text("Activity_IoPriorityChanged", "I/O priority changed for {0}: {1}", process.Name, Helpers.UiText.Text("ProcessView_Priority" + priority, priority.ToString())),
                $"PID: {process.ProcessId}");
            await this.UpdateSelectedProcessSummaryAsync(process);
            return true;
        }

        private async Task TryRefreshContextProcessSummaryAsync(ProcessModel process)
        {
            try
            {
                await this.processService.RefreshProcessInfo(process);
            }
            catch
            {
                // The selected process may have exited or become inaccessible; keep the safe user message.
            }

            await this.UpdateSelectedProcessSummaryAsync(process);
        }

        private void SetContextError(string message)
        {
            this.lastContextError = message;
            this.SetStatus(message, false);
            this.SetError(message);
        }

        private static string MapProcessOperationException(Exception exception)
        {
            var message = exception.Message ?? string.Empty;
            if (message.Contains("Realtime priority", StringComparison.OrdinalIgnoreCase))
            {
                return ProcessOperationUserMessages.RealtimePriorityBlocked;
            }

            if (message.Contains("anti-cheat", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("protected", StringComparison.OrdinalIgnoreCase))
            {
                return ProcessOperationUserMessages.AntiCheatProtectedLikely;
            }

            if (message.Contains("exited", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("terminated", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("no longer exists", StringComparison.OrdinalIgnoreCase))
            {
                return ProcessOperationUserMessages.ProcessExited;
            }

            if (exception is UnauthorizedAccessException ||
                message.Contains("access denied", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("denied", StringComparison.OrdinalIgnoreCase))
            {
                return ProcessOperationUserMessages.AccessDenied;
            }

            return string.IsNullOrWhiteSpace(message) ? ProcessOperationUserMessages.AccessDenied : message;
        }

        [RelayCommand]
        private async Task SaveProfile()
        {
            if (this.SelectedProcess == null || string.IsNullOrWhiteSpace(this.ProfileName))
            {
                return;
            }

            try
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_SavingProfile", "Saving profile {0}...", this.ProfileName));
                });
                await this.processService.SaveProcessProfile(this.ProfileName, this.SelectedProcess);
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.ClearStatus();
                });
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_ErrorSavingProfile", "Error saving profile: {0}", ex.Message), false);
                });
            }
        }

        [RelayCommand]
        private async Task LoadProfile()
        {
            if (this.SelectedProcess == null || string.IsNullOrWhiteSpace(this.ProfileName))
            {
                return;
            }

            try
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_LoadingProfile", "Loading profile {0}...", this.ProfileName));
                });
                this.processAffinityApplyCoordinator.CancelPendingRuleCheck(this.SelectedProcess.ProcessId);
                var success = await this.processService.LoadProcessProfile(this.ProfileName, this.SelectedProcess);
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (success)
                    {
                        this.ClearStatus();
                    }
                    else
                    {
                        this.SetCriticalStatus(Helpers.UiText.Text("Msg_Process_ProfileCouldNotBeFully", "Profile {0} could not be fully applied.", this.ProfileName));
                    }
                });
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    this.SetCriticalStatus(Helpers.UiText.Text("Msg_Process_ErrorLoadingProfile", "Error loading profile: {0}", ex.Message));
                });
            }
        }

        private void SetupRefreshTimer()
        {
            this.refreshTimer = new System.Timers.Timer(
                Math.Clamp(this.settingsService?.Settings.PollingIntervalMs ?? 5000, 1000, 60000));
            this.refreshTimer.Elapsed += async (s, e) =>
            {
                if (this.isUiRefreshPaused || !this.isProcessViewActive)
                {
                    return;
                }

                try
                {
                    // Marshal timer callback to UI thread to prevent cross-thread access exceptions
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
                    {
                        if (this.isUiRefreshPaused || !this.isProcessViewActive)
                        {
                            return;
                        }

                        await this.RefreshProcessesCommand.ExecuteAsync(null);
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(Helpers.UiText.Text("Msg_Process_TimerRefreshError", "Timer refresh error: {0}", ex.Message));
                }
            };
            // Don't start automatically - only start when needed

            if (this.processIoSampler != null)
            {
                this.ioTimer = new System.Timers.Timer(
                    Math.Clamp(this.settingsService?.Settings.IoRefreshIntervalMs ?? 1000, 1000, 10000));
                this.ioTimer.Elapsed += async (s, e) => await this.RefreshIoRatesAsync();
            }
        }

        public void PauseRefresh()
        {
            this.SetUiRefreshEnabled(false, refreshImmediately: false);
        }

        public void ResumeRefresh()
        {
            this.SetUiRefreshEnabled(true, refreshImmediately: true);
        }

        public void ApplyRefreshDecision(AppRefreshDecision decision)
        {
            ArgumentNullException.ThrowIfNull(decision);

            this.isVirtualizedPreloadAllowedByPolicy = decision.VirtualizedPreloadEnabled;
            this.virtualizedProcessService.Configuration.EnableBackgroundLoading = this.ShouldPreloadVirtualizedBatches();
            this.SetUiRefreshEnabled(
                decision.ProcessUiRefreshEnabled && !this.IsProcessListLocked,
                decision.ImmediateProcessRefresh && !this.IsProcessListLocked);
        }

        public void SetProcessViewActive(bool isActive)
        {
            if (this.isProcessViewActive == isActive)
            {
                this.virtualizedProcessService.Configuration.EnableBackgroundLoading = this.ShouldPreloadVirtualizedBatches();
                return;
            }

            this.isProcessViewActive = isActive;
            this.virtualizedProcessService.Configuration.EnableBackgroundLoading = this.ShouldPreloadVirtualizedBatches();

            if (!isActive)
            {
                this.refreshTimer?.Stop();
                this.UpdateIoSampling();
                return;
            }

            if (!this.isUiRefreshPaused)
            {
                this.refreshTimer?.Start();
                _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        await this.RefreshProcessesCommand.ExecuteAsync(null);
                    }
                    catch (Exception ex)
                    {
                        this.Logger.LogDebug(ex, "Immediate process refresh after returning to process view failed");
                    }
                });
            }
        }

        public void SetUiRefreshEnabled(bool enabled, bool refreshImmediately = true)
        {
            this.isUiRefreshPaused = !enabled;
            this.virtualizedProcessService.Configuration.EnableBackgroundLoading = this.ShouldPreloadVirtualizedBatches();

            if (!enabled)
            {
                this.refreshTimer?.Stop();
                this.UpdateIoSampling();
                return;
            }

            if (this.isProcessViewActive)
            {
                this.refreshTimer?.Start();
            }

            if (!refreshImmediately || !this.isProcessViewActive)
            {
                return;
            }

            TaskSafety.FireAndForget(
                InvokeOnUiAsync(async () =>
                {
                    if (this.isUiRefreshPaused)
                    {
                        return;
                    }

                    try
                    {
                        this.ClearStatus();
                        await this.RefreshProcessesCommand.ExecuteAsync(null);
                    }
                    catch (Exception ex)
                    {
                        this.Logger.LogDebug(ex, "Immediate process refresh after resume failed");
                    }
                }),
                ex => this.Logger.LogDebug(ex, "Immediate process refresh dispatch after resume failed"));
        }

        partial void OnIsProcessListLockedChanged(bool value)
        {
            this.SetUiRefreshEnabled(!value, refreshImmediately: !value);

            _ = this.LogUserActionAsync(
                "ProcessListLockChanged",
                value ? Helpers.UiText.Text("Activity_ListLockOn", "Lock process list enabled.") : Helpers.UiText.Text("Activity_ListLockOff", "Lock process list disabled."));
        }

        /// <summary>Follows the Columns menu: a hidden column is not measured.</summary>
        public void SetIoColumns(bool network, bool disk)
        {
            this.showNetworkColumn = network;
            this.showDiskColumn = disk;
            this.UpdateIoSampling();
        }

        // Disk and network are measured only while somebody can see them.
        private void UpdateIoSampling()
        {
            var visible = this.ShouldRunProcessUiRefresh();
            this.processIoSampler?.SetActive(visible && this.showNetworkColumn, visible && this.showDiskColumn);
            if (this.ioTimer != null)
            {
                this.ioTimer.Enabled = visible && (this.showNetworkColumn || this.showDiskColumn);
            }
        }

        private bool ShouldRunProcessUiRefresh()
        {
            return this.isProcessViewActive && !this.isUiRefreshPaused && !this.IsProcessListLocked;
        }

        private bool ShouldPreloadVirtualizedBatches()
        {
            return this.IsVirtualizationEnabled
                && this.isVirtualizedPreloadAllowedByPolicy
                && this.ShouldRunProcessUiRefresh()
                && !this.IsProcessListLocked;
        }

        private Task PreloadNextBatchIfAllowedAsync(int currentBatchIndex)
        {
            return this.ShouldPreloadVirtualizedBatches()
                ? this.virtualizedProcessService.PreloadNextBatchAsync(currentBatchIndex, this.ShowActiveApplicationsOnly)
                : Task.CompletedTask;
        }

        partial void OnSearchTextChanged(string value)
        {
            this.searchRefreshCoordinator.Schedule();
        }

        partial void OnShowActiveApplicationsOnlyChanged(bool value)
        {
            UiStateStore.Update(s => s with { ShowActiveApplicationsOnly = value });
            _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                await LoadProcessesCommand.ExecuteAsync(null);
            });
        }

        partial void OnHideSystemProcessesChanged(bool value)
        {
            UiStateStore.Update(s => s with { HideSystemProcesses = value });
            this.filterRefreshCoordinator.Schedule();
        }

        partial void OnHideIdleProcessesChanged(bool value)
        {
            UiStateStore.Update(s => s with { HideIdleProcesses = value });
            this.filterRefreshCoordinator.Schedule();
        }

        partial void OnSortModeChanged(string value)
        {
            UiStateStore.Update(s => s with { SortMode = value });
            this.filterRefreshCoordinator.Schedule();
        }

        partial void OnIsIdleServerDisabledChanged(bool value)
        {
            if (SelectedProcess != null)
            {
                _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
                {
                    await ToggleIdleServerAsync(value);
                });
            }
        }

        partial void OnIsRegistryPriorityEnabledChanged(bool value)
        {
            if (SelectedProcess != null)
            {
                _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
                {
                    await ToggleRegistryPriorityAsync(value);
                });
            }
        }

        private void FilterProcesses()
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(this.FilterProcesses);
                return;
            }

            if (this.isApplyingFilter)
            {
                this.filterRefreshPending = true;
                return;
            }

            this.isApplyingFilter = true;

            try
            {
                do
                {
                    this.filterRefreshPending = false;

                    var criteria = new ProcessFilterCriteria
                    {
                        SearchText = this.SearchText,
                        HideSystemProcesses = this.HideSystemProcesses,
                        HideIdleProcesses = this.HideIdleProcesses,
                        SortMode = this.SortMode,
                    };

                    var filteredResults = this.processFilterService.FilterAndSort(this.Processes, criteria);
                    ProcessListDeltaUpdater.SyncInPlace(this.FilteredProcesses, filteredResults);

                    // The batch total is a snapshot from the first load; refreshes add processes, so the
                    // counter showed "157 / 151". Once everything is loaded the list itself is the total.
                    if (!this.HasMoreBatches || this.Processes.Count > this.TotalProcessCount)
                    {
                        this.TotalProcessCount = this.Processes.Count;
                    }

                    this.UpdateListSummary();
                }
                while (this.filterRefreshPending);
            }
            finally
            {
                this.isApplyingFilter = false;
            }

            _ = this.ScheduleAttentionScan();
        }

        private async Task LoadProcessPowerPlanAssociation(ProcessModel process)
        {
            try
            {
                await this.RefreshPowerPlansAsync();
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Failed to load power plan association for process {ProcessName}", process.Name);
            }
        }

        private void ClearProcessSelection()
        {
            // Clear CPU core selections
            foreach (var core in this.CpuCores)
            {
                core.IsSelected = false;
            }

            this.HasPendingAffinityEdits = false;
            this.currentSoftCpuAssignmentText = null;
            this.CoreMaskPickerHint = string.Empty;
            this.UpdateAffinityDisplayState();

            // Reset power plan to current system default
            _ = Task.Run(async () =>
            {
                try
                {
                    await this.RefreshPowerPlansAsync();
                }
                catch (Exception ex)
                {
                    this.Logger.LogWarning(ex, "Failed to reset power plan selection");
                }
            });

            // Notify UI of changes
            System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                // Reset feature states
                this.IsIdleServerDisabled = false;
                this.IsRegistryPriorityEnabled = false;

                this.OnPropertyChanged(nameof(this.CpuCores));

                // BUG FIX: Clear status without setting busy state and auto-clear after delay
                this.SetStatus(Helpers.UiText.Text("Msg_Process_ProcessSelectionCleared", "Process selection cleared"), false);

                // Clear the status after a short delay
                _ = Task.Delay(2000).ContinueWith(_ =>
                {
                    System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        if (this.StatusMessage == Helpers.UiText.Text("Msg_Process_ProcessSelectionCleared", "Process selection cleared"))
                        {
                            this.ClearStatus();
                        }
                    });
                });
            });
        }

        private async Task ToggleIdleServerAsync(bool disable)
        {
            if (this.SelectedProcess == null)
            {
                return;
            }

            try
            {
                this.SetStatus(disable
                    ? Helpers.UiText.Text("Msg_Process_SleepEnabling", "Enabling sleep prevention for {0}...", this.SelectedProcess.Name)
                    : Helpers.UiText.Text("Msg_Process_SleepDisabling", "Disabling sleep prevention for {0}...", this.SelectedProcess.Name));
                var success = this.powerRequestService != null &&
                    await this.powerRequestService.SetPreventSleepAsync(this.SelectedProcess, disable);

                if (success)
                {
                    this.SelectedProcess.IsIdleServerDisabled = disable;
                    this.SetStatus(disable
                    ? Helpers.UiText.Text("Msg_Process_SleepEnabled", "Sleep prevention enabled for {0}", this.SelectedProcess.Name)
                    : Helpers.UiText.Text("Msg_Process_SleepDisabled", "Sleep prevention disabled for {0}", this.SelectedProcess.Name));

                    await this.LogUserActionAsync(
                        "ProcessSleepPrevention",
                        disable
                            ? Helpers.UiText.Text("Msg_Process_SleepEnabled", "Sleep prevention enabled for {0}", this.SelectedProcess.Name)
                            : Helpers.UiText.Text("Msg_Process_SleepDisabled", "Sleep prevention disabled for {0}", this.SelectedProcess.Name),
                        $"PID: {this.SelectedProcess.ProcessId}");
                }
                else
                {
                    this.SetStatus(disable
                    ? Helpers.UiText.Text("Msg_Process_SleepEnableFailed", "Failed to enable sleep prevention for {0}", this.SelectedProcess.Name)
                    : Helpers.UiText.Text("Msg_Process_SleepDisableFailed", "Failed to disable sleep prevention for {0}", this.SelectedProcess.Name), false);
                    // Revert the UI state
                    this.IsIdleServerDisabled = !disable;
                }
            }
            catch (Exception ex)
            {
                this.Logger.LogError(ex, "Error toggling sleep prevention for process {ProcessName}", this.SelectedProcess.Name);
                this.SetStatus(Helpers.UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), false);
                // Revert the UI state
                this.IsIdleServerDisabled = !disable;
            }
        }

        private async Task ToggleRegistryPriorityAsync(bool enable)
        {
            if (this.SelectedProcess == null)
            {
                return;
            }

            try
            {
                this.SetStatus(enable
                    ? Helpers.UiText.Text("Msg_Process_RegistryEnabling", "Enabling registry priority enforcement for {0}...", this.SelectedProcess.Name)
                    : Helpers.UiText.Text("Msg_Process_RegistryDisabling", "Disabling registry priority enforcement for {0}...", this.SelectedProcess.Name));

                // Implementation for registry-based priority setting
                var success = await this.processService.SetRegistryPriorityAsync(this.SelectedProcess, enable, this.SelectedProcess.Priority);

                if (success)
                {
                    this.SelectedProcess.IsRegistryPriorityEnabled = enable;

                    if (enable)
                    {
                        this.SetStatus(Helpers.UiText.Text("Msg_Process_RegistryPriorityEnforcementEnabledFor", "Registry priority enforcement enabled for {0}. Process restart required for changes to take effect.", this.SelectedProcess.Name));

                        // Show notification about restart requirement
                        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            ThreadPilot.Helpers.AppMessageBox.Show(
                                Helpers.UiText.Text("Msg_Process_RegistryPriorityHasBeenSet", "Registry priority has been set for {0}.", this.SelectedProcess.Name) + "\n\n" +
                                Helpers.UiText.Text("Msg_Process_TheProcessMustBeRestarted", "The process must be restarted for the registry changes to take effect.") + "\n\n" +
                                $"{ProcessOperationUserMessages.PersistentLaunchTimePriorityNotice}\n\n" +
                                Helpers.UiText.Text("Msg_Process_ThisSettingWillPersistAcross", "This setting will persist across system reboots and will automatically apply the selected priority when the process starts."),
                                Helpers.UiText.Text("Msg_Process_RegistryPrioritySetRestartRequired", "Registry Priority Set - Restart Required"),
                                System.Windows.MessageBoxButton.OK,
                                System.Windows.MessageBoxImage.Information);
                        });
                    }
                    else
                    {
                        this.SetStatus(Helpers.UiText.Text("Msg_Process_RegistryPriorityEnforcementDisabledFor", "Registry priority enforcement disabled for {0}", this.SelectedProcess.Name));
                    }

                    await this.LogUserActionAsync(
                        "RegistryPriority",
                        enable
                            ? Helpers.UiText.Text("Activity_RegistryPriorityOn", "Registry priority enforcement enabled for {0}", this.SelectedProcess.Name)
                            : Helpers.UiText.Text("Msg_Process_RegistryPriorityEnforcementDisabledFor", "Registry priority enforcement disabled for {0}", this.SelectedProcess.Name),
                        $"PID: {this.SelectedProcess.ProcessId}, Priority: {this.SelectedProcess.Priority}");
                }
                else
                {
                    this.SetStatus(enable
                    ? Helpers.UiText.Text("Msg_Process_RegistryEnableFailed", "Failed to enable registry priority enforcement for {0}", this.SelectedProcess.Name)
                    : Helpers.UiText.Text("Msg_Process_RegistryDisableFailed", "Failed to disable registry priority enforcement for {0}", this.SelectedProcess.Name), false);
                    // Revert the UI state
                    this.IsRegistryPriorityEnabled = !enable;
                }
            }
            catch (Exception ex)
            {
                this.Logger.LogError(ex, "Error toggling registry priority for process {ProcessName}", this.SelectedProcess.Name);
                this.SetStatus(Helpers.UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), false);
                // Revert the UI state
                this.IsRegistryPriorityEnabled = !enable;
            }
        }

        [RelayCommand]
        private void OpenRulesTab()
        {
            this.OpenRulesRequested?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private async Task SaveCurrentAsAssociation()
        {
            if (this.SelectedProcess == null)
            {
                await this.notificationService.ShowNotificationAsync(
                    Helpers.UiText.Text("ProcessView_NoProcessSelected", "No process selected"),
                    Helpers.UiText.Text("Msg_Process_PleaseSelectAProcessTo", "Please select a process to save as an association"), NotificationType.Warning);
                return;
            }

            try
            {
                this.SetStatus(Helpers.UiText.Text("Msg_Process_SavingRuleFor", "Saving rule for {0}...", this.SelectedProcess.Name));

                // Get current power plan
                var currentPowerPlan = await this.powerPlanService.GetActivePowerPlan();

                // Create new association
                var association = new ProcessPowerPlanAssociation
                {
                    ExecutableName = this.SelectedProcess.Name,
                    ExecutablePath = this.SelectedProcess.ExecutablePath ?? string.Empty,
                    PowerPlanGuid = currentPowerPlan?.Guid ?? string.Empty,
                    PowerPlanName = currentPowerPlan?.Name ?? "Unknown",
                    CoreMaskId = this.SelectedCoreMask?.Id,
                    CoreMaskName = this.SelectedCoreMask?.Name,
                    ProcessPriority = this.SelectedProcess.Priority.ToString(),
                    MatchByPath = !string.IsNullOrEmpty(this.SelectedProcess.ExecutablePath),
                    Priority = 0,
                    Description = $"Saved from Process Management on {DateTime.Now:g}",
                    IsEnabled = true,
                };

                // Try to add the association
                var success = await this.associationService.AddAssociationAsync(association);

                if (success)
                {
                    this.SetStatus(Helpers.UiText.Text("Msg_Process_RuleCreatedForAndReady", "Rule created for {0} and ready for auto-apply.", this.SelectedProcess.Name), false);
                    await this.notificationService.ShowNotificationAsync(
                        Helpers.UiText.Text("Msg_Process_RuleSaved", "Rule Saved"),
                        Helpers.UiText.Text("Msg_Process_SettingsForSavedSuccessfully", "Settings for {0} saved successfully", this.SelectedProcess.Name), NotificationType.Success);

                    await this.LogUserActionAsync(
                        "SaveAssociation",
                        Helpers.UiText.Text("Activity_AssociationSaved", "Saved association for process {0}", this.SelectedProcess.Name),
                        $"PID: {this.SelectedProcess.ProcessId}, PowerPlan: {currentPowerPlan?.Name}, " +
                        $"CoreMask: {this.SelectedCoreMask?.Name ?? "None"}, Priority: {this.SelectedProcess.Priority}");
                }
                else
                {
                    var existingAssociation = await this.associationService.FindAssociationByExecutableAsync(this.SelectedProcess.Name);
                    if (existingAssociation != null)
                    {
                        existingAssociation.ExecutablePath = association.ExecutablePath;
                        existingAssociation.PowerPlanGuid = association.PowerPlanGuid;
                        existingAssociation.PowerPlanName = association.PowerPlanName;
                        existingAssociation.CoreMaskId = association.CoreMaskId;
                        existingAssociation.CoreMaskName = association.CoreMaskName;
                        existingAssociation.ProcessPriority = association.ProcessPriority;
                        existingAssociation.MatchByPath = association.MatchByPath;
                        existingAssociation.Description = association.Description;
                        existingAssociation.IsEnabled = true;
                        existingAssociation.UpdatedAt = DateTime.UtcNow;

                        var updated = await this.associationService.UpdateAssociationAsync(existingAssociation);
                        if (updated)
                        {
                            this.SetStatus(Helpers.UiText.Text("Msg_Process_ExistingRuleUpdatedFor", "Existing rule updated for {0}.", this.SelectedProcess.Name), false);
                            await this.notificationService.ShowNotificationAsync(
                                Helpers.UiText.Text("Msg_Process_RuleUpdated", "Rule Updated"),
                                Helpers.UiText.Text("Msg_Process_ExistingRuleForWasUpdated", "Existing rule for {0} was updated", this.SelectedProcess.Name), NotificationType.Information);
                        }
                        else
                        {
                            this.SetStatus(Helpers.UiText.Text("Msg_Process_FailedToUpdateExistingRule", "Failed to update existing rule for {0}", this.SelectedProcess.Name), false);
                            await this.notificationService.ShowNotificationAsync(
                                Helpers.UiText.Text("Msg_Process_RuleUpdateFailed", "Rule Update Failed"),
                                Helpers.UiText.Text("Msg_Process_CouldNotUpdateExistingRule", "Could not update existing rule for {0}", this.SelectedProcess.Name), NotificationType.Warning);
                        }
                    }
                    else
                    {
                        this.SetStatus(Helpers.UiText.Text("Msg_Process_RuleAlreadyExistsFor", "Rule already exists for {0}", this.SelectedProcess.Name), false);
                        await this.notificationService.ShowNotificationAsync(
                            Helpers.UiText.Text("Msg_Process_RuleExists", "Rule Exists"),
                            Helpers.UiText.Text("Msg_Process_ARuleForAlreadyExists", "A rule for {0} already exists", this.SelectedProcess.Name), NotificationType.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                this.Logger.LogError(ex, "Error saving association for process {ProcessName}", this.SelectedProcess.Name);
                this.SetStatus(Helpers.UiText.Text("Msg_Process_ErrorSavingRule", "Error saving rule: {0}", ex.Message), false);
                await this.notificationService.ShowNotificationAsync(
                    Helpers.UiText.Text("Msg_Masks_Error", "Error"),
                    Helpers.UiText.Text("Msg_Process_FailedToSaveRule", "Failed to save rule: {0}", ex.Message), NotificationType.Error);
            }
        }

        protected override void OnDispose()
        {
            this.refreshTimer?.Stop();
            this.refreshTimer?.Dispose();
            this.refreshTimer = null;
            this.ioTimer?.Dispose();
            this.processIoSampler?.Dispose();

            this.searchRefreshCoordinator.Dispose();
            this.filterRefreshCoordinator.Dispose();

            this.cpuTopologyService.TopologyDetected -= this.OnTopologyDetected;
            this.systemTrayService.QuickApplyRequested -= this.OnTrayQuickApplyRequested;
            if (this.settingsService != null)
            {
                this.settingsService.SettingsChanged -= this.OnSettingsChanged;
            }

            base.OnDispose();
        }
    }
}
