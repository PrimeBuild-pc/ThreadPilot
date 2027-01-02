namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Threading.Tasks;
    using System.Windows;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Helpers;

    public enum CpuSortOrder
    {
        CpuNumber,
        DriverTime,
        ProgramTime,
        Interrupts,
    }

    public enum DeltaKind
    {
        None,
        Better,
        Same,
        Worse,

        /// <summary>A CPU that gained driver work but stays under the reference's busiest one: work moved, not added on top.</summary>
        Moved,
    }

    public enum DeviceStatusKind
    {
        Ok,
        Error,
    }

    /// <summary>
    /// Interrupts and latency page: per-CPU driver load and per-driver interrupt time, compared with a saved baseline;
    /// device interrupt affinity, MSI and enable/disable; suggested layout; network RSS.
    /// Nothing is measured until the user presses Measure: opening the page only reads the device list.
    /// </summary>
    public partial class InterruptsViewModel : BaseViewModel
    {
        internal static readonly TimeSpan MeasureDuration = TimeSpan.FromSeconds(5);

        // Interrupt and DPC time advance in 15.6 ms ticks: over 5 s one tick is ~0.3% of a CPU, smaller changes are noise.
        internal const double DriverPercentNoiseFloor = 0.35;

        private const double BarPixelsPerPercent = 3.0;
        private const double DriverBarWidth = 160;
        private const int MaxDriverRows = 8;

        private readonly IInterruptDiagnosticsService diagnostics;
        private readonly IInterruptTweakService tweaks;
        private readonly IDriverInterruptTracer tracer;
        private readonly IDeviceControlService deviceControl;
        private readonly ICpuTopologyProvider topologyProvider;
        private readonly ILocalizationService localizationService;
        private readonly IGameSessionService? gameSessionService;
        private readonly ICoreLatencyMeter? coreLatencyMeter;
        private readonly ILatencyMonLauncher? latencyMon;

        private CpuTopologySnapshot? topology;
        private ulong gameMask;
        private IReadOnlyList<CpuInterruptLoad> loads = [];
        private DriverTraceResult? trace;
        private InterruptBaseline? baseline;
        private IReadOnlyList<InterruptDevice> devices = [];
        private IReadOnlyList<NetworkRssInfo> adapters = [];
        private IReadOnlyList<InterruptLayoutRow>? layoutPlan;
        private UsbControllerUse? layoutUsb;
        private CoreMeasurement? coreMeasurement;
        private readonly HashSet<string> writtenSinceOpen = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> restartedSinceOpen = new(StringComparer.OrdinalIgnoreCase);
        private bool? restartPendingAtOpen;
        private readonly SortedSet<string> awaitingRestart = new(StringComparer.CurrentCulture);

        [ObservableProperty]
        private bool showPlacement;

        [ObservableProperty]
        private string placementNotes = string.Empty;

        [ObservableProperty]
        private bool isSampling;

        [ObservableProperty]
        private bool hasMeasurement;

        [ObservableProperty]
        private string verdictText = string.Empty;

        [ObservableProperty]
        private bool hotCoreIsAlert;

        [ObservableProperty]
        private string hotCpuText = "–";

        [ObservableProperty]
        private string hotValueText = string.Empty;

        [ObservableProperty]
        private DeltaBadge hotDelta = DeltaBadge.None;

        [ObservableProperty]
        private string averageDriverText = "–";

        [ObservableProperty]
        private DeltaBadge averageDelta = DeltaBadge.None;

        [ObservableProperty]
        private string interruptsText = "–";

        [ObservableProperty]
        private DeltaBadge interruptsDelta = DeltaBadge.None;

        [ObservableProperty]
        private bool hasComparison;

        [ObservableProperty]
        private string topDriverText = "–";

        [ObservableProperty]
        private string topDriverDetail = string.Empty;

        [ObservableProperty]
        private string driverTraceError = string.Empty;

        [ObservableProperty]
        private string baselineText = string.Empty;

        [ObservableProperty]
        private SortOption? selectedSort;

        [ObservableProperty]
        private bool restartPending;

        [ObservableProperty]
        private string restartPendingDevices = string.Empty;

        [ObservableProperty]
        private bool hasChanges;

        [ObservableProperty]
        private string undoCommandText = string.Empty;

        [ObservableProperty]
        private bool undoOutOfSync;

        [ObservableProperty]
        private string resetText = string.Empty;

        private IReadOnlyList<InterruptDrift> drifts = [];

        [ObservableProperty]
        private string driftText = string.Empty;

        [ObservableProperty]
        private string gameConflictText = string.Empty;

        [ObservableProperty]
        private bool hasLayoutPreview;

        [ObservableProperty]
        private string layoutBasisText = string.Empty;

        public InterruptsViewModel(
            IInterruptDiagnosticsService diagnostics,
            IInterruptTweakService tweaks,
            IDriverInterruptTracer tracer,
            IDeviceControlService deviceControl,
            ICpuTopologyProvider topologyProvider,
            ILocalizationService localizationService,
            ILogger<InterruptsViewModel> logger,
            IEnhancedLoggingService? enhancedLoggingService = null,
            IActivityAuditService? activityAuditService = null,
            IGameSessionService? gameSessionService = null,
            ICoreLatencyMeter? coreLatencyMeter = null,
            ILatencyMonLauncher? latencyMon = null)
            : base(logger, enhancedLoggingService, activityAuditService)
        {
            this.diagnostics = diagnostics;
            this.tweaks = tweaks;
            this.tracer = tracer;
            this.deviceControl = deviceControl;
            this.topologyProvider = topologyProvider;
            this.localizationService = localizationService;
            this.gameSessionService = gameSessionService;
            this.coreLatencyMeter = coreLatencyMeter;
            this.latencyMon = latencyMon;
            this.ShowLayoutDialog = _ =>
            {
                var dialog = new Views.InterruptLayoutDialog(this) { Owner = Application.Current?.MainWindow };
                return dialog.ShowDialog() == true ? dialog.RestartDevices : null;
            };
            this.localizationService.LanguageChanged += this.OnLanguageChanged;
            this.BuildSortOptions();
        }

        public ObservableCollection<CpuLoadRow> CpuLoads { get; } = new();

        public ObservableCollection<DriverLoadRow> DriverRows { get; } = new();

        public ObservableCollection<InterruptDeviceRow> DeviceRows { get; } = new();

        public ObservableCollection<InterruptLayoutPreviewRow> LayoutRows { get; } = new();

        /// <summary>Gets the measured numbers of the cores the suggested layout can use; empty until they are measured.</summary>
        public ObservableCollection<CoreMeasurementRow> CoreRows { get; } = new();

        public ObservableCollection<NetworkRssRow> RssRows { get; } = new();

        public ObservableCollection<SortOption> SortOptions { get; } = new();

        public string MeasuringText => this.Localize("Interrupts_MeasuringFormat", "Measuring for {0} seconds...", MeasureDuration.TotalSeconds);

        internal Func<string, string, bool> ConfirmPrompt { get; set; } = (message, title) =>
            ThreadPilot.Helpers.AppMessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

        /// <summary>Gets or sets the layout preview dialog; null means cancelled, otherwise whether to restart the devices now.</summary>
        internal Func<IReadOnlyList<InterruptLayoutPreviewRow>, bool?> ShowLayoutDialog { get; set; }

        internal Action<string> CopyToClipboard { get; set; } = System.Windows.Clipboard.SetText;

        internal string BaselinePath { get; set; } = Path.Combine(StoragePaths.AppDataRoot, "interrupt_baseline.json");

        /// <summary>Change against the baseline where lower is better; small differences below the noise floor are "same". The sign is the change of the value, so a drop is "−" and green.</summary>
        public static DeltaBadge CompareToBaseline(double? baselineValue, double current, double noiseFloor)
        {
            if (baselineValue is not { } previous)
            {
                return DeltaBadge.None;
            }

            if (Math.Abs(previous - current) < noiseFloor)
            {
                return new DeltaBadge("= 0%", DeltaKind.Same);
            }

            var improvement = (previous - current) / Math.Max(previous, noiseFloor) * 100;
            if (Math.Abs(improvement) < 5)
            {
                return new DeltaBadge("= 0%", DeltaKind.Same);
            }

            var rounded = Math.Round(Math.Abs(improvement)).ToString("0", CultureInfo.CurrentCulture);
            return improvement > 0
                ? new DeltaBadge("−" + rounded + "%", DeltaKind.Better)
                : new DeltaBadge("+" + rounded + "%", DeltaKind.Worse);
        }

        /// <summary>
        /// One CPU against itself, shown as "before → after": percentages of tiny values read as alarms. A rise is red only
        /// above the busiest CPU of the reference; below it, the work was moved there from a busier core.
        /// </summary>
        public static DeltaBadge CompareCpu(double? before, double current, double previousPeak)
        {
            var badge = CompareToBaseline(before, current, DriverPercentNoiseFloor);
            if (badge.Kind is not (DeltaKind.Better or DeltaKind.Worse))
            {
                return badge;
            }

            var text = string.Format(CultureInfo.CurrentCulture, "{0:F1}% → {1:F1}%", before, current);
            return new DeltaBadge(
                text,
                badge.Kind == DeltaKind.Worse && current < previousPeak + DriverPercentNoiseFloor ? DeltaKind.Moved : badge.Kind);
        }

        /// <summary>Reads the topology and the device list; never measures (that waits for the user).</summary>
        [RelayCommand]
        public async Task LoadAsync()
        {
            try
            {
                this.topology = await this.topologyProvider.GetTopologySnapshotAsync();
                this.gameMask = await this.ReadGameMaskAsync();
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_StatusLoadFailed", "Could not read the interrupt settings of this PC."), ex);
                return;
            }

            this.baseline ??= this.LoadBaseline();
            this.BuildLoadRows();
            await this.RefreshDevicesAsync();
        }

        /// <summary>Samples the per-CPU load and traces drivers at the same time; the first measurement becomes the baseline.</summary>
        [RelayCommand]
        public async Task MeasureAsync()
        {
            if (this.IsSampling)
            {
                return;
            }

            try
            {
                this.IsSampling = true;
                this.ClearError();
                var cpuTask = this.diagnostics.SampleLoadAsync(MeasureDuration);
                var traceTask = this.TraceSafelyAsync();
                try
                {
                    this.loads = await cpuTask;
                }
                finally
                {
                    // Even when the CPU sample fails, wait for the trace so the next Measure does not find it still running.
                    this.trace = await traceTask;
                }

                this.HasMeasurement = this.loads.Count > 0;
                if (!this.HasMeasurement)
                {
                    this.SetError(this.Localize("Interrupts_StatusSampleFailed", "Could not measure the driver load."));
                }

                if (this.baseline == null && this.HasMeasurement)
                {
                    this.baseline = new InterruptBaseline(DateTime.Now, this.loads.ToList());
                    this.SaveBaseline(this.baseline);
                }

                this.BuildLoadRows();
                this.BuildDriverRows();

                // Rebuilding the device cards resets an unapplied core choice, so only when there is driver load to show.
                if (this.trace?.Drivers.Count > 0)
                {
                    this.BuildDeviceRows();
                }
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_StatusSampleFailed", "Could not measure the driver load."), ex);
            }
            finally
            {
                this.IsSampling = false;
            }
        }

        /// <summary>Makes the latest measurement the reference later measurements are compared with.</summary>
        [RelayCommand]
        public void ResetBaseline()
        {
            if (!this.HasMeasurement)
            {
                return;
            }

            this.baseline = new InterruptBaseline(DateTime.Now, this.loads.ToList());
            this.SaveBaseline(this.baseline);
            this.BuildLoadRows();
        }

        /// <summary>Shows the suggested layout in a dialog; Apply there writes it and can restart the devices and measure again.</summary>
        [RelayCommand]
        public async Task ShowLayoutAsync()
        {
            if (this.topology == null)
            {
                return;
            }

            try
            {
                this.layoutUsb = await this.ReadUsbAsync();
                this.PlanLayout();
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_StatusLayoutFailed", "Could not compute a suggested layout."), ex);
                return;
            }

            if (this.LayoutRows.Count == 0)
            {
                this.SetStatus(this.Localize("Interrupts_StatusNoLayout", "This CPU has too few free cores for a suggested layout."), false);
                return;
            }

            if (this.ShowLayoutDialog(this.LayoutRows.ToList()) is bool restartDevices)
            {
                await this.ApplyLayoutAsync(restartDevices);
            }

            this.SetLayoutPlan(null);
        }

        /// <summary>Measures the cores and orders the open suggestion by the result. Writes nothing; Cancel stops it.</summary>
        [RelayCommand(IncludeCancelCommand = true)]
        public async Task MeasureCoresAsync(CancellationToken cancellationToken)
        {
            if (this.topology == null || this.coreLatencyMeter == null)
            {
                return;
            }

            try
            {
                this.LayoutBasisText = this.Localize("Interrupts_CoresMeasuring", "Measuring the cores, about 25 seconds. Leave the PC idle for a reliable result.");
                this.coreMeasurement = await this.coreLatencyMeter.MeasureAsync(this.topology, this.gameMask, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // The previous numbers, if any, still hold.
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Core measurement failed");
                this.coreMeasurement = new CoreMeasurement([], ex.Message);
            }

            // The dialog can be closed while the measurement stops: then there is no plan to update.
            if (this.layoutPlan != null)
            {
                this.PlanLayout();
            }
        }

        /// <summary>Writes the rows of the current plan that change; asks again only before replacing another tool's value.</summary>
        public async Task ApplyLayoutAsync(bool restartDevices = false)
        {
            var changes = (this.layoutPlan ?? [])
                .Where(row => row.Skip == null && !row.AlreadySet)
                .Select(row => new InterruptChange(row.Device, row.Mask, null))
                .ToList();
            if (await this.ApplyChangesAsync(changes, this.Localize("InterruptsView_LayoutTitle", "Suggested layout")) && restartDevices)
            {
                await this.RestartAndMeasureAsync(changes.Select(change => change.Device).ToList());
            }
        }

        /// <summary>Writes again the values ThreadPilot had set and that are no longer in place: core, MSI and RSS, as they were chosen.</summary>
        [RelayCommand]
        public async Task ApplyAgainAsync()
        {
            var reset = this.PresentResetDevices();
            foreach (var drift in this.drifts.Where(drift => drift.Hidden))
            {
                reset.Remove(drift.InstanceId);
            }

            if (reset.Count == 0)
            {
                this.SetStatus(this.Localize("Interrupts_StatusNothingToChange", "Nothing to change: every device is already set."), false);
                return;
            }

            var names = string.Join(", ", reset.Values);
            if (this.ConfirmPrompt(
                this.Localize(
                    "Interrupts_ConfirmApplyAgainFormat",
                    "ThreadPilot will write again the interrupt settings you had chosen for: {0}. Values set by another program in the meantime are replaced. Windows must restart for the change to take effect. If a device stops working, use Restore on this page, also in Safe Mode. Continue?",
                    names),
                this.Localize("InterruptsView_ApplyAgain", "Apply again")))
            {
                var restart = this.devices.Where(device => reset.ContainsKey(device.InstanceId)).ToList();
                if (!await this.WriteAsync(this.Localize("InterruptsView_ApplyAgain", "Apply again"), names, () => this.tweaks.ReapplyAsync(this.devices, this.adapters), reset.Keys))
                {
                    return;
                }

                // Read back: WriteAsync has just read the registry again.
                var left = this.drifts.Where(drift => !drift.Hidden && reset.ContainsKey(drift.InstanceId)).ToList();
                if (left.Count > 0)
                {
                    this.SetError(this.Localize(
                        "Interrupts_StatusStillDifferentFormat",
                        "Read back: these still differ from your settings: {0}.",
                        string.Join(", ", left.Select(drift => reset[drift.InstanceId]))));
                }

                await this.OfferRestartAsync(restart);
            }
            else
            {
                // Declined: nothing is written and this drift is not announced again.
                this.tweaks.SetDriftDecision(this.drifts.Where(drift => !drift.Hidden).ToList(), hidden: false, period: null);
            }
        }

        [RelayCommand]
        private void SnoozeDrift() => this.HideDrifts(TimeSpan.FromDays(7));

        [RelayCommand]
        private void DismissDrift() => this.HideDrifts(null);

        private void HideDrifts(TimeSpan? period)
        {
            this.tweaks.SetDriftDecision(this.drifts.Where(drift => !drift.Hidden).ToList(), hidden: true, period);
            this.BuildDeviceRows();
        }

        /// <summary>Reads the devices again, for a page that is already open when a drift notification is clicked.</summary>
        internal Task RefreshAsync() => this.RefreshDevicesAsync();

        /// <summary>Names by instance ID. Only present devices: the settings of a removed card are not in effect either, but nothing can be done about it.</summary>
        private Dictionary<string, string> PresentResetDevices()
        {
            var reset = this.tweaks.GetResetInstanceIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
            return this.devices.Select(device => (device.InstanceId, device.Name))
                .Concat(this.adapters.Select(adapter => (adapter.InstanceId, Name: adapter.AdapterName)))
                .Where(item => reset.Contains(item.InstanceId))
                .GroupBy(item => item.InstanceId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase);
        }

        private void ShowUndoStatus()
        {
            var status = this.tweaks.GetUndoStatus();
            this.UndoCommandText = status.State == InterruptUndoState.NoChanges || string.IsNullOrEmpty(status.ScriptPath)
                ? string.Empty
                : $"powershell -NoProfile -ExecutionPolicy Bypass -File \"{status.ScriptPath}\"";
            this.UndoOutOfSync = status.State == InterruptUndoState.OutOfSync;
        }

        [RelayCommand]
        private void CopyUndo()
        {
            try
            {
                this.CopyToClipboard(this.UndoCommandText);
                this.SetStatus(this.Localize("Interrupts_UndoCopied", "Command copied."), false);
            }
            catch (Exception ex)
            {
                this.SetError(ex.Message, ex);
            }
        }

        [RelayCommand]
        private Task RegenerateUndoScriptAsync() => this.ChangeUndoScriptAsync(this.tweaks.RegenerateUndoScriptAsync);

        [RelayCommand]
        private async Task ResetUndoJournalAsync()
        {
            if (this.ConfirmPrompt(
                this.Localize(
                    "Interrupts_ConfirmUndoReset",
                    "Discard the recorded original values? The values in place now become the originals the undo script restores. This cannot be undone."),
                this.Localize("InterruptsView_UndoReset", "Reset journal")))
            {
                await this.ChangeUndoScriptAsync(this.tweaks.ResetUndoJournalAsync);
            }
        }

        private async Task ChangeUndoScriptAsync(Func<Task<InterruptWriteResult>> change)
        {
            var result = await change();
            if (!result.Success)
            {
                this.SetError(string.Join("; ", result.Failures));
            }

            this.ShowUndoStatus();
        }

        [RelayCommand]
        public async Task RestoreAllAsync()
        {
            if (!this.ConfirmPrompt(
                this.Localize(
                    "Interrupts_ConfirmRestoreAll",
                    "Put back the original interrupt and RSS values of every device ThreadPilot changed? Windows must restart for the change to take effect."),
                this.Localize("InterruptsView_RestoreAll", "Restore all interrupt changes")))
            {
                return;
            }

            await this.WriteAsync(this.Localize("Activity_InterruptRestoreAll", "Restore all"), this.Localize("Interrupts_AllDevices", "All devices"), async () =>
            {
                var restored = await this.tweaks.RestoreAllAsync();
                var enabled = await this.deviceControl.EnableAllDisabledByThreadPilotAsync();
                return enabled.Success
                    ? restored
                    : new InterruptWriteResult(false, [.. restored.Failures, enabled.Error ?? string.Empty]);
            });
        }

        /// <summary>Opens LatencyMon as a second opinion on the measurement, installing it first if the user agrees.</summary>
        [RelayCommand]
        public async Task OpenLatencyMonAsync()
        {
            if (this.latencyMon == null)
            {
                return;
            }

            var failed = "LatencyMon could not be opened: {0} You can get it from resplendence.com/latencymon.";
            try
            {
                if (!this.latencyMon.IsInstalled)
                {
                    if (!this.ConfirmPrompt(
                        this.Localize(
                            "Interrupts_ConfirmInstallLatencyMon",
                            "LatencyMon by Resplendence is not installed. Download and install it with winget? It is a separate program with its own license (the free Home Edition is for personal use): choosing Yes accepts it."),
                        this.Localize("InterruptsView_LatencyMon", "Cross-check with LatencyMon")))
                    {
                        return;
                    }

                    this.SetStatus(this.Localize("Interrupts_LatencyMonInstalling", "Installing LatencyMon..."));
                    if (await this.latencyMon.InstallAsync() is { } error)
                    {
                        this.SetError(this.Localize("Interrupts_LatencyMonFailed", failed, error));
                        return;
                    }
                }

                this.latencyMon.Open();
                this.SetStatus(
                    this.Localize("Interrupts_LatencyMonOpened", "LatencyMon is open: press its start button, use the PC as usual for a few minutes, then read its Drivers tab."),
                    false);
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_LatencyMonFailed", failed, ex.Message), ex);
            }
        }

        internal string DescribeVerdict(InterruptHotCore? hot) => hot == null
            ? this.Localize("Interrupts_VerdictNone", "No core stands out: driver work is spread normally.")
            : this.Localize(
                "Interrupts_VerdictHotFormat",
                "CPU {0} carries most driver work (interrupts and DPCs). Moving processes does not change this; device interrupt affinity can.",
                hot.Cpu);

        internal string DescribeGuard(InterruptGuardResult result) => result switch
        {
            InterruptGuardResult.Allowed => string.Empty,
            InterruptGuardResult.StorageController => this.Localize("Interrupts_GuardStorage", "Storage controller: Windows spreads its interrupts on purpose and moving them can slow the disks down."),
            InterruptGuardResult.SpreadPolicyFromDriver => this.Localize("Interrupts_GuardSpread", "The driver spreads its interrupts across all cores on purpose, so ThreadPilot leaves it alone."),
            InterruptGuardResult.EmptyMask => this.Localize("Interrupts_GuardEmptyMask", "Choose a core first."),
            InterruptGuardResult.MaskOutsideProcessors => this.Localize("Interrupts_GuardOutside", "That core does not exist on this PC."),
            InterruptGuardResult.MultipleProcessorGroups => this.Localize("Interrupts_GuardGroups", "PCs with more than 64 logical processors are not supported."),
            InterruptGuardResult.DeviceNotWorking => this.Localize("Interrupts_GuardNotWorking", "The device is disabled or not working."),
            InterruptGuardResult.NetworkWithoutLink => this.Localize("Interrupts_GuardNoLink", "The network adapter has no link. Connect it first."),
            InterruptGuardResult.MsiNotExposedByDriver => this.Localize("Interrupts_GuardNoMsi", "The driver does not expose MSI, so it cannot be switched."),
            InterruptGuardResult.MsiNotSupportedByHardware => this.Localize("Interrupts_GuardNoHardwareMsi", "The hardware does not support MSI, so it cannot be turned on."),
            InterruptGuardResult.MsiOffByDriver => this.Localize("Interrupts_GuardMsiOffByDriver", "MSI was turned off outside ThreadPilot, usually by the driver package, so ThreadPilot does not force it on."),
            InterruptGuardResult.MsiOnlyHardware => this.Localize("Interrupts_GuardMsiOnly", "The hardware supports only MSI, without line-based interrupts, so MSI cannot be turned off."),
            _ => result.ToString(),
        };

        internal string DescribeDeviceGuard(DeviceControlGuard result) => result switch
        {
            DeviceControlGuard.Allowed or DeviceControlGuard.AlreadyInState => string.Empty,
            DeviceControlGuard.StorageController => this.Localize("Interrupts_DeviceGuardStorage", "Storage controllers cannot be disabled here: the Windows disk may be behind them."),
            DeviceControlGuard.SystemDevice => this.Localize("Interrupts_DeviceGuardSystem", "System devices cannot be disabled here."),
            _ => result.ToString(),
        };

        internal InterruptDeviceRow CreateDeviceRow(
            InterruptDevice device,
            InterruptRole? role,
            InterruptGuardResult affinityGuard,
            InterruptGuardResult msiGuard,
            bool managed,
            int logicalProcessorCount,
            bool reset = false)
        {
            var driverDefault = this.Localize("Interrupts_DriverDefault", "Driver default");
            var choices = new List<CpuChoice> { new(-1, driverDefault) };
            choices.AddRange(Enumerable.Range(0, Math.Min(logicalProcessorCount, 64)).Select(cpu => new CpuChoice(cpu, "CPU " + cpu.ToString(CultureInfo.InvariantCulture))));
            var current = device.HasAffinity && ulong.IsPow2(device.AffinityMask)
                ? (int)ulong.TrailingZeroCount(device.AffinityMask)
                : -1;
            var enableAction = device.IsDisabled ? DeviceControlAction.Enable : DeviceControlAction.Disable;
            var enableGuard = this.deviceControl.Check(device, enableAction);

            var row = new InterruptDeviceRow
            {
                Device = device,
                Name = this.DisplayName(device),
                RoleText = role switch
                {
                    InterruptRole.Gpu => this.Localize("Interrupts_RoleGpu", "Graphics"),
                    InterruptRole.Usb => this.Localize("Interrupts_RoleUsb", "USB"),
                    InterruptRole.Network => this.Localize("Interrupts_RoleNetwork", "Network"),
                    InterruptRole.Audio => this.Localize("Interrupts_RoleAudio", "Audio"),
                    _ => this.Localize("Interrupts_RoleOther", "Other"),
                },
                ModeText = !device.MsiCapable
                    ? this.Localize("Interrupts_ModeNotExposed", "Not exposed")
                    : device.MsiEnabled ? "MSI" : this.Localize("Interrupts_ModeLine", "Line-based"),
                HardwareText = this.DescribeHardware(device),
                AffinityText = device.HasAffinity ? FormatCpus(device.AffinityMask) : driverDefault,
                StatusKind = device.ProblemCode == 0 ? DeviceStatusKind.Ok : DeviceStatusKind.Error,
                StatusText = device.IsDisabled ? this.Localize("Interrupts_StatusDisabled", "Disabled")
                    : device.ProblemCode != 0 ? this.Localize("Interrupts_StatusProblemFormat", "Not working (code {0})", device.ProblemCode)
                    : this.Localize("Interrupts_StatusWorking", "Working"),
                DriverLoadText = this.DescribeDeviceDriverLoad(device),
                IsManaged = managed,
                CanRestore = managed || reset,
                IsReadOnly = affinityGuard is InterruptGuardResult.StorageController or InterruptGuardResult.SpreadPolicyFromDriver,
                CanSetAffinity = affinityGuard == InterruptGuardResult.Allowed,
                AffinityBlockedReason = this.DescribeGuard(affinityGuard),
                CanToggleMsi = msiGuard == InterruptGuardResult.Allowed,
                // The same refusal for both (storage, not working) is said once.
                MsiBlockedReason = msiGuard == affinityGuard ? string.Empty : this.DescribeGuard(msiGuard),
                MsiToggleText = device.MsiEnabled
                    ? this.Localize("Interrupts_MsiTurnOff", "Turn MSI off")
                    : this.Localize("Interrupts_MsiTurnOn", "Turn MSI on"),
                CanToggleEnabled = enableGuard == DeviceControlGuard.Allowed,
                EnableToggleText = device.IsDisabled
                    ? this.Localize("Interrupts_Enable", "Enable")
                    : this.Localize("Interrupts_Disable", "Disable"),
                EnableBlockedReason = this.DescribeDeviceGuard(enableGuard),
                CpuChoices = choices,
            };
            row.SelectedCpu = choices.First(choice => choice.Cpu == current);
            row.ApplyCommand = new AsyncRelayCommand(() => this.ApplyDeviceAffinityAsync(row));
            row.ToggleMsiCommand = new AsyncRelayCommand(() => this.ToggleMsiAsync(row));
            row.ToggleEnabledCommand = new AsyncRelayCommand(() => this.ToggleEnabledAsync(row));
            row.RestoreCommand = new AsyncRelayCommand(() => this.RestoreAsync(row.Device.InstanceId, row.Name, row.Device));
            return row;
        }

        private string DescribeHardware(InterruptDevice device)
        {
            var support = device.HardwareSupport ?? InterruptSupport.None;
            var types = new List<string>();
            if (support.HasFlag(InterruptSupport.LineBased))
            {
                types.Add(this.Localize("Interrupts_ModeLine", "Line-based"));
            }

            if (support.HasFlag(InterruptSupport.Msi))
            {
                types.Add("MSI");
            }

            if (support.HasFlag(InterruptSupport.MsiX))
            {
                types.Add("MSI-X");
            }

            var text = string.Join(", ", types);
            return types.Count == 0 ? string.Empty
                : device.HardwareMaxMessages is > 0 and var max && (support & (InterruptSupport.Msi | InterruptSupport.MsiX)) != 0
                    ? this.Localize("Interrupts_HardwareMaxFormat", "Hardware: {0} · up to {1} messages", text, max)
                    : this.Localize("Interrupts_HardwareFormat", "Hardware: {0}", text);
        }

        internal void SetLayoutPlan(IReadOnlyList<InterruptLayoutRow>? plan)
        {
            this.layoutPlan = plan;
            this.BuildLayoutRows();
        }

        protected override void OnDispose()
        {
            this.localizationService.LanguageChanged -= this.OnLanguageChanged;
            base.OnDispose();
        }

        /// <summary>The device name, plus its PCI location when another device has the same name (several USB controllers).</summary>
        private string DisplayName(InterruptDevice device) =>
            device.Bus is int bus && this.devices.Count(other => other.Name == device.Name) > 1
                ? $"{device.Name} (PCI {bus}:{(device.Address ?? 0) >> 16}.{(device.Address ?? 0) & 0xFFFF})"
                : device.Name;

        private static string FormatCpus(ulong mask) =>
            "CPU " + string.Join(", ", Enumerable.Range(0, 64).Where(cpu => (mask & (1UL << cpu)) != 0));

        private static double DriverPercent(CpuInterruptLoad load) => Math.Max(0, load.InterruptDpcPercent);

        partial void OnSelectedSortChanged(SortOption? value) => this.BuildLoadRows();

        private async Task<DriverTraceResult> TraceSafelyAsync()
        {
            try
            {
                return await this.tracer.TraceAsync(MeasureDuration);
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Driver trace failed");
                return new DriverTraceResult(MeasureDuration, [], ex.Message);
            }
        }

        private void PlanLayout() => this.SetLayoutPlan(
            InterruptPolicy.PlanLayout(this.topology!, this.devices, this.gameMask, this.layoutUsb, this.coreMeasurement));

        private void BuildCoreRows()
        {
            this.CoreRows.Clear();
            var rounds = this.coreMeasurement?.Rounds ?? [];
            string Values(Func<CoreRound, IReadOnlyDictionary<int, double>> read, int cpu) =>
                string.Join(" / ", rounds.Select(round => read(round).TryGetValue(cpu, out var value) ? value.ToString("N0", CultureInfo.CurrentCulture) : "–"));
            if (rounds.Count > 0)
            {
                foreach (var cpu in rounds[0].WakeMicroseconds.Keys.Order())
                {
                    this.CoreRows.Add(new CoreMeasurementRow(
                        "CPU " + cpu.ToString(CultureInfo.InvariantCulture),
                        Values(round => round.FixedMicrosecondsPerSecond, cpu),
                        Values(round => round.WakeMicroseconds, cpu)));
                }
            }

            var basis = this.topology == null ? InterruptLayoutBasis.Estimated : InterruptPolicy.BasisOf(this.topology, this.gameMask, this.coreMeasurement);
            this.LayoutBasisText = this.coreMeasurement?.Error is { Length: > 0 } error
                ? this.Localize("Interrupts_BasisFailedFormat", "The cores could not be measured: {0}. The order is estimated from the CPU layout.", error)
                : basis switch
                {
                    InterruptLayoutBasis.Measured => this.Localize("Interrupts_BasisMeasured", "Order measured: both rounds agree. Differences too small to be real are ignored, so devices already on an equally good core stay there."),
                    InterruptLayoutBasis.Unstable => this.Localize("Interrupts_BasisUnstable", "Order estimated from the CPU layout: the two rounds gave different results. Close other programs and measure again."),
                    _ => this.Localize("Interrupts_BasisEstimated", "Order estimated from the CPU layout, not measured."),
                };
        }

        private async Task<ulong> ReadGameMaskAsync()
        {
            // The game's CPU Set exists only while a Game Boost session runs; no game, no conflicts to avoid.
            if (this.gameSessionService?.ActiveGameName == null)
            {
                return 0;
            }

            var decision = await this.gameSessionService.GetDecisionAsync();
            return decision.GameSelection?.GlobalLogicalProcessorIndexes
                .Where(index => index is >= 0 and < 64)
                .Aggregate(0UL, (mask, index) => mask | (1UL << index)) ?? 0;
        }

        /// <summary>Read for every plan, because the USB devices and the default audio device can change while the page is open; null when unreadable.</summary>
        private async Task<UsbControllerUse?> ReadUsbAsync()
        {
            try
            {
                return await this.diagnostics.GetUsbControllerUseAsync();
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "USB devices could not be read; every USB controller stays on the USB core");
                return null;
            }
        }

        private async Task RefreshDevicesAsync()
        {
            try
            {
                this.devices = await this.diagnostics.GetDevicesAsync();
                this.adapters = await this.diagnostics.GetNetworkRssAsync();
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_StatusLoadFailed", "Could not read the interrupt settings of this PC."), ex);
                return;
            }

            this.BuildDeviceRows();
        }

        private void BuildSortOptions()
        {
            var selected = this.SelectedSort?.Value ?? CpuSortOrder.CpuNumber;
            this.SortOptions.Clear();
            this.SortOptions.Add(new SortOption(CpuSortOrder.CpuNumber, this.Localize("Interrupts_SortCpu", "CPU number")));
            this.SortOptions.Add(new SortOption(CpuSortOrder.DriverTime, this.Localize("Interrupts_SortDriver", "Driver time")));
            this.SortOptions.Add(new SortOption(CpuSortOrder.ProgramTime, this.Localize("Interrupts_SortPrograms", "Program time")));
            this.SortOptions.Add(new SortOption(CpuSortOrder.Interrupts, this.Localize("Interrupts_SortInterrupts", "Interrupts per second")));
            this.SelectedSort = this.SortOptions.First(option => option.Value == selected);
        }

        private void BuildLoadRows()
        {
            this.CpuLoads.Clear();
            this.BuildPlacementNotes();
            if (this.loads.Count == 0)
            {
                // Before the first measurement the chart is shown switched off, one empty row per CPU.
                foreach (var cpu in Enumerable.Range(0, this.CoveredCpuCount()))
                {
                    this.CpuLoads.Add(this.WithPlacement(new CpuLoadRow("CPU " + cpu.ToString(CultureInfo.InvariantCulture), 0, 0, "–", false, true, DeltaBadge.None), cpu, null));
                }

                this.VerdictText = this.Localize("Interrupts_VerdictNotMeasured", "Press Measure to see which core carries the driver work.");
                this.BuildSummary();
                return;
            }

            var hot = InterruptPolicy.FindHotCore(this.loads);
            var baselineByCpu = this.baseline?.Cpus.ToDictionary(load => load.Cpu);
            var previousPeak = this.PreviousPeak;
            var peakImproved = this.PeakImproved;
            IEnumerable<CpuInterruptLoad> ordered = (this.SelectedSort?.Value ?? CpuSortOrder.CpuNumber) switch
            {
                CpuSortOrder.DriverTime => this.loads.OrderByDescending(DriverPercent),
                CpuSortOrder.ProgramTime => this.loads.OrderByDescending(load => load.BusyPercent - DriverPercent(load)),
                CpuSortOrder.Interrupts => this.loads.OrderByDescending(load => load.InterruptsPerSecond),
                _ => this.loads.OrderBy(load => load.Cpu),
            };
            foreach (var load in ordered)
            {
                var driver = DriverPercent(load);
                var programs = Math.Max(0, load.BusyPercent - driver);
                var previous = baselineByCpu != null && baselineByCpu.TryGetValue(load.Cpu, out var old) ? DriverPercent(old) : (double?)null;
                var row = new CpuLoadRow(
                    "CPU " + load.Cpu.ToString(CultureInfo.InvariantCulture),
                    programs * BarPixelsPerPercent,
                    driver * BarPixelsPerPercent,
                    this.Localize("Interrupts_LoadDetailFormat", "Programs {0:F1}% · drivers {1:F1}% · {2:N0} interrupts/s", programs, driver, load.InterruptsPerSecond),
                    hot?.Cpu == load.Cpu && !peakImproved,
                    false,
                    this.IsComparing ? CompareCpu(previous, driver, previousPeak) : DeltaBadge.None);
                this.CpuLoads.Add(this.WithPlacement(row, load.Cpu, load));
            }

            this.VerdictText = hot != null && peakImproved
                ? this.Localize(
                    "Interrupts_VerdictImprovedFormat",
                    "CPU {0} is now the busiest for drivers at {1:F1}%, below the reference peak of {2:F1}%: that is an improvement.",
                    hot.Cpu,
                    this.loads.Max(DriverPercent),
                    previousPeak)
                : this.DescribeVerdict(hot);
            this.BuildSummary();
        }

        /// <summary>Only processor group 0 is sampled, and an affinity mask cannot reach beyond its 64 CPUs.</summary>
        private int CoveredCpuCount() => Math.Min(this.topology?.LogicalProcessors.Count(processor => processor.Group == 0) ?? 0, 64);

        /// <summary>Adds what is configured on a CPU next to what was measured there. Reads only.</summary>
        private CpuLoadRow WithPlacement(CpuLoadRow row, int cpu, CpuInterruptLoad? load)
        {
            var placed = this.devices
                .Where(device => IsListed(device) && device.HasAffinity && (device.AffinityMask & (1UL << cpu)) != 0)
                .Select(device =>
                {
                    var name = this.PlacementName(device);
                    return new PlacementDevice(
                        device.InstanceId,
                        name,
                        this.Localize("Interrupts_PlacementShowDeviceFormat", "Show device details: {0}", name));
                })
                .ToList();

            // The trace knows only each driver's busiest CPU, so this never says how much of the CPU's load is its own.
            var drivers = (this.trace?.Drivers ?? [])
                .Where(driver => driver.BusiestCpu == cpu && driver.IsrMilliseconds + driver.DpcMilliseconds > 0)
                .Select(driver => driver.Driver)
                .ToList();
            var names = string.Join(", ", drivers.Take(MaxDriverRows)) + (drivers.Count > MaxDriverRows ? ", …" : string.Empty);

            return row with
            {
                Devices = placed,
                MeasuredText = load == null
                    ? this.Localize("Interrupts_PlacementNotMeasured", "Measured ISR/DPC load: not available")
                    : this.Localize("Interrupts_PlacementLoadFormat", "Measured ISR/DPC load: {0:F2}% · {1:N0} interrupts/s", DriverPercent(load), load.InterruptsPerSecond),
                ConfiguredText = placed.Count > 0
                    ? this.Localize("Interrupts_PlacementConfigured", "Configured on this CPU:")
                    : this.devices.Count > 0 ? this.Localize("Interrupts_PlacementNoDevice", "Configured: no device is set to this CPU") : string.Empty,
                DriversText = drivers.Count > 0
                    ? this.Localize("Interrupts_PlacementDriversFormat", "Drivers that ran mostly here (ambiguous): {0}", names)
                    : string.Empty,
            };
        }

        private string PlacementName(InterruptDevice device)
        {
            var role = InterruptPolicy.RoleOf(device) switch
            {
                InterruptRole.Gpu => this.Localize("Interrupts_RoleGpu", "Graphics"),
                InterruptRole.Usb => this.Localize("Interrupts_RoleUsb", "USB"),
                InterruptRole.Network => this.Localize("Interrupts_RoleNetwork", "Network"),
                InterruptRole.Audio => this.Localize("Interrupts_RoleAudio", "Audio"),
                _ => this.Localize("Interrupts_RoleOther", "Other"),
            };
            var name = role + " · " + this.DisplayName(device);
            return InterruptPolicy.IsStorage(device)
                ? this.Localize("Interrupts_PlacementReadOnlyFormat", "{0} (read-only)", name)
                : name;
        }

        /// <summary>Coverage, attribution limits, and everything that is not tied to one CPU.</summary>
        private void BuildPlacementNotes()
        {
            var lines = new List<string>
            {
                this.Localize(
                    "Interrupts_PlacementCoverageFormat",
                    "Shows {0} of {1} logical CPUs (processor group 0). Load comes from one {2}-second sample.",
                    this.CoveredCpuCount(),
                    this.topology?.LogicalProcessors.Count ?? 0,
                    (int)MeasureDuration.TotalSeconds),
                this.Localize("Interrupts_PlacementConfiguredNote", "Configured is what Windows is set to use: a change applies after the device or Windows restarts."),
                this.trace?.Drivers.Count > 0
                    ? this.Localize("Interrupts_PlacementAttributionAmbiguous", "Driver attribution is ambiguous: a driver is listed only on the CPU where it ran most, and it can run on others too.")
                    : this.Localize("Interrupts_PlacementAttributionUnavailable", "Driver attribution is not available: it needs a measurement with a successful driver trace."),
            };

            void AddDevices(string key, string fallback, Func<InterruptDevice, bool> match)
            {
                var names = this.devices.Where(device => IsListed(device) && !device.HasAffinity && match(device)).Select(this.PlacementName).ToList();
                if (names.Count > 0)
                {
                    lines.Add(this.Localize(key, fallback, string.Join(", ", names)));
                }
            }

            AddDevices(
                "Interrupts_PlacementDefaultFormat",
                "Driver default (Windows chooses, not tied to a CPU): {0}",
                device => device.Policy is 0 or InterruptDevice.SpecifiedProcessorsPolicy);
            AddDevices(
                "Interrupts_PlacementSpreadFormat",
                "Spread across CPUs by the driver, not tied to one: {0}",
                device => device.Policy == InterruptDevice.SpreadMessagesPolicy);
            AddDevices(
                "Interrupts_PlacementOtherPolicyFormat",
                "Another Windows placement policy, not tied to a chosen CPU: {0}",
                device => device.Policy is not (0 or InterruptDevice.SpecifiedProcessorsPolicy or InterruptDevice.SpreadMessagesPolicy));

            if (this.RssRows.Count > 0)
            {
                lines.Add(this.Localize(
                    "Interrupts_PlacementRssFormat",
                    "Network RSS, separate from interrupt affinity: {0}",
                    string.Join("; ", this.RssRows.Select(row => row.Name + ": " + row.StateText))));
            }

            this.PlacementNotes = string.Join(Environment.NewLine, lines);
        }

        /// <summary>Gets a value indicating whether there is a baseline older than the measurement on screen.</summary>
        private bool IsComparing => this.baseline != null && this.HasMeasurement && !ReferenceEquals(this.baseline.Cpus, this.loads)
            && !this.baseline.Cpus.SequenceEqual(this.loads);

        private double PreviousPeak => this.baseline?.Cpus.Select(DriverPercent).DefaultIfEmpty().Max() ?? 0;

        /// <summary>Gets a value indicating whether the busiest CPU now carries less driver work than the reference's busiest one.</summary>
        private bool PeakImproved => this.IsComparing && this.loads.Count > 0
            && CompareToBaseline(this.PreviousPeak, this.loads.Max(DriverPercent), DriverPercentNoiseFloor).Kind == DeltaKind.Better;

        private void BuildSummary()
        {
            this.HasComparison = this.IsComparing;
            if (this.loads.Count == 0)
            {
                this.HotCpuText = this.AverageDriverText = this.InterruptsText = "–";
                this.HotValueText = this.BaselineText = string.Empty;
                if (this.trace?.Drivers.Count is not > 0)
                {
                    this.TopDriverText = "–";
                    this.TopDriverDetail = string.Empty;
                }

                this.HotDelta = this.AverageDelta = this.InterruptsDelta = DeltaBadge.None;
                this.HotCoreIsAlert = false;
                return;
            }

            var busiest = this.loads.MaxBy(DriverPercent)!;
            var hot = InterruptPolicy.FindHotCore(this.loads);
            this.HotCoreIsAlert = hot != null && !this.PeakImproved;
            this.HotCpuText = "CPU " + busiest.Cpu.ToString(CultureInfo.InvariantCulture);
            this.HotValueText = this.Localize("Interrupts_HotValueFormat", "{0:F1}% driver time", DriverPercent(busiest));
            this.AverageDriverText = this.loads.Average(DriverPercent).ToString("F2", CultureInfo.CurrentCulture) + "%";
            this.InterruptsText = this.loads.Sum(load => load.InterruptsPerSecond).ToString("N0", CultureInfo.CurrentCulture);

            var comparing = this.IsComparing;
            var old = this.baseline?.Cpus;
            if (comparing && old!.MaxBy(DriverPercent) is { } before)
            {
                this.HotValueText += " · " + this.Localize("Interrupts_HotBeforeFormat", "before: CPU {0} at {1:F1}%", before.Cpu, DriverPercent(before));
            }

            this.HotDelta = comparing ? CompareToBaseline(old!.Max(DriverPercent), DriverPercent(busiest), DriverPercentNoiseFloor) : DeltaBadge.None;
            this.AverageDelta = comparing ? CompareToBaseline(old!.Average(DriverPercent), this.loads.Average(DriverPercent), DriverPercentNoiseFloor / 4) : DeltaBadge.None;
            var rate = comparing ? CompareToBaseline(old!.Sum(load => load.InterruptsPerSecond), this.loads.Sum(load => load.InterruptsPerSecond), 50) : DeltaBadge.None;

            // How many interrupts arrive depends on what the PC is doing, not on which CPU takes them: a higher
            // rate is shown without calling it worse.
            this.InterruptsDelta = rate.Kind == DeltaKind.Worse ? rate with { Kind = DeltaKind.Moved } : rate;
            this.BaselineText = this.baseline == null ? string.Empty
                : comparing ? this.Localize("Interrupts_BaselineCompareFormat", "Compared with the reference measurement of {0:g}.", this.baseline.TakenLocal)
                : this.Localize("Interrupts_BaselineSaved", "This is the reference measurement: the next ones are compared with it.");
        }

        private void BuildDriverRows()
        {
            this.DriverRows.Clear();
            var drivers = this.trace?.Drivers ?? [];
            this.DriverTraceError = this.trace?.Error is { Length: > 0 } error
                ? this.Localize("Interrupts_DriverTraceFailedFormat", "Drivers could not be traced: {0}", error)
                : string.Empty;
            var seconds = Math.Max(0.001, (this.trace?.Duration ?? MeasureDuration).TotalSeconds);

            // A long but rare DPC adds little time, so those drivers are listed whatever their place.
            var top = drivers.Where((driver, index) => index < MaxDriverRows || InterruptPolicy.ExceedsDurationGuidance(driver)).ToList();
            var largest = top.Count == 0 ? 0 : top.Max(driver => driver.IsrMilliseconds + driver.DpcMilliseconds);
            foreach (var driver in top)
            {
                var total = driver.IsrMilliseconds + driver.DpcMilliseconds;
                this.DriverRows.Add(new DriverLoadRow(
                    driver.Driver,
                    this.DevicesText(driver),
                    this.Localize("Interrupts_DriverTimeFormat", "{0:F2} ms/s", total / seconds),
                    this.Localize(
                        "Interrupts_DriverDetailFormat",
                        "{0:N0} ISR/s · {1:N0} DPC/s · longest {2:N0} µs · mostly CPU {3}",
                        driver.IsrCount / seconds,
                        driver.DpcCount / seconds,
                        Math.Max(driver.LongestIsrMicroseconds, driver.LongestDpcMicroseconds),
                        driver.BusiestCpu),
                    largest <= 0 ? 0 : DriverBarWidth * total / largest,
                    InterruptPolicy.ExceedsDurationGuidance(driver)
                        ? this.Localize(
                            "Interrupts_DriverOverGuidanceFormat",
                            "Longer than Microsoft recommends (DPC 100 µs, ISR 25 µs): longest DPC {0:0.#} µs, longest ISR {1:0.#} µs. Changing core may not help.",
                            driver.LongestDpcMicroseconds,
                            driver.LongestIsrMicroseconds)
                        : string.Empty));
            }

            if (top.Count == 0)
            {
                this.TopDriverText = "–";
                this.TopDriverDetail = string.Empty;
                return;
            }

            this.TopDriverText = top[0].Driver;
            this.TopDriverDetail = this.DriverRows[0].TimeText + (this.DriverRows[0].DevicesText.Length > 0 ? " · " + this.DriverRows[0].DevicesText : string.Empty);
        }

        /// <summary>Devices a driver serves: its own (by service name), or for Windows' shared graphics driver the display adapters.</summary>
        private IReadOnlyList<string> DeviceIdsOf(DriverInterruptLoad driver) =>
            driver.InstanceIds.Count > 0 || !string.Equals(driver.Driver, "dxgkrnl.sys", StringComparison.OrdinalIgnoreCase)
                ? driver.InstanceIds
                : this.devices.Where(device => InterruptPolicy.RoleOf(device) == InterruptRole.Gpu).Select(device => device.InstanceId).ToList();

        private string DevicesText(DriverInterruptLoad driver)
        {
            var names = this.DeviceNames(this.DeviceIdsOf(driver));
            return string.Equals(driver.Driver, "Wdf01000.sys", StringComparison.OrdinalIgnoreCase)
                ? this.Localize("Interrupts_SharedDriver", "Shared Windows driver used by several devices (USB and others)") + (names.Length > 0 ? ": " + names : string.Empty)
                : names;
        }

        private string DeviceNames(IReadOnlyList<string> instanceIds) => string.Join(
            ", ",
            instanceIds.Select(id => this.devices.FirstOrDefault(device => string.Equals(device.InstanceId, id, StringComparison.OrdinalIgnoreCase))?.Name)
                .OfType<string>()
                .Distinct());

        private string DescribeDeviceDriverLoad(InterruptDevice device)
        {
            var drivers = (this.trace?.Drivers ?? []).Where(driver => this.DeviceIdsOf(driver).Contains(device.InstanceId, StringComparer.OrdinalIgnoreCase)).ToList();
            if (drivers.Count == 0)
            {
                return string.Empty;
            }

            var seconds = Math.Max(0.001, (this.trace?.Duration ?? MeasureDuration).TotalSeconds);
            return this.Localize(
                "Interrupts_DeviceDriverLoadFormat",
                "Driver {0}: {1:F2} ms/s of interrupt time, mostly on CPU {2}",
                string.Join(", ", drivers.Select(driver => driver.Driver)),
                drivers.Sum(driver => driver.IsrMilliseconds + driver.DpcMilliseconds) / seconds,
                drivers[0].BusiestCpu);
        }

        private void BuildDeviceRows()
        {
            var managed = this.tweaks.GetManagedInstanceIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var managedRss = this.tweaks.GetManagedRssInstanceIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var reset = this.PresentResetDevices();
            this.HasChanges = managed.Count > 0 || managedRss.Count > 0;
            var count = this.topology?.LogicalProcessors.Count ?? 0;
            this.DeviceRows.Clear();
            this.RssRows.Clear();
            if (this.topology != null)
            {
                // Device-level guards do not depend on the core; probe with the last one, the core a user would pick.
                var probe = 1UL << (Math.Clamp(count, 1, 64) - 1);

                foreach (var device in this.devices.Where(IsListed))
                {
                    this.DeviceRows.Add(this.CreateDeviceRow(
                        device,
                        InterruptPolicy.RoleOf(device),
                        InterruptPolicy.CheckAffinity(device, probe, this.topology),
                        InterruptPolicy.CheckMsi(device, enable: !device.MsiEnabled),
                        managed.Contains(device.InstanceId),
                        count,
                        reset.ContainsKey(device.InstanceId)));
                }

                foreach (var adapter in this.adapters)
                {
                    this.RssRows.Add(this.CreateRssRow(adapter, InterruptPolicy.SuggestRssBase(this.topology, adapter, this.gameMask, this.devices), managedRss.Contains(adapter.InstanceId), reset.ContainsKey(adapter.InstanceId)));
                }
            }

            this.ShowUndoStatus();

            // Restarted devices already use their new values; the banner stays while any other change waits for Windows.
            var pending = this.tweaks.RestartPending;
            this.restartPendingAtOpen ??= pending;
            this.RestartPending = pending && (this.restartPendingAtOpen == true || !this.restartedSinceOpen.IsSupersetOf(this.writtenSinceOpen));

            this.drifts = this.tweaks.CheckDrift() ?? [];
            var hidden = this.drifts.Where(drift => drift.Hidden).Select(drift => drift.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var announced = reset.Where(item => !hidden.Contains(item.Key)).Select(item => item.Value).ToList();
            this.ResetText = announced.Count == 0
                ? string.Empty
                : this.Localize(
                    "Interrupts_BannerResetFormat",
                    "The interrupt settings chosen in ThreadPilot are no longer in effect for: {0}.",
                    string.Join(", ", announced));
            this.DriftText = string.Join(
                Environment.NewLine,
                this.drifts.Where(drift => !drift.Hidden && reset.ContainsKey(drift.InstanceId)).Select(drift =>
                {
                    var line = InterruptDriftMonitor.Describe(drift, reset[drift.InstanceId]);
                    return drift.Evidence.Count == 0 ? line : $"{line} ({InterruptDriftMonitor.DescribeEvidence(drift)})";
                }));
            this.GameConflictText = this.gameMask == 0
                ? string.Empty
                : string.Join(
                    Environment.NewLine,
                    InterruptPolicy.FindGameConflicts(this.devices, this.gameMask).Select(conflict => this.Localize(
                        "Interrupts_BannerConflictFormat",
                        "{0} sends its interrupts to {1}, cores the running game uses.",
                        conflict.Device.Name,
                        FormatCpus(conflict.OverlapMask))));

            // The per-CPU summary shows configuration too, so it follows every apply and restore.
            this.BuildLoadRows();
        }

        /// <summary>Bridges and root ports have no driver-level interrupt settings worth showing.</summary>
        private static bool IsListed(InterruptDevice device) => device.MsiCapable || device.DeviceClass != "System";

        private NetworkRssRow CreateRssRow(NetworkRssInfo adapter, int? suggested, bool managed, bool reset)
        {
            var blocked = !adapter.Connected ? this.DescribeGuard(InterruptGuardResult.NetworkWithoutLink)
                : adapter.Enabled == null || adapter.BaseProcessor == null ? this.Localize("Interrupts_RssNotExposed", "The driver does not expose RSS settings.")
                : suggested == null ? this.Localize("Interrupts_RssNoCore", "No suitable core in the range the driver accepts.")
                : suggested == adapter.BaseProcessor ? this.Localize("Interrupts_RssAlreadySet", "Already on the suggested core.")
                : string.Empty;
            // The device list tells two identical adapters apart ("#2"); the driver description does not.
            var device = this.devices.FirstOrDefault(item => item.InstanceId.Equals(adapter.InstanceId, StringComparison.OrdinalIgnoreCase));
            var name = device == null ? adapter.AdapterName : this.DisplayName(device);
            var row = new NetworkRssRow
            {
                Adapter = adapter,
                Name = name,
                StateText = adapter.Enabled switch
                {
                    true => this.Localize("Interrupts_RssOnFormat", "RSS on · first CPU {0} · up to {1} CPUs", adapter.BaseProcessor?.ToString(CultureInfo.CurrentCulture) ?? "?", adapter.MaxProcessors?.ToString(CultureInfo.CurrentCulture) ?? "?"),
                    false => this.Localize("Interrupts_RssOff", "RSS off: all receive work lands on one core"),
                    null => this.Localize("Interrupts_ModeNotExposed", "Not exposed"),
                },
                SuggestedText = suggested == null || blocked.Length > 0 ? string.Empty : this.Localize("Interrupts_RssSuggestedFormat", "Suggested first CPU: {0}", suggested.Value),
                CanApply = blocked.Length == 0,
                BlockedReason = blocked,
                IsManaged = managed,
                CanRestore = managed || reset,
            };
            row.ApplyCommand = new AsyncRelayCommand(() => this.WriteAsync(
                "RSS base",
                name,
                () => this.tweaks.ApplyRssAsync([new RssChange(adapter, suggested!.Value, adapter.MaxProcessors)])));
            row.RestoreCommand = new AsyncRelayCommand(() => this.WriteAsync(
                this.Localize("InterruptsView_Restore", "Restore"),
                name,
                () => this.tweaks.RestoreRssAsync([adapter.InstanceId]),
                [adapter.InstanceId]));
            return row;
        }

        private void BuildLayoutRows()
        {
            this.LayoutRows.Clear();
            var driverDefault = this.Localize("Interrupts_DriverDefault", "Driver default");
            foreach (var row in this.layoutPlan ?? [])
            {
                var status = row.Skip switch
                {
                    InterruptLayoutSkip.Disabled => this.Localize("Interrupts_SkipDisabled", "Skipped: device disabled"),
                    InterruptLayoutSkip.NetworkDisconnected => this.Localize("Interrupts_SkipNoLink", "Skipped: network without link"),
                    InterruptLayoutSkip.GpuAudio => this.Localize("Interrupts_SkipGpuAudio", "Skipped: GPU audio (HDMI/DisplayPort) stays with the driver"),
                    InterruptLayoutSkip.AudioUnused => this.Localize("Interrupts_SkipAudioUnused", "Skipped: audio device not in use"),
                    _ when row.AlreadySet => this.Localize("Interrupts_LayoutAlreadySet", "Already set"),
                    _ => this.Localize("Interrupts_LayoutWillSet", "Will be set"),
                };
                if (row.Skip == null && row.UsbAudio != null)
                {
                    status = this.Localize(
                        "Interrupts_LayoutUsbAudioFormat",
                        "{0}. On the audio core because it carries {1} and no mouse or keyboard",
                        status,
                        row.UsbAudio);
                }
                else if (row.Skip == null && row.MouseSharedWith != null)
                {
                    status = this.Localize(
                        "Interrupts_LayoutMouseSharedFormat",
                        "{0}. The mouse shares this controller with {1}: if you can, move one of them to a USB port of another controller",
                        status,
                        row.MouseSharedWith);
                }
                else if (row.Skip == null && row.Role == InterruptRole.UsbOther)
                {
                    status = this.Localize(
                        "Interrupts_LayoutUsbOtherFormat",
                        "{0}. Not on the core of the USB controller with the mouse",
                        status);
                }

                this.LayoutRows.Add(new InterruptLayoutPreviewRow(
                    this.DisplayName(row.Device),
                    row.Device.HasAffinity ? FormatCpus(row.Device.AffinityMask) : driverDefault,
                    row.Skip == null ? "CPU " + row.Cpu.ToString(CultureInfo.InvariantCulture) : "–",
                    status,
                    row.Skip == null && !row.AlreadySet,
                    row.Skip == null && row.MouseSharedWith != null));
            }

            this.HasLayoutPreview = this.LayoutRows.Count > 0;
            this.BuildCoreRows();
        }

        private async Task<bool> ApplyChangesAsync(IReadOnlyList<InterruptChange> changes, string action)
        {
            if (changes.Count == 0)
            {
                this.SetStatus(this.Localize("Interrupts_StatusNothingToChange", "Nothing to change: every device is already set."), false);
                return false;
            }

            // Values written by another tool are replaced only after the user says so, as on a single device.
            var managed = this.tweaks.GetManagedInstanceIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var foreign = changes.Where(change => change.Device.HasAffinity && !managed.Contains(change.Device.InstanceId))
                .Select(change => change.Device.Name)
                .ToList();
            if (foreign.Count > 0 && !this.ConfirmPrompt(
                this.Localize("Interrupts_ConfirmOverwriteFormat", "{0} already has an interrupt affinity set by another tool. Replace it? Windows must restart for the change to take effect.", string.Join(", ", foreign)),
                this.Localize("InterruptsView_LayoutTitle", "Suggested layout")))
            {
                return false;
            }

            return await this.WriteAsync(action, string.Join(", ", changes.Select(change => change.Device.Name)), () => this.tweaks.ApplyAsync(changes), changes.Select(change => change.Device.InstanceId));
        }

        private async Task ApplyDeviceAffinityAsync(InterruptDeviceRow row)
        {
            var cpu = row.SelectedCpu?.Cpu ?? -1;
            var mask = cpu < 0 ? 0UL : 1UL << cpu;
            if (mask != 0 && this.topology != null)
            {
                var guard = InterruptPolicy.CheckAffinity(row.Device, mask, this.topology);
                if (guard != InterruptGuardResult.Allowed)
                {
                    this.SetError(this.DescribeGuard(guard));
                    return;
                }
            }

            // Values written by another tool are shown, and replaced only after the user says so.
            if (mask != 0 && row.Device.HasAffinity && !row.IsManaged && !this.ConfirmPrompt(
                this.Localize("Interrupts_ConfirmOverwriteFormat", "{0} already has an interrupt affinity set by another tool. Replace it? Windows must restart for the change to take effect.", row.Name),
                row.Name))
            {
                return;
            }

            if (await this.WriteAsync(this.Localize("Activity_InterruptAffinity", "Interrupt affinity"), row.Name, () => this.tweaks.ApplyAsync([new InterruptChange(row.Device, mask, null)]), [row.Device.InstanceId]))
            {
                await this.OfferRestartAsync([row.Device]);
            }
        }

        private async Task ToggleMsiAsync(InterruptDeviceRow row)
        {
            // A device that does not really handle the other mode may not start after the restart.
            if (!this.ConfirmPrompt(
                this.Localize(
                    "Interrupts_ConfirmMsiFormat",
                    "{0}: {1}? Windows must restart for the change to take effect. If the device stops working, use Restore on this page, also in Safe Mode.",
                    row.Name,
                    row.MsiToggleText),
                row.Name))
            {
                return;
            }

            if (await this.WriteAsync("MSI", row.Name, () => this.tweaks.ApplyAsync([new InterruptChange(row.Device, null, !row.Device.MsiEnabled)]), [row.Device.InstanceId]))
            {
                await this.OfferRestartAsync([row.Device]);
            }
        }

        private async Task ToggleEnabledAsync(InterruptDeviceRow row)
        {
            var enable = row.Device.IsDisabled;
            if (!enable && !this.ConfirmPrompt(
                this.Localize("Interrupts_ConfirmDisableFormat", "Disable {0}? It stops working until you enable it again here or in Device Manager. {1}", row.Name, this.DescribeDisableEffects(row.Device)),
                row.Name))
            {
                return;
            }

            try
            {
                this.SetStatus(this.Localize("Interrupts_StatusApplying", "Applying..."));
                var result = await this.deviceControl.SetEnabledAsync(row.Device, enable);
                await this.ReportDeviceControlAsync(enable ? this.Localize("Activity_InterruptEnableDevice", "Enable device") : this.Localize("Activity_InterruptDisableDevice", "Disable device"), row.Name, result);
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_StatusFailedFormat", "{0}: not applied. {1}", row.Name, ex.Message), ex);
            }

            await this.RefreshDevicesAsync();
        }

        /// <summary>After a per-device change, offers to restart the device so it applies now, then measures again.</summary>
        private async Task OfferRestartAsync(IReadOnlyList<InterruptDevice> changed)
        {
            var restartable = changed.Where(device => this.deviceControl.Check(device, DeviceControlAction.Restart) == DeviceControlGuard.Allowed).ToList();
            if (restartable.Count == 0 || !this.ConfirmPrompt(
                this.Localize(
                    "Interrupts_ConfirmRestartFormat",
                    "Restart {0} now so the change applies without restarting Windows? {1} ThreadPilot then measures again.",
                    string.Join(", ", restartable.Select(this.DisplayName)),
                    this.DescribeRestartEffects(restartable)),
                this.Localize("Interrupts_RestartTitle", "Restart devices")))
            {
                return;
            }

            await this.RestartAndMeasureAsync(restartable);
        }

        private async Task RestartAndMeasureAsync(IReadOnlyList<InterruptDevice> changed)
        {
            var restartable = changed.Where(device => this.deviceControl.Check(device, DeviceControlAction.Restart) == DeviceControlGuard.Allowed).ToList();
            if (restartable.Count == 0)
            {
                return;
            }

            if (this.IsSampling)
            {
                return;
            }

            var restarted = false;
            var names = string.Join(", ", restartable.Select(this.DisplayName));
            try
            {
                // Measure stays off while devices restart: a sample taken meanwhile would be meaningless.
                this.IsSampling = true;
                this.SetStatus(this.Localize("Interrupts_StatusRestarting", "Restarting devices..."));
                var result = await this.deviceControl.RestartAsync(restartable);
                var waiting = restartable.Where(device => result.PendingInstanceIds.Contains(device.InstanceId, StringComparer.OrdinalIgnoreCase)).ToList();
                var waitingNames = string.Join(", ", waiting.Select(this.DisplayName));
                restarted = await this.ReportDeviceControlAsync(this.Localize("Interrupts_RestartTitle", "Restart devices"), waiting.Count > 0 ? waitingNames : names, result);
                if (restarted)
                {
                    this.restartedSinceOpen.UnionWith(restartable.Except(waiting).Where(_ => waiting.Count > 0 || !result.RestartRequired).Select(device => device.InstanceId));
                    this.awaitingRestart.ExceptWith(restartable.Except(waiting).Select(this.DisplayName));
                    this.awaitingRestart.UnionWith(waiting.Select(this.DisplayName));
                    this.RestartPendingDevices = this.awaitingRestart.Count == 0
                        ? string.Empty
                        : this.Localize("Interrupts_RestartNeededFormat", "Waiting for a Windows restart: {0}.", string.Join(", ", this.awaitingRestart));
                }
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_StatusFailedFormat", "{0}: not applied. {1}", names, ex.Message), ex);
            }
            finally
            {
                this.IsSampling = false;
            }

            // Also after a failure: some devices may have restarted, and the failed one may be stopped.
            await this.RefreshDevicesAsync();
            if (restarted)
            {
                await this.MeasureAsync();
            }
        }

        private string DescribeRestartEffects(IReadOnlyList<InterruptDevice> affected)
        {
            var effects = new List<string>();
            var roles = affected.Select(InterruptPolicy.RoleOf).ToHashSet();
            if (roles.Contains(InterruptRole.Gpu))
            {
                effects.Add(this.Localize("Interrupts_EffectGpu", "The screen goes black for a few seconds."));
            }

            if (roles.Contains(InterruptRole.Usb))
            {
                effects.Add(this.Localize("Interrupts_EffectUsb", "Keyboard, mouse and other USB devices on that controller stop for a few seconds."));
            }

            if (roles.Contains(InterruptRole.Network))
            {
                effects.Add(this.Localize("Interrupts_EffectNetwork", "The network drops for a few seconds."));
            }

            if (roles.Contains(InterruptRole.Audio))
            {
                effects.Add(this.Localize("Interrupts_EffectAudio", "Audio stops for a moment."));
            }

            return string.Join(" ", effects);
        }

        private string DescribeDisableEffects(InterruptDevice device) => InterruptPolicy.RoleOf(device) switch
        {
            InterruptRole.Gpu => this.Localize("Interrupts_DisableEffectGpu", "The screen can stay black: if this is your only graphics card, you may not see this window to enable it again."),
            InterruptRole.Usb => this.Localize("Interrupts_DisableEffectUsb", "Keyboard and mouse on this controller stop working: keep another keyboard or mouse at hand, or you may be unable to enable it again until Windows restarts."),
            InterruptRole.Network => this.Localize("Interrupts_DisableEffectNetwork", "This PC loses the network on this adapter."),
            InterruptRole.Audio => this.Localize("Interrupts_DisableEffectAudio", "Sound on this device stops."),
            _ => string.Empty,
        };

        private async Task<bool> ReportDeviceControlAsync(string action, string target, DeviceControlResult result)
        {
            if (!result.Success)
            {
                this.SetError(this.Localize("Interrupts_StatusFailedFormat", "{0}: not applied. {1}", target, result.Error ?? string.Empty));
                await this.LogUserActionAsync("InterruptTweakFailed", $"{action}: {target}: {result.Error}", this.Localize("MainWindow_NavInterrupts", "Interrupts"));
                return false;
            }

            this.SetStatus(
                result.RestartRequired
                    ? this.Localize("Interrupts_StatusDoneFormat", "{0}: done. Restart Windows for the change to take effect.", target)
                    : this.Localize("Interrupts_StatusDeviceDoneFormat", "{0}: done.", target),
                false);
            await this.LogUserActionAsync("InterruptTweakApplied", $"{action}: {target}{(result.RestartRequired ? " (Windows restart required)" : string.Empty)}", this.Localize("MainWindow_NavInterrupts", "Interrupts"));
            return true;
        }

        private async Task RestoreAsync(string instanceId, string name, InterruptDevice? device = null)
        {
            if (await this.WriteAsync(this.Localize("InterruptsView_Restore", "Restore"), name, () => this.tweaks.RestoreAsync([instanceId]), [instanceId]) && device != null)
            {
                await this.OfferRestartAsync([device]);
            }
        }

        private async Task<bool> WriteAsync(string action, string target, Func<Task<InterruptWriteResult>> write, IEnumerable<string>? instanceIds = null)
        {
            bool success;
            try
            {
                this.SetStatus(this.Localize("Interrupts_StatusApplying", "Applying..."));
                var result = await write();
                success = result.Success;
                if (success)
                {
                    // On restore, Failures carries notes about later external changes that were kept.
                    var done = this.Localize("Interrupts_StatusDoneFormat", "{0}: done. Restart Windows for the change to take effect.", target);
                    this.SetStatus(result.Failures.Count == 0 ? done : done + " " + string.Join("; ", result.Failures), false);
                    // Without the ids (restore all) every device counts as waiting for Windows.
                    this.writtenSinceOpen.UnionWith(instanceIds ?? ["*"]);
                    // A device restarted earlier runs the old values again until its next restart.
                    this.restartedSinceOpen.ExceptWith(instanceIds ?? []);
                    await this.LogUserActionAsync("InterruptTweakApplied", $"{action}: {target}", this.Localize("MainWindow_NavInterrupts", "Interrupts"));
                }
                else
                {
                    var failures = string.Join("; ", result.Failures);
                    this.SetError(this.Localize("Interrupts_StatusFailedFormat", "{0}: not applied. {1}", target, failures));
                    await this.LogUserActionAsync("InterruptTweakFailed", $"{action}: {target}: {failures}", this.Localize("MainWindow_NavInterrupts", "Interrupts"));
                }
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_StatusFailedFormat", "{0}: not applied. {1}", target, ex.Message), ex);
                await this.LogUserActionAsync("InterruptTweakFailed", $"{action}: {target}: {ex.Message}", this.Localize("MainWindow_NavInterrupts", "Interrupts"));
                return false;
            }

            await this.RefreshDevicesAsync();
            return success;
        }

        private InterruptBaseline? LoadBaseline()
        {
            try
            {
                return File.Exists(this.BaselinePath)
                    ? JsonSerializer.Deserialize<InterruptBaseline>(File.ReadAllText(this.BaselinePath))
                    : null;
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not read the interrupt baseline");
                return null;
            }
        }

        private void SaveBaseline(InterruptBaseline value)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(this.BaselinePath)!);
                File.WriteAllText(this.BaselinePath, JsonSerializer.Serialize(value));
            }
            catch (Exception ex)
            {
                // Only the comparison across app restarts is lost.
                this.Logger.LogWarning(ex, "Could not save the interrupt baseline");
            }
        }

        private string Localize(string key, string fallback, params object[] arguments)
        {
            var localized = this.localizationService.GetString(key);
            var format = string.IsNullOrWhiteSpace(localized) || string.Equals(localized, key, StringComparison.Ordinal)
                ? fallback
                : localized;
            return arguments.Length == 0
                ? format
                : string.Format(CultureInfo.CurrentCulture, format, arguments);
        }

        private void OnLanguageChanged(object? sender, string language)
        {
            try
            {
                this.BuildSortOptions();
                this.BuildLoadRows();
                this.BuildDriverRows();
                this.BuildDeviceRows();
                this.BuildLayoutRows();
                this.OnPropertyChanged(nameof(this.MeasuringText));
            }
            catch (Exception ex)
            {
                this.Logger.LogDebug(ex, "Interrupts page text refresh failed");
            }
        }
    }

    /// <summary>The reference measurement later ones are compared with, kept across app restarts.</summary>
    public sealed record InterruptBaseline(DateTime TakenLocal, List<CpuInterruptLoad> Cpus);

    public sealed record DeltaBadge(string Text, DeltaKind Kind)
    {
        public static DeltaBadge None { get; } = new(string.Empty, DeltaKind.None);
    }

    public sealed record SortOption(CpuSortOrder Value, string Label)
    {
        public override string ToString() => this.Label;
    }

    public sealed record CpuLoadRow(string CpuText, double ProgramsWidth, double DriverWidth, string DetailText, bool IsHot, bool IsPlaceholder, DeltaBadge Delta)
    {
        public IReadOnlyList<PlacementDevice> Devices { get; init; } = [];

        public string MeasuredText { get; init; } = string.Empty;

        public string ConfiguredText { get; init; } = string.Empty;

        public string DriversText { get; init; } = string.Empty;

        public override string ToString() => $"{this.CpuText}, {this.DetailText}";
    }

    /// <summary>A device whose explicit affinity includes a CPU; the id links to its card.</summary>
    public sealed record PlacementDevice(string InstanceId, string Name, string LinkName)
    {
        public override string ToString() => this.Name;
    }

    public sealed record DriverLoadRow(string Driver, string DevicesText, string TimeText, string DetailText, double ShareWidth, string WarningText)
    {
        public override string ToString() => $"{this.Driver}, {this.TimeText}";
    }

    public sealed record CpuChoice(int Cpu, string Label)
    {
        public override string ToString() => this.Label;
    }

    public sealed record InterruptLayoutPreviewRow(string DeviceName, string FromText, string CpuText, string StatusText, bool WillChange, bool HasWarning = false)
    {
        public override string ToString() => $"{this.DeviceName}, {this.CpuText}, {this.StatusText}";
    }

    /// <summary>Measured numbers of one core, one value per round.</summary>
    public sealed record CoreMeasurementRow(string CpuText, string FixedText, string WakeText)
    {
        public override string ToString() => this.CpuText;
    }

    public partial class InterruptDeviceRow : ObservableObject
    {
        [ObservableProperty]
        private CpuChoice? selectedCpu;

        public required InterruptDevice Device { get; init; }

        public string Name { get; init; } = string.Empty;

        public string RoleText { get; init; } = string.Empty;

        public string ModeText { get; init; } = string.Empty;

        /// <summary>Gets the interrupt types the hardware reports; empty when Windows does not say.</summary>
        public string HardwareText { get; init; } = string.Empty;

        public string AffinityText { get; init; } = string.Empty;

        public DeviceStatusKind StatusKind { get; init; }

        public string StatusText { get; init; } = string.Empty;

        public string DriverLoadText { get; init; } = string.Empty;

        public bool IsManaged { get; init; }

        /// <summary>Gets a value indicating whether ThreadPilot recorded an original value, also when its own is no longer in place.</summary>
        public bool CanRestore { get; init; }

        /// <summary>Gets a value indicating whether the row is shown only (storage, spread policy from the driver).</summary>
        public bool IsReadOnly { get; init; }

        public bool CanSetAffinity { get; init; }

        public string AffinityBlockedReason { get; init; } = string.Empty;

        public bool CanToggleMsi { get; init; }

        public string MsiBlockedReason { get; init; } = string.Empty;

        public string MsiToggleText { get; init; } = string.Empty;

        public bool CanToggleEnabled { get; init; }

        public string EnableToggleText { get; init; } = string.Empty;

        public string EnableBlockedReason { get; init; } = string.Empty;

        public IReadOnlyList<CpuChoice> CpuChoices { get; init; } = [];

        public IAsyncRelayCommand? ApplyCommand { get; set; }

        public IAsyncRelayCommand? ToggleMsiCommand { get; set; }

        public IAsyncRelayCommand? ToggleEnabledCommand { get; set; }

        public IAsyncRelayCommand? RestoreCommand { get; set; }

        public override string ToString() => this.Name;
    }

    public sealed class NetworkRssRow
    {
        public required NetworkRssInfo Adapter { get; init; }

        public string Name { get; init; } = string.Empty;

        public string StateText { get; init; } = string.Empty;

        public string SuggestedText { get; init; } = string.Empty;

        public bool CanApply { get; init; }

        public string BlockedReason { get; init; } = string.Empty;

        public bool IsManaged { get; init; }

        /// <summary>Gets a value indicating whether ThreadPilot recorded an original value, also when its own is no longer in place.</summary>
        public bool CanRestore { get; init; }

        public IAsyncRelayCommand? ApplyCommand { get; set; }

        public IAsyncRelayCommand? RestoreCommand { get; set; }

        public override string ToString() => this.Name;
    }
}
