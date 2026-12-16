namespace ThreadPilot.Cli
{
    /// <summary>One process line of the dashboard (a row of the process.top stream).</summary>
    internal sealed record DashRow(int Pid, string Name, double? Cpu, double MemoryMb, string Priority, string Affinity);

    /// <summary>What the main loop must do after a key; everything else is already in the new state.</summary>
    internal enum DashCommand
    {
        None,
        Quit,
        Restream,
        Priority,
        Affinity,
        Undo,
        GameBoost,
        PowerPlan,
        Reload,
    }

    /// <summary>
    /// The dashboard without any console: rows, selection, sort, filter and the status line. Keys go through Apply, which
    /// returns the next state plus the action the loop has to run (a write is refused here when tp is not elevated).
    /// </summary>
    internal sealed record DashboardState(
        IReadOnlyList<DashRow> Rows,
        int Selected,
        string Sort,
        string Filter,
        bool Typing,
        string Draft,
        string Status,
        bool Elevated,
        string RefusedMessage,
        int PageSize)
    {
        public static readonly string[] SortOrder = ["cpu", "mem", "name", "pid"];

        public static DashboardState Create(bool elevated, string refusedMessage, int pageSize) =>
            new([], 0, "cpu", string.Empty, false, string.Empty, string.Empty, elevated, refusedMessage, Math.Max(1, pageSize));

        public DashRow? SelectedRow => this.Selected >= 0 && this.Selected < this.Rows.Count ? this.Rows[this.Selected] : null;

        /// <summary>Gets the first row to draw so the selected one is on screen (kept near the middle).</summary>
        public int VisibleStart => Math.Max(0, Math.Min(this.Selected - (this.PageSize / 2), this.Rows.Count - this.PageSize));

        /// <summary>A new sample: the selection follows the same PID, or stays on the same index when that process is gone.</summary>
        public DashboardState WithRows(IReadOnlyList<DashRow> rows)
        {
            var pid = this.SelectedRow?.Pid;
            var index = pid is null ? -1 : rows.ToList().FindIndex(r => r.Pid == pid);
            return this with { Rows = rows, Selected = Math.Clamp(index >= 0 ? index : this.Selected, 0, Math.Max(0, rows.Count - 1)) };
        }

        public (DashboardState State, DashCommand Command) Apply(ConsoleKeyInfo key) =>
            this.Typing ? this.ApplyTyping(key) : this.ApplyNormal(key);

        private (DashboardState State, DashCommand Command) ApplyNormal(ConsoleKeyInfo key)
        {
            var last = Math.Max(0, this.Rows.Count - 1);
            switch (key.Key)
            {
                case ConsoleKey.UpArrow: return (this.MoveTo(this.Selected - 1), DashCommand.None);
                case ConsoleKey.DownArrow: return (this.MoveTo(this.Selected + 1), DashCommand.None);
                case ConsoleKey.PageUp: return (this.MoveTo(this.Selected - this.PageSize), DashCommand.None);
                case ConsoleKey.PageDown: return (this.MoveTo(this.Selected + this.PageSize), DashCommand.None);
                case ConsoleKey.Home: return (this.MoveTo(0), DashCommand.None);
                case ConsoleKey.End: return (this.MoveTo(last), DashCommand.None);
                case ConsoleKey.Escape: return (this, DashCommand.Quit);
            }

            switch (char.ToLowerInvariant(key.KeyChar))
            {
                case 'q': return (this, DashCommand.Quit);
                case 's': return (this with { Sort = SortOrder[(Array.IndexOf(SortOrder, this.Sort) + 1) % SortOrder.Length], Status = string.Empty }, DashCommand.Restream);
                case '/': return (this with { Typing = true, Draft = this.Filter, Status = string.Empty }, DashCommand.None);
                case 'r': return (this with { Status = "Reloaded." }, DashCommand.Reload);
                case 'p': return this.Write(DashCommand.Priority, needsProcess: true);
                case 'a': return this.Write(DashCommand.Affinity, needsProcess: true);
                case 'u': return this.Write(DashCommand.Undo, needsProcess: true);
                case 'g': return this.Write(DashCommand.GameBoost, needsProcess: false);
                case 'w': return this.Write(DashCommand.PowerPlan, needsProcess: false);
                default: return (this, DashCommand.None);
            }
        }

        private (DashboardState State, DashCommand Command) ApplyTyping(ConsoleKeyInfo key)
        {
            switch (key.Key)
            {
                case ConsoleKey.Enter: return (this with { Typing = false, Filter = this.Draft.Trim(), Draft = string.Empty }, DashCommand.Restream);
                case ConsoleKey.Escape: return (this with { Typing = false, Draft = string.Empty }, DashCommand.None);
                case ConsoleKey.Backspace: return (this with { Draft = this.Draft.Length > 0 ? this.Draft[..^1] : string.Empty }, DashCommand.None);
                default: return char.IsControl(key.KeyChar) ? (this, DashCommand.None) : (this with { Draft = this.Draft + key.KeyChar }, DashCommand.None);
            }
        }

        private DashboardState MoveTo(int index) => this with { Selected = Math.Clamp(index, 0, Math.Max(0, this.Rows.Count - 1)) };

        private (DashboardState State, DashCommand Command) Write(DashCommand command, bool needsProcess)
        {
            if (!this.Elevated)
            {
                return (this with { Status = this.RefusedMessage }, DashCommand.None);
            }

            return needsProcess && this.SelectedRow is null
                ? (this with { Status = "No process selected." }, DashCommand.None)
                : (this with { Status = string.Empty }, command);
        }
    }
}
