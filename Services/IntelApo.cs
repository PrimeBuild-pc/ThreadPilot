namespace ThreadPilot.Services
{
    using System;
    using System.Diagnostics;
    using System.Linq;
    using System.Management;
    using System.Text.RegularExpressions;
    using Microsoft.Win32;

    public enum IntelApoSupportLevel
    {
        None = 0,

        /// <summary>Intel's "Advanced Mode" only: no validation or performance promise from Intel.</summary>
        Limited,

        /// <summary>On Intel's verified list.</summary>
        Full,
    }

    /// <summary>
    /// Intel Application Optimization (APO). Intel documents no API for it: ThreadPilot only recognizes compatible
    /// CPUs, checks the DTT driver APO runs in and opens the Intel app; the user lists the games APO handles.
    /// </summary>
    public static class IntelApo
    {
        public const string StoreUrl = "ms-windows-store://pdp/?productid=9NZ98VNK5X1S";
        public const string SupportedGamesUrl = "https://www.intel.com/content/www/us/en/support/articles/000098266.html";
        public const string DriverUrl = "https://www.intel.com/content/www/us/en/download/870620.html";

        private const string PackagesKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

        // Intel's verified list (support article 000095419, read 2026-12): update it when Intel adds CPUs.
        private static readonly Regex FullSupport = new(
            @"\b(i5-14600KF?|i7-14700(KF?|HX)|i9-14900(KS|KF|K|HX)"
            + @"|Ultra 9 (285K|285HX|275HX|290HX Plus|386H)"
            + @"|Ultra 7 (270K Plus|265KF?|265HX|255HX|270HX Plus|356H)"
            + @"|Ultra 5 (250KF? Plus|245KF?|245HX|235HX))\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Advanced Mode: other 12th-14th gen Core and Core Ultra Series 2.
        private static readonly Regex LimitedSupport = new(
            @"\b(i[579]-1[234]\d{3}[A-Z]*|Ultra [579] 2\d\d[A-Z]*)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Intel requires at least six P-cores, even in Advanced Mode.</summary>
        public static IntelApoSupportLevel Classify(string? cpuName, int performanceCores)
        {
            if (string.IsNullOrWhiteSpace(cpuName) || performanceCores < 6 || !cpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            {
                return IntelApoSupportLevel.None;
            }

            return FullSupport.IsMatch(cpuName) ? IntelApoSupportLevel.Full
                : LimitedSupport.IsMatch(cpuName) ? IntelApoSupportLevel.Limited
                : IntelApoSupportLevel.None;
        }

        /// <summary>The DTT driver shows as "Intel(R) Innovation Platform Framework" (older: "Dynamic Tuning").</summary>
        public static bool HasDttDriver()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%Innovation Platform Framework%' OR Name LIKE '%Dynamic Tuning%'");
                using var results = searcher.Get();
                return results.Count > 0;
            }
            catch (Exception)
            {
                // Unknown is reported as present: a WMI failure must not tell the user to reinstall a driver.
                return true;
            }
        }

        /// <summary>The installed Intel APO app's AppUserModelID, or null when it is not installed for this user.</summary>
        public static string? FindAppUserModelId()
        {
            try
            {
                using var packages = Registry.CurrentUser.OpenSubKey(PackagesKey);
                var fullName = packages?.GetSubKeyNames()
                    .FirstOrDefault(name => name.Contains("ApplicationOptimization", StringComparison.OrdinalIgnoreCase));
                if (fullName == null)
                {
                    return null;
                }

                using var package = packages!.OpenSubKey(fullName);
                return ToAppUserModelId(fullName, package?.GetSubKeyNames().FirstOrDefault());
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Package full name "Name_Version_Arch_Resource_PublisherId" plus app id to "Name_PublisherId!AppId".</summary>
        public static string ToAppUserModelId(string packageFullName, string? appId)
        {
            var parts = packageFullName.Split('_');
            return $"{parts[0]}_{parts[^1]}!{(string.IsNullOrWhiteSpace(appId) ? "App" : appId)}";
        }

        /// <summary>Opens the installed app, else its Microsoft Store page (which offers Install).</summary>
        public static void OpenAppOrStore()
        {
            var appId = FindAppUserModelId();
            if (appId != null)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{appId}") { UseShellExecute = true });
                return;
            }

            Process.Start(new ProcessStartInfo(StoreUrl) { UseShellExecute = true });
        }
    }
}
