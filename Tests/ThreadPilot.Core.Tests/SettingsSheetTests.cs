namespace ThreadPilot.Core.Tests
{
    using System.Windows.Input;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;
    using Harness = SettingsViewModelThemeTests.Harness;

    public sealed class SettingsSheetTests
    {
        // Every setting the page showed before it became one sheet. A missing one is a lost feature.
        private static readonly string[] ShownSettings =
        [
            "AutostartWithWindows", "StartMinimized", "Language", "UseDarkTheme", "ClearMasksOnClose", "EnableSelfLowImpactMode",
            "PollingIntervalMs", "ShowTrayIcon", "MinimizeToTray", "CloseToTray", "ShortcutCpuMaskId",
            "ApplyPersistentRulesOnProcessStart", "EnableWmiMonitoring", "EnableFallbackPolling", "FallbackPollingIntervalMs",
            "DefaultCpuAssignmentMode", "EnableNotifications", "NotificationLevel", "EnableToastNotifications",
            "QuietNotificationsDuringGameBoost", "EnablePowerPlanChangeNotifications", "EnableProcessMonitoringNotifications",
            "EnableErrorNotifications", "EnableGameBoostNotifications", "EnableNotificationHistory", "MaxNotificationHistoryItems",
            "EnableCommandLineControl", "EnableDebugLogging", "EnablePerformanceCounters", "EnableAutomaticUpdateChecks",
            "IncludePrereleaseUpdates",
        ];

        private static readonly string[] Actions =
        [
            "SaveSettingsCommand", "ResetToDefaultsCommand", "ExportSettingsCommand", "ImportSettingsCommand", "TestNotificationCommand",
            "OpenWindowsNotificationSettingsCommand", "CheckUpdatesCommand", "DownloadAndInstallUpdateCommand", "OpenDiscordCommand",
            "ReportIssueCommand", "StoreCleanup_Click", "ReservedCpuSetsStatus", "SettingsView_Copyright", "SettingsView_License",
        ];

        [Fact]
        public void EverySettingShownBefore_HasItsEntryAndIsOnThePage()
        {
            var viewModel = new Harness().CreateViewModel();
            var view = ReadView();

            foreach (var setting in ShownSettings)
            {
                Assert.True(viewModel.Entries.ContainsKey(setting), $"No entry: {setting}");
                Assert.True(view.Contains($"Entries[{setting}]", StringComparison.Ordinal), $"Not on the page: {setting}");
                Assert.True(view.Contains($"Settings.{setting}", StringComparison.Ordinal), $"Not bound: {setting}");
            }

            Assert.All(Actions, action => Assert.True(view.Contains(action, StringComparison.Ordinal), $"Lost: {action}"));
        }

        [Fact]
        public void EveryEntry_CanBeRestoredAndUndone()
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            var viewModel = harness.CreateViewModel(shortcuts);
            var other = OtherValues();

            foreach (var entry in viewModel.Entries.Values.Where(entry => entry.HasValue))
            {
                var savedText = entry.ValueText;
                entry.Take(other);

                Assert.True(entry.IsPending, $"{entry.Key}: not to be saved");
                Assert.Equal(entry.CountsAsDifferent, entry.IsDifferent);
                Assert.Contains(entry, viewModel.PendingEntries);

                if (entry.CountsAsDifferent)
                {
                    viewModel.Restore(entry);
                    Assert.False(entry.IsDifferent, $"{entry.Key}: not restored");
                    Assert.Equal(entry.DefaultText, entry.ValueText);
                }

                viewModel.Undo(entry);
                Assert.False(entry.IsPending, $"{entry.Key}: not undone");
                Assert.Equal(savedText, entry.ValueText);
                Assert.False(viewModel.HasUnsavedChanges, $"{entry.Key}: something is left to save");
            }
        }

        [Fact]
        public void Counts_LeaveOutLanguageAndTheme()
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            var viewModel = harness.CreateViewModel(shortcuts);

            // 28 settings, seven shortcuts with a switch and a combination, and the mask.
            Assert.Equal(43, viewModel.Entries.Values.Count(entry => entry.CountsAsDifferent));
            Assert.Equal("Different from default: 0 of 43", viewModel.Subtitle);

            viewModel.Settings.Language = "it-IT";
            viewModel.Settings.UseDarkTheme = true;
            viewModel.Settings.EnableDebugLogging = true;

            Assert.Equal(1, viewModel.Entries.Values.Count(entry => entry.IsDifferent));
            Assert.Equal(3, viewModel.PendingEntries.Count);
            Assert.False(viewModel.HasOtherChanges);
        }

        [Fact]
        public void SearchAndOnlyDifferent_DimTheOthers()
        {
            var viewModel = new Harness().CreateViewModel();
            viewModel.Settings.EnableDebugLogging = true;

            viewModel.SearchText = "polling";

            Assert.False(viewModel.Entries["PollingIntervalMs"].IsDimmed);
            Assert.False(viewModel.Entries["FallbackPollingIntervalMs"].IsDimmed);
            Assert.True(viewModel.Entries["EnableDebugLogging"].IsDimmed);
            Assert.False(viewModel.Groups["Processes"].IsDimmed);
            Assert.True(viewModel.Groups["Appearance"].IsDimmed);

            viewModel.SearchText = string.Empty;
            viewModel.OnlyDifferent = true;

            Assert.False(viewModel.Entries["EnableDebugLogging"].IsDimmed);
            Assert.True(viewModel.Entries["PollingIntervalMs"].IsDimmed);
        }

        [Fact]
        public void Description_TakesThePlaceOfTheCount_AndAMessageComesFirst()
        {
            var viewModel = new Harness().CreateViewModel();

            viewModel.Describe(viewModel.Entries["EnableDebugLogging"]);
            Assert.Equal(viewModel.Entries["EnableDebugLogging"].Help, viewModel.Subtitle);

            viewModel.Settings.Language = "it-IT";
            Assert.Equal(viewModel.StatusMessage, viewModel.Subtitle);
        }

        [Fact]
        public void Forget_ClearsOnlyTheDescriptionItBelongsTo()
        {
            var viewModel = new Harness().CreateViewModel();
            var row = viewModel.Entries["EnableNotifications"];

            viewModel.Describe(row);
            viewModel.Forget(viewModel.Entries["EnableErrorNotifications"]);
            Assert.Equal(row.Help, viewModel.Subtitle);

            viewModel.Forget(row);
            Assert.NotEqual(row.Help, viewModel.Subtitle);
        }

        [Fact]
        public void ChangesOutsideTheSheet_AreStillCounted()
        {
            var viewModel = new Harness().CreateViewModel();

            viewModel.Settings.GameBoostEnabled = true;

            Assert.True(viewModel.HasUnsavedChanges);
            Assert.True(viewModel.HasOtherChanges);
            Assert.Equal(1, viewModel.PendingCount);

            viewModel.UndoAll();

            Assert.False(viewModel.HasUnsavedChanges);
            Assert.Equal(0, viewModel.PendingCount);
        }

        [Fact]
        public void Recording_AcceptsACombination_AndRefusesWhatCannotWork()
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            var viewModel = harness.CreateViewModel(shortcuts);
            var row = viewModel.ShortcutRows[0];
            var other = viewModel.ShortcutRows[1];
            var before = row.GestureText;

            viewModel.StartRecording(row);
            Assert.True(row.IsRecording);
            Mock.Get(shortcuts).Verify(service => service.ClearAllShortcutsAsync(), Times.Once);

            viewModel.RecordKey(Key.K, ModifierKeys.None);
            Assert.True(viewModel.SubtitleIsError);
            Assert.True(row.IsRecording);

            viewModel.RecordKey(other.Key, ModifierKeys.Control | ModifierKeys.Shift);
            Assert.True(viewModel.SubtitleIsError);
            Assert.Contains(other.KeysEntry!.Title, viewModel.Subtitle, StringComparison.Ordinal);
            Assert.Equal(before, row.GestureText);

            viewModel.RecordKey(Key.K, ModifierKeys.Control | ModifierKeys.Alt);
            Assert.False(row.IsRecording);
            Assert.False(viewModel.SubtitleIsError);
            Assert.Equal("Ctrl + Alt + K", row.GestureText);
            Assert.True(viewModel.HasUnsavedChanges);
            Mock.Get(shortcuts).Verify(service => service.LoadShortcutsFromSettingsAsync(), Times.Once);
        }

        [Fact]
        public void Recording_EscapeKeepsTheCombination()
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            var viewModel = harness.CreateViewModel(shortcuts);
            var row = viewModel.ShortcutRows[0];

            viewModel.StartRecording(row);
            viewModel.RecordKey(Key.Escape, ModifierKeys.None);

            Assert.False(row.IsRecording);
            Assert.False(viewModel.HasUnsavedChanges);
        }

        [Fact]
        public void MaskShortcut_NeedsAMask_AndChoosingNoneTurnsItOff()
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            var viewModel = harness.CreateViewModel(shortcuts);
            var apply = viewModel.ShortcutRows.Single(row => row.ActionName == ShortcutActions.ApplyGameMask);

            Assert.False(apply.EnabledEntry!.IsAvailable);

            viewModel.ChooseShortcutMask("mask-1");
            Assert.True(apply.EnabledEntry.IsAvailable);
            apply.IsEnabled = true;

            viewModel.ChooseShortcutMask(string.Empty);
            apply = viewModel.ShortcutRows.Single(row => row.ActionName == ShortcutActions.ApplyGameMask);
            Assert.False(apply.IsEnabled);
        }

        private static ApplicationSettingsModel OtherValues() => new()
        {
            AutostartWithWindows = true,
            StartMinimized = false,
            Language = "it-IT",
            UseDarkTheme = true,
            ClearMasksOnClose = false,
            EnableSelfLowImpactMode = false,
            PollingIntervalMs = 3000,
            ShowTrayIcon = false,
            MinimizeToTray = false,
            CloseToTray = false,
            ShortcutCpuMaskId = "mask-1",
            ApplyPersistentRulesOnProcessStart = false,
            EnableWmiMonitoring = false,
            EnableFallbackPolling = false,
            FallbackPollingIntervalMs = 20000,
            DefaultCpuAssignmentMode = CpuAssignmentMode.CpuSets,
            EnableNotifications = false,
            NotificationLevel = NotificationLevelProfile.Silent,
            EnableToastNotifications = false,
            QuietNotificationsDuringGameBoost = false,
            EnablePowerPlanChangeNotifications = false,
            EnableProcessMonitoringNotifications = false,
            EnableErrorNotifications = false,
            EnableGameBoostNotifications = false,
            EnableNotificationHistory = false,
            MaxNotificationHistoryItems = 100,
            EnableCommandLineControl = false,
            EnableDebugLogging = true,
            EnablePerformanceCounters = true,
            EnableAutomaticUpdateChecks = false,
            IncludePrereleaseUpdates = true,
            KeyboardShortcuts = new[]
            {
                ShortcutActions.ApplyGameMask, ShortcutActions.ClearGameMask, ShortcutActions.ShowMainWindow, ShortcutActions.ToggleMonitoring,
                ShortcutActions.PowerPlanHighPerformance, ShortcutActions.OpenTrayMenu, ShortcutActions.OpenTweaks,
            }.Select((action, index) => new KeyboardShortcut
            {
                ActionName = action,
                Key = Key.A + index,
                Modifiers = ModifierKeys.Alt,
                IsEnabled = !Harness.DefaultShortcutEnabled(action),
            }).ToList(),
        };

        private static string ReadView() => File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views", "SettingsView.xaml"));
    }
}
