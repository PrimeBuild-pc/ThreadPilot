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

        // Below ~780 px the side-by-side cards would cut their texts: two tiles per row, and the side cards go below.
        private void Content_SizeChanged(object sender, System.Windows.SizeChangedEventArgs e)
        {
            var narrow = e.NewSize.Width < 780;
            this.MetricTiles.Columns = narrow ? 2 : 4;
            this.HotspotsCard.Margin = narrow ? new System.Windows.Thickness(0, 0, 0, 12) : new System.Windows.Thickness(0, 0, 10, 0);
            Grid.SetColumnSpan(this.HotspotsCard, narrow ? 2 : 1);
            Grid.SetRow(this.SideCards, narrow ? 1 : 0);
            Grid.SetColumn(this.SideCards, narrow ? 0 : 1);
            Grid.SetColumnSpan(this.SideCards, narrow ? 2 : 1);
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

