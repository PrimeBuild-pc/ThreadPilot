namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.ObjectModel;
    using System.Globalization;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Services;
    using ThreadPilot.Helpers;

    public partial class SystemTweaksViewModel : BaseViewModel
    {
        private readonly ISystemTweaksService systemTweaksService;
        private readonly INotificationService notificationService;
        private readonly ILocalizationService localizationService;

        [ObservableProperty]
        private ObservableCollection<SystemTweakItem> tweakItems = new();

        [ObservableProperty]
        private bool isRefreshing;

        [ObservableProperty]
        private string refreshStatusText = UiText.Text("Msg_LogViewer_Ready", "Ready");

        public SystemTweaksViewModel(
            ISystemTweaksService systemTweaksService,
            INotificationService notificationService,
            ILocalizationService localizationService,
            ILogger<SystemTweaksViewModel> logger,
            IEnhancedLoggingService? enhancedLoggingService = null,
            IActivityAuditService? activityAuditService = null,
            IApplicationSettingsService? settingsService = null,
            IGameSessionService? gameSessionService = null,
            IPowerPlanService? powerPlanService = null,
            ICpuTopologyService? cpuTopologyService = null)
            : base(logger, enhancedLoggingService, activityAuditService)
        {
            this.systemTweaksService = systemTweaksService;
            this.notificationService = notificationService;
            this.localizationService = localizationService;
            this.settingsService = settingsService;
            this.gameSessionService = gameSessionService;
            this.powerPlanService = powerPlanService;
            this.cpuTopologyService = cpuTopologyService;

            this.systemTweaksService.TweakStatusChanged += this.OnTweakStatusChanged;
            this.localizationService.LanguageChanged += this.OnLanguageChanged;
            if (settingsService != null)
            {
                settingsService.SettingsChanged += this.OnGameBoostSettingsChanged;
            }

            if (powerPlanService != null)
            {
                powerPlanService.PowerPlanChanged += this.OnPowerPlanChanged;
            }

            this.InitializeTweakItems();
        }

        private void InitializeTweakItems()
        {
            this.TweakItems = new ObservableCollection<SystemTweakItem>(
                Enum.GetValues<SystemTweak>()
                .Where(type => type != SystemTweak.Hags || this.systemTweaksService.IsHagsSupported())
                .Select(type => new SystemTweakItem
                {
                    TweakType = type,
                    IsGuidedAction = SystemTweakActions.IsGuided(type),
                    ToggleCommand = new AsyncRelayCommand<SystemTweakItem>(this.ToggleTweakAsync),
                    ActionCommand = new AsyncRelayCommand<SystemTweakItem>(this.OpenTweakSettingsAsync),
                }));
            foreach (var item in this.TweakItems)
            {
                item.PropertyChanged += this.OnTweakItemChanged;
            }

            this.ApplyLocalizedTweakText();
        }

        [RelayCommand]
        public async Task LoadAsync()
        {
            await this.LoadGameBoostAsync();
            await this.RefreshAllTweaksAsync();
        }

        [RelayCommand]
        public async Task RefreshAllTweaksAsync()
        {
            try
            {
                await InvokeOnUiAsync(() =>
                {
                    this.IsRefreshing = true;
                    this.RefreshStatusText = this.Localize("SystemTweaks_StatusRefreshing", "Refreshing system tweaks...");
                });

                await Task.WhenAll(this.TweakItems.Select(this.UpdateTweakItemStatusAsync));

                await InvokeOnUiAsync(() =>
                {
                    this.RefreshStatusText = this.Localize(
                        "SystemTweaks_StatusLastRefreshedFormat",
                        "Last refreshed: {0}",
                        DateTime.Now.ToString("T"));
                });
            }
            catch (Exception ex)
            {
                await InvokeOnUiAsync(() =>
                {
                    this.SetError(this.Localize("SystemTweaks_StatusRefreshFailed", "Failed to refresh system tweaks"), ex);
                    this.RefreshStatusText = this.Localize("SystemTweaks_StatusRefreshFailedShort", "Refresh failed");
                });
            }
            finally
            {
                await InvokeOnUiAsync(() =>
                {
                    this.IsRefreshing = false;
                });
            }
        }

        private async Task UpdateTweakItemStatusAsync(SystemTweakItem item)
        {
            try
            {
                TweakStatus status = item.TweakType switch
                {
                    SystemTweak.BackgroundRecording => await this.systemTweaksService.GetBackgroundRecordingStatusAsync(),
                    SystemTweak.GameMode => await this.systemTweaksService.GetGameModeStatusAsync(),
                    SystemTweak.CoreParking => await this.systemTweaksService.GetCoreParkingStatusAsync(),
                    SystemTweak.CStates => await this.systemTweaksService.GetCStatesStatusAsync(),
                    SystemTweak.MemoryIntegrity => await this.systemTweaksService.GetMemoryIntegrityStatusAsync(),
                    SystemTweak.WindowedOptimizations when !SystemTweakActions.IsGuided(SystemTweak.WindowedOptimizations) => await this.systemTweaksService.GetWindowedOptimizationsStatusAsync(),
                    SystemTweak.Hags when !SystemTweakActions.IsGuided(SystemTweak.Hags) => await this.systemTweaksService.GetHagsStatusAsync(),
                    SystemTweak.Hags or SystemTweak.WindowedOptimizations => new TweakStatus
                    {
                        IsAvailable = true,
                        StatusText = this.Localize("SystemTweaks_StatusManagedByWindows", "Managed by Windows"),
                    },
                    SystemTweak.UsbSelectiveSuspend => await this.systemTweaksService.GetUsbSelectiveSuspendStatusAsync(),
                    SystemTweak.PointerPrecision => await this.systemTweaksService.GetPointerPrecisionStatusAsync(),
                    SystemTweak.AccessibilityShortcuts => await this.systemTweaksService.GetAccessibilityShortcutsStatusAsync(),
                    SystemTweak.EthernetPowerSaving => await this.systemTweaksService.GetEthernetPowerSavingStatusAsync(),
                    SystemTweak.InterruptModeration => await this.systemTweaksService.GetInterruptModerationStatusAsync(),
                    SystemTweak.GpuMsiMode => await this.systemTweaksService.GetGpuMsiModeStatusAsync(),
                    SystemTweak.SysMain => await this.systemTweaksService.GetSysMainStatusAsync(),
                    SystemTweak.Prefetch => await this.systemTweaksService.GetPrefetchStatusAsync(),
                    SystemTweak.PowerThrottling => await this.systemTweaksService.GetPowerThrottlingStatusAsync(),
                    SystemTweak.HighSchedulingCategory => await this.systemTweaksService.GetHighSchedulingCategoryStatusAsync(),
                    SystemTweak.MenuShowDelay => await this.systemTweaksService.GetMenuShowDelayStatusAsync(),
                    _ => new TweakStatus { IsAvailable = false, ErrorMessage = UiText.Text("Msg_SystemTweaks_UnknownTweakType", "Unknown tweak type") },
                };

                item.IsUnset = status.IsUnset;
                item.PowerSources = status.PowerSources;
                item.IsEnabled = status.IsEnabled;
                item.IsAvailable = status.IsAvailable;
                item.IsUnsupported = status.IsUnsupported;
                item.ErrorMessage = status.ErrorMessage;
                item.StatusText = status.StatusText switch
                {
                    null => this.GetStatusText(status),
                    SystemTweaksService.HagsRestartPendingStatus => this.Localize("SystemTweaks_StatusRestartRequired", "Restart required"),
                    SystemTweaksService.RecordingEnabledStatus => this.EnabledText(true),
                    SystemTweaksService.RecordingDisabledStatus => this.EnabledText(false),
                    SystemTweaksService.RecordingUnknownStatus => this.Localize("SystemTweaks_StatusRecordingUnknown", "Unknown (check Windows Captures)"),
                    SystemTweaksService.RecordingUnknownPolicyStatus => this.Localize("SystemTweaks_StatusRecordingUnknownPolicy", "Unknown Windows policy"),
                    var text => text,
                };
            }
            catch (Exception ex)
            {
                this.Logger.LogError(ex, "Error updating status for tweak {TweakName}", item.Name);
                item.IsAvailable = false;
                item.IsUnsupported = false;

                // The exception text belongs in the log, not on the card: "Requested registry access
                // is not allowed." is a framework string that tells the user nothing they can act on.
                item.ErrorMessage = this.Localize(
                    "SystemTweaks_StatusDetectionFailed",
                    "ThreadPilot could not read this setting on this system.");
            }
        }

        private async Task ToggleTweakAsync(SystemTweakItem? item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                await InvokeOnUiAsync(() =>
                {
                    this.SetStatus(this.Localize("SystemTweaks_StatusTogglingFormat", "Toggling {0}...", item.Name));
                });

                var newState = !item.IsEnabled;
                var success = await this.systemTweaksService.SetAsync(item.TweakType, newState);

                if (success)
                {
                    await this.UpdateTweakItemStatusAsync(item);
                    await InvokeOnUiAsync(() =>
                    {
                        this.SetStatus(this.Localize(
                            newState ? "SystemTweaks_StatusEnabledFormat" : "SystemTweaks_StatusDisabledFormat",
                            newState ? "{0} enabled successfully" : "{0} disabled successfully",
                            item.Name));
                    });

                    await this.notificationService.ShowSuccessNotificationAsync(
                        this.Localize("SystemTweaks_NotifyUpdatedTitle", "System Tweak Updated"),
                        this.Localize(
                            newState ? "SystemTweaks_NotifyEnabledFormat" : "SystemTweaks_NotifyDisabledFormat",
                            newState ? "{0} has been enabled" : "{0} has been disabled",
                            item.Name));
                    await this.LogUserActionAsync(
                        "SystemTweakApplied",
                        newState
                            ? UiText.Text("Activity_Enabled", "{0} enabled", item.Name)
                            : UiText.Text("Activity_Disabled", "{0} disabled", item.Name),
                        item.TweakType.ToString());
                }
                else
                {
                    await InvokeOnUiAsync(() =>
                    {
                        this.SetError(this.Localize("SystemTweaks_StatusToggleFailedFormat", "Failed to toggle {0}", item.Name), null);
                    });

                    await this.notificationService.ShowErrorNotificationAsync(
                        this.Localize("SystemTweaks_NotifyFailedTitle", "System Tweak Failed"),
                        this.Localize(
                            newState ? "SystemTweaks_StatusEnableFailedFormat" : "SystemTweaks_StatusDisableFailedFormat",
                            newState ? "Failed to enable {0}" : "Failed to disable {0}",
                            item.Name));
                    await this.LogUserActionAsync(
                        "SystemTweakFailed",
                        newState
                            ? UiText.Text("SystemTweaks_StatusEnableFailedFormat", "Failed to enable {0}", item.Name)
                            : UiText.Text("SystemTweaks_StatusDisableFailedFormat", "Failed to disable {0}", item.Name),
                        item.TweakType.ToString());
                }
            }
            catch (Exception ex)
            {
                await InvokeOnUiAsync(() =>
                {
                    this.SetError(this.Localize("SystemTweaks_StatusErrorTogglingFormat", "Error toggling {0}", item.Name), ex);
                });
                this.Logger.LogError(ex, "Error toggling tweak {TweakName}", item.Name);
                await this.LogUserActionAsync(
                    "SystemTweakFailed",
                    UiText.Text("Activity_TweakToggleError", "Error toggling {0}: {1}", item.Name, ex.Message),
                    item.TweakType.ToString());
            }
            finally
            {
                item.RefreshIsEnabled();
            }
        }

        private async Task OpenTweakSettingsAsync(SystemTweakItem? item)
        {
            if (item == null || !await this.systemTweaksService.OpenSettingsAsync(item.TweakType))
            {
                this.SetError(this.Localize("SystemTweaks_StatusOpenSettingsFailed", "Could not open Windows settings"), null);
                return;
            }

            this.SetStatus(this.Localize("SystemTweaks_StatusSettingsOpenedFormat", "Opened settings for {0}", item.Name));
            await this.LogUserActionAsync("SystemTweakSettingsOpened", UiText.Text("SystemTweaks_StatusSettingsOpenedFormat", "Opened settings for {0}", item.Name), item.TweakType.ToString());
        }

        private static Task InvokeOnUiAsync(Action action)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                action();
                return Task.CompletedTask;
            }

            return dispatcher.InvokeAsync(action).Task;
        }

        private void ApplyLocalizedTweakText()
        {
            foreach (var item in this.TweakItems)
            {
                var text = item.TweakType switch
                {
                    SystemTweak.BackgroundRecording => ("SystemTweak_Recording_Name", "Background recording", "SystemTweak_Recording_Desc", "Open Windows Captures to change background recording for this user."),
                    SystemTweak.GameMode => ("SystemTweak_GameMode_Name", "Game Mode", "SystemTweak_GameMode_Desc", "Windows Game Mode scheduling optimizations"),
                    SystemTweak.CoreParking => ("SystemTweak_CoreParking_Name", "Prevent Core Parking", "SystemTweak_CoreParking_Desc", "Keeps all logical processors unparked for the active power plan, plugged in and on battery."),
                    SystemTweak.CStates => ("SystemTweak_CStates_Name", "C-States", "SystemTweak_CStates_Desc", "Lets idle CPU cores sleep (C-States), plugged in and on battery. Turning this off raises temperature and power use, and drains a battery faster."),
                    SystemTweak.MemoryIntegrity => ("SystemTweak_MemoryIntegrity_Name", "Memory Integrity (HVCI)", "SystemTweak_MemoryIntegrity_Desc", "Opens Windows Security. Disabling this protection reduces system security and may require a restart."),
                    SystemTweak.Hags when SystemTweakActions.IsGuided(SystemTweak.Hags) => ("SystemTweak_Hags_Name", "Hardware-accelerated GPU scheduling", "SystemTweak_Hags_Desc", "Opens Windows graphics settings to let you review HAGS."),
                    SystemTweak.Hags => ("SystemTweak_Hags_Name", "Hardware-accelerated GPU scheduling", "SystemTweak_Hags_ToggleDesc", "Same switch as Windows graphics settings. A restart is required to apply it."),
                    SystemTweak.WindowedOptimizations when SystemTweakActions.IsGuided(SystemTweak.WindowedOptimizations) => ("SystemTweak_WindowedOptimizations_Name", "Optimizations for windowed games", "SystemTweak_WindowedOptimizations_Desc", "Opens Windows graphics settings to manage Flip Model optimizations."),
                    SystemTweak.WindowedOptimizations => ("SystemTweak_WindowedOptimizations_Name", "Optimizations for windowed games", "SystemTweak_WindowedOptimizations_ToggleDesc", "Flip Model for DirectX 10 and 11 games in windowed and borderless mode. Applies to games started afterwards."),
                    SystemTweak.UsbSelectiveSuspend => ("SystemTweak_UsbSelectiveSuspend_Name", "USB Selective Suspend", "SystemTweak_UsbSelectiveSuspend_Desc", "Controls USB selective suspend for the active power plan, plugged in and on battery."),
                    SystemTweak.PointerPrecision => ("SystemTweak_PointerPrecision_Name", "Enhance pointer precision", "SystemTweak_PointerPrecision_Desc", "Controls Windows mouse acceleration."),
                    SystemTweak.AccessibilityShortcuts => ("SystemTweak_AccessibilityShortcuts_Name", "Accessibility shortcut popups", "SystemTweak_AccessibilityShortcuts_Desc", "Sticky, Toggle and Filter keys popups after Shift, Num Lock or a held Shift. Turning this off blocks only the shortcuts; features you use stay as they are."),
                    SystemTweak.EthernetPowerSaving => ("SystemTweak_EthernetPowerSaving_Name", "Disable Ethernet power saving", "SystemTweak_EthernetPowerSaving_Desc", "Disables supported EEE, Green Ethernet and power-saving driver properties on physical Ethernet adapters."),
                    SystemTweak.InterruptModeration => ("SystemTweak_InterruptModeration_Name", "Disable interrupt moderation", "SystemTweak_InterruptModeration_Desc", "Can reduce Ethernet latency at the cost of higher CPU and interrupt load."),
                    SystemTweak.GpuMsiMode => ("SystemTweak_GpuMsiMode_Name", "GPU MSI Mode", "SystemTweak_GpuMsiMode_Desc", "Controls MSI only when the display driver already exposes MSISupported. A restart is required."),
                    SystemTweak.SysMain => ("SystemTweak_SysMain_Name", "SysMain Service", "SystemTweak_SysMain_Desc", "Windows SysMain service for memory management"),
                    SystemTweak.Prefetch => ("SystemTweak_Prefetch_Name", "Prefetch", "SystemTweak_Prefetch_Desc", "Windows Prefetch for faster application loading"),
                    SystemTweak.PowerThrottling => ("SystemTweak_PowerThrottling_Name", "Power Throttling", "SystemTweak_PowerThrottling_Desc", "Turns off Windows Power Throttling for sustained performance"),
                    SystemTweak.HighSchedulingCategory => ("SystemTweak_HighSchedulingCategory_Name", "High Scheduling Category", "SystemTweak_HighSchedulingCategory_Desc", "Uses the high MMCSS scheduling category for games"),
                    SystemTweak.MenuShowDelay => ("SystemTweak_MenuShowDelay_Name", "Menu Show Delay", "SystemTweak_MenuShowDelay_Desc", "Delay before showing context menus"),
                    _ => throw new ArgumentOutOfRangeException(nameof(item.TweakType), item.TweakType, null),
                };

                item.Name = this.Localize(text.Item1, text.Item2);
                item.Description = this.Localize(text.Item3, text.Item4);
                if (!string.IsNullOrEmpty(item.StatusText) && item.TweakType is not SystemTweak.Hags and not SystemTweak.BackgroundRecording
                    && !(item.TweakType is SystemTweak.WindowedOptimizations && SystemTweakActions.IsGuided(SystemTweak.WindowedOptimizations)))
                {
                    item.StatusText = this.GetStatusText(new TweakStatus { IsAvailable = item.IsAvailable, IsEnabled = item.IsEnabled, PowerSources = item.PowerSources });
                }
            }

            this.RefreshStatusText = this.Localize("SystemTweaks_StatusReady", "Ready");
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

        private string GetStatusText(TweakStatus status) => !status.IsAvailable
            ? this.Localize("SystemTweaks_StatusNotAvailable", "Not available")
            : status.PowerSources is { } sources
                ? this.Localize("SystemTweaks_StatusPowerSourcesFormat", "Plugged in: {0} · On battery: {1}", this.EnabledText(sources.PluggedIn), this.EnabledText(sources.OnBattery))
                : this.EnabledText(status.IsEnabled);

        private string EnabledText(bool enabled) =>
            this.Localize(enabled ? "SystemTweaks_StatusEnabled" : "SystemTweaks_StatusDisabled", enabled ? "Enabled" : "Disabled");

        private void OnLanguageChanged(object? sender, string language)
        {
            this.ApplyLocalizedTweakText();
            this.OnPropertyChanged(nameof(this.ApplySuggestedText));
            this.OnPropertyChanged(nameof(this.PageSummary));
            TaskSafety.FireAndForget(this.RefreshGameBoostDecisionTextAsync(), ex => this.Logger.LogDebug(ex, "Game Boost text refresh failed"));
        }

        // These three belong to the active plan: another plan has its own values.
        private void OnPowerPlanChanged(object? sender, PowerPlanChangedEventArgs e) =>
            TaskSafety.FireAndForget(
                InvokeOnUiAsync(() =>
                {
                    foreach (var item in this.TweakItems.Where(item =>
                        item.TweakType is SystemTweak.CoreParking or SystemTweak.CStates or SystemTweak.UsbSelectiveSuspend))
                    {
                        TaskSafety.FireAndForget(
                            this.UpdateTweakItemStatusAsync(item),
                            ex => this.Logger.LogError(ex, "Error refreshing {TweakName} after a power plan change", item.Name));
                    }
                }),
                ex => this.Logger.LogError(ex, "Error dispatching a power plan change to the tweaks"));

        private void OnTweakStatusChanged(object? sender, TweakStatusChangedEventArgs e)
        {
            // CLI writes raise this on a pool thread, and WPF does not marshal CanExecuteChanged.
            TaskSafety.FireAndForget(
                InvokeOnUiAsync(() => this.ApplyTweakStatus(e)),
                ex => this.Logger.LogError(ex, "Error dispatching tweak status change for {TweakName}", e.TweakName));
        }

        private void ApplyTweakStatus(TweakStatusChangedEventArgs e)
        {
            try
            {
                var item = this.TweakItems.FirstOrDefault(t => t.TweakType.ToString() == e.TweakName);
                if (item != null)
                {
                    item.IsUnset = e.Status.IsUnset;
                    item.PowerSources = e.Status.PowerSources;
                    item.IsEnabled = e.Status.IsEnabled;
                    item.IsAvailable = e.Status.IsAvailable;
                    item.IsUnsupported = e.Status.IsUnsupported;
                    item.ErrorMessage = e.Status.ErrorMessage;
                    item.StatusText = e.Status.StatusText ?? this.GetStatusText(e.Status);
                }
            }
            catch (Exception ex)
            {
                this.Logger.LogError(ex, "Error handling tweak status change for {TweakName}", e.TweakName);
            }
        }

        protected override void OnDispose()
        {
            this.systemTweaksService.TweakStatusChanged -= this.OnTweakStatusChanged;
            this.localizationService.LanguageChanged -= this.OnLanguageChanged;
            if (this.powerPlanService != null)
            {
                this.powerPlanService.PowerPlanChanged -= this.OnPowerPlanChanged;
            }

            base.OnDispose();
        }
    }

    public enum TweakSuggestion
    {
        None,
        Matches,
        Differs,
    }

    public partial class SystemTweakItem : ObservableObject
    {
        [ObservableProperty]
        private string name = string.Empty;

        [ObservableProperty]
        private string description = string.Empty;

        [ObservableProperty]
        private SystemTweak tweakType;

        [ObservableProperty]
        private bool isEnabled;

        [ObservableProperty]
        private bool isAvailable = true;

        [ObservableProperty]
        private string? errorMessage;

        /// <summary>See <see cref="TweakStatus.IsUnsupported"/>: the page does not show it as an error.</summary>
        [ObservableProperty]
        private bool isUnsupported;

        [ObservableProperty]
        private string statusText = string.Empty;

        [ObservableProperty]
        private bool isGuidedAction;

        public bool IsUnset { get; set; }

        /// <summary>See <see cref="TweakStatus.PowerSources"/>.</summary>
        public (bool PluggedIn, bool OnBattery)? PowerSources { get; set; }

        [ObservableProperty]
        private TweakSuggestion suggestion;

        /// <summary>Tooltip and accessible name of the state dot.</summary>
        [ObservableProperty]
        private string suggestionText = string.Empty;

        public IAsyncRelayCommand<SystemTweakItem>? ToggleCommand { get; set; }

        public override string ToString() => this.Name;

        public IAsyncRelayCommand<SystemTweakItem>? ActionCommand { get; set; }

        public void RefreshIsEnabled() => this.OnPropertyChanged(nameof(this.IsEnabled));
    }
}
