namespace ThreadPilot.Services;

using System.Runtime.InteropServices;

/// <summary>Windows notification for another power plan becoming active, whoever chose it.</summary>
internal static class ActivePowerPlanNotification
{
    private const int WmPowerBroadcast = 0x0218;
    private const int PbtPowerSettingChange = 0x8013;

    // GUID_ACTIVE_POWERSCHEME (winnt.h).
    private static readonly Guid ActivePowerScheme = new("31f9f286-5084-42fe-b720-2b0264993763");

    // Windows also posts the current plan right after registering.
    internal static void Register(nint window)
    {
        var setting = ActivePowerScheme;
        RegisterPowerSettingNotification(window, ref setting, 0);
    }

    // POWERBROADCAST_SETTING: setting GUID, data length, then the data (the GUID of the active plan).
    internal static bool TryRead(int message, nint wParam, nint lParam, out Guid plan)
    {
        plan = Guid.Empty;
        if (message != WmPowerBroadcast || wParam != PbtPowerSettingChange || lParam == 0 ||
            Marshal.PtrToStructure<Guid>(lParam) != ActivePowerScheme || Marshal.ReadInt32(lParam, 16) < 16)
        {
            return false;
        }

        plan = Marshal.PtrToStructure<Guid>(lParam + 20);
        return true;
    }

    [DllImport("user32.dll")]
    private static extern nint RegisterPowerSettingNotification(nint recipient, ref Guid setting, int flags);
}
