namespace ThreadPilot.Views
{
    using System.Windows.Controls;
    using System.Windows.Input;
    using ThreadPilot.Helpers;
    using ThreadPilot.ViewModels;

    public partial class ProcessView : System.Windows.Controls.UserControl
    {
        public ProcessView()
        {
            this.InitializeComponent();
            this.DataContext = ServiceProviderExtensions.GetService<ProcessViewModel>();

            var state = Services.UiStateStore.Current;
            this.ShowPidColumn.IsChecked = state.ShowPidColumn;
            this.ShowWindowColumn.IsChecked = state.ShowWindowTitleColumn;
            this.ShowHasWindowColumn.IsChecked = state.ShowHasWindowColumn;
            System.Windows.RoutedEventHandler save = (_, _) => Services.UiStateStore.Update(s => s with
            {
                ShowPidColumn = this.ShowPidColumn.IsChecked,
                ShowWindowTitleColumn = this.ShowWindowColumn.IsChecked,
                ShowHasWindowColumn = this.ShowHasWindowColumn.IsChecked,
            });
            foreach (var item in new[] { this.ShowPidColumn, this.ShowWindowColumn, this.ShowHasWindowColumn })
            {
                item.Checked += save;
                item.Unchecked += save;
            }

            KeepHeaderSortLive(this.ProcessList);

            // The table follows its columns when one is shown, hidden or resized by the user.
            foreach (var column in this.ProcessList.Columns)
            {
                foreach (var property in new[] { DataGridColumn.ActualWidthProperty, DataGridColumn.VisibilityProperty })
                {
                    System.ComponentModel.DependencyPropertyDescriptor.FromProperty(property, typeof(DataGridColumn))
                        .AddValueChanged(column, (_, _) => this.SizeTable());
                }
            }
        }

        // The list is updated in place, so without live sorting a column sort kept the order it had when clicked.
        internal static void KeepHeaderSortLive(DataGrid grid) => grid.Items.IsLiveSorting = true;

        private const double DetailMinWidth = 400;

        private bool wideLayout;
        private double workspaceWidth;

        private void ProcessWorkspace_SizeChanged(object sender, System.Windows.SizeChangedEventArgs e)
        {
            var wide = e.NewSize.Width >= 960;
            this.wideLayout = wide;
            this.workspaceWidth = e.NewSize.Width;

            // Wide: the table is only as wide as its visible columns and the details panel takes the rest.
            // Narrow: the table fills the width (Priority stretches) and the details go below it.
            this.SizeTable();
            this.DetailColumn.Width = wide ? new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) : new System.Windows.GridLength(0);
            this.PriorityColumn.Width = wide ? new DataGridLength(120) : new DataGridLength(1, DataGridLengthUnitType.Star);
            this.SelectProcessHint.HorizontalAlignment = wide ? System.Windows.HorizontalAlignment.Center : System.Windows.HorizontalAlignment.Stretch;
            this.SelectProcessHint.VerticalAlignment = wide ? System.Windows.VerticalAlignment.Center : System.Windows.VerticalAlignment.Top;
            Grid.SetRow(this.ProcessDetails, wide ? 1 : 2);
            Grid.SetColumn(this.ProcessDetails, wide ? 1 : 0);
            this.ProcessDetails.MaxHeight = wide ? double.PositiveInfinity : Math.Max(160, e.NewSize.Height * 0.48);
            this.ProcessDetails.Padding = wide ? new System.Windows.Thickness(12, 0, 12, 0) : new System.Windows.Thickness(0, 12, 12, 0);

            // Below ~820 px the buttons would squeeze the search box to a few letters: give it its own row.
            var stacked = e.NewSize.Width < 820;
            Grid.SetRow(this.ToolbarActions, stacked ? 1 : 0);
            Grid.SetColumn(this.ToolbarActions, stacked ? 0 : 1);
            this.ToolbarActions.Margin = stacked ? new System.Windows.Thickness(-8, 8, 0, 0) : default;
        }

        // A pixel width, not Auto: an Auto column re-measured the DataGrid at infinite width on every list
        // refresh, which doubled the CPU with the window open (~2.5% -> ~5% of a core).
        private void SizeTable()
        {
            if (!this.wideLayout)
            {
                this.TableColumn.Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star);
                return;
            }

            var columns = this.ProcessList.Columns.Where(c => c.Visibility == System.Windows.Visibility.Visible).Sum(c => c.ActualWidth);
            var chrome = System.Windows.SystemParameters.VerticalScrollBarWidth + this.ProcessList.BorderThickness.Left + this.ProcessList.BorderThickness.Right + 4;
            this.TableColumn.Width = new System.Windows.GridLength(Math.Max(0, Math.Min(columns + chrome, this.workspaceWidth - DetailMinWidth)));
        }

        private void ProcessDetails_SizeChanged(object sender, System.Windows.SizeChangedEventArgs e)
        {
            // A wide details panel puts Priority and CPU cores side by side instead of stretching every picker.
            var twoColumns = this.DetailColumn.Width.IsStar && e.NewSize.Width >= 880;
            this.DetailSecondColumn.Width = twoColumns ? new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) : new System.Windows.GridLength(0);
            Grid.SetRow(this.CpuCoresCard, twoColumns ? 1 : 2);
            Grid.SetColumn(this.CpuCoresCard, twoColumns ? 1 : 0);
            this.PriorityCard.Margin = new System.Windows.Thickness(0, 0, twoColumns ? 10 : 0, 10);
        }

        private void ProcessRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not DataGridRow row)
            {
                return;
            }

            row.IsSelected = true;
            row.Focus();
        }
    }
}
