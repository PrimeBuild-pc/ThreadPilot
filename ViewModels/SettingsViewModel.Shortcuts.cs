namespace ThreadPilot.ViewModels
{
    using System.Windows.Input;
    using CommunityToolkit.Mvvm.ComponentModel;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public partial class SettingsViewModel
    {
        private readonly IKeyboardShortcutService? keyboardShortcutService;
        private bool isEditingShortcutRows;

        [ObservableProperty]
        private IReadOnlyList<ShortcutSettingsRow> shortcutRows = [];

        private void RefreshShortcutRows()
        {
            if (this.keyboardShortcutService == null)
            {
                return;
            }

            // The mask picker sits under the second half of the list, so the action that uses it comes last.
            var shortcuts = this.GetEffectiveShortcuts(this.Settings.KeyboardShortcuts).OrderBy(shortcut => shortcut.ActionName switch
            {
                ShortcutActions.ApplyGameMask => 2,
                ShortcutActions.ClearGameMask => 1,
                _ => 0,
            });

            this.StopRecording();
            this.ShortcutRows = shortcuts.Select(shortcut =>
            {
                var row = new ShortcutSettingsRow(shortcut, this.OnShortcutRowChanged);
                row.KeysEntry = this.Entries.GetValueOrDefault(KeysEntryKey(row.ActionName));
                row.EnabledEntry = this.Entries.GetValueOrDefault(EnabledEntryKey(row.ActionName));
                return row;
            }).ToArray();
            this.OnPropertyChanged(nameof(this.FirstShortcutRows));
            this.OnPropertyChanged(nameof(this.LastShortcutRows));
        }

        public IEnumerable<ShortcutSettingsRow> FirstShortcutRows => this.ShortcutRows.Take((this.ShortcutRows.Count + 1) / 2);

        public IEnumerable<ShortcutSettingsRow> LastShortcutRows => this.ShortcutRows.Skip((this.ShortcutRows.Count + 1) / 2);

        /// <summary>What a saved list means: an empty one stands for the defaults, and a missing action is off.</summary>
        private List<KeyboardShortcut> GetEffectiveShortcuts(List<KeyboardShortcut> configured)
        {
            var defaults = this.keyboardShortcutService!.GetDefaultShortcuts().Values;
            return configured.Count == 0
                ? [.. defaults]
                : [.. configured, .. defaults.Where(fallback => configured.All(s => s.ActionName != fallback.ActionName))
                    .Select(fallback =>
                    {
                        fallback.IsEnabled = false;
                        return fallback;
                    })];
        }

        private void OnShortcutRowChanged()
        {
            this.isEditingShortcutRows = true;
            try
            {
                var saved = this.savedSettingsSnapshot.KeyboardShortcuts;
                var savedMeaning = this.GetEffectiveShortcuts(saved);
                var edited = this.ShortcutRows.Select(row => row.ToShortcut())
                    .OrderBy(shortcut => savedMeaning.FindIndex(old => old.ActionName == shortcut.ActionName)).ToList();

                // An edit that is put back takes the saved list as it was, or it would still count as unsaved.
                static (string, Key, ModifierKeys, bool) Value(KeyboardShortcut s) => (s.ActionName, s.Key, s.Modifiers, s.IsEnabled);
                this.Settings.KeyboardShortcuts = edited.Select(Value).SequenceEqual(savedMeaning.Select(Value))
                    ? saved.Select(shortcut => shortcut.Clone()).ToList()
                    : edited;
            }
            finally
            {
                this.isEditingShortcutRows = false;
            }
        }
    }

    public sealed class ShortcutSettingsRow : ObservableObject
    {
        private static readonly Key[] CommonKeys =
        [
            .. Enumerable.Range((int)Key.A, 26).Select(value => (Key)value),
            .. Enumerable.Range((int)Key.D0, 10).Select(value => (Key)value),
            .. Enumerable.Range((int)Key.F1, 24).Select(value => (Key)value),
        ];

        private readonly KeyboardShortcut shortcut;
        private readonly Action onChanged;
        private bool isRecording;

        public ShortcutSettingsRow(KeyboardShortcut shortcut, Action onChanged)
        {
            this.shortcut = shortcut.Clone();
            this.onChanged = onChanged;
        }

        public string ActionName => this.shortcut.ActionName;

        public string Description => this.shortcut.Description;

        public override string ToString() => this.Description;

        /// <summary>The combination as people read it, with the key names of the current language.</summary>
        public string GestureText => string.Join(" + ", this.KeyCaps);

        /// <summary>The same combination, one string for each key cap.</summary>
        public IReadOnlyList<string> KeyCaps => GestureFor(this.shortcut.Modifiers, this.shortcut.Key);

        /// <summary>The entries of the sheet that describe this row: its combination and its switch.</summary>
        public SettingEntry? KeysEntry { get; set; }

        public SettingEntry? EnabledEntry { get; set; }

        public bool IsRecording
        {
            get => this.isRecording;
            set => this.SetProperty(ref this.isRecording, value);
        }

        internal static bool IsAssignable(Key key) => CommonKeys.Contains(key);

        internal static IReadOnlyList<string> GestureFor(ModifierKeys modifiers, Key key) => new[]
        {
            modifiers.HasFlag(ModifierKeys.Control) ? UiText.Text("SettingsView_ShortcutCtrl", "Ctrl") : null,
            modifiers.HasFlag(ModifierKeys.Alt) ? UiText.Text("SettingsView_ShortcutAlt", "Alt") : null,
            modifiers.HasFlag(ModifierKeys.Shift) ? UiText.Text("SettingsView_ShortcutShift", "Shift") : null,
            modifiers.HasFlag(ModifierKeys.Windows) ? UiText.Text("SettingsView_ShortcutWin", "Win") : null,
            new KeyConverter().ConvertToInvariantString(key),
        }.OfType<string>().Where(part => part.Length > 0).ToArray();

        internal void SetGesture(ModifierKeys modifiers, Key key)
        {
            if (this.shortcut.Modifiers == modifiers && this.shortcut.Key == key)
            {
                return;
            }

            this.shortcut.Modifiers = modifiers;
            this.shortcut.Key = key;
            this.OnPropertyChanged(string.Empty);
            this.onChanged();
        }

        public bool IsEnabled
        {
            get
            {
                return this.shortcut.IsEnabled;
            }

            set
            {
                if (this.SetProperty(this.shortcut.IsEnabled, value, this.shortcut, (model, enabled) => model.IsEnabled = enabled))
                {
                    this.onChanged();
                }
            }
        }

        public Key Key
        {
            get
            {
                return this.shortcut.Key;
            }

            set
            {
                if (this.SetProperty(this.shortcut.Key, value, this.shortcut, (model, key) => model.Key = key))
                {
                    this.OnPropertyChanged(nameof(this.GestureText));
                    this.OnPropertyChanged(nameof(this.KeyCaps));
                    this.onChanged();
                }
            }
        }

        public bool Control
        {
            get => this.shortcut.Modifiers.HasFlag(ModifierKeys.Control);
            set => this.SetModifier(ModifierKeys.Control, value);
        }

        public bool Alt
        {
            get => this.shortcut.Modifiers.HasFlag(ModifierKeys.Alt);
            set => this.SetModifier(ModifierKeys.Alt, value);
        }

        public bool Shift
        {
            get => this.shortcut.Modifiers.HasFlag(ModifierKeys.Shift);
            set => this.SetModifier(ModifierKeys.Shift, value);
        }

        public bool Windows
        {
            get => this.shortcut.Modifiers.HasFlag(ModifierKeys.Windows);
            set => this.SetModifier(ModifierKeys.Windows, value);
        }

        internal KeyboardShortcut ToShortcut() => this.shortcut.Clone();

        private void SetModifier(ModifierKeys flag, bool enabled, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
        {
            var modifiers = enabled ? this.shortcut.Modifiers | flag : this.shortcut.Modifiers & ~flag;
            if (this.SetProperty(this.shortcut.Modifiers, modifiers, this.shortcut, (model, value) => model.Modifiers = value, propertyName))
            {
                this.OnPropertyChanged(nameof(this.GestureText));
                this.OnPropertyChanged(nameof(this.KeyCaps));
                this.onChanged();
            }
        }
    }
}
