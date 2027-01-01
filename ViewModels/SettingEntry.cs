namespace ThreadPilot.ViewModels
{
    using CommunityToolkit.Mvvm.ComponentModel;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    /// <summary>
    /// One line of the settings sheet. It alone says how its value is read, copied from another profile and written as text,
    /// so "different from default", "to be saved", restore, undo and search cannot disagree.
    /// </summary>
    public sealed partial class SettingEntry : ObservableObject
    {
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(UndoName))]
        private string title = string.Empty;

        [ObservableProperty]
        private string help = string.Empty;

        [ObservableProperty]
        private string valueText = string.Empty;

        [ObservableProperty]
        private string savedText = string.Empty;

        [ObservableProperty]
        private string defaultText = string.Empty;

        [ObservableProperty]
        private bool isDifferent;

        [ObservableProperty]
        private bool isPending;

        [ObservableProperty]
        private bool isDimmed;

        [ObservableProperty]
        private bool isAvailable = true;

        public SettingEntry(string key, string group)
        {
            this.Key = key;
            this.Group = group;
        }

        public string Key { get; }

        /// <summary>Gets what a screen reader calls the button that undoes this one change.</summary>
        public string UndoName => UiText.Text("SettingsView_Undo", "Undo: {0}", this.Title);

        public string Group { get; }

        /// <summary>Gets a value indicating whether there is a value to save; rows of actions and read-only rows have none.</summary>
        public bool HasValue => this.Write != null;

        public bool CountsAsDifferent { get; init; }

        internal Func<string> ReadTitle { get; init; } = () => string.Empty;

        internal Func<string> ReadHelp { get; init; } = () => string.Empty;

        /// <summary>Gets other words people may search this line with.</summary>
        internal Func<string> ReadWords { get; init; } = () => string.Empty;

        internal Func<ApplicationSettingsModel, object?> Read { get; init; } = _ => null;

        internal Func<object?, string> Format { get; init; } = value => value as string ?? string.Empty;

        /// <summary>Gets what copies this value from another profile into the one being edited.</summary>
        internal Action<ApplicationSettingsModel>? Write { get; init; }

        internal Func<ApplicationSettingsModel, bool>? Available { get; init; }

        public void Take(ApplicationSettingsModel source) => this.Write?.Invoke(source);
    }

    /// <summary>A heading of the sheet; dimmed when all its lines are.</summary>
    public sealed partial class SettingGroup : ObservableObject
    {
        [ObservableProperty]
        private bool isDimmed;
    }

    /// <summary>A way of assigning cores, as the menu lists it.</summary>
    public sealed record AssignmentChoice(CpuAssignmentMode Mode, string Name, string Summary, string Tooltip)
    {
        public override string ToString() => this.Name;
    }

    /// <summary>A CPU mask the foreground-game shortcut can apply; an empty id means none.</summary>
    public sealed record ShortcutMaskChoice(string Id, string Name, IReadOnlyCollection<int> Cores, CoreMap? Map)
    {
        /// <summary>Gets a value indicating whether the choice can be drawn: "none" has no cores to show.</summary>
        public bool HasStrip => this.Id.Length > 0 && this.Map != null;

        public override string ToString() => this.Name;
    }
}
