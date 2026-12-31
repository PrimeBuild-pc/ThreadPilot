/*
 * ThreadPilot - which USB controllers carry the default audio device or the mouse, with fake device trees.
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
            Use(nodes, defaults).Audio;

        private static UsbControllerUse Use(List<DeviceNode> nodes, params string[] defaults) =>
            InterruptPolicy.FindUsbControllerUse(nodes, defaults);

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
            Assert.Same(UsbControllerUse.None, InterruptPolicy.FindUsbControllerUse(null, [PlaybackId]));
            Assert.Empty(InterruptPolicy.FindUsbControllerUse([], [PlaybackId]).Audio);

            // The mouse is found without the audio endpoints.
            var use = InterruptPolicy.FindUsbControllerUse(Tree(), null);
            Assert.Empty(use.Audio);
            Assert.Equal([Xhci2], use.Mouse);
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

            var rows = InterruptPolicy.PlanLayout(topology, devices, 0, Use(Tree(), PlaybackId));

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
            var audio = Use(Tree(), PlaybackId);

            var set = Usb(Xhci1) with { Policy = InterruptDevice.SpecifiedProcessorsPolicy, AffinityMask = 1UL << 8 };
            Assert.True(Assert.Single(InterruptPolicy.PlanLayout(topology, [set], 0, audio)).AlreadySet);

            var disabled = Usb(Xhci1) with { Working = false };
            Assert.Equal(InterruptLayoutSkip.Disabled, Assert.Single(InterruptPolicy.PlanLayout(topology, [disabled], 0, audio)).Skip);
        }

        [Fact]
        public void MouseNextToTheDac_IsReportedAsShared()
        {
            var use = Use(Tree(new DeviceNode(@"HID\EXTRA\1", @"USB\ROOT_HUB30\1", Mouse, Guid.NewGuid(), "Mouse")), PlaybackId);

            Assert.Equal([Xhci1, Xhci2], use.Mouse.Order());
            Assert.Equal((Xhci1, "Headphones (DAC)"), (Assert.Single(use.MouseShared).Key, use.MouseShared[Xhci1]));
            Assert.Empty(use.Audio);
            Assert.Empty(Use(Tree(), PlaybackId).MouseShared);
        }

        [Fact]
        public void MouseFunctionOfAKeyboard_DoesNotCountNextToARealMouse()
        {
            // The keyboard with a mouse function is next to the DAC, the mouse on the other controller.
            var nodes = Tree(new DeviceNode(@"HID\KEYBOARD&COL04\1", @"USB\ROOT_HUB30\1", Mouse, Guid.NewGuid(), "HID-compliant mouse"));
            nodes = nodes.Select(node => node.InstanceId == @"USB\MOUSE\1" ? node with { BootMouse = true } : node).ToList();

            var use = Use(nodes, PlaybackId);

            Assert.Equal([Xhci2], use.Mouse);
            Assert.Empty(use.MouseShared);

            // It still keeps its controller off the audio core.
            Assert.Empty(use.Audio);
        }

        [Fact]
        public void KeyboardOrTheMouseOfTheDacItself_IsNoSharedMouse()
        {
            Assert.Empty(Use(Tree(new DeviceNode(@"HID\EXTRA\1", @"USB\ROOT_HUB30\1", Keyboard, Guid.NewGuid(), "Keyboard")), PlaybackId).MouseShared);

            // One physical device: it cannot be moved away from itself.
            Assert.Empty(Use(Tree(new DeviceNode(@"HID\DAC&MI_03\1", @"USB\DAC\1", Mouse, Dac, "HID-compliant mouse")), PlaybackId).MouseShared);
        }

        [Fact]
        public void UnknownDevice_CountsAsAMouseOnlyNextToAKnownOne()
        {
            var unknown = new DeviceNode(@"USB\UNKNOWN\1", @"USB\ROOT_HUB30\1", null, Guid.NewGuid(), "Unknown");

            Assert.Equal([Xhci1, Xhci2], Use(Tree(unknown)).Mouse.Order());
            Assert.Empty(Use(Tree(unknown).Where(node => node.ClassGuid != Mouse).ToList()).Mouse);
        }

        [Fact]
        public void PlanLayout_MouseControllerDoesNotShareTheUsbCore()
        {
            var topology = TopologyFixtures.Amd([8], [96UL * 1024 * 1024]);
            InterruptDevice[] devices = [Usb(Xhci1), Usb(Xhci2)];

            var rows = InterruptPolicy.PlanLayout(topology, devices, 0, Use(Tree()));

            Assert.Equal([InterruptRole.UsbOther, InterruptRole.Usb], rows.Select(row => row.Role));
            Assert.Equal([6, 12], rows.Select(row => row.Cpu));

            // Already there: nothing moves.
            var set = rows.Select(row => row.Device with { Policy = InterruptDevice.SpecifiedProcessorsPolicy, AffinityMask = row.Mask }).ToArray();
            Assert.All(InterruptPolicy.PlanLayout(topology, set, 0, Use(Tree())), row => Assert.True(row.AlreadySet));
        }

        [Fact]
        public void PlanLayout_WithoutASpareCoreOrAWorkingMouseController_KeepsOneUsbCore()
        {
            InterruptDevice[] devices = [Usb(Xhci1), Usb(Xhci2)];
            var eight = TopologyFixtures.Amd([8], [96UL * 1024 * 1024]);
            void AllOnTheUsbCore(IReadOnlyList<InterruptLayoutRow> rows)
            {
                Assert.All(rows, row => Assert.Equal(InterruptRole.Usb, row.Role));
                Assert.Single(rows.Select(row => row.Cpu).Distinct());
            }

            AllOnTheUsbCore(InterruptPolicy.PlanLayout(TopologyFixtures.Amd([6], [32UL * 1024 * 1024]), devices, 0, Use(Tree())));

            // The game holds two cores: five are left.
            AllOnTheUsbCore(InterruptPolicy.PlanLayout(eight, devices, 0b1111_0000, Use(Tree())));
            AllOnTheUsbCore(InterruptPolicy.PlanLayout(eight, [devices[0], devices[1] with { Working = false }], 0, Use(Tree())));
        }

        private static InterruptDevice Usb(string id) => new(id, "xHCI", "USB", true, true, true, null, 0, 0);
    }
}
