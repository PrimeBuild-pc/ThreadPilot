namespace ThreadPilot.Services;

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

internal static class WindowsSessionUser
{
    internal static bool IsCurrent()
    {
        using var process = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        var user = ReadSessionInfo(process.SessionId, 5);
        var domain = ReadSessionInfo(process.SessionId, 7);
        return !string.IsNullOrEmpty(user)
            && new NTAccount(domain ?? string.Empty, user).Translate(typeof(SecurityIdentifier)).Equals(identity.User);
    }

    private static string? ReadSessionInfo(int sessionId, int field)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, field, out var value, out _))
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(value);
        }
        finally
        {
            WTSFreeMemory(value);
        }
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
