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

        public SystemTweaksView()
        {
            this.InitializeComponent();
        }
    }
}

