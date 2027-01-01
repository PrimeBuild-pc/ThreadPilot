namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
    using System.Windows.Input;
    using System.Xml.Linq;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class SettingsViewModelThemeTests
    {
        [Fact]
        public async Task Constructor_DefersPowerPlanLoadingUntilInitializeAsync()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            harness.PowerPlans.Verify(service => service.GetPowerPlansAsync(), Times.Never);

            await viewModel.InitializeAsync();

            harness.PowerPlans.Verify(service => service.GetPowerPlansAsync(), Times.Once);
        }

        [Fact]
        public async Task ChangingTheme_AppliesThemeAndLogsVisibleActivityEntry()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            viewModel.Settings.UseDarkTheme = true;

            harness.Theme.Verify(service => service.ApplyTheme(true), Times.Once);
            harness.Tray.Verify(service => service.ApplyTheme(true), Times.Once);
            harness.Logging.Verify(
                service => service.LogUserActionAsync(
                    "ThemeChanged",
                    "Theme changed to Dark",
                    null),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Settings", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Success, entry.Severity);
            Assert.Equal("Theme changed to Dark", entry.Message);
            Assert.Equal("Theme changed to Dark.", viewModel.StatusMessage);
        }

        [Fact]
        public void ChangingTheme_ToSameValue_DoesNotApplyOrLogAgain()
        {
            var harness = new Harness(initialDarkTheme: true);
            var viewModel = harness.CreateViewModel();

            viewModel.Settings.UseDarkTheme = true;

            harness.Theme.Verify(service => service.ApplyTheme(It.IsAny<bool>()), Times.Never);
            harness.Tray.Verify(service => service.ApplyTheme(It.IsAny<bool>()), Times.Never);
            harness.Logging.Verify(
                service => service.LogUserActionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()),
                Times.Never);
        }

        [Fact]
        public async Task ChangingApplyPersistentRulesOnProcessStart_UpdatesSettingAndLogsVisibleActivityEntry()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            viewModel.Settings.ApplyPersistentRulesOnProcessStart = false;

            Assert.False(viewModel.Settings.ApplyPersistentRulesOnProcessStart);
            harness.Logging.Verify(
                service => service.LogUserActionAsync(
                    "SettingsChanged",
                    "[Settings] Apply saved rules at process start disabled.",
                    null),
                Times.Once);
            var disabledEntry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Settings", disabledEntry.Category);
            Assert.Equal("[Settings] Apply saved rules at process start disabled.", disabledEntry.Message);

            viewModel.Settings.ApplyPersistentRulesOnProcessStart = true;

            Assert.True(viewModel.Settings.ApplyPersistentRulesOnProcessStart);
            harness.Logging.Verify(
                service => service.LogUserActionAsync(
                    "SettingsChanged",
                    "[Settings] Apply saved rules at process start enabled.",
                    null),
                Times.Once);
            var entries = await harness.Audit.GetEntriesAsync();
            Assert.Contains(entries, entry => entry.Message == "[Settings] Apply saved rules at process start enabled.");
        }

        [Fact]
        public void LanguageChange_UpdatesTheUpdateTexts()
        {
            var harness = new Harness();
            var language = "en";
            harness.Localization.Setup(service => service.GetString(It.IsAny<string>())).Returns<string>(key => $"{language}:{key}");
            var viewModel = harness.CreateViewModel();
            Assert.Equal("en:Settings_UpdateNotChecked", viewModel.LatestUpdateVersion);

            language = "it";
            harness.Localization.Raise(service => service.LanguageChanged += null, harness.Localization.Object, "it-IT");

            Assert.Equal("it:Settings_UpdateNotChecked", viewModel.LatestUpdateVersion);
            Assert.Equal("it:Settings_UpdateLastCheckedNever", viewModel.LastUpdateCheckText);
        }

        [Fact]
        public async Task ChangingLanguage_AppliesLanguageAndLogsVisibleActivityEntry()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            viewModel.Settings.Language = "zh-CN";

            harness.Localization.Verify(service => service.ApplyLanguage("zh-CN"), Times.Once);
            harness.Logging.Verify(
                service => service.LogUserActionAsync(
                    "LanguageChanged",
                    "Language changed to Simplified Chinese",
                    null),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Language changed to Simplified Chinese", entry.Message);
            Assert.Equal("Language changed to Simplified Chinese.", viewModel.StatusMessage);
        }

        [Fact]
        public void ChangingLanguage_UsesLocalizedStatusMessage()
        {
            var harness = new Harness();
            harness.Localization
                .Setup(service => service.GetString(It.IsAny<string>()))
                .Returns<string>(key => key switch
                {
                    "Settings_LanguageSimplifiedChinese" => "ç®€ä½“ä¸­æ–‡",
                    "Settings_StatusLanguageChangedFormat" => "è¯­è¨€å·²åˆ‡æ¢ä¸º{0}ã€‚",
                    _ => key,
                });
            var viewModel = harness.CreateViewModel();

            viewModel.Settings.Language = "zh-CN";

            Assert.Equal("è¯­è¨€å·²åˆ‡æ¢ä¸ºç®€ä½“ä¸­æ–‡ã€‚", viewModel.StatusMessage);
        }

        [Fact]
        public async Task SaveSettingsCommand_PersistsSelectedLanguage()
        {
            var harness = new Harness();
            ApplicationSettingsModel? savedSettings = null;
            harness.SettingsService
                .Setup(service => service.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                .Callback<Action<ApplicationSettingsModel>>(edit =>
                {
                    var draft = harness.PersistedSettings.Clone();
                    edit(draft);
                    savedSettings = draft;
                })
                .Returns(Task.CompletedTask);
            var viewModel = harness.CreateViewModel();
            viewModel.Settings.Language = "zh-CN";

            await ((IAsyncRelayCommand)viewModel.SaveSettingsCommand).ExecuteAsync(null);

            Assert.NotNull(savedSettings);
            Assert.Equal("zh-CN", savedSettings.Language);
            Assert.False(viewModel.HasUnsavedChanges);
        }

        [Theory]
        [InlineData(true, 1, 4, 0, true)]   // accepted, release 1.4.0 >= current 1.3.1: installs, autostart stays on
        [InlineData(false, 1, 4, 0, false)] // declined: nothing installed, autostart back off
        [InlineData(true, 1, 2, 0, false)]  // only an older release exists: never downgrade
        public async Task SaveSettingsCommand_PortableAutostart_OffersTheVerifiedInstaller(
            bool accept, int major, int minor, int patch, bool expectInstall)
        {
            var harness = new Harness();
            harness.Autostart.Setup(service => service.CheckAutostartStatusAsync()).ReturnsAsync(false);
            harness.Autostart.Setup(service => service.EnableAutostartAsync(It.IsAny<bool>())).ReturnsAsync(false);
            harness.Autostart.SetupGet(service => service.IsAutostartSupported).Returns(false);
            var release = new UpdateReleaseInfo(
                new SemanticVersion(major, minor, patch),
                $"v{major}.{minor}.{patch}",
                new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases"),
                false,
                []);
            harness.Updates
                .Setup(service => service.CheckForUpdatesAsync(It.IsAny<UpdateCheckRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, new SemanticVersion(1, 3, 1), release, "ok"));
            harness.Updates
                .Setup(service => service.DownloadAndInstallAsync(release, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UpdateInstallResult(UpdateInstallStatus.Started, "started"));
            var viewModel = harness.CreateViewModel();
            var prompts = 0;
            viewModel.ConfirmPrompt = (_, _) =>
            {
                prompts++;
                return accept;
            };
            viewModel.Settings.AutostartWithWindows = true;

            await ((IAsyncRelayCommand)viewModel.SaveSettingsCommand).ExecuteAsync(null);

            Assert.Equal(1, prompts);
            harness.Updates.Verify(
                service => service.DownloadAndInstallAsync(It.IsAny<UpdateReleaseInfo>(), It.IsAny<CancellationToken>()),
                expectInstall ? Times.Once() : Times.Never());
            Assert.Equal(expectInstall, viewModel.Settings.AutostartWithWindows);
        }

        [Fact]
        public async Task SaveSettingsCommand_PortableBetaAutostart_SaysWhyNothingWasInstalled()
        {
            // A beta copy with prerelease updates off finds only the older stable release: it must say so
            // instead of repeating the generic "needs Program Files" warning.
            var harness = new Harness();
            harness.Autostart.Setup(service => service.CheckAutostartStatusAsync()).ReturnsAsync(false);
            harness.Autostart.Setup(service => service.EnableAutostartAsync(It.IsAny<bool>())).ReturnsAsync(false);
            harness.Autostart.SetupGet(service => service.IsAutostartSupported).Returns(false);
            var stable = new UpdateReleaseInfo(
                new SemanticVersion(1, 7, 7),
                "v1.7.7",
                new Uri("https://github.com/PrimeBuild-pc/ThreadPilot/releases"),
                false,
                []);
            harness.Updates
                .Setup(service => service.CheckForUpdatesAsync(It.IsAny<UpdateCheckRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UpdateCheckResult(UpdateCheckStatus.UpToDate, new SemanticVersion(1, 7, 8, "beta.1"), stable, "ok"));
            var viewModel = harness.CreateViewModel();
            viewModel.ConfirmPrompt = (_, _) => true;
            viewModel.Settings.AutostartWithWindows = true;

            await ((IAsyncRelayCommand)viewModel.SaveSettingsCommand).ExecuteAsync(null);

            Assert.Contains("Include prerelease updates", viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.False(viewModel.Settings.AutostartWithWindows);
        }

        [Fact]
        public async Task SaveSettingsCommand_WhenStartMinimizedIsDisabled_UpdatesEnabledAutostart()
        {
            var harness = new Harness(initialStartMinimized: true);
            harness.Autostart
                .Setup(service => service.UpdateAutostartAsync(false))
                .ReturnsAsync(true);
            var viewModel = harness.CreateViewModel();
            viewModel.Settings.StartMinimized = false;

            await ((IAsyncRelayCommand)viewModel.SaveSettingsCommand).ExecuteAsync(null);

            harness.Autostart.Verify(service => service.UpdateAutostartAsync(false), Times.Once);
        }

        [Fact]
        public async Task SaveSettingsCommand_MergesPendingEditWithExternalUpdate()
        {
            var harness = new Harness();
            ApplicationSettingsModel? savedSettings = null;
            harness.SettingsService
                .Setup(service => service.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                .Callback<Action<ApplicationSettingsModel>>(edit =>
                {
                    var draft = harness.PersistedSettings.Clone();
                    edit(draft);
                    savedSettings = draft;
                })
                .Returns(Task.CompletedTask);
            var viewModel = harness.CreateViewModel();
            viewModel.Settings.Language = "it-IT";
            // The background edit reached the store before the dispatcher delivered its event.
            var checkTime = DateTimeOffset.UtcNow;
            harness.PersistedSettings.LastUpdateCheckUtc = checkTime;
            await ((IAsyncRelayCommand)viewModel.SaveSettingsCommand).ExecuteAsync(null);

            Assert.NotNull(savedSettings);
            Assert.Equal("it-IT", savedSettings.Language);
            Assert.Equal(checkTime, savedSettings.LastUpdateCheckUtc);
        }

        [Fact]
        public async Task SaveSettings_WhenItFails_ShowsAnErrorUntilTheNextEdit()
        {
            var harness = new Harness();
            harness.SettingsService
                .Setup(service => service.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                .ThrowsAsync(new IOException("disk full"));
            var viewModel = harness.CreateViewModel();
            viewModel.Settings.EnableDebugLogging = true;

            await ((IAsyncRelayCommand)viewModel.SaveSettingsCommand).ExecuteAsync(null);

            Assert.True(viewModel.HasError);
            Assert.False(viewModel.IsBusy);
            Assert.Contains("disk full", viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.True(viewModel.HasUnsavedChanges);

            viewModel.Settings.EnablePerformanceCounters = true;

            Assert.False(viewModel.HasError);
            Assert.Equal(string.Empty, viewModel.StatusMessage);
        }

        [Fact]
        public async Task Refreshing_LeavesNoStatusMessage()
        {
            var harness = new Harness(initialDarkTheme: true);
            var viewModel = harness.CreateViewModel();

            await viewModel.RefreshSettingsAsync();
            Assert.Equal(string.Empty, viewModel.StatusMessage);

            viewModel.ApplyPersistedSettings(new ApplicationSettingsModel { Language = "it-IT" });
            Assert.Equal(string.Empty, viewModel.StatusMessage);
        }

        [Theory]
        [InlineData(false)] // new profile: the list is empty and the defaults are shown
        [InlineData(true)] // profile saved before the two mask actions existed: they are added to the list
        public void ShortcutRows_PutTheGameMaskShortcutLast(bool savedBeforeTheMaskActions)
        {
            var harness = new Harness();
            if (savedBeforeTheMaskActions)
            {
                harness.PersistedSettings.KeyboardShortcuts = [Shortcut(ShortcutActions.ShowMainWindow, Key.T), Shortcut(ShortcutActions.ToggleMonitoring, Key.M)];
            }

            var viewModel = harness.CreateViewModel(DefaultShortcuts());

            Assert.Equal(
                [ShortcutActions.ShowMainWindow, ShortcutActions.ToggleMonitoring, ShortcutActions.ClearGameMask, ShortcutActions.ApplyGameMask],
                viewModel.ShortcutRows.Select(row => row.ActionName));
        }

        [Theory]
        [InlineData(0)] // Never edited: the saved list is empty and stands for the defaults.
        [InlineData(3)] // Saved before the last action existed.
        [InlineData(4)] // Saved in the order of the defaults, which is not the order of the rows.
        public void PuttingAShortcutBack_LeavesNothingToSave(int savedCount)
        {
            var harness = new Harness();
            harness.PersistedSettings.KeyboardShortcuts = [.. DefaultShortcuts().GetDefaultShortcuts().Values.Take(savedCount)];
            var viewModel = harness.CreateViewModel(DefaultShortcuts());
            var row = viewModel.ShortcutRows[0];

            row.IsEnabled = false;
            Assert.True(viewModel.HasUnsavedChanges);

            row.IsEnabled = true;
            Assert.False(viewModel.HasUnsavedChanges);
        }

        [Fact]
        public void LanguageChange_RewritesTheShortcutsAndKeepsPendingEdits()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel(DefaultShortcuts());
            viewModel.ShortcutRows[0].Key = Key.K;
            var rows = viewModel.ShortcutRows;

            harness.Localization.Raise(service => service.LanguageChanged += null, harness.Localization.Object, "it-IT");

            Assert.NotSame(rows, viewModel.ShortcutRows);
            Assert.Equal(Key.K, viewModel.ShortcutRows[0].Key);
        }

        [Fact]
        public void GestureText_FollowsTheEditedKeys()
        {
            var row = new ShortcutSettingsRow(Shortcut(ShortcutActions.ShowMainWindow, Key.T), () => { });
            var changed = new List<string?>();
            row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            Assert.Equal("Ctrl + Shift + T", row.GestureText);

            row.Key = Key.D1;
            Assert.Equal("Ctrl + Shift + 1", row.GestureText);
            Assert.Contains(nameof(ShortcutSettingsRow.GestureText), changed);

            changed.Clear();
            row.Alt = true;
            row.Windows = true;
            Assert.Equal("Ctrl + Alt + Shift + Win + 1", row.GestureText);
            Assert.Contains(nameof(ShortcutSettingsRow.GestureText), changed);
        }

        [Fact]
        public async Task Reset_GoesBackToTheSettingsOfANewProfile_WithoutRepeatingMigrationsOrNotices()
        {
            var harness = new Harness();
            harness.PersistedSettings.HasMigratedPersistentRuleCpuAssignmentModes = true;
            harness.PersistedSettings.HasMigratedCpuAssignmentModeDefault = true;
            harness.PersistedSettings.HasSeenCpuAssignmentModeChangeNotice = true;
            harness.PersistedSettings.HasSeenAutostartOffNotice = true;
            harness.SettingsService.Setup(service => service.GetDefaultSettings())
                .Returns(() => new ApplicationSettingsModel { Language = "it-IT", AutostartWithWindows = true, HasSeenAutostartOffNotice = false });
            var viewModel = harness.CreateViewModel();

            await ((IAsyncRelayCommand)viewModel.ResetToDefaultsCommand).ExecuteAsync(null);

            Assert.Equal("it-IT", viewModel.Settings.Language);
            Assert.True(viewModel.Settings.AutostartWithWindows);
            Assert.True(viewModel.Settings.HasMigratedPersistentRuleCpuAssignmentModes);
            Assert.True(viewModel.Settings.HasMigratedCpuAssignmentModeDefault);
            Assert.True(viewModel.Settings.HasSeenCpuAssignmentModeChangeNotice);
            Assert.True(viewModel.Settings.HasSeenAutostartOffNotice);
        }

        [Fact]
        public async Task Import_RegistersTheImportedShortcuts()
        {
            var harness = new Harness();
            var shortcuts = new Mock<IKeyboardShortcutService>();
            shortcuts.Setup(service => service.GetDefaultShortcuts()).Returns([]);
            var calls = new List<string>();
            shortcuts.Setup(service => service.ClearAllShortcutsAsync()).Callback(() => calls.Add("clear")).Returns(Task.CompletedTask);
            shortcuts.Setup(service => service.LoadShortcutsFromSettingsAsync()).Callback(() => calls.Add("load")).Returns(Task.CompletedTask);
            var viewModel = harness.CreateViewModel(shortcuts.Object);

            await viewModel.ImportAsync("{}");

            Assert.Equal(["clear", "load"], calls);
        }

        [Fact]
        public async Task OpeningThePageAgain_KeepsUnsavedChanges()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            viewModel.Settings.Language = "it-IT";

            await viewModel.InitializeAsync();

            Assert.Equal("it-IT", viewModel.Settings.Language);
            Assert.True(viewModel.HasUnsavedChanges);
        }

        [Fact]
        public async Task RefusedShortcut_IsNamedAsItsRowShowsIt()
        {
            var harness = new Harness();
            var shortcuts = Mock.Get(DefaultShortcuts());
            shortcuts.Setup(service => service.ApplyAndSaveAsync(It.IsAny<IReadOnlyList<KeyboardShortcut>>(), It.IsAny<Func<Task>>()))
                .ReturnsAsync(Shortcut(ShortcutActions.ShowMainWindow, Key.D5));
            var viewModel = harness.CreateViewModel(shortcuts.Object);
            viewModel.ShortcutRows[0].Key = Key.D5;

            await ((IAsyncRelayCommand)viewModel.SaveSettingsCommand).ExecuteAsync(null);

            Assert.Contains("Ctrl + Shift + 5", viewModel.StatusMessage, StringComparison.Ordinal);
        }

        [Fact]
        public async Task NavigationPrompt_SavePersistsPendingSettingsBeforeNavigating()
        {
            var harness = new Harness();
            harness.SettingsService
                .Setup(service => service.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                .Callback<Action<ApplicationSettingsModel>>(edit => edit(harness.PersistedSettings))
                .Returns(Task.CompletedTask);
            var viewModel = harness.CreateViewModel();
            viewModel.Settings.Language = "it-IT";

            var canNavigate = await NavigationBehavior.EnsureCanNavigateAsync(
                "Process",
                viewModel,
                () => Task.FromResult(System.Windows.MessageBoxResult.Yes));

            Assert.True(canNavigate);
            Assert.False(viewModel.HasUnsavedChanges);
            Assert.Equal("it-IT", harness.PersistedSettings.Language);
        }

        [Fact]
        public void SettingsView_ExposesAllSupportedLanguageSelections()
        {
            var view = ReadView();

            Assert.Contains("SelectedValue=\"{Binding Settings.Language}\"", view, StringComparison.Ordinal);
            foreach (var language in LocalizationService.SupportedLanguages)
            {
                Assert.Contains($"Tag=\"{language}\"", view, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void SettingsView_HasOnePrimaryActionAndNamesItsControls()
        {
            var view = XDocument.Parse(ReadView());

            Assert.Equal(
                "{Binding SaveSettingsCommand}",
                Assert.Single(view.Descendants(), element => ((string?)element.Attribute("Style"))?.Contains("SheetPrimaryButtonStyle", StringComparison.Ordinal) == true)
                    .Attribute("Command")?.Value);

            // A SettingRow names the control it holds; anywhere else the control says its name itself.
            var controls = view.Descendants()
                .Where(element => element.Name.LocalName is "ToggleSwitch" or "ToggleButton" or "ComboBox" or "NumberValue" or "TextBox")
                .ToArray();
            Assert.NotEmpty(controls);
            Assert.All(controls, control => Assert.True(
                control.Parent?.Name.LocalName == "SettingRow" ||
                control.Attribute("AutomationProperties.Name") != null ||
                control.Elements().Any(child => child.Name.LocalName == "AutomationProperties.Name"),
                $"No accessible name: {control}"));
        }

        private static string ReadView() => File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views", "SettingsView.xaml"));

        private static KeyboardShortcut Shortcut(string action, Key key) =>
            new() { ActionName = action, Key = key, Modifiers = ModifierKeys.Control | ModifierKeys.Shift };

        private static IKeyboardShortcutService DefaultShortcuts()
        {
            // The order of KeyboardShortcutService.GetDefaultShortcuts: the mask actions come first.
            var service = new Mock<IKeyboardShortcutService>();
            service.Setup(shortcuts => shortcuts.GetDefaultShortcuts()).Returns(() => new[]
            {
                Shortcut(ShortcutActions.ApplyGameMask, Key.F9),
                Shortcut(ShortcutActions.ClearGameMask, Key.F10),
                Shortcut(ShortcutActions.ShowMainWindow, Key.T),
                Shortcut(ShortcutActions.ToggleMonitoring, Key.M),
            }.ToDictionary(shortcut => shortcut.ActionName));
            return service.Object;
        }

        internal sealed class Harness
        {
            private readonly ApplicationSettingsModel settings;

            public Mock<IApplicationSettingsService> SettingsService { get; } = new(MockBehavior.Loose);

            public Mock<INotificationService> Notifications { get; } = new(MockBehavior.Loose);

            public Mock<IAutostartService> Autostart { get; } = new(MockBehavior.Loose);

            public Mock<IPowerPlanService> PowerPlans { get; } = new(MockBehavior.Loose);

            public Mock<IProcessPowerPlanAssociationService> Associations { get; } = new(MockBehavior.Loose);

            public Mock<IProcessMonitorManagerService> ProcessMonitorManager { get; } = new(MockBehavior.Loose);

            public Mock<IThemeService> Theme { get; } = new(MockBehavior.Loose);

            public Mock<ISystemTrayService> Tray { get; } = new(MockBehavior.Loose);

            public Mock<ILocalizationService> Localization { get; } = new(MockBehavior.Loose);

            public Mock<IUpdateService> Updates { get; } = new(MockBehavior.Loose);

            public Mock<IApplicationVersionProvider> VersionProvider { get; } = new(MockBehavior.Loose);

            public Mock<IEnhancedLoggingService> Logging { get; } = new(MockBehavior.Loose);

            public ActivityAuditService Audit { get; } = new(NullLogger<ActivityAuditService>.Instance);

            public ApplicationSettingsModel PersistedSettings => this.settings;

            public Harness(bool initialDarkTheme = false, bool initialStartMinimized = false)
            {
                this.settings = new ApplicationSettingsModel
                {
                    UseDarkTheme = initialDarkTheme,
                    HasUserThemePreference = initialDarkTheme,
                    StartMinimized = initialStartMinimized,
                    AutostartWithWindows = true,
                };
                this.SettingsService.SetupGet(service => service.Settings).Returns(this.settings);
                this.SettingsService.Setup(service => service.GetDefaultSettings()).Returns(() => new ApplicationSettingsModel());
                this.Autostart
                    .Setup(service => service.CheckAutostartStatusAsync())
                    .ReturnsAsync(true);
                this.PowerPlans
                    .Setup(service => service.GetPowerPlansAsync())
                    .ReturnsAsync(new ObservableCollection<PowerPlanModel>());
                this.PowerPlans
                    .Setup(service => service.GetCustomPowerPlansAsync())
                    .ReturnsAsync(new ObservableCollection<PowerPlanModel>());
                this.PowerPlans
                    .Setup(service => service.GetActivePowerPlan())
                    .ReturnsAsync((PowerPlanModel?)null);
                this.Associations
                    .Setup(service => service.GetDefaultPowerPlanAsync())
                    .ReturnsAsync((string.Empty, string.Empty));
                this.VersionProvider.SetupGet(service => service.DisplayVersion).Returns("v1.3.1");
                this.VersionProvider.SetupGet(service => service.CurrentVersion).Returns(new SemanticVersion(1, 3, 1));
            }

            private static readonly string[] OffByDefault = [ShortcutActions.ApplyGameMask, ShortcutActions.ClearGameMask];

            public static bool DefaultShortcutEnabled(string action) => !OffByDefault.Contains(action);

            /// <summary>The seven actions as KeyboardShortcutService ships them, in its order.</summary>
            public static Harness WithShortcuts(out IKeyboardShortcutService shortcuts)
            {
                var service = new Mock<IKeyboardShortcutService>();
                service.Setup(mock => mock.GetDefaultShortcuts()).Returns(() => new (string Action, Key Key)[]
                {
                    (ShortcutActions.ApplyGameMask, Key.F9),
                    (ShortcutActions.ClearGameMask, Key.F10),
                    (ShortcutActions.ShowMainWindow, Key.T),
                    (ShortcutActions.ToggleMonitoring, Key.M),
                    (ShortcutActions.PowerPlanHighPerformance, Key.H),
                    (ShortcutActions.OpenTrayMenu, Key.F11),
                    (ShortcutActions.OpenTweaks, Key.W),
                }.ToDictionary(item => item.Action, item => new KeyboardShortcut
                {
                    ActionName = item.Action,
                    Key = item.Key,
                    Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                    IsEnabled = DefaultShortcutEnabled(item.Action),
                }));
                shortcuts = service.Object;
                var harness = new Harness(initialStartMinimized: true);
                harness.PersistedSettings.AutostartWithWindows = false;
                return harness;
            }

            public SettingsViewModel CreateViewModel(
                IKeyboardShortcutService? shortcuts = null, ICpuTopologyProvider? topology = null, ICoreMaskService? masks = null) =>
                new(
                    NullLogger<SettingsViewModel>.Instance,
                    this.SettingsService.Object,
                    this.Notifications.Object,
                    this.Autostart.Object,
                    this.PowerPlans.Object,
                    this.Associations.Object,
                    this.ProcessMonitorManager.Object,
                    this.Theme.Object,
                    this.Tray.Object,
                    this.Updates.Object,
                    this.VersionProvider.Object,
                    this.Localization.Object,
                    this.Logging.Object,
                    this.Audit,
                    cpuTopologyProvider: topology,
                    keyboardShortcutService: shortcuts,
                    coreMaskService: masks,
                    backupService: new ConfigurationBackupService(this.SettingsService.Object, this.Associations.Object, new Mock<IPersistentProcessRuleStore>().Object));
        }
    }
}
