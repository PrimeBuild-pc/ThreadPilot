namespace ThreadPilot.Helpers
{
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Media;
    using System.Windows.Media.Effects;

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
            if (app == null || app.TryFindResource("AppBackgroundBrush") is null)
            {
                var options = app?.TryFindResource("AppFlowDirection") is FlowDirection.RightToLeft
                    ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign
                    : MessageBoxOptions.None;
                return owner == null
                    ? MessageBox.Show(text, caption ?? string.Empty, button, icon, defaultResult, options)
                    : MessageBox.Show(owner, text, caption ?? string.Empty, button, icon, defaultResult, options);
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
            var buttons = new StackPanel();
            var results = button switch
            {
                MessageBoxButton.OKCancel => new[] { MessageBoxResult.OK, MessageBoxResult.Cancel },
                MessageBoxButton.YesNo => new[] { MessageBoxResult.Yes, MessageBoxResult.No },
                MessageBoxButton.YesNoCancel => new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel },
                _ => new[] { MessageBoxResult.OK },
            };
            var focus = defaultResult != MessageBoxResult.None && Array.IndexOf(results, defaultResult) >= 0 ? defaultResult : results[0];

            var body = new DockPanel();
            var (glyph, brushKey) = icon switch
            {
                MessageBoxImage.Error => ("\uEA39", "ErrorTextBrush"),
                MessageBoxImage.Warning => ("\uE7BA", "WarningTextBrush"),
                MessageBoxImage.Question => ("\uE9CE", "TextFillColorSecondaryBrush"),
                MessageBoxImage.Information => ("\uE946", "TextFillColorSecondaryBrush"),
                _ => (string.Empty, string.Empty),
            };
            if (glyph.Length > 0)
            {
                var image = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 24,
                    Margin = new Thickness(0, 0, 14, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                image.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
                DockPanel.SetDock(image, Dock.Left);
                body.Children.Add(image);
            }

            var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            message.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            body.Children.Add(message);

            var dialog = CreateCard(owner, caption ?? "ThreadPilot", body, buttons);
            foreach (var value in results)
            {
                var choice = CreateButton(app.TryFindResource($"Dialog_{value}") as string ?? value.ToString(), value == focus);
                choice.IsDefault = value == focus;
                choice.IsCancel = value == cancelResult;
                choice.Click += (_, _) =>
                {
                    result = value;
                    dialog.Close();
                };
                buttons.Children.Add(choice);
            }

            // The default button owns Enter and the initial focus, like the native box.
            dialog.ContentRendered += (_, _) => buttons.Children.OfType<Button>().FirstOrDefault(b => b.IsDefault)?.Focus();
            dialog.ShowDialog();
            return result;
        }

        /// <summary>
        /// The app's dialog window: the same card as the unsaved-settings prompt, without the Windows frame.
        /// Needs the theme resources; Show falls back to the native box before reaching it.
        /// </summary>
        internal static Window CreateCard(Window? owner, string title, UIElement body, StackPanel buttons)
        {
            var workArea = SystemParameters.WorkArea;
            var dialog = new Window
            {
                Title = title,
                Owner = owner,
                Width = 500,
                MaxHeight = workArea.Height * 0.85,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = owner == null,
                WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            };
            dialog.SetResourceReference(FrameworkElement.FlowDirectionProperty, "AppFlowDirection");
            dialog.SetResourceReference(FrameworkElement.LanguageProperty, "AppXmlLanguage");

            var heading = new TextBlock
            {
                Text = title,
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12),
            };
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = new Thickness(0, 18, 0, 0);

            var layout = new DockPanel();
            DockPanel.SetDock(heading, Dock.Top);
            DockPanel.SetDock(buttons, Dock.Bottom);
            layout.Children.Add(heading);
            layout.Children.Add(buttons);
            layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

            var card = new Border { Child = layout, Padding = new Thickness(24) };
            dialog.Content = card;
            heading.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            card.SetResourceReference(Border.BackgroundProperty, "CardSurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
            card.SetResourceReference(Border.CornerRadiusProperty, "StandardCardCornerRadius");
            card.BorderThickness = new Thickness(1);
            card.Margin = new Thickness(16);
            card.Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 0, Opacity = 0.18 };
            card.MouseLeftButtonDown += (_, _) => dialog.DragMove();
            dialog.WindowStyle = WindowStyle.None;
            dialog.AllowsTransparency = true;
            dialog.Background = Brushes.Transparent;
            return dialog;
        }

        internal static Button CreateButton(string label, bool primary)
        {
            var button = new Button
            {
                Content = label,
                MinWidth = 88,
                Padding = new Thickness(16, 8, 16, 8),
                Margin = new Thickness(10, 0, 0, 0),
            };
            button.SetResourceReference(Control.BackgroundProperty, primary ? "ControlFillColorTertiaryBrush" : "ControlFillColorDefaultBrush");
            button.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
            return button;
        }
    }
}
