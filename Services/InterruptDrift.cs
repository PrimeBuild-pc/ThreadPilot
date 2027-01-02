namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RegistryValue = ThreadPilot.Services.RegistryTweakHistory.RegistryValue;

    public enum InterruptSetting
    {
        Msi,
        Affinity,
        Rss,
    }

    public enum InterruptDriftCause
    {
        /// <summary>No driver information was recorded when the values were written.</summary>
        Unknown,
        DriverUpdated,
        DeviceReinstalled,
        WindowsUpdated,

        /// <summary>Driver and Windows are the same: someone or some program changed the value.</summary>
        ChangedOutside,
    }

    public enum InterruptEvidenceKind
    {
        DriverVersion,
        DriverDate,
        DriverProvider,
        DriverKey,
        WindowsBuild,
    }

    public sealed record InterruptEvidence(InterruptEvidenceKind Kind, string Before, string After);

    /// <summary>The values of one device that are no longer what ThreadPilot wrote.</summary>
    public sealed record InterruptDrift(
        string InstanceId,
        string DeviceName,
        IReadOnlyList<InterruptSetting> Settings,
        InterruptDriftCause Cause,
        IReadOnlyList<InterruptEvidence> Evidence,
        string Signature,
        bool Muted,
        bool Hidden);

    /// <summary>Driver, Windows build and driver key of a device at a point in time.</summary>
    internal sealed record InterruptDriverFingerprint(
        string? Version,
        string? Date,
        string? Provider,
        string? WindowsBuild,
        string? DriverKey = null);

    /// <summary>
    /// What the user said about one drift: do not notify again (Muted), and with Hidden do not show it either,
    /// until Until (null: for as long as the values stay as they are now).
    /// </summary>
    internal sealed record InterruptDriftDecision(string Signature, DateTime? Until, bool Hidden)
    {
        internal bool Covers(string signature, DateTime now) =>
            this.Signature == signature && (this.Until == null || now < this.Until);
    }

    internal static class InterruptDriftAnalysis
    {
        /// <summary>The most likely reason, driver first: a driver package rewrites its own device keys.</summary>
        internal static (InterruptDriftCause Cause, IReadOnlyList<InterruptEvidence> Evidence) Attribute(
            InterruptDriverFingerprint? before,
            InterruptDriverFingerprint now)
        {
            if (before == null)
            {
                return (InterruptDriftCause.Unknown, []);
            }

            var evidence = new List<InterruptEvidence>();
            Compare(InterruptEvidenceKind.DriverVersion, before.Version, now.Version);
            Compare(InterruptEvidenceKind.DriverDate, before.Date, now.Date);
            Compare(InterruptEvidenceKind.DriverProvider, before.Provider, now.Provider);
            var driverUpdated = evidence.Count > 0;
            Compare(InterruptEvidenceKind.DriverKey, before.DriverKey, now.DriverKey);
            var reinstalled = !driverUpdated && evidence.Count > 0;
            var devices = evidence.Count;
            Compare(InterruptEvidenceKind.WindowsBuild, before.WindowsBuild, now.WindowsBuild);

            var cause = driverUpdated ? InterruptDriftCause.DriverUpdated
                : reinstalled ? InterruptDriftCause.DeviceReinstalled
                : evidence.Count > devices ? InterruptDriftCause.WindowsUpdated
                : InterruptDriftCause.ChangedOutside;
            return (cause, evidence);

            void Compare(InterruptEvidenceKind kind, string? old, string? current)
            {
                if (old != null && current != null && !old.Equals(current, StringComparison.OrdinalIgnoreCase))
                {
                    evidence.Add(new InterruptEvidence(kind, old, current));
                }
            }
        }

        /// <summary>Identifies a drift: the same values found again are the same event.</summary>
        internal static string Signature(IEnumerable<(string Path, string Name, RegistryValue Current)> values) =>
            string.Join(
                "|",
                values.Select(value => $"{value.Path}\\{value.Name}={value.Current.Kind}:{value.Current.Text ?? "(absent)"}".ToUpperInvariant())
                    .Order(StringComparer.Ordinal));
    }
}
