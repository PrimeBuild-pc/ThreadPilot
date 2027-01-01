/*
 * ThreadPilot - the Windows notification that the active power plan changed.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Runtime.InteropServices;
    using ThreadPilot.Services;

    public sealed class ActivePowerPlanNotificationTests
    {
        private static readonly Guid Setting = new("31f9f286-5084-42fe-b720-2b0264993763");

        [Fact]
        public void TryRead_ReadsThePlanAfterTheSettingAndTheLength()
        {
            var plan = Guid.NewGuid();
            var data = Marshal.AllocHGlobal(36);
            try
            {
                Marshal.StructureToPtr(Setting, data, false);
                Marshal.WriteInt32(data, 16, 16);
                Marshal.StructureToPtr(plan, data + 20, false);

                Assert.True(ActivePowerPlanNotification.TryRead(0x0218, 0x8013, data, out var read));
                Assert.Equal(plan, read);
                Assert.False(ActivePowerPlanNotification.TryRead(0x0218, 0x0004, data, out _));

                Marshal.StructureToPtr(Guid.NewGuid(), data, false);
                Assert.False(ActivePowerPlanNotification.TryRead(0x0218, 0x8013, data, out _));
            }
            finally
            {
                Marshal.FreeHGlobal(data);
            }
        }
    }
}
