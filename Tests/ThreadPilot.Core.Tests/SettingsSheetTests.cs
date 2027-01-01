namespace ThreadPilot.Core.Tests
{
    using System.Windows.Input;
    using CommunityToolkit.Mvvm.Input;
    using Moq;
    using ThreadPilot.Helpers;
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
            "PollingIntervalMs", "IoRefreshIntervalMs", "ShowTrayIcon", "MinimizeToTray", "CloseToTray", "ShortcutCpuMaskId",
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

            // 29 settings, seven shortcuts with a switch and a combination, and the mask.
            Assert.Equal(44, viewModel.Entries.Values.Count(entry => entry.CountsAsDifferent));
            Assert.Equal("Different from default: 0 of 44", viewModel.Subtitle);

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

            // The keys are still down: registered now, the combination would fire on its own repeat.
            Mock.Get(shortcuts).Verify(service => service.LoadShortcutsFromSettingsAsync(), Times.Never);

            viewModel.ResumeShortcuts();
            viewModel.ResumeShortcuts();
            Mock.Get(shortcuts).Verify(service => service.LoadShortcutsFromSettingsAsync(), Times.Once);
        }

        // The focus can leave before the keys are released: the shortcuts must not stay off.
        [Fact]
        public void Recording_LeftBeforeTheRelease_StillTurnsTheShortcutsBackOn()
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            var viewModel = harness.CreateViewModel(shortcuts);

            viewModel.StartRecording(viewModel.ShortcutRows[0]);
            viewModel.RecordKey(Key.K, ModifierKeys.Control | ModifierKeys.Alt);
            viewModel.StopRecording();

            Mock.Get(shortcuts).Verify(service => service.LoadShortcutsFromSettingsAsync(), Times.Once);
        }

        [Fact]
        public void Recording_IsToldByThePage_WhenTheKeysAreReleased() =>
            Assert.Contains("PreviewKeyUp=\"KeysButton_PreviewKeyUp\"", ReadView(), StringComparison.Ordinal);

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

        [Fact]
        public async Task MaskChoices_CarryTheProcessorMap_ForTheirStrip()
        {
            var topology = new Mock<ICpuTopologyProvider>();
            topology.Setup(provider => provider.GetTopologySnapshotAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(TopologyFixtures.Amd([4], null));
            var mask = new CoreMask { Id = "half", Name = "Half", BoolMask = [true, true, false, false] };
            var masks = new Mock<ICoreMaskService>();
            masks.SetupGet(service => service.AvailableMasks).Returns([mask]);
            var viewModel = new Harness().CreateViewModel(topology: topology.Object, masks: masks.Object);

            await viewModel.InitializeAsync();

            var (none, half) = (viewModel.ShortcutMaskChoices[0], viewModel.ShortcutMaskChoices[1]);
            Assert.False(none.HasStrip);
            Assert.True(half.HasStrip);
            Assert.Equal(8, half.Map!.LogicalCount);
            Assert.Equal([0, 1], half.Cores);
        }

        [Fact]
        public void Language_ShowsItsOwnName_AndIsStillFoundByTheOther()
        {
            var harness = new Harness();
            harness.Localization.Setup(service => service.GetString("SettingsView_LanguageItIt")).Returns("Italiano (Italian)");
            harness.Localization.Setup(service => service.GetString("SettingsView_LanguagePtBr"))
                .Returns("Português (Brasil) (Brazilian Portuguese)");
            var viewModel = harness.CreateViewModel();
            var language = viewModel.Entries["Language"];

            viewModel.Settings.Language = "it-IT";
            Assert.Equal("Italiano", language.ValueText);

            viewModel.SearchText = "Italian)";
            Assert.False(language.IsDimmed);

            viewModel.Settings.Language = "pt-BR";
            Assert.Equal("Português (Brasil)", language.ValueText);
        }

        [Fact]
        public async Task SavingTheSheet_WritesEveryKindOfChange()
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            ApplicationSettingsModel? saved = null;
            harness.SettingsService
                .Setup(service => service.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                .Callback<Action<ApplicationSettingsModel>>(edit =>
                {
                    saved = harness.PersistedSettings.Clone();
                    edit(saved);
                })
                .Returns(Task.CompletedTask);
            Mock.Get(shortcuts)
                .Setup(service => service.ApplyAndSaveAsync(It.IsAny<IReadOnlyList<KeyboardShortcut>>(), It.IsAny<Func<Task>>()))
                .Returns<IReadOnlyList<KeyboardShortcut>, Func<Task>>(async (chosen, persist) =>
                {
                    await persist();
                    return null;
                });
            var viewModel = harness.CreateViewModel(shortcuts);

            viewModel.Settings.PollingIntervalMs = 3000;
            viewModel.ChooseShortcutMask("mask-1");
            viewModel.StartRecording(viewModel.ShortcutRows[0]);
            viewModel.RecordKey(Key.K, ModifierKeys.Control | ModifierKeys.Alt);
            await ((IAsyncRelayCommand)viewModel.SaveSettingsCommand).ExecuteAsync(null);

            Assert.Equal(3000, saved!.PollingIntervalMs);
            Assert.Equal("mask-1", saved.ShortcutCpuMaskId);
            var action = viewModel.ShortcutRows[0].ActionName;
            Assert.Equal(Key.K, saved.KeyboardShortcuts.Single(shortcut => shortcut.ActionName == action).Key);
            Assert.False(viewModel.HasUnsavedChanges);
            Assert.Equal(0, viewModel.PendingCount);
        }

        [Theory]
        [InlineData(System.Windows.MessageBoxResult.No, true, 0)]
        [InlineData(System.Windows.MessageBoxResult.Cancel, false, 1)]
        public async Task LeavingThePage_WithAChangeOnTheSheet_Asks(System.Windows.MessageBoxResult answer, bool leaves, int pending)
        {
            var viewModel = new Harness().CreateViewModel();
            viewModel.Settings.EnableDebugLogging = true;
            var asked = 0;

            var canNavigate = await NavigationBehavior.EnsureCanNavigateAsync("Process", viewModel, () =>
            {
                asked++;
                return Task.FromResult(answer);
            });

            Assert.Equal(1, asked);
            Assert.Equal(leaves, canNavigate);
            Assert.Equal(pending, viewModel.PendingCount);
        }

        // The window closes through the same three answers as the page; only its wiring is its own.
        [Fact]
        public void SettingsWindow_HostsTheSheet_AndAsksBeforeClosingOverAChange()
        {
            var root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views");
            var window = File.ReadAllText(Path.Combine(root, "SettingsWindow.xaml"));
            var code = File.ReadAllText(Path.Combine(root, "SettingsWindow.xaml.cs"));
            var viewModel = new Harness().CreateViewModel();

            Assert.Contains("<local:SettingsView x:Name=\"SettingsViewControl\"", window, StringComparison.Ordinal);
            Assert.Contains("this.viewModel.CanClose()", code, StringComparison.Ordinal);
            Assert.Contains("SaveIfDirtyAsync()", code, StringComparison.Ordinal);
            Assert.Contains("DiscardPendingChangesAsync()", code, StringComparison.Ordinal);
            Assert.True(viewModel.CanClose());
            viewModel.Settings.EnableDebugLogging = true;
            Assert.False(viewModel.CanClose());
        }

        // A popup placed by hand and given no callback opens in the corner of the screen.
        [Fact]
        public void PendingPanel_IsGivenItsPlacement()
        {
            var code = File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views", "SettingsView.xaml.cs"));

            Assert.Contains("this.PendingPopup.CustomPopupPlacementCallback = this.PlacePending;", code, StringComparison.Ordinal);
        }

        [Fact]
        public void ScreenReader_HearsRecordingAndFoundCount_NotTheRowUnderThePointer()
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            var viewModel = harness.CreateViewModel(shortcuts);
            var heard = new List<string>();
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SettingsViewModel.Announcement))
                {
                    heard.Add(viewModel.Announcement);
                }
            };

            viewModel.StartRecording(viewModel.ShortcutRows[0]);
            Assert.Equal(viewModel.Subtitle, heard[^1]);
            viewModel.RecordKey(Key.K, ModifierKeys.None);
            Assert.True(viewModel.SubtitleIsError);
            Assert.Equal(viewModel.Subtitle, heard[^1]);
            viewModel.StopRecording();

            viewModel.Describe(viewModel.Entries["Language"]);
            Assert.Equal(string.Empty, viewModel.Announcement);

            viewModel.SearchText = "Lang";
            Assert.StartsWith("Found: ", heard[^1], StringComparison.Ordinal);
            var found = heard[^1];
            viewModel.Describe(viewModel.Entries["Language"]);
            Assert.Equal(found, viewModel.Announcement);
        }

        [Fact]
        public void ScreenReader_IsGivenTheAnnouncement_ByThePage() =>
            Assert.Contains("helpers:LiveRegion.Announce=\"{Binding Announcement}\"", ReadView(), StringComparison.Ordinal);

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void MaskShortcut_IsTurnedOff_WhenTheMaskIsRestoredOrUndoneToNone(bool restore)
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            var viewModel = harness.CreateViewModel(shortcuts);
            var apply = viewModel.ShortcutRows.Single(row => row.ActionName == ShortcutActions.ApplyGameMask);
            viewModel.ChooseShortcutMask("mask-1");
            apply.IsEnabled = true;

            var mask = viewModel.Entries["ShortcutCpuMaskId"];
            if (restore)
            {
                viewModel.Restore(mask);
            }
            else
            {
                viewModel.Undo(mask);
            }

            Assert.Equal(string.Empty, viewModel.Settings.ShortcutCpuMaskId);
            Assert.False(viewModel.ShortcutRows.Single(row => row.ActionName == ShortcutActions.ApplyGameMask).IsEnabled);
        }

        [Fact]
        public void PuttingACombinationBack_IsRefused_WhenAnotherActionHoldsIt_ButUndoAllStillWorks()
        {
            var harness = Harness.WithShortcuts(out var shortcuts);
            var viewModel = harness.CreateViewModel(shortcuts);
            var first = viewModel.ShortcutRows[0];
            var second = viewModel.ShortcutRows[1];
            var (firstSaved, secondSaved) = (first.GestureText, second.GestureText);
            var freed = (first.Key, Modifiers: first.ToShortcut().Modifiers);

            viewModel.StartRecording(first);
            viewModel.RecordKey(Key.K, ModifierKeys.Control | ModifierKeys.Alt);
            viewModel.StartRecording(second);
            viewModel.RecordKey(freed.Key, freed.Modifiers);

            foreach (var putBack in new Action<SettingEntry>[] { viewModel.Restore, viewModel.Undo })
            {
                putBack(first.KeysEntry!);

                Assert.Equal("Ctrl + Alt + K", first.GestureText);
                Assert.True(viewModel.SubtitleIsError);
                Assert.Contains(second.KeysEntry!.Title, viewModel.Subtitle, StringComparison.Ordinal);
                Assert.Equal(viewModel.Subtitle, viewModel.Announcement);
            }

            viewModel.UndoAll();

            Assert.Equal(firstSaved, viewModel.ShortcutRows[0].GestureText);
            Assert.Equal(secondSaved, viewModel.ShortcutRows[1].GestureText);
            Assert.False(viewModel.HasUnsavedChanges);
        }

        // In Arabic "1.12.0" is taken for a decimal number and written with other digits and separators.
        [Fact]
        public void VersionNumbers_KeepTheirDigits_InEveryLanguage()
        {
            var view = ReadView();

            Assert.Contains("<TextBlock x:Name=\"PART_Name\" NumberSubstitution.Substitution=\"European\"", view, StringComparison.Ordinal);
            Assert.Contains("NumberSubstitution.Substitution=\"European\" Text=\"{Binding Subtitle}\"", view, StringComparison.Ordinal);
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
            IoRefreshIntervalMs = 3000,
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
