namespace ThreadPilot.Views
{
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Input;
    using ThreadPilot.ViewModels;

    public partial class InterruptsView : UserControl
    {
        public InterruptsView()
        {
            this.InitializeComponent();
        }

        /// <summary>Scrolls to the device's card and moves the keyboard focus there; changes nothing.</summary>
        private void ShowDevice_Click(object sender, RoutedEventArgs e)
        {
            var id = (sender as FrameworkElement)?.Tag as string;
            var row = this.DeviceList.Items.OfType<InterruptDeviceRow>().FirstOrDefault(item => item.Device.InstanceId == id);
            if (row != null && this.DeviceList.ItemContainerGenerator.ContainerFromItem(row) is FrameworkElement card)
            {
                card.BringIntoView();
                card.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
        }
    }
}
