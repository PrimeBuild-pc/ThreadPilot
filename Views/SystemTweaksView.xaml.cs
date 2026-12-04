namespace ThreadPilot.Views
{
    using System.Windows.Controls;

    public partial class SystemTweaksView : UserControl
    {
        private async void ExportReport(object sender, System.Windows.RoutedEventArgs e)
        {
            var picker = new Microsoft.Win32.SaveFileDialog { Filter = "Text files|*.txt", FileName = "ThreadPilot-diagnostics.txt" };
            var owner = System.Windows.Window.GetWindow(this);
            if (picker.ShowDialog(owner) != true) return;
            try
            {
                using var data = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(this.ReportPreview.Text));
                await Services.AtomicFileWriter.SaveExportAsync(picker.FileName, data);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                ThreadPilot.Helpers.AppMessageBox.Show(owner, ex.Message, picker.SafeFileName);
            }
        }

        // The only popup of the Intel APO mode: what it does, then an offer to open (or install) Intel's app.
        private void IntelApoChosen(object sender, System.Windows.RoutedEventArgs e)
        {
            if (this.DataContext is not ViewModels.SystemTweaksViewModel viewModel)
            {
                return;
            }

            var text = this.TryFindResource("GameBoost_IntelApo_Dialog") as string ?? string.Empty;
            var answer = ThreadPilot.Helpers.AppMessageBox.Show(
                System.Windows.Window.GetWindow(this), text, "Intel APO", System.Windows.MessageBoxButton.YesNo);
            if (answer == System.Windows.MessageBoxResult.Yes)
            {
                viewModel.OpenIntelApoCommand.Execute(null);
            }
        }

        public SystemTweaksView()
        {
            this.InitializeComponent();
        }
    }
}

