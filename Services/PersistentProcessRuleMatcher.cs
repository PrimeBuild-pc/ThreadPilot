/*
 * ThreadPilot - persistent process rule matcher.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.IO;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    public interface IPersistentProcessRuleMatcher
    {
        bool IsMatch(PersistentProcessRule rule, ProcessModel process);
    }

    public sealed class PersistentProcessRuleMatcher : IPersistentProcessRuleMatcher
    {
        private readonly IApplicationSettingsService? settingsService;

        // The settings carry the user's own game and never-a-game lists, which the all-games rule follows.
        public PersistentProcessRuleMatcher(IApplicationSettingsService? settingsService = null) =>
            this.settingsService = settingsService;

        public bool IsMatch(PersistentProcessRule rule, ProcessModel process)
        {
            ArgumentNullException.ThrowIfNull(rule);
            ArgumentNullException.ThrowIfNull(process);

            if (!rule.IsEnabled)
            {
                return false;
            }

            if (rule.AppliesToAllGames)
            {
                return this.IsGame(process);
            }

            var rulePath = NormalizePath(rule.ExecutablePath);
            if (!string.IsNullOrWhiteSpace(rulePath))
            {
                var processPath = NormalizePath(process.ExecutablePath);
                return !string.IsNullOrWhiteSpace(processPath) &&
                    PathPatternMatcher.IsPathMatch(rulePath, processPath);
            }

            return !string.IsNullOrWhiteSpace(rule.ProcessName) &&
                string.Equals(rule.ProcessName.Trim(), process.Name?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // Same answer as Game Boost: a game listed for Intel APO counts even outside the game libraries.
        private bool IsGame(ProcessModel process)
        {
            var settings = this.settingsService?.Settings;
            return (settings != null && GameBoostProcessLists.IsApoGame(settings, process.Name, process.ExecutablePath))
                || GameBoostProcessLists.IsGame(process.Name, process.ExecutablePath, settings?.GameBoostManualGames, settings?.GameBoostExcludedGames);
        }

        private static string? NormalizePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            var trimmed = path.Trim();
            if (!PathPatternMatcher.HasWildcard(trimmed))
            {
                try
                {
                    trimmed = Path.GetFullPath(trimmed);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    // Keep matching best-effort for inaccessible or malformed process paths.
                }
            }

            return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
