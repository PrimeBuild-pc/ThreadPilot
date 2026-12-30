namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Management;
    using System.Text.RegularExpressions;

    public interface IGameQosPolicy
    {
        /// <summary>True when any policy in effect already targets this executable (the user's, or a domain's).</summary>
        bool Targets(string executable);

        void Add(string name, string executable);

        /// <summary>Removes the policy with this name; false when there is none.</summary>
        bool Remove(string name);
    }

    /// <summary>
    /// Windows policy-based QoS through WMI, what New-NetQosPolicy uses. Only the ActiveStore is written: Windows
    /// keeps it in memory, so no policy of ours can survive a restart. It marks sockets opened after the policy
    /// exists; connections already open keep their marking.
    /// </summary>
    public sealed partial class GameQosPolicy : IGameQosPolicy
    {
        // Expedited Forwarding, the class used for real-time traffic.
        internal const sbyte Dscp = 46;

        // Domain, private and public: a PC outside a domain would otherwise ignore the policy.
        private const uint AllNetworkProfiles = 4;

        private const string ClassName = "MSFT_NetQosPolicySettingData";
        private const string NamePrefix = "ThreadPilot-GameBoost-";
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

        public static string NewName() => NamePrefix + Guid.NewGuid().ToString("N");

        // Windows stores the name in lower case. The full GUID keeps a policy someone else named alike out.
        internal static bool IsOwnName(string name) => OwnName().IsMatch(name);

        public bool Targets(string executable)
        {
            var fileName = Path.GetFileName(executable);
            return Policies().Any(policy => policy.Application is { Length: > 0 } application
                && string.Equals(Path.GetFileName(application), fileName, StringComparison.OrdinalIgnoreCase));
        }

        public void Add(string name, string executable)
        {
            using var policyClass = new ManagementClass(Scope(), new ManagementPath(ClassName), null);
            using var policy = policyClass.CreateInstance();
            policy["Name"] = name;
            policy["AppPathNameMatchCondition"] = executable;
            policy["DSCPAction"] = Dscp;
            policy["NetworkProfile"] = AllNetworkProfiles;
            policy.Put(new PutOptions(ActiveStore(), Timeout, false, PutType.CreateOnly));
        }

        public bool Remove(string name) => Delete(policy => string.Equals(policy, name, StringComparison.OrdinalIgnoreCase)) > 0;

        /// <summary>Uninstall: every policy Game Boost created, whatever happened to its journal.</summary>
        public void RemoveAll() => Delete(IsOwnName);

        private static int Delete(Func<string, bool> match) => Policies(match).Count;

        // Enumerates the policies in effect; those whose name matches "delete" are removed as they are read.
        private static List<(string Name, string? Application)> Policies(Func<string, bool>? delete = null)
        {
            var found = new List<(string, string?)>();
            using var searcher = new ManagementObjectSearcher(
                Scope(),
                new ObjectQuery("SELECT * FROM " + ClassName),
                new System.Management.EnumerationOptions { Context = ActiveStore(), Timeout = Timeout });
            using var results = searcher.Get();
            foreach (ManagementObject policy in results)
            {
                using (policy)
                {
                    var name = policy["Name"] as string ?? string.Empty;
                    if (delete != null)
                    {
                        if (!delete(name))
                        {
                            continue;
                        }

                        policy.Delete(new DeleteOptions(ActiveStore(), Timeout));
                    }

                    found.Add((name, policy["AppPathNameMatchCondition"] as string));
                }
            }

            return found;
        }

        private static ManagementScope Scope() => new(@"\\.\root\StandardCimv2");

        private static ManagementNamedValueCollection ActiveStore() => new() { { "PolicyStore", "ActiveStore" } };

        [GeneratedRegex("^ThreadPilot-GameBoost-[0-9a-f]{32}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex OwnName();
    }
}
