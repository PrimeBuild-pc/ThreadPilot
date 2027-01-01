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
