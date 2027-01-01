namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Helpers;

    /// <summary>
    /// Game Boost card on the Tweaks page. Every switch saves at once; the session service reacts to the
    /// settings change, so turning it off restores the running game without a restart.
    /// </summary>
    public partial class SystemTweaksViewModel
    {
        private readonly IApplicationSettingsService? settingsService;
        private readonly IGameSessionService? gameSessionService;
        private bool isLoadingGameBoost;
        private readonly IPowerPlanService? powerPlanService;
        private readonly ICpuTopologyService? cpuTopologyService;

        [ObservableProperty]
        private string gameDiagnostics = string.Empty;

        [RelayCommand]
        private async Task InspectGameAsync()
        {
            try
            {
                var decision = this.gameSessionService == null ? null : await this.gameSessionService.GetDecisionAsync();
                var report = await Task.Run(() => GameDiagnosticReport.Read(decision));
                var plan = this.powerPlanService == null ? null : await this.powerPlanService.GetActivePowerPlan();
                var relevant = this.TweakItems.Where(i => i.TweakType is SystemTweak.GameMode or SystemTweak.MemoryIntegrity
                    or SystemTweak.BackgroundRecording or SystemTweak.Hags or SystemTweak.WindowedOptimizations).ToList();
                this.GameDiagnostics = report + Environment.NewLine + this.GameBoostDecisionText + Environment.NewLine + $"Power plan: {plan?.Name ?? "Unknown"}"
                    + Environment.NewLine + UiText.Text("Msg_SystemTweaks_RelatedSettingsLastRefresh", "{0} related settings (last refresh):", relevant.Count) + " "
                    + string.Join(", ", relevant.Select(i => $"{i.Name}: {i.StatusText}"))
                    + Environment.NewLine + UiText.Text("Msg_SystemTweaks_SeePerformanceTimelineForApplied", "See Performance timeline for applied rules. Unparked CPU Sets indicate availability, not measured execution.");
            }
            catch (Exception ex)
            {
                this.GameDiagnostics = ex.Message;
            }
        }

        [ObservableProperty]
        private bool isGameBoostAvailable;

        [ObservableProperty]
        private bool gameBoostEnabled;

        [ObservableProperty]
        private bool gameBoostAutomatic = true;

        [ObservableProperty]
        private bool gameBoostIsolation;

        [ObservableProperty]
        private bool gameBoostIntelApo;

        /// <summary>The Intel APO mode is offered only on CPUs Intel lists, or when it is already selected.</summary>
        [ObservableProperty]
        private bool isIntelApoAvailable;

        [ObservableProperty]
        private bool intelApoDriverMissing;

        [ObservableProperty]
        private string intelApoStatusText = string.Empty;

        [ObservableProperty]
        private string gameBoostApoGamesText = string.Empty;

        [ObservableProperty]
        private bool gameBoostAboveNormal;

        [ObservableProperty]
        private bool gameBoostNetworkPriority;

        [ObservableProperty]
        private bool gameBoostReleaseOnSwitch = true;

        [ObservableProperty]
        private string gameBoostDecisionText = string.Empty;

        [ObservableProperty]
        private string gameBoostIsolationDescription =
            "Isolation also moves more secondary apps (launcher helpers, media players, office apps) and puts the selected background apps in efficiency mode (EcoQoS). On this CPU Windows still places the game.";

        [ObservableProperty]
        private string gameBoostManualGamesText = string.Empty;

        [ObservableProperty]
        private string gameBoostExcludedGamesText = string.Empty;

        [ObservableProperty]
        private string gameBoostBackgroundText = string.Empty;

        internal async Task LoadGameBoostAsync()
        {
            if (this.settingsService == null || this.gameSessionService == null)
            {
                return;
            }

            var settings = this.settingsService.Settings;
            await InvokeOnUiAsync(() =>
            {
                this.isLoadingGameBoost = true;
                try
                {
                    this.IsGameBoostAvailable = true;
                    this.GameBoostEnabled = settings.GameBoostEnabled;
                    this.SelectMode(settings.GameBoostMode);
                    this.GameBoostAboveNormal = settings.GameBoostAboveNormalPriority;
                    this.GameBoostNetworkPriority = settings.GameBoostNetworkPriority;
                    this.GameBoostReleaseOnSwitch = settings.GameBoostReleaseOnSwitch;
                    this.GameBoostManualGamesText = string.Join(Environment.NewLine, settings.GameBoostManualGames);
                    this.GameBoostExcludedGamesText = string.Join(Environment.NewLine, settings.GameBoostExcludedGames);
                    this.GameBoostApoGamesText = string.Join(Environment.NewLine, settings.GameBoostApoGames);
                    this.GameBoostBackgroundText = string.Join(Environment.NewLine, settings.GameBoostBackgroundProcesses);
                    this.loadedGameBoostLists = [this.GameBoostManualGamesText, this.GameBoostExcludedGamesText, this.GameBoostApoGamesText, this.GameBoostBackgroundText];
                }
                finally
                {
                    this.isLoadingGameBoost = false;
                }
            });

            await this.RefreshIntelApoAsync(settings.GameBoostMode == GameBoostMode.IntelApo);
            await this.RefreshGameBoostDecisionTextAsync();
        }

        private async Task RefreshIntelApoAsync(bool selected)
        {
            if (this.cpuTopologyService == null)
            {
                await InvokeOnUiAsync(() => this.IsIntelApoAvailable = selected);
                return;
            }

            var topology = await this.cpuTopologyService.DetectTopologyAsync();
            var performanceCores = topology.LogicalCores
                .Where(core => core.CoreType == CpuCoreType.PerformanceCore)
                .Select(core => core.PhysicalCoreId)
                .Distinct()
                .Count();
            var level = IntelApo.Classify(topology.CpuBrand, performanceCores);
            var (driver, appInstalled) = level == IntelApoSupportLevel.None
                ? (true, false)
                : await Task.Run(() => (IntelApo.HasDttDriver(), IntelApo.FindAppUserModelId() != null));
            var status = new List<string>
            {
                level == IntelApoSupportLevel.Full
                    ? this.Localize("GameBoost_IntelApo_Full", "This CPU is on Intel's verified list for APO.")
                    : this.Localize("GameBoost_IntelApo_Limited", "On this CPU Intel APO works only in Advanced Mode, without Intel validation."),
                appInstalled
                    ? this.Localize("GameBoost_IntelApo_AppInstalled", "Intel APO app installed.")
                    : this.Localize("GameBoost_IntelApo_AppMissing", "Intel APO app not installed: Open Intel APO leads to the Microsoft Store."),
            };
            if (!driver)
            {
                status.Add(this.Localize("GameBoost_IntelApo_NoDriver", "Intel DTT driver not found: APO does not work without it, and it may also need enabling in the BIOS."));
            }

            await InvokeOnUiAsync(() =>
            {
                this.IsIntelApoAvailable = level != IntelApoSupportLevel.None || selected;
                this.IntelApoDriverMissing = !driver;
                this.IntelApoStatusText = level == IntelApoSupportLevel.None ? string.Empty : string.Join(" ", status);
            });
        }

        [RelayCommand]
        private void OpenIntelApo()
        {
            try
            {
                IntelApo.OpenAppOrStore();
            }
            catch (Exception ex)
            {
                this.SetError(this.Localize("GameBoost_IntelApo_OpenFailed", "Could not open Intel APO"), ex);
            }
        }

        [RelayCommand]
        private void OpenIntelApoGames() => this.OpenExternalLink(IntelApo.SupportedGamesUrl);

        [RelayCommand]
        private void OpenIntelDttDriver() => this.OpenExternalLink(IntelApo.DriverUrl);

        [RelayCommand]
        private Task SaveGameBoostListsAsync() => this.SaveGameBoostAsync();

        // What each list box showed when it was last loaded or saved: a box that differs holds edits not saved yet.
        private string[] loadedGameBoostLists = ["", "", "", ""];

        private void OnGameBoostSettingsChanged(object? sender, ApplicationSettingsChangedEventArgs e) =>
            _ = InvokeOnUiAsync(() => this.ApplyGameBoostSettings(e.NewSettings));

        /// <summary>Shows Game Boost settings changed elsewhere (the command line); a list with unsaved edits keeps them and says so.</summary>
        internal void ApplyGameBoostSettings(ApplicationSettingsModel settings)
        {
            if (!this.IsGameBoostAvailable)
            {
                return;
            }

            this.isLoadingGameBoost = true;
            try
            {
                this.GameBoostEnabled = settings.GameBoostEnabled;
                this.SelectMode(settings.GameBoostMode);
                this.GameBoostAboveNormal = settings.GameBoostAboveNormalPriority;
                this.GameBoostNetworkPriority = settings.GameBoostNetworkPriority;
                this.GameBoostReleaseOnSwitch = settings.GameBoostReleaseOnSwitch;
                var kept = false;
                kept |= this.ReloadList(0, this.GameBoostManualGamesText, settings.GameBoostManualGames, text => this.GameBoostManualGamesText = text);
                kept |= this.ReloadList(1, this.GameBoostExcludedGamesText, settings.GameBoostExcludedGames, text => this.GameBoostExcludedGamesText = text);
                kept |= this.ReloadList(2, this.GameBoostApoGamesText, settings.GameBoostApoGames, text => this.GameBoostApoGamesText = text);
                kept |= this.ReloadList(3, this.GameBoostBackgroundText, settings.GameBoostBackgroundProcesses, text => this.GameBoostBackgroundText = text);
                if (kept)
                {
                    this.RefreshStatusText = this.Localize("GameBoost_ListsChangedExternally", "Game Boost lists modified from the command line: saving will overwrite them.");
                }
            }
            finally
            {
                this.isLoadingGameBoost = false;
            }
        }

        // Returns true when the box holds unsaved edits that differ from the new stored list (kept, not overwritten).
        private bool ReloadList(int index, string current, IReadOnlyList<string> stored, Action<string> set)
        {
            var storedText = string.Join(Environment.NewLine, stored);
            if (current == this.loadedGameBoostLists[index] || SplitLines(current).SequenceEqual(stored, StringComparer.OrdinalIgnoreCase))
            {
                set(storedText);
                this.loadedGameBoostLists[index] = storedText;
                return false;
            }

            return true;
        }

        partial void OnGameBoostEnabledChanged(bool value) => this.QueueGameBoostSave();

        partial void OnGameBoostAboveNormalChanged(bool value) => this.QueueGameBoostSave();

        partial void OnGameBoostNetworkPriorityChanged(bool value) => this.QueueGameBoostSave();

        partial void OnGameBoostReleaseOnSwitchChanged(bool value) => this.QueueGameBoostSave();

        partial void OnGameBoostAutomaticChanged(bool value) => this.OnModeChosen(value, GameBoostMode.Automatic);

        partial void OnGameBoostIsolationChanged(bool value) => this.OnModeChosen(value, GameBoostMode.Isolation);

        partial void OnGameBoostIntelApoChanged(bool value) => this.OnModeChosen(value, GameBoostMode.IntelApo);

        private void OnModeChosen(bool chosen, GameBoostMode mode)
        {
            if (chosen)
            {
                this.SelectMode(mode);
                this.QueueGameBoostSave();
            }
        }

        private void SelectMode(GameBoostMode mode)
        {
            this.GameBoostAutomatic = mode == GameBoostMode.Automatic;
            this.GameBoostIsolation = mode == GameBoostMode.Isolation;
            this.GameBoostIntelApo = mode == GameBoostMode.IntelApo;
        }

        private void QueueGameBoostSave()
        {
            if (!this.isLoadingGameBoost)
            {
                TaskSafety.FireAndForget(
                    this.SaveGameBoostAsync(),
                    ex => this.SetError(this.Localize("GameBoost_SaveFailed", "Could not save Game Boost settings"), ex));
            }
        }

        private async Task SaveGameBoostAsync()
        {
            if (this.settingsService == null)
            {
                return;
            }

            var enabled = this.GameBoostEnabled;
            var mode = this.GameBoostIntelApo ? GameBoostMode.IntelApo
                : this.GameBoostIsolation ? GameBoostMode.Isolation
                : GameBoostMode.Automatic;
            var aboveNormal = this.GameBoostAboveNormal;
            var networkPriority = this.GameBoostNetworkPriority;
            var releaseOnSwitch = this.GameBoostReleaseOnSwitch;
            var manualGames = SplitLines(this.GameBoostManualGamesText);
            var excludedGames = SplitLines(this.GameBoostExcludedGamesText);
            var apoGames = SplitLines(this.GameBoostApoGamesText);
            var backgroundProcesses = SplitLines(this.GameBoostBackgroundText);

            await this.settingsService.EditSettingsAsync(draft =>
            {
                draft.GameBoostEnabled = enabled;
                draft.GameBoostMode = mode;
                draft.GameBoostAboveNormalPriority = aboveNormal;
                draft.GameBoostNetworkPriority = networkPriority;
                draft.GameBoostReleaseOnSwitch = releaseOnSwitch;
                draft.GameBoostManualGames = manualGames;
                draft.GameBoostExcludedGames = excludedGames;
                draft.GameBoostApoGames = apoGames;
                draft.GameBoostBackgroundProcesses = backgroundProcesses;
            });
            this.loadedGameBoostLists = [this.GameBoostManualGamesText, this.GameBoostExcludedGamesText, this.GameBoostApoGamesText, this.GameBoostBackgroundText];
            await this.LogUserActionAsync(
                "GameBoostSettingsChanged",
                enabled
                    ? UiText.Text("Activity_GameBoostOn", "Game Boost on, {0}", UiText.Text("GameBoost_Mode_" + mode, mode.ToString()))
                    : UiText.Text("Activity_GameBoostOff", "Game Boost off, {0}", UiText.Text("GameBoost_Mode_" + mode, mode.ToString())),
                "GameBoost");
            await this.RefreshGameBoostDecisionTextAsync();
        }

        private async Task RefreshGameBoostDecisionTextAsync()
        {
            if (this.gameSessionService == null)
            {
                return;
            }

            var decision = await this.gameSessionService.GetDecisionAsync();
            var game = decision.GameSelection?.GlobalLogicalProcessorIndexes.Count ?? 0;
            var background = decision.BackgroundSelection?.GlobalLogicalProcessorIndexes.Count ?? 0;
            var isolation = decision.Kind switch
            {
                GameBoostTopologyKind.IntelHybrid => this.Localize(
                    "GameBoost_Isolation_Intel",
                    "Isolation also moves more secondary apps (launcher helpers, media players, office apps), puts the selected background apps in efficiency mode (EcoQoS) and keeps the game on the P-cores."),
                GameBoostTopologyKind.AmdSymmetricMultiL3 => this.Localize(
                    "GameBoost_Isolation_AmdEqual",
                    "Isolation also moves more secondary apps (launcher helpers, media players, office apps), puts the selected background apps in efficiency mode (EcoQoS) and, on CPUs with two equal CCDs, keeps the game on CCD0."),
                GameBoostTopologyKind.AmdAsymmetricCache => this.Localize(
                    "GameBoost_Isolation_AmdVCache",
                    "Isolation also moves more secondary apps (launcher helpers, media players, office apps), puts the selected background apps in efficiency mode (EcoQoS) and keeps the game on the CCD with 3D V-Cache."),
                _ => this.Localize(
                    "GameBoost_Isolation_Generic",
                    "Isolation also moves more secondary apps (launcher helpers, media players, office apps) and puts the selected background apps in efficiency mode (EcoQoS). On this CPU Windows still places the game."),
            };
            var text = decision.Kind switch
            {
                GameBoostTopologyKind.AmdAsymmetricCache => this.Localize(
                    "GameBoost_Decision_AmdVCache",
                    "Game on the CCD with 3D V-Cache ({0} CPUs), selected background apps on the other CCD ({1} CPUs).",
                    game,
                    background),
                GameBoostTopologyKind.AmdSymmetricMultiL3 when decision.GameSelection != null => this.Localize(
                    "GameBoost_Decision_AmdCcd0",
                    "Game on CCD0 ({0} CPUs), background apps on the other CCD ({1} CPUs).",
                    game,
                    background),
                GameBoostTopologyKind.AmdSymmetricMultiL3 => this.Localize(
                    "GameBoost_Decision_AmdBackgroundOnly",
                    "Windows places the game; selected background apps move off CCD0 ({0} CPUs). Isolation also keeps the game on CCD0.",
                    background),
                GameBoostTopologyKind.IntelHybrid => this.Localize(
                    "GameBoost_Decision_IntelHybrid",
                    "Game on the P-cores ({0} CPUs), selected background apps on the E-cores ({1} CPUs).",
                    game,
                    background),
                _ => this.Localize(
                    "GameBoost_Decision_Unsupported",
                    "On this CPU Windows decides the cores; Game Boost only applies the optional priority."),
            };

            if (this.GameBoostIntelApo)
            {
                text = this.Localize(
                    "GameBoost_Decision_IntelApo",
                    "Games listed for Intel APO keep every core: ThreadPilot leaves their CPU Sets and affinity to APO. Other games:")
                    + " " + text;
            }

            await InvokeOnUiAsync(() =>
            {
                this.GameBoostDecisionText = text;
                this.GameBoostIsolationDescription = isolation;
            });
        }

        private static List<string> SplitLines(string text) =>
            (text ?? string.Empty)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
    }
}
