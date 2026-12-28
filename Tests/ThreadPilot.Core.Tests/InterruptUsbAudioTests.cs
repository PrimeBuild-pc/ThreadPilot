/*
 * ThreadPilot - which USB controllers carry the default audio device and no mouse or keyboard, with fake device trees.
 */
namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class InterruptUsbAudioTests
    {
        private const string Root = @"HTREE\ROOT\0";
        private const string Xhci1 = @"PCI\VEN_1022&DEV_1\1";
        private const string Xhci2 = @"PCI\VEN_1022&DEV_2\2";
        private const string PlaybackId = "{0.0.0.00000000}.{dac}";
        private const string RecordingId = "{0.0.1.00000000}.{mic}";

        private static readonly Guid Keyboard = new("4d36e96b-e325-11ce-bfc1-08002be10318");
        private static readonly Guid Mouse = new("4d36e96f-e325-11ce-bfc1-08002be10318");
        private static readonly Guid Other = new("36fc9e60-c465-11cf-8056-444553540000");
        private static readonly Guid RootContainer = new("00000000-0000-0000-ffff-ffffffffffff");
        private static readonly Guid Dac = Guid.NewGuid();
        private static readonly Guid Desk = Guid.NewGuid();

        /// <summary>Controller 1 has a hub with a DAC behind it; controller 2 has a mouse and a keyboard.</summary>
        private static List<DeviceNode> Tree(params DeviceNode[] extra) =>
        [
            new(Root, null, null, RootContainer, "Root"),
            new(@"ACPI\PNP0A08\0", Root, Other, RootContainer, "PCI Express Root Complex"),
            new(Xhci1, @"ACPI\PNP0A08\0", Other, RootContainer, "xHCI 1"),
            new(Xhci2, @"ACPI\PNP0A08\0", Other, RootContainer, "xHCI 2"),
            new(@"USB\ROOT_HUB30\1", Xhci1, Other, RootContainer, "Hub"),
            new(@"USB\ROOT_HUB30\2", Xhci2, Other, RootContainer, "Hub"),
            new(@"USB\DAC\1", @"USB\ROOT_HUB30\1", Other, Dac, "USB Composite Device"),
            new(@"USB\DAC&MI_00\1", @"USB\DAC\1", Other, Dac, "DAC"),
            new(@"USB\MOUSE\1", @"USB\ROOT_HUB30\2", Other, Desk, "USB Input Device"),
            new(@"HID\MOUSE\1", @"USB\MOUSE\1", Mouse, Desk, "Mouse"),
            new(@"HID\KEYBOARD\1", @"USB\MOUSE\1", Keyboard, Desk, "Keyboard"),
            Endpoint(PlaybackId, Dac, "Headphones (DAC)"),
            .. extra,
        ];

        private static DeviceNode Endpoint(string id, Guid? container, string name) =>
            new(@"SWD\MMDEVAPI\" + id, @"SWD\MMDEVAPI\ROOT", Other, container, name);

        private static IReadOnlyDictionary<string, string> Find(List<DeviceNode> nodes, params string[] defaults) =>
            InterruptPolicy.FindUsbAudioControllers(nodes, defaults);

        [Fact]
        public void ControllerWithOnlyTheDefaultPlaybackDevice_IsFoundThroughTheHubs()
        {
            // Core Audio and the device tree spell the same ID with different case.
            var found = Assert.Single(Find(Tree(), PlaybackId.ToUpperInvariant()));

            Assert.Equal(Xhci1, found.Key);
            Assert.Equal("Headphones (DAC)", found.Value);
        }

        [Fact]
        public void DefaultRecordingDevice_CountsToo_AndBothNamesAreGiven()
        {
            var nodes = Tree(Endpoint(RecordingId, Dac, "Microphone (DAC)"));

            Assert.Equal("Microphone (DAC)", Assert.Single(Find(nodes, RecordingId)).Value);
            Assert.Equal("Headphones (DAC), Microphone (DAC)", Assert.Single(Find(nodes, PlaybackId, RecordingId)).Value);
        }

        [Fact]
        public void AudioDeviceThatIsNotTheDefault_DoesNotCount()
        {
            Assert.Empty(Find(Tree()));
            Assert.Empty(Find(Tree(Endpoint("{realtek}", RootContainer, "Speakers (Realtek)")), "{realtek}"));
        }

        [Fact]
        public void HeadsetMediaKeys_BelongToTheAudioDevice()
        {
            var nodes = Tree(new DeviceNode(@"HID\DAC&MI_03\1", @"USB\DAC\1", Keyboard, Dac, "HID Keyboard Device"));

            Assert.Equal(Xhci1, Assert.Single(Find(nodes, PlaybackId)).Key);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void MouseOrKeyboardOnTheSameController_KeepsTheUsbCore(bool mouse)
        {
            var nodes = Tree(new DeviceNode(@"HID\EXTRA\1", @"USB\ROOT_HUB30\1", mouse ? Mouse : Keyboard, Guid.NewGuid(), "Input"));

            Assert.Empty(Find(nodes, PlaybackId));
        }

        [Fact]
        public void MouseOfTheAudioDeviceItself_KeepsTheUsbCore()
        {
            // A keyboard with a sound card is one physical device; it usually declares a mouse too, a headset does not.
            var nodes = Tree(new DeviceNode(@"HID\DAC&MI_03\1", @"USB\DAC\1", Mouse, Dac, "HID-compliant mouse"));

            Assert.Empty(Find(nodes, PlaybackId));
        }

        [Fact]
        public void BluetoothMouse_CountsForTheControllerOfItsRadio()
        {
            var nodes = Tree(
                new DeviceNode(@"USB\BT\1", @"USB\ROOT_HUB30\1", Other, RootContainer, "Bluetooth radio"),
                new DeviceNode(@"BTHLEDEVICE\MOUSE\1", @"USB\BT\1", Other, Desk, "Bluetooth device"),
                new DeviceNode(@"HID\BTMOUSE\1", @"BTHLEDEVICE\MOUSE\1", Mouse, Desk, "Mouse"));

            Assert.Empty(Find(nodes, PlaybackId));
        }

        [Fact]
        public void UnreadableTreeOrEndpoints_FindNothing()
        {
            Assert.Empty(InterruptPolicy.FindUsbAudioControllers(null, [PlaybackId]));
            Assert.Empty(InterruptPolicy.FindUsbAudioControllers(Tree(), null));
            Assert.Empty(InterruptPolicy.FindUsbAudioControllers([], [PlaybackId]));
        }

        [Fact]
        public void EndpointWithoutAUsableContainer_IsNotMatched()
        {
            foreach (Guid? container in new Guid?[] { null, Guid.Empty, RootContainer })
            {
                Assert.Empty(Find(Tree(Endpoint(RecordingId, container, "Unknown")), RecordingId));
            }
        }

        [Fact]
        public void UnknownClassOnTheController_CouldBeAMouse()
        {
            var node = new DeviceNode(@"USB\UNKNOWN\1", @"USB\ROOT_HUB30\1", null, Guid.NewGuid(), "Unknown");

            Assert.Empty(Find(Tree(node), PlaybackId));
            Assert.Single(Find(Tree(node with { ParentId = @"USB\ROOT_HUB30\2" }), PlaybackId));
        }

        [Fact]
        public void InputDeviceWithAnUnreadableParent_CouldBeOnAnyController()
        {
            Assert.Empty(Find(Tree(new DeviceNode(@"HID\LOST\1", null, Mouse, Guid.NewGuid(), "Mouse")), PlaybackId));
            Assert.Empty(Find(Tree(new DeviceNode(@"HID\LOST\1", @"USB\GONE\1", Keyboard, Guid.NewGuid(), "Keyboard")), PlaybackId));
        }

        [Fact]
        public void InputDeviceOutsidePci_DoesNotMatter()
        {
            Assert.Single(Find(Tree(new DeviceNode(@"ACPI\PNP0303\1", Root, Keyboard, RootContainer, "PS/2 keyboard")), PlaybackId));
        }

        [Fact]
        public void PlanLayout_PutsOnlyThatControllerOnTheAudioCore()
        {
            var topology = TopologyFixtures.Amd([8], [96UL * 1024 * 1024]);
            InterruptDevice[] devices = [Usb(Xhci1), Usb(Xhci2)];

            var rows = InterruptPolicy.PlanLayout(topology, devices, 0, Find(Tree(), PlaybackId));

            Assert.Equal([InterruptRole.Audio, InterruptRole.Usb], rows.Select(row => row.Role));
            Assert.Equal([8, 12], rows.Select(row => row.Cpu));
            Assert.Equal(1UL << 8, rows[0].Mask);
            Assert.Equal(["Headphones (DAC)", null], rows.Select(row => row.UsbAudio));
            Assert.All(rows, row => Assert.Null(row.Skip));

            // Nothing known about the USB devices: both stay on the USB core.
            Assert.All(InterruptPolicy.PlanLayout(topology, devices, 0), row => Assert.Equal(InterruptRole.Usb, row.Role));
        }

        [Fact]
        public void PlanLayout_AlreadyOnTheAudioCore_AndDisabledController()
        {
            var topology = TopologyFixtures.Amd([8], [96UL * 1024 * 1024]);
            var audio = Find(Tree(), PlaybackId);

            var set = Usb(Xhci1) with { Policy = InterruptDevice.SpecifiedProcessorsPolicy, AffinityMask = 1UL << 8 };
            Assert.True(Assert.Single(InterruptPolicy.PlanLayout(topology, [set], 0, audio)).AlreadySet);

            var disabled = Usb(Xhci1) with { Working = false };
            Assert.Equal(InterruptLayoutSkip.Disabled, Assert.Single(InterruptPolicy.PlanLayout(topology, [disabled], 0, audio)).Skip);
        }

        private static InterruptDevice Usb(string id) => new(id, "xHCI", "USB", true, true, true, null, 0, 0);
    }
}
