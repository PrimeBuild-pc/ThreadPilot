namespace ThreadPilot.Services.Cli
{
    /// <summary>
    /// One change a write command made or, with --dry-run, would make: the same shape for every write, so scripts read
    /// one schema. Status: applied, unchanged, would-change, failed (tp exits 1 when any change failed).
    /// </summary>
    public sealed record CliChange(string Target, string Setting, string? Before, string? After, string Status, string? Message = null)
    {
        public const string Applied = "applied";
        public const string Unchanged = "unchanged";
        public const string WouldChange = "would-change";
        public const string Failed = "failed";

        /// <summary>What a dry run reports for one setting.</summary>
        public static CliChange Planned(string target, string setting, string? before, string? after) =>
            new(target, setting, before, after, string.Equals(before, after, System.StringComparison.OrdinalIgnoreCase) ? Unchanged : WouldChange);
    }
}
