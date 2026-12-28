namespace ThreadPilot.Core.Tests
{
    using System.Security.Principal;
    using Microsoft.Extensions.Logging.Abstractions;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Services;

    public sealed class LaunchTaskServiceTests
    {
        private const string Exe = @"C:\Program Files\ThreadPilot\ThreadPilot.exe";
        private const string Portable = @"D:\Portable\ThreadPilot.exe";
        private const string User = "S-1-5-21-1-2-3-1001";
        private const string OtherUser = "S-1-5-21-1-2-3-1002";
        private const string LaunchName = "ThreadPilot_Launch_" + User;
        private const string SignInName = "ThreadPilot_Startup_" + User;

        [Theory]
        [InlineData("--autostart", "sign-in")]
        [InlineData("--start-minimized --autostart", "sign-in-tray")]
        public async Task EnsureTasks_RegistersTheBrokerForThisUserOnly(string arguments, string mode)
        {
            var store = new FakeStore();
            var service = Create(store);

            Assert.True(await service.EnsureAutostartTaskAsync(Exe, arguments));
            Assert.True(await service.EnsureLaunchTaskAsync());

            Assert.Equal(new[] { LaunchName, SignInName }, store.Tasks.Keys.Order());
            Assert.True(LaunchTask.IsExpected(store.Tasks[LaunchName].Xml, Exe, "launch", User));
            Assert.True(LaunchTask.IsExpected(store.Tasks[SignInName].Xml, Exe, mode, User));
            Assert.Contains($"(A;;GRGX;;;{User})", store.Tasks[LaunchName].Security);
            Assert.Contains($"(A;;GR;;;{User})", store.Tasks[SignInName].Security); // only Windows starts this one
            Assert.Equal(Exe, await service.GetAutostartTaskExecutablePathAsync());
        }

        [Fact]
        public async Task EnsureTasks_LeavesIntactTasksAlone_ButFollowsAModeChange()
        {
            var store = new FakeStore();
            var service = Create(store);
            await service.EnsureAutostartTaskAsync(Exe, "--autostart");
            await service.EnsureLaunchTaskAsync();
            store.Log.Clear();

            await service.EnsureAutostartTaskAsync(Exe, "--autostart");
            await service.EnsureLaunchTaskAsync();
            Assert.Empty(store.Log);

            await service.EnsureAutostartTaskAsync(Exe, "--start-minimized --autostart");
            Assert.Equal(new[] { "delete " + SignInName, "create " + SignInName }, store.Log);
        }

        [Fact]
        public async Task ATaskSomebodyElsePrepared_IsReplaced_NotTrusted()
        {
            var store = new FakeStore();
            store.Tasks[SignInName] = new StoredTask(LaunchTask.BuildXml(Exe, "sign-in", User), $"O:{User}D:(A;;FA;;;{User})");
            var service = Create(store);

            Assert.Null(await service.GetAutostartTaskExecutablePathAsync());
            Assert.True(await service.EnsureAutostartTaskAsync(Exe, "--autostart"));
            Assert.Equal(Exe, await service.GetAutostartTaskExecutablePathAsync());
        }

        [Fact]
        public async Task ATaskNotStoredAsRequested_IsRemovedAgain()
        {
            var changedPermissions = new FakeStore { Stored = task => task with { Security = $"O:BAD:(A;;FA;;;{User})" } };
            var changedCommand = new FakeStore { Stored = task => task with { Xml = task.Xml.Replace("ThreadPilot.exe", "Other.exe") } };
            foreach (var store in new[] { changedPermissions, changedCommand })
            {
                Assert.False(await Create(store).EnsureLaunchTaskAsync());
                Assert.Empty(store.Tasks);
            }
        }

        [Fact]
        public async Task PortableCopy_RegistersAndRunsNothing_AndLeavesTheInstalledCopysTasks()
        {
            var store = new FakeStore();
            store.Tasks[LaunchName] = Good("launch", User);
            store.Tasks[LaunchTask.LegacyLaunchName] = Legacy(ProgramFilesExe());
            store.Tasks[LaunchTask.LegacySignInName] = Legacy(@"D:\Old\ThreadPilot.exe");
            var service = Create(store, Portable);

            Assert.False(await service.EnsureLaunchTaskAsync());
            Assert.False(await service.EnsureAutostartTaskAsync(Portable, "--autostart"));
            Assert.False(await service.TryRunLaunchTaskAsync());

            Assert.Equal(new[] { LaunchTask.LegacyLaunchName, LaunchName }, store.Tasks.Keys.Order());
            Assert.Equal(new[] { "delete " + LaunchTask.LegacySignInName }, store.Log);
        }

        [Fact]
        public async Task TryRun_RunsOnlyTheBrokerTask()
        {
            var store = new FakeStore();
            var service = Create(store);

            // A task of an earlier version is never started, whatever its name.
            store.Tasks[LaunchTask.LegacyLaunchName] = Legacy(Exe);
            Assert.False(await service.TryRunLaunchTaskAsync());
            store.Tasks[LaunchName] = Legacy(Exe);
            Assert.False(await service.TryRunLaunchTaskAsync());
            store.Tasks[LaunchName] = Good("launch", OtherUser);
            Assert.False(await service.TryRunLaunchTaskAsync());
            Assert.Empty(store.Log);

            store.Tasks[LaunchName] = Good("launch", User) with { Security = null }; // a normal program may not see all of it
            Assert.True(await service.TryRunLaunchTaskAsync());
            Assert.Equal(new[] { "run " + LaunchName }, store.Log);
        }

        [Fact]
        public async Task AnEarlierSignInTask_IsNotAcceptedJustBecauseItPointsHere()
        {
            var store = new FakeStore();
            store.Tasks[LaunchTask.LegacySignInName] = Legacy(Exe, "--start-minimized --autostart");
            store.Tasks[LaunchTask.LegacyLaunchName] = Legacy(Exe);
            var service = Create(store);

            Assert.Null(await service.GetAutostartTaskExecutablePathAsync());
            Assert.True(await service.EnsureAutostartTaskAsync(Exe, "--start-minimized --autostart"));
            Assert.True(await service.EnsureLaunchTaskAsync());
            Assert.Equal(new[] { LaunchName, SignInName }, store.Tasks.Keys.Order());
        }

        [Fact]
        public async Task Migrate_RegistersTheNewTasksForTheUserOfTheOldOnes()
        {
            var store = new FakeStore();
            store.Tasks[LaunchTask.LegacySignInName] = Legacy(Exe, "--start-minimized --autostart", OtherUser);
            store.Tasks[LaunchTask.LegacyLaunchName] = Legacy(Exe);

            Assert.True(await Create(store).MigrateAsync());

            Assert.Equal(new[] { LaunchName, "ThreadPilot_Startup_" + OtherUser }, store.Tasks.Keys.Order());
            Assert.True(LaunchTask.IsExpected(store.Tasks["ThreadPilot_Startup_" + OtherUser].Xml, Exe, "sign-in-tray", OtherUser));
        }

        [Fact]
        public async Task OpeningTheApp_KeepsAnotherUsersStartWithWindows()
        {
            var store = new FakeStore();
            store.Tasks[LaunchTask.LegacySignInName] = Legacy(Exe, "--autostart", OtherUser);

            Assert.True(await Create(store).RemoveLaunchTaskAsync()); // this user has Start with Windows off

            Assert.Equal(new[] { "ThreadPilot_Startup_" + OtherUser }, store.Tasks.Keys);
        }

        [Fact]
        public async Task Migrate_RemovesTheOldTasks_EvenWhenTheNewOnesCannotBeRegistered()
        {
            var store = new FakeStore { Stored = _ => throw new UnauthorizedAccessException() };
            store.Tasks[LaunchTask.LegacySignInName] = Legacy(Exe);
            store.Tasks[LaunchTask.LegacyLaunchName] = Legacy(Exe);

            Assert.False(await Create(store).MigrateAsync());
            Assert.Empty(store.Tasks);
        }

        [Fact]
        public async Task Migrate_OneTaskThatCannotBeDeleted_DoesNotStopTheOther()
        {
            var store = new FakeStore { Undeletable = LaunchTask.LegacyLaunchName };
            store.Tasks[LaunchTask.LegacyLaunchName] = Legacy(Exe);
            store.Tasks[LaunchTask.LegacySignInName] = Legacy(Exe);

            Assert.False(await Create(store).MigrateAsync());
            Assert.Equal(new[] { LaunchTask.LegacyLaunchName, SignInName }, store.Tasks.Keys.Order());
        }

        [Theory]
        [InlineData(Exe, false)] // anyone can register a task without highest privileges
        [InlineData(@"C:\Program Files\Other\ThreadPilot.exe", true)]
        public async Task Migrate_DoesNotTakeOverATaskAnAdministratorDidNotMakeForThisExe(string command, bool highest)
        {
            var store = new FakeStore();
            store.Tasks[LaunchTask.LegacySignInName] = Legacy(command, "--autostart", OtherUser, highest);

            Assert.True(await Create(store).MigrateAsync());
            Assert.Empty(store.Tasks);
        }

        [Fact]
        public async Task RemoveTasks_DeletesOnlyThisUsersTasks_AndReportsFailure()
        {
            var store = new FakeStore();
            foreach (var user in new[] { User, OtherUser })
            {
                store.Tasks[LaunchTask.Name("launch", user)] = Good("launch", user);
                store.Tasks[LaunchTask.Name("sign-in", user)] = Good("sign-in", user);
            }

            var service = Create(store);
            Assert.True(await service.RemoveAutostartTaskAsync());
            Assert.True(await service.RemoveLaunchTaskAsync());
            Assert.True(await service.RemoveLaunchTaskAsync()); // already gone
            Assert.False(await service.IsAutostartTaskRegisteredAsync());
            Assert.Equal(new[] { "ThreadPilot_Launch_" + OtherUser, "ThreadPilot_Startup_" + OtherUser }, store.Tasks.Keys.Order());

            store.Tasks[LaunchName] = Good("launch", User);
            store.Undeletable = LaunchName;
            Assert.False(await service.RemoveLaunchTaskAsync());
        }

        [Fact]
        public void IsExpected_ChecksWhoRunsWhatForWhom()
        {
            var signIn = LaunchTask.BuildXml(Exe, "sign-in", User);
            Assert.True(LaunchTask.IsExpected(signIn, Exe.ToUpperInvariant(), "sign-in", User));

            var wrong = new[]
            {
                signIn.Replace("<UserId>S-1-5-18</UserId>", $"<UserId>{User}</UserId>"),
                signIn.Replace($"<UserId>{User}</UserId>", string.Empty), // any user's sign-in
                signIn.Replace($"<UserId>{User}</UserId>", $"<UserId>{OtherUser}</UserId>"),
                signIn.Replace("--elevated-broker", "--other"),
                signIn.Replace("</Exec>", "</Exec><Exec><Command>cmd.exe</Command></Exec>"),
                "<Task/>",
                "not xml",
            };
            Assert.All(wrong, xml => Assert.False(LaunchTask.IsExpected(xml, Exe, "sign-in", User)));
            Assert.All(wrong, xml => Assert.NotEqual(signIn, xml));
            Assert.False(LaunchTask.IsExpected(signIn, Exe, "sign-in-tray", User));
            Assert.False(LaunchTask.IsExpected(signIn, Exe, "launch", User));
            Assert.False(LaunchTask.IsExpected(signIn, Portable, "sign-in", User));
        }

        [Fact]
        public void IsExpected_ReadsSchtasksOutput() // tp has no other way to read the task
        {
            var output = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\r\n" + LaunchTask.BuildXml(Exe, "launch", User) + "\r\n\r\n";
            Assert.True(LaunchTask.IsExpected(output, Exe, "launch", User));
        }

        [Theory]
        [InlineData("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;S-1-5-21-1-2-3-1001)", true)]
        [InlineData("O:SYG:SYD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;S-1-5-21-1-2-3-1001)", true)]
        [InlineData("O:S-1-5-21-1-2-3-1001G:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)", false)] // an owner can change the permissions
        [InlineData("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;S-1-5-21-1-2-3-1001)", false)]
        [InlineData("O:BAG:BAD:P(A;;FA;;;SY)(A;;GRGWGX;;;S-1-5-21-1-2-3-1001)", false)]
        [InlineData("O:BAG:BAD:P(A;;GRWD;;;BU)", false)]
        [InlineData("O:BAG:BA", false)]
        [InlineData("nonsense", false)]
        [InlineData(null, false)]
        public void IsLockedDown_AllowsOnlyReadAndRunToOthers(string? sddl, bool expected) =>
            Assert.Equal(expected, TaskSecurity.IsLockedDown(sddl));

        [Fact]
        public void WindowsAcceptsTheDefinitions()
        {
            const int validateOnly = 1; // registers nothing
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User!.Value;
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            service.Connect();
            foreach (var mode in new[] { "launch", "sign-in", "sign-in-tray" })
            {
                service.GetFolder("\\").RegisterTask(
                    LaunchTask.Name(mode, user) + "_validate", LaunchTask.BuildXml(Exe, mode, user), validateOnly, null, null, 5, TaskSecurity.Build(user, mode == "launch"));
            }

            Assert.DoesNotContain(new WindowsTaskStore().Names(), name => name.EndsWith("_validate", StringComparison.Ordinal));
        }

        [Fact]
        public void WindowsStore_ReadsTasksAndReportsMissingOnes()
        {
            var store = new WindowsTaskStore();
            Assert.Null(store.Find("ThreadPilot_NoSuchTask"));
            store.Delete("ThreadPilot_NoSuchTask");
        }

        [Fact]
        public void Uninstall_FindsTheTasksOfEveryUserAndOfEarlierVersions()
        {
            var names = UninstallCleanup.ExeTaskNames(
                [LaunchName, "ThreadPilot_Startup_" + OtherUser, "ThreadPilot_Launch", "ThreadPilot_Startup", "ThreadPilot_Store_Startup", "ThreadPilot_Launch_mine", "Other"]);
            Assert.Equal([LaunchName, "ThreadPilot_Startup_" + OtherUser, "ThreadPilot_Launch", "ThreadPilot_Startup"], names);
        }

        private static LaunchTaskService Create(ITaskStore store, string exe = Exe) =>
            new(NullLogger<LaunchTaskService>.Instance, store, exe, User, path => path == Exe);

        private static StoredTask Good(string mode, string user) => new(LaunchTask.BuildXml(Exe, mode, user), TaskSecurity.Build(user, mode == "launch"));

        // What versions up to 1.11.0 registered.
        private static StoredTask Legacy(string command, string arguments = "--launched-via-task", string user = User, bool highest = true) => new(
            $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType>{(highest ? "<RunLevel>HighestAvailable</RunLevel>" : string.Empty)}</Principal></Principals>
              <Actions Context="Author"><Exec><Command>"{command}"</Command><Arguments>{arguments}</Arguments></Exec></Actions>
            </Task>
            """,
            $"O:{user}D:(A;;FA;;;BA)(A;;FA;;;{user})");

        private static string ProgramFilesExe() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ThreadPilot", "ThreadPilot.exe");

        private sealed class FakeStore : ITaskStore
        {
            public Dictionary<string, StoredTask> Tasks { get; } = [];

            public List<string> Log { get; } = [];

            public Func<StoredTask, StoredTask> Stored { get; init; } = task => task;

            public string? Undeletable { get; set; }

            public StoredTask? Find(string name) => this.Tasks.GetValueOrDefault(name);

            public IReadOnlyList<string> Names() => [.. this.Tasks.Keys];

            public StoredTask Create(string name, string xml, string security)
            {
                var stored = this.Stored(new StoredTask(xml, security));
                this.Tasks.Add(name, stored);
                this.Log.Add("create " + name);
                return stored;
            }

            public void Delete(string name)
            {
                if (name == this.Undeletable)
                {
                    throw new UnauthorizedAccessException();
                }

                if (this.Tasks.Remove(name))
                {
                    this.Log.Add("delete " + name);
                }
            }

            public void Run(string name) => this.Log.Add("run " + name);
        }
    }
}
