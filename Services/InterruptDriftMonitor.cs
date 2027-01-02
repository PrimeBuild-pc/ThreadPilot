namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    /// <summary>
    /// Looks for reset interrupt settings and says so once. It only reads and notifies: writing them again is a
    /// confirmed action on the Interrupts page. Called from one thread (the UI timer).
    /// </summary>
    public sealed class InterruptDriftMonitor(
        IInterruptTweakService tweaks,
        INotificationService notifications,
        IEnhancedLoggingService log)
    {
        internal const string NotificationTag = "interrupt-drift";

        // The same drift is announced once per run; dismissed and snoozed ones are remembered by the journal.
        private readonly HashSet<string> announced = new(StringComparer.OrdinalIgnoreCase);

        public async Task CheckAsync()
        {
            var drifts = await Task.Run(tweaks.CheckDrift);
            var fresh = drifts.Where(drift => !drift.Muted && this.announced.Add(drift.InstanceId + drift.Signature)).ToList();
            if (fresh.Count == 0)
            {
                return;
            }

            var message = Describe(fresh[0], fresh[0].DeviceName);
            if (fresh.Count > 1)
            {
                message += " " + UiText.Text("Interrupts_DriftMoreFormat", "{0} more devices changed too.", fresh.Count - 1);
            }

            await log.LogSystemEventAsync(
                "InterruptDrift",
                string.Join(" ", fresh.Select(drift => $"{Describe(drift, drift.DeviceName)} [{drift.InstanceId}] {DescribeEvidence(drift)}")));
            await notifications.ShowNotificationAsync(new NotificationModel
            {
                Title = UiText.Text("Interrupts_DriftTitle", "Interrupt settings changed"),
                Message = message + " " + UiText.Text("Interrupts_DriftAction", "Open Interrupts & latency to apply them again."),
                Type = NotificationType.Warning,
                IsSystemEvent = true,
                Tag = NotificationTag,
            });
        }

        /// <summary>One sentence: what was reset, on which device, and the likely cause.</summary>
        internal static string Describe(InterruptDrift drift, string deviceName)
        {
            var settings = string.Join(", ", drift.Settings.Select(setting => setting switch
            {
                InterruptSetting.Affinity => UiText.Text("Interrupts_SettingAffinity", "core affinity"),
                InterruptSetting.Rss => "RSS",
                _ => "MSI",
            }));
            var (key, english) = drift.Cause switch
            {
                InterruptDriftCause.DriverUpdated => ("Interrupts_DriftDriverFormat", "A driver update likely reset {1} on {0}."),
                InterruptDriftCause.DeviceReinstalled => ("Interrupts_DriftReinstalledFormat", "Reinstalling the device likely reset {1} on {0}."),
                InterruptDriftCause.WindowsUpdated => ("Interrupts_DriftWindowsFormat", "A Windows update likely reset {1} on {0}."),
                InterruptDriftCause.ChangedOutside => ("Interrupts_DriftOutsideFormat", "Something outside ThreadPilot changed {1} on {0}; driver and Windows are the same."),
                _ => ("Interrupts_DriftUnknownFormat", "{1} on {0} is no longer as chosen; the cause is not known."),
            };
            return UiText.Text(key, english, deviceName, settings);
        }

        internal static string DescribeEvidence(InterruptDrift drift) => string.Join("; ", drift.Evidence.Select(item =>
        {
            var (key, english) = item.Kind switch
            {
                InterruptEvidenceKind.DriverVersion => ("Interrupts_EvidenceVersionFormat", "driver version {0} → {1}"),
                InterruptEvidenceKind.DriverDate => ("Interrupts_EvidenceDateFormat", "driver date {0} → {1}"),
                InterruptEvidenceKind.DriverProvider => ("Interrupts_EvidenceProviderFormat", "driver provider {0} → {1}"),
                InterruptEvidenceKind.DriverKey => ("Interrupts_EvidenceDriverKeyFormat", "driver entry {0} → {1}"),
                _ => ("Interrupts_EvidenceWindowsFormat", "Windows build {0} → {1}"),
            };
            return UiText.Text(key, english, item.Before, item.After);
        }));
    }
}
