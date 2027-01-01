namespace ThreadPilot.ViewModels
{
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Windows.Input;
    using CommunityToolkit.Mvvm.ComponentModel;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    /// <summary>The settings sheet: one table of entries, and what the page says about them.</summary>
    public partial class SettingsViewModel
    {
        private readonly ApplicationSettingsModel defaultSettings;
        private SettingEntry? described;
        private string recordingError = string.Empty;
        private bool shortcutsAwaitRelease;

        /// <summary>Gets every line of the sheet, by setting name.</summary>
        public IReadOnlyDictionary<string, SettingEntry> Entries { get; }

        public IReadOnlyDictionary<string, SettingGroup> Groups { get; } = new[]
        {
            "Startup", "Appearance", "Advanced", "Processes", "Rules", "File", "Notifications", "Updates", "Shortcuts",
        }.ToDictionary(group => group, _ => new SettingGroup());

        [ObservableProperty]
        private string searchText = string.Empty;

        [ObservableProperty]
        private bool onlyDifferent;

        [ObservableProperty]
        private IReadOnlyList<SettingEntry> pendingEntries = [];

        [ObservableProperty]
        private bool hasOtherChanges;

        [ObservableProperty]
        private IReadOnlyList<ShortcutMaskChoice> shortcutMaskChoices = [];

        [ObservableProperty]
        private IReadOnlyList<AssignmentChoice> assignmentChoices = [];

        [ObservableProperty]
        private ShortcutSettingsRow? recordingRow;

        public int PendingCount => this.PendingEntries.Count + (this.HasOtherChanges ? 1 : 0);

        public string PendingCountText => this.GetLocalizedString("SettingsView_PendingCount", "Changes to save: {0}", this.PendingCount);

        /// <summary>Gets the line under the page title: what happened, what the pointed row does, or how much differs.</summary>
        public string Subtitle
        {
            get
            {
                if (this.RecordingRow != null)
                {
                    return this.recordingError.Length > 0
                        ? this.recordingError
                        : this.GetLocalizedString(
                            "SettingsView_RecordHint", "Press the new combination, with at least Ctrl, Alt, Shift or Win. Esc cancels.");
                }

                if (!string.IsNullOrEmpty(this.StatusMessage))
                {
                    return this.StatusMessage;
                }

                if (this.described != null)
                {
                    return this.described.Help;
                }

                return this.SearchText.Trim().Length > 0
                    ? this.FoundText
                    : this.GetLocalizedString(
                        "SettingsView_DifferentCount",
                        "Different from default: {0} of {1}",
                        this.Entries.Values.Count(entry => entry.IsDifferent),
                        this.Entries.Values.Count(entry => entry.CountsAsDifferent));
            }
        }

        /// <summary>
        /// Gets what a screen reader is told: the recording, the last message, the search results. Not the explanation
        /// of the row pointed at, which the control itself already says.
        /// </summary>
        public string Announcement
        {
            get
            {
                if (this.RecordingRow != null)
                {
                    return this.Subtitle;
                }

                if (!string.IsNullOrEmpty(this.StatusMessage))
                {
                    return this.StatusMessage;
                }

                return this.SearchText.Trim().Length > 0 ? this.FoundText : string.Empty;
            }
        }

        private string FoundText => this.GetLocalizedString(
            "SettingsView_FoundCount", "Found: {0}", this.Entries.Values.Count(entry => this.Matches(entry)));

        public bool SubtitleIsError => this.RecordingRow != null ? this.recordingError.Length > 0 : this.HasError;

        /// <summary>Gets the installed version, and whether it is the latest one.</summary>
        public string VersionText
        {
            get
            {
                var installed = this.ApplicationVersion.TrimStart('v');
                if (this.IsUpdateAvailable)
                {
                    return this.GetLocalizedString(
                        "SettingsView_VersionAvailable", "Version {0} available", this.LatestUpdateVersion.TrimStart('v'));
                }

                return this.latestUpdateVersionChecked && this.latestUpdateVersionNumber != null
                    ? this.GetLocalizedString("SettingsView_VersionLatest", "Version {0}, the latest", installed)
                    : this.GetLocalizedString("SettingsView_Version", "Version {0}", installed);
            }
        }

        /// <summary>Puts one value back to that of a new installation.</summary>
        public void Restore(SettingEntry entry) => this.PutBack(entry, this.defaultSettings);

        /// <summary>Drops the edit of one value.</summary>
        public void Undo(SettingEntry entry) => this.PutBack(entry, this.savedSettingsSnapshot);

        public void UndoAll() => this.Settings.CopyFrom(this.savedSettingsSnapshot);

        /// <summary>Called when a control is left: whatever was described after it stays.</summary>
        public void Forget(SettingEntry? entry)
        {
            if (this.described == entry)
            {
                this.Describe(null);
            }
        }

        /// <summary>The row under the pointer or with the keyboard focus; its explanation takes the subtitle.</summary>
        public void Describe(SettingEntry? entry)
        {
            if (this.described == entry)
            {
                return;
            }

            this.described = entry;

            // A message about something done a while ago gives way to what is being looked at now.
            if (entry != null && !this.HasError && !this.IsBusy && !this.IsLoading)
            {
                this.SetStatus(string.Empty, false);
            }

            this.OnPropertyChanged(nameof(this.Subtitle));
        }

        public void ChooseShortcutMask(string id)
        {
            if (this.Settings.ShortcutCpuMaskId == id)
            {
                return;
            }

            this.Settings.ShortcutCpuMaskId = id;

            this.TurnOffMaskShortcutWithoutMask();
            this.RefreshEntries();
        }

        private void PutBack(SettingEntry entry, ApplicationSettingsModel source)
        {
            // Two actions cannot share a combination. "Undo all" does not pass here: the saved set has none twice.
            if (this.ShortcutRows.FirstOrDefault(row => row.KeysEntry == entry) is { } keys &&
                entry.Read(source) is (ModifierKeys modifiers, Key key) &&
                this.ConflictMessage(keys, modifiers, key) is { } conflict)
            {
                this.ShowLastingStatus(conflict, isError: true);
                return;
            }

            entry.Take(source);
            if (entry.Key == "ShortcutCpuMaskId" || entry.Key == EnabledEntryKey(ShortcutActions.ApplyGameMask))
            {
                this.TurnOffMaskShortcutWithoutMask();
                this.RefreshEntries();
            }
        }

        // Without a mask the shortcut would do nothing.
        private void TurnOffMaskShortcutWithoutMask()
        {
            if (string.IsNullOrEmpty(this.Settings.ShortcutCpuMaskId) &&
                this.ShortcutRows.FirstOrDefault(row => row.ActionName == ShortcutActions.ApplyGameMask) is { } apply)
            {
                apply.IsEnabled = false;
            }
        }

        public void StartRecording(ShortcutSettingsRow row)
        {
            if (this.RecordingRow == row)
            {
                this.StopRecording();
                return;
            }

            this.StopRecording();

            // The registered hotkeys would swallow the very keys being recorded.
            _ = this.keyboardShortcutService?.ClearAllShortcutsAsync();
            this.recordingError = string.Empty;
            row.IsRecording = true;
            this.RecordingRow = row;
            this.RaiseSubtitle();
        }

        public void StopRecording()
        {
            if (this.RecordingRow != null)
            {
                this.EndRecording();
                this.shortcutsAwaitRelease = true;
            }

            this.ResumeShortcuts();
        }

        /// <summary>Turns the global shortcuts back on after a recording, once its keys are up.</summary>
        public void ResumeShortcuts()
        {
            if (!this.shortcutsAwaitRelease)
            {
                return;
            }

            this.shortcutsAwaitRelease = false;
            _ = this.keyboardShortcutService?.LoadShortcutsFromSettingsAsync();
        }

        /// <summary>A key pressed while a row is recording. Escape keeps the old combination.</summary>
        public void RecordKey(Key key, ModifierKeys modifiers)
        {
            if (this.RecordingRow is not { } row)
            {
                return;
            }

            if (key == Key.Escape)
            {
                this.StopRecording();
                return;
            }

            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            {
                return;
            }

            if (modifiers == ModifierKeys.None || !ShortcutSettingsRow.IsAssignable(key))
            {
                this.recordingError = this.GetLocalizedString(
                    "SettingsView_RecordNeedsModifier",
                    "It needs at least Ctrl, Alt, Shift or Win together with a letter, a number or an F key.");
                this.RaiseSubtitle();
                return;
            }

            if (this.ConflictMessage(row, modifiers, key) is { } conflict)
            {
                this.recordingError = conflict;
                this.RaiseSubtitle();
                return;
            }

            // Registered while the keys are still down, the saved combination would fire on its own auto-repeat.
            this.EndRecording();
            this.shortcutsAwaitRelease = true;
            row.SetGesture(modifiers, key);
        }

        private void EndRecording()
        {
            if (this.RecordingRow is { } row)
            {
                row.IsRecording = false;
                this.RecordingRow = null;
                this.recordingError = string.Empty;
                this.RaiseSubtitle();
            }
        }

        private string? ConflictMessage(ShortcutSettingsRow row, ModifierKeys modifiers, Key key)
        {
            var taken = this.ShortcutRows.FirstOrDefault(other =>
                other != row && other.Key == key && other.ToShortcut().Modifiers == modifiers);
            return taken == null
                ? null
                : this.GetLocalizedString(
                    "SettingsView_RecordConflict",
                    "{0} is already used: {1}.",
                    string.Join(" + ", ShortcutSettingsRow.GestureFor(modifiers, key)),
                    taken.KeysEntry?.Title ?? taken.Description);
        }

        protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.PropertyName is nameof(this.StatusMessage) or nameof(this.HasError))
            {
                this.OnPropertyChanged(nameof(this.Subtitle));
                this.OnPropertyChanged(nameof(this.SubtitleIsError));
                this.OnPropertyChanged(nameof(this.Announcement));
            }
        }

        partial void OnSearchTextChanged(string value)
        {
            this.described = null;
            this.SetStatus(string.Empty, false);
            this.RefreshEntries();
        }

        partial void OnOnlyDifferentChanged(bool value) => this.RefreshEntries();

        private static string KeysEntryKey(string action) => "Shortcut." + action + ".Keys";

        private static string EnabledEntryKey(string action) => "Shortcut." + action + ".On";

        private void RaiseSubtitle()
        {
            this.OnPropertyChanged(nameof(this.Subtitle));
            this.OnPropertyChanged(nameof(this.SubtitleIsError));
            this.OnPropertyChanged(nameof(this.Announcement));
        }

        private bool Matches(SettingEntry entry)
        {
            var query = this.SearchText.Trim();
            if (query.Length == 0)
            {
                return true;
            }

            var text = string.Join(' ', entry.Title, entry.Help, entry.ReadWords(), entry.ValueText);
            return CultureInfo.CurrentCulture.CompareInfo.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        }

        // Every line is written again: there are few, and one that stayed behind would be a wrong answer.
        private void RefreshEntries()
        {
            if (this.Entries == null)
            {
                return;
            }

            foreach (var entry in this.Entries.Values)
            {
                entry.Title = entry.ReadTitle();
                entry.Help = entry.ReadHelp();
                var value = entry.Read(this.Settings);
                var saved = entry.Read(this.savedSettingsSnapshot);
                var initial = entry.Read(this.defaultSettings);
                entry.ValueText = entry.Format(value);
                entry.SavedText = entry.Format(saved);
                entry.DefaultText = entry.Format(initial);
                entry.IsPending = entry.HasValue && !Equals(value, saved);
                entry.IsDifferent = entry.CountsAsDifferent && !Equals(value, initial);
                entry.IsAvailable = entry.Available?.Invoke(this.Settings) ?? true;
            }

            foreach (var entry in this.Entries.Values)
            {
                // A shortcut is one line with two entries: its combination and its switch stay lit or fade together.
                var different = entry.IsDifferent;
                var found = this.Matches(entry);
                if (entry.Group == "Shortcuts" && entry.Key.StartsWith("Shortcut.", StringComparison.Ordinal))
                {
                    var action = entry.Key.Split('.')[1];
                    var keys = this.Entries[KeysEntryKey(action)];
                    var enabled = this.Entries[EnabledEntryKey(action)];
                    different = keys.IsDifferent || enabled.IsDifferent;
                    found = this.Matches(keys) || this.Matches(enabled);
                }

                entry.IsDimmed = (this.OnlyDifferent && !different) || !found;
            }

            foreach (var (name, group) in this.Groups)
            {
                group.IsDimmed = this.Entries.Values.Where(entry => entry.Group == name).All(entry => entry.IsDimmed);
            }

            this.PendingEntries = this.Entries.Values.Where(entry => entry.IsPending).ToArray();
            this.HasOtherChanges = this.HasUnsavedChanges && (this.PendingEntries.Count == 0 || this.HasChangesOutsideTheSheet());
            this.OnPropertyChanged(nameof(this.PendingCount));
            this.OnPropertyChanged(nameof(this.PendingCountText));
            this.OnPropertyChanged(nameof(this.VersionText));
            this.RaiseSubtitle();
        }

        private bool HasChangesOutsideTheSheet()
        {
            var covered = this.Entries.Values.Where(entry => entry.HasValue).Select(entry => entry.Key)
                .Concat(["KeyboardShortcuts", "HasUserThemePreference", "Id", "CreatedAt", "UpdatedAt"])
                .ToHashSet(StringComparer.Ordinal);
            var current = JsonSerializer.SerializeToNode(this.Settings)!.AsObject();
            var saved = JsonSerializer.SerializeToNode(this.savedSettingsSnapshot)!.AsObject();
            return current.Any(property => !covered.Contains(property.Key) && !JsonNode.DeepEquals(property.Value, saved[property.Key]));
        }

        private void RefreshAssignmentChoices()
        {
            AssignmentChoice Choice(CpuAssignmentMode mode, string summary) => new(
                mode,
                this.GetLocalizedString($"CpuAssignmentMode_{mode}", mode.ToString()),
                this.GetLocalizedString($"CpuAssignmentMode_{mode}Summary", summary),
                this.GetLocalizedString($"CpuAssignmentMode_{mode}Tooltip", summary));

            this.AssignmentChoices =
            [
                Choice(CpuAssignmentMode.AffinityMask, "Cannot leave the chosen cores"),
                Choice(CpuAssignmentMode.CpuSets, "Prefers them, Windows may use the others"),
                Choice(CpuAssignmentMode.IdealProcessor, "One suggested core for each thread"),
                Choice(CpuAssignmentMode.Automatic, "CPU Sets, affinity only if needed"),
            ];
        }

        private void OnShortcutMasksChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            this.RefreshShortcutMasks();
            this.RefreshEntries();
        }

        private void RefreshShortcutMasks()
        {
            var none = new ShortcutMaskChoice(string.Empty, this.GetLocalizedString("SettingsView_None", "None"), [], this.coreMap);
            var masks = this.coreMaskService?.AvailableMasks.Select(mask => new ShortcutMaskChoice(
                mask.Id,
                mask.Name,
                mask.BoolMask.Select((selected, index) => (selected, index)).Where(core => core.selected).Select(core => core.index).ToArray(),
                this.coreMap));
            this.ShortcutMaskChoices = [none, .. masks ?? []];
        }

        private Dictionary<string, SettingEntry> CreateEntries()
        {
            var entries = new Dictionary<string, SettingEntry>(StringComparer.Ordinal);

            Func<string> Text(string key, string fallback) => () => this.GetLocalizedString(key, fallback);

            string OnOff(object? value) => value is true
                ? this.GetLocalizedString("SettingsView_On", "On")
                : this.GetLocalizedString("SettingsView_Off", "Off");

            void Add(SettingEntry entry) => entries.Add(entry.Key, entry);

            void Value<T>(
                string key,
                string group,
                Func<string> title,
                Func<string> help,
                Func<ApplicationSettingsModel, T> read,
                Action<T> write,
                Func<object?, string> format,
                Func<ApplicationSettingsModel, bool>? available = null,
                Func<string>? words = null,
                bool counts = true) => Add(new SettingEntry(key, group)
                {
                    ReadTitle = title,
                    ReadHelp = help,
                    ReadWords = words ?? (() => string.Empty),
                    Read = settings => read(settings),
                    Write = source => write(read(source)),
                    Format = format,
                    Available = available,
                    CountsAsDifferent = counts,
                });

            void Switch(
                string key,
                string group,
                (string Key, string Fallback) title,
                (string Key, string Fallback) help,
                Func<ApplicationSettingsModel, bool> read,
                Action<bool> write,
                Func<ApplicationSettingsModel, bool>? available = null,
                Func<string>? words = null) =>
                Value(key, group, Text(title.Key, title.Fallback), Text(help.Key, help.Fallback), read, write, OnOff, available, words);

            void Number(
                string key,
                string group,
                (string Key, string Fallback) title,
                (string Key, string Fallback) help,
                Func<ApplicationSettingsModel, int> read,
                Action<int> write,
                Func<int, string> format,
                Func<ApplicationSettingsModel, bool>? available = null,
                Func<string>? words = null) =>
                Value(key, group, Text(title.Key, title.Fallback), Text(help.Key, help.Fallback), read, write, value => format((int)value!), available, words);

            static string Seconds(int milliseconds) => (milliseconds / 1000.0).ToString("0.#", CultureInfo.CurrentCulture) + " s";

            void Action(string key, string group, Func<string> title, Func<string> help, Func<string>? words = null) =>
                Add(new SettingEntry(key, group) { ReadTitle = title, ReadHelp = help, ReadWords = words ?? (() => string.Empty) });

            // Startup and window
            Switch("AutostartWithWindows", "Startup", ("SettingsView_StartWithWindows", "Start with Windows"),
                ("SettingsView_AutostartDescription", "ThreadPilot opens by itself when Windows starts."),
                s => s.AutostartWithWindows, v => this.Settings.AutostartWithWindows = v);
            Switch("StartMinimized", "Startup", ("SettingsView_StartMinimized", "Open minimized"),
                ("SettingsView_StartMinimizedHelp", "When Windows starts it stays in the notification area, without opening the window."),
                s => s.StartMinimized, v => this.Settings.StartMinimized = v, s => s.AutostartWithWindows);
            Switch("ShowTrayIcon", "Startup", ("SettingsView_ShowTrayIcon", "Notification area icon"),
                ("SettingsView_ShowTrayIconHelp", "Shows ThreadPilot next to the clock."),
                s => s.ShowTrayIcon, v => this.Settings.ShowTrayIcon = v);
            Switch("MinimizeToTray", "Startup", ("SettingsView_MinimizeToTray", "Minimize to notification area"),
                ("SettingsView_MinimizeToTrayHelp", "Minimizing takes the window off the taskbar."),
                s => s.MinimizeToTray, v => this.Settings.MinimizeToTray = v, s => s.ShowTrayIcon);
            Switch("CloseToTray", "Startup", ("SettingsView_CloseToTray", "Stay open when you press X"),
                ("SettingsView_CloseToTrayHelp", "Closing the window keeps ThreadPilot in the notification area, still applying the rules."),
                s => s.CloseToTray, v => this.Settings.CloseToTray = v, s => s.ShowTrayIcon,
                Text("SettingsView_SearchClose", "close exit quit"));

            // Appearance: a language and a theme are tastes, not departures from the default.
            Value("Language", "Appearance", Text("SettingsView_Language", "Language"),
                Text("SettingsView_LanguageDescription", "Changes the whole interface, previewed at once."),
                s => s.Language, v => this.Settings.Language = v,
                value => OwnName(this.LanguageFullName((string)value!)),
                words: () => this.LanguageFullName(this.Settings.Language), counts: false);
            Value("UseDarkTheme", "Appearance", Text("SettingsView_Theme", "Theme"),
                Text("SettingsView_ThemeDescription", "Applies to the whole app, previewed at once."),
                s => s.UseDarkTheme, this.TakeTheme,
                value => value is true
                    ? this.GetLocalizedString("Settings_ThemeDark", "Dark")
                    : this.GetLocalizedString("Settings_ThemeLight", "Light"),
                words: Text("SettingsView_SearchTheme", "theme dark light"), counts: false);

            // Advanced
            Switch("EnableCommandLineControl", "Advanced", ("SettingsView_CommandLineControl", "tp command in the terminal"),
                ("SettingsView_CommandLineControlDescription", "Reads ThreadPilot from any terminal. Changes need an administrator terminal."),
                s => s.EnableCommandLineControl, v => this.Settings.EnableCommandLineControl = v,
                words: Text("SettingsView_SearchCommandLine", "cli command line"));
            Switch("EnableDebugLogging", "Advanced", ("SettingsView_DebugLogging", "Debug log"),
                ("SettingsView_DebugLoggingHelp", "Writes more detail to the log, useful when you report a problem."),
                s => s.EnableDebugLogging, v => this.Settings.EnableDebugLogging = v);
            Switch("EnablePerformanceCounters", "Advanced", ("SettingsView_PerformanceCounters", "Performance counters"),
                ("SettingsView_PerformanceCountersHelp", "Turns on the Windows performance counters."),
                s => s.EnablePerformanceCounters, v => this.Settings.EnablePerformanceCounters = v);

            // Processes
            Number("PollingIntervalMs", "Processes", ("SettingsView_PollingInterval", "Refresh the list every"),
                ("SettingsView_PollingIntervalHelp", "From 1 to 30 seconds. A short interval uses a little more."),
                s => s.PollingIntervalMs, v => this.Settings.PollingIntervalMs = v, Seconds,
                words: Text("SettingsView_SearchPolling", "interval refresh polling"));
            Number("IoRefreshIntervalMs", "Processes", ("SettingsView_IoRefreshInterval", "Network and disk every"),
                ("SettingsView_IoRefreshIntervalHelp", "From 1 to 10 seconds, only while those columns are on screen."),
                s => s.IoRefreshIntervalMs, v => this.Settings.IoRefreshIntervalMs = v, Seconds,
                words: Text("SettingsView_SearchPolling", "interval refresh polling"));
            Switch("ClearMasksOnClose", "Processes", ("SettingsView_ResetProcessChangesOnExit", "Undo changes on exit"),
                ("SettingsView_ResetProcessChangesOnExitDescription", "When you close ThreadPilot, cores and priorities go back to how they were."),
                s => s.ClearMasksOnClose, v => this.Settings.ClearMasksOnClose = v);
            Switch("EnableSelfLowImpactMode", "Processes", ("SettingsView_LowImpactMode", "Low impact in background"),
                ("SettingsView_LowImpactDescription", "Lowers ThreadPilot's own priority while it is minimized."),
                s => s.EnableSelfLowImpactMode, v => this.Settings.EnableSelfLowImpactMode = v);

            // Rules and CPU
            Switch("ApplyPersistentRulesOnProcessStart", "Rules", ("SettingsView_ApplyOnStart", "Apply rules at start"),
                ("SettingsView_ApplyOnStartDescription", "Each time a program starts while ThreadPilot is open. No service is installed."),
                s => s.ApplyPersistentRulesOnProcessStart, v => this.Settings.ApplyPersistentRulesOnProcessStart = v);
            Switch("EnableWmiMonitoring", "Rules", ("SettingsView_EnableWmi", "WMI process events"),
                ("SettingsView_WmiDescription", "Windows tells ThreadPilot when a program opens or closes."),
                s => s.EnableWmiMonitoring, v => this.Settings.EnableWmiMonitoring = v);
            Switch("EnableFallbackPolling", "Rules", ("SettingsView_EnableFallback", "Backup check"),
                ("SettingsView_FallbackDescription", "Checks the programs at regular intervals if WMI events do not work."),
                s => s.EnableFallbackPolling, v => this.Settings.EnableFallbackPolling = v,
                words: Text("SettingsView_SearchPolling", "interval refresh polling"));
            Number("FallbackPollingIntervalMs", "Rules", ("SettingsView_FallbackPollingInterval", "Check every"),
                ("SettingsView_FallbackIntervalHelp", "Interval of the backup check, from 5 to 60 seconds."),
                s => s.FallbackPollingIntervalMs, v => this.Settings.FallbackPollingIntervalMs = v, Seconds,
                s => s.EnableFallbackPolling, Text("SettingsView_SearchPolling", "interval refresh polling"));
            Value("DefaultCpuAssignmentMode", "Rules", Text("SettingsView_DefaultCpuAssignment", "Assignment"),
                Text("SettingsView_CpuAssignmentDescription", "How binding the choice of cores is. A rule can say otherwise."),
                s => s.DefaultCpuAssignmentMode, v => this.Settings.DefaultCpuAssignmentMode = v,
                value => this.GetLocalizedString("CpuAssignmentMode_" + value, value!.ToString()!),
                words: Text("SettingsView_SearchAssignment", "affinity mask cores"));
            Add(new SettingEntry("ReservedCpuSets", "Rules")
            {
                ReadTitle = Text("SettingsView_ReservedCpuSets", "Reserved CPU Sets"),
                ReadHelp = () => this.GetLocalizedString("SettingsView_ReservedCpuSetsWarning", "Read-only here.") + " " +
                    this.GetLocalizedString("SettingsView_ReservedCpuSetsTooltip", "ThreadPilot does not change ReservedCpuSets."),
                Read = _ => this.ReservedCpuSetsStatus,
            });

            // Settings and rules in a file
            Action("SettingsFile", "File", Text("SettingsView_GroupFile", "Settings and rules in a file"),
                () => this.GetLocalizedString("SettingsView_BackupDescription", "Save settings and rules to a file, or take them back from one.") +
                    " " + this.GetLocalizedString("SettingsView_ResetDescription", "Reset everything takes effect when you save."),
                () => this.GetLocalizedString("SettingsView_ExportConfig", "Export") + " " +
                    this.GetLocalizedString("SettingsView_ImportConfig", "Import") + " " +
                    this.GetLocalizedString("SettingsView_ResetDefaults", "Reset everything"));

            // Notifications
            Switch("EnableNotifications", "Notifications", ("SettingsView_EnableNotifications", "Notifications"),
                ("SettingsView_EnableNotificationsHelp", "Turns every ThreadPilot notice on or off."),
                s => s.EnableNotifications, v => this.Settings.EnableNotifications = v);
            Value("NotificationLevel", "Notifications", Text("SettingsView_NotificationLevel", "Level"),
                Text("SettingsView_NotificationLevelHelp", "Which notices to show."),
                s => s.NotificationLevel, v => this.Settings.NotificationLevel = v,
                value => value switch
                {
                    NotificationLevelProfile.Silent => this.GetLocalizedString("SettingsView_NotificationLevelSilent", "Silent"),
                    NotificationLevelProfile.WarningsAndErrorsOnly =>
                        this.GetLocalizedString("SettingsView_NotificationLevelWarningsErrors", "Warnings and errors"),
                    _ => this.GetLocalizedString("SettingsView_NotificationLevelAll", "All"),
                },
                s => s.EnableNotifications);
            Switch("EnableToastNotifications", "Notifications", ("SettingsView_EnableToast", "Windows notifications too"),
                ("SettingsView_EnableToastHelp", "Uses Windows notifications for automatic events."),
                s => s.EnableToastNotifications, v => this.Settings.EnableToastNotifications = v, s => s.EnableNotifications);
            Switch("QuietNotificationsDuringGameBoost", "Notifications", ("SettingsView_QuietDuringGameBoost", "Silent during Game Boost"),
                ("SettingsView_QuietHelp", "During Game Boost they go to the notification center without showing over the game."),
                s => s.QuietNotificationsDuringGameBoost, v => this.Settings.QuietNotificationsDuringGameBoost = v,
                s => s.EnableNotifications && s.EnableToastNotifications);

            (string Key, string Fallback) typeHelp = ("SettingsView_NotifyTypeHelp", "Tells you about this kind of event.");
            Switch("EnablePowerPlanChangeNotifications", "Notifications", ("SettingsView_NotifyPowerPlan", "Plan changes"), typeHelp,
                s => s.EnablePowerPlanChangeNotifications, v => this.Settings.EnablePowerPlanChangeNotifications = v, s => s.EnableNotifications);
            Switch("EnableProcessMonitoringNotifications", "Notifications", ("SettingsView_NotifyProcess", "Processes"), typeHelp,
                s => s.EnableProcessMonitoringNotifications, v => this.Settings.EnableProcessMonitoringNotifications = v, s => s.EnableNotifications);
            Switch("EnableErrorNotifications", "Notifications", ("SettingsView_NotifyError", "Errors"), typeHelp,
                s => s.EnableErrorNotifications, v => this.Settings.EnableErrorNotifications = v, s => s.EnableNotifications);
            Switch("EnableGameBoostNotifications", "Notifications", ("SettingsView_NotifyGameBoost", "Game Boost"), typeHelp,
                s => s.EnableGameBoostNotifications, v => this.Settings.EnableGameBoostNotifications = v, s => s.EnableNotifications);
            Action("NotificationActions", "Notifications", Text("SettingsView_TestNotification", "Send a test"),
                Text("SettingsView_WindowsNotificationsHint", "Sound, duration and priority are set in Windows."),
                Text("SettingsView_OpenWindowsNotificationSettings", "Sound and duration"));
            Switch("EnableNotificationHistory", "Notifications", ("SettingsView_NotificationHistory", "History"),
                ("SettingsView_NotificationHistoryHelp", "Keeps past notices on the Activity page."),
                s => s.EnableNotificationHistory, v => this.Settings.EnableNotificationHistory = v);
            Number("MaxNotificationHistoryItems", "Notifications", ("SettingsView_MaxHistory", "Maximum items"),
                ("SettingsView_MaxHistoryHelp", "From 10 to 1000 notices kept."),
                s => s.MaxNotificationHistoryItems, v => this.Settings.MaxNotificationHistoryItems = v,
                value => value.ToString(CultureInfo.CurrentCulture), s => s.EnableNotificationHistory);

            // Updates
            Func<string> updates = () => this.GetLocalizedString(
                "SettingsView_UpdatesDescription",
                "Uses the official releases on GitHub. Latest version: {0}. Last check: {1}.",
                this.LatestUpdateVersion,
                this.LastUpdateCheckText);
            Value("EnableAutomaticUpdateChecks", "Updates", Text("SettingsView_EnableAutomaticUpdateChecks", "Check at startup"), updates,
                s => s.EnableAutomaticUpdateChecks, v => this.Settings.EnableAutomaticUpdateChecks = v, OnOff);
            Switch("IncludePrereleaseUpdates", "Updates", ("SettingsView_IncludePrereleaseUpdates", "Preview versions"),
                ("SettingsView_PrereleaseHelp", "Includes versions that are not final yet."),
                s => s.IncludePrereleaseUpdates, v => this.Settings.IncludePrereleaseUpdates = v);
            Action("UpdateActions", "Updates", () => this.VersionText, updates,
                () => this.GetLocalizedString("SettingsView_CheckUpdates", "Check now") + " " +
                    this.GetLocalizedString("SettingsView_DownloadInstallUpdate", "Download and install"));

            // Shortcuts: the combination and the switch of each action are two values of the same line.
            if (this.keyboardShortcutService != null)
            {
                foreach (var action in this.keyboardShortcutService.GetDefaultShortcuts().Keys.ToArray())
                {
                    var title = this.ShortcutTitle(action);
                    var help = action == ShortcutActions.ApplyGameMask
                        ? Text("SettingsView_ShortcutCpuMaskHint", "Uses the mask chosen below. It stays off until you choose one.")
                        : Text("SettingsView_ShortcutsDescription", "Works in any program. Click the keys to change the combination.");

                    KeyboardShortcut Of(ApplicationSettingsModel settings) =>
                        this.GetEffectiveShortcuts(settings.KeyboardShortcuts).First(shortcut => shortcut.ActionName == action);
                    ShortcutSettingsRow? Row() => this.ShortcutRows.FirstOrDefault(row => row.ActionName == action);

                    Value(KeysEntryKey(action), "Shortcuts", title, help,
                        s => (Of(s).Modifiers, Of(s).Key),
                        gesture => Row()?.SetGesture(gesture.Modifiers, gesture.Key),
                        value =>
                        {
                            var (modifiers, key) = ((ModifierKeys, Key))value!;
                            return string.Join(" + ", ShortcutSettingsRow.GestureFor(modifiers, key));
                        });
                    Value(EnabledEntryKey(action), "Shortcuts", title, help,
                        s => Of(s).IsEnabled,
                        v =>
                        {
                            if (Row() is { } row)
                            {
                                row.IsEnabled = v;
                            }
                        },
                        OnOff,
                        action == ShortcutActions.ApplyGameMask
                            ? s => s.ShortcutCpuMaskId.Length > 0 || Of(s).IsEnabled
                            : null);
                }
            }

            Value("ShortcutCpuMaskId", "Shortcuts", Text("SettingsView_ShortcutCpuMask", "Mask to apply"),
                Text("SettingsView_ShortcutCpuMaskHint", "Uses the mask chosen below. It stays off until you choose one."),
                s => s.ShortcutCpuMaskId ?? string.Empty, v => this.Settings.ShortcutCpuMaskId = v,
                value => this.ShortcutMaskChoices.FirstOrDefault(choice => choice.Id == (string)value!)?.Name ?? (string)value!,
                words: Text("SettingsView_SearchShortcutMask", "shortcut cores"));

            return entries;
        }

        private Func<string> ShortcutTitle(string action)
        {
            var (key, fallback) = action switch
            {
                ShortcutActions.ShowMainWindow => ("SettingsView_ShortcutShowWindow", "Show or hide ThreadPilot"),
                ShortcutActions.ToggleMonitoring => ("SettingsView_ShortcutMonitoring", "Turn monitoring on or off"),
                ShortcutActions.PowerPlanHighPerformance => ("SettingsView_ShortcutPerformance", "Switch to High performance"),
                ShortcutActions.OpenTrayMenu => ("SettingsView_ShortcutOpenTrayMenu", "Open the notification area menu"),
                ShortcutActions.OpenTweaks => ("SettingsView_ShortcutTweaks", "Open System Tweaks"),
                ShortcutActions.ApplyGameMask => ("SettingsView_ShortcutApplyGameMask", "Apply the mask to the current game"),
                ShortcutActions.ClearGameMask => ("SettingsView_ShortcutClearGameMask", "Remove the mask from the current game"),
                _ => (action, action),
            };
            return () => this.GetLocalizedString(key, fallback);
        }

        private void TakeTheme(bool useDarkTheme)
        {
            this.Settings.UseDarkTheme = useDarkTheme;

            // Choosing a theme also records that it was chosen: going back to the saved one takes that back too.
            if (useDarkTheme == this.savedSettingsSnapshot.UseDarkTheme)
            {
                this.Settings.HasUserThemePreference = this.savedSettingsSnapshot.HasUserThemePreference;
            }
        }

        // "Italiano (Italian)" lists the language; as a value the name in its own words is enough.
        internal static string OwnName(string fullName) =>
            fullName.EndsWith(')') && fullName.LastIndexOf(" (", StringComparison.Ordinal) is var end and > 0
                ? fullName[..end]
                : fullName;

        private string LanguageFullName(string language) => this.GetLocalizedString(LanguageNameKey(language), language);

        private static string LanguageNameKey(string language) => language.Length == 5
            ? "SettingsView_Language" + char.ToUpperInvariant(language[0]) + language[1] + language[3] + char.ToLowerInvariant(language[4])
            : language;
    }
}
