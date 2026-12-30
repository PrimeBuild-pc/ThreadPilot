namespace ThreadPilot.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>Column rules of the tables <c>tp</c> prints.</summary>
    internal static class TableColumns
    {
        private const int LongestKeptName = 40;

        /// <summary>
        /// Whether a column stays on one line in a narrow window: names and IDs are typed or pasted into the next command,
        /// and one without spaces would be cut in the middle ("windowed-optimizatio" / "ns"). Free text still wraps.
        /// </summary>
        public static bool KeepOnOneLine(string column, IEnumerable<string> values) =>
            column is "name" or "id" or "guid" or "target"
            && values.All(value => value.Length <= LongestKeptName && !value.Contains(' ', StringComparison.Ordinal));
    }
}
