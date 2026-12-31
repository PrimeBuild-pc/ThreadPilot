/*
 * ThreadPilot - live summary in the Processes page header.
 */
namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public partial class ProcessViewModel
    {
        private IReadOnlyList<PersistentProcessRule> summaryRules = [];

        [ObservableProperty]
        private string listSummaryText = string.Empty;

        private async Task ReloadSummaryRulesAsync()
        {
            if (this.persistentRuleStore == null)
            {
                return;
            }

            try
            {
                this.summaryRules = await this.persistentRuleStore.LoadAsync().ConfigureAwait(false) ?? [];
                await InvokeOnUiAsync(() =>
                {
                    this.UpdateListSummary();
                    this.UpdateRulePreview();
                });
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not count the processes with rules");
            }
        }

        private bool hasColorTags;

        private void UpdateColorTags()
        {
            if (this.persistentRuleMatcher == null)
            {
                return;
            }

            var resolver = new ColorTagResolver(
                this.persistentRuleMatcher,
                this.summaryRules,
                this.associationService.Configuration?.Associations ?? [],
                this.coreMaskService.AvailableMasks ?? []);
            if (resolver.IsEmpty && !this.hasColorTags)
            {
                return;
            }

            this.hasColorTags = !resolver.IsEmpty;
            foreach (var process in this.Processes)
            {
                var tag = resolver.Resolve(process);
                process.TagActive = tag.Active;
                process.TagColor = tag.Color;
            }
        }

        private void UpdateListSummary()
        {
            this.UpdateColorTags();
            var matcher = this.persistentRuleMatcher;
            var rules = this.summaryRules;
            // While only the first batches are loaded, a count would look like the total but not be it.
            object withRules = matcher == null || rules.Count == 0
                ? 0
                : this.HasMoreBatches
                    ? "…"
                    : this.Processes.Count(process => rules.Any(rule => matcher.IsMatch(rule, process)));
            var gameBoost = this.settingsService?.Settings.GameBoostEnabled == true
                ? this.UiText("ProcessView_SummaryGameBoostOn", "Game Boost on")
                : this.UiText("ProcessView_SummaryGameBoostOff", "Game Boost off");
            this.ListSummaryText = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                this.UiText("ProcessView_Summary", "Running: {0} · With rules: {1} · {2}"),
                Math.Max(this.TotalProcessCount, this.Processes.Count),
                withRules,
                gameBoost);
        }
    }
}
