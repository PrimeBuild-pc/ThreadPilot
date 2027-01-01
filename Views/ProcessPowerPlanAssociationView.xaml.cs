namespace ThreadPilot.Views
{
    using System;
    using System.Collections.Generic;
    using System.ComponentModel;
    using System.Linq;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Media;
    using System.Windows.Threading;
    using ThreadPilot.Models;
    using ThreadPilot.ViewModels;
    using WpfButton = System.Windows.Controls.Button;
    using WpfTextBox = System.Windows.Controls.TextBox;
    using WpfUserControl = System.Windows.Controls.UserControl;

    /// <summary>
    /// What the rules table needs beyond bindings: the columns of a narrow window, the group names over the core strip,
    /// the highlighted column, reordering by drag and keyboard, and the row that adds a rule.
    /// </summary>
    public partial class ProcessPowerPlanAssociationView : WpfUserControl
    {
        private const double NarrowWidth = 900;

        // Below this width for each logical processor the numbers of the core editor do not show.
        private const double NumberCellWidth = 14;

        private ProcessPowerPlanAssociationViewModel? viewModel;
        private RuleRowViewModel? dragged;
        private int dropIndex = -1;

        public ProcessPowerPlanAssociationView()
        {
            this.InitializeComponent();
            DependencyPropertyDescriptor.FromProperty(CoreStrip.HighlightedCoreProperty, typeof(CoreStrip))
                .AddValueChanged(this.Ruler, (_, _) => this.ShowColumn());
            this.DataContextChanged += this.OnDataContextChanged;
            this.SizeChanged += (_, e) => this.FitColumns(e.NewSize.Width);
        }

        internal static int MoveStep(bool onName, ModifierKeys modifiers, Key key, int position) =>
            onName && modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down && position > 0 ? key == Key.Up ? -1 : 1 : 0;

        /// <summary>Whether this is inside a popup or an open list, which Escape closes before the row.</summary>
        internal static bool IsInSomethingOpen(DependencyObject source)
        {
            for (DependencyObject? node = source; node != null;
                node = LogicalTreeHelper.GetParent(node) ?? (node is Visual ? VisualTreeHelper.GetParent(node) : null))
            {
                if (node is System.Windows.Controls.Primitives.Popup or ComboBox { IsDropDownOpen: true })
                {
                    return true;
                }
            }

            return false;
        }

        private static T? Find<T>(DependencyObject root, Func<T, bool> wanted)
            where T : DependencyObject
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is T match && wanted(match))
                {
                    return match;
                }

                if (Find(child, wanted) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        private static RuleRowViewModel? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as RuleRowViewModel;

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (this.viewModel != null)
            {
                this.viewModel.RowRequested -= this.OnRowRequested;
                this.viewModel.PropertyChanged -= this.OnViewModelChanged;
            }

            this.viewModel = e.NewValue as ProcessPowerPlanAssociationViewModel;
            if (this.viewModel != null)
            {
                this.viewModel.RowRequested += this.OnRowRequested;
                this.viewModel.PropertyChanged += this.OnViewModelChanged;
            }
        }

        private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ProcessPowerPlanAssociationViewModel.Map))
            {
                this.FitColumns(this.ActualWidth);
            }
            else if (e.PropertyName == nameof(ProcessPowerPlanAssociationViewModel.UndoText) && this.viewModel?.UndoText.Length > 0)
            {
                // A deletion ends after its reads: "Undo" takes the focus once it is on screen.
                this.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => this.UndoButton.Focus());
            }
        }

        // The row may only be drawn at the next layout pass.
        private void OnRowRequested(object? sender, RuleRowViewModel row) => this.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            this.PlanGroup.IsChecked |= this.viewModel?.PlanRows.Contains(row) == true;
            this.OwnGroup.IsChecked |= this.viewModel?.OtherRows.Contains(row) == true;
            this.UpdateLayout();
            if (this.NameButton(row) is { } button)
            {
                button.BringIntoView();
                button.Focus();
            }
        });

        private FrameworkElement? Container(RuleRowViewModel row) =>
            (this.PlanList.ItemContainerGenerator.ContainerFromItem(row)
                ?? this.OtherList.ItemContainerGenerator.ContainerFromItem(row)) as FrameworkElement;

        private WpfButton? NameButton(RuleRowViewModel row) =>
            this.Container(row) is { } container ? Find<WpfButton>(container, button => Equals(button.Tag, "name")) : null;

        private void FitColumns(double width)
        {
            if (width <= 0)
            {
                return;
            }

            var narrow = width < NarrowWidth;
            var columns = narrow ? (28d, 132d, 128d, 164d, 40d, 10d) : (32d, 168d, 144d, 196d, 40d, 14d);
            this.Resources["ColPosition"] = new GridLength(columns.Item1);
            this.Resources["ColName"] = new GridLength(columns.Item2);
            this.Resources["ColPriority"] = new GridLength(columns.Item3);
            this.Resources["ColPlan"] = new GridLength(columns.Item4);
            this.Resources["ColSwitch"] = new GridLength(columns.Item5);
            this.Resources["Gap"] = new Thickness(0, 0, columns.Item6, 0);

            // Margins and padding around the table take 52.
            var strip = width - 52 - columns.Item1 - columns.Item2 - columns.Item3 - columns.Item4 - columns.Item5 - columns.Item6;
            var below = this.viewModel?.Map is { LogicalCount: > 0 } map && strip / map.LogicalCount < NumberCellWidth;
            this.Resources["EditorRow"] = below ? 1 : 0;
            this.Resources["EditorColumn"] = below ? 1 : 2;
            this.Resources["EditorSpan"] = below ? 5 : 1;
        }

        private void Ruler_SizeChanged(object sender, SizeChangedEventArgs e) =>
            this.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, this.LabelGroups);

        // "0  P-core  15": the ends of each group where its cells are.
        private void LabelGroups()
        {
            this.GroupLabels.Children.Clear();
            if (this.Ruler.Map is not { } map)
            {
                return;
            }

            foreach (var group in map.Groups)
            {
                var indexes = group.Indexes;
                if (this.Ruler.CellBounds(indexes[0]) is not { } first || this.Ruler.CellBounds(indexes[^1]) is not { } last)
                {
                    continue;
                }

                var width = last.Right - first.Left;
                var roomy = width >= 90;
                this.AddLabel(group.Name, first.Left, width, TextAlignment.Center, "TextPrimaryBrush");
                if (roomy)
                {
                    this.AddLabel($"{indexes[0]}", first.Left, width, TextAlignment.Left, "TextSecondaryBrush");
                    this.AddLabel($"{indexes[^1]}", first.Left, width, TextAlignment.Right, "TextSecondaryBrush");
                }
            }
        }

        private void AddLabel(string text, double left, double width, TextAlignment alignment, string brush)
        {
            var label = new TextBlock
            {
                Text = text,
                Width = width,
                FontSize = 11,
                TextAlignment = alignment,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, brush);
            Canvas.SetLeft(label, left);
            this.GroupLabels.Children.Add(label);
        }

        private void ShowColumn()
        {
            var core = this.Ruler.HighlightedCore;
            if (core is not { } index || this.Ruler.CellBounds(index) is not { } cell || this.viewModel == null || !this.Ruler.IsVisible)
            {
                this.ColumnMark.Visibility = Visibility.Collapsed;
                this.Legend.SetResourceReference(TextBlock.TextProperty, "Rules_OpenPerCore");
                this.Ruler.ToolTip = null;
                return;
            }

            var left = this.Ruler.TranslatePoint(new System.Windows.Point(cell.Left, 0), this.Root).X
                - this.Scroller.TranslatePoint(default, this.Root).X;

            // A right-to-left page mirrors the x axis; the canvas over the rows does not.
            if (this.FlowDirection == System.Windows.FlowDirection.RightToLeft)
            {
                left = this.TableArea.ActualWidth - left - cell.Width;
            }

            Canvas.SetLeft(this.ColumnMark, left);
            this.ColumnMark.Width = cell.Width;
            this.ColumnMark.Height = Math.Max(this.AddRow.TranslatePoint(default, this.TableArea).Y, 0);
            this.ColumnMark.Visibility = Visibility.Visible;
            var description = this.viewModel.DescribeCore(index);
            this.Legend.Text = description;
            this.Ruler.ToolTip = description;
        }

        private void EditorStrip_Loaded(object sender, RoutedEventArgs e)
        {
            var strip = (CoreStrip)sender;
            strip.SplitRows = strip.Map is { LogicalCount: > 32 };
        }

        private void EditorStrip_CoresEdited(object? sender, IReadOnlyList<int> cores)
        {
            if (sender != null && RowOf(sender) is { } row)
            {
                row.ChooseCores(cores);
            }
        }

        private void Preset_Click(object sender, RoutedEventArgs e)
        {
            var button = (System.Windows.Controls.Primitives.ToggleButton)sender;
            if (button.DataContext is not PresetChoice preset)
            {
                return;
            }

            // The click flipped the button: it shows what the row says.
            button.IsChecked = preset.IsCurrent;
            for (DependencyObject? parent = button; parent != null; parent = VisualTreeHelper.GetParent(parent))
            {
                if ((parent as FrameworkElement)?.DataContext is RuleRowViewModel row)
                {
                    row.ChooseCores(preset.Cores);
                    button.IsChecked = preset.IsCurrent;
                    return;
                }
            }
        }

        private void SavedMasks_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not { } row || this.viewModel == null)
            {
                return;
            }

            // It opens a list: it never stays pressed.
            ((System.Windows.Controls.Primitives.ToggleButton)sender).IsChecked = false;
            var menu = new ContextMenu();
            var header = new MenuItem { IsEnabled = false };
            header.SetResourceReference(HeaderedItemsControl.HeaderProperty, "Rules_CoresFromMasks");
            menu.Items.Add(header);
            foreach (var mask in this.viewModel.AvailableCoreMasks.Where(mask => mask.IsEnabled))
            {
                var cores = mask.BoolMask.Select((on, index) => (on, index)).Where(bit => bit.on).Select(bit => bit.index).ToArray();
                var item = new MenuItem
                {
                    Header = mask.Name,
                    Icon = new CoreStrip { Map = this.viewModel.Map, Cores = cores, CompactSize = true, Width = 84 },
                    IsChecked = RuleValues.SameCores(row.Draft.Cores, cores),
                };
                item.Click += (_, _) => row.ChooseCores(cores);
                menu.Items.Add(item);
            }

            menu.Items.Add(new Separator());
            var alone = new MenuItem { IsChecked = row.Draft.Cores == null };
            alone.SetResourceReference(HeaderedItemsControl.HeaderProperty, "Rules_CoresAlone");
            alone.Click += (_, _) => row.Edit(values => values with { Cores = null });
            menu.Items.Add(alone);
            this.Show(menu, (FrameworkElement)sender);
        }

        private void OpenPrograms_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not { } row || this.viewModel == null)
            {
                return;
            }

            var menu = new ContextMenu { MaxHeight = 360 };
            foreach (var process in this.viewModel.OpenPrograms())
            {
                var item = new MenuItem { Header = process.Name.Replace("_", "__", StringComparison.Ordinal), ToolTip = process.ExecutablePath };
                item.Click += (_, _) => row.Edit(values => values with { Name = process.Name, Path = process.ExecutablePath ?? string.Empty });
                menu.Items.Add(item);
            }

            this.Show(menu, (FrameworkElement)sender);
        }

        private void Show(ContextMenu menu, FrameworkElement target)
        {
            menu.PlacementTarget = target;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.FlowDirection = this.FlowDirection;
            menu.IsOpen = true;
        }

        private void Row_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (RowOf(sender) is { IsOpen: false } row)
            {
                this.viewModel?.ToggleOpenCommand.Execute(row);
            }
        }

        private void ClearPath_Click(object sender, RoutedEventArgs e) => RowOf(sender)?.ClearPath();

        private void Row_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var element = (FrameworkElement)sender;
            if (e.OriginalSource is WpfTextBox || RowOf(sender) is not { } row || element.ContextMenu is not { } menu || this.viewModel is not { } page)
            {
                return;
            }

            menu.Items.Clear();
            if (row.Position > 0)
            {
                menu.Items.Add(this.Item("Rules_MoveUp", page.MoveUpCommand, row, "Alt+↑", row.Position > 1));
                menu.Items.Add(this.Item("Rules_MoveDown", page.MoveDownCommand, row, "Alt+↓", row.Position < page.PlanRows.Count));
                menu.Items.Add(this.Item("Rules_MoveTop", page.MoveToTopCommand, row, null, row.Position > 1));
                menu.Items.Add(new Separator());
            }

            menu.Items.Add(this.Item("Rules_Delete", page.DeleteRowCommand, row, "Del", true));
        }

        private MenuItem Item(string key, ICommand command, RuleRowViewModel row, string? gesture, bool enabled)
        {
            var item = new MenuItem { Command = command, CommandParameter = row, InputGestureText = gesture ?? string.Empty, IsEnabled = enabled };
            item.SetResourceReference(HeaderedItemsControl.HeaderProperty, key);
            return item;
        }

        private void Row_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (RowOf(sender) is not { } row || this.viewModel is not { } page)
            {
                return;
            }

            var onName = e.OriginalSource is WpfButton button && Equals(button.Tag, "name");
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var step = MoveStep(onName, Keyboard.Modifiers, key, row.Position);
            if (step != 0)
            {
                (step < 0 ? page.MoveUpCommand : page.MoveDownCommand).Execute(row);
                this.FocusName(row);
            }
            else if (onName && key is Key.Up or Key.Down)
            {
                var rows = page.Rows.ToList();
                var next = rows.IndexOf(row) + (key == Key.Down ? 1 : -1);
                if (next >= 0 && next < rows.Count)
                {
                    this.NameButton(rows[next])?.Focus();
                }
            }
            else if (onName && key == Key.Delete)
            {
                page.DeleteRowCommand.Execute(row);
            }
            else if (key == Key.Escape && row.IsOpen && !(e.OriginalSource is DependencyObject source && IsInSomethingOpen(source)))
            {
                page.ToggleOpenCommand.Execute(row);
                this.FocusName(row);
            }
            else
            {
                return;
            }

            e.Handled = true;
        }

        // Moving a row builds it again: its focus is given back once it is there.
        private void FocusName(RuleRowViewModel row) =>
            this.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => this.NameButton(row)?.Focus());

        // A popup does not take the keyboard by itself: without this, Escape would close the row instead.
        private void ColorPopup_Opened(object? sender, EventArgs e)
        {
            if (sender is System.Windows.Controls.Primitives.Popup { Child: UIElement content })
            {
                this.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
            }
        }

        // A popup does not close on Escape by itself.
        private void ColorPopup_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
            {
                return;
            }

            for (DependencyObject? node = (DependencyObject)sender; node != null; node = LogicalTreeHelper.GetParent(node))
            {
                if (node is System.Windows.Controls.Primitives.Popup popup)
                {
                    popup.IsOpen = false;
                    (popup.PlacementTarget as IInputElement)?.Focus();
                    e.Handled = true;
                    return;
                }
            }
        }

        private void Grip_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (RowOf(sender) is { Position: > 0 } row && ((UIElement)sender).CaptureMouse())
            {
                this.dragged = row;
                this.dropIndex = -1;
                e.Handled = true;
            }
        }

        private void Grip_MouseMove(object sender, MouseEventArgs e)
        {
            if (this.dragged == null || this.viewModel == null)
            {
                return;
            }

            var at = e.GetPosition(this.TableArea);
            var line = 0d;
            this.dropIndex = 0;
            foreach (var row in this.viewModel.PlanRows)
            {
                if (this.Container(row) is not { } container)
                {
                    continue;
                }

                var top = container.TranslatePoint(default, this.TableArea).Y;
                if (this.dropIndex == 0)
                {
                    line = top;
                }

                if (at.Y < top + (container.ActualHeight / 2))
                {
                    line = top;
                    break;
                }

                this.dropIndex++;
                line = top + container.ActualHeight;
            }

            Canvas.SetTop(this.DropLine, line - 1);
            this.DropLine.Width = this.TableArea.ActualWidth;
            this.DropLine.Visibility = Visibility.Visible;
        }

        private void Grip_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (this.dragged is { } row && this.viewModel is { } page && this.dropIndex >= 0)
            {
                // The place is counted with the dragged row still where it was.
                var from = page.PlanRows.IndexOf(row);
                _ = page.MoveToAsync(row, this.dropIndex > from ? this.dropIndex - 1 : this.dropIndex);
                e.Handled = true;
            }

            ((UIElement)sender).ReleaseMouseCapture();
        }

        private void Grip_LostCapture(object sender, MouseEventArgs e)
        {
            this.dragged = null;
            this.DropLine.Visibility = Visibility.Collapsed;
        }

        private void Monitoring_Click(object sender, RoutedEventArgs e)
        {
            var wanted = this.MonitoringSwitch.IsChecked == true;
            this.MonitoringSwitch.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, this.viewModel?.IsServiceRunning == true);
            (wanted ? this.viewModel?.StartMonitoringCommand : this.viewModel?.StopMonitoringCommand)?.Execute(null);
        }

        private void NewRule_Click(object sender, RoutedEventArgs e)
        {
            this.AddRow.BringIntoView();
            if (this.AddBox.IsKeyboardFocusWithin)
            {
                this.ShowSuggestions();
            }

            this.AddBox.Focus();
        }

        private void AddBox_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => this.ShowSuggestions();

        private void AddBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (this.AddBox.IsKeyboardFocusWithin)
            {
                this.ShowSuggestions();
            }
        }

        // Closes once the focus has settled outside the box and its list.
        private void AddBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => this.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!this.AddBox.IsKeyboardFocusWithin && !this.SuggestionList.IsKeyboardFocusWithin)
            {
                this.Suggestions.IsOpen = false;
            }
        });

        private void ShowSuggestions()
        {
            if (this.viewModel is not { } page)
            {
                return;
            }

            var typed = this.AddBox.Text.Trim();
            this.SuggestionList.Items.Clear();
            foreach (var process in page.Suggestions(typed).Take(50))
            {
                this.SuggestionList.Items.Add(new ListBoxItem { Content = process.Name, Tag = process, ToolTip = process.ExecutablePath });
            }

            if (typed.Length > 0)
            {
                var create = new ListBoxItem { Tag = typed };
                create.Content = string.Format(this.TryFindResource("Rules_CreateFor") as string ?? "Create the rule for \"{0}\"", typed);
                this.SuggestionList.Items.Add(create);
            }

            if (!page.Rows.Any(row => row.IsAllGames))
            {
                var games = new ListBoxItem { Tag = page.AddAllGamesRuleCommand };
                games.SetResourceReference(ContentControl.ContentProperty, "Rules_AllGames");
                this.SuggestionList.Items.Add(games);
            }

            this.Suggestions.FlowDirection = this.FlowDirection;
            this.Suggestions.IsOpen = this.SuggestionList.Items.Count > 0;
        }

        private void Choose(object? choice)
        {
            this.Suggestions.IsOpen = false;
            this.AddBox.Clear();
            this.Suggestions.IsOpen = false;
            switch (choice)
            {
                case ProcessModel process:
                    this.viewModel?.UseProcessCommand.Execute(process);
                    break;
                case string name:
                    this.viewModel?.AddProgram(name, string.Empty);
                    break;
                case ICommand command:
                    command.Execute(null);
                    break;
            }
        }

        private void AddBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down && this.Suggestions.IsOpen && this.SuggestionList.Items.Count > 0)
            {
                ((ListBoxItem)this.SuggestionList.Items[0]).Focus();
            }
            else if (e.Key == Key.Enter && this.AddBox.Text.Trim().Length > 0)
            {
                this.Choose(this.AddBox.Text.Trim());
            }
            else if (e.Key == Key.Escape)
            {
                this.Suggestions.IsOpen = false;
            }
            else
            {
                return;
            }

            e.Handled = true;
        }

        private void SuggestionList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.OriginalSource is ListBoxItem item)
            {
                this.Choose(item.Tag);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                this.AddBox.Focus();
                this.Suggestions.IsOpen = false;
                e.Handled = true;
            }
        }

        private void SuggestionList_Click(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(this.SuggestionList, (DependencyObject)e.OriginalSource) is ListBoxItem item)
            {
                this.Choose(item.Tag);
                e.Handled = true;
            }
        }
    }
}
