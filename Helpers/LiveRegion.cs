namespace ThreadPilot.Helpers
{
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Automation.Peers;
    using System.Windows.Threading;

    /// <summary>
    /// Makes screen readers announce an element when the bound value changes. LiveSetting alone does nothing in WPF:
    /// the app has to raise the event itself.
    /// </summary>
    public static class LiveRegion
    {
        public static readonly DependencyProperty AnnounceProperty = DependencyProperty.RegisterAttached(
            "Announce",
            typeof(object),
            typeof(LiveRegion),
            new PropertyMetadata(null, OnAnnounceChanged));

        public static object? GetAnnounce(DependencyObject element) => element.GetValue(AnnounceProperty);

        public static void SetAnnounce(DependencyObject element, object? value) => element.SetValue(AnnounceProperty, value);

        private static void OnAnnounceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement element)
            {
                return;
            }

            AutomationProperties.SetLiveSetting(element, AutomationLiveSetting.Polite);

            // After the text and visibility bindings of the same change have settled.
            element.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (element.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                {
                    UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                }
            });
        }
    }
}
