namespace ThreadPilot.Views
{
    using System.Windows;
    using System.Windows.Input;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;
    using WpfUserControl = System.Windows.Controls.UserControl;

    public partial class ProcessPowerPlanAssociationView : WpfUserControl
    {
        public ProcessPowerPlanAssociationView()
        {
            this.InitializeComponent();
        }

        // A narrow table drops the columns whose values the editor next to it shows, instead of scrolling sideways.
        private void SavedRulesTable_SizeChanged(object sender, SizeChangedEventArgs e) =>
            this.ModeColumn.Visibility = this.UpdatedColumn.Visibility = VisibleFrom(640, e);

        private void AssociationsTable_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            this.RulePriorityColumn.Visibility = VisibleFrom(640, e);
            this.MaskColumn.Visibility = this.CpuPriorityColumn.Visibility = VisibleFrom(860, e);
        }

        private static Visibility VisibleFrom(double width, SizeChangedEventArgs e) =>
            e.NewSize.Width >= width ? Visibility.Visible : Visibility.Collapsed;

        private void EnabledCell_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat
                && (sender as FrameworkElement)?.DataContext is ProcessPowerPlanAssociation rule)
            {
                rule.IsEnabled = !rule.IsEnabled;
                e.Handled = true;
            }
        }

        // The button disappears with the rule: without this the keyboard focus would be lost with it.
        private void DeleteSavedRule_Click(object sender, RoutedEventArgs e) => this.SavedRulesTable.Focus();

        private void DeleteAssociation_Click(object sender, RoutedEventArgs e) => this.AssociationsTable.Focus();

        private void RunningProcesses_DropDownOpened(object? sender, System.EventArgs e)
        {
            if (this.DataContext is ProcessPowerPlanAssociationViewModel viewModel)
            {
                // The view model logs its own failures.
                TaskSafety.FireAndForget(viewModel.RefreshRunningProcessesAsync(), _ => { });
            }
        }
    }
}
