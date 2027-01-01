namespace ThreadPilot.Views
{
    using System.ComponentModel;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Controls.Primitives;
    using System.Windows.Input;
    using System.Windows.Media;
    using System.Windows.Threading;
    using ThreadPilot.Helpers;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public partial class SettingsView : System.Windows.Controls.UserControl
    {
        // From this content width the sheet has three columns, below it two.
        private const double ThreeColumnWidth = 940;

        private Window? hostWindow;
        private bool? isWide;
        private Key recordedKey;

        public SettingsView()
        {
            this.InitializeComponent();
            this.StoreCleanupRow.Visibility = StoreDistribution.IsStoreBuild ? Visibility.Visible : Visibility.Collapsed;
            this.Arrange(wide: true);
            this.PendingPopup.CustomPopupPlacementCallback = this.PlacePending;
            this.Loaded += this.SettingsView_Loaded;
            this.Unloaded += this.SettingsView_Unloaded;
            this.DataContextChanged += this.SettingsView_DataContextChanged;
            this.IsVisibleChanged += (_, _) =>
            {
                if (!this.IsVisible)
                {
                    this.PendingToggle.IsChecked = false;
                    this.ViewModel?.StopRecording();
                }
            };
        }

        public SettingsView(SettingsViewModel viewModel)
            : this()
        {
            this.DataContext = viewModel;
        }

        private SettingsViewModel? ViewModel => this.DataContext as SettingsViewModel;

        internal void Describe(SettingEntry? entry) => this.ViewModel?.Describe(entry);

        /// <summary>Opened from the tray for an update: the updates come into view and take the focus.</summary>
        internal void ShowUpdates()
        {
            this.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                this.GroupUpdates.BringIntoView();
                this.CheckUpdatesButton.Focus();
            });
        }

        // The list reads "Italiano (Italian)", the closed box "Italiano". The box reads the text when a choice is made,
        // so the one already made is written again.
        private void NameLanguagesInTheirOwnWords()
        {
            foreach (var item in this.LanguageCombo.Items.OfType<ComboBoxItem>())
            {
                System.Windows.Controls.TextSearch.SetText(item, SettingsViewModel.OwnName(item.Content as string ?? string.Empty));
            }

            if (this.LanguageCombo.SelectedItem is ComboBoxItem selected)
            {
                this.LanguageCombo.SetCurrentValue(
                    System.Windows.Controls.ComboBox.TextProperty, System.Windows.Controls.TextSearch.GetText(selected));
            }
        }

        private void SettingsView_Loaded(object sender, RoutedEventArgs e)
        {
            this.NameLanguagesInTheirOwnWords();
            this.hostWindow = Window.GetWindow(this);
            if (this.hostWindow != null)
            {
                this.hostWindow.PreviewKeyDown += this.HostWindow_PreviewKeyDown;
            }

            TaskSafety.FireAndForget(this.SettingsView_LoadedAsync(), _ =>
            {
                // Non-critical load refresh failures are handled by the view model.
            });
        }

        private async Task SettingsView_LoadedAsync()
        {
            if (this.ViewModel is { } viewModel)
            {
                await viewModel.RefreshSettingsAsync();
            }
        }

        private void SettingsView_Unloaded(object sender, RoutedEventArgs e)
        {
            if (this.hostWindow != null)
            {
                this.hostWindow.PreviewKeyDown -= this.HostWindow_PreviewKeyDown;
                this.hostWindow = null;
            }
        }

        private void SettingsView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is INotifyPropertyChanged old)
            {
                old.PropertyChanged -= this.ViewModel_PropertyChanged;
            }

            if (e.NewValue is INotifyPropertyChanged viewModel)
            {
                viewModel.PropertyChanged += this.ViewModel_PropertyChanged;
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SettingsViewModel.PendingCount) && this.ViewModel?.PendingCount == 0)
            {
                this.PendingToggle.IsChecked = false;
            }
            else if (e.PropertyName is nameof(SettingsViewModel.AssignmentChoices) or nameof(SettingsViewModel.ShortcutMaskChoices))
            {
                // The language changed: a closed drop-down keeps the words it had when its choice was made.
                this.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    // A list that was rebuilt in another language has lost its choice.
                    foreach (var combo in new[] { this.AssignmentCombo, this.MaskCombo })
                    {
                        combo.GetBindingExpression(Selector.SelectedValueProperty)?.UpdateTarget();
                    }

                    foreach (var combo in new[] { this.ThemeCombo, this.LevelCombo })
                    {
                        if (combo.SelectedItem is ComboBoxItem { Content: string text })
                        {
                            combo.SetCurrentValue(System.Windows.Controls.ComboBox.TextProperty, text);
                        }
                    }
                });
            }
        }

        private void HostWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (this.IsVisible && e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && this.ViewModel?.RecordingRow == null)
            {
                e.Handled = true;
                this.SearchBox.Focus();
                this.SearchBox.SelectAll();
            }
        }

        private void SearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape && this.SearchBox.Text.Length > 0)
            {
                e.Handled = true;
                this.SearchBox.Clear();
            }
            else if (e.Key == Key.Enter && this.SearchBox.Text.Trim().Length > 0)
            {
                e.Handled = true;
                Descendants<SettingRow>(this.SheetRoot)
                    .FirstOrDefault(row => !row.IsDimmed && !row.IsUnavailable && row.Entry?.HasValue == true)?
                    .MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
        }

        private void Sheet_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged)
            {
                this.Arrange(e.NewSize.Width >= ThreeColumnWidth);
            }
        }

        // The groups are moved, not only placed elsewhere, so that Tab follows what is on screen.
        private void Arrange(bool wide)
        {
            if (this.isWide == wide)
            {
                return;
            }

            this.isWide = wide;
            StackPanel[][] columns = wide
                ?
                [
                    [this.GroupStartup, this.GroupAppearance, this.GroupAdvanced],
                    [this.GroupProcesses, this.GroupRules, this.GroupFile],
                    [this.GroupNotifications, this.GroupUpdates],
                ]
                :
                [
                    [this.GroupStartup, this.GroupAppearance, this.GroupProcesses, this.GroupRules],
                    [this.GroupNotifications, this.GroupUpdates, this.GroupAdvanced, this.GroupFile],
                    [],
                ];
            StackPanel[] hosts = [this.Column1, this.Column2, this.Column3];
            foreach (var host in hosts)
            {
                host.Children.Clear();
            }

            for (var column = 0; column < hosts.Length; column++)
            {
                foreach (var group in columns[column])
                {
                    // The first time, the groups still sit where the markup declares them: an element has one parent only.
                    (group.Parent as System.Windows.Controls.Panel)?.Children.Remove(group);
                    hosts[column].Children.Add(group);
                }
            }

            this.Column3.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            this.ThirdColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn(this.LastShortcuts, wide ? 1 : 0);
            Grid.SetRow(this.LastShortcuts, wide ? 0 : 1);
            this.SecondShortcutColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            this.LastShortcuts.Margin = wide ? new Thickness(14, 0, 0, 0) : new Thickness(0, 0, 18, 0);
        }

        private void Check_Describe(object sender, RoutedEventArgs e) =>
            this.Describe((sender as FrameworkElement)?.Tag as SettingEntry);

        private void Check_Forget(object sender, RoutedEventArgs e)
        {
            if (sender is UIElement { IsKeyboardFocusWithin: false } || e.RoutedEvent == LostKeyboardFocusEvent)
            {
                this.ViewModel?.Forget((sender as FrameworkElement)?.Tag as SettingEntry);
            }
        }

        private void MaskCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // A list being rebuilt selects nothing for a moment; that is not a choice.
            if (sender is System.Windows.Controls.ComboBox { SelectedItem: ShortcutMaskChoice choice } combo &&
                (combo.IsDropDownOpen || combo.IsKeyboardFocusWithin))
            {
                this.ViewModel?.ChooseShortcutMask(choice.Id);
            }
        }

        private void KeysButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ShortcutSettingsRow row } button)
            {
                button.Focus();
                this.ViewModel?.StartRecording(row);
            }
        }

        private void KeysButton_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ShortcutSettingsRow { IsRecording: true } } || e.Key == Key.Tab)
            {
                return;
            }

            e.Handled = true;
            var modifiers = Keyboard.Modifiers;

            // WPF does not count the Windows key among the modifiers.
            if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin))
            {
                modifiers |= ModifierKeys.Windows;
            }

            this.recordedKey = e.Key == Key.System ? e.SystemKey : e.Key;
            this.ViewModel?.RecordKey(this.recordedKey, modifiers);
        }

        // Does nothing unless a combination was just recorded and all of its keys are up.
        private void KeysButton_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.None && !Keyboard.IsKeyDown(Key.LWin) && !Keyboard.IsKeyDown(Key.RWin) &&
                (this.recordedKey == Key.None || Keyboard.IsKeyUp(this.recordedKey)))
            {
                this.ViewModel?.ResumeShortcuts();
            }
        }

        private void KeysButton_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            // Also after a recording: the release of the keys may never reach the page.
            this.ViewModel?.StopRecording();
        }

        private void License_Click(object sender, RoutedEventArgs e) => this.LicensePopup.IsOpen = true;

        private void UndoEntry_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: SettingEntry entry })
            {
                this.ViewModel?.Undo(entry);
            }
        }

        private void UndoAll_Click(object sender, RoutedEventArgs e)
        {
            this.ViewModel?.UndoAll();
            this.SearchBox.Focus();
        }

        private void Pending_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                this.PendingToggle.IsChecked = false;
                this.PendingToggle.Focus();
            }
        }

        private void Pending_Opened(object? sender, EventArgs e) =>
            this.UndoAllButton.Focus();

        // The panel opens upwards, its end edge on the end edge of the button.
        private CustomPopupPlacement[] PlacePending(System.Windows.Size popup, System.Windows.Size target, System.Windows.Point offset) =>
            [new CustomPopupPlacement(new System.Windows.Point(target.Width - popup.Width + offset.X, -popup.Height + offset.Y), PopupPrimaryAxis.None)];

        private async void StoreCleanup_Click(object sender, RoutedEventArgs e)
        {
            if (System.Windows.Application.Current is not App app
                || Window.GetWindow(this) is not MainWindow window
                || !UninstallCleanup.TryChooseOptions(UiText.Text("Msg_SettingsView_CleanUpThreadpilotBeforeUninstalling", "Clean up ThreadPilot before uninstalling"), out var purge, out var restore))
            {
                return;
            }

            app.ScheduleStoreCleanup(purge, restore);
            await window.ShutdownForUninstallAsync();
        }

        private static IEnumerable<T> Descendants<T>(DependencyObject parent)
            where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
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
    }
}
