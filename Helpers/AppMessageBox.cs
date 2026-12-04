namespace ThreadPilot.Helpers
{
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Media;

    /// <summary>
    /// Drop-in replacement for System.Windows.MessageBox that uses the app theme and localized buttons.
    /// Falls back to the native box when the app resources are not loaded (startup failures, cleanup mode).
    /// </summary>
    public static class AppMessageBox
    {
        public static MessageBoxResult Show(string text, string? caption = null, MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None) =>
            Show(null, text, caption, button, icon, defaultResult);

        public static MessageBoxResult Show(Window? owner, string text, string? caption = null, MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            var app = Application.Current;
            if (app == null || app.TryFindResource("AppBackgroundBrush") is not SolidColorBrush background)
            {
                return owner == null
                    ? MessageBox.Show(text, caption ?? string.Empty, button, icon, defaultResult)
                    : MessageBox.Show(owner, text, caption ?? string.Empty, button, icon, defaultResult);
            }

            if (!app.Dispatcher.CheckAccess())
            {
                return app.Dispatcher.Invoke(() => Show(owner, text, caption, button, icon, defaultResult));
            }

            owner ??= app.MainWindow is { IsVisible: true } main ? main : null;
            var cancelResult = button switch
            {
                MessageBoxButton.OK => MessageBoxResult.OK,
                MessageBoxButton.YesNo => MessageBoxResult.No,
                _ => MessageBoxResult.Cancel,
            };
            var result = cancelResult;
            var dialog = new Window
            {
                Title = caption ?? "ThreadPilot",
                Owner = owner,
                Width = 460,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = owner == null,
                WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            var results = button switch
            {
                MessageBoxButton.OKCancel => new[] { MessageBoxResult.OK, MessageBoxResult.Cancel },
                MessageBoxButton.YesNo => new[] { MessageBoxResult.Yes, MessageBoxResult.No },
                MessageBoxButton.YesNoCancel => new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel },
                _ => new[] { MessageBoxResult.OK },
            };
            var focus = defaultResult != MessageBoxResult.None && Array.IndexOf(results, defaultResult) >= 0 ? defaultResult : results[0];
            foreach (var value in results)
            {
                var choice = new Button
                {
                    Content = app.TryFindResource($"Dialog_{value}") as string ?? value.ToString(),
                    MinWidth = 88,
                    Padding = new Thickness(16, 8, 16, 8),
                    Margin = new Thickness(10, 0, 0, 0),
                    IsDefault = value == focus,
                    IsCancel = value == cancelResult,
                };
                choice.Click += (_, _) =>
                {
                    result = value;
                    dialog.Close();
                };
                buttons.Children.Add(choice);
            }

            var body = new DockPanel { Margin = new Thickness(24) };
            DockPanel.SetDock(buttons, Dock.Bottom);
            body.Children.Add(buttons);
            var (glyph, brushKey) = icon switch
            {
                MessageBoxImage.Error => ("", "ErrorTextBrush"),
                MessageBoxImage.Warning => ("", "WarningTextBrush"),
                MessageBoxImage.Question => ("", "TextSecondaryBrush"),
                MessageBoxImage.Information => ("", "TextSecondaryBrush"),
                _ => (string.Empty, string.Empty),
            };
            if (glyph.Length > 0)
            {
                var image = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 28,
                    Margin = new Thickness(0, 0, 16, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                image.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
                DockPanel.SetDock(image, Dock.Left);
                body.Children.Add(image);
            }

            body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            dialog.Content = body;
            var color = background.Color;
            dialog.SourceInitialized += (_, _) => DwmHelper.ApplyWindowCaptionTheme(dialog, color.R + color.G + color.B < 384);
            dialog.ShowDialog();
            return result;
        }
    }
}
