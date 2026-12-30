namespace ThreadPilot.Core.Tests
{
    using Microsoft.Win32;
    using ThreadPilot.Services;

    /// <summary>Uninstall removes the plans ThreadPilot added, but not one the user changed.</summary>
    public sealed class PowerPlanUninstallTests : IDisposable
    {
        private const string Processor = "54533251-82be-4824-96c1-47b60b740d00";
        private const string EnergyPreference = "36687f9e-e3a5-4dbf-b1dc-15eb381c6863";
        private const string ScreenTimeout = @"7516b95f-f776-4464-8c53-06167f40cc99\3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e";
        private const string ConsoleLock = "0e796bdb-100d-47d6-a2d5-f7d2daa51f51"; // has no group: directly under the plan

        private static readonly Guid[] Written = [AntiStutterPreset.MinProcessorState, AntiStutterPreset.MinCores];

        private readonly string path = $@"Software\ThreadPilot.Tests.{Guid.NewGuid():N}";
        private readonly RegistryKey plan;

        public PowerPlanUninstallTests()
        {
            this.plan = Registry.CurrentUser.CreateSubKey(this.path);
            this.plan.SetValue("FriendlyName", "ThreadPilot Anti-stutter");
            this.Set($@"{Processor}\{AntiStutterPreset.MinProcessorState}", 100, 100);
            this.Set($@"{Processor}\{AntiStutterPreset.MinCores}", 100, 100);
            this.Set($@"{Processor}\{EnergyPreference}", 0x34, 50);
            this.Set(ScreenTimeout, 600, 300);
            this.Set(ConsoleLock, 1, 1);
        }

        public void Dispose()
        {
            this.plan.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(this.path);
        }

        // Values read on a Core Ultra 7 258V before and after the plan was used once.
        [Fact]
        public void AProcessorSettingADriverChanged_DoesNotCount()
        {
            var created = WindowsTweakHistory.OwnFingerprint(this.plan, Written);

            this.Set($@"{Processor}\{EnergyPreference}", 0x21, 50);
            this.Set($@"{Processor}\7f2f5cfa-f10c-4823-b5e1-e93ae85f46b5", 0, 0); // heterogeneous policy, not there before

            Assert.Equal(created, WindowsTweakHistory.OwnFingerprint(this.plan, Written));
        }

        // The driver can replace a value of the plan in use between the write and the record (100 became 25 on a Core Ultra 7
        // 258V) and puts the written one in again when the plan is left.
        [Fact]
        public void APlanRecordedWhileADriverRewritesIt_IsRecognizedOnceItIsLeft()
        {
            var values = Written.ToDictionary(setting => setting, _ => 100u);
            this.Set($@"{Processor}\{AntiStutterPreset.MinCores}", 25, 100);
            var recorded = WindowsTweakHistory.OwnFingerprint(this.plan, Written, values);

            this.Set($@"{Processor}\{AntiStutterPreset.MinCores}", 100, 100);

            Assert.Equal(recorded, WindowsTweakHistory.OwnFingerprint(this.plan, Written));
        }

        [Theory]
        [InlineData(ScreenTimeout, 0, 300)]
        [InlineData(ScreenTimeout, 600, 0)] // battery value only
        [InlineData(ConsoleLock, 0, 1)]
        [InlineData(Processor + @"\893dee8e-2bef-41e0-89c6-b55d0929964c", 5, 100)] // written by ThreadPilot
        [InlineData(@"238c9fa8-0aad-41ed-83f4-97be242c8f20\29f6c1db-86da-48c5-9fdb-f2b67b1f44da", 0, 0)] // not there before
        public void ASettingTheUserChanged_Counts(string setting, int pluggedIn, int onBattery)
        {
            var created = WindowsTweakHistory.OwnFingerprint(this.plan, Written);

            this.Set(setting, pluggedIn, onBattery);

            Assert.NotEqual(created, WindowsTweakHistory.OwnFingerprint(this.plan, Written));
        }

        // The complete preset also writes settings outside the processor group.
        [Fact]
        public void AWrittenSettingOutsideTheProcessorGroup_IsRecordedAndAUserChangeCounts()
        {
            var setting = Guid.Parse("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
            Guid[] written = [.. Written, setting];
            var recorded = WindowsTweakHistory.OwnFingerprint(this.plan, written, written.ToDictionary(id => id, id => id == setting ? 0u : 100u));

            this.Set(ScreenTimeout, 0, 0);
            Assert.Equal(recorded, WindowsTweakHistory.OwnFingerprint(this.plan, written));

            this.Set(ScreenTimeout, 900, 0);
            Assert.NotEqual(recorded, WindowsTweakHistory.OwnFingerprint(this.plan, written));
        }

        [Fact]
        public void ARenamedPlan_Counts()
        {
            var created = WindowsTweakHistory.OwnFingerprint(this.plan, Written);

            this.plan.SetValue("FriendlyName", "My plan");

            Assert.NotEqual(created, WindowsTweakHistory.OwnFingerprint(this.plan, Written));
        }

        [Theory]
        [InlineData(false, true, "delete")] // not in use, unchanged
        [InlineData(true, true, "balanced delete")]
        [InlineData(false, false, "")] // not in use, changed: untouched
        [InlineData(true, false, "balanced again")] // in use, really changed: used again
        public void RemovePlanIfUnchanged_NeverDeletesAChangedPlan(bool isActive, bool unchanged, string expected)
        {
            var (removed, steps) = Remove(() => unchanged, isActive);

            Assert.Equal((unchanged, expected), (removed, steps));
        }

        [Fact]
        public void RemovePlanIfUnchanged_ComparesAgainOnceTheDriverPutItsValuesBack()
        {
            var reads = 0;

            var (removed, steps) = Remove(() => ++reads == 3, isActive: true);

            Assert.Equal((true, "balanced delete"), (removed, steps));
        }

        private static (bool Removed, string Steps) Remove(Func<bool> isUnchanged, bool isActive)
        {
            var steps = new List<string>();
            var removed = WindowsTweakHistory.RemovePlanIfUnchanged(
                isUnchanged, isActive, () => steps.Add("balanced"), () => steps.Add("again"), () => steps.Add("delete"), TimeSpan.FromSeconds(1));
            return (removed, string.Join(' ', steps));
        }

        private void Set(string setting, int pluggedIn, int onBattery)
        {
            using var key = this.plan.CreateSubKey(setting);
            key.SetValue("ACSettingIndex", pluggedIn);
            key.SetValue("DCSettingIndex", onBattery);
        }
    }
}
