namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    public sealed class NotificationRoutingPolicyTests
    {
        [Theory]
        [InlineData(false, true, ToastAvailability.Available, NotificationDelivery.None)]
        [InlineData(true, false, ToastAvailability.Available, NotificationDelivery.None)]
        [InlineData(true, true, ToastAvailability.DisabledByUser, NotificationDelivery.None)]
        [InlineData(true, true, ToastAvailability.Unavailable, NotificationDelivery.Balloon)]
        [InlineData(true, true, ToastAvailability.Available, NotificationDelivery.Toast)]
        public void Decide_OutsideGameBoost(bool isSystemEvent, bool enabled, ToastAvailability availability, NotificationDelivery expected)
        {
            var delivery = NotificationRoutingPolicy.Decide(
                isSystemEvent, NotificationType.PowerPlanChange, enabled, gameBoostActive: false, quietDuringGameBoost: true, forceSilent: false, availability);

            Assert.Equal(expected, delivery);
        }

        [Theory]
        [InlineData(NotificationType.PowerPlanChange, true, ToastAvailability.Available, NotificationDelivery.SilentToast)]
        [InlineData(NotificationType.Warning, true, ToastAvailability.Available, NotificationDelivery.SilentToast)]
        [InlineData(NotificationType.Error, true, ToastAvailability.Available, NotificationDelivery.Toast)]
        [InlineData(NotificationType.PowerPlanChange, false, ToastAvailability.Available, NotificationDelivery.Toast)]
        [InlineData(NotificationType.PowerPlanChange, true, ToastAvailability.Unavailable, NotificationDelivery.None)]
        [InlineData(NotificationType.Error, true, ToastAvailability.Unavailable, NotificationDelivery.Balloon)]
        public void Decide_DuringGameBoost(NotificationType type, bool quiet, ToastAvailability availability, NotificationDelivery expected)
        {
            var delivery = NotificationRoutingPolicy.Decide(
                isSystemEvent: true, type, systemNotificationsEnabled: true, gameBoostActive: true, quiet, forceSilent: false, availability);

            Assert.Equal(expected, delivery);
        }

        [Fact]
        public void Decide_ForceSilent_StaysSilentEvenWithoutGameBoost()
        {
            var delivery = NotificationRoutingPolicy.Decide(
                isSystemEvent: true, NotificationType.Information, systemNotificationsEnabled: true, gameBoostActive: false, quietDuringGameBoost: false, forceSilent: true, ToastAvailability.Available);

            Assert.Equal(NotificationDelivery.SilentToast, delivery);
        }
    }
}
