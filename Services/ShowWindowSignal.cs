namespace ThreadPilot.Services
{
    using System;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Security.AccessControl;
    using System.Security.Principal;
    using System.Threading;

    /// <summary>
    /// "Bring your window to the front", from a second launch to the running app. An event and not the control pipe,
    /// because the user can turn the pipe off. It carries no data: a non-elevated program of the same user can make the
    /// window appear (as it already can with the pipe's app.show), and nothing else. Other users cannot open it.
    /// </summary>
    internal static class ShowWindowSignal
    {
        private const uint AnyProcess = 0xFFFFFFFF;

        /// <summary>Gets the event name. One per user: a second user on the PC must not reach this one's window.</summary>
        internal static string EventName
        {
            get
            {
                using var identity = WindowsIdentity.GetCurrent();
                return $@"Global\ThreadPilot_Show_{identity.User!.Value}";
            }
        }

        /// <summary>Running app: creates the event. A signal sent before Listen is kept and delivered then.</summary>
        internal static EventWaitHandle Create(string? name = null)
        {
            using var identity = WindowsIdentity.GetCurrent();
            var security = new EventWaitHandleSecurity();
            security.AddAccessRule(new EventWaitHandleAccessRule(
                identity.User!, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
            foreach (var trusted in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            {
                security.AddAccessRule(new EventWaitHandleAccessRule(
                    new SecurityIdentifier(trusted, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
            }

            return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name ?? EventName, out _, security);
        }

        internal static RegisteredWaitHandle Listen(EventWaitHandle signal, Action show) =>
            ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);

        /// <summary>Second launch: asks the running app to show its window; false when no app of this user listens.</summary>
        internal static bool TrySend(string? name = null)
        {
            try
            {
                if (!EventWaitHandleAcl.TryOpenExisting(name ?? EventName, EventWaitHandleRights.Modify, out var signal))
                {
                    return false;
                }

                using (signal)
                {
                    // The user just clicked this process, so Windows lets it (and not the running app) take the foreground.
                    _ = AllowSetForegroundWindow(AnyProcess);
                    return signal.Set();
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(uint processId);
    }
}
