namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Globalization;
    using System.Linq;
    using System.Threading.Tasks;
    using System.Windows;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    /// <summary>
    /// Interrupts and latency page: per-CPU driver load, device interrupt affinity and MSI, suggested layout,
    /// network RSS. Reads go through IInterruptDiagnosticsService, every write through IInterruptTweakService.
    /// The load is sampled only when the page is opened or the user asks, never on a timer.
    /// </summary>
    public partial class InterruptsViewModel : BaseViewModel
    {
        private const double BarPixelsPerPercent = 2.4;
        private static readonly TimeSpan SampleDuration = TimeSpan.FromSeconds(2);

        private readonly IInterruptDiagnosticsService diagnostics;
        private readonly IInterruptTweakService tweaks;
        private readonly ICpuTopologyProvider topologyProvider;
        private readonly ILocalizationService localizationService;
        private readonly IGameSessionService? gameSessionService;

        private CpuTopologySnapshot? topology;
        private ulong gameMask;
        private IReadOnlyList<CpuInterruptLoad> loads = [];
        private IReadOnlyList<InterruptDevice> devices = [];
        private IReadOnlyList<NetworkRssInfo> adapters = [];
        private IReadOnlyList<InterruptLayoutRow>? layoutPlan;

        [ObservableProperty]
        private bool isSampling;

        [ObservableProperty]
        private string verdictText = string.Empty;

        [ObservableProperty]
        private bool restartPending;

        [ObservableProperty]
        private string resetByDriverText = string.Empty;

        [ObservableProperty]
        private string gameConflictText = string.Empty;

        [ObservableProperty]
        private bool hasLayoutPreview;

        public InterruptsViewModel(
            IInterruptDiagnosticsService diagnostics,
            IInterruptTweakService tweaks,
            ICpuTopologyProvider topologyProvider,
            ILocalizationService localizationService,
            ILogger<InterruptsViewModel> logger,
            IEnhancedLoggingService? enhancedLoggingService = null,
            IActivityAuditService? activityAuditService = null,
            IGameSessionService? gameSessionService = null)
            : base(logger, enhancedLoggingService, activityAuditService)
        {
            this.diagnostics = diagnostics;
            this.tweaks = tweaks;
            this.topologyProvider = topologyProvider;
            this.localizationService = localizationService;
            this.gameSessionService = gameSessionService;
            this.localizationService.LanguageChanged += this.OnLanguageChanged;
        }

        public ObservableCollection<CpuLoadRow> CpuLoads { get; } = new();

        public ObservableCollection<InterruptDeviceRow> DeviceRows { get; } = new();

        public ObservableCollection<InterruptLayoutPreviewRow> LayoutRows { get; } = new();

        public ObservableCollection<NetworkRssRow> RssRows { get; } = new();

        internal Func<string, string, bool> ConfirmPrompt { get; set; } = (message, title) =>
            ThreadPilot.Helpers.AppMessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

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

            await this.RefreshDevicesAsync();
            await this.SampleLoadAsync();
        }

        [RelayCommand]
        public async Task SampleLoadAsync()
        {
            if (this.IsSampling)
            {
                return;
            }

            try
            {
                this.IsSampling = true;
                this.loads = await this.diagnostics.SampleLoadAsync(SampleDuration);
                this.BuildLoadRows();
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

        [RelayCommand]
        public void PreviewLayout()
        {
            if (this.topology == null)
            {
                return;
            }

            try
            {
                this.SetLayoutPlan(InterruptPolicy.PlanLayout(this.topology, this.devices, this.gameMask));
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_StatusLayoutFailed", "Could not compute a suggested layout."), ex);
            }
        }

        [RelayCommand]
        public async Task ApplyLayoutAsync()
        {
            var changes = (this.layoutPlan ?? [])
                .Where(row => row.Skip == null && !row.AlreadySet)
                .Select(row => new InterruptChange(row.Device, row.Mask, null))
                .ToList();
            if (await this.ConfirmAndApplyAsync(changes, "Suggested layout"))
            {
                this.SetLayoutPlan(null);
            }
        }

        /// <summary>Applies the suggested layout again to the devices whose values a driver update removed.</summary>
        [RelayCommand]
        public async Task ApplyAgainAsync()
        {
            if (this.topology == null)
            {
                return;
            }

            var reset = this.tweaks.GetResetByDriverInstanceIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var changes = InterruptPolicy.PlanLayout(this.topology, this.devices, this.gameMask)
                .Where(row => row.Skip == null && !row.AlreadySet && reset.Contains(row.Device.InstanceId))
                .Select(row => new InterruptChange(row.Device, row.Mask, null))
                .ToList();
            await this.ConfirmAndApplyAsync(changes, "Apply again after driver reset");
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

            await this.WriteAsync("Restore all", this.Localize("Interrupts_AllDevices", "All devices"), () => this.tweaks.RestoreAllAsync());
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
            _ => result.ToString(),
        };

        internal InterruptDeviceRow CreateDeviceRow(
            InterruptDevice device,
            InterruptRole? role,
            InterruptGuardResult affinityGuard,
            InterruptGuardResult msiGuard,
            bool managed,
            int logicalProcessorCount)
        {
            var driverDefault = this.Localize("Interrupts_DriverDefault", "Driver default");
            var choices = new List<CpuChoice> { new(-1, driverDefault) };
            choices.AddRange(Enumerable.Range(0, Math.Min(logicalProcessorCount, 64)).Select(cpu => new CpuChoice(cpu, "CPU " + cpu.ToString(CultureInfo.InvariantCulture))));
            var current = device.HasAffinity && ulong.IsPow2(device.AffinityMask)
                ? (int)ulong.TrailingZeroCount(device.AffinityMask)
                : -1;

            var row = new InterruptDeviceRow
            {
                Device = device,
                Name = device.Name,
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
                AffinityText = device.HasAffinity ? FormatCpus(device.AffinityMask) : driverDefault,
                IsManaged = managed,
                IsReadOnly = affinityGuard is InterruptGuardResult.StorageController or InterruptGuardResult.SpreadPolicyFromDriver,
                CanSetAffinity = affinityGuard == InterruptGuardResult.Allowed,
                AffinityBlockedReason = this.DescribeGuard(affinityGuard),
                CanToggleMsi = msiGuard == InterruptGuardResult.Allowed,
                MsiBlockedReason = this.DescribeGuard(msiGuard),
                MsiToggleText = device.MsiEnabled
                    ? this.Localize("Interrupts_MsiTurnOff", "Turn MSI off")
                    : this.Localize("Interrupts_MsiTurnOn", "Turn MSI on"),
                CpuChoices = choices,
            };
            row.SelectedCpu = choices.First(choice => choice.Cpu == current);
            row.ApplyCommand = new AsyncRelayCommand(() => this.ApplyDeviceAffinityAsync(row));
            row.ToggleMsiCommand = new AsyncRelayCommand(() => this.ToggleMsiAsync(row));
            row.RestoreCommand = new AsyncRelayCommand(() => this.RestoreAsync(row.Device.InstanceId, row.Name));
            return row;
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

        private static string FormatCpus(ulong mask) =>
            "CPU " + string.Join(", ", Enumerable.Range(0, 64).Where(cpu => (mask & (1UL << cpu)) != 0));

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
            }

            this.BuildDeviceRows();
        }

        private void BuildLoadRows()
        {
            this.CpuLoads.Clear();
            foreach (var load in this.loads)
            {
                var driver = Math.Max(0, load.InterruptDpcPercent);
                var programs = Math.Max(0, load.BusyPercent - driver);
                this.CpuLoads.Add(new CpuLoadRow(
                    "CPU " + load.Cpu.ToString(CultureInfo.InvariantCulture),
                    programs * BarPixelsPerPercent,
                    driver * BarPixelsPerPercent,
                    this.Localize("Interrupts_LoadDetailFormat", "Programs {0:F1}% · drivers {1:F1}% · {2:N0} interrupts/s", programs, driver, load.InterruptsPerSecond)));
            }

            this.VerdictText = this.loads.Count == 0 ? string.Empty : this.DescribeVerdict(InterruptPolicy.FindHotCore(this.loads));
        }

        private void BuildDeviceRows()
        {
            var managed = this.tweaks.GetManagedInstanceIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var count = this.topology?.LogicalProcessors.Count ?? 0;
            this.DeviceRows.Clear();
            this.RssRows.Clear();
            if (this.topology != null)
            {
                // Device-level guards do not depend on the core; probe with the last one, the core a user would pick.
                var probe = 1UL << (Math.Clamp(count, 1, 64) - 1);
                // Bridges and root ports have no driver-level interrupt settings worth showing.
                foreach (var device in this.devices.Where(device => device.MsiCapable || device.DeviceClass != "System"))
                {
                    this.DeviceRows.Add(this.CreateDeviceRow(
                        device,
                        InterruptPolicy.RoleOf(device),
                        InterruptPolicy.CheckAffinity(device, probe, this.topology),
                        InterruptPolicy.CheckMsi(device),
                        managed.Contains(device.InstanceId),
                        count));
                }

                foreach (var adapter in this.adapters)
                {
                    this.RssRows.Add(this.CreateRssRow(adapter, InterruptPolicy.SuggestRssBase(this.topology, adapter, this.gameMask), managed.Contains(adapter.InstanceId)));
                }
            }

            this.RestartPending = this.tweaks.RestartPending;
            // Only present devices: a removed card also reads as "back to the original", but no driver reset it.
            var present = this.devices.Select(device => (device.InstanceId, device.Name))
                .Concat(this.adapters.Select(adapter => (adapter.InstanceId, Name: adapter.AdapterName)))
                .GroupBy(item => item.InstanceId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase);
            var reset = this.tweaks.GetResetByDriverInstanceIds().Where(present.ContainsKey).ToList();
            this.ResetByDriverText = reset.Count == 0
                ? string.Empty
                : this.Localize(
                    "Interrupts_BannerResetFormat",
                    "A driver update removed ThreadPilot's interrupt settings for: {0}.",
                    string.Join(", ", reset.Select(id => present[id])));
            this.GameConflictText = this.gameMask == 0
                ? string.Empty
                : string.Join(
                    Environment.NewLine,
                    InterruptPolicy.FindGameConflicts(this.devices, this.gameMask).Select(conflict => this.Localize(
                        "Interrupts_BannerConflictFormat",
                        "{0} sends its interrupts to {1}, cores the running game uses.",
                        conflict.Device.Name,
                        FormatCpus(conflict.OverlapMask))));
        }

        private NetworkRssRow CreateRssRow(NetworkRssInfo adapter, int? suggested, bool managed)
        {
            var blocked = !adapter.Connected ? this.DescribeGuard(InterruptGuardResult.NetworkWithoutLink)
                : adapter.Enabled == null ? this.Localize("Interrupts_RssNotExposed", "The driver does not expose RSS settings.")
                : suggested == null ? this.Localize("Interrupts_RssNoCore", "No suitable core in the range the driver accepts.")
                : suggested == adapter.BaseProcessor ? this.Localize("Interrupts_RssAlreadySet", "Already on the suggested core.")
                : string.Empty;
            var row = new NetworkRssRow
            {
                Adapter = adapter,
                Name = adapter.AdapterName,
                StateText = adapter.Enabled switch
                {
                    true => this.Localize("Interrupts_RssOnFormat", "RSS on · first CPU {0} · up to {1} CPUs", adapter.BaseProcessor?.ToString(CultureInfo.CurrentCulture) ?? "?", adapter.MaxProcessors?.ToString(CultureInfo.CurrentCulture) ?? "?"),
                    false => this.Localize("Interrupts_RssOff", "RSS off: all receive work lands on one core"),
                    null => this.Localize("Interrupts_ModeNotExposed", "Not exposed"),
                },
                SuggestedText = suggested == null ? string.Empty : this.Localize("Interrupts_RssSuggestedFormat", "Suggested first CPU: {0}", suggested.Value),
                CanApply = blocked.Length == 0,
                BlockedReason = blocked,
                IsManaged = managed,
            };
            row.ApplyCommand = new AsyncRelayCommand(() => this.WriteAsync(
                "RSS base",
                adapter.AdapterName,
                () => this.tweaks.ApplyRssAsync([new RssChange(adapter, suggested!.Value, adapter.MaxProcessors)])));
            row.RestoreCommand = new AsyncRelayCommand(() => this.RestoreAsync(adapter.InstanceId, adapter.AdapterName));
            return row;
        }

        private void BuildLayoutRows()
        {
            this.LayoutRows.Clear();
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
                this.LayoutRows.Add(new InterruptLayoutPreviewRow(row.Device.Name, "CPU " + row.Cpu.ToString(CultureInfo.InvariantCulture), status));
            }

            this.HasLayoutPreview = this.LayoutRows.Count > 0;
        }

        private async Task<bool> ConfirmAndApplyAsync(IReadOnlyList<InterruptChange> changes, string action)
        {
            if (changes.Count == 0)
            {
                this.SetStatus(this.Localize("Interrupts_StatusNothingToChange", "Nothing to change: every device is already set."), false);
                return false;
            }

            if (!this.ConfirmPrompt(
                this.Localize(
                    "Interrupts_ConfirmLayoutFormat",
                    "ThreadPilot will set the interrupt core of {0} devices. Windows must restart for the change to take effect. If a device stops working, use Restore on this page, also in Safe Mode. Continue?",
                    changes.Count),
                this.Localize("InterruptsView_LayoutTitle", "Suggested layout")))
            {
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

            return await this.WriteAsync(action, string.Join(", ", changes.Select(change => change.Device.Name)), () => this.tweaks.ApplyAsync(changes));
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

            await this.WriteAsync("Interrupt affinity", row.Name, () => this.tweaks.ApplyAsync([new InterruptChange(row.Device, mask, null)]));
        }

        private Task ToggleMsiAsync(InterruptDeviceRow row)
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
                return Task.CompletedTask;
            }

            return this.WriteAsync("MSI", row.Name, () => this.tweaks.ApplyAsync([new InterruptChange(row.Device, null, !row.Device.MsiEnabled)]));
        }

        private Task RestoreAsync(string instanceId, string name) =>
            this.WriteAsync("Restore", name, () => this.tweaks.RestoreAsync([instanceId]));

        private async Task<bool> WriteAsync(string action, string target, Func<Task<InterruptWriteResult>> write)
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
                    await this.LogUserActionAsync("InterruptTweakApplied", $"{action}: {target}", "Interrupts");
                }
                else
                {
                    var failures = string.Join("; ", result.Failures);
                    this.SetError(this.Localize("Interrupts_StatusFailedFormat", "{0}: not applied. {1}", target, failures));
                    await this.LogUserActionAsync("InterruptTweakFailed", $"{action}: {target}: {failures}", "Interrupts");
                }
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("Interrupts_StatusFailedFormat", "{0}: not applied. {1}", target, ex.Message), ex);
                await this.LogUserActionAsync("InterruptTweakFailed", $"{action}: {target}: {ex.Message}", "Interrupts");
                return false;
            }

            await this.RefreshDevicesAsync();
            return success;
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
                this.BuildLoadRows();
                this.BuildDeviceRows();
                this.BuildLayoutRows();
            }
            catch (Exception ex)
            {
                this.Logger.LogDebug(ex, "Interrupts page text refresh failed");
            }
        }
    }

    public sealed record CpuLoadRow(string CpuText, double ProgramsWidth, double DriverWidth, string DetailText);

    public sealed record CpuChoice(int Cpu, string Label)
    {
        public override string ToString() => this.Label;
    }

    public sealed record InterruptLayoutPreviewRow(string DeviceName, string CpuText, string StatusText);

    public partial class InterruptDeviceRow : ObservableObject
    {
        [ObservableProperty]
        private CpuChoice? selectedCpu;

        public required InterruptDevice Device { get; init; }

        public string Name { get; init; } = string.Empty;

        public string RoleText { get; init; } = string.Empty;

        public string ModeText { get; init; } = string.Empty;

        public string AffinityText { get; init; } = string.Empty;

        public bool IsManaged { get; init; }

        /// <summary>Gets a value indicating whether the row is shown only (storage, spread policy from the driver).</summary>
        public bool IsReadOnly { get; init; }

        public bool CanSetAffinity { get; init; }

        public string AffinityBlockedReason { get; init; } = string.Empty;

        public bool CanToggleMsi { get; init; }

        public string MsiBlockedReason { get; init; } = string.Empty;

        public string MsiToggleText { get; init; } = string.Empty;

        public IReadOnlyList<CpuChoice> CpuChoices { get; init; } = [];

        public IAsyncRelayCommand? ApplyCommand { get; set; }

        public IAsyncRelayCommand? ToggleMsiCommand { get; set; }

        public IAsyncRelayCommand? RestoreCommand { get; set; }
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

        public IAsyncRelayCommand? ApplyCommand { get; set; }

        public IAsyncRelayCommand? RestoreCommand { get; set; }
    }
}
