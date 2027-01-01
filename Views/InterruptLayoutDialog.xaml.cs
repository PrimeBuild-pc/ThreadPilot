namespace ThreadPilot.Views
{
    using System.ComponentModel;
    using System.Linq;
    using System.Windows;
    using ThreadPilot.ViewModels;

    /// <summary>Preview of the suggested interrupt layout: device, current core, new core; Apply or Cancel.</summary>
    public partial class InterruptLayoutDialog : Window
    {
        private readonly InterruptsViewModel viewModel;

        public InterruptLayoutDialog(InterruptsViewModel viewModel)
        {
            this.viewModel = viewModel;
            this.InitializeComponent();
            this.DataContext = viewModel;
            this.UpdateButtons();
            this.viewModel.MeasureCoresCommand.PropertyChanged += this.MeasureCommand_PropertyChanged;
            this.Closed += (_, _) =>
            {
                this.viewModel.MeasureCoresCommand.PropertyChanged -= this.MeasureCommand_PropertyChanged;
                this.viewModel.MeasureCoresCommand.Cancel();
            };
            this.MouseLeftButtonDown += (_, _) => this.DragMove();
        }

        /// <summary>Gets a value indicating whether the user wants the changed devices restarted right away.</summary>
        public bool RestartDevices => this.RestartBox.IsChecked == true;

        private void MeasureCommand_PropertyChanged(object? sender, PropertyChangedEventArgs e) => this.UpdateButtons();

        /// <summary>While the cores are measured the plan can still change, so Apply waits.</summary>
        private void UpdateButtons()
        {
            var measuring = this.viewModel.MeasureCoresCommand.IsRunning;
            this.ApplyButton.IsEnabled = !measuring && this.viewModel.LayoutRows.Any(row => row.WillChange);
            this.MeasureButton.Visibility = measuring ? Visibility.Collapsed : Visibility.Visible;
            this.StopButton.Visibility = measuring ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
        }
    }
}
