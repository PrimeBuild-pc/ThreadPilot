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

        /// <summary>The masks the foreground-game shortcut can apply.</summary>
        public IEnumerable<CoreMask>? ShortcutMasks { get; }

        private void RefreshShortcutRows()
        {
            if (this.keyboardShortcutService == null)
            {
                return;
            }

            // The mask picker sits under the list, so the action that uses it comes last.
            var shortcuts = this.GetEffectiveShortcuts(this.Settings.KeyboardShortcuts).OrderBy(shortcut => shortcut.ActionName switch
            {
                ShortcutActions.ApplyGameMask => 2,
                ShortcutActions.ClearGameMask => 1,
                _ => 0,
            });

            this.ShortcutRows = shortcuts.Select(shortcut => new ShortcutSettingsRow(shortcut, this.OnShortcutRowChanged)).ToArray();
        }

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

        public ShortcutSettingsRow(KeyboardShortcut shortcut, Action onChanged)
        {
            this.shortcut = shortcut.Clone();
            this.onChanged = onChanged;
            this.Keys = CommonKeys.Contains(shortcut.Key) ? CommonKeys : [shortcut.Key, .. CommonKeys];
        }

        public string ActionName => this.shortcut.ActionName;

        public string Description => this.shortcut.Description;

        public IReadOnlyList<Key> Keys { get; }

        /// <summary>The combination as people read it, with the key names of the current language.</summary>
        public string GestureText => string.Join(" + ", new[]
        {
            this.Control ? UiText.Text("SettingsView_ShortcutCtrl", "Ctrl") : null,
            this.Alt ? UiText.Text("SettingsView_ShortcutAlt", "Alt") : null,
            this.Shift ? UiText.Text("SettingsView_ShortcutShift", "Shift") : null,
            this.Windows ? UiText.Text("SettingsView_ShortcutWin", "Win") : null,
            new KeyConverter().ConvertToInvariantString(this.Key),
        }.Where(part => !string.IsNullOrEmpty(part)));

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
                this.onChanged();
            }
        }
    }
}
