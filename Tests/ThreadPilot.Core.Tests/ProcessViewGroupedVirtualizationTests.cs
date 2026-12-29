namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
    using System.IO;
    using System.Windows.Automation.Peers;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Data;
    using System.Windows.Markup;
    using System.Windows.Media;
    using System.Windows.Threading;
    using System.Xml.Linq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    // PR #268 crashed at startup (NullReferenceException in VirtualizingStackPanel.InsertContainer, from empty
    // groups), and with item scrolling its layout could requeue itself forever. Both freeze or kill the app.
    [Collection("ProcessGroups")]
    public class ProcessViewGroupedVirtualizationTests
    {
        private static string stage = "start";
        private static int layouts;
        private static int operations;

        [Fact]
        public void GroupedList_SurvivesRefreshesSortingAndCollapsing()
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                // As in the app: without it, async code started by a layout resumes on the thread pool.
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
                {
                    failure ??= e.Exception;
                    e.Handled = true;
                };
                Dispatcher.CurrentDispatcher.Hooks.OperationCompleted += (_, _) => Interlocked.Increment(ref operations);
                try
                {
                    RunScenarios(() => failure);
                    RunRandomChanges(() => failure);
                }
                catch (Exception ex)
                {
                    failure ??= ex;
                }
                finally
                {
                    foreach (var group in ProcessGroup.All)
                    {
                        group.IsExpanded = true;
                    }
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();

            // A layout loop would freeze the app instead of crashing it: fail when a step stops finishing.
            var last = stage;
            var stuck = 0;
            while (!thread.Join(TimeSpan.FromSeconds(1)))
            {
                stuck = ReferenceEquals(last, stage) ? stuck + 1 : 0;
                last = stage;
                if (stuck == 15)
                {
                    var before = Volatile.Read(ref layouts);
                    var done = Volatile.Read(ref operations);
                    Thread.Sleep(2000);
                    Assert.Fail($"Stuck for 17 s at '{last}', {Volatile.Read(ref layouts) - before} layout passes and {Volatile.Read(ref operations) - done} dispatcher operations in the last 2 s");
                }
            }

            Assert.True(failure == null, failure?.ToString());
        }

        // Without the rows presenter as GroupStyle.Panel the grid never learns its width: a star column set
        // before the rows arrive (no selection, as at every start) left Name and ID at the 20 px minimum.
        [Fact]
        public void GroupedList_ColumnsKeepTheirWidthsAndPriorityFillsTheGrid()
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                try
                {
                    CheckColumnWidths();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The layout never finished.");
            Assert.Null(failure);
        }

        private static IEnumerable<string> GroupNames(AutomationPeer peer)
        {
            if (peer.GetAutomationControlType() == AutomationControlType.Group)
            {
                yield return peer.GetName();
                yield break;
            }

            foreach (var name in (peer.GetChildren() ?? []).SelectMany(GroupNames))
            {
                yield return name;
            }
        }

        [Fact]
        public void RuleSource_IsReadByItsLabel() =>
            Assert.Equal("All CPUs", new ViewModels.RuleSource("All CPUs", true, new CoreMask()).ToString());

        private static void CheckColumnWidths()
        {
            var grid = LoadGrid();
            // The test has no language files: the key itself stands for the localized title.
            foreach (var key in new[] { "ProcessView_GroupApps", "ProcessView_GroupBackground", "ProcessView_GroupWindows" })
            {
                grid.Resources[key] = key;
            }

            ThreadPilot.Views.ProcessView.KeepHeaderSortLive(grid);
            ThreadPilot.Views.ProcessView.GroupProcesses(grid);
            var processes = new ObservableCollection<ProcessModel>();
            grid.ItemsSource = processes;
            var name = grid.Columns[0];
            var id = grid.Columns[1];
            // Window title, has window, network, disk.
            var optional = new[] { grid.Columns[2], grid.Columns[3], grid.Columns[6], grid.Columns[7] };
            var priority = grid.Columns[^1];
            foreach (var column in optional)
            {
                column.Visibility = Visibility.Collapsed;
            }

            // What ProcessView.ArrangeDetails does: star without a selection, fixed beside the details panel.
            void Select(bool selected) =>
                priority.Width = selected ? new DataGridLength(120) : new DataGridLength(1, DataGridLengthUnitType.Star);

            Select(false);
            var window = new Window { Content = grid, Width = 1600, Height = 900, Left = -10000, ShowActivated = false, ShowInTaskbar = false };
            void Check(string step, double nameWidth = 184, bool fills = true)
            {
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(Math.Abs(name.ActualWidth - nameWidth) < 1, $"{step}: Name is {name.ActualWidth}");
                Assert.True(Math.Abs(id.ActualWidth - 70) < 1, $"{step}: ID is {id.ActualWidth}");
                if (fills)
                {
                    var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).Sum(c => c.ActualWidth);
                    var viewport = Descendants<ScrollViewer>(grid).First().ViewportWidth;
                    Assert.True(Math.Abs(columns - viewport) < 1, $"{step}: columns take {columns} of {viewport}");
                }
            }

            window.Show();
            Check("empty list");
            ProcessListDeltaUpdater.SyncInPlace(processes, Enumerable.Range(1, 200)
                .Select(i => new ProcessModel { ProcessId = i, Name = $"process {i}", HasVisibleWindow = i < 4 }).ToList());
            Check("rows arrive");
            var names = GroupNames(UIElementAutomationPeer.CreatePeerForElement(grid)).ToList();
            Assert.Equal(["ProcessView_GroupApps (3)", "ProcessView_GroupBackground (197)"], names);
            Select(true);
            Check("selected", fills: false);
            Select(false);
            Check("deselected");
            window.Width = 900;
            Check("narrower");
            window.Width = 1900;
            Check("wider");
            // One at a time: a small screen (CI) caps the window, and all of them together would not fit.
            foreach (var column in optional)
            {
                foreach (var visibility in new[] { Visibility.Visible, Visibility.Collapsed })
                {
                    column.Visibility = visibility;
                    Check($"optional column {visibility}");
                }
            }

            name.Width = 300; // what dragging the header edge does
            Check("dragged", 300);
            Select(true);
            Select(false);
            window.Width = 1400;
            Check("dragged, then selection and resize", 300);
            window.Close();
        }

        private static void RunScenarios(Func<Exception?> failure)
        {
            var grid = LoadGrid();
            grid.LayoutUpdated += (_, _) => Interlocked.Increment(ref layouts);
            ThreadPilot.Views.ProcessView.KeepHeaderSortLive(grid);
            ThreadPilot.Views.ProcessView.GroupProcesses(grid);
            var processes = new ObservableCollection<ProcessModel>();
            grid.ItemsSource = processes;
            var window = new Window { Content = grid, Width = 900, Height = 600, Left = -10000, ShowInTaskbar = false, ShowActivated = false };

            void Step(string name, Action action, params ProcessListGroup[] headers)
            {
                stage = name;
                action();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(failure() == null, $"{name}: {failure()}");
                Assert.Equal(
                    headers,
                    grid.Items.Groups?.Cast<CollectionViewGroup>().Where(g => g.ItemCount > 0).Select(g => ((ProcessGroup)g.Name).Kind).ToArray() ?? []);
            }

            var app = new ProcessModel { ProcessId = 1, Name = "app", HasVisibleWindow = true };
            var background = Enumerable.Range(2, 200).Select(i => new ProcessModel { ProcessId = i, Name = $"b{i}" }).ToList();
            var windows = new ProcessModel { ProcessId = 999, Name = "w", Classification = ProcessClassification.System };

            Step("empty list", window.Show);
            Step("one group empty", () => ProcessListDeltaUpdater.SyncInPlace(processes, [.. background, app]), ProcessListGroup.Apps, ProcessListGroup.Background);
            Assert.InRange(Descendants<DataGridRow>(grid).Count(), 1, 80); // virtualized, not all 201
            Step("all groups", () => processes.Add(windows), ProcessListGroup.Apps, ProcessListGroup.Background, ProcessListGroup.Windows);
            Step("collapsed group", () => ProcessGroup.Background.IsExpanded = false, ProcessListGroup.Apps, ProcessListGroup.Background, ProcessListGroup.Windows);
            Step("move into the closed group", () => app.HasVisibleWindow = false, ProcessListGroup.Background, ProcessListGroup.Windows);
            Step("move out of the closed group", () => background[0].HasVisibleWindow = true, ProcessListGroup.Apps, ProcessListGroup.Background, ProcessListGroup.Windows);
            Step("reopen", () => ProcessGroup.Background.IsExpanded = true, ProcessListGroup.Apps, ProcessListGroup.Background, ProcessListGroup.Windows);
            Step("cleared", processes.Clear);
            Step("refilled", () => ProcessListDeltaUpdater.SyncInPlace(processes, [windows, app]), ProcessListGroup.Background, ProcessListGroup.Windows);
            window.Close();
        }

        // 600 reproducible changes. This seed and these closed groups are the ones that looped with item scrolling.
        private static void RunRandomChanges(Func<Exception?> failure)
        {
            var random = new Random(7);
            ProcessGroup.Apps.IsExpanded = false;
            ProcessGroup.Background.IsExpanded = true;
            ProcessGroup.Windows.IsExpanded = false;

            var nextId = 1;
            ProcessModel Create()
            {
                var id = nextId++;
                return new ProcessModel
                {
                    ProcessId = id,
                    Name = $"p{random.Next(1000)}",
                    CpuUsage = random.Next(100),
                    MemoryUsage = random.Next(100000),
                    HasVisibleWindow = random.Next(8) == 0,
                    ExecutablePath = random.Next(3) == 0 ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\a.exe" : "C:\\a.exe",
                };
            }

            var grid = LoadGrid();
            grid.LayoutUpdated += (_, _) => Interlocked.Increment(ref layouts);
            ThreadPilot.Views.ProcessView.KeepHeaderSortLive(grid);
            ThreadPilot.Views.ProcessView.GroupProcesses(grid);
            var processes = new ObservableCollection<ProcessModel>();
            grid.ItemsSource = processes;
            var window = new Window { Content = grid, Width = 900, Height = 600, Left = -10000, ShowInTaskbar = false, ShowActivated = false };
            stage = "random changes, show";
            window.Show();

            void Pump() => window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            var model = Enumerable.Range(0, 400).Select(_ => Create()).ToList();
            ProcessListDeltaUpdater.SyncInPlace(processes, model.Take(50).ToList());
            Pump();
            ProcessListDeltaUpdater.SyncInPlace(processes, model);
            Pump();

            var log = new Queue<string>();
            for (var step = 0; step < 600 && failure() == null; step++)
            {
                var action = random.Next(10);
                stage = $"step {step}, action {action}";
                log.Enqueue($"{step}:{action}");
                if (log.Count > 8)
                {
                    log.Dequeue();
                }

                try
                {
                    switch (action)
                    {
                        case 0:
                            for (var i = random.Next(1, 30); i > 0; i--)
                            {
                                model.Insert(random.Next(model.Count + 1), Create());
                            }

                            ProcessListDeltaUpdater.SyncInPlace(processes, model);
                            break;
                        case 1:
                            for (var i = random.Next(1, 30); i > 0 && model.Count > 0; i--)
                            {
                                model.RemoveAt(random.Next(model.Count));
                            }

                            ProcessListDeltaUpdater.SyncInPlace(processes, model);
                            break;
                        case 2:
                            foreach (var p in model.Where(_ => random.Next(20) == 0))
                            {
                                p.HasVisibleWindow = !p.HasVisibleWindow;
                            }

                            break;
                        case 3:
                            foreach (var p in model.Where(_ => random.Next(3) == 0))
                            {
                                p.CpuUsage = random.Next(100);
                                p.MemoryUsage = random.Next(100000);
                            }

                            break;
                        case 4:
                            model = model.OrderBy(_ => random.Next(10)).ToList();
                            ProcessListDeltaUpdater.SyncInPlace(processes, model);
                            break;
                        case 5:
                            var group = ProcessGroup.All[random.Next(3)];
                            group.IsExpanded = !group.IsExpanded;
                            break;
                        case 6:
                            grid.Items.SortDescriptions.Clear();
                            grid.Items.SortDescriptions.Add(new System.ComponentModel.SortDescription(
                                random.Next(2) == 0 ? "CpuUsage" : "Name",
                                System.ComponentModel.ListSortDirection.Descending));
                            break;
                        case 7:
                            if (grid.Items.Count > 0)
                            {
                                grid.ScrollIntoView(grid.Items[random.Next(grid.Items.Count)]);
                            }

                            break;
                        case 8:
                            if (grid.Items.Count > 0)
                            {
                                grid.SelectedItem = grid.Items[random.Next(grid.Items.Count)];
                            }

                            break;
                        default:
                            window.Height = random.Next(150, 900);
                            break;
                    }

                    // Sometimes two changes land in the same layout pass, as with a busy refresh.
                    if (random.Next(3) != 0)
                    {
                        Pump();
                    }
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"steps {string.Join(" ", log)}", ex);
                }

                if (failure() is { } first)
                {
                    throw new InvalidOperationException($"steps {string.Join(" ", log)}", first);
                }
            }

            window.Close();
        }

        private static IEnumerable<T> Descendants<T>(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match)
                {
                    yield return match;
                }

                foreach (var nested in Descendants<T>(child))
                {
                    yield return nested;
                }
            }
        }

        // The grid as ProcessView.xaml declares it, without the menus and handlers that need the app's services.
        private static DataGrid LoadGrid()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views", "ProcessView.xaml");
            XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var document = XDocument.Load(path);
            var grid = new XElement(document.Descendants(ui + "DataGrid").Single(e => (string?)e.Attribute(x + "Name") == "ProcessList"));
            foreach (var name in new[] { x + "Name", "ItemsSource", "SelectedItem", "SelectionChanged" })
            {
                grid.Attribute(name)?.Remove();
            }

            grid.Elements(ui + "DataGrid.RowStyle").Remove();
            grid.Element(ui + "DataGrid.ContextMenu")?.Remove();
            foreach (var element in grid.Element(ui + "DataGrid.Columns")!.Elements())
            {
                element.Attribute("Visibility")?.Remove();
                element.Attribute("CellStyle")?.Remove();
                element.Attribute(x + "Name")?.Remove();
            }

            var resources = new XElement(
                ui + "DataGrid.Resources",
                document.Root!.Element(ui + "UserControl.Resources")!.Elements().Where(e =>
                    (string?)e.Attribute(x + "Key") is "ProcessGroupHeaderStyle" or "BytesToMbConverter" or "CpuUsageDisplayConverter"
                        or "IoRateConverter" or "IoRateTextStyle" or "NetworkCellTemplate" or "DiskCellTemplate"));
            grid.AddFirst(resources);
            foreach (var declaration in document.Root.Attributes().Where(a => a.IsNamespaceDeclaration))
            {
                var value = declaration.Value;
                if (value.StartsWith("clr-namespace:ThreadPilot", StringComparison.Ordinal))
                {
                    value += ";assembly=ThreadPilot";
                }

                grid.SetAttributeValue(declaration.Name, value);
            }

            // The app's own elements must use the same assembly-qualified namespace as the declarations above,
            // or they are written with a default namespace that their bindings cannot resolve.
            foreach (var element in grid.Descendants().Where(e => e.Name.NamespaceName.StartsWith("clr-namespace:ThreadPilot", StringComparison.Ordinal)))
            {
                element.Name = XName.Get(element.Name.LocalName, element.Name.NamespaceName + ";assembly=ThreadPilot");
            }

            // XamlReader only finds the ui: types once their assembly is loaded.
            _ = typeof(Wpf.Ui.Controls.SymbolIcon).Assembly;
            var text = grid.ToString();
            foreach (var name in new[] { "Converters", "Helpers", "Models" })
            {
                text = text.Replace($"\"clr-namespace:ThreadPilot.{name}\"", $"\"clr-namespace:ThreadPilot.{name};assembly=ThreadPilot\"");
            }

            // XamlReader, unlike the compiled view, cannot resolve the chevron setter. It only swaps the icon.
            text = System.Text.RegularExpressions.Regex.Replace(text, "<Setter TargetName=\"Chevron\"[^>]*/>", string.Empty);
            return (DataGrid)XamlReader.Parse(text);
        }
    }
}
