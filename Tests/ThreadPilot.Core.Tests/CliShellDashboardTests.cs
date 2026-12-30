namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Cli;

    public sealed class CliShellDashboardTests
    {
        private static ConsoleKeyInfo Key(ConsoleKey key, char c = '\0') => new(c, key, false, false, false);

        private static ConsoleKeyInfo Ch(char c) => Key(ConsoleKey.NoName, c);

        private static DashboardState State(bool elevated = true, int rows = 5, int page = 3) =>
            DashboardState.Create(elevated, "refused", page)
                .WithRows(Enumerable.Range(1, rows).Select(i => new DashRow(i, $"p{i}", i, i, "Normal", "0-3")).ToList());

        [Theory]
        [InlineData("name", "windowed-optimizations", true)]
        [InlineData("guid", "381b4222-f694-41f0-9685-ff5bb260df2e", true)]
        [InlineData("name", "HP Optimized (Modern Standby)", false)] // wraps between words
        [InlineData("name", "a-name-somebody-typed-that-is-longer-than-forty", false)]
        [InlineData("error", "C:\\Windows\\System32", false)]
        public void TableColumns_KeepNamesAndIdsWhole(string column, string value, bool expected) =>
            Assert.Equal(expected, ThreadPilot.Cli.TableColumns.KeepOnOneLine(column, ["hags", value]));

        [Theory]
        [InlineData("process list", new[] { "process", "list" })]
        [InlineData("  a   b  ", new[] { "a", "b" })]
        [InlineData("rule add --name \"My Game\" x", new[] { "rule", "add", "--name", "My Game", "x" })]
        [InlineData("a \"\" b", new[] { "a", "", "b" })]
        [InlineData("say \\\"hi\\\"", new[] { "say", "\"hi\"" })]
        [InlineData("powerplan import C:\\x\\a.pow", new[] { "powerplan", "import", "C:\\x\\a.pow" })]
        [InlineData("", new string[0])]
        public void Split_FollowsQuotesAndEscapes(string line, string[] expected) =>
            Assert.Equal(expected, ShellLine.Split(line));

        [Fact]
        public void Split_RejectsAnOpenQuote() => Assert.Throws<FormatException>(() => ShellLine.Split("a \"b"));

        [Fact]
        public void Selection_StopsAtBothEnds()
        {
            var s = State();
            s = s.Apply(Key(ConsoleKey.UpArrow)).State;
            Assert.Equal(0, s.Selected);
            s = s.Apply(Key(ConsoleKey.End)).State;
            Assert.Equal(4, s.Selected);
            s = s.Apply(Key(ConsoleKey.DownArrow)).State;
            Assert.Equal(4, s.Selected);
            s = s.Apply(Key(ConsoleKey.PageUp)).State;
            Assert.Equal(1, s.Selected);
            s = s.Apply(Key(ConsoleKey.PageUp)).State;
            Assert.Equal(0, s.Selected);
        }

        [Fact]
        public void Selection_FollowsThePid_WhenTheRowsReorder()
        {
            var s = State().Apply(Key(ConsoleKey.DownArrow)).State; // pid 2
            var reordered = s.WithRows(s.Rows.Reverse().ToList());
            Assert.Equal(2, reordered.SelectedRow!.Pid);
        }

        [Fact]
        public void Selection_StaysInRange_WhenRowsShrinkOrEmpty()
        {
            var s = State().Apply(Key(ConsoleKey.End)).State.WithRows([new DashRow(9, "x", null, 1, "Normal", "0")]);
            Assert.Equal(0, s.Selected);
            Assert.Equal(0, s.WithRows([]).Selected);
        }

        [Fact]
        public void VisibleStart_KeepsTheSelectedRowOnScreen()
        {
            var s = State(rows: 20, page: 5).Apply(Key(ConsoleKey.End)).State;
            Assert.Equal(15, s.VisibleStart);
            Assert.InRange(s.Selected, s.VisibleStart, s.VisibleStart + 4);
        }

        [Fact]
        public void SortKey_CyclesAndAsksForANewStream()
        {
            var s = State();
            var seen = new List<string>();
            for (var i = 0; i < 4; i++)
            {
                var (next, command) = s.Apply(Ch('s'));
                Assert.Equal(DashCommand.Restream, command);
                s = next;
                seen.Add(s.Sort);
            }

            Assert.Equal(["mem", "name", "pid", "cpu"], seen);
        }

        [Fact]
        public void Filter_IsTypedThenAppliedOrCancelled()
        {
            var s = State().Apply(Ch('/')).State;
            Assert.True(s.Typing);
            s = s.Apply(Ch('q')).State; // text, not quit
            s = s.Apply(Ch('x')).State.Apply(Key(ConsoleKey.Backspace)).State;
            Assert.Equal("q", s.Draft);

            var (applied, command) = s.Apply(Key(ConsoleKey.Enter));
            Assert.Equal(DashCommand.Restream, command);
            Assert.Equal("q", applied.Filter);
            Assert.False(applied.Typing);

            var cancelled = applied.Apply(Ch('/')).State.Apply(Ch('z')).State.Apply(Key(ConsoleKey.Escape));
            Assert.Equal(DashCommand.None, cancelled.Command);
            Assert.Equal("q", cancelled.State.Filter);
        }

        [Theory]
        [InlineData('p')]
        [InlineData('a')]
        [InlineData('u')]
        [InlineData('g')]
        [InlineData('w')]
        public void WriteKeys_AreRefusedWhenNotElevated(char key)
        {
            var (s, command) = State(elevated: false).Apply(Ch(key));
            Assert.Equal(DashCommand.None, command);
            Assert.Equal("refused", s.Status);
        }

        [Theory]
        [InlineData('p', "Priority")]
        [InlineData('a', "Affinity")]
        [InlineData('u', "Undo")]
        [InlineData('g', "GameBoost")]
        [InlineData('w', "PowerPlan")]
        [InlineData('r', "Reload")]
        [InlineData('q', "Quit")]
        public void Keys_MapToTheirAction_WhenElevated(char key, string expected) =>
            Assert.Equal(Enum.Parse<DashCommand>(expected), State().Apply(Ch(key)).Command);

        [Fact]
        public void ProcessWrites_NeedARow_ButGameBoostDoesNot()
        {
            var empty = DashboardState.Create(true, "refused", 3);
            Assert.Equal(DashCommand.None, empty.Apply(Ch('p')).Command);
            Assert.Equal("No process selected.", empty.Apply(Ch('p')).State.Status);
            Assert.Equal(DashCommand.GameBoost, empty.Apply(Ch('g')).Command);
        }
    }
}
