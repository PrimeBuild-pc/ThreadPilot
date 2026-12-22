namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Helpers;

    public sealed class ProcessIconTests
    {
        [Fact]
        public async Task LoadAsync_ReadsTheIconOnceAndFreezesIt()
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

            var icon = await ProcessIcon.LoadAsync(path);

            Assert.True(icon.IsFrozen);
            Assert.NotSame(ProcessIcon.Fallback, icon);
            Assert.Same(icon, await ProcessIcon.LoadAsync(path.ToUpperInvariant()));
        }

        [Fact]
        public async Task LoadAsync_FallsBackForAFileThatCannotBeRead()
        {
            Assert.Same(ProcessIcon.Fallback, await ProcessIcon.LoadAsync(@"C:\no\such\file.exe"));
        }
    }
}
