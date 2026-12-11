namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class NotificationServiceDeliveryTests
    {
        private readonly Mock<IApplicationSettingsService> settingsService = new(MockBehavior.Loose);
        private readonly Mock<ISystemTrayService> tray = new(MockBehavior.Loose);
        private readonly Mock<ILocalizationService> localization = new(MockBehavior.Loose);
        private readonly Mock<IToastPresenter> toast = new(MockBehavior.Loose);
        private readonly ApplicationSettingsModel settings = new();

        public NotificationServiceDeliveryTests()
        {
            this.settingsService.SetupGet(service => service.Settings).Returns(this.settings);
            this.localization.Setup(service => service.GetString(It.IsAny<string>())).Returns<string>(key => key.EndsWith("Format", StringComparison.Ordinal) ? "{0}" : key);
            this.toast.SetupGet(presenter => presenter.Availability).Returns(ToastAvailability.Available);
            this.toast.Setup(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>())).Returns(true);
        }

        [Fact]
        public async Task ManualActionNotification_StaysInsideTheApp()
        {
            var service = this.CreateService();

            await service.ShowNotificationAsync("CPU assignment applied", "game.exe", NotificationType.Success);

            Assert.Single(service.NotificationHistory);
            this.VerifyNoToast();
            this.VerifyNoBalloon();
        }

        [Fact]
        public async Task PowerPlanChange_ShowsToastWithReplaceTag()
        {
            var service = this.CreateService();

            await service.ShowPowerPlanChangeNotificationAsync("Balanced", "Ultimate", "game.exe");

            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), "powerplan", false), Times.Once);
            this.VerifyNoBalloon();
        }

        [Fact]
        public async Task PersistentRule_IsNotifiedOncePerRulePerSession()
        {
            var service = this.CreateService();

            await service.ShowPersistentRuleNotificationAsync("rule-1", "game.exe", success: true);
            await service.ShowPersistentRuleNotificationAsync("rule-1", "game.exe", success: true);
            await service.ShowPersistentRuleNotificationAsync("rule-1", "game.exe", success: false, "Access denied");
            await service.ShowPersistentRuleNotificationAsync("rule-2", "other.exe", success: false, "Access denied");

            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), "rule-rule-1", false), Times.Once);
            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), "rule-rule-2", false), Times.Once);
        }

        [Fact]
        public async Task DuringGameBoost_EventsAreSilentButErrorsKeepTheBanner()
        {
            var service = this.CreateService();

            await service.ShowGameBoostNotificationAsync(activated: true, "game.exe");
            await service.ShowPowerPlanChangeNotificationAsync("Balanced", "Ultimate");
            await service.ShowErrorNotificationAsync("Process Monitor Error", "stopped", isSystemEvent: true);
            await service.ShowGameBoostNotificationAsync(activated: false, "game.exe", TimeSpan.FromMinutes(42));
            await service.ShowPowerPlanChangeNotificationAsync("Ultimate", "Balanced");

            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), "game.exe", "gameboost", true), Times.Once);
            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), "powerplan", true), Times.Once);
            this.toast.Verify(presenter => presenter.Show("Process Monitor Error", It.IsAny<string>(), null, false), Times.Once);
            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), "42 min", "gameboost", false), Times.Once);
            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), "powerplan", false), Times.Once);
        }

        [Fact]
        public async Task ToastFailure_FallsBackToBalloonAndDoesNotThrow()
        {
            this.toast.Setup(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>())).Returns(false);
            var service = this.CreateService();

            await service.ShowPowerPlanChangeNotificationAsync("Balanced", "Ultimate");

            this.tray.Verify(t => t.ShowTrayNotification(It.IsAny<string>(), It.IsAny<string>(), NotificationType.PowerPlanChange, It.IsAny<int>()), Times.Once);
        }

        [Fact]
        public async Task WindowsNotificationsTurnedOffForThreadPilot_ShowsNothing()
        {
            this.toast.SetupGet(presenter => presenter.Availability).Returns(ToastAvailability.DisabledByUser);
            var service = this.CreateService();

            await service.ShowPowerPlanChangeNotificationAsync("Balanced", "Ultimate");

            this.VerifyNoToast();
            this.VerifyNoBalloon();
        }

        [Fact]
        public async Task GameBoostTypeSwitchOff_ShowsNothingButStillTracksTheSession()
        {
            this.settings.EnableGameBoostNotifications = false;
            var service = this.CreateService();

            await service.ShowGameBoostNotificationAsync(activated: true, "game.exe");
            await service.ShowPowerPlanChangeNotificationAsync("Balanced", "Ultimate");

            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), "gameboost", It.IsAny<bool>()), Times.Never);
            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), "powerplan", true), Times.Once);
        }

        [Fact]
        public void OldSettingsFile_LoadsWithNewDefaults()
        {
            var json = "{\"EnableBalloonNotifications\":false,\"EnableToastNotifications\":true}";

            var loaded = System.Text.Json.JsonSerializer.Deserialize<ApplicationSettingsModel>(json)!;

            Assert.True(loaded.EnableGameBoostNotifications);
            Assert.True(loaded.QuietNotificationsDuringGameBoost);
            Assert.True(loaded.Clone().QuietNotificationsDuringGameBoost);
        }

        private NotificationService CreateService() =>
            new(NullLogger<NotificationService>.Instance, this.settingsService.Object, this.tray.Object, this.localization.Object, this.toast.Object);

        private void VerifyNoToast() =>
            this.toast.Verify(presenter => presenter.Show(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>()), Times.Never);

        private void VerifyNoBalloon() =>
            this.tray.Verify(t => t.ShowTrayNotification(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<NotificationType>(), It.IsAny<int>()), Times.Never);
    }
}
