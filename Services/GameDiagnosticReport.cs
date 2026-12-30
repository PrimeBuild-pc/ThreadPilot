namespace ThreadPilot.Services;

using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ThreadPilot.Models;

internal static class GameDiagnosticReport
{
    public static string Read(GameBoostDecision? decision = null)
    {
        var parking = new Dictionary<ProcessorRef, bool>();
        var topology = new WindowsCpuTopologyProvider().CreateSnapshot(default, parking);
        using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        var lines = new List<string> { $"{cpu?.GetValue("ProcessorNameString") ?? "Unknown CPU"}" };
        var groups = topology.LogicalProcessors.GroupBy(p => topology.TryGetLastLevelCacheIndex(p, out var i) ? i : -1).ToList();
        var anyL3 = groups.Any(group => topology.TryGetLastLevelCacheSize(group.Key, out _));
        foreach (var group in groups)
        {
            // Core Ultra LP E-cores have no L3: Windows gives them a cache index but lists no L3 for them.
            var size = topology.TryGetLastLevelCacheSize(group.Key, out var bytes) ? $"{bytes / 1048576} MiB" : anyL3 ? "no L3" : "unknown size";
            var parked = group.All(parking.ContainsKey) ? $"{group.Count(p => parking[p])}/{group.Count()}" : "unknown";
            var game = decision?.GameSelection?.GlobalLogicalProcessorIndexes;
            var background = decision?.BackgroundSelection?.GlobalLogicalProcessorIndexes;
            var selected = decision == null ? "" : $", requested game/background CPUs: {group.Count(p => game?.Contains(p.GlobalIndex) == true)}/{group.Count(p => background?.Contains(p.GlobalIndex) == true)}";
            var name = size == "no L3" ? $"CPUs {string.Join(", ", group.Select(p => p.GlobalIndex))}" : $"L3 {(group.Key < 0 ? "unknown" : group.Key)}";
            lines.Add($"{name} ({size}), parked logical processors: {parked}{selected}");
        }

        if (topology.Signature.LastLevelCacheGroupCount > 1 && $"{cpu?.GetValue("ProcessorNameString")}".Contains("AMD"))
        {
            lines.Add("AMD V-Cache optimizer: " + Query("Win32_PnPSignedDriver", "DeviceName, DriverVersion", " WHERE DeviceName LIKE '%3D V-Cache%'"));
        }

        if ($"{cpu?.GetValue("ProcessorNameString")}".Contains("Intel") && cpu?.GetValue("Update Revision") is byte[] revision && revision.Length == 8)
            lines.Add($"Intel microcode (registry): 0x{BitConverter.ToUInt32(revision, 4):X}. Check the OEM BIOS guidance for this model.");

        using var graphics = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
        lines.Add("HAGS preference: " + (graphics?.GetValue("HwSchMode") switch
        {
            1 => "off", 2 => "on", _ => "Windows default or unknown",
        }) + ".");
        using var gameBar = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar");
        lines.Add("Game Mode preference: " + (gameBar?.GetValue("AutoGameModeEnabled") switch
        {
            null => "Windows default (on)", 0 => "off", 1 => "on", _ => "unknown",
        }));

        lines.Add("Display adapters (driver): " + Query("Win32_VideoController", "Name, DriverVersion", ""));
        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
            var hz = EnumDisplaySettings(screen.DeviceName, -1, ref mode) && mode.Frequency > 1 ? $"{mode.Frequency} Hz" : "unknown refresh";
            lines.Add($"{screen.DeviceName} · {screen.Bounds.Width} × {screen.Bounds.Height} · {hz} · {ReadDisplayAdapter(screen.DeviceName)}");
        }
        lines.Add("RAM (bytes): " + Query("Win32_ComputerSystem", "TotalPhysicalMemory", ""));
        lines.Add("VRR, game adapter and driver profile overrides: unknown. Record display, frame cap and frame generation with the capture.");
        return string.Join(Environment.NewLine, lines);
    }

    // DEVMODEW offsets for dmSize and dmDisplayFrequency (wingdi.h).
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(184)] public uint Frequency;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int index, ref DisplayMode mode);

    private static unsafe string ReadDisplayAdapter(string device)
    {
        var adapter = new OpenDisplayAdapter { DeviceName = device };
        if (D3DKMTOpenAdapterFromGdiDisplayName(ref adapter) != 0) return "HAGS and VRAM unknown";
        try
        {
            var caps = QueryHagsCaps(adapter.Handle);
            string hags = caps == null ? "unknown" : (caps & 1) == 0 ? "unsupported"
                : (caps & 2) != 0 ? "enabled" : "disabled";
            // GETSEGMENTSIZE returns dedicated video, dedicated system and shared system memory in bytes.
            ulong* segments = stackalloc ulong[3];
            var query = new AdapterQuery { Adapter = adapter.Handle, Type = 3, Data = (nint)segments, Size = 3 * sizeof(ulong) };
            var vram = D3DKMTQueryAdapterInfo(ref query) == 0 ? $"{segments[0] / 1048576} MiB" : "unknown";
            return $"HAGS {hags} · dedicated video memory {vram}";
        }
        finally { _ = D3DKMTCloseAdapter(ref adapter.Handle); }
    }

    // d3dkmthk.h: WDDM_2_7_CAPS bits 0/1 are supported/enabled for this adapter.
    private static unsafe uint? QueryHagsCaps(uint handle)
    {
        uint caps = 0;
        var query = new AdapterQuery { Adapter = handle, Type = 70, Data = (nint)(&caps), Size = sizeof(uint) };
        return D3DKMTQueryAdapterInfo(ref query) == 0 ? caps : null;
    }

    // Windows Settings shows the HAGS switch only when an adapter's driver reports support. Every
    // adapter is checked because on hybrid laptops the dGPU drives no display.
    public static bool IsHagsSupported() => QueryHags().Supported;

    // Whether HAGS runs now on an adapter that supports it: what the last restart applied, not
    // the pending HwSchMode preference. Null when no adapter reports support.
    public static bool? IsHagsRunning()
    {
        var (supported, enabled) = QueryHags();
        return supported ? enabled : null;
    }

    private static (bool Supported, bool Enabled) QueryHags()
    {
        var adapters = new EnumAdapters2();
        if (D3DKMTEnumAdapters2(ref adapters) != 0 || adapters.Count == 0) return (false, false);
        var infos = new AdapterInfo[adapters.Count];
        var pin = GCHandle.Alloc(infos, GCHandleType.Pinned);
        try
        {
            adapters.Adapters = pin.AddrOfPinnedObject();
            if (D3DKMTEnumAdapters2(ref adapters) != 0) return (false, false);
        }
        finally { pin.Free(); }

        bool supported = false, enabled = false;
        for (var i = 0; i < adapters.Count; i++)
        {
            var caps = QueryHagsCaps(infos[i].Handle) ?? 0;
            supported |= (caps & 1) == 1;
            enabled |= (caps & 3) == 3;
            _ = D3DKMTCloseAdapter(ref infos[i].Handle);
        }

        return (supported, enabled);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterInfo
    {
        public uint Handle;
        public uint LuidLow;
        public int LuidHigh;
        public uint Sources;
        public int Present;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumAdapters2
    {
        public uint Count;
        public nint Adapters;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenDisplayAdapter
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public uint Handle;
        public uint LuidLow;
        public int LuidHigh;
        public uint Source;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterQuery
    {
        public uint Adapter, Type;
        public nint Data;
        public uint Size;
    }

    [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromGdiDisplayName(ref OpenDisplayAdapter adapter);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery query);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref uint adapter);
    [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(ref EnumAdapters2 adapters);

    private static string Query(string table, string fields, string filter)
    {
        try
        {
            using var search = new ManagementObjectSearcher($"SELECT {fields} FROM {table}{filter}");
            using var rows = search.Get();
            var values = new List<string>();
            foreach (ManagementObject row in rows)
            {
                using (row) values.Add(string.Join(", ", fields.Split(", ").Select(f => row[f]?.ToString() ?? "unknown")));
            }

            return values.Count > 0 ? string.Join(" / ", values) : "unknown";
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return "unknown";
        }
    }
}
