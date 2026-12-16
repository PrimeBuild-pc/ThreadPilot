namespace ThreadPilot.Views
{
    using System.Windows;

    public partial class MonitoringDisableDialog : Window
    {
        public MonitoringDisableDialog()
        {
            this.InitializeComponent();
            this.MouseLeftButtonDown += (_, _) => this.DragMove();
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
        }
    }
}
