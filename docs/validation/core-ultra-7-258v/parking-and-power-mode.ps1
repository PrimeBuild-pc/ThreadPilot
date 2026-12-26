# Which cores Windows parks for each CPMINCORES / CPMINCORES1 value and Windows power mode.
# About 45 seconds, on AC power, no administrator needed. Everything is put back at the end.
. "$PSScriptRoot\parking-lib.ps1"
Add-Type 'using System;using System.Runtime.InteropServices;public static class Mode{[DllImport("powrprof.dll")]public static extern uint PowerSetActiveOverlayScheme(Guid g);[DllImport("powrprof.dll")]public static extern bool GetPwrCapabilities(byte[] b);}'
$ErrorActionPreference = 'Stop'
$caps = New-Object byte[] 76; [void][Mode]::GetPwrCapabilities($caps)
"Modern Standby (AoAc): $($caps[20] -eq 1)"
[P]::Classes()
$plan = [P]::Scheme(); $mode = [P]::Overlay()
$bestPerformance = [Guid]'ded574b5-45a0-4f42-8737-46345c09c238'; $balanced = [Guid]::Empty
[void][Mode]::PowerSetActiveOverlayScheme($balanced); Start-Sleep -Milliseconds 500
$min0 = [P]::AC($plan, [P]::K0); $min1 = [P]::AC($plan, [P]::K1)
"Plan $plan, mode $mode, CPMINCORES $min0, CPMINCORES1 $min1"
try {
    foreach ($s in @('Balanced', $balanced, $min0, $min1), @('Balanced', $balanced, 100, $min1), @('Balanced', $balanced, $min0, 100),
                   @('Balanced', $balanced, 100, 100), @('Best performance', $bestPerformance, 100, $min1)) {
        [void][Mode]::PowerSetActiveOverlayScheme($s[1])
        [P]::Write($plan, $s[2], $s[3]); Start-Sleep -Milliseconds 800
        # "effective" before and after the sample: discard the line if they differ, something rewrote the value.
        $before = [P]::Eff([P]::K0)
        foreach ($busy in 0, 2) {
            $parked = [P]::Sample(2500, 25, $busy) -join ' '
            "{0,-16} plan {1,3}/{2,-3} effective {3}->{4} busy threads {5}: parked % per CPU {6}" -f $s[0], $s[2], $s[3], $before, [P]::Eff([P]::K0), $busy, $parked
        }
    }
}
finally {
    [void][Mode]::PowerSetActiveOverlayScheme($balanced); [P]::Write($plan, $min0, $min1)
    [void][Mode]::PowerSetActiveOverlayScheme($mode); Start-Sleep -Milliseconds 500
    "Restored: $(Show-State $plan)"
}
