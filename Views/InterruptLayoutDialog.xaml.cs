namespace ThreadPilot.Views
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Windows;
    using ThreadPilot.ViewModels;

    /// <summary>Preview of the suggested interrupt layout: device, current core, new core; Apply or Cancel.</summary>
    public partial class InterruptLayoutDialog : Window
    {
        public InterruptLayoutDialog(IReadOnlyList<InterruptLayoutPreviewRow> rows)
        {
            this.InitializeComponent();
            this.Rows.ItemsSource = rows;
            this.ApplyButton.IsEnabled = rows.Any(row => row.WillChange);
            this.MouseLeftButtonDown += (_, _) => this.DragMove();
        }

        /// <summary>Gets a value indicating whether the user wants the changed devices restarted right away.</summary>
        public bool RestartDevices => this.RestartBox.IsChecked == true;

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
