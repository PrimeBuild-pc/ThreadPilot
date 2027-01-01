namespace ThreadPilot.Helpers
{
    using System;
    using System.ComponentModel;
    using System.Diagnostics;
    using System.Globalization;
    using System.Windows.Data;
    using System.Windows.Markup;
    using ThreadPilot.Services;

    /// <summary>The texts of the display language as a binding source, for places a DynamicResource does not reach.</summary>
    public sealed class LocalizedTexts : INotifyPropertyChanged
    {
        private readonly Func<string, string> read;

        internal LocalizedTexts(Func<string, string> read)
        {
            this.read = read;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public static LocalizedTexts Instance { get; } = new(key => UiText.Get(key));

        /// <summary>Gets a number that changes with the language, for values that are translated by a converter.</summary>
        public int Revision { get; private set; }

        public string this[string key] => this.read(key);

        internal void Refresh()
        {
            this.Revision++;
            this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
            this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(this.Revision)));
        }

        internal static string Priority(object? value) => value?.ToString() switch
        {
            nameof(ProcessPriorityClass.Idle) => UiText.Text("ProcessView_PriorityLow", "Low"),
            nameof(ProcessPriorityClass.BelowNormal) => UiText.Text("ProcessView_PriorityBelowNormal", "Below Normal"),
            nameof(ProcessPriorityClass.Normal) => UiText.Text("ProcessView_PriorityNormal", "Normal"),
            nameof(ProcessPriorityClass.AboveNormal) => UiText.Text("ProcessView_PriorityAboveNormal", "Above Normal"),
            nameof(ProcessPriorityClass.High) => UiText.Text("ProcessView_PriorityHigh", "High"),
            "0" => string.Empty, // not a priority: Windows did not let ThreadPilot read it
            var other => other ?? string.Empty,
        };

        internal static string PowerMode(object? value) =>
            PowerModeService.Options().Find(mode => string.Equals(mode.Guid, value as string, StringComparison.OrdinalIgnoreCase))?.Name ?? string.Empty;
    }

    /// <summary>
    /// Text of a table column header. A column is not in the element tree, so a DynamicResource on it is read once and the
    /// header stays in the old language after a change.
    /// </summary>
    [MarkupExtensionReturnType(typeof(object))]
    public sealed class ColumnTextExtension : MarkupExtension
    {
        public ColumnTextExtension(string key)
        {
            this.Key = key;
        }

        [ConstructorArgument("key")]
        public string Key { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) =>
            new Binding($"[{this.Key}]") { Source = LocalizedTexts.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
    }

    /// <summary>A CPU priority in a table cell, translated. Set SortMemberPath too: the table cannot tell it from this binding.</summary>
    public sealed class PriorityTextExtension(string path) : TranslatedValueExtension(path, LocalizedTexts.Priority);

    /// <summary>The power mode of a rule in a table cell, translated; empty when the rule leaves the mode as it is.</summary>
    public sealed class PowerModeTextExtension(string path) : TranslatedValueExtension(path, LocalizedTexts.PowerMode);

    /// <summary>A value translated by a function, read again when the language changes.</summary>
    [MarkupExtensionReturnType(typeof(BindingBase))]
    public abstract class TranslatedValueExtension : MarkupExtension
    {
        private readonly Translate converter;

        private protected TranslatedValueExtension(string path, Func<object?, string> translate)
        {
            this.Path = path;
            this.converter = new Translate(translate);
        }

        [ConstructorArgument("path")]
        public string Path { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) => new MultiBinding
        {
            Mode = BindingMode.OneWay,
            Converter = this.converter,
            Bindings =
            {
                new Binding(this.Path) { Mode = BindingMode.OneWay },
                new Binding(nameof(LocalizedTexts.Revision)) { Source = LocalizedTexts.Instance, Mode = BindingMode.OneWay },
            },
        }.ProvideValue(serviceProvider);

        private sealed class Translate(Func<object?, string> translate) : IMultiValueConverter
        {
            public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
                values[0] == System.Windows.DependencyProperty.UnsetValue ? string.Empty : translate(values[0]);

            public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }
    }
}
