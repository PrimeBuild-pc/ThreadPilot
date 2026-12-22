namespace ThreadPilot.Core.Tests
{
    using System.Xml.Linq;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class SystemTweaksGameBoostTests
    {
        [Fact]
        public async Task Load_ShowsSettingsAndDecision_ToggleSavesAtOnce()
        {
            var settings = new ApplicationSettingsModel { GameBoostMode = GameBoostMode.Isolation, GameBoostManualGames = ["Wow"] };
            ApplicationSettingsModel? saved = null;
            var settingsService = new Mock<IApplicationSettingsService>();
            settingsService.SetupGet(s => s.Settings).Returns(settings);
            settingsService.Setup(s => s.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                .Callback((Action<ApplicationSettingsModel> edit) =>
                {
                    var updated = settings.Clone();
                    edit(updated);
                    saved = updated;
                })
                .Returns(Task.CompletedTask);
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

            Assert.True(viewModel.IsGameBoostAvailable);
            Assert.True(viewModel.GameBoostIsolation);
            Assert.False(viewModel.GameBoostAutomatic);
            Assert.Equal("Wow", viewModel.GameBoostManualGamesText);
            Assert.Contains("Windows decides", viewModel.GameBoostDecisionText, StringComparison.Ordinal);
            Assert.Null(saved); // loading never saves

            viewModel.GameBoostEnabled = true;
            await Task.Delay(50);

            Assert.NotNull(saved);
            Assert.True(saved!.GameBoostEnabled);
            Assert.Equal(GameBoostMode.Isolation, saved.GameBoostMode);
            Assert.Equal(["Wow"], saved.GameBoostManualGames);
        }

        [Fact]
        public async Task IsolationDescription_OnIntelDoesNotCiteCcd0()
        {
            var settings = new ApplicationSettingsModel();
            var settingsService = new Mock<IApplicationSettingsService>();
            settingsService.SetupGet(service => service.Settings).Returns(settings);
            var session = new Mock<IGameSessionService>();
            session.Setup(service => service.GetDecisionAsync())
                .ReturnsAsync(new GameBoostDecision(GameBoostTopologyKind.IntelHybrid, null, null));
            var localization = new Mock<ILocalizationService>();
            localization.Setup(service => service.GetString(It.IsAny<string>())).Returns((string key) => key);
            var viewModel = new SystemTweaksViewModel(
                new Mock<ISystemTweaksService>().Object,
                new Mock<INotificationService>().Object,
                localization.Object,
                NullLogger<SystemTweaksViewModel>.Instance,
                settingsService: settingsService.Object,
                gameSessionService: session.Object);

            await viewModel.LoadGameBoostAsync();

            Assert.Contains("P-cores", viewModel.GameBoostIsolationDescription, StringComparison.Ordinal);
            Assert.DoesNotContain("CCD0", viewModel.GameBoostIsolationDescription, StringComparison.Ordinal);
        }

        [Fact]
        public async Task IntelApoMode_LoadsShownAndSwitchingKeepsTheApoList()
        {
            var settings = new ApplicationSettingsModel { GameBoostMode = GameBoostMode.IntelApo, GameBoostApoGames = ["Apo"] };
            ApplicationSettingsModel? saved = null;
            var settingsService = new Mock<IApplicationSettingsService>();
            settingsService.SetupGet(s => s.Settings).Returns(settings);
            settingsService.Setup(s => s.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                .Callback((Action<ApplicationSettingsModel> edit) =>
                {
                    var updated = settings.Clone();
                    edit(updated);
                    saved = updated;
                })
                .Returns(Task.CompletedTask);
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

            Assert.True(viewModel.GameBoostIntelApo);
            Assert.False(viewModel.GameBoostAutomatic);
            Assert.False(viewModel.GameBoostIsolation);
            Assert.True(viewModel.IsIntelApoAvailable); // a saved choice stays visible even without topology
            Assert.Equal("Apo", viewModel.GameBoostApoGamesText);
            Assert.Contains("Intel APO", viewModel.GameBoostDecisionText, StringComparison.Ordinal);

            viewModel.GameBoostAutomatic = true;
            await Task.Delay(50);

            Assert.False(viewModel.GameBoostIntelApo);
            Assert.Equal(GameBoostMode.Automatic, saved!.GameBoostMode);
            Assert.Equal(["Apo"], saved.GameBoostApoGames);
        }

        [Fact]
        public void TweaksView_HasGameBoostCard()
        {
            var serialized = XDocument.Load(RepositoryFile("Views", "SystemTweaksView.xaml")).ToString(SaveOptions.DisableFormatting);

            Assert.Contains("{Binding GameBoostEnabled, Mode=TwoWay}", serialized, StringComparison.Ordinal);
            Assert.Contains("{Binding GameBoostIsolation, Mode=TwoWay}", serialized, StringComparison.Ordinal);
            Assert.Contains("{Binding GameBoostIntelApo, Mode=TwoWay}", serialized, StringComparison.Ordinal);
            Assert.Contains("{Binding GameBoostApoGamesText, UpdateSourceTrigger=PropertyChanged}", serialized, StringComparison.Ordinal);
            Assert.Contains("{Binding SaveGameBoostListsCommand}", serialized, StringComparison.Ordinal);
            Assert.Contains("{Binding GameBoostDecisionText}", serialized, StringComparison.Ordinal);
            Assert.Contains("{Binding GameBoostIsolationDescription}", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("GameBoost_Mode_Description", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void EveryLocale_HasTheGameBoostKeys()
        {
            var english = GameBoostKeys("en-US");
            Assert.Equal(37, english.Count);
            foreach (var language in new[] { "it-IT", "de-DE", "es-ES", "fr-FR", "ru-RU", "zh-CN", "vi-VN", "zh-TW", "he-IL", "ko-KR", "ja-JP", "pl-PL", "pt-BR", "tr-TR", "ar-SA", "id-ID", "fa-IR", "hu-HU", "uk-UA" })
            {
                Assert.Equal(english, GameBoostKeys(language));
            }
        }

        private static List<string> GameBoostKeys(string language)
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            return XDocument.Load(RepositoryFile("Locales", $"{language}.xaml"))
                .Descendants()
                .Select(element => (string?)element.Attribute(x + "Key"))
                .Where(key => key != null && key.StartsWith("GameBoost_", StringComparison.Ordinal))
                .Select(key => key!)
                .ToList();
        }

        private static string RepositoryFile(params string[] parts)
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ThreadPilot.csproj")))
            {
                directory = directory.Parent;
            }

            return Path.Combine([directory!.FullName, .. parts]);
        }
    }
}
