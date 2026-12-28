namespace ThreadPilot.Services;

using System.Runtime.InteropServices;

/// <summary>Windows notification for the console display turning on, dimming or off.</summary>
internal static class DisplayStateNotification
{
    private const int WmPowerBroadcast = 0x0218;
    private const int PbtPowerSettingChange = 0x8013;
    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");

    // Windows also posts the current state right after registering.
    internal static void Register(nint window)
    {
        var setting = ConsoleDisplayState;
        RegisterPowerSettingNotification(window, ref setting, 0);
    }

    // POWERBROADCAST_SETTING: setting GUID, data length, then the data (0 off, 1 on, 2 dimmed).
    internal static bool TryRead(int message, nint wParam, nint lParam, out bool isOff)
    {
        isOff = false;
        if (message != WmPowerBroadcast || wParam != PbtPowerSettingChange || lParam == 0 ||
            Marshal.PtrToStructure<Guid>(lParam) != ConsoleDisplayState)
        {
            return false;
        }

        isOff = Marshal.ReadInt32(lParam, 20) == 0;
        return true;
    }

    [DllImport("user32.dll")]
    private static extern nint RegisterPowerSettingNotification(nint recipient, ref Guid setting, int flags);
}
