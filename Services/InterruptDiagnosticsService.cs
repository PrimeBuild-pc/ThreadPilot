namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Management;
    using System.Net.NetworkInformation;
    using System.Runtime.InteropServices;
    using System.Security;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using ThreadPilot.Models;

    /// <summary>
    /// Read side of the Interrupts and latency page. Registry and WMI only, never writes.
    /// Ported from TweakHub (CpuLoad, InterruptService.ReadDevices), same author, MIT.
    /// </summary>
    public sealed class InterruptDiagnosticsService : IInterruptDiagnosticsService
    {
        internal const string NetworkAdapterClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";
        private const string EnumPath = @"SYSTEM\CurrentControlSet\Enum";
        private const string InterruptManagement = @"Device Parameters\Interrupt Management";
        private const int ProcessorPerformanceInformation = 8; // SystemProcessorPerformanceInformation
        private const int EntrySize = 48;                      // Idle, Kernel (includes idle), User, Dpc, Interrupt (100 ns), InterruptCount
        private const int MaxGroupProcessors = 64;
        private const uint PciInterruptSupport = 14;        // DEVPKEY_PciDevice_InterruptSupport
        private const uint PciInterruptMessageMaximum = 15; // DEVPKEY_PciDevice_InterruptMessageMaximum
        private const uint DevPropTypeUInt32 = 7;
        private const int CrSuccess = 0;
        private const int CrNoSuchDevNode = 0x0D;
        private const int CrBufferSmall = 0x1A;
        private const int PresentDevicesOnly = 0x100; // CM_GETIDLIST_FILTER_PRESENT
        private const int NoDefaultEndpoint = unchecked((int)0x80070490); // HRESULT of ERROR_NOT_FOUND

        // devpkey.h
        private static readonly DevPropKey ClassGuidKey = new(new("a45c254e-df1c-4efd-8020-67d146a850e0"), 10);
        // USB HID class, boot interface subclass, mouse protocol.
        private const string BootMouseId = @"USB\Class_03&SubClass_01&Prot_02";

        private static readonly DevPropKey FriendlyNameKey = new(new("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
        private static readonly DevPropKey DescriptionKey = new(new("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
        private static readonly DevPropKey CompatibleIdsKey = new(new("a45c254e-df1c-4efd-8020-67d146a850e0"), 4);
        private static readonly DevPropKey ContainerIdKey = new(new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);

        private static readonly Guid PciDevicePropertySet = new("3AB22E31-8264-4b4e-9AF5-A8D2D8E33E62"); // pciprop.h

        private readonly ILogger<InterruptDiagnosticsService> logger;
        private int groupWarningLogged;

        public InterruptDiagnosticsService(ILogger<InterruptDiagnosticsService> logger)
        {
            this.logger = logger;
        }

        public async Task<IReadOnlyList<CpuInterruptLoad>> SampleLoadAsync(TimeSpan duration, CancellationToken cancellationToken = default)
        {
            if (Environment.ProcessorCount > MaxGroupProcessors && Interlocked.Exchange(ref this.groupWarningLogged, 1) == 0)
            {
                this.logger.LogInformation("Interrupt load: {Count} logical CPUs, only processor group 0 is sampled", Environment.ProcessorCount);
            }

            var before = ReadProcessorPerformance();
            await Task.Delay(duration, cancellationToken).ConfigureAwait(false);
            var after = ReadProcessorPerformance();
            if (before is null || after is null)
            {
                this.logger.LogWarning("Interrupt load: NtQuerySystemInformation(SystemProcessorPerformanceInformation) failed");
                return [];
            }

            return Compare(before, after, duration.TotalSeconds);
        }

        public Task<IReadOnlyList<InterruptDevice>> GetDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.Run<IReadOnlyList<InterruptDevice>>(this.ReadDevices, cancellationToken);

        public Task<IReadOnlyList<NetworkRssInfo>> GetNetworkRssAsync(CancellationToken cancellationToken = default) =>
            Task.Run<IReadOnlyList<NetworkRssInfo>>(() => ReadNetworkRss(UpInterfaceIds()), cancellationToken);

        public Task<UsbControllerUse> GetUsbControllerUseAsync(CancellationToken cancellationToken = default) =>
            Task.Run(() => InterruptPolicy.FindUsbControllerUse(ReadDeviceTree(), this.ReadDefaultAudioEndpoints()), cancellationToken);

        /// <summary>Every present device; null when the list or a device in it cannot be read.</summary>
        internal static IReadOnlyList<DeviceNode>? ReadDeviceTree()
        {
            if (PresentDeviceIds() is not { } ids)
            {
                return null;
            }

            var nodes = new List<DeviceNode>(ids.Length);
            foreach (var id in ids)
            {
                var located = CM_Locate_DevNodeW(out var node, id, 0);
                if (located == CrNoSuchDevNode)
                {
                    continue; // unplugged since the list was read
                }

                if (located != CrSuccess)
                {
                    return null;
                }

                nodes.Add(new DeviceNode(
                    id,
                    ParentId(id),
                    ReadGuid(node, ClassGuidKey),
                    ReadGuid(node, ContainerIdKey),
                    ReadText(node, FriendlyNameKey) ?? ReadText(node, DescriptionKey) ?? id,
                    id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)
                        && ReadText(node, CompatibleIdsKey)?.Contains(BootMouseId, StringComparison.OrdinalIgnoreCase) == true));
            }

            return nodes;
        }

        /// <summary>Per-CPU load between two SystemProcessorPerformanceInformation buffers taken seconds apart.</summary>
        internal static IReadOnlyList<CpuInterruptLoad> Compare(byte[] before, byte[] after, double seconds)
        {
            long Delta(int cpu, int field) =>
                BitConverter.ToInt64(after, (cpu * EntrySize) + (field * 8)) - BitConverter.ToInt64(before, (cpu * EntrySize) + (field * 8));

            return Enumerable.Range(0, Math.Min(before.Length, after.Length) / EntrySize).Select(cpu =>
            {
                var total = Delta(cpu, 1) + Delta(cpu, 2); // kernel time includes idle time
                var interrupts = unchecked(BitConverter.ToUInt32(after, (cpu * EntrySize) + 40) - BitConverter.ToUInt32(before, (cpu * EntrySize) + 40));
                if (total <= 0)
                {
                    return new CpuInterruptLoad(cpu, 0, 0, interrupts / Math.Max(0.001, seconds));
                }

                return new CpuInterruptLoad(
                    cpu,
                    Math.Clamp(100.0 * (total - Delta(cpu, 0)) / total, 0, 100),
                    Math.Clamp(100.0 * (Delta(cpu, 3) + Delta(cpu, 4)) / total, 0, 100),
                    interrupts / Math.Max(0.001, seconds));
            }).ToList();
        }

        /// <summary>AssignmentSetOverride as REG_BINARY (little endian), QWORD or DWORD; 0 when absent or another kind.</summary>
        internal static ulong ParseMask(object? value)
        {
            var bytes = value switch
            {
                byte[] b => b,
                long number => BitConverter.GetBytes(number),
                int number => BitConverter.GetBytes((uint)number),
                _ => [],
            };
            var mask = new byte[8];
            Array.Copy(bytes, mask, Math.Min(bytes.Length, 8));
            return BitConverter.ToUInt64(mask);
        }

        /// <summary>PCI class 04 subclass 03: High Definition Audio controller.</summary>
        internal static bool IsHdAudio(IEnumerable<string>? compatibleIds) =>
            compatibleIds?.Any(id => id.Contains("CC_0403", StringComparison.OrdinalIgnoreCase)) == true;

        /// <summary>
        /// Bus and address (device &lt;&lt; 16 | function, as DEVPKEY_Device_Address) from the Enum key's LocationInformation,
        /// whose raw value ends with the language independent "(bus,device,function)".
        /// </summary>
        internal static (int Bus, int Address)? ParseLocation(string? location)
        {
            var open = location?.LastIndexOf('(') ?? -1;
            if (location is null || open < 0 || !location.EndsWith(')'))
            {
                return null;
            }

            var parts = location[(open + 1)..^1].Split(',');
            if (parts.Length == 3
                && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var bus)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var device)
                && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var function))
            {
                return (bus, (device << 16) | function);
            }

            return null;
        }

        /// <summary>A DWORD or a numeric string (NDIS keywords are usually REG_SZ); null otherwise.</summary>
        internal static int? ParseInt(object? value) => value switch
        {
            int number => number,
            long number when number is >= int.MinValue and <= int.MaxValue => (int)number,
            string text when int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        };

        /// <summary>Physical adapters (NCF_PHYSICAL): Ethernet always, others (Wi-Fi) only when the driver exposes *RSS.</summary>
        internal static bool IsRssCandidate(int? ifType, int? characteristics, bool exposesRss) =>
            characteristics is { } c && (c & 0x4) != 0 && (ifType == 6 || exposesRss);

        /// <summary>
        /// MSISupported is 0 and ThreadPilot is not the reason: it never wrote the value, or found it at 0.
        /// trackedOriginal is null when ThreadPilot did not write the value, empty when the value did not exist before.
        /// </summary>
        internal static bool IsMsiOffByDriver(int? current, string? trackedOriginal) =>
            current == 0 && trackedOriginal is null or "0";

        /// <summary>
        /// MSISupported decides. Without the value, a device whose hardware has only MSI or MSI-X still uses them:
        /// it has no line-based interrupts.
        /// </summary>
        internal static bool IsMsiEnabled(int? msiSupported, InterruptSupport? hardware) =>
            msiSupported == 1
            || (msiSupported is null && hardware is { } types && types != InterruptSupport.None && (types & InterruptSupport.LineBased) == 0);

        private static byte[]? ReadProcessorPerformance()
        {
            var buffer = new byte[EntrySize * MaxGroupProcessors];
            if (NtQuerySystemInformation(ProcessorPerformanceInformation, buffer, buffer.Length, out var returned) != 0 || returned <= 0 || returned % EntrySize != 0)
            {
                return null;
            }

            Array.Resize(ref buffer, returned);
            return buffer;
        }

        private List<InterruptDevice> ReadDevices()
        {
            var entities = new List<(string Id, string Name, string Class, int Problem, string[] Compatible)>();
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT PNPDeviceID, Name, PNPClass, ConfigManagerErrorCode, CompatibleID, Present FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'PCI\\\\%' OR PNPDeviceID LIKE 'HDAUDIO\\\\%'");
                using var results = searcher.Get();
                foreach (ManagementObject device in results)
                {
                    using (device)
                    {
                        if (device["PNPDeviceID"] is not string id || device["Present"] is false)
                        {
                            continue;
                        }

                        entities.Add((
                            id,
                            device["Name"] as string ?? id,
                            device["PNPClass"] as string ?? string.Empty,
                            (int)Convert.ToUInt32(device["ConfigManagerErrorCode"] ?? 0u, CultureInfo.InvariantCulture),
                            device["CompatibleID"] as string[] ?? []));
                    }
                }
            }
            catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
            {
                this.logger.LogWarning(ex, "Interrupt devices: Win32_PnPEntity query failed");
                return [];
            }

            // Controllers with at least one working HD Audio function behind them.
            var audioParents = entities
                .Where(e => e.Problem == 0 && e.Id.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase))
                .Select(e => ParentId(e.Id))
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var up = UpInterfaceIds();

            return entities
                .Where(e => e.Id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase))
                .Select(e => ReadDevice(e.Id, e.Name, e.Class, e.Problem, e.Compatible, audioParents, up))
                .OfType<InterruptDevice>()
                .ToList();
        }

        private static InterruptDevice? ReadDevice(string id, string name, string deviceClass, int problem, string[] compatible, HashSet<string> audioParents, HashSet<string> up)
        {
            try
            {
                using var enumKey = Registry.LocalMachine.OpenSubKey($@"{EnumPath}\{id}");
                using var msi = Registry.LocalMachine.OpenSubKey($@"{EnumPath}\{id}\{InterruptManagement}\MessageSignaledInterruptProperties");
                using var affinity = Registry.LocalMachine.OpenSubKey($@"{EnumPath}\{id}\{InterruptManagement}\Affinity Policy");
                var hd = IsHdAudio(compatible);
                var msiSupported = ParseInt(msi?.GetValue("MSISupported"));
                var (support, maxMessages) = ReadHardwareSupport(id);
                // Every device: GPU audio pairing, and telling apart devices with the same name (several USB controllers).
                var location = ParseLocation(enumKey?.GetValue("LocationInformation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);
                return new InterruptDevice(
                    id,
                    name,
                    deviceClass,
                    problem == 0,
                    MsiCapable: msi is not null,
                    MsiEnabled: IsMsiEnabled(msiSupported, support),
                    MessageLimit: ParseInt(msi?.GetValue("MessageNumberLimit")),
                    Policy: ParseInt(affinity?.GetValue("DevicePolicy")) ?? 0,
                    AffinityMask: ParseMask(affinity?.GetValue("AssignmentSetOverride")),
                    IsHdAudio: hd,
                    Bus: location?.Bus,
                    Address: location?.Address,
                    NetConnected: NetConnected(enumKey, up),
                    AudioInUse: !hd || audioParents.Contains(id),
                    ProblemCode: problem,
                    Service: enumKey?.GetValue("Service") as string,
                    HardwareSupport: support,
                    HardwareMaxMessages: maxMessages,
                    MsiOffByDriver: IsMsiOffByDriver(msiSupported, msiSupported == 0 ? TrackedMsiOriginal(id) : null));
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                return null; // a device key we cannot read is left out, not the whole list
            }
        }

        /// <summary>The value MSISupported had before ThreadPilot wrote the current one; null when it did not write it.</summary>
        private static string? TrackedMsiOriginal(string id)
        {
            try
            {
                return RegistryTweakHistory.GetTrackedOriginal(Registry.LocalMachine, InterruptTweakService.MsiPath(id), "MSISupported") is { } original
                    ? original.Text ?? string.Empty
                    : null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return null; // an unreadable history entry must not hide the device
            }
        }

        /// <summary>What the PCI function supports, from the PCI bus driver; null values when Windows does not report them.</summary>
        internal static (InterruptSupport? Support, int? MaxMessages) ReadHardwareSupport(string id)
        {
            if (CM_Locate_DevNodeW(out var node, id, 0) != 0)
            {
                return (null, null);
            }

            return ((InterruptSupport?)ReadPciProperty(node, PciInterruptSupport), (int?)ReadPciProperty(node, PciInterruptMessageMaximum));
        }

        private static uint? ReadPciProperty(uint node, uint propertyId)
        {
            var key = new DevPropKey(PciDevicePropertySet, propertyId);
            var size = sizeof(uint);
            return CM_Get_DevNode_PropertyW(node, in key, out var type, out var value, ref size, 0) == 0
                && type == DevPropTypeUInt32
                && size == sizeof(uint)
                ? value
                : null;
        }

        /// <summary>Whether the network adapter on this device has a link; null when the device is not a network adapter.</summary>
        private static bool? NetConnected(RegistryKey? enumKey, HashSet<string> up)
        {
            if (enumKey?.GetValue("Driver") is not string driver)
            {
                return null;
            }

            using var adapter = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driver}");
            return adapter?.GetValue("NetCfgInstanceId") is string guid ? up.Contains(guid) : null;
        }

        private static List<NetworkRssInfo> ReadNetworkRss(HashSet<string> up)
        {
            var result = new List<NetworkRssInfo>();
            try
            {
                using var adapters = Registry.LocalMachine.OpenSubKey(NetworkAdapterClassPath);
                foreach (var subKey in adapters?.GetSubKeyNames() ?? [])
                {
                    var path = $@"{NetworkAdapterClassPath}\{subKey}";
                    try
                    {
                        using var adapter = Registry.LocalMachine.OpenSubKey(path);
                        var rss = adapter?.GetValue("*RSS");
                        if (adapter is null || !IsRssCandidate(ParseInt(adapter.GetValue("*IfType")), ParseInt(adapter.GetValue("Characteristics")), rss is not null))
                        {
                            continue;
                        }

                        using var range = adapter.OpenSubKey(@"Ndi\Params\*RssBaseProcNumber");
                        result.Add(new NetworkRssInfo(
                            adapter.GetValue("DeviceInstanceID") as string ?? string.Empty,
                            adapter.GetValue("DriverDesc") as string ?? subKey,
                            path,
                            adapter.GetValue("NetCfgInstanceId") is string guid && up.Contains(guid),
                            ParseInt(rss) is { } enabled ? enabled != 0 : null,
                            ParseInt(adapter.GetValue("*RssBaseProcNumber")),
                            ParseInt(adapter.GetValue("*MaxRssProcessors")),
                            ParseInt(range?.GetValue("min")),
                            ParseInt(range?.GetValue("max"))));
                    }
                    catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
                    {
                        // VPN and vendor virtual adapters can ship tighter ACLs: skip that key only.
                    }
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
            }

            return result;
        }

        private static HashSet<string> UpInterfaceIds()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
                    .Select(adapter => adapter.Id)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch (NetworkInformationException)
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>IDs of the default playback and recording devices; null when Core Audio cannot be read.</summary>
        private List<string>? ReadDefaultAudioEndpoints()
        {
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                var ids = new List<string>();
                foreach (var flow in new[] { 0, 1 }) // eRender, eCapture
                {
                    // Role eConsole (0) is the one games use.
                    var result = enumerator.GetDefaultAudioEndpoint(flow, 0, out var device);
                    if (result == NoDefaultEndpoint)
                    {
                        continue;
                    }

                    if (result != 0 || device == null || device.GetId(out var id) != 0 || string.IsNullOrEmpty(id))
                    {
                        this.logger.LogInformation("Default audio devices: Core Audio returned 0x{Result:X8}", result);
                        return null;
                    }

                    ids.Add(id);
                }

                return ids;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                this.logger.LogInformation(ex, "Default audio devices: Core Audio is not available");
                return null;
            }
        }

        private static string[]? PresentDeviceIds()
        {
            // A device can appear between the size query and the read: ask again a few times.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                if (CM_Get_Device_ID_List_SizeW(out var length, null, PresentDevicesOnly) != CrSuccess || length <= 0)
                {
                    return null;
                }

                var buffer = new char[length];
                var result = CM_Get_Device_ID_ListW(null, buffer, length, PresentDevicesOnly);
                if (result == CrSuccess)
                {
                    return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                }

                if (result != CrBufferSmall)
                {
                    return null;
                }
            }

            return null;
        }

        private static Guid? ReadGuid(uint node, DevPropKey key) =>
            ReadProperty(node, key) is { Length: 16 } bytes ? new Guid(bytes) : null;

        private static string? ReadText(uint node, DevPropKey key) =>
            ReadProperty(node, key) is { } bytes && Encoding.Unicode.GetString(bytes).TrimEnd('\0') is { Length: > 0 } text ? text : null;

        private static byte[]? ReadProperty(uint node, DevPropKey key)
        {
            var buffer = new byte[512];
            var size = buffer.Length;
            var result = CM_Get_DevNode_PropertyW(node, in key, out _, buffer, ref size, 0);
            if (result == CrBufferSmall)
            {
                buffer = new byte[size];
                result = CM_Get_DevNode_PropertyW(node, in key, out _, buffer, ref size, 0);
            }

            return result == CrSuccess ? buffer[..size] : null;
        }

        private static string? ParentId(string instanceId)
        {
            if (CM_Locate_DevNodeW(out var node, instanceId, 0) != 0 || CM_Get_Parent(out var parent, node, 0) != 0)
            {
                return null;
            }

            var buffer = new char[512];
            return CM_Get_Device_IDW(parent, buffer, buffer.Length, 0) == 0 ? new string(buffer).TrimEnd('\0') : null;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int infoClass, byte[] buffer, int length, out int returned);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_PropertyW(uint devInst, in DevPropKey key, out uint type, out uint buffer, ref int size, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_PropertyW(uint devInst, in DevPropKey key, out uint type, [Out] byte[] buffer, ref int size, int flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_List_SizeW(out int length, string? filter, int flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, int length, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_Parent(out uint parent, uint devInst, int flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_IDW(uint devInst, [Out] char[] buffer, int length, int flags);

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct DevPropKey(Guid category, uint id)
        {
            private readonly Guid category = category;
            private readonly uint id = id;
        }

        // mmdeviceapi.h; members before the ones used only keep their place in the vtable.
        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator;

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int stateMask, out nint devices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(in Guid interfaceId, int classContext, nint activationParameters, out nint instance);

            [PreserveSig]
            int OpenPropertyStore(int access, out nint store);

            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? id);
        }
    }
}
