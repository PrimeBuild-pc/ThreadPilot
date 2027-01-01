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

        // Below ~780 px the side-by-side cards would cut their texts: two tiles per row, and one card above the other.
        private void Content_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var narrow = e.NewSize.Width < 780;
            this.SummaryTiles.Columns = narrow ? 2 : 4;
            DockPanel.SetDock(this.VerdictActions, narrow ? Dock.Bottom : Dock.Right);
            this.VerdictActions.Margin = narrow ? new Thickness(-12, 8, 0, 0) : default;
            Grid.SetColumnSpan(this.CpuLoadCard, narrow ? 3 : 1);
            Grid.SetRow(this.DriversCard, narrow ? 1 : 0);
            Grid.SetColumn(this.DriversCard, narrow ? 0 : 2);
            Grid.SetColumnSpan(this.DriversCard, narrow ? 3 : 1);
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
