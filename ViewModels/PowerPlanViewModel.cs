namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Windows.Input;
    using System.Windows.Threading;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;
    using ThreadPilot.Helpers;

    public partial class PowerPlanViewModel : BaseViewModel
    {
        internal const string MorePlansUrl = "https://discord.gg/EmPfb57Kfr";
        private readonly IPowerPlanService powerPlanService;
        private readonly ICpuTopologyProvider? cpuTopologyProvider;
        private readonly IDevicePowerSavingService? devicePowerSaving;
        private System.Timers.Timer? refreshTimer;
        private bool isAutoRefreshPaused = true;
        private int isRefreshInProgress;
        private readonly IPowerModeService? powerModes;
        private bool isReadingPowerMode;

        [ObservableProperty]
        private List<PowerModeOption> powerModeOptions = new();

        [ObservableProperty]
        private PowerModeOption? selectedPowerMode;

        public bool IsPowerModeSupported => this.powerModes?.IsSupported == true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PageSummary))]
        private ObservableCollection<PowerPlanModel> powerPlans = new();

        [ObservableProperty]
        private ObservableCollection<PowerPlanModel> customPowerPlans = new();

        [ObservableProperty]
        private PowerPlanModel? activePowerPlan;

        public PowerPlanViewModel(
            ILogger<PowerPlanViewModel> logger,
            IPowerPlanService powerPlanService,
            IEnhancedLoggingService? enhancedLoggingService = null,
            IActivityAuditService? activityAuditService = null,
            ILocalizationService? localizationService = null,
            ICpuTopologyProvider? cpuTopologyProvider = null,
            IDevicePowerSavingService? devicePowerSaving = null,
            IPowerModeService? powerModes = null,
            IPowerPlanTimeline? timeline = null,
            IRunningPrograms? runningPrograms = null,
            IProcessPowerPlanAssociationService? associations = null,
            IProcessMonitorManagerService? monitor = null,
            TimeProvider? timeProvider = null)
            : base(logger, enhancedLoggingService, activityAuditService)
        {
            this.timeline = timeline;
            this.runningPrograms = runningPrograms;
            this.associations = associations;
            this.monitor = monitor;
            this.timeProvider = timeProvider ?? TimeProvider.System;
            this.powerModes = powerModes;
            this.powerPlanService = powerPlanService;
            this.cpuTopologyProvider = cpuTopologyProvider;
            this.devicePowerSaving = devicePowerSaving;
            if (localizationService != null)
            {
                localizationService.LanguageChanged += (_, _) =>
                {
                    this.PowerModeOptions = new();
                    this.UpdatePage();
                };
            }

            if (timeline != null)
            {
                timeline.Changed += this.OnTimelineChanged;
            }

            if (runningPrograms != null)
            {
                runningPrograms.Changed += this.OnPageSourceChanged;
            }

            if (associations != null)
            {
                associations.ConfigurationChanged += this.OnConfigurationChanged;
            }

            if (monitor != null)
            {
                monitor.DecisionChanged += this.OnPageSourceChanged;
                monitor.ServiceStatusChanged += this.OnServiceStatusChanged;
            }

            this.SetupRefreshTimer();
        }

        private void OnPageSourceChanged(object? sender, EventArgs e) => this.OnPage(this.UpdatePage);

        private void OnConfigurationChanged(object? sender, ConfigurationChangedEventArgs e) => this.OnPage(this.UpdatePage);

        private void OnServiceStatusChanged(object? sender, ServiceStatusEventArgs e) => this.OnPage(this.UpdatePage);

        // A change of plan made elsewhere also moves which plan is in use.
        private void OnTimelineChanged(object? sender, EventArgs e) => this.OnPage(() =>
        {
            var history = this.timeline!.Segments;
            if (history.Count > 0 && !string.Equals(history[^1].PlanGuid, this.ActivePowerPlan?.Guid, StringComparison.OrdinalIgnoreCase))
            {
                TaskSafety.FireAndForget(
                    this.RefreshPowerPlansCoreAsync(reportStatus: false),
                    ex => this.Logger.LogWarning(ex, "Power plans not refreshed after a change"));
            }
            else
            {
                this.UpdatePage();
            }
        });

        // The events come from any thread. A hidden page is brought up to date when it is shown again.
        private void OnPage(Action update)
        {
            if (this.isAutoRefreshPaused)
            {
                return;
            }

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                update();
            }
            else
            {
                dispatcher.BeginInvoke(update);
            }
        }

        private void SetupRefreshTimer()
        {
            this.refreshTimer = new System.Timers.Timer(10000); // PERFORMANCE OPTIMIZATION: Increased to 10 second refresh - power plans change infrequently
            this.refreshTimer.Elapsed += async (s, e) =>
            {
                if (this.isAutoRefreshPaused)
                {
                    return;
                }

                if (Interlocked.Exchange(ref this.isRefreshInProgress, 1) == 1)
                {
                    return;
                }

                try
                {
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    if (dispatcher == null)
                    {
                        return;
                    }

                    await dispatcher.InvokeAsync(async () =>
                    {
                        if (!this.isAutoRefreshPaused)
                        {
                            await this.RefreshPowerPlansCoreAsync(reportStatus: false);
                        }
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(UiText.Text("Msg_PowerPlan_PowerPlanRefreshTimerError", "Power plan refresh timer error: {0}", ex.Message));
                }
                finally
                {
                    Interlocked.Exchange(ref this.isRefreshInProgress, 0);
                }
            };
        }

        protected override void OnDispose()
        {
            this.isAutoRefreshPaused = true;

            if (this.timeline != null)
            {
                this.timeline.Changed -= this.OnTimelineChanged;
            }

            if (this.runningPrograms != null)
            {
                this.runningPrograms.Changed -= this.OnPageSourceChanged;
            }

            if (this.associations != null)
            {
                this.associations.ConfigurationChanged -= this.OnConfigurationChanged;
            }

            if (this.monitor != null)
            {
                this.monitor.DecisionChanged -= this.OnPageSourceChanged;
                this.monitor.ServiceStatusChanged -= this.OnServiceStatusChanged;
            }

            if (this.refreshTimer != null)
            {
                this.refreshTimer.Stop();
                this.refreshTimer.Dispose();
                this.refreshTimer = null;
            }

            base.OnDispose();
        }

        public void PauseAutoRefresh()
        {
            this.isAutoRefreshPaused = true;
            this.refreshTimer?.Stop();
        }

        public void ResumeAutoRefresh(bool refreshImmediately = true)
        {
            var wasPaused = this.isAutoRefreshPaused;
            this.isAutoRefreshPaused = false;
            this.refreshTimer?.Start();

            if (!refreshImmediately || !wasPaused)
            {
                return;
            }

            _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await this.RefreshPowerPlansCoreAsync(reportStatus: false);
                    await this.ActivateAsync();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(UiText.Text("Msg_PowerPlan_PowerPlanImmediateRefreshError", "Power plan immediate refresh error: {0}", ex.Message));
                }
            });
        }

        /// <summary>Shows the power mode of the power source in use; Windows Settings and rules change it too.</summary>
        internal void ReadPowerMode()
        {
            if (!this.IsPowerModeSupported)
            {
                return;
            }

            this.isReadingPowerMode = true;
            try
            {
                if (this.PowerModeOptions.Count == 0)
                {
                    this.PowerModeOptions = PowerModeService.Options();
                }

                var current = this.powerModes!.GetCurrent().ToString("D");
                this.SelectedPowerMode = this.PowerModeOptions.Find(option => option.Guid == current);
                this.UpdateModeRows();
            }
            finally
            {
                this.isReadingPowerMode = false;
            }
        }

        partial void OnSelectedPowerModeChanged(PowerModeOption? value)
        {
            if (this.isReadingPowerMode || value?.Guid == null || this.powerModes == null)
            {
                return;
            }

            if (this.powerModes.Select(Guid.Parse(value.Guid)))
            {
                this.SetStatus(UiText.Text("Msg_PowerPlan_PowerModeSet", "Power mode: {0}", value.Name), false);
                return;
            }

            var message = UiText.Text("Msg_PowerPlan_PowerModeFailed", "Windows did not change the power mode.");
            this.SetStatus(message, false);
            this.SetError(message);

            // Afterwards: a selector that is still changing ignores the value it is told to go back to.
            _ = Dispatcher.CurrentDispatcher.InvokeAsync(this.ReadPowerMode);
        }

        [RelayCommand]
        private void OpenMorePlans() => this.OpenExternalLink(MorePlansUrl);

        /// <summary>Gets the yes/no question asked before a plan is created or deleted and before devices are changed; tests replace it.</summary>
        internal Func<string, string, bool> Confirm { get; init; } = (message, title) =>
            AppMessageBox.Show(message, title, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning)
                == System.Windows.MessageBoxResult.Yes;

        /// <summary>Gets the processor name that selects the vendor warnings; tests replace it.</summary>
        internal Func<string> CpuBrand { get; init; } = AntiStutterPreset.ReadCpuBrand;

        /// <summary>Gets the dialog that shows the info text; tests replace it.</summary>
        internal Action<string, string> ShowInfo { get; init; } = (message, title) =>
            AppMessageBox.Show(message, title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);

        [RelayCommand]
        private void ShowAntiStutterInfo(bool? cStatesOff) => this.ShowInfo(
            cStatesOff == true
                ? UiText.Text("PowerPlanView_CStatesOffInfo", "What the plan without C-States does.")
                : UiText.Text("PowerPlanView_AntiStutterInfo", "What the Anti-stutter plan does."),
            AntiStutterPreset.NameFor(cStatesOff == true));

        [RelayCommand]
        private async Task TurnOffDevicePowerSaving()
        {
            if (this.devicePowerSaving == null)
            {
                return;
            }

            try
            {
                var state = await this.devicePowerSaving.GetStateAsync();
                if (state.Allowed == 0)
                {
                    this.SetStatus(UiText.Text("Msg_PowerPlan_DevicePowerNone", "No device allows Windows to turn it off: nothing to change."), false);
                    return;
                }

                var question = UiText.Text("Msg_PowerPlan_DevicePowerConfirm", "Turn off power saving on {0} devices? It applies all the time until you restore it.", state.Allowed);
                if (!this.Confirm(question, UiText.Text("PowerPlanView_DevicePowerOff", "Turn off device power saving")))
                {
                    return;
                }

                this.SetStatus(UiText.Text("Interrupts_StatusApplying", "Applying..."));
                var result = await this.devicePowerSaving.DisableAsync();
                this.ReportDevicePower(UiText.Text("Msg_PowerPlan_DevicePowerOffDone", "Power saving turned off on {0} devices.", result.Changed), result);
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_DevicePowerFailed", "Failed to change device power saving") + ": " + ex.Message, "DevicePowerSavingFailed");
            }
        }

        [RelayCommand]
        private async Task RestoreDevicePowerSaving()
        {
            if (this.devicePowerSaving == null)
            {
                return;
            }

            try
            {
                var state = await this.devicePowerSaving.GetStateAsync();
                if (state.Restorable == 0)
                {
                    this.SetStatus(UiText.Text("Msg_PowerPlan_DevicePowerNothingToRestore", "ThreadPilot has not turned off power saving on any device: nothing to restore."), false);
                    return;
                }

                this.SetStatus(UiText.Text("Interrupts_StatusApplying", "Applying..."));
                var result = await this.devicePowerSaving.RestoreAsync();
                this.ReportDevicePower(UiText.Text("Msg_PowerPlan_DevicePowerRestored", "Power saving restored on {0} devices.", result.Changed), result);
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_DevicePowerFailed", "Failed to change device power saving") + ": " + ex.Message, "DevicePowerSavingFailed");
            }
        }

        private void ReportDevicePower(string status, DevicePowerResult result)
        {
            if (result.Failed > 0)
            {
                status += " " + UiText.Text("Msg_PowerPlan_DevicePowerRefused", "{0} devices refused the change.", result.Failed);
            }

            if (result.Missing > 0)
            {
                status += " " + UiText.Text("Msg_PowerPlan_DevicePowerMissing", "{0} devices are not connected: restore again when they are.", result.Missing);
            }

            this.SetStatus(status, false);
            if (result.Failed + result.Missing > 0)
            {
                this.SetError(status);
            }
        }

        [RelayCommand]
        private Task CreateAntiStutterPlan() => this.CreatePresetPlanAsync(cStatesOff: false);

        [RelayCommand]
        private Task CreateCStatesOffPlan() => this.CreatePresetPlanAsync(cStatesOff: true);

        private async Task CreatePresetPlanAsync(bool cStatesOff)
        {
            var name = AntiStutterPreset.NameFor(cStatesOff);
            try
            {
                if (this.cpuTopologyProvider == null)
                {
                    return;
                }

                var topology = await this.cpuTopologyProvider.GetTopologySnapshotAsync();
                if (!this.Confirm(PresetWarnings(this.CpuBrand(), cStatesOff), name))
                {
                    return;
                }

                this.SetStatus(UiText.Text("Msg_PowerPlan_CreatingPlan", "Creating power plan {0}...", name));
                var result = await this.powerPlanService.CreateAntiStutterPlanAsync(cStatesOff, topology);
                if (!result.Success)
                {
                    await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_CreatePlanFailed", "Failed to create power plan {0}", name) + (result.Error == null ? string.Empty : ": " + result.Error), "PowerPlanCreateFailed");
                    return;
                }

                await this.RefreshPowerPlansCoreAsync(reportStatus: false);
                var status = result.AlreadyExisted
                    ? UiText.Text("Msg_PowerPlan_PlanUpdated", "{0} already existed: its settings were written again. Bind it to a game in Rules.", name)
                    : UiText.Text("Msg_PowerPlan_PlanCreated", "{0} created, not activated. Bind it to a game in Rules.", name);
                if (result.SkippedSettings > 0)
                {
                    status += " " + UiText.Text("Msg_PowerPlan_SettingsSkipped", "{0} settings this PC does not have were skipped.", result.SkippedSettings);
                }

                this.SetStatus(status, false);
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_CreatePlanFailed", "Failed to create power plan {0}", name) + ": " + ex.Message, "PowerPlanCreateFailed");
            }
        }

        private static string PresetWarnings(string cpuBrand, bool cStatesOff)
        {
            var amd = AntiStutterPreset.IsAmd(cpuBrand);
            var parts = new List<string>
            {
                cStatesOff
                    ? UiText.Text("Msg_PowerPlan_CStatesOffWarning", "Keeps every core awake (C-States off), at 100%.")
                    : UiText.Text("Msg_PowerPlan_AntiStutterWarning", "Keeps the processor at 100% with core parking off."),
            };

            if (amd)
            {
                parts.Add(cStatesOff
                    ? UiText.Text("Msg_PowerPlan_AmdCStatesNote", "On AMD, the BIOS option Global C-State Control = Disabled is the cleaner way.")
                    : UiText.Text("Msg_PowerPlan_AmdNote", "On Ryzen 5000, BIOS fixes matter more than the plan."));
            }
            else if (AntiStutterPreset.IsIntel(cpuBrand))
            {
                parts.Add(UiText.Text("Msg_PowerPlan_IntelNote", "Part of the fix in our test came from ThrottleStop, which ThreadPilot cannot do."));
            }

            parts.Add(UiText.Text("Msg_PowerPlan_CreatePlanQuestion", "Create the plan? The active plan is not changed."));
            return string.Join(Environment.NewLine + Environment.NewLine, parts);
        }

        [RelayCommand]
        public async Task LoadPowerPlans()
        {
            try
            {
                this.SetStatus(UiText.Text("Msg_PowerPlan_LoadingPowerPlans", "Loading power plans..."));
                await this.RefreshPowerPlansCoreAsync(reportStatus: false);
                this.SetStatus(UiText.Text("Msg_PowerPlan_PowerPlansLoaded", "Power plans loaded."), false);
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_ErrorLoadingPowerPlans", "Error loading power plans: {0}", ex.Message), "PowerPlanLoadFailed");
            }
        }

        [RelayCommand]
        private async Task RefreshPowerPlans()
        {
            if (this.IsBusy)
            {
                return;
            }

            try
            {
                await this.RefreshPowerPlansCoreAsync(reportStatus: true);
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_ErrorRefreshingPowerPlans", "Error refreshing power plans: {0}", ex.Message), "PowerPlanRefreshFailed");
            }
        }

        [RelayCommand]
        private async Task SetActivePlan(PowerPlanModel? targetPlan)
        {
            if (targetPlan == null)
            {
                return;
            }

            try
            {
                this.SetStatus(UiText.Text("Msg_PowerPlan_SettingActivePowerPlanTo", "Setting active power plan to {0}...", targetPlan.Name));
                var success = await this.powerPlanService.SetActivePowerPlan(targetPlan);

                if (success)
                {
                    this.ActivePowerPlan = targetPlan;
                    await this.RefreshPowerPlansCoreAsync(reportStatus: false);
                    this.SetStatus(UiText.Text("Msg_PowerPlan_PowerPlanApplied", "Power plan applied: {0}.", targetPlan.Name), false);
                    await this.LogUserActionAsync("PowerPlanApplied", UiText.Text("Activity_PlanApplied", "Applied power plan {0}", targetPlan.Name), $"Guid: {targetPlan.Guid}");
                }
                else
                {
                    await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_FailedToSetPowerPlan", "Failed to set power plan {0}", targetPlan.Name), "PowerPlanApplyFailed");
                }
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_MainWindow_ErrorChangingPowerPlan", "Error changing power plan: {0}", ex.Message), "PowerPlanApplyFailed");
            }
        }

        [RelayCommand]
        private async Task ImportCustomPlan(PowerPlanModel? customPlan)
        {
            if (customPlan == null)
            {
                return;
            }

            try
            {
                this.SetStatus(UiText.Text("Msg_PowerPlan_ImportingCustomPowerPlan", "Importing custom power plan {0}...", customPlan.Name));
                var success = await this.powerPlanService.ImportCustomPowerPlan(customPlan.FilePath);

                if (success)
                {
                    await this.RefreshPowerPlansCoreAsync(reportStatus: false);
                    this.SetStatus(UiText.Text("Msg_PowerPlan_PowerPlanImported", "Power plan imported: {0}.", customPlan.Name), false);
                    await this.LogUserActionAsync("PowerPlanImported", UiText.Text("Activity_PlanImported", "Imported power plan {0}", customPlan.Name), customPlan.FilePath);
                }
                else
                {
                    await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_FailedToImportPowerPlan", "Failed to import power plan {0}", customPlan.Name), "PowerPlanImportFailed");
                }
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_ErrorImportingPowerPlan", "Error importing power plan: {0}", ex.Message), "PowerPlanImportFailed");
            }
        }

        [RelayCommand]
        private async Task AddCustomPlanFile()
        {
            try
            {
                var dialog = new OpenFileDialog
                {
                    Title = UiText.Text("Msg_PowerPlan_SelectCustomPowerPlan", "Select custom power plan"),
                    Filter = "Power Plan Files (*.pow)|*.pow|All Files (*.*)|*.*",
                    FilterIndex = 1,
                    CheckFileExists = true,
                    CheckPathExists = true,
                    Multiselect = false,
                };

                if (dialog.ShowDialog() != true)
                {
                    return;
                }

                this.SetStatus(UiText.Text("Msg_PowerPlan_AddingCustomPowerPlanFile", "Adding custom power plan file..."));
                var success = await this.powerPlanService.AddCustomPowerPlanFileAsync(dialog.FileName);

                if (success)
                {
                    await this.RefreshPowerPlansCoreAsync(reportStatus: false);
                    this.SetStatus(UiText.Text("Msg_PowerPlan_CustomPowerPlanAddedTo", "Custom power plan added to library."), false);
                    await this.LogUserActionAsync("PowerPlanAdded", UiText.Text("Activity_PlanFileAdded", "Added custom power plan file"), dialog.FileName);
                }
                else
                {
                    await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_FailedToAddCustomPower", "Failed to add custom power plan file."), "PowerPlanAddFailed");
                }
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_ErrorAddingCustomPowerPlan", "Error adding custom power plan file: {0}", ex.Message), "PowerPlanAddFailed");
            }
        }

        [RelayCommand]
        private async Task DeletePowerPlan(PowerPlanModel? targetPlan)
        {
            if (targetPlan == null)
            {
                return;
            }

            var activePlan = this.ActivePowerPlan ?? await this.powerPlanService.GetActivePowerPlan();
            if (targetPlan.IsActive || string.Equals(targetPlan.Guid, activePlan?.Guid, StringComparison.OrdinalIgnoreCase))
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_SwitchToAnotherPowerPlan", "Switch to another power plan before deleting the active plan."), "PowerPlanDeleteBlocked");
                return;
            }

            try
            {
                this.SetStatus(UiText.Text("Msg_PowerPlan_DeletingPowerPlan", "Deleting power plan {0}...", targetPlan.Name));
                var success = await this.powerPlanService.DeletePowerPlanAsync(targetPlan.Guid);
                if (!success)
                {
                    await this.SetOperationFailedAsync(
                        UiText.Text("Msg_PowerPlan_CouldNotDeletePowerPlan", "Could not delete power plan {0}. Windows may not allow this plan to be removed.", targetPlan.Name),
                        "PowerPlanDeleteFailed");
                    return;
                }

                await this.RefreshPowerPlansCoreAsync(reportStatus: false);
                this.SetStatus(UiText.Text("Msg_PowerPlan_PowerPlanDeleted", "Power plan deleted: {0}.", targetPlan.Name), false);
                await this.LogUserActionAsync("PowerPlanDeleted", UiText.Text("Activity_PlanDeleted", "Deleted power plan {0}", targetPlan.Name), $"Guid: {targetPlan.Guid}");
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(UiText.Text("Msg_PowerPlan_ErrorDeletingPowerPlan", "Error deleting power plan: {0}", ex.Message), "PowerPlanDeleteFailed");
            }
        }

        private async Task RefreshPowerPlansCoreAsync(bool reportStatus)
        {
            var currentPlans = await this.powerPlanService.GetPowerPlansAsync();
            var customPlans = await this.powerPlanService.GetCustomPowerPlansAsync();

            this.PowerPlans = KeepRows(this.PowerPlans, currentPlans);
            this.CustomPowerPlans = KeepRows(this.CustomPowerPlans, customPlans);
            this.ActivePowerPlan = this.PowerPlans.FirstOrDefault(plan => plan.IsActive);
            this.UpdatePage();

            if (reportStatus)
            {
                this.SetStatus(UiText.Text("Msg_PowerPlan_PowerPlansRefreshed", "Power plans refreshed."), false);
                await this.LogUserActionAsync("PowerPlansRefreshed", UiText.Text("Activity_PlanListRefreshed", "Refreshed power plan list"));
            }
        }

        /// <summary>
        /// The rows already shown, unless plans were added, removed or renamed: replacing them at every refresh would take the
        /// keyboard focus away from the row in use.
        /// </summary>
        private static ObservableCollection<PowerPlanModel> KeepRows(ObservableCollection<PowerPlanModel> shown, IEnumerable<PowerPlanModel> read)
        {
            var current = read.ToList();
            if (!shown.Select(Identity).SequenceEqual(current.Select(Identity)))
            {
                return new ObservableCollection<PowerPlanModel>(current);
            }

            foreach (var (row, plan) in shown.Zip(current))
            {
                row.IsActive = plan.IsActive;
            }

            return shown;

            static (string Guid, string Name, string FilePath) Identity(PowerPlanModel plan) => (plan.Guid, plan.Name, plan.FilePath);
        }

        private async Task SetOperationFailedAsync(string message, string action)
        {
            this.SetStatus(message, false);
            this.SetError(message);
            await this.LogUserActionAsync(action, message);
        }
    }
}
