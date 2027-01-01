namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
    using System.Reflection;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Controls.Primitives;
    using System.Windows.Markup;
    using System.Windows.Media;
    using System.Xml.Linq;
    using ThreadPilot.Models;

    [Collection("ProcessGroups")]
    public sealed class ProcessViewSortingTests
    {
        [Fact]
        public void HeaderClick_SortsEveryColumn_AndKeepsSortingAsValuesChange()
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Run();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.True(failure == null, failure?.ToString());
        }

        private static void Run()
        {
            var grid = LoadGrid();
            ThreadPilot.Views.ProcessView.KeepHeaderSortLive(grid);
            var processes = new ObservableCollection<ProcessModel>
            {
                new() { Name = "b", ProcessId = 2, MemoryUsage = 300, CpuUsage = 1 },
                new() { Name = "c", ProcessId = 3, MemoryUsage = 100, CpuUsage = 3 },
                new() { Name = "a", ProcessId = 1, MemoryUsage = 200, CpuUsage = 2 },
            };
            grid.ItemsSource = processes;
            var window = new Window { Content = grid, Width = 1200, Height = 400, Left = -10000, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            window.UpdateLayout();
            string Order() => string.Concat(grid.Items.OfType<ProcessModel>().Select(p => p.Name));
            void Click(string column)
            {
                var header = Descendants(grid).OfType<DataGridColumnHeader>().Single(h => h.Column?.SortMemberPath == column);
                typeof(DataGridColumnHeader).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(header, null);
                window.UpdateLayout();
            }

            Click("Name");
            Assert.Equal("abc", Order());
            Click("ProcessId");
            Assert.Equal("abc", Order());
            Click("CpuUsage");
            Assert.Equal("bac", Order());
            Click("MemoryUsage");
            Assert.Equal("cab", Order());

            // What a periodic refresh does: the same object gets a new value.
            processes.Single(p => p.Name == "c").MemoryUsage = 400;
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal("abc", Order());

            Click("MemoryUsage");
            Assert.Equal("cba", Order());

            // A "Sort by" choice drops the header sort, so the order the list is filled in shows again (#244).
            ThreadPilot.Views.ProcessView.ClearHeaderSort(grid);
            window.UpdateLayout();
            Assert.Equal("bca", Order());
            Assert.All(grid.Columns, column => Assert.Null(column.SortDirection));
            Click("MemoryUsage");
            Click("MemoryUsage");
            Assert.Equal("cba", Order());

            // Grouped (#259): the header sort holds inside each group, and a closed group stays closed.
            grid.CanUserAddRows = false;
            ThreadPilot.Views.ProcessView.GroupProcesses(grid);
            processes.Single(p => p.Name == "b").HasVisibleWindow = true;
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal("bca", Order());
            Assert.Equal(
                new object[] { ProcessGroup.Apps, ProcessGroup.Background },
                grid.Items.Groups.Cast<System.Windows.Data.CollectionViewGroup>().Where(g => g.ItemCount > 0).Select(g => g.Name).ToArray());
            ProcessGroup.Background.IsExpanded = false;
            processes.Single(p => p.Name == "a").HasVisibleWindow = true;
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.False(ProcessGroup.Background.IsExpanded);
            Assert.Equal("bac", Order());
            ProcessGroup.Background.IsExpanded = true;
            window.Close();
        }

        // The columns exactly as ProcessView.xaml declares them; the rest of the view needs the app's services.
        private static DataGrid LoadGrid()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views", "ProcessView.xaml");
            XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            var columns = XDocument.Load(path).Descendants(ui + "DataGrid.Columns").Single();
            foreach (var column in columns.Elements())
            {
                column.Attribute("Visibility")?.Remove();
                column.Attribute("CellStyle")?.Remove();
                column.Attribute("CellTemplate")?.Remove(); // lives in the view resources; sorting does not need it
                column.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Remove();
            }

            var xaml =
                "<DataGrid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' " +
                "xmlns:helpers='clr-namespace:ThreadPilot.Helpers;assembly=ThreadPilot' " +
                "xmlns:converters='clr-namespace:ThreadPilot.Converters;assembly=ThreadPilot' " +
                "xmlns:c='clr-namespace:ThreadPilot.Converters;assembly=ThreadPilot' AutoGenerateColumns='False' CanUserSortColumns='True'>" +
                "<DataGrid.Resources><c:BytesToMbConverter x:Key='BytesToMbConverter'/><c:CpuUsageDisplayConverter x:Key='CpuUsageDisplayConverter'/></DataGrid.Resources>" +
                columns.ToString()
                    .Replace("xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"", string.Empty)
                    .Replace("clr-namespace:ThreadPilot.Helpers", "clr-namespace:ThreadPilot.Helpers;assembly=ThreadPilot") +
                "</DataGrid>";
            // The name cell uses a WPF-UI icon; its XML namespace resolves only once the assembly is loaded.
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Wpf.Ui.Controls.SymbolIcon).TypeHandle);
            return (DataGrid)XamlReader.Parse(xaml);
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var nested in Descendants(child))
                {
                    yield return nested;
                }
            }
        }
    }
}
