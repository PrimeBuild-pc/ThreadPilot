namespace ThreadPilot.Core.Tests
{
    using System;
    using System.IO;
    using System.Text;
    using System.Threading.Tasks;
    using ThreadPilot.Services;

    public sealed class AtomicFileWriterTests : IDisposable
    {
        private readonly string directory = Directory.CreateTempSubdirectory("threadpilot-atomic-").FullName;

        private string Target => Path.Combine(this.directory, "state.json");

        public void Dispose() => Directory.Delete(this.directory, recursive: true);

        // An antivirus scan opens a file just written and denies deletion for a moment.
        [Fact]
        public async Task Write_WaitsOutABrieflyHeldTarget()
        {
            await File.WriteAllTextAsync(this.Target, "old");

            await this.WhileHeldAsync(() => AtomicFileWriter.WriteAllTextAsync(this.Target, "new"));

            Assert.Equal("new", await File.ReadAllTextAsync(this.Target));
            Assert.Equal(new[] { this.Target }, Directory.GetFiles(this.directory));
        }

        [Fact]
        public async Task Export_WaitsOutABrieflyHeldTarget()
        {
            await File.WriteAllTextAsync(this.Target, "old");

            await this.WhileHeldAsync(() => AtomicFileWriter.SaveExportAsync(this.Target, new MemoryStream(Encoding.UTF8.GetBytes("new"))));

            Assert.Equal("new", await File.ReadAllTextAsync(this.Target));
        }

        [Fact]
        public async Task Delete_WaitsOutABrieflyHeldFile()
        {
            await File.WriteAllTextAsync(this.Target, "old");

            await this.WhileHeldAsync(() => AtomicFileWriter.DeleteAsync(this.Target));

            Assert.False(File.Exists(this.Target));
        }

        [Fact]
        public async Task Write_StillFailsWhenTheTargetStaysHeld()
        {
            await File.WriteAllTextAsync(this.Target, "old");

            using (new FileStream(this.Target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Assert.ThrowsAnyAsync<IOException>(() => AtomicFileWriter.WriteAllTextAsync(this.Target, "new"));
            }

            Assert.Equal("old", await File.ReadAllTextAsync(this.Target));
            Assert.Equal(new[] { this.Target }, Directory.GetFiles(this.directory));
        }

        private async Task WhileHeldAsync(Func<Task> action)
        {
            var holder = new FileStream(this.Target, FileMode.Open, FileAccess.Read, FileShare.Read);
            var release = Task.Delay(100).ContinueWith(_ => holder.Dispose(), TaskScheduler.Default);
            try
            {
                await action();
            }
            finally
            {
                await release;
            }
        }
    }
}
