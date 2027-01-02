namespace ThreadPilot.Core.Tests;

using Moq;
using ThreadPilot.Models;
using ThreadPilot.Services;

public sealed class InterruptDriftMonitorTests
{
    [Fact]
    public async Task EachDriftIsAnnouncedOnceAndNothingIsWritten()
    {
        var drift = new InterruptDrift("PCI\\X\\1", "GPU", [InterruptSetting.Msi], InterruptDriftCause.DriverUpdated, [], "a", Muted: false, Hidden: false);
        var tweaks = new Mock<IInterruptTweakService>(MockBehavior.Strict);
        tweaks.Setup(service => service.CheckDrift()).Returns([drift]);
        var sent = new List<NotificationModel>();
        var notifications = new Mock<INotificationService>();
        notifications.Setup(service => service.ShowNotificationAsync(It.IsAny<NotificationModel>()))
            .Callback<NotificationModel>(sent.Add)
            .Returns(Task.CompletedTask);
        var monitor = new InterruptDriftMonitor(tweaks.Object, notifications.Object, Mock.Of<IEnhancedLoggingService>());

        await monitor.CheckAsync();
        await monitor.CheckAsync();

        var notification = Assert.Single(sent);
        Assert.True(notification.IsSystemEvent);
        Assert.Contains("A driver update likely reset MSI on GPU.", notification.Message);

        // Dismissed or snoozed drifts are silent, a different drift is not.
        tweaks.Setup(service => service.CheckDrift()).Returns([drift with { Signature = "b", Muted = true }]);
        await monitor.CheckAsync();
        Assert.Single(sent);
        tweaks.Setup(service => service.CheckDrift()).Returns([drift with { Signature = "c" }]);
        await monitor.CheckAsync();
        Assert.Equal(2, sent.Count);
    }
}
