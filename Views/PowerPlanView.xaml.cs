namespace ThreadPilot.Views
{
    using System;
    using System.Collections.Specialized;
    using System.Linq;
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Media;
    using ThreadPilot.Helpers;
    using ThreadPilot.ViewModels;

    public partial class PowerPlanView : System.Windows.Controls.UserControl
    {
        private const double NarrowWidth = 900;

        public PowerPlanView()
        {
            this.InitializeComponent();
            this.PageScroll.ScrollChanged += (_, _) => this.PinColumnHeader();
            this.SizeChanged += (_, e) => this.ApplyWidth(e.NewSize.Width < NarrowWidth);
            this.DataContextChanged += (_, e) =>
            {
                if (e.OldValue is PowerPlanViewModel old)
                {
                    old.Rows.CollectionChanged -= this.Rows_Changed;
                }

                if (e.NewValue is PowerPlanViewModel current)
                {
                    current.Rows.CollectionChanged += this.Rows_Changed;
                }
            };
        }

        public PowerPlanView(PowerPlanViewModel viewModel)
            : this()
        {
            this.DataContext = viewModel;
        }

        private PowerPlanViewModel? ViewModel => this.DataContext as PowerPlanViewModel;

        private void ApplyWidth(bool narrow)
        {
            this.Resources["PlanColumnRadio"] = new GridLength(narrow ? 38 : 46);
            this.Resources["PlanColumnName"] = new GridLength(narrow ? 168 : 214);
            this.Resources["PlanColumnPrograms"] = new GridLength(narrow ? 148 : 210);
            this.Resources["PlanColumnEnd"] = new GridLength(narrow ? 40 : 46);
            this.Timeline.FutureWidth = narrow ? 52 : 76;
        }

        // The column headers scroll with the page until they reach the top, then stay there.
        private void PinColumnHeader()
        {
            if (!this.ColumnHeader.IsVisible)
            {
                return;
            }

            var natural = this.ColumnHeader.TranslatePoint(default, this.Sheet).Y - this.ColumnHeaderShift.Y;
            this.ColumnHeaderShift.Y = Math.Max(0, this.PageScroll.VerticalOffset - natural);
        }

        internal static string? RuleUnderFocus(object? focused) =>
            focused is FrameworkElement { DataContext: PlanProgram program } ? program.RuleId : null;

        /// <summary>Focuses the control <paramref name="name"/> of the row at <paramref name="index"/>, or of the nearest one before it.</summary>
        internal static void FocusNear(ItemsControl rows, int index, string name)
        {
            rows.UpdateLayout();
            for (var i = Math.Min(index, rows.Items.Count - 1); i >= 0; i--)
            {
                if (rows.ItemContainerGenerator.ContainerFromIndex(i) is ContentPresenter row
                    && rows.ItemTemplate.FindName(name, row) is UIElement { IsVisible: true } control)
                {
                    control.Focus();
                    return;
                }
            }
        }

        private void FocusAfterUpdate(int index, string name) =>
            this.Dispatcher.BeginInvoke(() => FocusNear(this.PlanRows, index, name));

        // A row that leaves while asking was deleted: the focus goes to the plan that took its place.
        private void Rows_Changed(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems?[0] is PlanRow { IsAsking: true })
            {
                this.FocusAfterUpdate(e.OldStartingIndex, "Radio");
            }
        }

        private void Keep_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: PlanRow row })
            {
                this.FocusAfterUpdate(this.PlanRows.Items.IndexOf(row), "Trash");
            }
        }

        private void More_Click(object sender, RoutedEventArgs e)
        {
            if (this.ViewModel is not { } viewModel || sender is not Button { DataContext: PlanRow row } button)
            {
                return;
            }

            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var program in row.Others)
            {
                menu.Items.Add(new MenuItem
                {
                    Header = new TextBlock { Text = program.AccessibleName },
                    Command = viewModel.OpenRuleCommand,
                    CommandParameter = program,
                });
            }

            menu.IsOpen = true;
        }

        private void Program_Point(object sender, RoutedEventArgs e)
        {
            if (this.ViewModel is { } viewModel && sender is FrameworkElement { DataContext: PlanProgram program })
            {
                viewModel.PointedRuleId = program.RuleId;
            }
        }

        private void Program_Leave(object sender, RoutedEventArgs e)
        {
            if (this.ViewModel is { } viewModel && sender is UIElement { IsKeyboardFocused: false, IsMouseOver: false })
            {
                viewModel.PointedRuleId = RuleUnderFocus(Keyboard.FocusedElement);
            }
        }

        private void Link_Click(object sender, RoutedEventArgs e)
        {
            if (this.ViewModel is not { } viewModel || sender is not Button { DataContext: PlanRow row } button)
            {
                return;
            }

            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            menu.Items.Add(new MenuItem
            {
                Header = UiText.Text("PowerPlanView_LinkTitle", "Which program asks for it?"),
                IsEnabled = false,
            });
            foreach (var link in row.LinkChoices)
            {
                var caption = UiText.Text("PowerPlanView_LinkNow", "Asks for {0} now", link.CurrentPlan);
                var header = new StackPanel();
                header.Children.Add(new TextBlock { Text = link.Program });
                header.Children.Add(new TextBlock { Text = caption, Style = (Style)this.FindResource("RowCaptionStyle") });
                var item = new MenuItem { Header = header, Command = viewModel.LinkProgramCommand, CommandParameter = link };
                AutomationProperties.SetName(item, link.Program + ". " + caption);
                menu.Items.Add(item);
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem
            {
                Header = UiText.Text("PowerPlanView_LinkRules", "New rule in Rules…"),
                Command = viewModel.OpenRulesCommand,
            });
            menu.IsOpen = true;
        }

        private void Preset_Click(object sender, RoutedEventArgs e)
        {
            if (this.ViewModel is not { } viewModel || sender is not Button { DataContext: PlanRow { PresetCStatesOff: { } off } } button)
            {
                return;
            }

            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            menu.Items.Add(new MenuItem
            {
                Header = UiText.Text("PowerPlanView_WhatItDoes", "What it does"),
                Command = viewModel.ShowAntiStutterInfoCommand,
                CommandParameter = off,
            });

            menu.Items.Add(new MenuItem
            {
                Header = UiText.Text("PowerPlanView_Rewrite", "Write its settings again"),
                Command = off ? viewModel.CreateCStatesOffPlanCommand : viewModel.CreateAntiStutterPlanCommand,
            });
            menu.IsOpen = true;
        }

        // The answer that changes nothing takes the focus.
        private void Keep_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is UIElement { IsVisible: true } keep)
            {
                this.Dispatcher.BeginInvoke(() => keep.Focus());
            }
        }

        private void Confirm_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape && this.ViewModel is { } viewModel && sender is FrameworkElement { DataContext: PlanRow row })
            {
                viewModel.CancelDeletePowerPlanCommand.Execute(row);
                this.FocusAfterUpdate(this.PlanRows.Items.IndexOf(row), "Trash");
                e.Handled = true;
            }
        }
    }
}
