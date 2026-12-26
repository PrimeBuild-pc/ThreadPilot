// Compiled into both ThreadPilot.exe and tp.exe (linked file).
namespace ThreadPilot.Cli.Protocol
{
    using System;
    using System.Linq;
    using System.Xml;
    using System.Xml.Linq;

    /// <summary>
    /// The scheduled tasks that open the installed app elevated. They do not run it as the user with highest privileges, as
    /// versions up to 1.11.0 did: such a task starts with the user's environment variables, which any program of the user can
    /// change and the .NET runtime reads before our code. They run ThreadPilot.exe as SYSTEM in broker mode (ElevatedBroker),
    /// with a fixed command: the user's SID and one of the modes below. One pair of tasks per user.
    /// </summary>
    public static class LaunchTask
    {
        /// <summary>First argument of the broker. It is followed by a mode and the user's SID, nothing else.</summary>
        public const string BrokerArgument = "--elevated-broker";

        /// <summary>Opens the app now, on request.</summary>
        public const string LaunchMode = "launch";

        /// <summary>At sign-in, with the window.</summary>
        public const string SignInMode = "sign-in";

        /// <summary>At sign-in, in the tray.</summary>
        public const string SignInTrayMode = "sign-in-tray";

        public const string LaunchPrefix = "ThreadPilot_Launch_";
        public const string SignInPrefix = "ThreadPilot_Startup_";

        /// <summary>Tasks of versions up to 1.11.0, one for the whole PC. Never started, only replaced or deleted.</summary>
        public const string LegacyLaunchName = "ThreadPilot_Launch";
        public const string LegacySignInName = "ThreadPilot_Startup";

        private const string SystemSid = "S-1-5-18";
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        public static string Name(string mode, string userSid) => (mode == LaunchMode ? LaunchPrefix : SignInPrefix) + userSid;

        public static string Arguments(string mode, string userSid) => $"{BrokerArgument} {mode} {userSid}";

        public static string BuildXml(string executable, string mode, string userSid)
        {
            var signIn = mode != LaunchMode;
            return new XElement(
                Ns + "Task",
                new XAttribute("version", "1.2"),
                Element("RegistrationInfo", Element("Description", signIn
                    ? "Starts ThreadPilot when its user signs in. Turn off Start with Windows in ThreadPilot to remove it."
                    : "Opens ThreadPilot without a UAC prompt. Turn off Start with Windows in ThreadPilot to remove it.")),
                signIn ? Element("Triggers", Element("LogonTrigger", Element("Enabled", "true"), Element("UserId", userSid))) : null,
                Element("Principals", new XElement(Ns + "Principal", new XAttribute("id", "System"), Element("UserId", SystemSid), Element("RunLevel", "HighestAvailable"))),
                Element(
                    "Settings",
                    Element("MultipleInstancesPolicy", "Parallel"), // one app at a time is the app's own rule; the task must not swallow a request
                    Element("DisallowStartIfOnBatteries", "false"),
                    Element("StopIfGoingOnBatteries", "false"),
                    Element("AllowStartOnDemand", "true"),
                    Element("Enabled", "true"),
                    Element("ExecutionTimeLimit", "PT0S"),
                    Element("Priority", "5")), // the default, 7, is below normal
                new XElement(
                    Ns + "Actions",
                    new XAttribute("Context", "System"),
                    Element("Exec", Element("Command", executable), Element("Arguments", Arguments(mode, userSid)))))
                .ToString();
        }

        /// <summary>
        /// True for a task that runs exactly our command as SYSTEM, which only an administrator can register. isUser compares
        /// an account as Windows wrote it back (SID or name) with a SID; the default accepts only the SID.
        /// </summary>
        public static bool IsExpected(string xml, string executable, string mode, string userSid, Func<string, string, bool>? isUser = null)
        {
            isUser ??= (account, sid) => string.Equals(account, sid, StringComparison.OrdinalIgnoreCase);
            if (Read(xml) is not { } task || task.Name != Ns + "Task")
            {
                return false;
            }

            var actions = task.Element(Ns + "Actions")?.Elements().ToArray() ?? [];
            var principals = task.Element(Ns + "Principals")?.Elements().ToArray() ?? [];
            var triggers = task.Element(Ns + "Triggers")?.Elements().ToArray() ?? [];
            return actions is [var exec] && exec.Name == Ns + "Exec"
                && string.Equals(Value(exec, "Command")?.Trim('"'), executable, StringComparison.OrdinalIgnoreCase)
                && Value(exec, "Arguments") == Arguments(mode, userSid)
                && principals is [var principal] && Value(principal, "UserId") is { } account && isUser(account, SystemSid)
                && (mode == LaunchMode
                    ? triggers.Length == 0
                    : triggers is [var trigger] && trigger.Name == Ns + "LogonTrigger" && Value(trigger, "UserId") is { } user && isUser(user, userSid));
        }

        public static bool IsEnabled(string xml) => Read(xml)?.Element(Ns + "Settings") is { } settings && Value(settings, "Enabled") is null or "true";

        /// <summary>What a task of an earlier version runs, for whom and how; null when it is not one single program.</summary>
        public static (string Command, string Arguments, string Account, bool Highest)? ReadLegacy(string xml) =>
            Read(xml) is { } task
            && task.Element(Ns + "Actions")?.Elements().ToArray() is [var exec]
            && Value(exec, "Command") is { } command
            && task.Element(Ns + "Principals")?.Elements().ToArray() is [var principal]
                ? (command.Trim('"'), Value(exec, "Arguments") ?? string.Empty, Value(principal, "UserId") ?? string.Empty, Value(principal, "RunLevel") == "HighestAvailable")
                : null;

        private static XElement Element(string name, params object?[] content) => new(Ns + name, content);

        private static string? Value(XElement parent, string name) => parent.Element(Ns + name)?.Value.Trim();

        private static XElement? Read(string xml)
        {
            try
            {
                return XDocument.Parse(xml.Trim()).Root;
            }
            catch (XmlException)
            {
                return null;
            }
        }
    }
}
