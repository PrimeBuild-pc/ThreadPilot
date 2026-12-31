namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class ProcessPowerPlanAssociationViewModelTests
    {
        [Fact]
        public void Constructor_IgnoresConfigurationReloadUntilViewIsInitialized()
        {
            var associations = new Mock<IProcessPowerPlanAssociationService>(MockBehavior.Loose);
            var powerPlans = new Mock<IPowerPlanService>(MockBehavior.Strict);
            var processes = new Mock<IProcessService>(MockBehavior.Strict);
            var monitor = new Mock<IProcessMonitorManagerService>(MockBehavior.Loose);
            var masks = new Mock<ICoreMaskService>(MockBehavior.Strict);
            _ = new ProcessPowerPlanAssociationViewModel(
                NullLogger<ProcessPowerPlanAssociationViewModel>.Instance,
                associations.Object,
                powerPlans.Object,
                processes.Object,
                monitor.Object,
                masks.Object);

            associations.Raise(
                service => service.ConfigurationChanged += null,
                new ConfigurationChangedEventArgs("Loaded"));

            powerPlans.Verify(service => service.GetPowerPlansAsync(), Times.Never);
            processes.Verify(service => service.GetProcessesAsync(), Times.Never);
            masks.Verify(service => service.InitializeAsync(), Times.Never);
        }

        [Fact]
        public void CpuAssignmentModeOptions_AreAnnouncedByLabelAndExplainThemselves()
        {
            var viewModel = CreateViewModel(new FakeRuleStore([]), new Mock<IProcessRuleCreationService>().Object);

            Assert.All(viewModel.SavedRuleCpuAssignmentModeOptions, option =>
            {
                Assert.Equal(option.Label, option.ToString());
                Assert.False(string.IsNullOrWhiteSpace(option.Help));
            });
        }

        [Fact]
        public async Task AddAllGamesRule_AddsOneRuleAndOpensIt()
        {
            var store = new FakeRuleStore([]);
            var viewModel = CreateViewModel(store, new Mock<IProcessRuleCreationService>().Object);

            await viewModel.AddAllGamesRuleCommand.ExecuteAsync(null);
            await viewModel.AddAllGamesRuleCommand.ExecuteAsync(null);

            var rule = Assert.Single(store.Rules);
            Assert.True(rule.AppliesToAllGames && rule.IsEnabled);
            Assert.Equal(rule.Id, viewModel.SelectedSavedProcessRule?.Id);
        }

        [Fact]
        public async Task RefreshSavedProcessRulesAsync_ListsWhatEachRuleActuallyApplies()
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule
                {
                    Id = "rule-1",
                    ProcessName = "cs2",
                    IsEnabled = true,
                    ApplyAffinityOnStart = true,
                    CpuAssignmentMode = CpuAssignmentMode.AffinityMask,
                    ApplyMemoryPriorityOnStart = true,
                    MemoryPriority = ProcessMemoryPriority.Low,
                },
            ]);
            var viewModel = CreateViewModel(store, new Mock<IProcessRuleCreationService>().Object);

            await viewModel.RefreshSavedProcessRulesAsync();

            var row = Assert.Single(viewModel.SavedProcessRules);
            Assert.Equal("cs2", row.ProcessName);
            Assert.Contains("CPU cores", row.Applies);
            Assert.Contains("Memory Low", row.Applies);
            Assert.Equal("AffinityMask", row.Mode);
            Assert.True(viewModel.HasSavedProcessRules);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task RefreshSavedProcessRulesAsync_KeepsTheOpenRuleAndItsUnsavedChanges(bool saveSucceeds)
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule { Id = "rule-1", ProcessName = "cs2", IsEnabled = true },
            ]);
            var ruleService = new Mock<IProcessRuleCreationService>();
            ruleService
                .Setup(service => service.UpdateRuleAsync(It.IsAny<PersistentProcessRule>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((PersistentProcessRule rule, CancellationToken _) =>
                {
                    store.Rules = saveSucceeds ? [rule] : store.Rules;
                    return new ProcessRuleCreationResult { Success = saveSucceeds, UserMessage = "result" };
                });
            var viewModel = CreateViewModel(store, ruleService.Object);
            await viewModel.RefreshSavedProcessRulesAsync();
            viewModel.SelectedSavedProcessRule = viewModel.SavedProcessRules[0];
            viewModel.SavedRulePriority = "High";

            // Leaving the page and coming back reloads the list.
            await viewModel.RefreshSavedProcessRulesAsync();

            Assert.Equal(viewModel.SavedProcessRules[0], viewModel.SelectedSavedProcessRule);
            Assert.Equal("High", viewModel.SavedRulePriority);
            Assert.True(viewModel.HasPendingRuleChanges);

            await viewModel.SaveSavedProcessRuleCommand.ExecuteAsync(null);

            Assert.Equal(viewModel.SavedProcessRules[0], viewModel.SelectedSavedProcessRule);
            Assert.Equal("High", viewModel.SavedRulePriority);
            Assert.Equal(!saveSucceeds, viewModel.HasPendingRuleChanges);
        }

        [Fact]
        public async Task AffinityVerificationEditor_PreservesEditsAcrossModeChangesAndReloads()
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule { ProcessName = "cs2", IsEnabled = true, CpuAssignmentMode = CpuAssignmentMode.AffinityMask },
            ]);
            var viewModel = CreateViewModel(store, new ProcessRuleCreationService(
                store, null, new CpuSelectionMigrationService(), NullLogger<ProcessRuleCreationService>.Instance));
            await viewModel.RefreshSavedProcessRulesAsync();
            viewModel.SelectedSavedProcessRule = Assert.Single(viewModel.SavedProcessRules);
            Assert.False(viewModel.CanConfigureAffinityVerification);
            viewModel.SavedRuleCoreMask = CoreMask.CreateAllCoresMask(65);
            Assert.False(viewModel.CanConfigureAffinityVerification);
            viewModel.SavedRuleCoreMask = CoreMask.FromProcessorAffinity(0xFFFC, 16);
            Assert.True(viewModel.CanConfigureAffinityVerification);
            Assert.True(viewModel.SavedRuleVerifyAffinityAfterStart);
            Assert.Equal("90", viewModel.SavedRuleAffinityDelayText);

            viewModel.SavedRuleAffinityDelayText = "125";
            viewModel.SavedRuleCpuAssignmentMode = nameof(CpuAssignmentMode.CpuSets);
            Assert.False(viewModel.CanConfigureAffinityVerification);
            viewModel.SavedRuleCpuAssignmentMode = nameof(CpuAssignmentMode.AffinityMask);
            await viewModel.SaveSavedProcessRuleCommand.ExecuteAsync(null);
            Assert.Equal(125, Assert.Single(store.Rules).AffinityVerificationDelaySeconds);
            Assert.False(viewModel.HasPendingRuleChanges);

            viewModel.SavedRuleVerifyAffinityAfterStart = false;
            Assert.True(viewModel.HasPendingRuleChanges);
            store.Rules = [store.Rules[0] with { AffinityVerificationDelaySeconds = 30 }];
            await viewModel.ReloadSavedRulesAfterExternalChangeAsync();
            Assert.False(viewModel.SavedRuleVerifyAffinityAfterStart);
            Assert.Equal("125", viewModel.SavedRuleAffinityDelayText);
            await viewModel.SaveSavedProcessRuleCommand.ExecuteAsync(null);
            Assert.False(Assert.Single(store.Rules).VerifyAffinityAfterStart);
            Assert.Equal(125, store.Rules[0].AffinityVerificationDelaySeconds);
        }

        [Theory]
        [InlineData("")]
        [InlineData("abc")]
        [InlineData("1.5")]
        [InlineData("0")]
        [InlineData("3601")]
        public async Task AffinityVerificationEditor_RejectsInvalidDelays(string input)
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule { ApplyAffinityOnStart = true, LegacyAffinityMask = 3, CpuAssignmentMode = CpuAssignmentMode.AffinityMask },
            ]);
            var service = new Mock<IProcessRuleCreationService>();
            var viewModel = CreateViewModel(store, service.Object);
            await viewModel.RefreshSavedProcessRulesAsync();
            viewModel.SelectedSavedProcessRule = Assert.Single(viewModel.SavedProcessRules);
            viewModel.SavedRuleAffinityDelayText = input;
            Assert.True(viewModel.HasPendingRuleChanges);
            await viewModel.SaveSavedProcessRuleCommand.ExecuteAsync(null);
            Assert.True(viewModel.HasError);
            service.Verify(s => s.UpdateRuleAsync(It.IsAny<PersistentProcessRule>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task DeleteSavedProcessRuleCommand_RemovesTheRuleAndReloadsTheList()
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule { Id = "rule-1", ProcessName = "cs2", IsEnabled = true },
            ]);
            var ruleService = new Mock<IProcessRuleCreationService>();
            ruleService
                .Setup(service => service.DeleteRuleByIdAsync("rule-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    store.Rules = [];
                    return new ProcessRuleCreationResult { Success = true, UserMessage = "Deleted saved rule for cs2." };
                });
            var viewModel = CreateViewModel(store, ruleService.Object);
            await viewModel.RefreshSavedProcessRulesAsync();

            await viewModel.DeleteSavedProcessRuleCommand.ExecuteAsync(viewModel.SavedProcessRules[0]);

            ruleService.Verify(service => service.DeleteRuleByIdAsync("rule-1", It.IsAny<CancellationToken>()), Times.Once);
            Assert.Empty(viewModel.SavedProcessRules);
            Assert.False(viewModel.HasSavedProcessRules);
        }

        [Fact]
        public async Task RuleResults_UpdateOnlyTheStatus_AndSurviveARefresh()
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule { Id = "rule-1", ProcessName = "cs2", IsEnabled = true },
            ]);
            PersistentRuleLastResult? last = null;
            var autoApply = new Mock<IPersistentRuleAutoApplyService>();
            autoApply.Setup(x => x.GetLastResult(It.IsAny<PersistentProcessRule>())).Returns(() => last);
            var viewModel = CreateViewModel(store, new Mock<IProcessRuleCreationService>().Object, autoApply.Object);
            await viewModel.RefreshSavedProcessRulesAsync();
            var row = viewModel.SavedProcessRules[0];
            viewModel.SelectedSavedProcessRule = row;
            viewModel.SavedRulePriority = "High";
            Assert.Equal("Not applied yet", row.Status.Text);
            Assert.Null(row.Status.Details);

            last = new PersistentRuleLastResult(
                new PersistentRuleAutoApplyResult { RuleId = "rule-1", ProcessName = "cs2.exe", IsAccessDenied = true, UserMessage = "Windows denied this change." },
                new DateTime(2026, 1, 2, 3, 4, 0),
                string.Empty);
            autoApply.Raise(x => x.LastResultChanged += null, EventArgs.Empty);

            Assert.Same(row, viewModel.SavedProcessRules[0]);
            Assert.Same(row, viewModel.SelectedSavedProcessRule);
            Assert.Equal("High", viewModel.SavedRulePriority);
            Assert.True(viewModel.HasPendingRuleChanges);
            Assert.Equal("Failed: access denied", row.Status.Text);
            Assert.Contains("Windows denied this change.", row.Status.FullText);
            Assert.Contains("cs2.exe", row.Status.FullText);
            Assert.Equal("Rules: 1 · Applied: 0 · Failed: 1", viewModel.PageSummary);

            await viewModel.RefreshSavedProcessRulesAsync();

            Assert.Equal("Failed: access denied", viewModel.SavedProcessRules[0].Status.Text);
            Assert.Equal(viewModel.SavedProcessRules[0], viewModel.SelectedSavedProcessRule);
        }

        [Theory]
        [InlineData(false, false, "Failed: Protected processes are never changed. csrss, 23.12.2026 11:15")]
        [InlineData(true, false, "Failed: access denied. Protected processes are never changed. csrss, 23.12.2026 11:15")]
        [InlineData(false, true, "Applied. csrss, 23.12.2026 11:15")]
        public async Task RuleResults_AreReadOnce_AndDatedInTheAppLanguage(bool accessDenied, bool success, string expected)
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule { Id = "rule-1", ProcessName = "csrss", IsEnabled = true },
            ]);
            var autoApply = new Mock<IPersistentRuleAutoApplyService>();
            autoApply.Setup(x => x.GetLastResult(It.IsAny<PersistentProcessRule>())).Returns(new PersistentRuleLastResult(
                new PersistentRuleAutoApplyResult { RuleId = "rule-1", ProcessName = "csrss", Success = success, IsAccessDenied = accessDenied, UserMessage = "Protected processes are never changed." },
                new DateTime(2026, 12, 23, 11, 15, 0),
                string.Empty));
            var localization = new Mock<ILocalizationService>();
            localization.Setup(x => x.CurrentLanguage).Returns("de-DE");
            var viewModel = CreateViewModel(store, new Mock<IProcessRuleCreationService>().Object, autoApply.Object, localization.Object);

            await viewModel.RefreshSavedProcessRulesAsync();

            Assert.Equal(expected, viewModel.SavedProcessRules[0].Status.FullText);
            Assert.Equal(success ? "Rules: 1 · Applied: 1 · Failed: 0" : "Rules: 1 · Applied: 0 · Failed: 1", viewModel.PageSummary);
        }

        [Fact]
        public async Task RefusedSave_KeepsTheEdits_AndShowsAnError()
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule { Id = "rule-1", ProcessName = "game.exe", IsEnabled = true },
            ]);
            var ruleService = new Mock<IProcessRuleCreationService>();
            ruleService.Setup(x => x.UpdateRuleAsync(It.IsAny<PersistentProcessRule>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ProcessRuleCreationResult.Failed("WindowsPriorityRefused", "Refused."));
            ruleService.Setup(x => x.GetRulesNeedingTopologyReviewAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
            var viewModel = CreateViewModel(store, ruleService.Object);
            await viewModel.RefreshSavedProcessRulesAsync();
            viewModel.SelectedSavedProcessRule = viewModel.SavedProcessRules[0];
            viewModel.SavedRuleWindowsPriority = true;

            await viewModel.SaveSavedProcessRuleCommand.ExecuteAsync(null);

            Assert.True(viewModel.SavedRuleWindowsPriority);
            Assert.True(viewModel.HasError);
            Assert.Equal("Refused.", viewModel.StatusMessage);
        }

        private static ProcessPowerPlanAssociationViewModel CreateViewModel(
            IPersistentProcessRuleStore store,
            IProcessRuleCreationService ruleService,
            IPersistentRuleAutoApplyService? autoApplyService = null,
            ILocalizationService? localizationService = null) =>
            new(
                NullLogger<ProcessPowerPlanAssociationViewModel>.Instance,
                new Mock<IProcessPowerPlanAssociationService>(MockBehavior.Loose).Object,
                new Mock<IPowerPlanService>(MockBehavior.Loose).Object,
                new Mock<IProcessService>(MockBehavior.Loose).Object,
                new Mock<IProcessMonitorManagerService>(MockBehavior.Loose).Object,
                new Mock<ICoreMaskService>(MockBehavior.Loose).Object,
                persistentRuleStore: store,
                ruleCreationService: ruleService,
                ruleAutoApplyService: autoApplyService,
                localizationService: localizationService);

        private sealed class FakeRuleStore(IReadOnlyList<PersistentProcessRule> rules) : IPersistentProcessRuleStore
        {
            public IReadOnlyList<PersistentProcessRule> Rules { get; set; } = rules;

            public Task<IReadOnlyList<PersistentProcessRule>> LoadAsync() => Task.FromResult(this.Rules);

            public Task SaveAsync(IReadOnlyList<PersistentProcessRule> rules)
            {
                this.Rules = rules;
                return Task.CompletedTask;
            }
        }
    }
}
