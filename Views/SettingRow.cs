namespace ThreadPilot.Views
{
    using System.ComponentModel;
    using System.Globalization;
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Controls;
    using System.Windows.Data;
    using System.Windows.Documents;
    using System.Windows.Media;
    using ThreadPilot.Helpers;
    using ThreadPilot.ViewModels;

    /// <summary>
    /// A line of the settings sheet: the name, the default value struck through when it differs (a click restores it), and the
    /// control. The control takes the name and the explanation of the entry for screen readers. A shortcut has a second entry.
    /// </summary>
    public sealed class SettingRow : ContentControl
    {
        public static readonly DependencyProperty EntryProperty = Register<SettingEntry?>(nameof(Entry), null, (row, e) => row.Watch(e));

        public static readonly DependencyProperty SecondEntryProperty = Register<SettingEntry?>(nameof(SecondEntry), null, (row, e) => row.Watch(e));

        public static readonly DependencyProperty QueryProperty = Register(nameof(Query), string.Empty, (row, _) => row.UpdateName());

        public static readonly DependencyProperty IsChildProperty = Register(nameof(IsChild), false);

        public static readonly DependencyProperty ShowNameProperty = Register(nameof(ShowName), true);

        public static readonly DependencyProperty IsDifferentProperty = Register(nameof(IsDifferent), false);

        public static readonly DependencyProperty IsDimmedProperty = Register(nameof(IsDimmed), false);

        public static readonly DependencyProperty IsUnavailableProperty = Register(nameof(IsUnavailable), false);

        private TextBlock? name;
        private System.Windows.Controls.Button? restore;
        private System.Windows.Controls.Button? secondRestore;

        public SettingRow()
        {
            this.Focusable = false;
            this.IsTabStop = false;
        }

        public SettingEntry? Entry
        {
            get => (SettingEntry?)this.GetValue(EntryProperty);
            set => this.SetValue(EntryProperty, value);
        }

        public SettingEntry? SecondEntry
        {
            get => (SettingEntry?)this.GetValue(SecondEntryProperty);
            set => this.SetValue(SecondEntryProperty, value);
        }

        public string Query
        {
            get => (string)this.GetValue(QueryProperty);
            set => this.SetValue(QueryProperty, value);
        }

        public bool IsChild
        {
            get => (bool)this.GetValue(IsChildProperty);
            set => this.SetValue(IsChildProperty, value);
        }

        public bool ShowName
        {
            get => (bool)this.GetValue(ShowNameProperty);
            set => this.SetValue(ShowNameProperty, value);
        }

        public bool IsDifferent
        {
            get => (bool)this.GetValue(IsDifferentProperty);
            private set => this.SetValue(IsDifferentProperty, value);
        }

        public bool IsDimmed
        {
            get => (bool)this.GetValue(IsDimmedProperty);
            private set => this.SetValue(IsDimmedProperty, value);
        }

        public bool IsUnavailable
        {
            get => (bool)this.GetValue(IsUnavailableProperty);
            private set => this.SetValue(IsUnavailableProperty, value);
        }

        private SettingsView? Page
        {
            get
            {
                for (DependencyObject? node = this; node != null; node = VisualTreeHelper.GetParent(node))
                {
                    if (node is SettingsView page)
                    {
                        return page;
                    }
                }

                return null;
            }
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            this.name = this.GetTemplateChild("PART_Name") as TextBlock;
            this.restore = this.GetTemplateChild("PART_Restore") as System.Windows.Controls.Button;
            this.secondRestore = this.GetTemplateChild("PART_SecondRestore") as System.Windows.Controls.Button;
            if (this.restore != null)
            {
                this.restore.Click += (_, _) => this.Restore(this.Entry);
            }

            if (this.secondRestore != null)
            {
                this.secondRestore.Click += (_, _) => this.Restore(this.SecondEntry);
            }

            this.Update();
        }

        protected override void OnContentChanged(object oldContent, object newContent)
        {
            base.OnContentChanged(oldContent, newContent);
            this.NameContent();
        }

        protected override void OnMouseEnter(System.Windows.Input.MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            this.Page?.Describe(this.Entry);
        }

        protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (!this.IsKeyboardFocusWithin)
            {
                this.Page?.Describe(null);
            }
        }

        protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnIsKeyboardFocusWithinChanged(e);
            this.Page?.Describe((bool)e.NewValue ? this.Entry : null);
        }

        private static DependencyProperty Register<T>(
            string property, T initial, Action<SettingRow, DependencyPropertyChangedEventArgs>? changed = null) =>
            DependencyProperty.Register(
                property,
                typeof(T),
                typeof(SettingRow),
                new PropertyMetadata(initial, changed == null ? null : (d, e) => changed((SettingRow)d, e)));

        private void Restore(SettingEntry? entry)
        {
            if (entry != null)
            {
                (this.Page?.DataContext as SettingsViewModel)?.Restore(entry);
            }
        }

        private void Watch(DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is SettingEntry old)
            {
                PropertyChangedEventManager.RemoveHandler(old, this.OnEntryChanged, string.Empty);
            }

            if (e.NewValue is SettingEntry entry)
            {
                PropertyChangedEventManager.AddHandler(entry, this.OnEntryChanged, string.Empty);
            }

            this.NameContent();
            this.Update();
        }

        private void OnEntryChanged(object? sender, PropertyChangedEventArgs e) => this.Update();

        private void NameContent()
        {
            if (this.Entry is { } entry && this.Content is System.Windows.Controls.Control control &&
                DependencyPropertyHelper.GetValueSource(control, AutomationProperties.NameProperty).BaseValueSource == BaseValueSource.Default)
            {
                BindingOperations.SetBinding(control, AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(SettingEntry.Title)) { Source = entry });
                BindingOperations.SetBinding(control, AutomationProperties.HelpTextProperty, new System.Windows.Data.Binding(nameof(SettingEntry.Help)) { Source = entry });
            }
        }

        private void Update()
        {
            if (this.Entry is not { } entry)
            {
                return;
            }

            this.IsDifferent = entry.IsDifferent || this.SecondEntry?.IsDifferent == true;
            this.IsDimmed = entry.IsDimmed;
            this.IsUnavailable = this.SecondEntry == null && !entry.IsAvailable;
            this.UpdateName();
            UpdateRestore(this.restore, entry);
            UpdateRestore(this.secondRestore, this.SecondEntry);
        }

        private static void UpdateRestore(System.Windows.Controls.Button? button, SettingEntry? entry)
        {
            if (button == null)
            {
                return;
            }

            button.Visibility = entry?.IsDifferent == true ? Visibility.Visible : Visibility.Collapsed;
            if (entry != null)
            {
                button.Content = entry.DefaultText;
                AutomationProperties.SetName(button, UiText.Text("SettingsView_Restore", "Restore {0}: {1}", entry.Title, entry.DefaultText));
                button.ToolTip = AutomationProperties.GetName(button);
            }
        }

        // The part of the name that was searched for is marked.
        private void UpdateName()
        {
            if (this.name == null || this.Entry is not { } entry)
            {
                return;
            }

            var title = entry.Title;
            var query = this.Query?.Trim() ?? string.Empty;
            var start = query.Length == 0
                ? -1
                : CultureInfo.CurrentCulture.CompareInfo.IndexOf(title, query, CompareOptions.IgnoreCase);
            this.name.Inlines.Clear();
            if (start < 0 || start + query.Length > title.Length)
            {
                this.name.Inlines.Add(new Run(title));
                return;
            }

            this.name.Inlines.Add(new Run(title[..start]));
            this.name.Inlines.Add(new Run(title.Substring(start, query.Length))
            {
                FontWeight = FontWeights.SemiBold,
                TextDecorations = TextDecorations.Underline,
            });
            this.name.Inlines.Add(new Run(title[(start + query.Length)..]));
        }
    }

    /// <summary>
    /// Name on the left, controls on the right. A long name wraps beside small controls; wide controls move under the name,
    /// so neither is ever cut.
    /// </summary>
    public sealed class SettingRowPanel : System.Windows.Controls.Panel
    {
        private const double Gap = 10;
        private const double WideShare = 0.45;

        private bool stacked;

        protected override System.Windows.Size MeasureOverride(System.Windows.Size availableSize)
        {
            if (this.InternalChildren.Count != 2)
            {
                return default;
            }

            var label = this.InternalChildren[0];
            var controls = this.InternalChildren[1];
            var width = availableSize.Width;
            controls.Measure(new System.Windows.Size(width, double.PositiveInfinity));
            label.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var controlsWidth = controls.DesiredSize.Width;
            var fits = label.DesiredSize.Width + Gap + controlsWidth <= width;
            this.stacked = !fits && label.DesiredSize.Width > 0 && controlsWidth > width * WideShare;
            label.Measure(new System.Windows.Size(
                this.stacked || double.IsInfinity(width) ? width : Math.Max(0, width - controlsWidth - Gap), double.PositiveInfinity));

            var height = this.stacked
                ? label.DesiredSize.Height + controls.DesiredSize.Height
                : Math.Max(label.DesiredSize.Height, controls.DesiredSize.Height);
            return new System.Windows.Size(double.IsInfinity(width) ? label.DesiredSize.Width + Gap + controlsWidth : width, height);
        }

        protected override System.Windows.Size ArrangeOverride(System.Windows.Size finalSize)
        {
            if (this.InternalChildren.Count != 2)
            {
                return finalSize;
            }

            var label = this.InternalChildren[0];
            var controls = this.InternalChildren[1];
            var controlsSize = controls.DesiredSize;

            // A row of links has no name: its controls start where the name would.
            var left = label.Visibility == Visibility.Collapsed ? 0 : finalSize.Width - controlsSize.Width;
            if (this.stacked)
            {
                label.Arrange(new Rect(0, 0, finalSize.Width, label.DesiredSize.Height));
                controls.Arrange(new Rect(Math.Max(0, left), label.DesiredSize.Height, controlsSize.Width, controlsSize.Height));
            }
            else
            {
                label.Arrange(new Rect(0, 0, Math.Max(0, left - Gap), finalSize.Height));
                controls.Arrange(new Rect(Math.Max(0, left), 0, controlsSize.Width, finalSize.Height));
            }

            return finalSize;
        }
    }

    /// <summary>Intervals are stored in milliseconds and chosen in whole seconds.</summary>
    public sealed class MillisecondsToSecondsConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            (int)Math.Round((int)value / 1000.0, MidpointRounding.AwayFromZero);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => (int)value * 1000;
    }
}
