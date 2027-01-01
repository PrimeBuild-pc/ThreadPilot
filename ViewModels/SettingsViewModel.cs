namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using System.Windows;
    using System.Windows.Input;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Helpers;

    public partial class SettingsViewModel : BaseViewModel
    {
        internal const string DiscordUrl = "https://discord.gg/VYwkCbr4vH";
        internal const string IssuesUrl = "https://github.com/PrimeBuild-pc/ThreadPilot/issues";
        private readonly IApplicationSettingsService settingsService;
        private readonly INotificationService notificationService;
        private readonly IAutostartService autostartService;
        private readonly IPowerPlanService powerPlanService;
        private readonly IProcessPowerPlanAssociationService associationService;
        private readonly IProcessMonitorManagerService processMonitorManagerService;
        private readonly IThemeService themeService;
        private readonly ISystemTrayService systemTrayService;
        private readonly IUpdateService updateService;
        private readonly IApplicationVersionProvider versionProvider;
        private readonly ILocalizationService localizationService;
        private readonly ICpuTopologyProvider? cpuTopologyProvider;
        private readonly ConfigurationBackupService? backupService;
        private readonly ICoreMaskService? coreMaskService;
        private CoreMap? coreMap;
        private ApplicationSettingsModel savedSettingsSnapshot;
        private bool isSyncingFromService = false;
        private bool? appliedThemePreference;
        private string cachedDefaultPowerPlanGuid = string.Empty;
        private string cachedDefaultPowerPlanName = string.Empty;
        private UpdateReleaseInfo? availableUpdate;
        [ObservableProperty]
        private ApplicationSettingsModel settings;

        [ObservableProperty]
        private bool hasUnsavedChanges = false;

        [ObservableProperty]
        private bool isLoading = false;

        public bool CanSaveSettings => this.HasUnsavedChanges && !this.IsLoading;

        public bool HasPendingChanges => this.HasUnsavedChanges;

        [ObservableProperty]
        private ObservableCollection<PowerPlanModel> availablePowerPlans = new();

        public string ApplicationVersion { get; }

        public ICommand SaveSettingsCommand { get; }

        public ICommand ResetToDefaultsCommand { get; }

        public ICommand ExportSettingsCommand { get; }

        public ICommand ImportSettingsCommand { get; }

        public ICommand TestNotificationCommand { get; }

        // Banner time, sound and priority are Windows' own per-app settings: ThreadPilot links there instead of copying them.
        public ICommand OpenWindowsNotificationSettingsCommand { get; }

        public ICommand RefreshPowerPlansCommand { get; }

        public ICommand CheckUpdatesCommand { get; }

        public IAsyncRelayCommand DownloadAndInstallUpdateCommand { get; }

        [ObservableProperty]
        private string latestUpdateVersion = string.Empty;

        [ObservableProperty]
        private string lastUpdateCheckText = string.Empty;

        [ObservableProperty]
        private bool isUpdateAvailable = false;

        [ObservableProperty]
        private string reservedCpuSetsStatus = string.Empty;

        public bool CanDownloadAndInstallUpdate => this.IsUpdateAvailable && !this.IsLoading;

        // Kept apart from the text shown, which follows the language.
        private string? latestUpdateVersionNumber;
        private bool latestUpdateVersionChecked;

        public SettingsViewModel(
            ILogger<SettingsViewModel> logger,
            IApplicationSettingsService settingsService,
            INotificationService notificationService,
            IAutostartService autostartService,
            IPowerPlanService powerPlanService,
            IProcessPowerPlanAssociationService associationService,
            IProcessMonitorManagerService processMonitorManagerService,
            IThemeService themeService,
            ISystemTrayService systemTrayService,
            IUpdateService updateService,
            IApplicationVersionProvider versionProvider,
            ILocalizationService localizationService,
            IEnhancedLoggingService? enhancedLoggingService = null,
            IActivityAuditService? activityAuditService = null,
            ICpuTopologyProvider? cpuTopologyProvider = null,
            ConfigurationBackupService? backupService = null,
            IKeyboardShortcutService? keyboardShortcutService = null,
            ICoreMaskService? coreMaskService = null)
            : base(logger, enhancedLoggingService, activityAuditService)
        {
            this.settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            this.notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));
            this.autostartService = autostartService ?? throw new ArgumentNullException(nameof(autostartService));
            this.powerPlanService = powerPlanService ?? throw new ArgumentNullException(nameof(powerPlanService));
            this.associationService = associationService ?? throw new ArgumentNullException(nameof(associationService));
            this.processMonitorManagerService = processMonitorManagerService ?? throw new ArgumentNullException(nameof(processMonitorManagerService));
            this.themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
            this.systemTrayService = systemTrayService ?? throw new ArgumentNullException(nameof(systemTrayService));
            this.updateService = updateService ?? throw new ArgumentNullException(nameof(updateService));
            this.versionProvider = versionProvider ?? throw new ArgumentNullException(nameof(versionProvider));
            this.localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
            this.cpuTopologyProvider = cpuTopologyProvider;
            this.backupService = backupService;
            this.keyboardShortcutService = keyboardShortcutService;
            this.coreMaskService = coreMaskService;

            this.ApplicationVersion = this.versionProvider.DisplayVersion;

            // Initialize with current settings
            this.settings = this.settingsService.Settings.Clone();
            this.savedSettingsSnapshot = this.settings.Clone();
            this.appliedThemePreference = this.settings.UseDarkTheme;
            this.ShowLatestUpdateVersion(null, isChecked: false);
            this.ReservedCpuSetsStatus = this.GetLocalizedString("SettingsView_ReservedCpuSetsUnknown", "Unavailable");
            this.UpdateLastCheckedText();

            // The values of a new installation, the same ones "Reset everything" goes back to.
            this.defaultSettings = this.settingsService.GetDefaultSettings();
            this.Entries = this.CreateEntries();
            this.RefreshShortcutMasks();
            this.RefreshAssignmentChoices();
            if (coreMaskService != null)
            {
                coreMaskService.AvailableMasks.CollectionChanged += this.OnShortcutMasksChanged;
                TaskSafety.FireAndForget(coreMaskService.InitializeAsync(), ex => logger.LogWarning(ex, "Could not load CPU masks for the shortcut"));
            }

            // Initialize commands
            this.SaveSettingsCommand = new AsyncRelayCommand(this.SaveSettingsAsync);
            this.ResetToDefaultsCommand = new AsyncRelayCommand(this.ResetToDefaultsAsync);
            this.ExportSettingsCommand = new AsyncRelayCommand(this.ExportSettingsAsync);
            this.ImportSettingsCommand = new AsyncRelayCommand(this.ImportSettingsAsync);
            this.TestNotificationCommand = new AsyncRelayCommand(this.TestNotificationAsync);
            this.OpenWindowsNotificationSettingsCommand = new RelayCommand(() => this.OpenLink("ms-settings:notifications"));
            this.RefreshPowerPlansCommand = new AsyncRelayCommand(this.RefreshPowerPlansAsync);
            this.CheckUpdatesCommand = new AsyncRelayCommand(this.CheckUpdatesAsync);
            this.DownloadAndInstallUpdateCommand = new AsyncRelayCommand(
                this.DownloadAndInstallUpdateAsync,
                () => this.CanDownloadAndInstallUpdate);

            // Subscribe to property changes to track unsaved changes
            this.Settings.PropertyChanged += this.OnSettingsPropertyChanged;
            this.RefreshShortcutRows();
            this.RefreshEntries();

            this.localizationService.LanguageChanged += this.OnLanguageChanged;

            // Keep viewmodel in sync with persisted settings
            this.settingsService.SettingsChanged += this.OnSettingsServiceSettingsChanged;

            this.Logger.LogInformation("Settings ViewModel initialized");
        }

        public override async Task InitializeAsync()
        {
            // Opened from the tray, the page can already hold edits when the menu loads it for the first time.
            if (!this.HasUnsavedChanges)
            {
                await this.RefreshSettingsAsync();
            }

            await this.RefreshPowerPlansAsync();
            await this.RefreshReservedCpuSetsStatusAsync();
        }

        [RelayCommand]
        private void OpenDiscord() => this.OpenLink(DiscordUrl);

        [RelayCommand]
        private void ReportIssue() => this.OpenLink(IssuesUrl);

        private void OpenLink(string url)
        {
            this.OpenExternalLink(url);

            // Not HasError: an earlier error may still be on screen, and its text is no longer in ErrorMessage.
            if (!string.IsNullOrEmpty(this.ErrorMessage))
            {
                this.ShowLastingStatus(this.ErrorMessage, isError: true);
            }
        }

        // Stays until the next message or edit: SetStatus alone either means work in progress or fades after a moment.
        private void ShowLastingStatus(string message, bool isError)
        {
            this.SetStatus(message);
            this.IsBusy = false;
            this.HasError = isError;
        }

        private async Task RefreshReservedCpuSetsStatusAsync()
        {
            if (this.cpuTopologyProvider == null)
            {
                return;
            }

            try
            {
                var topology = await this.cpuTopologyProvider.GetTopologySnapshotAsync();
                this.coreMap = CoreMap.From(topology);
                this.RefreshShortcutMasks();
                this.RefreshEntries();
                this.ReservedCpuSetsStatus = topology.ReservedLogicalProcessorIndexes.Count == 0
                    ? this.GetLocalizedString("SettingsView_ReservedCpuSetsNone", "None")
                    : this.GetLocalizedString(
                        "SettingsView_ReservedCpuSetsDetectedFormat",
                        "CPU {0}",
                        string.Join(", ", topology.ReservedLogicalProcessorIndexes));
            }
            catch (Exception ex)
            {
                this.Logger.LogDebug(ex, "Could not read reserved CPU Set state");
                this.ReservedCpuSetsStatus = this.GetLocalizedString("SettingsView_ReservedCpuSetsUnknown", "Unavailable");
            }

            this.RefreshEntries();
        }

        private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ApplicationSettingsModel.KeyboardShortcuts) && !this.isEditingShortcutRows)
            {
                this.RefreshShortcutRows();
            }

            if (this.isSyncingFromService)
            {
                return;
            }

            // Shown at once, even when the edit leaves nothing to save.
            this.RefreshEntries();

            // An edit makes the last message old. Saving also edits the settings, and must keep its own.
            if (!this.IsLoading)
            {
                this.SetStatus(string.Empty, false);
            }

            if (string.Equals(e.PropertyName, nameof(ApplicationSettingsModel.UseDarkTheme), StringComparison.Ordinal))
            {
                this.Settings.HasUserThemePreference = true;
                this.UpdatePendingChangesState();
                this.ApplyThemePreference(this.Settings.UseDarkTheme, logUserAction: true);
                return;
            }

            if (string.Equals(e.PropertyName, nameof(ApplicationSettingsModel.Language), StringComparison.Ordinal))
            {
                this.UpdatePendingChangesState();
                this.ApplyLanguagePreference(this.Settings.Language, logUserAction: true);
                return;
            }

            if (string.Equals(e.PropertyName, nameof(ApplicationSettingsModel.ApplyPersistentRulesOnProcessStart), StringComparison.Ordinal))
            {
                this.UpdatePendingChangesState();
                var message = this.Settings.ApplyPersistentRulesOnProcessStart
                    ? UiText.Text("Activity_ApplyRulesOn", "[Settings] Apply saved rules at process start enabled.")
                    : UiText.Text("Activity_ApplyRulesOff", "[Settings] Apply saved rules at process start disabled.");
                _ = this.LogUserActionAsync(
                    "SettingsChanged",
                    message);
                return;
            }

            this.UpdatePendingChangesState();
        }

        private void ApplyThemePreference(bool useDarkTheme, bool logUserAction)
        {
            if (this.appliedThemePreference == useDarkTheme)
            {
                return;
            }

            var themeName = useDarkTheme
                ? this.GetLocalizedString("Settings_ThemeDark", "Dark")
                : this.GetLocalizedString("Settings_ThemeLight", "Light");
            try
            {
                this.themeService.ApplyTheme(useDarkTheme);
                this.systemTrayService.ApplyTheme(useDarkTheme);
                this.appliedThemePreference = useDarkTheme;

                if (logUserAction)
                {
                    this.SetStatus(this.GetLocalizedString("Settings_StatusThemeChangedFormat", "Theme changed to {0}.", themeName), false);
                    _ = this.LogUserActionAsync("ThemeChanged", UiText.Text("Activity_ThemeChanged", "Theme changed to {0}", themeName));
                }
            }
            catch (Exception ex)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusThemeChangeFailedFormat", "Failed to change theme to {0}.", themeName), isError: true);
                this.Logger.LogError(ex, "Failed to apply theme preference {ThemeName}", themeName);
                _ = this.LogUserActionAsync("ThemeChangeFailed", UiText.Text("Activity_ThemeChangeFailed", "Failed to change theme to {0}: {1}", themeName, ex.Message));
            }
        }

        private void ApplyLanguagePreference(string language, bool logUserAction)
        {
            var normalizedLanguage = LocalizationService.NormalizeLanguage(language);
            try
            {
                this.localizationService.ApplyLanguage(normalizedLanguage);
                this.Settings.Language = normalizedLanguage;
                var (languageNameKey, languageNameFallback) = normalizedLanguage switch
                {
                    LocalizationService.SimplifiedChineseLanguage => ("Settings_LanguageSimplifiedChinese", "Simplified Chinese"),
                    LocalizationService.ItalianLanguage => ("Settings_LanguageItalian", "Italian"),
                    LocalizationService.FrenchLanguage => ("Settings_LanguageFrench", "French"),
                    LocalizationService.GermanLanguage => ("Settings_LanguageGerman", "German"),
                    LocalizationService.SpanishLanguage => ("Settings_LanguageSpanish", "Spanish"),
                    LocalizationService.RussianLanguage => ("Settings_LanguageRussian", "Russian"),
                    LocalizationService.DefaultLanguage => ("Settings_LanguageEnglish", "English"),
                    // Every later language reuses the native name shown in the language list.
                    _ => ("SettingsView_Language" + char.ToUpperInvariant(normalizedLanguage[0]) + normalizedLanguage[1] + normalizedLanguage[3] + char.ToLowerInvariant(normalizedLanguage[4]), normalizedLanguage),
                };
                var languageName = this.GetLocalizedString(languageNameKey, languageNameFallback);

                if (logUserAction)
                {
                    this.SetStatus(this.GetLocalizedString("Settings_StatusLanguageChangedFormat", "Language changed to {0}.", languageName), false);
                    _ = this.LogUserActionAsync("LanguageChanged", UiText.Text("Activity_LanguageChanged", "Language changed to {0}", languageName));
                }
            }
            catch (Exception ex)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusLanguageChangeFailed", "Failed to change language."), isError: true);
                this.Logger.LogError(ex, "Failed to apply language preference {Language}", normalizedLanguage);
                _ = this.LogUserActionAsync("LanguageChangeFailed", UiText.Text("Activity_LanguageChangeFailed", "Failed to change language to {0}: {1}", normalizedLanguage, ex.Message));
            }
        }

        partial void OnHasUnsavedChangesChanged(bool value)
        {
            OnPropertyChanged(nameof(CanSaveSettings));
        }

        partial void OnIsLoadingChanged(bool value)
        {
            OnPropertyChanged(nameof(CanSaveSettings));
            OnPropertyChanged(nameof(CanDownloadAndInstallUpdate));
            this.DownloadAndInstallUpdateCommand.NotifyCanExecuteChanged();
        }

        partial void OnIsUpdateAvailableChanged(bool value)
        {
            OnPropertyChanged(nameof(CanDownloadAndInstallUpdate));
            this.DownloadAndInstallUpdateCommand.NotifyCanExecuteChanged();
        }

        private async Task PersistEditedSettingsAsync()
        {
            var baseline = this.savedSettingsSnapshot;
            var edited = this.Settings.Clone();
            Task SaveAsync() => this.settingsService.EditSettingsAsync(
                draft => draft.CopyFrom(MergeSettings(baseline, edited, draft)));

            if (this.keyboardShortcutService == null ||
                JsonNode.DeepEquals(JsonSerializer.SerializeToNode(baseline.KeyboardShortcuts),
                    JsonSerializer.SerializeToNode(edited.KeyboardShortcuts)))
            {
                await SaveAsync();
                return;
            }

            var shortcuts = edited.KeyboardShortcuts.Count == 0
                ? this.keyboardShortcutService.GetDefaultShortcuts().Values.ToArray()
                : edited.KeyboardShortcuts.ToArray();
            var unavailable = await this.keyboardShortcutService.ApplyAndSaveAsync(shortcuts, SaveAsync);
            if (unavailable != null)
            {
                throw new InvalidOperationException(this.GetLocalizedString(
                    "Settings_ShortcutUnavailable", "Can't use {0}. Choose a key with a modifier and a combination that's available.",
                    new ShortcutSettingsRow(unavailable, () => { }).GestureText));
            }
        }

        private async Task SaveSettingsAsync()
        {
            string previousDefaultPowerPlanGuid = string.Empty;
            string previousDefaultPowerPlanName = string.Empty;

            try
            {
                this.IsLoading = true;
                this.SetStatus(this.GetLocalizedString("Settings_StatusSaving", "Saving settings..."));
                var warnings = new List<string>();

                previousDefaultPowerPlanGuid = this.Settings.DefaultPowerPlanId;
                previousDefaultPowerPlanName = this.Settings.DefaultPowerPlanName;

                // Handle autostart setting
                var currentAutostartState = await this.autostartService.CheckAutostartStatusAsync();
                var startMinimizedChanged = this.Settings.StartMinimized != this.savedSettingsSnapshot.StartMinimized;
                if (this.Settings.AutostartWithWindows != currentAutostartState ||
                    (currentAutostartState && startMinimizedChanged))
                {
                    bool autostartUpdated;
                    if (this.Settings.AutostartWithWindows)
                    {
                        autostartUpdated = currentAutostartState
                            ? await this.autostartService.UpdateAutostartAsync(this.Settings.StartMinimized)
                            : await this.autostartService.EnableAutostartAsync(this.Settings.StartMinimized);
                    }
                    else
                    {
                        autostartUpdated = await this.autostartService.DisableAutostartAsync();
                    }

                    if (!autostartUpdated && this.Settings.AutostartWithWindows && !this.autostartService.IsAutostartSupported)
                    {
                        var installFailure = await this.TryInstallForAutostartAsync();
                        if (installFailure == null)
                        {
                            this.SetStatus(this.GetLocalizedString("Settings_StatusUpdateInstallerStarted", "Update installer started."), false);
                        }
                        else
                        {
                            warnings.Add(this.GetLocalizedString(
                                "Settings_WarningAutostartNeedsInstall",
                                "Autostart needs ThreadPilot installed in Program Files: a portable copy could be replaced by any program and then started as administrator."));
                            if (installFailure.Length > 0)
                            {
                                warnings.Add(installFailure);
                            }

                            this.Settings.AutostartWithWindows = currentAutostartState;
                        }
                    }
                    else if (!autostartUpdated)
                    {
                        warnings.Add(this.GetLocalizedString(
                            "Settings_WarningAutostartFailed",
                            "Failed to update Windows autostart. Keeping previous autostart state."));
                        this.Settings.AutostartWithWindows = currentAutostartState;
                    }
                    else
                    {
                        this.Settings.AutostartWithWindows = await this.autostartService.CheckAutostartStatusAsync();
                    }
                }

                await this.PersistEditedSettingsAsync();

                var useDarkTheme = this.Settings.HasUserThemePreference
                    ? this.Settings.UseDarkTheme
                    : this.themeService.GetSystemUsesDarkTheme();

                this.isSyncingFromService = true;
                this.Settings.UseDarkTheme = useDarkTheme;
                this.isSyncingFromService = false;
                this.ApplyThemePreference(useDarkTheme, logUserAction: false);
                this.ApplyLanguagePreference(this.Settings.Language, logUserAction: false);

                // Update monitoring services with new settings
                this.processMonitorManagerService.UpdateSettings();

                this.SetSavedSettingsSnapshot(this.Settings);
                if (warnings.Count > 0)
                {
                    this.ShowLastingStatus(
                        this.GetLocalizedString("Settings_StatusSavedWarningsFormat", "Settings saved with warnings: {0}", string.Join(" ", warnings)),
                        isError: false);
                    await this.notificationService.ShowNotificationAsync(
                        UiText.Text("Msg_Settings_SettingsSavedWithWarnings", "Settings Saved with Warnings"),
                        string.Join(" ", warnings),
                        NotificationType.Warning);
                }
                else
                {
                    this.SetStatus(this.GetLocalizedString("Settings_StatusSavedApplied", "Settings saved and applied successfully."), false);
                    await this.notificationService.ShowSuccessNotificationAsync(
                        UiText.Text("Msg_Settings_SettingsSaved", "Settings Saved"),
                        UiText.Text("Msg_Settings_ApplicationSettingsHaveBeenSaved", "Application settings have been saved successfully"));
                }

                await this.LogUserActionAsync("SettingsChanged", UiText.Text("Activity_SettingsSaved", "Settings saved and applied"));
                this.Logger.LogInformation("Settings saved successfully");
            }
            catch (Exception ex)
            {
                this.Settings.DefaultPowerPlanId = previousDefaultPowerPlanGuid;
                this.Settings.DefaultPowerPlanName = previousDefaultPowerPlanName;

                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusErrorSavingFormat", "Error saving settings: {0}", ex.Message), isError: true);
                this.Logger.LogError(ex, "Error saving settings");

                await this.notificationService.ShowErrorNotificationAsync(
                    UiText.Text("Msg_Settings_SettingsError", "Settings Error"),
                    UiText.Text("Msg_Settings_FailedToSaveSettings", "Failed to save settings"),
                    ex);
                await this.LogUserActionAsync("SettingsChangeFailed", UiText.Text("Activity_SettingsSaveFailed", "Failed to save settings: {0}", ex.Message));
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        private async Task ResetToDefaultsAsync()
        {
            try
            {
                this.IsLoading = true;
                this.SetStatus(this.GetLocalizedString("Settings_StatusResetting", "Resetting to defaults..."));

                // The saved rules stay and the notices were already read: neither the migrations nor the notices start over.
                var defaultSettings = this.settingsService.GetDefaultSettings();
                defaultSettings.HasMigratedPersistentRuleCpuAssignmentModes = this.Settings.HasMigratedPersistentRuleCpuAssignmentModes;
                defaultSettings.HasMigratedCpuAssignmentModeDefault = this.Settings.HasMigratedCpuAssignmentModeDefault;
                defaultSettings.HasSeenCpuAssignmentModeChangeNotice = this.Settings.HasSeenCpuAssignmentModeChangeNotice;
                defaultSettings.HasSeenAutostartOffNotice = this.Settings.HasSeenAutostartOffNotice;
                this.Settings.CopyFrom(defaultSettings);

                this.UpdatePendingChangesState();
                this.SetStatus(this.GetLocalizedString("Settings_StatusResetPending", "Settings reset to defaults (not saved yet)"), false);

                await this.LogUserActionAsync("SettingsChanged", UiText.Text("Activity_SettingsReset", "Settings reset to defaults pending save"));
                this.Logger.LogInformation("Settings reset to defaults");
            }
            catch (Exception ex)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusErrorResettingFormat", "Error resetting settings: {0}", ex.Message), isError: true);
                this.Logger.LogError(ex, "Error resetting settings");
                await this.LogUserActionAsync("SettingsChangeFailed", UiText.Text("Activity_SettingsResetFailed", "Failed to reset settings: {0}", ex.Message));
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        private async Task ExportSettingsAsync()
        {
            try
            {
                this.IsLoading = true;
                this.SetStatus(this.GetLocalizedString("Settings_StatusExporting", "Exporting configuration bundle..."));

                var saveDialog = new SaveFileDialog
                {
                    Title = this.GetLocalizedString("Settings_DialogExportTitle", "Export ThreadPilot Configuration"),
                    Filter = "ThreadPilot configuration (*.json)|*.json|All files (*.*)|*.*",
                    DefaultExt = ".json",
                    FileName = $"ThreadPilot_Configuration_{DateTime.Now:yyyyMMdd_HHmmss}.json",
                    OverwritePrompt = true,
                    AddExtension = true,
                };

                if (saveDialog.ShowDialog() != true)
                {
                    this.SetStatus(this.GetLocalizedString("Settings_StatusExportCanceled", "Export canceled"), false);
                    return;
                }

                var backup = this.backupService ?? throw new InvalidOperationException("Backup service unavailable.");
                var bundle = await backup.CaptureAsync(this.Settings);
                var json = ConfigurationBackupService.Serialize(bundle);
                await AtomicFileWriter.WriteAllTextAsync(saveDialog.FileName, json, Encoding.UTF8);

                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusExportedFormat", "Configuration exported to: {0}", saveDialog.FileName), isError: false);

                await this.notificationService.ShowSuccessNotificationAsync(
                    UiText.Text("Msg_Settings_ConfigurationExported", "Configuration Exported"),
                    UiText.Text("Msg_Settings_SettingsAndRulesExportedTo", "Settings and rules exported to {0}", Path.GetFileName(saveDialog.FileName)));

                this.Logger.LogInformation("Configuration bundle exported to {Path}", saveDialog.FileName);
                await this.LogUserActionAsync("SettingsChanged", UiText.Text("Activity_ConfigurationExported", "Configuration exported"), Path.GetFileName(saveDialog.FileName));
            }
            catch (Exception ex)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusErrorExportingFormat", "Error exporting settings: {0}", ex.Message), isError: true);
                this.Logger.LogError(ex, "Error exporting settings");

                await this.notificationService.ShowErrorNotificationAsync(
                    UiText.Text("Msg_Settings_ExportError", "Export Error"),
                    UiText.Text("Msg_Settings_FailedToExportSettings", "Failed to export settings"),
                    ex);
                await this.LogUserActionAsync("SettingsChangeFailed", UiText.Text("Activity_ExportSettingsFailed", "Failed to export settings: {0}", ex.Message));
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        internal async Task ImportAsync(string json)
        {
            await (this.backupService ?? throw new InvalidOperationException("Backup service unavailable.")).ImportJsonAsync(json);
            await this.RefreshSettingsAsync();
            this.HasUnsavedChanges = false;
            if (this.keyboardShortcutService != null)
            {
                await this.keyboardShortcutService.ClearAllShortcutsAsync();
                await this.keyboardShortcutService.LoadShortcutsFromSettingsAsync();
            }
        }

        private async Task ImportSettingsAsync()
        {
            try
            {
                this.IsLoading = true;
                this.SetStatus(this.GetLocalizedString("Settings_StatusImporting", "Importing configuration..."));

                var openDialog = new OpenFileDialog
                {
                    Title = this.GetLocalizedString("Settings_DialogImportTitle", "Import ThreadPilot Configuration"),
                    Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                    Multiselect = false,
                    CheckFileExists = true,
                };

                if (openDialog.ShowDialog() != true)
                {
                    this.SetStatus(this.GetLocalizedString("Settings_StatusImportCanceled", "Import canceled"), false);
                    return;
                }

                var importPath = openDialog.FileName;
                var json = await File.ReadAllTextAsync(importPath);

                var bundle = ConfigurationBackupService.Parse(json);
                if (bundle != null)
                {
                    var preview = this.GetLocalizedString("Settings_ImportPreview", "Replace settings and {0} power plan associations. Persistent process rules: {1}. Continue?",
                        bundle.ProcessMonitorConfiguration!.Associations.Count,
                        bundle.PersistentProcessRules == null
                            ? this.GetLocalizedString("Settings_ImportKeepRules", "keep existing rules")
                            : this.GetLocalizedString("Settings_ImportReplaceRules", "replace with {0} imported rules", bundle.PersistentProcessRules.Count));
                    if (ThreadPilot.Helpers.AppMessageBox.Show(preview, this.GetLocalizedString("Settings_DialogImportTitle", "Import ThreadPilot Configuration"),
                        MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                    {
                        this.SetStatus(this.GetLocalizedString("Settings_StatusImportCanceled", "Import canceled"), false);
                        return;
                    }

                    await this.ImportAsync(json);

                    this.SetStatus(this.GetLocalizedString("Settings_StatusImportedApplied", "Configuration bundle imported and applied"), false);
                    await this.notificationService.ShowSuccessNotificationAsync(
                        UiText.Text("Msg_Settings_ConfigurationImported", "Configuration Imported"),
                        UiText.Text("Msg_Settings_SettingsAndRulesImportedFrom", "Settings and rules imported from {0}", Path.GetFileName(importPath)));

                    this.Logger.LogInformation("Configuration bundle imported from {Path}", importPath);
                    await this.LogUserActionAsync("SettingsChanged", UiText.Text("Activity_BundleImported", "Configuration bundle imported"), Path.GetFileName(importPath));
                    return;
                }

                await this.ImportAsync(json);

                this.SetStatus(this.GetLocalizedString("Settings_StatusLegacyImported", "Legacy settings imported (rules unchanged)"), false);
                await this.notificationService.ShowNotificationAsync(
                    UiText.Text("Msg_Settings_LegacyImportCompleted", "Legacy Import Completed"),
                    UiText.Text("Msg_Settings_ImportedSettingsFromRulesWere", "Imported settings from {0}. Rules were not modified.", Path.GetFileName(importPath)),
                    NotificationType.Information);

                this.Logger.LogInformation("Legacy settings imported from {Path}", importPath);
                await this.LogUserActionAsync("SettingsChanged", UiText.Text("Activity_LegacyImported", "Legacy settings imported"), Path.GetFileName(importPath));
            }
            catch (Exception ex)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusErrorImportingFormat", "Error importing settings: {0}", ex.Message), isError: true);
                this.Logger.LogError(ex, "Error importing settings");

                await this.notificationService.ShowErrorNotificationAsync(
                    UiText.Text("Msg_Settings_ImportError", "Import Error"),
                    UiText.Text("Msg_Settings_FailedToImportConfiguration", "Failed to import configuration"),
                    ex);
                await this.LogUserActionAsync("SettingsChangeFailed", UiText.Text("Activity_ImportSettingsFailed", "Failed to import settings: {0}", ex.Message));
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        private async Task TestNotificationAsync()
        {
            try
            {
                // A system event, so the test reaches Windows the same way a real automatic event does.
                await this.notificationService.ShowNotificationAsync(new NotificationModel(
                    UiText.Text("Msg_Settings_TestNotification", "Test Notification"),
                    UiText.Text("Msg_Settings_ThisIsATestNotification", "This is a test notification to verify your settings are working correctly."),
                    NotificationType.Information)
                {
                    IsSystemEvent = true,
                    Tag = "test",
                });

                this.SetStatus(this.GetLocalizedString("Settings_StatusTestSent", "Test notification sent"), false);
                this.Logger.LogInformation("Test notification sent");
            }
            catch (Exception ex)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusErrorTestFormat", "Error sending test notification: {0}", ex.Message), isError: true);
                this.Logger.LogError(ex, "Error sending test notification");
            }
        }

        public async Task RefreshSettingsAsync()
        {
            try
            {
                this.IsLoading = true;
                this.SetStatus(this.GetLocalizedString("Settings_StatusLoading", "Loading settings..."));

                await this.settingsService.LoadSettingsAsync();
                await this.associationService.LoadConfigurationAsync();

                var settingsSnapshot = this.settingsService.Settings;
                var (defaultPowerPlanGuid, defaultPowerPlanName) = await this.associationService.GetDefaultPowerPlanAsync();
                this.cachedDefaultPowerPlanGuid = defaultPowerPlanGuid;
                this.cachedDefaultPowerPlanName = defaultPowerPlanName;
                if (!string.IsNullOrWhiteSpace(defaultPowerPlanGuid))
                {
                    settingsSnapshot.DefaultPowerPlanId = defaultPowerPlanGuid;
                    settingsSnapshot.DefaultPowerPlanName = defaultPowerPlanName;
                }

                this.isSyncingFromService = true;
                this.Settings.CopyFrom(settingsSnapshot);
                this.isSyncingFromService = false;

                var useDarkTheme = this.Settings.HasUserThemePreference
                    ? this.Settings.UseDarkTheme
                    : this.themeService.GetSystemUsesDarkTheme();

                this.isSyncingFromService = true;
                this.Settings.UseDarkTheme = useDarkTheme;
                this.isSyncingFromService = false;
                this.ApplyThemePreference(useDarkTheme, logUserAction: false);
                this.ApplyLanguagePreference(this.Settings.Language, logUserAction: false);

                this.SetSavedSettingsSnapshot(this.Settings);
                this.SetStatus(string.Empty, false);

                this.Logger.LogInformation("Settings refreshed");
            }
            catch (Exception ex)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusErrorLoadingFormat", "Error loading settings: {0}", ex.Message), isError: true);
                this.Logger.LogError(ex, "Error loading settings");
            }
            finally
            {
                this.isSyncingFromService = false;
                this.IsLoading = false;
            }
        }

        public bool CanClose()
        {
            return !this.HasUnsavedChanges;
        }

        private void OnSettingsServiceSettingsChanged(object? sender, ApplicationSettingsChangedEventArgs e)
        {
            // Marshal to UI thread to avoid cross-thread property change issues
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => this.ApplyPersistedSettings(e.NewSettings));
        }

        internal void ApplyPersistedSettings(ApplicationSettingsModel newSettings)
        {
            this.isSyncingFromService = true;
            try
            {
                var persistedSettings = newSettings.Clone();
                if (!string.IsNullOrWhiteSpace(this.cachedDefaultPowerPlanGuid))
                {
                    persistedSettings.DefaultPowerPlanId = this.cachedDefaultPowerPlanGuid;
                    persistedSettings.DefaultPowerPlanName = this.cachedDefaultPowerPlanName;
                }

                if (this.HasUnsavedChanges)
                {
                    var mergedSettings = MergeSettings(this.savedSettingsSnapshot, this.Settings, persistedSettings);
                    this.Settings.CopyFrom(mergedSettings);
                    this.savedSettingsSnapshot = persistedSettings;
                    this.UpdatePendingChangesState();
                    this.Logger.LogDebug("Settings changed externally while edits were pending; kept the pending edits and re-based the saved snapshot");
                    return;
                }

                this.Settings.CopyFrom(persistedSettings);
                this.SetSavedSettingsSnapshot(this.Settings);
                this.ApplyLanguagePreference(this.Settings.Language, logUserAction: false);
            }
            finally
            {
                this.isSyncingFromService = false;
            }
        }

        internal static ApplicationSettingsModel MergeSettings(
            ApplicationSettingsModel previousPersisted,
            ApplicationSettingsModel locallyEdited,
            ApplicationSettingsModel newlyPersisted)
        {
            var previousJson = JsonSerializer.SerializeToNode(previousPersisted)!.AsObject();
            var localJson = JsonSerializer.SerializeToNode(locallyEdited)!.AsObject();
            var mergedJson = JsonSerializer.SerializeToNode(newlyPersisted)!.AsObject();

            foreach (var property in localJson)
            {
                if (!JsonNode.DeepEquals(property.Value, previousJson[property.Key]))
                {
                    mergedJson[property.Key] = property.Value?.DeepClone();
                }
            }

            return mergedJson.Deserialize<ApplicationSettingsModel>()!;
        }

        protected override void OnDispose()
        {
            this.Settings.PropertyChanged -= this.OnSettingsPropertyChanged;
            this.settingsService.SettingsChanged -= this.OnSettingsServiceSettingsChanged;
            this.localizationService.LanguageChanged -= this.OnLanguageChanged;
            if (this.coreMaskService != null)
            {
                this.coreMaskService.AvailableMasks.CollectionChanged -= this.OnShortcutMasksChanged;
            }

            this.StopRecording();
            base.OnDispose();
        }

        private void OnLanguageChanged(object? sender, string language)
        {
            this.RefreshShortcutMasks();
            this.RefreshAssignmentChoices();
            this.UpdateLastCheckedText();
            this.ShowLatestUpdateVersion(this.latestUpdateVersionNumber, this.latestUpdateVersionChecked);
            this.RefreshShortcutRows();
            this.RefreshEntries();
            TaskSafety.FireAndForget(this.RefreshReservedCpuSetsStatusAsync(), ex => this.Logger.LogDebug(ex, "Could not translate the reserved CPU Set state"));
        }

        private async Task RefreshPowerPlansAsync()
        {
            try
            {
                var powerPlans = await this.powerPlanService.GetPowerPlansAsync();

                this.AvailablePowerPlans.Clear();
                foreach (var plan in powerPlans)
                {
                    this.AvailablePowerPlans.Add(plan);
                }

                this.Logger.LogDebug("Refreshed {Count} power plans", this.AvailablePowerPlans.Count);
            }
            catch (Exception ex)
            {
                this.Logger.LogError(ex, "Failed to refresh power plans");
            }
        }

        internal Func<string, string, bool> ConfirmPrompt { get; set; } = (message, title) =>
            ThreadPilot.Helpers.AppMessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        // A portable copy cannot autostart safely, so offer the official installer through the verified update
        // path; the installed copy turns autostart on at its first start (App.OnStartup).
        // Null when the installer started; otherwise why not (empty when the user declined).
        private async Task<string?> TryInstallForAutostartAsync()
        {
            var confirmed = this.ConfirmPrompt(
                this.GetLocalizedString(
                    "Settings_AutostartInstallConfirmMessage",
                    "Autostart needs ThreadPilot installed in Program Files. Download, verify and install the official version now? ThreadPilot restarts from Program Files with autostart on; you can delete this portable folder afterwards."),
                this.GetLocalizedString("Settings_AutostartInstallConfirmTitle", "Install ThreadPilot for autostart"));
            if (!confirmed)
            {
                return string.Empty;
            }

            var check = await this.updateService.CheckForUpdatesAsync(new UpdateCheckRequest(UpdateCheckTrigger.Manual));
            if (check.Release == null)
            {
                return check.Message;
            }

            // Never downgrade: a portable copy newer than the latest release (a beta or dev build) has nothing to install.
            if (check.Release.Version < check.CurrentVersion)
            {
                return this.GetLocalizedString(
                    "Settings_WarningAutostartNoInstallableRelease",
                    "No official installer of this version or newer was found. For a preview version, turn on \"Include prerelease updates\" and save again.");
            }

            // Saved before the installer starts, since this copy is closed for it.
            this.Settings.AutostartWithWindows = true;
            await this.PersistEditedSettingsAsync();
            var result = await this.updateService.DownloadAndInstallAsync(check.Release);
            return result.Status == UpdateInstallStatus.Started ? null : result.Message;
        }

        internal void SetAvailableUpdate(UpdateReleaseInfo? release)
        {
            this.availableUpdate = release;
            this.IsUpdateAvailable = release != null;
            if (release != null)
            {
                this.ShowLatestUpdateVersion($"v{release.Version}", isChecked: true);
            }

            this.UpdateLastCheckedText();
            this.RefreshEntries();
        }

        private async Task CheckUpdatesAsync()
        {
            try
            {
                this.IsLoading = true;
                this.SetStatus(this.GetLocalizedString("Settings_StatusCheckingUpdates", "Checking for updates..."));

                var result = await this.updateService.CheckForUpdatesAsync(new UpdateCheckRequest(UpdateCheckTrigger.Manual));
                this.UpdateLastCheckedText();

                if (result.Status == UpdateCheckStatus.Failed)
                {
                    this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusLatestUnknown", "Unable to determine the latest version."), isError: true);
                    await this.notificationService.ShowErrorNotificationAsync(
                        UiText.Text("Msg_Settings_UpdateCheck", "Update Check"),
                        result.Message);
                    return;
                }

                if (result.IsUpdateAvailable && result.Release != null)
                {
                    this.SetAvailableUpdate(result.Release);
                    this.SetStatus(this.GetLocalizedString("Settings_StatusNewVersionFormat", "New version available: {0}", result.Release.Version), false);
                    await this.notificationService.ShowNotificationAsync(
                        UiText.Text("Msg_Settings_UpdateAvailable", "Update available"),
                        UiText.Text("Msg_Settings_ThreadpilotIsAvailable", "ThreadPilot {0} is available.", result.Release.Version),
                        NotificationType.Information);
                }
                else
                {
                    this.availableUpdate = null;
                    this.ShowLatestUpdateVersion(result.Release != null ? $"v{result.Release.Version}" : null, isChecked: true);
                    this.IsUpdateAvailable = false;
                    this.SetStatus(this.GetLocalizedString("Settings_StatusUpToDateFormat", "Application is up to date. Installed version: {0}", this.ApplicationVersion), false);
                    await this.notificationService.ShowSuccessNotificationAsync(
                        UiText.Text("Msg_Settings_ApplicationUpToDate", "Application up to date"),
                        UiText.Text("Msg_Settings_InstalledVersion", "Installed version: {0}", this.ApplicationVersion));
                }
            }
            catch (Exception ex)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusUpdateErrorFormat", "Error while checking updates: {0}", ex.Message), isError: true);
                this.Logger.LogError(ex, "Error checking for updates");

                await this.notificationService.ShowErrorNotificationAsync(
                    UiText.Text("Msg_Settings_UpdateCheckError", "Update check error"),
                    UiText.Text("Msg_Settings_UnableToVerifyUpdates", "Unable to verify updates"),
                    ex);
            }
            finally
            {
                this.IsLoading = false;
                this.RefreshEntries();
            }
        }

        private async Task DownloadAndInstallUpdateAsync()
        {
            if (this.availableUpdate == null)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusLatestUnknown", "Unable to determine the latest version."), isError: true);
                return;
            }

            var message = this.GetLocalizedString(
                "Settings_UpdateConfirmMessageFormat",
                "ThreadPilot will download, verify and install version {0}, then restart automatically. Continue?",
                this.availableUpdate.Version);
            var confirmation = ThreadPilot.Helpers.AppMessageBox.Show(
                message,
                this.GetLocalizedString("Settings_UpdateConfirmTitle", "Install ThreadPilot update"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (confirmation != MessageBoxResult.Yes)
            {
                this.SetStatus(this.GetLocalizedString("Settings_StatusUpdateCanceled", "Update canceled."), false);
                return;
            }

            try
            {
                this.IsLoading = true;
                this.SetStatus(this.GetLocalizedString("Settings_StatusDownloadingUpdate", "Downloading and verifying update..."));

                var result = await this.updateService.DownloadAndInstallAsync(this.availableUpdate);
                if (result.Status == UpdateInstallStatus.Started)
                {
                    this.SetStatus(this.GetLocalizedString("Settings_StatusUpdateInstallerStarted", "Update installer started."), false);
                    await this.notificationService.ShowNotificationAsync(
                        UiText.Text("Msg_Settings_UpdateInstallerStarted", "Update installer started"),
                        UiText.Text("Msg_Settings_ThreadpilotWillCloseWhileThe", "ThreadPilot will close while the installer runs."),
                        NotificationType.Information);
                }
                else
                {
                    this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusUpdateInstallFailedFormat", "Update install failed: {0}", result.Message), isError: true);
                    await this.notificationService.ShowErrorNotificationAsync(
                        UiText.Text("Msg_Settings_UpdateInstallFailed", "Update install failed"),
                        result.Message);
                }
            }
            catch (Exception ex)
            {
                this.ShowLastingStatus(this.GetLocalizedString("Settings_StatusUpdateInstallFailedFormat", "Update install failed: {0}", ex.Message), isError: true);
                this.Logger.LogError(ex, "Error downloading or installing update");
                await this.notificationService.ShowErrorNotificationAsync(
                    UiText.Text("Msg_Settings_UpdateInstallFailed", "Update install failed"),
                    UiText.Text("Msg_Settings_UnableToDownloadOrStart", "Unable to download or start the update installer"),
                    ex);
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        private void ShowLatestUpdateVersion(string? version, bool isChecked)
        {
            this.latestUpdateVersionNumber = version;
            this.latestUpdateVersionChecked = isChecked;
            this.LatestUpdateVersion = version ?? (isChecked
                ? this.GetLocalizedString("Settings_UpdateLatestUnknown", "Unknown")
                : this.GetLocalizedString("Settings_UpdateNotChecked", "Not checked"));
        }

        private void UpdateLastCheckedText()
        {
            var lastCheck = this.settingsService.Settings.LastUpdateCheckUtc;
            this.LastUpdateCheckText = lastCheck.HasValue
                ? lastCheck.Value.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture)
                : this.GetLocalizedString("Settings_UpdateLastCheckedNever", "Never");
        }

        private string GetLocalizedString(string key, string fallback, params object[] args)
        {
            var localized = this.localizationService.GetString(key);
            var format = string.IsNullOrWhiteSpace(localized) || string.Equals(localized, key, StringComparison.Ordinal)
                ? fallback
                : localized;

            return args.Length == 0 ? format : string.Format(format, args);
        }

        public async Task<bool> SaveIfDirtyAsync()
        {
            if (!this.HasUnsavedChanges)
            {
                return true;
            }

            await this.SaveSettingsAsync();
            return !this.HasUnsavedChanges;
        }

        public async Task DiscardPendingChangesAsync()
        {
            if (!this.HasUnsavedChanges)
            {
                return;
            }

            await this.RefreshSettingsAsync();
        }

        private void UpdatePendingChangesState()
        {
            this.HasUnsavedChanges = !this.Settings.HasSameUserSettingsAs(this.savedSettingsSnapshot);
            this.RefreshEntries();
        }

        private void SetSavedSettingsSnapshot(ApplicationSettingsModel settingsSnapshot)
        {
            this.savedSettingsSnapshot = settingsSnapshot.Clone();
            this.HasUnsavedChanges = false;
            this.RefreshEntries();
        }
    }
}
