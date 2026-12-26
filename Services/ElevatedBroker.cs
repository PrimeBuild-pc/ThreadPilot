namespace ThreadPilot.Services
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.ComponentModel;
    using System.IO;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Security.Principal;
    using System.Threading;
    using ThreadPilot.Cli.Protocol;

    /// <summary>
    /// The only part of ThreadPilot that runs as SYSTEM, started by the tasks in LaunchTask. It starts ThreadPilot.exe in the
    /// user's session with the user's own elevated token and an environment the user cannot influence, then ends. It takes
    /// nothing from the caller, reads no settings and opens no window. Program runs it before anything else is loaded.
    /// </summary>
    internal static class ElevatedBroker
    {
        internal const int AccessDenied = 5; // ERROR_ACCESS_DENIED
        internal const int NotFound = 1168; // ERROR_NOT_FOUND
        internal const int BadArguments = 87; // ERROR_INVALID_PARAMETER

        /// <summary>At sign-in the task can run before the session is active or the profile is loaded.</summary>
        internal static readonly TimeSpan SignInWait = TimeSpan.FromSeconds(60);

        private const int TokenElevationType = 18;
        private const int TokenLinkedToken = 19;
        private const int TokenSessionId = 12;
        private const int ElevationTypeLimited = 3;

        // Windows known folder IDs: FOLDERID_Profile, FOLDERID_RoamingAppData, FOLDERID_LocalAppData.
        private static readonly Guid ProfileFolder = new("5E6C858F-0E22-4760-9AFE-EA3317B67173");
        private static readonly Guid RoamingFolder = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");
        private static readonly Guid LocalFolder = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");

        // Settings of the .NET runtimes and their host: some of them name a DLL to load. ThreadPilot needs none.
        private static readonly string[] RuntimePrefixes = ["DOTNET_", "CORECLR_", "COR_", "COMPLUS_", "COREHOST_"];

        /// <summary>Runs the broker for the arguments after --elevated-broker. Returns the task's result, 0 when the app was started.</summary>
        internal static int Run(string[] arguments)
        {
            if (AppArguments(arguments) is not { } appArguments)
            {
                return BadArguments;
            }

            using (var self = WindowsIdentity.GetCurrent())
            {
                if (!self.IsSystem || StoreDistribution.IsStoreBuild || !InstallPath.IsProtectedWithoutLinks(Environment.ProcessPath))
                {
                    return AccessDenied;
                }
            }

            var (mode, userSid) = (arguments[0], arguments[1]);
            return Retry(
                () => TryStart(Environment.ProcessPath!, appArguments, userSid),
                mode == LaunchTask.LaunchMode ? TimeSpan.Zero : SignInWait,
                Thread.Sleep);
        }

        /// <summary>The app's arguments for a mode and a user's SID; null for anything the tasks do not contain.</summary>
        internal static string? AppArguments(string[] arguments)
        {
            if (arguments is not [var mode, var sid])
            {
                return null;
            }

            try
            {
                if (new SecurityIdentifier(sid).Value != sid)
                {
                    return null;
                }
            }
            catch (ArgumentException)
            {
                return null;
            }

            return mode switch
            {
                LaunchTask.LaunchMode => "--launched-via-task",
                LaunchTask.SignInMode => "--launched-via-task --autostart",
                LaunchTask.SignInTrayMode => "--launched-via-task --autostart --start-minimized",
                _ => null,
            };
        }

        /// <summary>Tries once, then every second until it works or the time is over. Returns the last result.</summary>
        internal static int Retry(Func<int> attempt, TimeSpan limit, Action<TimeSpan> sleep)
        {
            var step = TimeSpan.FromSeconds(1);
            for (var waited = TimeSpan.Zero; ; waited += step)
            {
                int result;
                try
                {
                    result = attempt();
                }
                catch (Win32Exception ex)
                {
                    result = ex.NativeErrorCode == 0 ? NotFound : ex.NativeErrorCode;
                }

                if (result == 0 || waited >= limit)
                {
                    return result;
                }

                sleep(step);
            }
        }

        /// <summary>
        /// The variables for the app: the machine's, without those of the .NET runtime, plus the user's folders. Nothing comes
        /// from the variables the user can edit.
        /// </summary>
        internal static SortedDictionary<string, string> BuildEnvironment(
            IEnumerable<KeyValuePair<string, string>> machine, string domain, string user, string profile, string roaming, string local)
        {
            var environment = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in machine)
            {
                if (!RuntimePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    environment[name] = value;
                }
            }

            var drive = (Path.GetPathRoot(profile) ?? string.Empty).TrimEnd('\\');
            var temp = Path.Combine(local, "Temp");
            environment["USERNAME"] = user;
            environment["USERDOMAIN"] = domain;
            environment["USERPROFILE"] = profile;
            environment["HOMEDRIVE"] = drive;
            environment["HOMEPATH"] = profile[drive.Length..];
            environment["APPDATA"] = roaming;
            environment["LOCALAPPDATA"] = local;
            environment["TEMP"] = temp;
            environment["TMP"] = temp;
            return environment;
        }

        internal static string EnvironmentBlock(IEnumerable<KeyValuePair<string, string>> environment) =>
            string.Concat(environment.Select(variable => $"{variable.Key}={variable.Value}\0")) + "\0";

        /// <summary>Starts a program with the given primary token on the user's desktop, with a clean environment.</summary>
        internal static int StartWithToken(IntPtr token, string executable, string arguments, IEnumerable<KeyValuePair<string, string>> machine)
        {
            const uint unicodeEnvironment = 0x400;
            const uint normalPriority = 0x20;

            using var identity = new WindowsIdentity(token);
            var profile = KnownFolder(token, ProfileFolder);
            var (domain, user) = AccountName(identity, profile);
            var environment = Marshal.StringToHGlobalUni(EnvironmentBlock(BuildEnvironment(
                machine, domain, user, profile,
                KnownFolder(token, RoamingFolder),
                KnownFolder(token, LocalFolder))));
            try
            {
                var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = @"winsta0\default" };
                if (!CreateProcessAsUserW(
                    token, executable, $"\"{executable}\" {arguments}\0".ToCharArray(), IntPtr.Zero, IntPtr.Zero, false,
                    unicodeEnvironment | normalPriority, environment, Path.GetDirectoryName(executable), ref startup, out var process))
                {
                    throw new Win32Exception();
                }

                CloseHandle(process.Thread);
                CloseHandle(process.Process);
                return process.ProcessId;
            }
            finally
            {
                Marshal.FreeHGlobal(environment);
            }
        }

        /// <summary>A primary token this process can start programs with.</summary>
        internal static IntPtr ToPrimary(IntPtr token)
        {
            const uint maximumAllowed = 0x2000000;
            const int impersonation = 2;
            const int primary = 1;
            return DuplicateTokenEx(token, maximumAllowed, IntPtr.Zero, impersonation, primary, out var duplicate) ? duplicate : throw new Win32Exception();
        }

        internal static IEnumerable<KeyValuePair<string, string>> OwnEnvironment() =>
            Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(entry => KeyValuePair.Create((string)entry.Key, (string?)entry.Value ?? string.Empty));

        private static int TryStart(string executable, string arguments, string userSid)
        {
            foreach (var session in ActiveSessions())
            {
                if (!WTSQueryUserToken(session, out var token))
                {
                    continue; // nobody signed in there, or not yet
                }

                var elevated = IntPtr.Zero;
                var primary = IntPtr.Zero;
                try
                {
                    if (!IsUser(token, userSid))
                    {
                        continue;
                    }

                    // With UAC the session has the limited half of the administrator's token. Without it (UAC off, built-in
                    // Administrator) there is one token, already elevated.
                    if (ReadToken(token, TokenElevationType) == ElevationTypeLimited)
                    {
                        if (!GetTokenInformation(token, TokenLinkedToken, out elevated, IntPtr.Size, out _))
                        {
                            throw new Win32Exception();
                        }
                    }

                    var source = elevated == IntPtr.Zero ? token : elevated;

                    // A standard user has no elevated token; with Administrator Protection it belongs to another account. Both
                    // are left to the UAC prompt.
                    if (!IsUser(source, userSid) || !IsAdministrator(source))
                    {
                        return AccessDenied;
                    }

                    primary = ToPrimary(source);
                    var sessionId = session;
                    if (ReadToken(primary, TokenSessionId) != session && !SetTokenInformation(primary, TokenSessionId, ref sessionId, sizeof(int)))
                    {
                        throw new Win32Exception();
                    }

                    StartWithToken(primary, executable, arguments, OwnEnvironment());
                    return 0;
                }
                finally
                {
                    CloseIfOpen(primary);
                    CloseIfOpen(elevated);
                    CloseHandle(token);
                }
            }

            return NotFound;
        }

        private static List<int> ActiveSessions()
        {
            const int active = 0; // WTSActive
            if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out var sessions, out var count))
            {
                throw new Win32Exception();
            }

            try
            {
                return Enumerable.Range(0, count)
                    .Select(index => Marshal.PtrToStructure<SessionInfo>(sessions + (index * Marshal.SizeOf<SessionInfo>())))
                    .Where(session => session.State == active)
                    .Select(session => session.Id)
                    .ToList();
            }
            finally
            {
                WTSFreeMemory(sessions);
            }
        }

        private static bool IsUser(IntPtr token, string sid)
        {
            using var identity = new WindowsIdentity(token);
            return identity.User?.Value == sid;
        }

        private static bool IsAdministrator(IntPtr token)
        {
            using var identity = new WindowsIdentity(token);
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        // The name needs a lookup that can fail while a domain is out of reach; only informative variables use it.
        private static (string Domain, string User) AccountName(WindowsIdentity identity, string profile)
        {
            try
            {
                if (identity.Name.Split('\\', 2) is [var domain, var user])
                {
                    return (domain, user);
                }
            }
            catch (SystemException)
            {
                // Fall back to what is known without a lookup.
            }

            return (Environment.MachineName, Path.GetFileName(profile));
        }

        private static string KnownFolder(IntPtr token, Guid id)
        {
            var result = SHGetKnownFolderPath(id, 0, token, out var path);
            try
            {
                return result == 0 && Marshal.PtrToStringUni(path) is { Length: > 0 } folder ? folder : throw new Win32Exception(result);
            }
            finally
            {
                Marshal.FreeCoTaskMem(path);
            }
        }

        private static int ReadToken(IntPtr token, int infoClass) =>
            GetTokenInformationInt(token, infoClass, out var value, sizeof(int), out _) ? value : throw new Win32Exception();

        private static void CloseIfOpen(IntPtr handle)
        {
            if (handle != IntPtr.Zero)
            {
                CloseHandle(handle);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SessionInfo
        {
            public int Id;
            public IntPtr StationName;
            public int State;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public string? Reserved;
            public string? Desktop;
            public string? Title;
            public int X;
            public int Y;
            public int Width;
            public int Height;
            public int WidthChars;
            public int HeightChars;
            public int Fill;
            public int Flags;
            public short ShowWindow;
            public short Reserved2Size;
            public IntPtr Reserved2;
            public IntPtr Input;
            public IntPtr Output;
            public IntPtr Error;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr Process;
            public IntPtr Thread;
            public int ProcessId;
            public int ThreadId;
        }

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr memory);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSQueryUserToken(int session, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out IntPtr info, int length, out int returnLength);

        [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "GetTokenInformation")]
        private static extern bool GetTokenInformationInt(IntPtr token, int infoClass, out int info, int length, out int returnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref int info, int length);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr duplicate);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessAsUserW(
            IntPtr token, string application, char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles,
            uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation process);

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
