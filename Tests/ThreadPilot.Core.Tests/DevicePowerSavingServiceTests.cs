/*
 * ThreadPilot - Device power saving tests.
 */
namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using ThreadPilot.Services;

    public sealed class DevicePowerSavingServiceTests
    {
        private readonly Dictionary<string, bool> devices = new() { ["usb"] = true, ["nic"] = true, ["off"] = false };
        private readonly List<string> journal = [];
        private readonly HashSet<string> refusing = [];

        [Fact]
        public async Task Disable_TurnsOffOnlyTickedDevicesAndRestorePutsBackExactlyThose()
        {
            var service = this.Service();

            Assert.Equal(new DevicePowerResult(2, 0), await service.DisableAsync());
            Assert.All(this.devices.Values, allowed => Assert.False(allowed));
            Assert.Equal(new DevicePowerState(0, 2), await service.GetStateAsync());

            Assert.Equal(new DevicePowerResult(2, 0), await service.RestoreAsync());
            Assert.True(this.devices["usb"]);
            Assert.True(this.devices["nic"]);
            Assert.False(this.devices["off"]);
            Assert.Empty(this.journal);
        }

        [Fact]
        public async Task Disable_WhenADeviceRefuses_DoesNotRecordIt()
        {
            this.refusing.Add("nic");

            Assert.Equal(new DevicePowerResult(1, 1), await this.Service().DisableAsync());
            Assert.Equal(["usb"], this.journal);
        }

        [Fact]
        public async Task Restore_KeepsTheRecordOfMissingAndRefusingDevices()
        {
            var service = this.Service();
            await service.DisableAsync();
            this.devices.Remove("usb");
            this.refusing.Add("nic");

            Assert.Equal(new DevicePowerResult(0, 1, 1), await service.RestoreAsync());
            Assert.Equal(["nic", "usb"], this.journal.Order());
        }

        private DevicePowerSavingService Service() => new(NullLogger<DevicePowerSavingService>.Instance)
        {
            Read = () => new Dictionary<string, bool>(this.devices),
            Write = (device, allowed) =>
            {
                if (this.refusing.Contains(device))
                {
                    throw new InvalidOperationException("refused");
                }

                this.devices[device] = allowed;
            },
            Recorded = () => this.journal.ToList(),
            Record = device =>
            {
                if (!this.journal.Contains(device))
                {
                    this.journal.Add(device);
                }
            },
            Forget = device => this.journal.Remove(device),
        };
    }
}
