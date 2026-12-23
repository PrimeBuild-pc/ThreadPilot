namespace ThreadPilot.Views
{
    using System.Windows.Controls;
    using ThreadPilot.ViewModels;

    public partial class PerformanceView : System.Windows.Controls.UserControl
    {
        public PerformanceView()
        {
            this.InitializeComponent();
        }

        private async void CompareCaptures(object sender, System.Windows.RoutedEventArgs e)
        {
            var dialog = new CaptureComparisonWindow { Owner = System.Windows.Window.GetWindow(this) };
            dialog.DataContext = this.DataContext;
            dialog.ShowDialog();
            if (dialog.RuleTarget is string game && dialog.Owner is MainWindow main)
                await main.ReviewGameRulesAsync(game);
            else if (dialog.InterruptsRequested && dialog.Owner is MainWindow window)
                await window.OpenInterruptsAsync();
        }

        public PerformanceView(PerformanceViewModel viewModel)
            : this()
        {
            this.DataContext = viewModel;
        }
    }
}

