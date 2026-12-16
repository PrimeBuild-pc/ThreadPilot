/*
 * ThreadPilot - the GUI follows changes made from the command line (rules store event, Rules tab, Game Boost lists).
 */
namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class ExternalChangeReloadTests
    {
        [Fact]
        public async Task JsonRuleStore_RaisesChangedAfterSave()
        {
            var path = Path.Combine(Path.GetTempPath(), $"rules-{Guid.NewGuid():N}.json");
            try
            {
                var store = new PersistentProcessRuleJsonStore(() => path);
                var raised = 0;
                store.Changed += (_, _) => raised++;

                await store.SaveAsync([new PersistentProcessRule { Id = "r1", ProcessName = "cs2" }]);

                Assert.Equal(1, raised);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task RulesTab_ReloadsAfterExternalChange_AndKeepsUnsavedEditsWithAWarning()
        {
            var store = new FakeRuleStore([new PersistentProcessRule { Id = "r1", ProcessName = "cs2", IsEnabled = true }]);
            var viewModel = new ProcessPowerPlanAssociationViewModel(
                NullLogger<ProcessPowerPlanAssociationViewModel>.Instance,
                new Mock<IProcessPowerPlanAssociationService>(MockBehavior.Loose).Object,
                new Mock<IPowerPlanService>(MockBehavior.Loose).Object,
                new Mock<IProcessService>(MockBehavior.Loose).Object,
                new Mock<IProcessMonitorManagerService>(MockBehavior.Loose).Object,
                new Mock<ICoreMaskService>(MockBehavior.Loose).Object,
                persistentRuleStore: store,
                ruleCreationService: new Mock<IProcessRuleCreationService>().Object);
            await viewModel.RefreshSavedProcessRulesAsync();
            viewModel.SelectedSavedProcessRule = viewModel.SavedProcessRules[0];

            // Nothing pending: the list follows the file.
            store.Rules = [new PersistentProcessRule { Id = "r1", ProcessName = "cs2", IsEnabled = false }, new PersistentProcessRule { Id = "r2", ProcessName = "wow", IsEnabled = true }];
            await viewModel.ReloadSavedRulesAfterExternalChangeAsync();
            Assert.Equal(2, viewModel.SavedProcessRules.Count);
            Assert.False(viewModel.SavedRuleIsEnabled);
            Assert.Equal("r1", viewModel.SelectedSavedProcessRule!.Id);

            // The editor holds an unsaved change: it survives, with the warning.
            viewModel.SavedRulePriority = "High";
            store.Rules = [new PersistentProcessRule { Id = "r1", ProcessName = "cs2", IsEnabled = true }];
            await viewModel.ReloadSavedRulesAfterExternalChangeAsync();
            Assert.Equal("High", viewModel.SavedRulePriority);
            Assert.Equal("r1", viewModel.SelectedSavedProcessRule!.Id);
            Assert.Contains("command line", viewModel.StatusMessage, StringComparison.Ordinal);
        }

        [Fact]
        public async Task GameBoost_ExternalSettingsChangeReloadsLists_ButKeepsUnsavedEdits()
        {
            var settings = new ApplicationSettingsModel { GameBoostManualGames = ["Wow"], GameBoostExcludedGames = ["Old"] };
            var settingsService = new Mock<IApplicationSettingsService>();
            settingsService.SetupGet(s => s.Settings).Returns(settings);
            var session = new Mock<IGameSessionService>();
            session.Setup(s => s.GetDecisionAsync()).ReturnsAsync(GameBoostDecision.None);
            var viewModel = new SystemTweaksViewModel(
                new Mock<ISystemTweaksService>().Object,
                new Mock<INotificationService>().Object,
                new Mock<ILocalizationService>().Object,
                NullLogger<SystemTweaksViewModel>.Instance,
                settingsService: settingsService.Object,
                gameSessionService: session.Object);
            await viewModel.LoadGameBoostAsync();

            viewModel.GameBoostExcludedGamesText = "Old\r\nTyped";
            viewModel.ApplyGameBoostSettings(new ApplicationSettingsModel { GameBoostEnabled = true, GameBoostManualGames = ["Wow", "Cli"], GameBoostExcludedGames = ["Elsewhere"] });

            Assert.True(viewModel.GameBoostEnabled);
            Assert.Equal("Wow" + Environment.NewLine + "Cli", viewModel.GameBoostManualGamesText);
            Assert.Equal("Old\r\nTyped", viewModel.GameBoostExcludedGamesText);
            Assert.Contains("command line", viewModel.RefreshStatusText, StringComparison.Ordinal);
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
