namespace ThreadPilot.Views
{
    using System.Windows.Controls;
    using System.Windows.Input;
    using ThreadPilot.ViewModels;

    public partial class PowerPlanView : System.Windows.Controls.UserControl
    {
        public PowerPlanView()
        {
            this.InitializeComponent();
        }

        public PowerPlanView(PowerPlanViewModel viewModel)
            : this()
        {
            this.DataContext = viewModel;
        }

        // A rule or the change from mains to battery may have changed the mode since the last periodic refresh.
        private void PowerMode_DropDownOpened(object? sender, EventArgs e) => (this.DataContext as PowerPlanViewModel)?.ReadPowerMode();

        // The wheel over the closed selector would change the power mode of the PC: scroll the page instead.
        private void PowerMode_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is ComboBox { IsDropDownOpen: false })
            {
                e.Handled = true;
                this.PageScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
            }
        }
    }
}
