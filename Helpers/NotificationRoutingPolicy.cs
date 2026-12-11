namespace ThreadPilot.Helpers
{
    using ThreadPilot.Models;

    public enum NotificationDelivery
    {
        None,
        Toast,
        SilentToast,
        Balloon,
    }

    public enum ToastAvailability
    {
        Available,
        DisabledByUser,
        Unavailable,
    }

    /// <summary>
    /// Decides how a notification reaches Windows. Only automatic (background) events leave the app:
    /// actions the user just did in the window already show in its status bar.
    /// </summary>
    public static class NotificationRoutingPolicy
    {
        public static NotificationDelivery Decide(
            bool isSystemEvent,
            NotificationType type,
            bool systemNotificationsEnabled,
            bool gameBoostActive,
            bool quietDuringGameBoost,
            bool forceSilent,
            ToastAvailability availability)
        {
            if (!isSystemEvent || !systemNotificationsEnabled || availability == ToastAvailability.DisabledByUser)
            {
                return NotificationDelivery.None;
            }

            var silent = forceSilent || (gameBoostActive && quietDuringGameBoost && type != NotificationType.Error);

            if (availability == ToastAvailability.Unavailable)
            {
                // A balloon cannot stay out of the way during a game, so a silent one is not shown at all.
                return silent ? NotificationDelivery.None : NotificationDelivery.Balloon;
            }

            return silent ? NotificationDelivery.SilentToast : NotificationDelivery.Toast;
        }
    }
}
