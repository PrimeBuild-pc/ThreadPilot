namespace ThreadPilot.Core.Tests
{
    using System.Security.AccessControl;
    using System.Security.Principal;
    using System.Xml.Linq;
    using ThreadPilot.Services;

    public sealed class LaunchHandoffTests
    {
        [Fact]
        public void RunningInstance_GetsTheShowRequest_AndNothingIsStarted()
        {
            var world = new World { Running = true, Listening = true };

            Assert.Equal(LaunchHandoffResult.HandedToRunningInstance, world.Launch());

            Assert.Equal(new[] { "show" }, world.Calls);
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(true, true)]
        [InlineData(false, true)]
        public void RunningInstance_IsNotShownByATrayOrLogonStart(bool startMinimized, bool isAutostart)
        {
            var world = new World { Running = true, Listening = true };

            Assert.Equal(LaunchHandoffResult.HandedToRunningInstance, world.Launch(startMinimized, isAutostart));

            Assert.Empty(world.Calls);
        }

        [Fact]
        public void RunningInstanceThatCannotBeReached_IsReported_WithoutAPrompt()
        {
            var world = new World { Running = true };

            Assert.Equal(LaunchHandoffResult.RunningInstanceUnreachable, world.Launch());

            Assert.Empty(world.Calls);
        }

        [Fact]
        public void InstanceThatWasClosing_IsReplacedByANewOne()
        {
            var world = new World { Running = true, TaskAccepted = true, InstanceAfter = TimeSpan.FromSeconds(2) };
            world.At(TimeSpan.FromSeconds(1), () => world.Running = false);

            Assert.Equal(LaunchHandoffResult.StartedByTask, world.Launch());
        }

        [Fact]
        public void TaskStart_CountsOnlyOnceTheInstanceIsThere_ThenBringsItToTheFront()
        {
            var world = new World { TaskAccepted = true, InstanceAfter = TimeSpan.FromSeconds(8) };

            Assert.Equal(LaunchHandoffResult.StartedByTask, world.Launch());

            Assert.Equal(new[] { "task", "show" }, world.Calls);
            Assert.True(world.Elapsed >= TimeSpan.FromSeconds(8));
        }

        [Fact]
        public void AcceptedTaskThatStartsNothing_FallsBackToOneUacPromptQuickly()
        {
            var world = new World { TaskAccepted = true, ProcessAppears = false };

            Assert.Equal(LaunchHandoffResult.StartedWithUac, world.Launch());

            Assert.Equal(new[] { "task", "uac" }, world.Calls);
            Assert.InRange(world.Elapsed, LaunchHandoff.ProcessTimeout, LaunchHandoff.ProcessTimeout + TimeSpan.FromSeconds(1));
        }

        [Fact]
        public void TaskProcessThatNeverBecomesAnInstance_FallsBackToUacAtTheLimit()
        {
            var world = new World { TaskAccepted = true };

            Assert.Equal(LaunchHandoffResult.StartedWithUac, world.Launch());

            Assert.InRange(world.Elapsed, LaunchHandoff.StartTimeout, LaunchHandoff.StartTimeout + TimeSpan.FromSeconds(1));
        }

        [Theory]
        [InlineData(ElevatedStartResult.Started, LaunchHandoffResult.StartedWithUac)]
        [InlineData(ElevatedStartResult.Declined, LaunchHandoffResult.Declined)]
        [InlineData(ElevatedStartResult.Failed, LaunchHandoffResult.Failed)]
        public void WithoutATask_AsksForUacOnce(ElevatedStartResult uac, object expected)
        {
            var world = new World { Uac = uac };

            Assert.Equal(expected, world.Launch());

            Assert.Equal(new[] { "task", "uac" }, world.Calls);
            Assert.Equal(TimeSpan.Zero, world.Elapsed);
        }

        [Fact]
        public void StartMinimized_ReachesTheTaskInstanceThroughTheMarker_WhichIsAlwaysRemoved()
        {
            var started = new World { TaskAccepted = true, InstanceAfter = TimeSpan.FromSeconds(1) };
            Assert.Equal(LaunchHandoffResult.StartedByTask, started.Launch(startMinimized: true));
            Assert.Equal(new[] { "tray", "task", "clear-tray" }, started.Calls);

            var refused = new World();
            Assert.Equal(LaunchHandoffResult.StartedWithUac, refused.Launch(startMinimized: true));
            Assert.Equal(new[] { "tray", "task", "clear-tray", "uac" }, refused.Calls);
        }

        [Fact]
        public void LogonStart_NeverAsksForUac()
        {
            var world = new World();

            Assert.Equal(LaunchHandoffResult.SkippedAutostart, world.Launch(startMinimized: true, isAutostart: true));

            Assert.DoesNotContain("uac", world.Calls);
        }

        [Fact]
        public void ShowSignal_IsKeptUntilTheAppListens_AndReachesItAgain()
        {
            var name = $@"Local\ThreadPilot_Show_Test_{Guid.NewGuid():N}";
            Assert.False(ShowWindowSignal.TrySend(name));

            using var signal = ShowWindowSignal.Create(name);
            Assert.True(ShowWindowSignal.TrySend(name));

            using var shown = new SemaphoreSlim(0);
            var wait = ShowWindowSignal.Listen(signal, () => shown.Release());
            try
            {
                Assert.True(shown.Wait(TimeSpan.FromSeconds(10)));
                Assert.True(ShowWindowSignal.TrySend(name));
                Assert.True(shown.Wait(TimeSpan.FromSeconds(10)));
            }
            finally
            {
                wait.Unregister(null);
            }
        }

        [Fact]
        public void ShowSignal_LetsTheUserOnlySendIt_AndNoOtherUserIn()
        {
            using var signal = ShowWindowSignal.Create($@"Local\ThreadPilot_Show_Test_{Guid.NewGuid():N}");
            using var identity = WindowsIdentity.GetCurrent();

            var rules = signal.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<EventWaitHandleAccessRule>().ToArray();

            Assert.Equal(3, rules.Length);
            Assert.Equal(
                EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize,
                Assert.Single(rules, rule => rule.IdentityReference.Equals(identity.User)).EventWaitHandleRights);
            Assert.Contains(rules, rule => rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)));
            Assert.Contains(rules, rule => rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)));
        }

        [Fact]
        public void Manifests_DifferOnlyInTheExecutionLevel_AndTheStoreKeepsRequireAdministrator()
        {
            var root = RepositoryRoot();
            var exe = XDocument.Load(Path.Combine(root, "app.manifest"));
            var store = XDocument.Load(Path.Combine(root, "app.store.manifest"));

            Assert.Equal("asInvoker", Level(exe).Value);
            Assert.Equal("requireAdministrator", Level(store).Value);

            Level(exe).Value = Level(store).Value;
            foreach (var comment in exe.DescendantNodes().Concat(store.DescendantNodes()).OfType<XComment>().ToArray())
            {
                comment.Remove();
            }

            Assert.True(XNode.DeepEquals(exe.Root, store.Root));

            var project = XDocument.Load(Path.Combine(root, "ThreadPilot.csproj"));
            var storeManifest = Assert.Single(project.Descendants("ApplicationManifest"), e => e.Value == "app.store.manifest");
            Assert.Equal("'$(StorePackage)' == 'true'", (string?)storeManifest.Parent!.Attribute("Condition"));
        }

        private static XAttribute Level(XDocument manifest) =>
            manifest.Descendants().Single(e => e.Name.LocalName == "requestedExecutionLevel").Attribute("level")!;

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(directory.FullName, "ThreadPilot.csproj")))
            {
                directory = directory.Parent ?? throw new InvalidOperationException("Repository root was not found.");
            }

            return directory.FullName;
        }

        /// <summary>A PC with a fake clock: what is running, and what each start attempt leads to.</summary>
        private sealed class World
        {
            private readonly List<(TimeSpan At, Action Event)> events = new();

            public bool Running { get; set; }

            public bool Listening { get; set; }

            public bool TaskAccepted { get; init; }

            public bool ProcessAppears { get; init; } = true;

            public TimeSpan? InstanceAfter { get; init; }

            public ElevatedStartResult Uac { get; init; } = ElevatedStartResult.Started;

            public TimeSpan Elapsed { get; private set; }

            public List<string> Calls { get; } = new();

            public void At(TimeSpan at, Action change) => this.events.Add((at, change));

            public LaunchHandoffResult Launch(bool startMinimized = false, bool isAutostart = false) =>
                new LaunchHandoff
                {
                    IsRunning = () => this.Running,
                    SendShow = () =>
                    {
                        if (this.Listening)
                        {
                            this.Calls.Add("show");
                        }

                        return this.Listening;
                    },
                    OtherProcessExists = () => this.ProcessAppears,
                    RunTask = () =>
                    {
                        this.Calls.Add("task");
                        if (this.InstanceAfter is { } delay)
                        {
                            this.At(this.Elapsed + delay, () => this.Running = this.Listening = true);
                        }

                        return this.TaskAccepted;
                    },
                    StartWithUac = () =>
                    {
                        this.Calls.Add("uac");
                        return this.Uac;
                    },
                    RequestTray = () => this.Calls.Add("tray"),
                    ClearTrayRequest = () => this.Calls.Add("clear-tray"),
                    Sleep = time =>
                    {
                        this.Elapsed += time;
                        foreach (var due in this.events.Where(e => e.At <= this.Elapsed).ToArray())
                        {
                            this.events.Remove(due);
                            due.Event();
                        }
                    },
                }.Run(startMinimized, isAutostart);
        }
    }
}
