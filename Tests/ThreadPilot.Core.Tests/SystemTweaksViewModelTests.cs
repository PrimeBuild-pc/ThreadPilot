namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class SystemTweaksViewModelTests
    {
        [Theory]
        [InlineData(0, 1, 1, 1, "Disabled by Windows policy")]
        [InlineData(null, null, null, null, "Unknown (check Windows Captures)")]
        [InlineData(1, 1, 1, 1, "Enabled")]
        [InlineData(null, 0, 1, 1, "Disabled")]
        public void RecordingReflectsPolicyAndExplicitValues(int? policy, int? capture, int? store, int? history, string expected)
            => Assert.Equal(expected, SystemTweaksService.DescribeRecording(policy, capture, store, history));

        [Theory]
        [InlineData("Disabled", "SystemTweaks_StatusDisabled")]
        [InlineData("Enabled", "SystemTweaks_StatusEnabled")]
        [InlineData("Unknown (check Windows Captures)", "SystemTweaks_StatusRecordingUnknown")]
        [InlineData("Unknown Windows policy", "SystemTweaks_StatusRecordingUnknownPolicy")]
        public async Task RecordingStatus_IsShownInTheDisplayLanguage(string status, string key)
        {
            var harness = new Harness();
            harness.Localization.Setup(service => service.GetString(key)).Returns("translated");
            harness.Tweaks.Setup(service => service.GetBackgroundRecordingStatusAsync())
                .ReturnsAsync(new TweakStatus { IsAvailable = true, StatusText = status });
            var viewModel = harness.CreateViewModel();

            await viewModel.LoadAsync();

            Assert.Equal("translated", viewModel.TweakItems.Single(item => item.TweakType == SystemTweak.BackgroundRecording).StatusText);
        }

        [Fact]
        public async Task ATweakThisPcDoesNotSupport_IsToldApartFromAFault()
        {
            var harness = new Harness();
            harness.Tweaks.Setup(service => service.GetEthernetPowerSavingStatusAsync())
                .ReturnsAsync(new TweakStatus { IsUnsupported = true, ErrorMessage = "not offered by the driver" });
            harness.Tweaks.Setup(service => service.GetPrefetchStatusAsync())
                .ReturnsAsync(new TweakStatus { ErrorMessage = "registry value is missing" });
            harness.Tweaks.Setup(service => service.GetSysMainStatusAsync()).ThrowsAsync(new InvalidOperationException("boom"));
            var viewModel = harness.CreateViewModel();
            SystemTweakItem Item(SystemTweak tweak) => viewModel.TweakItems.Single(item => item.TweakType == tweak);

            await viewModel.LoadAsync();

            Assert.True(Item(SystemTweak.EthernetPowerSaving).IsUnsupported);
            Assert.False(Item(SystemTweak.Prefetch).IsUnsupported);
            Assert.False(Item(SystemTweak.SysMain).IsUnsupported);

            harness.Tweaks.Raise(
                service => service.TweakStatusChanged += null,
                new TweakStatusChangedEventArgs(nameof(SystemTweak.EthernetPowerSaving), new TweakStatus { ErrorMessage = "access denied" }));

            Assert.False(Item(SystemTweak.EthernetPowerSaving).IsUnsupported);
        }

        [Fact]
        public void LocalDiagnosticSnapshotIncludesParking()
            => Assert.Contains("parked logical processors", GameDiagnosticReport.Read());

        [Fact]
        public async Task LoadAsync_QueriesEverySupportedTweakExactlyOnce()
        {
            var harness = new Harness();
            var status = new TweakStatus { IsEnabled = true, IsAvailable = true };
            harness.Tweaks.Setup(service => service.GetBackgroundRecordingStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetGameModeStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetCoreParkingStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetCStatesStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetMemoryIntegrityStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetUsbSelectiveSuspendStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetPointerPrecisionStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetAccessibilityShortcutsStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetEthernetPowerSavingStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetInterruptModerationStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetGpuMsiModeStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetSysMainStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetPrefetchStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetPowerThrottlingStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetHighSchedulingCategoryStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetMenuShowDelayStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetWindowedOptimizationsStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.GetHagsStatusAsync()).ReturnsAsync(status);
            harness.Tweaks.Setup(service => service.IsHagsSupported()).Returns(true);
            var viewModel = harness.CreateViewModel();

            await viewModel.LoadAsync();

            Assert.Equal(Enum.GetValues<SystemTweak>().Length, viewModel.TweakItems.Count);
            Assert.All(viewModel.TweakItems.Where(item => !item.IsGuidedAction), item => Assert.True(item.IsEnabled));
            Assert.All(viewModel.TweakItems, item => Assert.True(item.IsAvailable));
            harness.Tweaks.Verify(service => service.GetBackgroundRecordingStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetGameModeStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetCoreParkingStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetCStatesStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetMemoryIntegrityStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetUsbSelectiveSuspendStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetPointerPrecisionStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetAccessibilityShortcutsStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetEthernetPowerSavingStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetInterruptModerationStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetGpuMsiModeStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetSysMainStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetPrefetchStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetPowerThrottlingStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetHighSchedulingCategoryStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetMenuShowDelayStatusAsync(), Times.Once);
            harness.Tweaks.Verify(service => service.GetHagsStatusAsync(), Times.Once);
        }

        [Fact]
        public async Task HagsCardShowsRestartRequiredWhenThePreferenceDiffersFromWhatRuns()
        {
            var harness = new Harness();
            harness.Tweaks.Setup(service => service.IsHagsSupported()).Returns(true);
            harness.Tweaks.Setup(service => service.GetHagsStatusAsync())
                .ReturnsAsync(SystemTweaksService.DescribeHags(preference: 1, running: true));
            var viewModel = harness.CreateViewModel();

            await viewModel.RefreshAllTweaksAsync();

            var item = viewModel.TweakItems.Single(tweak => tweak.TweakType == SystemTweak.Hags);
            Assert.False(item.IsGuidedAction);
            Assert.False(item.IsEnabled);
            Assert.Equal("Restart required", item.StatusText);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void HagsCardAppearsOnlyWhenAnAdapterSupportsIt(bool supported)
        {
            var harness = new Harness();
            harness.Tweaks.Setup(service => service.IsHagsSupported()).Returns(supported);

            var viewModel = harness.CreateViewModel();

            Assert.Equal(supported, viewModel.TweakItems.Any(item => item.TweakType == SystemTweak.Hags));
            Assert.Contains(viewModel.TweakItems, item => item.TweakType == SystemTweak.GameMode);
        }

        [Theory]
        [InlineData(SystemTweak.GameMode, "Game Mode")]
        [InlineData(SystemTweak.CoreParking, "Prevent Core Parking")]
        [InlineData(SystemTweak.CStates, "C-States")]
        [InlineData(SystemTweak.UsbSelectiveSuspend, "USB Selective Suspend")]
        [InlineData(SystemTweak.PointerPrecision, "Enhance pointer precision")]
        [InlineData(SystemTweak.AccessibilityShortcuts, "Accessibility shortcut popups")]
        [InlineData(SystemTweak.EthernetPowerSaving, "Disable Ethernet power saving")]
        [InlineData(SystemTweak.InterruptModeration, "Disable interrupt moderation")]
        [InlineData(SystemTweak.GpuMsiMode, "GPU MSI Mode")]
        [InlineData(SystemTweak.SysMain, "SysMain Service")]
        [InlineData(SystemTweak.Prefetch, "Prefetch")]
        [InlineData(SystemTweak.PowerThrottling, "Power Throttling")]
        [InlineData(SystemTweak.HighSchedulingCategory, "High Scheduling Category")]
        [InlineData(SystemTweak.MenuShowDelay, "Menu Show Delay")]
        [InlineData(SystemTweak.WindowedOptimizations, "Optimizations for windowed games")]
        [InlineData(SystemTweak.Hags, "Hardware-accelerated GPU scheduling")]
        public async Task ToggleTweakCommand_CallsExpectedServiceAndLogsSuccess(SystemTweak tweakType, string name)
        {
            var harness = new Harness();
            harness.SetupTweak(tweakType, setResult: true);
            var viewModel = harness.CreateViewModel();
            var item = viewModel.TweakItems.Single(tweak => tweak.TweakType == tweakType);

            Assert.NotNull(item.ToggleCommand);
            await item.ToggleCommand.ExecuteAsync(item);

            harness.VerifySetCalled(tweakType);
            harness.Logging.Verify(
                service => service.LogUserActionAsync(
                    "SystemTweakApplied",
                    $"{name} enabled",
                    tweakType.ToString()),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Tweaks", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Success, entry.Severity);
            Assert.Equal($"{name} enabled", entry.Message);
            Assert.Equal($"{name} enabled successfully", viewModel.StatusMessage);
        }

        [Fact]
        public async Task ToggleTweakCommand_WhenServiceFails_RestoresDisplayedState()
        {
            var harness = new Harness();
            harness.Tweaks
                .Setup(service => service.SetCoreParkingAsync(true))
                .ReturnsAsync(false);
            var viewModel = harness.CreateViewModel();
            var item = viewModel.TweakItems.Single(tweak => tweak.TweakType == SystemTweak.CoreParking);
            var stateNotifications = 0;
            item.PropertyChanged += (_, args) => stateNotifications += args.PropertyName == nameof(item.IsEnabled) ? 1 : 0;

            Assert.NotNull(item.ToggleCommand);
            await item.ToggleCommand.ExecuteAsync(item);

            Assert.Equal(1, stateNotifications);
            harness.Logging.Verify(
                service => service.LogUserActionAsync(
                    "SystemTweakFailed",
                    "Failed to enable Prevent Core Parking",
                    "CoreParking"),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Tweaks", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Error, entry.Severity);
            Assert.Equal("Failed to enable Prevent Core Parking", entry.Message);
            Assert.True(viewModel.HasError);
            Assert.Equal("Failed to toggle Prevent Core Parking", viewModel.ErrorMessage);
        }

        [Fact]
        public void SuggestedStatesNeverCoverSecurityOrHardwareDependentTweaks()
        {
            var suggested = Enum.GetValues<SystemTweak>()
                .Where(tweak => SystemTweakActions.Suggested(tweak) != null)
                .ToDictionary(tweak => tweak, tweak => SystemTweakActions.Suggested(tweak)!.Value);

            Assert.Equal(
                new Dictionary<SystemTweak, bool>
                {
                    [SystemTweak.GameMode] = true,
                    [SystemTweak.PointerPrecision] = false,
                    [SystemTweak.AccessibilityShortcuts] = false,
                    [SystemTweak.Prefetch] = true,
                    [SystemTweak.WindowedOptimizations] = true,
                },
                suggested);
        }

        [Fact]
        public async Task StateDotTellsWhetherTheStateMatchesTheSuggestion()
        {
            var harness = SuggestionHarness(out _);
            var viewModel = harness.CreateViewModel();
            Assert.All(viewModel.TweakItems, item => Assert.Equal(TweakSuggestion.None, item.Suggestion));

            await viewModel.RefreshAllTweaksAsync();

            TweakSuggestion Dot(SystemTweak tweak) => viewModel.TweakItems.Single(item => item.TweakType == tweak).Suggestion;
            Assert.Equal(TweakSuggestion.Differs, Dot(SystemTweak.GameMode));
            Assert.Equal(TweakSuggestion.Differs, Dot(SystemTweak.PointerPrecision));
            Assert.Equal(TweakSuggestion.Matches, Dot(SystemTweak.Prefetch));
            Assert.Equal(TweakSuggestion.None, Dot(SystemTweak.CStates));
            Assert.Contains("suggested state (Off)", viewModel.TweakItems.Single(item => item.TweakType == SystemTweak.PointerPrecision).SuggestionText);
        }

        [Fact]
        public async Task ApplySuggestedButtonCountsTheSettingsThatDiffer()
        {
            var viewModel = SuggestionHarness(out _).CreateViewModel();
            Assert.Equal("Apply suggested", viewModel.ApplySuggestedText);
            Assert.False(viewModel.ApplySuggestedCommand.CanExecute(null));
            var notified = 0;
            viewModel.ApplySuggestedCommand.CanExecuteChanged += (_, _) => notified++;

            await viewModel.RefreshAllTweaksAsync();

            var differing = viewModel.TweakItems.Where(item => item.Suggestion == TweakSuggestion.Differs).ToList();
            Assert.Equal($"Apply suggested ({differing.Count})", viewModel.ApplySuggestedText);
            Assert.True(viewModel.ApplySuggestedCommand.CanExecute(null));
            Assert.True(notified > 0);

            differing[0].IsEnabled = !differing[0].IsEnabled;
            Assert.Equal($"Apply suggested ({differing.Count - 1})", viewModel.ApplySuggestedText);

            differing.Skip(1).ToList().ForEach(item => item.IsEnabled = !item.IsEnabled);
            Assert.Equal("Apply suggested", viewModel.ApplySuggestedText);
            Assert.False(viewModel.ApplySuggestedCommand.CanExecute(null));
        }

        [Fact]
        public async Task ApplySuggested_WhenCancelled_ListsTheChangesAndWritesNothing()
        {
            var harness = SuggestionHarness(out var writes);
            var viewModel = harness.CreateViewModel();
            var preview = string.Empty;
            viewModel.ConfirmChanges = (message, _) =>
            {
                preview = message;
                return false;
            };

            await viewModel.ApplySuggestedCommand.ExecuteAsync(null);

            Assert.Contains("• Game Mode: Off → On", preview);
            Assert.Contains("• Enhance pointer precision: On → Off", preview);
            Assert.DoesNotContain("Prefetch", preview);
            Assert.DoesNotContain("C-States", preview);
            Assert.Empty(writes);
            Assert.False(viewModel.UndoSuggestedCommand.CanExecute(null));
        }

        [Fact]
        public async Task ApplySuggested_AfterAPartialFailure_UndoesOnlyWhatChanged()
        {
            var harness = SuggestionHarness(out var writes);
            harness.Tweaks.Setup(service => service.SetPointerPrecisionAsync(false)).ReturnsAsync(false);
            var viewModel = harness.CreateViewModel();
            viewModel.ConfirmChanges = (_, _) => true;

            await viewModel.ApplySuggestedCommand.ExecuteAsync(null);

            Assert.Equal(new[] { "GameMode=True" }, writes);
            Assert.Equal("Settings changed: 1. Failed: Enhance pointer precision", viewModel.RefreshStatusText);

            await viewModel.UndoSuggestedCommand.ExecuteAsync(null);

            Assert.Equal(new[] { "GameMode=True", "GameMode=False" }, writes);
            harness.Tweaks.Verify(service => service.SetPointerPrecisionAsync(true), Times.Never);
            Assert.False(viewModel.UndoSuggestedCommand.CanExecute(null));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task UndoSuggested_PutsWindowedOptimizationsBackAsStored(bool wasUnset)
        {
            var harness = new Harness();
            var (enabled, unset) = (false, wasUnset);
            harness.Tweaks.Setup(service => service.GetWindowedOptimizationsStatusAsync())
                .ReturnsAsync(() => new TweakStatus { IsAvailable = true, IsEnabled = enabled, IsUnset = unset });
            harness.Tweaks.Setup(service => service.SetWindowedOptimizationsAsync(It.IsAny<bool>()))
                .ReturnsAsync((bool value) =>
                {
                    (enabled, unset) = (value, false);
                    return true;
                });
            harness.Tweaks.Setup(service => service.ResetWindowedOptimizationsAsync())
                .ReturnsAsync(() =>
                {
                    (enabled, unset) = (false, true);
                    return true;
                });
            var viewModel = harness.CreateViewModel();
            viewModel.ConfirmChanges = (_, _) => true;

            await viewModel.ApplySuggestedCommand.ExecuteAsync(null);
            Assert.True(enabled);
            await viewModel.UndoSuggestedCommand.ExecuteAsync(null);

            Assert.False(enabled);
            Assert.Equal(wasUnset, unset);
            harness.Tweaks.Verify(service => service.ResetWindowedOptimizationsAsync(), wasUnset ? Times.Once() : Times.Never());
            harness.Tweaks.Verify(service => service.SetWindowedOptimizationsAsync(false), wasUnset ? Times.Never() : Times.Once());
        }

        [Fact]
        public void TweaksViewNamesTheStateDotAndOffersApplyAndUndo()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(directory!.FullName, "ThreadPilot_1.sln")))
            {
                directory = directory.Parent;
            }

            var view = File.ReadAllText(Path.Combine(directory.FullName, "Views", "SystemTweaksView.xaml"));

            Assert.Contains("ToolTip=\"{Binding SuggestionText}\"", view);
            Assert.Contains("AutomationProperties.Name=\"{Binding SuggestionText}\"", view);
            Assert.Contains("{Binding ApplySuggestedCommand}", view);
            Assert.Contains("Content=\"{Binding ApplySuggestedText}\"", view);
            Assert.Contains("{Binding UndoSuggestedCommand}", view);
            Assert.True(Enum.IsDefined(typeof(Wpf.Ui.Controls.SymbolRegular), "CheckmarkCircle24"));
            Assert.True(Enum.IsDefined(typeof(Wpf.Ui.Controls.SymbolRegular), "ArrowUndo24"));
        }

        [Fact]
        public async Task ATweakOnForOnePowerSourceOnly_SaysWhich_AlsoAfterALanguageChange()
        {
            var harness = new Harness();
            harness.Tweaks.Setup(service => service.GetCoreParkingStatusAsync())
                .ReturnsAsync(new TweakStatus { IsAvailable = true, IsEnabled = false, PowerSources = (true, false) });
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            var card = viewModel.TweakItems.Single(item => item.TweakType == SystemTweak.CoreParking);

            Assert.False(card.IsEnabled);
            Assert.Equal("Plugged in: Enabled · On battery: Disabled", card.StatusText);

            harness.Localization.Raise(service => service.LanguageChanged += null, harness.Localization.Object, "en-US");
            Assert.Equal("Plugged in: Enabled · On battery: Disabled", card.StatusText);
        }

        [Fact]
        public async Task APowerPlanChange_ReadsAgainOnlyTheTweaksThatLiveInThePlan()
        {
            var harness = new Harness();
            var parkingOff = true;
            harness.Tweaks.Setup(service => service.GetCoreParkingStatusAsync()).ReturnsAsync(() => new TweakStatus { IsAvailable = true, IsEnabled = parkingOff });
            var on = new TweakStatus { IsAvailable = true, IsEnabled = true };
            harness.Tweaks.Setup(service => service.GetCStatesStatusAsync()).ReturnsAsync(on);
            harness.Tweaks.Setup(service => service.GetUsbSelectiveSuspendStatusAsync()).ReturnsAsync(on);
            harness.Tweaks.Setup(service => service.GetPrefetchStatusAsync()).ReturnsAsync(on);
            var plans = new Mock<IPowerPlanService>();
            var viewModel = harness.CreateViewModel(plans.Object);
            await viewModel.LoadAsync();
            var card = viewModel.TweakItems.Single(item => item.TweakType == SystemTweak.CoreParking);
            Assert.True(card.IsEnabled);

            parkingOff = false;
            plans.Raise(service => service.PowerPlanChanged += null, plans.Object, new PowerPlanChangedEventArgs(null, null, "test"));

            Assert.False(card.IsEnabled);
            harness.Tweaks.Verify(service => service.GetCStatesStatusAsync(), Times.Exactly(2));
            harness.Tweaks.Verify(service => service.GetUsbSelectiveSuspendStatusAsync(), Times.Exactly(2));
            harness.Tweaks.Verify(service => service.GetPrefetchStatusAsync(), Times.Once);

            viewModel.Dispose();
            plans.Raise(service => service.PowerPlanChanged += null, plans.Object, new PowerPlanChangedEventArgs(null, null, "test"));
            harness.Tweaks.Verify(service => service.GetCStatesStatusAsync(), Times.Exactly(2));
        }

        /// <summary>Game Mode off and pointer precision on (both against the suggestion), Prefetch already on.</summary>
        private static Harness SuggestionHarness(out List<string> writes)
        {
            var harness = new Harness();
            var log = writes = new List<string>();
            var gameMode = false;
            harness.Tweaks.Setup(service => service.GetGameModeStatusAsync())
                .ReturnsAsync(() => new TweakStatus { IsAvailable = true, IsEnabled = gameMode });
            harness.Tweaks.Setup(service => service.SetGameModeAsync(It.IsAny<bool>()))
                .ReturnsAsync((bool enabled) =>
                {
                    gameMode = enabled;
                    log.Add($"GameMode={enabled}");
                    return true;
                });
            var on = new TweakStatus { IsAvailable = true, IsEnabled = true };
            harness.Tweaks.Setup(service => service.GetPointerPrecisionStatusAsync()).ReturnsAsync(on);
            harness.Tweaks.Setup(service => service.GetPrefetchStatusAsync()).ReturnsAsync(on);
            harness.Tweaks.Setup(service => service.GetCStatesStatusAsync()).ReturnsAsync(on);
            return harness;
        }

        private sealed class Harness
        {
            public Mock<ISystemTweaksService> Tweaks { get; } = new(MockBehavior.Loose);

            public Mock<INotificationService> Notifications { get; } = new(MockBehavior.Loose);

            public Mock<IEnhancedLoggingService> Logging { get; } = new(MockBehavior.Loose);

            public Mock<ILocalizationService> Localization { get; } = new(MockBehavior.Loose);

            public ActivityAuditService Audit { get; } = new(NullLogger<ActivityAuditService>.Instance);

            public void SetupTweak(SystemTweak tweakType, bool setResult)
            {
                switch (tweakType)
                {
                    case SystemTweak.GameMode:
                        this.Tweaks.Setup(service => service.SetGameModeAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetGameModeStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.CoreParking:
                        this.Tweaks.Setup(service => service.SetCoreParkingAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetCoreParkingStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.CStates:
                        this.Tweaks.Setup(service => service.SetCStatesAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetCStatesStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.UsbSelectiveSuspend:
                        this.Tweaks.Setup(service => service.SetUsbSelectiveSuspendAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetUsbSelectiveSuspendStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.AccessibilityShortcuts:
                        this.Tweaks.Setup(service => service.SetAccessibilityShortcutsAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetAccessibilityShortcutsStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.PointerPrecision:
                        this.Tweaks.Setup(service => service.SetPointerPrecisionAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetPointerPrecisionStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.EthernetPowerSaving:
                        this.Tweaks.Setup(service => service.SetEthernetPowerSavingAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetEthernetPowerSavingStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.InterruptModeration:
                        this.Tweaks.Setup(service => service.SetInterruptModerationAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetInterruptModerationStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.GpuMsiMode:
                        this.Tweaks.Setup(service => service.SetGpuMsiModeAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetGpuMsiModeStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.SysMain:
                        this.Tweaks.Setup(service => service.SetSysMainAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetSysMainStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.Prefetch:
                        this.Tweaks.Setup(service => service.SetPrefetchAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetPrefetchStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.PowerThrottling:
                        this.Tweaks.Setup(service => service.SetPowerThrottlingAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetPowerThrottlingStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.HighSchedulingCategory:
                        this.Tweaks.Setup(service => service.SetHighSchedulingCategoryAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetHighSchedulingCategoryStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.MenuShowDelay:
                        this.Tweaks.Setup(service => service.SetMenuShowDelayAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetMenuShowDelayStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.WindowedOptimizations:
                        this.Tweaks.Setup(service => service.SetWindowedOptimizationsAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetWindowedOptimizationsStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    case SystemTweak.Hags:
                        this.Tweaks.Setup(service => service.IsHagsSupported()).Returns(true);
                        this.Tweaks.Setup(service => service.SetHagsAsync(true)).ReturnsAsync(setResult);
                        this.Tweaks.Setup(service => service.GetHagsStatusAsync()).ReturnsAsync(CreateEnabledStatus());
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(tweakType), tweakType, null);
                }
            }

            public void VerifySetCalled(SystemTweak tweakType)
            {
                switch (tweakType)
                {
                    case SystemTweak.GameMode:
                        this.Tweaks.Verify(service => service.SetGameModeAsync(true), Times.Once);
                        break;
                    case SystemTweak.CoreParking:
                        this.Tweaks.Verify(service => service.SetCoreParkingAsync(true), Times.Once);
                        break;
                    case SystemTweak.CStates:
                        this.Tweaks.Verify(service => service.SetCStatesAsync(true), Times.Once);
                        break;
                    case SystemTweak.UsbSelectiveSuspend:
                        this.Tweaks.Verify(service => service.SetUsbSelectiveSuspendAsync(true), Times.Once);
                        break;
                    case SystemTweak.AccessibilityShortcuts:
                        this.Tweaks.Verify(service => service.SetAccessibilityShortcutsAsync(true), Times.Once);
                        break;
                    case SystemTweak.PointerPrecision:
                        this.Tweaks.Verify(service => service.SetPointerPrecisionAsync(true), Times.Once);
                        break;
                    case SystemTweak.EthernetPowerSaving:
                        this.Tweaks.Verify(service => service.SetEthernetPowerSavingAsync(true), Times.Once);
                        break;
                    case SystemTweak.InterruptModeration:
                        this.Tweaks.Verify(service => service.SetInterruptModerationAsync(true), Times.Once);
                        break;
                    case SystemTweak.GpuMsiMode:
                        this.Tweaks.Verify(service => service.SetGpuMsiModeAsync(true), Times.Once);
                        break;
                    case SystemTweak.SysMain:
                        this.Tweaks.Verify(service => service.SetSysMainAsync(true), Times.Once);
                        break;
                    case SystemTweak.Prefetch:
                        this.Tweaks.Verify(service => service.SetPrefetchAsync(true), Times.Once);
                        break;
                    case SystemTweak.PowerThrottling:
                        this.Tweaks.Verify(service => service.SetPowerThrottlingAsync(true), Times.Once);
                        break;
                    case SystemTweak.HighSchedulingCategory:
                        this.Tweaks.Verify(service => service.SetHighSchedulingCategoryAsync(true), Times.Once);
                        break;
                    case SystemTweak.MenuShowDelay:
                        this.Tweaks.Verify(service => service.SetMenuShowDelayAsync(true), Times.Once);
                        break;
                    case SystemTweak.WindowedOptimizations:
                        this.Tweaks.Verify(service => service.SetWindowedOptimizationsAsync(true), Times.Once);
                        break;
                    case SystemTweak.Hags:
                        this.Tweaks.Verify(service => service.SetHagsAsync(true), Times.Once);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(tweakType), tweakType, null);
                }
            }

            public SystemTweaksViewModel CreateViewModel(IPowerPlanService? plans = null) =>
                new(
                    this.Tweaks.Object,
                    this.Notifications.Object,
                    this.Localization.Object,
                    NullLogger<SystemTweaksViewModel>.Instance,
                    this.Logging.Object,
                    this.Audit,
                    powerPlanService: plans);

            private static TweakStatus CreateEnabledStatus() =>
                new() { IsEnabled = true, IsAvailable = true };
        }
    }
}
