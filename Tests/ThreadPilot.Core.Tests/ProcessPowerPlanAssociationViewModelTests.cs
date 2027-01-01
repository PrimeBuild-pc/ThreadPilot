namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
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
        public async Task RunningPrograms_AreReadEachTimeTheListOpens_OnePerExecutable()
        {
            static ProcessModel Process(string name, string path = "") => new() { Name = name, ExecutablePath = path };
            ObservableCollection<ProcessModel> running =
            [
                Process("chrome", @"C:\Apps\chrome.exe"),
                Process("chrome", @"c:\apps\Chrome.exe"),
                Process("chrome", @"D:\Portable\chrome.exe"),
                Process("svchost"),
                Process("SVCHOST"),
                Process("Battle", @"C:\Games\battle.exe"),
            ];
            var processes = new Mock<IProcessService>(MockBehavior.Loose);
            processes.Setup(service => service.GetProcessesAsync()).ReturnsAsync(() => running);
            var viewModel = CreateViewModel(processes: processes);

            await viewModel.RefreshRunningProcessesAsync();

            // Two folders are two programs: a rule can match by path.
            Assert.Equal(
                [@"C:\Games\battle.exe", @"C:\Apps\chrome.exe", @"D:\Portable\chrome.exe", string.Empty],
                viewModel.RunningProcesses.Select(process => process.ExecutablePath));
            viewModel.SelectedProcess = viewModel.RunningProcesses[1];

            running = [Process("notepad", @"C:\Windows\notepad.exe"), Process("chrome", @"C:\APPS\chrome.exe")];
            await viewModel.RefreshRunningProcessesAsync();

            Assert.Equal(["chrome", "notepad"], viewModel.RunningProcesses.Select(process => process.ToString()));
            Assert.Same(viewModel.RunningProcesses[0], viewModel.SelectedProcess);
        }

        [Fact]
        public async Task ReloadingTheData_DoesNotReadTheProcessesAgain()
        {
            var processes = new Mock<IProcessService>(MockBehavior.Loose);
            processes.Setup(service => service.GetProcessesAsync()).ReturnsAsync([]);
            var viewModel = CreateViewModel(processes: processes);

            await viewModel.InitializeAsync();
            await viewModel.LoadDataAsync();

            processes.Verify(service => service.GetProcessesAsync(), Times.Once);
        }

        [Fact]
        public async Task ReloadingTheData_KeepsTheOpenRuleAndItsUnsavedChanges_UntilTheRuleItselfChanges()
        {
            var associations = new FakeAssociations(Rule("a1", "game.exe"), Rule("a2", "render.exe"));
            var viewModel = CreateViewModel(associations: associations.Mock);
            ClearSelectionWhenTheRowsChange(viewModel);
            await viewModel.LoadDataAsync();
            viewModel.SelectedAssociation = viewModel.Associations[1];
            viewModel.SelectedPowerPlan = viewModel.AvailablePowerPlans[1];
            viewModel.Description = "typed";

            // Any saved change, here or from the command line, reloads the data.
            await viewModel.LoadDataAsync();

            Assert.Same(viewModel.Associations[1], viewModel.SelectedAssociation);
            Assert.Equal("typed", viewModel.Description);
            Assert.Same(viewModel.AvailablePowerPlans[1], viewModel.SelectedPowerPlan);

            associations.Rules[1].Description = "from the command line";
            associations.Rules[1].UpdatedAt = associations.Rules[1].UpdatedAt.AddSeconds(1);
            await viewModel.LoadDataAsync();

            Assert.Equal("from the command line", viewModel.Description);
            Assert.Equal("plan-1", viewModel.SelectedPowerPlan?.Guid);
        }

        [Fact]
        public async Task TogglingTheOpenRule_KeepsItsUnsavedChanges()
        {
            var associations = new FakeAssociations(Rule("a1", "game.exe"));
            var viewModel = CreateViewModel(associations: associations.Mock);
            ClearSelectionWhenTheRowsChange(viewModel);
            await viewModel.LoadDataAsync();
            viewModel.SelectedAssociation = viewModel.Associations[0];
            viewModel.Description = "typed";

            viewModel.Associations[0].IsEnabled = false;
            await viewModel.LoadDataAsync();

            Assert.False(Assert.Single(associations.Rules).IsEnabled);
            Assert.False(viewModel.SelectedAssociation?.IsEnabled);
            Assert.Equal("typed", viewModel.Description);
        }

        // New rows would take the keyboard focus out of the table at every change.
        [Fact]
        public async Task ReloadingTheData_KeepsTheRowsAndTheOutcome_WhenNoRuleChanged()
        {
            var associations = new FakeAssociations(Rule("a1", "game.exe"));
            var viewModel = CreateViewModel(associations: associations.Mock);
            await viewModel.LoadDataAsync();
            var rows = viewModel.Associations;

            rows[0].IsEnabled = false;
            var outcome = viewModel.StatusMessage;
            await viewModel.LoadDataAsync();

            Assert.Same(rows, viewModel.Associations);
            Assert.Equal("Rule updated successfully.", outcome);
            Assert.Equal(outcome, viewModel.StatusMessage);
        }

        [Fact]
        public async Task RefusedToggle_PutsTheBoxBack_AndKeepsTheUnsavedChanges()
        {
            var associations = new FakeAssociations(Rule("a1", "game.exe"));
            associations.Mock.Setup(service => service.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>())).ReturnsAsync(false);
            var viewModel = CreateViewModel(associations: associations.Mock);
            ClearSelectionWhenTheRowsChange(viewModel);
            await viewModel.LoadDataAsync();
            viewModel.SelectedAssociation = viewModel.Associations[0];
            viewModel.Description = "typed";

            viewModel.Associations[0].IsEnabled = false;

            Assert.True(viewModel.SelectedAssociation?.IsEnabled);
            Assert.Equal("typed", viewModel.Description);
            Assert.True(viewModel.HasError);
        }

        // Deleting a mask moves its rules to another one without changing their date.
        [Fact]
        public async Task ReloadingTheData_FollowsAMaskReplacedInTheOpenRule()
        {
            var associations = new FakeAssociations(Rule("a1", "game.exe"));
            var viewModel = CreateViewModel(associations: associations.Mock);
            ClearSelectionWhenTheRowsChange(viewModel);
            await viewModel.LoadDataAsync();
            viewModel.SelectedAssociation = viewModel.Associations[0];
            viewModel.Description = "typed";

            associations.Rules[0].CoreMaskId = "all-cores";
            await viewModel.LoadDataAsync();

            Assert.Equal("all-cores", viewModel.SelectedAssociation?.CoreMaskId);
            Assert.Empty(viewModel.Description);
        }

        [Fact]
        public async Task ReloadingTheData_WhenTheOpenRuleIsGone_KeepsWhatWasTypedAsANewRule()
        {
            var associations = new FakeAssociations(Rule("a1", "game.exe"));
            var viewModel = CreateViewModel(associations: associations.Mock);
            ClearSelectionWhenTheRowsChange(viewModel);
            await viewModel.LoadDataAsync();
            viewModel.SelectedAssociation = viewModel.Associations[0];
            viewModel.Description = "typed";

            associations.Rules.Clear();
            await viewModel.LoadDataAsync();

            Assert.Null(viewModel.SelectedAssociation);
            Assert.Equal("game.exe", viewModel.NewExecutableName);
            Assert.Equal("typed", viewModel.Description);
        }

        [Fact]
        public async Task LeavingARule_EmptiesTheEditor_SoReopeningItNeverShowsAnotherProgram()
        {
            var viewModel = CreateViewModel(associations: new FakeAssociations(Rule("a1", "game.exe")).Mock);
            await viewModel.LoadDataAsync();
            viewModel.SelectedAssociation = viewModel.Associations[0];

            // A rule matched by name has no path, and still names its program.
            Assert.Equal("game.exe", viewModel.NewExecutableName);

            viewModel.SelectedAssociation = null;
            AssertEmptyEditor(viewModel);

            viewModel.NewExecutableName = "other.exe";
            viewModel.SelectedAssociation = viewModel.Associations[0];
            Assert.Equal("game.exe", viewModel.NewExecutableName);

            viewModel.NewAssociationCommand.Execute(null);
            Assert.Null(viewModel.SelectedAssociation);
            AssertEmptyEditor(viewModel);
        }

        [Fact]
        public async Task AddingARule_SavesIt_AndEmptiesTheEditor()
        {
            var associations = new FakeAssociations();
            var viewModel = CreateViewModel(associations: associations.Mock);
            await viewModel.LoadDataAsync();
            viewModel.SelectedProcess = new ProcessModel { Name = "game", ExecutablePath = @"C:\Games\game.exe" };
            viewModel.UseSelectedProcessForAssociation();

            await viewModel.AddAssociationAsync();
            Assert.True(viewModel.HasError);
            Assert.Empty(associations.Rules);

            viewModel.SelectedPowerPlan = viewModel.AvailablePowerPlans[1];
            await viewModel.AddAssociationAsync();

            var rule = Assert.Single(associations.Rules);
            Assert.Equal("plan-2", rule.PowerPlanGuid);
            Assert.Null(rule.ProcessPriority);
            Assert.False(viewModel.HasError);
            Assert.Null(viewModel.SelectedAssociation);
            AssertEmptyEditor(viewModel);
        }

        [Fact]
        public async Task RemovingARule_EmptiesTheEditor_AndEndsTheBusyState()
        {
            var associations = new FakeAssociations(Rule("a1", "game.exe"));
            var viewModel = CreateViewModel(associations: associations.Mock);
            await viewModel.LoadDataAsync();
            viewModel.SelectedAssociation = viewModel.Associations[0];

            await viewModel.RemoveAssociationAsync();

            Assert.Empty(associations.Rules);
            AssertEmptyEditor(viewModel);
            Assert.False(viewModel.IsBusy);
        }

        [Fact]
        public async Task RulePriority_CanGoBackToNotSet_AndAValueTheEditorDoesNotOfferSurvives()
        {
            var realtime = Rule("a1", "game.exe");
            realtime.ProcessPriority = "RealTime";
            var associations = new FakeAssociations(realtime);
            var viewModel = CreateViewModel(associations: associations.Mock);
            await viewModel.LoadDataAsync();
            viewModel.SelectedAssociation = viewModel.Associations[0];

            // The drop-down has no such entry and shows nothing.
            Assert.DoesNotContain("RealTime", viewModel.SavedRulePriorityOptions.Select(option => option.Value));
            viewModel.SelectedProcessPriority = null;
            viewModel.Description = "typed";
            await viewModel.UpdateAssociationAsync();
            Assert.Equal("RealTime", associations.Rules[0].ProcessPriority);
            Assert.Equal("typed", associations.Rules[0].Description);

            viewModel.SelectedProcessPriority = "High";
            await viewModel.UpdateAssociationAsync();
            Assert.Equal("High", associations.Rules[0].ProcessPriority);

            viewModel.SelectedProcessPriority = ProcessPowerPlanAssociationViewModel.NoneOption;
            await viewModel.UpdateAssociationAsync();
            Assert.Null(associations.Rules[0].ProcessPriority);
        }

        [Fact]
        public async Task DefaultPlan_CanBeThePlanActiveBeforeTheRule()
        {
            var associations = new FakeAssociations();
            var viewModel = CreateViewModel(associations: associations.Mock);

            await viewModel.LoadDataAsync();
            Assert.Equal(["Plan active before the rule", "Plan 1", "Plan 2"], viewModel.DefaultPlanOptions.Select(plan => plan.ToString()));
            Assert.Same(viewModel.DefaultPlanOptions[0], viewModel.DefaultPowerPlan);

            associations.DefaultPlan = ("PLAN-2", "Plan 2");
            await viewModel.LoadDataAsync();
            Assert.Equal("plan-2", viewModel.DefaultPowerPlan?.Guid);

            viewModel.DefaultPowerPlan = viewModel.DefaultPlanOptions[0];
            await viewModel.SetDefaultPowerPlanAsync();
            Assert.Equal((string.Empty, string.Empty), associations.DefaultPlan);
            Assert.False(viewModel.IsBusy);

            associations.DefaultPlan = ("deleted", "Deleted plan");
            await viewModel.LoadDataAsync();
            Assert.Null(viewModel.DefaultPowerPlan);
        }

        [Fact]
        public async Task ServiceStatus_SaysOnOrOff_AndNeverShowsInternalMessages()
        {
            var monitor = new Mock<IProcessMonitorManagerService>(MockBehavior.Loose);
            monitor.SetupGet(service => service.IsRunning).Returns(true);
            monitor.SetupGet(service => service.Status).Returns("Monitor: Adaptive polling interval changed to 20000ms");
            var viewModel = CreateViewModel(monitor: monitor);
            void Raise(bool running, string status, Exception? error = null) =>
                monitor.Raise(service => service.ServiceStatusChanged += null, new ServiceStatusEventArgs(running, status, null, error));

            await viewModel.InitializeAsync();
            Assert.Equal("Running", viewModel.ServiceStatus);

            Raise(true, "Monitor: Adaptive polling interval changed to 20000ms");
            Assert.Equal("Running", viewModel.ServiceStatus);

            Raise(true, "Error evaluating processes", new InvalidOperationException());
            Assert.Equal("Error evaluating processes", viewModel.ServiceStatus);
            Assert.True(viewModel.IsServiceRunning);

            Raise(false, "Stopped");
            Assert.Equal("Stopped", viewModel.ServiceStatus);
            Assert.False(viewModel.IsServiceRunning);
        }

        [Fact]
        public async Task DisabledRule_SaysSo_InsteadOfNotAppliedYet()
        {
            var store = new FakeRuleStore([new PersistentProcessRule { Id = "rule-1", ProcessName = "cs2", IsEnabled = false }]);
            PersistentRuleLastResult? last = null;
            var autoApply = new Mock<IPersistentRuleAutoApplyService>();
            autoApply.Setup(x => x.GetLastResult(It.IsAny<PersistentProcessRule>())).Returns(() => last);
            var viewModel = CreateViewModel(store, new Mock<IProcessRuleCreationService>().Object, autoApply.Object);

            await viewModel.RefreshSavedProcessRulesAsync();
            Assert.Equal("Disabled", viewModel.SavedProcessRules[0].Status.FullText);

            // What happened before it was disabled stays in the details and in the summary.
            last = new PersistentRuleLastResult(
                new PersistentRuleAutoApplyResult { RuleId = "rule-1", ProcessName = "cs2.exe", Success = true },
                new DateTime(2026, 1, 2, 3, 4, 0),
                string.Empty);
            autoApply.Raise(x => x.LastResultChanged += null, EventArgs.Empty);
            Assert.Equal("Disabled", viewModel.SavedProcessRules[0].Status.Text);
            Assert.Contains("cs2.exe", viewModel.SavedProcessRules[0].Status.Details, StringComparison.Ordinal);
            Assert.Equal("Rules: 1 · Applied: 1 · Failed: 0", viewModel.PageSummary);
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

        [Fact]
        public async Task RefusedDelete_ShowsAnError()
        {
            var store = new FakeRuleStore([new PersistentProcessRule { Id = "rule-1", ProcessName = "game.exe", IsEnabled = true }]);
            var ruleService = new Mock<IProcessRuleCreationService>();
            ruleService.Setup(service => service.DeleteRuleByIdAsync("rule-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(ProcessRuleCreationResult.Failed("Refused", "Refused."));
            var viewModel = CreateViewModel(store, ruleService.Object);
            await viewModel.RefreshSavedProcessRulesAsync();

            await viewModel.DeleteSavedProcessRuleCommand.ExecuteAsync(viewModel.SavedProcessRules[0]);

            Assert.True(viewModel.HasError);
            Assert.Equal("Refused.", viewModel.ErrorMessage);
        }

        // The editor is hidden while no rule is selected: it must not close and open again around a save.
        [Fact]
        public async Task SavingARule_KeepsItOpenWhileItIsApplied()
        {
            var store = new FakeRuleStore([new PersistentProcessRule { Id = "rule-1", AppliesToAllGames = true, IsEnabled = true }]);
            var ruleService = new Mock<IProcessRuleCreationService>();
            ruleService.Setup(service => service.UpdateRuleAsync(It.IsAny<PersistentProcessRule>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((PersistentProcessRule rule, CancellationToken _) =>
                {
                    store.Rules = [rule];
                    return new ProcessRuleCreationResult { Success = true, UserMessage = "Saved." };
                });
            var monitor = new Mock<IProcessMonitorManagerService>(MockBehavior.Loose);
            var viewModel = CreateViewModel(store, ruleService.Object, monitor: monitor);
            var openWhileApplied = false;
            monitor.Setup(service => service.EvaluateCurrentProcessesAsync())
                .Callback(() => openWhileApplied = viewModel.SelectedSavedProcessRule != null)
                .Returns(Task.CompletedTask);
            await viewModel.RefreshSavedProcessRulesAsync();
            viewModel.SelectedSavedProcessRule = viewModel.SavedProcessRules[0];
            viewModel.SavedRulePriority = "High";

            await viewModel.SaveSavedProcessRuleCommand.ExecuteAsync(null);

            Assert.True(openWhileApplied);
            Assert.Same(viewModel.SavedProcessRules[0], viewModel.SelectedSavedProcessRule);
            Assert.False(viewModel.HasPendingRuleChanges);
        }

        [Fact]
        public async Task EditsMadeWhileASavedRuleIsApplied_Stay()
        {
            var store = new FakeRuleStore([new PersistentProcessRule { Id = "rule-1", AppliesToAllGames = true, IsEnabled = true }]);
            var ruleService = new Mock<IProcessRuleCreationService>();
            ruleService.Setup(service => service.UpdateRuleAsync(It.IsAny<PersistentProcessRule>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((PersistentProcessRule rule, CancellationToken _) =>
                {
                    store.Rules = [rule];
                    return new ProcessRuleCreationResult { Success = true, UserMessage = "Saved." };
                });
            var monitor = new Mock<IProcessMonitorManagerService>(MockBehavior.Loose);
            var viewModel = CreateViewModel(store, ruleService.Object, monitor: monitor);
            monitor.Setup(service => service.EvaluateCurrentProcessesAsync())
                .Callback(() => viewModel.SavedRuleMemoryPriority = "Low")
                .Returns(Task.CompletedTask);
            await viewModel.RefreshSavedProcessRulesAsync();
            viewModel.SelectedSavedProcessRule = viewModel.SavedProcessRules[0];
            viewModel.SavedRulePriority = "High";

            await viewModel.SaveSavedProcessRuleCommand.ExecuteAsync(null);

            Assert.Equal("Low", viewModel.SavedRuleMemoryPriority);
            Assert.True(viewModel.HasPendingRuleChanges);
        }

        [Fact]
        public async Task LanguageChange_KeepsTheChoicesOfTheOpenRule()
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule
                {
                    Id = "rule-1", ProcessName = "game.exe", IsEnabled = true,
                    Priority = System.Diagnostics.ProcessPriorityClass.High, MemoryPriority = ProcessMemoryPriority.Low,
                },
            ]);
            var localization = new Mock<ILocalizationService>(MockBehavior.Loose);
            var viewModel = CreateViewModel(store, localizationService: localization.Object);
            await viewModel.RefreshSavedProcessRulesAsync();
            viewModel.SelectedSavedProcessRule = viewModel.SavedProcessRules[0];

            // What a WPF drop-down does when its entries change.
            viewModel.PropertyChanged += (_, e) =>
            {
                _ = e.PropertyName switch
                {
                    nameof(viewModel.SavedRulePriorityOptions) => viewModel.SavedRulePriority = null!,
                    nameof(viewModel.SavedRuleMemoryPriorityOptions) => viewModel.SavedRuleMemoryPriority = null!,
                    nameof(viewModel.SavedRuleIoPriorityOptions) => viewModel.SavedRuleIoPriority = null!,
                    nameof(viewModel.SavedRuleEfficiencyModeOptions) => viewModel.SavedRuleEfficiencyMode = null!,
                    nameof(viewModel.SavedRuleCpuAssignmentModeOptions) => viewModel.SavedRuleCpuAssignmentMode = null!,
                    _ => null,
                };
            };

            localization.Raise(service => service.LanguageChanged += null, localization.Object, "it-IT");

            Assert.Equal("High", viewModel.SavedRulePriority);
            Assert.Equal("Low", viewModel.SavedRuleMemoryPriority);
            Assert.Equal(ProcessPowerPlanAssociationViewModel.NoneOption, viewModel.SavedRuleIoPriority);
            Assert.False(viewModel.HasPendingRuleChanges);
        }

        [Fact]
        public async Task AnError_LeavesWithTheRuleItIsAbout()
        {
            var store = new FakeRuleStore(
            [
                new PersistentProcessRule { Id = "a", ProcessName = "a.exe", IsEnabled = true, ApplyAffinityOnStart = true, LegacyAffinityMask = 3, CpuAssignmentMode = CpuAssignmentMode.AffinityMask },
                new PersistentProcessRule { Id = "b", ProcessName = "b.exe", IsEnabled = true },
            ]);
            var viewModel = CreateViewModel(store, new Mock<IProcessRuleCreationService>().Object);
            await viewModel.RefreshSavedProcessRulesAsync();
            viewModel.SelectedSavedProcessRule = viewModel.SavedProcessRules.First(rule => rule.Id == "a");
            viewModel.SavedRuleAffinityDelayText = "abc";
            await viewModel.SaveSavedProcessRuleCommand.ExecuteAsync(null);
            await viewModel.RefreshSavedProcessRulesAsync();
            Assert.True(viewModel.HasError);

            viewModel.SelectedSavedProcessRule = viewModel.SavedProcessRules.First(rule => rule.Id == "b");

            Assert.False(viewModel.HasError);
            Assert.Empty(viewModel.StatusMessage);
        }

        [Fact]
        public async Task AnError_LeavesWhenANewPlanRuleIsStartedOrAnotherOneIsOpened()
        {
            var associations = new FakeAssociations(Rule("a1", "game.exe"), Rule("a2", "render.exe"));
            var viewModel = CreateViewModel(associations: associations.Mock);
            await viewModel.LoadDataAsync();
            await viewModel.AddAssociationAsync();
            Assert.True(viewModel.HasError);
            viewModel.NewAssociationCommand.Execute(null);
            Assert.False(viewModel.HasError);

            viewModel.SelectedAssociation = viewModel.Associations[0];
            viewModel.SelectedPowerPlan = null;
            await viewModel.AddAssociationAsync();
            Assert.True(viewModel.HasError);
            viewModel.SelectedAssociation = viewModel.Associations[1];
            Assert.False(viewModel.HasError);
        }

        [Fact]
        public async Task AFailedStart_IsForgottenWhenTheServiceStarts_ButOtherErrorsStayWhileItRuns()
        {
            var monitor = new Mock<IProcessMonitorManagerService>(MockBehavior.Loose);
            var viewModel = CreateViewModel(monitor: monitor);
            void Running() => monitor.Raise(service => service.ServiceStatusChanged += null, new ServiceStatusEventArgs(true, "Running", null, null));
            await viewModel.AddAssociationAsync();
            Assert.True(viewModel.HasError);
            Running();
            Assert.False(viewModel.HasError);

            await viewModel.AddAssociationAsync();
            Running();
            Assert.True(viewModel.HasError);
        }

        // An imported file can hold the same rules, with the same dates, edited by hand.
        [Fact]
        public async Task ReloadingTheData_ShowsARuleChangedWithoutANewDate()
        {
            var associations = new FakeAssociations(Rule("a1", "game.exe"));
            var viewModel = CreateViewModel(associations: associations.Mock);
            ClearSelectionWhenTheRowsChange(viewModel);
            await viewModel.LoadDataAsync();
            viewModel.SelectedAssociation = viewModel.Associations[0];

            associations.Rules[0].PowerPlanGuid = "plan-2";
            await viewModel.LoadDataAsync();

            Assert.Equal("plan-2", viewModel.Associations[0].PowerPlanGuid);
            Assert.Equal("plan-2", viewModel.SelectedPowerPlan?.Guid);
        }

        private static ProcessPowerPlanAssociation Rule(string id, string executable) =>
            new(executable, "plan-1", "Plan 1") { Id = id };

        // What the table does: the open row is no longer in the new collection, so it clears the selection.
        private static void ClearSelectionWhenTheRowsChange(ProcessPowerPlanAssociationViewModel viewModel) =>
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(viewModel.Associations))
                {
                    viewModel.SelectedAssociation = null;
                }
            };

        private static void AssertEmptyEditor(ProcessPowerPlanAssociationViewModel viewModel)
        {
            Assert.Empty(viewModel.NewExecutableName);
            Assert.Empty(viewModel.NewExecutablePath);
            Assert.Null(viewModel.SelectedPowerPlan);
            Assert.Null(viewModel.SelectedCoreMask);
            Assert.Equal(ProcessPowerPlanAssociationViewModel.NoneOption, viewModel.SelectedProcessPriority);
            Assert.False(viewModel.MatchByPath);
            Assert.Equal(0, viewModel.Priority);
            Assert.Empty(viewModel.Description);
        }

        [Fact]
        public async Task OpenRule_SelectsThatRule()
        {
            var rules = new FakeAssociations(
                new ProcessPowerPlanAssociation("game", "plan-1", "Plan 1") { Id = "game" },
                new ProcessPowerPlanAssociation("editor", "plan-2", "Plan 2") { Id = "editor" });
            var viewModel = CreateViewModel(associations: rules.Mock);
            await viewModel.LoadDataAsync();

            viewModel.OpenRule("editor");
            viewModel.OpenRule("no such rule");

            Assert.Equal("editor", viewModel.SelectedAssociation?.Id);
        }

        private static ProcessPowerPlanAssociationViewModel CreateViewModel(
            IPersistentProcessRuleStore? store = null,
            IProcessRuleCreationService? ruleService = null,
            IPersistentRuleAutoApplyService? autoApplyService = null,
            ILocalizationService? localizationService = null,
            Mock<IProcessPowerPlanAssociationService>? associations = null,
            Mock<IProcessService>? processes = null,
            Mock<IProcessMonitorManagerService>? monitor = null)
        {
            var plans = new Mock<IPowerPlanService>(MockBehavior.Loose);
            plans.Setup(service => service.GetPowerPlansAsync()).ReturnsAsync(() =>
            [
                new PowerPlanModel { Guid = "plan-1", Name = "Plan 1" },
                new PowerPlanModel { Guid = "plan-2", Name = "Plan 2" },
            ]);
            var masks = new Mock<ICoreMaskService>(MockBehavior.Loose);
            masks.SetupGet(service => service.AvailableMasks).Returns([]);
            return new(
                NullLogger<ProcessPowerPlanAssociationViewModel>.Instance,
                (associations ?? new FakeAssociations().Mock).Object,
                plans.Object,
                (processes ?? new Mock<IProcessService>(MockBehavior.Loose)).Object,
                (monitor ?? new Mock<IProcessMonitorManagerService>(MockBehavior.Loose)).Object,
                masks.Object,
                persistentRuleStore: store,
                ruleCreationService: ruleService,
                ruleAutoApplyService: autoApplyService,
                localizationService: localizationService);
        }

        // Like the real service, it hands out copies: the page never gets the same rule object twice.
        private sealed class FakeAssociations
        {
            public FakeAssociations(params ProcessPowerPlanAssociation[] rules)
            {
                this.Rules = [.. rules];
                this.Mock.SetupGet(service => service.Configuration).Returns(new ProcessMonitorConfiguration());
                this.Mock.Setup(service => service.GetAssociationsAsync()).ReturnsAsync(() => this.Rules.Select(rule => rule.CreateSnapshot()).ToList());
                this.Mock.Setup(service => service.AddAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>()))
                    .ReturnsAsync((ProcessPowerPlanAssociation rule) =>
                    {
                        this.Rules.Add(rule.CreateSnapshot());
                        return true;
                    });
                this.Mock.Setup(service => service.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>()))
                    .ReturnsAsync((ProcessPowerPlanAssociation rule) =>
                    {
                        this.Rules[this.Rules.FindIndex(existing => existing.Id == rule.Id)] = rule.CreateSnapshot();
                        return true;
                    });
                this.Mock.Setup(service => service.RemoveAssociationAsync(It.IsAny<string>()))
                    .ReturnsAsync((string id) => this.Rules.RemoveAll(rule => rule.Id == id) == 1);
                this.Mock.Setup(service => service.GetDefaultPowerPlanAsync()).ReturnsAsync(() => this.DefaultPlan);
                this.Mock.Setup(service => service.SetDefaultPowerPlanAsync(It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync((string guid, string name) =>
                    {
                        this.DefaultPlan = (guid, name);
                        return true;
                    });
            }

            public (string Guid, string Name) DefaultPlan { get; set; } = (string.Empty, string.Empty);

            public List<ProcessPowerPlanAssociation> Rules { get; }

            public Mock<IProcessPowerPlanAssociationService> Mock { get; } = new(MockBehavior.Loose);
        }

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
