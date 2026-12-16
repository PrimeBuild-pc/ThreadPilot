namespace ThreadPilot.Cli
{
    using System.Security.Principal;
    using Microsoft.Win32;

    /// <summary>Whether tp runs elevated, and how to tell the user to run a write elevated (decision 10 of the CLI plan).</summary>
    internal static class Elevation
    {
        public static bool IsElevated()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static string WriteRefusedMessage() => SudoPrintsHere()
            ? "This command changes the system: run it from an administrator terminal, or with 'sudo tp ...'."
            : "This command changes the system: run it from an administrator terminal.";

        /// <summary>
        /// Windows sudo is there and enabled in a mode that keeps the output in this console (2 = input closed, 3 = inline);
        /// mode 1 opens a new window, where tp's answer would be lost.
        /// </summary>
        private static bool SudoPrintsHere()
        {
            if (!File.Exists(Path.Combine(Environment.SystemDirectory, "sudo.exe")))
            {
                return false;
            }

            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Sudo");
            return key?.GetValue("Enabled") is int mode && mode >= 2;
        }
    }
}
