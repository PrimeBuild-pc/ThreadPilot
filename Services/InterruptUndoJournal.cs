namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;
    using Microsoft.Win32;
    using RegistryValue = ThreadPilot.Services.RegistryTweakHistory.RegistryValue;

    /// <summary>
    /// Values of every interrupt setting as they were before ThreadPilot first wrote them (first value wins), and the
    /// standalone PowerShell script that puts them back without ThreadPilot. Only a deliberate reset drops an original.
    /// </summary>
    internal sealed record InterruptUndoJournal(List<InterruptJournalDevice> Devices, int Version = 1)
    {
        private const string EnumPattern =
            @"^SYSTEM\\CurrentControlSet\\Enum\\(PCI\\[A-Za-z0-9_&.\-]+\\[A-Za-z0-9_&.\-]+)\\Device Parameters\\Interrupt Management\\(Affinity Policy|MessageSignaledInterruptProperties)$";

        private const string ClassPattern =
            @"^SYSTEM\\CurrentControlSet\\Control\\Class\\\{4d36e972-e325-11ce-bfc1-08002be10318\}\\[0-9]{4}$";

        /// <summary>
        /// Records the value found before a write. An original already recorded stays as it is.
        /// Throws when the script could not restore this location.
        /// </summary>
        internal void RecordOriginal(string instanceId, string deviceName, string path, string name, RegistryValue current)
        {
            var value = new InterruptJournalValue(path, name, current, null);
            Validate(instanceId, value);
            var index = this.Devices.FindIndex(device => device.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                this.Devices.Add(new InterruptJournalDevice(instanceId, deviceName, [value]));
                return;
            }

            // A device seeded from the older history has no name yet.
            if (this.Devices[index].Name == this.Devices[index].InstanceId)
            {
                this.Devices[index] = this.Devices[index] with { Name = deviceName };
            }

            if (this.IndexOf(this.Devices[index], path, name) < 0)
            {
                this.Devices[index].Values.Add(value);
            }
        }

        /// <summary>Sets what ThreadPilot last wrote on the matching values; null means it is not in place any more.</summary>
        internal void SetWritten(Func<InterruptJournalValue, bool> filter, Func<InterruptJournalValue, RegistryValue?> written)
        {
            foreach (var device in this.Devices)
            {
                for (var i = 0; i < device.Values.Count; i++)
                {
                    if (filter(device.Values[i]))
                    {
                        device.Values[i] = device.Values[i] with { Written = written(device.Values[i]) };
                    }
                }
            }
        }

        private int IndexOf(InterruptJournalDevice device, string path, string name) => device.Values.FindIndex(value =>
            value.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && value.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Refuses anything but the known interrupt and RSS values of a well formed device instance ID.</summary>
        internal static void Validate(string instanceId, InterruptJournalValue value)
        {
            var known = false;
            var enumMatch = Regex.Match(value.Path, EnumPattern);
            if (enumMatch.Success)
            {
                known = enumMatch.Groups[1].Value.Equals(instanceId, StringComparison.OrdinalIgnoreCase)
                    && (enumMatch.Groups[2].Value == "Affinity Policy"
                        ? value.Name is "DevicePolicy" or "AssignmentSetOverride"
                        : value.Name == "MSISupported");
            }
            else if (Regex.IsMatch(value.Path, ClassPattern))
            {
                known = value.Name is InterruptTweakService.RssBaseName or InterruptTweakService.RssMaxName
                    && instanceId.Length > 0 && instanceId.Contains('\\') && !instanceId.Any(char.IsControl);
            }

            var original = value.Original;
            var valid = original.Text == null || original.Kind switch
            {
                RegistryValueKind.DWord => int.TryParse(original.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
                RegistryValueKind.QWord => long.TryParse(original.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
                RegistryValueKind.Binary => Regex.IsMatch(original.Text, "^([0-9a-f]{2})*$"),
                RegistryValueKind.String or RegistryValueKind.ExpandString => !original.Text.Any(char.IsControl),
                _ => false,
            };

            if (!known || !valid)
            {
                throw new InvalidOperationException($"Not a value the undo script can restore: {value.Path}\\{value.Name} ({instanceId})");
            }
        }

        /// <summary>The undo script. Same journal, same text, so a stale script can be told from a current one.</summary>
        internal string ToScript()
        {
            var entries = new StringBuilder();
            foreach (var device in this.Devices)
            {
                foreach (var value in device.Values)
                {
                    Validate(device.InstanceId, value);
                    entries.Append("    @{ Device = ").Append(Literal(device.Name))
                        .Append("; Id = ").Append(Literal(device.InstanceId))
                        .Append("; Path = ").Append(Literal(value.Path))
                        .Append("; Name = ").Append(Literal(value.Name))
                        .Append("; Kind = ").Append(Literal(value.Original.Text == null ? "Absent" : value.Original.Kind.ToString()))
                        .Append("; Value = ").Append(Literal(value.Original.Text ?? string.Empty))
                        .Append(" }\r\n");
                }
            }

            return ScriptTemplate.ReplaceLineEndings("\r\n").Replace("#ENTRIES#\r\n", entries.ToString(), StringComparison.Ordinal);
        }

        // PowerShell also reads the typographic quotes as single quotes: each is escaped by doubling it.
        private static string Literal(string text) =>
            "'" + Regex.Replace(new string(text.Where(c => !char.IsControl(c)).ToArray()), "['\u2018\u2019\u201A\u201B]", "$0$0") + "'";

        // Windows PowerShell 5.1, the one available in Safe Mode. .NET registry calls: "*RssBaseProcNumber" is a literal
        // value name, which the registry cmdlets would read as a wildcard.
        private const string ScriptTemplate = """
            # ThreadPilot - undo interrupt settings
            # Puts back the MSI, interrupt affinity and RSS values recorded before ThreadPilot first changed them.
            # Works without ThreadPilot, also in Safe Mode. Generated file: ThreadPilot overwrites it.
            #
            #   powershell -NoProfile -ExecutionPolicy Bypass -File undo-interrupts.ps1 -DryRun   (shows, changes nothing)
            #   powershell -NoProfile -ExecutionPolicy Bypass -File undo-interrupts.ps1           (as administrator)
            #
            # Exit code: 0 done, 1 at least one value could not be restored, 2 not run as administrator.
            [CmdletBinding()]
            param(
                [Alias('WhatIf')]
                [switch]$DryRun
            )

            $ErrorActionPreference = 'Stop'

            $entries = @(
            #ENTRIES#
            )

            function Test-Entry($e) {
                if ($e.Path -match '^SYSTEM\\CurrentControlSet\\Enum\\(PCI\\[A-Za-z0-9_&.\-]+\\[A-Za-z0-9_&.\-]+)\\Device Parameters\\Interrupt Management\\(Affinity Policy|MessageSignaledInterruptProperties)$') {
                    if ($Matches[1] -ne $e.Id) { return $false }
                    if ($Matches[2] -eq 'Affinity Policy') { return @('DevicePolicy', 'AssignmentSetOverride') -contains $e.Name }
                    return $e.Name -eq 'MSISupported'
                }

                return ($e.Path -match '^SYSTEM\\CurrentControlSet\\Control\\Class\\\{4d36e972-e325-11ce-bfc1-08002be10318\}\\[0-9]{4}$') -and
                    (@('*RssBaseProcNumber', '*MaxRssProcessors') -contains $e.Name)
            }

            # Why the entry must be left alone, or $null. A driver reinstall can give an adapter key to another device.
            function Get-SkipReason($hive, $e) {
                if ($e.Path.StartsWith('SYSTEM\CurrentControlSet\Enum\')) {
                    $key = $hive.OpenSubKey('SYSTEM\CurrentControlSet\Enum\' + $e.Id)
                    if ($null -eq $key) { return 'the device is no longer installed' }
                    $key.Close()
                    return $null
                }

                $key = $hive.OpenSubKey($e.Path)
                if ($null -eq $key) { return 'the adapter is no longer installed' }
                try {
                    if ([string]$key.GetValue('DeviceInstanceID') -ne $e.Id) { return 'the adapter key now belongs to another device' }
                    return $null
                }
                finally { $key.Close() }
            }

            function Format-Value($kind, $value) {
                if ($kind -eq 'Absent') { return '(not set)' }
                return "$kind $value"
            }

            function Get-CurrentValue($hive, $e) {
                $key = $hive.OpenSubKey($e.Path)
                if ($null -eq $key) { return @{ Kind = 'Absent'; Value = '' } }
                try {
                    $data = $key.GetValue($e.Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                    if ($null -eq $data) { return @{ Kind = 'Absent'; Value = '' } }
                    $kind = [string]$key.GetValueKind($e.Name)
                    if ($kind -eq 'Binary') { $text = -join ($data | ForEach-Object { $_.ToString('x2') }) }
                    else { $text = [string]$data }
                    return @{ Kind = $kind; Value = $text }
                }
                finally { $key.Close() }
            }

            function Set-OriginalValue($hive, $e) {
                if ($e.Kind -eq 'Absent') {
                    $key = $hive.OpenSubKey($e.Path, $true)
                    if ($null -ne $key) {
                        try { $key.DeleteValue($e.Name, $false) } finally { $key.Close() }
                    }
                    return
                }

                switch ($e.Kind) {
                    'DWord' { $data = [int]::Parse($e.Value, [Globalization.CultureInfo]::InvariantCulture) }
                    'QWord' { $data = [long]::Parse($e.Value, [Globalization.CultureInfo]::InvariantCulture) }
                    'Binary' {
                        $data = New-Object byte[] ($e.Value.Length / 2)
                        for ($i = 0; $i -lt $data.Length; $i++) { $data[$i] = [Convert]::ToByte($e.Value.Substring($i * 2, 2), 16) }
                    }
                    default { $data = [string]$e.Value }
                }

                $key = $hive.CreateSubKey($e.Path)
                try { $key.SetValue($e.Name, $data, [Microsoft.Win32.RegistryValueKind]$e.Kind) } finally { $key.Close() }
            }

            Write-Host 'ThreadPilot interrupt undo'
            if ($entries.Count -eq 0) {
                Write-Host 'No recorded changes: there is nothing to restore.'
                exit 0
            }

            $admin = (New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole(
                [Security.Principal.WindowsBuiltInRole]::Administrator)
            if (-not $DryRun -and -not $admin) {
                Write-Host 'Run this script from a terminal opened as administrator. Nothing was changed.'
                exit 2
            }

            $hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
            $results = [ordered]@{}

            Write-Host 'These values go back to what they were before ThreadPilot changed them:'
            foreach ($e in $entries) {
                Write-Host ('  {0} | {1} = {2}' -f $e.Device, $e.Name, (Format-Value $e.Kind $e.Value))
                Write-Host ('      HKLM\{0}' -f $e.Path)
            }
            if ($DryRun) { Write-Host 'Dry run: nothing will be written.' }
            Write-Host ''

            foreach ($e in $entries) {
                $label = '{0} [{1}]' -f $e.Device, $e.Id
                if (-not $results.Contains($label)) { $results[$label] = 'PASS' }
                try {
                    if (-not (Test-Entry $e)) { throw 'not a known interrupt setting' }
                    $reason = Get-SkipReason $hive $e
                    if ($reason) {
                        Write-Host ('SKIP  {0} | {1}: {2}' -f $e.Device, $e.Name, $reason)
                        if ($results[$label] -eq 'PASS') { $results[$label] = 'SKIP' }
                        continue
                    }

                    $current = Get-CurrentValue $hive $e
                    $same = ($current.Kind -eq $e.Kind) -and ($current.Value -ceq $e.Value)
                    if ($DryRun) {
                        if ($same) { Write-Host ('KEEP  {0} | {1}: already {2}' -f $e.Device, $e.Name, (Format-Value $e.Kind $e.Value)) }
                        else { Write-Host ('PLAN  {0} | {1}: {2} -> {3}' -f $e.Device, $e.Name, (Format-Value $current.Kind $current.Value), (Format-Value $e.Kind $e.Value)) }
                        continue
                    }

                    if (-not $same) { Set-OriginalValue $hive $e }
                    $readBack = Get-CurrentValue $hive $e
                    if (($readBack.Kind -ne $e.Kind) -or ($readBack.Value -cne $e.Value)) {
                        throw ('read back {0}, expected {1}' -f (Format-Value $readBack.Kind $readBack.Value), (Format-Value $e.Kind $e.Value))
                    }
                    Write-Host ('OK    {0} | {1} = {2}' -f $e.Device, $e.Name, (Format-Value $readBack.Kind $readBack.Value))
                }
                catch {
                    Write-Host ('ERROR {0} | {1}: {2}' -f $e.Device, $e.Name, $_.Exception.Message)
                    $results[$label] = 'FAIL'
                }
            }
            $hive.Close()

            if ($DryRun) { exit 0 }

            Write-Host ''
            Write-Host 'Summary per device:'
            foreach ($label in $results.Keys) { Write-Host ('  {0}  {1}' -f $results[$label], $label) }
            if ($results.Values -contains 'FAIL') {
                Write-Host 'At least one value was not restored.'
                exit 1
            }
            Write-Host 'Restart Windows so the drivers read the restored values.'
            exit 0

            """;
    }

    /// <summary>
    /// One device of the journal. Driver is the fingerprint of the driver the written values were applied to;
    /// nothing fills it yet (drift detection).
    /// </summary>
    internal sealed record InterruptJournalDevice(
        string InstanceId,
        string Name,
        List<InterruptJournalValue> Values,
        InterruptDriverFingerprint? Driver = null);

    /// <summary>One registry value: what it was before ThreadPilot, and what ThreadPilot last wrote and left in place.</summary>
    internal sealed record InterruptJournalValue(string Path, string Name, RegistryValue Original, RegistryValue? Written);

    internal sealed record InterruptDriverFingerprint(string? Version, string? Date, string? Provider, string? WindowsBuild);
}
