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
            this.ShowNetworkColumn.IsChecked = state.ShowNetworkColumn;
            this.ShowDiskColumn.IsChecked = state.ShowDiskColumn;
            System.Windows.RoutedEventHandler save = (_, _) => Services.UiStateStore.Update(s => s with
            {
                ShowPidColumn = this.ShowPidColumn.IsChecked,
                ShowWindowTitleColumn = this.ShowWindowColumn.IsChecked,
                ShowHasWindowColumn = this.ShowHasWindowColumn.IsChecked,
                ShowNetworkColumn = this.ShowNetworkColumn.IsChecked,
                ShowDiskColumn = this.ShowDiskColumn.IsChecked,
            });
            System.Windows.RoutedEventHandler measure = (_, _) => (this.DataContext as ProcessViewModel)?.SetIoColumns(
                this.ShowNetworkColumn.IsChecked, this.ShowDiskColumn.IsChecked);
            foreach (var item in new[] { this.ShowPidColumn, this.ShowWindowColumn, this.ShowHasWindowColumn, this.ShowNetworkColumn, this.ShowDiskColumn })
            {
                item.Checked += save;
                item.Unchecked += save;
            }

            foreach (var item in new[] { this.ShowNetworkColumn, this.ShowDiskColumn })
            {
                item.Checked += measure;
                item.Unchecked += measure;
            }

            KeepHeaderSortLive(this.ProcessList);
            GroupProcesses(this.ProcessList);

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

        // A header sort lives in the view and wins over the order the list is filled in, so it has to go
        // for a "Sort by" choice to show.
        internal static void ClearHeaderSort(DataGrid grid)
        {
            grid.Items.SortDescriptions.Clear();
            foreach (var column in grid.Columns)
            {
                column.SortDirection = null;
            }
        }

        private void SortByBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Not while the view is loading: that selection is the saved one, not a choice.
            if (((System.Windows.FrameworkElement)sender).IsKeyboardFocusWithin)
            {
                ClearHeaderSort(this.ProcessList);
            }
        }

        // CustomSort fixes the group order whatever column the rows are sorted by. Not GroupNames: those keep
        // empty groups alive, and an empty group in a virtualized grid crashes or loops its layout.
        internal static void GroupProcesses(DataGrid grid)
        {
            var groups = new System.Windows.Data.PropertyGroupDescription(
                nameof(Models.ProcessModel.ListGroup), new ProcessGroupConverter());
            groups.CustomSort = new ProcessGroupOrder();

            grid.Items.GroupDescriptions.Add(groups);
            grid.Items.LiveGroupingProperties.Add(nameof(Models.ProcessModel.ListGroup));
            grid.Items.IsLiveGrouping = true;
        }

        private sealed class ProcessGroupOrder : System.Collections.IComparer
        {
            public int Compare(object? x, object? y) => Kind(x).CompareTo(Kind(y));

            private static Models.ProcessListGroup Kind(object? group) =>
                ((Models.ProcessGroup)((System.Windows.Data.CollectionViewGroup)group!).Name).Kind;
        }

        private sealed class ProcessGroupConverter : System.Windows.Data.IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
                Models.ProcessGroup.All[(int)(Models.ProcessListGroup)value];

            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
                System.Windows.Data.Binding.DoNothing;
        }

        private const double DetailMinWidth = 400;

        private bool splitLayout;
        private System.Windows.Size workspaceSize;

        private void ProcessWorkspace_SizeChanged(object sender, System.Windows.SizeChangedEventArgs e)
        {
            this.workspaceSize = e.NewSize;
            this.ArrangeDetails();

            // Below ~900 px the buttons would squeeze the search box to a few letters: give it its own row.
            var stacked = e.NewSize.Width < 900;
            Grid.SetRow(this.ToolbarActions, stacked ? 1 : 0);
            Grid.SetColumn(this.ToolbarActions, stacked ? 0 : 1);
            this.ToolbarActions.Margin = stacked ? new System.Windows.Thickness(-8, 8, 0, 0) : default;
        }

        private void ProcessList_SelectionChanged(object sender, SelectionChangedEventArgs e) => this.ArrangeDetails();

        private void ArrangeDetails()
        {
            var wide = this.workspaceSize.Width >= 960;
            var open = this.ProcessList.SelectedItem != null;

            // The details panel exists only with a selection: beside the table when wide, below it when narrow.
            // Beside it, the table is only as wide as its visible columns; otherwise it fills the width (Priority stretches).
            this.splitLayout = wide && open;
            this.SizeTable();
            this.DetailColumn.Width = this.splitLayout ? new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) : new System.Windows.GridLength(0);
            this.PriorityColumn.Width = this.splitLayout ? new DataGridLength(120) : new DataGridLength(1, DataGridLengthUnitType.Star);
            this.ProcessDetails.Visibility = open ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            Grid.SetRow(this.ProcessDetails, wide ? 1 : 2);
            Grid.SetColumn(this.ProcessDetails, wide ? 1 : 0);
            this.ProcessDetails.MaxHeight = wide ? double.PositiveInfinity : Math.Max(160, this.workspaceSize.Height * 0.48);
            this.ProcessDetails.Padding = wide ? new System.Windows.Thickness(12, 0, 12, 0) : new System.Windows.Thickness(0, 12, 12, 0);
        }

        // A pixel width, not Auto: an Auto column re-measured the DataGrid at infinite width on every list
        // refresh, which doubled the CPU with the window open (~2.5% -> ~5% of a core).
        private void SizeTable()
        {
            if (!this.splitLayout)
            {
                this.TableColumn.Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star);
                return;
            }

            var columns = this.ProcessList.Columns.Where(c => c.Visibility == System.Windows.Visibility.Visible).Sum(c => c.ActualWidth);
            var chrome = System.Windows.SystemParameters.VerticalScrollBarWidth + this.ProcessList.BorderThickness.Left + this.ProcessList.BorderThickness.Right + 4;
            this.TableColumn.Width = new System.Windows.GridLength(Math.Max(0, Math.Min(columns + chrome, this.workspaceSize.Width - DetailMinWidth)));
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
