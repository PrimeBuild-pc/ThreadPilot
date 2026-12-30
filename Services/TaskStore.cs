namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Security.AccessControl;
    using System.Security.Principal;

    /// <summary>A registered task: its definition and, when this process may read them, its owner and permissions (SDDL).</summary>
    internal sealed record StoredTask(string Xml, string? Security);

    /// <summary>The root folder of Task Scheduler. Every member throws when Windows refuses.</summary>
    internal interface ITaskStore
    {
        StoredTask? Find(string name);

        IReadOnlyList<string> Names();

        /// <summary>Registers a new task that runs as SYSTEM and returns it as Windows stored it; fails if the name is taken.</summary>
        StoredTask Create(string name, string xml, string security);

        /// <summary>Deletes the task; nothing happens when there is none.</summary>
        void Delete(string name);

        void Run(string name);
    }

    /// <summary>
    /// Task Scheduler over COM and not schtasks.exe: it takes the definition from memory (no file to swap on the way) and
    /// sets owner and permissions in the same call.
    /// </summary>
    internal sealed class WindowsTaskStore : ITaskStore
    {
        private const int CreateOnly = 2;
        private const int ServiceAccount = 5;
        private const int OwnerGroupAndDacl = 7;
        private const int IncludeHidden = 1;

        public StoredTask? Find(string name)
        {
            try
            {
                return Read(Folder().GetTask(name));
            }
            catch (Exception ex) when (IsNotFound(ex))
            {
                return null;
            }
        }

        public IReadOnlyList<string> Names()
        {
            var names = new List<string>();
            foreach (dynamic task in Folder().GetTasks(IncludeHidden))
            {
                names.Add((string)task.Name);
            }

            return names;
        }

        public StoredTask Create(string name, string xml, string security) =>
            Read(Folder().RegisterTask(name, xml, CreateOnly, null, null, ServiceAccount, security));

        public void Delete(string name)
        {
            try
            {
                Folder().DeleteTask(name, 0);
            }
            catch (Exception ex) when (IsNotFound(ex))
            {
                // Already gone.
            }
        }

        public void Run(string name) => Folder().GetTask(name).Run(null);

        private static bool IsNotFound(Exception ex) => ex is FileNotFoundException || ex.HResult == unchecked((int)0x80070002);

        private static StoredTask Read(dynamic task)
        {
            string? security;
            try
            {
                security = (string)task.GetSecurityDescriptor(OwnerGroupAndDacl);
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
            {
                security = null;
            }

            return new StoredTask((string)task.Xml, security);
        }

        private static dynamic Folder()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            service.Connect();
            return service.GetFolder("\\");
        }
    }

    internal static class TaskSecurity
    {
        /// <summary>Administrators own the task and only they and SYSTEM may change it. The user may read it, and run it if asked.</summary>
        internal static string Build(string userSid, bool userMayRun) =>
            $"O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;{(userMayRun ? "GRGX" : "GR")};;;{userSid})";

        /// <summary>True when nobody but administrators and SYSTEM owns the task or holds more than read and run on it.</summary>
        internal static bool IsLockedDown(string? sddl)
        {
            const int readAndRun = 0x1200A9 | unchecked((int)0xA0000000); // FILE_GENERIC_READ | FILE_GENERIC_EXECUTE, mapped or not
            if (sddl == null)
            {
                return false;
            }

            try
            {
                var security = new RawSecurityDescriptor(sddl);
                return IsTrusted(security.Owner)
                    && security.DiscretionaryAcl is { } acl // no list at all allows everything
                    && acl.Cast<GenericAce>().All(ace => ace is CommonAce common
                        && (common.AceQualifier == AceQualifier.AccessDenied
                            || (common.AceQualifier == AceQualifier.AccessAllowed
                                && (IsTrusted(common.SecurityIdentifier) || (common.AccessMask & ~readAndRun) == 0))));
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private static bool IsTrusted(SecurityIdentifier? sid) =>
            sid != null && (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
    }
}
