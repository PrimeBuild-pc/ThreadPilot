namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.ComponentModel;
    using System.Linq;
    using System.Threading.Tasks;
    using System.Windows;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Services;

    /// <summary>"Apply suggested" on the Tweaks page: preview, apply, and undo of the last apply.</summary>
    public partial class SystemTweaksViewModel
    {
        // shortcut: kept in memory, so Undo is gone once ThreadPilot closes; persist it if users ask.
        private readonly List<(SystemTweakItem Item, bool Previous, bool WasUnset)> undoStates = new();
        private bool isApplyingSuggested;

        internal Func<string, string, bool> ConfirmChanges { get; set; } = (message, title) =>
            ThreadPilot.Helpers.AppMessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question)
                == MessageBoxResult.OK;

        public string PageSummary
        {
            get
            {
                // Settings not read yet, or without a suggestion, are not counted.
                var compared = this.TweakItems.Count(item => item.Suggestion != TweakSuggestion.None);
                return compared == 0
                    ? this.Localize("SystemTweaksView_Subtitle", "Windows settings that affect performance.")
                    : this.Localize(
                        "SystemTweaksView_SummaryFormat",
                        "As suggested: {0} of {1}",
                        this.TweakItems.Count(item => item.Suggestion == TweakSuggestion.Matches),
                        compared);
            }
        }

        /// <summary>Label of the apply button, with the number of settings it would change.</summary>
        public string ApplySuggestedText
        {
            get
            {
                var label = this.Localize("SystemTweaksView_ApplySuggested", "Apply suggested");
                var count = this.TweakItems.Count(item => item.Suggestion == TweakSuggestion.Differs);
                return count == 0 ? label : $"{label} ({count})";
            }
        }

        private bool CanApplySuggested() =>
            !this.isApplyingSuggested && this.TweakItems.Any(item => item.Suggestion == TweakSuggestion.Differs);

        private bool CanUndoSuggested() => !this.isApplyingSuggested && this.undoStates.Count > 0;

        [RelayCommand(CanExecute = nameof(CanApplySuggested))]
        private async Task ApplySuggestedAsync()
        {
            this.SetApplyingSuggested(true);
            try
            {
                // The preview must show what Windows has now, not what it had when the page opened.
                await this.RefreshAllTweaksAsync();
                var changes = this.TweakItems.Where(item => item.Suggestion == TweakSuggestion.Differs)
                    .Select(item => (Item: item, Target: !item.IsEnabled))
                    .ToList();
                if (changes.Count == 0)
                {
                    this.RefreshStatusText = this.Localize("SystemTweaks_NothingToApply", "Every setting with a suggestion already matches it.");
                    return;
                }

                var lines = changes.Select(change =>
                    this.Localize("SystemTweaks_ChangeFormat", "• {0}: {1} → {2}", change.Item.Name, this.OnOff(!change.Target), this.OnOff(change.Target))
                    + (SystemTweakActions.NeedsRestart(change.Item.TweakType)
                        ? $" ({this.Localize("SystemTweaks_StatusRestartRequired", "Restart required")})"
                        : string.Empty));
                if (!this.ConfirmChanges(
                    this.Localize("SystemTweaks_ConfirmApplyIntro", "These settings will change:")
                        + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, lines),
                    this.Localize("SystemTweaks_ConfirmApplyTitle", "Apply suggested settings")))
                {
                    return;
                }

                var changed = new List<(SystemTweakItem Item, bool Previous, bool WasUnset)>();
                var failed = new List<string>();
                foreach (var (item, target) in changes)
                {
                    var wasUnset = item.IsUnset;
                    var success = await this.TrySetAsync(item, target);

                    // A failed change can still have written something: undo covers it unless the state is unchanged.
                    if (success || !item.IsAvailable || item.IsEnabled == target)
                    {
                        changed.Add((item, !target, wasUnset));
                    }

                    if (!success)
                    {
                        failed.Add(item.Name);
                    }
                }

                if (changed.Count > 0)
                {
                    this.undoStates.Clear();
                    this.undoStates.AddRange(changed);
                }

                await this.ReportAsync(
                    changes.Count - failed.Count,
                    failed,
                    ("SystemTweaks_AppliedFormat", "Settings changed: {0}."),
                    ("SystemTweaks_ApplyFailedFormat", "Settings changed: {0}. Failed: {1}"));
            }
            finally
            {
                this.SetApplyingSuggested(false);
            }
        }

        [RelayCommand(CanExecute = nameof(CanUndoSuggested))]
        private async Task UndoSuggestedAsync()
        {
            this.SetApplyingSuggested(true);
            try
            {
                var total = this.undoStates.Count;
                var failed = new List<string>();
                foreach (var state in this.undoStates.ToList())
                {
                    // What could not be restored stays in the list, so Undo can be tried again.
                    if (await this.TrySetAsync(state.Item, state.Previous, state.WasUnset))
                    {
                        this.undoStates.Remove(state);
                    }
                    else
                    {
                        failed.Add(state.Item.Name);
                    }
                }

                await this.ReportAsync(
                    total - failed.Count,
                    failed,
                    ("SystemTweaks_UndoneFormat", "Settings restored: {0}."),
                    ("SystemTweaks_UndoFailedFormat", "Settings restored: {0}. Failed: {1}"));
            }
            finally
            {
                this.SetApplyingSuggested(false);
            }
        }

        // reset removes the stored value instead of writing one; only windowed optimizations report IsUnset.
        private async Task<bool> TrySetAsync(SystemTweakItem item, bool enabled, bool reset = false)
        {
            var success = false;
            try
            {
                success = reset
                    ? await this.systemTweaksService.ResetWindowedOptimizationsAsync()
                    : await this.systemTweaksService.SetAsync(item.TweakType, enabled);
            }
            catch (Exception ex)
            {
                this.Logger.LogError(ex, "Error setting tweak {TweakName}", item.Name);
            }

            await this.UpdateTweakItemStatusAsync(item);
            item.RefreshIsEnabled();
            await this.LogUserActionAsync(
                success ? "SystemTweakApplied" : "SystemTweakFailed",
                (success, enabled) switch
                {
                    (true, true) => UiText.Text("Activity_Enabled", "{0} enabled", item.Name),
                    (true, false) => UiText.Text("Activity_Disabled", "{0} disabled", item.Name),
                    (false, true) => UiText.Text("SystemTweaks_StatusEnableFailedFormat", "Failed to enable {0}", item.Name),
                    (false, false) => UiText.Text("SystemTweaks_StatusDisableFailedFormat", "Failed to disable {0}", item.Name),
                },
                item.TweakType.ToString());
            return success;
        }

        private async Task ReportAsync(int done, List<string> failed, (string Key, string Fallback) success, (string Key, string Fallback) failure)
        {
            var message = failed.Count == 0
                ? this.Localize(success.Key, success.Fallback, done)
                : this.Localize(failure.Key, failure.Fallback, done, string.Join(", ", failed));
            this.RefreshStatusText = message;
            if (failed.Count == 0)
            {
                await this.notificationService.ShowSuccessNotificationAsync(
                    this.Localize("SystemTweaks_NotifyUpdatedTitle", "System Tweak Updated"), message);
            }
            else
            {
                await this.notificationService.ShowErrorNotificationAsync(
                    this.Localize("SystemTweaks_NotifyFailedTitle", "System Tweak Failed"), message);
            }
        }

        private void SetApplyingSuggested(bool value)
        {
            this.isApplyingSuggested = value;
            this.ApplySuggestedCommand.NotifyCanExecuteChanged();
            this.UndoSuggestedCommand.NotifyCanExecuteChanged();
        }

        private string OnOff(bool enabled) =>
            this.Localize(enabled ? "SystemTweaks_ToggleOn" : "SystemTweaks_ToggleOff", enabled ? "On" : "Off");

        private void OnTweakItemChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is SystemTweakItem item
                && e.PropertyName is not (nameof(SystemTweakItem.Suggestion) or nameof(SystemTweakItem.SuggestionText)))
            {
                this.UpdateSuggestion(item);
            }
        }

        private void UpdateSuggestion(SystemTweakItem item)
        {
            // An empty status means the setting has not been read yet.
            var suggested = SystemTweakActions.Suggested(item.TweakType);
            var readable = item.IsAvailable && item.StatusText.Length > 0;
            var previous = item.Suggestion;
            item.Suggestion = suggested == null || !readable ? TweakSuggestion.None
                : suggested == item.IsEnabled ? TweakSuggestion.Matches
                : TweakSuggestion.Differs;
            if (item.Suggestion != previous)
            {
                this.OnPropertyChanged(nameof(this.PageSummary));
                this.OnPropertyChanged(nameof(this.ApplySuggestedText));
                this.ApplySuggestedCommand.NotifyCanExecuteChanged();
            }

            var advice = item.Suggestion switch
            {
                TweakSuggestion.Matches => this.Localize("SystemTweaks_SuggestionMatchesFormat", "Matches the suggested state ({0})", this.OnOff(suggested!.Value)),
                TweakSuggestion.Differs => this.Localize("SystemTweaks_SuggestionDiffersFormat", "Differs from the suggested state ({0})", this.OnOff(suggested!.Value)),
                _ => this.Localize("SystemTweaks_SuggestionNone", "No suggested state"),
            };
            item.SuggestionText = string.Join(". ", new[] { item.Name, item.StatusText, advice }.Where(part => part.Length > 0));
        }
    }
}
